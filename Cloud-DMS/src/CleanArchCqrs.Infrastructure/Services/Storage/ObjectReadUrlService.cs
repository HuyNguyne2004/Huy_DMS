using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public sealed class ObjectReadUrlService(
    IApplicationDbContext db,
    IAesEncryptionService encryption,
    IOptions<LargeUploadOptions> largeUploadOptions) : IObjectReadUrlService
{
    private static readonly TimeSpan DefaultMaxLifetime = TimeSpan.FromMinutes(10);

    public async Task<ObjectReadAccess> CreateAsync(ReadUrlRequest request, CancellationToken cancellationToken)
    {
        if (request.Purpose is not ("download" or "inline" or "stream"))
            throw new ArgumentException("Invalid read purpose.");
        if (request.Purpose == "inline" && request.ContentType is not
            ("application/pdf" or "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "text/plain")
            || request.Purpose == "stream" && request.ContentType is not
            ("audio/mpeg" or "audio/mp4" or "audio/ogg" or "audio/wav" or "video/mp4" or "video/webm"))
            throw new ArgumentException("Unsupported MIME for read purpose.");
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == request.ProviderId && p.IsActive, cancellationToken)
            ?? throw new InvalidOperationException("Storage provider is unavailable.");
        if (provider.Type != StorageProviderType.S3)
            throw new NotSupportedException("This storage provider does not support direct read URLs.");

        // For download purpose with large files, allow up to LargeFileLinkLifetime; otherwise cap at 10 min.
        var maxLifetime = DefaultMaxLifetime;
        if (request.Purpose == "download")
        {
            var opts = largeUploadOptions.Value.Download;
            // Caller can request up to LargeFileLinkLifetime; non-large files are still capped at 10 min
            // We rely on the caller having already validated the file size; we simply allow the extended window.
            if (request.Lifetime > DefaultMaxLifetime)
                maxLifetime = opts.LargeFileLinkLifetime;
        }

        if (request.Lifetime <= TimeSpan.Zero || request.Lifetime > maxLifetime
            || string.IsNullOrWhiteSpace(request.ObjectKey))
            throw new ArgumentException("Invalid read URL request.");
        using var adapter = new S3StorageService(encryption.Decrypt(provider.ConfigEncrypted));
        return await adapter.CreateReadUrlAsync(request.ObjectKey, request.FileName,
            request.ContentType, request.Purpose, request.Lifetime, cancellationToken);
    }
}
