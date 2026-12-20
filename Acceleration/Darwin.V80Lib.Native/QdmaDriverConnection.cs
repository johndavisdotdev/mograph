using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

using Darwin.V80Lib.Native.Interop;

namespace Darwin.V80Lib.Native;

/// <summary>
/// An open user client connection to one function of the QDMA driver: a typed
/// wrapper over each external method selector. Thread-safe: the driver
/// serializes control calls and each queue's transfers.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe class QdmaDriverConnection : IDisposable
{
    /// <summary>Output buffer size for text and list selectors.</summary>
    private const int LargeOutput = AlveoQdmaAbi.TextMax * 4;

    private readonly IOConnectHandle _connect;

    internal QdmaDriverConnection(IOConnectHandle connect, string name)
    {
        _connect = connect;
        Name = name;
    }

    public string Name { get; }

    // ── Device ────────────────────────────────────────────────────────────

    public AqDeviceInfo GetDeviceInfo()
    {
        AqDeviceInfo info = default;
        nuint len = (nuint)sizeof(AqDeviceInfo);
        Call(AqSelector.GetDeviceInfo, [], null, 0, [], &info, &len, "get device info");
        return info;
    }

    public uint ReadRegister(int bar, ulong offset)
    {
        Span<ulong> o = stackalloc ulong[1];
        Call(AqSelector.RegRead, [(ulong)bar, offset], null, 0, o, null, null, $"reg read bar {bar} 0x{offset:x}");
        return (uint)o[0];
    }

    public void WriteRegister(int bar, ulong offset, uint value) =>
        Call(AqSelector.RegWrite, [(ulong)bar, offset, value], null, 0, [], null, null,
             $"reg write bar {bar} 0x{offset:x}");

    /// <summary>PCI configuration space read; <paramref name="width"/> is 1, 2 or 4 bytes.</summary>
    public uint ReadConfig(uint offset, int width = 4)
    {
        Span<ulong> o = stackalloc ulong[1];
        Call(AqSelector.CfgRead, [offset, (ulong)width], null, 0, o, null, null, $"config read 0x{offset:x}");
        return (uint)o[0];
    }

    public void WriteConfig(uint offset, uint value, int width = 4) =>
        Call(AqSelector.CfgWrite, [offset, (ulong)width, value], null, 0, [], null, null,
             $"config write 0x{offset:x}");

    /// <summary>Assigns queues to this function (FMAP). Fails with IOReturnBusy while queues exist.</summary>
    public void ConfigureDevice(int qmax, int? qbase = null) =>
        Call(AqSelector.DevConfig, [(ulong)qmax, qbase is { } b ? (ulong)b : ulong.MaxValue], null, 0, [], null, null,
             "dev config");

    // ── Queues ────────────────────────────────────────────────────────────

    public void AddQueue(in AqQueueConf conf)
    {
        AqQueueConf c = conf;
        Call(AqSelector.QueueAdd, [], &c, (nuint)sizeof(AqQueueConf), [], null, null, $"queue add {conf.QueueIndex}");
    }

    public void StartQueue(uint index, AqDirectionMask dirs) =>
        Call(AqSelector.QueueStart, [index, (ulong)dirs], null, 0, [], null, null, $"queue start {index}");

    public void StopQueue(uint index, AqDirectionMask dirs) =>
        Call(AqSelector.QueueStop, [index, (ulong)dirs], null, 0, [], null, null, $"queue stop {index}");

    public void DeleteQueue(uint index, AqDirectionMask dirs) =>
        Call(AqSelector.QueueDel, [index, (ulong)dirs], null, 0, [], null, null, $"queue delete {index}");

    public AqQueueInfo[] ListQueues()
    {
        byte* buf = (byte*)NativeMemory.AlignedAlloc(LargeOutput, 16);
        try
        {
            nuint len = LargeOutput;
            Span<ulong> o = stackalloc ulong[1];
            Call(AqSelector.QueueList, [], null, 0, o, buf, &len, "queue list");
            int count = (int)Math.Min(o[0], LargeOutput) / sizeof(AqQueueInfo);
            return new ReadOnlySpan<AqQueueInfo>(buf, count).ToArray();
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
        }
    }

    public string DumpQueue(uint index, AqDirection dir) =>
        Text(AqSelector.QueueDump, [index, (ulong)dir], $"queue dump {index}");

    public string DumpRegisters() => Text(AqSelector.RegDump, [], "reg dump");

    // ── Data path ─────────────────────────────────────────────────────────

    /// <summary>
    /// Host to card: one synchronous MM transfer of <paramref name="data"/> to
    /// <paramref name="cardAddress"/>. Buffers over 4 KiB are DMA'd in place
    /// (zero copy); page-aligned buffers (<see cref="DmaBuffer"/>) use the
    /// fewest DMA segments. Returns bytes transferred.
    /// </summary>
    public ulong WriteToCard(uint queue, ulong cardAddress, ReadOnlySpan<byte> data, uint timeoutMs = 10_000)
    {
        Span<ulong> o = stackalloc ulong[1];
        fixed (byte* p = data)
        {
            Call(AqSelector.Xfer, [queue, (ulong)AqDirection.H2C, cardAddress, timeoutMs],
                 p, (nuint)data.Length, o, null, null, $"{Name} queue {queue} H2C @0x{cardAddress:x}");
        }
        return o[0];
    }

    /// <summary>Card to host: fills <paramref name="buffer"/> from <paramref name="cardAddress"/>. Returns bytes transferred.</summary>
    public ulong ReadFromCard(uint queue, ulong cardAddress, Span<byte> buffer, uint timeoutMs = 10_000)
    {
        Span<ulong> o = stackalloc ulong[1];
        fixed (byte* p = buffer)
        {
            nuint len = (nuint)buffer.Length;
            Call(AqSelector.Xfer, [queue, (ulong)AqDirection.C2H, cardAddress, timeoutMs],
                 null, 0, o, p, &len, $"{Name} queue {queue} C2H @0x{cardAddress:x}");
        }
        return o[0];
    }

    // ── Plumbing ──────────────────────────────────────────────────────────

    private string Text(AqSelector sel, ReadOnlySpan<ulong> input, string what)
    {
        byte* buf = (byte*)NativeMemory.AlignedAlloc(LargeOutput, 16);
        try
        {
            nuint len = LargeOutput;
            Span<ulong> o = stackalloc ulong[1];
            Call(sel, input, null, 0, o, buf, &len, what);
            int n = (int)Math.Min(o[0], LargeOutput);
            return Encoding.UTF8.GetString(buf, n);
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
        }
    }

    private void Call(AqSelector selector, ReadOnlySpan<ulong> input,
                      void* inStruct, nuint inStructLen,
                      Span<ulong> output,
                      void* outStruct, nuint* outStructLen,
                      string what)
    {
        bool added = false;
        try
        {
            _connect.DangerousAddRef(ref added);
            uint outCount = (uint)output.Length;
            int kr;
            fixed (ulong* pIn = input)
            fixed (ulong* pOut = output)
            {
                kr = IOKit.IOConnectCallMethod(
                    _connect.Value, (uint)selector,
                    pIn, (uint)input.Length,
                    inStruct, inStructLen,
                    output.IsEmpty ? null : pOut, output.IsEmpty ? null : &outCount,
                    outStruct, outStructLen);
            }
            QdmaDriverException.ThrowIfFailed(kr, what);
        }
        finally
        {
            if (added) _connect.DangerousRelease();
        }
    }

    public void Dispose() => _connect.Dispose();
}
