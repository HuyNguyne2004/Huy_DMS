using CleanArchCqrs.Tests.Common;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Moq;
namespace CleanArchCqrs.Tests.Security;
public class FileAclQueryTests
{
    // Helper to create FileAclQuery with a no-op IDepartmentAuthority mock (for pre-existing tests)
    private static FileAclQuery CreateQuery(AppDbContext db)
    {
        var mock = new Mock<IDepartmentAuthority>();
        mock.Setup(m => m.GetInterimDepartmentIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Guid>());
        return new FileAclQuery(db, mock.Object);
    }

    [Theory]
    [InlineData(PrincipalKind.User, ResourceKind.File)]
    [InlineData(PrincipalKind.Team, ResourceKind.File)]
    [InlineData(PrincipalKind.User, ResourceKind.Folder)]
    [InlineData(PrincipalKind.Team, ResourceKind.Folder)]
    public async Task CurrentTeamAndAncestorGrantMatchesSearchScope(PrincipalKind principal, ResourceKind resource)
    {
        using var db = TestDbContextFactory.Create(); var tenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var team = new Team { TenantId = tenant }; var root = new Folder { TenantId = tenant }; var child = new Folder { TenantId = tenant, ParentFolderId = root.Id }; var file = new FileEntry { TenantId = tenant, OwnerId = Guid.NewGuid(), FolderId = child.Id };
        db.Teams.Add(team); db.TeamMembers.Add(new() { TenantId = tenant, TeamId = team.Id, UserId = actor }); db.Folders.AddRange(root, child); db.FileEntries.Add(file);
        db.ResourceGrants.Add(new() { TenantId = tenant, PrincipalKind = principal, PrincipalId = principal == PrincipalKind.User ? actor : team.Id, ResourceKind = resource, ResourceId = resource == ResourceKind.File ? file.Id : root.Id, Role = ResourceRole.Owner });
        db.FileContentVersions.Add(new() { TenantId = tenant, FileId = file.Id, DocumentVersion = 1, ScanStatus = FileScanStatus.Clean }); await db.SaveChangesAsync();
        var context = new FileAccessContext(new(actor, Guid.NewGuid()), tenant); var query = CreateQuery(db); var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);
        Assert.True(rows[file.Id].VerifiedClean); Assert.Contains(rows[file.Id].Grants, g => g.CanRead && g.CanWrite && g.CanShare && g.CanDelete);
        Assert.Equal(new[] { file.Id }, await (await query.ReadScopeAsync(context, DateTimeOffset.UtcNow, default)).Select(f => f.Id).ToArrayAsync());
        if (principal == PrincipalKind.Team) { db.TeamMembers.RemoveRange(db.TeamMembers); await db.SaveChangesAsync(); Assert.Empty((await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default))[file.Id].Grants); Assert.Empty(await (await query.ReadScopeAsync(context, DateTimeOffset.UtcNow, default)).ToArrayAsync()); }
    }
    [Fact]
    public async Task FolderCycleAndForeignAncestorFailClosedEvenForOwner()
    {
        using var db = TestDbContextFactory.Create(); var tenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var a = new Folder { TenantId = tenant }; var b = new Folder { TenantId = tenant, ParentFolderId = a.Id }; a.ParentFolderId = b.Id; var foreign = new Folder { TenantId = Guid.NewGuid() }; var broken = new Folder { TenantId = tenant, ParentFolderId = foreign.Id }; db.Folders.AddRange(a, b, foreign, broken);
        var files = new[] { new FileEntry { TenantId = tenant, OwnerId = actor, FolderId = a.Id }, new FileEntry { TenantId = tenant, OwnerId = actor, FolderId = broken.Id }, new FileEntry { TenantId = foreign.TenantId, OwnerId = actor } }; db.FileEntries.AddRange(files); await db.SaveChangesAsync(); var context = new FileAccessContext(new(actor, Guid.NewGuid()), tenant); var query = CreateQuery(db);
        Assert.Empty(await query.ResolveManyAsync(context, files.Select(f => f.Id).ToArray(), DateTimeOffset.UtcNow, default));
        Assert.Empty(await (await query.ReadScopeAsync(context, DateTimeOffset.UtcNow, default)).ToArrayAsync());
    }

    /// <summary>
    /// A DepartmentShared folder created by a former DeptAdmin (whose OwnerId is stored on the folder)
    /// should yield a ResourceAccessSnapshot with DriveKind==DepartmentShared and DriveOwnerId==dept.
    /// The current DeptAdmin (actor != formerAdmin) is then the effective owner via IsEffectiveOwner logic.
    /// </summary>
    [Fact]
    public async Task ResolveFolder_SharedFolderCreatedByFormerAdmin_OwnedByCurrentAdmin()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var currentAdmin = Guid.NewGuid();
        var formerAdmin = Guid.NewGuid();

        // Folder was created by formerAdmin but belongs to the department shared drive
        var sharedFolder = new Folder
        {
            TenantId = tenant,
            DepartmentId = deptId,
            OwnerId = formerAdmin,   // original creator — no longer admin
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            Name = "Shared Folder"
        };
        db.Folders.Add(sharedFolder);
        await db.SaveChangesAsync();

        var context = new FileAccessContext(new(currentAdmin, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);
        var acl = await query.ResolveFolderAsync(context, sharedFolder.Id, DateTimeOffset.UtcNow, default);

        acl.Should().NotBeNull();
        acl!.Resource.DriveKind.Should().Be(DriveKind.DepartmentShared);
        acl.Resource.DriveOwnerId.Should().Be(deptId);
        // The folder's OwnerId is still the former admin (stored on the entity)
        acl.Resource.OwnerId.Should().Be(formerAdmin);
        // AccessPolicyEvaluator.IsEffectiveOwner will use DriveKind/DriveOwnerId to determine
        // that a DepartmentAdmin whose DepartmentId == DriveOwnerId is the effective owner.
    }

    // -----------------------------------------------------------------------
    //  DepartmentShared Employee reader (Task 9)
    // -----------------------------------------------------------------------

    private static (AppDbContext db, Guid tenant, Guid deptId, Guid employeeId, FileEntry file)
        SetupSharedDriveWithEmployee(bool sameDept = true)
    {
        var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var otherDeptId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();

        var empRole = new Role(Guid.NewGuid(), "Employee", null);
        db.Roles.Add(empRole);

        var employee = new User(tenant, sameDept ? deptId : otherDeptId, $"{employeeId:N}@test.com", "A", "B", null) { Id = employeeId };
        var userRole = new UserRole(Guid.NewGuid(), employeeId, empRole.Id) { Role = empRole };
        employee.UserRoles = new List<UserRole> { userRole };
        db.Users.Add(employee);

        var file = new FileEntry
        {
            TenantId = tenant,
            OwnerId = Guid.NewGuid(),
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            Lifecycle = FileLifecycle.Active,
            Name = "shared.pdf",
            ContentType = "application/pdf"
        };
        db.FileEntries.Add(file);
        db.FileContentVersions.Add(new FileContentVersion
        {
            TenantId = tenant,
            FileId = file.Id,
            DocumentVersion = 1,
            ScanStatus = FileScanStatus.Clean
        });
        db.SaveChanges();

        return (db, tenant, deptId, employeeId, file);
    }

    [Fact]
    public async Task ResolveManyAsync_EmployeeSameDept_GetsReadOnlyGrant()
    {
        var (db, tenant, _, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: true);
        var context = new FileAccessContext(new(employeeId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);

        rows.Should().ContainKey(file.Id);
        var grant = rows[file.Id].Grants.Should().ContainSingle(g => g.CanRead).Subject;
        grant.CanWrite.Should().BeFalse();
        grant.CanDelete.Should().BeFalse();
    }

    [Fact]
    public async Task ResolveManyAsync_EmployeeOtherDept_NoGrant()
    {
        var (db, tenant, _, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: false);
        var context = new FileAccessContext(new(employeeId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);

        // No grant for employee from a different department
        if (rows.TryGetValue(file.Id, out var acl))
            acl.Grants.Should().BeEmpty();
        else
            rows.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadScopeAsync_EmployeeSameDept_ContainsSharedFile()
    {
        var (db, tenant, _, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: true);
        var context = new FileAccessContext(new(employeeId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var scope = await query.ReadScopeAsync(context, DateTimeOffset.UtcNow, default);
        var ids = await scope.Select(f => f.Id).ToArrayAsync();

        ids.Should().Contain(file.Id);
    }

    [Fact]
    public async Task FileAccessService_EmployeeSameDept_FileReadAllowed()
    {
        var (db, tenant, deptId, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: true);

        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(employeeId);
        current.Setup(x => x.TenantId).Returns(tenant);
        current.Setup(x => x.DepartmentId).Returns(deptId);
        current.Setup(x => x.IsAuthenticated).Returns(true);

        var fixture = new FileReadFixture(db, current);
        var sessionId = current.Object.SessionId ?? Guid.NewGuid();
        var context = new FileAccessContext(new(employeeId, sessionId), tenant);

        var grant = await fixture.Access.CheckAsync(context, file.Id, PermissionNames.FileRead, default);

        grant.Should().NotBeNull();
    }

    [Theory]
    [InlineData(PermissionNames.FileUpdate)]
    [InlineData(PermissionNames.FileDelete)]
    [InlineData(PermissionNames.FileShare)]
    public async Task FileAccessService_EmployeeSameDept_MutationsDenied(string action)
    {
        var (db, tenant, deptId, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: true);

        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(employeeId);
        current.Setup(x => x.TenantId).Returns(tenant);
        current.Setup(x => x.DepartmentId).Returns(deptId);
        current.Setup(x => x.IsAuthenticated).Returns(true);

        var fixture = new FileReadFixture(db, current);
        var sessionId = current.Object.SessionId ?? Guid.NewGuid();
        var context = new FileAccessContext(new(employeeId, sessionId), tenant);

        var grant = await fixture.Access.CheckAsync(context, file.Id, action, default);

        grant.Should().BeNull();
    }

    [Fact]
    public async Task FileAccessService_EmployeeOtherDept_FileReadDenied()
    {
        var (db, tenant, deptId, employeeId, file) = SetupSharedDriveWithEmployee(sameDept: false);

        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(employeeId);
        current.Setup(x => x.TenantId).Returns(tenant);
        current.Setup(x => x.DepartmentId).Returns(Guid.NewGuid()); // different dept
        current.Setup(x => x.IsAuthenticated).Returns(true);

        var fixture = new FileReadFixture(db, current);
        var sessionId = current.Object.SessionId ?? Guid.NewGuid();
        var context = new FileAccessContext(new(employeeId, sessionId), tenant);

        var grant = await fixture.Access.CheckAsync(context, file.Id, PermissionNames.FileRead, default);

        grant.Should().BeNull();
    }

    // -----------------------------------------------------------------------
    //  DepartmentSharedLink read access (Task 3)
    // -----------------------------------------------------------------------

    private static (AppDbContext db, Guid tenant, Guid deptId, Guid actorId, FileEntry file)
        SetupLinkedFileScenario(bool sameDept)
    {
        var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var otherDeptId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        var empRole = new Role(Guid.NewGuid(), "Employee", null);
        db.Roles.Add(empRole);

        var owner = new User(tenant, deptId, $"owner@test.com", "Tran", "Van B", null) { Id = ownerId };
        db.Users.Add(owner);

        var actor = new User(tenant, sameDept ? deptId : otherDeptId, $"actor@test.com", "Le", "Thi C", null) { Id = actorId };
        var userRole = new UserRole(Guid.NewGuid(), actorId, empRole.Id) { Role = empRole };
        actor.UserRoles = new List<UserRole> { userRole };
        db.Users.Add(actor);

        var file = new FileEntry
        {
            TenantId = tenant,
            OwnerId = ownerId,
            DriveOwnerId = ownerId,
            DriveKind = DriveKind.Personal,
            Lifecycle = FileLifecycle.Active,
            Name = "linked.pdf",
            ContentType = "application/pdf"
        };
        db.FileEntries.Add(file);
        db.FileContentVersions.Add(new FileContentVersion
        {
            TenantId = tenant,
            FileId = file.Id,
            DocumentVersion = 1,
            ScanStatus = FileScanStatus.Clean
        });

        var link = new DepartmentSharedLink
        {
            TenantId = tenant,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = null,
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        db.SaveChanges();

        return (db, tenant, deptId, actorId, file);
    }

    [Fact]
    public async Task Acl_SameDepartmentEmployee_CanReadLinkedFile_CannotDelete()
    {
        var (db, tenant, _, actorId, file) = SetupLinkedFileScenario(sameDept: true);
        var context = new FileAccessContext(new(actorId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);

        rows.Should().ContainKey(file.Id);
        var grants = rows[file.Id].Grants;
        grants.Should().Contain(g => g.CanRead);
        grants.Should().NotContain(g => g.CanDelete);
    }

    [Fact]
    public async Task Acl_OtherDepartment_CannotReadLinkedFile()
    {
        var (db, tenant, _, actorId, file) = SetupLinkedFileScenario(sameDept: false);
        var context = new FileAccessContext(new(actorId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);

        // Actor from different dept should get no read grant from the link
        // The file may not even appear (no ancestry or ownership), or if it does, no read grant
        var noReadGrant = !rows.ContainsKey(file.Id)
            || rows[file.Id].Grants.All(g => !g.CanRead);
        noReadGrant.Should().BeTrue("actor from a different department must not read via a link meant for another dept");
    }

    [Fact]
    public async Task Acl_TenantAdminNotInterim_CannotRead()
    {
        var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        var taRole = new Role(Guid.NewGuid(), "TenantAdmin", null);
        db.Roles.Add(taRole);

        var owner = new User(tenant, deptId, "owner@t.com", "A", "B", null) { Id = ownerId };
        db.Users.Add(owner);

        var admin = new User(tenant, null, "admin@t.com", "C", "D", null) { Id = adminId };
        var adminRole = new UserRole(Guid.NewGuid(), adminId, taRole.Id) { Role = taRole };
        admin.UserRoles = new List<UserRole> { adminRole };
        db.Users.Add(admin);
        db.UserRoles.Add(adminRole);

        var file = new FileEntry
        {
            TenantId = tenant,
            OwnerId = ownerId,
            DriveOwnerId = ownerId,
            DriveKind = DriveKind.Personal,
            Lifecycle = FileLifecycle.Active,
            Name = "private.pdf",
            ContentType = "application/pdf"
        };
        db.FileEntries.Add(file);
        db.FileContentVersions.Add(new FileContentVersion
        {
            TenantId = tenant,
            FileId = file.Id,
            DocumentVersion = 1,
            ScanStatus = FileScanStatus.Clean
        });

        var link = new DepartmentSharedLink
        {
            TenantId = tenant,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = null,
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        // TenantAdmin is NOT a member of deptId (DepartmentId == null), so the link check should not grant them access
        var context = new FileAccessContext(new(adminId, Guid.NewGuid()), tenant);
        var query = CreateQuery(db);

        var rows = await query.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, default);

        // TenantAdmin has no DepartmentId matching the link's DepartmentId — must get no read access
        var noReadForAdmin = !rows.ContainsKey(file.Id)
            || rows[file.Id].Grants.All(g => !g.CanRead);
        noReadForAdmin.Should().BeTrue("TenantAdmin not in the linked department must not read via a department shared link");
    }
}
