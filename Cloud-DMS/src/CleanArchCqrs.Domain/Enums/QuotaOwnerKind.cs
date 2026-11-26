namespace CleanArchCqrs.Domain.Enums;

/// <summary>
/// Loại chủ sở hữu hạn mức lưu trữ.
/// </summary>
public enum QuotaOwnerKind
{
    /// <summary>Hạn mức cấp cho toàn bộ tenant.</summary>
    Tenant = 0,

    /// <summary>Hạn mức cấp cho phòng ban (cá nhân trưởng phòng).</summary>
    Department = 1,

    /// <summary>Hạn mức cấp cho người dùng cá nhân.</summary>
    User = 2,

    /// <summary>Hạn mức kho dùng chung của phòng ban.</summary>
    DepartmentShared = 3,
}
