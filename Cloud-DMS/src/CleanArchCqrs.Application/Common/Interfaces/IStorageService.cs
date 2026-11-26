namespace CleanArchCqrs.Application.Common.Interfaces;

public record StorageQuotaDto(
    long TotalCapacityBytes,
    long UsedCapacityBytes,
    long AvailableCapacityBytes,
    /// <summary>
    /// Tai khoan so huu kho tren provider (email Google Drive / OneDrive). Null khi provider khong
    /// co khai niem tai khoan (Local, S3) hoac khong tra ve. Chi dung de hien thi: khong bao gio
    /// dung lam dinh danh phan quyen.
    /// </summary>
    string? AccountEmail = null);

public interface IStorageService
{
    Task<string> UploadFileAsync(
        Stream stream, 
        string fileName, 
        string contentType, 
        string? parentFolderId = null, 
        CancellationToken cancellationToken = default);

    Task<Stream> DownloadFileAsync(
        string storageKey, 
        CancellationToken cancellationToken = default);

    Task<bool> DeleteFileAsync(
        string storageKey, 
        CancellationToken cancellationToken = default);

    Task<StorageQuotaDto> GetProviderQuotaAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Tạo folder; idempotent với Google Drive/OneDrive: nếu đã có folder cùng tên trong cùng thư mục cha
    /// thì trả Id folder sẵn có thay vì tạo trùng (T-33).
    /// </summary>
    Task<string> CreateFolderAsync(
        string folderName,
        string? parentFolderId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Tìm Id folder theo tên chính xác trong thư mục cha (<c>null</c> = thư mục gốc). Trả <c>null</c> nếu
    /// chưa tồn tại (T-33).
    /// </summary>
    Task<string?> FindFolderIdByNameAsync(
        string folderName,
        string? parentFolderId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Di chuyển file hoặc folder sang thư mục cha mới.
    /// </summary>
    Task MoveItemAsync(
        string itemId,
        string newParentFolderId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Xoá folder (đệ quy). Nếu không tìm thấy (404) coi như thành công.
    /// </summary>
    Task DeleteFolderAsync(
        string folderId,
        CancellationToken cancellationToken = default);
}
