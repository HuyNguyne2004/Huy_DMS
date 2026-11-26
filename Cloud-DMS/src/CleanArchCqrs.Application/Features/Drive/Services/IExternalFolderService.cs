using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Manages the mapping between logical folder nodes and their physical folder IDs on a storage provider.
/// </summary>
public interface IExternalFolderService
{
    /// <summary>
    /// Returns the physical folder ID for <paramref name="node"/> on <paramref name="provider"/>.
    /// Creates any missing layers top-down, persisting each ExternalFolder row immediately after creation.
    /// </summary>
    Task<string> EnsureFolderAsync(
        StorageProvider provider,
        IStorageService storage,
        StorageNode node,
        CancellationToken ct);

    /// <summary>
    /// Returns the physical folder ID already stored for <paramref name="node"/> on
    /// <paramref name="storageProviderId"/>, or <c>null</c> if not yet created.
    /// </summary>
    Task<string?> FindAsync(Guid storageProviderId, StorageNode node, CancellationToken ct);
}
