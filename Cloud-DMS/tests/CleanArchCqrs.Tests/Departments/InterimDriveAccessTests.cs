using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;
using CleanArchCqrs.Application.Features.Drive.Queries.GetHeldLeadDriveChildren;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Departments;

/// <summary>
/// Tests for Tenant Admin interim management of department drives and files.
/// </summary>
public class InterimDriveAccessTests
{
    // ─── helpers ───────────────────────────────────────────────────────────────

    private static Role MakeRole(AppDbContext db, string name)
    {
        var role = new Role(Guid.NewGuid(), name, null);
        db.Roles.Add(role);
        return role;
    }

    private static User MakeUser(AppDbContext db, Guid tenantId, Guid? deptId, Role role, bool isActive = true)
    {
        var user = new User(tenantId, deptId, $"{Guid.NewGuid():N}@test.com", "A", "B", null);
        user.IsActive = isActive;
        db.Users.Add(user);
        db.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        return user;
    }

    private static (AppDbContext db, Tenant tenant, Department dept,
        User tenantAdmin, User deptAdmin, Role taRole, Role daRole)
        SeedVacantDept()
    {
        var db = TestDbContextFactory.Create();
        var taRole = MakeRole(db, "TenantAdmin");
        var daRole = MakeRole(db, "DepartmentAdmin");
        MakeRole(db, "Employee");
        MakeRole(db, "SystemAdmin");

        var tenant = new Tenant(Guid.NewGuid(), "Tenant", "T", 100L << 30);
        db.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng IT", "IT");
        db.Departments.Add(dept);

        // TenantAdmin: active, same tenant, no department
        var tenantAdmin = MakeUser(db, tenant.Id, null, taRole);

        // No active DeptAdmin → dept is vacant
        db.SaveChanges();

        return (db, tenant, dept, tenantAdmin, null!, taRole, daRole);
    }

    private static DriveAccessService BuildDriveAccess(AppDbContext db, Guid userId, bool isAuthenticated = true)
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(s => s.IsAuthenticated).Returns(isAuthenticated);
        currentUser.Setup(s => s.UserId).Returns(userId);
        currentUser.Setup(s => s.TenantId).Returns((Guid?)null);

        var authority = new DepartmentAuthority(db, currentUser.Object);
        return new DriveAccessService(currentUser.Object, db, authority);
    }

    // ─── 1. Interim_ResolveShared_Allowed ─────────────────────────────────────

    [Fact]
    public async Task Interim_ResolveShared_Allowed()
    {
        var (db, tenant, dept, tenantAdmin, _, _, _) = SeedVacantDept();
        var svc = BuildDriveAccess(db, tenantAdmin.Id);

        var result = await svc.ResolveAsync(DriveKind.DepartmentShared, dept.Id, default);

        result.Kind.Should().Be(DriveKind.DepartmentShared);
        result.OwnerId.Should().Be(dept.Id);
    }

    // ─── 2. Interim_EnsureCanManageShared_Allowed ─────────────────────────────

    [Fact]
    public async Task Interim_EnsureCanManageShared_Allowed()
    {
        var (db, tenant, dept, tenantAdmin, _, _, _) = SeedVacantDept();
        var svc = BuildDriveAccess(db, tenantAdmin.Id);

        var result = await svc.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, default);

        result.Kind.Should().Be(DriveKind.DepartmentShared);
        result.OwnerId.Should().Be(dept.Id);
    }

    // ─── 3. NotVacant_TenantAdminShared_Denied ────────────────────────────────

    [Fact]
    public async Task NotVacant_TenantAdminShared_Denied()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();

        // Assign an active DeptAdmin → dept is no longer vacant
        MakeUser(db, tenant.Id, dept.Id, daRole, isActive: true);
        db.SaveChanges();

        var svc = BuildDriveAccess(db, tenantAdmin.Id);

        var act = () => svc.EnsureCanManageAsync(DriveKind.DepartmentShared, dept.Id, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    // ─── 4. Interim_HeldLeadDrive_ListsFiles_ReadOnly ─────────────────────────

    [Fact]
    public async Task Interim_HeldLeadDrive_ListsFiles_ReadOnly()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();

        // Set up a vacant lead user
        var vacantLead = MakeUser(db, tenant.Id, dept.Id, daRole, isActive: false);
        dept.VacantLeadUserId = vacantLead.Id;

        // Add a folder in the vacant lead's personal drive
        var folder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Old Folder",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = vacantLead.Id,
        };
        db.Folders.Add(folder);
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(s => s.UserId).Returns(tenantAdmin.Id);
        currentUser.Setup(s => s.IsAuthenticated).Returns(true);
        var authority = new DepartmentAuthority(db, currentUser.Object);
        var reader = new DriveChildrenReader(db);
        var handler = new GetHeldLeadDriveChildrenQueryHandler(db, authority, currentUser.Object, reader);

        var result = await handler.Handle(new GetHeldLeadDriveChildrenQuery(dept.Id, null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.IsReadOnly.Should().BeTrue();
        result.Value.Folders.Should().Contain(f => f.Id == folder.Id);
    }

    // ─── 5. AfterAssign_HeldLeadDrive_Denied ──────────────────────────────────

    [Fact]
    public async Task AfterAssign_HeldLeadDrive_Denied()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();

        // Assign new active lead → dept no longer vacant
        var newLead = MakeUser(db, tenant.Id, dept.Id, daRole, isActive: true);
        dept.VacantLeadUserId = null;
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(s => s.UserId).Returns(tenantAdmin.Id);
        currentUser.Setup(s => s.IsAuthenticated).Returns(true);
        var authority = new DepartmentAuthority(db, currentUser.Object);
        var reader = new DriveChildrenReader(db);
        var handler = new GetHeldLeadDriveChildrenQueryHandler(db, authority, currentUser.Object, reader);

        var act = () => handler.Handle(new GetHeldLeadDriveChildrenQuery(dept.Id, null), default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>()
            .WithMessage("Phòng ban đang có Trưởng phòng, Quản trị viên tổ chức không có quyền thao tác.");
    }

    // ─── 6. Interim_SharedFile_DeleteAllowed ──────────────────────────────────

    [Fact]
    public async Task Interim_SharedFile_DeleteAllowed()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();
        db.SaveChanges();

        var authority = new Mock<IDepartmentAuthority>();
        authority.Setup(m => m.GetInterimDepartmentIdsAsync(tenantAdmin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { dept.Id });

        var fileEntry = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = Guid.NewGuid(), // some old lead
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
            Name = "shared.pdf",
            SizeBytes = 100
        };
        db.FileEntries.Add(fileEntry);
        db.SaveChanges();

        var query = new FileAclQuery(db, authority.Object);
        var context = new FileAccessContext(
            new ActorIdentity(tenantAdmin.Id, Guid.NewGuid()),
            tenant.Id);

        var acls = await query.ResolveManyAsync(context, new[] { fileEntry.Id }, DateTimeOffset.UtcNow, default);

        acls.Should().ContainKey(fileEntry.Id);
        acls[fileEntry.Id].Grants.Should().Contain(g => g.CanRead && g.CanWrite && g.CanDelete && !g.CanShare);
    }

    // ─── 7. Interim_HeldLeadFile_ReadAllowed_DeleteAndUpdateDenied ────────────

    [Fact]
    public async Task Interim_HeldLeadFile_ReadAllowed_DeleteAndUpdateDenied()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();

        var vacantLead = MakeUser(db, tenant.Id, dept.Id, daRole, isActive: false);
        dept.VacantLeadUserId = vacantLead.Id;
        db.SaveChanges();

        var authority = new Mock<IDepartmentAuthority>();
        authority.Setup(m => m.GetInterimDepartmentIdsAsync(tenantAdmin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { dept.Id });

        var fileEntry = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = vacantLead.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = vacantLead.Id,
            Name = "personal.pdf",
            SizeBytes = 50
        };
        db.FileEntries.Add(fileEntry);
        db.SaveChanges();

        var query = new FileAclQuery(db, authority.Object);
        var context = new FileAccessContext(
            new ActorIdentity(tenantAdmin.Id, Guid.NewGuid()),
            tenant.Id);

        var acls = await query.ResolveManyAsync(context, new[] { fileEntry.Id }, DateTimeOffset.UtcNow, default);

        acls.Should().ContainKey(fileEntry.Id);
        var grants = acls[fileEntry.Id].Grants;
        grants.Should().Contain(g => g.CanRead);
        grants.Should().NotContain(g => g.CanWrite || g.CanDelete);
    }

    // ─── 8. TenantAdmin_PersonalDriveOfEmployee_AlwaysDenied ─────────────────

    [Fact]
    public async Task TenantAdmin_PersonalDriveOfEmployee_AlwaysDenied()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();
        var empRole = db.Roles.First(r => r.Name == "Employee");
        var employee = MakeUser(db, tenant.Id, dept.Id, empRole);
        db.SaveChanges();

        var svc = BuildDriveAccess(db, tenantAdmin.Id);

        var act = () => svc.ResolveForReadAsync(DriveKind.Personal, null, default);

        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    // ─── 9. Interim_RenameSharedFolder_WritesPrefixedAudit ───────────────────

    [Fact]
    public async Task Interim_RenameSharedFolder_WritesPrefixedAudit()
    {
        var (db, tenant, dept, tenantAdmin, _, taRole, daRole) = SeedVacantDept();

        var folder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Old Name",
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = dept.Id,
        };
        db.Folders.Add(folder);
        db.SaveChanges();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(s => s.IsAuthenticated).Returns(true);
        currentUser.Setup(s => s.UserId).Returns(tenantAdmin.Id);
        currentUser.Setup(s => s.TenantId).Returns(tenant.Id);

        var authority = new DepartmentAuthority(db, currentUser.Object);
        var driveAccess = new DriveAccessService(currentUser.Object, db, authority);
        var handler = new RenameFolderCommandHandler(
            db, driveAccess, authority, new Mock<IHandoverLockGuard>().Object);

        var result = await handler.Handle(
            new RenameFolderCommand(folder.Id, "New Name"), default);

        result.IsSuccess.Should().BeTrue();
        var audit = db.AuditLogs.FirstOrDefault(a => a.DepartmentId == dept.Id);
        audit.Should().NotBeNull();
        audit!.Details.Should().StartWith("[Tạm quản lý] ");
    }

    // ─── 10. Grant interim được đánh dấu IsInterim ─────────────────────────────

    [Fact]
    public async Task Interim_SynthesizedGrants_AreMarkedInterim()
    {
        var (db, tenant, dept, tenantAdmin, _, _, daRole) = SeedVacantDept();
        var vacantLead = MakeUser(db, tenant.Id, dept.Id, daRole, isActive: false);
        dept.VacantLeadUserId = vacantLead.Id;
        var sharedFile = AddFile(db, tenant.Id, Guid.NewGuid(), DriveKind.DepartmentShared, dept.Id);
        var leadFile = AddFile(db, tenant.Id, vacantLead.Id, DriveKind.Personal, vacantLead.Id);
        db.SaveChanges();

        var query = new FileAclQuery(db, InterimAuthority(tenantAdmin.Id, dept.Id));
        var context = new FileAccessContext(new ActorIdentity(tenantAdmin.Id, Guid.NewGuid()), tenant.Id);

        var acls = await query.ResolveManyAsync(context, new[] { sharedFile.Id, leadFile.Id }, DateTimeOffset.UtcNow, default);

        acls[sharedFile.Id].Grants.Should().NotBeEmpty().And.OnlyContain(g => g.IsInterim);
        acls[leadFile.Id].Grants.Should().NotBeEmpty().And.OnlyContain(g => g.IsInterim);
    }

    // ─── 11-12. Interim đi hết đường FileAclQuery → AccessPolicyEvaluator ──────

    [Fact]
    public async Task Interim_TenantAdmin_CanDeleteSharedFile_ThroughAccessService()
    {
        var (db, tenant, dept, tenantAdmin, _, _, _) = SeedVacantDept();
        var file = AddFile(db, tenant.Id, Guid.NewGuid(), DriveKind.DepartmentShared, dept.Id);
        db.SaveChanges();
        var (access, context) = BuildAccessService(db, tenantAdmin, dept.Id, PermissionNames.FileDelete);

        var grant = await access.CheckAsync(context, file.Id, PermissionNames.FileDelete, default);

        grant.Should().NotBeNull();
    }

    [Fact]
    public async Task Interim_TenantAdmin_CannotDeleteHeldLeadFile_ThroughAccessService()
    {
        var (db, tenant, dept, tenantAdmin, _, _, daRole) = SeedVacantDept();
        var vacantLead = MakeUser(db, tenant.Id, dept.Id, daRole, isActive: false);
        dept.VacantLeadUserId = vacantLead.Id;
        var file = AddFile(db, tenant.Id, vacantLead.Id, DriveKind.Personal, vacantLead.Id);
        db.SaveChanges();
        var (access, context) = BuildAccessService(db, tenantAdmin, dept.Id, PermissionNames.FileDelete);

        var grant = await access.CheckAsync(context, file.Id, PermissionNames.FileDelete, default);

        grant.Should().BeNull();
    }

    private static FileEntry AddFile(AppDbContext db, Guid tenantId, Guid ownerId, DriveKind kind, Guid driveOwnerId)
    {
        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = ownerId,
            DriveKind = kind,
            DriveOwnerId = driveOwnerId,
            Name = $"{Guid.NewGuid():N}.pdf",
            SizeBytes = 10
        };
        db.FileEntries.Add(file);
        return file;
    }

    private static IDepartmentAuthority InterimAuthority(Guid tenantAdminId, Guid deptId)
    {
        var authority = new Mock<IDepartmentAuthority>();
        authority.Setup(m => m.GetInterimDepartmentIdsAsync(tenantAdminId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { deptId });
        return authority.Object;
    }

    private static (FileAccessService Access, FileAccessContext Context) BuildAccessService(
        AppDbContext db, User tenantAdmin, Guid interimDeptId, string permission)
    {
        var sessionId = Guid.NewGuid();
        var snapshots = new Mock<IAccessSnapshotStore>();
        snapshots.Setup(s => s.ReadAsync(It.IsAny<ActorIdentity>(), It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessEvaluationInput(
                new UserAccessSnapshot(tenantAdmin.Id, tenantAdmin.TenantId, null, true, 1,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TenantAdmin" },
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { permission }),
                new SessionAccessSnapshot(sessionId, tenantAdmin.Id, true, DateTimeOffset.UtcNow.AddHours(1), 1, true),
                null, [], [new("dms:scope:global", 0, false, true)], true, DateTimeOffset.UtcNow, "test", new("none", null))
            { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) });
        var access = new FileAccessService(
            snapshots.Object, new FileAclQuery(db, InterimAuthority(tenantAdmin.Id, interimDeptId)), new AccessPolicyEvaluator());
        return (access, new FileAccessContext(new ActorIdentity(tenantAdmin.Id, sessionId), tenantAdmin.TenantId!.Value));
    }
}
