using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota;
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

[CollectionDefinition("Quota reminder/escalation MySQL", DisableParallelization = true)]
public sealed class QuotaReminderEscalationMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Nhắc Pending quá 3 ngày (chặn nhắc lặp &lt; 24h) tới mọi người duyệt đủ quyền, và leo thang quá hạn 7 ngày
/// theo cơ cấu tổ chức (đặt cờ, báo cấp trên, không đổi ApproverId) — trên MySQL thật (container Docker) vì
/// cả 2 worker dùng <c>ExecuteUpdateAsync</c> để claim an toàn (EF InMemory provider không hỗ trợ).
/// </summary>
[Collection("Quota reminder/escalation MySQL")]
public sealed class QuotaRequestReminderAndEscalationWorkerIntegrationTests(MySqlFixture mysql)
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

    private async Task<Seeded> SeedAsync()
    {
        await using var db = mysql.CreateDbContext();
        var tenantAdminRole = await RoleAsync(db, QuotaAccountRoles.TenantAdmin);
        var deptAdminRole = await RoleAsync(db, QuotaAccountRoles.DepartmentAdmin);
        var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);

        var tenant = new Tenant(Guid.NewGuid(), "Reminder/Escalation", "G" + Guid.NewGuid().ToString("N")[..10], 100 * GB);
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
            Id = Guid.NewGuid(), UserId = employee.Id, DepartmentId = department.Id, QuotaBytes = 1 * GB
        });
        await db.SaveChangesAsync();

        return new Seeded(tenant.Id, department.Id, tenantAdmin.Id, deptAdmin.Id, employee.Id);
    }

    private static async Task<QuotaRequest> AddPendingRequestAsync(
        AppDbContext db, Guid approverId, Guid requesterId, DateTime createdAt, DateTime? lastReminderSentAt = null,
        bool escalatedForOverdue = false)
    {
        var request = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requesterId,
            ApproverId = approverId,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1 * GB,
            RequestedAdditionalBytes = 2 * GB,
            IsTemporary = false,
            Reason = "reminder/escalation test",
            Status = QuotaRequestStatus.Pending,
            LastReminderSentAt = lastReminderSentAt,
            EscalatedForOverdue = escalatedForOverdue
        };
        db.QuotaRequests.Add(request);
        await db.SaveChangesAsync();

        // CreatedAt là của BaseEntity, set sau khi Add để ghi đè giá trị mặc định lúc tạo entity.
        await db.QuotaRequests.Where(r => r.Id == request.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, createdAt));

        return request;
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

    // Các test trong class này CHIA SẺ 1 DB container (MySqlFixture dùng chung cho cả class, không reset
    // giữa các [Fact]) — nên CountingQuotaNotificationService đếm theo TỪNG request cụ thể (bằng Id) thay
    // vì đếm tổng toàn bộ DB, để không bị ảnh hưởng bởi dữ liệu Pending còn sót lại từ các test khác.
    private sealed class CountingQuotaNotificationService : IQuotaNotificationService
    {
        private readonly Dictionary<Guid, int> _reminderCallsByRequestId = new();
        private readonly Dictionary<Guid, int> _escalatedCallsByRequestId = new();
        private readonly List<(Guid RequestId, Guid NewApproverId, Guid OldApproverId)> _escalated = new();
        private readonly List<(Guid RequestId, Guid ApproverId)> _reminded = new();

        public Task NotifyQuotaRequestCreatedAsync(QuotaRequest request, User approver, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestPartiallyApprovedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestRejectedAsync(QuotaRequest request, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaRequestAutoCancelledAsync(QuotaRequest request, User requester, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyQuotaGrantExpiredAsync(QuotaGrant grant, User requester, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task NotifyQuotaRequestReminderAsync(QuotaRequest request, User approver, CancellationToken cancellationToken = default)
        {
            lock (_reminderCallsByRequestId)
            {
                _reminderCallsByRequestId[request.Id] = _reminderCallsByRequestId.GetValueOrDefault(request.Id) + 1;
                _reminded.Add((request.Id, approver.Id));
            }
            return Task.CompletedTask;
        }

        public Task NotifyQuotaRequestEscalatedAsync(QuotaRequest request, User newApprover, User oldApprover, CancellationToken cancellationToken = default)
        {
            lock (_escalatedCallsByRequestId)
            {
                _escalatedCallsByRequestId[request.Id] = _escalatedCallsByRequestId.GetValueOrDefault(request.Id) + 1;
                _escalated.Add((request.Id, newApprover.Id, oldApprover.Id));
            }
            return Task.CompletedTask;
        }

        public int ReminderCallCountFor(Guid requestId) => _reminderCallsByRequestId.GetValueOrDefault(requestId);

        public int EscalatedCallCountFor(Guid requestId) => _escalatedCallsByRequestId.GetValueOrDefault(requestId);

        public List<(Guid RequestId, Guid NewApproverId, Guid OldApproverId)> EscalatedFor(Guid requestId)
        {
            lock (_escalatedCallsByRequestId) { return _escalated.Where(e => e.RequestId == requestId).ToList(); }
        }

        public List<Guid> ReminderRecipientsFor(Guid requestId)
        {
            lock (_reminderCallsByRequestId) { return _reminded.Where(e => e.RequestId == requestId).Select(e => e.ApproverId).ToList(); }
        }
    }

    private static QuotaRequestReminderWorker CreateReminderWorker(MySqlFixture mysql, IQuotaNotificationService? notificationService = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => mysql.CreateDbContext());
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IQuotaApproverRouting, QuotaApproverRouting>();
        services.AddScoped(_ => notificationService ?? new NoOpQuotaNotificationService());
        var provider = services.BuildServiceProvider();
        return new QuotaRequestReminderWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<QuotaRequestReminderWorker>.Instance);
    }

    private static QuotaRequestEscalationWorker CreateEscalationWorker(MySqlFixture mysql, IQuotaNotificationService? notificationService = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => mysql.CreateDbContext());
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IQuotaApproverRouting, QuotaApproverRouting>();
        services.AddScoped(_ => notificationService ?? new NoOpQuotaNotificationService());
        var provider = services.BuildServiceProvider();
        return new QuotaRequestEscalationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<QuotaRequestEscalationWorker>.Instance);
    }

    // ---------- T-28: reminder ----------

    [Fact]
    public async Task PendingOverThreeDays_NeverReminded_GetsRemindedOnce_T28()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-4));
        }

        var counting = new CountingQuotaNotificationService();
        var worker = CreateReminderWorker(mysql, counting);
        await worker.ProcessDueRemindersAsync(CancellationToken.None);

        Assert.Equal(1, counting.ReminderCallCountFor(request.Id));

        await using var verify = mysql.CreateDbContext();
        var reminded = await verify.QuotaRequests.AsNoTracking().Where(r => r.Id == request.Id)
            .Select(r => r.LastReminderSentAt).SingleAsync();
        Assert.NotNull(reminded);
    }

    [Fact]
    public async Task RunningReminderWorkerTwiceWithin24Hours_DoesNotRemindTwice_T28()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-4));
        }

        var counting = new CountingQuotaNotificationService();
        var worker1 = CreateReminderWorker(mysql, counting);
        await worker1.ProcessDueRemindersAsync(CancellationToken.None);
        var worker2 = CreateReminderWorker(mysql, counting);
        await worker2.ProcessDueRemindersAsync(CancellationToken.None);

        // Claim WHERE LastReminderSentAt == null || <= now-24h chặn lần chạy thứ 2 ngay trong vòng 24h.
        Assert.Equal(1, counting.ReminderCallCountFor(request.Id));
    }

    [Fact]
    public async Task PendingOverThreeDays_RemindedMoreThan24HoursAgo_GetsRemindedAgain_T28()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(
                db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-4),
                lastReminderSentAt: DateTime.UtcNow.AddHours(-25));
        }

        var counting = new CountingQuotaNotificationService();
        var worker = CreateReminderWorker(mysql, counting);
        await worker.ProcessDueRemindersAsync(CancellationToken.None);

        Assert.Equal(1, counting.ReminderCallCountFor(request.Id));
    }

    /// <summary>
    /// T-41 rà soát: mốc biên đúng 3 ngày. Worker dùng <c>CreatedAt &lt;= now.AddDays(-3)</c>. CreatedAt được
    /// set bằng đúng UtcNow.AddDays(-3) ngay trước khi gọi worker; vài tick trôi qua tới lúc worker đọc "now"
    /// thật khiến createdBefore nhích muộn hơn CreatedAt gốc đúng bằng khoảng tick đó, nên CreatedAt luôn rơi
    /// vào phía "đủ 3 ngày" của &lt;= — đúng kỳ vọng "đủ 3 ngày là được nhắc", khác với test hiện có (4 ngày,
    /// quá hạn rõ) ở chỗ đây là biên gần nhất có thể đạt được mà không cần IClock giả lập.
    /// </summary>
    [Fact]
    public async Task PendingExactlyThreeDays_GetsReminded_T28_Boundary()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-3));
        }

        var counting = new CountingQuotaNotificationService();
        var worker = CreateReminderWorker(mysql, counting);
        await worker.ProcessDueRemindersAsync(CancellationToken.None);

        Assert.Equal(1, counting.ReminderCallCountFor(request.Id));
    }

    [Fact]
    public async Task PendingUnderThreeDays_IsNotReminded_T28()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-1));
        }

        var counting = new CountingQuotaNotificationService();
        var worker = CreateReminderWorker(mysql, counting);
        await worker.ProcessDueRemindersAsync(CancellationToken.None);

        Assert.Equal(0, counting.ReminderCallCountFor(request.Id));
    }

    // ---------- Escalation theo cơ cấu tổ chức ----------

    private async Task<Guid> AddSystemAdminAsync()
    {
        await using var db = mysql.CreateDbContext();
        var role = await RoleAsync(db, QuotaAccountRoles.SystemAdmin);
        var sysAdmin = new User(null, null, $"sa-{Guid.NewGuid():N}@example.test", "S", "A", null);
        db.Users.Add(sysAdmin);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), sysAdmin.Id, role.Id));
        await db.SaveChangesAsync();
        return sysAdmin.Id;
    }

    [Fact]
    public async Task Overdue_employee_request_is_flagged_and_tenant_admins_notified_without_changing_approver()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        var escalated = counting.EscalatedFor(request.Id);
        var call = Assert.Single(escalated);
        Assert.Equal(s.TenantAdminId, call.NewApproverId);
        Assert.Equal(s.DepartmentAdminId, call.OldApproverId);

        await using var verify = mysql.CreateDbContext();
        var updated = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal(s.DepartmentAdminId, updated.ApproverId);
        Assert.True(updated.EscalatedForOverdue);
        Assert.Equal(QuotaRequestStatus.Pending, updated.Status);

        var history = await verify.QuotaHistories.AsNoTracking()
            .SingleAsync(h => h.QuotaRequestId == request.Id && h.EventType == QuotaHistoryEventType.Escalated);
        Assert.Equal($"Leo thang do quá hạn xử lý ({QuotaRequestConstants.EscalationDays} ngày).", history.Note);
    }

    [Fact]
    public async Task Overdue_department_admin_request_notifies_system_admin()
    {
        var s = await SeedAsync();
        var sysAdminId = await AddSystemAdminAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.TenantAdminId, s.DepartmentAdminId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        var escalated = counting.EscalatedFor(request.Id);
        Assert.Contains(escalated, c => c.NewApproverId == sysAdminId && c.OldApproverId == s.TenantAdminId);
        Assert.DoesNotContain(escalated, c => c.NewApproverId == s.TenantAdminId);

        await using var verify = mysql.CreateDbContext();
        var updated = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal(s.TenantAdminId, updated.ApproverId);
        Assert.True(updated.EscalatedForOverdue);
    }

    [Fact]
    public async Task Overdue_tenant_admin_request_is_skipped()
    {
        var s = await SeedAsync();
        var sysAdminId = await AddSystemAdminAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, sysAdminId, s.TenantAdminId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        Assert.Empty(counting.EscalatedFor(request.Id));

        await using var verify = mysql.CreateDbContext();
        var updated = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.False(updated.EscalatedForOverdue);
        Assert.Equal(0, await verify.QuotaHistories.CountAsync(h => h.QuotaRequestId == request.Id));
    }

    [Fact]
    public async Task Overdue_vacant_department_request_is_flagged_and_tenant_admin_notified_again()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            // Phòng ban không có DepartmentAdmin: yêu cầu được định tuyến thẳng cho TenantAdmin.
            var vacant = new Department(Guid.NewGuid(), s.TenantId, "Vacant", "VAC") { QuotaBytes = 5 * GB };
            db.Departments.Add(vacant);
            var employeeRole = await RoleAsync(db, QuotaAccountRoles.Employee);
            var employee = new User(s.TenantId, vacant.Id, $"ev-{Guid.NewGuid():N}@example.test", "E", "V", null);
            db.Users.Add(employee);
            db.UserRoles.Add(new UserRole(Guid.NewGuid(), employee.Id, employeeRole.Id));
            await db.SaveChangesAsync();

            request = await AddPendingRequestAsync(db, s.TenantAdminId, employee.Id, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        var call = Assert.Single(counting.EscalatedFor(request.Id));
        Assert.Equal(s.TenantAdminId, call.NewApproverId);
        Assert.Equal(s.TenantAdminId, call.OldApproverId);

        await using var verify = mysql.CreateDbContext();
        var updated = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.True(updated.EscalatedForOverdue);
        Assert.Equal(s.TenantAdminId, updated.ApproverId);
    }

    [Fact]
    public async Task Escalation_runs_once_per_request_across_two_worker_runs()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        Assert.Single(counting.EscalatedFor(request.Id));

        await using var verify = mysql.CreateDbContext();
        Assert.Equal(1, await verify.QuotaHistories.CountAsync(
            h => h.QuotaRequestId == request.Id && h.EventType == QuotaHistoryEventType.Escalated));
    }

    [Fact]
    public async Task Reminder_after_escalation_goes_to_both_levels()
    {
        var s = await SeedAsync();
        QuotaRequest request;
        await using (var db = mysql.CreateDbContext())
        {
            request = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);
        await CreateReminderWorker(mysql, counting).ProcessDueRemindersAsync(CancellationToken.None);

        var recipients = counting.ReminderRecipientsFor(request.Id);
        Assert.Contains(s.DepartmentAdminId, recipients);
        Assert.Contains(s.TenantAdminId, recipients);
    }

    /// <summary>
    /// Request không cần/không thể leo thang (đã leo thang; yêu cầu của TenantAdmin) không được chiếm slot
    /// Take(100) của request thật sự cần leo thang — điều kiện được lọc trong SQL trước Take.
    /// </summary>
    [Fact]
    public async Task MoreThan100OlderNonActionablePending_DoNotStarveRequestThatNeedsEscalation()
    {
        var s = await SeedAsync();
        var sysAdminId = await AddSystemAdminAsync();
        var marker = "I-5 filler " + Guid.NewGuid().ToString("N");
        QuotaRequest target;
        await using (var db = mysql.CreateDbContext())
        {
            for (var i = 0; i < 110; i++)
            {
                // Đã leo thang rồi.
                db.QuotaRequests.Add(NewPending(s.DepartmentAdminId, s.EmployeeId, marker, escalatedForOverdue: true));
                // Quá hạn nhưng là yêu cầu của TenantAdmin -> không có cấp trên để leo thang.
                db.QuotaRequests.Add(NewPending(sysAdminId, s.TenantAdminId, marker, escalatedForOverdue: false));
            }
            await db.SaveChangesAsync();
            await db.QuotaRequests.Where(r => r.Reason == marker)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, DateTime.UtcNow.AddDays(-30)));

            target = await AddPendingRequestAsync(db, s.DepartmentAdminId, s.EmployeeId, DateTime.UtcNow.AddDays(-8));
        }

        var counting = new CountingQuotaNotificationService();
        await CreateEscalationWorker(mysql, counting).ProcessDueEscalationsAsync(CancellationToken.None);

        Assert.Single(counting.EscalatedFor(target.Id));
        await using var verify = mysql.CreateDbContext();
        var updated = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == target.Id);
        Assert.True(updated.EscalatedForOverdue);

        // Dọn filler để không ảnh hưởng các test khác dùng chung DB container.
        await verify.QuotaRequests.Where(r => r.Reason == marker)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, QuotaRequestStatus.Cancelled));
    }

    private static QuotaRequest NewPending(Guid approverId, Guid requesterId, string reason, bool escalatedForOverdue) => new()
    {
        Id = Guid.NewGuid(),
        RequesterId = requesterId,
        ApproverId = approverId,
        QuotaType = "Storage",
        CurrentQuotaBytes = 1 * GB,
        RequestedAdditionalBytes = 2 * GB,
        IsTemporary = false,
        Reason = reason,
        Status = QuotaRequestStatus.Pending,
        EscalatedForOverdue = escalatedForOverdue
    };
}
