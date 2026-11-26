using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services;

/// <summary>
/// Cỗ máy Bàn giao Cốt lõi (Core Data Handover Engine) thực thi các tác vụ kỹ thuật tập trung:
/// - Thu hồi quyền truy cập tức thì (Zero-Day Access Revocation)
/// - Dọn dẹp phiên tải và hạn mức giữ chỗ
/// - Thu hồi Quota cá nhân
/// - Bàn giao tài sản số (Files & Folders) sang người nhận hoặc Kho chung phòng ban
/// </summary>
public class DataHandoverEngine : IDataHandoverEngine
{
    private readonly IApplicationDbContext _context;
    private readonly ILogger<DataHandoverEngine> _logger;

    public DataHandoverEngine(
        IApplicationDbContext context,
        ILogger<DataHandoverEngine> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RevokeAccessResult> RevokeUserAccessAsync(
        Guid userId, 
        CancellationToken ct = default, 
        bool autoSaveChanges = false)
    {
        // 1. Kiểm tra sự tồn tại của người dùng
        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            _logger.LogWarning("Không thể thu hồi quyền: Người dùng với Id '{UserId}' không tồn tại.", userId);
            throw new ArgumentException($"Người dùng với Id '{userId}' không tồn tại trong hệ thống.", nameof(userId));
        }

        // 2. Khóa tài khoản và tăng AuthorizationVersion (Zero-Day Token Revocation)
        user.Inactive();
        user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);

        // 3. Session revocation is handled by the Auth service (SSO port).
        int revokedRefreshTokensCount = 0;
        int revokedEmailTokensCount = 0;

        // 4. Hủy các upload sessions dở dang
        var pendingSessions = await _context.FileUploadSessions
            .Where(s => s.UserId == userId && (s.Status == FileUploadStatus.Pending || s.Status == FileUploadStatus.Completing))
            .ToListAsync(ct);

        int abortedUploadSessionsCount = pendingSessions.Count;
        foreach (var session in pendingSessions)
        {
            session.Status = FileUploadStatus.Failed;
            session.ReservedBytes = 0;
            session.QuotaReservedBytes = 0;
        }

        // 6. Giải phóng các Quota Reservations đang pending
        var pendingReservations = await _context.QuotaReservations
            .Where(qr => qr.UserId == userId && qr.State == QuotaReservationState.Pending)
            .ToListAsync(ct);

        int releasedQuotaReservationsCount = pendingReservations.Count;
        foreach (var qr in pendingReservations)
        {
            qr.State = QuotaReservationState.Released;
            qr.SizeBytes = 0;
        }

        // 7. Thu hồi hạn mức Quota cá nhân về 0 và trích xuất dung lượng ban đầu
        long reclaimedQuotaBytes = 0;
        var userQuota = await _context.UserStorageQuotas
            .FirstOrDefaultAsync(q => q.UserId == userId, ct);

        if (userQuota != null)
        {
            reclaimedQuotaBytes = userQuota.QuotaBytes;
            userQuota.QuotaBytes = 0;
            userQuota.UsedBytes = 0;
            userQuota.UpdatedAt = DateTime.UtcNow;
        }

        // 8. Tự động lưu nếu Caller yêu cầu
        if (autoSaveChanges)
        {
            await _context.SaveChangesAsync(ct);
        }

        _logger.LogInformation(
            "Đã thu hồi quyền thành công cho User '{UserId}'. Tokens xóa: {RefreshTokens}, EmailTokens hủy: {EmailTokens}, Sessions hủy: {Sessions}, Quota thu hồi: {Quota} bytes.",
            userId, revokedRefreshTokensCount, revokedEmailTokensCount, abortedUploadSessionsCount, reclaimedQuotaBytes);

        return new RevokeAccessResult(
            UserId: userId,
            RevokedRefreshTokensCount: revokedRefreshTokensCount,
            RevokedEmailTokensCount: revokedEmailTokensCount,
            AbortedUploadSessionsCount: abortedUploadSessionsCount,
            ReleasedQuotaReservationsCount: releasedQuotaReservationsCount,
            ReclaimedQuotaBytes: reclaimedQuotaBytes,
            RevokedAt: DateTime.UtcNow
        );
    }

    /// <inheritdoc />
    public async Task<TransferAssetsResult> TransferUserAssetsAsync(
        TransferAssetsRequest request,
        CancellationToken ct = default,
        bool autoSaveChanges = false)
    {
        // =========================================================================
        // BƯỚC 1: PREFLIGHT & VALIDATION (Defense-in-Depth Multi-Tenant Check)
        // =========================================================================
        var sourceUserExists = await _context.Users
            .AnyAsync(u => u.Id == request.SourceUserId && u.TenantId == request.TenantId, ct);

        if (!sourceUserExists)
        {
            _logger.LogWarning("Không thể chuyển giao tài sản: Người dùng '{UserId}' không tồn tại hoặc không thuộc Tenant '{TenantId}'.",
                request.SourceUserId, request.TenantId);
            throw new ArgumentException($"Người dùng cần chuyển giao tài sản số '{request.SourceUserId}' không tồn tại trong tổ chức.", nameof(request.SourceUserId));
        }

        if (request.DestinationDriveKind == DriveKind.Personal && request.SourceUserId == request.DestinationDriveOwnerId)
        {
            _logger.LogWarning("Từ chối tự bàn giao cho chính mình trong chế độ Personal: '{UserId}'.", request.SourceUserId);
            throw new ArgumentException("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.", nameof(request.DestinationDriveOwnerId));
        }

        // =========================================================================
        // BƯỚC 2: TẠO THƯ MỤC BÀN GIAO CONTAINER TẠI KHÔNG GIAN ĐÍCH
        // =========================================================================
        // Tính tên chống trùng cho thư mục bàn giao
        var existingRootNames = await _context.Folders
            .Where(f => f.TenantId == request.TenantId
                     && f.DriveKind == request.DestinationDriveKind
                     && f.DriveOwnerId == request.DestinationDriveOwnerId
                     && f.ParentFolderId == null
                     && !f.IsDeleted)
            .Select(f => f.Name)
            .ToListAsync(ct);

        var baseName = $"[Bàn giao] {request.SourceUserFullName} - {DateTime.UtcNow:yyyy-MM-dd}";
        var handoverName = FolderNameRules.NextFreeName(baseName, existingRootNames);

        var handoverFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            DepartmentId = request.OwningDepartmentId,
            OwnerId = request.SourceUserId, // Bảo tồn OwnerId gốc cho Audit Trail
            ParentFolderId = null,
            DriveKind = request.DestinationDriveKind,
            DriveOwnerId = request.DestinationDriveOwnerId,
            Name = handoverName,
            IsPendingHandover = request.MarkPendingHandover,
            CreatedAt = DateTime.UtcNow
        };
        _context.Folders.Add(handoverFolder);

        // =========================================================================
        // BƯỚC 3: QUÉT & DI CHUYỂN CÂY THƯ MỤC THEO LÔ (LEVEL-BY-LEVEL BFS)
        // Lưu ý: Bắt buộc kẹp TenantId khi dùng IgnoreQueryFilters để chống Cross-Tenant Leak
        // =========================================================================
        var personalFolders = await _context.Folders.IgnoreQueryFilters()
            .Where(f => f.TenantId == request.TenantId
                     && f.DriveKind == DriveKind.Personal
                     && f.DriveOwnerId == request.SourceUserId
                     && f.Id != handoverFolder.Id)
            .ToListAsync(ct);

        int transferredFoldersCount = personalFolders.Count;
        var personalFolderIds = personalFolders.Select(f => f.Id).ToHashSet();

        // Chỉ các thư mục không bị xóa mềm và không có cha trong tập mới cần re-parent vào container
        var rootPersonalFolders = personalFolders
            .Where(f => !f.IsDeleted && (!f.ParentFolderId.HasValue || !personalFolderIds.Contains(f.ParentFolderId.Value)))
            .ToList();

        foreach (var folder in personalFolders)
        {
            folder.DriveKind = request.DestinationDriveKind;
            folder.DriveOwnerId = request.DestinationDriveOwnerId;
            folder.DepartmentId = request.OwningDepartmentId;

            // Re-parent các Root Folders không bị xóa mềm vào Thư mục Bàn giao Container
            if (!folder.IsDeleted && (!folder.ParentFolderId.HasValue || !personalFolderIds.Contains(folder.ParentFolderId.Value)))
            {
                folder.ParentFolderId = handoverFolder.Id;
            }
            folder.UpdatedAt = DateTime.UtcNow;
        }

        // =========================================================================
        // BƯỚC 4: QUÉT & DI CHUYỂN CÁC TỆP TIN CÁ NHÂN
        // =========================================================================
        var personalFiles = (await _context.FileEntries.IgnoreQueryFilters()
            .Where(f => f.TenantId == request.TenantId
                     && f.DriveKind == DriveKind.Personal
                     && f.DriveOwnerId == request.SourceUserId)
            .ToListAsync(ct))
            // Re-filter in-memory: exclude any file already moved to DepartmentShared by a pre-step
            // (e.g. IDepartmentSharedLinkMaterializer). EF returns the tracked instance which may have
            // been modified before SaveChanges, so the DB query can still return stale rows.
            .Where(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == request.SourceUserId)
            .ToList();

        // Tính toán in-memory triệt tiêu Roundtrip COUNT và SUM
        int transferredFilesCount = personalFiles.Count(f => !f.IsDeleted);
        long transferredBytes = personalFiles.Where(f => !f.IsDeleted).Sum(f => f.SizeBytes);

        // Xác định Loose Root Files (file lẻ chưa nằm trong folder cá nhân nào)
        var looseRootFiles = personalFiles
            .Where(f => !f.IsDeleted && (!f.FolderId.HasValue || !personalFolderIds.Contains(f.FolderId.Value)))
            .ToList();

        foreach (var file in personalFiles)
        {
            file.DriveKind = request.DestinationDriveKind;
            file.DriveOwnerId = request.DestinationDriveOwnerId;
            file.OwningDepartmentId = request.OwningDepartmentId;

            // Chỉ re-parent các loose root files không bị xóa mềm
            if (!file.IsDeleted && (!file.FolderId.HasValue || !personalFolderIds.Contains(file.FolderId.Value)))
            {
                file.FolderId = handoverFolder.Id;
            }
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            file.UpdatedAt = DateTime.UtcNow;
        }

        // =========================================================================
        // BƯỚC 5: BẢO LƯU CHIA SẺ NỘI BỘ & THU HỒI CHIA SẺ TỚI NGƯỜI CŨ
        // =========================================================================
        var incomingShares = await _context.FileShares
            .Where(fs => fs.SharedWithUserId == request.SourceUserId)
            .ToListAsync(ct);

        if (incomingShares.Count > 0)
        {
            _context.FileShares.RemoveRange(incomingShares);
        }

        // =========================================================================
        // BƯỚC 6: PHÁT SINH SỰ KIỆN OUTBOX (CHUNK 200 ITEMS)
        // =========================================================================
        var outboxMessages = personalFiles.Select(file => new DocumentOutboxMessage
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            FileId = file.Id,
            DocumentVersion = file.DocumentVersion,
            EventType = "DocumentPermissionsChanged",
            IdempotencyKey = $"handover-{request.SourceUserId}-{file.Id}",
            Payload = "{}",
            Status = DocumentOutboxStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTime.UtcNow
        }).ToList();

        foreach (var chunk in outboxMessages.Chunk(200))
        {
            _context.DocumentOutboxMessages.AddRange(chunk);
        }

        // =========================================================================
        // BƯỚC 7: TỰ ĐỘNG LƯU NẾU ĐƯỢC YÊU CẦU
        // =========================================================================
        if (autoSaveChanges)
        {
            await _context.SaveChangesAsync(ct);
        }

        _logger.LogInformation(
            "Chuyển giao tài sản số thành công cho User '{UserId}' sang Drive '{DriveKind}' ({OwnerId}). Files: {FilesCount} ({Bytes} bytes), Folders: {FoldersCount}, Loose Files: {LooseCount}, Root Folders: {RootsCount}.",
            request.SourceUserId, request.DestinationDriveKind, request.DestinationDriveOwnerId,
            transferredFilesCount, transferredBytes, transferredFoldersCount, looseRootFiles.Count, rootPersonalFolders.Count);

        return new TransferAssetsResult(
            SourceUserId: request.SourceUserId,
            HandoverFolderId: handoverFolder.Id,
            HandoverFolderName: handoverFolder.Name,
            TransferredFilesCount: transferredFilesCount,
            TransferredBytes: transferredBytes,
            TransferredFoldersCount: transferredFoldersCount,
            RootFoldersToMove: rootPersonalFolders,
            LooseFilesToMove: looseRootFiles,
            TransferredAt: DateTime.UtcNow
        );
    }

    /// <inheritdoc />
    public async Task<SharedFilesTransferResult> TransferSharedFilesToDepartmentAsync(
        Guid tenantId,
        Guid sourceUserId,
        string sourceUserFullName,
        Guid departmentId,
        CancellationToken ct = default,
        bool autoSaveChanges = false)
    {
        var now = DateTime.UtcNow;

        // =========================================================================
        // BƯỚC 1: TẢI TẤT CẢ FILE KHÔNG BỊ XÓA CỦA TP CŨ (PERSONAL DRIVE)
        // =========================================================================
        var personalFiles = await _context.FileEntries
            .Where(f => f.TenantId == tenantId
                     && f.DriveKind == DriveKind.Personal
                     && f.DriveOwnerId == sourceUserId
                     && !f.IsDeleted)
            .ToListAsync(ct);

        if (personalFiles.Count == 0)
        {
            return new SharedFilesTransferResult(
                ContainerFolderId: null,
                ContainerFolderName: null,
                FileIds: Array.Empty<Guid>(),
                TransferredBytes: 0,
                CreatedFolderIds: Array.Empty<Guid>());
        }

        var fileIds = personalFiles.Select(f => f.Id).ToHashSet();

        // =========================================================================
        // BƯỚC 2: XÁC ĐỊNH FILE ĐÃ CHIA SẺ (3 điều kiện)
        // =========================================================================

        // (a) FileShare còn hạn
        var sharesStillValid = await _context.FileShares
            .Where(fs => fileIds.Contains(fs.FileEntryId)
                      && (fs.ExpiresAt == null || fs.ExpiresAt > now))
            .Select(fs => fs.FileEntryId)
            .ToListAsync(ct);
        var sharedFileIds = new HashSet<Guid>(sharesStillValid);

        // (b) ResourceGrant File, User, còn hạn
        var fileGrantIds = await _context.ResourceGrants
            .Where(rg => rg.TenantId == tenantId
                      && rg.ResourceKind == ResourceKind.File
                      && rg.PrincipalKind == PrincipalKind.User
                      && fileIds.Contains(rg.ResourceId)
                      && (rg.ExpiresAt == null || rg.ExpiresAt > (DateTimeOffset)now))
            .Select(rg => rg.ResourceId)
            .ToListAsync(ct);
        foreach (var id in fileGrantIds) sharedFileIds.Add(id);

        // (c) ResourceGrant Folder trên thư mục tổ tiên còn hạn
        // Thu thập tất cả FolderIds của personal folders của user
        var personalFolders = await _context.Folders
            .Where(f => f.TenantId == tenantId
                     && f.DriveKind == DriveKind.Personal
                     && f.DriveOwnerId == sourceUserId
                     && !f.IsDeleted)
            .ToListAsync(ct);

        var personalFolderIds = personalFolders.Select(f => f.Id).ToHashSet();

        // Tìm các folder có ResourceGrant Folder còn hạn
        var grantedFolderIds = await _context.ResourceGrants
            .Where(rg => rg.TenantId == tenantId
                      && rg.ResourceKind == ResourceKind.Folder
                      && personalFolderIds.Contains(rg.ResourceId)
                      && (rg.ExpiresAt == null || rg.ExpiresAt > (DateTimeOffset)now))
            .Select(rg => rg.ResourceId)
            .ToListAsync(ct);

        var grantedFolderSet = new HashSet<Guid>(grantedFolderIds);

        // Xây dựng map parentId để đi ngược tổ tiên
        var folderById = personalFolders.ToDictionary(f => f.Id);

        if (grantedFolderSet.Count > 0)
        {
            foreach (var file in personalFiles)
            {
                if (sharedFileIds.Contains(file.Id)) continue;
                // Đi ngược cây thư mục để kiểm tra tổ tiên
                var parentId = file.FolderId;
                while (parentId.HasValue)
                {
                    if (grantedFolderSet.Contains(parentId.Value))
                    {
                        sharedFileIds.Add(file.Id);
                        break;
                    }
                    if (folderById.TryGetValue(parentId.Value, out var parent))
                        parentId = parent.ParentFolderId;
                    else
                        break;
                }
            }
        }

        var sharedFiles = personalFiles.Where(f => sharedFileIds.Contains(f.Id)).ToList();

        if (sharedFiles.Count == 0)
        {
            return new SharedFilesTransferResult(
                ContainerFolderId: null,
                ContainerFolderName: null,
                FileIds: Array.Empty<Guid>(),
                TransferredBytes: 0,
                CreatedFolderIds: Array.Empty<Guid>());
        }

        // =========================================================================
        // BƯỚC 3: TẠO CONTAINER FOLDER TẠI GỐC KHO CHUNG
        // =========================================================================
        var existingSharedRootNames = await _context.Folders
            .Where(f => f.TenantId == tenantId
                     && f.DriveKind == DriveKind.DepartmentShared
                     && f.DriveOwnerId == departmentId
                     && f.ParentFolderId == null
                     && !f.IsDeleted)
            .Select(f => f.Name)
            .ToListAsync(ct);

        var containerBaseName = $"[Chia sẻ từ] {sourceUserFullName} - {now:yyyy-MM-dd}";
        var containerName = FolderNameRules.NextFreeName(containerBaseName, existingSharedRootNames);

        var containerFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DepartmentId = departmentId,
            OwnerId = sourceUserId,
            ParentFolderId = null,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = departmentId,
            Name = containerName,
            CreatedAt = now
        };
        _context.Folders.Add(containerFolder);

        // =========================================================================
        // BƯỚC 4: TẠO LẠI CÂY THƯ MỤC CHA DƯỚI CONTAINER (giữ đường dẫn)
        // Key: (originalFolderId) -> newFolderId trong Kho chung
        // =========================================================================
        var createdFolderIds = new List<Guid> { containerFolder.Id };
        // Map từ path-key (chuỗi tên thư mục từ gốc cá nhân) -> Guid mới trong Kho chung
        var pathToNewFolderId = new Dictionary<string, Guid>();

        Guid GetOrCreateFolderPath(Guid? originalFolderId)
        {
            if (!originalFolderId.HasValue) return containerFolder.Id;

            // Xây dựng chuỗi tên từ gốc đến folder hiện tại
            var pathSegments = new List<string>();
            var cur = originalFolderId;
            while (cur.HasValue && folderById.ContainsKey(cur.Value))
            {
                var f = folderById[cur.Value];
                pathSegments.Insert(0, f.Name);
                cur = f.ParentFolderId.HasValue && personalFolderIds.Contains(f.ParentFolderId.Value)
                    ? f.ParentFolderId
                    : null;
            }

            Guid parentId = containerFolder.Id;
            var currentPath = "";
            foreach (var segment in pathSegments)
            {
                currentPath = string.IsNullOrEmpty(currentPath) ? segment : $"{currentPath}/{segment}";
                if (!pathToNewFolderId.TryGetValue(currentPath, out var existingId))
                {
                    var newFolder = new Folder
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        DepartmentId = departmentId,
                        OwnerId = sourceUserId,
                        ParentFolderId = parentId,
                        DriveKind = DriveKind.DepartmentShared,
                        DriveOwnerId = departmentId,
                        Name = segment,
                        CreatedAt = now
                    };
                    _context.Folders.Add(newFolder);
                    pathToNewFolderId[currentPath] = newFolder.Id;
                    createdFolderIds.Add(newFolder.Id);
                    parentId = newFolder.Id;
                }
                else
                {
                    parentId = existingId;
                }
            }

            return parentId;
        }

        // =========================================================================
        // BƯỚC 5: DI CHUYỂN FILE VÀO KHO CHUNG
        // =========================================================================
        long transferredBytes = 0;
        var movedFileIds = new List<Guid>();

        foreach (var file in sharedFiles)
        {
            var targetFolderId = GetOrCreateFolderPath(file.FolderId.HasValue && personalFolderIds.Contains(file.FolderId.Value) ? file.FolderId : null);
            file.FolderId = targetFolderId;
            file.DriveKind = DriveKind.DepartmentShared;
            file.DriveOwnerId = departmentId;
            file.OwningDepartmentId = departmentId;
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            file.UpdatedAt = now;
            transferredBytes += file.SizeBytes;
            movedFileIds.Add(file.Id);
        }

        // =========================================================================
        // BƯỚC 5b: XÓA FILE SHARE VÀ RESOURCE GRANT FILE CỦA CÁC FILE ĐÃ CHUYỂN SANG KHO CHUNG
        // Spec: "old personal shares are removed"
        // =========================================================================
        var movedFileIdSet = movedFileIds.ToHashSet();

        var fileSharesToDelete = await _context.FileShares
            .Where(fs => movedFileIdSet.Contains(fs.FileEntryId))
            .ToListAsync(ct);

        if (fileSharesToDelete.Count > 0)
            _context.FileShares.RemoveRange(fileSharesToDelete);

        var fileResourceGrantsToDelete = await _context.ResourceGrants
            .Where(rg => rg.TenantId == tenantId
                      && rg.ResourceKind == ResourceKind.File
                      && movedFileIdSet.Contains(rg.ResourceId))
            .ToListAsync(ct);

        if (fileResourceGrantsToDelete.Count > 0)
            _context.ResourceGrants.RemoveRange(fileResourceGrantsToDelete);

        // =========================================================================
        // BƯỚC 6: XÓA RESOURCE GRANT FOLDER TRÊN CÁC THƯ MỤC CÁ NHÂN CỦA TP CŨ
        // =========================================================================
        if (personalFolderIds.Count > 0)
        {
            var folderGrantsToDelete = await _context.ResourceGrants
                .Where(rg => rg.TenantId == tenantId
                          && rg.ResourceKind == ResourceKind.Folder
                          && personalFolderIds.Contains(rg.ResourceId))
                .ToListAsync(ct);

            if (folderGrantsToDelete.Count > 0)
                _context.ResourceGrants.RemoveRange(folderGrantsToDelete);
        }

        // =========================================================================
        // BƯỚC 7: GHI OUTBOX MESSAGES
        // =========================================================================
        var outboxMessages = sharedFiles.Select(file => new DocumentOutboxMessage
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FileId = file.Id,
            DocumentVersion = file.DocumentVersion,
            EventType = "DocumentPermissionsChanged",
            IdempotencyKey = $"handover-shared-{sourceUserId}-{file.Id}",
            Payload = "{}",
            Status = DocumentOutboxStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow,
            CreatedAt = now
        }).ToList();

        foreach (var chunk in outboxMessages.Chunk(200))
            _context.DocumentOutboxMessages.AddRange(chunk);

        // =========================================================================
        // BƯỚC 8: TỰ ĐỘNG LƯU NẾU YÊU CẦU
        // =========================================================================
        if (autoSaveChanges)
            await _context.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Tách file đã chia sẻ vào Kho chung thành công. TP cũ '{UserId}', Phòng ban '{DeptId}'. Container: '{ContainerName}', Files: {Count} ({Bytes} bytes).",
            sourceUserId, departmentId, containerName, movedFileIds.Count, transferredBytes);

        return new SharedFilesTransferResult(
            ContainerFolderId: containerFolder.Id,
            ContainerFolderName: containerName,
            FileIds: movedFileIds,
            TransferredBytes: transferredBytes,
            CreatedFolderIds: createdFolderIds);
    }
}
