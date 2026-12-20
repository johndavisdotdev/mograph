using System.Runtime.Versioning;

using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>
/// Queue and device management for one QDMA function, after the Linux
/// dma-ctl device management commands
/// (https://xilinx.github.io/dma_ip_drivers/master/QDMA/linux-kernel/html/dmactl.html):
/// <list type="table">
/// <item><term>dev list</term><description><see cref="XilinxAcceleratorCard.Enumerate"/>, <see cref="Describe"/></description></item>
/// <item><term>dev qmax</term><description><see cref="SetQueueMax"/> (Linux: sysfs qmax)</description></item>
/// <item><term>q add / start / stop / del</term><description><see cref="AddQueue"/>, <see cref="StartQueue"/>, <see cref="StopQueue"/>, <see cref="DeleteQueue"/></description></item>
/// <item><term>q list / dev stat</term><description><see cref="ListQueues"/></description></item>
/// <item><term>q dump</term><description><see cref="DumpQueue"/></description></item>
/// <item><term>reg dump / read / write</term><description><see cref="DumpRegisters"/>, <see cref="ReadRegister"/>, <see cref="WriteRegister"/></description></item>
/// </list>
/// <see cref="Connect"/> adds and starts a queue in one step and returns a
/// <see cref="QdmaQueue"/> for data transfer, like opening /dev/qdma&lt;bdf&gt;-MM-&lt;n&gt;.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class QdmaQueueManager
{
    private readonly XilinxPcieFunction _function;

    internal QdmaQueueManager(XilinxPcieFunction function) => _function = function;

    private QdmaDriverConnection Conn => _function.Connection;

    /// <summary>Function name, e.g. qdma08001.</summary>
    public string DeviceName => _function.Name;

    /// <summary>Current QDMA information (re-read from the driver).</summary>
    public QdmaInfo Info
    {
        get
        {
            _function.Refresh();
            return _function.Qdma;
        }
    }

    /// <summary>One line in the format of "dma-ctl dev list".</summary>
    public string Describe()
    {
        QdmaInfo q = Info;
        PciAddress a = _function.Address;
        return q.Present
            ? $"{DeviceName}\t{a}\tmax QP: {q.QueueCount}, {q.QueueBase}~{q.QueueBase + q.QueueCount - 1}"
            : $"{DeviceName}\t{a}\t(no QDMA)";
    }

    // ── dev ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Assigns <paramref name="qmax"/> queues to this function, starting at
    /// <paramref name="qbase"/> (null: next to the other functions). Only
    /// possible while the function has no queues.
    /// </summary>
    public void SetQueueMax(int qmax, int? qbase = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(qmax);
        Conn.ConfigureDevice(qmax, qbase);
        _function.Refresh();
    }

    // ── q ─────────────────────────────────────────────────────────────────

    public void AddQueue(int index, QdmaDirections directions = QdmaDirections.Bidirectional,
                         QdmaQueueOptions? options = null)
    {
        options ??= QdmaQueueOptions.Default;
        if (options.Mode == QdmaQueueMode.Streaming)
            throw new NotSupportedException("Streaming (ST) queues are not implemented by the macOS driver yet.");
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)options.RingSizeIndex, 15u);

        Conn.AddQueue(new AqQueueConf
        {
            QueueIndex = (uint)index,
            Mode = (AqMode)options.Mode,
            Directions = Mask(directions),
            RingSizeIndex = (uint)options.RingSizeIndex,
            Aperture = options.KeyholeAperture,
            MmChannel = (uint)options.MmChannel,
        });
    }

    public void StartQueue(int index, QdmaDirections directions = QdmaDirections.Bidirectional) =>
        Conn.StartQueue((uint)index, Mask(directions));

    public void StopQueue(int index, QdmaDirections directions = QdmaDirections.Bidirectional) =>
        Conn.StopQueue((uint)index, Mask(directions));

    public void DeleteQueue(int index, QdmaDirections directions = QdmaDirections.Bidirectional) =>
        Conn.DeleteQueue((uint)index, Mask(directions));

    public IReadOnlyList<QdmaQueueStatus> ListQueues() =>
        Conn.ListQueues().Select(q => QdmaQueueStatus.From(q)).ToList();

    public QdmaQueueStatus? GetQueue(int index) => ListQueues().FirstOrDefault(q => q.Index == index);

    /// <summary>Hardware context dump of one direction of a queue.</summary>
    public string DumpQueue(int index, QdmaDirection direction) =>
        Conn.DumpQueue((uint)index, (AqDirection)direction);

    // ── reg ───────────────────────────────────────────────────────────────

    public string DumpRegisters() => Conn.DumpRegisters();

    public uint ReadRegister(int bar, ulong offset) => Conn.ReadRegister(bar, offset);

    public void WriteRegister(int bar, ulong offset, uint value) => Conn.WriteRegister(bar, offset, value);

    public uint ReadConfig(uint offset, int width = 4) => Conn.ReadConfig(offset, width);

    public void WriteConfig(uint offset, uint value, int width = 4) => Conn.WriteConfig(offset, value, width);

    // ── Connect ───────────────────────────────────────────────────────────

    /// <summary>
    /// Opens queue <paramref name="index"/> for transfers, adding and starting
    /// whichever directions are not yet up. Disposing the returned queue stops
    /// and deletes only what this call created.
    /// </summary>
    public QdmaQueue Connect(int index, QdmaDirections directions = QdmaDirections.Bidirectional,
                             QdmaQueueOptions? options = null)
    {
        QdmaQueueStatus? existing = GetQueue(index);
        QdmaDirections added = QdmaDirections.None, started = QdmaDirections.None;
        try
        {
            foreach (QdmaDirection d in Enum.GetValues<QdmaDirection>())
            {
                QdmaDirections flag = Flag(d);
                if (!directions.HasFlag(flag)) continue;
                QdmaQueueState state = existing?[d].State ?? QdmaQueueState.None;
                if (state == QdmaQueueState.None)
                {
                    AddQueue(index, flag, options);
                    added |= flag;
                }
                if (state != QdmaQueueState.Started)
                {
                    StartQueue(index, flag);
                    started |= flag;
                }
            }
        }
        catch
        {
            if (started != QdmaDirections.None) TryStop(index, started);
            if (added != QdmaDirections.None) TryDelete(index, added);
            throw;
        }
        return new QdmaQueue(this, Conn, index, directions, started, added);
    }

    internal void TryStop(int index, QdmaDirections dirs)
    {
        try { StopQueue(index, dirs); } catch (QdmaDriverException) { }
    }

    internal void TryDelete(int index, QdmaDirections dirs)
    {
        try { DeleteQueue(index, dirs); } catch (QdmaDriverException) { }
    }

    internal static QdmaDirections Flag(QdmaDirection d) => d == QdmaDirection.H2C ? QdmaDirections.H2C : QdmaDirections.C2H;

    private static AqDirectionMask Mask(QdmaDirections d)
    {
        if (d == QdmaDirections.None) throw new ArgumentException("No queue direction given.", nameof(d));
        return (AqDirectionMask)(uint)d;
    }
}
