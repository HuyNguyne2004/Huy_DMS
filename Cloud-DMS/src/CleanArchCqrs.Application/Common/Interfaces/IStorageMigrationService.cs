using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed record MigrationObject(string Key, long Size, string MimeType, string Fingerprint, string? Sha256);
public sealed record StorageMigrationIdentity(string Authority, string Account, string Root);
public sealed record StorageMigrationPair(string SourceType, string DestinationType);
public interface IStorageMigrationEndpoint : IDisposable
{
    Task<StorageMigrationIdentity> IdentityAsync(CancellationToken ct);
    int PreferredChunkSize => 4 * 1024 * 1024;
    Task<IReadOnlyList<string>> RootPathAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    Task<MigrationObject> InspectAsync(string key, CancellationToken ct);
    Task<Stream> ReadAsync(string key, string fingerprint, long offset, long length, CancellationToken ct);
    Task<string> PrepareAsync(Guid itemId, string? parent, string mime, long size, CancellationToken ct);
    Task<string> BeginAsync(string key, string? parent, string mime, long size, CancellationToken ct);
    Task<long> OffsetAsync(string session, long size, CancellationToken ct);
    Task<long> PutAsync(string session, long offset, long total, byte[] bytes, int count, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
    Task AbortAsync(string session, CancellationToken ct);
    Task<bool> DeleteEmptyFolderAsync(string key, CancellationToken ct) => Task.FromResult(false);
}
public interface IStorageMigrationEndpointFactory
{
    IReadOnlyList<StorageMigrationPair> SupportedPairs { get; }
    IStorageMigrationEndpoint Create(StorageProvider provider);
    bool Supports(StorageProviderType source, StorageProviderType destination);
}
public sealed record StorageMigrationView(Guid Id, Guid SourceProviderId, Guid DestinationProviderId, string State,
    long Revision, long TotalBytes, long VerifiedBytes, long ConfirmedBytes, int TotalObjects, int VerifiedObjects,
    int TotalTenants, int CompletedTenants, long GrantBytes, string ErrorCode, bool Maintenance,
    DateTimeOffset? CleanupAfter, bool CleanupAuthorized);
public interface IStorageMigrationService
{
    IReadOnlyList<StorageMigrationPair> SupportedPairs { get; }
    Task<StorageMigrationView> CreateAsync(Guid source, Guid destination, string requestKey, CancellationToken ct);
    Task<IReadOnlyList<StorageMigrationView>> ListAsync(CancellationToken ct, int page = 1);
    Task<StorageMigrationView> GetAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<object>> ItemsAsync(Guid id, int page, CancellationToken ct);
    Task<StorageMigrationView> ActAsync(Guid id, string action, long revision, CancellationToken ct);
}
public sealed class StorageMigrationException(string code) : InvalidOperationException(code);
public sealed class StorageMigrationObjectNotFoundException : IOException;

public interface IMigrationCheckpointProtector
{
    string Protect(string value);
    string Unprotect(string value);
}
