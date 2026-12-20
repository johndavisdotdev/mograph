using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>A single transfer direction.</summary>
public enum QdmaDirection
{
    /// <summary>Host to card (write).</summary>
    H2C = 0,
    /// <summary>Card to host (read).</summary>
    C2H = 1,
}

/// <summary>Queue directions for add, start, stop and delete (dma-ctl "dir h2c|c2h|bi").</summary>
[Flags]
public enum QdmaDirections
{
    None = 0,
    H2C = 1,
    C2H = 2,
    Bidirectional = H2C | C2H,
}

/// <summary>Queue mode (dma-ctl "mode mm|st").</summary>
public enum QdmaQueueMode
{
    MemoryMapped = 0,
    /// <summary>Streaming: not implemented by the macOS driver yet.</summary>
    Streaming = 1,
}

/// <summary>Per-direction queue state.</summary>
public enum QdmaQueueState
{
    None = AqQueueState.None,
    Added = AqQueueState.Added,
    Started = AqQueueState.Started,
}

/// <summary>Options for adding a queue (dma-ctl q add).</summary>
public sealed record QdmaQueueOptions
{
    public static readonly QdmaQueueOptions Default = new();

    public QdmaQueueMode Mode { get; init; } = QdmaQueueMode.MemoryMapped;

    /// <summary>Index into the global ring size table (0-15), "idx_ringsz".</summary>
    public int RingSizeIndex { get; init; }

    /// <summary>Keyhole aperture in bytes, "aperture_sz"; 0 for none.</summary>
    public uint KeyholeAperture { get; init; }

    /// <summary>MM engine channel, "mm_chn".</summary>
    public int MmChannel { get; init; }
}

/// <summary>Counters and state of one direction of a queue.</summary>
public readonly record struct QdmaDirectionStatus(
    QdmaQueueState State, uint ProducerIndex, uint ConsumerIndex,
    ulong Bytes, ulong Requests, ulong Errors);

/// <summary>A queue as listed by the driver (dma-ctl q list / dev stat).</summary>
public sealed record QdmaQueueStatus(
    int Index, int HardwareQueueId, QdmaQueueMode Mode, int RingEntries,
    QdmaDirectionStatus H2C, QdmaDirectionStatus C2H)
{
    public QdmaDirectionStatus this[QdmaDirection dir] => dir == QdmaDirection.H2C ? H2C : C2H;

    internal static QdmaQueueStatus From(in AqQueueInfo info)
    {
        AqQueueInfo q = info;   // a local copy: lambdas and local functions cannot capture 'in' parameters
        QdmaDirectionStatus Dir(int d) => new(
            (QdmaQueueState)q.State[d], q.Pidx[d], q.Cidx[d], q.Bytes[d], q.Requests[d], q.Errors[d]);
        return new((int)q.QueueIndex, (int)q.HwQueueId, (QdmaQueueMode)q.Mode, (int)q.RingEntries, Dir(0), Dir(1));
    }
}
