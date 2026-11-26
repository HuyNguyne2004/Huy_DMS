using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// Tạo cây folder khi tạo tài khoản/phòng ban phải theo nhà cung cấp mà chủ sở hữu THỰC SỰ nhận quota
/// (phần quota của Department/User/Kho chung), không theo phần quota Tenant cấp sớm nhất.
/// Tenant luôn có Google (cấp trước) và OneDrive (cấp sau).
/// </summary>
public class AccountFolderProvisioningMultiProviderTests
{
    private enum P { Google, OneDrive }

    private sealed class Ctx
    {
        public AppDbContext Db = null!;
        public Tenant Tenant = null!;
        public Department Dept = null!;
        public User User = null!;
        public StorageProvider Google = null!;
        public StorageProvider OneDrive = null!;
        public Mock<IStorageService> GoogleStorage = null!;
        public Mock<IStorageService> OneDriveStorage = null!;

        public StorageProvider Of(P p) => p == P.Google ? Google : OneDrive;

        public List<ExternalFolder> Folders(P p) =>
            Db.ExternalFolders.AsEnumerable().Where(f => f.StorageProviderId == Of(p).Id).ToList();

        public bool Has(P p, ExternalFolderNodeKind kind, Guid nodeId) =>
            Folders(p).Any(f => f.NodeKind == kind && f.NodeId == nodeId);
    }

    private static Ctx Arrange(string role, P[] dept, P[] user, P[]? shared = null,
        bool oneDriveThrows = false, bool oneDriveInactive = false)
    {
        var c = new Ctx { Db = TestDbContextFactory.Create() };
        c.Tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme", Code = "ACME" };
        c.Dept = new Department { Id = Guid.NewGuid(), TenantId = c.Tenant.Id, Name = "Kế toán", Code = "KT" };
        c.Google = new StorageProvider { Id = Guid.NewGuid(), Name = "Google", Type = StorageProviderType.GoogleDrive, RootFolderId = "g-root" };
        c.OneDrive = new StorageProvider { Id = Guid.NewGuid(), Name = "OneDrive", Type = StorageProviderType.OneDrive, RootFolderId = "root", IsActive = !oneDriveInactive };
        var r = new Role { Id = Guid.NewGuid(), Name = role };
        c.User = new User { Id = Guid.NewGuid(), TenantId = c.Tenant.Id, Email = "u@acme.test",
            DepartmentId = role == QuotaAccountRoles.TenantAdmin ? null : c.Dept.Id,
            ProvisioningState = UserProvisioningState.Pending };
        c.User.UserRoles.Add(new UserRole { UserId = c.User.Id, RoleId = r.Id, Role = r });

        var t0 = DateTime.UtcNow.AddDays(-10);
        var tenantAlloc = new Dictionary<P, QuotaAllocation>
        {
            [P.Google] = Alloc(c, QuotaOwnerKind.Tenant, c.Tenant.Id, c.Google, null, t0),
            [P.OneDrive] = Alloc(c, QuotaOwnerKind.Tenant, c.Tenant.Id, c.OneDrive, null, t0.AddDays(1)),
        };
        var deptAlloc = dept.ToDictionary(p => p,
            p => Alloc(c, QuotaOwnerKind.Department, c.Dept.Id, c.Of(p), tenantAlloc[p], t0.AddDays(2)));
        var rows = tenantAlloc.Values.Concat(deptAlloc.Values)
            .Concat(user.Select(p => Alloc(c, QuotaOwnerKind.User, c.User.Id, c.Of(p), deptAlloc[p], t0.AddDays(3))))
            .Concat((shared ?? []).Select(p => Alloc(c, QuotaOwnerKind.DepartmentShared, c.Dept.Id, c.Of(p), deptAlloc[p], t0.AddDays(3))));

        c.Db.AddRange(c.Tenant, c.Dept, c.Google, c.OneDrive, r, c.User);
        c.Db.AddRange(rows);
        c.Db.SaveChanges();
        c.Db.ChangeTracker.Clear();

        c.GoogleStorage = StorageMock("g-");
        c.OneDriveStorage = oneDriveThrows
            ? new Mock<IStorageService>()
            : StorageMock("o-");
        if (oneDriveThrows)
            c.OneDriveStorage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Graph 401 InvalidAuthenticationToken"));
        return c;
    }

    private static QuotaAllocation Alloc(Ctx c, QuotaOwnerKind kind, Guid owner, StorageProvider p,
        QuotaAllocation? parent, DateTime at)
    {
        var id = Guid.NewGuid();
        return new QuotaAllocation
        {
            Id = id, TenantId = c.Tenant.Id, OwnerKind = kind, OwnerId = owner, StorageProviderId = p.Id,
            ParentAllocationId = parent?.Id, RootAllocationId = parent?.RootAllocationId ?? id,
            GrantedBytes = 1L << 30, CreatedAt = at,
        };
    }

    private static Mock<IStorageService> StorageMock(string prefix)
    {
        var m = new Mock<IStorageService>();
        m.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string n, string? _, CancellationToken _) => prefix + n);
        return m;
    }

    private static AccountFolderProvisioningService Service(Ctx c)
    {
        var factory = new Mock<IStorageServiceFactory>();
        factory.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == c.Google.Id))).Returns(c.GoogleStorage.Object);
        factory.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == c.OneDrive.Id))).Returns(c.OneDriveStorage.Object);
        return new AccountFolderProvisioningService(c.Db, factory.Object, new ExternalFolderService(c.Db),
            NullLogger<AccountFolderProvisioningService>.Instance);
    }

    private static Task<FolderProvisioningOutcome> Provision(Ctx c) => Service(c).ProvisionAsync(c.User.Id);

    private static void VerifyNoCalls(Mock<IStorageService> m) =>
        m.Verify(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task GoogleExhausted_DeptOnOneDrive_EmployeeTreeIsBuiltOnOneDriveOnly()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.OneDrive], user: [P.OneDrive]);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        c.Has(P.OneDrive, ExternalFolderNodeKind.Tenant, c.Tenant.Id).Should().BeTrue();
        c.Has(P.OneDrive, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
        c.Has(P.OneDrive, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        // Thư mục cá nhân nằm bên trong thư mục phòng ban trên OneDrive.
        c.OneDriveStorage.Verify(s => s.CreateFolderAsync($"ACME-KT-{c.User.Id:N}", "o-ACME-KT", It.IsAny<CancellationToken>()), Times.Once);
        VerifyNoCalls(c.GoogleStorage);
        c.Db.Users.Single().ProvisioningState.Should().Be(UserProvisioningState.Ready);
    }

    [Fact]
    public async Task DeptSplitAcrossProviders_DeptAdminTreeIsBuiltOnBoth()
    {
        var c = Arrange(QuotaAccountRoles.DepartmentAdmin, dept: [P.Google, P.OneDrive], user: [P.Google, P.OneDrive]);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        foreach (var p in new[] { P.Google, P.OneDrive })
        {
            c.Has(p, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue($"{p} phải có folder phòng ban");
            c.Has(p, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue($"{p} phải có folder cá nhân");
            c.Has(p, ExternalFolderNodeKind.DepartmentSharedRoot, c.Dept.Id).Should().BeTrue($"{p} phải có kho chung");
        }
    }

    [Fact]
    public async Task DeptSplit_UserQuotaOnlyOnGoogle_DeptFolderStillOnBoth_UserRootOnlyOnGoogle()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [P.Google]);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        c.Has(P.Google, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
        c.Has(P.OneDrive, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
        c.Has(P.Google, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        c.Has(P.OneDrive, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeFalse();
    }

    [Fact]
    public async Task EmployeeWithoutQuota_FallsBackToDepartmentProviders()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.OneDrive], user: []);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        c.Has(P.OneDrive, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        VerifyNoCalls(c.GoogleStorage);
    }

    [Fact]
    public async Task TenantAdmin_TenantFolderOnEveryTenantProvider()
    {
        var c = Arrange(QuotaAccountRoles.TenantAdmin, dept: [], user: []);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        c.Has(P.Google, ExternalFolderNodeKind.Tenant, c.Tenant.Id).Should().BeTrue();
        c.Has(P.OneDrive, ExternalFolderNodeKind.Tenant, c.Tenant.Id).Should().BeTrue();
    }

    [Fact]
    public async Task InactiveProvider_IsSkipped()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [P.Google, P.OneDrive],
            oneDriveInactive: true);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Ready);

        c.Has(P.Google, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        VerifyNoCalls(c.OneDriveStorage);
    }

    [Fact]
    public async Task OneProviderFails_OtherStillProvisioned_UserMarkedFailed()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [P.Google, P.OneDrive],
            oneDriveThrows: true);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Failed);

        c.Has(P.Google, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        c.Db.Users.Single().ProvisioningState.Should().Be(UserProvisioningState.Failed);
    }

    // ── Sau khi cấp/tăng quota cho một chủ sở hữu đã tồn tại ─────────────────────────────

    [Fact]
    public async Task DeptQuotaSpillsOntoOneDrive_EnsureDepartment_CreatesDeptFolderOnOneDrive()
    {
        // Phòng ban đã có folder Google; quota tăng thêm lấy từ OneDrive.
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [P.Google]);

        await Service(c).EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.Department, c.Dept.Id);

        c.Has(P.OneDrive, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
        c.Has(P.Google, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
        // Chỉ folder phòng ban — không tự tạo folder cá nhân của nhân viên.
        c.Db.ExternalFolders.Any(f => f.NodeKind == ExternalFolderNodeKind.UserRoot).Should().BeFalse();
    }

    [Fact]
    public async Task UserQuotaSpillsOntoOneDrive_EnsureUser_CreatesUserRootOnOneDriveUnderDept()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [P.Google, P.OneDrive]);

        await Service(c).EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.User, c.User.Id);

        c.Has(P.OneDrive, ExternalFolderNodeKind.UserRoot, c.User.Id).Should().BeTrue();
        c.OneDriveStorage.Verify(s => s.CreateFolderAsync($"ACME-KT-{c.User.Id:N}", "o-ACME-KT", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SharedQuotaOnOneDrive_EnsureShared_CreatesSharedRootOnOneDriveOnly()
    {
        var c = Arrange(QuotaAccountRoles.DepartmentAdmin, dept: [P.Google, P.OneDrive], user: [P.Google], shared: [P.OneDrive]);

        await Service(c).EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.DepartmentShared, c.Dept.Id);

        c.Has(P.OneDrive, ExternalFolderNodeKind.DepartmentSharedRoot, c.Dept.Id).Should().BeTrue();
        c.Has(P.Google, ExternalFolderNodeKind.DepartmentSharedRoot, c.Dept.Id).Should().BeFalse();
    }

    [Fact]
    public async Task EnsureQuotaOwnerFolders_ProviderFails_DoesNotThrow_OtherProviderStillCreated()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [P.Google, P.OneDrive], user: [], oneDriveThrows: true);

        var act = () => Service(c).EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.Department, c.Dept.Id);

        await act.Should().NotThrowAsync();
        c.Has(P.Google, ExternalFolderNodeKind.Department, c.Dept.Id).Should().BeTrue();
    }

    [Fact]
    public async Task NoAllocationAnywhere_IsSkipped()
    {
        var c = Arrange(QuotaAccountRoles.Employee, dept: [], user: []);

        (await Provision(c)).Should().Be(FolderProvisioningOutcome.Skipped);

        VerifyNoCalls(c.GoogleStorage);
        VerifyNoCalls(c.OneDriveStorage);
    }
}
