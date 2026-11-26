namespace CleanArchCqrs.Application.Features.Quota;

/// <summary>
/// Chuỗi thông báo dùng chung cho các lỗi vượt hạn mức.
/// </summary>
public static class QuotaMessages
{
    public const string Locked       = "Đã vượt hạn mức lưu trữ, không thể tải lên.";
    public const string NoPart       = "Không còn phần dung lượng nào đủ chỗ cho tệp này.";
    public const string ProviderFull = "Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo.";
    public const string ReplaceNoRoom       = "Không đủ dung lượng để lưu phiên bản mới của tệp này. Bạn có thể lưu thành tệp mới.";
    public const string ReplaceNoAllocation = "Tệp này chưa được gắn phần dung lượng, vui lòng lưu thành tệp mới.";
}
