using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Kết quả trả về sau khi thực thi thu hồi quyền hạn và dọn dẹp phiên làm việc của người dùng.
/// </summary>
public record RevokeAccessResult(
    Guid UserId,
    int RevokedRefreshTokensCount,
    int RevokedEmailTokensCount,
    int AbortedUploadSessionsCount,
    int ReleasedQuotaReservationsCount,
    long ReclaimedQuotaBytes,
    DateTime RevokedAt
);

/// <summary>
/// Yêu cầu chuyển giao tài sản số (tệp tin và thư mục) sang không gian lưu trữ đích.
/// Hỗ trợ cả hai mô hình đích đến: Kho cá nhân (Personal) và Kho dùng chung phòng ban (DepartmentShared).
/// </summary>
public sealed record TransferAssetsRequest(
    Guid TenantId,
    Guid SourceUserId,
    string SourceUserFullName,
    DriveKind DestinationDriveKind,
    Guid DestinationDriveOwnerId,
    Guid? OwningDepartmentId,
    bool MarkPendingHandover = false
);

/// <summary>
/// Kết quả trả về sau khi tách file đã chia sẻ cá nhân của TP cũ vào Kho chung phòng ban.
/// </summary>
public sealed record SharedFilesTransferResult(
    Guid? ContainerFolderId,
    string? ContainerFolderName,
    IReadOnlyList<Guid> FileIds,
    long TransferredBytes,
    IReadOnlyList<Guid> CreatedFolderIds
);

/// <summary>
/// Kết quả trả về sau khi chuyển giao tài sản số thành công trong CSDL.
/// Cung cấp danh sách các thư mục gốc và tệp tin rời rạc cần di chuyển vật lý trên Storage Provider ngoài transaction.
/// </summary>
public sealed record TransferAssetsResult(
    Guid SourceUserId,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    IReadOnlyList<Folder> RootFoldersToMove,
    IReadOnlyList<FileEntry> LooseFilesToMove,
    DateTime TransferredAt
);

/// <summary>
/// Cỗ máy Bàn giao Cốt lõi (Core Data Handover Engine) dùng chung cho toàn bộ phân hệ UserLifecycle.
/// Thực thi các tác vụ kỹ thuật: ngắt quyền tức thì (Zero-Day Revocation), dọn dẹp phiên, và chuyển giao tài sản số.
/// </summary>
public interface IDataHandoverEngine
{
    /// <summary>
    /// Thu hồi quyền truy cập tức thì: khóa tài khoản (IsActive = false), tăng AuthorizationVersion++,
    /// xóa RefreshTokens, hủy EmailVerificationTokens, hủy UploadSessions pending, giải phóng QuotaReservations
    /// và thu hồi UserStorageQuota cá nhân về 0.
    /// </summary>
    /// <param name="userId">ID của người dùng cần vô hiệu hóa.</param>
    /// <param name="ct">CancellationToken.</param>
    /// <param name="autoSaveChanges">
    /// Nếu true, Engine sẽ tự động gọi SaveChangesAsync.
    /// Nếu false (mặc định), Engine chỉ cập nhật DbContext Tracking State để nhường quyền commit cho Transaction của Caller.
    /// </param>
    /// <returns>Đối tượng RevokeAccessResult chứa thống kê chi tiết các tài nguyên đã xử lý.</returns>
    Task<RevokeAccessResult> RevokeUserAccessAsync(
        Guid userId, 
        CancellationToken ct = default, 
        bool autoSaveChanges = false);

    /// <summary>
    /// Chuyển giao toàn bộ Files và Folders của người nghỉ việc sang không gian lưu trữ đích (Personal hoặc DepartmentShared)
    /// dưới Thư mục Bàn giao Container cô lập, bảo tồn OwnerId, đồng bộ thùng rác, và sinh outbox event.
    /// </summary>
    /// <param name="request">Thông tin cấu hình điểm đến và người nghỉ việc.</param>
    /// <param name="ct">CancellationToken.</param>
    /// <param name="autoSaveChanges">
    /// Nếu true, Engine sẽ tự động gọi SaveChangesAsync.
    /// Nếu false (mặc định), Engine chỉ cập nhật DbContext Tracking State để nhường quyền commit cho Transaction của Caller.
    /// </param>
    /// <returns>Đối tượng TransferAssetsResult chứa thống kê và danh sách nodes cho physical move.</returns>
    Task<TransferAssetsResult> TransferUserAssetsAsync(
        TransferAssetsRequest request,
        CancellationToken ct = default,
        bool autoSaveChanges = false);

    /// <summary>
    /// Tách toàn bộ file đã chia sẻ cá nhân của TP cũ vào Kho chung phòng ban.
    /// Tạo container "<c>[Chia sẻ từ] {FullName} - {date}</c>" ở gốc Kho chung, giữ cây thư mục cha.
    /// Xóa ResourceGrant Folder trên thư mục cá nhân của TP cũ.
    /// </summary>
    Task<SharedFilesTransferResult> TransferSharedFilesToDepartmentAsync(
        Guid tenantId,
        Guid sourceUserId,
        string sourceUserFullName,
        Guid departmentId,
        CancellationToken ct = default,
        bool autoSaveChanges = false);
}
