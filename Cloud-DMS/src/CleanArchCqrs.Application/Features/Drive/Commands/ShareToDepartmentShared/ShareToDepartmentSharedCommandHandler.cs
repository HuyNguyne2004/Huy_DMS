using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Commands.ShareToDepartmentShared;

public sealed class ShareToDepartmentSharedCommandHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IHandoverLockGuard lockGuard,
    ILogger<ShareToDepartmentSharedCommandHandler> logger)
    : IRequestHandler<ShareToDepartmentSharedCommand, Result<DepartmentSharedLinkDto>>
{
    public async Task<Result<DepartmentSharedLinkDto>> Handle(
        ShareToDepartmentSharedCommand request, CancellationToken cancellationToken)
    {
        // 1. Validate file ownership
        var file = await db.FileEntries.FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken);
        if (file is null || file.IsDeleted
            || file.DriveKind != DriveKind.Personal
            || file.DriveOwnerId != currentUser.UserId)
            return Result.Failure<DepartmentSharedLinkDto>(SharedLinkMessages.NotOwner);

        // 2. Check handover lock
        try { await lockGuard.EnsureNotLockedAsync(file.FolderId, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<DepartmentSharedLinkDto>(ex.Message); }

        // 3. Caller must have a department
        if (currentUser.DepartmentId is null)
            return Result.Failure<DepartmentSharedLinkDto>(SharedLinkMessages.InvalidTarget);

        // 4. Validate target folder if specified
        if (request.TargetFolderId is not null)
        {
            var folder = await db.Folders.FirstOrDefaultAsync(
                f => f.Id == request.TargetFolderId, cancellationToken);
            if (folder is null || folder.IsDeleted
                || folder.DriveKind != DriveKind.DepartmentShared
                || folder.DriveOwnerId != currentUser.DepartmentId)
                return Result.Failure<DepartmentSharedLinkDto>(SharedLinkMessages.InvalidTarget);
        }

        // 5. Check for duplicate
        var existing = await db.DepartmentSharedLinks
            .AnyAsync(l => l.FileEntryId == file.Id, cancellationToken);
        if (existing)
            return Result.Failure<DepartmentSharedLinkDto>(SharedLinkMessages.AlreadyShared);

        // 6. Create link
        var link = new DepartmentSharedLink
        {
            TenantId = currentUser.TenantId!.Value,
            DepartmentId = currentUser.DepartmentId.Value,
            FileEntryId = file.Id,
            TargetFolderId = request.TargetFolderId,
            SharedByUserId = currentUser.UserId!.Value,
        };
        db.DepartmentSharedLinks.Add(link);

        // 7. Audit log
        db.AuditLogs.Add(new AuditLog
        {
            TenantId = currentUser.TenantId,
            UserId = currentUser.UserId,
            DepartmentId = currentUser.DepartmentId,
            Action = "SHARE_TO_DEPARTMENT_SHARED",
            EntityName = "FileEntry",
            EntityId = file.Id,
            Details = $"Chia sẻ tệp '{file.Name}' vào Kho chung.",
        });

        // 8. Save
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("File {FileId} shared to DepartmentShared by user {UserId}", file.Id, currentUser.UserId);

        // 9. Return DTO
        return Result.Success(new DepartmentSharedLinkDto(file.Id, currentUser.DepartmentId.Value, request.TargetFolderId));
    }
}
