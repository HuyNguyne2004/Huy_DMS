using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Quota.Locking;

/// <summary>
/// Task-11: kiểm chứng IQuotaLockMonitor được gọi đúng tại các điểm nối (call sites).
/// Dùng Mock để xác nhận ReevaluateAsync được gọi sau mỗi thao tác thay đổi quota.
/// </summary>
public sealed class QuotaLockWiringTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static (AppDbContext db, Guid tenantId, Guid providerId) SeedTenantWithAlloc(long quota = 20 * GB)
    {
        var db        = TestDbContextFactory.Create();
        var tenantId  = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        var tenant = new Tenant(tenantId, "T", "T1", quota);
        db.Tenants.Add(tenant);
        db.SaveChanges();

        // Cấp allocation trước
        var alloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId, GrantedBytes = quota
        };
        alloc.RootAllocationId = alloc.Id;
        db.QuotaAllocations.Add(alloc);
        db.SaveChanges();

        return (db, tenantId, providerId);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-01: ReduceTenantStorageQuota gọi ReevaluateAsync sau khi giảm quota thành công
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReduceTenant_CallsLockMonitor_AfterSuccessfulReduce()
    {
        var (db, tenantId, _) = SeedTenantWithAlloc(10 * GB);

        var lockMonitor = new Mock<IQuotaLockMonitor>();
        lockMonitor.Setup(m => m.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LockReevaluationResult(new HashSet<Guid>()));

        var handler = new ReduceTenantStorageQuotaCommandHandler(
            db, new QuotaAllocationService(db),
            Mock.Of<IStorageProviderAlertMonitor>(),
            lockMonitor.Object,
            NullLogger<ReduceTenantStorageQuotaCommandHandler>.Instance);

        await handler.Handle(new ReduceTenantStorageQuotaCommand(tenantId, 3 * GB), CancellationToken.None);

        lockMonitor.Verify(m => m.ReevaluateAsync(
            It.Is<LockReevaluation>(r =>
                r.TenantId == tenantId &&
                r.DepartmentId == null &&
                r.AllowNewEffectiveLocks == true),
            It.IsAny<CancellationToken>()), Times.Once(),
            "ReduceTenant phải gọi ReevaluateAsync với TenantId và AllowNewEffectiveLocks=true");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-02: AllocateDepartmentSharedQuota gọi ReevaluateAsync sau khi phân bổ
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AllocateDeptShared_CallsLockMonitor_AfterSuccessfulAllocate()
    {
        var db        = TestDbContextFactory.Create();
        var tenantId  = Guid.NewGuid();
        var deptId    = Guid.NewGuid();
        var adminId   = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        var roleId = Guid.NewGuid();
        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 100 * GB));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        db.Users.Add(new User(tenantId, deptId, "admin@t.com", "A", "B", null) { Id = adminId });
        db.UserRoles.Add(new UserRole { UserId = adminId, RoleId = roleId });

        var tenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId, GrantedBytes = 50 * GB
        };
        tenantAlloc.RootAllocationId = tenantAlloc.Id;
        db.QuotaAllocations.Add(tenantAlloc);

        var deptAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerKind = QuotaOwnerKind.Department,
            OwnerId = deptId, StorageProviderId = providerId, GrantedBytes = 30 * GB,
            ParentAllocationId = tenantAlloc.Id, RootAllocationId = tenantAlloc.Id
        };
        tenantAlloc.AllocatedToChildrenBytes = 30 * GB;
        db.QuotaAllocations.Add(deptAlloc);
        db.SaveChanges();

        var lockMonitor = new Mock<IQuotaLockMonitor>();
        lockMonitor.Setup(m => m.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LockReevaluationResult(new HashSet<Guid>()));

        var currentUser = Mock.Of<ICurrentUserService>(c =>
            c.UserId == adminId && c.Role == "DepartmentAdmin" &&
            c.DepartmentId == deptId && c.IsAuthenticated == true);

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            db, currentUser, new QuotaAllocationService(db),
            new QuotaPlacementService(db, Mock.Of<IStorageProviderAlertMonitor>(), Mock.Of<IQuotaRehomeService>()),
            lockMonitor.Object);

        await handler.Handle(new AllocateDepartmentSharedQuotaCommand(deptId, 5 * GB), CancellationToken.None);

        lockMonitor.Verify(m => m.ReevaluateAsync(
            It.Is<LockReevaluation>(r =>
                r.TenantId == tenantId &&
                r.DepartmentId == deptId &&
                r.AllowNewEffectiveLocks == true),
            It.IsAny<CancellationToken>()), Times.Once(),
            "AllocateDeptShared phải gọi ReevaluateAsync với TenantId và DeptId");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-03: LockReevaluation có NewLockCandidates đúng loại cho Tenant
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReduceTenant_LockReevaluation_ContainsTenantOwnerRef()
    {
        var (db, tenantId, _) = SeedTenantWithAlloc(10 * GB);

        LockReevaluation? captured = null;
        var lockMonitor = new Mock<IQuotaLockMonitor>();
        lockMonitor.Setup(m => m.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()))
            .Callback<LockReevaluation, CancellationToken>((req, _) => captured = req)
            .ReturnsAsync(new LockReevaluationResult(new HashSet<Guid>()));

        var handler = new ReduceTenantStorageQuotaCommandHandler(
            db, new QuotaAllocationService(db),
            Mock.Of<IStorageProviderAlertMonitor>(),
            lockMonitor.Object,
            NullLogger<ReduceTenantStorageQuotaCommandHandler>.Instance);

        await handler.Handle(new ReduceTenantStorageQuotaCommand(tenantId, 1 * GB), CancellationToken.None);

        captured.Should().NotBeNull();
        captured!.NewLockCandidates.Should().ContainSingle(c =>
            c.Kind == QuotaOwnerKind.Tenant && c.OwnerId == tenantId,
            "candidate phải là Tenant với đúng TenantId");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-05: PurgeFile giải phóng quota → user không còn khoá → gửi unlock notification
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task PurgeFile_BringsUserBelowQuota_SendsUnlock()
    {
        var db       = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId   = Guid.NewGuid();
        var userId   = Guid.NewGuid();
        var roleId   = Guid.NewGuid();

        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 100 * GB));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        var user = new User(tenantId, deptId, "u@t.com", "A", "B", null) { Id = userId };
        db.Users.Add(user);
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId,
            QuotaBytes = 500, UsedBytes = 600  // ban đầu: used > quota → khoá
        });

        // Tạo TotalLocked notice sẵn (user đang bị khoá)
        db.QuotaLockNotices.Add(new QuotaLockNotice
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            SubjectKind = LockSubjectKind.User, SubjectId = userId,
            Reason = LockNoticeReason.TotalLocked
        });

        // FileEntry trong thùng rác (Binned) để purge
        var fileId = Guid.NewGuid();
        db.FileEntries.Add(new FileEntry
        {
            Id = fileId, TenantId = tenantId, SizeBytes = 200,
            Lifecycle = FileLifecycle.Binned, DocumentVersion = 1
        });
        db.SaveChanges();

        // Mock quotaReleaseWriter: giảm UsedBytes từ 600 → 400 (< quota 500)
        var releaseWriter = new Mock<IQuotaReleaseWriter>();
        releaseWriter
            .Setup(r => r.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()))
            .Callback<FileEntry, CancellationToken>((_, _) =>
            {
                var q = db.UserStorageQuotas.First(qq => qq.UserId == userId);
                q.UsedBytes = 400;
                db.SaveChanges();
            })
            .Returns(Task.CompletedTask);

        var notifier = new Mock<ISystemNotifier>();
        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB);

        var realLockMonitor = new QuotaLockMonitor(
            db, notifier.Object, placement.Object,
            NullLogger<QuotaLockMonitor>.Instance);

        var trashService = new DriveTrashService(
            db,
            Mock.Of<IPhysicalMoveService>(),
            releaseWriter.Object,
            Mock.Of<IStorageServiceFactory>(),
            Mock.Of<IStorageProviderAlertMonitor>(),
            realLockMonitor,
            NullLogger<DriveTrashService>.Instance);

        await trashService.PurgeFileAsync(fileId, CancellationToken.None);

        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaUnlocked, It.IsAny<CancellationToken>()), Times.Once(),
            "purge file giải phóng quota → user không còn khoá → phải gửi unlock notification");

        (await db.QuotaLockNotices.AnyAsync()).Should().BeFalse("notice phải được xoá sau khi mở khoá");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-06: GrantExpiry gây khoá → gửi đúng 1 thông báo có prefix, không thông báo kép
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task GrantExpiry_CausingLock_SendsSingleMergedNotification()
    {
        var db   = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId   = Guid.NewGuid();
        var userId   = Guid.NewGuid();
        var roleId   = Guid.NewGuid();

        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 100 * GB));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));
        var user = new User(tenantId, deptId, "u@t.com", "A", "B", null) { Id = userId };
        db.Users.Add(user);
        // Quota tạm thời đã hết hạn → quota bị thu hồi → quota < used
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId,
            QuotaBytes = 2 * GB, UsedBytes = 3 * GB
        });
        db.SaveChanges();

        var notifications = new List<(string title, string content, NotificationType type)>();
        var notifier = new Mock<ISystemNotifier>();
        notifier
            .Setup(n => n.NotifyAsync(
                It.IsAny<IReadOnlyCollection<User>>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<NotificationType>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<User>, string, string, NotificationType, CancellationToken>(
                (_, title, content, type, _) => notifications.Add((title, content, type)))
            .Returns(Task.CompletedTask);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB);

        var realLockMonitor = new QuotaLockMonitor(
            db, notifier.Object, placement.Object,
            NullLogger<QuotaLockMonitor>.Instance);

        // Worker gọi ReevaluateAsync với prefix khi grant hết hạn
        const string expiryPrefix = "Hạn mức tạm thời đã hết hạn. ";
        var result = await realLockMonitor.ReevaluateAsync(
            new LockReevaluation(tenantId, deptId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, userId) }, true,
                LockNoticePrefix: expiryPrefix),
            CancellationToken.None);

        // Đúng 1 thông báo — không có thông báo hết hạn riêng rẽ thêm
        notifications.Should().HaveCount(1, "chỉ 1 thông báo khoá có prefix, không gửi thêm thông báo hết hạn");
        notifications[0].content.Should().Contain(expiryPrefix,
            "thông báo phải mang prefix hết hạn");
        result.LockNotifiedUserIds.Should().Contain(userId,
            "user đã được thông báo → worker biết để bỏ qua thông báo hết hạn riêng rẽ");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // W-04: ReduceTenant không gọi LockMonitor khi reduce thất bại (exception)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReduceTenant_DoesNotCallLockMonitor_WhenReduceFails()
    {
        var (db, tenantId, _) = SeedTenantWithAlloc(5 * GB);

        var lockMonitor = new Mock<IQuotaLockMonitor>();

        var handler = new ReduceTenantStorageQuotaCommandHandler(
            db, new QuotaAllocationService(db),
            Mock.Of<IStorageProviderAlertMonitor>(),
            lockMonitor.Object,
            NullLogger<ReduceTenantStorageQuotaCommandHandler>.Instance);

        // Yêu cầu giảm nhiều hơn có sẵn → BusinessRuleException
        var act = async () =>
            await handler.Handle(new ReduceTenantStorageQuotaCommand(tenantId, 100 * GB), CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        lockMonitor.Verify(m => m.ReevaluateAsync(It.IsAny<LockReevaluation>(), It.IsAny<CancellationToken>()),
            Times.Never(), "không được gọi LockMonitor khi reduce thất bại");
    }
}
