using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Dịch vụ thùng rác cho thư mục và tệp.
/// Không phụ thuộc ICurrentUserService để Worker (Task 11) có thể tái sử dụng.
/// </summary>
public interface IDriveTrashService
{
    /// <summary>Đưa thư mục vào thùng rác (cùng toàn bộ cây con).</summary>
    Task TrashFolderAsync(Guid folderId, Guid actorUserId, CancellationToken ct);

    /// <summary>Khôi phục thư mục (cùng các mục bị xoá cùng nó).</summary>
    Task<Folder> RestoreFolderAsync(Guid folderId, CancellationToken ct);

    /// <summary>Xoá vĩnh viễn thư mục. Chỉ áp dụng với folder IsDeleted && TrashedWithFolderId == null.</summary>
    Task PurgeFolderAsync(Guid folderId, CancellationToken ct);

    /// <summary>Xoá vĩnh viễn tệp. Chỉ áp dụng với file Binned && TrashedWithFolderId == null.</summary>
    Task PurgeFileAsync(Guid fileId, CancellationToken ct);

    /// <summary>Liệt kê các mục nằm ở tầng trên cùng trong thùng rác của Drive.</summary>
    Task<IReadOnlyList<TrashItemDto>> ListAsync(DriveKind kind, Guid driveOwnerId, DateTime nowUtc, CancellationToken ct);
}
