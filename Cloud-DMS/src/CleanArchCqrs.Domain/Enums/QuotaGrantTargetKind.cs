namespace CleanArchCqrs.Domain.Enums;

/// <summary>
/// Loại field quota mà một <see cref="Entities.QuotaGrant"/> đã tăng lúc duyệt (lưu dạng chuỗi trên
/// <c>QuotaGrant.TargetKind</c>). Worker hết hạn đọc lại giá trị này để trừ đúng field, không suy luận lại
/// từ vai trò hiện tại của tài khoản.
/// </summary>
public static class QuotaGrantTargetKind
{
    /// <summary><c>UserStorageQuota.QuotaBytes</c>, TargetEntityId = User.Id.</summary>
    public const string User = "User";

    /// <summary><c>Department.QuotaBytes</c>, TargetEntityId = Department.Id.</summary>
    public const string Department = "Department";

    /// <summary><c>Tenant.StorageQuotaBytes</c>, TargetEntityId = Tenant.Id.</summary>
    public const string Tenant = "Tenant";
}
