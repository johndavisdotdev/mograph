using System.Runtime.Versioning;

using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>PCI bus/device/function address.</summary>
public readonly record struct PciAddress(int Bus, int Device, int Function)
{
    public override string ToString() => $"{Bus:x2}:{Device:x2}.{Function:x}";
}

/// <summary>A BAR of a PCIe function.</summary>
public readonly record struct PciBar(int Index, ulong Size, int Type);

/// <summary>
/// One PCIe physical function of a card that is bound to the QDMA driver.
/// Holds an open driver connection until disposed.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class XilinxPcieFunction : IDisposable
{
    private readonly QdmaDriverService _service;
    private QdmaQueueManager? _queues;

    internal XilinxPcieFunction(QdmaDriverService service)
    {
        _service = service;
        Connection = service.Open();
        Refresh();
    }

    /// <summary>Linux-style name, qdma&lt;bb&gt;&lt;dd&gt;&lt;f&gt; (e.g. qdma08000).</summary>
    public string Name => _service.Name;

    /// <summary>Display name configured in the driver, if any.</summary>
    public string? ProductName => _service.ProductName;

    public PciAddress Address { get; private set; }
    public ushort VendorId { get; private set; }
    public ushort DeviceId { get; private set; }
    public ushort SubsystemVendorId { get; private set; }
    public ushort SubsystemId { get; private set; }
    public byte Revision { get; private set; }

    /// <summary>Negotiated link (current speed and width).</summary>
    public PcieLink Uplink { get; private set; }

    /// <summary>The function's maximum link speed and width.</summary>
    public PcieLink Capability { get; private set; }

    public IReadOnlyList<PciBar> Bars { get; private set; } = [];

    public QdmaInfo Qdma { get; private set; } = new();

    /// <summary>Low-level driver connection (register, config and raw queue access).</summary>
    public QdmaDriverConnection Connection { get; }

    /// <summary>Queue management for this function (dma-ctl equivalent).</summary>
    public QdmaQueueManager Queues => _queues ??= new QdmaQueueManager(this);

    /// <summary>Re-reads device information from the driver.</summary>
    public void Refresh()
    {
        AqDeviceInfo i = Connection.GetDeviceInfo();
        Address = new PciAddress(i.Bus, i.Device, i.Function);
        VendorId = i.VendorId;
        DeviceId = i.DeviceId;
        SubsystemVendorId = i.SubsystemVendorId;
        SubsystemId = i.SubsystemId;
        Revision = i.Revision;
        Uplink = PcieLink.FromStatus(i.LinkStatus);
        Capability = PcieLink.FromCapabilities(i.LinkCapSpeedWidth);
        var bars = new List<PciBar>();
        for (int b = 0; b < AlveoQdmaAbi.MaxBars; b++)
            if (i.Bars[b].Size > 0) bars.Add(new PciBar(b, i.Bars[b].Size, i.Bars[b].Type));
        Bars = bars;
        Qdma = QdmaInfo.From(i);
    }

    public void Dispose()
    {
        Connection.Dispose();
        _service.Dispose();
    }

    public override string ToString() => $"{Name} [{VendorId:x4}:{DeviceId:x4}] {Address}";
}
