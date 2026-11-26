using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Quota.Locking;

/// <summary>
/// Triển khai <see cref="IQuotaLockMonitor"/>. Đăng ký scoped.
/// </summary>
public sealed class QuotaLockMonitor : IQuotaLockMonitor
{
    private readonly IApplicationDbContext _db;
    private readonly ISystemNotifier _notifier;
    private readonly IQuotaPlacementService _placement;
    private readonly ILogger<QuotaLockMonitor> _logger;

    public QuotaLockMonitor(
        IApplicationDbContext db,
        ISystemNotifier notifier,
        IQuotaPlacementService placement,
        ILogger<QuotaLockMonitor> logger)
    {
        _db = db;
        _notifier = notifier;
        _placement = placement;
        _logger = logger;
    }

    public async Task<LockReevaluationResult> ReevaluateAsync(LockReevaluation request, CancellationToken ct)
    {
        var notifiedUsers = new HashSet<Guid>();
        try
        {
            await UnlockAsync(request.TenantId, ct);
            await TotalLockAsync(request, notifiedUsers, ct);
            if (request.AllowNewEffectiveLocks)
                await EffectiveLockAsync(request, notifiedUsers, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "QuotaLockMonitor.ReevaluateAsync thất bại TenantId={TenantId}.", request.TenantId);
            return new LockReevaluationResult(new HashSet<Guid>());
        }
        return new LockReevaluationResult(notifiedUsers);
    }

    // ── Bước 1: Mở khoá ──────────────────────────────────────────────────────

    private async Task UnlockAsync(Guid tenantId, CancellationToken ct)
    {
        var notices = await _db.QuotaLockNotices
            .Where(n => n.TenantId == tenantId &&
                        (n.Reason == LockNoticeReason.TotalLocked || n.Reason == LockNoticeReason.EffectiveLocked))
            .ToListAsync(ct);

        foreach (var notice in notices)
        {
            bool stillLocked = await IsStillLockedAsync(notice, tenantId, ct);
            if (stillLocked) continue;

            _db.QuotaLockNotices.Remove(notice);
            await _db.SaveChangesAsync(ct);

            var recipients = await GetRecipientsAsync(notice.SubjectKind, notice.SubjectId, tenantId, ct);
            if (recipients.Count == 0) continue;

            var (subjectName, quota, used) = await ReadSubjectInfoAsync(notice.SubjectKind, notice.SubjectId, ct);
            var input = new LockMessageInput(notice.SubjectKind, notice.Reason, subjectName, quota, used);
            var (title, content) = QuotaLockMessageBuilder.Unlocked(input);
            await _notifier.NotifyAsync(recipients, title, content, NotificationType.QuotaUnlocked, ct);
        }
    }

    private async Task<bool> IsStillLockedAsync(QuotaLockNotice notice, Guid tenantId, CancellationToken ct)
    {
        if (notice.Reason == LockNoticeReason.TotalLocked)
            return await IsTotalLockedBySubjectAsync(notice.SubjectKind, notice.SubjectId, ct);

        if (notice.Reason == LockNoticeReason.EffectiveLocked)
        {
            DriveRef drive;
            if (notice.SubjectKind == LockSubjectKind.User)
            {
                var user = await _db.Users.AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == notice.SubjectId, ct);
                if (user == null) return false;
                drive = new DriveRef(DriveKind.Personal, notice.SubjectId, tenantId, user.DepartmentId);
            }
            else
            {
                drive = new DriveRef(DriveKind.DepartmentShared, notice.SubjectId, tenantId, notice.SubjectId);
            }
            long uploadable = await _placement.GetUploadableBytesAsync(drive, ct);
            return uploadable == 0;
        }

        return false;
    }

    private async Task<bool> IsTotalLockedBySubjectAsync(LockSubjectKind kind, Guid subjectId, CancellationToken ct) =>
        kind switch
        {
            LockSubjectKind.Tenant => await _db.Tenants
                .Where(t => t.Id == subjectId)
                .Select(t => (bool?)(t.StorageUsedBytes >= t.StorageQuotaBytes && t.StorageUsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            LockSubjectKind.Department => await _db.Departments
                .Where(d => d.Id == subjectId)
                .Select(d => (bool?)(d.UsedBytes >= d.QuotaBytes && d.UsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            LockSubjectKind.DepartmentShared => await _db.Departments
                .Where(d => d.Id == subjectId)
                .Select(d => (bool?)(d.SharedUsedBytes >= d.SharedQuotaBytes && d.SharedUsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            LockSubjectKind.User => await _db.UserStorageQuotas
                .Where(q => q.UserId == subjectId)
                .Select(q => (bool?)(q.UsedBytes >= q.QuotaBytes && q.UsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            _ => false
        };

    // ── Bước 2: Khoá theo tổng ───────────────────────────────────────────────

    private async Task TotalLockAsync(LockReevaluation request, HashSet<Guid> notifiedUsers, CancellationToken ct)
    {
        foreach (var candidate in request.NewLockCandidates)
        {
            var subjectKind = ToSubjectKind(candidate.Kind);
            bool locked = await IsTotalLockedByKindAsync(candidate.Kind, candidate.OwnerId, ct);
            if (!locked) continue;

            bool hasNotice = await _db.QuotaLockNotices.AnyAsync(
                n => n.SubjectKind == subjectKind && n.SubjectId == candidate.OwnerId
                     && n.Reason == LockNoticeReason.TotalLocked, ct);
            if (hasNotice) continue;

            var notice = new QuotaLockNotice
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                SubjectKind = subjectKind,
                SubjectId = candidate.OwnerId,
                Reason = LockNoticeReason.TotalLocked
            };
            _db.QuotaLockNotices.Add(notice);

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                continue;
            }

            var recipients = await GetRecipientsAsync(subjectKind, candidate.OwnerId, request.TenantId, ct);
            if (recipients.Count == 0) continue;

            var (subjectName, quota, used) = await ReadSubjectInfoForKindAsync(candidate.Kind, candidate.OwnerId, ct);
            var input = new LockMessageInput(subjectKind, LockNoticeReason.TotalLocked, subjectName, quota, used, request.LockNoticePrefix);
            var (title, content) = QuotaLockMessageBuilder.Locked(input);
            await _notifier.NotifyAsync(recipients, title, content, NotificationType.QuotaLocked, ct);

            foreach (var user in recipients)
                notifiedUsers.Add(user.Id);
        }
    }

    private async Task<bool> IsTotalLockedByKindAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct) =>
        kind switch
        {
            QuotaOwnerKind.Tenant => await _db.Tenants
                .Where(t => t.Id == ownerId)
                .Select(t => (bool?)(t.StorageUsedBytes >= t.StorageQuotaBytes && t.StorageUsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            QuotaOwnerKind.Department => await _db.Departments
                .Where(d => d.Id == ownerId)
                .Select(d => (bool?)(d.UsedBytes >= d.QuotaBytes && d.UsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            QuotaOwnerKind.DepartmentShared => await _db.Departments
                .Where(d => d.Id == ownerId)
                .Select(d => (bool?)(d.SharedUsedBytes >= d.SharedQuotaBytes && d.SharedUsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            QuotaOwnerKind.User => await _db.UserStorageQuotas
                .Where(q => q.UserId == ownerId)
                .Select(q => (bool?)(q.UsedBytes >= q.QuotaBytes && q.UsedBytes > 0))
                .FirstOrDefaultAsync(ct) ?? false,

            _ => false
        };

    // ── Bước 3: Khoá thực tế ─────────────────────────────────────────────────

    private async Task EffectiveLockAsync(LockReevaluation request, HashSet<Guid> notifiedUsers, CancellationToken ct)
    {
        // Kiểm tra tenant total lock trước
        bool tenantTotalLocked = await _db.QuotaLockNotices.AnyAsync(
            n => n.SubjectKind == LockSubjectKind.Tenant && n.SubjectId == request.TenantId
                 && n.Reason == LockNoticeReason.TotalLocked, ct);
        if (tenantTotalLocked) return;

        // Xác định phạm vi phòng ban
        List<Department> depts;
        if (request.DepartmentId.HasValue)
        {
            var dept = await _db.Departments
                .FirstOrDefaultAsync(d => d.Id == request.DepartmentId.Value, ct);
            depts = dept != null ? new List<Department> { dept } : new List<Department>();
        }
        else
        {
            depts = await _db.Departments
                .Where(d => d.TenantId == request.TenantId && d.IsActive)
                .ToListAsync(ct);
        }

        foreach (var dept in depts)
        {
            bool deptTotalLocked = await _db.QuotaLockNotices.AnyAsync(
                n => n.SubjectKind == LockSubjectKind.Department && n.SubjectId == dept.Id
                     && n.Reason == LockNoticeReason.TotalLocked, ct);

            var newlyLockedUserNames = new List<string>();

            // Kiểm tra Drive cá nhân của từng user trong phòng
            if (!deptTotalLocked)
            {
                var activeUsers = await _db.Users
                    .Where(u => u.DepartmentId == dept.Id && u.IsActive && u.TenantId == request.TenantId)
                    .ToListAsync(ct);

                foreach (var user in activeUsers)
                {
                    bool userTotalLocked = await _db.QuotaLockNotices.AnyAsync(
                        n => n.SubjectKind == LockSubjectKind.User && n.SubjectId == user.Id
                             && n.Reason == LockNoticeReason.TotalLocked, ct);
                    if (userTotalLocked) continue;

                    bool hasEffLock = await _db.QuotaLockNotices.AnyAsync(
                        n => n.SubjectKind == LockSubjectKind.User && n.SubjectId == user.Id
                             && n.Reason == LockNoticeReason.EffectiveLocked, ct);
                    if (hasEffLock) continue;

                    // Bỏ qua user chưa bao giờ được cấp quota (QuotaBytes == 0) —
                    // tránh thông báo "đầy" giả cho những tài khoản chưa được phân bổ.
                    var userQuotaBytes = await _db.UserStorageQuotas
                        .Where(q => q.UserId == user.Id)
                        .Select(q => (long?)q.QuotaBytes)
                        .FirstOrDefaultAsync(ct);
                    if (userQuotaBytes is null || userQuotaBytes.Value == 0) continue;

                    var driveRef = new DriveRef(DriveKind.Personal, user.Id, request.TenantId, dept.Id);
                    long uploadable = await _placement.GetUploadableBytesAsync(driveRef, ct);
                    if (uploadable > 0) continue;

                    var effNotice = new QuotaLockNotice
                    {
                        Id = Guid.NewGuid(),
                        TenantId = request.TenantId,
                        SubjectKind = LockSubjectKind.User,
                        SubjectId = user.Id,
                        Reason = LockNoticeReason.EffectiveLocked
                    };
                    _db.QuotaLockNotices.Add(effNotice);
                    try { await _db.SaveChangesAsync(ct); }
                    catch (DbUpdateException) { _db.ChangeTracker.Clear(); continue; }

                    var effInput = new LockMessageInput(LockSubjectKind.User, LockNoticeReason.EffectiveLocked, "", 0, 0);
                    var (effTitle, effContent) = QuotaLockMessageBuilder.Locked(effInput);
                    await _notifier.NotifyAsync(new[] { user }, effTitle, effContent, NotificationType.QuotaLocked, ct);
                    notifiedUsers.Add(user.Id);
                    newlyLockedUserNames.Add(user.FullName);
                }
            }

            // Kiểm tra Kho chung
            bool sharedTotalLocked = await _db.QuotaLockNotices.AnyAsync(
                n => n.SubjectKind == LockSubjectKind.DepartmentShared && n.SubjectId == dept.Id
                     && n.Reason == LockNoticeReason.TotalLocked, ct);

            if (!deptTotalLocked && !sharedTotalLocked)
            {
                bool hasSharedEffLock = await _db.QuotaLockNotices.AnyAsync(
                    n => n.SubjectKind == LockSubjectKind.DepartmentShared && n.SubjectId == dept.Id
                         && n.Reason == LockNoticeReason.EffectiveLocked, ct);

                if (!hasSharedEffLock && dept.SharedQuotaBytes > 0)
                {
                    var sharedDriveRef = new DriveRef(DriveKind.DepartmentShared, dept.Id, request.TenantId, dept.Id);
                    long sharedUploadable = await _placement.GetUploadableBytesAsync(sharedDriveRef, ct);

                    if (sharedUploadable == 0)
                    {
                        var sharedNotice = new QuotaLockNotice
                        {
                            Id = Guid.NewGuid(),
                            TenantId = request.TenantId,
                            SubjectKind = LockSubjectKind.DepartmentShared,
                            SubjectId = dept.Id,
                            Reason = LockNoticeReason.EffectiveLocked
                        };
                        _db.QuotaLockNotices.Add(sharedNotice);
                        bool savedShared;
                        try { await _db.SaveChangesAsync(ct); savedShared = true; }
                        catch (DbUpdateException) { _db.ChangeTracker.Clear(); savedShared = false; }

                        if (savedShared)
                        {
                            var deptAdmins = await GetDeptAdminsAsync(dept.Id, ct);
                            if (deptAdmins.Count > 0)
                            {
                                var sharedInput = new LockMessageInput(LockSubjectKind.DepartmentShared, LockNoticeReason.EffectiveLocked, dept.Name, 0, 0);
                                var (sTitle, sContent) = QuotaLockMessageBuilder.Locked(sharedInput);
                                await _notifier.NotifyAsync(deptAdmins, sTitle, sContent, NotificationType.QuotaLocked, ct);
                                foreach (var a in deptAdmins) notifiedUsers.Add(a.Id);
                            }
                        }
                    }
                }
            }

            // Gửi một OverAllocated cho phòng nếu có ít nhất một user bị khoá thực tế mới
            if (newlyLockedUserNames.Count > 0)
            {
                var deptAdminsForOver = await GetDeptAdminsAsync(dept.Id, ct);
                if (deptAdminsForOver.Count > 0)
                {
                    var (overTitle, overContent) = QuotaLockMessageBuilder.OverAllocated(dept.Name, newlyLockedUserNames);
                    await _notifier.NotifyAsync(deptAdminsForOver, overTitle, overContent, NotificationType.QuotaLocked, ct);
                }
            }
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private async Task<IReadOnlyList<User>> GetRecipientsAsync(
        LockSubjectKind kind, Guid subjectId, Guid tenantId, CancellationToken ct)
    {
        switch (kind)
        {
            case LockSubjectKind.User:
                return await _db.Users
                    .Where(u => u.Id == subjectId && u.IsActive)
                    .ToListAsync(ct);

            case LockSubjectKind.DepartmentShared:
                return await GetDeptAdminsAsync(subjectId, ct);

            case LockSubjectKind.Department:
                return await _db.Users
                    .Where(u => u.DepartmentId == subjectId && u.IsActive)
                    .ToListAsync(ct);

            case LockSubjectKind.Tenant:
                return await _db.Users
                    .Where(u => u.TenantId == tenantId && u.IsActive)
                    .ToListAsync(ct);

            default:
                return Array.Empty<User>();
        }
    }

    private async Task<IReadOnlyList<User>> GetDeptAdminsAsync(Guid deptId, CancellationToken ct) =>
        await _db.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .Where(u => u.DepartmentId == deptId && u.IsActive
                        && u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"))
            .ToListAsync(ct);

    private async Task<(string name, long quota, long used)> ReadSubjectInfoAsync(
        LockSubjectKind kind, Guid subjectId, CancellationToken ct)
    {
        switch (kind)
        {
            case LockSubjectKind.Tenant:
            {
                var row = await _db.Tenants.Where(t => t.Id == subjectId)
                    .Select(t => new { t.Name, t.StorageQuotaBytes, t.StorageUsedBytes })
                    .FirstOrDefaultAsync(ct);
                return row != null ? (row.Name, row.StorageQuotaBytes, row.StorageUsedBytes) : ("", 0L, 0L);
            }
            case LockSubjectKind.Department:
            {
                var row = await _db.Departments.Where(d => d.Id == subjectId)
                    .Select(d => new { d.Name, d.QuotaBytes, d.UsedBytes })
                    .FirstOrDefaultAsync(ct);
                return row != null ? (row.Name, row.QuotaBytes, row.UsedBytes) : ("", 0L, 0L);
            }
            case LockSubjectKind.DepartmentShared:
            {
                var row = await _db.Departments.Where(d => d.Id == subjectId)
                    .Select(d => new { d.Name, d.SharedQuotaBytes, d.SharedUsedBytes })
                    .FirstOrDefaultAsync(ct);
                return row != null ? (row.Name, row.SharedQuotaBytes, row.SharedUsedBytes) : ("", 0L, 0L);
            }
            case LockSubjectKind.User:
            {
                var row = await _db.UserStorageQuotas.Where(q => q.UserId == subjectId)
                    .Select(q => new { q.QuotaBytes, q.UsedBytes })
                    .FirstOrDefaultAsync(ct);
                return row != null ? ("", row.QuotaBytes, row.UsedBytes) : ("", 0L, 0L);
            }
            default:
                return ("", 0L, 0L);
        }
    }

    private Task<(string name, long quota, long used)> ReadSubjectInfoForKindAsync(
        QuotaOwnerKind kind, Guid ownerId, CancellationToken ct) =>
        ReadSubjectInfoAsync(ToSubjectKind(kind), ownerId, ct);

    private static LockSubjectKind ToSubjectKind(QuotaOwnerKind kind) => kind switch
    {
        QuotaOwnerKind.Tenant => LockSubjectKind.Tenant,
        QuotaOwnerKind.Department => LockSubjectKind.Department,
        QuotaOwnerKind.DepartmentShared => LockSubjectKind.DepartmentShared,
        QuotaOwnerKind.User => LockSubjectKind.User,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
