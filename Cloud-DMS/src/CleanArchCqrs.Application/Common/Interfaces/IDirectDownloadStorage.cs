using CleanArchCqrs.Application.Common.Models.Files;

namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Implemented by storage providers that can generate a direct (pre-signed) download URL
/// without routing bytes through the application server.
/// </summary>
public interface IDirectDownloadStorage
{
    /// <summary>
    /// Creates a pre-signed download URL for <paramref name="key"/>.
    /// Returns <c>null</c> when the provider cannot produce a direct URL for this object.
    /// </summary>
    Task<ObjectReadAccess?> CreateDownloadUrlAsync(
        string key,
        string fileName,
        TimeSpan lifetime,
        CancellationToken ct);
}
