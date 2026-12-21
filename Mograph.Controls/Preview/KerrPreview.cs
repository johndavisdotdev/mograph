using System.Globalization;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview;

public enum PreviewQuality { Fast, Balanced, Sharp }
public enum CameraNavigation { Orbit, Fly }

/// <summary>
/// Realtime Kerr black-hole preview. On macOS a Metal compute kernel ray-traces into an IOSurface, which is handed to
/// Avalonia's compositor through <see cref="CompositionDrawingSurface"/>; no pixels cross the CPU. The preview renders at
/// a reduced scale while things move, steered by GPU time, and once more at full quality when the view settles.
/// </summary>
public partial class KerrPreview : Control, IRenderScene
{
    const double D2R = Math.PI / 180;

    public static readonly StyledProperty<KerrCamera> CameraProperty = AvaloniaProperty.Register<KerrPreview, KerrCamera>(nameof(Camera), KerrCamera.Default, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> ExposureProperty = AvaloniaProperty.Register<KerrPreview, double>(nameof(Exposure));
    /// <summary>Draw the editor's ground grid (off for exports and offline bakes).</summary>
    public static readonly StyledProperty<bool> ShowGuidesProperty = AvaloniaProperty.Register<KerrPreview, bool>(nameof(ShowGuides), true);
    public bool ShowGuides { get => GetValue(ShowGuidesProperty); set => SetValue(ShowGuidesProperty, value); }
    /// <summary>The Keystone swarm (drawn by headless renders; the preview leaves it out).</summary>
    public Swarm.SwarmRuntime? Swarm { get; set; }
    bool _floatingOrigin;
    /// <summary>The active camera's floating origin (Ruling 10); see <see cref="IRenderScene.FloatingOrigin"/>.</summary>
    public bool FloatingOrigin { get => _floatingOrigin; set { if (_floatingOrigin == value) return; _floatingOrigin = value; Invalidate(); } }
    public static readonly StyledProperty<bool> GradeProperty = AvaloniaProperty.Register<KerrPreview, bool>(nameof(Grade), true);
    public static readonly StyledProperty<double> TimeProperty = AvaloniaProperty.Register<KerrPreview, double>(nameof(Time));
    public static readonly StyledProperty<PreviewQuality> QualityProperty = AvaloniaProperty.Register<KerrPreview, PreviewQuality>(nameof(Quality), PreviewQuality.Balanced);
    public static readonly StyledProperty<CameraNavigation> NavigationProperty = AvaloniaProperty.Register<KerrPreview, CameraNavigation>(nameof(Navigation), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> FlySpeedProperty = AvaloniaProperty.Register<KerrPreview, double>(nameof(FlySpeed), 1);
    /// <summary>Scene units per film second. Light takes time to arrive (0: everything is seen at once).</summary>
    /// <summary>Scene units per film second; always finite (at least 0.5).</summary>
    public static readonly StyledProperty<double> LightSpeedProperty = AvaloniaProperty.Register<KerrPreview, double>(nameof(LightSpeed), 10, coerce: (_, v) => RenderScene.ClampLightSpeed(v));
    public double LightSpeed { get => GetValue(LightSpeedProperty); set => SetValue(LightSpeedProperty, value); }
    /// <summary>Render setting: final renders solve the field equations numerically instead of superposing the bodies.</summary>
    public static readonly StyledProperty<bool> RenderNumericalProperty = AvaloniaProperty.Register<KerrPreview, bool>(nameof(RenderNumerical));
    public bool RenderNumerical { get => GetValue(RenderNumericalProperty); set => SetValue(RenderNumericalProperty, value); }
    /// <summary>Render setting: field grid nodes per side for the numerical solve.</summary>
    public static readonly StyledProperty<int> FieldResolutionProperty = AvaloniaProperty.Register<KerrPreview, int>(nameof(FieldResolution), 96);
    public int FieldResolution { get => GetValue(FieldResolutionProperty); set => SetValue(FieldResolutionProperty, value); }
    public static readonly DirectProperty<KerrPreview, string> StatusProperty = AvaloniaProperty.RegisterDirect<KerrPreview, string>(nameof(Status), o => o.Status);

    public KerrCamera Camera { get => GetValue(CameraProperty); set => SetValue(CameraProperty, value); }
    /// <summary>Dimensionless spin a/M.</summary>
    /// <summary>Peak disk temperature in kelvin before shifts.</summary>
    /// <summary>Stops of exposure.</summary>
    public double Exposure { get => GetValue(ExposureProperty); set => SetValue(ExposureProperty, value); }
    /// <summary>How fast the disk texture turns, in M of coordinate time per second of film.</summary>
    public bool Grade { get => GetValue(GradeProperty); set => SetValue(GradeProperty, value); }
    /// <summary>Film time in seconds; drives the disk's rotation.</summary>
    public double Time { get => GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public PreviewQuality Quality { get => GetValue(QualityProperty); set => SetValue(QualityProperty, value); }
    public CameraNavigation Navigation { get => GetValue(NavigationProperty); set => SetValue(NavigationProperty, value); }
    public double FlySpeed { get => GetValue(FlySpeedProperty); set => SetValue(FlySpeedProperty, value); }

    string _status = "Starting…";
    /// <summary>Camera coordinates, scene constants and render state, for a heads-up display.</summary>
    public string Status { get => _status; private set => SetAndRaise(StatusProperty, ref _status, value); }

    /// <summary>The user moved the camera with the mouse or keyboard (not through the <see cref="Camera"/> property).</summary>
    public event Action<KerrCamera>? CameraEdited;

    static KerrPreview()
    {
        FocusableProperty.OverrideDefaultValue<KerrPreview>(true);
        ClipToBoundsProperty.OverrideDefaultValue<KerrPreview>(true);
    }

    public KerrPreview()
    {
        Cursor = new Cursor(StandardCursorType.SizeAll);
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
        Layers.Changed += (_, _) => Invalidate();
    }

    /// <summary>Meshes, lights and custom shaders drawn into the black-hole scene, bottom to top.</summary>
    public LayerStack Layers { get; } = new();

    /// <summary>A rebuild of the shader for the custom layers finished: null when it compiled, else the compiler's message.</summary>
    public event Action<string?>? ShaderBuilt;

    /// <summary>Compiles the layers and fills the kernel's uniforms, as headless frames do (the GPU work is the backend's).</summary>
    readonly FrameRenderer _frames = new();
    string? _buildingKey, _attemptedKey;

    // ── State ────────────────────────────────────────────────────────────────
    /// <summary>The visible spacetime layer that bends the rays (the black hole), or null for the flat scene.</summary>
    public CustomLayer? Spacetime => RenderScene.SpacetimeOf(Layers);
    /// <summary>The spacetime's spin parameter a/M, if it has one (0 otherwise). Used to keep the camera off the ring
    /// singularity and to pace navigation by the distance from the horizon.</summary>
    public double Spin => RenderScene.SpinOf(Spacetime);
    KerrConstants _k => Spacetime is null ? new KerrConstants(0, 0, 0) : KerrMath.Constants(Spin);
    KerrCamera KeepOutside(KerrCamera c)
    {
        // a camera moved by hand does not go through mid-throat (a keyed path does: see Gravity.Track)
        if (Place.Carry.IsIdentity)
            foreach (var w in _worms)
                for (var sd = 0; sd < 2; sd++)
                {
                    var m = w.Mouth(sd).C; var d = new D3(c.Position.X - m.X, c.Position.Y - m.Y, c.Position.Z - m.Z); var rin = w.RhoIn * 1.0001;
                    if (d.Length >= rin) continue;
                    var n = d.Length > 1e-9 ? d.Normalized : D3.Axis(0);
                    c = c with { Position = new Vec3(m.X + n.X * rin, m.Y + n.Y * rin, m.Z + n.Z * rin) };
                }
        return Spacetime is null ? c : KerrMath.KeepOutside(c, Spin);
    }
    /// <summary>The camera at another film time (its animation), for its velocity and worldline; null when it is not animated.</summary>
    public Func<double, KerrCamera>? CameraAt { get; set; }
    /// <summary>The wormholes of the picture as they were at an earlier film time (mouths that fall move): the camera's
    /// path is followed against these. Null: as they are now.</summary>
    public Func<double, IReadOnlyList<WormholeState>, IReadOnlyList<WormholeState>>? WormholesThen { get; set; }
    public Func<int, double, Crossing?>? CameraRides { get; set; }
    public Func<IDisposable>? HoldMotion { get; set; }
    /// <summary>Called on the UI thread before each frame is built, with its film time (the simulation places the free meshes).</summary>
    public Action<double>? Prepare { get; set; }
    /// <summary>The solved spacetime's light data at a film time, when a solve is current; final renders with the
    /// numerical option trace through it.</summary>
    public Func<double, (float[] Header, Half[] Data)?>? SolvedLight { get; set; }
    /// <summary>The solved spacetime holds the scene's wormholes (so final renders may use its light paths with them).</summary>
    public bool SolvedHoldsWormholes { get; set; }
    /// <summary>A line about the free-fall simulation for the status bar.</summary>
    public string MotionNote { get; set; } = "";
    /// <summary>A mesh's object-to-world at another film time (its animation), for what each ray sees of it.</summary>
    public Func<MeshLayer, double, System.Numerics.Matrix4x4>? TransformAt { get; set; }
    /// <summary>Whether a mesh went through a wormhole between two film times.</summary>
    public Func<MeshLayer, double, double, bool>? JumpedBetween { get; set; }
    /// <summary>Where the camera is in the extended spacetime, from its path so far (updated every frame).</summary>
    public CameraPlace Place { get; set; } = CameraPlace.Outside;
    /// <summary>The massive bodies as last compiled.</summary>
    public IReadOnlyList<GravityBody> Bodies { get; set; } = [];
    bool _finalRender;
    /// <summary>The pixels a final render is made at (a film's frame size), whatever the viewport's; null: the viewport's
    /// size at twice its pixel density.</summary>
    public Avalonia.PixelSize? FinalSize { get; set; }
    string? _finalPending;
    /// <summary>What the last final render used (bodies, mode, size), for logs.</summary>
    public string LastFinalRender { get; private set; } = "";
    /// <summary>Where the camera was when the solved light was last asked for (read off the UI thread).</summary>
    public D3 LightCamera { get; set; }
    /// <summary>The compiled scene's bodies, in the order the kernel indexes them (for the holes' tracks in the solved light).</summary>
    public IReadOnlyList<string> LightBodyIds { get; set; } = [];
    /// <summary>Why the GPU preview stopped, if it did.</summary>
    public string? Failure => _failure;

    internal GravitySettings GravityFor(bool numerical) => FrameRenderer.GravityFor(this, numerical);
    string? _failure;
    IGpuBackend? _backend;
    bool _dirty = true, _hqDone, _frameRequested, _rendering;
    DateTime _lastChange = DateTime.UtcNow;
    double _dyn = 0.5, _frameMs = 16, _fps = 60;
    TimeSpan? _lastTick;
    Point? _drag;
    readonly HashSet<Key> _held = [];

    interface IGpuBackend : IDisposable { Task<double> RenderAsync(int w, int h, KerrUniforms u, SceneData scene); void Resize(Size size); string CompiledKey { get; } Task<string?> BuildAsync(string source, string key); (nint Surface, int W, int H) LastFrame { get; } }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != StatusProperty && change.Property != NavigationProperty && change.Property.OwnerType == typeof(KerrPreview)) Invalidate();
        if (change.Property == NavigationProperty) Cursor = new Cursor(Navigation == CameraNavigation.Fly ? StandardCursorType.Cross : StandardCursorType.SizeAll);
    }

    /// <summary>Ask for a new frame; the preview drops to its moving resolution until things settle.</summary>
    public void Invalidate() { _gen++; _dirty = true; _hqDone = false; _lastChange = DateTime.UtcNow; RequestFrame(); }
    int _gen;   // bumped by every invalidation, so a frame that was already under way does not count as current

    void RequestFrame()
    {
        if (_frameRequested || _backend is null) return;
        _frameRequested = true;
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!OperatingSystem.IsMacOS()) { _failure = "The Metal preview runs on macOS. This platform shows the timeline only."; InvalidateVisual(); return; }
        try { _backend = await MetalBackend.CreateAsync(this); _backend.Resize(Bounds.Size); Invalidate(); }
        catch (Exception ex) { _failure = ex.Message; Status = "Preview unavailable"; InvalidateVisual(); }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _backend?.Dispose(); _backend = null;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); _backend?.Resize(e.NewSize); Invalidate(); }

    public override void Render(DrawingContext g)
    {
        // The Metal image is a child composition visual above this; we only paint the backdrop and any failure.
        g.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_failure is null) return;
        var ft = new FormattedText(_failure, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.Gray) { MaxTextWidth = Math.Max(10, Bounds.Width - 40), TextAlignment = TextAlignment.Center };
        g.DrawText(ft, new Point(20, (Bounds.Height - ft.Height) / 2));
    }

    // ── Frame loop ───────────────────────────────────────────────────────────
    async void OnFrame(TimeSpan now)
    {
        _frameRequested = false;
        var dt = _lastTick is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 0;
        _lastTick = now;
        if (FlyStep(dt)) _dirty = true;
        // while a fly key is held keep ticking, even on a frame that moved nothing (the first one has no elapsed time)
        var flying = Navigation == CameraNavigation.Fly && _held.Overlaps(FlyKeys);
        if (_backend is null || _rendering) { if (_dirty || !_hqDone) RequestFrame(); return; }

        var settled = !_dirty && !_hqDone && (DateTime.UtcNow - _lastChange).TotalMilliseconds > 260;
        if (!_dirty && !settled) { if (!_hqDone || flying) RequestFrame(); else _lastTick = null; return; }

        var (steps, hqSteps, hqScale) = Quality switch { PreviewQuality.Fast => (160, 360, .75), PreviewQuality.Sharp => (320, 800, 1.5), _ => (240, 560, 1.0) };
        var final = settled && _finalRender;
        if (settled && Environment.GetEnvironmentVariable("MOGRAPH_CAPTURE_DEBUG") == "1") Console.Error.WriteLine($"[frame] settled final={final} bounds={Bounds.Width}x{Bounds.Height}");
        if (final) { hqSteps = 1400; hqScale = 2; }
        // a ray through a wormhole goes on where one into a hole would end: it needs steps for both sides and the throat
        if (_worms.Count > 0) { steps = steps * 3 / 2; hqSteps *= 2; }
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var dpr = Math.Min(scaling, 2);
        var scale = final ? Math.Max(dpr, hqScale) : settled ? Math.Min(1, hqScale / dpr) * dpr : _dyn * dpr;
        int w = Math.Max(2, (int)Math.Round(Bounds.Width * scale)), h = Math.Max(2, (int)Math.Round(Bounds.Height * scale));
        if (final && FinalSize is { } fs) { w = fs.Width; h = fs.Height; }
        SceneData scene;
        _rendering = true;                                 // the compile may run in the background (a field solve)
        var gen = _gen;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { scene = await CompileAsync(settled, final && RenderNumerical); }
        catch (Exception ex) { Status = "Layers could not be prepared: " + ex.Message; _dirty = false; _rendering = false; return; }
        scene.Nr = false;
        if (final && RenderNumerical) await FrameRenderer.FetchSolvedLightAsync(this, scene, sw);
        var compileMs = sw.Elapsed.TotalMilliseconds;
        var u = Uniforms(w, h, settled ? hqSteps : steps, scene);
        RebuildShaderIfNeeded(scene);
        if (gen == _gen) _dirty = false;
        try
        {
            var gpuMs = await _backend.RenderAsync(w, h, u, scene);
            if (settled && gen == _gen) _hqDone = true;
            if (final) Console.Error.WriteLine($"[render] final frame {w}×{h}: {(scene.Nr ? $"solved spacetime, {(int)scene.NrHeader[1]} slices" : scene.Numerical ? "numerical field" : "superposed")}, GPU {gpuMs:0} ms");
            if (final) _finalPending = FrameRenderer.FinalSummary(scene, w, h, hqSteps, compileMs, gpuMs);
            else
            {
                // keep the moving preview near 40 fps: frame time steers the render scale
                _frameMs = .8 * _frameMs + .2 * Math.Max(gpuMs, dt * 1000);
                if (_frameMs > 26) _dyn = Math.Max(.18, _dyn * .93); else if (_frameMs < 17) _dyn = Math.Min(.85, _dyn * 1.04);
                if (dt > 0) _fps = .9 * _fps + .1 / dt;
            }
            var p = Camera.Position; var pl = Place;
            var holes = scene.BodyList.Count(b => b.IsHole);
            var geometry = Spacetime is { } stl ? $"{stl.Name} (custom spacetime)"
                : scene.BodyList.Count == 0 ? (scene.WormList.Count == 0 ? "flat space" : "")
                : $"{scene.BodyList.Count} {(scene.BodyList.Count == 1 ? "body" : "bodies")}{(holes > 0 ? $", {holes} black {(holes == 1 ? "hole" : "holes")}" : "")} · {(scene.Nr ? "solved spacetime" : scene.Numerical ? "numerical field" : scene.BodyList.Count > 1 || scene.WormList.Count > 0 ? "superposed" : "exact Kerr")}";
            if (Spacetime is null && scene.WormList.Count + scene.WormsLeftOut.Count > 0)
            {
                // the wormholes in the picture; the ones left out and why; and that the numerical modes do not hold them
                var mouthHoles = scene.WormList.Sum(wh => (wh.A.Mass >= wh.B / Math.PI ? 1 : 0) + (wh.Bm.Mass >= wh.B / Math.PI ? 1 : 0));
                geometry += (geometry.Length > 0 ? " · " : "") + (scene.WormList.Count == 1 ? "1 wormhole" : $"{scene.WormList.Count} wormholes")
                    + (mouthHoles > 0 ? $" ({mouthHoles} {(mouthHoles == 1 ? "mouth is a black hole" : "mouths are black holes")})" : "")
                    + (scene.WormsLeftOut.Count > 0 ? $" · left out: {string.Join(", ", scene.WormsLeftOut)} (mouths overlap, or more than {Wormholes.MaxOnGpu})" : "")
                    + (RenderNumerical && scene.WormList.Count > 0 ? " · numerical modes do not hold wormholes: superposed" : "");
            }
            var clock = scene.BodyList.Count > 0 || CameraAt is not null ? $" · camera τ {pl.ProperTime:0.00} s{(pl.Superluminal ? " (path faster than light)" : "")}" : "";
            Status = $"x {p.X:0.00}  y {p.Y:0.00}  z {p.Z:0.00}   fov {Camera.Fov:0}°{pl.Where}\n" +
                     $"{geometry}{clock} · {(final ? $"final render {w}×{h}" : settled ? $"full quality {w}×{h}" : $"{Math.Round(_dyn * 100)}% preview · {Math.Round(_fps)} fps")} · GPU {gpuMs:0.0} ms" +
                     (Layers.Items.Count > 0 ? $"\n{Layers.Items.Count(l => l.Visible)} layers · {scene.Tris.Length * (scene.U.NInst > 0 ? 1 : 0):N0} triangles · {scene.U.NLights} lights{(_buildingKey is not null ? " · compiling shader…" : "")}{(MotionNote.Length > 0 ? " · " + MotionNote : "")}" : "");
        }
        catch (Exception ex) { _failure = ex.Message; _backend?.Dispose(); _backend = null; InvalidateVisual(); return; }
        finally { _rendering = false; }
        if (_dirty || !_hqDone || (Navigation == CameraNavigation.Fly && _held.Overlaps(FlyKeys))) RequestFrame(); else _lastTick = null;
    }

    /// <summary>Recompile in the background when the custom layers' code changed; the old pipeline renders meanwhile.</summary>
    async void RebuildShaderIfNeeded(SceneData scene)
    {
        if (_backend is null || scene.CustomKey == _backend.CompiledKey || scene.CustomKey == _buildingKey || scene.CustomKey == _attemptedKey) return;
        var key = scene.CustomKey; var source = scene.CustomSource; var order = scene.CustomOrder.ToList();
        _buildingKey = key;
        string? error;
        try { error = await _backend.BuildAsync(source, key); }
        catch (Exception ex) { error = ex.Message; }
        _buildingKey = null; _attemptedKey = key;
        FrameRenderer.AssignShaderErrors(order, error);
        ShaderBuilt?.Invoke(error);
        Invalidate();
    }

    /// <summary>Compile the layers (a numerical field solve runs off the UI thread) and place the camera.</summary>
    internal async Task<SceneData> CompileAsync(bool highQuality, bool numerical)
    {
        var scene = await _frames.CompileAsync(this, highQuality, numerical);
        _worms = scene.WormList;
        return scene;
    }

    IReadOnlyList<WormholeState> _worms = [];

    /// <summary>Where the camera really is, and its forward, right and up: its pose, carried through the wormholes its
    /// path has gone through.</summary>
    internal (System.Numerics.Vector3 X, System.Numerics.Vector3 F, System.Numerics.Vector3 R, System.Numerics.Vector3 Up) Carried() => FrameRenderer.Carried(this);

    internal KerrUniforms Uniforms(int w, int h, int steps, SceneData scene, bool? guides = null) => FrameRenderer.Uniforms(this, w, h, steps, scene, guides, _debugRays);

    // ── Camera input ─────────────────────────────────────────────────────────
    // Left drag orbits the pivot (orbit mode) or looks around (fly mode). Right or middle drag, and a two-finger trackpad
    // drag, pan: the camera and its orbit pivot slide across the view so the scene follows the fingers. A mouse wheel,
    // ⌘/Ctrl + scroll and a pinch dolly toward the pivot (orbit) or change the field of view (fly).

    Vec3 _pivot;
    /// <summary>The point orbit mode circles and looks at. Panning moves it; double-click puts it back on the hole.</summary>
    public Vec3 OrbitPivot { get => _pivot; set => _pivot = value; }

    enum DragMode { Rotate, Pan }
    DragMode _dragMode;
    DateTime _trackpadUntil;

    void Edit(KerrCamera c) { c = KeepOutside(c); SetCurrentValue(CameraProperty, c); CameraEdited?.Invoke(c); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        if (e.ClickCount == 2 && props.IsLeftButtonPressed && Navigation == CameraNavigation.Orbit)
        {
            _pivot = default; Edit(KerrMath.LookAt(Camera)); e.Handled = true; return;
        }
        _dragMode = props.IsRightButtonPressed || props.IsMiddleButtonPressed ? DragMode.Pan : DragMode.Rotate;
        _drag = e.GetPosition(this); e.Pointer.Capture(this); e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _drag = null; e.Pointer.Capture(null); }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } last) return;
        var p = e.GetPosition(this); var dx = p.X - last.X; var dy = p.Y - last.Y; _drag = p;
        if (_dragMode == DragMode.Pan) { Pan(dx, dy); return; }
        var cam = Camera;
        if (Navigation == CameraNavigation.Orbit)
        {
            var rel = cam.Position - _pivot; var R = Math.Max(rel.Length, 1e-6);
            var az = Math.Atan2(rel.Y, rel.X) - dx * .006;
            var el = Math.Clamp(Math.Asin(Math.Clamp(rel.Z / R, -1, 1)) + dy * .006, -89.5 * D2R, 89.5 * D2R);
            cam = KerrMath.LookAt(cam with { Position = _pivot + new Vec3(R * Math.Cos(el) * Math.Cos(az), R * Math.Cos(el) * Math.Sin(az), R * Math.Sin(el)) }, _pivot);
        }
        else
        {
            var k = cam.Fov / 50 * .12;
            cam = cam with { Yaw = cam.Yaw - dx * k, Pitch = Math.Clamp(cam.Pitch - dy * k, -89.5, 89.5) };
        }
        Edit(cam);
    }

    /// <summary>Slide the camera (and the orbit pivot) so the scene moves by about (dx, dy) screen pixels.</summary>
    void Pan(double dx, double dy)
    {
        var cam = Camera; var (_, rt, up) = KerrMath.Basis(cam);
        // pixels → M at the depth being looked at: the pivot in orbit mode, the distance to the horizon in fly mode
        var depth = Navigation == CameraNavigation.Orbit
            ? (cam.Position - _pivot).Length
            : Math.Max(.5, Math.Abs(KerrMath.ToBL(cam.Position, Spin).R - _k.Horizon));
        var perPx = depth * 2 * Math.Tan(cam.Fov * D2R / 2) / Math.Max(1, Bounds.Height);
        var move = rt * (-dx * perPx) + up * (dy * perPx);
        var before = cam.Position;
        var next = KeepOutside(cam with { Position = cam.Position + move });
        _pivot += next.Position - before;   // the pivot moves with the camera, so the view direction is unchanged
        Edit(next);
    }

    void Dolly(double amount)
    {
        var cam = Camera;
        if (Navigation == CameraNavigation.Orbit)
        {
            var (r, _, _) = KerrMath.ToBL(cam.Position, Spin);
            var f = Math.Exp(-amount * .12 * Math.Clamp(Math.Abs(r - _k.Horizon) / r * 2, .15, 1));
            Edit(cam with { Position = _pivot + (cam.Position - _pivot) * f });
        }
        else Edit(cam with { Fov = Math.Clamp(cam.Fov * Math.Exp(-amount * .1), KerrMath.MinFov, 110) });
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        var d = e.Delta;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { Dolly(d.Y); return; }
        // A trackpad sends fractional or sideways deltas; a mouse wheel sends whole notches. Once a gesture looks like a
        // trackpad, keep treating it as one for a moment, so a stray whole-number event does not dolly mid-pan.
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < 1e-9;
        var now = DateTime.UtcNow;
        if (d.X != 0 || !Whole(d.Y)) _trackpadUntil = now.AddMilliseconds(350);
        if (now < _trackpadUntil) { _trackpadUntil = now.AddMilliseconds(350); Pan(d.X * 12, d.Y * 12); }
        else Dolly(d.Y);
    }

    void OnMagnify(object? sender, PointerDeltaEventArgs e) { Dolly(e.Delta.X * 8); e.Handled = true; }

    static readonly Key[] FlyKeys = [Key.W, Key.A, Key.S, Key.D, Key.Q, Key.E];

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None)
        {
            Navigation = Navigation == CameraNavigation.Orbit ? CameraNavigation.Fly : CameraNavigation.Orbit;
            if (Navigation == CameraNavigation.Orbit) Edit(KerrMath.LookAt(Camera, _pivot));
            e.Handled = true;
        }
        else if (FlyKeys.Contains(e.Key) && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            if (_held.Add(e.Key) && !_frameRequested) _lastTick = null;   // key repeats must not reset the clock mid-flight
            if (Navigation != CameraNavigation.Fly) Navigation = CameraNavigation.Fly;
            RequestFrame(); e.Handled = true;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _held.Add(Key.LeftShift);
    }

    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); _held.Remove(e.Key); if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _held.Remove(Key.LeftShift); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); _held.Clear(); }

    bool FlyStep(double dt)
    {
        if (Navigation != CameraNavigation.Fly || dt <= 0 || !_held.Overlaps(FlyKeys)) return false;
        var cam = Camera; var (f, rt, up) = KerrMath.Basis(cam);
        var (r, _, _) = KerrMath.ToBL(cam.Position, Spin);
        var v = FlySpeed * Math.Max(.25, Math.Abs(r - _k.Horizon) * .7) * (_held.Contains(Key.LeftShift) ? 3 : 1) * dt;
        var m = new Vec3(0, 0, 0);
        if (_held.Contains(Key.W)) m += f; if (_held.Contains(Key.S)) m -= f;
        if (_held.Contains(Key.D)) m += rt; if (_held.Contains(Key.A)) m -= rt;
        if (_held.Contains(Key.E)) m += up; if (_held.Contains(Key.Q)) m -= up;
        if (m.Length == 0) return false;
        Edit(cam with { Position = cam.Position + m.Normalized * v });
        return true;
    }

    // ── macOS: Metal into IOSurfaces, presented by the compositor ─────────────
    [SupportedOSPlatform("macos")]
    sealed class MetalBackend : IGpuBackend
    {
        readonly MetalKerrRenderer _metal;
        readonly CompositionDrawingSurface _surface;
        readonly CompositionSurfaceVisual _visual;
        readonly ICompositionGpuInterop _interop;
        readonly Visual _host;
        readonly bool _automatic;
        readonly ICompositionImportedGpuSemaphore? _event;
        readonly nint _sharedEvent;
        ulong _eventValue;
        readonly Buffer?[] _buffers = new Buffer?[2];
        int _next;

        sealed class Buffer(nint surface, nint texture, ICompositionImportedGpuImage image, int w, int h) : IDisposable
        {
            public readonly nint Texture = texture; public readonly ICompositionImportedGpuImage Image = image; public readonly int W = w, H = h;
            public nint Surface => surface;
            public void Dispose() { Image.DisposeAsync(); ObjC.Release(Texture); Native.CFRelease(surface); }
        }

        MetalBackend(MetalKerrRenderer metal, Compositor compositor, ICompositionGpuInterop interop, Visual host)
        {
            _metal = metal; _interop = interop; _host = host;
            var caps = interop.GetSynchronizationCapabilities(KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef);
            _automatic = caps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.Automatic);
            if (!_automatic)
            {
                if (!caps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.TimelineSemaphores) ||
                    !interop.SupportedSemaphoreTypes.Contains(KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent))
                    throw new NotSupportedException($"The compositor cannot synchronise IOSurface images ({caps}).");
                _sharedEvent = ObjC.Send(metal.Device, ObjC.Sel("newSharedEvent"));
                _event = interop.ImportSemaphore(new PlatformHandle(_sharedEvent, KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent));
            }
            _surface = compositor.CreateDrawingSurface();
            _visual = compositor.CreateSurfaceVisual();
            _visual.Surface = _surface;
            ElementComposition.SetElementChildVisual(host, _visual);
        }

        public static async Task<IGpuBackend> CreateAsync(Visual host)
        {
            var compositor = ElementComposition.GetElementVisual(host)?.Compositor ?? throw new InvalidOperationException("The control has no compositor yet.");
            var interop = await compositor.TryGetCompositionGpuInterop()
                ?? throw new NotSupportedException("This renderer exposes no GPU interop. Start the app with the Metal rendering mode.");
            if (!interop.SupportedImageHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef))
                throw new NotSupportedException("The compositor cannot import IOSurfaces (it supports: " + string.Join(", ", interop.SupportedImageHandleTypes) + ").");
            var metal = await Task.Run(() => new MetalKerrRenderer()); // shader compile off the UI thread
            return new MetalBackend(metal, compositor, interop, host);
        }

        public void Resize(Size size) => _visual.Size = new System.Numerics.Vector2((float)size.Width, (float)size.Height);

        Buffer Acquire(int w, int h)
        {
            var b = _buffers[_next];
            if (b is { } existing && existing.W == w && existing.H == h) return existing;
            b?.Dispose();
            var surface = Native.CreateIOSurface(w, h);
            if (surface == 0) throw new InvalidOperationException($"Could not allocate a {w}×{h} IOSurface.");
            var texture = _metal.CreateTexture(surface, w, h);
            var image = _interop.ImportImage(new PlatformHandle(surface, KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef),
                new PlatformGraphicsExternalImageProperties { Width = w, Height = h, Format = PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm, TopLeftOrigin = true });
            return _buffers[_next] = new Buffer(surface, texture, image, w, h);
        }

        public string CompiledKey => _metal.CompiledKey;
        Buffer? _last;
        public (nint Surface, int W, int H) LastFrame => _last is { } b ? (b.Surface, b.W, b.H) : (0, 0, 0);
        public Task<string?> BuildAsync(string source, string key) => Task.Run(() => _metal.Build(source, key));

        public async Task<double> RenderAsync(int w, int h, KerrUniforms u, SceneData scene)
        {
            // Two buffers: write one while the compositor may still be showing the other.
            var buffer = Acquire(w, h);
            _next ^= 1;
            _last = buffer;
            var ms = await Task.Run(() => _metal.Render(buffer.Texture, w, h, u, scene));
            if (_automatic) await _surface.UpdateAsync(buffer.Image);
            else
            {
                // The GPU work is already complete, so signal from the CPU; the compositor signals the next value when done reading.
                var ready = ++_eventValue; var released = ++_eventValue;
                ObjC.Send(_sharedEvent, ObjC.Sel("setSignaledValue:"), (nuint)ready);
                await _surface.UpdateWithTimelineSemaphoresAsync(buffer.Image, _event!, ready, _event!, released);
            }
            return ms;
        }

        public void Dispose()
        {
            ElementComposition.SetElementChildVisual(_host, null);
            foreach (var b in _buffers) b?.Dispose();
            _surface.Dispose();
            _event?.DisposeAsync();
            ObjC.Release(_sharedEvent);
            _metal.Dispose();
        }
    }
}
