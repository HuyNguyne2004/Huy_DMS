namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Moves a folder or file across all physical storage providers where it currently has ExternalFolder records.
/// </summary>
public interface IPhysicalMoveService
{
    /// <summary>
    /// For each existing ExternalFolder (or file StorageKey on the file's provider):
    /// ensure the new parent folder on the same provider, then call MoveItemAsync.
    /// If one provider fails, reverses already-moved providers and throws
    /// <see cref="CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException"/>.
    /// If reversal also fails, logs the error.
    /// </summary>
    Task MoveAsync(StorageNode moved, StorageNode? newParent, DriveRef drive, CancellationToken ct);
}
