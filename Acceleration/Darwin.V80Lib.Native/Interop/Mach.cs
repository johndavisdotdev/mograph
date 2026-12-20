using System.Runtime.InteropServices;

namespace Darwin.V80Lib.Native.Interop;

/// <summary>Mach kernel interfaces from libSystem.</summary>
internal static unsafe partial class Mach
{
    private static readonly Lazy<uint> s_taskSelf = new(() =>
    {
        // mach_task_self() is a macro over the exported global
        // `mach_port_t mach_task_self_`; read the variable directly.
        nint lib = NativeLibrary.Load(Libraries.LibSystem);
        nint sym = NativeLibrary.GetExport(lib, "mach_task_self_");
        return *(uint*)sym;
    });

    /// <summary>The send right for the current task (mach_task_self()).</summary>
    public static uint TaskSelf => s_taskSelf.Value;

    /// <summary>char *mach_error_string(mach_error_t). Returns a static string: do not free.</summary>
    [LibraryImport(Libraries.LibSystem, EntryPoint = "mach_error_string")]
    private static partial nint MachErrorStringNative(int error);

    public static string ErrorString(int error) =>
        Marshal.PtrToStringUTF8(MachErrorStringNative(error)) ?? $"0x{error:x8}";
}
