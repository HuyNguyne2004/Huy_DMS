using System.Collections.Generic;

namespace CleanArchCqrs.Domain.Common;

/// <summary>
/// Các quy tắc đặt tên thư mục dùng chung trong hệ thống.
/// </summary>
public static class FolderNameRules
{
    /// <summary>
    /// Trả về tên đầu tiên chưa bị trùng trong tập <paramref name="existingNames"/>.
    /// Nếu <paramref name="baseName"/> chưa tồn tại, trả về nguyên tên.
    /// Nếu đã tồn tại, thử lần lượt "{baseName} (2)", "{baseName} (3)", …
    /// </summary>
    public static string NextFreeName(string baseName, ICollection<string> existingNames)
    {
        if (!existingNames.Contains(baseName))
            return baseName;

        int suffix = 2;
        string candidate;
        do
        {
            candidate = $"{baseName} ({suffix})";
            suffix++;
        } while (existingNames.Contains(candidate));

        return candidate;
    }
}
