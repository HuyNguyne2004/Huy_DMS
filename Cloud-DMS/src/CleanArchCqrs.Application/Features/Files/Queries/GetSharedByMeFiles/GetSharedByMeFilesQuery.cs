using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetSharedByMeFiles;

public record GetSharedByMeFilesQuery : IRequest<Result<SharedByMeFileListDto>>, ISensitiveReadRequest
{
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? FileType { get; init; }
    public string? RecipientEmail { get; init; }
    public string? SortBy { get; init; } = "date";
    public string? SortDirection { get; init; } = "desc";
}

public class GetSharedByMeFilesQueryHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver)
    : IRequestHandler<GetSharedByMeFilesQuery, Result<SharedByMeFileListDto>>
{
    public async Task<Result<SharedByMeFileListDto>> Handle(GetSharedByMeFilesQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue
            || request.SearchTerm?.Length > 1000)
        {
            return Result<SharedByMeFileListDto>.Failure("INVALID_LIST_REQUEST");
        }

        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<SharedByMeFileListDto>.Failure(FileSharingPolicy.TenantAdminExcluded);

        var actorId = context.Actor.UserId;
        var tenantId = context.TenantId;
        var nowUtc = DateTime.UtcNow;

        // Active direct shares in tenant
        var activeSharesQuery = db.FileShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.CanRead && (!s.ExpiresAt.HasValue || s.ExpiresAt > nowUtc));

        // File IDs that have at least one active direct share
        var sharedFileIds = activeSharesQuery
            .Select(s => s.FileEntryId)
            .Distinct();

        var scope = db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Include(f => f.Metadata)
            .Include(f => f.Department)
            .Include(f => f.StorageProvider)
            .Where(f => f.TenantId == tenantId
                && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active
                && f.OwnerId == actorId
                && sharedFileIds.Contains(f.Id));

        // SearchTerm: by file name or metadata title
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            scope = scope.Where(f => EF.Functions.Like(f.Name, pattern, "\\")
                || (f.Metadata != null && EF.Functions.Like(f.Metadata.Title, pattern, "\\")));
        }

        // RecipientEmail filter: shared with a specific user email
        if (!string.IsNullOrWhiteSpace(request.RecipientEmail))
        {
            var emailPattern = "%" + request.RecipientEmail.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var matchingFileIds = from s in activeSharesQuery
                                  join u in db.Users.IgnoreQueryFilters().AsNoTracking() on s.SharedWithUserId equals u.Id
                                  where u.TenantId == tenantId && EF.Functions.Like(u.Email, emailPattern, "\\")
                                  select s.FileEntryId;
            scope = scope.Where(f => matchingFileIds.Contains(f.Id));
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
            else if (ft is not "all")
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
        var pageFileIds = finalFiles.Select(f => f.Id).ToList();

        // Load recipients for these files
        var activeShares = await (from s in activeSharesQuery
                                  join u in db.Users.IgnoreQueryFilters().AsNoTracking() on s.SharedWithUserId equals u.Id
                                  where pageFileIds.Contains(s.FileEntryId) && u.TenantId == tenantId
                                  orderby s.CreatedAt descending
                                  select new {
                                      s.FileEntryId,
                                      s.SharedWithUserId,
                                      Name = (u.FirstName + " " + u.LastName).Trim(),
                                      u.Email,
                                      Role = s.CanWrite ? "Editor" : "Viewer",
                                      s.ExpiresAt,
                                      SharedAt = s.CreatedAt
                                  }).ToListAsync(ct);

        var recipientsLookup = activeShares
            .GroupBy(s => s.FileEntryId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(s => new SharedByMeRecipientDto(
                    s.SharedWithUserId,
                    string.IsNullOrWhiteSpace(s.Name) ? s.Email : s.Name,
                    s.Email,
                    s.Role,
                    s.ExpiresAt,
                    s.SharedAt
                )).ToList()
            );

        var items = new List<SharedByMeFileItemDto>();
        foreach (var file in finalFiles)
        {
            var recipients = recipientsLookup.GetValueOrDefault(file.Id) ?? new List<SharedByMeRecipientDto>();
            var latestSharedAt = recipients.Count > 0 ? recipients.Max(r => r.SharedAt) : file.CreatedAt;

            items.Add(new SharedByMeFileItemDto(
                file.Id,
                file.TenantId,
                file.Name,
                file.ContentType,
                file.SizeBytes,
                file.ScanStatus ?? "Clean",
                file.StorageProviderId,
                file.StorageProvider?.Name,
                file.DepartmentId,
                file.Department?.Name,
                file.CreatedAt,
                file.UpdatedAt,
                file.ArchiveKind,
                file.OriginalSizeBytes,
                file.Metadata?.Title,
                file.Metadata?.Author,
                recipients.Count,
                latestSharedAt,
                recipients
            ));
        }

        return Result<SharedByMeFileListDto>.Success(new SharedByMeFileListDto(
            items,
            totalCount,
            request.PageNumber,
            request.PageSize,
            hasMore
        ));
    }
}
