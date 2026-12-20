using System.Runtime.InteropServices;
using System.Text;

namespace Darwin.V80Lib.Native.Interop;

/// <summary>
/// CoreFoundation.framework. CFIndex (signed long) maps to nint and CFTypeID
/// (unsigned long) to nuint: on macOS (LP64) C long is pointer sized.
/// Boolean is an unsigned char.
/// </summary>
internal static unsafe partial class CoreFoundation
{
    public const uint StringEncodingUtf8 = 0x0800_0100;   // kCFStringEncodingUTF8
    public const nint NumberSInt64Type = 4;               // kCFNumberSInt64Type

    [LibraryImport(Libraries.CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint CFStringCreateWithCString(nint allocator, string cStr, uint encoding);

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial void CFRelease(nint cf);

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial nuint CFGetTypeID(nint cf);

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial nuint CFStringGetTypeID();

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial nuint CFNumberGetTypeID();

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial nint CFStringGetLength(nint str);

    [LibraryImport(Libraries.CoreFoundation)]
    public static partial nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [LibraryImport(Libraries.CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CFStringGetCString(nint str, byte* buffer, nint bufferSize, uint encoding);

    [LibraryImport(Libraries.CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CFNumberGetValue(nint number, nint type, void* value);

    /// <summary>Creates a +1 CFString. Release with <see cref="CFRelease"/>.</summary>
    public static CFTypeHandle CreateString(string value)
    {
        var h = new CFTypeHandle(CFStringCreateWithCString(0, value, StringEncodingUtf8));
        if (h.IsInvalid) throw new InvalidOperationException($"CFStringCreateWithCString failed for '{value}'");
        return h;
    }

    /// <summary>Converts a CFString to a managed string; null if <paramref name="cf"/> is not a CFString.</summary>
    public static string? ToManagedString(nint cf)
    {
        if (cf == 0 || CFGetTypeID(cf) != CFStringGetTypeID()) return null;
        nint max = CFStringGetMaximumSizeForEncoding(CFStringGetLength(cf), StringEncodingUtf8) + 1;
        byte[] buf = new byte[max];
        fixed (byte* p = buf)
        {
            if (!CFStringGetCString(cf, p, max, StringEncodingUtf8)) return null;
        }
        int len = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
    }

    /// <summary>Reads a CFNumber as a signed 64-bit value; null if <paramref name="cf"/> is not a CFNumber.</summary>
    public static long? ToInt64(nint cf)
    {
        if (cf == 0 || CFGetTypeID(cf) != CFNumberGetTypeID()) return null;
        long v;
        return CFNumberGetValue(cf, NumberSInt64Type, &v) ? v : null;
    }
}
