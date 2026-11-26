using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetTenantFiles;

public class GetTenantFilesQueryHandler(
    IApplicationDbContext db, 
    IFileAccessContextResolver resolver,
    IFileAclQuery acl, 
    IFileAccessService access,
    ICurrentUserService currentUserService) : IRequestHandler<GetTenantFilesQuery, Result<TenantStorageSummaryDto>>
{
    public async Task<Result<TenantStorageSummaryDto>> Handle(GetTenantFilesQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue || request.SearchTerm?.Length > 1000)
            return Result<TenantStorageSummaryDto>.Failure("INVALID_LIST_REQUEST");

        var isSystemAdmin = currentUserService.IsAuthenticated && 
            (string.Equals(currentUserService.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(currentUserService.Role, "Admin", StringComparison.OrdinalIgnoreCase));

        Guid effectiveTenantId;
        FileAccessContext? context = null;

        if (isSystemAdmin)
        {
            if (!request.TenantId.HasValue || request.TenantId.Value == Guid.Empty)
            {
                return Result<TenantStorageSummaryDto>.Failure("Vui lòng chỉ định TenantId.");
            }
            effectiveTenantId = request.TenantId.Value;
        }
        else
        {
            context = await resolver.ResolveContextAsync(ct);
            effectiveTenantId = context.TenantId;
            if (request.TenantId.HasValue && request.TenantId != effectiveTenantId)
            {
                throw new UnauthorizedAccessException();
            }
        }

        var tenant = await db.Tenants.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == effectiveTenantId, ct);

        if (tenant == null)
        {
            return Result<TenantStorageSummaryDto>.Failure("Tổ chức không tồn tại.");
        }

        var callerUserId = currentUserService.UserId ?? context?.Actor.UserId;
        var callerRoles = new List<string>();
        if (callerUserId.HasValue)
        {
            callerRoles = await db.UserRoles.AsNoTracking()
                .Where(ur => ur.UserId == callerUserId.Value)
                .Select(ur => ur.Role.Name)
                .ToListAsync(ct);
        }

        var isTenantAdmin = isSystemAdmin || callerRoles.Contains("TenantAdmin") || callerRoles.Contains("SystemAdmin");

        var currentUser = callerUserId.HasValue
            ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == callerUserId.Value, ct)
            : null;

        Guid? targetDepartmentId = request.DepartmentId;

        IQueryable<FileEntry> scope;
        if (isTenantAdmin)
        {
            // TenantAdmin / SysAdmin không được liệt kê file; chỉ xem số liệu tổng hợp dung lượng.
            scope = db.FileEntries.AsNoTracking()
                .Where(f => f.TenantId == Guid.Empty); // empty scope — no file items
        }
        else
        {
            // Nhân viên thông thường chỉ xem tệp của mình hoặc tệp được chia sẻ qua ACL
            if (context == null) throw new UnauthorizedAccessException();
            scope = await acl.ReadScopeAsync(context, DateTimeOffset.UtcNow, ct);
            if (targetDepartmentId.HasValue)
            {
                scope = scope.Where(f => f.DepartmentId == targetDepartmentId.Value || f.OwningDepartmentId == targetDepartmentId.Value);
            }
        }

        if (request.FolderId.HasValue) 
            scope = scope.Where(f => f.FolderId == request.FolderId);

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            scope = scope.Where(f => EF.Functions.Like(f.Name, pattern, "\\")
                || (f.Metadata != null && (
                    EF.Functions.Like(f.Metadata.Title, pattern, "\\")
                    || (f.Metadata.OtherTitle != null && EF.Functions.Like(f.Metadata.OtherTitle, pattern, "\\"))
                    || EF.Functions.Like(f.Metadata.Author, pattern, "\\")
                    || (f.Metadata.Keywords != null && EF.Functions.Like(f.Metadata.Keywords, pattern, "\\"))
                    || (f.Metadata.Abstract != null && EF.Functions.Like(f.Metadata.Abstract, pattern, "\\"))
                )));
        }

        var totalCount = await scope.CountAsync(ct);

        List<FileEntryDto> files;
        bool hasMore;

        string? providerName = null;
        string? providerType = null;

        if (isTenantAdmin)
        {
            // TenantAdmin/SystemAdmin receive an empty file list — storage totals are still returned.
            hasMore = false;
            files = new List<FileEntryDto>();
        }
        else
        {
            if (context == null) throw new UnauthorizedAccessException();
            var rows = await scope.OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
                .Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize + 1)
                .Select(f => new { f.Id, f.DocumentVersion }).ToArrayAsync(ct);
            var grants = await access.CheckManyAsync(context, rows.Select(f => f.Id).ToArray(), ct);
            var ids = rows.Where(f => grants.TryGetValue(f.Id, out var grant) && grant.DocumentVersion == f.DocumentVersion)
                .Select(f => f.Id).ToArray();
            var pageRows = await scope.Include(f => f.Owner).Include(f => f.Department).Include(f => f.Metadata)
                .Where(f => ids.Contains(f.Id))
                .OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
                .ToListAsync(ct);
            await access.AssertStillValidAsync(context, pageRows.Select(f => grants[f.Id]).ToArray(), ct);
            if (await resolver.ResolveContextAsync(ct) != context) throw new AuthorizationChangedException();
            hasMore = pageRows.Count > request.PageSize;
            var finalRows = pageRows.Take(request.PageSize).ToList();

            files = finalRows.Select(f => new FileEntryDto(
                f.Id, 
                f.TenantId, 
                f.OwnerId, 
                f.Owner != null && !string.IsNullOrWhiteSpace(f.Owner.FirstName) 
                    ? $"{f.Owner.FirstName} {f.Owner.LastName}".Trim() 
                    : (f.Owner != null ? f.Owner.Email : "Unknown"),
                f.FolderId, 
                f.Name, 
                f.StorageKey ?? "", 
                f.ContentType, 
                f.SizeBytes, 
                f.Hash, 
                f.ScanStatus ?? "Clean",
                f.StorageProviderId, 
                providerName, 
                providerType, 
                f.CreatedAt, 
                f.DepartmentId, 
                f.Department?.Name, 
                ArchiveKind: f.ArchiveKind, 
                OriginalSizeBytes: f.OriginalSizeBytes,
                Metadata: f.Metadata != null ? new FileMetadataDto(
                    f.Metadata.Id,
                    f.Metadata.FileEntryId,
                    f.Metadata.Author,
                    f.Metadata.Title,
                    f.Metadata.OtherTitle,
                    f.Metadata.IssueYear,
                    f.Metadata.IssueMonth,
                    f.Metadata.IssueDay,
                    f.Metadata.Keywords,
                    f.Metadata.Abstract,
                    f.Metadata.Description
                ) : null)).ToList();
        }

        var quota = tenant.StorageQuotaBytes;
        var used = tenant.StorageUsedBytes;
        var summaryName = tenant.Name;

        return Result<TenantStorageSummaryDto>.Success(new(
            tenant.Id,
            summaryName,
            quota,
            used,
            Math.Max(0, quota - used),
            quota > 0 ? Math.Round((double)used / quota * 100, 2) : 0,
            null,
            null,
            null,
            files,
            totalCount,
            request.PageNumber,
            request.PageSize,
            hasMore));
    }
}
