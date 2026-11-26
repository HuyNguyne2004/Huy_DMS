using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Resolves and enforces access rules for personal and department-shared drives.
/// </summary>
public interface IDriveAccessService
{
    /// <summary>
    /// Resolves a drive reference for the currently authenticated caller.
    /// <para>
    /// Personal drive: caller must be Employee or DepartmentAdmin; the resolved owner will be the caller's own UserId.
    /// DepartmentShared: <paramref name="departmentId"/> is required; caller must be DepartmentAdmin
    /// with <c>user.DepartmentId == departmentId</c>.
    /// TenantAdmin and SystemAdmin are always denied with "Bạn không có quyền truy cập Drive này."
    /// </para>
    /// </summary>
    Task<DriveRef> ResolveAsync(DriveKind drive, Guid? departmentId, CancellationToken ct);

    /// <summary>
    /// Resolves a drive reference for read-only access.
    /// Like <see cref="ResolveAsync"/> but DepartmentShared also allows Employee whose DepartmentId == departmentId.
    /// </summary>
    Task<DriveRef> ResolveForReadAsync(DriveKind drive, Guid? departmentId, CancellationToken ct);

    /// <summary>
    /// Verifies that the currently authenticated caller may manage the identified drive (already-existing item).
    /// Throws <see cref="DriveAccessDeniedException"/> when access is denied.
    /// </summary>
    Task<DriveRef> EnsureCanManageAsync(DriveKind kind, Guid driveOwnerId, CancellationToken ct);
}
