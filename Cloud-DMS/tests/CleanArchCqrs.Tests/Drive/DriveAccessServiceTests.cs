using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Unit tests for DriveAccessService ACL rules.
/// </summary>
public class DriveAccessServiceTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static (DriveAccessService svc, AppDbContext db, Mock<ICurrentUserService> userSvc)
        BuildSut(Guid userId, User user)
    {
        var db = TestDbContextFactory.Create();
        db.Users.Add(user);
        // Seed roles
        var empRole = new Role(Guid.NewGuid(), "Employee", null);
        var deptAdminRole = new Role(Guid.NewGuid(), "DepartmentAdmin", null);
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", null);
        var sysAdminRole = new Role(Guid.NewGuid(), "SystemAdmin", null);
        db.Roles.AddRange(empRole, deptAdminRole, tenantAdminRole, sysAdminRole);
        db.SaveChanges();

        var mock = new Mock<ICurrentUserService>();
        mock.Setup(s => s.IsAuthenticated).Returns(true);
        mock.Setup(s => s.UserId).Returns(userId);

        // Default: EnsureCanActAsLeadAsync throws (dept not vacant / TenantAdmin not interim)
        var deptAuthMock = new Mock<IDepartmentAuthority>();
        deptAuthMock
            .Setup(m => m.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException("Not interim"));
        var svc = new DriveAccessService(mock.Object, db, deptAuthMock.Object);
        return (svc, db, mock);
    }

    private static User MakeUser(Guid id, Guid tenantId, Guid? deptId, string roleName)
    {
        var user = new User(tenantId, deptId, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    // -----------------------------------------------------------------------
    //  ResolveAsync — Personal
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Resolve_Personal_ForEmployee_ReturnsSelf()
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        var (svc, _, _) = BuildSut(userId, user);

        var result = await svc.ResolveAsync(DriveKind.Personal, null, default);

        result.Kind.Should().Be(DriveKind.Personal);
        result.OwnerId.Should().Be(userId);
        result.TenantId.Should().Be(tenantId);
    }

    [Fact]
    public async Task Resolve_Personal_ForTenantAdmin_Denied()
    {
        var userId = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), null, "TenantAdmin");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveAsync(DriveKind.Personal, null, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    // -----------------------------------------------------------------------
    //  ResolveAsync — DepartmentShared
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Resolve_Shared_ForOwnDepartmentAdmin_Ok()
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, deptId, "DepartmentAdmin");
        var (svc, _, _) = BuildSut(userId, user);

        var result = await svc.ResolveAsync(DriveKind.DepartmentShared, deptId, default);

        result.Kind.Should().Be(DriveKind.DepartmentShared);
        result.OwnerId.Should().Be(deptId);
        result.DepartmentId.Should().Be(deptId);
    }

    [Fact]
    public async Task Resolve_Shared_ForEmployee_Denied()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), deptId, "Employee");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveAsync(DriveKind.DepartmentShared, deptId, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    [Fact]
    public async Task Resolve_Shared_ForOtherDepartmentAdmin_Denied()
    {
        var userId = Guid.NewGuid();
        var ownDept = Guid.NewGuid();
        var otherDept = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), ownDept, "DepartmentAdmin");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveAsync(DriveKind.DepartmentShared, otherDept, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    // -----------------------------------------------------------------------
    //  ResolveForReadAsync â€" DepartmentShared
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ResolveForRead_EmployeeSameDept_Allowed()
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, deptId, "Employee");
        var (svc, _, _) = BuildSut(userId, user);

        var result = await svc.ResolveForReadAsync(DriveKind.DepartmentShared, deptId, default);

        result.Kind.Should().Be(DriveKind.DepartmentShared);
        result.OwnerId.Should().Be(deptId);
    }

    [Fact]
    public async Task ResolveForRead_EmployeeOtherDept_Denied()
    {
        var userId = Guid.NewGuid();
        var ownDept = Guid.NewGuid();
        var otherDept = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), ownDept, "Employee");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveForReadAsync(DriveKind.DepartmentShared, otherDept, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    [Fact]
    public async Task ResolveForRead_TenantAdmin_Denied()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), deptId, "TenantAdmin");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveForReadAsync(DriveKind.DepartmentShared, deptId, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    [Fact]
    public async Task Resolve_EmployeeShared_StillDenied()
    {
        // ResolveAsync (write path) must still deny Employee
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, Guid.NewGuid(), deptId, "Employee");
        var (svc, _, _) = BuildSut(userId, user);

        var act = () => svc.ResolveAsync(DriveKind.DepartmentShared, deptId, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }
}
