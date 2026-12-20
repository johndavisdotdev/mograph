namespace Darwin.V80Lib;

/// <summary>A PCIe link speed and width, decoded from Link Status or Link Capabilities.</summary>
public readonly record struct PcieLink(int SpeedCode, int Width)
{
    /// <summary>From the Link Status register (current speed and negotiated width).</summary>
    public static PcieLink FromStatus(ushort linkStatus) => new(linkStatus & 0xF, (linkStatus >> 4) & 0x3F);

    /// <summary>From the low 16 bits of Link Capabilities (maximum speed and width).</summary>
    public static PcieLink FromCapabilities(ushort linkCap) => new(linkCap & 0xF, (linkCap >> 4) & 0x3F);

    public bool IsUp => SpeedCode > 0 && Width > 0;

    /// <summary>PCIe generation: 1 (2.5 GT/s) to 6 (64 GT/s).</summary>
    public int Generation => SpeedCode;

    public double GigaTransfersPerSecond => SpeedCode switch
    {
        1 => 2.5, 2 => 5, 3 => 8, 4 => 16, 5 => 32, 6 => 64, _ => 0,
    };

    /// <summary>Line encoding efficiency: 8b/10b, 128b/130b, or FLIT mode.</summary>
    private double Encoding => SpeedCode switch
    {
        1 or 2 => 8.0 / 10.0,
        3 or 4 or 5 => 128.0 / 130.0,
        6 => 242.0 / 256.0,
        _ => 0,
    };

    /// <summary>Raw per-direction bandwidth after line encoding, in GB/s (before protocol overhead).</summary>
    public double GigabytesPerSecond => GigaTransfersPerSecond * Encoding * Width / 8.0;

    public override string ToString() =>
        IsUp ? $"PCIe Gen{Generation} x{Width} ({GigaTransfersPerSecond:0.#} GT/s, {GigabytesPerSecond:0.00} GB/s)" : "down";
}
