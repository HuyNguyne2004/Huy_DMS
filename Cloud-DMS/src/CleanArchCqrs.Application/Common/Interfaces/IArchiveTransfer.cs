namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed record ArchiveSource(string Path, Func<Stream> OpenRead, long SizeBytes)
{
    public ArchiveSource(string path, Stream content, long sizeBytes) : this(path, () => content, sizeBytes) { }
}
public sealed record ArchiveManifestItem(string Path, string ParentPath, string Name, bool IsDirectory, long SizeBytes);
public sealed record BuiltArchive(Stream Content, IReadOnlyList<ArchiveManifestItem> Members);

public interface IZipPackageBuilder
{
    Task<BuiltArchive> BuildAsync(IReadOnlyList<ArchiveSource> sources, IReadOnlyList<string> directories,
        bool store, CancellationToken ct);
}

// Implementations must return precisely the requested interval or fail. Never fall back to a full GET.
public interface IRangeObjectStorage
{
    Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct);
}

public interface IZipRangeExtractor
{
    Task<Stream> OpenEntryAsync(IRangeObjectStorage storage, string key, long archiveSize,
        string path, long expectedSize, CancellationToken ct);
}
