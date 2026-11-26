using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.DTOs;

/// <summary>
/// Một mục (thư mục hoặc tệp) đang nằm trong thùng rác, dùng cho GetDriveTrashQuery.
/// </summary>
public sealed record TrashItemDto(
    Guid Id,
    string Name,
    TrashItemKind Kind,
    long SizeBytes,
    DateTime DeletedAt,
    int DaysLeft,
    /// <summary>
    /// Đã bấm xoá vĩnh viễn nhưng cloud chưa xoá xong (Lifecycle=Purging): tệp vẫn đang chiếm
    /// dung lượng thật trên provider. Không cho khôi phục hay xoá lại khi cờ này bật.
    /// </summary>
    bool CloudDeletePending = false);

public enum TrashItemKind
{
    Folder,
    File
}
