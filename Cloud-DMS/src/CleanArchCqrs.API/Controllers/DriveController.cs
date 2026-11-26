using CleanArchCqrs.Application.Features.Drive.Commands.EmptyTrash;
using CleanArchCqrs.Application.Features.Drive.Queries.GetDriveChildren;
using CleanArchCqrs.Application.Features.Drive.Queries.GetDriveTrash;
using CleanArchCqrs.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Authorize]
[Route("api/drive")]
public class DriveController : ApiControllerBase
{
    /// <summary>Shared folder roots (including empty folders), or children of a granted folder.
    /// At the root, Files retains the existing flat shared-file discovery list.</summary>
    [HttpGet("shared/children")]
    public async Task<IActionResult> GetSharedChildren([FromQuery] Guid? folderId,
        [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        return HandleResult(await Sender.Send(new CleanArchCqrs.Application.Features.Drive.Queries.GetSharedChildren
            .GetSharedChildrenQuery(folderId, pageNumber, pageSize), ct));
    }

    /// <summary>
    /// GET api/drive/children?drive=personal&amp;folderId={guid}
    /// </summary>
    [HttpGet("children")]
    public async Task<IActionResult> GetChildren(
        [FromQuery] string? drive,
        [FromQuery] Guid? departmentId,
        [FromQuery] Guid? folderId,
        CancellationToken ct)
    {
        if (!DriveScopeParser.TryParse(drive, out var driveKind))
            return BadRequest(new { message = "Drive không hợp lệ." });

        var result = await Sender.Send(new GetDriveChildrenQuery(driveKind, departmentId, folderId), ct);
        return HandleResult(result);
    }

    /// <summary>
    /// GET api/drive/trash?drive=personal&amp;departmentId={guid}
    /// </summary>
    [HttpGet("trash")]
    public async Task<IActionResult> GetTrash(
        [FromQuery] string? drive,
        [FromQuery] Guid? departmentId,
        CancellationToken ct)
    {
        if (!DriveScopeParser.TryParse(drive, out var driveKind))
            return BadRequest(new { message = "Drive không hợp lệ." });

        var result = await Sender.Send(new GetDriveTrashQuery(driveKind, departmentId), ct);
        return HandleResult(result);
    }

    /// <summary>
    /// DELETE api/drive/trash?drive=personal&amp;departmentId={guid}
    /// </summary>
    [HttpDelete("trash")]
    public async Task<IActionResult> EmptyTrash(
        [FromQuery] string? drive,
        [FromQuery] Guid? departmentId,
        CancellationToken ct)
    {
        if (!DriveScopeParser.TryParse(drive, out var driveKind))
            return BadRequest(new { message = "Drive không hợp lệ." });

        var result = await Sender.Send(new EmptyTrashCommand(driveKind, departmentId), ct);
        return HandleResult(result);
    }
}
