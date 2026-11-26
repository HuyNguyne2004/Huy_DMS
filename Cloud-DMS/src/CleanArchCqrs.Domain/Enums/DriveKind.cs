namespace CleanArchCqrs.Domain.Enums;

/// <summary>
/// Loại drive (kho lưu trữ) mà tệp/thư mục thuộc về.
/// </summary>
public enum DriveKind
{
    /// <summary>Drive cá nhân của người dùng.</summary>
    Personal = 0,

    /// <summary>Kho dùng chung của phòng ban.</summary>
    DepartmentShared = 1,
}
