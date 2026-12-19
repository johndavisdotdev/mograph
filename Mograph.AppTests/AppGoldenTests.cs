using Avalonia.Headless.XUnit;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Tests;

namespace Mograph.AppTests;

/// <summary>
/// The app's window, given a golden project the way it opens one and moved to the golden frame's time the way a
/// <c>--capture</c> run does, holds the scene its golden frame was captured from: rendered offscreen, it matches the
/// frame within 2/255. This replaces capturing with the app, which opened a window on the user's screen.
/// </summary>
public class AppGoldenTests
{
    [AvaloniaTheory]
    [InlineData("hole-disk")]
    [InlineData("wormhole")]
    [InlineData("falling")]
    public async Task TheWindowsScene_RendersItsGoldenFrame(string name)
    {
        var window = new MainWindow();
        window.Show();
        try
        {
            await using (var s = File.OpenRead(Golden.Project(name))) await window.OpenStream(s, name + ".json");
            window.ShowFrameForCapture(Golden.At(name), noGrid: true);

            using var renderer = new FrameRenderer();
            var (bgra, w, h, _) = await renderer.RenderAsync(window.Preview, new FrameSettings(640, 360, Final: true, Numerical: window.Preview.RenderNumerical));

            var golden = TextureDecoder.FromFile(Golden.Frame(name), int.MaxValue);
            Assert.Equal((golden.Width, golden.Height), (w, h));
            var max = 0;
            for (var i = 0; i < w * h; i++)
                for (var c = 0; c < 3; c++)   // BGRA from the renderer, RGBA from the decoder
                    max = Math.Max(max, Math.Abs(bgra[i * 4 + (2 - c)] - golden.Rgba[i * 4 + c]));
            Assert.True(max <= 2, $"{name}: the app's scene renders {max}/255 away from its golden frame");
        }
        finally { window.Close(); }
    }
}
