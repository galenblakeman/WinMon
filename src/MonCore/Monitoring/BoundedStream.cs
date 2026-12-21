namespace MonCore.Monitoring;

/// <summary>Counts bytes read or written through it and fails past a limit, leaving the inner stream open.</summary>
internal sealed class BoundedStream(Stream inner, long maximumBytes, string limitMessage,
    CancellationToken cancellationToken = default) : Stream
{
    private long _count;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => _count;
    public override long Position { get => _count; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Read one byte past the limit, so an oversized source fails instead of being cut short.
        return CountRead(inner.Read(buffer[..MaximumReadLength(buffer.Length)]));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        token.ThrowIfCancellationRequested();
        return CountRead(await inner.ReadAsync(buffer[..MaximumReadLength(buffer.Length)], token).ConfigureAwait(false));
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        CheckLength(buffer.Length);
        inner.Write(buffer);
        _count += buffer.Length;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        WriteAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        CheckLength(buffer.Length);
        await inner.WriteAsync(buffer, token).ConfigureAwait(false);
        _count += buffer.Length;
    }

    private void CheckLength(int count)
    {
        if (count > maximumBytes - _count) throw new InvalidDataException(limitMessage);
    }

    private int MaximumReadLength(int bufferLength) => (int)Math.Min(bufferLength, maximumBytes - _count + 1);

    private int CountRead(int count)
    {
        _count += count;
        if (_count > maximumBytes) throw new InvalidDataException(limitMessage);
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
