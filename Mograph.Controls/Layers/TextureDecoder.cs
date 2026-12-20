using System.Runtime.InteropServices;

namespace Mograph.Controls.Layers;

/// <summary>
/// Decodes texture files (PNG, JPEG, TIFF, TGA, EXR, HDR, HEIC, WebP: whatever ImageIO reads) to 8-bit straight-alpha
/// RGBA, top row first, downscaled so the longest side is at most <see cref="MaxSize"/>. Thread safe; no UI needed.
/// </summary>
public static partial class TextureDecoder
{
    public const int MaxSize = 2048;

    /// <summary>Decode a file; <paramref name="maxSize"/> caps the longest side (environment maps keep theirs whole).</summary>
    public static TextureImage FromFile(string path, int maxSize = MaxSize) => FromBytes(File.ReadAllBytes(path), Path.GetFileName(path), path, maxSize);

    public static unsafe TextureImage FromBytes(byte[] bytes, string name, string source, int maxSize = MaxSize)
    {
        nint data = 0, src = 0, img = 0, cs = 0, ctx = 0;
        try
        {
            fixed (byte* p = bytes) data = CFDataCreate(0, p, bytes.Length);
            src = CGImageSourceCreateWithData(data, 0);
            if (src == 0 || CGImageSourceGetCount(src) == 0) throw new InvalidDataException("not an image ImageIO can read");
            img = CGImageSourceCreateImageAtIndex(src, 0, 0);
            if (img == 0) throw new InvalidDataException("the image could not be decoded");
            int w0 = (int)CGImageGetWidth(img), h0 = (int)CGImageGetHeight(img);
            var scale = Math.Min(1.0, (double)maxSize / Math.Max(w0, h0));
            int w = Math.Max(1, (int)Math.Round(w0 * scale)), h = Math.Max(1, (int)Math.Round(h0 * scale));
            var px = new byte[w * h * 4];
            cs = CGColorSpaceCreateDeviceRGB();
            fixed (byte* p = px)
            {
                // kCGImageAlphaPremultipliedLast | kCGBitmapByteOrderDefault: R G B A bytes
                ctx = CGBitmapContextCreate(p, (nuint)w, (nuint)h, 8, (nuint)(w * 4), cs, 1);
                if (ctx == 0) throw new InvalidDataException("no bitmap context");
                CGContextSetInterpolationQuality(ctx, 4);   // high
                CGContextDrawImage(ctx, new CGRect(0, 0, w, h), img);
            }
            // straight alpha (colour channels were premultiplied by the context)
            for (var i = 0; i < px.Length; i += 4)
            {
                var a = px[i + 3];
                if (a is 0 or 255) continue;
                px[i] = (byte)Math.Min(255, px[i] * 255 / a); px[i + 1] = (byte)Math.Min(255, px[i + 1] * 255 / a); px[i + 2] = (byte)Math.Min(255, px[i + 2] * 255 / a);
            }
            return new TextureImage { Name = name, Source = source, Width = w, Height = h, Rgba = px };
        }
        finally
        {
            if (ctx != 0) CGContextRelease(ctx);
            if (cs != 0) CGColorSpaceRelease(cs);
            if (img != 0) CGImageRelease(img);
            if (src != 0) CFRelease(src);
            if (data != 0) CFRelease(data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct CGRect(double x, double y, double w, double h) { readonly double X = x, Y = y, W = w, H = h; }

    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string IIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";

    [LibraryImport(CF)] private static unsafe partial nint CFDataCreate(nint alloc, byte* bytes, nint length);
    [LibraryImport(CF)] private static partial void CFRelease(nint obj);
    [LibraryImport(IIO)] private static partial nint CGImageSourceCreateWithData(nint data, nint options);
    [LibraryImport(IIO)] private static partial nuint CGImageSourceGetCount(nint src);
    [LibraryImport(IIO)] private static partial nint CGImageSourceCreateImageAtIndex(nint src, nuint index, nint options);
    [LibraryImport(CG)] private static partial nuint CGImageGetWidth(nint img);
    [LibraryImport(CG)] private static partial nuint CGImageGetHeight(nint img);
    [LibraryImport(CG)] private static partial void CGImageRelease(nint img);
    [LibraryImport(CG)] private static partial nint CGColorSpaceCreateDeviceRGB();
    [LibraryImport(CG)] private static partial void CGColorSpaceRelease(nint cs);
    [LibraryImport(CG)] private static unsafe partial nint CGBitmapContextCreate(void* data, nuint w, nuint h, nuint bpc, nuint bpr, nint cs, uint info);
    [LibraryImport(CG)] private static partial void CGContextSetInterpolationQuality(nint ctx, int q);
    [LibraryImport(CG)] private static partial void CGContextDrawImage(nint ctx, CGRect rect, nint img);
    [LibraryImport(CG)] private static partial void CGContextRelease(nint ctx);
}
