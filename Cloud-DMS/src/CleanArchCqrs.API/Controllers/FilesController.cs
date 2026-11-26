using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Queries.GetExpiringFiles;
using CleanArchCqrs.Application.Features.Files.Queries.GetMyExpiringFiles;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Commands.DeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.RestoreFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Common.Exceptions;

using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Downloads;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileReadAccess;
using CleanArchCqrs.Application.Features.Files.Queries.GetTenantFiles;
using CleanArchCqrs.Application.Features.Files.Queries.GetTrashFiles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using CleanArchCqrs.Application.Features.Files.Queries.SearchFiles;
using CleanArchCqrs.Application.Features.Files.Commands.RequestFilePreview;
using CleanArchCqrs.Application.Features.Files.Queries.GetFilePreview;
using CleanArchCqrs.Application.Features.Files.Queries.GetFileText;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedByMeFiles;
using CleanArchCqrs.Application.Features.Files.Commands.ShareFile;
using CleanArchCqrs.Application.Features.Files.Commands.RevokeShare;
using CleanArchCqrs.Application.Features.Drive.Commands.ShareToDepartmentShared;
using CleanArchCqrs.Application.Features.Drive.Commands.UnshareFromDepartmentShared;
using CleanArchCqrs.Infrastructure.Services.Downloads;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Route("api/files")]
public class FilesController : ApiControllerBase
{
    [Authorize(Policy = "file.read")]
    [EnableRateLimiting("file-search")]
    [HttpPost("{id:guid}/preview")]
    public async Task<ActionResult> RequestPreview(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return await FilePreviewHttpResult.ExecuteAsync(async () =>
            FilePreviewHttpResult.Preview(await Sender.Send(new RequestFilePreviewCommand(id), ct)), ct);
    }

    [Authorize(Policy = "file.read")]
    [EnableRateLimiting("file-search")]
    [HttpGet("{id:guid}/preview")]
    public async Task<ActionResult> GetPreview(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return await FilePreviewHttpResult.ExecuteAsync(async () =>
            FilePreviewHttpResult.Preview(await Sender.Send(new GetFilePreviewQuery(id), ct)), ct);
    }

    [Authorize(Policy = "file.read")]
    [EnableRateLimiting("file-search")]
    [HttpGet("{id:guid}/text")]
    public async Task<ActionResult> GetText(Guid id, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        return await FilePreviewHttpResult.ExecuteAsync(async () =>
        {
            var result = await Sender.Send(new GetFileTextQuery(id, limit, cursor), ct);
            return new ObjectResult(result) { StatusCode = result.Status == "pending" ? 202 : result.Status == "unavailable" ? 404 : 200 };
        }, ct);
    }
    /// <summary>
    /// Uploads a single file or multiple files with Quota validation, Virus scan, Hash calculation, and Multi-Cloud routing.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("upload")]
    [HttpPost("upload")]
    [RequestSizeLimit(100 * 1024 * 1024)] // 100 MB
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(Result<MultipleFileUploadResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> Upload(
        [FromForm] List<IFormFile> files,
        [FromForm] Guid? folderId, [FromForm] string? drive = null, [FromForm] Guid? departmentId = null)
    {
        if (!DriveScopeParser.TryParse(drive, out var driveKind))
            return BadRequest(Result.Failure("Invalid drive scope."));
        if (files == null || files.Count == 0)
        {
            return BadRequest(Result.Failure("Không tìm thấy tệp tin đính kèm để tải lên."));
        }

        if (files.Count > 20)
        {
            return BadRequest(Result.Failure("Mỗi lần tải lên chỉ được phép gửi tối đa 20 tệp tin."));
        }

        var response = new MultipleFileUploadResultDto();

        try
        {
            var packaged = await Sender.Send(new UploadArchiveCommand(files.Select(item =>
                new ArchiveSource(item.FileName, item.OpenReadStream, item.Length)).ToArray(),
                Array.Empty<string>(), $"package-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip", folderId, false,
                driveKind, departmentId, true, files.Count == 1 ? files[0].ContentType : null), HttpContext.RequestAborted);
            if (!packaged.IsSuccess || packaged.Value is null) return BadRequest(packaged);
            response.Uploaded.Add(packaged.Value);
            return Ok(Result<MultipleFileUploadResultDto>.Success(response));
        }
        catch (ArgumentException) { return BadRequest(Result.Failure("Invalid package paths or sizes.")); }
        catch (InvalidDataException) { return BadRequest(Result.Failure("Invalid package content.")); }
    }

    public sealed record BeginMultipartRequest(string FileName, long SizeBytes, Guid? FolderId,
        Guid? ReplaceFileId, string? Drive = null, Guid? DepartmentId = null, string? ArchiveKind = null);
    public sealed record CompleteMultipartRequest(IReadOnlyList<MultipartPart>? Parts = null, string? CloudFileId = null);
    public sealed record PresignPartRequest(string? ChecksumSha256 = null);

    [Authorize]
    [HttpPost("upload-sessions")]
    public async Task<ActionResult<MultipartUploadSessionDto>> BeginMultipart(
        [FromBody] BeginMultipartRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!DriveScopeParser.TryParse(request.Drive, out var driveKind))
                return BadRequest(new { message = "Invalid drive scope." });
            var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;
            var result = await Sender.Send(new BeginMultipartUploadCommand(request.FileName,
                request.SizeBytes, request.FolderId, request.ReplaceFileId, key, driveKind, request.DepartmentId, request.ArchiveKind), cancellationToken);
            return Ok(result);
        }
        catch (CleanArchCqrs.Application.Common.Exceptions.UploadRouteMismatchException ex)
        {
            return BadRequest(new { code = "UPLOAD_ROUTE_MISMATCH", message = ex.Message });
        }
        catch (CleanArchCqrs.Application.Common.Exceptions.TooManyActiveUploadsException ex)
        {
            return Conflict(new { code = "TOO_MANY_ACTIVE_UPLOADS", message = ex.Message });
        }
        catch (BlockedExtensionException)
        {
            return BadRequest(new { code = "BLOCKED_EXTENSION", message = "Loại tệp này không được phép tải lên." });
        }
        catch (NotSupportedException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (UploadQuotaExceededException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (CleanArchCqrs.Application.Common.Exceptions.ProviderUploadLimitedException ex)
        {
            var retryAfterSeconds = ex.RetryAfter.HasValue ? (int?)Math.Ceiling(ex.RetryAfter.Value.TotalSeconds) : null;
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { code = "PROVIDER_LIMITED", retryAfterSeconds });
        }
    }

    [Authorize]
    [HttpPost("upload-sessions/{id:guid}/parts/{number:int}/url")]
    public async Task<ActionResult<MultipartPartUrlDto>> PresignPart(Guid id, int number,
        [FromBody] PresignPartRequest? body,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return Ok(await Sender.Send(new PresignMultipartPartCommand(id, number, body?.ChecksumSha256), cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Nhận một phần dữ liệu từ client rồi đẩy tiếp lên provider.
    ///
    /// Cần cho Google Drive: phiên resumable do backend tạo nên Google không trả header CORS
    /// cho origin của trang web, và mọi PUT thẳng từ trình duyệt bị chặn (405 + thiếu
    /// Access-Control-Allow-Origin). Với provider cho PUT trực tiếp (S3, OneDrive) thì endpoint
    /// này trả 501 và client quay về dùng presigned URL.
    /// </summary>
    [Authorize]
    [HttpPut("upload-sessions/{id:guid}/parts/{number:int}")]
    public async Task<ActionResult<ProxyUploadPartDto>> UploadPart(Guid id, int number,
        [FromQuery] long offset, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var length = Request.ContentLength;
        if (length is null or <= 0)
            return BadRequest(new { message = "Thiếu Content-Length cho phần dữ liệu." });
        try
        {
            return Ok(await Sender.Send(
                new ProxyUploadPartCommand(id, number, Request.Body, offset, length.Value), cancellationToken));
        }
        catch (NotSupportedException)
        {
            // Provider nay cho trinh duyet PUT truc tiep: client dung lai duong presign.
            return StatusCode(StatusCodes.Status501NotImplemented, new { code = "PROXY_UPLOAD_NOT_SUPPORTED" });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (UploadSessionExpiredException ex)
        {
            return StatusCode(StatusCodes.Status410Gone, new { message = ex.Message });
        }
    }

    [Authorize]
    [HttpPost("upload-sessions/{id:guid}/complete")]
    public async Task<ActionResult<MultipartCompletionDto>> CompleteMultipart(Guid id,
        [FromBody] CompleteMultipartRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Accepted(await Sender.Send(new CompleteMultipartUploadCommand(id, request.Parts, request.CloudFileId), cancellationToken));
        }
        catch (UploadCompletionMismatchException)
        {
            return Conflict(new { code = "UPLOAD_OBJECT_MISMATCH", message = "Tệp đã tải lên không khớp với phiên upload." });
        }
    }

    [Authorize]
    [HttpDelete("upload-sessions/{id:guid}")]
    public async Task<ActionResult> AbortMultipart(Guid id, CancellationToken cancellationToken)
    {
        return Ok(await Sender.Send(new AbortMultipartUploadCommand(id), cancellationToken));
    }

    [Authorize]
    [HttpGet("upload-sessions/{id:guid}")]
    [ProducesResponseType(typeof(UploadSessionStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UploadSessionStatusDto>> GetUploadSession(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var dto = await Sender.Send(new GetUploadSessionQuery(id), cancellationToken);
            return Ok(dto);
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (CleanArchCqrs.Application.Common.Exceptions.ProviderUploadLimitedException ex)
        {
            var retryAfterSeconds = ex.RetryAfter.HasValue ? (int?)Math.Ceiling(ex.RetryAfter.Value.TotalSeconds) : null;
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { code = "PROVIDER_LIMITED", retryAfterSeconds });
        }
    }

    [Authorize]
    [HttpGet("upload-sessions")]
    [ProducesResponseType(typeof(UploadSessionStatusDto[]), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<UploadSessionStatusDto>>> ListUploadSessions(
        [FromQuery] string? status = null, CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        if (status != null && !string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { code = "UNSUPPORTED_STATUS_FILTER" });
        var result = await Sender.Send(new ListPendingUploadSessionsQuery(), cancellationToken);
        return Ok(result);
    }

    [Authorize]
    [HttpPost("upload-sessions/{id:guid}/resume")]
    [ProducesResponseType(typeof(ResumeUploadSessionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public async Task<ActionResult<ResumeUploadSessionDto>> ResumeUploadSession(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var dto = await Sender.Send(new ResumeUploadSessionCommand(id), cancellationToken);
            return Ok(dto);
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (UploadSessionExpiredException)
        {
            return StatusCode(StatusCodes.Status410Gone,
                new { code = "UPLOAD_SESSION_EXPIRED", message = "Phiên upload đã hết hạn." });
        }
    }

    public sealed record HeartbeatRequest(
        [property: System.Text.Json.Serialization.JsonPropertyName("uploadedBytes")] long ReportedUploadedBytes = 0);

    [Authorize]
    [HttpPost("upload-sessions/{id:guid}/heartbeat")]
    public async Task<ActionResult<HeartbeatUploadSessionDto>> Heartbeat(Guid id,
        [FromBody] HeartbeatRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await Sender.Send(
                new HeartbeatUploadSessionCommand(id, request.ReportedUploadedBytes), cancellationToken));
        }
        catch (UploadSessionExpiredException)
        {
            return StatusCode(StatusCodes.Status410Gone,
                new { code = "UPLOAD_SESSION_EXPIRED", message = "Phiên upload đã hết hạn." });
        }
    }

    /// <summary>
    /// Gets list of files and storage quota summary for tenant.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("file-search")]
    [HttpGet]
    [ProducesResponseType(typeof(Result<TenantStorageSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetTenantFiles(
        [FromQuery] Guid? tenantId, 
        [FromQuery] Guid? departmentId,
        [FromQuery] Guid? folderId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null)
    {
        var query = new GetTenantFilesQuery
        {
            TenantId = tenantId,
            DepartmentId = departmentId,
            FolderId = folderId,
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm
        };

        Response.Headers.CacheControl = "no-store";
        return await FileSearchHttpResult.ExecuteAsync(async () =>
            HandleResult(await Sender.Send(query, HttpContext.RequestAborted)), HttpContext.RequestAborted);
    }

    [Authorize]
    [EnableRateLimiting("file-search")]
    [HttpGet("search")]
    public async Task<ActionResult> Search([FromQuery] string q, [FromQuery] string mode = "hybrid",
        [FromQuery] Guid? folderId = null, [FromQuery] int pageSize = 20,
        [FromQuery] string? cursor = null, CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        return await FileSearchHttpResult.ExecuteAsync(async () =>
            Ok(await Sender.Send(new SearchFilesQuery(q, mode, folderId, pageSize, cursor), cancellationToken)), cancellationToken);
    }

    /// <summary>
    /// Creates a download link (direct pre-signed URL or proxied ticket URL) for a file.
    /// </summary>
    public sealed record CreateDownloadLinkRequest(bool AcknowledgeUnscanned = false);

    [Authorize(Policy = "file.read")]
    [HttpPost("{id:guid}/download-link")]
    public async Task<IActionResult> CreateDownloadLink(
        [FromRoute] Guid id,
        [FromBody] CreateDownloadLinkRequest? body,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var dto = await Sender.Send(
                new CreateDownloadLinkCommand(id, body?.AcknowledgeUnscanned ?? false), ct);
            return Ok(dto);
        }
        catch (UsePackageDownloadException)
        {
            return BadRequest(new { code = "USE_PACKAGE_DOWNLOAD" });
        }
        catch (FileNotFoundException404)
        {
            return NotFound();
        }
        catch (UnscannedDownloadDisabledException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden,
                new { code = "UNSCANNED_DOWNLOAD_DISABLED", message = ex.Message });
        }
        catch (UnscannedAckRequiredException)
        {
            return Conflict(new { code = "UNSCANNED_ACK_REQUIRED" });
        }
    }

    /// <summary>
    /// Downloads file from assigned Cloud Storage Provider.
    /// Supports optional ?ticket= for anonymous proxied downloads (issued by CreateDownloadLink).
    /// Ưu tiên cấp presigned URL và chuyển hướng (302) để client tải trực tiếp từ Object Storage.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> DownloadFile(
        [FromRoute] Guid id,
        [FromQuery] string? ticket,
        [FromServices] IDownloadTicketStore ticketStore,
        [FromServices] IFileAccessContextResolver contextResolver,
        [FromServices] IFileAccessService access,
        [FromServices] IStorageServiceFactory storageFactory,
        [FromServices] IApplicationDbContext db,
        [FromServices] ProxiedDownloadLimiter limiter,
        [FromServices] IOptions<LargeUploadOptions> opts,
        [FromServices] CleanArchCqrs.Application.Common.Interfaces.IAccessSnapshotStore snapshots,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        // --- Ticket-based proxied download ---
        if (!string.IsNullOrWhiteSpace(ticket))
        {
            if (!ticketStore.TryUse(ticket, out var t) || t is null)
                return Unauthorized();

            // Verify that the route id matches the ticket's file
            if (id != t.FileId) return NotFound();

            // Re-verify session via Redis: session must still be active and belong to the user
            var actor = new CleanArchCqrs.Application.Common.Authorization.ActorIdentity(t.UserId, t.SessionId);
            var resourceTarget = new CleanArchCqrs.Application.Common.Authorization.AuthorizationTarget("file", t.FileId);
            var snap = await snapshots.ReadAsync(actor, resourceTarget, ct);
            if (snap.Session is null || !snap.Session.IsActive
                || snap.Session.SessionId != t.SessionId
                || snap.Identity is null || !snap.Identity.Active)
                return Unauthorized();

            // Re-check permission using ticket's user/tenant context
            var ticketContext = new CleanArchCqrs.Application.Common.Models.Files.FileAccessContext(
                new CleanArchCqrs.Application.Common.Authorization.ActorIdentity(t.UserId, t.SessionId),
                t.TenantId);

            var isTooLarge = false;
            var fileEntry = await db.FileEntries.IgnoreQueryFilters()
                .AsNoTracking()
                .SingleOrDefaultAsync(f => f.Id == t.FileId && f.TenantId == t.TenantId
                    && !f.IsDeleted, ct);
            if (fileEntry is null) return NotFound();
            isTooLarge = fileEntry.ScanStatus == "TooLargeToScan";

            FileAccessGrant? grant;
            if (isTooLarge)
                grant = await access.CheckUnscannedDownloadAsync(ticketContext, t.FileId, ct);
            else
                grant = await access.CheckAsync(ticketContext, t.FileId,
                    PermissionNames.FileRead, ct);

            if (grant is null || grant.DocumentVersion != t.DocumentVersion)
                return Forbid();

            // Re-check unscanned-download policy (tenant may have disabled it after ticket was issued)
            if (isTooLarge)
            {
                var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(tn => tn.Id == t.TenantId, ct);
                if (tenant is null || !tenant.AllowUnscannedLargeFileDownload)
                    return StatusCode(StatusCodes.Status403Forbidden, new { code = "UNSCANNED_DOWNLOAD_DISABLED" });
            }

            // Acquire limiter slot for the duration of this stream
            var downloadOpts = opts.Value.Download;
            var slot = limiter.TryAcquire(t.TenantId, t.UserId,
                downloadOpts.MaxProxiedPerUser, downloadOpts.MaxProxiedPerTenant);
            if (slot is null)
                return StatusCode(StatusCodes.Status429TooManyRequests, new { code = "TOO_MANY_DOWNLOADS" });
            HttpContext.Response.RegisterForDispose(slot);

            var content = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(v => v.TenantId == t.TenantId && v.FileId == t.FileId
                    && v.DocumentVersion == t.DocumentVersion && v.ObjectKey != string.Empty, ct);
            if (content is null) return NotFound();

            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == content.ProviderId && p.IsActive, ct);
            if (provider is null) return NotFound();

            var storage = storageFactory.CreateService(provider);
            // Register storage for disposal after MVC finishes streaming the response body
            if (storage is IDisposable disposableStorage)
                HttpContext.Response.RegisterForDispose(disposableStorage);

            // Handle Range header
            var rangeHeader = Request.Headers.Range.ToString();
            if (!string.IsNullOrEmpty(rangeHeader) && storage is IRangeObjectStorage rangedStorage)
            {
                // Parse simple "bytes=start-end"
                if (System.Net.Http.Headers.RangeHeaderValue.TryParse(rangeHeader, out var rangeValue)
                    && rangeValue.Unit == "bytes"
                    && rangeValue.Ranges.Count == 1)
                {
                    var range = rangeValue.Ranges.First();
                    long totalSize = content.SizeBytes;
                    long from = range.From ?? 0;
                    long to = range.To ?? (totalSize - 1);
                    if (from < 0 || to >= totalSize || from > to)
                        return StatusCode(StatusCodes.Status416RangeNotSatisfiable);

                    long length = to - from + 1;
                    await using var rangeStream = await rangedStorage.OpenRangeAsync(content.ObjectKey, from, length, ct);
                    Response.StatusCode = StatusCodes.Status206PartialContent;
                    Response.Headers.ContentRange = $"bytes {from}-{to}/{totalSize}";
                    Response.Headers.ContentLength = length;
                    Response.Headers.ContentType = content.ContentType;
                    SetContentDisposition(fileEntry.Name);
                    await rangeStream.CopyToAsync(Response.Body, ct);
                    return new EmptyResult();
                }
            }

            // Full download
            var stream = await storage.DownloadFileAsync(content.ObjectKey, ct);
            SetContentDisposition(fileEntry.Name);
            return new FileStreamResult(stream, content.ContentType)
            {
                FileDownloadName = fileEntry.Name,
                EnableRangeProcessing = false
            };
        }

        // --- Authenticated download (original behaviour) ---
        if (!User.Identity?.IsAuthenticated ?? true)
            return Unauthorized();

        var readAccess = await Sender.Send(new GetFileReadAccessQuery(id, "download"), ct);
        if (readAccess.IsSuccess && readAccess.Value != null)
        {
            return Redirect(readAccess.Value.Url.ToString());
        }

        var result = await Sender.Send(new DownloadFileQuery(id), ct);
        if (!result.IsSuccess || result.Value == null)
        {
            return BadRequest(result.Error ?? "Không thể tải tệp tin.");
        }

        return File(result.Value.Stream, result.Value.ContentType, result.Value.FileName);
    }

    private void SetContentDisposition(string fileName)
    {
        var safe = new string(fileName.Where(c => !char.IsControl(c) && c is not '"' and not '\\').ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safe)) safe = "file";
        Response.Headers.ContentDisposition =
            $"attachment; filename=\"{safe}\"; filename*=UTF-8''{Uri.EscapeDataString(safe)}";
    }

    [Authorize(Policy = "file.read")]
    [HttpGet("{id:guid}/read-access")]
    public async Task<ActionResult> GetReadAccess([FromRoute] Guid id,
        [FromQuery] string purpose = "download", CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(new GetFileReadAccessQuery(id, purpose), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Chuyển tệp tin vào thùng rác (Soft Delete). Chưa xóa vật lý trên Cloud và chưa giải phóng Quota.
    /// </summary>
    [Authorize]
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult> DeleteFile([FromRoute] Guid id, [FromHeader(Name="Idempotency-Key")] string? idempotencyKey = null)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;
        var command = new DeleteFileCommand(id, key);
        return await FileMutationHttpResult.ExecuteAsync(()=>Sender.Send(command, HttpContext.RequestAborted));
    }

    /// <summary>
    /// Lấy danh sách tệp tin trong thùng rác (Recycle Bin) có phân quyền theo Role.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("file-search")]
    [HttpGet("trash")]
    [ProducesResponseType(typeof(Result<TrashFileListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetTrashFiles(
        [FromQuery] Guid? tenantId,
        [FromQuery] Guid? departmentId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null)
    {
        var query = new GetTrashFilesQuery
        {
            TenantId = tenantId,
            DepartmentId = departmentId,
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm
        };
        Response.Headers.CacheControl = "no-store";
        return await FileSearchHttpResult.ExecuteAsync(async () =>
            HandleResult(await Sender.Send(query, HttpContext.RequestAborted)), HttpContext.RequestAborted);
    }

    /// <summary>
    /// Khôi phục tệp tin từ thùng rác trở lại danh sách hoạt động.
    /// </summary>
    [Authorize]
    [HttpPost("{id:guid}/restore")]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult> RestoreFile([FromRoute] Guid id, [FromHeader(Name="Idempotency-Key")] string? idempotencyKey = null)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;
        var command = new RestoreFileCommand(id, key);
        return await FileMutationHttpResult.ExecuteAsync(()=>Sender.Send(command, HttpContext.RequestAborted));
    }

    /// <summary>
    /// Xóa vĩnh viễn tệp tin khỏi Cloud Storage và giải phóng Quota.
    /// </summary>
    [Authorize]
    [HttpDelete("{id:guid}/permanent")]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(OperationStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult> PermanentDeleteFile([FromRoute] Guid id, [FromHeader(Name="Idempotency-Key")] string? idempotencyKey = null)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;
        var command = new PermanentDeleteFileCommand(id, key);
        return await FileMutationHttpResult.ExecuteAsync(()=>Sender.Send(command, HttpContext.RequestAborted));
    }

    public record ShareFileApiRequest(string Email, string? Role = "Viewer", DateTimeOffset? ExpiresAt = null);

    /// <summary>
    /// Lấy danh sách tệp tin được chia sẻ với người dùng hiện tại.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("file-search")]
    [HttpGet("shared")]
    [ProducesResponseType(typeof(Result<SharedFileListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetSharedFiles(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? fileType = null,
        [FromQuery] string? sharedBy = null,
        [FromQuery] string? sortBy = "date",
        [FromQuery] string? sortDirection = "desc")
    {
        var query = new GetSharedFilesQuery
        {
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm,
            FileType = fileType,
            SharedBy = sharedBy,
            SortBy = sortBy,
            SortDirection = sortDirection
        };

        Response.Headers.CacheControl = "no-store";
        return await FileSearchHttpResult.ExecuteAsync(async () =>
            SharingResult(await Sender.Send(query, HttpContext.RequestAborted)), HttpContext.RequestAborted);
    }

    /// <summary>
    /// Lấy danh sách các tệp tin do người dùng hiện tại chia sẻ cho người khác.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("file-search")]
    [HttpGet("shared-by-me")]
    [ProducesResponseType(typeof(Result<SharedByMeFileListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetSharedByMeFiles(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? fileType = null,
        [FromQuery] string? recipientEmail = null,
        [FromQuery] string? sortBy = "date",
        [FromQuery] string? sortDirection = "desc")
    {
        var query = new GetSharedByMeFilesQuery
        {
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm,
            FileType = fileType,
            RecipientEmail = recipientEmail,
            SortBy = sortBy,
            SortDirection = sortDirection
        };

        Response.Headers.CacheControl = "no-store";
        return await FileSearchHttpResult.ExecuteAsync(async () =>
            SharingResult(await Sender.Send(query, HttpContext.RequestAborted)), HttpContext.RequestAborted);
    }

    /// <summary>
    /// Chia sẻ tệp tin cho người dùng khác trong cùng tổ chức.
    /// </summary>
    [Authorize]
    [HttpPost("{id:guid}/share")]
    [ProducesResponseType(typeof(Result<SharedFileItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> ShareFile(
        [FromRoute] Guid id,
        [FromBody] ShareFileApiRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null)
    {
        var command = new ShareFileCommand(id, request.Email, request.Role ?? "Viewer", request.ExpiresAt, idempotencyKey);
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(command, HttpContext.RequestAborted);
        if (result.Error == "Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ."
            || result.Error == FileSharingPolicy.TenantAdminExcluded)
            return StatusCode(StatusCodes.Status403Forbidden, result);
        return HandleResult(result);
    }

    /// <summary>
    /// Thu hồi quyền chia sẻ tệp tin của người dùng.
    /// </summary>
    [Authorize]
    [HttpDelete("{id:guid}/share/{recipientId:guid}")]
    [ProducesResponseType(typeof(Result), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> RevokeShare(
        [FromRoute] Guid id,
        [FromRoute] Guid recipientId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null)
    {
        var command = new RevokeShareCommand(id, recipientId, idempotencyKey);
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(command, HttpContext.RequestAborted);
        if (result.Error == "Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ."
            || result.Error == FileSharingPolicy.TenantAdminExcluded)
            return StatusCode(StatusCodes.Status403Forbidden, result);
        return HandleResult(result);
    }
    [Authorize]
    [EnableRateLimiting("share-candidates")]
    [HttpGet("{id:guid}/share-candidates")]
    public async Task<ActionResult> GetShareCandidates(Guid id, [FromQuery] string? q, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(new GetShareCandidatesQuery(id, q), ct);
        if (result.Error == "Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ."
            || result.Error == FileSharingPolicy.TenantAdminExcluded)
            return StatusCode(StatusCodes.Status403Forbidden, result);
        return HandleResult(result);
    }

    /// <summary>List active direct recipients. Only the file owner may manage sharing.</summary>
    [HttpGet("{id:guid}/shares")]
    [ProducesResponseType(typeof(Result<List<FileShareRecipientDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> GetFileShares(Guid id)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await Sender.Send(new GetFileSharesQuery(id), HttpContext.RequestAborted);
        if (result.Error == "Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ."
            || result.Error == FileSharingPolicy.TenantAdminExcluded)
            return StatusCode(StatusCodes.Status403Forbidden, result);
        return HandleResult(result);
    }
    private ActionResult SharingResult<T>(Result<T> result) =>
        result.Error == FileSharingPolicy.TenantAdminExcluded
            ? StatusCode(StatusCodes.Status403Forbidden, result)
            : HandleResult(result);

    public sealed record DepartmentShareRequest(Guid? TargetFolderId);

    /// <summary>
    /// Chia sẻ tệp cá nhân vào Kho chung của phòng.
    /// </summary>
    [Authorize]
    [HttpPost("{id:guid}/department-share")]
    [ProducesResponseType(typeof(Result<DepartmentSharedLinkDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> ShareToDepartmentShared(
        [FromRoute] Guid id,
        [FromBody] DepartmentShareRequest request,
        CancellationToken ct)
    {
        var result = await Sender.Send(new ShareToDepartmentSharedCommand(id, request.TargetFolderId), ct);
        return HandleResult(result);
    }

    /// <summary>
    /// Gỡ tệp khỏi Kho chung của phòng.
    /// </summary>
    [Authorize]
    [HttpDelete("{id:guid}/department-share")]
    [ProducesResponseType(typeof(Result), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> UnshareFromDepartmentShared([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new UnshareFromDepartmentSharedCommand(id), ct);
        return HandleResult(result);
    }

    public sealed record RenameFileRequest(string Name);
    public sealed record MoveFileRequest(Guid? TargetFolderId);

    [Authorize]
    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> RenameFile(Guid id, [FromBody] RenameFileRequest request, CancellationToken ct)
    {
        var result = await Sender.Send(
            new CleanArchCqrs.Application.Features.Drive.Commands.RenameFile.RenameFileCommand(id, request.Name), ct);
        return HandleResult(result);
    }

    [Authorize]
    [HttpPost("{id:guid}/move")]
    public async Task<IActionResult> MoveFile(Guid id, [FromBody] MoveFileRequest request, CancellationToken ct)
    {
        var result = await Sender.Send(
            new CleanArchCqrs.Application.Features.Drive.Commands.MoveFile.MoveFileCommand(id, request.TargetFolderId), ct);
        return HandleResult(result);
    }

    /// <summary>
    /// Quản trị viên tổ chức xem danh sách các tệp tin sắp hết hạn lưu trữ trong toàn tổ chức.
    /// </summary>
    [Authorize(Policy = "storage.manage")]
    [HttpGet("expiring")]
    [ProducesResponseType(typeof(Result<ExpiringFilesSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetExpiringFiles(
        [FromQuery] int days = 7,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? departmentId = null)
    {
        var result = await Sender.Send(new GetExpiringFilesQuery(days, pageNumber, pageSize, departmentId));
        return HandleResult(result);
    }

    /// <summary>
    /// Người dùng xem danh sách các tệp tin của chính mình sắp hết hạn lưu trữ để chủ động sao lưu hoặc dọn dẹp.
    /// </summary>
    [Authorize(Policy = "file.read")]
    [HttpGet("my-expiring")]
    [ProducesResponseType(typeof(Result<ExpiringFilesSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetMyExpiringFiles(
        [FromQuery] int days = 7,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await Sender.Send(new GetMyExpiringFilesQuery(days, pageNumber, pageSize));
        return HandleResult(result);
    }

}
