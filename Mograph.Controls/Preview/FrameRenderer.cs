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
        using (FrameProfile.Span("render.prepare")) s.Prepare?.Invoke(s.Time);
        var g = GravityFor(s, numerical);
        var (layers, camera, time) = (s.Layers, s.Camera, s.Time);
        SceneData scene;
        using (FrameProfile.Span("render.compile"))
            scene = numerical ? await Task.Run(() => _compiler.Compile(layers, camera, time, highQuality, g)) : _compiler.Compile(layers, camera, time, highQuality, g);
        s.Bodies = scene.BodyList;
        var at = s.CameraAt;
        using var track = FrameProfile.Span("render.track");
        // nothing is edited while the path is walked: the simulation need not check its inputs at each of its steps
        using var held = s.HoldMotion?.Invoke();
        s.Place = Gravity.Track(scene.BodyList, t => (at is null ? s.Camera : at(t)).Position.ToVector3(), s.Time, g.LightSpeed, at is not null, scene.WormList,
            s.WormholesThen is { } then && scene.WormList.Count > 0 ? t => then(t, scene.WormList) : null, at is null ? null : s.CameraRides);
        if (UsesFloatingOrigin(s, scene, numerical))
        {
            // after the path is walked (it needs the world's bodies and mouths): every GPU position about the camera
            scene.Nr = false;   // a solved spacetime's light is only fetched for a numerical frame, which never gets here
            var c = s.Camera.Position;
            using (FrameProfile.Span("render.rebase")) scene.Rebase(new D3(c.X, c.Y, c.Z));
        }
        return scene;
    }

    /// <summary>Whether a frame has a floating origin (Ruling 10): its camera opts in, and nothing in it is on the world's
    /// grid: not the numerical modes (their field and solved slices are), nor a custom spacetime layer (its metric is
    /// written in world coordinates).</summary>
    internal static bool UsesFloatingOrigin(IRenderScene s, SceneData scene, bool numerical) =>
        s.FloatingOrigin && !numerical && !scene.Numerical && s.Spacetime is null;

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
            var dt = (float)((time + e - Math.Max(0, time - e)) * lightSpeed);
            // with a floating origin the camera is far out: its float position is ~200 m coarse at 3,000 units, so the
            // difference is taken in double there (Task 1 review; without an origin the bytes are as before)
            var v = scene.Origin is { X: 0, Y: 0, Z: 0 }
                ? (at(time + e).Position.ToVector3() - at(Math.Max(0, time - e)).Position.ToVector3()) / dt
                : (at(time + e).Position - at(Math.Max(0, time - e)).Position).ToVector3() / dt;
            if (v.LengthSquared() > 1e-12f) vel = new System.Numerics.Vector4(v, 1);
        }
        if (debugRays != 0) vel = System.Numerics.Vector4.Zero;   // the ray check compares with a camera at rest
        var pl = s.Place;
        // through a wormhole the keyed pose is carried to where the camera really is
        System.Numerics.Vector4 Dir(System.Numerics.Vector4 v) => pl.Carry.IsIdentity ? v : new(System.Numerics.Vector3.TransformNormal(new(v.X, v.Y, v.Z), pl.Carry), v.W);
        var (xyz, _, _, _) = Carried(s);
        var o = scene.Origin; var floating = o.X != 0 || o.Y != 0 || o.Z != 0;
        // with a floating origin the camera is its offset from it, in double (zero unless a wormhole carried it)
        if (floating)
            xyz = pl.Carry.IsIdentity ? new System.Numerics.Vector3((float)(cam.Position.X - o.X), (float)(cam.Position.Y - o.Y), (float)(cam.Position.Z - o.Z))
                : new System.Numerics.Vector3((float)(xyz.X - o.X), (float)(xyz.Y - o.Y), (float)(xyz.Z - o.Z));
        return new KerrUniforms
        {
            Origin = floating ? new System.Numerics.Vector4((float)o.X, (float)o.Y, (float)o.Z, 1) : default,
            X = new System.Numerics.Vector4(xyz, 0), U = Dir(vel), EF = Dir(F.ToVector4()), ER = Dir(R.ToVector4()), EU = Dir(Up.ToVector4()), Res = new System.Numerics.Vector2(w, h),
            CamShift = (float)pl.TimeShift,
            TanY = (float)Math.Tan(cam.Fov * D2R / 2), Time = (float)time, Expo = (float)s.Exposure,
            Steps = steps, Guides = guides ?? s.ShowGuides ? 1 : 0, Grade = s.Grade ? 1 : 0,
            FieldLoX = scene.FieldLo.X, FieldLoY = scene.FieldLo.Y, FieldLoZ = scene.FieldLo.Z, FieldH = scene.FieldH, FieldN = scene.FieldN,
            Stars = StarFieldLayer.Level(scene.Stars, scene.StarsFloor, scene.StarsFade, s.Exposure), Debug = debugRays, NBody = scene.Bodies.Length, NDisk = scene.Disks.Length, Numerical = scene.Nr ? 2 : scene.Numerical ? 1 : 0, NWorm = scene.Worms.Length,
            LightSpeed = (float)Math.Max(0, lightSpeed), HistW = scene.HistW, HistK = scene.HistK, HistLead = scene.HistLead,
            Chart = pl.Chart, ChartBody = pl.ChartBody, Universe = pl.Universe, CamSheet = pl.Sheet,
        };
    }

    /// <summary>The swarm's buffers for a frame of height h (Swarm.SwarmPack), or none.</summary>
    internal static Swarm.SwarmGpu PackSwarm(IRenderScene s, SceneData scene, int h)
    {
        if (s.Swarm is not { } rt || !rt.Layer.Visible || rt.Layer.Opacity <= 0 || s.Place.Universe != 0) return Mograph.Controls.Swarm.SwarmGpu.Empty;
        var cam = s.Camera.Position; var pix = 2 * Math.Tan(s.Camera.Fov * D2R / 2) / h;
        return Mograph.Controls.Swarm.SwarmPack.Pack(rt, s.Time, scene.Origin, new D3(cam.X, cam.Y, cam.Z), pix, Math.Max(s.LightSpeed, 1e-9), scene.Lights,
            scene.WormList.Count > 0 ? s.Place.TimeShift : 0, [.. scene.BodyList.Where(b => b.IsHole).Select(b => (D3.From(b.Centre), b.M))]);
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

    [SupportedOSPlatform("macos")]
    async Task<(byte[] Bgra, int Width, int Height, string Summary)> RenderOnMetalAsync(IRenderScene scene, FrameSettings settings)
    {
        int w = settings.Width, h = settings.Height;
        if (w < 2 || h < 2 || w > 16384 || h > 16384) throw new ArgumentException($"A frame is 2 to 16384 pixels a side, not {w}×{h}.");
        var sw = Stopwatch.StartNew();
        var numerical = settings.Final && settings.Numerical;
        SceneData data;
        using (FrameProfile.Span("render.compileAsync (prepare+compile+track)")) data = await CompileAsync(scene, highQuality: true, numerical);
        data.Nr = false;
        if (numerical) await FetchSolvedLightAsync(scene, data, sw);
        var compileMs = sw.Elapsed.TotalMilliseconds;
        var steps = settings.Steps ?? (settings.Final ? FinalSteps : SettledSteps) * (data.WormList.Count > 0 ? 2 : 1);
        KerrUniforms u;
        using (FrameProfile.Span("render.uniforms")) u = Uniforms(scene, w, h, steps, data, settings.Guides);
        using (FrameProfile.Span("render.swarm")) data.Swarm = PackSwarm(scene, data, h);

        var pipelineSpan = FrameProfile.Span("render.pipeline");
        var metal = _metal ??= await Task.Run(() => new MetalKerrRenderer());
        if (data.CustomKey != metal.CompiledKey)
        {
            FrameProfile.Count("render.pipeline.build");
            var (source, key, order) = (data.CustomSource, data.CustomKey, data.CustomOrder.ToList());
            string? error;
            try { error = await Task.Run(() => metal.Build(source, key)); }
            catch (Exception ex) { error = ex.Message; }
            AssignShaderErrors(order, error);
            if (error is not null) throw new InvalidOperationException("A custom shader layer did not compile, so the frame was not rendered:\n" + error);
        }
        pipelineSpan.Dispose();
        nint texture;
        using (FrameProfile.Span("render.target")) texture = Target(metal, w, h);
        double gpuMs;
        using (FrameProfile.Span("render.encode+dispatch+wait")) gpuMs = await Task.Run(() => metal.Render(texture, w, h, u, data));
        if (FrameProfile.On) FrameProfile.Add("gpu.dispatch (GPUEnd-GPUStart)", gpuMs);
        byte[] bgra;
        using (FrameProfile.Span("render.readback")) bgra = ReadBgra(_surface, w, h);
        return (bgra, w, h, FinalSummary(data, w, h, steps, compileMs, gpuMs));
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
        _metal?.Dispose(); _metal = null;
    }

    const string IOSurfaceLib = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    [DllImport(IOSurfaceLib)] static extern int IOSurfaceLock(nint surface, uint options, nint seed);
    [DllImport(IOSurfaceLib)] static extern int IOSurfaceUnlock(nint surface, uint options, nint seed);
    [DllImport(IOSurfaceLib)] static extern nint IOSurfaceGetBaseAddress(nint surface);
    [DllImport(IOSurfaceLib)] static extern nuint IOSurfaceGetBytesPerRow(nint surface);
}
