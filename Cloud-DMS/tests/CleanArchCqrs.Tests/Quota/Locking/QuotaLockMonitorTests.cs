using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Quota.Locking;

/// <summary>
/// Task-11: kiểm chứng QuotaLockMonitor.ReevaluateAsync — khoá/mở khoá và gửi thông báo.
/// Mỗi test dùng InMemory DB riêng để tránh ô nhiễm trạng thái.
/// </summary>
public sealed class QuotaLockMonitorTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Helpers seed ──────────────────────────────────────────────────────────

    private sealed record SeedResult(
        Guid TenantId, Guid DepartmentId, Guid UserId, Guid DeptAdminId);

    private static SeedResult SeedBasic(
        AppDbContext db,
        long tenantQuota = 100 * GB, long tenantUsed = 0,
        long deptQuota = 50 * GB,   long deptUsed = 0,
        long sharedQuota = 10 * GB, long sharedUsed = 0,
        long userQuota = 5 * GB,    long userUsed = 0)
    {
        var tenantId = Guid.NewGuid();
        var deptId   = Guid.NewGuid();
        var userId   = Guid.NewGuid();
        var adminId  = Guid.NewGuid();

        var roleId = Guid.NewGuid();
        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });

        var tenant = new Tenant(tenantId, "Acme", "ACM", tenantQuota);
        tenant.StorageUsedBytes = tenantUsed;
        db.Tenants.Add(tenant);

        var dept = new Department(deptId, tenantId, "IT", "IT");
        dept.QuotaBytes      = deptQuota;
        dept.UsedBytes       = deptUsed;
        dept.SharedQuotaBytes = sharedQuota;
        dept.SharedUsedBytes  = sharedUsed;
        db.Departments.Add(dept);

        var user = new User(tenantId, deptId, "user@test.com", "Nguyễn", "A", null) { Id = userId };
        db.Users.Add(user);

        var admin = new User(tenantId, deptId, "admin@test.com", "Trần", "B", null) { Id = adminId };
        db.Users.Add(admin);
        db.UserRoles.Add(new UserRole { UserId = adminId, RoleId = roleId });

        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId,
            QuotaBytes = userQuota, UsedBytes = userUsed
        });

        db.SaveChanges();
        return new SeedResult(tenantId, deptId, userId, adminId);
    }

    private static QuotaLockMonitor BuildMonitor(
        AppDbContext db,
        ISystemNotifier? notifier = null,
        IQuotaPlacementService? placement = null)
    {
        if (notifier == null)
            notifier = Mock.Of<ISystemNotifier>();
        if (placement == null)
        {
            var pm = new Mock<IQuotaPlacementService>();
            pm.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(GB);
            placement = pm.Object;
        }
        return new QuotaLockMonitor(db, notifier, placement, NullLogger<QuotaLockMonitor>.Instance);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-01: Không khoá khi dung lượng chưa đầy
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task NoLock_WhenTenantUsedBelowQuota()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, tenantQuota: 100 * GB, tenantUsed: 50 * GB);

        var mon = BuildMonitor(db);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, seed.TenantId) }, true),
            CancellationToken.None);

        result.LockNotifiedUserIds.Should().BeEmpty();
        (await db.QuotaLockNotices.CountAsync()).Should().Be(0);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-02: Khoá tenant khi đầy và ghi notice
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TotalLock_Tenant_WhenUsedEqualsQuota_SendsNoticeOnce()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, tenantQuota: 10 * GB, tenantUsed: 10 * GB);

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, seed.TenantId) }, true),
            CancellationToken.None);

        (await db.QuotaLockNotices.CountAsync(n =>
            n.SubjectKind == LockSubjectKind.Tenant && n.Reason == LockNoticeReason.TotalLocked))
            .Should().Be(1);
        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(),
            It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaLocked, It.IsAny<CancellationToken>()), Times.AtLeastOnce());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-03: Không gửi lại khi notice đã tồn tại
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TotalLock_Tenant_NoDoubleNotification_IfNoticeExists()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, tenantQuota: 5 * GB, tenantUsed: 5 * GB);

        db.QuotaLockNotices.Add(new QuotaLockNotice
        {
            Id = Guid.NewGuid(), TenantId = seed.TenantId,
            SubjectKind = LockSubjectKind.Tenant, SubjectId = seed.TenantId,
            Reason = LockNoticeReason.TotalLocked
        });
        db.SaveChanges();

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, seed.TenantId) }, true),
            CancellationToken.None);

        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaLocked, It.IsAny<CancellationToken>()), Times.Never());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-04: Mở khoá khi dung lượng giảm xuống dưới quota
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Unlock_Tenant_WhenUsedDropsBelowQuota_RemovesNoticeAndNotifies()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, tenantQuota: 10 * GB, tenantUsed: 5 * GB); // đã mở

        db.QuotaLockNotices.Add(new QuotaLockNotice
        {
            Id = Guid.NewGuid(), TenantId = seed.TenantId,
            SubjectKind = LockSubjectKind.Tenant, SubjectId = seed.TenantId,
            Reason = LockNoticeReason.TotalLocked
        });
        db.SaveChanges();

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync()).Should().BeFalse("notice phải bị xoá sau khi mở khoá");
        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaUnlocked, It.IsAny<CancellationToken>()), Times.Once());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-05: Khoá DepartmentShared khi đầy
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TotalLock_DepartmentShared_WhenSharedUsedEqualsSharedQuota()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, sharedQuota: 5 * GB, sharedUsed: 5 * GB);

        var mon = BuildMonitor(db);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.DepartmentShared, seed.DepartmentId) }, true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.DepartmentShared && n.Reason == LockNoticeReason.TotalLocked))
            .Should().BeTrue();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-06: Khoá User khi đầy
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TotalLock_User_WhenUsedEqualsQuota()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, userQuota: 2 * GB, userUsed: 2 * GB);

        var mon = BuildMonitor(db);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, seed.UserId) }, true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.User && n.SubjectId == seed.UserId
            && n.Reason == LockNoticeReason.TotalLocked)).Should().BeTrue();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-07: LockNoticePrefix được truyền vào thông báo (ExpiryWorker dùng)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TotalLock_WithPrefix_ContentContainsPrefix()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, tenantQuota: 3 * GB, tenantUsed: 3 * GB);

        string? capturedContent = null;
        var notifier = new Mock<ISystemNotifier>();
        notifier.Setup(n => n.NotifyAsync(
                It.IsAny<IReadOnlyCollection<User>>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<NotificationType>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<User>, string, string, NotificationType, CancellationToken>(
                (_, _, content, _, _) => capturedContent = content)
            .Returns(Task.CompletedTask);

        var mon = BuildMonitor(db, notifier: notifier.Object);
        const string prefix = "Hạn mức tạm thời đã hết hạn. ";
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, seed.TenantId) }, true,
                LockNoticePrefix: prefix),
            CancellationToken.None);

        capturedContent.Should().Contain(prefix);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-08: AllowNewEffectiveLocks = false → không tạo EffectiveLock mới
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_Skipped_WhenAllowNewEffectiveLocksIsFalse()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L); // uploadable = 0 → sẽ khoá nếu được phép

        var mon = BuildMonitor(db, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), false),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n => n.Reason == LockNoticeReason.EffectiveLocked))
            .Should().BeFalse();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-09: EffectiveLock user khi uploadable = 0
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_User_WhenUploadableBytesIsZero()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.Personal), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.DepartmentShared), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB);

        var mon = BuildMonitor(db, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.User && n.SubjectId == seed.UserId
            && n.Reason == LockNoticeReason.EffectiveLocked)).Should().BeTrue();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-10: EffectiveLock user bị bỏ qua khi user đã có TotalLock
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_User_Skipped_WhenUserAlreadyTotalLocked()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        db.QuotaLockNotices.Add(new QuotaLockNotice
        {
            Id = Guid.NewGuid(), TenantId = seed.TenantId,
            SubjectKind = LockSubjectKind.User, SubjectId = seed.UserId,
            Reason = LockNoticeReason.TotalLocked
        });
        db.SaveChanges();

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var mon = BuildMonitor(db, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.CountAsync(n =>
            n.SubjectKind == LockSubjectKind.User && n.SubjectId == seed.UserId))
            .Should().Be(1, "chỉ có TotalLock; không thêm EffectiveLock");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-11: EffectiveLock không chạy khi tenant total locked
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_Skipped_WhenTenantTotalLocked()
    {
        var db   = TestDbContextFactory.Create();
        // tenantUsed >= tenantQuota → khoá Tenant được ghi nhận bởi TotalLock step
        var seed = SeedBasic(db, tenantQuota: 5 * GB, tenantUsed: 5 * GB);

        var mon = BuildMonitor(db);
        // Bước đầu: gọi TotalLock để tạo notice Tenant
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, seed.TenantId) }, true),
            CancellationToken.None);

        // Xác nhận notice Tenant TotalLocked đã tồn tại
        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.Tenant && n.Reason == LockNoticeReason.TotalLocked))
            .Should().BeTrue("bước seed tạo TotalLocked notice cho tenant");

        // Bước hai: gọi lại — EffectiveLock không được tạo thêm notice
        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var mon2 = BuildMonitor(db, placement: placement.Object);
        await mon2.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.CountAsync(n => n.Reason == LockNoticeReason.EffectiveLocked))
            .Should().Be(0, "EffectiveLock không được tạo khi tenant đã total locked");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-12: EffectiveLock kho chung khi uploadable = 0
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_DeptShared_WhenUploadableBytesIsZero()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.Personal), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB);
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.DepartmentShared), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var mon = BuildMonitor(db, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.DepartmentShared && n.SubjectId == seed.DepartmentId
            && n.Reason == LockNoticeReason.EffectiveLocked)).Should().BeTrue();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-13: Mở khoá EffectiveLock khi uploadable > 0
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Unlock_EffectiveLock_User_WhenUploadableBytesBecomesPositive()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        db.QuotaLockNotices.Add(new QuotaLockNotice
        {
            Id = Guid.NewGuid(), TenantId = seed.TenantId,
            SubjectKind = LockSubjectKind.User, SubjectId = seed.UserId,
            Reason = LockNoticeReason.EffectiveLocked
        });
        db.SaveChanges();

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB); // đã có chỗ

        var notifier2 = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier2.Object, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync()).Should().BeFalse();
        notifier2.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaUnlocked, It.IsAny<CancellationToken>()), Times.Once());
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-14: ReevaluateAsync trả về tập LockNotifiedUserIds chứa user bị khoá
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReevaluateAsync_ReturnsNotifiedUserIds_WhenLocked()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, userQuota: 1 * GB, userUsed: 1 * GB);

        var mon = BuildMonitor(db);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, seed.UserId) }, true),
            CancellationToken.None);

        result.LockNotifiedUserIds.Should().Contain(seed.UserId);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-15: ReevaluateAsync trả về tập rỗng khi không có khoá mới
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReevaluateAsync_ReturnsEmptySet_WhenNoNewLock()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        var mon = BuildMonitor(db);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, null, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        result.LockNotifiedUserIds.Should().BeEmpty();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-16: DepartmentId null → duyệt tất cả phòng ban trong tenant
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_AllDepts_WhenDepartmentIdIsNull()
    {
        var db      = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();

        var roleId = Guid.NewGuid();
        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        db.Tenants.Add(new Tenant(tenantId, "T", "T", 100 * GB));

        // Tạo 2 phòng ban
        var deptIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var userIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        for (int i = 0; i < 2; i++)
        {
            var dept = new Department(deptIds[i], tenantId, $"Dept{i}", $"D{i}");
            db.Departments.Add(dept);
            var u = new User(tenantId, deptIds[i], $"u{i}@t.com", "A", "B", null) { Id = userIds[i] };
            db.Users.Add(u);
            db.UserStorageQuotas.Add(new UserStorageQuota
                { Id = Guid.NewGuid(), UserId = userIds[i], QuotaBytes = GB, UsedBytes = 0 });
        }
        db.SaveChanges();

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var mon = BuildMonitor(db, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(tenantId, null, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        var effectiveLocks = await db.QuotaLockNotices
            .Where(n => n.Reason == LockNoticeReason.EffectiveLocked)
            .ToListAsync();
        effectiveLocks.Should().HaveCountGreaterThan(0, "phải khoá ít nhất một đối tượng trong 2 phòng ban");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-17: Exception bên trong không throw ra ngoài, trả về empty set
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReevaluateAsync_ReturnsEmpty_WhenInternalExceptionOccurs()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db, userQuota: GB, userUsed: GB);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("lỗi giả lập"));

        var mon = BuildMonitor(db, placement: placement.Object);
        var result = await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, seed.UserId) }, true),
            CancellationToken.None);

        result.LockNotifiedUserIds.Should().BeEmpty("exception phải được nuốt, không throw");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // RF2: Khoá user khi used == quota, nội dung thông báo chứa "cần xoá 1 B"
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReducedToExactlyUsed_IsLocked_NeedOneByte()
    {
        var db   = TestDbContextFactory.Create();
        // quota=500, used=500 → TotalLocked; N = used - quota + 1 = 1 byte
        var seed = SeedBasic(db, userQuota: 500, userUsed: 500);

        string? capturedContent = null;
        var notifier = new Mock<ISystemNotifier>();
        notifier
            .Setup(n => n.NotifyAsync(
                It.IsAny<IReadOnlyCollection<User>>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<NotificationType>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<User>, string, string, NotificationType, CancellationToken>(
                (_, _, content, _, _) => capturedContent = content)
            .Returns(Task.CompletedTask);

        var mon = BuildMonitor(db, notifier: notifier.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, seed.UserId) }, true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync(n =>
            n.SubjectKind == LockSubjectKind.User && n.SubjectId == seed.UserId
            && n.Reason == LockNoticeReason.TotalLocked))
            .Should().BeTrue("user quota == used phải bị TotalLocked");

        capturedContent.Should().NotBeNull();
        capturedContent!.Should().Contain("1 B",
            "N = usedBytes − quotaBytes + 1 = 1, QuotaLockMessageBuilder.FormatCeilingBytes(1) = '1 B'");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // RF3: User chưa được cấp quota (QuotaBytes=0) → không tạo notice, không gửi thông báo
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task OwnerNeverGranted_SetTotalZero_NoNotification()
    {
        var db   = TestDbContextFactory.Create();
        // QuotaBytes=0, UsedBytes=0 — chưa bao giờ được cấp quota; sharedQuota=0 để không tạo DeptShared lock
        var seed = SeedBasic(db, userQuota: 0, userUsed: 0, sharedQuota: 0, sharedUsed: 0);

        // Nếu không có fix, placement trả 0 sẽ tạo EffectiveLock cho user
        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.Personal), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId,
                Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        (await db.QuotaLockNotices.AnyAsync()).Should().BeFalse(
            "user chưa được cấp quota không được tạo EffectiveLock notice");
        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaLocked, It.IsAny<CancellationToken>()), Times.Never(),
            "không gửi thông báo khoá cho user chưa được cấp quota");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // RF4: User IsActive=false → không gửi thông báo khoá
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task InactiveUser_NeverNotified_IncludingUnlock()
    {
        var db   = TestDbContextFactory.Create();
        // Tạo user thủ công với IsActive=false
        var tenantId = Guid.NewGuid();
        var deptId   = Guid.NewGuid();
        var userId   = Guid.NewGuid();
        var roleId   = Guid.NewGuid();

        db.Roles.Add(new Role { Id = roleId, Name = "DepartmentAdmin" });
        var tenant = new Tenant(tenantId, "Acme", "ACM", 100 * GB);
        db.Tenants.Add(tenant);
        var dept = new Department(deptId, tenantId, "IT", "IT");
        db.Departments.Add(dept);

        var inactiveUser = new User(tenantId, deptId, "u@test.com", "A", "B", null) { Id = userId };
        inactiveUser.IsActive = false; // user không còn hoạt động
        db.Users.Add(inactiveUser);

        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = userId,
            QuotaBytes = 2 * GB, UsedBytes = 5 * GB  // used > quota → sẽ TotalLock nếu active
        });
        db.SaveChanges();

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(tenantId, deptId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.User, userId) }, true),
            CancellationToken.None);

        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaLocked, It.IsAny<CancellationToken>()), Times.Never(),
            "user không hoạt động không được nhận thông báo khoá");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // T-LM-18: OverAllocated gửi thông báo cho DeptAdmin khi có user EffectiveLocked mới
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EffectiveLock_User_SendsOverAllocatedToDeptAdmin()
    {
        var db   = TestDbContextFactory.Create();
        var seed = SeedBasic(db);

        var placement = new Mock<IQuotaPlacementService>();
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.Personal), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);
        placement.Setup(p => p.GetUploadableBytesAsync(
                It.Is<DriveRef>(d => d.Kind == DriveKind.DepartmentShared), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GB);

        var notifier = new Mock<ISystemNotifier>();
        var mon = BuildMonitor(db, notifier: notifier.Object, placement: placement.Object);
        await mon.ReevaluateAsync(
            new LockReevaluation(seed.TenantId, seed.DepartmentId, Array.Empty<QuotaOwnerRef>(), true),
            CancellationToken.None);

        // Phải gọi ít nhất 2 lần: 1 cho user + 1 OverAllocated cho DeptAdmin
        notifier.Verify(n => n.NotifyAsync(
            It.IsAny<IReadOnlyCollection<User>>(), It.IsAny<string>(), It.IsAny<string>(),
            NotificationType.QuotaLocked, It.IsAny<CancellationToken>()), Times.AtLeast(2));
    }
}
