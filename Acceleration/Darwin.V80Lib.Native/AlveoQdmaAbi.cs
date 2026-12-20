using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Darwin.V80Lib.Native;

// Mirror of macos/Alveo v80 QDMA MacOS Driver/AlveoQDMAShared.h (ABI 1).
// The header uses #pragma pack(4); every struct here uses Pack = 4 and must
// keep the exact sizes checked by AlveoQdmaAbi.ValidateLayout().

/// <summary>Constants of the driver's user client ABI.</summary>
public static class AlveoQdmaAbi
{
    public const uint Version = 1;                         // kAQABIVersion

    public const string PropDeviceName = "QDMADeviceName";   // kAQPropDeviceName
    public const string PropAbiVersion = "QDMAABIVersion";   // kAQPropABIVersion
    public const string PropProductName = "QDMAProductName"; // kAQPropProductName (driver build 4+)
    public const string ServiceClassName = "Alveo_v80_QDMA_MacOS_Driver";

    public const int MaxBars = 6;                          // AQ_MAX_BARS
    public const int TextMax = 64 * 1024;                  // AQ_TEXT_MAX
    public const int InlineTransferMax = 4096;             // AQ_INLINE_XFER_MAX

    /// <summary>Native sizes (sizeof) from the C header, for layout checks.</summary>
    public const int SizeOfBarInfo = 16, SizeOfDeviceInfo = 316, SizeOfQueueConf = 24, SizeOfQueueInfo = 84;

    /// <summary>Throws if a managed struct does not have its native size.</summary>
    public static void ValidateLayout()
    {
        Check<AqBarInfo>(SizeOfBarInfo);
        Check<AqDeviceInfo>(SizeOfDeviceInfo);
        Check<AqQueueConf>(SizeOfQueueConf);
        Check<AqQueueInfo>(SizeOfQueueInfo);

        static void Check<T>(int expected) where T : unmanaged
        {
            int actual = Unsafe.SizeOf<T>();
            if (actual != expected)
                throw new InvalidOperationException($"{typeof(T).Name} is {actual} bytes; native is {expected}.");
        }
    }

    internal static string CString(ReadOnlySpan<byte> bytes)
    {
        int n = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(n < 0 ? bytes : bytes[..n]);
    }
}

/// <summary>External method selectors (IOConnectCallMethod).</summary>
public enum AqSelector : uint
{
    GetDeviceInfo = 0,  // out struct aq_device_info
    RegRead = 1,        // in [bar, offset] out [value]
    RegWrite = 2,       // in [bar, offset, value]
    CfgRead = 3,        // in [offset, width] out [value]
    CfgWrite = 4,       // in [offset, width, value]
    DevConfig = 5,      // in [qmax, qbase (-1 = auto)]
    QueueAdd = 6,       // in struct aq_queue_conf
    QueueStart = 7,     // in [qidx, dir_mask]
    QueueStop = 8,      // in [qidx, dir_mask]
    QueueDel = 9,       // in [qidx, dir_mask]
    QueueList = 10,     // out struct aq_queue_info[], out [bytes]
    QueueDump = 11,     // in [qidx, dir] out text, out [bytes]
    RegDump = 12,       // out text, out [bytes]
    Xfer = 13,          // in [qidx, dir, ep_addr, timeout_ms] + struct in/out, out [bytes_done]
}

/// <summary>AQ_DIR_*: a single transfer direction.</summary>
public enum AqDirection : uint
{
    H2C = 0,
    C2H = 1,
}

/// <summary>AQ_DIR_MASK_*: directions for queue add/start/stop/delete.</summary>
[Flags]
public enum AqDirectionMask : uint
{
    None = 0,
    H2C = 1u << 0,
    C2H = 1u << 1,
    Bidirectional = H2C | C2H,
}

/// <summary>AQ_MODE_*.</summary>
public enum AqMode : uint
{
    MemoryMapped = 0,
    Streaming = 1,   // reserved: not implemented by the driver
}

/// <summary>AQ_QSTATE_*.</summary>
public enum AqQueueState : byte
{
    None = 0,
    Added = 1,
    Started = 2,
}

[InlineArray(16)] public struct AqChar16 { private byte _e; }
[InlineArray(32)] public struct AqChar32 { private byte _e; }
[InlineArray(AlveoQdmaAbi.MaxBars)] public struct AqBarArray { private AqBarInfo _e; }
[InlineArray(16)] public struct AqUInt32x16 { private uint _e; }
[InlineArray(2)] public struct AqUInt32x2 { private uint _e; }
[InlineArray(2)] public struct AqUInt64x2 { private ulong _e; }
[InlineArray(2)] public struct AqStatex2 { private AqQueueState _e; }

/// <summary>struct aq_bar_info (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AqBarInfo
{
    public ulong Size;        // 0 = BAR not implemented
    public byte Type;         // kPCIBARType*
    public byte MemIndex;     // DriverKit memory index
    private ushort _rsvd0;
    private uint _rsvd1;
}

/// <summary>struct aq_device_info (316 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AqDeviceInfo
{
    public uint AbiVersion;
    public ushort VendorId;
    public ushort DeviceId;
    public ushort SubsystemVendorId;
    public ushort SubsystemId;
    public byte Revision;
    public byte Bus;
    public byte Device;
    public byte Function;
    public AqChar16 NameBytes;         // qdma<bbddf>
    public AqBarArray Bars;
    public ushort LinkStatus;          // PCIe Link Status register
    public ushort LinkCapSpeedWidth;   // low 16 bits of Link Capabilities
    public byte QdmaPresent;
    public byte ConfigBar;
    public sbyte UserBar;              // -1 if none
    public sbyte BypassBar;            // -1 if none
    public byte IpType;                // enum qdma_ip_type
    public byte DeviceType;            // enum qdma_device_type
    public byte VivadoRelease;         // enum qdma_vivado_release_id
    public byte IsMasterPf;
    public byte MmEnabled;
    public byte StEnabled;
    public byte MmChannelMax;
    public byte NumPfs;
    public ushort FunctionId;
    public ushort HwNumQueues;         // queues supported by the IP
    public ushort QueueMax;            // queues assigned to this function
    public ushort QueueBase;
    public byte Initialized;
    private byte _rsvd0, _rsvd1, _rsvd2;
    public AqChar32 IpStringBytes;
    public AqChar32 DeviceStringBytes;
    public AqChar32 VersionStringBytes;
    public AqUInt32x16 RingSizes;      // global ring size CSRs (entries incl. status slot)

    public readonly string Name => AlveoQdmaAbi.CString(NameBytes);
    public readonly string IpString => AlveoQdmaAbi.CString(IpStringBytes);
    public readonly string DeviceString => AlveoQdmaAbi.CString(DeviceStringBytes);
    public readonly string VersionString => AlveoQdmaAbi.CString(VersionStringBytes);
}

/// <summary>struct aq_queue_conf (24 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AqQueueConf
{
    public uint QueueIndex;      // relative to this function's qbase
    public AqMode Mode;
    public AqDirectionMask Directions;
    public uint RingSizeIndex;   // 0..15, index into the global ring size CSRs
    public uint Aperture;        // keyhole aperture in bytes; 0 = none
    public uint MmChannel;
}

/// <summary>struct aq_queue_info (84 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AqQueueInfo
{
    public uint QueueIndex;
    public uint HwQueueId;
    public AqMode Mode;
    public uint RingEntries;     // usable descriptors
    public AqStatex2 State;      // [H2C, C2H]
    private ushort _rsvd;
    public AqUInt32x2 Pidx;
    public AqUInt32x2 Cidx;
    public AqUInt64x2 Bytes;     // since add
    public AqUInt64x2 Requests;
    public AqUInt64x2 Errors;
}
