using Mograph.Controls.Imaging;
using Mograph.Controls.Layers;

namespace Mograph.Tests;

/// <summary>The PNG encoder and the supersampling downscale need no UI framework: frames rendered headless are saved
/// through them, and ImageIO (the texture decoder) must read back exactly what was written.</summary>
public class PngWriterTests
{
    [Fact]
    public void Encode_GradientRoundTripsThroughImageIO()
    {
        const int w = 7, h = 5;
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                bgra[o] = (byte)(x * 36); bgra[o + 1] = (byte)(y * 60); bgra[o + 2] = (byte)(255 - x * 30 - y * 7); bgra[o + 3] = 255;
            }
        var png = PngWriter.Encode(bgra, w, h);
        var img = TextureDecoder.FromBytes(png, "gradient.png", "test");
        Assert.Equal(w, img.Width); Assert.Equal(h, img.Height);
        for (var i = 0; i < w * h; i++)
        {
            // the decoder gives RGBA, the encoder took BGRA
            Assert.Equal(bgra[i * 4 + 2], img.Rgba[i * 4]);
            Assert.Equal(bgra[i * 4 + 1], img.Rgba[i * 4 + 1]);
            Assert.Equal(bgra[i * 4], img.Rgba[i * 4 + 2]);
            Assert.Equal(255, img.Rgba[i * 4 + 3]);
        }
    }

    [Fact]
    public void Downscale_CheckerByTwoIsMidGrey()
    {
        const int n = 4;
        var bgra = new byte[n * n * 4];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var v = (byte)((x + y) % 2 == 0 ? 255 : 0); var o = (y * n + x) * 4;
                bgra[o] = bgra[o + 1] = bgra[o + 2] = v; bgra[o + 3] = 255;
            }
        var small = PngWriter.Downscale(bgra, n, n, 2);
        Assert.Equal(2 * 2 * 4, small.Length);
        for (var i = 0; i < small.Length; i += 4)
        {
            for (var c = 0; c < 3; c++) Assert.InRange(small[i + c], 127, 129);
            Assert.Equal(255, small[i + 3]);
        }
    }

    [Fact]
    public void Downscale_UniformByThreeStaysUniform()
    {
        const int w = 9, h = 6;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < bgra.Length; i += 4) { bgra[i] = 17; bgra[i + 1] = 99; bgra[i + 2] = 203; bgra[i + 3] = 255; }
        var small = PngWriter.Downscale(bgra, w, h, 3);
        Assert.Equal(3 * 2 * 4, small.Length);
        for (var i = 0; i < small.Length; i += 4)
            Assert.Equal(new byte[] { 17, 99, 203, 255 }, small[i..(i + 4)]);
    }

    [Fact]
    public void Downscale_RejectsSizesNotDivisibleByTheFactor() =>
        Assert.Throws<ArgumentException>(() => PngWriter.Downscale(new byte[5 * 4 * 4], 5, 4, 2));
}
