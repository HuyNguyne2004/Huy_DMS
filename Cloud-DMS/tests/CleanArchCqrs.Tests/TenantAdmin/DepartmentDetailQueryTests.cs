using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartments;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class DepartmentDetailQueryTests
{
    // Helpers
    private static (Tenant tenant, Department dept, Role deptAdminRole, Role employeeRole) SeedBase(
        Infrastructure.Persistence.AppDbContext ctx)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Test Corp", "TC", 100L * 1024 * 1024 * 1024);
        ctx.Tenants.Add(tenant);

        var dept = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Engineering",
            Code = "ENG",
            QuotaBytes = 50L * 1024 * 1024 * 1024,
            IsActive = true
        };
        ctx.Departments.Add(dept);

        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        ctx.Roles.AddRange(deptAdminRole, employeeRole);

        ctx.SaveChanges();
        return (tenant, dept, deptAdminRole, employeeRole);
    }

    [Fact]
    public async Task Detail_ReturnsLeadAndEmployees_NoPerUserBytes()
    {
        // Arrange
        var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, employeeRole) = SeedBase(ctx);

        var lead = new User(tenant.Id, dept.Id, "lead@test.com", "Lead", "User", null);
        lead.UserRoles.Add(new UserRole(Guid.NewGuid(), lead.Id, deptAdminRole.Id) { Role = deptAdminRole });
        ctx.Users.Add(lead);

        var emp = new User(tenant.Id, dept.Id, "emp@test.com", "Emp", "User", null);
        emp.UserRoles.Add(new UserRole(Guid.NewGuid(), emp.Id, employeeRole.Id) { Role = employeeRole });
        ctx.Users.Add(emp);

        await ctx.SaveChangesAsync();

        var handler = new GetDepartmentDetailQueryHandler(ctx);

        // Act
        var result = await handler.Handle(new GetDepartmentDetailQuery(tenant.Id, dept.Id), default);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Lead.Should().NotBeNull();
        result.Value.Lead!.Email.Should().Be("lead@test.com");
        result.Value.Employees.Should().HaveCount(1);
        result.Value.Employees[0].Email.Should().Be("emp@test.com");

        // DepartmentMemberDto must NOT have any property whose name contains "Bytes"
        var memberProps = typeof(DepartmentMemberDto).GetProperties();
        memberProps.Should().NotContain(p => p.Name.Contains("Bytes"),
            "DepartmentMemberDto should have no per-user quota bytes");
    }

    [Fact]
    public async Task Detail_InvitedLead_ShownInactive()
    {
        // Arrange
        var ctx = TestDbContextFactory.Create();
        var (tenant, dept, deptAdminRole, _) = SeedBase(ctx);

        // Invited lead: IsActive = false
        var invitedLead = new User(tenant.Id, dept.Id, "invited@test.com", "Invited", "Lead", null);
        invitedLead.Inactive(); // set IsActive = false
        invitedLead.UserRoles.Add(new UserRole(Guid.NewGuid(), invitedLead.Id, deptAdminRole.Id) { Role = deptAdminRole });
        ctx.Users.Add(invitedLead);

        await ctx.SaveChangesAsync();

        var handler = new GetDepartmentDetailQueryHandler(ctx);

        // Act
        var result = await handler.Handle(new GetDepartmentDetailQuery(tenant.Id, dept.Id), default);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Lead.Should().NotBeNull();
        result.Value.Lead!.IsActive.Should().BeFalse();
        result.Value.IsVacant.Should().BeTrue("no active DeptAdmin");
    }

    [Fact]
    public async Task Detail_OtherTenant_Fails()
    {
        // Arrange
        var ctx = TestDbContextFactory.Create();
        var (tenant, dept, _, _) = SeedBase(ctx);

        var otherTenantId = Guid.NewGuid();

        var handler = new GetDepartmentDetailQueryHandler(ctx);

        // Act
        var result = await handler.Handle(new GetDepartmentDetailQuery(otherTenantId, dept.Id), default);

        // Assert
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task GetDepartments_UsedBytesFromAllocations_AndIsVacant()
    {
        // Arrange
        var ctx = TestDbContextFactory.Create();
        var (tenant, dept, _, _) = SeedBase(ctx);

        var provider = new StorageProvider("TestProvider", StorageProviderType.Local, "enc",
            100L * 1024 * 1024 * 1024, 0, null);
        ctx.StorageProviders.Add(provider);

        // Add allocation: OwnerKind = Department, OwnerId = dept.Id, GrantedBytes = 10 GB
        var alloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.Department,
            OwnerId = dept.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = Guid.NewGuid(),
            GrantedBytes = 10L * 1024 * 1024 * 1024,
            AllocatedToChildrenBytes = 2L * 1024 * 1024 * 1024
        };
        ctx.QuotaAllocations.Add(alloc);

        await ctx.SaveChangesAsync();

        var handler = new GetDepartmentsQueryHandler(ctx);

        // Act
        var result = await handler.Handle(new GetDepartmentsQuery(tenant.Id), default);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var deptDto = result.Value!.Should().ContainSingle().Subject;
        deptDto.StorageUsedBytes.Should().Be(2L * 1024 * 1024 * 1024);
        deptDto.IsVacant.Should().BeTrue("no active DeptAdmin seeded");
    }
}
