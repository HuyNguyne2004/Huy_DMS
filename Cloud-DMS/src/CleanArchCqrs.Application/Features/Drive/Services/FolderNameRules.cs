namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Validation and naming helpers for folder names.
/// </summary>
public static class FolderNameRules
{
    private static readonly char[] InvalidChars = { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
    private const string InvalidMessage = "Tên thư mục không hợp lệ.";

    /// <summary>
    /// Returns null if the name is valid; otherwise returns the error message.
    /// </summary>
    public static string? Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return InvalidMessage;

        var trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 255)
            return InvalidMessage;

        if (trimmed == "." || trimmed == "..")
            return InvalidMessage;

        if (trimmed.IndexOfAny(InvalidChars) >= 0)
            return InvalidMessage;

        return null;
    }

    /// <summary>
    /// Returns a free name based on <paramref name="name"/> that does not conflict
    /// with any sibling in <paramref name="siblings"/> (case-insensitive comparison).
    /// Appends " (2)", " (3)", … until a free slot is found.
    /// </summary>
    public static string NextFreeName(string name, IEnumerable<string> siblings)
    {
        var siblingSet = new HashSet<string>(siblings, StringComparer.OrdinalIgnoreCase);

        if (!siblingSet.Contains(name))
            return name;

        // Extract existing "(N)" suffix pattern to find the max used number
        // NextFreeName("A", ["A", "a (1)"]) == "A (2)"
        int counter = 2;
        while (true)
        {
            var candidate = $"{name} ({counter})";
            if (!siblingSet.Contains(candidate))
                return candidate;
            counter++;
        }
    }
}
