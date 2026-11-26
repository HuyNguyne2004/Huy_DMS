using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Commands.UnshareFromDepartmentShared;

public sealed class UnshareFromDepartmentSharedCommandHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDriveAccessService driveAccessService,
    ILogger<UnshareFromDepartmentSharedCommandHandler> logger)
    : IRequestHandler<UnshareFromDepartmentSharedCommand, Result>
{
    public async Task<Result> Handle(UnshareFromDepartmentSharedCommand request, CancellationToken cancellationToken)
    {
        // 1. Find link
        var link = await db.DepartmentSharedLinks
            .Include(l => l.FileEntry)
            .FirstOrDefaultAsync(l => l.FileEntryId == request.FileId, cancellationToken);
        if (link is null)
            return Result.Failure(SharedLinkMessages.NotShared);

        var file = link.FileEntry;

        // 2. Authorize: file owner OR can manage the DepartmentShared drive
        bool isOwner = file.DriveOwnerId == currentUser.UserId;
        bool canManage = false;
        if (!isOwner)
        {
            try
            {
                await driveAccessService.EnsureCanManageAsync(DriveKind.DepartmentShared, link.DepartmentId, cancellationToken);
                canManage = true;
            }
            catch (DriveAccessDeniedException) { /* denied — not the lead or manager */ }
        }

        if (!isOwner && !canManage)
            return Result.Failure(SharedLinkMessages.CannotUnshare);

        // 3. Remove link
        db.DepartmentSharedLinks.Remove(link);

        // 4. Audit log
        db.AuditLogs.Add(new AuditLog
        {
            TenantId = currentUser.TenantId,
            UserId = currentUser.UserId,
            DepartmentId = currentUser.DepartmentId,
            Action = "UNSHARE_FROM_DEPARTMENT_SHARED",
            EntityName = "FileEntry",
            EntityId = file.Id,
            Details = $"Gỡ tệp '{file.Name}' khỏi Kho chung.",
        });

        // 5. Save
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("File {FileId} unshared from DepartmentShared by user {UserId}", file.Id, currentUser.UserId);

        return Result.Success();
    }
}
