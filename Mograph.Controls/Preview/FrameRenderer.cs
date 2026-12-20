using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview;

/// <summary>How a frame is made: its size, final-render settings or the settled preview's, and the numerical option.</summary>
/// <param name="Steps">Ray steps; null: 1400 final, 560 otherwise, doubled when the picture has a wormhole.</param>
/// <param name="Guides">Draw the ground grid; null: the scene's own setting.</param>
public sealed record FrameSettings(int Width, int Height, bool Final, bool Numerical, int? Steps = null, bool? Guides = null);

/// <summary>
/// The scene-to-pixels half of the preview, with no window: compile the layers and place the camera, fetch the solved
/// light, fill the kernel's uniforms, build the custom layers' shader before the frame that needs it, and run the Metal
/// kernel into an offscreen IOSurface that is read back as BGRA. <see cref="KerrPreview"/> compiles and fills its
/// uniforms through the same methods, and keeps its own frame loop and compositor surfaces.
/// </summary>
public sealed class FrameRenderer : IDisposable
{
    /// <summary>Ray steps of a final render (doubled with wormholes), and of the preview's settled frame at Balanced quality.</summary>
    public const int FinalSteps = 1400, SettledSteps = 560;
    const double D2R = Math.PI / 180;

    readonly SceneCompiler _compiler = new();
    MetalKerrRenderer? _metal;   // made on the first frame: the preview renders through its own, so it never makes this one
    nint _surface, _texture;
    int _w, _h;
    nint _linearSurface, _linearTexture;   // the meter's pass: four floats a pixel
    int _lw, _lh;

    // ── Shared with the preview ──────────────────────────────────────────────
    internal static GravitySettings GravityFor(IRenderScene s, bool numerical) => new()
    {
        LightSpeed = Math.Max(0, s.LightSpeed), Numerical = numerical, FieldN = Math.Clamp(s.FieldResolution, 24, 192),
        TransformAt = s.TransformAt, JumpedBetween = s.JumpedBetween, CameraShift = s.Place.TimeShift,
    };

    /// <summary>Compile the layers (a numerical field solve runs on a worker thread) and place the camera. The scene's
    /// properties are read on the calling thread (the preview's are Avalonia properties).</summary>
    internal async Task<SceneData> CompileAsync(IRenderScene s, bool highQuality, bool numerical)
    {
        s.Prepare?.Invoke(s.Time);
        var g = GravityFor(s, numerical);
        var (layers, camera, time) = (s.Layers, s.Camera, s.Time);
        var scene = numerical ? await Task.Run(() => _compiler.Compile(layers, camera, time, highQuality, g)) : _compiler.Compile(layers, camera, time, highQuality, g);
        s.Bodies = scene.BodyList;
        var at = s.CameraAt;
        s.Place = Gravity.Track(scene.BodyList, t => (at is null ? s.Camera : at(t)).Position.ToVector3(), s.Time, g.LightSpeed, at is not null, scene.WormList,
            s.WormholesThen is { } then && scene.WormList.Count > 0 ? t => then(t, scene.WormList) : null);
        return scene;
    }

    /// <summary>
    /// For a final numerical frame: when a solve is current and may be used here (no wormholes, or a solve that holds
    /// them; the camera in our universe, on our sheet, in an outside chart), put its light data into the scene. Returns
    /// whether it did. <paramref name="sinceCompile"/> has run since the compile began (for the log).
    /// </summary>
    internal static async Task<bool> FetchSolvedLightAsync(IRenderScene s, SceneData scene, Stopwatch sinceCompile)
    {
        var pl = s.Place;
        if ((scene.WormList.Count > 0 && !s.SolvedHoldsWormholes) || s.SolvedLight is not { } light || pl.Universe != 0 || pl.Sheet < 0 || pl.Chart < 0) return false;
        var t = s.Time; var cam = s.Camera;
        s.LightCamera = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z); s.LightBodyIds = [.. scene.BodyList.Select(b => b.LayerId)];
        (float[] Header, Half[] Data)? d = null;
        var lightSw = Stopwatch.StartNew();
        try { d = await Task.Run(() => light(t)); } catch (Exception ex) { Console.Error.WriteLine("[render] solved light data failed: " + ex); }
        Console.Error.WriteLine(d is null ? "[render] no solved light data" : $"[render] solved light data: {d.Value.Data.Length * 2L / 1048576} MB in {(int)d.Value.Header[1]} slices ({lightSw.Elapsed.TotalSeconds:0.0} s; compile before it {sinceCompile.Elapsed.TotalSeconds - lightSw.Elapsed.TotalSeconds:0.0} s)");
        if (d is not { } dd) return false;
        scene.NrHeader = dd.Header; scene.NrData = dd.Data; scene.NrVersion++; scene.Nr = true;
        return true;
    }

    /// <summary>Where the camera really is, and its forward, right and up: its pose, carried through the wormholes its
    /// path has gone through.</summary>
    internal static (System.Numerics.Vector3 X, System.Numerics.Vector3 F, System.Numerics.Vector3 R, System.Numerics.Vector3 Up) Carried(IRenderScene s)
    {
        var cam = s.Camera; var (f, r, up) = KerrMath.Basis(cam); var c = s.Place.Carry;
        if (c.IsIdentity) return (cam.Position.ToVector3(), f.ToVector3(), r.ToVector3(), up.ToVector3());
        return (System.Numerics.Vector3.Transform(cam.Position.ToVector3(), c), System.Numerics.Vector3.TransformNormal(f.ToVector3(), c),
            System.Numerics.Vector3.TransformNormal(r.ToVector3(), c), System.Numerics.Vector3.TransformNormal(up.ToVector3(), c));
    }

    /// <param name="debugRays">The preview's ray check: non-zero asks the kernel for ray directions, with the camera at rest.</param>
    internal static KerrUniforms Uniforms(IRenderScene s, int w, int h, int steps, SceneData scene, bool? guides = null, float debugRays = 0)
    {
        var cam = s.Camera; var time = s.Time; var lightSpeed = s.LightSpeed;
        // the camera's axes as coordinate directions; the kernel makes them orthonormal under the spacetime's metric
        var (F, R, Up) = KerrMath.Basis(cam);
        // its coordinate velocity dx/dT = (dx/dt) / c, from its animation
        var vel = System.Numerics.Vector4.Zero;
        if (s.CameraAt is { } at && lightSpeed > 0)
        {
            const double e = 1.0 / 240;
            var v = (at(time + e).Position.ToVector3() - at(Math.Max(0, time - e)).Position.ToVector3()) / (float)((time + e - Math.Max(0, time - e)) * lightSpeed);
            if (v.LengthSquared() > 1e-12f) vel = new System.Numerics.Vector4(v, 1);
        }
        if (debugRays > 0) vel = System.Numerics.Vector4.Zero;    // the ray check compares with a camera at rest (the meter's pass, −1, does not)
        var pl = s.Place;
        // through a wormhole the keyed pose is carried to where the camera really is
        System.Numerics.Vector4 Dir(System.Numerics.Vector4 v) => pl.Carry.IsIdentity ? v : new(System.Numerics.Vector3.TransformNormal(new(v.X, v.Y, v.Z), pl.Carry), v.W);
        var (xyz, _, _, _) = Carried(s);
        return new KerrUniforms
        {
            X = new System.Numerics.Vector4(xyz, 0), U = Dir(vel), EF = Dir(F.ToVector4()), ER = Dir(R.ToVector4()), EU = Dir(Up.ToVector4()), Res = new System.Numerics.Vector2(w, h),
            CamShift = (float)pl.TimeShift,
            TanY = (float)Math.Tan(cam.Fov * D2R / 2), Time = (float)time, Expo = (float)s.Exposure,
            Steps = steps, Guides = guides ?? s.ShowGuides ? 1 : 0, Grade = (s.Grade ? 1 : 0) | (s.Tone == ToneCurve.Filmic ? 2 : 0),
            FieldLoX = scene.FieldLo.X, FieldLoY = scene.FieldLo.Y, FieldLoZ = scene.FieldLo.Z, FieldH = scene.FieldH, FieldN = scene.FieldN,
            Stars = scene.Stars, Debug = debugRays, NBody = scene.Bodies.Length, NDisk = scene.Disks.Length, Numerical = scene.Nr ? 2 : scene.Numerical ? 1 : 0, NWorm = scene.Worms.Length,
            LightSpeed = (float)Math.Max(0, lightSpeed), HistW = scene.HistW, HistK = scene.HistK, HistLead = scene.HistLead,
            Chart = pl.Chart, ChartBody = pl.ChartBody, Universe = pl.Universe, CamSheet = pl.Sheet,
        };
    }

    /// <summary>What a final render used (bodies, mode, size, steps, times): the preview's <c>LastFinalRender</c>.</summary>
    internal static string FinalSummary(SceneData scene, int w, int h, int steps, double compileMs, double gpuMs) =>
        $"{scene.BodyList.Count} bodies, {(scene.Nr ? $"solved spacetime ({(int)scene.NrHeader[1]} slices)" : scene.Numerical ? $"numerical field {(scene.FieldN > 0 ? $"{scene.FieldN}³" : "(punctures only)")}" : "superposed")}, {w}×{h}, {steps} steps, compile {compileMs:0} ms, GPU {gpuMs:0} ms";

    /// <summary>Point a shader build's message at the files it names (the generated code uses #line with the file name).</summary>
    internal static void AssignShaderErrors(IReadOnlyList<CustomLayer> order, string? error)
    {
        foreach (var c in order)
        {
            var file = Path.GetFileName(c.Path);
            c.Error = error is null ? null
                : error.Contains(file, StringComparison.Ordinal) ? string.Join("\n", error.Split('\n').Where(l => l.Contains(file, StringComparison.Ordinal) || l.TrimStart().StartsWith('^') || l.Length < 2).Take(12))
                : order.Count == 1 ? error : c.Error;
        }
    }

    // ── Headless frames ──────────────────────────────────────────────────────
    /// <summary>
    /// Render one frame of the scene as it is now. Final settings: 1400 steps (2800 with a wormhole), high quality, and
    /// with <see cref="FrameSettings.Numerical"/> the numerical field, or the solved spacetime's light when one is
    /// current. A custom layer's shader is built before the frame; if it does not compile, the frame fails with the
    /// compiler's message (the layer is never silently left out). Pixels are BGRA with alpha 255.
    /// </summary>
    public async Task<(byte[] Bgra, int Width, int Height, string Summary)> RenderAsync(IRenderScene scene, FrameSettings settings)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Rendering needs Metal (macOS).");
        return await RenderOnMetalAsync(scene, settings);
    }

    /// <summary>The meter's reading for the last frame rendered with <see cref="IRenderScene.AutoExposure"/>; null after
    /// one without.</summary>
    public MeterReading? LastMeter { get; private set; }

    /// <summary>A film's exposure lag (Ruling DY): set by whoever renders consecutive frames of a film (mograph film), so
    /// that the metered exposure follows the scene with about a second's lag instead of jumping frame to frame. Null —
    /// the default, and what a still uses — exposes every frame as metered.</summary>
    public ExposureSmoother? Smoothing { get; set; }

    /// <summary>The exposure a metered frame at film time <paramref name="time"/> is rendered at: the reading itself
    /// without a smoother, otherwise the smoother's lagged stops with the reading kept as
    /// <see cref="MeterReading.Unsmoothed"/>.</summary>
    internal static MeterReading Settle(ExposureSmoother? smoothing, MeterReading m, double time)
    {
        if (smoothing is null) return m;
        var stops = smoothing.Next(time, m.Stops);
        return stops == m.Stops ? m : m with { Stops = stops, Unsmoothed = m.Stops };
    }

    /// <summary>The meter's pass is rendered at the frame's size over this: every pixel of the frame at half size a side,
    /// a quarter of the frame's rays (Ruling DQ's full-frame meter, at a quarter of the frame's cost).</summary>
    public const int MeterDivisor = 2;

    /// <summary>The frame's linear radiance before exposure, tone curve or clamp: the meter's pass, at the settings' size.
    /// Four floats a pixel (rgb and 1), rows top down.</summary>
    public async Task<(float[] Rgba, int Width, int Height)> RenderLinearAsync(IRenderScene scene, FrameSettings settings)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Rendering needs Metal (macOS).");
        var (metal, data, steps) = await PrepareAsync(scene, settings, settings.Width, settings.Height);
        return (await LinearAsync(metal, scene, settings, data, steps, settings.Width, settings.Height), settings.Width, settings.Height);
    }

    [SupportedOSPlatform("macos")]
    async Task<float[]> LinearAsync(MetalKerrRenderer metal, IRenderScene scene, FrameSettings settings, SceneData data, int steps, int w, int h)
    {
        var u = Uniforms(scene, w, h, steps, data, settings.Guides, debugRays: -1);
        if (_linearTexture == 0 || _lw != w || _lh != h)
        {
            ReleaseLinear();
            _linearSurface = Native.CreateIOSurface(w, h, linear: true);
            if (_linearSurface == 0) throw new InvalidOperationException($"Could not allocate a {w}×{h} float IOSurface.");
            _linearTexture = metal.CreateTexture(_linearSurface, w, h, linear: true);
            if (_linearTexture == 0) throw new InvalidOperationException($"Could not make a {w}×{h} float Metal texture.");
            (_lw, _lh) = (w, h);
        }
        var texture = _linearTexture;
        await Task.Run(() => metal.Render(texture, w, h, u, data));
        return ReadFloats(_linearSurface, w, h);
    }

    [SupportedOSPlatform("macos")]
    async Task<(byte[] Bgra, int Width, int Height, string Summary)> RenderOnMetalAsync(IRenderScene scene, FrameSettings settings)
    {
        int w = settings.Width, h = settings.Height;
        var sw = Stopwatch.StartNew();
        var (metal, data, steps) = await PrepareAsync(scene, settings, w, h);
        var compileMs = sw.Elapsed.TotalMilliseconds;
        var u = Uniforms(scene, w, h, steps, data, settings.Guides);
        LastMeter = null;
        var meterNote = "";
        if (scene.AutoExposure)
        {
            // Ruling DQ: the frame's own linear radiance, every pixel at half size, sets its exposure
            var t = Stopwatch.StartNew();
            int mw = Math.Max(2, w / MeterDivisor), mh = Math.Max(2, h / MeterDivisor);
            var m = Settle(Smoothing, ExposureMeter.Read(await LinearAsync(metal, scene, settings, data, steps, mw, mh)), scene.Time);
            LastMeter = m;
            u.Expo = (float)m.Stops;
            meterNote = $"; metered {m.Unsmoothed ?? m.Stops:0.000} stops{(m.HighlightLimited ? " (highlights)" : "")} on {mw}×{mh} in {t.Elapsed.TotalMilliseconds:0} ms"
                + (m.Unsmoothed is null ? "" : $", exposed at {m.Stops:0.000} (lagged)");
        }
        var texture = Target(metal, w, h);
        var gpuMs = await Task.Run(() => metal.Render(texture, w, h, u, data));
        return (ReadBgra(_surface, w, h), w, h, FinalSummary(data, w, h, steps, compileMs, gpuMs) + meterNote);
    }

    /// <summary>Compile the scene for a final frame (fetching the solved light when asked), and build the custom layers'
    /// shader when it changed. Returns the renderer, the scene's data and the ray steps.</summary>
    [SupportedOSPlatform("macos")]
    async Task<(MetalKerrRenderer Metal, SceneData Data, int Steps)> PrepareAsync(IRenderScene scene, FrameSettings settings, int w, int h)
    {
        if (w < 2 || h < 2 || w > 16384 || h > 16384) throw new ArgumentException($"A frame is 2 to 16384 pixels a side, not {w}×{h}.");
        var sw = Stopwatch.StartNew();
        var numerical = settings.Final && settings.Numerical;
        var data = await CompileAsync(scene, highQuality: true, numerical);
        data.Nr = false;
        if (numerical) await FetchSolvedLightAsync(scene, data, sw);
        var steps = settings.Steps ?? (settings.Final ? FinalSteps : SettledSteps) * (data.WormList.Count > 0 ? 2 : 1);
        var metal = _metal ??= await Task.Run(() => new MetalKerrRenderer());
        if (data.CustomKey != metal.CompiledKey)
        {
            var (source, key, order) = (data.CustomSource, data.CustomKey, data.CustomOrder.ToList());
            string? error;
            try { error = await Task.Run(() => metal.Build(source, key)); }
            catch (Exception ex) { error = ex.Message; }
            AssignShaderErrors(order, error);
            if (error is not null) throw new InvalidOperationException("A custom shader layer did not compile, so the frame was not rendered:\n" + error);
        }
        return (metal, data, steps);
    }

    [SupportedOSPlatform("macos")]
    nint Target(MetalKerrRenderer metal, int w, int h)
    {
        if (_texture != 0 && _w == w && _h == h) return _texture;
        ReleaseTarget();
        _surface = Native.CreateIOSurface(w, h);
        if (_surface == 0) throw new InvalidOperationException($"Could not allocate a {w}×{h} IOSurface.");
        _texture = metal.CreateTexture(_surface, w, h);
        if (_texture == 0) throw new InvalidOperationException($"Could not make a {w}×{h} Metal texture.");
        (_w, _h) = (w, h);
        return _texture;
    }

    [SupportedOSPlatform("macos")]
    void ReleaseLinear()
    {
        if (_linearTexture != 0) ObjC.Release(_linearTexture);
        if (_linearSurface != 0) Native.CFRelease(_linearSurface);
        _linearTexture = _linearSurface = 0; _lw = _lh = 0;
    }

    /// <summary>A float IOSurface's pixels as tightly packed RGBA floats.</summary>
    internal static float[] ReadFloats(nint surface, int w, int h)
    {
        var f = new float[w * h * 4];
        if (IOSurfaceLock(surface, 1 /* read-only */, 0) != 0) throw new InvalidOperationException("Could not lock the meter's frame.");
        try
        {
            var src = IOSurfaceGetBaseAddress(surface); var stride = (int)IOSurfaceGetBytesPerRow(surface);
            for (var y = 0; y < h; y++) Marshal.Copy(src + y * stride, f, y * w * 4, w * 4);
        }
        finally { IOSurfaceUnlock(surface, 1, 0); }
        return f;
    }

    [SupportedOSPlatform("macos")]
    void ReleaseTarget()
    {
        if (_texture != 0) ObjC.Release(_texture);
        if (_surface != 0) Native.CFRelease(_surface);
        _texture = _surface = 0; _w = _h = 0;
    }

    /// <summary>An IOSurface's pixels as tightly packed BGRA rows, alpha set to 255 (the kernel leaves it unused).</summary>
    internal static byte[] ReadBgra(nint surface, int w, int h)
    {
        var bgra = new byte[w * h * 4];
        if (IOSurfaceLock(surface, 1 /* read-only */, 0) != 0) throw new InvalidOperationException("Could not lock the frame.");
        try
        {
            var src = IOSurfaceGetBaseAddress(surface); var stride = (int)IOSurfaceGetBytesPerRow(surface);
            for (var y = 0; y < h; y++) Marshal.Copy(src + y * stride, bgra, y * w * 4, w * 4);
        }
        finally { IOSurfaceUnlock(surface, 1, 0); }
        for (var x = 3; x < bgra.Length; x += 4) bgra[x] = 255;
        return bgra;
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsMacOS()) return;
        ReleaseTarget();
        ReleaseLinear();
        _metal?.Dispose(); _metal = null;
    }

    const string IOSurfaceLib = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    [DllImport(IOSurfaceLib)] static extern int IOSurfaceLock(nint surface, uint options, nint seed);
    [DllImport(IOSurfaceLib)] static extern int IOSurfaceUnlock(nint surface, uint options, nint seed);
    [DllImport(IOSurfaceLib)] static extern nint IOSurfaceGetBaseAddress(nint surface);
    [DllImport(IOSurfaceLib)] static extern nuint IOSurfaceGetBytesPerRow(nint surface);
}
