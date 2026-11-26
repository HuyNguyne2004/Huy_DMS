using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Application.Features.Files.Downloads;

public sealed record DownloadLinkDto(Uri Url, DateTimeOffset ExpiresAt, string Mode);

public sealed record CreateDownloadLinkCommand(Guid FileId, bool AcknowledgeUnscanned)
    : IRequest<DownloadLinkDto>;

public sealed class CreateDownloadLinkHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver contextResolver,
    IFileAccessService access,
    ICurrentUserService currentUser,
    IStorageServiceFactory storageFactory,
    IDownloadTicketStore ticketStore,
    IOptions<LargeUploadOptions> opts,
    IHttpContextAccessor httpContextAccessor)
    : IRequestHandler<CreateDownloadLinkCommand, DownloadLinkDto>
{
    public async Task<DownloadLinkDto> Handle(CreateDownloadLinkCommand request, CancellationToken ct)
    {
        var context = await contextResolver.ResolveContextAsync(ct);

        // 0. Load file entry
        var file = await db.FileEntries
            .IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == request.FileId
                && f.TenantId == context.TenantId
                && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active, ct);

        // Rule 0: archive kind → 400 USE_PACKAGE_DOWNLOAD
        if (file is not null && file.ArchiveKind is not null)
            throw new UsePackageDownloadException();

        // Load content version to know scan status
        FileContentVersion? content = null;
        if (file is not null)
        {
            content = await db.FileContentVersions
                .IgnoreQueryFilters().AsNoTracking()
                .Where(v => v.TenantId == context.TenantId
                            && v.FileId == file.Id
                            && v.DocumentVersion == file.DocumentVersion
                            && v.ObjectKey != string.Empty)
                .OrderByDescending(v => v.Id)
                .FirstOrDefaultAsync(ct);
        }

        bool isTooLarge = content?.ScanStatus == FileScanStatus.TooLargeToScan
                       || (file is not null && file.ScanStatus == "TooLargeToScan");
        bool isClean = content?.ScanStatus == FileScanStatus.Clean
                    || (file is not null && file.ScanStatus == "Clean");

        // Rule 1: permission check
        FileAccessGrant? grant;
        if (file is null)
        {
            throw new FileNotFoundException404();
        }
        else if (isClean)
        {
            grant = await access.CheckAsync(context, request.FileId, PermissionNames.FileRead, ct);
        }
        else if (isTooLarge)
        {
            grant = await access.CheckUnscannedDownloadAsync(context, request.FileId, ct);
        }
        else
        {
            // Other states (Pending, Infected, Failed) → 404
            throw new FileNotFoundException404();
        }

        if (grant is null)
            throw new FileNotFoundException404();

        // Rule 2: unscanned policy enforcement
        if (isTooLarge)
        {
            var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == context.TenantId, ct)
                ?? throw new FileNotFoundException404();

            if (!tenant.AllowUnscannedLargeFileDownload)
                throw new UnscannedDownloadDisabledException();

            if (!request.AcknowledgeUnscanned)
                throw new UnscannedAckRequiredException();

            // Write audit log — IP is stored only in Details, never in log messages or error responses
            var clientIp = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
            db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = context.TenantId,
                UserId = context.Actor.UserId,
                Action = "UnscannedLargeFileDownload",
                EntityName = "FileEntry",
                EntityId = file.Id,
                Details = System.Text.Json.JsonSerializer.Serialize(new
                {
                    DocumentVersion = grant.DocumentVersion,
                    ClientIp = clientIp
                })
            });
            await db.SaveChangesAsync(ct);
        }

        // Rule 3: determine mode
        var provider = content is not null
            ? await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == content.ProviderId && p.IsActive, ct)
            : null;

        bool isLargeFile = file.SizeBytes >= LargeUploadPolicy.LargeFileThresholdBytes;
        var downloadOpts = opts.Value.Download;

        if (provider is not null && !file.ProviderNameOutOfSync)
        {
            var storage = storageFactory.CreateService(provider);
            if (storage is IDirectDownloadStorage directStorage)
            {
                var lifetime = isLargeFile
                    ? downloadOpts.LargeFileLinkLifetime
                    : TimeSpan.FromMinutes(10);
                try
                {
                    var directAccess = await directStorage.CreateDownloadUrlAsync(
                        content!.ObjectKey, file.Name, lifetime, ct);
                    if (directAccess is not null)
                    {
                        // Direct mode — do NOT log URL (security)
                        return new DownloadLinkDto(directAccess.Url, directAccess.ExpiresAt, "direct");
                    }
                }
                catch { /* fall through to proxied */ }
                finally
                {
                    (storage as IDisposable)?.Dispose();
                }
            }
            else
            {
                (storage as IDisposable)?.Dispose();
            }
        }

        // Proxied mode — issue ticket
        var ticket = new DownloadTicket(
            TenantId: context.TenantId,
            UserId: context.Actor.UserId,
            FileId: request.FileId,
            DocumentVersion: grant.DocumentVersion,
            SessionId: context.Actor.SessionId,
            IssuedAt: DateTimeOffset.UtcNow,
            FirstUsedAt: null);
        var token = ticketStore.Issue(ticket);

        var proxyUrl = new Uri(
            $"/api/files/{request.FileId}/download?ticket={Uri.EscapeDataString(token)}",
            UriKind.Relative);
        var expiresAt = ticket.IssuedAt.AddMinutes(5);
        return new DownloadLinkDto(proxyUrl, expiresAt, "proxied");
    }
}

// ── Exceptions ──────────────────────────────────────────────────────────────

public sealed class UsePackageDownloadException : Exception
{
    public UsePackageDownloadException() : base("USE_PACKAGE_DOWNLOAD") { }
}

public sealed class FileNotFoundException404 : Exception
{
    public FileNotFoundException404() : base("File not found.") { }
}

public sealed class UnscannedDownloadDisabledException : Exception
{
    public UnscannedDownloadDisabledException()
        : base("Tổ chức của bạn không cho phép tải tệp chưa được quét virus.") { }
}

public sealed class UnscannedAckRequiredException : Exception
{
    public UnscannedAckRequiredException() : base("UNSCANNED_ACK_REQUIRED") { }
}

public sealed class TooManyDownloadsException : Exception
{
    public TooManyDownloadsException() : base("TOO_MANY_DOWNLOADS") { }
}
