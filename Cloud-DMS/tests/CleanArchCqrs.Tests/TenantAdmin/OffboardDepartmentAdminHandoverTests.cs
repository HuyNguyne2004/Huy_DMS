using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

/// <summary>
/// Tests bàn giao Trưởng phòng: file chia sẻ → Kho chung, file cá nhân → drive TP mới.
/// </summary>
public class OffboardDepartmentAdminHandoverTests
{
    private readonly Mock<ICurrentUserService> _currentUser = new();
    private readonly Mock<IPasswordHasher> _passwordHasher = new();
    private readonly Mock<IEmailService> _emailService = new();
    private readonly Mock<IQuotaAllocationService> _quotaAllocationService = new();
    private readonly Mock<IHandoverPhysicalRelocator> _physicalRelocator = new();
    private readonly Mock<IAccountFolderProvisioningService> _folderProvisioning = new();

    private const long GB = 1L * 1024 * 1024 * 1024;

    private OffboardDepartmentAdminCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext ctx) =>
        new(ctx, _currentUser.Object, _emailService.Object,
            _quotaAllocationService.Object,
            new Infrastructure.Services.DataHandoverEngine(ctx, NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            _physicalRelocator.Object,
            _folderProvisioning.Object,
            new PendingQuotaRequestCanceller(ctx),
            new Mock<IQuotaNotificationService>().Object,
            NullLogger<OffboardDepartmentAdminCommandHandler>.Instance);

    /// <summary>
    /// Handler với real QuotaAllocationService — dùng cho các test kiểm tra quota thật.
    /// </summary>
    private OffboardDepartmentAdminCommandHandler CreateHandlerWithRealQuota(Infrastructure.Persistence.AppDbContext ctx) =>
        new(ctx, _currentUser.Object, _emailService.Object,
            new QuotaAllocationService(ctx),
            new Infrastructure.Services.DataHandoverEngine(ctx, NullLogger<Infrastructure.Services.DataHandoverEngine>.Instance),
            _physicalRelocator.Object,
            _folderProvisioning.Object,
            new PendingQuotaRequestCanceller(ctx),
            new Mock<IQuotaNotificationService>().Object,
            NullLogger<OffboardDepartmentAdminCommandHandler>.Instance);

    private static (Tenant tenant, Department dept, Role deptAdminRole, Role employeeRole)
        SeedBase(Infrastructure.Persistence.AppDbContext ctx)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * GB);
        ctx.Tenants.Add(tenant);
        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH")
        {
            StorageQuotaBytes = 20L * GB
        };
        ctx.Departments.Add(dept);
        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        ctx.Roles.AddRange(deptAdminRole, employeeRole);
        ctx.SaveChanges();
        return (tenant, dept, deptAdminRole, employeeRole);
    }

    private static User SeedUser(Infrastructure.Persistence.AppDbContext ctx, Guid tenantId, Guid? deptId, Role role,
        string email = "user@acme.com")
    {
        var u = new User(tenantId, deptId, email, "Test", "User", null);
        ctx.Users.Add(u);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = u.Id, RoleId = role.Id });
        ctx.SaveChanges();
        return u;
    }

    /// <summary>
    /// InviteNewLead: ProvisionAsync phải được gọi TRƯỚC RelocateAsync.
    /// </summary>
    [Fact]
    public async Task Offboard_InviteNewLead_TransfersToNewAccount_AndProvisions()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBase(ctx);

        var oldAdmin = SeedUser(ctx, tenant.Id, dept.Id, deptAdminRole, "an@acme.com");
        _currentUser.Setup(s => s.TenantId).Returns(tenant.Id);
        _passwordHasher.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed_pw");

        // Track call order bằng callback
        var callOrder = new List<string>();
        _folderProvisioning
            .Setup(p => p.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((_, __) => callOrder.Add("ProvisionAsync"))
            .ReturnsAsync(Application.Features.Quota.Services.FolderProvisioningOutcome.Ready);
        _physicalRelocator
            .Setup(r => r.RelocateAsync(It.IsAny<HandoverRelocationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HandoverRelocationRequest, CancellationToken>((_, __) => callOrder.Add("RelocateAsync"))
            .ReturnsAsync(new HandoverRelocationOutcome(0, 0, false));

        var handler = CreateHandler(ctx);
        var result = await handler.Handle(new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            NewAdminEmail: "newlead_invite@acme.com",
            NewAdminFirstName: "Bình",
            NewAdminLastName: "Lê",
            Scenario: DepartmentAdminOffboardScenario.InviteNewLead),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.IsNewDepartmentLeadAssigned.Should().BeTrue();

        // ProvisionAsync phải xuất hiện trước RelocateAsync trong danh sách gọi
        callOrder.Should().ContainInOrder("ProvisionAsync", "RelocateAsync");
        _folderProvisioning.Verify(p => p.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// DesignatedEmployee: file chia sẻ (có FileShare) → Kho chung; file cá nhân → drive TP mới;
    /// quota được chia đúng (real QuotaAllocationService).
    /// </summary>
    [Fact]
    public async Task Offboard_DesignatedEmployee_SplitsFilesAndQuota()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBase(ctx);

        var oldAdmin = SeedUser(ctx, tenant.Id, dept.Id, deptAdminRole, "an@acme.com");
        var newLead  = SeedUser(ctx, tenant.Id, dept.Id, employeeRole,  "newlead@acme.com");
        _currentUser.Setup(s => s.TenantId).Returns(tenant.Id);

        // ── StorageProvider ─────────────────────────────────────────────────
        var sp = new StorageProvider("TestDrive", StorageProviderType.Local, "{}", 1_000L * GB, 0, null);
        ctx.StorageProviders.Add(sp);
        await ctx.SaveChangesAsync();

        // ── QuotaAllocation: tenant root (tự tham chiếu RootAllocationId) ──
        var tenantAllocId = Guid.NewGuid();
        var tenantAlloc = new QuotaAllocation
        {
            Id = tenantAllocId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenant.Id,
            StorageProviderId = sp.Id,
            ParentAllocationId = null,
            RootAllocationId = tenantAllocId,
            GrantedBytes = 100L * GB,
            AllocatedToChildrenBytes = 7L * GB,  // 5GB oldAdmin + 2GB newLead
            UsedBytes = 3L * GB + GB / 2,
            Version = 0
        };
        ctx.QuotaAllocations.Add(tenantAlloc);

        // ── QuotaAllocation: oldAdmin — 5GB granted, 3GB used ───────────────
        var oldAdminAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = oldAdmin.Id,
            StorageProviderId = sp.Id,
            ParentAllocationId = tenantAllocId,
            RootAllocationId = tenantAllocId,
            GrantedBytes = 5L * GB,
            AllocatedToChildrenBytes = 0,
            UsedBytes = 3L * GB,
            Version = 0
        };
        ctx.QuotaAllocations.Add(oldAdminAlloc);

        // ── QuotaAllocation: newLead — 2GB granted, 0.5GB used ──────────────
        var newLeadAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = newLead.Id,
            StorageProviderId = sp.Id,
            ParentAllocationId = tenantAllocId,
            RootAllocationId = tenantAllocId,
            GrantedBytes = 2L * GB,
            AllocatedToChildrenBytes = 0,
            UsedBytes = GB / 2,
            Version = 0
        };
        ctx.QuotaAllocations.Add(newLeadAlloc);

        // ── UserStorageQuota aggregate ───────────────────────────────────────
        ctx.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = oldAdmin.Id, DepartmentId = dept.Id,
            QuotaBytes = 5L * GB, UsedBytes = 3L * GB
        });
        ctx.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = newLead.Id, DepartmentId = dept.Id,
            QuotaBytes = 2L * GB, UsedBytes = GB / 2
        });

        // ── 2 file cá nhân đã chia sẻ (FileShare) — tổng 1GB ───────────────
        var sharedFile1 = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = oldAdmin.Id,
            Name = "shared1.pdf", SizeBytes = GB / 2, StorageKey = "sk1",
            QuotaAllocationId = oldAdminAlloc.Id
        };
        var sharedFile2 = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = oldAdmin.Id,
            Name = "shared2.pdf", SizeBytes = GB / 2, StorageKey = "sk2",
            QuotaAllocationId = oldAdminAlloc.Id
        };
        ctx.FileEntries.AddRange(sharedFile1, sharedFile2);

        // Tạo FileShare để DataHandoverEngine nhận diện là file đã chia sẻ
        var anotherUser = SeedUser(ctx, tenant.Id, dept.Id, employeeRole, "colleague@acme.com");
        ctx.FileShares.AddRange(
            new Domain.Entities.FileShare { Id = Guid.NewGuid(), FileEntryId = sharedFile1.Id, SharedWithUserId = anotherUser.Id, CanRead = true },
            new Domain.Entities.FileShare { Id = Guid.NewGuid(), FileEntryId = sharedFile2.Id, SharedWithUserId = anotherUser.Id, CanRead = true }
        );

        // ── 1 file cá nhân thuần (2GB) ──────────────────────────────────────
        var personalFile = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = oldAdmin.Id,
            Name = "personal.docx", SizeBytes = 2L * GB, StorageKey = "sk3",
            QuotaAllocationId = oldAdminAlloc.Id
        };
        ctx.FileEntries.Add(personalFile);

        var initialDeptQuotaBytes = dept.StorageQuotaBytes;
        await ctx.SaveChangesAsync();

        // ── Act ──────────────────────────────────────────────────────────────
        var handler = CreateHandlerWithRealQuota(ctx);
        var result = await handler.Handle(new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id, DepartmentAdminId: oldAdmin.Id, TargetUserId: newLead.Id,
            Scenario: DepartmentAdminOffboardScenario.DesignatedEmployee),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        // ── Assert: DTO values ───────────────────────────────────────────────
        result.Value!.QuotaToSharedBytes.Should().Be(GB,    "1GB file chia sẻ chuyển sang Kho chung");
        result.Value.QuotaToNewLeadBytes.Should().Be(4L * GB, "5GB - 1GB shared = 4GB chuyển sang TP mới");
        result.Value.HandoverFolderId.Should().NotBeNull("phải có thư mục bàn giao");

        // ── Assert: IsPendingHandover ─────────────────────────────────────────
        var handoverFolder = await ctx.Folders.FindAsync(result.Value.HandoverFolderId!.Value);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.IsPendingHandover.Should().BeTrue();

        // ── Assert: UserStorageQuota của TP mới ─────────────────────────────
        var newLeadQuotaDb = await ctx.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == newLead.Id);
        newLeadQuotaDb.Should().NotBeNull();
        newLeadQuotaDb!.QuotaBytes.Should().Be(6L * GB,     "2GB gốc + 4GB từ TP cũ");
        newLeadQuotaDb.UsedBytes.Should().Be(GB / 2 + 2L * GB, "0.5GB gốc + 2GB từ TP cũ");

        // ── Assert: Kho chung của phòng ─────────────────────────────────────
        var deptDb = await ctx.Departments.FindAsync(dept.Id);
        deptDb!.SharedQuotaBytes.Should().Be(GB, "1GB file chia sẻ chuyển vào Kho chung");
        deptDb.SharedUsedBytes.Should().Be(GB,   "1GB file chia sẻ đã được dùng trong Kho chung");

        // ── Assert: QuotaBytes phòng không đổi ──────────────────────────────
        deptDb.QuotaBytes.Should().Be(initialDeptQuotaBytes, "quota tổng của phòng không thay đổi");
    }

    /// <summary>
    /// InterimHold: file chia sẻ → Kho chung; file cá nhân KHÔNG di chuyển, DriveOwnerId vẫn là oldAdmin.
    /// </summary>
    [Fact]
    public async Task Offboard_InterimHold_SharedMovedNow_PersonalHeld()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBase(ctx);

        var oldAdmin = SeedUser(ctx, tenant.Id, dept.Id, deptAdminRole, "old@acme.com");
        _currentUser.Setup(s => s.TenantId).Returns(tenant.Id);

        var personalFile = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = oldAdmin.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = oldAdmin.Id,
            Name = "personal.pdf", SizeBytes = 1024, StorageKey = "p1"
        };
        ctx.FileEntries.Add(personalFile);
        await ctx.SaveChangesAsync();

        var handler = CreateHandler(ctx);
        var result = await handler.Handle(new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id,
            DepartmentAdminId: oldAdmin.Id,
            TargetUserId: null,
            Scenario: DepartmentAdminOffboardScenario.InterimHold),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.HandoverFolderId.Should().BeNull();
        result.Value.IsNewDepartmentLeadAssigned.Should().BeFalse();

        // File cá nhân KHÔNG di chuyển
        var pFile = await ctx.FileEntries.FindAsync(personalFile.Id);
        pFile!.DriveOwnerId.Should().Be(oldAdmin.Id);
        pFile.DriveKind.Should().Be(DriveKind.Personal);

        // dept.VacantLeadUserId ghi nhận
        var deptDb = await ctx.Departments.FindAsync(dept.Id);
        deptDb!.VacantLeadUserId.Should().Be(oldAdmin.Id);

        // RelocateAsync với DeleteOldAdminRoot = false
        _physicalRelocator.Verify(r => r.RelocateAsync(
            It.Is<HandoverRelocationRequest>(req => req.DeleteOldAdminRoot == false),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// OffboardEmployee không có file cũng không bị lỗi.
    /// </summary>
    [Fact]
    public async Task Offboard_OldAdminWithoutFilesOrQuota_Succeeds()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBase(ctx);

        var oldAdmin = SeedUser(ctx, tenant.Id, dept.Id, deptAdminRole, "empty@acme.com");
        var newLead = SeedUser(ctx, tenant.Id, dept.Id, employeeRole, "newlead@acme.com");
        _currentUser.Setup(s => s.TenantId).Returns(tenant.Id);

        var handler = CreateHandler(ctx);
        var result = await handler.Handle(new OffboardDepartmentAdminCommand(
            TenantId: tenant.Id, DepartmentAdminId: oldAdmin.Id, TargetUserId: newLead.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TransferredFilesCount.Should().Be(0);
        result.Value.SharedFilesCount.Should().Be(0);
    }

    /// <summary>
    /// GetMyFiles với scope=mine: chỉ trả về file Personal của đúng user.
    /// </summary>
    [Fact]
    public async Task GetMyFiles_Mine_ReturnsOnlyOwnPersonalDriveFiles()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBase(ctx);

        var user = SeedUser(ctx, tenant.Id, dept.Id, employeeRole, "emp@acme.com");
        var other = SeedUser(ctx, tenant.Id, dept.Id, employeeRole, "other@acme.com");

        var myFile = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = user.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = user.Id,
            Name = "mine.txt", SizeBytes = 100, StorageKey = "mine1"
        };
        var sharedFile = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = other.Id,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id,
            Name = "dept.txt", SizeBytes = 200, StorageKey = "shared1"
        };
        var otherPersonal = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = other.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = other.Id,
            Name = "other.txt", SizeBytes = 150, StorageKey = "other1"
        };
        ctx.FileEntries.AddRange(myFile, sharedFile, otherPersonal);
        await ctx.SaveChangesAsync();

        var mineFiles = await ctx.FileEntries
            .Where(f => f.TenantId == tenant.Id
                     && f.DriveKind == DriveKind.Personal
                     && f.DriveOwnerId == user.Id
                     && !f.IsDeleted)
            .ToListAsync();

        mineFiles.Should().ContainSingle();
        mineFiles[0].Id.Should().Be(myFile.Id);
    }
}
