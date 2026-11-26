namespace CleanArchCqrs.Domain.Common;

/// <summary>
/// Hằng số mặc định liên quan đến drive.
/// </summary>
public static class DriveDefaults
{
    /// <summary>
    /// Số ngày giữ lại tệp/thư mục trong thùng rác trước khi xóa vĩnh viễn.
    /// </summary>
    public const int TrashRetentionDays = 30;
}
