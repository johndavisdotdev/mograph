using System.Numerics;
using System.Text;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview.Relativity;

namespace Mograph.Controls.Preview;

/// <summary>How a solve ended: whether there is a solve to use now, what to tell the user, and the solve.</summary>
public sealed record SolveResult(bool Ok, string Message, ISolvedSpacetime? Solved);

/// <summary>What a solve is asked: the bodies and wormholes as the field equations see them, and how far and how finely.</summary>
/// <param name="LoadFrom">A solve saved earlier for this same scene, read in place of solving (the Julia solver's).</param>
public sealed record SolveJob(IReadOnlyList<DynamicBody> Bodies, IReadOnlyList<DynamicWormhole> Wormholes, double LightSpeed, double FilmSeconds,
    SolveQuality Quality, IProgress<(double Fraction, string Note)>? Progress, CancellationToken Cancel, string? LoadFrom);

/// <summary>A simulated body at a film time, in the chart it started in: centre, velocity (units per film second) and its
/// axes, all mapped back by <c>Carry⁻¹</c>, so they run on continuously through a wormhole crossing. Carry is every
/// crossing so far (null: none); the body is drawn at <c>Carry?.Point(X) ?? X</c>. Through is its latest crossing.</summary>
public readonly record struct BodyFrame(D3 X, D3 V, D3 Ex, D3 Ey, D3 Ez, Rigid? Carry, Crossing? Through);

/// <summary>
/// The scene's motion, with no window. Free meshes move from their initial conditions through the gravitational field
/// (<see cref="Dynamics"/>); keyframed meshes follow their keys but, when they have mass, still pull on the free ones.
/// The simulation is rebuilt whenever an input changes (a start position, velocity, mass, spin, size, thrust key,
/// motion mode or the light speed) and extended in time as frames ask for later times. A spacetime solved from the
/// field equations, while it is current (made from the scene as it is now), takes over the motion and the light.
/// Made once per scene: it puts itself in the scene's <c>Prepare</c>, <c>SolvedLight</c>, <c>JumpedBetween</c>,
/// <c>TransformAt</c> and <c>CameraAt</c>, and is the animation's <c>Attach</c>: a camera attached to a layer rides its body.
/// </summary>
public sealed class SceneSimulation : IDisposable
{
    readonly IRenderScene _scene;
    readonly SceneAnimation _anim;
    Dynamics? _dynamics;
    string _dynamicsKey = "";
    ISolvedSpacetime? _solved;
    string _solvedKey = "", _solveKeyNow = "";
    List<MeshLayer> _solveLayers = [];
    readonly Dictionary<string, (Vector3 LocalCentre, double R0, double Scale0)> _shapes = [];
    List<MeshLayer> _dynLayers = [];
    List<WormholeLayer> _dynWorms = [];
    int _eventsShown;
    double _span = 20;

    public SceneSimulation(IRenderScene scene, SceneAnimation anim)
    {
        _scene = scene; _anim = anim;
        anim.Attach = CameraOn;
        scene.CameraRides = (n, t) => anim.AttachedTo(anim.ActiveCamera) is { } layer ? CrossingOf(layer, n, t) : null;
        scene.Prepare = Apply;
        scene.HoldMotion = Hold;
        scene.CameraAt = t => anim.HasCameraKeys ? anim.CameraAt(anim.ActiveCamera, t, scene.Camera) : scene.Camera;
        scene.SolvedLight = t => SolvedCurrent ? _solved!.LightData(t, camera: scene.LightCamera, bodyIds: scene.LightBodyIds) : null;
        // past positions for light that left long ago: free meshes from the simulation, the others from their keys
        scene.JumpedBetween = JumpedBetween;
        scene.TransformAt = (m, t) => (m.Motion == MeshMotion.Free || SolvedCurrent) && TranslationAt(m, t) is { } tr
            ? m.ObjectToWorldAt(id => anim.LayerValue(m, id, t), tr, TurnAt(m, t))
            : m.ObjectToWorldAt(id => anim.LayerValue(m, id, t));
    }

    /// <summary>Seconds of film to solve, from the start: at least 1, at most the film's length.</summary>
    public double SolveSpan { get => _span; set => _span = Math.Clamp(value, 1, Math.Max(FilmClock.Duration, 1)); }

    /// <summary>The solver <see cref="SolveAsync"/> runs; null: <see cref="SpacetimeSolver.Kind"/> (MOGRAPH_SOLVER, --solver).</summary>
    public SolverKind? Kind { get; set; }

    /// <summary>Where the Julia solver's library is, or null when it is not built here.</summary>
    public Func<string?> JuliaLibrary { get; set; } = JuliaSolver.LibraryPath;

    /// <summary>Runs a solve; null: the solver <see cref="Kind"/> names (or, with a saved solve, the Julia solver's reader).</summary>
    public Func<SolveJob, ISolvedSpacetime?>? RunSolver { get; set; }

    /// <summary>The last solve, current or not.</summary>
    public ISolvedSpacetime? Solved => _solved;
    /// <summary>The last solve was made from the scene as it is now, so it moves the bodies and bends the light.</summary>
    public bool SolvedCurrent => _solved is not null && _solvedKey == _solveKeyNow;
    /// <summary>There is a solve, but the scene has changed since.</summary>
    public bool OutOfDate => _solved is not null && !SolvedCurrent;

    /// <summary>How many times the simulation's inputs have been checked for a change (its key made from every simulated
    /// layer's parameters and keys): a measure of the per-frame cost, for the tests.</summary>
    public int InputChecks { get; private set; }

    /// <summary>Something the simulation saw happen (a merger, a mesh through a wormhole); also written to stderr.</summary>
    public event Action<string>? MotionEvent;

    /// <summary>The motion in use: the solved spacetime when it is current, else the approximation.</summary>
    IMotion? Motion => SolvedCurrent ? _solved : _dynamics;

    /// <summary>Whether the simulation took a mesh through a wormhole between two film times.</summary>
    bool JumpedBetween(MeshLayer m, double t0, double t1)
    {
        if (SolvedCurrent || _dynamics is not { } dyn || _dynWorms.Count == 0 || dyn.IndexOf(m.Id) is not (var i and >= 0)) return false;
        var (a, b) = (dyn.At(i, t0), dyn.At(i, t1));
        return a.Absent != b.Absent || a.Turn != b.Turn || (b.X - a.X).Length > 4 * Math.Abs(t1 - t0) * (a.V.Length + b.V.Length + 1e-9);
    }

    double? Param(MeshLayer m, string id, double t) => _anim.LayerValue(m, id, t);

    Matrix4x4 KeyedTransform(MeshLayer m, double t) => m.ObjectToWorldAt(id => Param(m, id, t));

    /// <summary>What going through wormholes has done to a free mesh by film time t: turned it, or (while it is inside
    /// a wormhole whose far side is later) taken it out of the scene, as a scale to nothing.</summary>
    Matrix4x4? TurnAt(MeshLayer m, double t)
    {
        if (_dynamics is not { } d || SolvedCurrent || m.Motion != MeshMotion.Free || d.IndexOf(m.Id) is not (var i and >= 0)) return null;
        var s = d.At(i, t);
        return s.Absent ? Matrix4x4.CreateScale(1e-6f) : s.Turn?.ToMatrix();
    }

    (Vector3 LocalCentre, double R0, double Scale0) Shape(MeshLayer m)
    {
        if (_shapes.TryGetValue(m.Id, out var s)) return s;
        var pos = m.Asset.Positions;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var p in pos) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        var c = pos.Length > 0 ? (lo + hi) * .5f : Vector3.Zero;
        // radius in world units at the layer's scale now (rotation does not change it; axis scales are folded in)
        var o2w = m.ObjectToWorldAt(id => id is "tx" or "ty" or "tz" ? 0 : null, Vector3.Zero);
        var wc = Vector3.Transform(c, o2w); double r = 0;
        var stride = Math.Max(1, pos.Length / 20000);
        for (var i = 0; i < pos.Length; i += stride) r = Math.Max(r, (Vector3.Transform(pos[i], o2w) - wc).Length());
        return _shapes[m.Id] = (c, r, m.Scale);
    }

    /// <summary>The world centre of a mesh with a given transform.</summary>
    Vector3 Centre(MeshLayer m, Matrix4x4 o2w) => Vector3.Transform(Shape(m).LocalCentre, o2w);

    /// <summary>The layer translation that puts a free mesh's centre where the simulation has it at film time t.</summary>
    Vector3? TranslationAt(MeshLayer m, double t)
    {
        if (Motion is not { } mo || mo.IndexOf(m.Id) is not (var i and >= 0)) return null;
        var x = mo.At(i, t).X.ToVector3();
        var o2w = m.ObjectToWorldAt(id => Param(m, id, t), null, TurnAt(m, t));   // turned as going through wormholes has turned it
        return x - (Centre(m, o2w) - o2w.Translation);
    }

    string DynamicsKey(List<MeshLayer> layers, List<WormholeLayer>? worms = null)
    {
        InputChecks++; FrameProfile.Count("sim.inputChecks");
        var sb = new StringBuilder().Append(_scene.LightSpeed).Append('|');
        void Keys(Layer l)
        {
            foreach (var p in l.Params())
                if (_anim.Find(SceneAnimation.CurveId(l, p)) is { Curve.Keys.Count: > 0 } ap)
                    foreach (var k in ap.Curve.Keys) sb.Append(p.Id).Append(k.Time).Append(',').Append(k.Value).Append(k.Interpolation).Append(';');
        }
        foreach (var m in layers)
        {
            sb.Append(m.Id).Append(m.Motion).Append(m.Translate).Append(m.Velocity).Append(m.Acceleration).Append(m.Mass).Append(m.Spin).Append(m.Scale).Append(m.Rotate).Append(m.AxisScale);
            Keys(m);
        }
        foreach (var w in worms ?? [])
        {
            sb.Append('|').Append(w.Id).Append(w.Motion).Append(w.Radius).Append(',').Append(w.Length).Append(',').Append(w.Offset).Append(',').Append(w.Pinch);
            foreach (var m in new[] { w.A, w.B }) sb.Append(m.Position).Append(m.Velocity).Append(m.Rotate).Append(m.Spin).Append(',').Append(m.Mass);
            Keys(w);
        }
        return sb.ToString();
    }

    int _held;
    List<MeshLayer> _heldMeshes = [];

    /// <summary>The scene's <c>HoldMotion</c>: check the inputs once now, then take them as unchanged until the result is
    /// disposed (holds nest).</summary>
    public IDisposable Hold()
    {
        _heldMeshes = EnsureDynamics();
        _held++;
        return new Release(this);
    }

    sealed class Release(SceneSimulation sim) : IDisposable
    {
        bool _done;
        public void Dispose() { if (!_done) { _done = true; sim._held--; } }
    }

    /// <summary>Rebuild the simulation if its inputs changed (unless they are held). Returns the visible meshes.</summary>
    List<MeshLayer> EnsureDynamics()
    {
        if (_held > 0) return _heldMeshes;
        var meshes = _scene.Layers.Items.OfType<MeshLayer>().Where(m => m.Visible).ToList();
        // the free meshes, and the keyframed ones that pull on them
        var layers = meshes.Where(m => m.Motion == MeshMotion.Free).ToList();
        // wormholes are part of the same simulation: their mouths fall, their clocks run, and what goes in comes out
        var worms = _scene.Layers.Items.OfType<WormholeLayer>().Where(w => w.Visible && w.Opacity > 0).Take(Wormholes.MaxOnGpu).ToList();
        if (layers.Count > 0 || worms.Count > 0) layers.AddRange(meshes.Where(m => m.Motion != MeshMotion.Free && m.Mass > 0));
        var key = DynamicsKey(layers, worms);
        if (key != _dynamicsKey)
        {
            FrameProfile.Count("sim.rebuild");
            _dynamicsKey = key; _shapes.Clear(); _dynLayers = layers; _dynWorms = worms; _eventsShown = 0;
            // a free mesh moves from its start velocity whether or not anything pulls on it (with nothing, it coasts)
            _dynamics = worms.Count > 0 || layers.Any(m => m.Motion == MeshMotion.Free) ? Build(layers, worms) : null;
        }
        return meshes;
    }

    /// <summary>A layer's body at film time t, in the chart it started in (see <see cref="BodyFrame"/>); null when the
    /// layer is not in the simulation (read even while a solve is current). The axes are the body's own (its keyed rotation); going through a wormhole turns
    /// them by Carry, which this frame leaves out.</summary>
    public BodyFrame? BodyAt(string layerId, double t)
    {
        // always the simulation, even while a solve is current: a solve keeps no Carry, and a camera riding a body
        // through a wormhole needs the body's own map and an unbroken line in the chart it started in
        EnsureDynamics();
        if (_dynamics is not { } d || d.IndexOf(layerId) is not (var i and >= 0)) return null;
        var s = d.At(i, t); var st = d.StateOf(i, t);
        var (x, v) = d.StartChartAt(i, t);
        var through = s.Carry is not null ? d.LastCrossing(i, t) : null;
        return new BodyFrame(x, v, st.Ex, D3.Cross(st.Ez, st.Ex), st.Ez, s.Carry, through);
    }


    /// <summary>
    /// The pose of a camera attached to a layer, in the chart the body started in: <paramref name="rest"/>'s position is
    /// an offset in the body's axes, contracted along its motion as the body's own length is, and its yaw, pitch and
    /// roll are taken in those axes. The path this makes is unbroken through a crossing; <see cref="Gravity.Track"/>
    /// carries it, where it reaches mid-throat, by the body's own map (<see cref="CrossingOf"/>), so the offset stays
    /// rigid in the body's frame on the far side. Null when the layer is not in the motion.
    /// </summary>
    public KerrCamera? CameraOn(string layerId, KerrCamera rest, double t)
    {
        if (BodyAt(layerId, t) is not { } f) return null;
        var p = rest.Position;
        var o = f.Ex * p.X + f.Ey * p.Y + f.Ez * p.Z;
        // the offset is contracted along the body's motion, γ from its speed in the chart
        var speed = f.V.Length; var c = Math.Max(_scene.LightSpeed, 1e-9);
        if (speed > 0)
        {
            var bh = f.V * (1 / speed); var beta = Math.Min(speed / c, 1 - 1e-12);
            o += bh * ((Math.Sqrt(1 - beta * beta) - 1) * D3.Dot(o, bh));
        }
        var q = f.X + o;
        var (bf, _, bu) = KerrMath.Basis(rest);
        D3 InBody(Vec3 v) => f.Ex * v.X + f.Ey * v.Y + f.Ez * v.Z;
        D3 F = InBody(bf), Up = InBody(bu);
        static Vec3 V(D3 v) => new(v.X, v.Y, v.Z);
        return KerrMath.FromBasis(V(q), V(F), V(Up), rest.Fov);
    }

    /// <summary>How far past the camera's own crossing a body it rides is looked for at the same mouth (film seconds):
    /// a camera keyed ahead of its body reaches the throat first.</summary>
    const double RideLookahead = 10;

    /// <summary>A layer's body's n-th wormhole crossing (counted from 0), looked for up to <see cref="RideLookahead"/>
    /// past film time t, in the simulation (also while a solve is current: a solve keeps no crossings); null when there is none.</summary>
    public Crossing? CrossingOf(string layerId, int n, double t)
    {
        EnsureDynamics();
        return _dynamics is { } d && d.IndexOf(layerId) is var i and >= 0 ? d.CrossingOf(i, n, t + RideLookahead) : null;
    }

    static (D3 Ez, D3 Ex) Axes(Matrix4x4 o2w) =>
        (D3.From(Vector3.Normalize(new Vector3(o2w.M31, o2w.M32, o2w.M33))), D3.From(Vector3.Normalize(new Vector3(o2w.M11, o2w.M12, o2w.M13))));

    /// <summary>The scene's <c>Prepare</c>: rebuild the simulation if its inputs changed, then place every simulated
    /// mesh and wormhole mouth at film time t.</summary>
    public void Apply(double t)
    {
        using var applySpan = FrameProfile.Span("sim.apply");
        var meshes = EnsureDynamics();
        _solveLayers = SolveLayers(meshes);
        _solveKeyNow = DynamicsKey(_solveLayers, SolveWormholes()) + "|" + SolveSpan;
        var solved = SolvedCurrent;
        _scene.SolvedHoldsWormholes = solved && _solved!.Wormholes > 0;
        var motion = Motion;
        var names = solved ? _solveLayers : _dynLayers;
        foreach (var m in _scene.Layers.Items.OfType<MeshLayer>())
        {
            if (motion is null || motion.IndexOf(m.Id) is not (var i and >= 0)) { m.SimTranslate = null; m.SimMass = null; m.SimSheetBody = null; m.SimTurn = null; continue; }
            var s = motion.At(i, t);
            m.SimTurn = TurnAt(m, t);
            m.SimSheetBody = s.Sheet < 0 && -s.Sheet - 1 < names.Count ? names[-s.Sheet - 1].Id : null;
            m.SimTranslate = m.Motion == MeshMotion.Free || solved ? TranslationAt(m, t) : null;
            m.SimMass = Math.Abs(s.Mass - m.Mass) > 1e-12 ? s.Mass : null;
        }
        // the mouths: where the simulation has them, their masses now, and how far apart their clocks have run
        var dyn = solved ? null : _dynamics;
        // the camera's path is followed against the mouths as they were at each moment of it: where they were and, for a
        // keyed collapse, the throat's radius and length then (a solve that holds wormholes has them where its field
        // equations took them)
        var solvedNow = solved && _solved!.Wormholes > 0 ? _solved : null;
        _scene.WormholesThen = solvedNow is not null ? (then, now) => SolvedSpacetime.WithMouths(now, solvedNow.MouthsAt(then))
            : dyn is null || _dynWorms.Count == 0 ? null : WormholesThen(dyn);
        foreach (var w in _scene.Layers.Items.OfType<WormholeLayer>())
        {
            var wi = dyn is null ? -1 : _dynWorms.IndexOf(w);
            foreach (var (mouth, id) in new[] { (w.A, w.Id + "/a"), (w.B, w.Id + "/b") })
            {
                if (wi < 0 || dyn!.IndexOf(id) is not (var i and >= 0)) { mouth.SimPosition = null; mouth.SimVelocity = null; mouth.SimMass = null; continue; }
                var s = dyn.At(i, t);
                mouth.SimPosition = s.X.ToVector3(); mouth.SimVelocity = s.V.ToVector3();
                mouth.SimMass = Math.Abs(s.Mass - mouth.Mass) > 1e-12 ? s.Mass : null;
            }
            w.SimOffset = wi >= 0 ? dyn!.OffsetAt(wi, t) : null;
        }
        if (dyn is not null)
            for (; _eventsShown < dyn.Events.Count; _eventsShown++) { Console.Error.WriteLine("[motion] " + dyn.Events[_eventsShown]); MotionEvent?.Invoke(dyn.Events[_eventsShown]); }
        var falling = _dynLayers.Count(m => m.Motion == MeshMotion.Free) + _dynWorms.Count(w => w.Motion == WormholeMotion.Free) * 2;
        _scene.MotionNote = solved ? "solved spacetime" : _dynamics is null ? "" : falling == 0 ? "" : $"{falling} in free fall{(_dynamics.Stalled ? " (stalled)" : "")}";
    }

    /// <summary>The scene's <c>WormholesThen</c> while the simulation moves the mouths: each wormhole as it was at an
    /// earlier film time, its mouths where the simulation had them and its throat as keyed then. The camera's path asks
    /// at every one of its steps, so each wormhole's place in the simulation is looked up once, here.</summary>
    Func<double, IReadOnlyList<WormholeState>, IReadOnlyList<WormholeState>> WormholesThen(Dynamics dyn)
    {
        var at = new Dictionary<string, (int W, int A, int B)>();
        for (var wi = 0; wi < _dynWorms.Count; wi++)
        {
            var id = _dynWorms[wi].Id;
            if (at.ContainsKey(id)) continue;   // the first of a repeated id, as a search from the start finds
            if (dyn.IndexOf(id + "/a") is var ia and >= 0 && dyn.IndexOf(id + "/b") is var ib and >= 0) at[id] = (wi, ia, ib);
            else at[id] = (-1, -1, -1);
        }
        return (then, now) =>
        {
            var c = Math.Max(_scene.LightSpeed, 1e-9);
            var o = new WormholeState[now.Count];
            for (var k = 0; k < now.Count; k++)
            {
                var st = now[k];
                if (!at.TryGetValue(st.LayerId, out var x) || x.W < 0) { o[k] = st; continue; }
                MouthState M(MouthState m, int i)
                {
                    var s = dyn.At(i, then); var v = s.V * (1 / c); if (v.Length > .999) v *= .999 / v.Length;
                    return m with { C = s.X, V = v };
                }
                var (b, l) = dyn.ThroatAt(x.W, then);
                o[k] = st with { B = b, L = l, A = M(st.A, x.A), Bm = M(st.Bm, x.B), Offset = dyn.OffsetAt(x.W, then) };
            }
            return o;
        };
    }

    /// <summary>What the field equations see: every visible mesh with mass, and the free massless ones (test bodies).</summary>
    static List<MeshLayer> SolveLayers(List<MeshLayer> meshes) => meshes.Where(m => m.Mass > 0 || m.Motion == MeshMotion.Free).ToList();

    /// <summary>The wormholes the field equations are asked to hold: every visible one.</summary>
    List<WormholeLayer> SolveWormholes() => _scene.Layers.Items.OfType<WormholeLayer>().Where(w => w.Visible && w.Opacity > 0).ToList();

    /// <summary>Why the solver cannot run on this machine, or null when it can.</summary>
    string? Unavailable(SolverKind kind)
    {
        if (RunSolver is not null) return null;
        if (kind == SolverKind.Julia)
            return JuliaLibrary() is null
                ? "The Julia solver's library is not built on this machine (looked at MOGRAPH_JULIA_LIB, then julia/build/mographsolver/lib beside or above the app). " +
                  "Build it with julia/build.jl (julia -t 8 --project=julia/env-build julia/build.jl), or set MOGRAPH_JULIA_LIB to the library."
                : null;
        return OperatingSystem.IsMacOS() ? null : "The Metal solver needs macOS and its GPU; on this machine solve with the Julia solver (--solver julia).";
    }

    /// <summary>
    /// Solve the scene's spacetime for <see cref="SolveSpan"/> seconds of film; or, with <paramref name="loadFrom"/>, read
    /// a solve saved for this same scene and these options instead (the Julia solver's); with <paramref name="saveTo"/>,
    /// save the solve once it is done. The solve is kept, and is current until the scene changes. A solver that cannot
    /// run here, a failure or a cancellation give <c>Ok = false</c> and say why; the previous solve is kept.
    /// </summary>
    public async Task<SolveResult> SolveAsync(SolveQuality quality, IProgress<(double Fraction, string Note)>? progress, CancellationToken ct,
        string? loadFrom = null, string? saveTo = null)
    {
        var meshes = _scene.Layers.Items.OfType<MeshLayer>().Where(m => m.Visible).ToList();
        var layers = SolveLayers(meshes);
        var worms = SolveWormholes();
        if (!layers.Any(m => m.Mass > 0) && worms.Count == 0) return new SolveResult(false, "Nothing to solve: no mesh has mass and there is no wormhole.", null);
        var kind = loadFrom is not null || saveTo is not null ? SolverKind.Julia : Kind ?? SpacetimeSolver.Kind;
        if (Unavailable(kind) is { } why) return new SolveResult(false, why, null);
        _shapes.Clear();
        var bodies = BuildBodies(layers);
        var key = DynamicsKey(layers, worms) + "|" + SolveSpan;
        var job = new SolveJob(bodies, BuildWormholes(worms), _scene.LightSpeed, SolveSpan, quality, progress, ct, loadFrom);
        try
        {
            var run = RunSolver ?? (j => Run(kind, j));
            var s = await Task.Run(() => run(job), ct);
            if (!ReferenceEquals(s, _solved)) (_solved as IDisposable)?.Dispose();
            _solved = s; _solvedKey = key;
            // a save that fails does not lose the solve: it is kept for this session and said so
            if (saveTo is not null && s is not null)
            {
                try
                {
                    if (s is not JuliaSolvedSpacetime js) throw new InvalidOperationException("only the Julia solver's solves can be saved (--solver julia)");
                    await Task.Run(() => js.Save(saveTo));
                    Console.Error.WriteLine("[solve] saved to " + saveTo);
                }
                catch (Exception ex) { Console.Error.WriteLine("[solve] WARNING: the solve was not saved: " + ex.Message); }
            }
            if (s is null) return new SolveResult(false, "Nothing to solve.", null);
            foreach (var e in s.Events) Console.Error.WriteLine("[solve] " + e);
            return new SolveResult(true, string.Join("\n", new[] { s.Summary }.Concat(s.Notes).Concat(s.Events)), s);
        }
        catch (OperationCanceledException) { return new SolveResult(false, "Cancelled.", null); }
        catch (Exception ex) { return new SolveResult(false, "Failed: " + ex.Message, null); }
    }

    static ISolvedSpacetime? Run(SolverKind kind, SolveJob j) =>
        j.LoadFrom is not null ? SpacetimeSolver.Load(j.LoadFrom, j.Bodies, j.LightSpeed, j.FilmSeconds, j.Quality, j.Wormholes)
        : kind == SolverKind.Julia ? JuliaSolvedSpacetime.Solve(j.Bodies, j.LightSpeed, j.FilmSeconds, j.Quality, j.Progress, j.Cancel, j.Wormholes)
        : SolvedSpacetime.Solve(j.Bodies, j.LightSpeed, j.FilmSeconds, j.Quality, j.Progress, j.Cancel, j.Wormholes);

    static D3 Tidy(D3 x) => new(Math.Round(x.X, 5), Math.Round(x.Y, 5), Math.Round(x.Z, 5));
    Dynamics Build(List<MeshLayer> layers, List<WormholeLayer> worms) => new(BuildBodies(layers), _scene.LightSpeed, BuildWormholes(worms));

    List<DynamicWormhole> BuildWormholes(List<WormholeLayer> worms) => worms.Select(w =>
    {
        double P(string id, double now, double t) => _anim.LayerValue(w, id, t) ?? now;
        DynamicMouth Mouth(WormholeMouth m, string k)
        {
            D3 Pos(double t) => new(P(k + ".tx", m.Position.X, t), P(k + ".ty", m.Position.Y, t), P(k + ".tz", m.Position.Z, t));
            MouthFrame At(double t)
            {
                var f = WormholeMouth.FrameOf(new Vector3((float)P(k + ".rx", m.Rotate.X, t), (float)P(k + ".ry", m.Rotate.Y, t), (float)P(k + ".rz", m.Rotate.Z, t)));
                D3 Ax(Vector3 v) => D3.From(Vector3.TransformNormal(v, f));
                return new MouthFrame(Ax(Vector3.UnitX), Ax(Vector3.UnitY), Ax(Vector3.UnitZ), P(k + ".spin", m.Spin, t), P(k + ".mass", m.Mass, t));
            }
            var free = w.Motion == WormholeMotion.Free;
            return new DynamicMouth
            {
                Free = free, X0 = Pos(0), V0 = new D3(P(k + ".vx", m.Velocity.X, 0), P(k + ".vy", m.Velocity.Y, 0), P(k + ".vz", m.Velocity.Z, 0)),
                Path = free ? null : Pos, At = At,
            };
        }
        return new DynamicWormhole
        {
            Id = w.Id, Name = w.Name, B = P("radius", w.Radius, 0), L = P("length", w.Length, 0), Offset = P("offset", w.Offset, 0),
            // keyed radius, length and offset are followed over the film, as the picture follows them
            BAt = t => P("radius", w.Radius, t), LAt = t => P("length", w.Length, t), OffsetGivenAt = t => P("offset", w.Offset, t),
            A = Mouth(w.A, "a"), Bm = Mouth(w.B, "b"),
            // the collapse's burst carries the crossings' flux masses away: from the pinch to flat space (spec E3, G8)
            Settle = w.Pinch > 0 ? (w.Pinch, w.Pinch + SettleSeconds) : null,
        };
    }).ToList();

    /// <summary>How long after the pinch the mouths are flat space (the spec's collapse: pinch at about 1 s, flat at 2 s).</summary>
    public const double SettleSeconds = 1.0;

    List<DynamicBody> BuildBodies(List<MeshLayer> layers)
    {
        // a hole's disk the Julia solver is to solve (an inner edge of 0, the painted disk's innermost stable orbit, is
        // taken as 8: a torus in equilibrium cannot reach in that far)
        var solvedDisks = _scene.Layers.Items.OfType<AccretionDiskLayer>().Where(d => d.Visible && d.Solved).ToList();
        var bodies = layers.Select(m =>
        {
            var o2w0 = KeyedTransform(m, 0);
            var shape = Shape(m);
            BodyState At(double t)
            {
                var o2w = KeyedTransform(m, t);
                var scale = Param(m, "scale", t) ?? m.Scale;
                var (ez, ex) = Axes(o2w);
                var thrust = m.Motion == MeshMotion.Free ? new D3(Param(m, "ax", t) ?? m.Acceleration.X, Param(m, "ay", t) ?? m.Acceleration.Y, Param(m, "az", t) ?? m.Acceleration.Z) : default;
                return new BodyState(Param(m, "mass", t) ?? m.Mass, Param(m, "spin", t) ?? m.Spin, shape.R0 * scale / Math.Max(shape.Scale0, 1e-9), ez, ex, thrust);
            }
            return new DynamicBody
            {
                Id = m.Id, Name = m.Name, Free = m.Motion == MeshMotion.Free, At = At,
                // (the transform is single precision: −42.6 arrives as −42.59999847; the solver is given the number that was typed)
                X0 = Tidy(D3.From(Centre(m, o2w0))),
                V0 = new D3(Param(m, "vx", 0) ?? m.Velocity.X, Param(m, "vy", 0) ?? m.Velocity.Y, Param(m, "vz", 0) ?? m.Velocity.Z),
                Path = m.Motion == MeshMotion.Free ? null : t => D3.From(Centre(m, KeyedTransform(m, t))),
                Disk = solvedDisks.FirstOrDefault(d => d.TargetLayerId == m.Id) is { } d ? new SolvedDisk(d.Inner > 0 ? d.Inner : 8, d.Outer, 1e-6) : null,
            };
        }).ToList();
        return bodies;
    }

    /// <summary>What the swarm's craft move through (<see cref="Swarm.SwarmTracks"/>): the simulation's own bodies and
    /// wormholes, built as the simulation builds them, and the simulation itself (for the state at the craft's release).</summary>
    internal (List<DynamicBody> Bodies, List<DynamicWormhole> Wormholes, Dynamics? Main, List<MeshLayer> Layers) SwarmInputs()
    {
        EnsureDynamics();
        return (BuildBodies(_dynLayers), BuildWormholes(_dynWorms), _dynamics, _dynLayers);
    }

    public void Dispose() { (_solved as IDisposable)?.Dispose(); _solved = null; }
}
