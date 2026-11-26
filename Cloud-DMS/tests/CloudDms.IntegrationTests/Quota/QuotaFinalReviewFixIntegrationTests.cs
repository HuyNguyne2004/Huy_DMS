using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace CloudDms.IntegrationTests.Quota;

/// <summary>
/// Final review fix wave — kiểm trên MySQL 8.4 THẬT (container Docker, dùng chung collection với
/// QuotaDecisionConcurrencyIntegrationTests):
/// <list type="bullet">
/// <item>I-2: 2 AppDbContext độc lập cùng tạo request Pending giống nhau đồng thời → UNIQUE
/// (PendingUniquenessKey) chỉ cho đúng 1 thành công; bên thua nhận lỗi BR-01.</item>
/// <item>C-1: AllocateDepartmentStorageQuotaCommand chặn TenantAdmin/DepartmentAdmin ngoài phạm vi.</item>
/// </list>
/// </summary>
[Collection("Quota decision MySQL")]
public sealed class QuotaFinalReviewFixIntegrationTests(MySqlFixture mysql, ITestOutputHelper output)
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Current(Guid? UserId, string? Role, Guid? TenantId) : ICurrentUserService
    {
        public Guid? SessionId => null;
        public Guid? DepartmentId => null;
        public string? Email => null;
        public bool IsAuthenticated => true; public IReadOnlySet<string> Roles => new System.Collections.Generic.HashSet<string>(); public IReadOnlySet<string> Permissions => new System.Collections.Generic.HashSet<string>();
    }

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

    /// <summary>
    /// Giữ SaveChanges của CẢ 2 context lại cho tới khi cả 2 đều tới (tức là cả 2 đều đã qua kiểm tra
    /// AnyAsync BR-01 với kết quả "chưa có Pending") rồi mới thả cùng lúc — tái hiện chắc chắn race
    /// double-click/2 tab mà không phụ thuộc may rủi lịch chạy.
    /// </summary>
    private sealed class SaveChangesRendezvous(int parties) : SaveChangesInterceptor
    {
        private int _arrived;
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _arrived) == parties)
            {
                _all.TrySetResult();
            }

            await _all.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            return result;
        }
    }

    private AppDbContext NewContext(params IInterceptor[] interceptors)
    {
        using var probe = mysql.CreateDbContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(
                probe.Database.GetConnectionString()!,
                new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.EnableRetryOnFailure(5, TimeSpan.FromSeconds(1), null))
            .AddInterceptors(interceptors)
            .Options;
        return new AppDbContext(options, new DateTimeProvider());
    }

    private static async Task<Role> RoleAsync(AppDbContext db, string name)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Name == name && r.TenantId == null);
        if (role != null) return role;
        role = new Role(Guid.NewGuid(), name, null);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return role;
    }

    private sealed record Org(Guid TenantId, Guid DepartmentId, Guid TenantAdminId, Guid DepartmentAdminId, Guid EmployeeId);

    private async Task<Org> SeedOrgAsync()
    {
        await using var db = mysql.CreateDbContext();
        var tenantAdminRole = await RoleAsync(db, QuotaAccountRoles.TenantAdmin);
        var deptAdminRole = await RoleAsync(db, QuotaAccountRoles.DepartmentAdmin);
        var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);

        var tenant = new Tenant(Guid.NewGuid(), "Final review", "F" + Guid.NewGuid().ToString("N")[..10], 100 * GB)
        {
            QuotaRequestFeatureEnabled = true
        };
        var department = new Department(Guid.NewGuid(), tenant.Id, "IT", "IT") { QuotaBytes = 20 * GB };
        var tenantAdmin = new User(tenant.Id, null, $"ta-{Guid.NewGuid():N}@example.test", "T", "A", null);
        var deptAdmin = new User(tenant.Id, department.Id, $"da-{Guid.NewGuid():N}@example.test", "D", "A", null)
            { CreatedByUserId = tenantAdmin.Id };
        var employee = new User(tenant.Id, department.Id, $"em-{Guid.NewGuid():N}@example.test", "E", "M", null)
            { CreatedByUserId = deptAdmin.Id };

        var provider = new StorageProvider { Name = $"prov-{Guid.NewGuid():N}", ConfigEncrypted = "fixture", TotalCapacityBytes = 200 * GB };
        var tenantAllocId = Guid.NewGuid();
        var tenantAlloc = new QuotaAllocation
        {
            Id = tenantAllocId,
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenant.Id,
            StorageProviderId = provider.Id,
            ParentAllocationId = null,
            RootAllocationId = tenantAllocId,
            GrantedBytes = 100 * GB,
            AllocatedToChildrenBytes = 0,
            UsedBytes = 0,
            Version = 0
        };

        db.StorageProviders.Add(provider);
        db.Tenants.Add(tenant);
        db.Departments.Add(department);
        db.Users.AddRange(tenantAdmin, deptAdmin, employee);
        db.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), tenantAdmin.Id, tenantAdminRole.Id),
            new UserRole(Guid.NewGuid(), deptAdmin.Id, deptAdminRole.Id),
            new UserRole(Guid.NewGuid(), employee.Id, employeeRole.Id));
        db.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(), UserId = employee.Id, DepartmentId = department.Id, QuotaBytes = 1 * GB
        });
        db.QuotaAllocations.Add(tenantAlloc);
        await db.SaveChangesAsync();
        return new Org(tenant.Id, department.Id, tenantAdmin.Id, deptAdmin.Id, employee.Id);
    }

    private static async Task<Result<CleanArchCqrs.Application.Features.Quota.DTOs.QuotaRequestDto>> CreateAsync(
        AppDbContext db, Guid employeeId, Guid tenantId)
    {
        await using (db)
        {
            var current = new Current(employeeId, QuotaAccountRoles.Employee, tenantId);
            return await new CreateQuotaRequestCommandHandler(db, current, new NoOpQuotaNotificationService(), new QuotaFeatureGate(db, current),
                new QuotaApproverRouting(db), new QuotaSourceResolver(db),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateQuotaRequestCommandHandler>.Instance)
                .Handle(new CreateQuotaRequestCommand(2 * GB, false, null, "race tạo request"), CancellationToken.None);
        }
    }

    [Fact]
    public async Task PendingUniquenessKey_HasUniqueIndex_InRealSchema_I2()
    {
        await using var db = mysql.CreateDbContext();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT NON_UNIQUE FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
                          "AND TABLE_NAME = 'QuotaRequests' AND INDEX_NAME = 'IX_QuotaRequests_PendingUniquenessKey'";
        var nonUnique = await cmd.ExecuteScalarAsync();
        Assert.NotNull(nonUnique);
        Assert.Equal(0L, Convert.ToInt64(nonUnique));
    }

    /// <summary>
    /// I-2: ép cả 2 handler qua AnyAsync rồi mới cùng SaveChanges → đúng 1 thành công, bên kia nhận lỗi BR-01,
    /// DB chỉ có 1 request Pending và 1 history Created. Lặp nhiều vòng.
    /// </summary>
    [Fact]
    public async Task TwoIndependentContexts_CreateSamePendingRequestConcurrently_OnlyOneSucceeds_I2()
    {
        for (var i = 0; i < 10; i++)
        {
            var org = await SeedOrgAsync();
            var rendezvous = new SaveChangesRendezvous(2);

            var results = await Task.WhenAll(
                Task.Run(() => CreateAsync(NewContext(rendezvous), org.EmployeeId, org.TenantId)),
                Task.Run(() => CreateAsync(NewContext(rendezvous), org.EmployeeId, org.TenantId)));

            Assert.Equal(1, results.Count(r => r.IsSuccess));
            var loser = results.Single(r => r.IsFailure);
            Assert.Contains("đã có một yêu cầu đang chờ duyệt", loser.Error);
            output.WriteLine($"vòng {i}: loser='{loser.Error}'");

            await using var verify = mysql.CreateDbContext();
            Assert.Equal(1, await verify.QuotaRequests.CountAsync(r => r.RequesterId == org.EmployeeId && r.Status == QuotaRequestStatus.Pending));
            Assert.Equal(1, await verify.QuotaHistories.CountAsync(h => h.AccountId == org.EmployeeId && h.EventType == QuotaHistoryEventType.Created));
        }
    }

    /// <summary>
    /// I-2: sau khi request rời Pending (Cancel), khoá được giải phóng → tạo request mới được (T-16 giữ nguyên).
    /// </summary>
    [Fact]
    public async Task AfterCancel_KeyIsReleased_NewRequestCanBeCreated_I2()
    {
        var org = await SeedOrgAsync();
        var first = await CreateAsync(NewContext(), org.EmployeeId, org.TenantId);
        Assert.True(first.IsSuccess, first.Error);

        await using (var db = NewContext())
        {
            var current = new Current(org.EmployeeId, QuotaAccountRoles.Employee, org.TenantId);
            var cancel = await new CancelQuotaRequestCommandHandler(db, current, new QuotaFeatureGate(db, current))
                .Handle(new CancelQuotaRequestCommand(first.Value!.Id), CancellationToken.None);
            Assert.True(cancel.IsSuccess, cancel.Error);
        }

        await using (var db = mysql.CreateDbContext())
        {
            Assert.Null((await db.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == first.Value!.Id)).PendingUniquenessKey);
        }

        var second = await CreateAsync(NewContext(), org.EmployeeId, org.TenantId);
        Assert.True(second.IsSuccess, second.Error);
    }

    // ---------------- C-1: AllocateDepartmentStorageQuotaCommand ----------------

    private async Task<Result<DepartmentStorageQuotaDto>> AllocateAsync(Current caller, Guid routeTenantId, Guid departmentId, long bytes)
    {
        await using var db = NewContext();
        return await new AllocateDepartmentStorageQuotaCommandHandler(db, caller, new QuotaAllocationService(db), new NoOpQuotaLockMonitor())
            .Handle(new AllocateDepartmentStorageQuotaCommand(routeTenantId, departmentId, bytes), CancellationToken.None);
    }

    private async Task<long> DepartmentStorageQuotaAsync(Guid departmentId)
    {
        await using var db = mysql.CreateDbContext();
        return await db.Departments.AsNoTracking().Where(d => d.Id == departmentId).Select(d => d.QuotaBytes).SingleAsync();
    }

    [Fact]
    public async Task TenantAdminOfTenantA_CannotAllocateDepartmentOfTenantB_ViaRouteTenantB_C1()
    {
        var a = await SeedOrgAsync();
        var b = await SeedOrgAsync();
        var before = await DepartmentStorageQuotaAsync(b.DepartmentId);

        var result = await AllocateAsync(new Current(a.TenantAdminId, "TenantAdmin", a.TenantId), b.TenantId, b.DepartmentId, 5 * GB);

        Assert.False(result.IsSuccess);
        Assert.Equal(AllocateDepartmentStorageQuotaCommandHandler.OutOfScopeMessage, result.Error);
        Assert.Equal(before, await DepartmentStorageQuotaAsync(b.DepartmentId));
    }

    [Fact]
    public async Task TenantAdminOfTenantA_CannotAllocateDepartmentOfTenantB_ViaOwnRouteTenant_C1()
    {
        var a = await SeedOrgAsync();
        var b = await SeedOrgAsync();
        var before = await DepartmentStorageQuotaAsync(b.DepartmentId);

        // Route tenant = A (đúng tenant của caller) nhưng departmentId thuộc B → coi như không tồn tại.
        var result = await AllocateAsync(new Current(a.TenantAdminId, "TenantAdmin", a.TenantId), a.TenantId, b.DepartmentId, 5 * GB);

        Assert.False(result.IsSuccess);
        Assert.Equal(before, await DepartmentStorageQuotaAsync(b.DepartmentId));
    }

    [Fact]
    public async Task TenantAdminWithoutTenantClaim_ResolvesTenantFromDb_StillBlockedCrossTenant_C1()
    {
        var a = await SeedOrgAsync();
        var b = await SeedOrgAsync();

        var result = await AllocateAsync(new Current(a.TenantAdminId, "TenantAdmin", null), b.TenantId, b.DepartmentId, 5 * GB);

        Assert.False(result.IsSuccess);
        Assert.Equal(AllocateDepartmentStorageQuotaCommandHandler.OutOfScopeMessage, result.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DepartmentAdmin_CannotAllocateDepartmentQuota_SameOrOtherTenant_C1(bool otherTenant)
    {
        var a = await SeedOrgAsync();
        var b = await SeedOrgAsync();
        var target = otherTenant ? b : a;
        var before = await DepartmentStorageQuotaAsync(target.DepartmentId);

        var result = await AllocateAsync(new Current(a.DepartmentAdminId, "DepartmentAdmin", a.TenantId), target.TenantId, target.DepartmentId, 5 * GB);

        Assert.False(result.IsSuccess);
        Assert.Equal(AllocateDepartmentStorageQuotaCommandHandler.OutOfScopeMessage, result.Error);
        Assert.Equal(before, await DepartmentStorageQuotaAsync(target.DepartmentId));
    }

    [Fact]
    public async Task TenantAdmin_CanAllocateOwnDepartment_And_SystemAdmin_CanAllocateAny_C1()
    {
        var a = await SeedOrgAsync();

        var own = await AllocateAsync(new Current(a.TenantAdminId, "TenantAdmin", a.TenantId), a.TenantId, a.DepartmentId, 5 * GB);
        Assert.True(own.IsSuccess, own.Error);
        Assert.Equal(5 * GB, await DepartmentStorageQuotaAsync(a.DepartmentId));

        var sys = await AllocateAsync(new Current(a.TenantAdminId, "SystemAdmin", null), a.TenantId, a.DepartmentId, 6 * GB);
        Assert.True(sys.IsSuccess, sys.Error);
        Assert.Equal(6 * GB, await DepartmentStorageQuotaAsync(a.DepartmentId));
    }
}
