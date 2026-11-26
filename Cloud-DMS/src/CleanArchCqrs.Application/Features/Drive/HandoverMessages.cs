namespace CleanArchCqrs.Application.Features.Drive;

/// <summary>
/// Thông báo lỗi dùng chung cho luồng bàn giao thư mục / Trưởng phòng.
/// </summary>
public static class HandoverMessages
{
    public const string Locked =
        "Thư mục bàn giao chưa được xác nhận tiếp nhận, chưa thể chỉnh sửa.";

    public const string NotPending =
        "Thư mục này không phải thư mục bàn giao đang chờ xác nhận.";

    public const string NotOwner =
        "Bạn không có quyền xác nhận thư mục bàn giao này.";

    public const string QuotaInconsistent =
        "Dữ liệu hạn mức không nhất quán, không thể chuyển dung lượng theo tệp.";
}
