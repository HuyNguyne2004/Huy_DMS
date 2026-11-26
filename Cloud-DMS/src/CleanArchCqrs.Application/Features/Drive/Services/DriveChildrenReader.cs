using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Shared helper for reading drive children (folders + files + breadcrumb) given an already-resolved DriveRef.
/// </summary>
public sealed class DriveChildrenReader(IApplicationDbContext db)
{
    public async Task<Result<DriveChildrenDto>> ReadAsync(DriveRef drive, Guid? folderId, CancellationToken ct)
    {
        // Validate folderId if given
        if (folderId.HasValue)
        {
            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == folderId.Value, ct);

            if (folder is null || folder.IsDeleted)
                return Result.Failure<DriveChildrenDto>("Thư mục không tồn tại.");

            if (folder.DriveKind != drive.Kind || folder.DriveOwnerId != drive.OwnerId)
                return Result.Failure<DriveChildrenDto>("Thư mục không thuộc Drive này.");
        }

        // Get child folders (non-deleted, sorted by name)
        var childFoldersQuery = db.Folders.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.DriveKind == drive.Kind
                        && f.DriveOwnerId == drive.OwnerId
                        && f.TenantId == drive.TenantId);

        if (folderId.HasValue)
            childFoldersQuery = childFoldersQuery.Where(f => f.ParentFolderId == folderId);
        else
            childFoldersQuery = childFoldersQuery.Where(f => f.ParentFolderId == null);

        var childFolders = await childFoldersQuery
            .OrderBy(f => f.Name)
            .Select(f => new FolderDto(f.Id, f.Name, f.ParentFolderId, f.DriveKind, f.DriveOwnerId, f.CreatedAt)
            {
                IsPendingHandover = f.IsPendingHandover
            })
            .ToListAsync(ct);

        // Get files in current folder (non-deleted, sorted by CreatedAt desc)
        var filesQuery = db.FileEntries.AsNoTracking()
            .Where(f => !f.IsDeleted
                        && f.DriveKind == drive.Kind
                        && f.DriveOwnerId == drive.OwnerId
                        && f.TenantId == drive.TenantId);

        if (folderId.HasValue)
            filesQuery = filesQuery.Where(f => f.FolderId == folderId);
        else
            filesQuery = filesQuery.Where(f => f.FolderId == null);

        List<DriveFileDto> files;
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            // For DepartmentShared, join with Users for AuthorName
            var rawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .Join(db.Users, f => f.OwnerId, u => u.Id,
                    (f, u) => new { f, AuthorName = u.FirstName + " " + u.LastName })
                .ToListAsync(ct);

            var deptFileIds = rawFiles.Select(x => x.f.Id).ToList();
            var deptScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => deptFileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = rawFiles.Select(x =>
            {
                var status = deptScanStatuses
                    .Where(v => v.FileId == x.f.Id && v.DocumentVersion == x.f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(
                    x.f.Id, x.f.Name, x.f.SizeBytes, x.f.FolderId, x.f.DriveKind, x.f.DriveOwnerId,
                    x.f.CreatedAt, x.f.ArchiveKind, x.f.OriginalSizeBytes)
                {
                    AuthorName = x.AuthorName.Trim(),
                    ScanStatus = status
                };
            }).ToList();

            // Mix in linked files for this folder
            var linkedFilesQuery = db.DepartmentSharedLinks
                .AsNoTracking()
                .Where(l => l.DepartmentId == drive.OwnerId
                    && l.TargetFolderId == folderId
                    && !l.FileEntry.IsDeleted);

            // If TargetFolderId != null, folder must also not be deleted
            if (folderId.HasValue)
            {
                linkedFilesQuery = linkedFilesQuery.Where(l =>
                    !l.TargetFolderId.HasValue ||
                    !db.Folders.Any(folder => folder.Id == l.TargetFolderId && folder.IsDeleted));
            }

            var linkedFilesRaw = await linkedFilesQuery
                .Join(db.FileEntries, l => l.FileEntryId, fe => fe.Id, (l, fe) => new { l, fe })
                .Join(db.Users, x => x.fe.DriveOwnerId, u => u.Id,
                    (x, u) => new { x.l, x.fe, AuthorName = u.FirstName + " " + u.LastName })
                .ToListAsync(ct);

            var linkedIds = linkedFilesRaw.Select(x => x.fe.Id).ToList();
            var linkedScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => linkedIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            var linkedFiles = linkedFilesRaw.Select(x =>
            {
                var status = linkedScanStatuses
                    .Where(v => v.FileId == x.fe.Id && v.DocumentVersion == x.fe.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(
                    x.fe.Id, x.fe.Name, x.fe.SizeBytes, x.l.TargetFolderId, x.fe.DriveKind, x.fe.DriveOwnerId,
                    x.fe.CreatedAt, x.fe.ArchiveKind, x.fe.OriginalSizeBytes)
                {
                    IsSharedLink = true,
                    AuthorName = x.AuthorName,
                    ScanStatus = status
                };
            }).ToList();

            files.AddRange(linkedFiles);
        }
        else if (drive.Kind == DriveKind.Personal)
        {
            var rawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .ToListAsync(ct);

            // Check which files have been shared to a department
            var fileIds = rawFiles.Select(f => f.Id).ToList();
            var sharedFileIds = await db.DepartmentSharedLinks
                .AsNoTracking()
                .Where(l => fileIds.Contains(l.FileEntryId))
                .Select(l => l.FileEntryId)
                .ToListAsync(ct);
            var sharedFileIdSet = sharedFileIds.ToHashSet();

            var personalScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => fileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = rawFiles.Select(f =>
            {
                var status = personalScanStatuses
                    .Where(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(
                    f.Id, f.Name, f.SizeBytes, f.FolderId, f.DriveKind, f.DriveOwnerId,
                    f.CreatedAt, f.ArchiveKind, f.OriginalSizeBytes)
                {
                    IsSharedToDepartment = sharedFileIdSet.Contains(f.Id),
                    ScanStatus = status
                };
            }).ToList();
        }
        else
        {
            var otherRawFiles = await filesQuery
                .OrderByDescending(f => f.CreatedAt)
                .ToListAsync(ct);

            var otherFileIds = otherRawFiles.Select(f => f.Id).ToList();
            var otherScanStatuses = await db.FileContentVersions.AsNoTracking()
                .Where(v => otherFileIds.Contains(v.FileId))
                .Select(v => new { v.FileId, v.DocumentVersion, v.ScanStatus })
                .ToListAsync(ct);

            files = otherRawFiles.Select(f =>
            {
                var status = otherScanStatuses
                    .Where(v => v.FileId == f.Id && v.DocumentVersion == f.DocumentVersion)
                    .Select(v => v.ScanStatus.ToString())
                    .FirstOrDefault();
                return new DriveFileDto(f.Id, f.Name, f.SizeBytes, f.FolderId, f.DriveKind, f.DriveOwnerId,
                    f.CreatedAt, f.ArchiveKind, f.OriginalSizeBytes) { ScanStatus = status };
            }).ToList();
        }

        // Batch load metadata for all files in this drive view
        var allFileIds = files.Select(f => f.Id).Distinct().ToList();
        if (allFileIds.Count > 0)
        {
            var metadatas = await db.FileMetadatas.AsNoTracking()
                .Where(m => allFileIds.Contains(m.FileEntryId))
                .ToListAsync(ct);
            var metadataDict = metadatas.ToDictionary(m => m.FileEntryId);

            files = files.Select(f => f with
            {
                Metadata = metadataDict.TryGetValue(f.Id, out var meta)
                    ? new FileMetadataDto(
                        meta.Id,
                        meta.FileEntryId,
                        meta.Author,
                        meta.Title,
                        meta.OtherTitle,
                        meta.IssueYear,
                        meta.IssueMonth,
                        meta.IssueDay,
                        meta.Keywords,
                        meta.Abstract,
                        meta.Description,
                        meta.CreatedAt,
                        meta.UpdatedAt)
                    : null
            }).ToList();
        }

        // Build breadcrumb (from root to current folder)
        var breadcrumb = new List<BreadcrumbItemDto>();
        var isReadOnly = false;
        if (folderId.HasValue)
        {
            var allFolders = await db.Folders.AsNoTracking()
                .Where(f => f.TenantId == drive.TenantId && f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId)
                .Select(f => new { f.Id, f.Name, f.ParentFolderId, f.IsPendingHandover })
                .ToListAsync(ct);

            var lookup = allFolders.ToDictionary(f => f.Id, f => f);
            var path = new List<BreadcrumbItemDto>();
            var current = folderId.Value;
            while (true)
            {
                if (!lookup.TryGetValue(current, out var node)) break;
                if (node.IsPendingHandover) isReadOnly = true;
                path.Add(new BreadcrumbItemDto(node.Id, node.Name));
                if (!node.ParentFolderId.HasValue) break;
                current = node.ParentFolderId.Value;
            }
            path.Reverse();
            breadcrumb = path;
        }

        return Result.Success(new DriveChildrenDto(childFolders, files, breadcrumb) { IsReadOnly = isReadOnly });
    }
}
