using CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;
using CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.PurgeFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.RestoreFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;
using CleanArchCqrs.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
[Authorize]
[Route("api/folders")]
public class FoldersController : ApiControllerBase
{
    public sealed record CreateFolderRequest(string Name, Guid? ParentId, string? Drive, Guid? DepartmentId);
    public sealed record RenameFolderRequest(string Name);
    public sealed record MoveFolderRequest(Guid? TargetParentFolderId);

    [HttpPost]
    public async Task<IActionResult> CreateFolder([FromBody] CreateFolderRequest request, CancellationToken ct)
    {
        DriveKind drive;
        if (request.ParentId.HasValue)
        {
            // Drive will be inferred from parent in handler
            drive = DriveKind.Personal; // placeholder; handler overrides
        }
        else if (string.IsNullOrEmpty(request.Drive))
        {
            drive = DriveKind.Personal;
        }
        else if (!DriveScopeParser.TryParse(request.Drive, out drive))
        {
            return BadRequest(new { message = "Drive không hợp lệ." });
        }

        var result = await Sender.Send(new CreateFolderCommand(
            request.Name, request.ParentId, drive, request.DepartmentId), ct);
        return HandleResult(result);
    }

    [HttpPatch("{id:guid}/name")]
    public async Task<IActionResult> RenameFolder(Guid id, [FromBody] RenameFolderRequest request, CancellationToken ct)
    {
        var result = await Sender.Send(new RenameFolderCommand(id, request.Name), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/move")]
    public async Task<IActionResult> MoveFolder(Guid id, [FromBody] MoveFolderRequest request, CancellationToken ct)
    {
        var result = await Sender.Send(new MoveFolderCommand(id, request.TargetParentFolderId), ct);
        return HandleResult(result);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> TrashFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new TrashFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/restore")]
    public async Task<IActionResult> RestoreFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new RestoreFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpDelete("{id:guid}/purge")]
    public async Task<IActionResult> PurgeFolder(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new PurgeFolderCommand(id), ct);
        return HandleResult(result);
    }

    [HttpPost("{id:guid}/confirm-handover")]
    public async Task<IActionResult> ConfirmHandoverReceipt(Guid id, CancellationToken ct)
    {
        var result = await Sender.Send(new ConfirmHandoverReceiptCommand(id), ct);
        return HandleResult(result);
    }
}
