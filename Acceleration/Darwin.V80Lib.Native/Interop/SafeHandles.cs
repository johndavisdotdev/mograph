using System.Runtime.InteropServices;

namespace Darwin.V80Lib.Native.Interop;

/// <summary>An owned io_object_t (service, iterator, registry entry); released with IOObjectRelease.</summary>
/// <remarks>io_object_t is a 32-bit mach port name, held in the pointer-sized handle field.</remarks>
internal sealed class IOObjectHandle : SafeHandle
{
    public IOObjectHandle(uint obj) : base(0, ownsHandle: true) => SetHandle((nint)obj);

    public override bool IsInvalid => handle == 0;

    /// <summary>The port name. Keep this handle alive (or AddRef) while using it.</summary>
    public uint Value => (uint)handle;

    protected override bool ReleaseHandle() => IOKit.IOObjectRelease((uint)handle) == IOKit.KernSuccess;
}

/// <summary>An open io_connect_t; closed with IOServiceClose.</summary>
internal sealed class IOConnectHandle : SafeHandle
{
    public IOConnectHandle(uint connect) : base(0, ownsHandle: true) => SetHandle((nint)connect);

    public override bool IsInvalid => handle == 0;

    public uint Value => (uint)handle;

    protected override bool ReleaseHandle() => IOKit.IOServiceClose((uint)handle) == IOKit.KernSuccess;
}

/// <summary>An owned (+1) CoreFoundation object; released with CFRelease.</summary>
internal sealed class CFTypeHandle : SafeHandle
{
    public CFTypeHandle(nint cf) : base(0, ownsHandle: true) => SetHandle(cf);

    public override bool IsInvalid => handle == 0;

    public nint Value => handle;

    protected override bool ReleaseHandle()
    {
        CoreFoundation.CFRelease(handle);
        return true;
    }
}
