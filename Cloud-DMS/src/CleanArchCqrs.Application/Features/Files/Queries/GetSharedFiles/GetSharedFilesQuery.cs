using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;

public record GetSharedFilesQuery : IRequest<Result<SharedFileListDto>>, ISensitiveReadRequest
{
    public Guid? FolderId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? FileType { get; init; }
    public string? SharedBy { get; init; }
    public string? SortBy { get; init; } = "date";
    public string? SortDirection { get; init; } = "desc";
}

public class GetSharedFilesQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver)
    : IRequestHandler<GetSharedFilesQuery, Result<SharedFileListDto>>
{
    public async Task<Result<SharedFileListDto>> Handle(GetSharedFilesQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue
            || request.SearchTerm?.Length > 1000)
        {
            return Result<SharedFileListDto>.Failure("INVALID_LIST_REQUEST");
        }

        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<SharedFileListDto>.Failure(FileSharingPolicy.TenantAdminExcluded);
        var actorId = context.Actor.UserId;
        var tenantId = context.TenantId;
        var nowUtc = DateTime.UtcNow;
        var nowOffset = DateTimeOffset.UtcNow;

        // 1. Direct FileShares matching current user
        var directShareFileIds = db.FileShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.SharedWithUserId == actorId
                && s.CanRead
                && (!s.ExpiresAt.HasValue || s.ExpiresAt > nowUtc))
            .Select(s => s.FileEntryId);

        // 2. ResourceGrants matching current user or user teams
        var userTeamIds = await db.TeamMembers.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.UserId == actorId)
            .Select(m => m.TeamId)
            .ToListAsync(ct);

        var directGrantFileIds = db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == tenantId
                && g.ResourceKind == ResourceKind.File
                && (!g.ExpiresAt.HasValue || g.ExpiresAt > nowOffset)
                && (g.Role == ResourceRole.Viewer || g.Role == ResourceRole.Editor || g.Role == ResourceRole.Owner)
                && ((g.PrincipalKind == PrincipalKind.User && g.PrincipalId == actorId)
                    || (g.PrincipalKind == PrincipalKind.Team && userTeamIds.Contains(g.PrincipalId))))
            .Select(g => g.ResourceId);

        // 3. Folder-level ResourceGrants
        var folderGrantRows = await db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == tenantId
                && g.ResourceKind == ResourceKind.Folder
                && (!g.ExpiresAt.HasValue || g.ExpiresAt > nowOffset)
                && (g.Role == ResourceRole.Viewer || g.Role == ResourceRole.Editor || g.Role == ResourceRole.Owner)
                && ((g.PrincipalKind == PrincipalKind.User && g.PrincipalId == actorId)
                    || (g.PrincipalKind == PrincipalKind.Team && userTeamIds.Contains(g.PrincipalId))))
            .ToListAsync(ct);

        var folderGrants = folderGrantRows.Select(g => g.ResourceId).ToList();
        var folderParents = await db.Folders.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == tenantId).ToDictionaryAsync(f => f.Id, f => f.ParentFolderId, ct);
        var accessibleFolderIds = new HashSet<Guid>(folderGrants);
        if (folderGrants.Count > 0)
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var (id, parentId) in folderParents)
                {
                    if (parentId.HasValue && accessibleFolderIds.Contains(parentId.Value))
                    {
                        if (accessibleFolderIds.Add(id))
                        {
                            changed = true;
                        }
                    }
                }
            }
        }

        // Scope of active, un-deleted files in tenant not owned by current user
        var scope = db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Include(f => f.Owner)
            .Include(f => f.Department)
            .Include(f => f.StorageProvider)
            .Where(f => f.TenantId == tenantId
                && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active
                && f.OwnerId != actorId
                && (directShareFileIds.Contains(f.Id)
                    || directGrantFileIds.Contains(f.Id)
                    || (f.FolderId.HasValue && accessibleFolderIds.Contains(f.FolderId.Value))));

        if (request.FolderId.HasValue)
            scope = scope.Where(f => f.FolderId == request.FolderId.Value);

        // Search term filter (by file name)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            scope = scope.Where(f => EF.Functions.Like(f.Name, pattern, "\\"));
        }

        scope = scope.Where(f => !db.UserRoles.IgnoreQueryFilters()
            .Any(ur => ur.UserId == f.OwnerId && ur.Role.Name == "TenantAdmin"));
        // SharedBy filter (by owner first name, last name, or email)
        if (!string.IsNullOrWhiteSpace(request.SharedBy))
        {
            var pattern = "%" + request.SharedBy.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            scope = scope.Where(f => EF.Functions.Like(f.Owner.FirstName, pattern, "\\")
                || EF.Functions.Like(f.Owner.LastName, pattern, "\\")
                || EF.Functions.Like(f.Owner.Email, pattern, "\\"));
        }

        // FileType filter
        if (!string.IsNullOrWhiteSpace(request.FileType))
        {
            var ft = request.FileType.Trim().ToLowerInvariant();
            if (ft is "pdf")
            {
                scope = scope.Where(f => f.ContentType.Contains("pdf") || f.Name.EndsWith(".pdf"));
            }
            else if (ft is "docx" or "doc" or "word")
            {
                scope = scope.Where(f => f.ContentType.Contains("word") || f.Name.EndsWith(".docx") || f.Name.EndsWith(".doc"));
            }
            else if (ft is "sheet" or "excel" or "xlsx" or "xls" or "csv")
            {
                scope = scope.Where(f => f.ContentType.Contains("sheet") || f.ContentType.Contains("excel") || f.ContentType.Contains("csv")
                    || f.Name.EndsWith(".xlsx") || f.Name.EndsWith(".xls") || f.Name.EndsWith(".csv"));
            }
            else if (ft is "slide" or "powerpoint" or "pptx" or "ppt")
            {
                scope = scope.Where(f => f.ContentType.Contains("presentation") || f.ContentType.Contains("powerpoint")
                    || f.Name.EndsWith(".pptx") || f.Name.EndsWith(".ppt"));
            }
            else if (ft is "image")
            {
                scope = scope.Where(f => f.ContentType.StartsWith("image/")
                    || f.Name.EndsWith(".jpg") || f.Name.EndsWith(".jpeg") || f.Name.EndsWith(".png") || f.Name.EndsWith(".webp") || f.Name.EndsWith(".gif") || f.Name.EndsWith(".svg"));
            }
            else if (ft is "archive" or "zip" or "rar" or "7z")
            {
                scope = scope.Where(f => f.ContentType.Contains("zip") || f.ContentType.Contains("archive") || f.ContentType.Contains("tar") || f.ContentType.Contains("compressed")
                    || f.Name.EndsWith(".zip") || f.Name.EndsWith(".rar") || f.Name.EndsWith(".7z") || f.Name.EndsWith(".tar.gz"));
            }
            else
            {
                scope = scope.Where(f => f.ContentType.Contains(ft) || f.Name.EndsWith("." + ft));
            }
        }

        var totalCount = await scope.CountAsync(ct);

        // Sorting
        var sortBy = request.SortBy?.Trim().ToLowerInvariant() ?? "date";
        var isAsc = string.Equals(request.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);

        scope = sortBy switch
        {
            "name" => isAsc ? scope.OrderBy(f => f.Name).ThenBy(f => f.Id) : scope.OrderByDescending(f => f.Name).ThenBy(f => f.Id),
            "size" => isAsc ? scope.OrderBy(f => f.SizeBytes).ThenBy(f => f.Id) : scope.OrderByDescending(f => f.SizeBytes).ThenBy(f => f.Id),
            _ => isAsc ? scope.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id) : scope.OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
        };

        var pageRows = await scope
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize + 1)
            .ToListAsync(ct);

        var hasMore = pageRows.Count > request.PageSize;
        var finalFiles = pageRows.Take(request.PageSize).ToList();
        var finalFileIds = finalFiles.Select(f => f.Id).ToList();

        // Load sharing details for permission and shared-at metadata
        var fileShares = await db.FileShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => finalFileIds.Contains(s.FileEntryId) && s.SharedWithUserId == actorId && s.CanRead && (!s.ExpiresAt.HasValue || s.ExpiresAt > nowUtc))
            .ToListAsync(ct);

        var fileGrants = await db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == tenantId
                && g.ResourceKind == ResourceKind.File
                && finalFileIds.Contains(g.ResourceId)
                && (!g.ExpiresAt.HasValue || g.ExpiresAt > nowOffset)
                && ((g.PrincipalKind == PrincipalKind.User && g.PrincipalId == actorId)
                    || (g.PrincipalKind == PrincipalKind.Team && userTeamIds.Contains(g.PrincipalId))))
            .ToListAsync(ct);

        var items = new List<SharedFileItemDto>();

        foreach (var file in finalFiles)
        {
            var sharesForThis = fileShares.Where(s => s.FileEntryId == file.Id).ToList();
            var ancestors = new HashSet<Guid>();
            var parent = file.FolderId;
            while (parent.HasValue && ancestors.Add(parent.Value))
                parent = folderParents.GetValueOrDefault(parent.Value);
            var grantsForThis = fileGrants.Where(g => g.ResourceId == file.Id)
                .Concat(folderGrantRows.Where(g => ancestors.Contains(g.ResourceId))).ToList();

            var canRead = true;
            var canWrite = sharesForThis.Any(s => s.CanWrite)
                || grantsForThis.Any(g => g.Role is ResourceRole.Editor or ResourceRole.Owner);
            var canDelete = sharesForThis.Any(s => s.CanDelete)
                || grantsForThis.Any(g => g.Role == ResourceRole.Owner);

            var permissionLevel = canDelete ? "Owner" : (canWrite ? "Editor" : "Viewer");

            var sharedAtDates = sharesForThis.Select(s => s.CreatedAt)
                .Concat(grantsForThis.Select(g => g.CreatedAt))
                .ToList();
            var sharedAt = sharedAtDates.Count > 0 ? sharedAtDates.Max() : file.CreatedAt;

            DateTime? expiresAt = null;
            var hasIndefinite = sharesForThis.Any(s => !s.ExpiresAt.HasValue) || grantsForThis.Any(g => !g.ExpiresAt.HasValue);
            if (!hasIndefinite)
            {
                var expDates = sharesForThis.Where(s => s.ExpiresAt.HasValue).Select(s => s.ExpiresAt!.Value)
                    .Concat(grantsForThis.Where(g => g.ExpiresAt.HasValue).Select(g => g.ExpiresAt!.Value.UtcDateTime))
                    .ToList();
                if (expDates.Count > 0)
                {
                    expiresAt = expDates.Max();
                }
            }

            var ownerDisplayName = file.Owner != null && !string.IsNullOrWhiteSpace(file.Owner.FirstName)
                ? $"{file.Owner.FirstName} {file.Owner.LastName}".Trim()
                : (file.Owner != null ? file.Owner.Email : "Unknown");

            items.Add(new SharedFileItemDto(
                file.Id,
                file.TenantId,
                file.OwnerId,
                ownerDisplayName,
                file.Owner?.Email,
                file.FolderId,
                file.Name,
                file.ContentType,
                file.SizeBytes,
                file.ScanStatus ?? "Clean",
                file.StorageProviderId,
                file.StorageProvider?.Name,
                file.StorageProvider?.Type.ToString(),
                file.DepartmentId,
                file.Department?.Name,
                file.CreatedAt,
                sharedAt,
                expiresAt,
                permissionLevel,
                canRead,
                canWrite,
                canDelete, file.ArchiveKind, file.OriginalSizeBytes
            ));
        }

        return Result<SharedFileListDto>.Success(new SharedFileListDto(
            items,
            totalCount,
            request.PageNumber,
            request.PageSize,
            hasMore
        ));
    }
}
