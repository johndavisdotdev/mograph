using Mograph.Controls.Preview;

namespace Mograph;

// The offline-render bake: the kerr-camera/2 keys plus, per frame, the packed layer scene (SceneBakeWriter) that
// kerr-dngr's --mograph mode reads, so meshes, materials, textures, lights and custom layers render as in the preview.
public partial class MainWindow
{
    /// <summary>Write camera.json and the per-frame scene buffers into <paramref name="dir"/>. Runs on the UI thread.</summary>
    internal int BakeOffline(string dir, int width = 1920, int height = 1080, int? maxFrames = null)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "camera.json"), _anim.Write(Preview, Fps, FilmProject.Duration));
        var w = new SceneBakeWriter(dir);
        var frames = (int)Math.Round(FilmProject.Duration * Fps) + 1;
        if (maxFrames is { } m) frames = Math.Min(frames, m);
        var keep = Timeline.Time;
        try
        {
            for (var f = 0; f < frames; f++)
            {
                var t = f / (double)Fps;
                _anim.Apply(t, Preview);
                w.Add(f, t, Preview, width, height);
            }
        }
        finally { _anim.Apply(keep, Preview); }
        w.Finish(Fps, width, height, "camera.json");
        return frames;
    }

    /// <summary>Moves to film time <paramref name="at"/> (when given) and shows its frame, as a <c>--capture</c> run does
    /// before it renders; <paramref name="noGrid"/> hides the guides (after the project has loaded its own setting).</summary>
    internal void ShowFrameForCapture(double? at, bool noGrid)
    {
        if (noGrid) Preview.ShowGuides = false;
        if (at is { } t) { Timeline.Time = t; Preview.Time = t; _anim.Apply(t, Preview); Preview.Invalidate(); }
    }

    /// <summary>Command line: Mograph project.json --capture out.png [--at SECONDS] [--final] [--numerical]
    /// [--size WxH [--supersample N]] [--light-speed UNITS] [--no-grid] [--check-rays] [--solve draft|normal|high [--solve-span SECONDS] [--solve-levels L] [--solve-n N] [--solve-box N]] saves a full-quality viewport frame (or, with --final, a final render) and quits.</summary>
    void CaptureFromCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--capture");
        if (i < 0 || i + 1 >= args.Length) return;
        var outPng = args[i + 1];
        double? at = Array.IndexOf(args, "--at") is var ai and >= 0 && ai + 1 < args.Length ? double.Parse(args[ai + 1], System.Globalization.CultureInfo.InvariantCulture) : null;
        var final = args.Contains("--final");
        // --size WxH: the final render's size (else the window's, at twice its pixel density); --supersample N renders N× as
        // large and scales the picture down (a smoother, antialiased result)
        var ss = Array.IndexOf(args, "--supersample") is var ssi and >= 0 && ssi + 1 < args.Length ? Math.Max(1, int.Parse(args[ssi + 1])) : 1;
        var maxSide = 4096;
        if (final && Array.IndexOf(args, "--size") is var zi and >= 0 && zi + 1 < args.Length && args[zi + 1].Split('x') is [var sw, var sh])
        {
            Preview.FinalSize = new Avalonia.PixelSize(int.Parse(sw) * ss, int.Parse(sh) * ss);
            maxSide = Math.Max(int.Parse(sw), int.Parse(sh));
        }
        Preview.IsHitTestVisible = false; Preview.Focusable = false;   // a pointer passing over the window must not move the camera
        if (args.Contains("--numerical")) Preview.RenderNumerical = true;
        if (Array.IndexOf(args, "--light-speed") is var li and >= 0 && li + 1 < args.Length) Preview.LightSpeed = double.Parse(args[li + 1], System.Globalization.CultureInfo.InvariantCulture);
        Opened += async (_, _) =>
        {
            await Task.Delay(2500);
            if (args.Contains("--no-grid")) Preview.ShowGuides = false;   // after the project has loaded its own setting
            if (Array.IndexOf(args, "--solve") is var si and >= 0 && si + 1 < args.Length)
            {
                if (Array.IndexOf(args, "--solve-span") is var sp and >= 0 && sp + 1 < args.Length) SolveSpanBox.Value = decimal.Parse(args[sp + 1], System.Globalization.CultureInfo.InvariantCulture);
                int? Arg(string name) => Array.IndexOf(args, name) is var k and >= 0 && k + 1 < args.Length ? int.Parse(args[k + 1], System.Globalization.CultureInfo.InvariantCulture) : null;
                Mograph.Controls.Preview.Relativity.SolveOptions.Override = (Arg("--solve-levels"), Arg("--solve-n"), Arg("--solve-box"));
                    if (Array.IndexOf(args, "--solver") is var sv and >= 0 && sv + 1 < args.Length) Mograph.Controls.Preview.Relativity.SpacetimeSolver.Kind = Enum.Parse<Mograph.Controls.Preview.Relativity.SolverKind>(args[sv + 1], true);
                ApplyDynamics(0);
                Console.WriteLine("[solve] " + await SolveSpacetime(Enum.Parse<Mograph.Controls.Preview.Relativity.SolveQuality>(args[si + 1], true)));
            }
            ShowFrameForCapture(at, args.Contains("--no-grid"));
            try
            {
                await Task.Delay(500);
                if (args.Contains("--check-rays")) Console.WriteLine("[check-rays] " + await Preview.CheckRaysAsync());
                var (png, w, h, rendered) = final ? await Preview.RenderFinalAsync(maxSide, TimeSpan.FromMinutes(20)) : await Preview.CaptureAsync(1920, TimeSpan.FromSeconds(90));
                File.WriteAllBytes(outPng, png);
                Console.WriteLine($"captured {w}x{h} rendered={rendered} to {outPng} camera=({Preview.Camera.Position.X:0.###},{Preview.Camera.Position.Y:0.###},{Preview.Camera.Position.Z:0.###}) yaw {Preview.Camera.Yaw:0.##} pitch {Preview.Camera.Pitch:0.##} roll {Preview.Camera.Roll:0.##}\n{(final ? Preview.LastFinalRender : Preview.Status)}{(Preview.Failure is { } f ? "\nGPU failure: " + f : "")}\n{Preview.Status}");
            }
            catch (Exception e) { Console.Error.WriteLine("capture failed: " + e); }
            Close();
        };
    }

    /// <summary>Command line: Mograph project.json --bake-offline DIR [--frames N] writes the bake and quits.</summary>
    void BakeFromCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--bake-offline");
        if (i < 0 || i + 1 >= args.Length) return;
        var dir = args[i + 1];
        int? max = Array.IndexOf(args, "--frames") is var fi and >= 0 && fi + 1 < args.Length ? int.Parse(args[fi + 1]) : null;
        Opened += async (_, _) =>
        {
            await Task.Delay(1500);   // the project opens on Opened too
            try { var n = BakeOffline(dir, maxFrames: max); Console.WriteLine($"baked {n} frames to {dir}"); }
            catch (Exception e) { Console.Error.WriteLine("bake failed: " + e); }
            Close();
        };
    }
}
