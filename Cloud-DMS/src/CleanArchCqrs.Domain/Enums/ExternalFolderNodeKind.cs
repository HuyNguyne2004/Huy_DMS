namespace CleanArchCqrs.Domain.Enums;

/// <summary>
/// Loại nút thư mục ngoài trên nhà cung cấp lưu trữ.
/// </summary>
public enum ExternalFolderNodeKind
{
    /// <summary>Thư mục gốc của tenant.</summary>
    Tenant = 0,

    /// <summary>Thư mục của phòng ban (cá nhân trưởng phòng).</summary>
    Department = 1,

    /// <summary>Thư mục gốc của người dùng.</summary>
    UserRoot = 2,

    /// <summary>Thư mục gốc kho dùng chung phòng ban.</summary>
    DepartmentSharedRoot = 3,

    /// <summary>Thư mục con thông thường trong drive.</summary>
    Folder = 4,
}
