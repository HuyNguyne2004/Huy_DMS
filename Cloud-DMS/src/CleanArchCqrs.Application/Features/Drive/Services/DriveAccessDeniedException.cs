namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Thrown when the caller does not have access to the requested drive.
/// Does NOT inherit <see cref="UnauthorizedAccessException"/> — that would map to 401
/// and trigger a front-end token refresh.  This exception maps to 403 Forbidden.
/// </summary>
public sealed class DriveAccessDeniedException(string message) : Exception(message);
