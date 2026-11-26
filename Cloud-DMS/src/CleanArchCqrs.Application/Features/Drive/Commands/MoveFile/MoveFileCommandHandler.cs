using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;

public sealed class MoveFileCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDepartmentAuthority departmentAuthority,
    IHandoverLockGuard lockGuard) : IRequestHandler<MoveFileCommand, Result<DriveFileDto>>
{
    public async Task<Result<DriveFileDto>> Handle(MoveFileCommand request, CancellationToken cancellationToken)
    {
        var file = await db.FileEntries.FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken);
        if (file is null || file.IsDeleted)
            return Result.Failure<DriveFileDto>("Tệp không tồn tại.");

        var drive = await driveAccessService.EnsureCanManageAsync(file.DriveKind, file.DriveOwnerId, cancellationToken);

        // Guard source folder
        try { await lockGuard.EnsureNotLockedAsync(file.FolderId, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<DriveFileDto>(ex.Message); }

        if (request.TargetFolderId.HasValue)
        {
            var target = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.TargetFolderId.Value, cancellationToken);

            if (target is null || target.IsDeleted)
                return Result.Failure<DriveFileDto>("Thư mục đích không tồn tại hoặc đã bị xoá.");

            if (target.DriveKind != file.DriveKind || target.DriveOwnerId != file.DriveOwnerId)
                return Result.Failure<DriveFileDto>("Không thể di chuyển tệp sang Drive khác.");

            // Guard destination folder
            try { await lockGuard.EnsureNotLockedAsync(request.TargetFolderId, cancellationToken); }
            catch (BusinessRuleException ex) { return Result.Failure<DriveFileDto>(ex.Message); }
        }

        file.FolderId = request.TargetFolderId;
        file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);

        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            TenantId = file.TenantId,
            FileId = file.Id,
            DocumentVersion = file.DocumentVersion,
            EventType = "DocumentPermissionsChanged",
            IdempotencyKey = $"move-file:{file.Id:N}:{Guid.NewGuid():N}",
            Payload = "{}"
        });

        // Audit for interim management
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
            departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "MoveFile", "FileEntry", file.Id, $"Di chuyển tệp '{file.Name}'");
        }

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success(new DriveFileDto(
            file.Id, file.Name, file.SizeBytes, file.FolderId,
            file.DriveKind, file.DriveOwnerId, file.CreatedAt, file.ArchiveKind, file.OriginalSizeBytes));
    }
}
