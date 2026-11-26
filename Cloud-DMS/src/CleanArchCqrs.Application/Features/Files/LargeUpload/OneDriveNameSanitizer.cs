namespace CleanArchCqrs.Application.Features.Files.LargeUpload;

/// <summary>
/// Sanitizes a file name so it is safe to use as a OneDrive item name.
/// OneDrive forbidden characters: " * : &lt; &gt; ? / \ | and control characters.
/// Trailing dots and spaces are also not allowed.
/// </summary>
public static class OneDriveNameSanitizer
{
    // Characters forbidden in OneDrive item names
    private static readonly HashSet<char> ForbiddenChars =
        new(new[] { '"', '*', ':', '<', '>', '?', '/', '\\', '|' });

    /// <summary>
    /// Returns a sanitized copy of <paramref name="fileName"/> that is safe for use as a
    /// OneDrive item name and is at most <paramref name="maxLength"/> characters long.
    /// <list type="bullet">
    ///   <item>Forbidden characters and ASCII control characters are replaced with <c>_</c>.</item>
    ///   <item>Trailing dots and spaces are trimmed.</item>
    ///   <item>When the result exceeds <paramref name="maxLength"/>, the stem is truncated while
    ///         keeping the file extension intact.</item>
    /// </list>
    /// </summary>
    public static string Sanitize(string fileName, int maxLength)
    {
        if (string.IsNullOrEmpty(fileName)) return "_";

        // Replace forbidden chars and control chars
        var chars = fileName.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (ForbiddenChars.Contains(c) || char.IsControl(c))
                chars[i] = '_';
        }

        // Trim trailing dots and spaces
        var result = new string(chars).TrimEnd('.', ' ');
        if (result.Length == 0) result = "_";

        if (result.Length <= maxLength) return result;

        // Truncate keeping extension
        var dotIndex = result.LastIndexOf('.');
        if (dotIndex <= 0 || dotIndex >= result.Length - 1)
        {
            // No real extension — just truncate
            return result[..maxLength];
        }

        var ext = result[dotIndex..]; // e.g. ".mp4"
        if (ext.Length >= maxLength)
        {
            // Extension alone exceeds limit — truncate the whole thing
            return result[..maxLength];
        }

        var stemLength = maxLength - ext.Length;
        return result[..stemLength] + ext;
    }
}
