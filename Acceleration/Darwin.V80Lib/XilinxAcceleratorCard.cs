using System.Runtime.Versioning;

using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>
/// A physical AMD/Xilinx accelerator card (e.g. Alveo V80) bound to the macOS
/// QDMA driver. Groups the card's PCIe functions: management data (AMC, loaded
/// PDI) comes from PF0, DMA from the function that carries the QDMA IP.
/// </summary>
/// <example>
/// <code>
/// foreach (var card in XilinxAcceleratorCard.Enumerate())
///     Console.WriteLine($"{card.DeviceName}: {card.Uplink}, PDI {card.LoadedPdi}");
/// </code>
/// </example>
[SupportedOSPlatform("macos")]
public sealed class XilinxAcceleratorCard : IDisposable
{
    private static readonly Dictionary<ushort, string> s_modelNames = new()
    {
        [0x50B4] = "AMD Alveo V80", [0x50B5] = "AMD Alveo V80",
        [0x50BC] = "AMD Alveo V80P", [0x50BD] = "AMD Alveo V80P",
    };

    private XilinxAcceleratorCard(IReadOnlyList<XilinxPcieFunction> functions)
    {
        Functions = functions;
        Refresh();
    }

    /// <summary>The card's PCIe functions, PF0 first.</summary>
    public IReadOnlyList<XilinxPcieFunction> Functions { get; }

    /// <summary>The lowest-numbered function (PF0 on a V80).</summary>
    public XilinxPcieFunction PrimaryFunction => Functions[0];

    /// <summary>The function used for DMA: the first with QDMA present, else PF0.</summary>
    public XilinxPcieFunction QdmaFunction => Functions.FirstOrDefault(f => f.Qdma.Present) ?? PrimaryFunction;

    /// <summary>Display name: the driver's configured product name, else the model.</summary>
    public string DeviceName =>
        PrimaryFunction.ProductName ?? s_modelNames.GetValueOrDefault(PrimaryFunction.DeviceId, $"Xilinx {PrimaryFunction.DeviceId:x4}");

    /// <summary>Card model from the PCI device ID, e.g. "AMD Alveo V80".</summary>
    public string Model => s_modelNames.GetValueOrDefault(PrimaryFunction.DeviceId, $"Xilinx {PrimaryFunction.DeviceId:x4}");

    /// <summary>Linux-style name of PF0, e.g. qdma08000.</summary>
    public string Name => PrimaryFunction.Name;

    /// <summary>PCI bus and device of the card.</summary>
    public PciAddress Address => PrimaryFunction.Address;

    /// <summary>Negotiated PCIe link to the host.</summary>
    public PcieLink Uplink => PrimaryFunction.Uplink;

    /// <summary>The card's maximum PCIe link.</summary>
    public PcieLink CardCapability => PrimaryFunction.Capability;

    /// <summary>Per-direction link bandwidth after line encoding, GB/s.</summary>
    public double LinkBandwidthGBps => Uplink.GigabytesPerSecond;

    /// <summary>True when the link runs below the card's maximum speed or width.</summary>
    /// <remarks>Behind Thunderbolt this is expected: the tunnel, not the card, limits the link.</remarks>
    public bool IsLinkDegraded => Uplink.SpeedCode < CardCapability.SpeedCode || Uplink.Width < CardCapability.Width;

    /// <summary>AMC state, version and loaded PDI (from PF0 BAR0).</summary>
    public AmcInfo Management { get; private set; } = AmcInfo.NotPresent;

    /// <summary>Management controller (AMC) firmware version, if it could be read.</summary>
    public AmcVersion? ManagementVersion => Management.Version;

    /// <summary>Logic UUID of the loaded PDI.</summary>
    public string? LoadedPdi => Management.LogicUuid;

    /// <summary>QDMA IP of the DMA function.</summary>
    public QdmaInfo Qdma => QdmaFunction.Qdma;

    /// <summary>QDMA IP version string.</summary>
    public string? QdmaVersion => Qdma.Present ? Qdma.Version : null;

    /// <summary>Queues assigned to the DMA function (qmax).</summary>
    public int QdmaQueueCount => Qdma.QueueCount;

    /// <summary>Queue manager of the DMA function.</summary>
    public QdmaQueueManager Queues => QdmaFunction.Queues;

    /// <summary>
    /// Finds every card bound to the driver. Each returned card holds open
    /// driver connections: dispose the cards when done.
    /// </summary>
    public static IReadOnlyList<XilinxAcceleratorCard> Enumerate()
    {
        AlveoQdmaAbi.ValidateLayout();

        var functions = new List<XilinxPcieFunction>();
        foreach (QdmaDriverService svc in QdmaDriverService.Enumerate())
        {
            try
            {
                functions.Add(new XilinxPcieFunction(svc));
            }
            catch
            {
                svc.Dispose();
                foreach (var f in functions) f.Dispose();
                throw;
            }
        }

        return functions
            .GroupBy(f => (f.Address.Bus, f.Address.Device))
            .OrderBy(g => g.Key)
            .Select(g => new XilinxAcceleratorCard(g.OrderBy(f => f.Address.Function).ToList()))
            .ToList();
    }

    /// <summary>
    /// Finds a card by function name or address: "qdma08000", "08000",
    /// "08:00.0" or "0000:08:00.0" (any function of the card). Disposes the
    /// cards that do not match.
    /// </summary>
    public static XilinxAcceleratorCard? Find(string spec)
    {
        string want = NormalizeName(spec);
        XilinxAcceleratorCard? hit = null;
        foreach (var card in Enumerate())
        {
            if (hit is null && card.Functions.Any(f => f.Name == want)) hit = card;
            else card.Dispose();
        }
        return hit;
    }

    /// <summary>Normalizes the dma-ctl device spellings to qdma&lt;bb&gt;&lt;dd&gt;&lt;f&gt;.</summary>
    public static string NormalizeName(string spec)
    {
        string s = spec.Trim().ToLowerInvariant();
        if (s.StartsWith("/dev/")) s = s[5..];
        if (s.IndexOf('-') is var dash and > 0) s = s[..dash];          // qdma08000-MM-0
        if (s.StartsWith("qdma")) return s;
        string[] parts = s.Split(':', '.');
        if (parts.Length >= 3
            && int.TryParse(parts[^3], System.Globalization.NumberStyles.HexNumber, null, out int b)
            && int.TryParse(parts[^2], System.Globalization.NumberStyles.HexNumber, null, out int d)
            && int.TryParse(parts[^1], System.Globalization.NumberStyles.HexNumber, null, out int f))
            return $"qdma{b:x2}{d:x2}{f:x}";
        return "qdma" + s;
    }

    /// <summary>Re-reads link, QDMA and AMC information.</summary>
    public void Refresh()
    {
        foreach (var f in Functions) f.Refresh();
        Management = PrimaryFunction.Address.Function == 0
            ? AmcInfo.Read(PrimaryFunction.Connection)
            : AmcInfo.NotPresent;
    }

    public void Dispose()
    {
        foreach (var f in Functions) f.Dispose();
    }

    public override string ToString() => $"{DeviceName} ({Name}, {Uplink})";
}
