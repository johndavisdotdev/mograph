using System.Runtime.Versioning;

using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>
/// A started memory-mapped QDMA queue: the macOS counterpart of reading and
/// writing /dev/qdma&lt;bdf&gt;-MM-&lt;n&gt; at a card address. Transfers are
/// synchronous in the driver; the async methods run them on the thread pool.
/// Transfers on one queue are serialized by the driver.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class QdmaQueue : IDisposable
{
    /// <summary>Largest single driver call; longer transfers are split (as dma-to-device does).</summary>
    public const int MaxChunk = 64 * 1024 * 1024;

    private readonly QdmaQueueManager _manager;
    private readonly QdmaDriverConnection _conn;
    private readonly QdmaDirections _startedHere, _addedHere;
    private bool _disposed;

    internal QdmaQueue(QdmaQueueManager manager, QdmaDriverConnection conn, int index,
                       QdmaDirections directions, QdmaDirections startedHere, QdmaDirections addedHere)
    {
        _manager = manager;
        _conn = conn;
        Index = index;
        Directions = directions;
        _startedHere = startedHere;
        _addedHere = addedHere;
    }

    public int Index { get; }

    public QdmaDirections Directions { get; }

    /// <summary>Per-call completion timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Linux device node name, e.g. qdma08001-MM-0.</summary>
    public string Name => $"{_manager.DeviceName}-MM-{Index}";

    public QdmaQueueStatus? Status => _manager.GetQueue(Index);

    /// <summary>Writes <paramref name="data"/> to card memory at <paramref name="cardAddress"/> (H2C).</summary>
    public void Write(ulong cardAddress, ReadOnlySpan<byte> data)
    {
        Require(QdmaDirections.H2C);
        uint ms = TimeoutMs;
        for (int done = 0; done < data.Length;)
        {
            int n = Math.Min(MaxChunk, data.Length - done);
            ulong moved = _conn.WriteToCard((uint)Index, cardAddress + (ulong)done, data.Slice(done, n), ms);
            if (moved != (ulong)n) throw new IOException($"{Name}: short H2C transfer ({moved} of {n} bytes)");
            done += n;
        }
    }

    /// <summary>Reads card memory at <paramref name="cardAddress"/> into <paramref name="buffer"/> (C2H).</summary>
    public void Read(ulong cardAddress, Span<byte> buffer)
    {
        Require(QdmaDirections.C2H);
        uint ms = TimeoutMs;
        for (int done = 0; done < buffer.Length;)
        {
            int n = Math.Min(MaxChunk, buffer.Length - done);
            ulong moved = _conn.ReadFromCard((uint)Index, cardAddress + (ulong)done, buffer.Slice(done, n), ms);
            if (moved != (ulong)n) throw new IOException($"{Name}: short C2H transfer ({moved} of {n} bytes)");
            done += n;
        }
    }

    public Task WriteAsync(ulong cardAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        Task.Run(() => Write(cardAddress, data.Span), ct);

    public Task ReadAsync(ulong cardAddress, Memory<byte> buffer, CancellationToken ct = default) =>
        Task.Run(() => Read(cardAddress, buffer.Span), ct);

    /// <summary>A seekable stream over card memory starting at <paramref name="baseAddress"/>.</summary>
    public QdmaQueueStream OpenStream(ulong baseAddress = 0, long? length = null) => new(this, baseAddress, length);

    private uint TimeoutMs => (uint)Math.Clamp(Timeout.TotalMilliseconds, 1, uint.MaxValue);

    private void Require(QdmaDirections d)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Directions.HasFlag(d)) throw new InvalidOperationException($"{Name} was not opened for {d}.");
    }

    /// <summary>Stops and deletes the directions that <see cref="QdmaQueueManager.Connect"/> brought up.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_startedHere != QdmaDirections.None) _manager.TryStop(Index, _startedHere);
        if (_addedHere != QdmaDirections.None) _manager.TryDelete(Index, _addedHere);
    }

    public override string ToString() => Name;
}
