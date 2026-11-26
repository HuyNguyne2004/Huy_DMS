using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Queries.GetPendingQuotaRequestsForApprover;
using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaHistory;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Departments;

/// <summary>
/// Task 4: TenantAdmin không thấy dung lượng từng nhân viên (phòng không khuyết).
/// </summary>
public class TenantAdminPerUserQuotaHiddenTests
{
    // ── Seed helpers ──────────────────────────────────────────────────────────

    private record SeedResult(
        Tenant Tenant,
        Department Dept,
        User TenantAdmin,
        User Lead,
        User Employee,
        QuotaHistory EmployeeHistory,
        QuotaHistory LeadHistory,
        QuotaHistory TenantAdminHistory,
        QuotaRequest PendingRequest);

    private static async Task<SeedResult> SeedAsync(Infrastructure.Persistence.AppDbContext ctx)
    {
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên tổ chức");
        var deptAdminRole   = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole    = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        ctx.Roles.AddRange(tenantAdminRole, deptAdminRole, employeeRole);

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 200L << 30)
        {
            QuotaRequestFeatureEnabled = true
        };
        ctx.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "IT", "IT");
        dept.StorageQuotaBytes = 10L << 30;
        ctx.Departments.Add(dept);

        var tenantAdmin = new User(tenant.Id, null, "ta@acme.com", "Admin", "User", null)
        {
            IsActive = true
        };
        ctx.Users.Add(tenantAdmin);
        ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), tenantAdmin.Id, tenantAdminRole.Id));

        var lead = new User(tenant.Id, dept.Id, "lead@acme.com", "Lead", "User", null)
        {
            IsActive = true
        };
        ctx.Users.Add(lead);
        ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), lead.Id, deptAdminRole.Id));

        var employee = new User(tenant.Id, dept.Id, "emp@acme.com", "Emp", "User", null)
        {
            IsActive = true
        };
        ctx.Users.Add(employee);
        ctx.UserRoles.Add(new UserRole(Guid.NewGuid(), employee.Id, employeeRole.Id));

        await ctx.SaveChangesAsync();

        var empHistory = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = employee.Id,
            EventType = QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 1024,
            OccurredAt = DateTime.UtcNow
        };
        var leadHistory = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = lead.Id,
            EventType = QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 2048,
            OccurredAt = DateTime.UtcNow
        };
        var taHistory = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = tenantAdmin.Id,
            EventType = QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 4096,
            OccurredAt = DateTime.UtcNow
        };
        ctx.QuotaHistories.AddRange(empHistory, leadHistory, taHistory);

        // Pending quota request from employee, approved by tenantAdmin
        var pendingRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = employee.Id,
            ApproverId = tenantAdmin.Id,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1024,
            RequestedAdditionalBytes = 512,
            IsTemporary = false,
            Reason = "Need more space",
            Status = QuotaRequestStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            EscalatedForOverdue = true // escalated to TenantAdmin
        };
        ctx.QuotaRequests.Add(pendingRequest);

        await ctx.SaveChangesAsync();
        return new SeedResult(tenant, dept, tenantAdmin, lead, employee,
            empHistory, leadHistory, taHistory, pendingRequest);
    }

    private static ICurrentUserService MockTenantAdmin(Guid userId, Guid tenantId)
    {
        var svc = new Mock<ICurrentUserService>();
        svc.Setup(s => s.UserId).Returns(userId);
        svc.Setup(s => s.TenantId).Returns(tenantId);
        svc.Setup(s => s.Role).Returns("TenantAdmin");
        svc.Setup(s => s.IsAuthenticated).Returns(true);
        return svc.Object;
    }

    private static IDepartmentAuthority MockAuthority(Guid tenantAdminId, IReadOnlyList<Guid> interimDeptIds)
    {
        var mock = new Mock<IDepartmentAuthority>();
        mock.Setup(m => m.GetInterimDepartmentIdsAsync(tenantAdminId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(interimDeptIds);
        return mock.Object;
    }

    // ── History tests ─────────────────────────────────────────────────────────

    [Fact]
    public async Task History_TenantAdmin_NotVacant_ExcludesEmployeeRows()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var currentUser = MockTenantAdmin(seed.TenantAdmin.Id, seed.Tenant.Id);
        // Dept has a lead → NOT vacant, so GetInterimDepartmentIdsAsync returns empty
        var authority = MockAuthority(seed.TenantAdmin.Id, Array.Empty<Guid>());

        var handler = new GetQuotaHistoryQueryHandler(
            ctx, currentUser, new QuotaFeatureGate(ctx, currentUser), authority);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var accountIds = result.Value!.Items.Select(h => h.AccountId).ToList();
        accountIds.Should().NotContain(seed.Employee.Id, "nhân viên phòng không khuyết không được xuất hiện");
        accountIds.Should().Contain(seed.TenantAdmin.Id, "TenantAdmin thấy hàng của chính mình");
        accountIds.Should().Contain(seed.Lead.Id, "DepartmentAdmin có quyền cao → TenantAdmin thấy");
    }

    [Fact]
    public async Task History_TenantAdmin_Vacant_IncludesThatDeptEmployees()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var currentUser = MockTenantAdmin(seed.TenantAdmin.Id, seed.Tenant.Id);
        // Dept is vacant → GetInterimDepartmentIdsAsync returns that dept
        var authority = MockAuthority(seed.TenantAdmin.Id, new[] { seed.Dept.Id });

        var handler = new GetQuotaHistoryQueryHandler(
            ctx, currentUser, new QuotaFeatureGate(ctx, currentUser), authority);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var accountIds = result.Value!.Items.Select(h => h.AccountId).ToList();
        accountIds.Should().Contain(seed.Employee.Id, "phòng khuyết → TenantAdmin tạm quản lý nên thấy nhân viên");
    }

    [Fact]
    public async Task History_TenantAdmin_AfterLeadAssigned_ExcludesAgain()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var currentUser = MockTenantAdmin(seed.TenantAdmin.Id, seed.Tenant.Id);
        // Lead re-assigned → dept is no longer vacant
        var authority = MockAuthority(seed.TenantAdmin.Id, Array.Empty<Guid>());

        var handler = new GetQuotaHistoryQueryHandler(
            ctx, currentUser, new QuotaFeatureGate(ctx, currentUser), authority);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var accountIds = result.Value!.Items.Select(h => h.AccountId).ToList();
        accountIds.Should().NotContain(seed.Employee.Id, "sau khi có TP mới, nhân viên không còn xuất hiện");
    }

    // ── Pending quota tests ───────────────────────────────────────────────────

    [Fact]
    public async Task Pending_Escalated_TenantAdmin_HidesCurrentQuota_KeepsRequested()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var currentUser = MockTenantAdmin(seed.TenantAdmin.Id, seed.Tenant.Id);
        // NOT vacant → TenantAdmin must not see CurrentQuotaBytes
        var authority = MockAuthority(seed.TenantAdmin.Id, Array.Empty<Guid>());

        var routingMock = new Mock<IQuotaApproverRouting>();
        var scope = new ApproverScope(seed.TenantAdmin.Id, QuotaAccountRoles.TenantAdmin, seed.Tenant.Id, null);
        routingMock.Setup(r => r.GetScopeAsync(seed.TenantAdmin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(scope);
        routingMock.Setup(r => r.ApplyActionableFilter(It.IsAny<IQueryable<QuotaRequest>>(), scope))
            .Returns<IQueryable<QuotaRequest>, ApproverScope>((q, _) =>
                q.Where(r => r.ApproverId == seed.TenantAdmin.Id && r.Status == QuotaRequestStatus.Pending));

        var sourceMock = new Mock<IQuotaSourceResolver>();
        sourceMock.Setup(s => s.ResolveAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(Application.Common.Models.Result<QuotaSource>.Success(
                new QuotaSource(QuotaOwnerKind.User, seed.Employee.Id, 1024L, null, null, null)));

        var handler = new GetPendingQuotaRequestsForApproverQueryHandler(
            ctx, currentUser, new QuotaFeatureGate(ctx, currentUser), routingMock.Object, sourceMock.Object, authority);

        var result = await handler.Handle(new GetPendingQuotaRequestsForApproverQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!.FirstOrDefault(d => d.RequesterId == seed.Employee.Id);
        dto.Should().NotBeNull("pending request from employee should appear");
        dto!.CurrentQuotaBytes.Should().BeNull("phòng không khuyết → ẩn CurrentQuotaBytes");
        dto.RequestedAdditionalBytes.Should().Be(512, "RequestedAdditionalBytes luôn hiển thị");
    }

    [Fact]
    public async Task Pending_Vacant_TenantAdmin_ShowsCurrentQuota()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var currentUser = MockTenantAdmin(seed.TenantAdmin.Id, seed.Tenant.Id);
        // Dept IS vacant → TenantAdmin is interim → show CurrentQuotaBytes
        var authority = MockAuthority(seed.TenantAdmin.Id, new[] { seed.Dept.Id });

        var routingMock = new Mock<IQuotaApproverRouting>();
        var scope = new ApproverScope(seed.TenantAdmin.Id, QuotaAccountRoles.TenantAdmin, seed.Tenant.Id, null);
        routingMock.Setup(r => r.GetScopeAsync(seed.TenantAdmin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(scope);
        routingMock.Setup(r => r.ApplyActionableFilter(It.IsAny<IQueryable<QuotaRequest>>(), scope))
            .Returns<IQueryable<QuotaRequest>, ApproverScope>((q, _) =>
                q.Where(r => r.ApproverId == seed.TenantAdmin.Id && r.Status == QuotaRequestStatus.Pending));

        var sourceMock = new Mock<IQuotaSourceResolver>();
        sourceMock.Setup(s => s.ResolveAsync(It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(Application.Common.Models.Result<QuotaSource>.Success(
                new QuotaSource(QuotaOwnerKind.User, seed.Employee.Id, 1024L, null, null, null)));

        var handler = new GetPendingQuotaRequestsForApproverQueryHandler(
            ctx, currentUser, new QuotaFeatureGate(ctx, currentUser), routingMock.Object, sourceMock.Object, authority);

        var result = await handler.Handle(new GetPendingQuotaRequestsForApproverQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!.FirstOrDefault(d => d.RequesterId == seed.Employee.Id);
        dto.Should().NotBeNull();
        dto!.CurrentQuotaBytes.Should().Be(1024, "phòng khuyết → TenantAdmin tạm quản lý → thấy CurrentQuotaBytes");
    }
}
