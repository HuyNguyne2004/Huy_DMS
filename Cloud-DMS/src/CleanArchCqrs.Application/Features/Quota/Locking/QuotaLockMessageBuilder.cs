using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.Locking;

/// <summary>
/// Input cho QuotaLockMessageBuilder.
/// </summary>
/// <param name="Kind">Loại đối tượng bị khoá.</param>
/// <param name="Reason">Lý do khoá.</param>
/// <param name="SubjectName">Tên phòng/tổ chức (dùng cho Department, DepartmentShared, Tenant).</param>
/// <param name="QuotaBytes">Hạn mức hiện tại (byte).</param>
/// <param name="UsedBytes">Dung lượng đang dùng (byte).</param>
/// <param name="Prefix">Tiền tố tuỳ chọn thêm vào đầu nội dung.</param>
public record LockMessageInput(
    LockSubjectKind Kind,
    LockNoticeReason Reason,
    string SubjectName,
    long QuotaBytes,
    long UsedBytes,
    string? Prefix = null);

/// <summary>
/// Xây dựng tiêu đề và nội dung thông báo khoá/mở khoá quota và cảnh báo provider.
/// Tất cả chuỗi hiển thị bằng tiếng Việt, đúng như spec task-7.
/// </summary>
public static class QuotaLockMessageBuilder
{
    /// <summary>Trả về scope text theo Kind.</summary>
    private static string Scope(LockSubjectKind kind, string subjectName) => kind switch
    {
        LockSubjectKind.User => "dung lượng cá nhân",
        LockSubjectKind.DepartmentShared => $"Kho chung phòng {subjectName}",
        LockSubjectKind.Department => $"phòng {subjectName}",
        LockSubjectKind.Tenant => $"tổ chức {subjectName}",
        _ => subjectName
    };

    /// <summary>Scope viết hoa chữ đầu (dùng trong nội dung Unlocked).</summary>
    private static string ScopeCapitalized(LockSubjectKind kind, string subjectName)
    {
        var s = Scope(kind, subjectName);
        if (string.IsNullOrEmpty(s)) return s;
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>Người quản lý khi quota thu hồi về 0.</summary>
    private static string Manager(LockSubjectKind kind) => kind switch
    {
        LockSubjectKind.User => "Trưởng phòng",
        LockSubjectKind.DepartmentShared => "Trưởng phòng",
        LockSubjectKind.Department => "Quản trị viên tổ chức",
        LockSubjectKind.Tenant => "Quản trị viên hệ thống",
        _ => "Quản trị viên"
    };

    /// <summary>
    /// Format bytes như ByteFormatter nhưng làm tròn lên ở chữ số thập phân cuối.
    /// Dùng cho N = UsedBytes − QuotaBytes + 1.
    /// </summary>
    internal static string FormatCeilingBytes(long bytes)
    {
        if (bytes <= 0) return ByteFormatter.Format(0);
        if (bytes < 1024) return $"{bytes} B";

        var suffixes = new[] { "B", "KB", "MB", "GB", "TB", "PB" };
        int mag = (int)Math.Log(bytes, 1024);
        mag = Math.Min(mag, suffixes.Length - 1);

        // Tính giá trị thập phân
        double divisor = Math.Pow(1024, mag);
        double val = bytes / divisor;

        // Làm tròn lên đến 2 chữ số thập phân
        double rounded = Math.Ceiling(val * 100) / 100;

        // Định dạng: loại bỏ trailing zeros (giống ByteFormatter)
        string formatted = rounded % 1 == 0
            ? $"{(long)rounded}"
            : rounded.ToString("0.##");

        return $"{formatted} {suffixes[mag]}";
    }

    /// <summary>Thông báo tạm khoá tải lên.</summary>
    public static (string Title, string Content) Locked(LockMessageInput i)
    {
        var scope = Scope(i.Kind, i.SubjectName);
        var title = $"Đã tạm khoá tải lên: {scope}";
        var prefix = i.Prefix ?? string.Empty;

        string content;
        if (i.Reason == LockNoticeReason.TotalLocked)
        {
            if (i.QuotaBytes > 0)
            {
                var q = ByteFormatter.Format(i.QuotaBytes);
                var u = ByteFormatter.Format(i.UsedBytes);
                var needBytes = i.UsedBytes - i.QuotaBytes + 1;
                var n = FormatCeilingBytes(needBytes);
                content = $"{prefix}Hạn mức của {scope} đã bị giảm còn {q}, trong khi đang dùng {u}. Cần xoá hẳn ít nhất {n} để tải lên lại. Lưu ý: tệp trong thùng rác vẫn được tính, hãy dọn thùng rác.";
            }
            else
            {
                var manager = Manager(i.Kind);
                content = $"{prefix}Hạn mức của {scope} đã bị thu hồi toàn bộ. Vui lòng liên hệ {manager} để được cấp lại.";
            }
        }
        else // EffectiveLocked
        {
            content = "Hạn mức của bạn vẫn còn nhưng phòng hiện không còn chỗ trống trên các kho lưu trữ để bạn tải lên. Trưởng phòng đã được thông báo.";
        }

        return (title, content);
    }

    /// <summary>Thông báo mở khoá (có thể tải lên lại).</summary>
    public static (string Title, string Content) Unlocked(LockMessageInput i)
    {
        var scope = Scope(i.Kind, i.SubjectName);
        var scopeCap = ScopeCapitalized(i.Kind, i.SubjectName);
        var title = $"Đã có thể tải lên lại: {scope}";
        var content = $"{scopeCap} đã có thể tải lên tệp trở lại.";
        return (title, content);
    }

    /// <summary>Thông báo phòng đang chia vượt dung lượng.</summary>
    public static (string Title, string Content) OverAllocated(string departmentName, IReadOnlyList<string> userNames)
    {
        var nameList = string.Join(", ", userNames);
        var title = $"Phòng {departmentName} đang chia vượt dung lượng";
        var content = $"Những người sau hiện không tải lên được dù hạn mức còn: {nameList}. Hãy giảm phần chưa dùng của ai đó hoặc xin thêm hạn mức từ Quản trị viên tổ chức.";
        return (title, content);
    }

    /// <summary>Thông báo tài khoản lưu trữ sắp thiếu dung lượng.</summary>
    public static (string Title, string Content) ProviderShort(string providerName, long realFreeBytes, long promisedUnusedBytes)
    {
        var free = ByteFormatter.Format(realFreeBytes);
        var promised = ByteFormatter.Format(promisedUnusedBytes);
        var title = $"Tài khoản lưu trữ {providerName} sắp thiếu dung lượng";
        var content = $"Dung lượng thật còn trống {free} ít hơn phần hạn mức đã cấp nhưng chưa dùng {promised}.";
        return (title, content);
    }

    /// <summary>Thông báo tài khoản lưu trữ đã đầy.</summary>
    public static (string Title, string Content) ProviderFull(string providerName, long realFreeBytes)
    {
        var free = ByteFormatter.Format(realFreeBytes);
        var title = $"Tài khoản lưu trữ {providerName} đã đầy";
        var content = $"Dung lượng thật còn trống {free}. Người dùng không tải lên được vào tài khoản này.";
        return (title, content);
    }

    /// <summary>Thông báo tài khoản lưu trữ đã ổn trở lại.</summary>
    public static (string Title, string Content) ProviderRecovered(string providerName)
    {
        var title = $"Tài khoản lưu trữ {providerName} đã ổn trở lại";
        var content = "Dung lượng thật của tài khoản đã đủ để tiếp tục lưu tệp.";
        return (title, content);
    }
}
