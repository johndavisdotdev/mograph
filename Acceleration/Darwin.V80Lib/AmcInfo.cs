using System.Runtime.Versioning;
using System.Text;

using Darwin.V80Lib.Native;

namespace Darwin.V80Lib;

/// <summary>AMC firmware version.</summary>
public readonly record struct AmcVersion(int Major, int Minor, int Patch)
{
    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>
/// State of the Alveo Management Controller (AMC), read from its shared
/// memory window in PF0 BAR0, as the AMI VFIO backend does
/// (sw/AMI/api/vfio-driver: ami_amc_shared_mem.h, gcq_userspace.c).
/// Read-only: no commands are sent to the AMC.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed record AmcInfo
{
    public const ulong SharedMemOffset = 0x1000;    // AMC_SHARED_MEM_OFFSET
    public const uint Magic = 0x564D_5230;          // "VMR0"
    public const uint StatusReady = 0x0101_0101;    // AMC_STATUS_READY

    private const int LogEntrySize = 96;            // AMC_LOG_ENTRY_SIZE
    private const int LogMaxRecords = 50;           // AMC_LOG_MAX_RECS

    // struct amc_shared_mem field offsets
    private const ulong OffStatusOff = 12, OffUuidOff = 20, OffUuidLen = 24, OffLogIndex = 28, OffLogBufOff = 32;

    public static readonly AmcInfo NotPresent = new();

    /// <summary>The shared memory window carries the AMC magic.</summary>
    public bool Present { get; init; }

    /// <summary>AMC reports READY.</summary>
    public bool Ready { get; init; }

    public uint Status { get; init; }

    /// <summary>Logic UUID of the loaded PDI (32 hex digits), as ami_tool shows it.</summary>
    public string? LogicUuid { get; init; }

    /// <summary>AMC version from its latest boot banner in the log ring; null if it has scrolled out.</summary>
    public AmcVersion? Version { get; init; }

    public string State => !Present ? "not detected" : Ready ? "READY" : $"0x{Status:x8}";

    /// <summary>Reads the AMC window through BAR <paramref name="bar"/> (BAR0 of PF0).</summary>
    public static AmcInfo Read(QdmaDriverConnection conn, int bar = 0)
    {
        uint? Rd(ulong off)
        {
            try { return conn.ReadRegister(bar, SharedMemOffset + off); }
            catch (QdmaDriverException) { return null; }
        }

        if (Rd(0) != Magic) return NotPresent;

        uint status = Rd(Rd(OffStatusOff) ?? 0) ?? 0;
        return new AmcInfo
        {
            Present = true,
            Status = status,
            Ready = status == StatusReady,
            LogicUuid = ReadUuid(Rd),
            Version = ReadVersionFromLog(Rd),
        };
    }

    private static string? ReadUuid(Func<ulong, uint?> rd)
    {
        if (rd(OffUuidOff) is not { } off || rd(OffUuidLen) != 16) return null;
        Span<byte> b = stackalloc byte[16];
        for (int w = 0; w < 4; w++)
        {
            if (rd(off + (ulong)(w * 4)) is not { } v) return null;
            BitConverter.TryWriteBytes(b[(w * 4)..], v);   // little endian, as in BAR memory
        }
        return FormatUuid(b);
    }

    /// <summary>
    /// ami_format_logic_uuid(): a 32-bit parentUniqueId in the first four bytes
    /// is shown right-aligned; otherwise all 16 bytes in order.
    /// </summary>
    public static string FormatUuid(ReadOnlySpan<byte> b)
    {
        if (b[4..].IndexOfAnyExcept((byte)0) < 0 && b[..4].IndexOfAnyExcept((byte)0) >= 0)
            return BitConverter.ToUInt32(b).ToString("x32");
        return Convert.ToHexStringLower(b);
    }

    /// <summary>
    /// gcq_userspace_get_amc_version_from_log(): newest to oldest, find "AMC"
    /// followed by an optional separator and major.minor.patch. Unlike AMI,
    /// this also scans the wrapped part of the ring.
    /// </summary>
    private static AmcVersion? ReadVersionFromLog(Func<ulong, uint?> rd)
    {
        if (rd(OffLogIndex) is not { } index || rd(OffLogBufOff) is not { } bufOff) return null;
        if (index > LogMaxRecords || bufOff == 0) return null;

        Span<byte> rec = stackalloc byte[LogEntrySize];
        for (int k = 0; k < LogMaxRecords; k++)
        {
            int i = ((int)index - 1 - k + 2 * LogMaxRecords) % LogMaxRecords;
            ulong recOff = bufOff + (ulong)(i * LogEntrySize);
            for (int w = 0; w < LogEntrySize / 4; w++)
            {
                uint v = rd(recOff + (ulong)(w * 4)) ?? 0;
                BitConverter.TryWriteBytes(rec[(w * 4)..], v);
            }
            int nul = rec.IndexOf((byte)0);
            string msg = Encoding.ASCII.GetString(nul < 0 ? rec : rec[..nul]);
            if (ParseVersion(msg) is { } ver) return ver;
        }
        return null;
    }

    internal static AmcVersion? ParseVersion(string msg)
    {
        for (int p = msg.IndexOf("amc", StringComparison.OrdinalIgnoreCase); p >= 0;
             p = msg.IndexOf("amc", p + 1, StringComparison.OrdinalIgnoreCase))
        {
            int s = p + 3;
            while (s < msg.Length && msg[s] is ' ' or ':' or 'v' or 'V') s++;
            int e = s;
            while (e < msg.Length && (char.IsAsciiDigit(msg[e]) || msg[e] == '.')) e++;
            string[] parts = msg[s..e].Split('.');
            if (parts.Length >= 3
                && int.TryParse(parts[0], out int a) && a < 100
                && int.TryParse(parts[1], out int b) && b < 100
                && int.TryParse(parts[2], out int c) && c < 100)
                return new AmcVersion(a, b, c);
        }
        return null;
    }
}
