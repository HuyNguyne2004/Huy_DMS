using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Queries.GetTrashFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Moq;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Thung rac phai theo kho, khong theo phong ban: file o kho rieng cua nhan vien
/// chi chinh nhan vien do thay, ke ca khi Truong phong cung phong mo thung rac.
/// </summary>
public class TrashScopeTests
{
    private static (Tenant, Department) SeedTenantDept(AppDbContext db)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Tenant X", "TX", 100L * 1024 * 1024 * 1024);
        db.Tenants.Add(tenant);
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT Dept",
            Code = "IT", StorageQuotaBytes = 10L * 1024 * 1024 * 1024, IsActive = true
        };
        db.Departments.Add(dept);
        db.SaveChanges();
        return (tenant, dept);
    }

    private static User SeedUser(AppDbContext db, Tenant tenant, Department dept, string email, string roleName)
    {
        var user = new User(tenant.Id, dept.Id, email, "Test", "User", null);
        var role = new Role(Guid.NewGuid(), roleName, null);
        db.Roles.Add(role);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), user.Id, role.Id) { Role = role });
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    private static FileEntry TrashedFile(
        Tenant tenant, Department dept, User owner, string name, DriveKind kind, Guid driveOwnerId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant.Id,
        OwnerId = owner.Id,
        Name = name,
        StorageKey = "k-" + name,
        ContentType = "application/octet-stream",
        Lifecycle = FileLifecycle.Binned,
        IsDeleted = true,
        DeletedAt = DateTime.UtcNow,
        DeletedByUserId = owner.Id,
        DriveKind = kind,
        DriveOwnerId = driveOwnerId,
        DepartmentId = dept.Id,
        OwningDepartmentId = dept.Id
    };

    private static GetTrashFilesQueryHandler Handler(AppDbContext db, User actor, Tenant tenant, Department dept)
    {
        var current = new Mock<ICurrentUserService>();
        current.Setup(s => s.IsAuthenticated).Returns(true);
        current.Setup(s => s.UserId).Returns(actor.Id);
        current.Setup(s => s.TenantId).Returns(tenant.Id);
        current.Setup(s => s.DepartmentId).Returns(dept.Id);

        var security = new FileReadFixture(db, current);
        return new GetTrashFilesQueryHandler(db, security.Resolver, security.Snapshots, new AccessPolicyEvaluator());
    }

    [Fact]
    public async Task DepartmentAdminTrash_ExcludesEmployeesPersonalFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept) = SeedTenantDept(db);
        var admin = SeedUser(db, tenant, dept, "da@x.com", "DepartmentAdmin");
        var employee = SeedUser(db, tenant, dept, "nv1@x.com", "Employee");

        var employeePersonal = TrashedFile(tenant, dept, employee, "cua-nv1.docx", DriveKind.Personal, employee.Id);
        db.FileEntries.Add(employeePersonal);
        db.SaveChanges();

        var result = await Handler(db, admin, tenant, dept)
            .Handle(new GetTrashFilesQuery { PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().NotContain(i => i.Id == employeePersonal.Id);
    }

    /// <summary>
    /// Thung rac la cua tung nguoi: chi kho rieng cua chinh minh. Thung rac cua Kho chung
    /// co man hinh rieng (nav "Kho chung" -> GET api/drive/trash?drive=shared), nen khong
    /// lap lai o day.
    /// </summary>
    [Fact]
    public async Task DepartmentAdminTrash_ExcludesSharedStoreFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept) = SeedTenantDept(db);
        var admin = SeedUser(db, tenant, dept, "da@x.com", "DepartmentAdmin");

        var sharedTrashed = TrashedFile(tenant, dept, admin, "kho-chung.docx", DriveKind.DepartmentShared, dept.Id);
        db.FileEntries.Add(sharedTrashed);
        db.SaveChanges();

        var result = await Handler(db, admin, tenant, dept)
            .Handle(new GetTrashFilesQuery { PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().NotContain(i => i.Id == sharedTrashed.Id);
    }

    [Fact]
    public async Task DepartmentAdminTrash_KeepsOwnPersonalFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept) = SeedTenantDept(db);
        var admin = SeedUser(db, tenant, dept, "da@x.com", "DepartmentAdmin");

        var ownTrashed = TrashedFile(tenant, dept, admin, "rieng-cua-da.docx", DriveKind.Personal, admin.Id);
        db.FileEntries.Add(ownTrashed);
        db.SaveChanges();

        var result = await Handler(db, admin, tenant, dept)
            .Handle(new GetTrashFilesQuery { PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().ContainSingle(i => i.Id == ownTrashed.Id);
    }

    [Fact]
    public async Task EmployeeTrash_ExcludesColleaguesPersonalFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept) = SeedTenantDept(db);
        var nv1 = SeedUser(db, tenant, dept, "nv1@x.com", "Employee");
        var nv2 = SeedUser(db, tenant, dept, "nv2@x.com", "Employee");

        var nv2Personal = TrashedFile(tenant, dept, nv2, "cua-nv2.docx", DriveKind.Personal, nv2.Id);
        var nv1Personal = TrashedFile(tenant, dept, nv1, "cua-nv1.docx", DriveKind.Personal, nv1.Id);
        db.FileEntries.AddRange(nv2Personal, nv1Personal);
        db.SaveChanges();

        var result = await Handler(db, nv1, tenant, dept)
            .Handle(new GetTrashFilesQuery { PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().ContainSingle(i => i.Id == nv1Personal.Id);
        result.Value.Items.Should().NotContain(i => i.Id == nv2Personal.Id);
    }

    [Fact]
    public async Task EmployeeTrash_ExcludesSharedStoreFiles()
    {
        using var db = TestDbContextFactory.Create();
        var (tenant, dept) = SeedTenantDept(db);
        var nv1 = SeedUser(db, tenant, dept, "nv1@x.com", "Employee");

        // File nhan vien tung tao nhung da duoc ban giao vao Kho chung roi bi Truong phong xoa:
        // khong con thuoc kho rieng cua ho nen khong hien trong thung rac cua ho.
        var handedOver = TrashedFile(tenant, dept, nv1, "ban-giao.docx", DriveKind.DepartmentShared, dept.Id);
        db.FileEntries.Add(handedOver);
        db.SaveChanges();

        var result = await Handler(db, nv1, tenant, dept)
            .Handle(new GetTrashFilesQuery { PageNumber = 1, PageSize = 20 }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Items.Should().BeEmpty();
    }
}
