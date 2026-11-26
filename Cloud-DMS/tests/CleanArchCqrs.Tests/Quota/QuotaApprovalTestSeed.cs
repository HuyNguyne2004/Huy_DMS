using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// Dữ liệu mẫu cho test duyệt quota: SystemAdmin → TenantAdmin → DepartmentAdmin → Employee
/// (người duyệt xác định theo cơ cấu tổ chức), cùng file trong phạm vi tenant/phòng ban để kiểm công thức Q-6.
/// </summary>
public sealed class QuotaApprovalTestSeed
{
    public const long GB = 1024L * 1024 * 1024;

    public Guid TenantId { get; } = Guid.NewGuid();
    public Guid DepartmentId { get; } = Guid.NewGuid();
    public Guid OtherDepartmentId { get; } = Guid.NewGuid();

    public Guid SystemAdminId { get; } = Guid.NewGuid();
    public Guid TenantAdminId { get; } = Guid.NewGuid();
    public Guid DepartmentAdminId { get; } = Guid.NewGuid();
    public Guid EmployeeId { get; } = Guid.NewGuid();

    /// <summary>DepartmentAdmin của phòng HR (OtherDepartmentId), cùng tenant.</summary>
    public Guid OtherDepartmentAdminId { get; } = Guid.NewGuid();
    /// <summary>Employee của phòng HR (OtherDepartmentId), cùng tenant.</summary>
    public Guid OtherEmployeeId { get; } = Guid.NewGuid();

    /// <summary>Một tenant khác hoàn toàn, có TenantAdmin và một phòng ban có DepartmentAdmin.</summary>
    public Guid OtherTenantId { get; } = Guid.NewGuid();
    public Guid OtherTenantAdminId { get; } = Guid.NewGuid();
    public Guid OtherTenantDepartmentId { get; } = Guid.NewGuid();
    public Guid OtherTenantDepartmentAdminId { get; } = Guid.NewGuid();

    /// <summary>ID nhà cung cấp lưu trữ mặc định được seed.</summary>
    public Guid StorageProviderId { get; } = Guid.NewGuid();

    public const long TenantQuota = 100 * GB;
    public const long DepartmentQuota = 20 * GB;
    public const long EmployeeQuota = 1 * GB;

    /// <summary>
    /// Quota còn lại kỳ vọng của DepartmentAdmin theo cách tính mới (Task 4):
    /// QuotaAllocation của Department IT: GrantedBytes=20 GB, AllocatedToChildrenBytes=8 GB → 12 GB.
    /// </summary>
    public const long ExpectedDepartmentAdminRemaining = 12 * GB;

    /// <summary>
    /// Quota còn lại kỳ vọng của TenantAdmin theo cách tính mới (Task 4):
    /// QuotaAllocation của Tenant: GrantedBytes=100 GB, AllocatedToChildrenBytes=18 GB → 82 GB.
    /// </summary>
    public const long ExpectedTenantAdminRemaining = 82 * GB;

    public static void Seed(AppDbContext context, QuotaApprovalTestSeed s)
    {
        var roles = new Dictionary<string, Role>();
        foreach (var name in new[]
                 {
                     QuotaAccountRoles.SystemAdmin, QuotaAccountRoles.TenantAdmin,
                     QuotaAccountRoles.DepartmentAdmin, QuotaAccountRoles.Employee
                 })
        {
            var role = new Role(Guid.NewGuid(), name, null);
            roles[name] = role;
            context.Roles.Add(role);
        }

        // StorageProvider dùng để seed QuotaAllocation (Task 4).
        context.StorageProviders.Add(new StorageProvider
        {
            Id = s.StorageProviderId,
            Name = "Test Provider",
            Type = StorageProviderType.Local,
            ConfigEncrypted = "{}",
            TotalCapacityBytes = 10_000 * GB,
            UsedCapacityBytes = 0,
            IsActive = true,
            Status = "Connected",
            CreatedAt = DateTime.UtcNow
        });

        // T-45: các test dùng seed này không kiểm tra feature flag, bật sẵn để không bị chặn.
        context.Tenants.Add(new Tenant(s.TenantId, "Tenant", "T-" + s.TenantId.ToString("N")[..6], TenantQuota)
        {
            QuotaRequestFeatureEnabled = true
        });
        context.Departments.Add(new Department(s.DepartmentId, s.TenantId, "Phòng IT", "IT") { QuotaBytes = DepartmentQuota });
        context.Departments.Add(new Department(s.OtherDepartmentId, s.TenantId, "Phòng HR", "HR") { QuotaBytes = DepartmentQuota });

        AddUser(context, roles, s.SystemAdminId, null, null, QuotaAccountRoles.SystemAdmin, null);
        AddUser(context, roles, s.TenantAdminId, s.TenantId, null, QuotaAccountRoles.TenantAdmin, s.SystemAdminId);
        AddUser(context, roles, s.DepartmentAdminId, s.TenantId, s.DepartmentId, QuotaAccountRoles.DepartmentAdmin, s.TenantAdminId);
        AddUser(context, roles, s.EmployeeId, s.TenantId, s.DepartmentId, QuotaAccountRoles.Employee, s.DepartmentAdminId);
        AddUser(context, roles, s.OtherDepartmentAdminId, s.TenantId, s.OtherDepartmentId, QuotaAccountRoles.DepartmentAdmin, s.TenantAdminId);
        AddUser(context, roles, s.OtherEmployeeId, s.TenantId, s.OtherDepartmentId, QuotaAccountRoles.Employee, s.OtherDepartmentAdminId);

        // Tenant khác: chỉ thêm dữ liệu tổ chức, không có QuotaAllocation/file.
        context.Tenants.Add(new Tenant(s.OtherTenantId, "Other Tenant", "O-" + s.OtherTenantId.ToString("N")[..6], TenantQuota)
        {
            QuotaRequestFeatureEnabled = true
        });
        context.Departments.Add(new Department(s.OtherTenantDepartmentId, s.OtherTenantId, "Phòng Khác", "OT") { QuotaBytes = DepartmentQuota });
        AddUser(context, roles, s.OtherTenantAdminId, s.OtherTenantId, null, QuotaAccountRoles.TenantAdmin, s.SystemAdminId);
        AddUser(context, roles, s.OtherTenantDepartmentAdminId, s.OtherTenantId, s.OtherTenantDepartmentId,
            QuotaAccountRoles.DepartmentAdmin, s.OtherTenantAdminId);

        context.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = s.EmployeeId,
            DepartmentId = s.DepartmentId,
            QuotaBytes = EmployeeQuota
        });

        // QuotaAllocation rows (Task 4): dùng cho ApproverRemainingQuotaCalculator và GrantAsync.
        // Tenant IT: GrantedBytes=100 GB, AllocatedToChildrenBytes=18 GB → TenantAdmin remaining = 82 GB.
        var tenantAllocId = Guid.NewGuid();
        context.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = tenantAllocId,
            TenantId = s.TenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = s.TenantId,
            StorageProviderId = s.StorageProviderId,
            ParentAllocationId = null,
            RootAllocationId = tenantAllocId,
            GrantedBytes = TenantQuota,           // 100 GB
            AllocatedToChildrenBytes = 18 * GB,   // 100−18 = 82 GB còn lại cho TenantAdmin
            UsedBytes = 0,
            Version = 0,
            CreatedAt = DateTime.UtcNow
        });

        // Department IT: GrantedBytes=20 GB, AllocatedToChildrenBytes=8 GB → DeptAdmin remaining = 12 GB.
        var deptAllocId = Guid.NewGuid();
        context.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = deptAllocId,
            TenantId = s.TenantId,
            OwnerKind = QuotaOwnerKind.Department,
            OwnerId = s.DepartmentId,
            StorageProviderId = s.StorageProviderId,
            ParentAllocationId = tenantAllocId,
            RootAllocationId = tenantAllocId,
            GrantedBytes = DepartmentQuota,       // 20 GB
            AllocatedToChildrenBytes = 8 * GB,    // 20−8 = 12 GB còn lại cho DeptAdmin
            UsedBytes = 0,
            Version = 0,
            CreatedAt = DateTime.UtcNow
        });

        // Employee (User): GrantedBytes=1 GB — phản ánh EmployeeQuota ban đầu trong QuotaAllocation.
        // Cần thiết để GrantAsync(User) tính đúng oldTotal khi cấp thêm quota.
        context.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = s.TenantId,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = s.EmployeeId,
            StorageProviderId = s.StorageProviderId,
            ParentAllocationId = deptAllocId,
            RootAllocationId = tenantAllocId,
            GrantedBytes = EmployeeQuota,         // 1 GB
            AllocatedToChildrenBytes = 0,
            UsedBytes = 0,
            Version = 0,
            CreatedAt = DateTime.UtcNow
        });

        // Phòng ban IT
        AddFile(context, s.TenantId, s.DepartmentId, s.DepartmentId, 5 * GB, false, FileLifecycle.Active);
        AddFile(context, s.TenantId, s.DepartmentId, null, 1 * GB, false, FileLifecycle.Active); // dòng cũ chỉ có DepartmentId
        AddFile(context, s.TenantId, s.DepartmentId, s.DepartmentId, 2 * GB, true, FileLifecycle.Binned); // recycle bin
        AddFile(context, s.TenantId, s.DepartmentId, s.DepartmentId, 3 * GB, true, FileLifecycle.Purged); // đã purge, không tính
        // Phòng ban HR (cùng tenant)
        AddFile(context, s.TenantId, s.OtherDepartmentId, s.OtherDepartmentId, 10 * GB, false, FileLifecycle.Active);
        // Tenant khác — không bao giờ được tính
        AddFile(context, Guid.NewGuid(), null, null, 50 * GB, false, FileLifecycle.Active);

        context.SaveChanges();
    }

    public static QuotaRequest AddPendingRequest(
        IApplicationDbContext context,
        Guid requesterId,
        Guid approverId,
        long requestedBytes,
        bool isTemporary = false,
        long currentQuotaBytes = EmployeeQuota)
    {
        var request = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requesterId,
            ApproverId = approverId,
            QuotaType = "Storage",
            CurrentQuotaBytes = currentQuotaBytes,
            RequestedAdditionalBytes = requestedBytes,
            IsTemporary = isTemporary,
            ExpiresAt = isTemporary ? DateTime.UtcNow.AddDays(30) : null,
            Reason = "Cần thêm dung lượng",
            Status = QuotaRequestStatus.Pending
        };
        context.QuotaRequests.Add(request);
        context.SaveChangesAsync().GetAwaiter().GetResult();
        return request;
    }

    /// <summary>
    /// Thêm một tài khoản (role tra theo tên trong <c>ctx.Roles</c>) và lưu ngay; trả về Id.
    /// <paramref name="extraRoles"/> gán thêm role phụ (vd. TenantAdmin kiêm DepartmentAdmin).
    /// </summary>
    public static Guid AddAccount(AppDbContext ctx, Guid? tenantId, Guid? departmentId, string role,
        bool isActive = true, params string[] extraRoles)
    {
        var id = Guid.NewGuid();
        var user = new User(tenantId, departmentId, $"{id:N}@example.test", role, "User", null)
        {
            Id = id,
            IsActive = isActive
        };
        ctx.Users.Add(user);
        foreach (var name in new[] { role }.Concat(extraRoles))
        {
            var roleId = ctx.Roles.Single(r => r.Name == name).Id;
            ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), id, roleId));
        }
        ctx.SaveChanges();
        return id;
    }

    private static void AddUser(
        AppDbContext context,
        Dictionary<string, Role> roles,
        Guid id,
        Guid? tenantId,
        Guid? departmentId,
        string role,
        Guid? createdBy)
    {
        var user = new User(tenantId, departmentId, $"{id:N}@example.test", role, "User", null)
        {
            Id = id,
            CreatedByUserId = createdBy
        };
        context.Users.Add(user);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), id, roles[role].Id));
    }

    private static void AddFile(
        AppDbContext context,
        Guid tenantId,
        Guid? departmentId,
        Guid? owningDepartmentId,
        long size,
        bool isDeleted,
        FileLifecycle lifecycle)
    {
        context.FileEntries.Add(new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DepartmentId = departmentId,
            OwningDepartmentId = owningDepartmentId,
            OwnerId = Guid.NewGuid(),
            Name = "f.bin",
            StorageKey = Guid.NewGuid().ToString("N"),
            ContentType = "application/octet-stream",
            SizeBytes = size,
            IsDeleted = isDeleted,
            Lifecycle = lifecycle
        });
    }

    public static async Task<long> EmployeeQuotaBytesAsync(IApplicationDbContext context, Guid employeeId)
        => await context.UserStorageQuotas.AsNoTracking()
            .Where(q => q.UserId == employeeId).Select(q => q.QuotaBytes).SingleAsync();
}
