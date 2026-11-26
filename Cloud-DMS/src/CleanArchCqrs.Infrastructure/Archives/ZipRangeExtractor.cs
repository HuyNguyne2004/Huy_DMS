using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Archives;

// Reads only EOCD/ZIP64 metadata, central directory, the selected local header and selected payload.
// No ZipArchive over a downloaded object, no full-object fallback, no extraction to disk.
public sealed class ZipRangeExtractor : IZipRangeExtractor
{
    private sealed record Entry(long Compressed, long Size, long Offset, uint Crc, ushort Method, ushort Flags);
    private static ushort U16(byte[] b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p, 2));
    private static uint U32(byte[] b, int p) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p, 4));
    private static long U64(byte[] b, int p) => checked((long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(p, 8)));

    public async Task<Stream> OpenEntryAsync(IRangeObjectStorage storage, string key, long archiveSize,
        string path, long expectedSize, CancellationToken ct)
    {
        ZipPackageBuilder.ValidatePath(path);
        if (archiveSize < 22 || expectedSize < 0 || expectedSize > ZipPackageBuilder.MaxBytes)
            throw new InvalidDataException("Invalid package size.");
        async Task<byte[]> Read(long offset, long length)
        {
            if (offset < 0 || length < 0 || length > 16 * 1024 * 1024 || offset > archiveSize - length)
                throw new InvalidDataException("ZIP interval is out of bounds.");
            await using var stream = await storage.OpenRangeAsync(key, offset, length, ct);
            var bytes = new byte[checked((int)length)];
            await stream.ReadExactlyAsync(bytes, ct);
            if (await stream.ReadAsync(new byte[1], ct) != 0)
                throw new InvalidDataException("Storage ignored the requested interval.");
            return bytes;
        }
        // Our writer emits no archive comment. Reject comments rather than reading an entire small ZIP as a tail probe.
        var end = await Read(archiveSize - 22, 22);
        if (U32(end, 0) != 0x06054b50 || U16(end, 20) != 0 || U16(end, 4) != 0 || U16(end, 6) != 0
            || U16(end, 8) != U16(end, 10)) throw new InvalidDataException("Unsupported ZIP end record.");
        long count = U16(end, 10), directorySize = U32(end, 12), directoryOffset = U32(end, 16);
        var directoryLimit = archiveSize - 22;
        if (count == ushort.MaxValue || directorySize == uint.MaxValue || directoryOffset == uint.MaxValue)
        {
            var locator = await Read(archiveSize - 42, 20);
            if (U32(locator, 0) != 0x07064b50 || U32(locator, 4) != 0 || U32(locator, 16) != 1)
                throw new InvalidDataException("Invalid ZIP64 locator.");
            directoryLimit = U64(locator, 8);
            var zip64 = await Read(directoryLimit, 56);
            if (U32(zip64, 0) != 0x06064b50 || U64(zip64, 4) < 44 || U32(zip64, 16) != 0
                || U32(zip64, 20) != 0 || U64(zip64, 24) != U64(zip64, 32))
                throw new InvalidDataException("Unsupported ZIP64 end record.");
            count = U64(zip64, 32); directorySize = U64(zip64, 40); directoryOffset = U64(zip64, 48);
        }
        if (count is < 1 or > 10000 || directorySize > 16 * 1024 * 1024
            || directoryOffset < 0 || directoryOffset > directoryLimit - directorySize)
            throw new InvalidDataException("ZIP directory exceeds supported limits.");
        var directory = await Read(directoryOffset, directorySize);
        Entry? selected = null;
        var position = 0;
        var utf8 = new UTF8Encoding(false, true);
        for (var i = 0; i < count; i++)
        {
            if (position > directory.Length - 46 || U32(directory, position) != 0x02014b50)
                throw new InvalidDataException("Invalid ZIP central directory.");
            var flags = U16(directory, position + 8);
            var method = U16(directory, position + 10);
            var nameLength = U16(directory, position + 28);
            var extraLength = U16(directory, position + 30);
            var commentLength = U16(directory, position + 32);
            var next = checked(position + 46 + nameLength + extraLength + commentLength);
            if (next > directory.Length || nameLength is 0 or > 2048)
                throw new InvalidDataException("Invalid ZIP entry lengths.");
            var name = utf8.GetString(directory, position + 46, nameLength);
            if (name == path)
            {
                if (selected is not null || (flags & 0x2041) != 0 || method is not (0 or 8)
                    || (U32(directory, position + 38) >> 16 & 0xf000) == 0xa000)
                    throw new InvalidDataException("Encrypted, duplicate, symbolic-link or unsupported ZIP member.");
                long compressed = U32(directory, position + 20), size = U32(directory, position + 24);
                long offset = U32(directory, position + 42);
                if (U16(directory, position + 34) != 0) throw new InvalidDataException("Split ZIP is unsupported.");
                if (compressed == uint.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
                {
                    var extra = position + 46 + nameLength;
                    var extraEnd = extra + extraLength;
                    var found = false;
                    while (extra <= extraEnd - 4)
                    {
                        var tag = U16(directory, extra); var length = U16(directory, extra + 2);
                        var stop = extra + 4 + length;
                        if (stop > extraEnd) throw new InvalidDataException("Invalid ZIP64 extra field.");
                        if (tag == 1)
                        {
                            var field = extra + 4;
                            long Take64() { if (field > stop - 8) throw new InvalidDataException("Truncated ZIP64 field."); var n = U64(directory, field); field += 8; return n; }
                            if (size == uint.MaxValue) size = Take64();
                            if (compressed == uint.MaxValue) compressed = Take64();
                            if (offset == uint.MaxValue) offset = Take64();
                            found = true; break;
                        }
                        extra = stop;
                    }
                    if (!found) throw new InvalidDataException("Missing ZIP64 sizes.");
                }
                selected = new(compressed, size, offset, U32(directory, position + 16), method, flags);
            }
            position = next;
        }
        if (position != directory.Length || selected is null || selected.Size != expectedSize)
            throw new InvalidDataException("Package member does not match indexed metadata.");
        var entry = selected;
        var local = await Read(entry.Offset, 30);
        var localNameLength = U16(local, 26); var localExtraLength = U16(local, 28);
        if (U32(local, 0) != 0x04034b50 || U16(local, 6) != entry.Flags || U16(local, 8) != entry.Method
            || localNameLength is 0 or > 2048)
            throw new InvalidDataException("Invalid ZIP local header.");
        var localName = await Read(entry.Offset + 30, localNameLength);
        if (utf8.GetString(localName) != path) throw new InvalidDataException("ZIP local filename mismatch.");
        var dataOffset = checked(entry.Offset + 30 + localNameLength + localExtraLength);
        if (dataOffset > directoryOffset - entry.Compressed || entry.Method == 0 && entry.Compressed != entry.Size)
            throw new InvalidDataException("Invalid ZIP payload interval.");
        if (entry.Compressed == 0)
        {
            if (entry.Size != 0 || entry.Crc != 0) throw new InvalidDataException("Invalid empty ZIP entry.");
            return new MemoryStream(Array.Empty<byte>(), false);
        }
        var payload = await storage.OpenRangeAsync(key, dataOffset, entry.Compressed, ct);
        try
        {
            Stream decoded = entry.Method == 8 ? new DeflateStream(payload, CompressionMode.Decompress) : payload;
            return new VerifiedZipEntryStream(decoded, entry.Size, entry.Crc);
        }
        catch { await payload.DisposeAsync(); throw; }
    }
}

internal sealed class VerifiedZipEntryStream(Stream inner, long expectedLength, uint expectedCrc) : Stream
{
    private long count;
    private uint crc = uint.MaxValue;
    private bool complete;
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        var c = (uint)i;
        for (var bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();
    private int Verify(ReadOnlySpan<byte> data)
    {
        count = checked(count + data.Length);
        if (count > expectedLength) throw new InvalidDataException("ZIP member exceeds indexed size.");
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        if (data.Length == 0 && !complete)
        {
            if (count != expectedLength || ~crc != expectedCrc) throw new InvalidDataException("ZIP member size or CRC mismatch.");
            complete = true;
        }
        return data.Length;
    }
    public override int Read(byte[] buffer, int offset, int length) => length == 0 ? 0 : Verify(buffer.AsSpan(offset, inner.Read(buffer, offset, length)));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (buffer.Length == 0) return 0;
        var read = await inner.ReadAsync(buffer, ct);
        return Verify(buffer.Span[..read]);
    }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); GC.SuppressFinalize(this); }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => expectedLength;
    public override long Position { get => count; set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
