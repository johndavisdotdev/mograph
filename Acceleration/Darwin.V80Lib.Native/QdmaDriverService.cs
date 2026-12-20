using System.Runtime.Versioning;

using Darwin.V80Lib.Native.Interop;

namespace Darwin.V80Lib.Native;

/// <summary>
/// One PCIe function bound to the Alveo V80 QDMA DriverKit extension, as found
/// in the I/O Registry. Owns a reference to the registry entry.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class QdmaDriverService : IDisposable
{
    private readonly IOObjectHandle _service;

    private QdmaDriverService(IOObjectHandle service, string name)
    {
        _service = service;
        Name = name;
        ProductName = ReadString(AlveoQdmaAbi.PropProductName);
        AbiVersion = (uint)(ReadInt64(AlveoQdmaAbi.PropAbiVersion) ?? 0);
        IOKit.IORegistryEntryGetRegistryEntryID(service.Value, out ulong id);
        RegistryEntryId = id;
    }

    /// <summary>Linux-style device name, qdma&lt;bb&gt;&lt;dd&gt;&lt;f&gt; (e.g. qdma08000).</summary>
    public string Name { get; }

    /// <summary>Display name configured in the driver (AlveoProductName), or null for older drivers.</summary>
    public string? ProductName { get; }

    /// <summary>ABI version the driver implements (<see cref="AlveoQdmaAbi.Version"/>).</summary>
    public uint AbiVersion { get; }

    /// <summary>I/O Registry entry ID (stable while the device stays attached).</summary>
    public ulong RegistryEntryId { get; }

    /// <summary>Every function bound to the driver, sorted by <see cref="Name"/>.</summary>
    public static IReadOnlyList<QdmaDriverService> Enumerate()
    {
        // Dexts register as IOUserService; filter on the property the driver publishes.
        nint matching = IOKit.IOServiceMatching("IOUserService");
        if (matching == 0) return [];

        int kr = IOKit.IOServiceGetMatchingServices(IOKit.MainPortDefault, matching, out uint iterator);
        QdmaDriverException.ThrowIfFailed(kr, "IOServiceGetMatchingServices");

        var found = new List<QdmaDriverService>();
        using var iter = new IOObjectHandle(iterator);
        uint obj;
        while ((obj = IOKit.IOIteratorNext(iter.Value)) != 0)
        {
            var handle = new IOObjectHandle(obj);
            string? name = ReadString(handle, AlveoQdmaAbi.PropDeviceName);
            if (name is null)
            {
                handle.Dispose();
                continue;
            }
            found.Add(new QdmaDriverService(handle, name));
        }
        found.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return found;
    }

    /// <summary>Opens a user client connection to this function.</summary>
    public QdmaDriverConnection Open()
    {
        bool added = false;
        try
        {
            _service.DangerousAddRef(ref added);
            int kr = IOKit.IOServiceOpen(_service.Value, Mach.TaskSelf, 0, out uint connect);
            QdmaDriverException.ThrowIfFailed(kr, $"IOServiceOpen({Name})");
            return new QdmaDriverConnection(new IOConnectHandle(connect), Name);
        }
        finally
        {
            if (added) _service.DangerousRelease();
        }
    }

    public string? ReadString(string key) => ReadString(_service, key);

    public long? ReadInt64(string key)
    {
        using var value = CopyProperty(_service, key);
        return value is null ? null : CoreFoundation.ToInt64(value.Value);
    }

    private static string? ReadString(IOObjectHandle entry, string key)
    {
        using var value = CopyProperty(entry, key);
        return value is null ? null : CoreFoundation.ToManagedString(value.Value);
    }

    private static CFTypeHandle? CopyProperty(IOObjectHandle entry, string key)
    {
        using var cfKey = CoreFoundation.CreateString(key);
        nint cf = IOKit.IORegistryEntryCreateCFProperty(entry.Value, cfKey.Value, 0, 0);
        GC.KeepAlive(entry);
        return cf == 0 ? null : new CFTypeHandle(cf);
    }

    public void Dispose() => _service.Dispose();

    public override string ToString() => ProductName is null ? Name : $"{Name} ({ProductName})";
}
