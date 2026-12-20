using Darwin.V80Lib.Native.Interop;

namespace Darwin.V80Lib.Native;

/// <summary>A failed IOKit call to the QDMA driver. <see cref="KernReturn"/> is the IOReturn/kern_return_t.</summary>
public sealed class QdmaDriverException : Exception
{
    public QdmaDriverException(string operation, int kernReturn)
        : base($"{operation}: {Mach.ErrorString(kernReturn)} (0x{(uint)kernReturn:x8})")
    {
        Operation = operation;
        KernReturn = kernReturn;
    }

    public string Operation { get; }

    public int KernReturn { get; }

    // Common IOReturn values (IOKit/IOReturn.h) returned by the driver.
    public const int IOReturnBadArgument = unchecked((int)0xE00002C2);
    public const int IOReturnNoMemory = unchecked((int)0xE00002BD);
    public const int IOReturnNotReady = unchecked((int)0xE00002D8);
    public const int IOReturnBusy = unchecked((int)0xE00002D5);
    public const int IOReturnTimeout = unchecked((int)0xE00002D6);
    public const int IOReturnUnsupported = unchecked((int)0xE00002C7);
    public const int IOReturnNotPermitted = unchecked((int)0xE00002E2);
    public const int IOReturnNoDevice = unchecked((int)0xE00002C0);

    internal static void ThrowIfFailed(int kr, string operation)
    {
        if (kr != IOKit.KernSuccess) throw new QdmaDriverException(operation, kr);
    }
}
