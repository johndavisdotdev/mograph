using System.Runtime.InteropServices;

namespace Darwin.V80Lib.Native.Interop;

/// <summary>
/// IOKit.framework (IOKitLib.h). macOS is LP64: mach_port_t, io_object_t,
/// kern_return_t and IOOptionBits are 32-bit; size_t is nuint.
/// </summary>
internal static unsafe partial class IOKit
{
    /// <summary>kIOMainPortDefault: let IOKit pick the main port.</summary>
    public const uint MainPortDefault = 0;

    public const int KernSuccess = 0;

    /// <summary>
    /// CFMutableDictionaryRef IOServiceMatching(const char *name).
    /// Returns a +1 dictionary, or 0.
    /// </summary>
    [LibraryImport(Libraries.IOKit, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint IOServiceMatching(string name);

    /// <summary>
    /// kern_return_t IOServiceGetMatchingServices(mach_port_t mainPort,
    ///     CFDictionaryRef matching, io_iterator_t *existing).
    /// <para>Consumes one reference on <paramref name="matching"/>, even on failure.</para>
    /// </summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IOServiceGetMatchingServices(uint mainPort, nint matching, out uint existing);

    /// <summary>io_object_t IOIteratorNext(io_iterator_t). Returns a +1 object, or 0 at the end.</summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial uint IOIteratorNext(uint iterator);

    /// <summary>kern_return_t IOObjectRelease(io_object_t).</summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IOObjectRelease(uint obj);

    /// <summary>
    /// CFTypeRef IORegistryEntryCreateCFProperty(io_registry_entry_t entry,
    ///     CFStringRef key, CFAllocatorRef allocator, IOOptionBits options).
    /// Returns a +1 CF object, or 0.
    /// </summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial nint IORegistryEntryCreateCFProperty(uint entry, nint key, nint allocator, uint options);

    /// <summary>kern_return_t IORegistryEntryGetRegistryEntryID(io_registry_entry_t, uint64_t *).</summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IORegistryEntryGetRegistryEntryID(uint entry, out ulong entryId);

    /// <summary>
    /// kern_return_t IOServiceOpen(io_service_t service, task_port_t owningTask,
    ///     uint32_t type, io_connect_t *connect).
    /// </summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IOServiceOpen(uint service, uint owningTask, uint type, out uint connect);

    /// <summary>kern_return_t IOServiceClose(io_connect_t).</summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IOServiceClose(uint connect);

    /// <summary>
    /// kern_return_t IOConnectCallMethod(mach_port_t connection, uint32_t selector,
    ///     const uint64_t *input, uint32_t inputCnt,
    ///     const void *inputStruct, size_t inputStructCnt,
    ///     uint64_t *output, uint32_t *outputCnt,
    ///     void *outputStruct, size_t *outputStructCnt).
    /// <para>
    /// Synchronous. Struct buffers larger than 4 KiB are wired and mapped by the
    /// kernel for the duration of the call, so pinned managed memory is safe.
    /// </para>
    /// </summary>
    [LibraryImport(Libraries.IOKit)]
    public static partial int IOConnectCallMethod(
        uint connection, uint selector,
        ulong* input, uint inputCnt,
        void* inputStruct, nuint inputStructCnt,
        ulong* output, uint* outputCnt,
        void* outputStruct, nuint* outputStructCnt);
}
