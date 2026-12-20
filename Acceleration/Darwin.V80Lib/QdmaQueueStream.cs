using System.Runtime.Versioning;

namespace Darwin.V80Lib;

/// <summary>
/// Card memory as a <see cref="Stream"/>: position 0 is the base card
/// address. Reads use C2H and writes H2C on the owning queue. Not thread-safe.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class QdmaQueueStream : Stream
{
    private readonly QdmaQueue _queue;
    private readonly ulong _base;
    private readonly long? _length;
    private long _position;

    internal QdmaQueueStream(QdmaQueue queue, ulong baseAddress, long? length)
    {
        _queue = queue;
        _base = baseAddress;
        _length = length;
    }

    public override bool CanRead => _queue.Directions.HasFlag(QdmaDirections.C2H);
    public override bool CanWrite => _queue.Directions.HasFlag(QdmaDirections.H2C);
    public override bool CanSeek => true;

    /// <summary>The window length given at open; unbounded windows report long.MaxValue.</summary>
    public override long Length => _length ?? long.MaxValue;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int n = Clamp(buffer.Length);
        if (n == 0) return 0;
        _queue.Read(_base + (ulong)_position, buffer[..n]);
        _position += n;
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (Clamp(buffer.Length) != buffer.Length) throw new IOException("Write past the end of the card memory window.");
        _queue.Write(_base + (ulong)_position, buffer);
        _position += buffer.Length;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
        new(Task.Run(() => Read(buffer.Span), ct));

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
        new(Task.Run(() => Write(buffer.Span), ct));

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End when _length is { } len => len + offset,
            _ => throw new NotSupportedException("Unbounded window: SeekOrigin.End needs a length."),
        };
        return _position;
    }

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException();

    private int Clamp(int want) =>
        _length is { } len ? (int)Math.Max(0, Math.Min(want, len - _position)) : want;
}
