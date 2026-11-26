using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

public sealed record BeginMultipartUploadCommand(string FileName, long SizeBytes, Guid? FolderId,
    Guid? ReplaceFileId, string IdempotencyKey, DriveKind Drive = DriveKind.Personal,
    Guid? DepartmentId = null, string? ArchiveKind = null) : MediatR.IRequest<MultipartUploadSessionDto>;
public sealed record MultipartUploadSessionDto(Guid SessionId, Guid FileId, long DocumentVersion,
    DateTimeOffset ExpiresAt, long ReservedBytes, string Protocol = "S3Multipart",
    string? DirectUploadUrl = null, int RecommendedChunkSizeBytes = 3276800,
    bool IsLargeFile = false, int PartSizeBytes = 0, int? TotalParts = null,
    int MaxConcurrency = 1, DateTimeOffset IdleExpiresAt = default, DateTimeOffset AbsoluteExpiresAt = default);
public sealed record PresignMultipartPartCommand(Guid SessionId, int PartNumber, string? ChecksumSha256 = null)
    : MediatR.IRequest<MultipartPartUrlDto>;
public sealed record MultipartPartUrlDto(Uri Url, DateTimeOffset ExpiresAt);

/// <summary>
/// Đẩy một phần dữ liệu lên provider QUA BACKEND thay vì để trình duyệt PUT thẳng.
/// Cần cho Google Drive: phiên resumable do backend tạo nên Google không cấp quyền CORS cho
/// origin của trang web, mọi PUT từ trình duyệt bị chặn ngay (405 + thiếu
/// Access-Control-Allow-Origin). Server gọi thì không vướng CORS.
/// </summary>
public sealed record ProxyUploadPartCommand(Guid SessionId, int PartNumber, Stream Content,
    long Offset, long ContentLength) : MediatR.IRequest<ProxyUploadPartDto>;
/// <param name="ConfirmedBytes">Tổng số byte provider xác nhận đã nhận, dùng làm offset kế tiếp.</param>
public sealed record ProxyUploadPartDto(long ConfirmedBytes, bool IsComplete);
public sealed record CompleteMultipartUploadCommand(Guid SessionId, IReadOnlyList<MultipartPart>? Parts = null,
    string? ExternalCloudFileId = null)
    : MediatR.IRequest<MultipartCompletionDto>;
public sealed record MultipartCompletionDto(Guid FileId, long DocumentVersion, MutationReceipt Receipt);
public sealed record AbortMultipartUploadCommand(Guid SessionId) : MediatR.IRequest<bool>;
public sealed record HeartbeatUploadSessionCommand(Guid SessionId, long ReportedUploadedBytes)
    : MediatR.IRequest<HeartbeatUploadSessionDto>;
public sealed record HeartbeatUploadSessionDto(DateTimeOffset ExpiresAt);

public sealed class BeginMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<BeginMultipartUploadCommand, MultipartUploadSessionDto>
{
    public Task<MultipartUploadSessionDto> Handle(BeginMultipartUploadCommand request, CancellationToken ct) =>
        service.BeginAsync(request, ct);
}
public sealed class PresignMultipartPartHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<PresignMultipartPartCommand, MultipartPartUrlDto>
{
    public Task<MultipartPartUrlDto> Handle(PresignMultipartPartCommand request, CancellationToken ct) =>
        service.PresignAsync(request, ct);
}
public sealed class ProxyUploadPartHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ProxyUploadPartCommand, ProxyUploadPartDto>
{
    public Task<ProxyUploadPartDto> Handle(ProxyUploadPartCommand request, CancellationToken ct) =>
        service.ProxyUploadPartAsync(request, ct);
}
public sealed class CompleteMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<CompleteMultipartUploadCommand, MultipartCompletionDto>
{
    public Task<MultipartCompletionDto> Handle(CompleteMultipartUploadCommand request, CancellationToken ct) =>
        service.CompleteAsync(request, ct);
}
public sealed class AbortMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<AbortMultipartUploadCommand, bool>
{
    public Task<bool> Handle(AbortMultipartUploadCommand request, CancellationToken ct) =>
        service.AbortAsync(request, ct);
}
public sealed class HeartbeatUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<HeartbeatUploadSessionCommand, HeartbeatUploadSessionDto>
{
    public Task<HeartbeatUploadSessionDto> Handle(HeartbeatUploadSessionCommand request, CancellationToken ct) =>
        service.HeartbeatAsync(request.SessionId, request.ReportedUploadedBytes, ct);
}

// ── Session status / list / resume ──────────────────────────────────────────

public sealed record GetUploadSessionQuery(Guid SessionId)
    : MediatR.IRequest<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>;
public sealed record ListPendingUploadSessionsQuery()
    : MediatR.IRequest<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>>;
public sealed record ResumeUploadSessionCommand(Guid SessionId)
    : MediatR.IRequest<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto>;

public sealed class GetUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<GetUploadSessionQuery, CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>
{
    public Task<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto> Handle(
        GetUploadSessionQuery request, CancellationToken ct) =>
        service.GetSessionAsync(request.SessionId, ct);
}
public sealed class ListPendingUploadSessionsHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ListPendingUploadSessionsQuery, IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>>
{
    public Task<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>> Handle(
        ListPendingUploadSessionsQuery request, CancellationToken ct) =>
        service.ListPendingAsync(ct);
}
public sealed class ResumeUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ResumeUploadSessionCommand, CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto>
{
    public Task<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto> Handle(
        ResumeUploadSessionCommand request, CancellationToken ct) =>
        service.ResumeSessionAsync(request.SessionId, ct);
}

public sealed class MultipartUploadService(
    IApplicationDbContext db, UploadAuthorization authorization,
    UploadQuota quota, IStorageServiceFactory storageFactory,
    IAuthorizationMutationCoordinator coordinator, IConfiguration configuration,
    IDriveAccessService driveAccess, IQuotaPlacementService quotaPlacement,
    IExternalFolderService externalFolderService,
    IHandoverLockGuard? lockGuard = null,
    IOptions<LargeUploadOptions>? largeUploadOptions = null,
    IProviderLimitDetector? providerLimitDetector = null,
    IMemoryCache? memoryCache = null)
{
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan PartUrlLifetime = TimeSpan.FromMinutes(10);

    public async Task<MultipartUploadSessionDto> BeginAsync(BeginMultipartUploadCommand command, CancellationToken ct)
    {
        ValidateKey(command.IdempotencyKey);
        if (command.ArchiveKind is not null && command.ArchiveKind is not ("file" or "folder" or "batch")) throw new ArgumentException("Invalid archive kind.");
        // Phân luồng file lớn: gọi ValidateRoute trước mọi thao tác quota hay cloud
        LargeUploadPolicy.ValidateRoute(command.SizeBytes, command.ArchiveKind);
        var uploadOpts = largeUploadOptions?.Value?.Upload;
        var maxBytes = uploadOpts?.MaxStorageBytes
            ?? (long.TryParse(configuration["Upload:MaxStorageBytes"], out var configuredMaximum) ? configuredMaximum : 50L * 1024 * 1024 * 1024);
        var stagingLimit = uploadOpts?.MaxStagingBytesPerProvider
            ?? (long.TryParse(configuration["Upload:MaxStagingBytesPerProvider"], out var configuredStaging) ? configuredStaging : 200L * 1024 * 1024 * 1024);
        if (maxBytes <= 0 || command.SizeBytes <= 0 || command.SizeBytes > maxBytes
            || string.IsNullOrWhiteSpace(command.FileName) || command.FileName.Length > 255)
            throw new ArgumentException("Invalid upload size or name.");
        var requestHash = Hash(JsonSerializer.Serialize(new
        {
            command.FileName, command.ArchiveKind,
            command.SizeBytes,
            command.FolderId,
            command.ReplaceFileId,
            Drive = command.Drive.ToString(),
            command.DepartmentId
        }));
        var (context, user, _) = await authorization.RequireAsync(command.FolderId, command.ReplaceFileId, ct);

        // Guard handover lock for destination folder
        if (lockGuard != null) await lockGuard.EnsureNotLockedAsync(command.FolderId, ct);

        // Drive resolution
        DriveRef driveRef;
        if (command.FolderId.HasValue)
        {
            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == command.FolderId.Value && !f.IsDeleted, ct)
                ?? throw new AuthorizationChangedException();
            driveRef = await driveAccess.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, ct);
        }
        else
        {
            driveRef = await driveAccess.ResolveAsync(command.Drive, command.DepartmentId, ct);
        }

        // Pick quota allocation
        var fileId = command.ReplaceFileId ?? Guid.NewGuid();
        var version = 1L;
        var quotaUserId = user.Id;
        var quotaDepartmentId = user.DepartmentId;
        long previousSize = 0;
        Guid? previousProviderId = null;
        QuotaAllocation allocation;
        StorageProvider provider;

        if (command.ReplaceFileId.HasValue)
        {
            var old = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
                f.Id == fileId && f.TenantId == context.TenantId && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active, ct) ?? throw new AuthorizationChangedException();
            version = checked(old.DocumentVersion + 1);
            quotaUserId = old.OwnerId;
            quotaDepartmentId = old.OwningDepartmentId ?? old.DepartmentId;
            previousSize = old.SizeBytes;
            previousProviderId = old.StorageProviderId;
            if (!await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().AnyAsync(v =>
                v.TenantId == context.TenantId && v.FileId == fileId
                && v.DocumentVersion == old.DocumentVersion
                && v.ProviderId == old.StorageProviderId && v.ObjectKey == old.StorageKey
                && v.SizeBytes == old.SizeBytes, ct))
                throw new InvalidOperationException("The current file version must be reconciled before replacement.");
            if (old.QuotaAllocationId == null)
                throw new BusinessRuleException(QuotaMessages.ReplaceNoAllocation);
            if (await quotaPlacement.IsUploadLockedAsync(driveRef, ct))
                throw new UploadQuotaExceededException(QuotaMessages.Locked);
            allocation = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(a => a.Id == old.QuotaAllocationId.Value, ct);
            provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == old.StorageProviderId && p.IsActive, ct)
                ?? throw new InvalidOperationException("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
        }
        else
        {
            allocation = await quotaPlacement.PickAsync(driveRef, command.SizeBytes, ct);
            provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == allocation.StorageProviderId && p.IsActive, ct)
                ?? throw new InvalidOperationException("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
        }

        var isLargeFile = command.SizeBytes > LargeUploadPolicy.LargeFileThresholdBytes;

        // Kiểm tra giới hạn kích thước file theo nhà cung cấp
        var providerMax = LargeUploadPolicy.MaxBytesFor(provider.Type);
        if (command.SizeBytes > providerMax)
            throw new ArgumentException($"Kích thước tệp vượt quá giới hạn của nhà cung cấp lưu trữ ({providerMax:N0} bytes).");

        // Idempotency check runs BEFORE the too-many-uploads count so that a retry of a lost Begin
        // response while at the session limit returns the original session instead of 409.
        var prior = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s =>
            s.TenantId == context.TenantId && s.UserId == user.Id && s.IdempotencyKey == command.IdempotencyKey, ct);
        if (prior is not null)
        {
            if (prior.RequestHash != requestHash
                || prior.Status is FileUploadStatus.Failed or FileUploadStatus.Expired)
                throw new BusinessRuleException("Idempotency key conflicts with an existing upload.");
            var priorProtocol = provider.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";
            var priorDirectUrl = provider.Type == StorageProviderType.S3 ? null : prior.MultipartUploadId;
            return ToDto(prior, priorProtocol, priorDirectUrl);
        }

        // Kiểm tra số phiên upload file lớn đang hoạt động
        if (isLargeFile)
        {
            var maxLargeSessions = uploadOpts?.MaxActiveLargeSessionsPerUser ?? 3;
            var activeLargeSessions = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                .CountAsync(s => s.TenantId == context.TenantId && s.UserId == user.Id
                    && s.IsLargeFile && s.Status == FileUploadStatus.Pending, ct);
            if (activeLargeSessions >= maxLargeSessions)
                throw new TooManyActiveUploadsException(
                    "Bạn đang có quá nhiều tệp lớn upload dở. Hãy hoàn tất hoặc huỷ bớt.");
        }
        if (provider.Type == StorageProviderType.Local)
            throw new NotSupportedException("Local storage does not support direct cloud uploads. Kho lưu trữ của tổ chức hiện là Local Storage, không hỗ trợ tải trực tiếp lên Cloud. Vui lòng sử dụng tính năng 'Tải lên (Server)'.");
        var logicalReservation = Math.Max(0, command.SizeBytes - previousSize);
        var providerReservation = previousProviderId == provider.Id
            ? logicalReservation : command.SizeBytes;
        // For OneDrive large-file sessions embed the real filename in the key so the item on OneDrive
        // carries the proper name, which flows through to direct-download URLs.
        var key = isLargeFile && provider.Type == StorageProviderType.OneDrive
            ? $"objects/{context.TenantId:N}/{fileId:N}/{version}/{Guid.NewGuid():N}/{LargeUpload.OneDriveNameSanitizer.Sanitize(command.FileName, 255)}"
            : $"objects/{context.TenantId:N}/{fileId:N}/{version}/{Guid.NewGuid():N}";
        using var storage = storageFactory.CreateService(provider) as IMultipartObjectStorage
            ?? throw new NotSupportedException("Provider does not support multipart upload.");
        if (command.ArchiveKind is not null && storage is not IRangeObjectStorage)
            throw new NotSupportedException("The selected provider does not support compressed storage byte ranges.");
        // Resolve physical folder on provider
        var storageNode = command.FolderId.HasValue
            ? StorageNode.ForFolder(command.FolderId.Value)
            : StorageNode.DriveRoot(driveRef.Kind, driveRef.OwnerId);
        var parentFolderId = await externalFolderService.EnsureFolderAsync(
            provider, (IStorageService)storage, storageNode, ct);
        if (command.ArchiveKind is null && !Application.Features.Files.Commands.UploadFile.UploadFileCommandValidator.IsAllowedExtension(command.FileName))
            throw new Common.Exceptions.BlockedExtensionException();
        string uploadId;
        try
        {
            uploadId = await storage.BeginAsync(key, command.ArchiveKind is null ? "application/octet-stream" : "application/zip", parentFolderId, command.SizeBytes, ct);
        }
        catch (Exception ex) when (IsProviderLimitException(ex, out var limitRetryAfter))
        {
            await RecordProviderLimitAuditAsync(context.TenantId, provider.Type.ToString(), ct);
            throw new ProviderUploadLimitedException(limitRetryAfter);
        }
        var now = DateTimeOffset.UtcNow;
        var idleTimeout  = uploadOpts?.SessionIdleTimeout  ?? TimeSpan.FromHours(24);
        var maxLifetime  = uploadOpts?.SessionMaxLifetime  ?? TimeSpan.FromDays(7);
        var (partSize, totalParts) = isLargeFile
            ? LargeUploadPolicy.ComputePartSize(provider.Type, command.SizeBytes)
            : (0, (int?)null);
        var s3Concurrency = uploadOpts?.S3PartConcurrency ?? 4;
        var maxConcurrency = isLargeFile
            ? (provider.Type == StorageProviderType.S3 ? s3Concurrency : 1)
            : 1;

        var session = new FileUploadSession
        {
            TenantId = context.TenantId,
            UserId = user.Id,
            QuotaUserId = quotaUserId,
            DepartmentId = quotaDepartmentId,
            FileId = fileId,
            DocumentVersion = version,
            PreviousDocumentVersion = command.ReplaceFileId.HasValue ? version - 1 : null,
            ProviderId = provider.Id,
            ObjectKey = key,
            MultipartUploadId = uploadId,
            FileName = command.FileName,
            ContentType = command.ArchiveKind is null ? "application/octet-stream" : "application/x-clouddms-zip-" + command.ArchiveKind,
            FolderId = command.FolderId,
            ReservedBytes = command.SizeBytes,
            IdempotencyKey = command.IdempotencyKey,
            PreviousSizeBytes = previousSize,
            PreviousProviderId = previousProviderId,
            QuotaReservedBytes = logicalReservation,
            ProviderReservedBytes = providerReservation,
            RequestHash = requestHash,
            ExpiresAt = isLargeFile ? now.Add(idleTimeout) : now.Add(SessionLifetime),
            QuotaAllocationId = allocation.Id,
            // Large file fields
            IsLargeFile = isLargeFile,
            PartSizeBytes = partSize,
            TotalParts = totalParts ?? 0,
            LastActivityAt = now,
            AbsoluteExpiresAt = isLargeFile ? now.Add(maxLifetime) : now.Add(SessionLifetime),
            ChecksumAlgorithm = null, // SHA-256 checksum omitted: GetPreSignedUrlRequest cannot sign x-amz-checksum-sha256
        };
        var commitAttempted = false;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                // A lost commit acknowledgement must not reserve quota a second time.
                // This server-generated session identity is stable across strategy retries.
                if (await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(s => s.Id == session.Id, ct)) return;
                commitAttempted = false;
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                try
                {
                    await quota.ReserveAllocationAsync(allocation.Id, logicalReservation, ct, providerReservation);
                }
                catch (UploadQuotaExceededException ex) when (command.ReplaceFileId.HasValue
                    && (ex.Message == QuotaMessages.Locked || ex.Message == QuotaMessages.NoPart))
                {
                    throw new UploadQuotaExceededException(QuotaMessages.ReplaceNoRoom);
                }
                await quota.ReserveStagingAsync(provider.Id, command.SizeBytes, stagingLimit, ct);
                if (command.ReplaceFileId.HasValue)
                {
                    FileEntry[] locked;
                    if (db.Database.IsRelational())
                    {
                        locked = await db.FileEntries.FromSqlInterpolated(
                            $"SELECT * FROM `FileEntries` WHERE `Id` = {fileId} AND `TenantId` = {context.TenantId} FOR UPDATE")
                            .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct);
                    }
                    else
                    {
                        locked = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                            .Where(f => f.Id == fileId && f.TenantId == context.TenantId).ToArrayAsync(ct);
                    }
                    if (locked.Length != 1 || locked[0].DocumentVersion != version - 1
                        || locked[0].SizeBytes != previousSize
                        || locked[0].StorageProviderId != previousProviderId
                        || locked[0].OwnerId != quotaUserId || locked[0].IsDeleted
                        || locked[0].Lifecycle != FileLifecycle.Active)
                        throw new AuthorizationChangedException();
                }
                db.FileUploadSessions.Add(session);
                await db.SaveChangesAsync(ct);
                commitAttempted = true;
                await tx.CommitAsync(ct);
            });
        }
        catch
        {
            // An uncertain commit needs reconciliation; aborting could destroy a committed session.
            if (!commitAttempted)
            {
                try { await storage.AbortAsync(key, uploadId, CancellationToken.None); }
                catch { /* An expired orphan is cleaned by the storage lifecycle policy. */ }
            }
            throw;
        }
        var protocol = provider.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";
        var directUrl = provider.Type == StorageProviderType.S3 ? null : uploadId;
        return ToDto(session, protocol, directUrl, maxConcurrency: maxConcurrency);
    }

    public async Task<MultipartPartUrlDto> PresignAsync(PresignMultipartPartCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);
        var sessionProvider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);

        // Presign counts as activity — update LastActivityAt and recompute ExpiresAt first
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset effectiveExpiry;
        if (session.IsLargeFile)
        {
            var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
            var updated = CloneWithActivity(session, now);
            effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(updated, opts);
            if (effectiveExpiry <= now)
                throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
            if (db.Database.IsRelational())
                await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.LastActivityAt, now)
                        .SetProperty(x => x.ExpiresAt, effectiveExpiry), ct);
            else
            {
                var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending, ct);
                if (entity != null)
                {
                    entity.LastActivityAt = now;
                    entity.ExpiresAt = effectiveExpiry;
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        else
        {
            effectiveExpiry = session.ExpiresAt;
            if (session.Status != FileUploadStatus.Pending || effectiveExpiry <= now)
                throw new InvalidOperationException("Upload session is not open.");
        }

        if (sessionProvider.Type != StorageProviderType.S3)
        {
            return new(new Uri(session.MultipartUploadId), effectiveExpiry);
        }

        if (command.PartNumber is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(command.PartNumber));
        using var storage = await StorageAsync(session, ct);
        var expiresAt = now.Add(PartUrlLifetime);
        if (expiresAt > effectiveExpiry) expiresAt = effectiveExpiry;
        return new(await storage.PresignPartAsync(session.ObjectKey, session.MultipartUploadId,
            command.PartNumber, expiresAt - now, command.ChecksumSha256, ct), expiresAt);
    }

    /// <summary>
    /// Nhận một phần dữ liệu từ client rồi đẩy tiếp lên provider. Dùng cho provider mà
    /// trình duyệt không PUT thẳng được — hiện là Google Drive, vì phiên resumable do
    /// backend tạo nên Google chặn CORS với origin của trang web.
    ///
    /// Dùng lại đúng bộ kiểm tra của <see cref="PresignAsync"/>: phiên còn mở, quyền ghi
    /// vào thư mục đích, provider còn bật, và gia hạn phiên theo hoạt động.
    /// </summary>
    public async Task<ProxyUploadPartDto> ProxyUploadPartAsync(ProxyUploadPartCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);
        _ = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);

        if (session.Status != FileUploadStatus.Pending)
            throw new InvalidOperationException("Upload session is not open.");

        var now = DateTimeOffset.UtcNow;
        DateTimeOffset effectiveExpiry;
        if (session.IsLargeFile)
        {
            var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
            effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(CloneWithActivity(session, now), opts);
            if (effectiveExpiry <= now) throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
        }
        else
        {
            effectiveExpiry = session.ExpiresAt;
            if (effectiveExpiry <= now) throw new InvalidOperationException("Upload session is not open.");
        }

        var total = session.ReservedBytes;
        if (command.Offset < 0 || command.ContentLength <= 0 || command.Offset + command.ContentLength > total)
            throw new ArgumentOutOfRangeException(nameof(command.Offset), "PART_RANGE_INVALID");

        using var storage = await StorageAsync(session, ct);
        var confirmed = await storage.UploadPartAsync(session.ObjectKey, session.MultipartUploadId,
            command.Content, command.Offset, command.ContentLength, total, ct);

        // Ghi lại tiến độ THẬT do provider xác nhận. Đường presign cũ chỉ biết con số client
        // tự khai, nên khi client đẩy hỏng mà vẫn đếm thì server hiển thị sai tiến độ.
        if (db.Database.IsRelational())
            await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastActivityAt, now)
                    .SetProperty(x => x.ExpiresAt, effectiveExpiry)
                    .SetProperty(x => x.ReportedUploadedBytes, confirmed), ct);

        return new(confirmed, confirmed >= total);
    }

    public async Task<HeartbeatUploadSessionDto> HeartbeatAsync(Guid sessionId, long reportedUploadedBytes,
        CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        if (session.Status != FileUploadStatus.Pending)
            throw new InvalidOperationException("Upload session is not open.");
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;
        // Check expiry against the CURRENT session state before extending LastActivityAt.
        // Using CloneWithActivity(session, now) would always return now+idleTimeout, masking real expiry.
        var currentExpiry = UploadSessionLifecycle.ComputeExpiresAt(session, opts);
        if (currentExpiry <= now)
            throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
        var updated = CloneWithActivity(session, now, reportedUploadedBytes);
        var newExpiry = UploadSessionLifecycle.ComputeExpiresAt(updated, opts);
        if (db.Database.IsRelational())
            await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == sessionId && s.Status == FileUploadStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastActivityAt, now)
                    .SetProperty(x => x.ReportedUploadedBytes, reportedUploadedBytes)
                    .SetProperty(x => x.ExpiresAt, newExpiry), ct);
        else
        {
            var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == sessionId && s.Status == FileUploadStatus.Pending, ct);
            if (entity != null)
            {
                entity.LastActivityAt = now;
                entity.ReportedUploadedBytes = reportedUploadedBytes;
                entity.ExpiresAt = newExpiry;
                await db.SaveChangesAsync(ct);
            }
        }
        return new HeartbeatUploadSessionDto(newExpiry);
    }

    private static FileUploadSession CloneWithActivity(FileUploadSession s, DateTimeOffset activityAt,
        long? reportedBytes = null)
    {
        // Return a lightweight proxy for computation — we do not track this object.
        return new FileUploadSession
        {
            LastActivityAt = activityAt,
            AbsoluteExpiresAt = s.AbsoluteExpiresAt,
            ProviderSessionExpiresAt = s.ProviderSessionExpiresAt,
            ReportedUploadedBytes = reportedBytes ?? s.ReportedUploadedBytes
        };
    }

    public async Task<MultipartCompletionDto> CompleteAsync(CompleteMultipartUploadCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);

        string manifestHash;
        MultipartPart[]? orderedParts = null;
        if (!string.IsNullOrWhiteSpace(command.ExternalCloudFileId))
        {
            manifestHash = Hash($"cloud-file:{command.ExternalCloudFileId.Trim()}");
        }
        else if (command.Parts != null && command.Parts.Count > 0)
        {
            if (command.Parts.Count is < 1 or > 10000
                || command.Parts.Select(p => p.Number).Distinct().Count() != command.Parts.Count
                || command.Parts.OrderBy(p => p.Number).Select((p, i) => p.Number == i + 1).Any(ok => !ok)
                || command.Parts.Any(p => string.IsNullOrWhiteSpace(p.ETag) || p.ETag.Length > 128))
                throw new ArgumentException("Invalid multipart part list.");
            orderedParts = command.Parts.OrderBy(p => p.Number).ToArray();
            manifestHash = Hash(JsonSerializer.Serialize(orderedParts));
        }
        else if (session.IsLargeFile)
        {
            // For large-file sessions, both parts and cloudFileId are optional.
            // The server resolves the completed object via provider-side inspection.
            orderedParts = Array.Empty<MultipartPart>();
            manifestHash = Hash($"multipart:{session.Id:N}:provider-resolved");
        }
        else
        {
            throw new ArgumentException("Either parts list (for S3) or external cloud file ID (for Google/OneDrive) must be provided.");
        }

        if (session.Status == FileUploadStatus.Completed)
        {
            if (session.CompletionManifestHash != manifestHash)
                throw new InvalidOperationException("Completion manifest conflicts with the committed upload.");
            var old = await db.AuthorizationOperations.AsNoTracking().SingleAsync(o =>
                o.ScopeKey == "global" && o.IdempotencyKey == OperationKey(session), ct);
            return new(session.FileId, session.DocumentVersion,
                new MutationReceipt(old.Id, old.Version, old.Status));
        }
        var completeNow = DateTimeOffset.UtcNow;
        var completeOpts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var effectiveCompleteExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, completeOpts)
            : session.ExpiresAt;
        if (session.Status is FileUploadStatus.Failed or FileUploadStatus.Expired
            || session.Status == FileUploadStatus.Pending && effectiveCompleteExpiry <= completeNow)
            throw new InvalidOperationException("Upload session has expired or was aborted.");
        var (context, user, stamps) = await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);
        var claimTime = DateTimeOffset.UtcNow;
        var completionOwner = Guid.NewGuid();
        var query = db.FileUploadSessions.IgnoreQueryFilters()
            .Where(s => s.Id == session.Id
                && s.Status == FileUploadStatus.Pending && s.ExpiresAt > claimTime
                && s.CompletionManifestHash == null);
        int bound;
        if (db.Database.IsRelational())
        {
            bound = await query.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, FileUploadStatus.Completing)
                .SetProperty(x => x.CompletionManifestHash, manifestHash)
                .SetProperty(x => x.CompletionOwnerId, completionOwner)
                .SetProperty(x => x.CompletionLeaseExpiresAt, claimTime.AddMinutes(30)), ct);
        }
        else
        {
            var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == session.Id
                    && s.Status == FileUploadStatus.Pending && s.ExpiresAt > claimTime
                    && s.CompletionManifestHash == null, ct);
            if (entity != null)
            {
                entity.Status = FileUploadStatus.Completing;
                entity.CompletionManifestHash = manifestHash;
                entity.CompletionOwnerId = completionOwner;
                entity.CompletionLeaseExpiresAt = claimTime.AddMinutes(30);
                await db.SaveChangesAsync(ct);
            }
            bound = entity != null ? 1 : 0;
        }
        if (bound != 1)
            throw new InvalidOperationException("Completion is already in progress or the upload session is closed.");

        using var storage = await StorageAsync(session, ct);
        // Server resolves the completed object — client hint is validated, not trusted.
        var clientHint = command.ExternalCloudFileId?.Trim();
        ResolvedObject resolved;
        try
        {
            resolved = await CompletedObjectVerifier.ResolveAsync(session, storage, clientHint, db, ct);
        }
        catch (Common.Exceptions.BlockedFileSignatureException)
        {
            // Signature rejected: clean up the Completing session exactly like AbortAsync cleans Pending.
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, ct);
            throw;
        }

        var expectedContentType = session.ContentType.StartsWith("application/x-clouddms-zip-")
            ? "application/zip" : session.ContentType;
        if (resolved.SizeBytes <= 0 || resolved.SizeBytes > session.ReservedBytes
            || (!string.IsNullOrWhiteSpace(expectedContentType) && expectedContentType != "application/octet-stream"
                && !string.Equals(resolved.ContentType, expectedContentType, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Completed object does not match the reserved upload.");

        var resolvedManifestHash = Hash($"multipart:{session.Id:N}:{resolved.ObjectKey}:{resolved.SizeBytes}");
        var request = new MutationRequest("global", OperationKey(session),
            Hash($"multipart:{session.Id:N}:{session.FileId:N}:{session.DocumentVersion}:{resolved.SizeBytes}:{resolvedManifestHash}"));
        MutationReceipt receipt;
        try
        {
        receipt = await coordinator.ExecuteAsync(request, session.UserId, async token =>
        {
            await authorization.AssertCurrentAsync(context, user, stamps, token);
            int claimed;
            if (db.Database.IsRelational())
            {
                claimed = await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.TenantId == session.TenantId
                        && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                        && s.CompletionOwnerId == completionOwner
                        && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow
                        && s.ReservedBytes >= resolved.SizeBytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Completed), token);
            }
            else
            {
                var claimEntity = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.TenantId == session.TenantId
                        && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                        && s.CompletionOwnerId == completionOwner
                        && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow
                        && s.ReservedBytes >= resolved.SizeBytes, token);
                if (claimEntity != null) claimEntity.Status = FileUploadStatus.Completed;
                claimed = claimEntity != null ? 1 : 0;
            }
            if (claimed != 1)
                throw new InvalidOperationException("Upload session is no longer open.");
            var current = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(s => s.Id == session.Id, token);
            var stagingLimit = largeUploadOptions?.Value?.Upload?.MaxStagingBytesPerProvider
                ?? (long.TryParse(configuration["Upload:MaxStagingBytesPerProvider"], out var configuredStaging) ? configuredStaging : 200L * 1024 * 1024 * 1024);
            FileEntry file;
            if (current.PreviousDocumentVersion.HasValue)
            {
                file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f =>
                    f.TenantId == current.TenantId && f.Id == current.FileId, token);
                if (file.DocumentVersion != current.PreviousDocumentVersion || file.IsDeleted
                    || file.Lifecycle != FileLifecycle.Active || file.OwnerId != current.QuotaUserId
                    || file.SizeBytes != current.PreviousSizeBytes
                    || file.StorageProviderId != current.PreviousProviderId)
                    throw new AuthorizationChangedException();
                var oldVersion = await db.FileContentVersions.IgnoreQueryFilters().SingleAsync(v =>
                    v.TenantId == current.TenantId && v.FileId == current.FileId
                    && v.DocumentVersion == current.PreviousDocumentVersion, token);
                if (oldVersion.ProviderId != current.PreviousProviderId
                    || oldVersion.SizeBytes != current.PreviousSizeBytes
                    || oldVersion.ObjectKey != file.StorageKey
                    || oldVersion.RetainedStagingBytes != 0 || oldVersion.PhysicalStorageDeletedAt != null)
                    throw new InvalidOperationException("Previous physical version accounting has changed.");
                if (current.PreviousProviderId == current.ProviderId)
                    await quota.AdjustStagingAsync(current.ProviderId,
                        checked(current.PreviousSizeBytes - current.ReservedBytes), stagingLimit, token);
                else
                {
                    await quota.ReserveStagingAsync(oldVersion.ProviderId, oldVersion.SizeBytes, stagingLimit, token);
                    await quota.ReleaseStagingAsync(current.ProviderId, current.ReservedBytes, token);
                }
                oldVersion.RetainedStagingBytes = oldVersion.SizeBytes;
                file.DocumentVersion = current.DocumentVersion;
                file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
                file.ActiveSearchGenerationId = null;
                file.StorageProviderId = current.ProviderId;
            }
            else
            {
                await quota.ReleaseStagingAsync(current.ProviderId, current.ReservedBytes, token);
                // Load allocation to get DriveKind/DriveOwnerId
                DriveKind driveKind = DriveKind.Personal;
                Guid driveOwnerId = current.QuotaUserId;
                if (current.QuotaAllocationId.HasValue)
                {
                    var alloc = await db.QuotaAllocations.AsNoTracking()
                        .FirstOrDefaultAsync(a => a.Id == current.QuotaAllocationId.Value, token);
                    if (alloc is not null)
                    {
                        driveKind = alloc.OwnerKind == QuotaOwnerKind.DepartmentShared
                            ? DriveKind.DepartmentShared : DriveKind.Personal;
                        driveOwnerId = alloc.OwnerId;
                    }
                }
                int retentionDays = 30;
                if (current.DepartmentId.HasValue)
                {
                    var deptRetention = await db.Departments
                        .Where(d => d.Id == current.DepartmentId.Value)
                        .Select(d => d.RetentionDays)
                        .FirstOrDefaultAsync(token);
                    if (deptRetention > 0)
                    {
                        retentionDays = deptRetention;
                    }
                }

                file = new FileEntry
                {
                    Id = current.FileId,
                    TenantId = current.TenantId,
                    OwnerId = current.QuotaUserId,
                    DepartmentId = current.DepartmentId,
                    OwningDepartmentId = current.DepartmentId,
                    FolderId = current.FolderId,
                    Name = current.FileName,
                    StorageProviderId = current.ProviderId,
                    QuotaAllocationId = current.QuotaAllocationId,
                    DriveKind = driveKind,
                    DriveOwnerId = driveOwnerId,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays),
                    ExpiryWarningSentAt = null
                };
                db.FileEntries.Add(file);
            }
            file.StorageKey = resolved.ObjectKey;
            file.SizeBytes = resolved.SizeBytes;
            file.ArchiveKind = current.ContentType.StartsWith("application/x-clouddms-zip-") ? current.ContentType["application/x-clouddms-zip-".Length..] : null;
            if (file.ArchiveKind is not null) file.Name = current.FileName;
            file.OriginalSizeBytes = null;
            file.ContentType = file.ArchiveKind is "folder" or "batch" ? "application/x-clouddms-folder" : "application/octet-stream";
            file.Hash = null;
            // Determine scan status: oversized files skip content scanning but still get name-indexed.
            var maxScanBytes = long.TryParse(configuration["SearchIndex:MaxScanBytes"], out var cfgScanBytes)
                ? cfgScanBytes : 25L * 1024 * 1024;
            var isTooLargeToScan = current.IsLargeFile && resolved.SizeBytes > maxScanBytes;
            file.ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan.ToString() : "Pending";
            db.FileContentVersions.Add(new FileContentVersion
            {
                TenantId = current.TenantId,
                FileId = current.FileId,
                DocumentVersion = current.DocumentVersion,
                ObjectKey = resolved.ObjectKey,
                ProviderId = current.ProviderId,
                ContentType = file.ArchiveKind is null ? "application/octet-stream" : "application/zip",
                SizeBytes = resolved.SizeBytes,
                Hash = resolved.ProviderHash ?? string.Empty,
                ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan : FileScanStatus.Pending
            });
            // Adjust quota at commit time.
            if (current.QuotaAllocationId.HasValue)
            {
                // refund = đã đặt trước − thực tế tăng lên
                var refund = checked(current.QuotaReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes);
                if (refund > 0)
                    await quota.ReleaseAllocationAsync(current.QuotaAllocationId.Value, refund, token, refund);
                else if (refund < 0)
                    await quota.ReserveAllocationAsync(current.QuotaAllocationId.Value, -refund, token, -refund);
            }
            else
            {
                // Legacy flow: refund over-reserved amount
                var logicalRefund = checked(current.QuotaReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes);
                var providerRefund = current.PreviousProviderId == current.ProviderId
                    ? checked(current.ProviderReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes)
                    : current.ProviderReservedBytes - resolved.SizeBytes;
                await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId,
                    current.ProviderId, logicalRefund, token, providerRefund);
                if (current.PreviousProviderId.HasValue && current.PreviousProviderId != current.ProviderId)
                    await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId,
                        current.PreviousProviderId.Value, 0, token, current.PreviousSizeBytes);
            }
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = current.TenantId,
                FileId = current.FileId,
                DocumentVersion = current.DocumentVersion,
                EventType = current.PreviousDocumentVersion.HasValue ? "DocumentContentChanged" : "DocumentCreated",
                IdempotencyKey = $"multipart:{current.Id:N}",
                Payload = "{}"
            });
        }, ct);
        }
        catch (Common.Exceptions.AuthorizationChangedException)
        {
            // Destination permission was revoked after we claimed the completion slot.
            // Clean up proactively instead of leaving the session stuck in Completing.
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, CancellationToken.None, resolved.ObjectKey);
            throw;
        }
        return new(session.FileId, session.DocumentVersion, receipt);
    }

    /// <summary>
    /// Rolls back a session that is in the Completing state: sets it to Failed, releases quota, deletes the object.
    /// Used when a signature check or a permission revocation causes us to reject after claiming the completion slot.
    /// </summary>
    private async Task CleanupCompletingSessionAsync(
        FileUploadSession session, IMultipartObjectStorage storage,
        Guid completionOwner, string manifestHash, CancellationToken ct,
        string? resolvedObjectKey = null)
    {
        // Roll back Completing -> Failed
        int updated;
        if (db.Database.IsRelational())
        {
            updated = await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == session.Id && s.TenantId == session.TenantId
                    && s.Status == FileUploadStatus.Completing
                    && s.CompletionOwnerId == completionOwner
                    && s.CompletionManifestHash == manifestHash)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Failed), ct);
        }
        else
        {
            var ent = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == session.Id && s.TenantId == session.TenantId
                    && s.Status == FileUploadStatus.Completing
                    && s.CompletionOwnerId == completionOwner
                    && s.CompletionManifestHash == manifestHash, ct);
            if (ent != null) ent.Status = FileUploadStatus.Failed;
            updated = ent != null ? 1 : 0;
            await db.SaveChangesAsync(ct);
        }
        if (updated == 1)
        {
            if (session.QuotaAllocationId.HasValue)
                await quota.ReleaseAllocationAsync(session.QuotaAllocationId.Value, session.QuotaReservedBytes, ct, session.ProviderReservedBytes);
            else
                await quota.ReleaseAsync(session.TenantId, session.DepartmentId, session.QuotaUserId,
                    session.ProviderId, session.QuotaReservedBytes, ct, session.ProviderReservedBytes);
            await quota.ReleaseStagingAsync(session.ProviderId, session.ReservedBytes, ct);
        }
        // Delete the already-committed object from storage.
        // Use resolvedObjectKey if available (Google Drive / OneDrive assign a new ID on completion).
        var deleteKey = resolvedObjectKey ?? session.ObjectKey;
        try
        {
            if (await storage.InspectAsync(deleteKey, ct) is not null
                && storage is IStorageService storageSvc)
                await storageSvc.DeleteFileAsync(deleteKey, ct);
        }
        catch { /* Storage cleanup is best-effort; orphaned objects are reaped by lifecycle policy. */ }
    }

    public async Task<bool> AbortAsync(AbortMultipartUploadCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        if (session.Status == FileUploadStatus.Completed) return false;
        if (session.Status is FileUploadStatus.Failed or FileUploadStatus.Expired) return true;
        if (session.Status == FileUploadStatus.Completing) return false;
        var aborted = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Failed, ct)) return true;
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            int updated;
            if (db.Database.IsRelational())
            {
                updated = await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Failed), ct);
            }
            else
            {
                var ent = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending, ct);
                if (ent != null) ent.Status = FileUploadStatus.Failed;
                updated = ent != null ? 1 : 0;
            }
            if (updated == 1)
            {
                if (session.QuotaAllocationId.HasValue)
                {
                    // Allocation-based: quota was reserved at Begin; release it now.
                    await quota.ReleaseAllocationAsync(session.QuotaAllocationId.Value, session.QuotaReservedBytes, ct, session.ProviderReservedBytes);
                }
                else
                {
                    // Legacy flow: quota was reserved via ReleaseAsync chain.
                    await quota.ReleaseAsync(session.TenantId, session.DepartmentId, session.QuotaUserId,
                        session.ProviderId, session.QuotaReservedBytes, ct, session.ProviderReservedBytes);
                }
                await quota.ReleaseStagingAsync(session.ProviderId, session.ReservedBytes, ct);
            }
            if (!db.Database.IsRelational()) await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return updated == 1;
        });
        if (!aborted) return false;
        using var storage = await StorageAsync(session, ct);
        // Phien da duoc danh dau Failed va commit o tren, nen abort coi nhu xong. Don storage la
        // buoc phu: provider tu choi xoa thi KHONG duoc dat StorageCleanedAt, vi
        // MultipartUploadRecoveryWorker chon lai dung cac phien Failed co StorageCleanedAt == null.
        // Truoc day DeleteFileAsync nuot loi va tra false, nen cot nay van bi dat va object ro ri
        // vinh vien ma khong ai biet.
        try
        {
            if (await storage.InspectAsync(session.ObjectKey, ct) is not null)
                await ((IStorageService)storage).DeleteFileAsync(session.ObjectKey, ct);
            else
                await storage.AbortAsync(session.ObjectKey, session.MultipartUploadId, ct);
        }
        catch (Exception) { return true; }
        if (db.Database.IsRelational())
        {
            await db.FileUploadSessions.IgnoreQueryFilters().Where(s => s.Id == session.Id
                    && s.Status == FileUploadStatus.Failed && s.StorageCleanedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StorageCleanedAt, DateTimeOffset.UtcNow), ct);
        }
        else
        {
            var ent = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == session.Id
                    && s.Status == FileUploadStatus.Failed && s.StorageCleanedAt == null, ct);
            if (ent != null) { ent.StorageCleanedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); }
        }
        return true;
    }

    private async Task<FileUploadSession> RequireSessionAsync(Guid id, CancellationToken ct)
    {
        var (ctx, usr, _) = await authorization.RequireAsync(null, null, ct);
        return await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s =>
            s.Id == id && s.TenantId == ctx.TenantId && s.UserId == usr.Id, ct)
            ?? throw new UnauthorizedAccessException("Upload session is unavailable.");
    }

    private async Task<IMultipartObjectStorage> StorageAsync(FileUploadSession session, CancellationToken ct)
    {
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);
        return storageFactory.CreateService(provider) as IMultipartObjectStorage
            ?? throw new NotSupportedException("Provider does not support multipart upload.");
    }

    private static MultipartUploadSessionDto ToDto(FileUploadSession s, string protocol = "S3Multipart",
        string? directUploadUrl = null, int chunkSizeBytes = 3276800, int maxConcurrency = 1) =>
        new(s.Id, s.FileId, s.DocumentVersion, s.ExpiresAt, s.ReservedBytes, protocol, directUploadUrl, chunkSizeBytes,
            s.IsLargeFile, s.PartSizeBytes, s.TotalParts > 0 ? s.TotalParts : null, maxConcurrency,
            s.IsLargeFile ? s.ExpiresAt : default, s.IsLargeFile ? s.AbsoluteExpiresAt : default);
    private static string OperationKey(FileUploadSession s) => Hash($"multipart-complete:{s.Id:N}");
    private static string Hash(string value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("A valid Idempotency-Key is required.");
    }

    // ── Provider limit detection ─────────────────────────────────────────────

    private bool IsProviderLimitException(Exception ex, out TimeSpan? retryAfter)
    {
        retryAfter = null;
        if (providerLimitDetector == null) return false;
        var (isLimit, ra) = providerLimitDetector.TryDetect(ex);
        retryAfter = ra;
        return isLimit;
    }

    private async Task RecordProviderLimitAuditAsync(Guid tenantId, string providerName, CancellationToken ct)
    {
        // Throttle: at most 1 audit log per provider per tenant per hour
        var cacheKey = $"StorageProviderLimited:{tenantId}:{providerName}";
        if (memoryCache != null && memoryCache.TryGetValue(cacheKey, out _))
            return;

        try
        {
            var auditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Action = "StorageProviderUploadLimited",
                EntityName = "StorageProvider",
                Details = $"Provider={providerName}"
                // Note: download URL and provider-specific error details are NOT logged
            };
            db.AuditLogs.Add(auditLog);
            await db.SaveChangesAsync(ct);

            if (memoryCache != null)
                memoryCache.Set(cacheKey, true, TimeSpan.FromHours(1));
        }
        catch
        {
            // Audit log failure must not mask the original provider limit error
        }
    }

    // ── GetSessionAsync ──────────────────────────────────────────────────────

    public async Task<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto> GetSessionAsync(
        Guid sessionId, CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;

        // Determine effective ExpiresAt
        DateTimeOffset effectiveExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, opts)
            : session.ExpiresAt;

        // Determine status string — if effectively expired but DB still Pending, reflect Expired
        var statusStr = session.Status == FileUploadStatus.Pending && effectiveExpiry <= now
            ? FileUploadStatus.Expired.ToString()
            : session.Status.ToString();

        // For non-expired pending sessions call provider for real progress
        List<int> completedPartNumbers = new();
        long receivedBytes = session.ReportedUploadedBytes;

        if (session.Status == FileUploadStatus.Pending && effectiveExpiry > now)
        {
            try
            {
                using var storage = await StorageAsync(session, ct);
                var progress = await storage.GetProgressAsync(
                    session.ObjectKey, session.MultipartUploadId, session.ReservedBytes, ct);
                receivedBytes = progress.ReceivedBytes;
                completedPartNumbers = progress.Parts.Select(p => p.Number).OrderBy(n => n).ToList();
            }
            catch (Exception ex) when (IsProviderLimitException(ex, out var limitRetryAfter))
            {
                var provider2 = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
                await RecordProviderLimitAuditAsync(session.TenantId, provider2?.Type.ToString() ?? "Unknown", ct);
                throw new ProviderUploadLimitedException(limitRetryAfter);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // If provider call fails we fall back to ReportedUploadedBytes / empty parts
            }
        }

        // Derive protocol
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
        var protocol = provider?.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";

        return new CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto(
            SessionId: session.Id,
            FileId: session.FileId,
            FileName: session.FileName,
            SizeBytes: session.ReservedBytes,
            Status: statusStr,
            Protocol: protocol,
            PartSizeBytes: session.PartSizeBytes,
            TotalParts: session.TotalParts > 0 ? session.TotalParts : null,
            CompletedPartNumbers: completedPartNumbers,
            ReceivedBytes: receivedBytes,
            ExpiresAt: effectiveExpiry,
            AbsoluteExpiresAt: session.AbsoluteExpiresAt,
            FolderId: session.FolderId
        );
    }

    // ── ListPendingAsync ─────────────────────────────────────────────────────

    public async Task<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>> ListPendingAsync(
        CancellationToken ct)
    {
        var (ctx, user, _) = await authorization.RequireAsync(null, null, ct);
        var sessions = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == ctx.TenantId && s.UserId == user.Id
                && s.IsLargeFile && s.Status == FileUploadStatus.Pending)
            .ToListAsync(ct);

        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;

        // Exclude sessions that are effectively expired (idle timeout elapsed)
        sessions = sessions.Where(s => UploadSessionLifecycle.ComputeExpiresAt(s, opts) > now).ToList();

        var result = new List<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>(sessions.Count);

        // Load providers in bulk
        var providerIds = sessions.Select(s => s.ProviderId).Distinct().ToList();
        var providers = providerIds.Count > 0
            ? await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .Where(p => providerIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<Guid, StorageProvider>();

        foreach (var s in sessions)
        {
            var effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(s, opts);
            var statusStr = s.Status.ToString();
            providers.TryGetValue(s.ProviderId, out var prov);
            var protocol = prov?.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";

            result.Add(new CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto(
                SessionId: s.Id,
                FileId: s.FileId,
                FileName: s.FileName,
                SizeBytes: s.ReservedBytes,
                Status: statusStr,
                Protocol: protocol,
                PartSizeBytes: s.PartSizeBytes,
                TotalParts: s.TotalParts > 0 ? s.TotalParts : null,
                CompletedPartNumbers: Array.Empty<int>(),
                ReceivedBytes: s.ReportedUploadedBytes,
                ExpiresAt: effectiveExpiry,
                AbsoluteExpiresAt: s.AbsoluteExpiresAt,
                FolderId: s.FolderId
            ));
        }
        return result;
    }

    // ── ResumeSessionAsync ───────────────────────────────────────────────────

    public async Task<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto> ResumeSessionAsync(
        Guid sessionId, CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;
        var effectiveExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, opts)
            : session.ExpiresAt;
        if (effectiveExpiry <= now || session.Status != FileUploadStatus.Pending)
            throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");

        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
        var isS3 = provider?.Type == StorageProviderType.S3;
        var protocol = isS3 ? "S3Multipart" : "ResumableUri";
        string? directUrl = isS3 ? null : session.MultipartUploadId;
        var maxConcurrency = isS3
            ? (largeUploadOptions?.Value?.Upload?.S3PartConcurrency ?? 4)
            : 1;

        return new CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto(
            DirectUploadUrl: directUrl,
            PartSizeBytes: session.PartSizeBytes,
            Protocol: protocol,
            MaxConcurrency: maxConcurrency
        );
    }
}
