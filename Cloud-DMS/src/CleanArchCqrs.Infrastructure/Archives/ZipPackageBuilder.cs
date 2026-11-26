using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Archives;

public sealed class ZipPackageBuilder : IZipPackageBuilder
{
    public const int MaxFiles = 1000;
    public const long MaxBytes = 100L * 1024 * 1024;

    public static string ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || path.StartsWith('/')
            || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl)
            || path.Split('/').Any(p => p is "" or "." or ".."))
            throw new ArgumentException("Invalid archive relative path.");
        return path.Normalize(NormalizationForm.FormC);
    }

    public async Task<BuiltArchive> BuildAsync(IReadOnlyList<ArchiveSource> sources,
        IReadOnlyList<string> directories, bool store, CancellationToken ct)
    {
        if (sources.Count > MaxFiles || directories.Count > 2000 || sources.Count == 0 && directories.Count == 0)
            throw new ArgumentException("Supply up to 1000 files and 2000 explicit directories; an empty selection is invalid.");
        var members = new Dictionary<string, ArchiveManifestItem>(StringComparer.Ordinal);
        var paths = new List<string>();
        long total = 0;
        void AddDirectory(string path)
        {
            var segments = path.Split('/');
            for (var i = 1; i <= segments.Length; i++)
            {
                var directory = string.Join('/', segments.Take(i));
                if (members.TryGetValue(directory, out var current) && !current.IsDirectory)
                    throw new ArgumentException("A path cannot be both a directory and a file.");
                var slash = directory.LastIndexOf('/');
                members[directory] = new(directory, slash < 0 ? "" : directory[..slash],
                    slash < 0 ? directory : directory[(slash + 1)..], true, 0);
            }
        }
        foreach (var directory in directories) AddDirectory(ValidatePath(directory));
        foreach (var source in sources)
        {
            var path = ValidatePath(source.Path);
            if (!CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadFileCommandValidator.IsAllowedExtension(path))
                throw new ArgumentException("An archive member has a prohibited file extension.");
            if (source.SizeBytes < 0 || source.SizeBytes > MaxBytes || total > MaxBytes - source.SizeBytes)
                throw new ArgumentException("Package input exceeds 100 MiB.");
            total += source.SizeBytes;
            var slash = path.LastIndexOf('/');
            if (slash >= 0) AddDirectory(path[..slash]);
            if (!members.TryAdd(path, new(path, slash < 0 ? "" : path[..slash],
                slash < 0 ? path : path[(slash + 1)..], false, source.SizeBytes)))
                throw new ArgumentException("Duplicate or conflicting archive path.");
            paths.Add(path);
        }
        if (members.Count > 10000) throw new ArgumentException("Package tree exceeds 10000 nodes.");
        var temporary = new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dms-package-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            using (var archive = new ZipArchive(temporary, ZipArchiveMode.Create, true, Encoding.UTF8))
            {
                foreach (var directory in members.Values.Where(m => m.IsDirectory))
                    archive.CreateEntry(directory.Path + "/", CompressionLevel.NoCompression);
                var buffer = new byte[81920];
                for (var i = 0; i < sources.Count; i++)
                {
                    var source = sources[i];
                    await using var input = source.OpenRead();
                    var entry = archive.CreateEntry(paths[i], store ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                    await using var output = entry.Open();
                    long copied = 0;
                    int count;
                    while ((count = await input.ReadAsync(buffer, ct)) != 0)
                    {
                        copied += count;
                        if (copied > source.SizeBytes) throw new InvalidDataException("Upload length mismatch.");
                        await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                    if (copied != source.SizeBytes) throw new InvalidDataException("Upload length mismatch.");
                }
            }
            if (temporary.Length > MaxBytes) throw new ArgumentException("Compressed package exceeds the 100 MiB upload limit.");
            temporary.Position = 0;
            return new(temporary, members.Values.OrderBy(m => m.Path, StringComparer.Ordinal).ToArray());
        }
        catch { await temporary.DisposeAsync(); throw; }
    }
}
