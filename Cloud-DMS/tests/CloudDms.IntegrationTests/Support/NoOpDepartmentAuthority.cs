using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;

namespace CloudDms.IntegrationTests.Support;

/// <summary>No-op IDepartmentAuthority for integration tests that don't exercise interim management.</summary>
public sealed class NoOpDepartmentAuthority : IDepartmentAuthority
{
    public Task<IReadOnlyList<Guid>> GetInterimDepartmentIdsAsync(Guid actorId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());

    public Task<DepartmentActingRole> GetActingRoleAsync(Guid userId, Guid departmentId, CancellationToken ct)
        => Task.FromResult(DepartmentActingRole.None);

    public Task<DepartmentActingRole> EnsureCanActAsLeadAsync(Guid departmentId, CancellationToken ct)
        => throw new DriveAccessDeniedException("Not interim");

    public void AddInterimAuditIfNeeded(DepartmentActingRole role, Guid departmentId, string action, string entityName, Guid? entityId, string details)
    { /* no-op */ }

    public Task<bool> IsVacantAsync(Guid departmentId, CancellationToken ct)
        => Task.FromResult(false);
}
