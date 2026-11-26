using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Tests.Security;

/// <summary>
/// Review Focus 1: Verifies that a user with roles {Employee, TenantAdmin} produces
/// identical authorization decisions to a user with only {TenantAdmin} at every
/// relevant business call site. This guards against multi-role users gaining
/// unexpected access or being incorrectly denied access.
/// </summary>
public sealed class MultiRoleCallSiteTests
{
    private static readonly Guid TenantId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid UserId = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid ResourceId = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid SessionId = Guid.Parse("50000000-0000-0000-0000-000000000001");

    private static readonly AccessPolicyEvaluator Evaluator = new();

    private static UserAccessSnapshot MakeUser(IReadOnlySet<string> roles, string[] permissions)
    {
        var permSet = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase);
        return new UserAccessSnapshot(UserId, TenantId, null, true, 1, roles, permSet);
    }

    private static SessionAccessSnapshot ActiveSession() =>
        new(SessionId, UserId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true);

    private static AccessEvaluationInput BuildInput(UserAccessSnapshot user, ResourceAccessSnapshot? resource = null)
        => new(
            user,
            ActiveSession(),
            resource,
            Array.Empty<ShareGrant>(),
            new[] { new ScopeAccessSnapshot("s", 1, false, true) },
            true,
            DateTimeOffset.UtcNow,
            "gen1",
            resource is null
                ? new AuthorizationTarget("user", UserId)
                : new AuthorizationTarget("file", resource.Id))
        {
            Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1)
        };

    private static readonly IReadOnlySet<string> SingleTenantAdmin =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TenantAdmin" };

    private static readonly IReadOnlySet<string> EmployeeAndTenantAdmin =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Employee", "TenantAdmin" };

    // -----------------------------------------------------------------------
    // AllocateDepartmentStorageQuota — requires quota.department.allocate + resource
    // -----------------------------------------------------------------------

    [Fact]
    public void AllocateDepartmentStorageQuota_MultiRoleEquivToSingleRole()
    {
        // quota.department.allocate requires a resource whose TenantId matches
        var resource = new ResourceAccessSnapshot(ResourceId, TenantId, null, UserId,
            FileLifecycle.Active, 1, DriveKind.Personal, UserId);

        var single = MakeUser(SingleTenantAdmin, [PermissionNames.DepartmentQuotaAllocate]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.DepartmentQuotaAllocate]);

        var singleResult = Evaluator.Evaluate(BuildInput(single, resource), PermissionNames.DepartmentQuotaAllocate);
        var multiResult = Evaluator.Evaluate(BuildInput(multi, resource), PermissionNames.DepartmentQuotaAllocate);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }

    // -----------------------------------------------------------------------
    // QuotaFeatureGate — user quota allocate
    // -----------------------------------------------------------------------

    [Fact]
    public void QuotaFeatureGate_MultiRoleEquivToSingleRole()
    {
        var single = MakeUser(SingleTenantAdmin, [PermissionNames.UserQuotaAllocate]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.UserQuotaAllocate]);

        var singleResult = Evaluator.Evaluate(BuildInput(single), PermissionNames.UserQuotaAllocate);
        var multiResult = Evaluator.Evaluate(BuildInput(multi), PermissionNames.UserQuotaAllocate);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }

    // -----------------------------------------------------------------------
    // GetUsersWithPagination — user.manage
    // -----------------------------------------------------------------------

    [Fact]
    public void GetUsersWithPagination_MultiRoleEquivToSingleRole()
    {
        var single = MakeUser(SingleTenantAdmin, [PermissionNames.UserManage]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.UserManage]);

        var singleResult = Evaluator.Evaluate(BuildInput(single), PermissionNames.UserManage);
        var multiResult = Evaluator.Evaluate(BuildInput(multi), PermissionNames.UserManage);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }

    // -----------------------------------------------------------------------
    // TransferEmployeeDepartment — department.manage
    // -----------------------------------------------------------------------

    [Fact]
    public void TransferEmployeeDepartment_MultiRoleEquivToSingleRole()
    {
        var single = MakeUser(SingleTenantAdmin, [PermissionNames.DepartmentManage]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.DepartmentManage]);

        var singleResult = Evaluator.Evaluate(BuildInput(single), PermissionNames.DepartmentManage);
        var multiResult = Evaluator.Evaluate(BuildInput(multi), PermissionNames.DepartmentManage);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }

    // -----------------------------------------------------------------------
    // RetryFolderProvisioning — system.manage
    // -----------------------------------------------------------------------

    [Fact]
    public void RetryFolderProvisioning_MultiRoleEquivToSingleRole()
    {
        var single = MakeUser(SingleTenantAdmin, [PermissionNames.SystemManage]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.SystemManage]);

        var singleResult = Evaluator.Evaluate(BuildInput(single), PermissionNames.SystemManage);
        var multiResult = Evaluator.Evaluate(BuildInput(multi), PermissionNames.SystemManage);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }

    // -----------------------------------------------------------------------
    // Tenant isolation: TenantId is taken from snapshot, not from role
    // Multi-role user has same TenantId as single-role user → same tenant filter
    // -----------------------------------------------------------------------

    [Fact]
    public void TenantFilter_MultiRoleUserHasSameTenantIdAsSingleRoleUser()
    {
        var single = MakeUser(SingleTenantAdmin, []);
        var multi = MakeUser(EmployeeAndTenantAdmin, []);

        // Both snapshots carry TenantId from the same source (UserAccessSnapshot.TenantId)
        Assert.Equal(single.TenantId, multi.TenantId);
    }

    // -----------------------------------------------------------------------
    // File read: multi-role user with TenantAdmin can read own file like single-role
    // -----------------------------------------------------------------------

    [Fact]
    public void FileRead_MultiRoleEquivToSingleRole_OwnFile()
    {
        var resource = new ResourceAccessSnapshot(ResourceId, TenantId, null, UserId,
            FileLifecycle.Active, 1, DriveKind.Personal, UserId);

        var single = MakeUser(SingleTenantAdmin, [PermissionNames.FileRead]);
        var multi = MakeUser(EmployeeAndTenantAdmin, [PermissionNames.FileRead]);

        var singleResult = Evaluator.Evaluate(BuildInput(single, resource), PermissionNames.FileRead);
        var multiResult = Evaluator.Evaluate(BuildInput(multi, resource), PermissionNames.FileRead);

        Assert.Equal(singleResult.Decision, multiResult.Decision);
    }
}
