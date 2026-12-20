using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>The QDMA IP on one PCIe function, as probed by the driver.</summary>
public sealed record QdmaInfo
{
    public bool Present { get; init; }

    /// <summary>IP family, e.g. "CPM5 QDMA" or "EQDMA Soft IP".</summary>
    public string IpType { get; init; } = "";

    /// <summary>Device family string reported by the IP.</summary>
    public string DeviceType { get; init; } = "";

    /// <summary>QDMA IP version (Vivado release) string.</summary>
    public string Version { get; init; } = "";

    /// <summary>Queues the IP supports in total.</summary>
    public int HardwareQueueCount { get; init; }

    /// <summary>Queues assigned to this function (qmax).</summary>
    public int QueueCount { get; init; }

    /// <summary>First hardware queue of this function (qbase).</summary>
    public int QueueBase { get; init; }

    public int FunctionId { get; init; }
    public int PhysicalFunctionCount { get; init; }
    public bool IsMasterPf { get; init; }
    public bool MemoryMappedEnabled { get; init; }
    public bool StreamingEnabled { get; init; }
    public int MemoryMappedChannels { get; init; }
    public int ConfigBar { get; init; }

    /// <summary>AXI-Lite master BAR, or null.</summary>
    public int? UserBar { get; init; }

    /// <summary>AXI bridge master BAR, or null.</summary>
    public int? BypassBar { get; init; }

    /// <summary>Descriptor ring sizes (usable entries) selectable by ring size index 0..15.</summary>
    public IReadOnlyList<int> RingSizes { get; init; } = [];

    public bool Initialized { get; init; }

    internal static QdmaInfo From(in AqDeviceInfo i)
    {
        if (i.QdmaPresent == 0) return new QdmaInfo();
        var rings = new int[16];
        for (int k = 0; k < 16; k++) rings[k] = i.RingSizes[k] > 0 ? (int)i.RingSizes[k] - 1 : 0;
        return new QdmaInfo
        {
            Present = true,
            IpType = i.IpString,
            DeviceType = i.DeviceString,
            Version = i.VersionString,
            HardwareQueueCount = i.HwNumQueues,
            QueueCount = i.QueueMax,
            QueueBase = i.QueueBase,
            FunctionId = i.FunctionId,
            PhysicalFunctionCount = i.NumPfs,
            IsMasterPf = i.IsMasterPf != 0,
            MemoryMappedEnabled = i.MmEnabled != 0,
            StreamingEnabled = i.StEnabled != 0,
            MemoryMappedChannels = i.MmChannelMax,
            ConfigBar = i.ConfigBar,
            UserBar = i.UserBar >= 0 ? i.UserBar : null,
            BypassBar = i.BypassBar >= 0 ? i.BypassBar : null,
            RingSizes = rings,
            Initialized = i.Initialized != 0,
        };
    }
}
