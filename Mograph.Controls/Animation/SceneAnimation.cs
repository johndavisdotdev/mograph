using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Timeline;

namespace Mograph.Controls.Animation;

/// <summary>A property of the scene that can be keyframed, with the curve that animates it.</summary>
public sealed class AnimatedProperty
{
    public required AnimationCurve Curve { get; init; }
    public required Func<IRenderScene, double> Get { get; init; }
    /// <summary>Scene properties write straight to the scene; camera components are assembled into one pose.</summary>
    public Action<IRenderScene, double>? Set { get; init; }
    /// <summary>Angles: a new key is unwrapped to the nearest turn of the curve so it never spins the long way round.</summary>
    public bool Angle { get; init; }
    /// <summary>The layer this property belongs to, or null for the camera and black-hole settings.</summary>
    public string? LayerId { get; init; }
    /// <summary>The camera this property belongs to: <c>main</c> on <c>cam.*</c>, the id on <c>cam.&lt;id&gt;.*</c> and <c>exposure.&lt;id&gt;</c>; null otherwise (the global exposure too).</summary>
    public string? CameraId { get; init; }
    public string Id => Curve.Id;
}

/// <summary>Every animatable property of the Kerr scene as one curve each: the camera's seven components and five scene settings.</summary>
public sealed class SceneAnimation
{
    /// <summary>The curves, read-only: they change only through this class, which keeps its index in step.</summary>
    public IReadOnlyList<AnimatedProperty> Properties => _props;
    readonly List<AnimatedProperty> _props;
    public IReadOnlyList<AnimationCurve> Curves => Current().Curves;

    // The lookups by curve id (the first of a duplicated id, as a search from the start finds): a frame's camera path
    // looks up a dozen curves at each of its thousands of steps. They may run on a worker thread (a numerical compile)
    // while the UI thread changes the curves, so: every change to _props is made under _gate and throws the index away;
    // an index is built under _gate from the list as it stands, never changed after, and published by a volatile write;
    // a lookup reads the published index without a lock. Its caches by what asks (a layer's parameter, a camera's seven
    // components in order, so that no id string is made per call) are concurrent maps that die with it.
    readonly object _gate = new();
    volatile Index? _index;

    sealed class Index(List<AnimatedProperty> props)
    {
        public readonly IReadOnlyList<AnimationCurve> Curves = props.Select(p => p.Curve).ToList();
        public readonly Dictionary<string, AnimatedProperty> ById = ByIdOf(props);
        public readonly ConcurrentDictionary<(Layer Layer, string Param), AnimatedProperty?> ByParam = new();
        public readonly ConcurrentDictionary<string, AnimationCurve[]> ByCamera = new(StringComparer.Ordinal);

        static Dictionary<string, AnimatedProperty> ByIdOf(List<AnimatedProperty> props)
        {
            var d = new Dictionary<string, AnimatedProperty>(props.Count, StringComparer.Ordinal);
            foreach (var p in props) d.TryAdd(p.Id, p);
            return d;
        }
    }

    /// <summary>The index of the curves as they stand, built when the last change threw the previous one away.</summary>
    Index Current()
    {
        if (_index is { } i) return i;
        lock (_gate) return _index ??= new Index(_props);
    }

    /// <summary>The curves changed (under <see cref="_gate"/>): the index is built again when next asked for.</summary>
    void Changed() => _index = null;

    /// <summary>The camera every project has; its curves are <c>cam.*</c> and the global <c>exposure</c>.</summary>
    public const string MainCamera = "main";

    static readonly System.Text.RegularExpressions.Regex IdPattern = new("^[a-z][a-z0-9_-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static AnimatedProperty P(string id, string name, string unit, string color, Func<IRenderScene, double> get, Action<IRenderScene, double>? set = null, bool angle = false, string? camera = null) =>
        new() { Curve = new AnimationCurve { Id = id, Name = name, Unit = unit, Color = Color.Parse(color) }, Get = get, Set = set, Angle = angle, CameraId = camera };

    // the seven camera components in curve order: id suffix, name, unit, colour, getter, angle
    static readonly (string Part, string Name, string Unit, string Color, Func<IRenderScene, double> Get, bool Angle)[] Components =
    [
        ("x", "Position X", "M", "#ff6b5e", p => p.Camera.Position.X, false),
        ("y", "Position Y", "M", "#6fd36f", p => p.Camera.Position.Y, false),
        ("z", "Position Z", "M", "#5ea8ff", p => p.Camera.Position.Z, false),
        ("yaw", "Yaw", "°", "#ffb347", p => p.Camera.Yaw, true),
        ("pitch", "Pitch", "°", "#e58cff", p => p.Camera.Pitch, false),
        ("roll", "Roll", "°", "#9ad0d0", p => p.Camera.Roll, true),
        ("fov", "Field of view", "°", "#f2e36b", p => p.Camera.Fov, false),
    ];

    readonly List<string> _named = [];
    readonly Dictionary<string, (KerrCamera Pose, string? Attach)> _rest = [];
    readonly HashSet<string> _floating = [];
    readonly Dictionary<string, Project.TimeMap> _timeMaps = [];
    string? _active;

    public SceneAnimation()
    {
        _props =
        [
            .. Components.Select(c => P(CameraCurveId(MainCamera, c.Part), c.Name, c.Unit, c.Color, c.Get, angle: c.Angle, camera: MainCamera)),
            P("exposure", "Exposure", "EV", "#f2f2f4", p => p.Exposure, (p, v) => p.Exposure = v),
        ];
    }

    // ── Named cameras ────────────────────────────────────────────────────────
    /// <summary><c>["main"]</c> until a named camera exists; after that, the named ids in the order they were added.</summary>
    public IReadOnlyList<string> CameraIds => _named.Count == 0 ? [MainCamera] : _named;

    /// <summary>The camera the timeline, the preview and the film follow; the first named camera added becomes active.</summary>
    public string ActiveCamera
    {
        get => _active ?? CameraIds[0];
        set
        {
            if (!CameraIds.Contains(value))
                throw new ArgumentException($"no camera “{value}”; the cameras are: {string.Join(", ", CameraIds)}", nameof(value));
            _active = value;
        }
    }

    /// <summary>Layer id → the pose it gives a camera riding it: <c>(layerId, restPose, t)</c> is the world pose, or null when
    /// that layer is not simulated. Set by the simulation.</summary>
    public Func<string, KerrCamera, double, KerrCamera?>? Attach { get; set; }

    /// <summary>The curve id of a camera's component: <c>cam.x</c> for <c>main</c>, <c>cam.orbit.x</c> otherwise; <c>exposure</c> or <c>exposure.orbit</c> for the exposure.</summary>
    public static string CameraCurveId(string camera, string component) =>
        component == "exposure" ? (camera == MainCamera ? "exposure" : $"exposure.{camera}")
        : camera == MainCamera ? $"cam.{component}" : $"cam.{camera}.{component}";

    /// <summary>Add a named camera: seven <c>cam.&lt;id&gt;.*</c> curves and <c>exposure.&lt;id&gt;</c>. <paramref name="rest"/> is the pose its unkeyed
    /// components keep; with <paramref name="attach"/> it is an offset and orientation in that layer's body axes.</summary>
    public void AddCamera(string id, KerrCamera rest, string? attach = null, bool floatingOrigin = false)
    {
        if (!IdPattern.IsMatch(id)) throw new ArgumentException($"“{id}” is not a camera id: lower-case letters, digits, - and _, starting with a letter", nameof(id));
        lock (_gate)
        {
            if (id == MainCamera || _named.Contains(id)) throw new ArgumentException($"there is already a camera “{id}”", nameof(id));
            foreach (var c in Components)
                _props.Add(P(CameraCurveId(id, c.Part), $"{id} · {c.Name}", c.Unit, c.Color, c.Get, angle: c.Angle, camera: id));
            _props.Add(P(CameraCurveId(id, "exposure"), $"{id} · Exposure", "EV", "#f2f2f4", p => p.Exposure, (p, v) => p.Exposure = v, camera: id));
            Changed();
            _named.Add(id);
            _rest[id] = (rest, attach);
            if (floatingOrigin) _floating.Add(id);
            if (_named.Count == 1) _active = id;
        }
    }

    /// <summary>Remove every named camera and their curves (a project being read over this one); the camera is <c>main</c> again.</summary>
    public void ClearCameras()
    {
        lock (_gate)
        {
            _props.RemoveAll(p => p.CameraId is { } c && c != MainCamera);
            _named.Clear(); _rest.Clear(); _floating.Clear(); _timeMaps.Clear(); _active = null; Changed();
        }
    }

    /// <summary>A named camera's pose as the file holds it: the fallback for its unkeyed components.</summary>
    public KerrCamera RestOf(string id) =>
        _rest.TryGetValue(id, out var r) ? r.Pose : throw new ArgumentException($"no named camera “{id}”; the cameras are: {string.Join(", ", CameraIds)}", nameof(id));

    /// <summary>Whether a camera has a floating origin (Ruling 10: <c>"origin": "camera"</c> in the project): every
    /// position the GPU reads is then relative to it, computed in double. Off unless set.</summary>
    public bool FloatingOrigin(string cameraId) { lock (_gate) return _floating.Contains(cameraId); }

    /// <summary>A camera's time-scale (Ruling 16): take time against film time; identity unless set.</summary>
    public Project.TimeMap TimeMapOf(string cameraId) { lock (_gate) return _timeMaps.TryGetValue(cameraId, out var m) ? m : Project.TimeMap.Identity; }

    /// <summary>Set a camera's time-scale (identity removes it).</summary>
    public void SetTimeMap(string cameraId, Project.TimeMap map)
    {
        if (cameraId != MainCamera && !_named.Contains(cameraId))
            throw new ArgumentException($"no camera “{cameraId}”; the cameras are: {string.Join(", ", CameraIds)}", nameof(cameraId));
        lock (_gate) { if (map.IsIdentity) _timeMaps.Remove(cameraId); else _timeMaps[cameraId] = map; }
    }

    /// <summary>Turn a camera's floating origin on or off (<c>main</c> too).</summary>
    public void SetFloatingOrigin(string cameraId, bool on)
    {
        if (cameraId != MainCamera && !_named.Contains(cameraId))
            throw new ArgumentException($"no camera “{cameraId}”; the cameras are: {string.Join(", ", CameraIds)}", nameof(cameraId));
        lock (_gate) { if (on) _floating.Add(cameraId); else _floating.Remove(cameraId); }
    }

    /// <summary>The layer a camera rides, or null.</summary>
    public string? AttachedTo(string id) => _rest.TryGetValue(id, out var r) ? r.Attach : null;

    public AnimatedProperty this[string id] => Find(id) ?? throw new InvalidOperationException($"no curve “{id}”");
    public AnimatedProperty? Find(string id) => Current().ById.GetValueOrDefault(id);
    public static string CurveId(Layer l, LayerParam p) => $"layer.{l.Id}.{p.Id}";

    static readonly string[] Palette = ["#ff6b5e", "#6fd36f", "#5ea8ff", "#ffb347", "#e58cff", "#9ad0d0", "#f2e36b", "#c3b0ff", "#86d9e8", "#ff9f0a", "#8fe3bd", "#ff8fb1"];

    /// <summary>
    /// Give every parameter of a layer a curve (unkeyed curves stay out of the editor). Run again after a layer's
    /// parameters change, as when a custom shader is reloaded: curves whose id survives keep their keys.
    /// </summary>
    public void SyncLayer(Layer layer)
    {
        lock (_gate)
        {
            var old = _props.Where(p => p.LayerId == layer.Id).ToDictionary(p => p.Id);
            _props.RemoveAll(p => p.LayerId == layer.Id);
            var i = 0;
            foreach (var lp in layer.Params())
            {
                var id = CurveId(layer, lp);
                var label = lp.Group.StartsWith("Joint ", StringComparison.Ordinal) ? $"{lp.Group[6..]} {lp.Name.ToLowerInvariant()}" : lp.Name;
                var curve = old.TryGetValue(id, out var prev) ? prev.Curve : new AnimationCurve { Id = id, Unit = lp.Unit, Color = Color.Parse(Palette[i % Palette.Length]) };
                curve.Name = $"{layer.Name} · {label}";
                var param = lp;
                _props.Add(new AnimatedProperty { Curve = curve, Get = _ => param.Get(), Set = (_, v) => param.Set(v), Angle = lp.Angle, LayerId = layer.Id });
                i++;
            }
            Changed();
        }
    }

    /// <summary>Key a mesh layer's joints from an imported clip, starting at <paramref name="start"/> seconds. Returns the curves keyed.</summary>
    public int ImportClip(MeshLayer layer, AnimationClip clip, double start, int fps)
    {
        if (!Properties.Any(p => p.LayerId == layer.Id)) SyncLayer(layer);
        var n = 0;
        foreach (var (pid, (keys, step)) in ClipImport.Keys(layer.Asset, clip, fps))
        {
            if (Find($"layer.{layer.Id}.{pid}") is not { } prop) continue;
            foreach (var (t, v) in keys) prop.Curve.SetKey(start + t, v, step ? CurveInterpolation.Hold : CurveInterpolation.Linear);
            n++;
        }
        return n;
    }

    public void RemoveLayer(Layer layer) { lock (_gate) { _props.RemoveAll(p => p.LayerId == layer.Id); Changed(); } }
    public void ClearLayers() { lock (_gate) { _props.RemoveAll(p => p.LayerId is not null); Changed(); } }

    public bool IsKeyed(Layer layer, LayerParam p) => Find(CurveId(layer, p)) is { Curve.Keys.Count: > 0 };
    public bool HasKeys => Curves.Any(c => c.Keys.Count > 0);
    /// <summary>True when the active camera has a keyed component or rides a layer.</summary>
    public bool HasCameraKeys => AttachedTo(ActiveCamera) is not null || Properties.Any(p => p.Set is null && p.CameraId == ActiveCamera && p.Curve.Keys.Count > 0);

    /// <summary>Key one property at a time with its current value.</summary>
    public CurveKey Key(AnimatedProperty prop, double time, double value)
    {
        if (prop.Angle && prop.Curve.Keys.Count > 0)
        {
            var near = prop.Curve.Evaluate(time);
            value += 360 * Math.Round((near - value) / 360);
        }
        return prop.Curve.SetKey(time, value);
    }

    /// <summary>Key all seven components of the active camera (the K key).</summary>
    public void KeyCamera(double time, IRenderScene preview)
    {
        foreach (var p in Properties.Where(p => p.Set is null && p.CameraId == ActiveCamera)) Key(p, time, p.Get(preview));
    }

    /// <summary>
    /// A camera at a film time. Unkeyed components keep <paramref name="now"/>'s values for <c>main</c> and the camera's
    /// rest pose for a named one. An attached camera's keys are a pose relative to its layer's body; the layer's
    /// <see cref="Attach"/> hook turns that into the world pose (the rest pose itself when the layer is not simulated).
    /// </summary>
    public KerrCamera CameraAt(string camera, double time, KerrCamera now)
    {
        if (camera != MainCamera && !_named.Contains(camera))
            throw new ArgumentException($"no camera “{camera}”; the cameras are: {string.Join(", ", CameraIds)}", nameof(camera));
        var f = camera == MainCamera ? now : RestOf(camera);
        var index = Current();
        if (!index.ByCamera.TryGetValue(camera, out var cs))
            index.ByCamera[camera] = cs = [.. Components.Select(c => (index.ById.GetValueOrDefault(CameraCurveId(camera, c.Part)) ?? throw new InvalidOperationException($"no curve “{CameraCurveId(camera, c.Part)}”")).Curve)];
        // in Components' order: x, y, z, yaw, pitch, roll, fov
        static double V(AnimationCurve c, double time, double fallback) => c.Keys.Count > 0 ? c.Evaluate(time) : fallback;
        var keyed = new KerrCamera(new Vec3(V(cs[0], time, f.Position.X), V(cs[1], time, f.Position.Y), V(cs[2], time, f.Position.Z)),
            V(cs[3], time, f.Yaw), Math.Clamp(V(cs[4], time, f.Pitch), -89.5, 89.5), V(cs[5], time, f.Roll), Math.Clamp(V(cs[6], time, f.Fov), KerrMath.MinFov, 110));
        return AttachedTo(camera) is { } layer && Attach?.Invoke(layer, keyed, time) is { } world ? world : keyed;
    }

    /// <summary>The exposure for a camera at a film time: its own <c>exposure.&lt;camera&gt;</c> if keyed, else the global one if keyed, else <paramref name="now"/>.</summary>
    public double ExposureAt(string camera, double time, double now)
    {
        if (Find(CameraCurveId(camera, "exposure")) is { Curve.Keys.Count: > 0 } own) return own.Curve.Evaluate(time);
        return Find("exposure") is { Curve.Keys.Count: > 0 } global ? global.Curve.Evaluate(time) : now;
    }

    /// <summary>A layer parameter's keyed value at a film time, or null when it has no keys.</summary>
    public double? LayerValue(Layer layer, string paramId, double time)
    {
        var index = Current();
        if (!index.ByParam.TryGetValue((layer, paramId), out var p)) index.ByParam[(layer, paramId)] = p = index.ById.GetValueOrDefault($"layer.{layer.Id}.{paramId}");
        return p is { Curve.Keys.Count: > 0 } ? p.Curve.Evaluate(time) : null;
    }

    /// <summary>Drive the scene from the curves at a time; properties without keys keep their current values.</summary>
    public void Apply(double time, IRenderScene preview)
    {
        preview.FloatingOrigin = FloatingOrigin(ActiveCamera);
        foreach (var p in Properties.Where(p => p.Set is not null && p.CameraId is null && p.Curve.Keys.Count > 0)) p.Set!(preview, p.Curve.Evaluate(time));
        if (Find(CameraCurveId(ActiveCamera, "exposure")) is { Curve.Keys.Count: > 0 } ex && ex.CameraId is not null) ex.Set!(preview, ex.Curve.Evaluate(time));
        if (!HasCameraKeys) return;
        var cam = CameraAt(ActiveCamera, time, preview.Camera);
        preview.Camera = preview.Spacetime is null ? cam : KerrMath.KeepOutside(cam, preview.Spin);
    }

    /// <summary>Distinct key times across all curves, frame-quantised, with the keys at each.</summary>
    public SortedDictionary<int, List<CurveKey>> KeysByFrame(int fps)
    {
        var map = new SortedDictionary<int, List<CurveKey>>();
        foreach (var c in Curves)
            foreach (var k in c.Keys)
            {
                var f = (int)Math.Round(k.Time * fps);
                if (!map.TryGetValue(f, out var list)) map[f] = list = [];
                list.Add(k);
            }
        return map;
    }

    public void SortAll() { foreach (var c in Curves) c.Sort(); }

    /// <summary>Collapse keys that ended up on the same frame of one curve, keeping the ones in <paramref name="keep"/>.</summary>
    public void MergeCoincident(int fps, IReadOnlySet<CurveKey> keep)
    {
        foreach (var c in Curves)
        {
            c.Sort();
            for (var i = c.Keys.Count - 1; i > 0; i--)
                if (Math.Abs(c.Keys[i].Time - c.Keys[i - 1].Time) < 0.5 / fps)
                    c.Keys.Remove(keep.Contains(c.Keys[i]) ? c.Keys[i - 1] : c.Keys[i]);
        }
    }

    public void Clear() { foreach (var c in Curves) c.Keys.Clear(); }

    // ── Files ────────────────────────────────────────────────────────────────
    /// <summary>Load <c>kerr-camera/1</c> pose keys (smooth curves, as the web viewer interpolated them) or <c>kerr-camera/2</c> curves.</summary>
    public bool Read(JsonNode root, IRenderScene preview, out string summary)
    {
        summary = "";
        var format = (string?)root["format"];
        if (format == "kerr-camera/2" && root["curves"] is JsonArray curves)
        {
            Clear();
            foreach (var c in curves.OfType<JsonObject>())
            {
                var prop = Properties.FirstOrDefault(p => p.Id == (string?)c["id"]);
                if (prop is null || c["keys"] is not JsonArray keys) continue;
                foreach (var k in keys.OfType<JsonObject>())
                {
                    prop.Curve.Keys.Add(new CurveKey
                    {
                        Time = k["t"]!.GetValue<double>(), Value = k["v"]!.GetValue<double>(),
                        Interpolation = Enum.TryParse<CurveInterpolation>((string?)k["interp"], true, out var m) ? m : CurveInterpolation.Smooth,
                        In = H(k["in"]), Out = H(k["out"]),
                    });
                }
                prop.Curve.Sort();
            }
            summary = $"{Curves.Count(c => c.Keys.Count > 0)} animated properties";
            return true;
        }
        if (FilmClock.ReadCamera(root) is { } v1)
        {
            Clear();
            if (v1.Spin is { } spin && preview.Spacetime?.Params().FirstOrDefault(p => p.Id == "p.spin.0") is { } sp) sp.Set(spin);
            foreach (var key in v1.Keys)
            {
                var c = key.Camera;
                Key(this["cam.x"], key.Time, c.Position.X); Key(this["cam.y"], key.Time, c.Position.Y); Key(this["cam.z"], key.Time, c.Position.Z);
                Key(this["cam.yaw"], key.Time, c.Yaw); Key(this["cam.pitch"], key.Time, c.Pitch); Key(this["cam.roll"], key.Time, c.Roll); Key(this["cam.fov"], key.Time, c.Fov);
            }
            summary = $"{v1.Keys.Count} camera keys";
            return true;
        }
        return false;
        static CurveHandle H(JsonNode? n) => n is JsonArray a && a.Count == 2 ? new CurveHandle(a[0]!.GetValue<double>(), a[1]!.GetValue<double>()) : default;
    }

    /// <summary>
    /// <c>kerr-camera/2</c>: the exact curves, the pose at every key time (what a <c>kerr-camera/1</c> reader expects),
    /// and every frame baked, so a renderer need not implement the interpolation.
    /// </summary>
    public string Write(IRenderScene preview, int fps, double duration)
    {
        var st = preview.Spacetime;
        var k = KerrMath.Constants(preview.Spin);
        var probe = new ProbeState(preview);
        var byFrame = KeysByFrame(fps);
        object Pose(double t)
        {
            var s = probe.At(this, t); var c = s.Camera; var (r, th, ph) = KerrMath.ToBL(c.Position, s.Spin);
            return new
            {
                t = Math.Round(t, 6), frame = (int)Math.Round(t * fps), timecode = Timecode.Format(t, fps),
                pos = new[] { Math.Round(c.Position.X, 5), Math.Round(c.Position.Y, 5), Math.Round(c.Position.Z, 5) },
                r = Math.Round(r, 5), theta = Math.Round(th * 180 / Math.PI, 4), phi = Math.Round(ph * 180 / Math.PI, 4),
                yaw = Math.Round(c.Yaw, 4), pitch = Math.Round(c.Pitch, 4), roll = Math.Round(c.Roll, 4), fov = Math.Round(c.Fov, 3),
                spin = Math.Round(s.Spin, 5), diskOuter = Math.Round(s.DiskOuter, 4), diskTemperatureK = Math.Round(s.Temperature, 2),
                exposure = Math.Round(s.Exposure, 4), diskRate = Math.Round(s.DiskRate, 4), spacetime = st?.Name ?? "flat",
            };
        }
        var sheet = new
        {
            format = "kerr-camera/2", saved = DateTime.Now.ToString("ddd MMM dd yyyy HH:mm:ss", CultureInfo.InvariantCulture), fps, duration,
            scene = new
            {
                spacetime = st?.Name ?? "flat", spacetimeFile = st is null ? null : Path.GetFileName(st.Path),
                spin = preview.Spin, horizon = st is null ? 0 : Math.Round(k.Horizon, 4), isco = st is null ? 0 : Math.Round(k.Isco, 4),
                diskOuter = ProbeState.Field(preview, "diskOuter", 0), diskTemperatureK = ProbeState.Field(preview, "temperature", 0),
            },
            coordinates = "ingoing Kerr-Schild Cartesian in units of M, z along the spin axis, regular across both horizons: x + iy = (r + ia) sin(theta) e^(i phi), z = r cos(theta), with phi the Kerr-Schild azimuth (phi_BL + integral a/Delta dr); r and theta equal their Boyer-Lindquist values. The camera is the observer at rest in the T = const slices (static far away, infalling near the hole).",
            orientation = "degrees: yaw about +z from +x, pitch up from the equatorial plane, roll about the view axis; fov is vertical",
            interpolation = "per curve and per segment, set on the key that starts it: hold; linear; smooth = cubic Hermite with Catmull-Rom tangents (v[i+1]-v[i-1])/(t[i+1]-t[i-1]) scaled by the segment length, end keys take their segment's slope; bezier = cubic Bezier through (t0,v0), (t0,v0)+out0, (t1,v1)+in1, (t1,v1) with handle times clamped inside the segment and solved for time; quadratic = quadratic Bezier with control point (t0,v0)+out0. Values hold before the first key and after the last. Unkeyed properties keep the scene value. 'frames' has every frame evaluated.",
            curves = Curves.Where(c => c.Keys.Count > 0).Select(c => new
            {
                id = c.Id, name = c.Name, unit = c.Unit,
                keys = c.Keys.Select(x => new
                {
                    t = Math.Round(x.Time, 6), v = Math.Round(x.Value, 6), interp = x.Interpolation.ToString().ToLowerInvariant(),
                    @in = new[] { Math.Round(x.In.Dt, 6), Math.Round(x.In.Dv, 6) }, @out = new[] { Math.Round(x.Out.Dt, 6), Math.Round(x.Out.Dv, 6) },
                }).ToArray(),
            }).ToArray(),
            keys = byFrame.Keys.Select(f => Pose((double)f / fps)).ToArray(),
            frames = Enumerable.Range(0, (int)Math.Round(duration * fps) + 1).Select(f => Pose((double)f / fps)).ToArray(),
        };
        return JsonSerializer.Serialize(sheet, new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>Evaluates the animation into plain values without touching the live scene.</summary>
    sealed class ProbeState(IRenderScene preview)
    {
        public sealed record State(KerrCamera Camera, double Spin, double DiskOuter, double Temperature, double Exposure, double DiskRate);
        public State At(SceneAnimation a, double t)
        {
            // the spacetime layer's parameters, keyed or not (0 in the flat scene)
            var st = preview.Spacetime;
            double L(string name) => st is null ? 0 : a.Find($"layer.{st.Id}.p.{name}.0") is { } p && p.Curve.Keys.Count > 0 ? p.Curve.Evaluate(t) : Field(preview, name, 0);
            var c0 = preview.Camera;
            var spin = Math.Clamp(L("spin"), 0, 0.998);
            var cam = a.CameraAt(a.ActiveCamera, t, c0);
            return new State(st is null ? cam : KerrMath.KeepOutside(cam, spin), spin, L("diskOuter"), L("temperature"), a.ExposureAt(a.ActiveCamera, t, preview.Exposure), L("diskRate"));
        }

        public static double Field(IRenderScene p, string name, double fallback) => p.Spacetime?.Fields.FirstOrDefault(f => f.Name == name)?.Values[0] ?? fallback;
    }
}
