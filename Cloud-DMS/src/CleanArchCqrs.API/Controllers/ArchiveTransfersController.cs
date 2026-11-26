using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Archives;
using MediatR;
using CleanArchCqrs.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CleanArchCqrs.API.Controllers;

[ApiController, Authorize, Route("api/files")]
public sealed class ArchiveTransfersController(ISender sender) : ControllerBase
{
    /// <summary>Package multiple files or a directory selection as one ZIP and index its virtual tree.</summary>
    [HttpPost("packages"), Authorize(Policy = "file.upload"), EnableRateLimiting("upload")]
    [RequestSizeLimit(110L * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 110L * 1024 * 1024, ValueCountLimit = 12000)]
    public async Task<ActionResult> Upload([FromForm] List<IFormFile>? files, [FromForm] List<string>? relativePaths,
        [FromForm] string? name, [FromForm] Guid? folderId, [FromForm] string compression = "fastest",
        [FromForm] List<string>? directories = null, CancellationToken ct = default, [FromForm] string? drive = null, [FromForm] Guid? departmentId = null,
        [FromForm] bool transparent = false)
    {
        if (!DriveScopeParser.TryParse(drive, out var driveKind))
            return BadRequest(Result.Failure("Invalid drive scope."));
        files ??= new(); relativePaths ??= new(); directories ??= new();
        if (files.Count > 1000 || files.Count == 0 && directories.Count == 0 || relativePaths.Count != files.Count
            || compression is not ("fastest" or "store"))
            return BadRequest(Result.Failure("Supply files/directories with matching relativePaths and fastest/store compression."));
        try
        {
            var sources = files.Select((f, i) =>
            {
                return new ArchiveSource(relativePaths[i], f.OpenReadStream, f.Length);
            }).ToArray();
            var result = await sender.Send(new UploadArchiveCommand(sources, directories ?? new(),
                name ?? $"package-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip", folderId, compression == "store", driveKind, departmentId,
                transparent, files.Count == 1 ? files[0].ContentType : null), ct);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }
        catch (ArgumentException) { return BadRequest(Result.Failure("Invalid package paths, sizes or compression settings.")); }
        catch (InvalidDataException) { return BadRequest(Result.Failure("Package input is invalid.")); }
    }

    /// <summary>Browse the indexed tree without downloading the archive from storage.</summary>
    [HttpGet("{id:guid}/archive"), Authorize(Policy = "file.read")]
    public async Task<ActionResult> Tree(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await sender.Send(new GetArchiveTreeQuery(id), ct);
        return result.IsSuccess ? Ok(result) : NotFound(result);
    }

    /// <summary>Extract one member using metadata and compressed-payload byte ranges only.</summary>
    [HttpGet("{id:guid}/archive/{memberId:guid}/download"), Authorize(Policy = "file.read")]
    public async Task<ActionResult> Download(Guid id, Guid memberId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        try
        {
            var result = await sender.Send(new DownloadArchiveMemberQuery(id, memberId), ct);
            return result.IsSuccess && result.Value is not null
                ? File(result.Value.Stream, "application/octet-stream", result.Value.FileName)
                : NotFound(result);
        }
        catch (InvalidDataException) { return StatusCode(502, Result.Failure("Package range or integrity validation failed.")); }
    }
}
