using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Layers;

/// <summary>What changed on a layer, so the renderer redoes only that work.</summary>
[Flags]
public enum LayerChange { None = 0, Transform = 1, Pose = 2, Material = 4, Light = 8, Shader = 16, Structure = 32, Environment = 64 }

/// <summary>
/// One scalar of a layer that the UI edits and the animation system keys. <see cref="Id"/> is unique within its layer;
/// the animation curve id is <c>layer.{layer id}.{param id}</c>.
/// </summary>
public sealed class LayerParam
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Group { get; init; } = "";
    public string Unit { get; init; } = "";
    public double Min { get; init; }
    public double Max { get; init; } = 1;
    /// <summary>Angles unwrap to the nearest turn when keyed.</summary>
    public bool Angle { get; init; }
    public string Format { get; init; } = "0.00";
    public required Func<double> Get { get; init; }
    public required Action<double> Set { get; init; }
}

public abstract class Layer
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    string _name = "Layer";
    public string Name { get => _name; set { _name = value; Touch(LayerChange.Structure); } }
    bool _visible = true;
    public bool Visible { get => _visible; set { _visible = value; Touch(LayerChange.Structure | LayerChange.Light); } }
    double _opacity = 1;
    public double Opacity { get => _opacity; set { _opacity = Math.Clamp(value, 0, 1); Touch(LayerChange.Material | LayerChange.Light); } }

    public abstract string KindLabel { get; }
    /// <summary>One glyph for the layer list.</summary>
    public abstract string Glyph { get; }

    internal LayerStack? Stack { get; set; }
    protected void Touch(LayerChange c) => Stack?.Raise(this, c);

    /// <summary>Every keyable value of the layer, grouped for the inspector.</summary>
    public abstract IEnumerable<LayerParam> Params();

    protected LayerParam P(string id, string name, string group, Func<double> get, Action<double> set, double min, double max, string unit = "", bool angle = false, string format = "0.00") =>
        new() { Id = id, Name = name, Group = group, Get = get, Set = set, Min = min, Max = max, Unit = unit, Angle = angle, Format = format };

    protected LayerParam OpacityParam() => P("opacity", "Opacity", "Layer", () => Opacity, v => Opacity = v, 0, 1, format: "0%");
}

/// <summary>The scene's layers, bottom to top. Every edit raises <see cref="Changed"/> with what kind of work it needs.</summary>
public sealed class LayerStack
{
    readonly List<Layer> _layers = [];
    public IReadOnlyList<Layer> Items => _layers;
    public event Action<Layer?, LayerChange>? Changed;
    /// <summary>Bumped on every change; the renderer compares it to know what to re-upload.</summary>
    public int Version { get; private set; }
    LayerChange _pending;
    public LayerChange TakePending() { var p = _pending; _pending = LayerChange.None; return p; }

    internal void Raise(Layer? l, LayerChange c) { Version++; _pending |= c; Changed?.Invoke(l, c); }

    public void Add(Layer l) { l.Stack = this; _layers.Add(l); Raise(l, LayerChange.Structure | LayerChange.Light | LayerChange.Shader | LayerChange.Environment); }
    public void Remove(Layer l) { if (_layers.Remove(l)) { Raise(null, LayerChange.Structure | LayerChange.Light | LayerChange.Shader | LayerChange.Environment); l.Stack = null; } }
    public void Move(Layer l, int delta)
    {
        var i = _layers.IndexOf(l); var j = Math.Clamp(i + delta, 0, _layers.Count - 1);
        if (i < 0 || i == j) return;
        _layers.RemoveAt(i); _layers.Insert(j, l); Raise(l, LayerChange.Structure | LayerChange.Shader);
    }
    public Layer? Find(string id) => _layers.FirstOrDefault(l => l.Id == id);
    public void Clear() { foreach (var l in _layers) l.Stack = null; _layers.Clear(); Raise(null, LayerChange.Structure | LayerChange.Light | LayerChange.Shader | LayerChange.Environment); }
}

// ── Mesh ──────────────────────────────────────────────────────────────────
/// <summary>How a mesh moves: along its keyframes, or freely from initial conditions through the gravitational field.</summary>
public enum MeshMotion { Keyframed, Free }

public sealed class MeshLayer : Layer
{
    public MeshAsset Asset { get; }
    public override string KindLabel => $"{Asset.Format} mesh";
    public override string Glyph => "▲";

    public Vector3 Translate { get; private set; }
    /// <summary>Degrees about x, then y, then z (the layer's own axes, applied in that order).</summary>
    public Vector3 Rotate { get; private set; }
    public double Scale { get; private set; } = 1;
    public Vector3 AxisScale { get; private set; } = Vector3.One;
    double _emission = 1;
    /// <summary>Multiplies the materials' own emission (and the light a Mesh light layer adds).</summary>
    public double EmissionScale { get => _emission; set { _emission = Math.Max(0, value); Touch(LayerChange.Material | LayerChange.Light); } }
    public double[] SubmeshOpacity { get; }
    double _mass, _spin;
    /// <summary>
    /// Gravitational mass in scene length units (GM/c²): every mesh with mass bends light. When the mesh fits inside its
    /// own horizon radius (2 × mass without spin) it has collapsed into a black hole.
    /// </summary>
    public double Mass { get => _mass; set { _mass = Math.Max(0, value); Touch(LayerChange.Transform | LayerChange.Light); } }
    /// <summary>Angular momentum per unit mass, a/M (0 to 0.998), about the layer's own z axis.</summary>
    public double Spin { get => _spin; set { _spin = Math.Clamp(value, 0, .998); Touch(LayerChange.Transform | LayerChange.Light); } }
    MeshMotion _motion = MeshMotion.Free;
    /// <summary>
    /// Free: the position, velocity and acceleration parameters are initial conditions at film time 0 (acceleration may be
    /// keyed: it is the thrust an accelerometer on board would read), and the path after that comes from the field
    /// equations. Keyframed: the transform follows its keys and gravity does not move the mesh.
    /// </summary>
    public MeshMotion Motion { get => _motion; set { if (_motion == value) return; _motion = value; Touch(LayerChange.Structure | LayerChange.Transform | LayerChange.Light); } }
    /// <summary>Initial velocity (scene units per second) and proper acceleration (scene units per second²), Free motion only.</summary>
    public Vector3 Velocity { get; private set; }
    public Vector3 Acceleration { get; private set; }
    /// <summary>Where the simulation puts the layer (its translation) at the current film time; null when it does not.</summary>
    public Vector3? SimTranslate { get; set; }
    /// <summary>The mass the simulation gives it now (more after it swallowed something, 0 once swallowed); null: the parameter.</summary>
    public double? SimMass { get; set; }
    /// <summary>The hole on whose r &lt; 0 side the simulation has the mesh now (it passed through the ring); null: our side.</summary>
    public string? SimSheetBody { get; set; }
    /// <summary>What going through wormholes has done to the mesh at the current film time: turned it (a rotation), or
    /// taken it out of the scene for now (a scale to nothing, while it is inside a wormhole whose far side is later);
    /// null: neither. Applied before the translation.</summary>
    public Matrix4x4? SimTurn { get; set; }
    /// <summary>The mass that bends light right now.</summary>
    public double EffectiveMass => SimMass ?? Mass;
    /// <summary>Per joint: rotation x, y, z (degrees) and translation x, y, z (M, in the joint's rest frame).</summary>
    public double[] JointPose { get; }
    public int PoseVersion { get; private set; }

    public MeshLayer(MeshAsset asset)
    {
        Asset = asset; Name = asset.Name;
        SubmeshOpacity = asset.Submeshes.Select(_ => 1.0).ToArray();
        JointPose = new double[asset.Joints.Count * 6];
    }

    public void SetTranslate(Vector3 v) { Translate = v; Touch(LayerChange.Transform | LayerChange.Light); }

    /// <summary>Layer space to world (Kerr–Schild Cartesian): the asset's root, scale, rotation, then translation.</summary>
    public Matrix4x4 ObjectToWorld() => ObjectToWorldAt(_ => null, SimTranslate, SimTurn);

    /// <summary>The same, with transform parameters (tx … sz) replaced where <paramref name="value"/> gives one, as an
    /// animation does at another time.</summary>
    public Matrix4x4 ObjectToWorldAt(Func<string, double?> value, Vector3? translate = null, Matrix4x4? turn = null)
    {
        float V(string id, float now) => (float)(value(id) ?? now);
        var axis = new Vector3(V("sx", AxisScale.X), V("sy", AxisScale.Y), V("sz", AxisScale.Z)) * V("scale", (float)Scale);
        return Asset.Root * Matrix4x4.CreateScale(axis)
            * Matrix4x4.CreateRotationX(V("rx", Rotate.X) * MathF.PI / 180) * Matrix4x4.CreateRotationY(V("ry", Rotate.Y) * MathF.PI / 180) * Matrix4x4.CreateRotationZ(V("rz", Rotate.Z) * MathF.PI / 180) * (turn ?? Matrix4x4.Identity)
            * Matrix4x4.CreateTranslation(translate ?? new Vector3(V("tx", Translate.X), V("ty", Translate.Y), V("tz", Translate.Z)));
    }

    public Matrix4x4 JointOffset(int j)
    {
        var o = j * 6; const float k = MathF.PI / 180;
        return Matrix4x4.CreateRotationX((float)JointPose[o] * k) * Matrix4x4.CreateRotationY((float)JointPose[o + 1] * k) * Matrix4x4.CreateRotationZ((float)JointPose[o + 2] * k)
            * Matrix4x4.CreateTranslation((float)JointPose[o + 3], (float)JointPose[o + 4], (float)JointPose[o + 5]);
    }

    public bool PoseIsRest => JointPose.All(v => v == 0);

    /// <summary>Joint names as shown in the inspector: the path inside the skeleton, prefixed by the skeleton when there are several.</summary>
    public string JointLabel(int j)
    {
        var p = Asset.Joints[j].Path; var colon = p.IndexOf(':');
        var multi = Asset.Joints.Select(x => x.Path.Split(':')[0]).Distinct().Count() > 1;
        return colon < 0 ? p : multi ? p[(p.LastIndexOf('/', colon) + 1)..].Replace(":", " · ") : p[(colon + 1)..];
    }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const string T = "Transform";
        var start = Motion == MeshMotion.Free ? "Start position" : "Position";
        yield return P("tx", start + " X", T, () => Translate.X, v => { Translate = Translate with { X = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -60, 60, "M");
        yield return P("ty", start + " Y", T, () => Translate.Y, v => { Translate = Translate with { Y = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -60, 60, "M");
        yield return P("tz", start + " Z", T, () => Translate.Z, v => { Translate = Translate with { Z = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -60, 60, "M");
        yield return P("rx", "Rotation X", T, () => Rotate.X, v => { Rotate = Rotate with { X = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -180, 180, "°", true, "0.0");
        yield return P("ry", "Rotation Y", T, () => Rotate.Y, v => { Rotate = Rotate with { Y = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -180, 180, "°", true, "0.0");
        yield return P("rz", "Rotation Z", T, () => Rotate.Z, v => { Rotate = Rotate with { Z = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, -180, 180, "°", true, "0.0");
        yield return P("scale", "Scale", T, () => Scale, v => { Scale = Math.Max(1e-4, v); Touch(LayerChange.Transform | LayerChange.Light); }, 0.01, 20, "×", format: "0.000");
        yield return P("sx", "Scale X", T, () => AxisScale.X, v => { AxisScale = AxisScale with { X = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, 0.01, 5, "×", format: "0.000");
        yield return P("sy", "Scale Y", T, () => AxisScale.Y, v => { AxisScale = AxisScale with { Y = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, 0.01, 5, "×", format: "0.000");
        yield return P("sz", "Scale Z", T, () => AxisScale.Z, v => { AxisScale = AxisScale with { Z = (float)v }; Touch(LayerChange.Transform | LayerChange.Light); }, 0.01, 5, "×", format: "0.000");
        yield return P("mass", "Mass", "Gravity", () => Mass, v => Mass = v, 0, 50, "M", format: "0.000");
        yield return P("spin", "Spin", "Gravity", () => Spin, v => Spin = v, 0, .998, "a/M", format: "0.000");
        const string Mo = "Motion";
        void Vel(Vector3 v) { Velocity = v; Touch(LayerChange.Transform); }
        void Acc(Vector3 v) { Acceleration = v; Touch(LayerChange.Transform); }
        yield return P("vx", "Start velocity X", Mo, () => Velocity.X, v => Vel(Velocity with { X = (float)v }), -20, 20, "M/s", format: "0.000");
        yield return P("vy", "Start velocity Y", Mo, () => Velocity.Y, v => Vel(Velocity with { Y = (float)v }), -20, 20, "M/s", format: "0.000");
        yield return P("vz", "Start velocity Z", Mo, () => Velocity.Z, v => Vel(Velocity with { Z = (float)v }), -20, 20, "M/s", format: "0.000");
        yield return P("ax", "Acceleration X", Mo, () => Acceleration.X, v => Acc(Acceleration with { X = (float)v }), -50, 50, "M/s²", format: "0.000");
        yield return P("ay", "Acceleration Y", Mo, () => Acceleration.Y, v => Acc(Acceleration with { Y = (float)v }), -50, 50, "M/s²", format: "0.000");
        yield return P("az", "Acceleration Z", Mo, () => Acceleration.Z, v => Acc(Acceleration with { Z = (float)v }), -50, 50, "M/s²", format: "0.000");
        yield return P("emission", "Emission", "Material", () => EmissionScale, v => EmissionScale = v, 0, 20, "×");
        for (var i = 0; i < SubmeshOpacity.Length; i++)
        {
            var k = i;
            yield return P($"sub{i}.opacity", Asset.Submeshes[i].Name, "Submesh opacity", () => SubmeshOpacity[k], v => { SubmeshOpacity[k] = Math.Clamp(v, 0, 1); Touch(LayerChange.Material); }, 0, 1, format: "0%");
        }
        string[] comps = ["Rotate X", "Rotate Y", "Rotate Z", "Move X", "Move Y", "Move Z"];
        for (var j = 0; j < Asset.Joints.Count; j++)
            for (var c = 0; c < 6; c++)
            {
                var o = j * 6 + c;
                yield return P($"joint{j}.{"rxryrztxtytz".Substring(c * 2, 2)}", comps[c], "Joint " + JointLabel(j), () => JointPose[o],
                    v => { JointPose[o] = v; PoseVersion++; Touch(LayerChange.Pose | LayerChange.Light); },
                    c < 3 ? -180 : -2, c < 3 ? 180 : 2, c < 3 ? "°" : "", c < 3, c < 3 ? "0.0" : "0.000");
            }
    }
}

// ── Accretion disks and the star field ────────────────────────────────────────────────────────
/// <summary>
/// A thin accretion disk around a massive mesh, in that mesh's equatorial plane (its own x–y plane): Keplerian orbits,
/// Novikov–Thorne brightness, Doppler and gravitational shifts. Radii are in multiples of the body's mass.
/// </summary>
public sealed class AccretionDiskLayer : Layer
{
    public override string KindLabel => "Accretion disk";
    public override string Glyph => "◎";
    string? _target;
    /// <summary>The mesh layer it orbits.</summary>
    public string? TargetLayerId { get => _target; set { _target = value; Touch(LayerChange.Structure); } }
    public double Inner { get; private set; }
    public double Outer { get; private set; } = 24;
    public double Temperature { get; private set; } = 6500;
    public double Rate { get; private set; } = 4;
    public double Doppler { get; private set; } = 1;
    public double Brightness { get; private set; } = 1;
    /// <summary>Solved: the disk is gas the Julia solver evolves with the spacetime (a Fishbone–Moncrief torus between
    /// the inner and outer edges), drawn from its density and temperature in final numerical renders; elsewhere, and
    /// when false, the painted disk.</summary>
    public bool Solved { get; private set; }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const string G = "Disk";
        yield return P("inner", "Inner radius (0 = ISCO)", G, () => Inner, v => { Inner = Math.Max(0, v); Touch(LayerChange.Material); }, 0, 40, "M");
        yield return P("outer", "Outer radius", G, () => Outer, v => { Outer = Math.Max(1, v); Touch(LayerChange.Material); }, 2, 200, "M");
        yield return P("temperature", "Temperature", G, () => Temperature, v => { Temperature = Math.Clamp(v, 500, 60000); Touch(LayerChange.Material); }, 1000, 30000, "K", format: "0");
        yield return P("rate", "Rotation rate", G, () => Rate, v => { Rate = v; Touch(LayerChange.Material); }, 0, 20, "×");
        yield return P("doppler", "Doppler and gravitational shift", G, () => Doppler, v => { Doppler = v >= .5 ? 1 : 0; Touch(LayerChange.Material); }, 0, 1, format: "0");
        yield return P("brightness", "Brightness", G, () => Brightness, v => { Brightness = Math.Max(0, v); Touch(LayerChange.Material); }, 0, 10, "×");
        yield return P("solved", "Solved gas (Julia solver)", G, () => Solved ? 1 : 0, v => { Solved = v >= .5; Touch(LayerChange.Structure); }, 0, 1, format: "0");
    }
}

/// <summary>A procedural star field where rays escape to infinity (another universe gets another sky).</summary>
public sealed class StarFieldLayer : Layer
{
    public override string KindLabel => "Star field";
    public override string Glyph => "✦";
    public double Brightness { get; private set; } = 1;
    /// <summary>RHI-2167: the lowest display level of the field, exposure-relative: the linear, pre-tone-map value a
    /// unit sky() star has at exposure 0, whatever the scene's light (0: off, the physical sky only).</summary>
    public double Floor { get; private set; }
    /// <summary>How the floor follows the camera: it loses this many stops for each stop the camera closes (0: a fixed
    /// display level; 1: it falls as the physical sky does). Washes the stars out beside the brightest things.</summary>
    public double Fade { get; private set; }

    /// <summary>The scale the kernel multiplies sky() by: the physical <paramref name="stars"/>, or the floor's
    /// floor · 2^(fade · exposure) / (0.9 · 2^exposure) when that is more (the kernel then applies exp2(expo) · 0.9).
    /// Exactly <paramref name="stars"/> when the floor is off.</summary>
    public static float Level(float stars, float floor, float fade, double exposure) =>
        floor > 0 ? Math.Max(stars, (float)(floor * Math.Pow(2, (fade - 1) * exposure) / .9)) : stars;

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        yield return P("brightness", "Brightness", "Stars", () => Brightness, v => { Brightness = Math.Max(0, v); Touch(LayerChange.Environment); }, 0, 10, "×");
        yield return P("floor", "Display floor (0 = physical)", "Stars", () => Floor, v => { Floor = Math.Max(0, v); Touch(LayerChange.Environment); }, 0, .1, "", format: "0.000");
        yield return P("fade", "Floor fade (stops per stop)", "Stars", () => Fade, v => { Fade = Math.Clamp(v, 0, 1); Touch(LayerChange.Environment); }, 0, 1, "", format: "0.000");
    }
}

// ── Wormholes ─────────────────────────────────────────────────────────────
/// <summary>How a wormhole's mouths move: freely from initial conditions through the gravitational field, or along their keys.</summary>
public enum WormholeMotion { Free, Keyframed }

/// <summary>One mouth of a wormhole.</summary>
public sealed class WormholeMouth
{
    public Vector3 Position { get; internal set; }
    /// <summary>Start velocity (scene units per second), Free motion only.</summary>
    public Vector3 Velocity { get; internal set; }
    /// <summary>Degrees about x, then y, then z (as a mesh's): the mouth's own z axis is its spin axis.</summary>
    public Vector3 Rotate { get; internal set; }
    /// <summary>The speed of the throat's equator as a fraction of c, as seen from this mouth's side (±0.95).</summary>
    public double Spin { get; internal set; }
    /// <summary>The mouth's mass at film time 0 (either sign). Mass that passes through adds to the mouth it entered
    /// and is taken from the one it left.</summary>
    public double Mass { get; internal set; }
    /// <summary>Where the simulation has the mouth at the current film time, its velocity and its mass now; null: the parameters.</summary>
    public Vector3? SimPosition { get; set; }
    public Vector3? SimVelocity { get; set; }
    public double? SimMass { get; set; }

    public Matrix4x4 Frame() => FrameOf(Rotate);
    public static Matrix4x4 FrameOf(Vector3 rotate) =>
        Matrix4x4.CreateRotationX(rotate.X * MathF.PI / 180) * Matrix4x4.CreateRotationY(rotate.Y * MathF.PI / 180) * Matrix4x4.CreateRotationZ(rotate.Z * MathF.PI / 180);
}

/// <summary>
/// A wormhole: two mouths joined by a throat of areal radius <see cref="Radius"/> and length <see cref="Length"/>, part
/// of the engine's gravity (see Wormholes.cs). Each mouth spins and drags frames, has a mass, and falls freely through
/// the field of everything else. Mouth B's side is <see cref="Offset"/> seconds later than mouth A's at film time 0;
/// after that the two clocks run as the mouths' speeds and surroundings make them.
/// </summary>
public sealed class WormholeLayer : Layer
{
    public override string KindLabel => "Wormhole";
    public override string Glyph => "∞";
    public WormholeMouth A { get; } = new();
    public WormholeMouth B { get; } = new();
    public double Radius { get; private set; } = 1;
    public double Length { get; private set; }
    public double Offset { get; private set; }
    /// <summary>The collapse's gravitational-wave burst (an artistic shortcut, see Kerr.metal's ripple): the film time the
    /// throat pinches off, the wave's strength (0: none) and its wavelength. Key the throat radius down to meet it.</summary>
    public double Pinch { get; private set; }
    public double Ripple { get; private set; }
    public double RippleLength { get; private set; } = 2;
    WormholeMotion _motion = WormholeMotion.Free;
    public WormholeMotion Motion { get => _motion; set { if (_motion == value) return; _motion = value; Touch(LayerChange.Structure | LayerChange.Transform | LayerChange.Light); } }
    /// <summary>The offset between the mouths' clocks at the current film time (the simulation's); null: <see cref="Offset"/>.</summary>
    public double? SimOffset { get; set; }

    public WormholeLayer() { Name = "Wormhole"; }

    /// <summary>A wormhole as the Layers panel adds it: mouth A at <paramref name="at"/>, mouth B 12 units along +x and
    /// turned half a turn about that line, so that looking along it through A the view out of B is upright and straight ahead.</summary>
    public static WormholeLayer Default(Vector3 at)
    {
        var w = new WormholeLayer();
        w.A.Position = at; w.B.Position = at + new Vector3(12, 0, 0); w.B.Rotate = new Vector3(180, 0, 0);
        return w;
    }

    /// <summary>The wormhole now, for the renderer and the simulation. Velocities become fractions of the light speed.</summary>
    public WormholeState State(double lightSpeed)
    {
        MouthState M(WormholeMouth m)
        {
            var f = m.Frame();
            D3 Ax(Vector3 v) => D3.From(Vector3.TransformNormal(v, f)).Normalized;
            var ez = Ax(Vector3.UnitZ); var ex = Ax(Vector3.UnitX); ex = (ex - ez * D3.Dot(ex, ez)).Normalized;
            var v = lightSpeed > 0 ? D3.From(m.SimVelocity ?? (Motion == WormholeMotion.Free ? m.Velocity : Vector3.Zero)) * (1 / lightSpeed) : default;
            if (v.Length > .999) v = v * (.999 / v.Length);
            return new MouthState(D3.From(m.SimPosition ?? m.Position), ex, D3.Cross(ez, ex), ez, m.Spin, m.SimMass ?? m.Mass, v);
        }
        return new WormholeState(Id, Radius, Length, M(A), M(B), SimOffset ?? Offset) { Pinch = Pinch, Ripple = Ripple, RippleLength = RippleLength };
    }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const LayerChange C = LayerChange.Transform | LayerChange.Light;
        yield return P("radius", "Throat radius", "Throat", () => Radius, v => { Radius = Math.Max(.1, v); Touch(C); }, .1, 200, "M", format: "0.000");
        yield return P("length", "Throat length", "Throat", () => Length, v => { Length = Math.Max(0, v); Touch(C); }, 0, 500, "M", format: "0.000");
        yield return P("offset", "Mouth B is later by", "Time", () => Offset, v => { Offset = Math.Clamp(v, -60, 60); Touch(C); }, -60, 60, "s", format: "0.000");
        yield return P("pinch", "Pinches off at", "Collapse", () => Pinch, v => { Pinch = Math.Max(0, v); Touch(C); }, 0, 600, "s", format: "0.000");
        yield return P("ripple", "Wave strength", "Collapse", () => Ripple, v => { Ripple = Math.Clamp(v, 0, 1); Touch(C); }, 0, 1, "", format: "0.000");
        yield return P("rippleLength", "Wavelength", "Collapse", () => RippleLength, v => { RippleLength = Math.Clamp(v, .05, 200); Touch(C); }, .05, 200, "M", format: "0.000");
        foreach (var (m, id, name) in new[] { (A, "a", "Mouth A"), (B, "b", "Mouth B") })
        {
            var mouth = m; var start = Motion == WormholeMotion.Free ? "Start position" : "Position";
            yield return P(id + ".tx", start + " X", name, () => mouth.Position.X, v => { mouth.Position = mouth.Position with { X = (float)v }; Touch(C); }, -60, 60, "M");
            yield return P(id + ".ty", start + " Y", name, () => mouth.Position.Y, v => { mouth.Position = mouth.Position with { Y = (float)v }; Touch(C); }, -60, 60, "M");
            yield return P(id + ".tz", start + " Z", name, () => mouth.Position.Z, v => { mouth.Position = mouth.Position with { Z = (float)v }; Touch(C); }, -60, 60, "M");
            yield return P(id + ".vx", "Start velocity X", name, () => mouth.Velocity.X, v => { mouth.Velocity = mouth.Velocity with { X = (float)v }; Touch(C); }, -20, 20, "M/s", format: "0.000");
            yield return P(id + ".vy", "Start velocity Y", name, () => mouth.Velocity.Y, v => { mouth.Velocity = mouth.Velocity with { Y = (float)v }; Touch(C); }, -20, 20, "M/s", format: "0.000");
            yield return P(id + ".vz", "Start velocity Z", name, () => mouth.Velocity.Z, v => { mouth.Velocity = mouth.Velocity with { Z = (float)v }; Touch(C); }, -20, 20, "M/s", format: "0.000");
            yield return P(id + ".rx", "Rotation X", name, () => mouth.Rotate.X, v => { mouth.Rotate = mouth.Rotate with { X = (float)v }; Touch(C); }, -180, 180, "°", true, "0.0");
            yield return P(id + ".ry", "Rotation Y", name, () => mouth.Rotate.Y, v => { mouth.Rotate = mouth.Rotate with { Y = (float)v }; Touch(C); }, -180, 180, "°", true, "0.0");
            yield return P(id + ".rz", "Rotation Z", name, () => mouth.Rotate.Z, v => { mouth.Rotate = mouth.Rotate with { Z = (float)v }; Touch(C); }, -180, 180, "°", true, "0.0");
            yield return P(id + ".spin", "Spin", name, () => mouth.Spin, v => { mouth.Spin = Math.Clamp(v, -.95, .95); Touch(C); }, -.95, .95, "c", format: "0.000");
            yield return P(id + ".mass", "Mass", name, () => mouth.Mass, v => { mouth.Mass = Math.Clamp(v, -10, 50); Touch(C); }, -10, 50, "M", format: "0.000");
        }
    }
}

// ── Lights ────────────────────────────────────────────────────────────────
public enum LightType { Point, Spot, Directional, Area, Environment, MeshEmissive, Ambient }
public enum AreaShape { Rectangle, Disk, Sphere }

public sealed class LightLayer : Layer
{
    public LightType Type { get; }
    public override string KindLabel => Type switch
    {
        LightType.Point => "Point light", LightType.Spot => "Spot light", LightType.Directional => "Directional light", LightType.Area => $"{Shape} area light",
        LightType.Environment => "Environment light", LightType.MeshEmissive => "Mesh light", _ => "Ambient light",
    };
    public override string Glyph => Type switch
    {
        LightType.Point => "●", LightType.Spot => "◣", LightType.Directional => "☀", LightType.Area => "▭", LightType.Environment => "◯", LightType.MeshEmissive => "◆", _ => "◌",
    };

    public LightLayer(LightType type)
    {
        Type = type;
        Name = KindLabel;
        (Intensity, Range) = type switch
        {
            LightType.Point => (40.0, 0.0), LightType.Spot => (80, 0), LightType.Directional => (2, 0), LightType.Area => (6, 0),
            LightType.Environment => (1, 0), LightType.MeshEmissive => (4, 0), _ => (.15, 0),
        };
    }

    Vector3 _color = Vector3.One;
    public Vector3 Color { get => _color; set { _color = value; Touch(LayerChange.Light); } }
    double _intensity, _range, _yaw = 210, _pitch = -35, _cone = 30, _soft = .25, _width = 2, _height = 2, _radius = .25, _envRot, _occlusion = .6, _aoDistance = 1.5;
    public double Intensity { get => _intensity; set { _intensity = Math.Max(0, value); Touch(LayerChange.Light); } }
    /// <summary>Distance at which point, spot and area lights fade out completely; 0 keeps the plain inverse square.</summary>
    public double Range { get => _range; set { _range = Math.Max(0, value); Touch(LayerChange.Light); } }
    public Vector3 Position { get; private set; } = new(0, 0, 0);
    public void SetPosition(Vector3 p) { Position = p; Touch(LayerChange.Light); }
    /// <summary>Where the light points: degrees about +z from +x, and up from the equator.</summary>
    public double Yaw { get => _yaw; set { _yaw = value; Touch(LayerChange.Light); } }
    public double Pitch { get => _pitch; set { _pitch = Math.Clamp(value, -90, 90); Touch(LayerChange.Light); } }
    /// <summary>Spot cone half-angle in degrees, and the fraction of it given to the soft edge.</summary>
    public double ConeAngle { get => _cone; set { _cone = Math.Clamp(value, 1, 89); Touch(LayerChange.Light); } }
    public double ConeSoftness { get => _soft; set { _soft = Math.Clamp(value, 0, 1); Touch(LayerChange.Light); } }
    AreaShape _shape;
    public AreaShape Shape { get => _shape; set { _shape = value; Touch(LayerChange.Light | LayerChange.Structure); } }
    public double Width { get => _width; set { _width = Math.Max(.01, value); Touch(LayerChange.Light); } }
    public double Height { get => _height; set { _height = Math.Max(.01, value); Touch(LayerChange.Light); } }
    /// <summary>Disk and sphere area lights: radius. Point and spot lights: the size of the bulb, which softens shadows.</summary>
    public double Radius { get => _radius; set { _radius = Math.Max(0, value); Touch(LayerChange.Light); } }
    bool _shadows = true;
    public bool CastShadows { get => _shadows; set { _shadows = value; Touch(LayerChange.Light); } }

    // environment
    string? _envPath;
    /// <summary>An equirectangular HDRI (.hdr) or LDR image (.png, .jpg); without one, a sky gradient tinted by <see cref="Color"/>.</summary>
    public string? EnvironmentPath { get => _envPath; set { _envPath = value; Touch(LayerChange.Environment); } }
    public double EnvRotation { get => _envRot; set { _envRot = value; Touch(LayerChange.Light); } }
    bool _background = true;
    /// <summary>Show the environment where rays escape, lensed by the hole, in place of the procedural star field.</summary>
    public bool ShowAsBackground { get => _background; set { _background = value; Touch(LayerChange.Light); } }
    Vector3 _ground = new(.18f, .16f, .14f);
    public Vector3 GroundColor { get => _ground; set { _ground = value; Touch(LayerChange.Environment); } }

    // mesh emissive
    string? _target;
    public string? TargetLayerId { get => _target; set { _target = value; Touch(LayerChange.Light | LayerChange.Material); } }
    int _targetSub = -1;
    /// <summary>Which submesh of the target glows; −1 for the whole mesh.</summary>
    public int TargetSubmesh { get => _targetSub; set { _targetSub = value; Touch(LayerChange.Light | LayerChange.Material); } }

    // ambient / GI
    /// <summary>How much nearby geometry darkens the fill (ambient occlusion), 0 for flat fill.</summary>
    public double Occlusion { get => _occlusion; set { _occlusion = Math.Clamp(value, 0, 1); Touch(LayerChange.Light); } }
    public double AoDistance { get => _aoDistance; set { _aoDistance = Math.Max(.05, value); Touch(LayerChange.Light); } }

    public Vector3 Direction()
    {
        double y = Yaw * Math.PI / 180, p = Pitch * Math.PI / 180;
        return new Vector3((float)(Math.Cos(p) * Math.Cos(y)), (float)(Math.Cos(p) * Math.Sin(y)), (float)Math.Sin(p));
    }

    public bool HasPosition => Type is LightType.Point or LightType.Spot or LightType.Area;
    public bool HasDirection => Type is LightType.Spot or LightType.Directional or LightType.Area;

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const string L = "Light";
        yield return P("intensity", "Intensity", L, () => Intensity, v => Intensity = v, 0, Type switch { LightType.Point or LightType.Spot => 400, LightType.Ambient => 2, LightType.Directional or LightType.Environment => 10, _ => 50 }, format: "0.00");
        yield return P("r", "Red", L, () => Color.X, v => Color = Color with { X = (float)Math.Max(0, v) }, 0, 1);
        yield return P("g", "Green", L, () => Color.Y, v => Color = Color with { Y = (float)Math.Max(0, v) }, 0, 1);
        yield return P("b", "Blue", L, () => Color.Z, v => Color = Color with { Z = (float)Math.Max(0, v) }, 0, 1);
        if (HasPosition)
        {
            const string T = "Position";
            yield return P("px", "Position X", T, () => Position.X, v => SetPosition(Position with { X = (float)v }), -60, 60, "M");
            yield return P("py", "Position Y", T, () => Position.Y, v => SetPosition(Position with { Y = (float)v }), -60, 60, "M");
            yield return P("pz", "Position Z", T, () => Position.Z, v => SetPosition(Position with { Z = (float)v }), -60, 60, "M");
        }
        if (HasDirection)
        {
            yield return P("yaw", "Aim yaw", "Direction", () => Yaw, v => Yaw = v, -180, 180, "°", true, "0.0");
            yield return P("pitch", "Aim pitch", "Direction", () => Pitch, v => Pitch = v, -90, 90, "°", false, "0.0");
        }
        if (Type is LightType.Point or LightType.Spot or LightType.Area)
            yield return P("range", "Range (0 = none)", L, () => Range, v => Range = v, 0, 100, "M", format: "0.0");
        if (Type is LightType.Point or LightType.Spot)
            yield return P("radius", "Bulb radius", L, () => Radius, v => Radius = v, 0, 2, "M", format: "0.000");
        if (Type == LightType.Spot)
        {
            yield return P("cone", "Cone angle", "Cone", () => ConeAngle, v => ConeAngle = v, 1, 89, "°", format: "0.0");
            yield return P("soft", "Edge softness", "Cone", () => ConeSoftness, v => ConeSoftness = v, 0, 1, format: "0%");
        }
        if (Type == LightType.Area)
        {
            if (Shape == AreaShape.Rectangle)
            {
                yield return P("width", "Width", "Shape", () => Width, v => Width = v, .05, 20, "M");
                yield return P("height", "Height", "Shape", () => Height, v => Height = v, .05, 20, "M");
            }
            else yield return P("radius", "Radius", "Shape", () => Radius, v => Radius = v, .02, 10, "M", format: "0.000");
        }
        if (Type == LightType.Environment)
            yield return P("rotation", "Rotation", "Environment", () => EnvRotation, v => EnvRotation = v, -180, 180, "°", true, "0.0");
        if (Type == LightType.Ambient)
        {
            yield return P("occlusion", "Occlusion", "Bounce", () => Occlusion, v => Occlusion = v, 0, 1, format: "0%");
            yield return P("aoDistance", "Occlusion distance", "Bounce", () => AoDistance, v => AoDistance = v, .05, 10, "M");
        }
    }
}

// ── Custom shader ─────────────────────────────────────────────────────────
/// <summary>A field of the shader's <c>Params</c> struct, laid out as Metal lays it out.</summary>
public sealed class CustomParam
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "float";
    public int Components { get; init; } = 1;
    public int Offset { get; set; }
    public double Min { get; init; }
    public double Max { get; init; } = 1;
    public bool IsColor { get; init; }
    public bool IsInt => Type.StartsWith("int", StringComparison.Ordinal) || Type == "bool";
    public double[] Values { get; init; } = [];
    public string Label { get; init; } = "";
}

/// <summary>
/// A layer drawn by the user's own Metal code. The file declares a <c>struct Params</c> (fields annotated with
/// <c>// @param min=0 max=1 default=0.5 color label="…"</c>) and one or both of
/// <c>float4 volume(VolumeIn in, constant Params&amp; p)</c>, sampled along every bent light ray so it is lensed, and
/// <c>float4 screen(ScreenIn in, constant Params&amp; p)</c>, composited over the finished frame.
/// </summary>
public sealed class CustomLayer : Layer
{
    public override string KindLabel => HasSpacetime ? "Spacetime" : (HasVolume, HasScreen) switch { (true, true) => "Custom volume + screen", (true, _) => "Custom volume", (_, true) => "Custom screen", _ => "Custom shader" };
    public override string Glyph => "ƒ";

    public string Path { get; private set; } = "";
    public string Source { get; private set; } = "";
    public List<CustomParam> Fields { get; } = [];
    public int ParamsSize { get; private set; } = 16;
    public bool HasVolume { get; private set; }
    public bool HasScreen { get; private set; }
    /// <summary>Defines metric_lower, observer and trace: it replaces the straight rays with its own (a black hole).</summary>
    public bool HasSpacetime { get; private set; }
    /// <summary>Defines float3 background(float3 dir, Params): what escaping rays see.</summary>
    public bool HasBackground { get; private set; }
    public bool VolumeTakesParams { get; private set; }
    public bool ScreenTakesParams { get; private set; }
    /// <summary>The compiler's message when the shader failed to build (the previous good version keeps rendering).</summary>
    public string? Error { get; set; }
    public int SourceVersion { get; private set; }

    public CustomLayer(string path) { Load(path); Name = System.IO.Path.GetFileNameWithoutExtension(path); }

    /// <summary>Read (or re-read) the file; values of fields that keep their name and type survive.</summary>
    public void Load(string path)
    {
        Path = path;
        Source = File.ReadAllText(path);
        var old = Fields.ToDictionary(f => f.Name + ":" + f.Type);
        Fields.Clear(); Fields.AddRange(ParseParams(Source, out var size)); ParamsSize = size;
        foreach (var f in Fields) if (old.TryGetValue(f.Name + ":" + f.Type, out var o)) Array.Copy(o.Values, f.Values, Math.Min(o.Values.Length, f.Values.Length));
        var vol = Regex.Match(Source, @"float4\s+volume\s*\(([^)]*)\)");
        var scr = Regex.Match(Source, @"float4\s+screen\s*\(([^)]*)\)");
        HasVolume = vol.Success; HasScreen = scr.Success;
        HasSpacetime = Regex.IsMatch(Source, @"float4\s+metric_lower\s*\(") && Regex.IsMatch(Source, @"float4\s+observer\s*\(") && Regex.IsMatch(Source, @"\bint\s+trace\s*\(");
        HasBackground = Regex.IsMatch(Source, @"float3\s+background\s*\(");
        VolumeTakesParams = vol.Success && vol.Groups[1].Value.Contains("Params", StringComparison.Ordinal);
        ScreenTakesParams = scr.Success && scr.Groups[1].Value.Contains("Params", StringComparison.Ordinal);
        Error = HasVolume || HasScreen || HasSpacetime || HasBackground ? null
            : "The file defines none of float4 volume(VolumeIn, …), float4 screen(ScreenIn, …), a spacetime (metric_lower, observer and trace) or float3 background(float3, …).";
        SourceVersion++;
        Touch(LayerChange.Shader | LayerChange.Structure);
    }

    static readonly Dictionary<string, (int Comps, int Size, int Align)> Types = new()
    {
        ["float"] = (1, 4, 4), ["float2"] = (2, 8, 8), ["float3"] = (3, 16, 16), ["float4"] = (4, 16, 16),
        ["int"] = (1, 4, 4), ["int2"] = (2, 8, 8), ["int3"] = (3, 16, 16), ["int4"] = (4, 16, 16), ["uint"] = (1, 4, 4), ["bool"] = (1, 1, 1),
        ["half"] = (1, 2, 2), ["half2"] = (2, 4, 4), ["half3"] = (3, 8, 8), ["half4"] = (4, 8, 8),
    };

    internal static List<CustomParam> ParseParams(string src, out int size)
    {
        var list = new List<CustomParam>(); size = 16;
        var m = Regex.Match(src, @"struct\s+Params\s*\{(.*?)\}\s*;", RegexOptions.Singleline);
        if (!m.Success) return list;
        var offset = 0; var maxAlign = 4;
        foreach (var raw in m.Groups[1].Value.Split('\n'))
        {
            var line = raw.Trim();
            var f = Regex.Match(line, @"^(\w+)\s+(\w+)\s*;(.*)$");
            if (!f.Success || !Types.TryGetValue(f.Groups[1].Value, out var t)) continue;
            var ann = f.Groups[3].Value;
            double A(string key, double fallback) { var a = Regex.Match(ann, key + @"\s*=\s*(-?[\d.eE+-]+)"); return a.Success ? double.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture) : fallback; }
            var isColor = Regex.IsMatch(ann, @"\bcolor\b");
            var def = Regex.Match(ann, @"default\s*=\s*([-\d.eE+,\s]+)");
            var defaults = def.Success ? def.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray() : [];
            var values = new double[t.Comps];
            for (var i = 0; i < t.Comps; i++) values[i] = defaults.Length == 0 ? (isColor ? 1 : 0) : defaults[Math.Min(i, defaults.Length - 1)];
            var label = Regex.Match(ann, "label\\s*=\\s*\"([^\"]*)\"");
            offset = (offset + t.Align - 1) / t.Align * t.Align;
            list.Add(new CustomParam
            {
                Name = f.Groups[2].Value, Type = f.Groups[1].Value, Components = t.Comps, Offset = offset, IsColor = isColor,
                Min = A("min", 0), Max = A("max", isColor ? 1 : Math.Max(1, values.Max() * 2)), Values = values,
                Label = label.Success ? label.Groups[1].Value : f.Groups[2].Value,
            });
            offset += t.Size; maxAlign = Math.Max(maxAlign, t.Align);
        }
        size = Math.Max(16, (offset + maxAlign - 1) / maxAlign * maxAlign);
        return list;
    }

    /// <summary>The Params struct's bytes.</summary>
    public void Pack(Span<byte> dst)
    {
        dst.Clear();
        foreach (var f in Fields)
            for (var c = 0; c < f.Components; c++)
            {
                var v = f.Values[c];
                switch (f.Type.TrimEnd('2', '3', '4'))
                {
                    case "float": BitConverter.TryWriteBytes(dst[(f.Offset + c * 4)..], (float)v); break;
                    case "half": BitConverter.TryWriteBytes(dst[(f.Offset + c * 2)..], (Half)v); break;
                    case "bool": dst[f.Offset] = (byte)(v != 0 ? 1 : 0); break;
                    case "uint": BitConverter.TryWriteBytes(dst[(f.Offset + c * 4)..], (uint)Math.Max(0, Math.Round(v))); break;
                    default: BitConverter.TryWriteBytes(dst[(f.Offset + c * 4)..], (int)Math.Round(v)); break;
                }
            }
    }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        string[] suffix = ["x", "y", "z", "w"], colorSuffix = ["red", "green", "blue", "alpha"];
        foreach (var f in Fields)
            for (var c = 0; c < f.Components; c++)
            {
                var k = c; var field = f;
                var name = f.Components == 1 ? f.Label : $"{f.Label} {(f.IsColor ? colorSuffix[c] : suffix[c])}";
                yield return P($"p.{f.Name}.{c}", name, "Parameters", () => field.Values[k], v => { field.Values[k] = field.IsInt ? Math.Round(v) : v; Touch(LayerChange.Material); },
                    f.Min, f.Max, format: f.IsInt ? "0" : "0.000");
            }
    }
}
