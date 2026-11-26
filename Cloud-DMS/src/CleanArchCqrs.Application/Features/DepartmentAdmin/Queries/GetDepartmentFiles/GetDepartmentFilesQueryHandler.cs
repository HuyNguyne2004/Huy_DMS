using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;

public class GetDepartmentFilesQueryHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    ICurrentUserService? currentUserService = null,
    ILogger<GetDepartmentFilesQueryHandler>? logger = null) : IRequestHandler<GetDepartmentFilesQuery, Result<DepartmentStorageSummaryDto>>
{
    public async Task<Result<DepartmentStorageSummaryDto>> Handle(GetDepartmentFilesQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = deadline.Token;

        if (request.DepartmentId == Guid.Empty)
            return Result<DepartmentStorageSummaryDto>.Failure("Vui lòng chỉ định DepartmentId hợp lệ.");

        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue || request.SearchTerm?.Length > 1000)
            return Result<DepartmentStorageSummaryDto>.Failure("INVALID_LIST_REQUEST");

        // 1. Kiểm tra phòng ban tồn tại và còn hoạt động (kèm theo Tenant để tính tên folder Cloud thật)
        var department = await db.Departments.AsNoTracking()
            .Include(d => d.Tenant)
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId && d.IsActive, ct);

        if (department == null)
        {
            return Result<DepartmentStorageSummaryDto>.Failure("Phòng ban không tồn tại hoặc không hoạt động.");
        }

        Guid? currentUserId = (currentUserService != null && currentUserService.IsAuthenticated)
            ? currentUserService.UserId
            : null;

        // 2. Xác thực quyền xem tài liệu của phòng ban.
        // Listing này chứa Kho chung của phòng, nên chỉ Trưởng phòng của chính phòng đó
        // được đọc. Nhân viên đọc Kho chung qua GET api/drive/children?drive=shared, là
        // đường đã scoped theo DriveKind + DriveOwnerId. Tenant Admin chỉ được đọc khi
        // đang tạm quản lý phòng khuyết — việc đó do DriveAccessService phán quyết.
        if (currentUserId.HasValue)
        {
            var userId = currentUserId.Value;
            var currentUser = await db.Users
                .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userId, ct);

            // Fail closed: IsAuthenticated do snapshot Redis cua Auth service quyet dinh,
            // khong phai bang Users cua DMS. Mot principal co token hop le nhung thieu
            // hang Users khong duoc di qua tang kiem quyen.
            if (currentUser == null)
            {
                logger?.LogWarning(
                    "User {UserId} khong co ho so trong DMS, tu choi truy cap tai lieu phong ban {TargetDeptId}",
                    userId, department.Id);
                return Result<DepartmentStorageSummaryDto>.Failure($"Bạn không có quyền truy cập tài liệu phòng ban '{department.Name}'.");
            }

            {
                var role = QuotaAccountRoles.Resolve(currentUser);
                var isLeadOfThisDepartment = role == QuotaAccountRoles.DepartmentAdmin
                    && currentUser.DepartmentId == department.Id;

                if (!isLeadOfThisDepartment)
                {
                    if (role == QuotaAccountRoles.TenantAdmin)
                    {
                        try
                        {
                            await driveAccessService.EnsureCanManageAsync(
                                DriveKind.DepartmentShared, request.DepartmentId, ct);
                        }
                        catch (DriveAccessDeniedException ex)
                        {
                            logger?.LogWarning(
                                "Tenant Admin {UserId} không tạm quản lý phòng ban {TargetDeptId}: {Reason}",
                                userId, department.Id, ex.Message);
                            return Result<DepartmentStorageSummaryDto>.Failure(ex.Message);
                        }
                    }
                    else
                    {
                        logger?.LogWarning(
                            "User {UserId} thuộc phòng {UserDeptId} không có quyền xem tài liệu của phòng ban {TargetDeptId}",
                            userId, currentUser.DepartmentId, department.Id);
                        return Result<DepartmentStorageSummaryDto>.Failure($"Bạn không có quyền truy cập tài liệu phòng ban '{department.Name}'.");
                    }
                }
            }
        }
        else
        {
            // Fallback cho trường hợp unit tests không mock currentUserService
            try
            {
                await driveAccessService.EnsureCanManageAsync(DriveKind.DepartmentShared, request.DepartmentId, ct);
            }
            catch (DriveAccessDeniedException ex)
            {
                logger?.LogWarning("Truy cập kho tài liệu phòng ban {DepartmentId} bị từ chối: {Reason}", request.DepartmentId, ex.Message);
                return Result<DepartmentStorageSummaryDto>.Failure(ex.Message);
            }
        }

        // 3. Scope: Kho chung của phòng ban, cộng kho riêng của chính người đang đăng nhập
        var scope = db.FileEntries.AsNoTracking()
            .Include(f => f.Owner)
            .Include(f => f.Department)
            .Include(f => f.Metadata)
            .Where(f => f.TenantId == department.TenantId
                && f.Lifecycle == FileLifecycle.Active
                && !f.IsDeleted
                && (
                    // 1. Kho chung của phòng ban
                    (f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == department.Id)
                    // 2. Tài liệu cá nhân của chính người dùng đang đăng nhập.
                    //    Kho riêng của các thành viên khác KHÔNG thuộc phạm vi này: file cá nhân
                    //    của nhân viên vẫn mang DepartmentId của phòng, nên lọc theo DepartmentId
                    //    sẽ kéo cả kho riêng của mọi người vào. File được chia sẻ vào Kho chung
                    //    đi qua khối linkedQuery bên dưới, không qua đây.
                    || (currentUserId.HasValue && (f.DriveKind == DriveKind.Personal && f.DriveOwnerId == currentUserId.Value))
                ));

        if (request.FolderId.HasValue)
        {
            scope = scope.Where(f => f.FolderId == request.FolderId.Value);
        }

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
                    || (f.Metadata.Description != null && EF.Functions.Like(f.Metadata.Description, pattern, "\\"))
                )));
        }

        var totalCount = await scope.CountAsync(ct);

        var pageRows = await scope.OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize + 1)
            .ToListAsync(ct);

        var hasMore = pageRows.Count > request.PageSize;
        var finalRows = pageRows.Take(request.PageSize).ToList();

        var files = finalRows.Select(f => new FileEntryDto(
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
            null,
            null,
            f.CreatedAt,
            f.DepartmentId,
            f.Department?.Name,
            f.DriveKind.ToString(),
            ExpiresAt: f.ExpiresAt,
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
                f.Metadata.Description,
                f.Metadata.CreatedAt,
                f.Metadata.UpdatedAt
            ) : null
        )).ToList();

        // Mix in linked personal files from DepartmentSharedLinks
        var existingFileIds = files.Select(f => f.Id).ToHashSet();
        var linkedQuery = db.DepartmentSharedLinks
            .AsNoTracking()
            .Where(l => l.DepartmentId == department.Id
                && !l.FileEntry.IsDeleted
                && (l.TargetFolderId == null ||
                    db.Folders.Any(folder => folder.Id == l.TargetFolderId && !folder.IsDeleted)));

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            linkedQuery = linkedQuery.Where(l => EF.Functions.Like(l.FileEntry.Name, pattern, "\\")
                || (l.FileEntry.Metadata != null && (
                    EF.Functions.Like(l.FileEntry.Metadata.Title, pattern, "\\")
                    || (l.FileEntry.Metadata.OtherTitle != null && EF.Functions.Like(l.FileEntry.Metadata.OtherTitle, pattern, "\\"))
                    || EF.Functions.Like(l.FileEntry.Metadata.Author, pattern, "\\")
                    || (l.FileEntry.Metadata.Keywords != null && EF.Functions.Like(l.FileEntry.Metadata.Keywords, pattern, "\\"))
                    || (l.FileEntry.Metadata.Abstract != null && EF.Functions.Like(l.FileEntry.Metadata.Abstract, pattern, "\\"))
                    || (l.FileEntry.Metadata.Description != null && EF.Functions.Like(l.FileEntry.Metadata.Description, pattern, "\\"))
                )));
        }

        var linkedRows = await linkedQuery
            .Select(l => new
            {
                l.FileEntry.Id,
                l.FileEntry.TenantId,
                l.FileEntry.OwnerId,
                OwnerFirstName = l.FileEntry.Owner != null ? l.FileEntry.Owner.FirstName : "",
                OwnerLastName = l.FileEntry.Owner != null ? l.FileEntry.Owner.LastName : "",
                OwnerEmail = l.FileEntry.Owner != null ? l.FileEntry.Owner.Email : "Unknown",
                l.FileEntry.FolderId,
                l.FileEntry.Name,
                StorageKey = l.FileEntry.StorageKey ?? "",
                l.FileEntry.ContentType,
                l.FileEntry.SizeBytes,
                l.FileEntry.Hash,
                ScanStatus = l.FileEntry.ScanStatus ?? "Clean",
                l.FileEntry.StorageProviderId,
                l.FileEntry.CreatedAt,
                l.FileEntry.DepartmentId,
                l.FileEntry.ArchiveKind,
                l.FileEntry.OriginalSizeBytes,
                DriveKindStr = l.FileEntry.DriveKind.ToString(),
                Metadata = l.FileEntry.Metadata != null ? new FileMetadataDto(
                    l.FileEntry.Metadata.Id,
                    l.FileEntry.Metadata.FileEntryId,
                    l.FileEntry.Metadata.Author,
                    l.FileEntry.Metadata.Title,
                    l.FileEntry.Metadata.OtherTitle,
                    l.FileEntry.Metadata.IssueYear,
                    l.FileEntry.Metadata.IssueMonth,
                    l.FileEntry.Metadata.IssueDay,
                    l.FileEntry.Metadata.Keywords,
                    l.FileEntry.Metadata.Abstract,
                    l.FileEntry.Metadata.Description,
                    l.FileEntry.Metadata.CreatedAt,
                    l.FileEntry.Metadata.UpdatedAt
                ) : null
            })
            .ToListAsync(ct);

        foreach (var lr in linkedRows)
        {
            if (existingFileIds.Contains(lr.Id)) continue;
            var authorName = !string.IsNullOrWhiteSpace(lr.OwnerFirstName)
                ? $"{lr.OwnerFirstName} {lr.OwnerLastName}".Trim()
                : lr.OwnerEmail;
            files.Add(new FileEntryDto(
                lr.Id, lr.TenantId, lr.OwnerId, authorName,
                lr.FolderId, lr.Name, lr.StorageKey, lr.ContentType,
                lr.SizeBytes, lr.Hash, lr.ScanStatus, lr.StorageProviderId,
                null, null, lr.CreatedAt, lr.DepartmentId, null,
                lr.DriveKindStr, ArchiveKind: lr.ArchiveKind, OriginalSizeBytes: lr.OriginalSizeBytes,
                IsSharedLink: true,
                Metadata: lr.Metadata));
            existingFileIds.Add(lr.Id);
        }

        // 4. Lấy danh sách các thư mục: CẢ KHO CHUNG phòng ban VÀ THƯ MỤC RIÊNG của người dùng đang đăng nhập
        var folderQuery = db.Folders.AsNoTracking()
            .Include(f => f.Owner)
            .Where(f => f.TenantId == department.TenantId
                && !f.IsDeleted
                && (
                    // 1. Kho chung của phòng ban
                    (f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == department.Id)
                    // 2. Thư mục cá nhân của chính người dùng đang đăng nhập.
                    //    Thư mục cá nhân của thành viên khác không thuộc phạm vi này.
                    || (currentUserId.HasValue && (f.DriveKind == DriveKind.Personal && f.DriveOwnerId == currentUserId.Value))
                ));

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            folderQuery = folderQuery.Where(f => EF.Functions.Like(f.Name, pattern, "\\"));
        }

        var departmentFolders = await folderQuery
            .OrderBy(f => f.Name)
            .Select(f => new DepartmentFolderDto(
                f.Id,
                f.Name,
                f.ParentFolderId,
                f.DepartmentId,
                f.OwnerId,
                f.CreatedAt,
                f.Owner != null && !string.IsNullOrWhiteSpace(f.Owner.FirstName)
                    ? $"{f.Owner.FirstName} {f.Owner.LastName}".Trim()
                    : (f.Owner != null ? f.Owner.Email : null),
                f.DriveKind == DriveKind.Personal || (currentUserId.HasValue && f.OwnerId == currentUserId.Value && f.DriveKind != DriveKind.DepartmentShared),
                f.DriveKind.ToString()
            ))
            .ToListAsync(ct);

        return Result<DepartmentStorageSummaryDto>.Success(new DepartmentStorageSummaryDto(
            department.Id,
            department.Name,
            files,
            departmentFolders,
            totalCount,
            request.PageNumber,
            request.PageSize,
            hasMore,
            currentUserId
        ));
    }
}
