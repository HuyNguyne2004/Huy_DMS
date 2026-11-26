using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Workers;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Quota grant expiry MySQL", DisableParallelization = true)]
public sealed class QuotaGrantExpiryMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// T-24: job định kỳ thu hồi QuotaGrant hết hạn, trên MySQL 8.4 THẬT (container Docker) — cần
/// <c>ExecuteUpdateAsync</c> thật (EF InMemory provider không hỗ trợ), nên không thể kiểm bằng unit test
/// thường (tests/CleanArchCqrs.Tests).
/// T-25: xác nhận phần còn lại của nguồn cấp (QuotaSourceResolver) tính đúng theo quota MỚI (đã bị worker
/// trừ) sau khi worker xử lý xong.
/// </summary>
[Collection("Quota grant expiry MySQL")]
public sealed class QuotaGrantExpiryWorkerIntegrationTests(MySqlFixture mysql)
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Seeded(
        Guid TenantId, Guid DepartmentId, Guid TenantAdminId, Guid DepartmentAdminId, Guid EmployeeId);

    private static async Task<Role> RoleAsync(AppDbContext db, string name)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Name == name && r.TenantId == null);
        if (role != null) return role;
        role = new Role(Guid.NewGuid(), name, null);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return role;
    }

    private async Task<Seeded> SeedAsync(long tenantQuota, long departmentQuota, long employeeQuota)
    {
        await using var db = mysql.CreateDbContext();
        var tenantAdminRole = await RoleAsync(db, QuotaAccountRoles.TenantAdmin);
        var deptAdminRole = await RoleAsync(db, QuotaAccountRoles.DepartmentAdmin);
        var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);

        var tenant = new Tenant(Guid.NewGuid(), "Grant expiry", "G" + Guid.NewGuid().ToString("N")[..10], tenantQuota);
        var department = new Department(Guid.NewGuid(), tenant.Id, "IT", "IT") { QuotaBytes = departmentQuota };
        var tenantAdmin = new User(tenant.Id, null, $"ta-{Guid.NewGuid():N}@example.test", "T", "A", null);
        var deptAdmin = new User(tenant.Id, department.Id, $"da-{Guid.NewGuid():N}@example.test", "D", "A", null)
            { CreatedByUserId = tenantAdmin.Id };
        var employee = new User(tenant.Id, department.Id, $"em-{Guid.NewGuid():N}@example.test", "E", "M", null)
            { CreatedByUserId = deptAdmin.Id };

        db.Tenants.Add(tenant);
        db.Departments.Add(department);
        db.Users.AddRange(tenantAdmin, deptAdmin, employee);
        db.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), tenantAdmin.Id, tenantAdminRole.Id),
            new UserRole(Guid.NewGuid(), deptAdmin.Id, deptAdminRole.Id),
            new UserRole(Guid.NewGuid(), employee.Id, employeeRole.Id));
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = employee.Id, DepartmentId = department.Id, QuotaBytes = employeeQuota
        });
        // QuotaAllocation (Tenant -> Department -> User) khớp các số tổng ở trên: Decide kiểm tra phần còn lại
        // của phòng ban và cấp quota qua QuotaAllocationService nên cần có dòng phân bổ thật.
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "Seed Provider " + Guid.NewGuid().ToString("N")[..8], Type = StorageProviderType.Local,
            ConfigEncrypted = "{}", TotalCapacityBytes = 10_000 * GB, UsedCapacityBytes = 0, IsActive = true,
            Status = "Connected", CreatedAt = DateTime.UtcNow
        };
        db.StorageProviders.Add(provider);
        var tenantAllocId = Guid.NewGuid();
        var deptAllocId = Guid.NewGuid();
        db.QuotaAllocations.AddRange(
            new QuotaAllocation
            {
                Id = tenantAllocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenant.Id,
                StorageProviderId = provider.Id, ParentAllocationId = null, RootAllocationId = tenantAllocId,
                GrantedBytes = tenantQuota, AllocatedToChildrenBytes = departmentQuota, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            },
            new QuotaAllocation
            {
                Id = deptAllocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Department, OwnerId = department.Id,
                StorageProviderId = provider.Id, ParentAllocationId = tenantAllocId, RootAllocationId = tenantAllocId,
                GrantedBytes = departmentQuota, AllocatedToChildrenBytes = employeeQuota, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            },
            new QuotaAllocation
            {
                Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = employee.Id,
                StorageProviderId = provider.Id, ParentAllocationId = deptAllocId, RootAllocationId = tenantAllocId,
                GrantedBytes = employeeQuota, AllocatedToChildrenBytes = 0, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            });
        await db.SaveChangesAsync();

        return new Seeded(tenant.Id, department.Id, tenantAdmin.Id, deptAdmin.Id, employee.Id);
    }

    /// <summary>
    /// Mô phỏng trạng thái SAU khi Decide đã cấp grant: cộng thêm vào dòng phân bổ của chủ và trừ vào phần còn lại
    /// của cấp cha (AllocatedToChildren), để QuotaAllocation khớp số tổng mà test ghi tay bằng ExecuteUpdate.
    /// Worker thu hồi quota theo QuotaAllocation (ReduceAsync), không theo số tổng.
    /// </summary>
    private static async Task RaiseAllocationAsync(AppDbContext db, string targetKind, Guid targetEntityId, long bytes)
    {
        var kind = targetKind switch
        {
            QuotaGrantTargetKind.Tenant => QuotaOwnerKind.Tenant,
            QuotaGrantTargetKind.Department => QuotaOwnerKind.Department,
            _ => QuotaOwnerKind.User
        };
        var row = await db.QuotaAllocations.SingleAsync(a => a.OwnerKind == kind && a.OwnerId == targetEntityId);
        row.GrantedBytes += bytes;
        if (row.ParentAllocationId.HasValue)
        {
            var parent = await db.QuotaAllocations.SingleAsync(a => a.Id == row.ParentAllocationId.Value);
            parent.AllocatedToChildrenBytes += bytes;
        }
        await db.SaveChangesAsync();
    }

    // QuotaGrant.QuotaRequestId có FK tới QuotaRequests -> tạo 1 request Approved tối giản kèm theo mỗi grant.
    // Final review I-1: grant mang TargetKind/TargetEntityId như DecideQuotaRequestCommandHandler đã ghi.
    private async Task<QuotaGrant> AddGrantAsync(AppDbContext db, Guid approverId, Guid requesterId, long grantedBytes, DateTime expiresAt,
        string targetKind, Guid targetEntityId, bool raiseAllocation = true)
    {
        var request = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requesterId,
            ApproverId = approverId,
            QuotaType = "Storage",
            CurrentQuotaBytes = 0,
            RequestedAdditionalBytes = grantedBytes,
            ApprovedAdditionalBytes = grantedBytes,
            IsTemporary = true,
            ExpiresAt = expiresAt,
            Reason = "grant expiry test",
            Status = QuotaRequestStatus.Approved,
            DecidedAt = DateTime.UtcNow,
            DecidedByUserId = approverId
        };
        db.QuotaRequests.Add(request);
        var grant = new QuotaGrant
        {
            Id = Guid.NewGuid(),
            QuotaRequestId = request.Id,
            AccountId = requesterId,
            TargetKind = targetKind,
            TargetEntityId = targetEntityId,
            GrantedBytes = grantedBytes,
            ExpiresAt = expiresAt,
            Status = QuotaGrantStatus.Active
        };
        db.QuotaGrants.Add(grant);
        await db.SaveChangesAsync();
        if (raiseAllocation) await RaiseAllocationAsync(db, targetKind, targetEntityId, grantedBytes);
        return grant;
    }

    // T-27: QuotaGrantExpiryWorker nay cần IQuotaNotificationService (ghi notification + gửi email). Các
    // test ở đây (T-24/T-25) chỉ kiểm chứng việc trừ quota/ghi history, không quan tâm notification, nên
    // đăng ký no-op. Test riêng cho T-27 (có đếm số lần gọi) dùng CountingQuotaNotificationService bên dưới.
    private sealed class NoOpQuotaLockMonitor : CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor
    {
        public Task<CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluationResult> ReevaluateAsync(
            CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluation request, CancellationToken ct)
            => Task.FromResult(new CleanArchCqrs.Application.Features.Quota.Locking.LockReevaluationResult(new System.Collections.Generic.HashSet<Guid>()));
    }

    private sealed class NoOpQuotaNotificationService : IQuotaNotificationService
    {
        public Task NotifyQuotaRequestCreatedAsync(QuotaRequest request, User approver, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestPartiallyApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestRejectedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestAutoCancelledAsync(QuotaRequest request, User requester, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaGrantExpiredAsync(QuotaGrant grant, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestReminderAsync(QuotaRequest request, User approver, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestEscalatedAsync(QuotaRequest request, User newApprover, User oldApprover, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Duyệt yêu cầu của Employee không cấp quota cho Tenant nên không bao giờ gọi tới provider.</summary>
    private sealed class NoStorageServiceFactory : IStorageServiceFactory
    {
        public IStorageService CreateService(StorageProvider provider) => throw new NotSupportedException();
        public IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson) => throw new NotSupportedException();
    }

    private sealed class CountingQuotaNotificationService : IQuotaNotificationService
    {
        public int GrantExpiredCallCount;
        public QuotaGrant? LastGrant;
        public User? LastRequester;

        public Task NotifyQuotaRequestCreatedAsync(QuotaRequest request, User approver, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestPartiallyApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestRejectedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestReminderAsync(QuotaRequest request, User approver, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestEscalatedAsync(QuotaRequest request, User newApprover, User oldApprover, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task NotifyQuotaRequestAutoCancelledAsync(QuotaRequest request, User requester, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaGrantExpiredAsync(QuotaGrant grant, User requester, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref GrantExpiredCallCount);
            LastGrant = grant;
            LastRequester = requester;
            return Task.CompletedTask;
        }
    }

    private static QuotaGrantExpiryWorker CreateWorker(MySqlFixture mysql, IQuotaNotificationService? notificationService = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            var db = mysql.CreateDbContext();
            return db;
        });
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IQuotaAllocationService, QuotaAllocationService>();
        services.AddScoped(_ => notificationService ?? new NoOpQuotaNotificationService());
        var provider = services.BuildServiceProvider();
        return new QuotaGrantExpiryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<QuotaGrantExpiryWorker>.Instance);
    }

    [Fact]
    public async Task ExpiredGrant_ForEmployee_DecrementsUserStorageQuota_AndWritesHistory_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.User, s.EmployeeId);
            // Tăng quota employee lên mức sau khi đã được duyệt (1GB base + 3GB temp = 4GB), mô phỏng đúng
            // trạng thái sau khi DecideQuotaRequestCommandHandler đã chạy.
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync();
        Assert.Equal(1 * GB, finalQuota);

        var finalGrant = await verify.QuotaGrants.AsNoTracking().SingleAsync(g => g.Id == grant.Id);
        Assert.Equal(QuotaGrantStatus.Expired, finalGrant.Status);

        var history = await verify.QuotaHistories.AsNoTracking()
            .SingleAsync(h => h.QuotaRequestId == grant.QuotaRequestId && h.EventType == QuotaHistoryEventType.TemporaryExpired);
        Assert.Equal(s.EmployeeId, history.AccountId);
        Assert.Equal(4 * GB, history.OldQuotaBytes);
        Assert.Equal(1 * GB, history.NewQuotaBytes);
    }

    [Fact]
    public async Task RunningWorkerTwice_OnSameExpiredGrant_DoesNotDecrementTwice_Idempotent_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.User, s.EmployeeId);
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var worker1 = CreateWorker(mysql);
        await worker1.ProcessExpiredGrantsAsync(CancellationToken.None);
        var worker2 = CreateWorker(mysql);
        await worker2.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync();
        // Nếu trừ 2 lần: 4GB - 3GB - 3GB = -2GB -> Math.Max(0, ...) sẽ cho 0, khác với kỳ vọng đúng (1GB).
        Assert.Equal(1 * GB, finalQuota);

        var historyCount = await verify.QuotaHistories.CountAsync(h => h.QuotaRequestId == grant.QuotaRequestId);
        Assert.Equal(1, historyCount);
    }

    [Fact]
    public async Task ExpiredGrant_AdminAlreadyLoweredQuotaBelowGrantedBytes_DoesNotGoNegative_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        await using (var db = mysql.CreateDbContext())
        {
            await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.User, s.EmployeeId, raiseAllocation: false);
            // Admin đã chỉnh tay quota xuống 1GB (thấp hơn GrantedBytes=3GB) trong lúc grant còn hiệu lực.
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 1 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync();
        Assert.Equal(0, finalQuota); // Math.Max(0, 1GB - 3GB) = 0, không âm.
    }

    [Fact]
    public async Task ExpiredGrant_ForDepartmentAdmin_DecrementsDepartmentQuotaBytes_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.TenantAdminId, s.DepartmentAdminId, 5 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.Department, s.DepartmentId);
            await db.Departments.Where(d => d.Id == s.DepartmentId)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.QuotaBytes, 25 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.Departments.AsNoTracking().Where(d => d.Id == s.DepartmentId)
            .Select(d => d.QuotaBytes).SingleAsync();
        Assert.Equal(20 * GB, finalQuota);

        var finalGrant = await verify.QuotaGrants.AsNoTracking().SingleAsync(g => g.Id == grant.Id);
        Assert.Equal(QuotaGrantStatus.Expired, finalGrant.Status);
    }

    [Fact]
    public async Task ExpiredGrant_ForTenantAdmin_DecrementsTenantStorageQuotaBytes_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        await using (var db = mysql.CreateDbContext())
        {
            await AddGrantAsync(db, s.TenantAdminId, s.TenantAdminId, 10 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.Tenant, s.TenantId);
            await db.Tenants.Where(t => t.Id == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.StorageQuotaBytes, 110 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.Tenants.AsNoTracking().Where(t => t.Id == s.TenantId)
            .Select(t => t.StorageQuotaBytes).SingleAsync();
        Assert.Equal(100 * GB, finalQuota);
    }

    /// <summary>
    /// T-41 rà soát: mốc biên 0 giây — worker dùng <c>ExpiresAt &lt;= now</c> (so sánh tuyệt đối, không quy
    /// đổi múi giờ). ExpiresAt được set bằng đúng UtcNow ngay trước khi gọi worker; do thời gian trôi đi vài
    /// tick giữa lúc set và lúc worker đọc "now" thật, ExpiresAt luôn nằm ở phía "đã qua" của phép so sánh
    /// &lt;=, đúng với kỳ vọng "hết hạn ngay tại thời điểm hết hạn" (không phải quá hạn nhiều ngày như các
    /// test khác dùng AddMinutes(-1)). Không cần IClock giả lập: &lt;= tại DB luôn đọc đúng theo bản chất.
    /// </summary>
    [Fact]
    public async Task ExpiredGrant_ExactlyAtExpiryBoundary_IsExpired_T24_Boundary()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow, QuotaGrantTargetKind.User, s.EmployeeId);
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        var finalGrant = await verify.QuotaGrants.AsNoTracking().SingleAsync(g => g.Id == grant.Id);
        Assert.Equal(QuotaGrantStatus.Expired, finalGrant.Status);
        var finalQuota = await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync();
        Assert.Equal(1 * GB, finalQuota);
    }

    [Fact]
    public async Task NotYetExpiredGrant_IsUntouched_T24()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddDays(10), QuotaGrantTargetKind.User, s.EmployeeId);
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        Assert.Equal(QuotaGrantStatus.Active, await verify.QuotaGrants.AsNoTracking()
            .Where(g => g.Id == grant.Id).Select(g => g.Status).SingleAsync());
        Assert.Equal(4 * GB, await verify.UserStorageQuotas.AsNoTracking()
            .Where(q => q.UserId == s.EmployeeId).Select(q => q.QuotaBytes).SingleAsync());
    }

    /// <summary>
    /// T-27: sau khi worker thu hồi 1 grant hết hạn thành công, NotifyQuotaGrantExpiredAsync phải được gọi
    /// đúng 1 lần cho đúng account/grant đó, và được gọi SAU khi transaction trừ quota đã commit (dữ liệu
    /// đã về mức mới khi callback notify chạy).
    /// </summary>
    [Fact]
    public async Task ExpiredGrant_CallsNotifyQuotaGrantExpired_ExactlyOnce_WithCorrectData_T27()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        QuotaGrant grant;
        await using (var db = mysql.CreateDbContext())
        {
            grant = await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.User, s.EmployeeId);
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var counting = new CountingQuotaNotificationService();
        var worker = CreateWorker(mysql, counting);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        Assert.Equal(1, counting.GrantExpiredCallCount);
        Assert.NotNull(counting.LastGrant);
        Assert.Equal(grant.GrantedBytes, counting.LastGrant!.GrantedBytes);
        Assert.NotNull(counting.LastRequester);
        Assert.Equal(s.EmployeeId, counting.LastRequester!.Id);

        // Quota đã về mức mới (1GB) trước khi notify được gọi — xác nhận lại trạng thái DB sau cùng.
        await using var verify = mysql.CreateDbContext();
        var finalQuota = await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync();
        Assert.Equal(1 * GB, finalQuota);
    }

    [Fact]
    public async Task RunningWorkerTwice_OnSameExpiredGrant_DoesNotNotifyTwice_T27()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        await using (var db = mysql.CreateDbContext())
        {
            await AddGrantAsync(db, s.DepartmentAdminId, s.EmployeeId, 3 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.User, s.EmployeeId);
            await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId)
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.QuotaBytes, 4 * GB));
        }

        var counting = new CountingQuotaNotificationService();
        var worker1 = CreateWorker(mysql, counting);
        await worker1.ProcessExpiredGrantsAsync(CancellationToken.None);
        var worker2 = CreateWorker(mysql, counting);
        await worker2.ProcessExpiredGrantsAsync(CancellationToken.None);

        // Claim ở bước 1 (ExecuteUpdateAsync WHERE Status==Active) đã chặn lần chạy thứ 2 -> notify
        // chỉ được gọi đúng 1 lần dù worker chạy lại trên cùng dữ liệu (idempotent).
        Assert.Equal(1, counting.GrantExpiredCallCount);
    }

    /// <summary>
    /// T-25: sau khi worker (T-24) trừ quota của phòng ban (nguồn cấp cho yêu cầu của employee), phần còn lại
    /// của nguồn cấp (QuotaSourceResolver.GetRemainingAsync) phải tính theo quota MỚI (đã giảm đúng =
    /// GrantedBytes), không lệch. Thay cho ApproverRemainingQuotaCalculator đã bị xoá.
    /// </summary>
    [Fact]
    public async Task AfterGrantExpiry_DepartmentSourceRemaining_ReflectsDecrementedField_T25()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        await using (var db = mysql.CreateDbContext())
        {
            // DepartmentAdmin bản thân là requester của 1 grant tạm thời (vd nhận thêm quota phòng ban từ
            // TenantAdmin) đã hết hạn.
            await AddGrantAsync(db, s.TenantAdminId, s.DepartmentAdminId, 5 * GB, DateTime.UtcNow.AddMinutes(-1), QuotaGrantTargetKind.Department, s.DepartmentId);
            await db.Departments.Where(d => d.Id == s.DepartmentId)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.QuotaBytes, 25 * GB)); // 20GB base + 5GB temp
        }

        var worker = CreateWorker(mysql);
        await worker.ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var db2 = mysql.CreateDbContext();
        var remaining = await new QuotaSourceResolver(db2)
            .GetRemainingAsync(QuotaOwnerKind.Department, s.DepartmentId, default);

        // Phòng ban đã về lại 20GB (không còn 25GB); 1GB đã cấp xuống dòng quota của Employee (seed) -> còn 19GB.
        Assert.Equal(19 * GB, remaining);
    }

    private sealed record Current(Guid UserId) : ICurrentUserService
    {
        Guid? ICurrentUserService.UserId => UserId;
        public Guid? SessionId => null;
        public Guid? TenantId => null;
        public Guid? DepartmentId => null;
        public string? Email => null;
        public string? Role => null;
        public bool IsAuthenticated => true; public IReadOnlySet<string> Roles => new System.Collections.Generic.HashSet<string>(); public IReadOnlySet<string> Permissions => new System.Collections.Generic.HashSet<string>();
    }

    /// <summary>
    /// Final review I-1: Decide THẬT tăng UserStorageQuota của Employee (grant tạm thời) → SAU đó Employee được
    /// đổi role thành DepartmentAdmin (vẫn gắn phòng ban) → grant hết hạn. Worker phải trừ đúng field đã tăng
    /// (UserStorageQuota) theo TargetKind/TargetEntityId lưu trên grant, KHÔNG trừ nhầm Department.QuotaBytes
    /// theo role hiện tại (hành vi cũ khi worker tự resolve lại role).
    /// </summary>
    [Fact]
    public async Task RoleChangedAfterDecide_WorkerStillDecrementsStoredTargetField_FinalReviewI1()
    {
        var s = await SeedAsync(100 * GB, 20 * GB, 1 * GB);
        var requestId = Guid.NewGuid();
        await using (var db = mysql.CreateDbContext())
        {
            await db.Tenants.Where(t => t.Id == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.QuotaRequestFeatureEnabled, true));
            db.QuotaRequests.Add(new QuotaRequest
            {
                Id = requestId,
                RequesterId = s.EmployeeId,
                ApproverId = s.DepartmentAdminId,
                QuotaType = "Storage",
                CurrentQuotaBytes = 1 * GB,
                RequestedAdditionalBytes = 3 * GB,
                IsTemporary = true,
                ExpiresAt = DateTime.UtcNow.AddDays(10),
                Reason = "I-1 role change",
                Status = QuotaRequestStatus.Pending,
                PendingUniquenessKey = QuotaRequest.BuildPendingUniquenessKey(s.EmployeeId, "Storage")
            });
            await db.SaveChangesAsync();
        }

        await using (var db = mysql.CreateDbContext())
        {
            var current = new Current(s.DepartmentAdminId);
            var decide = await new CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest.DecideQuotaRequestCommandHandler(
                    db, current, new QuotaApproverRouting(db), new QuotaSourceResolver(db), new NoOpQuotaNotificationService(),
                    new QuotaFeatureGate(db, current), new QuotaAllocationService(db),
                    new CleanArchCqrs.Application.Features.Drive.Services.ExternalFolderService(db), new NoStorageServiceFactory(),
                    new NoOpQuotaLockMonitor(),
                    NullLogger<CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest.DecideQuotaRequestCommandHandler>.Instance)
                .Handle(new CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest.DecideQuotaRequestCommand(requestId, 3 * GB),
                    CancellationToken.None);
            Assert.True(decide.IsSuccess, decide.Error);
        }

        await using (var db = mysql.CreateDbContext())
        {
            var grant = await db.QuotaGrants.AsNoTracking().SingleAsync(g => g.QuotaRequestId == requestId);
            Assert.Equal(QuotaGrantTargetKind.User, grant.TargetKind);
            Assert.Equal(s.EmployeeId, grant.TargetEntityId);
            Assert.Equal(4 * GB, await db.UserStorageQuotas.Where(q => q.UserId == s.EmployeeId).Select(q => q.QuotaBytes).SingleAsync());
            Assert.Null((await db.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == requestId)).PendingUniquenessKey);

            // Đổi role Employee -> DepartmentAdmin sau khi đã duyệt, rồi cho grant hết hạn.
            var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);
            var deptAdminRole = await RoleAsync(db, QuotaAccountRoles.DepartmentAdmin);
            await db.UserRoles.Where(ur => ur.UserId == s.EmployeeId && ur.RoleId == employeeRole.Id).ExecuteDeleteAsync();
            db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.EmployeeId, deptAdminRole.Id));
            await db.SaveChangesAsync();
            await db.QuotaGrants.Where(g => g.Id == grant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
        }

        await CreateWorker(mysql).ProcessExpiredGrantsAsync(CancellationToken.None);

        await using var verify = mysql.CreateDbContext();
        Assert.Equal(1 * GB, await verify.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId)
            .Select(q => q.QuotaBytes).SingleAsync());
        Assert.Equal(20 * GB, await verify.Departments.AsNoTracking().Where(d => d.Id == s.DepartmentId)
            .Select(d => d.QuotaBytes).SingleAsync());
        Assert.Equal(QuotaGrantStatus.Expired, await verify.QuotaGrants.AsNoTracking()
            .Where(g => g.QuotaRequestId == requestId).Select(g => g.Status).SingleAsync());
    }
}
