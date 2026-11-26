using System.Data.Common;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Quota decision MySQL", DisableParallelization = true)]
public sealed class QuotaDecisionMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// T-19: race condition duyệt/huỷ trên MySQL 8.4 THẬT (container Docker), mỗi thao tác một AppDbContext
/// + một connection riêng, cấu hình giống production (Pomelo, EnableRetryOnFailure). Đây là test kiểm
/// chứng cơ chế phát hiện xung đột RowVersion thật của DB (timestamp(6) ON UPDATE CURRENT_TIMESTAMP(6))
/// và tính nguyên tử của transaction (bên thua không để lại QuotaGrant/QuotaHistory/tăng quota).
/// </summary>
[Collection("Quota decision MySQL")]
public sealed class QuotaDecisionConcurrencyIntegrationTests(MySqlFixture mysql, ITestOutputHelper output)
{
    private const long GB = 1024L * 1024 * 1024;
    private const long EmployeeQuota = 1 * GB;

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
    /// Chặn lệnh ghi (batch SaveChanges) chứa "UPDATE `QuotaRequests`" — tức là SAU khi handler đã đọc
    /// request và qua hết kiểm tra — cho tới khi được thả. Chỉ chặn lần đầu (retry đi qua bình thường).
    /// </summary>
    private sealed class PauseBeforeQuotaRequestUpdate : DbCommandInterceptor
    {
        private int _paused;
        public TaskCompletionSource Arrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task MaybePauseAsync(DbCommand command, CancellationToken ct)
        {
            if (command.CommandText.Contains("UPDATE `QuotaRequests`", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _paused, 1) == 0)
            {
                Arrived.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await MaybePauseAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await MaybePauseAsync(command, cancellationToken);
            return result;
        }
    }

    private sealed record Seeded(Guid TenantId, Guid DepartmentId, Guid DepartmentAdminId, Guid EmployeeId, Guid RequestId);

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

    private async Task<Seeded> SeedAsync(bool isTemporary)
    {
        await using var db = mysql.CreateDbContext();
        var tenantAdminRole = await RoleAsync(db, QuotaAccountRoles.TenantAdmin);
        var deptAdminRole = await RoleAsync(db, QuotaAccountRoles.DepartmentAdmin);
        var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);

        var tenant = new Tenant(Guid.NewGuid(), "Quota race", "Q" + Guid.NewGuid().ToString("N")[..10], 100 * GB)
        {
            QuotaRequestFeatureEnabled = true // T-45: test này không kiểm tra feature flag, bật sẵn để không bị chặn.
        };
        var department = new Department(Guid.NewGuid(), tenant.Id, "IT", "IT") { QuotaBytes = 20 * GB };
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
            Id = Guid.NewGuid(), UserId = employee.Id, DepartmentId = department.Id, QuotaBytes = EmployeeQuota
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
                GrantedBytes = 100 * GB, AllocatedToChildrenBytes = 20 * GB, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            },
            new QuotaAllocation
            {
                Id = deptAllocId, TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.Department, OwnerId = department.Id,
                StorageProviderId = provider.Id, ParentAllocationId = tenantAllocId, RootAllocationId = tenantAllocId,
                GrantedBytes = 20 * GB, AllocatedToChildrenBytes = EmployeeQuota, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            },
            new QuotaAllocation
            {
                Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerKind = QuotaOwnerKind.User, OwnerId = employee.Id,
                StorageProviderId = provider.Id, ParentAllocationId = deptAllocId, RootAllocationId = tenantAllocId,
                GrantedBytes = EmployeeQuota, AllocatedToChildrenBytes = 0, UsedBytes = 0, Version = 0, CreatedAt = DateTime.UtcNow
            });
        var request = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = employee.Id,
            ApproverId = deptAdmin.Id,
            QuotaType = "Storage",
            CurrentQuotaBytes = EmployeeQuota,
            RequestedAdditionalBytes = 4 * GB,
            IsTemporary = isTemporary,
            ExpiresAt = isTemporary ? DateTime.UtcNow.AddDays(30) : null,
            Reason = "race test",
            Status = QuotaRequestStatus.Pending
        };
        db.QuotaRequests.Add(request);
        await db.SaveChangesAsync();

        return new Seeded(tenant.Id, department.Id, deptAdmin.Id, employee.Id, request.Id);
    }

    private static async Task<Result> DecideAsync(AppDbContext db, Guid actor, Guid requestId, long bytes)
    {
        await using (db)
        {
            return await new DecideQuotaRequestCommandHandler(
                    db, new Current(actor), new QuotaApproverRouting(db), new QuotaSourceResolver(db),
                    new NoOpQuotaNotificationService(), new QuotaFeatureGate(db, new Current(actor)),
                    new QuotaAllocationService(db), new ExternalFolderService(db), new NoStorageServiceFactory(),
                    new NoOpQuotaLockMonitor(),
                    NullLogger<DecideQuotaRequestCommandHandler>.Instance)
                .Handle(new DecideQuotaRequestCommand(requestId, bytes), CancellationToken.None);
        }
    }

    /// <summary>Yêu cầu của Employee không cấp quota cho Tenant nên không bao giờ gọi tới provider.</summary>
    private sealed class NoStorageServiceFactory : IStorageServiceFactory
    {
        public IStorageService CreateService(StorageProvider provider) => throw new NotSupportedException();
        public IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson) => throw new NotSupportedException();
    }

    // Test này chỉ kiểm chứng race condition DB thật (RowVersion), không quan tâm notification/email
    // (T-27) — dùng no-op để không phải phụ thuộc SMTP/Notification trong test MySQL container.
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

    private static async Task<Result> RejectAsync(AppDbContext db, Guid actor, Guid requestId, string reason)
    {
        await using (db)
        {
            return await new CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest.RejectQuotaRequestCommandHandler(
                    db, new Current(actor), new QuotaApproverRouting(db), new NoOpQuotaNotificationService(),
                    new QuotaFeatureGate(db, new Current(actor)))
                .Handle(new CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest.RejectQuotaRequestCommand(requestId, reason), CancellationToken.None);
        }
    }

    private static async Task<Result> CancelAsync(AppDbContext db, Guid actor, Guid requestId)
    {
        await using (db)
        {
            return await new CancelQuotaRequestCommandHandler(db, new Current(actor), new QuotaFeatureGate(db, new Current(actor)))
                .Handle(new CancelQuotaRequestCommand(requestId), CancellationToken.None);
        }
    }

    private async Task<(QuotaRequest Request, long EmployeeQuota, int Grants, int Histories)> ReadStateAsync(Seeded s)
    {
        await using var db = mysql.CreateDbContext();
        var request = await db.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == s.RequestId);
        var quota = await db.UserStorageQuotas.AsNoTracking().Where(q => q.UserId == s.EmployeeId).Select(q => q.QuotaBytes).SingleAsync();
        var grants = await db.QuotaGrants.CountAsync(g => g.QuotaRequestId == s.RequestId);
        var histories = await db.QuotaHistories.CountAsync(h => h.QuotaRequestId == s.RequestId);
        return (request, quota, grants, histories);
    }

    [Fact]
    public async Task RowVersionColumn_IsMaintainedByMySqlOnEveryUpdate()
    {
        await using var db = mysql.CreateDbContext();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EXTRA FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                          "AND TABLE_NAME = 'QuotaRequests' AND COLUMN_NAME = 'RowVersion'";
        var extra = (string?)await cmd.ExecuteScalarAsync();
        output.WriteLine($"QuotaRequests.RowVersion EXTRA = '{extra}'");

        Assert.NotNull(extra);
        Assert.Contains("on update CURRENT_TIMESTAMP", extra!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ép thứ tự "đọc cũ": <paramref name="paused"/> đã đọc Pending + qua kiểm tra và bị giữ ngay trước
    /// UPDATE; <paramref name="other"/> chạy trong lúc đó. Bên bị giữ đang cầm khoá trên dòng request
    /// (Decide chạy Serializable; Cancel/Reject đã INSERT QuotaHistory nên giữ khoá FK) nên bên kia không
    /// thể COMMIT trước — chỉ có thể chờ khoá. Đợi tới khi bên kia thật sự chờ khoá (hoặc đã xong) rồi
    /// mới thả. Thắng/thua do InnoDB quyết định (chờ khoá, deadlock → execution strategy retry, RowVersion);
    /// test kiểm bất biến: đúng 1 bên thắng và trạng thái khớp bên thắng.
    /// </summary>
    private async Task<(Result Paused, Result Other)> RunInterleavedAsync(
        Func<PauseBeforeQuotaRequestUpdate, Task<Result>> paused, Func<Task<Result>> other)
    {
        var gate = new PauseBeforeQuotaRequestUpdate();
        var pausedTask = Task.Run(() => paused(gate));
        await gate.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var otherTask = Task.Run(other);
        await WaitUntilLockWaitOrCompletedAsync(otherTask);
        gate.Release.TrySetResult();

        var results = await Task.WhenAll(pausedTask, otherTask);
        output.WriteLine($"paused: {results[0].IsSuccess} {results[0].Error}; other: {results[1].IsSuccess} {results[1].Error}");
        return (results[0], results[1]);
    }

    private async Task WaitUntilLockWaitOrCompletedAsync(Task other)
    {
        await using var db = mysql.CreateDbContext();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!other.IsCompleted && DateTime.UtcNow < deadline)
        {
            var waiting = await db.Database
                .SqlQueryRaw<long>("SELECT COUNT(*) AS `Value` FROM information_schema.innodb_trx WHERE trx_state = 'LOCK WAIT'")
                .SingleAsync();
            if (waiting > 0) return;
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task StaleDecide_InterleavedWithOtherDecide_ExactlyOneWins_StateMatchesWinner()
    {
        var s = await SeedAsync(isTemporary: true);

        var (a, b) = await RunInterleavedAsync(
            gate => DecideAsync(NewContext(gate), s.DepartmentAdminId, s.RequestId, 4 * GB),
            () => DecideAsync(NewContext(), s.DepartmentAdminId, s.RequestId, 1 * GB));

        Assert.True(a.IsSuccess ^ b.IsSuccess, $"A: {a.Error}; B: {b.Error}");
        var loserError = (a.IsFailure ? a : b).Error!;
        Assert.Contains(loserError, new[] { QuotaRequestMessages.ConcurrencyConflict, QuotaRequestMessages.AlreadyDecided });

        var state = await ReadStateAsync(s);
        var granted = a.IsSuccess ? 4 * GB : 1 * GB;
        Assert.Equal(a.IsSuccess ? QuotaRequestStatus.Approved : QuotaRequestStatus.PartiallyApproved, state.Request.Status);
        Assert.Equal(granted, state.Request.ApprovedAdditionalBytes);
        Assert.Equal(EmployeeQuota + granted, state.EmployeeQuota);
        Assert.Equal(1, state.Grants);
        Assert.Equal(1, state.Histories);
    }

    [Fact]
    public async Task StaleDecide_InterleavedWithRequesterCancel_ExactlyOneWins_StateMatchesWinner()
    {
        var s = await SeedAsync(isTemporary: true);

        var (decide, cancel) = await RunInterleavedAsync(
            gate => DecideAsync(NewContext(gate), s.DepartmentAdminId, s.RequestId, 4 * GB),
            () => CancelAsync(NewContext(), s.EmployeeId, s.RequestId));

        Assert.True(decide.IsSuccess ^ cancel.IsSuccess, $"Decide: {decide.Error}; Cancel: {cancel.Error}");

        var state = await ReadStateAsync(s);
        Assert.Equal(decide.IsSuccess ? QuotaRequestStatus.Approved : QuotaRequestStatus.Cancelled, state.Request.Status);
        Assert.Equal(EmployeeQuota + (decide.IsSuccess ? 4 * GB : 0), state.EmployeeQuota);
        Assert.Equal(decide.IsSuccess ? 1 : 0, state.Grants);
        Assert.Equal(1, state.Histories);
    }

    /// <summary>
    /// T-40 rà soát: cặp race Decide/Reject — cùng bất biến như Decide/Cancel: duyệt đã đọc Pending rồi bị
    /// giữ, từ chối chạy chen vào; đúng 1 bên thắng, không bao giờ vừa Rejected vừa tăng quota.
    /// </summary>
    [Fact]
    public async Task StaleDecide_InterleavedWithApproverReject_ExactlyOneWins_StateMatchesWinner()
    {
        var s = await SeedAsync(isTemporary: true);

        var (decide, reject) = await RunInterleavedAsync(
            gate => DecideAsync(NewContext(gate), s.DepartmentAdminId, s.RequestId, 4 * GB),
            () => RejectAsync(NewContext(), s.DepartmentAdminId, s.RequestId, "Không còn hạn mức"));

        Assert.True(decide.IsSuccess ^ reject.IsSuccess, $"Decide: {decide.Error}; Reject: {reject.Error}");

        var state = await ReadStateAsync(s);
        Assert.Equal(decide.IsSuccess ? QuotaRequestStatus.Approved : QuotaRequestStatus.Rejected, state.Request.Status);
        Assert.Equal(EmployeeQuota + (decide.IsSuccess ? 4 * GB : 0), state.EmployeeQuota);
        Assert.Equal(decide.IsSuccess ? 1 : 0, state.Grants);
        Assert.Equal(1, state.Histories);
    }

    [Fact]
    public async Task StaleCancel_InterleavedWithApproverDecide_ExactlyOneWins_StateMatchesWinner()
    {
        var s = await SeedAsync(isTemporary: false);

        var (cancel, decide) = await RunInterleavedAsync(
            gate => CancelAsync(NewContext(gate), s.EmployeeId, s.RequestId),
            () => DecideAsync(NewContext(), s.DepartmentAdminId, s.RequestId, 4 * GB));

        Assert.True(decide.IsSuccess ^ cancel.IsSuccess, $"Decide: {decide.Error}; Cancel: {cancel.Error}");

        var state = await ReadStateAsync(s);
        Assert.Equal(decide.IsSuccess ? QuotaRequestStatus.Approved : QuotaRequestStatus.Cancelled, state.Request.Status);
        Assert.Equal(EmployeeQuota + (decide.IsSuccess ? 4 * GB : 0), state.EmployeeQuota);
        Assert.Equal(1, state.Histories);
    }

    /// <summary>
    /// 2 thao tác thật sự song song (Task.WhenAll, 2 context/connection), không ép thứ tự, lặp nhiều vòng.
    /// Tuỳ thời điểm, bên thua bị chặn bởi RowVersion, bởi kiểm tra Status, hoặc bởi deadlock InnoDB
    /// (được execution strategy retry → đọc lại → Status != Pending). Bất biến: đúng 1 bên thắng, quota
    /// tăng đúng 1 lần, chỉ 1 grant/1 history.
    /// </summary>
    [Fact]
    public async Task NaturalRace_TwoParallelDecides_Repeated_AlwaysExactlyOneWins()
    {
        var outcomes = new Dictionary<string, int>();
        for (var i = 0; i < 15; i++)
        {
            var s = await SeedAsync(isTemporary: true);
            var results = await Task.WhenAll(
                Task.Run(() => DecideAsync(NewContext(), s.DepartmentAdminId, s.RequestId, 3 * GB)),
                Task.Run(() => DecideAsync(NewContext(), s.DepartmentAdminId, s.RequestId, 3 * GB)));

            Assert.Equal(1, results.Count(r => r.IsSuccess));
            var loserError = results.Single(r => r.IsFailure).Error!;
            Assert.Contains(loserError, new[] { QuotaRequestMessages.ConcurrencyConflict, QuotaRequestMessages.AlreadyDecided });
            outcomes[loserError] = outcomes.GetValueOrDefault(loserError) + 1;

            var state = await ReadStateAsync(s);
            Assert.Equal(EmployeeQuota + 3 * GB, state.EmployeeQuota);
            Assert.Equal(1, state.Grants);
            Assert.Equal(1, state.Histories);
        }

        foreach (var (error, count) in outcomes)
        {
            output.WriteLine($"{count}x loser: {error}");
        }
    }

    [Fact]
    public async Task NaturalRace_ParallelDecideAndCancel_Repeated_AlwaysExactlyOneWins()
    {
        for (var i = 0; i < 15; i++)
        {
            var s = await SeedAsync(isTemporary: false);
            var results = await Task.WhenAll(
                Task.Run(() => DecideAsync(NewContext(), s.DepartmentAdminId, s.RequestId, 4 * GB)),
                Task.Run(() => CancelAsync(NewContext(), s.EmployeeId, s.RequestId)));

            Assert.Equal(1, results.Count(r => r.IsSuccess));
            var state = await ReadStateAsync(s);
            if (results[0].IsSuccess)
            {
                Assert.Equal(QuotaRequestStatus.Approved, state.Request.Status);
                Assert.Equal(EmployeeQuota + 4 * GB, state.EmployeeQuota);
            }
            else
            {
                Assert.Equal(QuotaRequestStatus.Cancelled, state.Request.Status);
                Assert.Equal(EmployeeQuota, state.EmployeeQuota);
            }

            Assert.Equal(1, state.Histories);
            output.WriteLine($"vòng {i}: winner={(results[0].IsSuccess ? "Decide" : "Cancel")}, loser='{results.Single(r => r.IsFailure).Error}'");
        }
    }
}
