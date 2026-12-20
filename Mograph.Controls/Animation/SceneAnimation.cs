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
    public string Id => Curve.Id;
}

/// <summary>Every animatable property of the Kerr scene as one curve each: the camera's seven components and five scene settings.</summary>
public sealed class SceneAnimation
{
    public List<AnimatedProperty> Properties { get; }
    public IReadOnlyList<AnimationCurve> Curves => _curves ??= Properties.Select(p => p.Curve).ToList();
    List<AnimationCurve>? _curves;

    static AnimatedProperty P(string id, string name, string unit, string color, Func<IRenderScene, double> get, Action<IRenderScene, double>? set = null, bool angle = false) =>
        new() { Curve = new AnimationCurve { Id = id, Name = name, Unit = unit, Color = Color.Parse(color) }, Get = get, Set = set, Angle = angle };

    public SceneAnimation()
    {
        Properties =
        [
            P("cam.x", "Position X", "M", "#ff6b5e", p => p.Camera.Position.X),
            P("cam.y", "Position Y", "M", "#6fd36f", p => p.Camera.Position.Y),
            P("cam.z", "Position Z", "M", "#5ea8ff", p => p.Camera.Position.Z),
            P("cam.yaw", "Yaw", "°", "#ffb347", p => p.Camera.Yaw, angle: true),
            P("cam.pitch", "Pitch", "°", "#e58cff", p => p.Camera.Pitch),
            P("cam.roll", "Roll", "°", "#9ad0d0", p => p.Camera.Roll, angle: true),
            P("cam.fov", "Field of view", "°", "#f2e36b", p => p.Camera.Fov),
            P("exposure", "Exposure", "EV", "#f2f2f4", p => p.Exposure, (p, v) => p.Exposure = v),
        ];
    }

    public AnimatedProperty this[string id] => Properties.First(p => p.Id == id);
    public AnimatedProperty? Find(string id) => Properties.FirstOrDefault(p => p.Id == id);
    public static string CurveId(Layer l, LayerParam p) => $"layer.{l.Id}.{p.Id}";

    static readonly string[] Palette = ["#ff6b5e", "#6fd36f", "#5ea8ff", "#ffb347", "#e58cff", "#9ad0d0", "#f2e36b", "#c3b0ff", "#86d9e8", "#ff9f0a", "#8fe3bd", "#ff8fb1"];

    /// <summary>
    /// Give every parameter of a layer a curve (unkeyed curves stay out of the editor). Run again after a layer's
    /// parameters change, as when a custom shader is reloaded: curves whose id survives keep their keys.
    /// </summary>
    public void SyncLayer(Layer layer)
    {
        var old = Properties.Where(p => p.LayerId == layer.Id).ToDictionary(p => p.Id);
        Properties.RemoveAll(p => p.LayerId == layer.Id);
        var i = 0;
        foreach (var lp in layer.Params())
        {
            var id = CurveId(layer, lp);
            var label = lp.Group.StartsWith("Joint ", StringComparison.Ordinal) ? $"{lp.Group[6..]} {lp.Name.ToLowerInvariant()}" : lp.Name;
            var curve = old.TryGetValue(id, out var prev) ? prev.Curve : new AnimationCurve { Id = id, Unit = lp.Unit, Color = Color.Parse(Palette[i % Palette.Length]) };
            curve.Name = $"{layer.Name} · {label}";
            var param = lp;
            Properties.Add(new AnimatedProperty { Curve = curve, Get = _ => param.Get(), Set = (_, v) => param.Set(v), Angle = lp.Angle, LayerId = layer.Id });
            i++;
        }
        _curves = null;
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

    public void RemoveLayer(Layer layer) { Properties.RemoveAll(p => p.LayerId == layer.Id); _curves = null; }
    public void ClearLayers() { Properties.RemoveAll(p => p.LayerId is not null); _curves = null; }

    public bool IsKeyed(Layer layer, LayerParam p) => Find(CurveId(layer, p)) is { Curve.Keys.Count: > 0 };
    public bool HasKeys => Curves.Any(c => c.Keys.Count > 0);
    public bool HasCameraKeys => Properties.Any(p => p.Set is null && p.Curve.Keys.Count > 0);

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

    /// <summary>Key all seven camera components (the K key).</summary>
    public void KeyCamera(double time, IRenderScene preview)
    {
        foreach (var p in Properties.Where(p => p.Set is null)) Key(p, time, p.Get(preview));
    }

    /// <summary>The camera the curves give at a film time (unkeyed properties keep <paramref name="now"/>'s values).</summary>
    public KerrCamera CameraAt(double time, KerrCamera now)
    {
        double V(string id, double fallback) { var c = this[id].Curve; return c.Keys.Count > 0 ? c.Evaluate(time) : fallback; }
        return new KerrCamera(new Vec3(V("cam.x", now.Position.X), V("cam.y", now.Position.Y), V("cam.z", now.Position.Z)),
            V("cam.yaw", now.Yaw), Math.Clamp(V("cam.pitch", now.Pitch), -89.5, 89.5), V("cam.roll", now.Roll), Math.Clamp(V("cam.fov", now.Fov), 10, 110));
    }

    /// <summary>Whether the camera cuts in (t0, t1]: one of the camera's curves holds a key (<see cref="CurveInterpolation.Hold"/>)
    /// and jumps to the next key at a time in that span — a step, the timeline's record of a cut. A Hold whose next key
    /// has the same value is no jump and no cut.</summary>
    public bool CameraCut(double t0, double t1)
    {
        foreach (var id in (string[])["cam.x", "cam.y", "cam.z", "cam.yaw", "cam.pitch", "cam.roll", "cam.fov"])
        {
            var k = this[id].Curve.Keys;
            for (var i = 0; i + 1 < k.Count; i++)
                if (k[i].Interpolation == CurveInterpolation.Hold && k[i + 1].Time > t0 && k[i + 1].Time <= t1 && k[i + 1].Value != k[i].Value)
                    return true;
        }
        return false;
    }

    /// <summary>A layer parameter's keyed value at a film time, or null when it has no keys.</summary>
    public double? LayerValue(Layer layer, string paramId, double time) =>
        Find($"layer.{layer.Id}.{paramId}") is { Curve.Keys.Count: > 0 } p ? p.Curve.Evaluate(time) : null;

    /// <summary>Drive the scene from the curves at a time; properties without keys keep their current values.</summary>
    public void Apply(double time, IRenderScene preview)
    {
        foreach (var p in Properties.Where(p => p.Set is not null && p.Curve.Keys.Count > 0)) p.Set!(preview, p.Curve.Evaluate(time));
        if (!HasCameraKeys) return;
        var cam = CameraAt(time, preview.Camera);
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
            double V(string id, double fallback) { var c = a[id].Curve; return c.Keys.Count > 0 ? c.Evaluate(t) : fallback; }
            // the spacetime layer's parameters, keyed or not (0 in the flat scene)
            var st = preview.Spacetime;
            double L(string name) => st is null ? 0 : a.Find($"layer.{st.Id}.p.{name}.0") is { } p && p.Curve.Keys.Count > 0 ? p.Curve.Evaluate(t) : Field(preview, name, 0);
            var c0 = preview.Camera;
            var spin = Math.Clamp(L("spin"), 0, 0.998);
            var cam = new KerrCamera(new Vec3(V("cam.x", c0.Position.X), V("cam.y", c0.Position.Y), V("cam.z", c0.Position.Z)),
                V("cam.yaw", c0.Yaw), Math.Clamp(V("cam.pitch", c0.Pitch), -89.5, 89.5), V("cam.roll", c0.Roll), Math.Clamp(V("cam.fov", c0.Fov), 10, 110));
            return new State(st is null ? cam : KerrMath.KeepOutside(cam, spin), spin, L("diskOuter"), L("temperature"), V("exposure", preview.Exposure), L("diskRate"));
        }

        public static double Field(IRenderScene p, string name, double fallback) => p.Spacetime?.Fields.FirstOrDefault(f => f.Name == name)?.Values[0] ?? fallback;
    }
}
