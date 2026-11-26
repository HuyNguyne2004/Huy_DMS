using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Archives;

namespace CleanArchCqrs.Tests.Files;

public sealed class ArchiveTransferTests
{
    [Fact]
    public async Task EmptyFoldersAreStoredAsStandardZipEntriesAndManifestNodes()
    {
        var built = await new ZipPackageBuilder().BuildAsync(Array.Empty<ArchiveSource>(),
            new[] { "root", "root/empty" }, false, default);
        await using var content = built.Content;
        Assert.Equal(2, built.Members.Count);
        Assert.All(built.Members, member => Assert.True(member.IsDirectory));
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, true);
        Assert.NotNull(zip.GetEntry("root/empty/"));
    }

    [Fact]
    public async Task CancellationCleansUpStagedArchiveAndDisposedSuccessfulArchiveDeletesItsTemporaryFile()
    {
        var source = new ArchiveSource("a.txt", () => new MemoryStream(new byte[] { 1 }), 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ZipPackageBuilder().BuildAsync(
            new[] { source }, Array.Empty<string>(), false, new CancellationToken(true)));
        var built = await new ZipPackageBuilder().BuildAsync(new[] { source }, Array.Empty<string>(), false, default);
        var path = Assert.IsType<FileStream>(built.Content).Name;
        Assert.True(System.IO.File.Exists(path));
        await built.Content.DisposeAsync();
        Assert.False(System.IO.File.Exists(path));
    }
    [Fact]
    public async Task MultipartFilesSharingOneBufferedRequestAreOpenedSequentially()
    {
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("firstsecond"));
        var first = new Microsoft.AspNetCore.Http.FormFile(requestBody, 0, 5, "files", "first.txt");
        var second = new Microsoft.AspNetCore.Http.FormFile(requestBody, 5, 6, "files", "second.txt");
        var built = await new ZipPackageBuilder().BuildAsync(new[]
        {
            new ArchiveSource("first.txt", first.OpenReadStream, 5),
            new ArchiveSource("second.txt", second.OpenReadStream, 6)
        }, Array.Empty<string>(), false, default);
        await using var package = built.Content;
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, true);
        using var reader = new StreamReader(zip.GetEntry("second.txt")!.Open());
        Assert.Equal("second", await reader.ReadToEndAsync());
    }

    private sealed class RangedBytes(byte[] bytes) : IRangeObjectStorage
    {
        public List<(long Offset, long Length)> Requests { get; } = new();
        public Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.InRange(offset, 0, bytes.LongLength - 1);
            Assert.InRange(length, 1, bytes.LongLength - offset);
            Assert.False(offset == 0 && length == bytes.Length, "A full archive read is forbidden.");
            Requests.Add((offset, length));
            return Task.FromResult<Stream>(new MemoryStream(bytes, checked((int)offset), checked((int)length), false));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectiveReadFetchesOnlyMetadataAndTargetPayload(bool store)
    {
        var unrelated = new byte[2 * 1024 * 1024];
        new Random(123).NextBytes(unrelated);
        var target = Encoding.UTF8.GetBytes("Xin chào — selected member!");
        using var unwanted = new MemoryStream(unrelated);
        using var wanted = new MemoryStream(target);
        var built = await new ZipPackageBuilder().BuildAsync(new[]
        {
            new ArchiveSource("root/unrelated.bin", unwanted, unrelated.Length),
            new ArchiveSource("root/nested/tiếng Việt.txt", wanted, target.Length)
        }, new[] { "root/empty" }, store, default);
        await using var archive = built.Content;
        Assert.Contains(built.Members, m => m.Path == "root/empty" && m.IsDirectory);
        Assert.Contains(built.Members, m => m.Path == "root/nested" && m.ParentPath == "root");
        var bytes = new byte[checked((int)archive.Length)];
        await archive.ReadExactlyAsync(bytes);
        // Interoperability: the stored object is an ordinary ZIP readable without our code.
        using (var standard = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            Assert.Equal(target.Length, standard.GetEntry("root/nested/tiếng Việt.txt")!.Length);
        var storage = new RangedBytes(bytes);
        await using var entry = await new ZipRangeExtractor().OpenEntryAsync(storage, "drive-id", bytes.Length,
            "root/nested/tiếng Việt.txt", target.Length, default);
        using var output = new MemoryStream();
        await entry.CopyToAsync(output);
        Assert.Equal(target, output.ToArray());
        Assert.True(storage.Requests.Sum(r => r.Length) < bytes.Length / 100);
        Assert.Equal(5, storage.Requests.Count); // EOCD, central directory, local header, local name, payload.
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    [InlineData("folder\\file.txt")]
    [InlineData("folder//file.txt")]
    [InlineData("folder/./file.txt")]
    [InlineData("folder/../../file.txt")]
    public async Task InvalidRelativePathsAreRejected(string path)
    {
        using var input = new MemoryStream(new byte[] { 1 });
        await Assert.ThrowsAsync<ArgumentException>(() => new ZipPackageBuilder().BuildAsync(
            new[] { new ArchiveSource(path, input, 1) }, Array.Empty<string>(), false, default));
    }

    [Fact]
    public async Task DuplicatePathsFileDirectoryConflictsAndLengthMismatchesAreRejected()
    {
        using var a = new MemoryStream(new byte[] { 1 });
        using var b = new MemoryStream(new byte[] { 2 });
        var builder = new ZipPackageBuilder();
        await Assert.ThrowsAsync<ArgumentException>(() => builder.BuildAsync(new[]
        { new ArchiveSource("a", a, 1), new ArchiveSource("a", b, 1) }, Array.Empty<string>(), false, default));
        await Assert.ThrowsAsync<ArgumentException>(() => builder.BuildAsync(new[]
        { new ArchiveSource("a", a, 1), new ArchiveSource("a/b", b, 1) }, Array.Empty<string>(), false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => builder.BuildAsync(new[]
        { new ArchiveSource("short.txt", a, 2) }, Array.Empty<string>(), false, default));
    }

    private static async Task<byte[]> Package(bool store = true)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("test content"));
        var built = await new ZipPackageBuilder().BuildAsync(new[] { new ArchiveSource("a.txt", input, input.Length) },
            Array.Empty<string>(), store, default);
        await using var content = built.Content;
        using var output = new MemoryStream(); await content.CopyToAsync(output); return output.ToArray();
    }

    [Fact]
    public async Task CorruptPayloadFailsCrcAndMetadataMismatchFailsBeforePayloadRead()
    {
        var bytes = await Package();
        var localNameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26));
        var localExtraLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        bytes[30 + localNameLength + localExtraLength] ^= 1;
        var storage = new RangedBytes(bytes);
        await using var entry = await new ZipRangeExtractor().OpenEntryAsync(storage, "id", bytes.Length, "a.txt", 12, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => entry.CopyToAsync(Stream.Null));
        var mismatch = new RangedBytes(bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ZipRangeExtractor().OpenEntryAsync(
            mismatch, "id", bytes.Length, "a.txt", 13, default));
        Assert.Equal(2, mismatch.Requests.Count);
    }

    [Fact]
    public async Task EncryptedAndUnsupportedCompressionAreRejectedBeforePayloadRead()
    {
        foreach (var encrypted in new[] { true, false })
        {
            var bytes = await Package();
            var directory = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 6)));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(directory + (encrypted ? 8 : 10)), encrypted ? (ushort)1 : (ushort)99);
            var storage = new RangedBytes(bytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => new ZipRangeExtractor().OpenEntryAsync(
                storage, "id", bytes.Length, "a.txt", 12, default));
            Assert.Equal(2, storage.Requests.Count);
        }
    }

    [Fact]
    public async Task Zip64EndRecordsAreReadWithoutFullArchiveDownload()
    {
        var original = await Package(false);
        var bytes = ForceZip64(original);
        var storage = new RangedBytes(bytes);
        await using var entry = await new ZipRangeExtractor().OpenEntryAsync(storage, "id", bytes.Length, "a.txt", 12, default);
        using var result = new MemoryStream(); await entry.CopyToAsync(result);
        Assert.Equal("test content", Encoding.UTF8.GetString(result.ToArray()));
        Assert.Equal(7, storage.Requests.Count);
    }

    private static byte[] ForceZip64(byte[] original)
    {
        var eocd = original.Length - 22;
        var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(eocd + 12));
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(eocd + 16));
        var bytes = new byte[original.Length + 76];
        original.AsSpan(0, eocd).CopyTo(bytes);
        var record = bytes.AsSpan(eocd, 56);
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(record[4..], 44);
        BinaryPrimitives.WriteUInt64LittleEndian(record[24..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record[32..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record[40..], directorySize);
        BinaryPrimitives.WriteUInt64LittleEndian(record[48..], directoryOffset);
        var locator = bytes.AsSpan(eocd + 56, 20);
        BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)eocd);
        BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
        original.AsSpan(eocd, 22).CopyTo(bytes.AsSpan(eocd + 76));
        var end = bytes.AsSpan(eocd + 76);
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(end[12..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(end[16..], uint.MaxValue);
        return bytes;
    }
}
