using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Thực hiện di chuyển vật lý file và thư mục trên Storage Provider sau khi DB đã commit,
/// được dùng chung cho offboard TP cũ và assign vacant.
/// </summary>
public sealed record HandoverRelocationRequest(
    Guid TenantId,
    Guid DepartmentId,
    Guid OldAdminId,
    Guid? NewAdminId,
    Guid? HandoverFolderId,
    IReadOnlyList<Guid> RootFolderIdsToMove,
    IReadOnlyList<Guid> LooseFileIdsToMove,
    IReadOnlyList<Guid> SharedFileIds,
    bool DeleteOldAdminRoot,
    DriveKind? HandoverDriveKind = null,
    Guid? HandoverDriveOwnerId = null);

/// <summary>
/// Kết quả sau khi thực hiện di chuyển vật lý.
/// </summary>
public sealed record HandoverRelocationOutcome(int Moved, int Failed, bool OldRootDeleted);

/// <summary>
/// Gom toàn bộ di chuyển vật lý (trên Storage Provider) xảy ra sau DB commit trong luồng bàn giao trưởng phòng.
/// </summary>
public interface IHandoverPhysicalRelocator
{
    /// <summary>
    /// Di chuyển các thư mục gốc, file lẻ, và file đã chia sẻ sang đích tương ứng trên provider.
    /// Mỗi bước bọc try/catch và log warning; không ném ngoại lệ ra ngoài.
    /// Xoá thư mục gốc TP cũ khi <c>DeleteOldAdminRoot == true</c> và <c>Failed == 0</c>.
    /// </summary>
    Task<HandoverRelocationOutcome> RelocateAsync(HandoverRelocationRequest request, CancellationToken ct);
}
