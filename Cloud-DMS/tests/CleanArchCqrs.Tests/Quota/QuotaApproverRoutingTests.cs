using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>Định tuyến người duyệt yêu cầu quota theo cơ cấu tổ chức (không theo CreatedByUserId).</summary>
public class QuotaApproverRoutingTests
{
    private static (AppDbContext Ctx, QuotaApprovalTestSeed Seed, QuotaApproverRouting Routing) Create()
    {
        var ctx = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(ctx, seed);
        return (ctx, seed, new QuotaApproverRouting(ctx));
    }

    private static QuotaRequest NewRequest(AppDbContext ctx, Guid requesterId)
        => QuotaApprovalTestSeed.AddPendingRequest(ctx, requesterId, Guid.NewGuid(), 1024);

    private static async Task<List<Guid>> VisibleTo(AppDbContext ctx, QuotaApproverRouting routing, Guid userId)
    {
        var scope = await routing.GetScopeAsync(userId, CancellationToken.None);
        scope.Should().NotBeNull($"user {userId} phải có scope người duyệt");
        return await routing.ApplyActionableFilter(ctx.QuotaRequests, scope!).Select(r => r.Id).ToListAsync();
    }

    private static void SetActive(AppDbContext ctx, Guid userId, bool active)
    {
        ctx.Users.Single(u => u.Id == userId).IsActive = active;
        ctx.SaveChanges();
    }

    [Fact]
    public async Task Employee_request_visible_to_department_admin_even_when_created_by_tenant_admin()
    {
        var (ctx, s, routing) = Create();
        ctx.Users.Single(u => u.Id == s.EmployeeId).CreatedByUserId = s.TenantAdminId;
        ctx.SaveChanges();
        var request = NewRequest(ctx, s.EmployeeId);

        (await VisibleTo(ctx, routing, s.DepartmentAdminId)).Should().Contain(request.Id);
        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().NotContain(request.Id);
    }

    [Fact]
    public async Task Employee_request_not_visible_to_other_department_admin()
    {
        var (ctx, s, routing) = Create();
        NewRequest(ctx, s.EmployeeId);

        (await VisibleTo(ctx, routing, s.OtherDepartmentAdminId)).Should().BeEmpty();
    }

    [Fact]
    public async Task Employee_request_visible_to_tenant_admin_when_department_has_no_active_admin()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.DepartmentAdminId, false);

        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);
        (await routing.GetScopeAsync(s.DepartmentAdminId, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Vacant_department_request_moves_to_new_head_once_activated()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.DepartmentAdminId, false);
        var newHead = QuotaApprovalTestSeed.AddAccount(
            ctx, s.TenantId, s.DepartmentId, QuotaAccountRoles.DepartmentAdmin, isActive: false);

        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);

        SetActive(ctx, newHead, true);

        (await VisibleTo(ctx, routing, newHead)).Should().Contain(request.Id);
        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().NotContain(request.Id);
    }

    [Fact]
    public async Task Escalated_employee_request_visible_to_both_department_admin_and_tenant_admin()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        request.EscalatedForOverdue = true;
        ctx.SaveChanges();

        (await VisibleTo(ctx, routing, s.DepartmentAdminId)).Should().Contain(request.Id);
        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);
    }

    [Fact]
    public async Task Department_admin_request_visible_to_tenant_admin_only_until_escalated()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.DepartmentAdminId);

        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);
        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().NotContain(request.Id);

        request.EscalatedForOverdue = true;
        ctx.SaveChanges();

        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);
        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().Contain(request.Id);
    }

    [Fact]
    public async Task Department_admin_request_visible_to_system_admin_when_tenant_has_no_active_admin()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.DepartmentAdminId);
        SetActive(ctx, s.TenantAdminId, false);

        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().Contain(request.Id);
    }

    [Fact]
    public async Task Employee_request_visible_to_system_admin_when_department_and_tenant_both_vacant()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.DepartmentAdminId, false);
        SetActive(ctx, s.TenantAdminId, false);

        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().Contain(request.Id);
        (await routing.GetEligibleApproversAsync(request.Id, CancellationToken.None))
            .Select(u => u.Id).Should().BeEquivalentTo(new[] { s.SystemAdminId });
    }

    [Fact]
    public async Task Employee_request_not_visible_to_system_admin_when_only_department_is_vacant()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        request.EscalatedForOverdue = true;
        ctx.SaveChanges();
        SetActive(ctx, s.DepartmentAdminId, false);

        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().NotContain(request.Id);
    }

    [Fact]
    public async Task Tenant_admin_request_visible_to_system_admin()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.TenantAdminId);

        (await VisibleTo(ctx, routing, s.SystemAdminId)).Should().Contain(request.Id);
    }

    [Fact]
    public async Task Other_tenant_admin_never_sees_requests_of_this_tenant()
    {
        var (ctx, s, routing) = Create();
        NewRequest(ctx, s.EmployeeId);
        NewRequest(ctx, s.OtherEmployeeId);
        NewRequest(ctx, s.DepartmentAdminId);
        NewRequest(ctx, s.TenantAdminId);
        NewRequest(ctx, QuotaApprovalTestSeed.AddAccount(ctx, s.TenantId, null, QuotaAccountRoles.Employee));
        SetActive(ctx, s.DepartmentAdminId, false);
        SetActive(ctx, s.OtherDepartmentAdminId, false);

        (await VisibleTo(ctx, routing, s.OtherTenantAdminId)).Should().BeEmpty();
        (await VisibleTo(ctx, routing, s.OtherTenantDepartmentAdminId)).Should().BeEmpty();
    }

    [Fact]
    public async Task Inactive_requester_request_is_hidden()
    {
        var (ctx, s, routing) = Create();
        NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.EmployeeId, false);

        (await VisibleTo(ctx, routing, s.DepartmentAdminId)).Should().BeEmpty();
        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().BeEmpty();
    }

    [Fact]
    public async Task User_with_tenant_admin_and_department_admin_roles_cannot_act_on_own_request_and_is_not_department_head()
    {
        var (ctx, s, routing) = Create();
        var hybrid = QuotaApprovalTestSeed.AddAccount(
            ctx, s.TenantId, s.DepartmentId, QuotaAccountRoles.TenantAdmin,
            isActive: true, QuotaAccountRoles.DepartmentAdmin);
        var own = NewRequest(ctx, hybrid);

        (await VisibleTo(ctx, routing, hybrid)).Should().NotContain(own.Id);

        var employeeRequest = NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.DepartmentAdminId, false);

        // Người lai (role cao nhất TenantAdmin) không được tính là trưởng phòng → request hiện ở TenantAdmin.
        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(employeeRequest.Id);
    }

    [Fact]
    public async Task Department_less_requester_request_visible_to_tenant_admin()
    {
        var (ctx, s, routing) = Create();
        var loner = QuotaApprovalTestSeed.AddAccount(ctx, s.TenantId, null, QuotaAccountRoles.Employee);
        var request = NewRequest(ctx, loner);

        (await VisibleTo(ctx, routing, s.TenantAdminId)).Should().Contain(request.Id);
    }

    [Fact]
    public async Task GetEligibleApproversAsync_matches_CanActAsync()
    {
        var (ctx, s, routing) = Create();
        var request = NewRequest(ctx, s.EmployeeId);
        SetActive(ctx, s.DepartmentAdminId, false);

        var eligible = await routing.GetEligibleApproversAsync(request.Id, CancellationToken.None);

        eligible.Select(u => u.Id).Should().BeEquivalentTo(new[] { s.TenantAdminId });
    }

    [Fact]
    public async Task GetUpperLevelApproversAsync_returns_tenant_admins_for_employee_and_system_admins_for_department_admin()
    {
        var (ctx, s, routing) = Create();
        var employeeRequest = NewRequest(ctx, s.EmployeeId);
        var deptAdminRequest = NewRequest(ctx, s.DepartmentAdminId);
        var tenantAdminRequest = NewRequest(ctx, s.TenantAdminId);

        (await routing.GetUpperLevelApproversAsync(employeeRequest.Id, CancellationToken.None))
            .Select(u => u.Id).Should().BeEquivalentTo(new[] { s.TenantAdminId });
        (await routing.GetUpperLevelApproversAsync(deptAdminRequest.Id, CancellationToken.None))
            .Select(u => u.Id).Should().BeEquivalentTo(new[] { s.SystemAdminId });
        (await routing.GetUpperLevelApproversAsync(tenantAdminRequest.Id, CancellationToken.None))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task ResolvePrimaryApproverIdAsync_follows_priority_order()
    {
        var (ctx, s, routing) = Create();
        async Task<Guid?> Primary(Guid userId)
            => await routing.ResolvePrimaryApproverIdAsync(
                await ctx.Users.AsNoTracking().SingleAsync(u => u.Id == userId), CancellationToken.None);

        (await Primary(s.EmployeeId)).Should().Be(s.DepartmentAdminId);
        (await Primary(s.DepartmentAdminId)).Should().Be(s.TenantAdminId);
        (await Primary(s.TenantAdminId)).Should().Be(s.SystemAdminId);
        (await Primary(s.SystemAdminId)).Should().BeNull();

        SetActive(ctx, s.DepartmentAdminId, false);
        (await Primary(s.EmployeeId)).Should().Be(s.TenantAdminId);
    }

    [Fact]
    public async Task GetScopeAsync_returns_null_for_employee_and_inactive_admin()
    {
        var (ctx, s, routing) = Create();
        SetActive(ctx, s.OtherDepartmentAdminId, false);

        (await routing.GetScopeAsync(s.EmployeeId, CancellationToken.None)).Should().BeNull();
        (await routing.GetScopeAsync(s.OtherDepartmentAdminId, CancellationToken.None)).Should().BeNull();
        (await routing.GetScopeAsync(Guid.NewGuid(), CancellationToken.None)).Should().BeNull();
        (await routing.GetScopeAsync(s.TenantAdminId, CancellationToken.None))
            .Should().Be(new ApproverScope(s.TenantAdminId, QuotaAccountRoles.TenantAdmin, s.TenantId, null));
    }
}
