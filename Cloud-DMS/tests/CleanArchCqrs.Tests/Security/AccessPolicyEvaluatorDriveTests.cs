using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Tests.Security;

/// <summary>
/// Tests for the drive-aware ACL rules added in Task 6.
/// </summary>
public class AccessPolicyEvaluatorDriveTests
{
    private static readonly AccessPolicyEvaluator Sut = new();

    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static UserAccessSnapshot MakeUser(
        Guid userId,
        Guid tenantId,
        Guid? departmentId,
        string role,
        string[] permissions)
    {
        var roleSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role };
        var permSet = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase);
        return new UserAccessSnapshot(userId, tenantId, departmentId, true, 1, roleSet, permSet);
    }

    private static ResourceAccessSnapshot MakeResource(
        Guid id,
        Guid tenantId,
        Guid ownerId,
        DriveKind driveKind,
        Guid driveOwnerId,
        FileLifecycle lifecycle = FileLifecycle.Active)
        => new(id, tenantId, null, ownerId, lifecycle, 1, driveKind, driveOwnerId);

    private static SessionAccessSnapshot ActiveSession(Guid userId) =>
        new(Guid.NewGuid(), userId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true);

    private static AccessEvaluationInput BuildInput(
        UserAccessSnapshot user,
        SessionAccessSnapshot session,
        ResourceAccessSnapshot? resource,
        IReadOnlyList<ShareGrant>? grants = null)
        => new(
            user,
            session,
            resource,
            grants ?? Array.Empty<ShareGrant>(),
            new[] { new ScopeAccessSnapshot("s", 1, false, true) },
            true,
            DateTimeOffset.UtcNow,
            "gen1",
            new AuthorizationTarget("file", resource?.Id))
        {
            Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1)
        };

    // -----------------------------------------------------------------------
    //  Tests
    // -----------------------------------------------------------------------

    [Fact]
    public void Evaluator_SharedFile_UploadedByFormerAdmin_ReadableByCurrentAdmin()
    {
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var currentAdmin = Guid.NewGuid();
        var formerAdmin = Guid.NewGuid();   // uploaded the file

        var user = MakeUser(currentAdmin, tenantId, deptId, "DepartmentAdmin",
            new[] { PermissionNames.FileRead });
        var session = ActiveSession(currentAdmin);
        // file was created by former admin — OwnerId == formerAdmin, DriveOwnerId == dept
        var resource = MakeResource(Guid.NewGuid(), tenantId, formerAdmin, DriveKind.DepartmentShared, deptId);

        var input = BuildInput(user, session, resource);
        var result = Sut.Evaluate(input, PermissionNames.FileRead);

        result.Decision.Should().Be(AuthorizationDecision.Allow);
    }

    [Fact]
    public void Evaluator_SharedFile_NotReadableByUploaderWhoIsNoLongerAdmin()
    {
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var formerAdmin = Guid.NewGuid();

        // formerAdmin is now just Employee, no longer DepartmentAdmin
        var user = MakeUser(formerAdmin, tenantId, deptId, "Employee",
            new[] { PermissionNames.FileRead });
        var session = ActiveSession(formerAdmin);
        // File in shared drive — OwnerId == formerAdmin but they're not admin anymore
        var resource = MakeResource(Guid.NewGuid(), tenantId, formerAdmin, DriveKind.DepartmentShared, deptId);

        var input = BuildInput(user, session, resource);
        var result = Sut.Evaluate(input, PermissionNames.FileRead);

        result.Decision.Should().Be(AuthorizationDecision.Deny);
    }

    [Fact]
    public void Evaluator_PersonalFile_NotReadableByDepartmentAdmin()
    {
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var employee = Guid.NewGuid();

        var user = MakeUser(admin, tenantId, deptId, "DepartmentAdmin",
            new[] { PermissionNames.FileRead });
        var session = ActiveSession(admin);
        // personal file belonging to a different user
        var resource = MakeResource(Guid.NewGuid(), tenantId, employee, DriveKind.Personal, employee);

        var input = BuildInput(user, session, resource);
        var result = Sut.Evaluate(input, PermissionNames.FileRead);

        result.Decision.Should().Be(AuthorizationDecision.Deny);
    }


    [Fact]
    public void Evaluator_PersonalFile_HandedOverToRecipient_ReadableByRecipient()
    {
        var tenantId = Guid.NewGuid();
        var formerLead = Guid.NewGuid();
        var newLead = Guid.NewGuid();

        var user = MakeUser(newLead, tenantId, null, "DepartmentAdmin",
            new[] { PermissionNames.FileRead });
        var session = ActiveSession(newLead);
        var resource = MakeResource(Guid.NewGuid(), tenantId, formerLead, DriveKind.Personal, newLead);

        var input = BuildInput(user, session, resource);
        var result = Sut.Evaluate(input, PermissionNames.FileRead);

        result.Decision.Should().Be(AuthorizationDecision.Allow);
    }
}
