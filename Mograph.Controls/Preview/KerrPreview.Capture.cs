using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Mograph.Controls.Preview;

// Reading the finished frame back, for tools that need a picture of the viewport (the agent's get_viewport_preview).
public partial class KerrPreview
{
    /// <summary>True when the frame on screen is the settled, full-quality render of the current state.</summary>
    public bool IsFrameCurrent => _backend is not null && !_dirty && _hqDone && !_rendering;

    /// <summary>
    /// The viewport as PNG bytes: the full-quality frame of the current state, rendered first if the one on screen is
    /// stale or still the moving preview. Scaled so its longest side is at most <paramref name="maxSide"/> pixels.
    /// Call on the UI thread.
    /// </summary>
    /// <summary>
    /// A final render of the current frame with the render settings (more steps, twice the pixel density, and the
    /// numerical field when that setting is on), as a PNG. The preview returns to normal afterwards.
    /// </summary>
    public async Task<(byte[] Png, int Width, int Height, bool Rendered)> RenderFinalAsync(int maxSide = 4096, TimeSpan? timeout = null)
    {
        _finalRender = true; Invalidate();
        try { var r = await CaptureAsync(maxSide, timeout ?? TimeSpan.FromMinutes(5), force: true); LastFinalRender = _finalPending ?? ""; return r; }
        finally { _finalRender = false; _finalPending = null; Invalidate(); }
    }

    /// <summary>
    /// One frame of a film: the current state rendered with the final-render settings, as raw pixels (BGRA, alpha 255).
    /// The preview stays in final-render mode between calls, so that a run of frames is not interleaved with ordinary
    /// ones; call <see cref="EndFinal"/> after the last.
    /// </summary>
    public async Task<(byte[] Bgra, int Width, int Height)> FinalFrameAsync(TimeSpan? timeout = null)
    {
        _finalRender = true; Invalidate();
        var (bgra, w, h, _) = await FrameBytesAsync(timeout ?? TimeSpan.FromMinutes(5), force: true);
        LastFinalRender = _finalPending ?? LastFinalRender;
        return (bgra, w, h);
    }

    /// <summary>Leave final-render mode (after <see cref="FinalFrameAsync"/>).</summary>
    public void EndFinal() { _finalRender = false; _finalPending = null; Invalidate(); }

    public async Task<(byte[] Png, int Width, int Height, bool Rendered)> CaptureAsync(int maxSide = 1568, TimeSpan? timeout = null, bool force = false)
    {
        var (bgra, w, h, rendered) = await FrameBytesAsync(timeout, force);
        using var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
            for (var y = 0; y < h; y++) Marshal.Copy(bgra, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
        int ow = Math.Max(1, (int)Math.Round(w * scale)), oh = Math.Max(1, (int)Math.Round(h * scale));
        using var ms = new MemoryStream();
        if (scale < 1)
        {
            using var full = new MemoryStream(); bmp.Save(full); full.Position = 0;
            using var decoded = new Bitmap(full);
            using var small = decoded.CreateScaledBitmap(new PixelSize(ow, oh), BitmapInterpolationMode.HighQuality); small.Save(ms);
        }
        else bmp.Save(ms);
        return (ms.ToArray(), ow, oh, rendered);
    }

    /// <summary>The current full-quality frame's pixels (BGRA, alpha 255), rendering one first if needed.</summary>
    async Task<(byte[] Bgra, int Width, int Height, bool Rendered)> FrameBytesAsync(TimeSpan? timeout = null, bool force = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        // the kernel may still be compiling (it starts when the preview is attached)
        for (var waited = 0; _backend is null && _failure is null && VisualRoot is not null && waited < 1200; waited++) await Task.Delay(100);
        if (_backend is null) throw new InvalidOperationException(_failure ?? "The preview is not running.");
        var rendered = false;
        if (force || !IsFrameCurrent)
        {
            rendered = true;
            // skip the 260 ms settle delay: ask for the full-quality frame straight away
            _lastChange = DateTime.UtcNow - TimeSpan.FromSeconds(1);
            if (!_dirty && !_hqDone) RequestFrame(); else if (_dirty) RequestFrame();
            var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
            while (!IsFrameCurrent)
            {
                if (_backend is null) throw new InvalidOperationException(_failure ?? "The preview stopped.");
                if (DateTime.UtcNow > until) throw new TimeoutException("The preview did not finish a full-quality frame in time.");
                RequestFrame();
                await Task.Delay(30);
            }
        }
        if (Environment.GetEnvironmentVariable("MOGRAPH_CAPTURE_DEBUG") == "1") Console.Error.WriteLine($"[capture] done: final={_finalRender} pending={_finalPending ?? "-"} dirty={_dirty} hq={_hqDone} rendering={_rendering}");
        var (surface, w, h) = _backend.LastFrame;
        if (surface == 0) throw new InvalidOperationException("No frame has been rendered yet.");
        return (FrameRenderer.ReadBgra(surface, w, h), w, h, rendered);
    }

    float _debugRays;

    /// <summary>
    /// Check the kernel's ray tracing against the reference tracer (Wormholes.Trace, double precision): the kernel is
    /// asked for each ray's leaving direction instead of its colour, and a grid of pixels is compared. For scenes the
    /// reference covers: the engine's superposed gravity with a camera at rest in our universe.
    /// </summary>
    public async Task<string> CheckRaysAsync(int columns = 16, int rows = 9)
    {
        var frames = new byte[3][]; int w = 0, h = 0;
        try
        {
            for (var k = 0; k < 3; k++) { _debugRays = k + 1; Invalidate(); (frames[k], w, h, _) = await FrameBytesAsync(TimeSpan.FromSeconds(120), force: true); }
        }
        finally { _debugRays = 0; Invalidate(); }
        var scene = await CompileAsync(true, false);
        var cam = Camera; var (cx, F, R, Up) = Carried();
        D3 V(System.Numerics.Vector3 v) => D3.From(v);
        var X = V(cx); var tanY = Math.Tan(cam.Fov * D2R / 2);
        var ws = scene.WormList; var bodies = scene.BodyList;
        var (centre, escape) = Wormholes.EscapeSphere(ws, bodies, X);
        int compared = 0, kernelStopped = 0, referenceStopped = 0, hopsDiffer = 0; double worst = 0, sum = 0; var worstAt = "";
        var byHops = new SortedDictionary<int, List<double>>();
        for (var j = 0; j < rows; j++)
            for (var i = 0; i < columns; i++)
            {
                int gx = (int)((i + .5) / columns * w), gy = (int)((j + .5) / rows * h), o = (gy * w + gx) * 4;
                double Comp(int c) => ((frames[0][o + 2 - c] + frames[1][o + 2 - c] / 255.0) / 255.0 - .5) * 2;   // BGRA
                var dirK = new D3(Comp(0), Comp(1), Comp(2)); int hops = frames[2][o + 2]; var escaped = frames[2][o + 1] > 127;
                double sx = ((gx + .5) / w * 2 - 1) * tanY * w / h, sy = (1 - (gy + .5) / h * 2) * tanY;
                var p = Wormholes.CameraRay(ws, bodies, X, V(F), V(Up), V(R), sx, sy);
                var path = new List<(D3 X, D3 P, int Crossings)>();
                var r = Wormholes.Trace(ws, bodies, X, p, 60000, escape, centre, path, backward: true);
                if (!escaped) { kernelStopped++; if (r.Escaped) referenceStopped--; }
                if (!r.Escaped) { referenceStopped++; continue; }
                if (!escaped) continue;
                if (r.Crossings != hops) { hopsDiffer++; continue; }
                var dirR = (r.X - path[^1].X).Normalized;
                var err = Math.Acos(Math.Clamp(D3.Dot(dirR, dirK.Normalized), -1, 1)) * 180 / Math.PI;
                compared++; sum += err;
                if (!byHops.TryGetValue(hops, out var list)) byHops[hops] = list = []; list.Add(err);
                if (err > worst) { worst = err; worstAt = $"pixel ({gx}, {gy}), {hops} mouths passed"; }
            }
        return $"rays compared {compared} of {columns * rows} (kernel stopped {kernelStopped}, reference stopped {Math.Max(referenceStopped, 0)}, mouth counts differ {hopsDiffer}); " +
               $"direction error mean {(compared > 0 ? sum / compared : 0):0.0000}°, worst {worst:0.0000}° at {worstAt}; by mouths passed: {string.Join(", ", byHops.Select(kv => { kv.Value.Sort(); return $"{kv.Key}: {kv.Value.Count} rays, median {kv.Value[kv.Value.Count / 2]:0.0000}°, 90% under {kv.Value[Math.Min(kv.Value.Count - 1, kv.Value.Count * 9 / 10)]:0.0000}°, max {kv.Value[^1]:0.0000}°"; }))}";
    }

}
