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

namespace CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;

public sealed class CreateFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    ICurrentUserService currentUserService,
    IDepartmentAuthority? departmentAuthority = null,
    IHandoverLockGuard? lockGuard = null) : IRequestHandler<CreateFolderCommand, Result<FolderDto>>
{
    public async Task<Result<FolderDto>> Handle(CreateFolderCommand request, CancellationToken cancellationToken)
    {
        // Validate name
        var nameError = FolderNameRules.Validate(request.Name);
        if (nameError != null)
            return Result.Failure<FolderDto>(nameError);

        var trimmedName = request.Name.Trim();

        // Determine drive: if parentId given, drive comes from parent; otherwise use request.Drive
        DriveRef drive;
        Guid? parentFolderId = request.ParentFolderId;
        Folder? parentFolder = null;

        if (parentFolderId.HasValue)
        {
            parentFolder = await db.Folders
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == parentFolderId.Value, cancellationToken);

            if (parentFolder is null || parentFolder.IsDeleted)
                return Result.Failure<FolderDto>("Thư mục cha không tồn tại hoặc đã bị xoá.");

            try { if (lockGuard != null) await lockGuard.EnsureNotLockedAsync(parentFolderId, cancellationToken); }
            catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }

            // Drive is inherited from parent
            drive = await driveAccessService.EnsureCanManageAsync(parentFolder.DriveKind, parentFolder.DriveOwnerId, cancellationToken);
        }
        else
        {
            drive = await driveAccessService.ResolveAsync(request.Drive, request.DepartmentId, cancellationToken);
        }

        // Check for duplicate sibling names (non-deleted, same drive)
        var siblingsQuery = db.Folders.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.DriveKind == drive.Kind
                        && f.DriveOwnerId == drive.OwnerId
                        && f.TenantId == drive.TenantId);

        if (parentFolderId.HasValue)
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == parentFolderId);
        else
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == null);

        var siblingNames = await siblingsQuery.Select(f => f.Name).ToListAsync(cancellationToken);

        if (siblingNames.Any(n => string.Equals(n, trimmedName, StringComparison.OrdinalIgnoreCase)))
            return Result.Failure<FolderDto>("Đã có thư mục cùng tên trong thư mục này.");

        var callerId = currentUserService.UserId
            ?? throw new BusinessRuleException("Không xác định được người dùng.");

        var folder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = drive.TenantId,
            Name = trimmedName,
            ParentFolderId = parentFolderId,
            DriveKind = drive.Kind,
            DriveOwnerId = drive.OwnerId,
            DepartmentId = drive.DepartmentId,
            OwnerId = callerId,
            IsDeleted = false,
        };

        db.Folders.Add(folder);

        // Audit for interim management
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
            departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "CreateFolder", "Folder", folder.Id, $"Tạo thư mục '{trimmedName}'");
        }

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success(new FolderDto(
            folder.Id,
            folder.Name,
            folder.ParentFolderId,
            folder.DriveKind,
            folder.DriveOwnerId,
            folder.CreatedAt));
    }
}
