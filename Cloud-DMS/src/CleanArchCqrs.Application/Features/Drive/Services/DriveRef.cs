using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Identifies a resolved drive that the caller is authorised to access.
/// </summary>
public sealed record DriveRef(DriveKind Kind, Guid OwnerId, Guid TenantId, Guid? DepartmentId);
