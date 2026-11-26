using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RenameFile;

public sealed class RenameFileCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDepartmentAuthority departmentAuthority,
    IHandoverLockGuard lockGuard,
    IStorageServiceFactory storageFactory,
    ILogger<RenameFileCommandHandler> logger) : IRequestHandler<RenameFileCommand, Result<DriveFileDto>>
{
    public async Task<Result<DriveFileDto>> Handle(RenameFileCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<DriveFileDto>("Tên tệp không hợp lệ.");

        var trimmedName = request.Name.Trim();
        if (trimmedName.Length == 0 || trimmedName.Length > 255)
            return Result.Failure<DriveFileDto>("Tên tệp không hợp lệ.");

        var file = await db.FileEntries.FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken);
        if (file is null || file.IsDeleted)
            return Result.Failure<DriveFileDto>("Tệp không tồn tại.");

        var drive = await driveAccessService.EnsureCanManageAsync(file.DriveKind, file.DriveOwnerId, cancellationToken);

        try { await lockGuard.EnsureNotLockedAsync(file.FolderId, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<DriveFileDto>(ex.Message); }

        file.Name = trimmedName;

        // Audit for interim management
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
            departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "RenameFile", "FileEntry", file.Id, $"Đổi tên tệp thành '{trimmedName}'");
        }

        // For large files on OneDrive, also rename the item so the provider name stays in sync.
        // The storage key (item ID) does not change on a Graph PATCH rename, so StorageKey is unchanged.
        // Any provider-side failure must NOT fail the rename: set ProviderNameOutOfSync instead.
        var isLargeFile = file.SizeBytes > LargeUploadPolicy.LargeFileThresholdBytes;
        if (isLargeFile && file.StorageProviderId.HasValue && !string.IsNullOrEmpty(file.StorageKey))
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId.Value && p.IsActive, cancellationToken);

            if (provider?.Type == StorageProviderType.OneDrive)
            {
                var storageService = storageFactory.CreateService(provider);
                using var storageDisposable = storageService as IDisposable;
                if (storageService is IItemRenameStorage renameStorage)
                {
                    try
                    {
                        await renameStorage.RenameItemAsync(file.StorageKey, trimmedName, cancellationToken);
                        file.ProviderNameOutOfSync = false;
                    }
                    catch (Exception ex)
                    {
                        // Provider rename failed — mark out of sync; rename in DMS still succeeds.
                        // Do NOT log ex.Message or ex.ToString() as Graph SDK may embed tokens/URLs.
                        logger.LogWarning(
                            "OneDrive rename failed for file {FileId}; ProviderNameOutOfSync set. {ExceptionType}",
                            file.Id, ex.GetType().Name);
                        file.ProviderNameOutOfSync = true;
                    }
                }
                else
                {
                    file.ProviderNameOutOfSync = true;
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success(new DriveFileDto(
            file.Id, file.Name, file.SizeBytes, file.FolderId,
            file.DriveKind, file.DriveOwnerId, file.CreatedAt, file.ArchiveKind, file.OriginalSizeBytes));
    }
}
