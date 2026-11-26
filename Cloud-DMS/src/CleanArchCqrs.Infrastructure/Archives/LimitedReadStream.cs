namespace CleanArchCqrs.Infrastructure.Archives;

public sealed class LimitedReadStream(Stream inner, long? length, IDisposable? owner = null) : Stream
{
    private long position;
    public override int Read(byte[] buffer, int offset, int count)
    {
        var wanted = length.HasValue ? (int)Math.Min(count, length.Value - position) : count;
        if (wanted == 0) return 0;
        var read = inner.Read(buffer, offset, wanted);
        if (read == 0 && length.HasValue) throw new EndOfStreamException("Storage range was truncated.");
        position += read; return read;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var wanted = length.HasValue ? (int)Math.Min(buffer.Length, length.Value - position) : buffer.Length;
        if (wanted == 0) return 0;
        var read = await inner.ReadAsync(buffer[..wanted], ct);
        if (read == 0 && length.HasValue) throw new EndOfStreamException("Storage range was truncated.");
        position += read; return read;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { inner.Dispose(); owner?.Dispose(); }
        base.Dispose(disposing);
    }
    public override async ValueTask DisposeAsync()
    {
        try { await inner.DisposeAsync(); } finally { owner?.Dispose(); }
        GC.SuppressFinalize(this);
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length ?? throw new NotSupportedException();
    public override long Position { get => position; set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
