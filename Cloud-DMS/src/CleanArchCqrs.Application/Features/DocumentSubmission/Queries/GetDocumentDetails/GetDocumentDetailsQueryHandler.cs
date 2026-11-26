using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Queries.GetDocumentDetails;

public class GetDocumentDetailsQueryHandler : IRequestHandler<GetDocumentDetailsQuery, Result<DocumentDetailsDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetDocumentDetailsQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<DocumentDetailsDto>> Handle(GetDocumentDetailsQuery request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<DocumentDetailsDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        // Truy vấn 1 câu SQL duy nhất kết hợp AsNoTracking chống N+1 query
        var file = await _context.FileEntries
            .AsNoTracking()
            .Include(f => f.Metadata)
            .Include(f => f.Owner)
            .Include(f => f.Folder)
            .Include(f => f.StorageProvider)
            .FirstOrDefaultAsync(f => f.Id == request.FileId && !f.IsDeleted, cancellationToken);

        if (file == null)
        {
            return Result<DocumentDetailsDto>.Failure("Tài liệu không tồn tại hoặc đã bị xóa.");
        }

        // Kiểm tra quyền truy cập: Chủ sở hữu, Admin, hoặc người được chia sẻ
        var isOwner = file.OwnerId == currentUserId.Value;
        var isAdmin = _currentUserService.Role == "TenantAdmin";

        if (!isOwner && !isAdmin)
        {
            var hasShareAccess = await _context.FileShares
                .AsNoTracking()
                .AnyAsync(s => s.FileEntryId == file.Id
                            && s.SharedWithUserId == currentUserId.Value
                            && s.CanRead
                            && (!s.ExpiresAt.HasValue || s.ExpiresAt > DateTime.UtcNow), cancellationToken);

            if (!hasShareAccess)
            {
                return Result<DocumentDetailsDto>.Failure("Bạn không có quyền truy cập xem tài liệu này.");
            }
        }

        var ownerDisplayName = file.Owner != null
            ? (file.Owner.FirstName + " " + file.Owner.LastName).Trim()
            : file.OwnerId.ToString();

        if (string.IsNullOrWhiteSpace(ownerDisplayName) && file.Owner != null)
        {
            ownerDisplayName = file.Owner.Email;
        }

        int? daysRemaining = null;
        if (file.ExpiresAt.HasValue)
        {
            var diff = file.ExpiresAt.Value - DateTimeOffset.UtcNow;
            daysRemaining = Math.Max(0, (int)Math.Ceiling(diff.TotalDays));
        }

        var metadataDto = file.Metadata != null ? new FileMetadataDto(
            file.Metadata.Id,
            file.Metadata.FileEntryId,
            file.Metadata.Author,
            file.Metadata.Title,
            file.Metadata.OtherTitle,
            file.Metadata.IssueYear,
            file.Metadata.IssueMonth,
            file.Metadata.IssueDay,
            file.Metadata.Keywords,
            file.Metadata.Abstract,
            file.Metadata.Description,
            file.Metadata.CreatedAt,
            file.Metadata.UpdatedAt
        ) : null;

        var folderName = file.Folder?.Name;
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = file.DriveKind == CleanArchCqrs.Domain.Enums.DriveKind.DepartmentShared
                ? "Kho lưu trữ phòng ban"
                : "My Drive";
        }

        var dto = new DocumentDetailsDto(
            file.Id,
            file.Name,
            file.SizeBytes,
            file.ContentType,
            file.Hash,
            file.CreatedAt,
            file.ExpiresAt,
            file.OwnerId,
            ownerDisplayName,
            file.Metadata?.Id,
            file.Metadata?.Author,
            file.Metadata?.Title ?? file.Name,
            file.Metadata?.OtherTitle,
            file.Metadata?.IssueYear,
            file.Metadata?.IssueMonth,
            file.Metadata?.IssueDay,
            file.Metadata?.Keywords,
            file.Metadata?.Abstract,
            file.Metadata?.Description,
            Metadata: metadataDto,
            DaysRemaining: daysRemaining,
            UpdatedAt: file.UpdatedAt ?? file.Metadata?.UpdatedAt,
            FolderName: folderName,
            StorageProviderName: file.StorageProvider?.Name ?? "Hệ thống lưu trữ cục bộ",
            OwnerEmail: file.Owner?.Email,
            DriveKind: file.DriveKind.ToString(),
            OriginalSizeBytes: file.OriginalSizeBytes,
            ArchiveKind: file.ArchiveKind
        );

        return Result<DocumentDetailsDto>.Success(dto);
    }
}
