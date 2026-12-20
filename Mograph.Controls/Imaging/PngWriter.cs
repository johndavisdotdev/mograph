using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Mograph.Controls.Imaging;

/// <summary>
/// Frames to PNG without a UI framework: 8-bit RGBA, no interlace, every scanline with filter 0, the image data
/// deflated by <see cref="ZLibStream"/>. Also the box filter that brings a supersampled frame down to its size.
/// </summary>
public static class PngWriter
{
    static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>An 8-bit RGBA PNG of BGRA pixels, top row first.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException($"A PNG needs a positive size, not {width}×{height}.");
        if (bgra.Length < (long)width * height * 4) throw new ArgumentException($"{bgra.Length} bytes are too few for {width}×{height} BGRA pixels.");
        using var png = new MemoryStream();
        png.Write(Signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], height);
        ihdr[8] = 8;    // bits per channel
        ihdr[9] = 6;    // colour type: RGBA
        ihdr[10] = 0;   // deflate
        ihdr[11] = 0;   // adaptive filtering (each line says which; all say 0, none)
        ihdr[12] = 0;   // no interlace
        Chunk(png, "IHDR", ihdr);

        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
        {
            var line = new byte[1 + width * 4];
            for (var y = 0; y < height; y++)
            {
                line[0] = 0;
                var row = bgra.Slice(y * width * 4, width * 4);
                for (var x = 0; x < width; x++)
                {
                    int s = x * 4, d = 1 + x * 4;
                    line[d] = row[s + 2]; line[d + 1] = row[s + 1]; line[d + 2] = row[s]; line[d + 3] = row[s + 3];
                }
                z.Write(line);
            }
        }
        Chunk(png, "IDAT", idat.GetBuffer().AsSpan(0, (int)idat.Length));
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    /// <summary>
    /// Average each <paramref name="factor"/>×<paramref name="factor"/> block of BGRA pixels into one (a box filter, rounded
    /// to nearest), for a frame rendered that many times larger than it is saved.
    /// </summary>
    public static byte[] Downscale(byte[] bgra, int w, int h, int factor)
    {
        if (factor < 1) throw new ArgumentException($"The downscale factor must be at least 1, not {factor}.");
        if (w % factor != 0 || h % factor != 0) throw new ArgumentException($"{w}×{h} does not divide by {factor}.");
        if (bgra.Length < (long)w * h * 4) throw new ArgumentException($"{bgra.Length} bytes are too few for {w}×{h} BGRA pixels.");
        if (factor == 1) return (byte[])bgra.Clone();
        int ow = w / factor, oh = h / factor, n = factor * factor;
        var o = new byte[ow * oh * 4];
        Span<int> sum = stackalloc int[4];
        for (var y = 0; y < oh; y++)
            for (var x = 0; x < ow; x++)
            {
                sum.Clear();
                for (var dy = 0; dy < factor; dy++)
                {
                    var i = ((y * factor + dy) * w + x * factor) * 4;
                    for (var dx = 0; dx < factor; dx++, i += 4)
                    {
                        sum[0] += bgra[i]; sum[1] += bgra[i + 1]; sum[2] += bgra[i + 2]; sum[3] += bgra[i + 3];
                    }
                }
                var d = (y * ow + x) * 4;
                for (var c = 0; c < 4; c++) o[d + c] = (byte)((sum[c] + n / 2) / n);
            }
        return o;
    }

    static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> head = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
        Encoding.ASCII.GetBytes(type, head[4..]);
        s.Write(head);
        s.Write(data);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, head[4..]), data) ^ 0xFFFFFFFFu;
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        s.Write(tail);
    }

    /// <summary>The CRC-32 PNG chunks carry (ISO 3309, polynomial 0xEDB88320, reflected).</summary>
    static class Crc32
    {
        static readonly uint[] Table = Build();

        static uint[] Build()
        {
            var t = new uint[256];
            for (var n = 0u; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        public static uint Update(uint crc, ReadOnlySpan<byte> bytes)
        {
            foreach (var b in bytes) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
