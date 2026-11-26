using System.Text;

namespace CleanArchCqrs.Application.Features.Files.LargeUpload;

/// <summary>
/// Inspects the leading bytes of a file to detect blocked executable or potentially-dangerous file types.
/// </summary>
public static class FileSignatureInspector
{
    // Known blocked OLE2 MSI table stream names encoded as Unicode (UTF-16LE) substrings.
    private static readonly byte[] SummaryInfoUtf16 = Encoding.Unicode.GetBytes("SummaryInformation");
    private static readonly byte[] StringDataUtf16 = Encoding.Unicode.GetBytes("!_StringData");
    private static readonly byte[] PropertyUtf16 = Encoding.Unicode.GetBytes("!Property");

    // ZIP local file header signature
    private static readonly byte[] ZipLocalHeader = { 0x50, 0x4B, 0x03, 0x04 };
    private static readonly byte[] ManifestPath = Encoding.ASCII.GetBytes("META-INF/MANIFEST.MF");
    private static readonly byte[] DexPath = Encoding.ASCII.GetBytes("classes.dex");

    // OLE2 extensions that are assumed to be benign Office/MSG files even without MSI stream markers.
    private static readonly HashSet<string> OleSafeExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".doc", ".xls", ".ppt", ".msg" };

    /// <summary>
    /// Detects whether the leading bytes of a file match a blocked signature group.
    /// </summary>
    /// <param name="head">The leading bytes (up to 65536 bytes) of the file.</param>
    /// <param name="filename">
    /// Optional file name. Used as a fallback hint for OLE2 files whose MSI stream names are
    /// not present in the first 64 KiB: OLE2 files with extensions other than
    /// <c>.doc</c>, <c>.xls</c>, <c>.ppt</c>, <c>.msg</c> are blocked as MSI.
    /// </param>
    /// <returns>
    /// The name of the blocked group (<c>"PE"</c>, <c>"ELF"</c>, <c>"MachO"</c>, <c>"MSI"</c>,
    /// <c>"Shebang"</c>, <c>"WindowsShortcut"</c>, <c>"AndroidOrJava"</c>) or <c>null</c>
    /// if no blocked signature is detected.
    /// </returns>
    public static string? Detect(ReadOnlySpan<byte> head, string? filename = null)
    {
        if (head.Length < 2) return null;

        // PE: MZ header
        if (head[0] == 0x4D && head[1] == 0x5A)
            return "PE";

        // ELF
        if (head.Length >= 4
            && head[0] == 0x7F && head[1] == 0x45 && head[2] == 0x4C && head[3] == 0x46)
            return "ELF";

        // Mach-O (big-endian 32/64, little-endian 32/64, universal/fat)
        if (head.Length >= 4 && IsMachO(head))
            return "MachO";

        // Windows Shortcut (.lnk): 4C 00 00 00 01 14 02 00
        if (head.Length >= 8
            && head[0] == 0x4C && head[1] == 0x00 && head[2] == 0x00 && head[3] == 0x00
            && head[4] == 0x01 && head[5] == 0x14 && head[6] == 0x02 && head[7] == 0x00)
            return "WindowsShortcut";

        // Shebang (#!)
        if (head[0] == 0x23 && head[1] == 0x21)
            return "Shebang";

        // OLE2 compound document (D0 CF 11 E0 A1 B1 1A E1)
        if (head.Length >= 8
            && head[0] == 0xD0 && head[1] == 0xCF && head[2] == 0x11 && head[3] == 0xE0
            && head[4] == 0xA1 && head[5] == 0xB1 && head[6] == 0x1A && head[7] == 0xE1)
        {
            if (IsMsiOle(head, filename))
                return "MSI";
        }

        // ZIP local file header (50 4B 03 04) — check for APK/JAR markers
        if (head.Length >= 4
            && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
        {
            if (IsAndroidOrJava(head))
                return "AndroidOrJava";
        }

        return null;
    }

    private static bool IsMachO(ReadOnlySpan<byte> head)
    {
        // Big-endian 32-bit: FE ED FA CE
        if (head[0] == 0xFE && head[1] == 0xED && head[2] == 0xFA && head[3] == 0xCE) return true;
        // Big-endian 64-bit: FE ED FA CF
        if (head[0] == 0xFE && head[1] == 0xED && head[2] == 0xFA && head[3] == 0xCF) return true;
        // Little-endian 32-bit: CE FA ED FE
        if (head[0] == 0xCE && head[1] == 0xFA && head[2] == 0xED && head[3] == 0xFE) return true;
        // Little-endian 64-bit: CF FA ED FE
        if (head[0] == 0xCF && head[1] == 0xFA && head[2] == 0xED && head[3] == 0xFE) return true;
        // Universal/fat binary: CA FE BA BE
        if (head[0] == 0xCA && head[1] == 0xFE && head[2] == 0xBA && head[3] == 0xBE) return true;
        return false;
    }

    private static bool IsMsiOle(ReadOnlySpan<byte> head, string? filename)
    {
        // Look for MSI-specific UTF-16LE stream names in the first 64 KiB.
        // SummaryInformation must be present alongside at least one MSI table name.
        bool hasSummary = ContainsBytes(head, SummaryInfoUtf16);
        bool hasMsiTable = ContainsBytes(head, StringDataUtf16) || ContainsBytes(head, PropertyUtf16);
        if (hasSummary && hasMsiTable) return true;

        // Fallback: OLE2 file without identifiable MSI stream markers in the head bytes.
        // Block it UNLESS it carries a known-safe Office/MSG extension.
        // A .msi (or .exe, or unknown extension) OLE2 file should be blocked.
        if (!string.IsNullOrEmpty(filename))
        {
            var ext = Path.GetExtension(filename);
            if (!OleSafeExtensions.Contains(ext))
                return true;
        }

        return false;
    }

    private static bool IsAndroidOrJava(ReadOnlySpan<byte> head)
    {
        return ContainsBytes(head, ManifestPath) || ContainsBytes(head, DexPath);
    }

    private static bool ContainsBytes(ReadOnlySpan<byte> haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        var needleSpan = needle.AsSpan();
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.Slice(i, needle.Length).SequenceEqual(needleSpan))
                return true;
        }
        return false;
    }
}
