using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Users.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Users.Queries.GetMyFiles;

public class GetMyFilesQueryHandler : IRequestHandler<GetMyFilesQuery, Result<MyFilesResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyFilesQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<MyFilesResultDto>> Handle(
        GetMyFilesQuery request,
        CancellationToken cancellationToken)
    {
        if (!_currentUserService.UserId.HasValue)
        {
            return Result<MyFilesResultDto>.Failure("Không tìm thấy thông tin xác thực của người dùng.");
        }

        var userId = _currentUserService.UserId.Value;

        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user == null)
        {
            return Result<MyFilesResultDto>.Failure("Người dùng không tồn tại hoặc đã bị khóa.");
        }

        var tenantId = user.TenantId;

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize is < 1 or > 200 ? 50 : request.PageSize;

        var baseQuery = _context.FileEntries
            .AsNoTracking()
            .Include(f => f.Owner)
            .Include(f => f.Department)
            .Include(f => f.StorageProvider)
            .Include(f => f.Shares)
            .Include(f => f.Metadata)
            .Where(f => f.TenantId == tenantId && !f.IsDeleted && f.Lifecycle == FileLifecycle.Active);

        // Lọc tệp của chính user tải lên hoặc tệp được chia sẻ tới user
        IQueryable<FileEntry> myFilesScope;
        var filter = request.Filter?.ToLowerInvariant();

        if (filter == "mine")
        {
            myFilesScope = baseQuery.Where(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == userId);
        }
        else if (filter == "shared")
        {
            myFilesScope = baseQuery.Where(f => f.OwnerId != userId &&
                f.Shares.Any(s => s.SharedWithUserId == userId && (s.ExpiresAt == null || s.ExpiresAt > DateTime.UtcNow)));
        }
        else
        {
            // "all" hoặc mặc định: tệp của tôi + tệp được chia sẻ
            myFilesScope = baseQuery.Where(f => f.OwnerId == userId ||
                f.Shares.Any(s => s.SharedWithUserId == userId && (s.ExpiresAt == null || s.ExpiresAt > DateTime.UtcNow)));
        }

        // Nếu có chỉ định FolderId cụ thể
        if (request.FolderId.HasValue)
        {
            myFilesScope = myFilesScope.Where(f => f.FolderId == request.FolderId.Value);
        }

        // Tìm kiếm theo từ khóa
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            myFilesScope = myFilesScope.Where(f => EF.Functions.Like(f.Name, pattern, "\\")
                || (f.Metadata != null && (
                    EF.Functions.Like(f.Metadata.Title, pattern, "\\")
                    || (f.Metadata.OtherTitle != null && EF.Functions.Like(f.Metadata.OtherTitle, pattern, "\\"))
                    || EF.Functions.Like(f.Metadata.Author, pattern, "\\")
                    || (f.Metadata.Keywords != null && EF.Functions.Like(f.Metadata.Keywords, pattern, "\\"))
                    || (f.Metadata.Abstract != null && EF.Functions.Like(f.Metadata.Abstract, pattern, "\\"))
                    || (f.Metadata.Description != null && EF.Functions.Like(f.Metadata.Description, pattern, "\\"))
                )));
        }

        var totalCount = await myFilesScope.CountAsync(cancellationToken);

        var rows = await myFilesScope
            .OrderByDescending(f => f.CreatedAt)
            .ThenBy(f => f.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(f =>
        {
            var isShared = f.OwnerId != userId;

            return new UserFileItemDto(
                Id: f.Id,
                TenantId: f.TenantId,
                OwnerId: f.OwnerId,
                OwnerName: f.Owner != null && !string.IsNullOrWhiteSpace(f.Owner.FirstName)
                    ? $"{f.Owner.FirstName} {f.Owner.LastName}".Trim()
                    : (f.Owner != null ? f.Owner.Email : "Tôi"),
                OwnerEmail: f.Owner?.Email ?? string.Empty,
                FolderId: f.FolderId,
                Name: f.Name,
                ContentType: f.ContentType,
                SizeBytes: f.SizeBytes,
                Hash: f.Hash,
                ScanStatus: f.ScanStatus,
                StorageProviderId: f.StorageProviderId,
                StorageProviderName: f.StorageProvider?.Name,
                StorageProviderType: f.StorageProvider?.Type.ToString(),
                CreatedAt: f.CreatedAt,
                UpdatedAt: f.UpdatedAt,
                DepartmentId: f.DepartmentId,
                DepartmentName: f.Department?.Name,
                IsShared: isShared,
                IsStarred: false, ArchiveKind: f.ArchiveKind, OriginalSizeBytes: f.OriginalSizeBytes,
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
                    f.Metadata.Description,
                    f.Metadata.CreatedAt,
                    f.Metadata.UpdatedAt) : null
            );
        }).ToList();

        var hasMore = (pageNumber * pageSize) < totalCount;

        return Result<MyFilesResultDto>.Success(new MyFilesResultDto(
            Items: items,
            TotalCount: totalCount,
            PageNumber: pageNumber,
            PageSize: pageSize,
            HasMore: hasMore
        ));
    }
}
