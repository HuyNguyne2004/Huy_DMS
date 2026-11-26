using System.IO.Compression;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Archives;

// Only used on the already-captured upload scan stream, never on selective downloads.
public static class TransparentArchiveInspector
{
    public static IReadOnlyList<ArchiveManifestItem> Inspect(Stream source, string kind, string logicalName)
    {
        source.Position = 0;
        if (source.Length is < 22 or > ZipPackageBuilder.MaxBytes) throw new InvalidDataException("Invalid ZIP size.");
        // Browser storage writer is ZIP32 and comment-free. Reject unsupported methods before publication.
        using (var reader = new BinaryReader(source, System.Text.Encoding.UTF8, true))
        {
            source.Position = source.Length - 22;
            if (reader.ReadUInt32() != 0x06054b50 || reader.ReadUInt16() != 0 || reader.ReadUInt16() != 0)
                throw new InvalidDataException("Unsupported ZIP end record.");
            var count = reader.ReadUInt16();
            if (count != reader.ReadUInt16() || count is < 1 or > 10000) throw new InvalidDataException("Invalid entry count.");
            var size = reader.ReadUInt32(); var offset = reader.ReadUInt32();
            if (reader.ReadUInt16() != 0 || (long)offset + size != source.Length - 22)
                throw new InvalidDataException("Invalid ZIP directory interval.");
            source.Position = offset;
            for (var i = 0; i < count; i++)
            {
                var start = source.Position;
                if (reader.ReadUInt32() != 0x02014b50) throw new InvalidDataException("Invalid central header.");
                source.Position = start + 8;
                if ((reader.ReadUInt16() & 0x2041) != 0 || reader.ReadUInt16() is not (0 or 8))
                    throw new InvalidDataException("Unsupported or encrypted ZIP member.");
                source.Position = start + 28;
                var name = reader.ReadUInt16(); var extra = reader.ReadUInt16(); var comment = reader.ReadUInt16();
                if (reader.ReadUInt16() != 0) throw new InvalidDataException("Split ZIP is unsupported.");
                source.Position = checked(start + 46 + name + extra + comment);
                if (source.Position > source.Length - 22) throw new InvalidDataException("Invalid central entry length.");
            }
            if (source.Position != source.Length - 22) throw new InvalidDataException("Invalid directory size.");
        }
        source.Position = 0;
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, true);
        if (zip.Entries.Count is < 1 or > 10000) throw new InvalidDataException("Invalid archive entry count.");
        var items = new Dictionary<string, ArchiveManifestItem>(StringComparer.Ordinal);
        long total = 0;
        var files = 0;
        foreach (var entry in zip.Entries)
        {
            var directory = entry.FullName.EndsWith('/');
            var path = ZipPackageBuilder.ValidatePath(directory ? entry.FullName[..^1] : entry.FullName);
            if ((entry.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                throw new InvalidDataException("Symbolic links are unsupported.");
            if (!directory && (!CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadFileCommandValidator.IsAllowedExtension(path)
                || ++files > 1000 || entry.Length < 0 || entry.Length > ZipPackageBuilder.MaxBytes - total))
                throw new InvalidDataException("Invalid archive member or expanded size.");
            total += directory ? 0 : entry.Length;
            var slash = path.LastIndexOf('/');
            if (!items.TryAdd(path, new(path, slash < 0 ? "" : path[..slash],
                slash < 0 ? path : path[(slash + 1)..], directory, directory ? 0 : entry.Length)))
                throw new InvalidDataException("Duplicate archive path.");
        }
        foreach (var item in items.Values)
            if (item.ParentPath.Length > 0 && (!items.TryGetValue(item.ParentPath, out var parent) || !parent.IsDirectory))
                throw new InvalidDataException("Missing or conflicting archive parent.");
        if (kind == "file" && (items.Count != 1 || files != 1 || !items.ContainsKey(logicalName)))
            throw new InvalidDataException("Single-file archive does not match the original file.");
        if (kind == "folder" && (!items.TryGetValue(logicalName, out var root) || !root.IsDirectory
            || items.Keys.Any(path => path != logicalName && !path.StartsWith(logicalName + "/", StringComparison.Ordinal))))
            throw new InvalidDataException("Folder archive does not match its logical root.");
        return items.Values.ToArray();
    }
}
