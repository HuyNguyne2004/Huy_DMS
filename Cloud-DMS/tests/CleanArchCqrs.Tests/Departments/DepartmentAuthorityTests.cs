using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Departments;

public class DepartmentAuthorityTests
{
    // ─── helpers ───────────────────────────────────────────────────────────────

    private static (Tenant tenant, Department dept, Role deptAdminRole, Role tenantAdminRole, Role sysAdminRole)
        SeedBase(Infrastructure.Persistence.AppDbContext ctx)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L << 30);
        ctx.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng IT", "IT");
        ctx.Departments.Add(dept);

        var deptAdminRole   = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin",     "Quản trị viên tổ chức");
        var sysAdminRole    = new Role(Guid.NewGuid(), "SystemAdmin",     "Quản trị viên hệ thống");
        ctx.Roles.AddRange(deptAdminRole, tenantAdminRole, sysAdminRole);

        ctx.SaveChanges();
        return (tenant, dept, deptAdminRole, tenantAdminRole, sysAdminRole);
    }

    private static User AddUser(Infrastructure.Persistence.AppDbContext ctx, Guid? tenantId, Guid? deptId, bool isActive, Role role)
    {
        var user = new User(tenantId, deptId, $"{Guid.NewGuid()}@test.com", "A", "B", null);
        user.IsActive = isActive;
        ctx.Users.Add(user);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        ctx.SaveChanges();
        return user;
    }

    private static DepartmentAuthority CreateAuthority(
        Infrastructure.Persistence.AppDbContext ctx,
        Guid? currentUserId = null,
        Guid? currentTenantId = null)
    {
        var svc = new Mock<ICurrentUserService>();
        svc.Setup(s => s.UserId).Returns(currentUserId);
        svc.Setup(s => s.TenantId).Returns(currentTenantId);
        return new DepartmentAuthority(ctx, svc.Object);
    }

    // ─── IsVacantAsync ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Vacant_WhenNoActiveLead()
    {
        using var ctx = TestDbContextFactory.Create();
        var (_, dept, _, _, _) = SeedBase(ctx);

        var authority = CreateAuthority(ctx);
        var vacant = await authority.IsVacantAsync(dept.Id, CancellationToken.None);

        vacant.Should().BeTrue();
    }

    [Fact]
    public async Task Vacant_WhenOnlyInvitedInactiveLead()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _, _) = SeedBase(ctx);

        // inactive lead
        AddUser(ctx, tenant.Id, dept.Id, isActive: false, deptAdminRole);

        var authority = CreateAuthority(ctx);
        var vacant = await authority.IsVacantAsync(dept.Id, CancellationToken.None);

        vacant.Should().BeTrue();
    }

    [Fact]
    public async Task NotVacant_WhenActiveLead()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _, _) = SeedBase(ctx);

        AddUser(ctx, tenant.Id, dept.Id, isActive: true, deptAdminRole);

        var authority = CreateAuthority(ctx);
        var vacant = await authority.IsVacantAsync(dept.Id, CancellationToken.None);

        vacant.Should().BeFalse();
    }

    [Fact]
    public async Task TenantAdminWithDeptAdminRole_NotCountedAsLead()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, tenantAdminRole, _) = SeedBase(ctx);

        // User has BOTH TenantAdmin and DepartmentAdmin roles → highest role is TenantAdmin
        var user = new User(tenant.Id, dept.Id, "dual@test.com", "X", "Y", null);
        user.IsActive = true;
        ctx.Users.Add(user);
        ctx.UserRoles.AddRange(
            new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = tenantAdminRole.Id },
            new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = deptAdminRole.Id }
        );
        ctx.SaveChanges();

        var authority = CreateAuthority(ctx);
        var vacant = await authority.IsVacantAsync(dept.Id, CancellationToken.None);

        // TenantAdmin is not counted as a DepartmentAdmin lead
        vacant.Should().BeTrue();
    }

    // ─── GetActingRoleAsync ────────────────────────────────────────────────────

    [Fact]
    public async Task ActingRole_TenantAdminSameTenantVacant_IsInterim()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, _, tenantAdminRole, _) = SeedBase(ctx);

        var ta = AddUser(ctx, tenant.Id, null, isActive: true, tenantAdminRole);

        var authority = CreateAuthority(ctx);
        var role = await authority.GetActingRoleAsync(ta.Id, dept.Id, CancellationToken.None);

        role.Should().Be(DepartmentActingRole.InterimTenantAdmin);
    }

    [Fact]
    public async Task ActingRole_TenantAdminOtherTenantVacant_IsNone()
    {
        using var ctx = TestDbContextFactory.Create();
        var (_, dept, _, tenantAdminRole, _) = SeedBase(ctx);

        // TenantAdmin from a different tenant
        var otherTenant = new Tenant(Guid.NewGuid(), "Other Corp", "OTHER", 50L << 30);
        ctx.Tenants.Add(otherTenant);
        ctx.SaveChanges();

        var ta = AddUser(ctx, otherTenant.Id, null, isActive: true, tenantAdminRole);

        var authority = CreateAuthority(ctx);
        var role = await authority.GetActingRoleAsync(ta.Id, dept.Id, CancellationToken.None);

        role.Should().Be(DepartmentActingRole.None);
    }

    [Fact]
    public async Task ActingRole_TenantAdminNotVacant_IsNone()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, tenantAdminRole, _) = SeedBase(ctx);

        // Active lead exists
        AddUser(ctx, tenant.Id, dept.Id, isActive: true, deptAdminRole);
        // TenantAdmin
        var ta = AddUser(ctx, tenant.Id, null, isActive: true, tenantAdminRole);

        var authority = CreateAuthority(ctx);
        var role = await authority.GetActingRoleAsync(ta.Id, dept.Id, CancellationToken.None);

        role.Should().Be(DepartmentActingRole.None);
    }

    // ─── AddInterimAuditIfNeeded ───────────────────────────────────────────────

    [Fact]
    public async Task AddInterimAudit_PrefixesDetails()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, dept, _, _, _) = SeedBase(ctx);

        var userId = Guid.NewGuid();
        var authority = CreateAuthority(ctx, currentUserId: userId, currentTenantId: tenant.Id);

        authority.AddInterimAuditIfNeeded(
            DepartmentActingRole.InterimTenantAdmin,
            dept.Id,
            "UploadFile",
            "FileEntry",
            Guid.NewGuid(),
            "some details");

        await ctx.SaveChangesAsync(CancellationToken.None);

        var log = ctx.AuditLogs.Single();
        log.Details.Should().StartWith("[Tạm quản lý] ");
        log.Details.Should().Contain("some details");
        log.DepartmentId.Should().Be(dept.Id);
        log.UserId.Should().Be(userId);
    }

    [Fact]
    public async Task AddInterimAudit_DoesNothing_WhenRoleLead()
    {
        using var ctx = TestDbContextFactory.Create();
        var (_, dept, _, _, _) = SeedBase(ctx);

        var authority = CreateAuthority(ctx);

        authority.AddInterimAuditIfNeeded(DepartmentActingRole.Lead, dept.Id, "Action", "Entity", null, "details");
        await ctx.SaveChangesAsync(CancellationToken.None);

        ctx.AuditLogs.Should().BeEmpty();
    }

    // ─── GetInterimDepartmentIdsAsync ──────────────────────────────────────────

    [Fact]
    public async Task GetInterimDepartmentIds_ReturnsOnlyVacantOfOwnTenant()
    {
        using var ctx = TestDbContextFactory.Create();
        var (tenant, deptVacant, deptAdminRole, tenantAdminRole, _) = SeedBase(ctx);

        // Second dept in same tenant — with an active lead
        var deptWithLead = new Department(Guid.NewGuid(), tenant.Id, "Phòng HR", "HR");
        ctx.Departments.Add(deptWithLead);
        ctx.SaveChanges();
        AddUser(ctx, tenant.Id, deptWithLead.Id, isActive: true, deptAdminRole);

        // Dept in other tenant
        var otherTenant = new Tenant(Guid.NewGuid(), "Other", "OTH", 50L << 30);
        ctx.Tenants.Add(otherTenant);
        ctx.SaveChanges();
        var otherDept = new Department(Guid.NewGuid(), otherTenant.Id, "Other Dept", "OD");
        ctx.Departments.Add(otherDept);
        ctx.SaveChanges();

        // TenantAdmin of our tenant
        var ta = AddUser(ctx, tenant.Id, null, isActive: true, tenantAdminRole);

        var authority = CreateAuthority(ctx, currentUserId: ta.Id, currentTenantId: tenant.Id);
        var ids = await authority.GetInterimDepartmentIdsAsync(ta.Id, CancellationToken.None);

        ids.Should().ContainSingle().Which.Should().Be(deptVacant.Id);
    }
}
