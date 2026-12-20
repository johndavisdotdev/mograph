namespace Darwin.V80Lib.Native.Interop;

/// <summary>Absolute install names of the macOS system libraries used here.</summary>
/// <remarks>These resolve from the dyld shared cache; nothing is shipped.</remarks>
internal static class Libraries
{
    public const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    public const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    public const string LibSystem = "/usr/lib/libSystem.B.dylib";
}
