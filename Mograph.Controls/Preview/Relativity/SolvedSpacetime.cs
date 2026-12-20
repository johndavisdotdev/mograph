using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Mograph.Controls.Preview.Relativity;

// The scene's spacetime solved from Einstein's equations (see NR.metal for the equations). Black holes are moving
// punctures; massive meshes that are not holes are balls of perfect fluid (Γ = 2) in hydrostatic balance; massless
// meshes are test bodies following geodesics of the solved metric. Gravitational waves, the inspiral they cause,
// mergers, tidal disruption and collapse are all in the solution: nothing is added by hand.
//
// What the solver cannot see, and how it is handled:
//   • the inside of a hole: puncture slices never reach the singularity (they wrap around a "trumpet" inside the
//     horizon). A test body that falls in continues on an exact Kerr geodesic of that hole (its mass and spin from the
//     solve), so it can pass through a spinning hole's ring to r < 0;
//   • a hole's mass and spin after a merger are read from fits to numerical-relativity results (Rezzolla et al. 2008),
//     used only for that interior continuation and the preview's lensing;
//   • outside the grid the metric is the isotropic Schwarzschild field of the total mass.

public enum SolveQuality { Draft, Normal, High }

/// <summary>How finely to solve: level 0's nodes per side, grid cells across a hole's mass and a star's radius at the
/// finest level, how many levels of refinement boxes follow each body (0: one grid, as before) and their nodes per side.</summary>
public sealed record SolveOptions(int N, double HolePoints, double StarPoints, int Levels = 0, int BoxN = 64)
{
    /// <summary>Places where the lapse is read off at the end of the solve (for tests).</summary>
    public IReadOnlyList<D3>? Probes { get; init; }
    /// <summary>Relax the starting data on the grids after the CPU solve (default: when there are refinement boxes).</summary>
    public bool? RelaxData { get; init; }
    /// <summary>How far ahead along the bodies' paths level 0's fine core is laid, in units of the total mass.</summary>
    public double MaxTravel { get; init; } = 40;
    /// <summary>For tests: cut every wormhole's join at this time (solver units), whatever its throat is doing.</summary>
    public double? SeverAt { get; init; }
    /// <summary>The Julia solver only: each of the finest <see cref="SubcycleLevels"/> refinement levels at its own time
    /// step (half its parent's) instead of all at the finest's. Not set: on, unless MOGRAPH_SUBCYCLE is 0.</summary>
    public bool? Subcycle { get; init; }
    public int SubcycleLevels { get; init; } = 5;
    /// <summary>Set from the command line (--solve-levels, --solve-n, --solve-box): replaces the presets' grid choices.</summary>
    public static (int? Levels, int? N, int? BoxN) Override { get; set; }
    public static SolveOptions For(SolveQuality q)
    {
        var o = q switch { SolveQuality.Draft => new SolveOptions(96, 6.0, 7.0, 2, 32), SolveQuality.High => new(128, 9.0, 10.0, 3, 48), _ => new(112, 7.5, 8.5, 2, 40) };
        var (l, n, b) = Override;
        return o with { Levels = l ?? o.Levels, N = n ?? o.N, BoxN = b ?? o.BoxN };
    }
}

/// <summary>Motion of the scene's bodies over film time (the approximation and the solved spacetime both give it).</summary>
public interface IMotion
{
    int IndexOf(string id);
    BodySample At(int body, double t);
    List<string> Events { get; }
    bool Stalled { get; }
    double LightSpeed { get; }
}

/// <summary>A spacetime solved from the field equations, as the app uses it (whichever solver made it).</summary>
public interface ISolvedSpacetime : IMotion
{
    string Summary { get; }
    IReadOnlyList<string> Notes { get; }
    /// <summary>The solve stopped early (at <see cref="EndT"/>, in solver time: film time × light speed).</summary>
    bool Crashed { get; }
    double EndT { get; }
    /// <summary>How many wormholes this solve holds (their light paths are then the solve's too).</summary>
    int Wormholes { get; }
    /// <summary>The slices a render at film time t needs, packed for the GPU (see <see cref="SolvedSpacetime.LightData"/>).</summary>
    (float[] Header, Half[] Data) LightData(double t, int maxSlices = 96, D3? camera = null, IReadOnlyList<string>? bodyIds = null);
    /// <summary>The mouths as the solve had them at film time t (A then B, wormhole by wormhole), or null where the solve
    /// does not move them.</summary>
    IReadOnlyList<MouthState>? MouthsAt(double t) => null;
}

/// <summary>What the tests read of a solve, whichever solver made it (so that the same checks run on both).</summary>
internal interface ISolveRecord : ISolvedSpacetime
{
    double HamStart { get; }
    double HamEnd { get; }
    double[] ProbeLapse { get; }
    IReadOnlyList<Horizon?> Horizons { get; }
    List<SolvedSpacetime.ThroatSample>[] Throats { get; }
    double[] ClosedAt { get; }
    int[] Fates { get; }
    int Levels { get; }
    int GridCount { get; }
    List<int> HoleLevels { get; }
    int Regrids { get; }
    int Rejoins { get; }
    List<string> BoxHistory { get; }
    double FinestSpacing { get; }
    double GpuSeconds { get; }
    List<double> SnapT { get; }
    double TotalMass { get; }
}

/// <summary>Which implementation solves: the one written here on Metal, or the Julia library (see JuliaSolver).</summary>
public enum SolverKind { Metal, Julia }

public static class SpacetimeSolver
{
    /// <summary>Set from the command line (--solver metal|julia) or MOGRAPH_SOLVER; Metal until the two are signed off as equal.</summary>
    public static SolverKind Kind { get; set; } = string.Equals(Environment.GetEnvironmentVariable("MOGRAPH_SOLVER"), "julia", StringComparison.OrdinalIgnoreCase) ? SolverKind.Julia : SolverKind.Metal;

    public static ISolvedSpacetime? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveQuality quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null) =>
        Kind == SolverKind.Julia ? JuliaSolvedSpacetime.Solve(bodies, lightSpeed, filmSeconds, SolveOptions.For(quality), progress, ct, wormholes)
                                 : SolvedSpacetime.Solve(bodies, lightSpeed, filmSeconds, quality, progress, ct, wormholes);

    /// <summary>A solve saved earlier (see <see cref="JuliaSolvedSpacetime.Save"/>) for this scene, in place of solving
    /// it: the Julia solver's only (the solver written here keeps its solves on the GPU and does not save them).</summary>
    public static ISolvedSpacetime? Load(string path, IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveQuality quality,
        IReadOnlyList<DynamicWormhole>? wormholes = null) =>
        JuliaSolvedSpacetime.Load(path, bodies, lightSpeed, filmSeconds, SolveOptions.For(quality), wormholes);
}

/// <summary>The stretched grid's node positions along one axis (the same on all three), centred on Center.</summary>
public sealed class GridMap
{
    public int N; public double H, CoreCells, K; public D3 Center;
    public double[] X = [], J = [], C2 = [];
    public double Outer => X[^1];
    const double Wid = 4;

    static double Gp(double xi, double c, double k) { var z = (Math.Abs(xi) - c) / Wid; return Math.Exp(k * Wid * (z > 30 ? z : Math.Log(1 + Math.Exp(z)))); }
    static double Gpp(double xi, double c, double k) { var z = (Math.Abs(xi) - c) / Wid; return Gp(xi, c, k) * k / (1 + Math.Exp(-z)) * Math.Sign(xi); }

    public static GridMap Make(int n, double h, double core, double rOut, D3 center)
    {
        double half = (n - 1) / 2.0;
        double Reach(double k)
        {
            double s = 0, xi = 0; const int sub = 8;
            for (var i = 0; i < (int)Math.Ceiling(half * sub); i++) { var a = xi; var b = Math.Min(half, xi + 1.0 / sub); s += (b - a) / 6 * (Gp(a, core, k) + 4 * Gp((a + b) / 2, core, k) + Gp(b, core, k)); xi = b; }
            return h * s;
        }
        double lo = 0, hi = 1;
        if (Reach(0) < rOut) { while (Reach(hi) < rOut && hi < 8) hi *= 2; for (var it = 0; it < 50; it++) { var m = (lo + hi) / 2; if (Reach(m) < rOut) lo = m; else hi = m; } }
        var K = Reach(0) < rOut ? hi : 0;
        var g = new GridMap { N = n, H = h, CoreCells = core, K = K, Center = center, X = new double[n], J = new double[n], C2 = new double[n] };
        for (var i = 0; i < n; i++)
        {
            var xi = i - half; double s = 0, a0 = 0; const int sub = 16; var steps = (int)Math.Ceiling(Math.Abs(xi) * sub);
            for (var t = 0; t < steps; t++) { var a = a0; var b = Math.Min(Math.Abs(xi), a0 + 1.0 / sub); s += (b - a) / 6 * (Gp(a, core, K) + 4 * Gp((a + b) / 2, core, K) + Gp(b, core, K)); a0 = b; }
            g.X[i] = Math.Sign(xi) * h * s;
            var Jv = h * Gp(xi, core, K); var Jd = h * Gpp(xi, core, K);
            g.J[i] = Jv; g.C2[i] = -Jd / (Jv * Jv * Jv);
        }
        return g;
    }

    /// <summary>Fractional node index of offset x from the centre, to the accuracy of the map itself (Xi reads between
    /// nodes linearly, which is not enough to interpolate fields to sixth order): Newton steps on x(ξ), integrated from
    /// the nearest node.</summary>
    public double XiSmooth(double x)
    {
        var q = Xi(x); if (q <= 0 || q >= N - 1) return q;
        double half = (N - 1) / 2.0;
        for (var it = 0; it < 4; it++)
        {
            var i = (int)Math.Round(q); double a = i - half, b = q - half;
            // Simpson over [a, b] in four pieces
            double sum = 0; const int m = 4;
            for (var k = 0; k < m; k++) { double u = a + (b - a) * k / m, v = a + (b - a) * (k + 1) / m; sum += (v - u) / 6 * (Gp(u, CoreCells, K) + 4 * Gp((u + v) / 2, CoreCells, K) + Gp(v, CoreCells, K)); }
            var xq = X[i] + H * sum;
            q -= (xq - x) / (H * Gp(b, CoreCells, K));
        }
        return Math.Clamp(q, 0, N - 1);
    }

    /// <summary>Fractional node index of offset x from the centre (clamped to the grid).</summary>
    public double Xi(double x)
    {
        if (x <= X[0]) return 0; if (x >= X[^1]) return N - 1;
        int lo = 0, hi = N - 1;
        while (hi - lo > 1) { var m = (lo + hi) >> 1; if (X[m] <= x) lo = m; else hi = m; }
        return lo + (x - X[lo]) / (X[hi] - X[lo]);
    }
}

[StructLayout(LayoutKind.Sequential)]
struct NRU
{
    public int n, N, hydro, flags;
    public float sigma, eta, gamma, rhoAtm;
    public float dt, a, b, alphaExc;
    public float wMax, chiFloor, stride, pad;
}

public sealed unsafe class SolvedSpacetime : ISolveRecord
{
    public double LightSpeed { get; }
    public List<string> Events { get; } = [];
    public bool Stalled => false;
    public static bool Debug = Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_DEBUG") == "1";
    /// <summary>For diagnosis: no bent cut, image boxes or linear fill around a hole near a mouth.</summary>
    static readonly int CutAidsOff = int.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOCUTAIDS"), out var v) ? v : 0;   // 1 soft fill, 2 bent cut, 4 image boxes
    public string Summary { get; private set; } = "";
    public double EndT { get; private set; }             // coordinate time reached
    public bool Crashed { get; private set; }
    /// <summary>The Hamiltonian constraint (rms outside horizons, in the core) at the start and the end of the solve.</summary>
    double ISolveRecord.HamStart => HamStart; double ISolveRecord.HamEnd => HamEnd; double[] ISolveRecord.ProbeLapse => ProbeLapse;
    int ISolveRecord.Levels => Levels; int ISolveRecord.GridCount => GridCount; List<int> ISolveRecord.HoleLevels => HoleLevels; int ISolveRecord.Regrids => Regrids;
    int ISolveRecord.Rejoins => Rejoins; List<string> ISolveRecord.BoxHistory => BoxHistory; double ISolveRecord.FinestSpacing => FinestSpacing; double ISolveRecord.GpuSeconds => GpuSeconds;
    internal double HamStart { get; private set; }
    internal double HamEnd { get; private set; }
    internal double[] ProbeLapse { get; private set; } = [];
    /// <summary>Each body's apparent horizon as last found (null: not a hole, merged away, or none found).</summary>
    public IReadOnlyList<Horizon?> Horizons => _hz;
    Horizon?[] _hz = [];
    internal double GpuSeconds { get; private set; }
    /// <summary>The most refinement levels a solve adds on its own to hold bodies far apart.</summary>
    const int MaxLevels = 10;        // a hole a tenth of a throat across, mouths forty throats apart: level 0 is 2⁹ coarser than the hole asks for
    /// <summary>Refinement levels the solve used (it may add to the ones asked for).</summary>
    internal int Levels { get; private set; }
    internal int GridCount { get; private set; }
    /// <summary>For tests: at every sync, the coarsest level any unmerged hole was resolved on; and how often the boxes moved.</summary>
    internal List<int> HoleLevels { get; } = [];
    internal int Regrids { get; private set; }
    /// <summary>How many times the joins were rebuilt round a black hole near a mouth.</summary>
    internal int Rejoins { get; private set; }
    internal List<string> BoxHistory { get; } = [];
    internal double FinestSpacing { get; private set; }
    /// <summary>Level 0's map.</summary>
    public GridMap Map { get; private set; } = null!;
    GridSet? _gs;                                       // the grids, while the solve runs
    /// <summary>GPU memory for one variable over all grids may not pass this (the state and its work copies are ~170 of them).</summary>
    const long MaxBytesPerVar = 160L << 20;
    public int SnapN { get; private set; }
    public int Stride { get; private set; }
    public List<double> SnapT { get; } = [];
    public List<Half[]> Snaps { get; } = [];
    /// <summary>A refinement box's part of a snapshot: 10 halves per node, Ns nodes a side from Origin at Spacing.</summary>
    public sealed record BoxSnap(int Level, int Ns, D3 Origin, double Spacing, Half[] Data);
    /// <summary>Per snapshot, the boxes' parts, finest first.</summary>
    public List<BoxSnap[]> BoxSnaps { get; } = [];
    public double TotalMass { get; private set; }
    public IReadOnlyList<string> Notes => _notes;

    internal enum Kind { Hole, Star, Test }
    internal sealed class B
    {
        public required DynamicBody Src; public Kind Kind; public double M, Spin, R; public D3 Ez;
        public D3 X, V; public int Tag = -1; public double Tau, M0;
        public D3 Ul;                                      // test bodies: covariant spatial 4-velocity
        public bool Swallowed; public int MergedInto = -1; public bool Collapsed;
        public Dynamics? Inside; public double InsideT0; public int InsideHole;
        public int Crossings; public int HorizonMisses; public bool SettledSaid, LeftSaid, FellIn; public double FellAt; public double MergedAt = -1, FitSpin;              // a remnant: when it formed, and the fit's spin until its horizon has settled
    }
    readonly B[] _b;
    // wormholes: what was asked for, the mouths' cuts as they are now, and the atlas the solver runs with
    internal sealed class WH { public const int Given = 24; public double[] Stage3 = new double[Given]; public required DynamicWormhole Src; public double B; public bool Pinched, HalfSaid, DoubleSaid; public double ClosedT = -1, SeveredT = -1; public int TrappedRun, InflatingRun, Fate; public readonly bool[] HorizonSaid = new bool[2]; public readonly Horizon?[] Hz = new Horizon?[2]; }
    WH[] _w = [];
    /// <summary>How many wormholes this solve holds (their light paths are then the solve's too).</summary>
    public int Wormholes => _w.Length;
    List<MouthCut> _cuts = [];
    Atlas? _atlas;
    /// <summary>A throat at a coordinate time: its areal radius (the smallest sphere about mouth A), the lapse there,
    /// the mouths' centres, and (every few samples) the expansions of the light rays leaving the smallest sphere outward
    /// and inward as seen from mouth A's side: both negative is a trapped throat (a black hole has formed around it), both
    /// positive an inflating one.</summary>
    public sealed record ThroatSample(double T, double Radius, double Lapse, D3 CentreA, D3 CentreB, double ExpansionOut = double.NaN, double ExpansionIn = double.NaN);
    /// <summary>Per wormhole, the throat through the solve.</summary>
    public List<ThroatSample>[] Throats { get; private set; } = [];
    /// <summary>Per wormhole: the coordinate time at which it could no longer be crossed (a horizon formed around a
    /// mouth, or it pinched off); −1 if it stayed open.</summary>
    public double[] ClosedAt => [.. _w.Select(w => w.ClosedT)];
    /// <summary>Per wormhole: −1 its throat became trapped (collapse), +1 it began to inflate, 0 neither yet.</summary>
    public int[] Fates => [.. _w.Select(w => w.Fate)];
    readonly List<double> _t = [];
    readonly List<BodySample[]> _s = [];
    readonly List<int[]> _c = [];   // how many mouths each body had been through at each sample
    readonly List<string> _notes = [];

    SolvedSpacetime(B[] b, double c) { _b = b; LightSpeed = c; }

    public int IndexOf(string id) => Array.FindIndex(_b, x => x.Src.Id == id);

    public BodySample At(int body, double t)
    {
        var bd = _b[body];
        var T = t * LightSpeed;
        if (bd.Inside is { } dyn && T >= bd.InsideT0)
        {
            var s = dyn.At(1, (T - bd.InsideT0) / LightSpeed);
            var hole = SampleAt(bd.InsideHole, T);
            return s with { X = s.X + hole.X, Swallowed = true };
        }
        return SampleAt(body, T);
    }

    BodySample SampleAt(int body, double T)
    {
        if (_t.Count == 0) return default;
        if (T <= _t[0]) return _s[0][body];
        if (T >= _t[^1]) { var l = _s[^1][body]; return l.Swallowed ? l : l with { X = l.X + l.V * ((T - _t[^1]) / LightSpeed) }; }   // past the solve: coasting (V is per film second)
        int lo = 0, hi = _t.Count - 1;
        while (hi - lo > 1) { var m = (lo + hi) >> 1; if (_t[m] <= T) lo = m; else hi = m; }
        var f = (T - _t[lo]) / (_t[hi] - _t[lo]);
        BodySample a = _s[lo][body], c = _s[hi][body];
        if (_c[lo][body] != _c[hi][body]) return f < .5 ? a : c;   // it went through a wormhole between the two: no straight line joins them
        return new BodySample(a.X + (c.X - a.X) * f, a.V + (c.V - a.V) * f, f < .5 ? a.Mass : c.Mass, a.ProperTime + (c.ProperTime - a.ProperTime) * f, f < .5 ? a.Swallowed : c.Swallowed, f < .5 ? a.Sheet : c.Sheet);
    }

    // ── solving ─────────────────────────────────────────────────────────────────────────────
    const int NB = 21, NVh = 30;

    public static SolvedSpacetime? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveQuality quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null) => Solve(bodies, lightSpeed, filmSeconds, SolveOptions.For(quality), progress, ct, wormholes);

    internal static SolvedSpacetime? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null)
    {
        if (Prepare(bodies, lightSpeed, filmSeconds, wormholes) is not var (c, list, cuts, worms, said)) return null;
        var ss = new SolvedSpacetime([.. list], c) { _w = [.. worms], _cuts = cuts };
        ss._notes.AddRange(said);
        ss.Throats = [.. worms.Select(_ => new List<ThroatSample>())];
        ss.Run(quality, filmSeconds * c, progress, ct);
        return ss;
    }

    /// <summary>
    /// The scene as a solve starts from it (either solver's): each body's kind and start, the mouths' cuts, and what
    /// has to be said about wormholes. Null: nothing to solve. What this stage of the solved tier cannot start from
    /// is refused here.
    /// </summary>
    internal static (double C, List<B> Bodies, List<MouthCut> Cuts, List<WH> Worms, List<string> Said)? Prepare(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, IReadOnlyList<DynamicWormhole>? wormholes, bool julia = false)
    {
        var c = Math.Max(lightSpeed, .5);
        var list = new List<B>();
        foreach (var d in bodies)
        {
            var st = d.At(0);
            var x0 = d.Free ? d.X0 : d.Path?.Invoke(0) ?? d.X0;
            var v0 = d.Free ? d.V0 : d.Path is { } path ? (path(1e-3) - path(0)) * 1e3 : default;
            var v = v0 * (1 / c);
            if (v.Length > .95) v = v.Normalized * .95;
            var M = Math.Max(st.Mass, 0); var a = Math.Clamp(st.Spin, 0, .95);
            var kind = M <= 0 ? Kind.Test : st.Radius <= M + Math.Sqrt(Math.Max(M * M - a * a * M * M, 0)) ? Kind.Hole : Kind.Star;
            list.Add(new B { Src = d, Kind = kind, M = M, M0 = M, Spin = a, R = st.Radius, Ez = st.Ez.Normalized, X = x0, V = v });
        }
        var massive = list.Where(b => b.Kind != Kind.Test).ToList();
        // wormholes: what this stage of the solved tier can start from is said here, and anything else is refused
        var cuts = new List<MouthCut>(); var worms = new List<WH>(); var said = new List<string>();
        // a disk solved as gas is the Julia solver's alone: here the painted disk stands in
        if (!julia) foreach (var b in list.Where(b => b.Kind == Kind.Hole && b.Src.Disk is not null))
            said.Add($"{b.Src.Name}: its disk is solved as gas by the Julia solver only; with this solver the painted disk is drawn");
        foreach (var w in wormholes ?? [])
        {
            // what stage 3 brings is solved by the Julia solver only; this solver refuses it and says where it is solved
            InvalidOperationException No(DynamicWormhole w, string what, int stage) => stage == 3
                ? new($"{w.Name}: {what} is solved from the field equations by the Julia solver only (stage 3 of the solved tier). Use the Julia solver, the engine tier for this wormhole, or remove it.")
                : new($"{w.Name}: {what} cannot be solved from the field equations yet (it comes with stage {stage} of the solved tier). Use the engine tier for this wormhole, or remove it.");
            // keyed values are sampled over the film: one that stays at its starting value is not keyed in effect
            bool Ever(Func<double, double>? f, Func<double, bool> bad) { if (f is null) return false; for (var i = 0; i <= 200; i++) if (bad(f(filmSeconds * i / 200))) return true; return false; }
            var b0 = w.BAt?.Invoke(0) ?? w.B;
            if ((w.LAt is null && w.L > 0) || Ever(w.LAt, l => l > 0)) throw No(w, "a throat with length", 4);
            if (!julia && ((w.OffsetGivenAt is null && w.Offset != 0) || Ever(w.OffsetGivenAt, o => o != 0))) throw No(w, "a time offset between the mouths", 3);
            if (Ever(w.BAt, b => Math.Abs(b - b0) > 1e-9 * Math.Max(1, b0))) throw new InvalidOperationException($"{w.Name}: its throat radius is keyed over time. A solved wormhole's radius is an outcome of the field equations: give it a fixed starting radius.");
            // per mouth (A, then B): velocity (fraction of c), spin, mass, frame angular velocity (per solver time); the offset
            var stage3 = new double[WH.Given];
            stage3[16] = w.OffsetOf(0);
            for (var side = 0; side < 2; side++)
            {
                var m = w.Mouth(side); var f = m.At(0); var which = side == 0 ? "A" : "B";
                var x0 = m.Free ? m.X0 : m.Path?.Invoke(0) ?? m.X0; var a = b0 / 2; var hf = a / 16;
                var moves = false; var keyedLater = new SortedSet<string>();
                for (var i = 0; i <= 50; i++)
                {
                    var t = filmSeconds * i / 50; var ft = m.At(t);
                    if (!m.Free && m.Path is not null && (m.Path(t) - x0).Length > 1e-9 * Math.Max(1, a)) moves = true;
                    if (julia)
                    {
                        if (ft.Spin != f.Spin) keyedLater.Add("spin");
                        if (ft.Mass != f.Mass) keyedLater.Add("mass");
                        continue;
                    }
                    if (ft.Mass != 0) throw No(w, "a mouth with mass", 3);
                    if (ft.Spin != 0) throw No(w, "a spinning mouth", 3);
                    if ((ft.Ex.Normalized - f.Ex.Normalized).Length + (ft.Ey.Normalized - f.Ey.Normalized).Length + (ft.Ez.Normalized - f.Ez.Normalized).Length > 1e-6)
                        throw No(w, $"mouth {which}, which turns over time,", 3);
                }
                if (julia)
                {
                    // stage 3: the mouth starts as the scene has it at film time 0 (place, velocity, spin, mass, how fast
                    // its frame turns) and from then on moves and turns as the field equations say
                    var v0 = m.Free ? m.V0 : m.Path is { } p ? (p(1.0 / 240) - p(0)) * 240 : default;
                    const double dt = 1.0 / 240; var g = m.At(dt);
                    var w0 = (.5 / dt) * (D3.Cross(f.Ex.Normalized, g.Ex.Normalized - f.Ex.Normalized) + D3.Cross(f.Ey.Normalized, g.Ey.Normalized - f.Ey.Normalized) + D3.Cross(f.Ez.Normalized, g.Ez.Normalized - f.Ez.Normalized));
                    var gv = v0 * (1 / c); var go = w0 * (1 / c);           // fraction of c; radians per solver time
                    double[] given = [gv.X, gv.Y, gv.Z, f.Spin, f.Mass, go.X, go.Y, go.Z];
                    given.CopyTo(stage3, 8 * side);
                    if (keyedLater.Count > 0) said.Add($"{w.Name}: mouth {which}'s {string.Join(" and ", keyedLater)} keyed after film time 0 {(keyedLater.Count > 1 ? "are" : "is")} not followed: the solve starts from the value at 0, and what the mouth has later is what the field equations give");
                    if (moves) said.Add($"{w.Name}: mouth {which}'s keyed path is followed only at its start (its place and velocity there); after that it moves as the field equations say");
                }
                else if (moves) said.Add($"{w.Name}: mouth {which}'s keyed path is not followed: a solved mouth stays where the path starts");
                if (!julia && (m.Free ? m.V0 : default).Length > 0) said.Add($"{w.Name}: mouth {(side == 0 ? "A" : "B")} starts at rest (starting velocities for solved mouths come with stage 3)");
                cuts.Add(new MouthCut(x0, default, f.Ex.Normalized, f.Ey.Normalized, f.Ez.Normalized, a, a - 4 * hf, 4 * hf, worms.Count, side));
            }
            if (!julia) said.Add($"{w.Name}: its mouths stay where they start in this stage of the solved tier, whatever passes near them (mouths that move come with stage 3)");
            if (list.Any(b => b.Kind == Kind.Star)) said.Add($"{w.Name}: fluid bodies passing through a solved wormhole are untested in this stage; a star that reaches a mouth may not keep its mass");
            worms.Add(new WH { Src = w, B = b0, Stage3 = stage3 });
        }
        if (cuts.Count > 0 && Atlas.Check(cuts) is { } bad) throw new InvalidOperationException(bad);
        foreach (var b in massive) foreach (var m in cuts)
            // a hole within 1.78 radii has its image through the mouth in the band of filled nodes that evolved ones read
            if ((b.X - m.C).Length < (b.Kind == Kind.Hole ? 1.8 * m.A + 2 * b.M : 1.5 * m.A + b.R))
                throw new InvalidOperationException($"{b.Src.Name} starts inside or against a wormhole mouth: start it at least {(b.Kind == Kind.Hole ? 1.8 * m.A + 2 * b.M : 1.5 * m.A + b.R):0.##} from the mouth's centre.");
        if (massive.Count == 0 && cuts.Count == 0) return null;
        return (c, list, cuts, worms, said);
    }

    void Run(SolveOptions quality, double tEnd, IProgress<(double, string)>? progress, CancellationToken ct)
    {
        _severAt = quality.SeverAt ?? -1;
        var sw = Stopwatch.StartNew();
        var (n, qh, qs) = (quality.N, quality.HolePoints, quality.StarPoints);
        var holes = _b.Where(b => b.Kind == Kind.Hole).ToList();
        var stars = _b.Where(b => b.Kind == Kind.Star).ToList();
        foreach (var s in stars.Skip(4)) { s.Kind = Kind.Test; _notes.Add($"{s.Src.Name}: only four stars can be fluid at once; it moves as a test body"); }
        stars = stars.Take(4).ToList();
        var massive = _b.Where(b => b.Kind != Kind.Test).ToList();
        TotalMass = massive.Sum(b => b.M);
        // the grid: uniform core around the massive bodies, stretched outside
        D3 lo = new(1e30, 1e30, 1e30), hi = new(-1e30, -1e30, -1e30);
        foreach (var b in massive) { lo = new(Math.Min(lo.X, b.X.X), Math.Min(lo.Y, b.X.Y), Math.Min(lo.Z, b.X.Z)); hi = new(Math.Max(hi.X, b.X.X), Math.Max(hi.Y, b.X.Y), Math.Max(hi.Z, b.X.Z)); }
        // A hole that travels is asked for at least 7.5 points across its mass: at 6 it slows, stops after about 25 M
        // of travel and gains mass (measured: 0.5 c, mass 1.05 and stalled at 50 M; at 7.5 it coasts).
        if (qh < 7.5 && holes.Any(b => b.V.Length * tEnd > 10 * b.M)) { qh = 7.5; _notes.Add("a hole travels far in this film: holes are given 7.5 grid points across their mass (6 lets a moving hole stall)"); }
        // ... and one that travels further still, 15: at 7.5 a hole at 0.7 c (mass 0.115) slowed from the start, stopped
        // after 22 M of travel and came back, gaining 7% in mass; at 15 it coasts at a steady speed.
        if (qh < 15 && holes.Any(b => b.V.Length * tEnd > 30 * b.M)) { qh = 15; _notes.Add("a hole travels very far in this film: holes are given 15 grid points across their mass (7.5 lets a fast hole stall after about 20 M of travel)"); }
        foreach (var m in _cuts) { lo = new(Math.Min(lo.X, m.C.X), Math.Min(lo.Y, m.C.Y), Math.Min(lo.Z, m.C.Z)); hi = new(Math.Max(hi.X, m.C.X), Math.Max(hi.Y, m.C.Y), Math.Max(hi.Z, m.C.Z)); }
        var center = (lo + hi) * .5;
        var startCentre = center;                          // level 0 may be re-centred over the bodies' paths; the starting data are not
        double Lc = 0, h = double.MaxValue;
        foreach (var b in massive)
        {
            var d = b.X - center; var reach = Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)));
            Lc = Math.Max(Lc, reach + (b.Kind == Kind.Hole ? 3 * b.M : 1.5 * b.R));
            h = Math.Min(h, b.Kind == Kind.Hole ? b.M / qh : b.R / qs);
        }
        foreach (var m in _cuts)
        {
            var d = m.C - center; var reach = Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)));
            Lc = Math.Max(Lc, reach + MouthBox(m));
            h = Math.Min(h, m.A / 16);
        }
        Lc = Math.Max(Lc * 1.15, 4 * massive.Select(b => b.Kind == Kind.Hole ? b.M : b.R).Concat(_cuts.Select(m => m.A)).Min());
        var maxCore = n / 2 - 22;
        var rOut = Math.Max(6 * Lc, 40 * TotalMass);
        var levels = Math.Max(_cuts.Count > 0 ? 1 : 0, quality.Levels);        // a mouth's joins need a uniform box
        List<Box> boxes; double core; D3? anchor = null;
        // A hole near a mouth also has boxes where it is seen through the wormhole (inside the other mouth's sphere):
        // the join fills those from the hole's own boxes, so that when the hole's centre crosses, and that side becomes
        // the one evolved, it is handed over as finely resolved as it was.
        IEnumerable<Centre> Images()
        {
            if ((CutAidsOff & 4) != 0) yield break;
            if (_atlas is null) yield break;
            foreach (var b in _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0))
                for (var i = 0; i < _cuts.Count; i++)
                {
                    var m = _cuts[i]; var o = _cuts[i ^ 1]; var d = b.X - m.C; var rho = d.Length; if (_atlas.IsSevered(i)) continue;
                    if (rho < .5 * m.A || rho > m.A + 6 * b.M + 2.5 * m.A / 4) continue;
                    yield return new Centre(o.C + o.World(m.Local(d) * (-m.A * m.A / (rho * rho))), b.M / qh, 3 * b.M);
                }
        }
        List<Centre> Centres() => [.. _b.Where(b => b.Kind != Kind.Test && b.MergedInto < 0 && !(b.Kind == Kind.Star && b.Swallowed)).Select(b => new Centre(b.X, b.Kind == Kind.Hole ? b.M / qh : b.R / qs, b.Kind == Kind.Hole ? 3 * b.M : 1.5 * b.R)), .. _cuts.Select(m => new Centre(m.C, m.A / 16, MouthBox(m))), .. Images()];
        void SmallNotes(double hf)
        {
            foreach (var b in massive)
            {
                var pts = b.Kind == Kind.Hole ? b.M / hf : b.R / hf;
                if (pts < (b.Kind == Kind.Hole ? 5.5 : 4)) _notes.Add($"{b.Src.Name} is small for this scene: {pts:0.#} grid cells across its {(b.Kind == Kind.Hole ? "mass (below about 6 a hole smears out and its orbit stalls)" : "radius")}; use a higher quality or bring the bodies closer");
            }
        }
        if (levels == 0)
        {
            if (Lc / h > maxCore) { h = Lc / maxCore; SmallNotes(h); }
            core = Math.Ceiling(Lc / h);
            Map = GridMap.Make(n, h, core, rOut, center);
            boxes = [new Box(0, n, h, center + new D3(1, 1, 1) * Map.X[0], -1)];
        }
        else
        {
            // level 0 is 2^levels coarser than the bodies ask for; its core must hold every body's tower of boxes
            var centres = Centres();
            var h0 = h * Math.Pow(2, levels); var grew = false;
            // Level 0's fine core is laid over where the bodies are going as well as where they are (straight lines at
            // their starting velocities), as far as the grid allows: a box cannot follow a body out of the core.
            var travel = 1.0;
            D3 Ahead(B b) => b.X + b.V * (Math.Min(tEnd, quality.MaxTravel * TotalMass / Math.Max(b.V.Length, 1e-9)) * travel);
            void Centre0()
            {
                D3 lo2 = new(1e30, 1e30, 1e30), hi2 = new(-1e30, -1e30, -1e30);
                foreach (var x in massive.SelectMany(b => new[] { b.X, Ahead(b) }).Concat(_cuts.Select(m => m.C))) { lo2 = new(Math.Min(lo2.X, x.X), Math.Min(lo2.Y, x.Y), Math.Min(lo2.Z, x.Z)); hi2 = new(Math.Max(hi2.X, x.X), Math.Max(hi2.Y, x.Y), Math.Max(hi2.Z, x.Z)); }
                center = (lo2 + hi2) * .5;
            }
            double Need(double h0)
            {
                double need = 0;
                foreach (var cn in centres)
                {
                    var depth = Math.Clamp((int)Math.Ceiling(Math.Log2(h0 / cn.Spacing) - 1e-9), 0, levels); if (depth == 0) continue;
                    double w = 0;
                    for (var l = depth; l >= 1; l--) { var hl = h0 / Math.Pow(2, l); w = Math.Max(quality.BoxN / 2 * hl, l == depth ? cn.Reach + 4 * hl : w + GridLayout.Margin * hl) + 2 * hl; }
                    var d = cn.X - center; need = Math.Max(need, Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z))) + w);
                    if (centres.IndexOf(cn) >= massive.Count) continue;         // a mouth
                    d = Ahead(massive[centres.IndexOf(cn)]) - center; need = Math.Max(need, Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z))) + w);
                }
                return Math.Max(need, Lc);
            }
            boxes = []; core = 0; var extra = 0;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                Centre0();
                core = Math.Ceiling(Need(h0) / h0) + 8 + extra;        // 8 cells in from where the stretching sets in
                // too wide for level 0 at this spacing: first coarsen level 0 and add a level (the bodies stay as finely
                // resolved), then give up covering the whole path, and only then coarsen everything
                if (core > maxCore && levels < MaxLevels) { levels++; h0 *= 2; extra = 0; continue; }
                if (core > maxCore && travel > 0) { travel = travel > .05 ? travel * .8 : 0; continue; }   // first give up covering the whole path
                if (core > maxCore) { h0 *= 1.08; extra = 0; grew = true; continue; }
                Map = GridMap.Make(n, h0, core, rOut, center);
                var said = new List<string>();
                // the lattice is set so that the heaviest hole starts in the middle of a finest cell
                anchor = (holes.Count > 0 ? holes.MaxBy(b => b.M)!.X : center) + new D3(.5, .5, .5) * (h0 / Math.Pow(2, levels));
                boxes = GridLayout.Make(Map, centres, quality.BoxN, levels, MaxBytesPerVar, said, anchor);
                if (!said.Any(x => x.Contains("too far"))) { _notes.AddRange(said); break; }
                extra += 4;
            }
            if (boxes.Count == 0) throw new InvalidOperationException("No grid layout holds these bodies.");
            if (travel < 1 && massive.Any(b => b.V.Length * tEnd > 2 * h0)) _notes.Add($"the finely resolved region covers {(travel > 0 ? $"the first {travel:P0} of" : "only the start of")} the bodies' straight-line paths: use a larger grid (higher quality) to follow them farther");
            h = boxes.Min(b => b.H);
            if (grew) SmallNotes(h);
        }
        var h0f = Map.H;
        foreach (var s in stars.Where(s => s.R < 2.5 * h).ToList()) { s.Kind = Kind.Test; stars.Remove(s); _notes.Add($"{s.Src.Name} is too small to resolve as fluid; it moves as a test body"); }
        var hydro = stars.Count > 0;
        var nv = _cuts.Count > 0 ? 32 : hydro ? NVh : NB;
        var dt = .25 * h;                                   // every grid steps with the finest one
        for (var i = 0; i < stars.Count; i++) stars[i].Tag = i;
        progress?.Report((0, "initial data"));

        // initial data
        var punct = holes.Select(b => new Puncture(b.X, b.M, b.V * (b.M / Math.Sqrt(Math.Max(1 - D3.Dot(b.V, b.V), 1e-6))), b.Ez * (b.Spin * b.M * b.M))).ToList();
        var sd = stars.Select(b => new StarData(b.X, b.R, b.M, b.V, b.Tag, 2.0)).ToList();
        var idata = InitialData.Solve(punct, sd, startCentre, Lc * 1.25 + 2 * h0f, h, ct);
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        double rhoMax = 0;
        foreach (var s in sd) rhoMax = Math.Max(rhoMax, 3 * s.Mass / (4 * Math.PI * Math.Pow(s.Radius, 3)));
        var rhoAtm = hydro ? 1e-7 * rhoMax : 1e-12;
        var etaMass = holes.Count > 0 ? holes.Min(b => b.M) * 2 : TotalMass > 0 ? TotalMass : _cuts.Min(m => m.A) * 2;
        var uni = new NRU
        {
            hydro = hydro ? 1 : 0, sigma = float.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_SIGMA"), System.Globalization.CultureInfo.InvariantCulture, out var sg) ? sg : .05f, eta = (float)(1 / Math.Max(etaMass, 1e-6)), gamma = 2, rhoAtm = (float)rhoAtm,
            dt = (float)dt, alphaExc = .15f, wMax = 10, chiFloor = 1e-6f, stride = 1,
            flags = (Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOSHIFT") == "1" ? 2 : 0) | (Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOADISS") == "1" ? 4 : 0),
        };
        var gs = _gs = new GridSet(M, Map, boxes, uni, hydro, nv, levels > 0 ? Centres() : null, anchor);
        _hz = new Horizon?[_b.Length];
        GridCount = gs.Grids.Count; FinestSpacing = h; Levels = levels;
        var g0 = gs.Grids[0];
        if (_cuts.Count > 0)
        {
            // each chart is evolved down to 4 cells inside the sphere of radius a and filled 4 cells deeper, on the grid each mouth has
            for (var i = 0; i < _cuts.Count; i++) { var hf = (gs.Holding(_cuts[i].C, 1.05 * _cuts[i].A) ?? g0).Box.H; _cuts[i] = _cuts[i] with { AIn = _cuts[i].A - 4 * hf, Depth = 4 * hf }; }
            if (Atlas.Check(_cuts) is { } bad) throw new InvalidOperationException(bad);
            _atlas = new Atlas([.. _cuts]);
        }
        if (levels > 0) BoxHistory.Add(string.Join(" ", gs.Grids.Skip(1).GroupBy(g => g.Box.Level).Select(l => $"{l.Key}:{l.Count()}")));
        var collapse = new bool[sd.Count];
        float[][]? relaxed = null;
        if (_atlas is null && (quality.RelaxData ?? gs.Grids.Count > 1))
        {
            var (ur, before, after, sweeps) = gs.RelaxStartingData(idata, Measured, ct);
            if (before == 0) { }                                   // already exact (holes at rest without spin)
            else if (double.IsFinite(after) && after <= before) { relaxed = ur; _notes.Add($"starting data relaxed on the grids: residual {before:0.0e0} → {after:0.0e0} in {sweeps} sweeps"); }
            else _notes.Add($"relaxing the starting data on the grids did not settle (residual {before:0.0e0} → {after:0.0e0}): the sampled data are used");
        }
        WormholeData.Result? wd = null; float[][]? u0 = null;
        if (_atlas is { } at0)
        {
            // with wormholes the conformal factor and the phantom field are solved together on these grids, joins and all
            progress?.Report((0, "initial data: wormholes"));
            double Abar2(D3 x) { Span<double> A = stackalloc double[6]; TotalAbarW(idata, at0, x, A); return A[0] * A[0] + A[3] * A[3] + A[5] * A[5] + 2 * (A[1] * A[1] + A[2] * A[2] + A[4] * A[4]); }
            var bare = punct.Count == 0 && sd.Count == 0;
            wd = WormholeData.Relax(gs, at0, idata.Psi0, idata.GradPsi0, Abar2, x => idata.StarRho(x, out _, 1), bare ? null : idata.SampleU, x => Measured(x, default), ct);
            if (!double.IsFinite(wd.After)) throw new InvalidOperationException("The starting data for the wormholes did not settle. Move the bodies further from the mouths, or the mouths further apart.");
            _notes.Add($"starting data with wormholes solved on the grids: residual {wd.Before:0.0e0} → {wd.After:0.0e0} in {wd.Sweeps} sweeps; the phantom field's period is {string.Join(", ", at0.Periods.Select(p => p.ToString("0.0000")))} (a lone wormhole's: {Atlas.Period:0.0000})");
            // the lapse starts as (ψ/ψ₀)⁻², ψ₀ the same space without the bodies: 1 for the wormholes alone (static), collapsed at punctures
            if (!bare) u0 = WormholeData.Relax(gs, at0, _ => 1, _ => default, _ => 0, _ => 0, null, x => Measured(x, default), ct).U;
        }
        for (var gi = 0; gi < gs.Grids.Count; gi++) FillStart(gs.Grids[gi], idata, sd, hydro, rhoAtm, collapse, wd?.U[gi] ?? relaxed?[gi], nv, _atlas, wd?.Phi[gi], u0?[gi]);
        if (_atlas is not null) gs.SetAtlas(_atlas);
        for (var i = 0; i < sd.Count; i++)
            if (collapse[i]) _notes.Add($"{stars[i].Src.Name} is too compact for any pressure to hold up (2M/R ≥ 8/9): it will collapse");
        foreach (var s in stars) s.M0 = s.M;
        // test bodies: initial covariant 4-velocity from the coordinate velocity
        foreach (var b in _b.Where(b => b.Kind == Kind.Test)) InitTest(b);
        Stride = Math.Max(2, (int)Math.Ceiling(n / 64.0));
        SnapN = (n - 1) / Stride + 1;
        nint snap = M.Buffer((long)SnapN * SnapN * SnapN * 10 * 2);
        var ks = 4;
        var syncDt = ks * dt;
        var snapEvery = Math.Max(1, (int)Math.Round(Math.Max(tEnd / 300, levels > 0 ? 4 * h : Stride * h0f) / syncDt));
        var statEvery = Math.Max(1, (int)Math.Round(.5 * TotalMass / syncDt));
        var steps = (int)Math.Ceiling(tEnd / dt);
        {
            var bt = M.Begin();
            if (gs.Grids.Count > 1 || _atlas is not null) gs.Sync(bt, g => g.U);
            if (hydro) foreach (var g in gs.Grids) bt.Run("hydro_c2p", g.N3, g.Uni, g.U, g.Prim, g.Mat);
            bt.Commit();
        }
        // where the constraint is measured: with one grid, the cube of half-width Lc about its centre (as always); with
        // boxes, wherever a body is near (4 M of a hole, 2 R of a star), so that the measure follows the bodies
        bool Measured(D3 x, D3 d)
        {
            if (levels == 0) return Math.Abs(d.X) <= Lc && Math.Abs(d.Y) <= Lc && Math.Abs(d.Z) <= Lc;
            foreach (var b in _b)
            {
                if (b.Kind == Kind.Test || b.MergedInto >= 0) continue;
                var e = x - b.X; var w = b.Kind == Kind.Hole ? 4 * b.M : 2 * b.R;
                if (Math.Abs(e.X) <= w && Math.Abs(e.Y) <= w && Math.Abs(e.Z) <= w) return true;
            }
            foreach (var m in _cuts) { var e = x - m.C; var w = 4 * m.A; if (Math.Abs(e.X) <= w && Math.Abs(e.Y) <= w && Math.Abs(e.Z) <= w) return true; }
            return false;
        }
        double hamInit = HamStart = gs.HamNorm(Measured, InAHole);
        if (SolverDump.Dir is { } dumpDir) SolverDump.Run(dumpDir, M, gs, uni, levels > 0 ? Centres() : null, anchor, quality.BoxN, levels, MaxBytesPerVar, hamInit,
            SolverDump.Start(dumpDir, punct, sd, idata, startCentre, Lc * 1.25 + 2 * h0f, h, Lc, relaxed is not null, _notes));
        _notes.Add($"grid {n}³, spacing {h0f:0.###} in the core (±{core * h0f:0.#}), outer boundary {Map.Outer:0} units, time step {dt:0.####}");
        if (gs.Grids.Count > 1)
            _notes.Add($"refinement: {string.Join(", ", gs.Grids.Skip(1).GroupBy(g => g.Box.Level).Select(l => $"level {l.Key} (spacing {l.First().Box.H:0.####}): {string.Join(" ", l.Select(g => $"{g.N}³"))}"))}");
        Record(0);
        if (_atlas is not null) MeasureThroats(0, 1);
        TakeSnapshot(M, gs, snap, 0);
        double time = 0; int syncs = 0;
        var gpuMs = 0.0;
        var ph = new double[8]; var pw = System.Diagnostics.Stopwatch.StartNew(); void Lap(int i) { ph[i] += pw.Elapsed.TotalSeconds; pw.Restart(); }
        for (var step = 0; step < steps; step += ks)
        {
            ct.ThrowIfCancellationRequested(); pw.Restart();
            if (_atlas is { } atl)
            {
                // black holes near a mouth: the joins go linear around their centres and the centres' images
                var softs = new List<(D3, double)>();
                foreach (var b in _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0))
                    for (var m = 0; m < atl.Mouths.Count; m++)
                    {
                        var mc = atl.Mouths[m]; var rho = (b.X - mc.C).Length; if (rho > 2.5 * mc.A || rho < .2 * mc.A || (CutAidsOff & 1) != 0 || atl.IsSevered(m)) continue;
                        var hf = (gs.Finest(b.X) ?? g0).Box.H; var rs = Math.Max(.35 * b.M, 3 * hf);
                        softs.Add((b.X, rs)); softs.Add((atl.Map(m, b.X), Math.Max(rs * mc.A * mc.A / (rho * rho), 3 * hf)));
                    }
                gs.SetSoftPoints(softs);
                // … and the cut bends round them: the ball about each is evolved whole in the chart its centre is in
                var want = new List<(int Mouth, D3 X, double R)>();
                foreach (var b in _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0))
                    for (var m = 0; m < atl.Mouths.Count; m++)
                    {
                        var mc = atl.Mouths[m]; var rho = (b.X - mc.C).Length;
                        var rb = Math.Min(Math.Max(1.25 * b.M, 2 * mc.Depth), .75 * mc.A - mc.Depth);
                        if (rho < mc.A || rho > mc.A + rb + 2 * mc.Depth || (CutAidsOff & 2) != 0 || atl.IsSevered(m)) continue;
                        want.Add((m, b.X, rb));
                    }
                var have = atl.Bulges; var same = have.Count == want.Count;
                for (var i = 0; same && i < want.Count; i++) same = have[i].Mouth == want[i].Mouth && (have[i].X - want[i].X).Length < .125 * atl.Mouths[want[i].Mouth].Depth;
                if (!same) { have.Clear(); have.AddRange(want); gs.SetAtlas(atl); Rejoins++; }
            }
            Lap(0);
            var bt = M.Begin();
            var nsteps = Math.Min(ks, steps - step);
            gs.Step(bt, nsteps);
            Lap(1);
            gpuMs += bt.Commit();
            Lap(2);
            time += nsteps * dt; syncs++;
            // trackers, from the state at the end of the interval
            if (!Track(nsteps * dt, time, syncs % statEvery == 0)) { Crashed = true; Events.Add($"The solve became unstable at film time {time / LightSpeed:0.##} s; after that the bodies coast on as they were."); break; }
            Lap(3);
            Record(time);
            if (_atlas is not null) { Sever(time); Remnants(time); }
            if (_atlas is not null && !MeasureThroats(time, syncs)) { Crashed = true; Events.Add($"The solve became unstable at a wormhole's throat at film time {time / LightSpeed:0.##} s; after that the bodies coast on as they were."); break; }
            Lap(4);
            if (levels > 0)
            {
                // the boxes follow the bodies
                if (gs.Regrid(Centres(), quality.BoxN, levels, MaxBytesPerVar, _notes))
                {
                    Regrids = gs.Regrids;
                    BoxHistory.Add(string.Join(" ", gs.Grids.Skip(1).GroupBy(g => g.Box.Level).Select(l => $"{l.Key}:{l.Count()}")));
                    if (Debug) Console.Error.WriteLine($"[dbg] T={time:0.0}: boxes moved: {string.Join(", ", gs.Grids.Skip(1).Select(g => $"L{g.Box.Level} {g.N}³ at ({g.Box.Mid.X:0.0}, {g.Box.Mid.Y:0.0}, {g.Box.Mid.Z:0.0})"))}");
                }
                var lv = _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0).Select(b => (gs.Finest(b.X) ?? g0).Box.Level).DefaultIfEmpty(0).Min();
                HoleLevels.Add(lv);
                foreach (var b in _b.Where(b => b.Kind != Kind.Test && b.MergedInto < 0 && !b.Swallowed && !b.LeftSaid))
                {
                    var at = (gs.Finest(b.X) ?? g0).Box.Level; var want = Math.Min(levels, (int)Math.Ceiling(Math.Log2(h0f / (b.Kind == Kind.Hole ? b.M / qh : b.R / qs)) - 1e-9));
                    if (at >= want) continue;
                    b.LeftSaid = true;
                    _notes.Add($"{b.Src.Name} left the finely resolved region at film time {time / LightSpeed:0.###} s: from there it is resolved {Math.Pow(2, want - at):0}× more coarsely and what it does is not to be trusted; use a larger grid (higher quality) or a shorter film");
                }
            }
            if (Debug && (int)(time / 2) != (int)((time - nsteps * dt) / 2)) Console.Error.WriteLine($"[dbg] T={time:0.0}: constraint {gs.HamNorm(Measured, InAHole):0.0e0}");
            Lap(5);
            if (syncs % snapEvery == 0) TakeSnapshot(M, gs, snap, time);
            Lap(6);
            progress?.Report((time / tEnd, $"T = {time:0.#} of {tEnd:0.#}  ({sw.Elapsed.TotalSeconds:0} s)"));
        }
        EndT = time; GpuSeconds = gpuMs / 1000;
        Phases = ph; Syncs = syncs;
        _notes.Add($"time by part over {syncs} batches of {ks} steps: joins and cut upkeep {ph[0]:0.0} s, queueing {ph[1]:0.0} s, waiting on the GPU {ph[2]:0.0} s (GPU busy {gpuMs / 1000:0.0} s), tracking {ph[3]:0.0} s, record/closure/throats {ph[4]:0.0} s, regrid {ph[5]:0.0} s, slices {ph[6]:0.0} s");
        if (!Crashed && SnapT[^1] < time) TakeSnapshot(M, gs, snap, time);       // the last moment is always kept
        double hamEnd = HamEnd = gs.HamNorm(Measured, InAHole);
        ProbeLapse = [.. (quality.Probes ?? []).Select(x => Interp(17, x, out var al) ? al : double.NaN)];
        if (!Crashed)
        {
            FindHorizons(time, true);
            for (var i = 0; i < _b.Length; i++)
                if (_hz[i] is { } hz) _notes.Add($"{_b[i].Src.Name}: horizon mass {hz.Mass:0.####} at the end (asked {_b[i].M0:0.####}), spin from its shape {hz.Spin:0.##}, coordinate radius {hz.MeanRadius:0.###}");
                else if (_b[i].Kind == Kind.Hole && _b[i].MergedInto < 0) _notes.Add($"{_b[i].Src.Name}: no horizon was found at the end");
        }
        Summary = $"Solved {EndT / LightSpeed:0.##} s of film ({EndT:0.#} units of time) on a {n}³ grid{(gs.Grids.Count > 1 ? $" with {gs.Grids.Count - 1} refinement boxes (finest spacing {h:0.####})" : "")} in {sw.Elapsed.TotalSeconds:0} s"
                + $" (GPU {gpuMs / 1000:0} s, horizons {_hzMs / 1000:0.0} s); Hamiltonian constraint (rms, core) {hamInit:0.##e0} at the start, {hamEnd:0.##e0} at the end.";
        Console.Error.WriteLine("[solve] " + Summary);
        foreach (var e in _notes) Console.Error.WriteLine("[solve] " + e);
        _gs = null;
    }

    /// <summary>The starting state on one grid, from the solved starting data.</summary>
    /// <summary>How far from its centre a mouth's finest box reaches: past the joins' donors, and the throat's surroundings.</summary>
    static double MouthBox(MouthCut m) => Math.Max(1.2 * m.DonorReach, 2.5 * m.A);

    /// <summary>
    /// Ā_ij of holes and stars in a space with wormholes: the plain Ā plus, for each mouth, its image through that
    /// mouth, Ω Jᵀ Ā(T x) J (Ω = a²/ρ², J = ∂T/∂x). An inversion is a conformal map, so each image is transverse and
    /// traceless in these coordinates like Ā itself, and the sum agrees across each join up to the images' own images
    /// (smaller by (a/distance between mouths)⁶).
    /// </summary>
    internal static void TotalAbarW(InitialData id, Atlas at, D3 x, Span<double> A)
    {
        id.TotalAbar(x, A);
        Span<double> Bm = stackalloc double[6], J = stackalloc double[9];
        ReadOnlySpan<int> ix = [0, 1, 2, 1, 3, 4, 2, 4, 5];
        for (var m = 0; m < at.Mouths.Count; m++)
        {
            var mc = at.Mouths[m]; var rho = (x - mc.C).Length;
            if (rho < mc.AIn - mc.Depth) continue;                 // held nodes: never read
            id.TotalAbar(at.Map(m, x), Bm); at.Jacobian(m, x, J);
            var om = mc.A * mc.A / (rho * rho);
            for (var i = 0; i < 3; i++) for (var j = i; j < 3; j++)
            {
                double s = 0;
                for (var k = 0; k < 3; k++) for (var l = 0; l < 3; l++) s += J[3 * k + i] * Bm[ix[3 * k + l]] * J[3 * l + j];
                A[ix[3 * i + j]] += om * s;
            }
        }
    }

    static void FillStart(Grid g, InitialData idata, List<StarData> sd, bool hydro, double rhoAtm, bool[] collapse, float[]? uRelaxed,
        int nv = NB, Atlas? at = null, float[]? phi = null, float[]? u0 = null)
    {
        int n = g.N, N = g.N3; var u = g.u;
        Parallel.For(0, n, k =>
        {
            Span<double> A = stackalloc double[6];
            for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
            {
                var p = (k * n + j) * n + i;
                var x = g.Node(i, j, k);
                var psi = idata.Psi0(x) + (uRelaxed is null ? idata.SampleU(x) : uRelaxed[p]);
                if (at is null) idata.TotalAbar(x, A); else TotalAbarW(idata, at, x, A);
                double p4 = psi * psi * psi * psi, p6 = p4 * psi * psi;
                u[0 * N + p] = (float)(1 / p4);
                for (var q = 0; q < 6; q++) { u[(1 + q) * N + p] = q is 0 or 3 or 5 ? 1 : 0; u[(8 + q) * N + p] = (float)(A[q] / p6); }
                u[7 * N + p] = 0;
                for (var q = 0; q < 3; q++) { u[(14 + q) * N + p] = 0; u[(18 + q) * N + p] = 0; }
                u[17 * N + p] = at is null ? (float)(1 / (psi * psi)) : u0 is null ? 1 : (float)Math.Min(Math.Pow((1 + u0[p]) / psi, 2), 1);
                if (nv > 30) { u[30L * N + p] = phi?[p] ?? 0; u[31L * N + p] = 0; }
                if (!hydro) { for (var q = NB; q < Math.Min(nv, NVh); q++) u[(long)q * N + p] = 0; continue; }
                // the fluid: energy density, momentum and pressure consistent with the constraints just solved
                var rt = idata.StarRho(x, out var St, psi);
                double E = rt / (p4 * p4), pr = 0; int tag = -1; double best = 0;
                foreach (var s in sd)
                {
                    var w = InitialData.StarProfile((x - s.X).Length, s.Radius, idata.Hb);
                    if (w > best) { best = w; tag = s.Tag; }
                    if (w > 1e-6)
                    {
                        var E0 = 3 * s.Mass / (4 * Math.PI * s.Radius * s.Radius * s.Radius) / Math.Pow(idata.Psi0(s.X) + idata.SampleU(s.X), 8);
                        pr += w * InitialData.TovPressure((x - s.X).Length, s.Radius, s.Mass, E0, out var col);
                        if (col) collapse[s.Tag] = true;
                    }
                }
                double sg = p6, rho0, W2 = 1; D3 Sl = St * (1 / p6);
                if (E < rhoAtm * 2) { rho0 = rhoAtm; pr = 1e-3 * rhoAtm * rhoAtm; Sl = default; E = rho0 + pr; tag = -1; }
                else
                {
                    var s2 = D3.Dot(Sl, Sl) / p4;
                    W2 = .5 * (1 + Math.Sqrt(1 + 4 * s2 / ((E + pr) * (E + pr))));
                    pr = Math.Min(pr, .45 * E);
                    rho0 = Math.Max((E + pr) / W2 - 2 * pr, 1e-3 * E);
                }
                var W = Math.Sqrt(W2);
                var D = sg * rho0 * W;
                u[21 * N + p] = (float)D;
                u[22 * N + p] = (float)(sg * Sl.X); u[23 * N + p] = (float)(sg * Sl.Y); u[24 * N + p] = (float)(sg * Sl.Z);
                u[25 * N + p] = (float)(sg * E - D);
                for (var s = 0; s < 4; s++) u[(26 + s) * N + p] = s == tag ? (float)D : 0;
            }
        });
    }

    bool InAHole(D3 x) => _b.Any(b => b.Kind == Kind.Hole && !b.Swallowed && (x - b.X).Length < 1.5 * b.M) || _atlas?.InsideAIn(x) >= 0 || _cuts.Any(m => _atlas!.Severed[m.Wormhole] && (x - m.C).Length < 1.5 * m.A);   // inside horizons the constraint means nothing

    void TakeSnapshot(MetalCompute M, GridSet gs, nint snap, double time)
    {
        var g0 = gs.Grids[0];
        var us = g0.Uni; us.stride = Stride;
        var bt = M.Begin(); bt.Bytes(3, SnapN); bt.Run("snapshot", (long)SnapN * SnapN * SnapN, us, g0.U, snap); bt.Bytes(3, SnapN);
        // the boxes, each at a stride that keeps it to 49 nodes a side
        var parts = new List<(Grid G, int Ns, int Stride, nint Buf)>();
        foreach (var g in gs.Grids.Skip(1).OrderByDescending(g => g.Box.Level))
        {
            var st = Math.Max(1, (int)Math.Ceiling((g.N - 1) / 48.0));
            // A box reaching into a mouth: rays are read (value and slope: two stored nodes) up to a tenth of a radius
            // inside the join sphere, and only 8 of the mouth grid's cells in there hold the far side's field.
            if (_atlas is { } atl) foreach (var mc in atl.Mouths) if ((g.Holds(mc.C + mc.Ex * mc.A, 0) || g.Holds(mc.C - mc.Ex * mc.A, 0) || g.Holds(mc.C, 0)) && g.Box.Level >= (gs.Holding(mc.C, 1.05 * mc.A)?.Box.Level ?? 0)) st = Math.Min(st, Math.Max(1, (int)((mc.A - mc.AIn + mc.Depth - .1 * mc.A) / (2 * g.Box.H))));
            var ns = (g.N - 1) / st + 1;
            var buf = M.Buffer((long)ns * ns * ns * 10 * 2);
            var ub = g.Uni; ub.stride = st;
            bt.Bytes(3, ns); bt.Run("snapshot", (long)ns * ns * ns, ub, g.U, buf); bt.Bytes(3, ns);
            parts.Add((g, ns, st, buf));
        }
        bt.Commit();
        var arr = new Half[SnapN * SnapN * SnapN * 10];
        new ReadOnlySpan<Half>(MetalCompute.Ptr<Half>(snap), arr.Length).CopyTo(arr);
        var boxes = new BoxSnap[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            var (g, ns, st, buf) = parts[i];
            var d = new Half[ns * ns * ns * 10];
            new ReadOnlySpan<Half>(MetalCompute.Ptr<Half>(buf), d.Length).CopyTo(d);
            M.Free(buf);
            boxes[i] = new BoxSnap(g.Box.Level, ns, g.Box.Origin, st * g.Box.H, d);
        }
        Snaps.Add(arr); BoxSnaps.Add(boxes); SnapT.Add(time);
    }

    // ── light: the stored slices, with the derivatives a ray needs ──────────────────────────
    // Per node 40 values: α, ∂_iα (3), β^i (3), ∂_iβ^j (9, i major), γ^ij (6), ∂_iγ^jk (18, i major). Rays use the
    // Hamiltonian H = α√(γ^ij p_i p_j) − β^i p_i, which needs nothing else (not even K_ij).
    readonly Dictionary<(int Slice, int Slot), Half[]> _derived = [];
    readonly object _derivedLock = new();
    public const int LightFields = 40;
    /// <summary>Floats before the slice times in the light header, and per box slot in a slice's entry.</summary>
    public const int LightHead = 11, LightSlot = 8;
    /// <summary>The gas a node carries after the 40 in a solve with disks (header [10]; the Julia solver's alone).</summary>
    public const int LightGas = 5;
    (int[] Pick, float[] Header, Half[] Data)? _lastLight;

    /// <summary>
    /// The slices a render at film time t needs (the latest few up to t), and the lookup tables, for the GPU.
    /// Header: [0] level 0's nodes a side, [1] slices S, [2] table size, [3] [4] level 0's extent (offsets from the
    /// centre), [5–7] the centre, [8] box slots per slice G; from <see cref="LightHead"/>: the slice times (S), level 0's
    /// node offsets, the table (node index as a function of offset); then per slice: level 0's data offset (two floats:
    /// low 24 bits, the rest), and G slots of <see cref="LightSlot"/> floats, finest first: present, nodes a side,
    /// origin (3), spacing, data offset (2). Offsets count nodes; data are 40 halves per node.
    /// [9] is the number of wormhole mouths; they come after everything else, <see cref="LightMouth"/> floats each:
    /// centre, join radius a, the frame's three axes. [10] is the gas halves a node carries after the 40 (0 here; 5 from
    /// a Julia solve with disks: density and temperature over their peaks, Eulerian velocity).
    /// The same arrays come back while the same slices are needed (so the renderer need not upload them again).
    /// </summary>
    /// <summary>The slices that fit in `budget` nodes: every 2nd, 3rd, … counted back from the latest, which is kept.</summary>
    internal static List<int> ThinToBudget(List<int> pick, Func<int, long> nodes, long budget)
    {
        for (var every = 1; every <= pick.Count; every++)
        {
            var kept = new List<int>();
            for (var i = pick.Count - 1; i >= 0; i -= every) kept.Add(pick[i]);
            kept.Reverse();
            if (kept.Sum(nodes) <= budget || kept.Count == 1) return kept;
        }
        return pick;
    }
    /// <summary>The most nodes one render's slices may hold (40 halves each, in one array).</summary>
    const long LightBudget = 1_600_000_000 / LightFields;
    /// <summary>Which stored slices a render reads, n of them between first and end: a few spread over the whole
    /// span, most where things change as the camera sees them (hot: a hole's place at the time its light left; warm: a
    /// wormhole's mouths likewise). Light blends linearly between slices, and a hole that moves several of its own
    /// widths between two is drawn twice, faintly.</summary>
    internal static List<int> PickSlices(IReadOnlyList<double> snapT, int first, int end, int n, IReadOnlyList<(double Lo, double Hi)> hot, IReadOnlyList<(double Lo, double Hi)> warm)
    {
        List<int> In(IReadOnlyList<(double Lo, double Hi)> w) { var l = new List<int>(); for (var i = first; i <= end; i++) if (w.Any(q => snapT[i] >= q.Lo && snapT[i] <= q.Hi)) l.Add(i); return l; }
        static IEnumerable<int> Spread(IReadOnlyList<int> from, int k) { if (from.Count == 0 || k <= 0) yield break; if (k >= from.Count) { foreach (var i in from) yield return i; yield break; } for (var i = 0; i < k; i++) yield return from[(int)Math.Round((double)(from.Count - 1) * i / Math.Max(1, k - 1))]; }
        var all = Enumerable.Range(first, end - first + 1).ToList();
        n = Math.Max(2, Math.Min(n, all.Count));
        List<int> h = In(hot), w = In(warm);
        if (h.Count == 0 && w.Count == 0) return [.. Spread(all, n).Distinct()];
        var sparse = Math.Max(2, n / 10); var rest = n - sparse;
        var nh = h.Count == 0 ? 0 : w.Count == 0 ? rest : rest * 5 / 8;
        var set = new SortedSet<int>(Spread(all, sparse));
        foreach (var i in Spread(h, nh)) set.Add(i);
        foreach (var i in Spread(w, n - set.Count)) set.Add(i);
        foreach (var i in Spread(all, n)) { if (set.Count >= n) break; set.Add(i); }
        return [.. set];
    }

    public double[] Phases { get; private set; } = []; public int Syncs { get; private set; }
    public const int TrackSamples = 384;
    public (float[] Header, Half[] Data) LightData(double t, int maxSlices = 96, D3? camera = null, IReadOnlyList<string>? bodyIds = null)
    {
        var T = t * LightSpeed;
        var end = SnapT.FindIndex(x => x > T); if (end < 0) end = SnapT.Count - 1;
        // the slices light seen now could have crossed: back as far as light takes to cross the grid, spread evenly
        var lookback = 2 * Map.Outer;
        var first = SnapT.FindIndex(x => x >= SnapT[end] - lookback); if (first < 0) first = 0;
        long Nodes(int sl) => (long)SnapN * SnapN * SnapN + BoxSnaps[sl].Sum(b => (long)b.Ns * b.Ns * b.Ns);
        var hot = new List<(double, double)>(); var warm = new List<(double, double)>();
        if (camera is { } cam && _atlas is { } la0)
        {
            // when the light now reaching the camera left each mouth, and each hole (straight, or by way of a wormhole)
            double Clamp(double x) => Math.Clamp(x, _t[0], _t[^1]);
            for (var m = 0; m < la0.Mouths.Count; m++)
            {
                var mc = la0.Mouths[m]; var oc = la0.Mouths[m ^ 1]; var dm = (cam - mc.C).Length;
                warm.Add((T - dm - 3 * mc.A, T - dm + mc.A));
                for (var bi = 0; bi < _b.Length; bi++)
                {
                    if (_b[bi].Kind != Kind.Hole) continue;
                    double direct = T, through = T;
                    for (var it = 0; it < 3; it++) { direct = T - (cam - SampleAt(bi, Clamp(direct)).X).Length; through = T - dm - (SampleAt(bi, Clamp(through)).X - oc.C).Length; }
                    hot.Add((direct - mc.A, direct + mc.A)); hot.Add((through - mc.A, through + mc.A));
                }
            }
        }
        var fit = (int)Math.Max(2, Math.Min(maxSlices, LightBudget / Math.Max(1, Enumerable.Range(first, end - first + 1).Max(Nodes))));
        var pick = PickSlices(SnapT, first, end, fit, hot, warm);
        pick = ThinToBudget(pick, sl => (long)SnapN * SnapN * SnapN + BoxSnaps[sl].Sum(b => (long)b.Ns * b.Ns * b.Ns), LightBudget);
        lock (_derivedLock) if (_lastLight is { } last && last.Pick.AsSpan().SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pick))) return (last.Header, last.Data);
        int ns = SnapN, nsl = pick.Count;
        var G = pick.Max(sl => BoxSnaps[sl].Length);
        var xs = new double[ns]; for (var i = 0; i < ns; i++) xs[i] = Map.X[i * Stride];
        const int tableN = 4096;
        var header = new List<float> { ns, nsl, tableN, (float)xs[0], (float)xs[^1], (float)Map.Center.X, (float)Map.Center.Y, (float)Map.Center.Z, G, _atlas?.Mouths.Count ?? 0, 0 };
        foreach (var sl in pick) header.Add((float)SnapT[sl]);
        foreach (var x in xs) header.Add((float)x);
        for (var i = 0; i < tableN; i++)
        {
            var x = xs[0] + (xs[^1] - xs[0]) * i / (tableN - 1);
            int lo = 0, hi = ns - 1;
            while (hi - lo > 1) { var m = (lo + hi) >> 1; if (xs[m] <= x) lo = m; else hi = m; }
            header.Add((float)(lo + Math.Clamp((x - xs[lo]) / (xs[hi] - xs[lo]), 0, 1)));
        }
        // where each block goes
        var blocks = new List<(int Slice, int Slot, long Offset)>(); long nodes = 0;
        void Offset(long o) { header.Add(o & 0xFFFFFF); header.Add(o >> 24); }
        foreach (var sl in pick)
        {
            blocks.Add((sl, -1, nodes)); Offset(nodes); nodes += (long)ns * ns * ns;
            for (var g = 0; g < G; g++)
            {
                if (g >= BoxSnaps[sl].Length) { for (var q = 0; q < LightSlot; q++) header.Add(0); continue; }
                var b = BoxSnaps[sl][g];
                header.Add(1); header.Add(b.Ns); header.Add((float)b.Origin.X); header.Add((float)b.Origin.Y); header.Add((float)b.Origin.Z); header.Add((float)b.Spacing);
                blocks.Add((sl, g, nodes)); Offset(nodes); nodes += (long)b.Ns * b.Ns * b.Ns;
            }
        }
        // the mouths, after everything else: centre, join radius, frame (16 floats each; a mouth's partner is the next
        // or the one before: 2w and 2w + 1)
        if (_atlas is { } la) foreach (var mc in la.Mouths)
            header.AddRange([(float)mc.C.X, (float)mc.C.Y, (float)mc.C.Z, (float)mc.A, (float)mc.Ex.X, (float)mc.Ex.Y, (float)mc.Ex.Z, (float)mc.Ey.X, (float)mc.Ey.Y, (float)mc.Ey.Z, (float)mc.Ez.X, (float)mc.Ez.Y, (float)mc.Ez.Z, 0, 0, 0]);
        // then where each of the scene's holes was over the slices' span (for what is painted round a hole: its disk is
        // drawn where the light finds the hole, not where the hole is now): count, samples, first time, time between;
        // per track the scene's body index, then (x, y, z, crossings) per sample. A hole that fell into a closed mouth
        // has no place from then on (NaN).
        {
            var tracks = new List<(int Scene, int Body)>();
            if (bodyIds is not null) for (var bi = 0; bi < _b.Length; bi++) { var si = _b[bi].Kind == Kind.Hole ? bodyIds.ToList().IndexOf(_b[bi].Src.Id) : -1; if (si >= 0) tracks.Add((si, bi)); }
            double ta = SnapT[pick[0]], tb = Math.Max(SnapT[pick[^1]], ta + 1e-6), dtk = (tb - ta) / (TrackSamples - 1);
            header.AddRange([tracks.Count, TrackSamples, (float)ta, (float)dtk]);
            foreach (var (si, bi) in tracks)
            {
                header.Add(si);
                for (var k = 0; k < TrackSamples; k++)
                {
                    var tk = Math.Clamp(ta + k * dtk, _t[0], _t[^1]); var sm = SampleAt(bi, tk); var gone = _b[bi].FellIn && tk >= _b[bi].FellAt;
                    int lo = 0, hi = _t.Count - 1; while (hi - lo > 1) { var mid = (lo + hi) >> 1; if (_t[mid] <= tk) lo = mid; else hi = mid; }
                    header.AddRange([gone ? float.NaN : (float)sm.X.X, (float)sm.X.Y, (float)sm.X.Z, _c[lo][bi]]);
                }
            }
        }
        var data = new Half[nodes * LightFields];
        Parallel.ForEach(blocks, bl => Derived(bl.Slice, bl.Slot).CopyTo(data, bl.Offset * LightFields));
        lock (_derivedLock)
        {
            foreach (var k in _derived.Keys.Where(k => !pick.Contains(k.Slice)).ToList()) _derived.Remove(k);
            _lastLight = ([.. pick], [.. header], data);
            return (_lastLight.Value.Header, data);
        }
    }

    /// <summary>One block (level 0 for slot −1, else a box) of a snapshot with the derivatives a ray needs.</summary>
    Half[] Derived(int s, int slot)
    {
        lock (_derivedLock) if (_derived.TryGetValue((s, slot), out var c)) return c;
        int ns; Half[] src; double[] xs;
        if (slot < 0) { ns = SnapN; src = Snaps[s]; xs = new double[ns]; for (var i = 0; i < ns; i++) xs[i] = Map.X[i * Stride]; }
        else { var b = BoxSnaps[s][slot]; ns = b.Ns; src = b.Data; xs = new double[ns]; for (var i = 0; i < ns; i++) xs[i] = i * b.Spacing; }
        var nn = ns * ns * ns;
        var gu = new float[nn * 6]; var al = new float[nn]; var be = new float[nn * 3];
        Parallel.For(0, nn, p =>
        {
            var o = p * 10;
            al[p] = (float)src[o]; for (var i = 0; i < 3; i++) be[p * 3 + i] = (float)src[o + 1 + i];
            double g0 = (double)src[o + 4], g1 = (double)src[o + 5], g2 = (double)src[o + 6], g3 = (double)src[o + 7], g4 = (double)src[o + 8], g5 = (double)src[o + 9];
            double c0 = g3 * g5 - g4 * g4, c1 = g2 * g4 - g1 * g5, c2 = g1 * g4 - g2 * g3;
            var det = g0 * c0 + g1 * c1 + g2 * c2; var id = Math.Abs(det) > 1e-30 ? 1 / det : 0;
            gu[p * 6] = (float)(c0 * id); gu[p * 6 + 1] = (float)(c1 * id); gu[p * 6 + 2] = (float)(c2 * id);
            gu[p * 6 + 3] = (float)((g0 * g5 - g2 * g2) * id); gu[p * 6 + 4] = (float)((g1 * g2 - g0 * g4) * id); gu[p * 6 + 5] = (float)((g0 * g3 - g1 * g1) * id);
        });
        var outp = new Half[(long)nn * LightFields];
        Parallel.For(0, ns, k =>
        {
            Span<int> I = stackalloc int[3];
            for (var j = 0; j < ns; j++) for (var i = 0; i < ns; i++)
            {
                var p = (k * ns + j) * ns + i; I[0] = i; I[1] = j; I[2] = k;
                var o = (long)p * LightFields;
                outp[o] = (Half)al[p];
                for (var a = 0; a < 3; a++)
                {
                    int st = a == 0 ? 1 : a == 1 ? ns : ns * ns, ia = I[a];
                    int pm = ia > 0 ? p - st : p, pp = ia < ns - 1 ? p + st : p;
                    var dx = xs[Math.Min(ia + 1, ns - 1)] - xs[Math.Max(ia - 1, 0)];
                    var inv = 1 / dx;
                    outp[o + 1 + a] = (Half)((al[pp] - al[pm]) * inv);
                    for (var b = 0; b < 3; b++) outp[o + 7 + 3 * a + b] = (Half)((be[pp * 3 + b] - be[pm * 3 + b]) * inv);
                    for (var q = 0; q < 6; q++) outp[o + 22 + 6 * a + q] = (Half)Math.Clamp((gu[pp * 6 + q] - gu[pm * 6 + q]) * inv, -60000, 60000);
                }
                for (var b = 0; b < 3; b++) outp[o + 4 + b] = (Half)be[p * 3 + b];
                for (var q = 0; q < 6; q++) outp[o + 16 + q] = (Half)Math.Clamp(gu[p * 6 + q], -60000, 60000);
            }
        });
        lock (_derivedLock) _derived[(s, slot)] = outp;
        return outp;
    }

    /// <summary>
    /// What the render kernel's nrSample does with the packed slices, on the CPU (the kernel mirrors this line for
    /// line): the 40 light fields at world x and solver time t. Returns the block read in the later slice: −2 outside
    /// the grids, −1 level 0, else the box slot (0 is the finest).
    /// </summary>
    public static int SampleLight(D3 x, double t, float[] h, Half[] data, float[] f)
    {
        int ns = (int)h[0], nsl = (int)h[1], tn = (int)h[2], G = (int)h[8];
        float lo = h[3], hi = h[4];
        float[] d = [(float)x.X - h[5], (float)x.Y - h[6], (float)x.Z - h[7]];
        if (nsl < 1 || d[0] <= lo || d[1] <= lo || d[2] <= lo || d[0] >= hi || d[1] >= hi || d[2] >= hi) return -2;
        int times = LightHead, tab = times + nsl + ns, dir = tab + tn;
        Span<float> q0 = stackalloc float[3];
        for (var a = 0; a < 3; a++) { var sv = (d[a] - lo) / (hi - lo) * (tn - 1); var i0 = Math.Clamp((int)sv, 0, tn - 2); q0[a] = h[tab + i0] + (h[tab + i0 + 1] - h[tab + i0]) * (sv - i0); q0[a] = Math.Clamp(q0[a], 0f, ns - 1.001f); }
        int s0 = 0, s1 = 0; float wt = 0, tf = (float)t;
        if (tf >= h[times + nsl - 1]) s0 = s1 = nsl - 1;
        else if (tf > h[times]) { int a = 0, b = nsl - 1; while (b - a > 1) { var m = (a + b) / 2; if (h[times + m] <= tf) a = m; else b = m; } s0 = a; s1 = b; wt = (tf - h[times + a]) / Math.Max(h[times + b] - h[times + a], 1e-6f); }
        // a node is 40 halves, and the gas after them when the header says so (read too when f has room for it)
        int stride = LightFields + (int)h[10], nf = Math.Min(f.Length, stride);
        Array.Clear(f, 0, nf);
        var used = -1;
        Span<float> q = stackalloc float[3];
        for (var sl = 0; sl < 2; sl++)
        {
            var ws = sl == 0 ? 1 - wt : wt; if (ws <= 0) continue;
            var e = dir + (sl == 0 ? s0 : s1) * (2 + LightSlot * G);
            var n = ns; q0.CopyTo(q); var off = (long)h[e] + ((long)h[e + 1] << 24); var slot = -1;
            for (var g = 0; g < G; g++)
            {
                var b = e + 2 + LightSlot * g; if (h[b] == 0) continue;
                var bn = (int)h[b + 1];
                float qx = ((float)x.X - h[b + 2]) / h[b + 5], qy = ((float)x.Y - h[b + 3]) / h[b + 5], qz = ((float)x.Z - h[b + 4]) / h[b + 5];
                if (qx < 1 || qy < 1 || qz < 1 || qx > bn - 2 || qy > bn - 2 || qz > bn - 2) continue;
                n = bn; q[0] = qx; q[1] = qy; q[2] = qz; off = (long)h[b + 6] + ((long)h[b + 7] << 24); slot = g; break;
            }
            used = slot;
            int ix = (int)q[0], iy = (int)q[1], iz = (int)q[2]; float wx = q[0] - ix, wy = q[1] - iy, wz = q[2] - iz;
            for (var c8 = 0; c8 < 8; c8++)
            {
                int ox = c8 & 1, oy = (c8 >> 1) & 1, oz = c8 >> 2;
                var wc = ws * (ox != 0 ? wx : 1 - wx) * (oy != 0 ? wy : 1 - wy) * (oz != 0 ? wz : 1 - wz);
                if (wc <= 0) continue;
                var nd = (off + ((long)(iz + oz) * n + iy + oy) * n + ix + ox) * stride;
                for (var k = 0; k < nf; k++) f[k] += wc * (float)data[nd + k];
            }
        }
        return used;
    }

    /// <summary>Floats per mouth at the end of the light header.</summary>
    public const int LightMouth = 16;

    /// <summary>
    /// A ray inside a mouth's join sphere is carried to the other mouth (the kernel's nrCross, line for line):
    /// x → T(x), and its momentum, a covector, by the inverse transpose of T's derivative,
    /// p → −(ρ²/a²) F_o (1 − 2 n nᵀ) F_mᵀ p. Returns the mouth it left by, or −1.
    /// </summary>
    public static int CrossLight(ref D3 x, ref D3 p, float[] h, int slice = 0)
    {
        int M = (int)h[9];
        var (at, st) = SliceMouths(h, slice);
        for (var m = 0; m < M; m++)
        {
            var e = at + st * m;
            var d = x - new D3(h[e], h[e + 1], h[e + 2]); var r2 = D3.Dot(d, d); double a = h[e + 3];
            if (r2 >= a * a || r2 < 1e-12) continue;
            var o = at + st * (m ^ 1);
            D3 ex = new(h[e + 4], h[e + 5], h[e + 6]), ey = new(h[e + 7], h[e + 8], h[e + 9]), ez = new(h[e + 10], h[e + 11], h[e + 12]);
            D3 ox = new(h[o + 4], h[o + 5], h[o + 6]), oy = new(h[o + 7], h[o + 8], h[o + 9]), oz = new(h[o + 10], h[o + 11], h[o + 12]);
            var om = a * a / r2;
            D3 dl = new(D3.Dot(d, ex), D3.Dot(d, ey), D3.Dot(d, ez)), pl = new(D3.Dot(p, ex), D3.Dot(p, ey), D3.Dot(p, ez));
            var yl = dl * -om; var ql = (pl - dl * (2 * D3.Dot(dl, pl) / r2)) * (-1 / om);
            x = new D3(h[o], h[o + 1], h[o + 2]) + ox * yl.X + oy * yl.Y + oz * yl.Z;
            p = ox * ql.X + oy * ql.Y + oz * ql.Z;
            return m;
        }
        return -1;
    }

    /// <summary>
    /// Where slice <paramref name="slice"/>'s (1-based, as picked; 0: the mouths' block) mouths start in a header, and
    /// their stride. Mouths that moved (the Julia solver's moving mouths: mouth 0's slot 13 is 1) are given per slice
    /// after the tracks, 13 floats each (centre, join radius, the frame's axes); else there is only the mouths' block.
    /// </summary>
    public static (int At, int Stride) SliceMouths(float[] h, int slice)
    {
        int M = (int)h[9], at = LightHead + (int)h[1] + (int)h[0] + (int)h[2] + (int)h[1] * (2 + LightSlot * (int)h[8]);
        if (slice == 0 || M == 0 || h[at + 13] != 1) return (at, LightMouth);
        var tr = at + LightMouth * M; int ntr = (int)h[tr], ns = (int)h[tr + 1];
        return (tr + 4 + ntr * (1 + 4 * ns) + 13 * M * (slice - 1), 13);
    }
    /// <summary>
    /// Where slice <paramref name="slice"/>'s (1-based, as picked) mouths' velocities and turning start in a header, and
    /// their stride (6: v, ω, per mouth), after the per-slice mouths; −1 when the header has no per-slice mouths (none
    /// moved or turned).
    /// </summary>
    public static (int At, int Stride) SliceMotion(float[] h, int slice)
    {
        int M = (int)h[9], at = LightHead + (int)h[1] + (int)h[0] + (int)h[2] + (int)h[1] * (2 + LightSlot * (int)h[8]);
        if (M == 0 || h[at + 13] != 1) return (-1, 6);
        var (first, _) = SliceMouths(h, 1);
        return (first + 13 * M * (int)h[1] + 6 * M * (slice - 1), 6);
    }
    /// <summary>
    /// The wormholes as the layers have them, with their mouths put where a solve had them (<paramref name="mouths"/>: A
    /// then B, wormhole by wormhole, as <see cref="ISolvedSpacetime.MouthsAt"/> gives them): centre, axes, velocity and
    /// turning; spin and mass stay the layers'. Unchanged when the counts disagree (another scene's solve).
    /// </summary>
    public static IReadOnlyList<WormholeState> WithMouths(IReadOnlyList<WormholeState> now, IReadOnlyList<MouthState>? mouths)
    {
        if (mouths is null || mouths.Count != 2 * now.Count) return now;
        static MouthState Put(MouthState m, MouthState s) => m with { C = s.C, Ex = s.Ex, Ey = s.Ey, Ez = s.Ez, V = s.V, Turn = s.Turn };
        return [.. now.Select((w, i) => w with { A = Put(w.A, mouths[2 * i]), Bm = Put(w.Bm, mouths[2 * i + 1]) })];
    }
    /// <summary>The picked slice (1-based) nearest solver time t, as the render kernel takes it for the mouths.</summary>
    public static int SliceAt(float[] h, double t)
    {
        int nsl = (int)h[1], best = 1; var bd = double.MaxValue;
        for (var s = 0; s < nsl; s++) { var d = Math.Abs(h[LightHead + s] - t); if (d < bd) { bd = d; best = s + 1; } }
        return nsl == 0 ? 0 : best;
    }

    /// <summary>
    /// A light ray traced back from x (covector p, solver time t) through the stored slices, as the render kernel does
    /// it (fourth-order steps of H = α√(γ^ij p_i p_j) − β^i p_i, carried through mouths), until it is `escape` from
    /// `centre`, enters a horizon (lapse below 0.03) or runs out of steps. For tests of the light path.
    /// </summary>
    public static (D3 X, D3 P, double T, int Crossings, bool Escaped) TraceLight(D3 x, D3 p, double t, float[] h, Half[] data, D3 centre, double escape, int maxSteps = 20000)
    {
        var f = new float[LightFields];
        int M = (int)h[9], mAt = LightHead + (int)h[1] + (int)h[0] + (int)h[2] + (int)h[1] * (2 + LightSlot * (int)h[8]);
        (D3 X, D3 P) Rhs(D3 xx, D3 pp, double tt)
        {
            if (SampleLight(xx, tt, h, data, f) == -2) return (pp.Normalized, default);
            double al = Math.Max(f[0], 1e-5);
            D3 gp = new(f[16] * pp.X + f[17] * pp.Y + f[18] * pp.Z, f[17] * pp.X + f[19] * pp.Y + f[20] * pp.Z, f[18] * pp.X + f[20] * pp.Y + f[21] * pp.Z);
            var n = Math.Sqrt(Math.Max(D3.Dot(pp, gp), 1e-20));
            var dx = gp * (al / n) - new D3(f[4], f[5], f[6]);
            Span<double> dp = stackalloc double[3];
            for (var i = 0; i < 3; i++)
            {
                var dbp = f[7 + 3 * i] * pp.X + f[8 + 3 * i] * pp.Y + f[9 + 3 * i] * pp.Z; var b = 22 + 6 * i;
                var dg = f[b] * pp.X * pp.X + f[b + 3] * pp.Y * pp.Y + f[b + 5] * pp.Z * pp.Z + 2 * (f[b + 1] * pp.X * pp.Y + f[b + 2] * pp.X * pp.Z + f[b + 4] * pp.Y * pp.Z);
                dp[i] = -n * f[1 + i] + dbp - al / (2 * n) * dg;
            }
            return (dx, new D3(dp[0], dp[1], dp[2]));
        }
        var crossings = 0; var start = x;
        for (var step = 0; step < maxSteps; step++)
        {
            var ds = Math.Clamp(.04 * (x - start).Length + .03, .03, 40);
            for (var m = 0; m < M; m++) { var e = mAt + LightMouth * m; var rho = (x - new D3(h[e], h[e + 1], h[e + 2])).Length; ds = Math.Min(ds, Math.Max(.1 * rho, .02 * h[e + 3])); }
            var hh = -ds;
            var k1 = Rhs(x, p, t); var k2 = Rhs(x + k1.X * (.5 * hh), p + k1.P * (.5 * hh), t + .5 * hh);
            var k3 = Rhs(x + k2.X * (.5 * hh), p + k2.P * (.5 * hh), t + .5 * hh); var k4 = Rhs(x + k3.X * hh, p + k3.P * hh, t + hh);
            x += (k1.X + (k2.X + k3.X) * 2 + k4.X) * (hh / 6); p += (k1.P + (k2.P + k3.P) * 2 + k4.P) * (hh / 6); t += hh;
            if (CrossLight(ref x, ref p, h, SliceAt(h, t)) >= 0) { crossings++; start = x; }
            if (SampleLight(x, t, h, data, f) != -2)
            {
                if (f[0] < .03f) return (x, p, t, crossings, false);
                D3 gp = new(f[16] * p.X + f[17] * p.Y + f[18] * p.Z, f[17] * p.X + f[19] * p.Y + f[20] * p.Z, f[18] * p.X + f[20] * p.Y + f[21] * p.Z);
                var H = f[0] * Math.Sqrt(Math.Max(D3.Dot(p, gp), 1e-20)) - (f[4] * p.X + f[5] * p.Y + f[6] * p.Z);
                if (H > 1e-6) p *= 1 / H;
            }
            if ((x - centre).Length > escape) return (x, p, t, crossings, true);
        }
        return (x, p, t, crossings, false);
    }

    // ── sampling the state on the CPU ───────────────────────────────────────────────────────
    /// <summary>Trilinear value of variable v at world x, on the finest grid that holds x three nodes inside its faces
    /// (false outside every grid's interior).</summary>
    bool Interp(int v, D3 x, out double val)
    {
        val = 0;
        var grids = _gs!.Grids;
        for (var gi = grids.Count - 1; gi >= 0; gi--)
        {
            var g = grids[gi]; int n = g.N;
            var (qi, qj, qk) = g.Index(x);
            if (qi < 3 || qj < 3 || qk < 3 || qi > n - 4 || qj > n - 4 || qk > n - 4) continue;
            int i = (int)qi, j = (int)qj, k = (int)qk; double tx = qi - i, ty = qj - j, tz = qk - k;
            float* f = g.u + (long)v * g.N3;
            double L(int a, int b, int c) => f[((k + c) * n + j + b) * n + i + a];
            val = ((L(0, 0, 0) * (1 - tx) + L(1, 0, 0) * tx) * (1 - ty) + (L(0, 1, 0) * (1 - tx) + L(1, 1, 0) * tx) * ty) * (1 - tz)
                + ((L(0, 0, 1) * (1 - tx) + L(1, 0, 1) * tx) * (1 - ty) + (L(0, 1, 1) * (1 - tx) + L(1, 1, 1) * tx) * ty) * tz;
            return true;
        }
        return false;
    }

    /// <summary>Cubic values of several variables at world x on the finest grid holding it (false outside).</summary>
    bool Cubic(D3 x, ReadOnlySpan<int> vars, Span<double> vals)
    {
        var grids = _gs!.Grids;
        Span<double> wx = stackalloc double[4], wy = stackalloc double[4], wz = stackalloc double[4];
        static void W(double t, Span<double> w) { w[0] = -t * (t - 1) * (t - 2) / 6; w[1] = (t + 1) * (t - 1) * (t - 2) / 2; w[2] = -(t + 1) * t * (t - 2) / 2; w[3] = (t + 1) * t * (t - 1) / 6; }
        for (var gi = grids.Count - 1; gi >= 0; gi--)
        {
            var g = grids[gi]; int n = g.N;
            var (qi, qj, qk) = g.Index(x);
            if (qi < 3 || qj < 3 || qk < 3 || qi > n - 4 || qj > n - 4 || qk > n - 4) continue;
            int i = (int)qi, j = (int)qj, k = (int)qk; W(qi - i, wx); W(qj - j, wy); W(qk - k, wz);
            for (var q = 0; q < vars.Length; q++)
            {
                float* f = g.u + (long)vars[q] * g.N3; double acc = 0;
                for (var c = 0; c < 4; c++) for (var b = 0; b < 4; b++)
                {
                    var row = ((k - 1 + c) * n + j - 1 + b) * n + i - 1; var wcb = wz[c] * wy[b];
                    acc += wcb * (wx[0] * f[row] + wx[1] * f[row + 1] + wx[2] * f[row + 2] + wx[3] * f[row + 3]);
                }
                vals[q] = acc;
            }
            return true;
        }
        return false;
    }

    static readonly int[] SliceVars = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13];
    /// <summary>The slice at x for the horizon finder: γ_ij and K_ij (null outside the grids).</summary>
    double[]? Slice(D3 x)
    {
        Span<double> v = stackalloc double[14];
        if (!Cubic(x, SliceVars, v)) return null;
        var chi = Math.Max(v[0], 1e-8); var r = new double[12];
        for (var q = 0; q < 6; q++) { r[q] = v[1 + q] / chi; r[6 + q] = (v[8 + q] + v[1 + q] * v[7] / 3) / chi; }
        return r;
    }

    /// <summary>Find every unmerged hole's apparent horizon (starting from the last one found).</summary>
    void FindHorizons(double time, bool always = false)
    {
        _hzTick++;
        // every fourth time, unless a remnant is settling or two holes are close (when mergers are being looked for)
        var busy = _b.Any(b => b.Kind == Kind.Hole && b.MergedInto < 0 && (b.MergedAt >= 0 && time - b.MergedAt < 60 * b.M || _b.Any(o => o != b && o.Kind == Kind.Hole && o.MergedInto < 0 && (o.X - b.X).Length < 3 * (o.M + b.M))));
        if (!always && !busy && _hzTick % 4 != 1) return;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < _b.Length; i++)
        {
            var b = _b[i];
            if (b.Kind != Kind.Hole || b.MergedInto >= 0) { _hz[i] = null; continue; }
            // a hole whose horizon keeps not being found (too few cells across it) is looked at less often
            if (!always && b.HorizonMisses >= 3 && _hzTick % 12 != 1) continue;
            var sp = (_gs!.Finest(b.X) ?? _gs.Grids[0]).Spacing(b.X);
            Horizon? h = null;
            if (_hz[i] is { } last) h = HorizonFinder.Find(Slice, b.X, last.MeanRadius, b.Ez, sp, 1e-5, last, 200);
            foreach (var guess in new[] { 1.2, .65, 1.8 }) h ??= HorizonFinder.Find(Slice, b.X, guess * b.M, b.Ez, sp, 1e-5, null, 300);
            _hz[i] = h; b.HorizonMisses = h is null ? b.HorizonMisses + 1 : 0;
            if (Debug) Console.Error.WriteLine(h is null ? $"[dbg] T={time:0.00} {b.Src.Name}: no horizon found" : $"[dbg] T={time:0.00} {b.Src.Name}: horizon mass {h.Mass:0.0000}, mean radius {h.MeanRadius:0.000}, pole/equator {h.PolarToEquator:0.000}");
            if (h is null || b.MergedAt < 0) continue;
            // a remnant: its mass is its horizon's (with the fit's spin until the horizon has settled, 40 M on)
            var settled = time - b.MergedAt > 40 * b.M;
            if (settled && !b.SettledSaid) { b.SettledSaid = true; Events.Add($"{b.Src.Name} has settled by film time {time / LightSpeed:0.###} s: mass ≈ {h.Mass:0.###}, spin ≈ {h.Spin:0.##} (from its horizon)."); }
            var chi = settled ? h.Spin : b.FitSpin;
            b.M = Math.Sqrt(h.Area / (8 * Math.PI * (1 + Math.Sqrt(1 - chi * chi)))); b.Spin = Math.Min(chi, .998);
        }
        _hzMs += sw.Elapsed.TotalMilliseconds;
    }
    int _hzTick; double _hzMs;

    /// <summary>Lapse, shift and inverse spatial metric at x; outside the grid, isotropic Schwarzschild of the total mass.</summary>
    void Metric(D3 x, out double alpha, out D3 beta, double[] gu)
    {
        if (!Interp(17, x, out alpha))
        {
            var r = Math.Max((x - Map.Center).Length, 1e-6); var m = TotalMass / (2 * r);
            alpha = (1 - m) / (1 + m); beta = default; var ps4 = Math.Pow(1 + m, 4);
            gu[0] = gu[3] = gu[5] = 1 / ps4; gu[1] = gu[2] = gu[4] = 0; return;
        }
        Interp(18, x, out var bx); Interp(19, x, out var by); Interp(20, x, out var bz); beta = new(bx, by, bz);
        Interp(0, x, out var chi); chi = Math.Max(chi, 1e-6);
        Span<double> g = stackalloc double[6];
        for (var q = 0; q < 6; q++) { Interp(1 + q, x, out var v); g[q] = v; }
        double c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
        var det = g[0] * c0 + g[1] * c1 + g[2] * c2; var id = chi / det;
        gu[0] = c0 * id; gu[1] = c1 * id; gu[2] = c2 * id; gu[3] = (g[0] * g[5] - g[2] * g[2]) * id; gu[4] = (g[1] * g[2] - g[0] * g[4]) * id; gu[5] = (g[0] * g[3] - g[1] * g[1]) * id;
    }

    static double Contract(double[] gu, D3 a, D3 b) =>
        gu[0] * a.X * b.X + gu[3] * a.Y * b.Y + gu[5] * a.Z * b.Z + gu[1] * (a.X * b.Y + a.Y * b.X) + gu[2] * (a.X * b.Z + a.Z * b.X) + gu[4] * (a.Y * b.Z + a.Z * b.Y);
    static D3 Raise(double[] gu, D3 a) => new(gu[0] * a.X + gu[1] * a.Y + gu[2] * a.Z, gu[1] * a.X + gu[3] * a.Y + gu[4] * a.Z, gu[2] * a.X + gu[4] * a.Y + gu[5] * a.Z);

    void InitTest(B b)
    {
        var gu = new double[6];
        Metric(b.X, out var al, out var be, gu);
        // coordinate velocity dx/dt = α γ^ij u_j / W − β^i: invert for u_j with γ_ij from the inverse
        var gl = Inv(gu);
        var w = (b.V + be) * (1 / Math.Max(al, 1e-6));      // = γ^ij u_j / W
        var w2 = Contract(gl, w, w);
        if (w2 >= .99) { w = w * Math.Sqrt(.99 / w2); w2 = .99; }
        var W = 1 / Math.Sqrt(1 - w2);
        b.Ul = Lower(gl, w) * W;
    }
    static double[] Inv(double[] g)
    {
        double c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
        var id = 1 / (g[0] * c0 + g[1] * c1 + g[2] * c2);
        return [c0 * id, c1 * id, c2 * id, (g[0] * g[5] - g[2] * g[2]) * id, (g[1] * g[2] - g[0] * g[4]) * id, (g[0] * g[3] - g[1] * g[1]) * id];
    }
    static D3 Lower(double[] g, D3 a) => Raise(g, a);

    /// <summary>A test body's Hamiltonian equations H = α√(1 + γ^ij u_i u_j) − β^i u_i, with thrust.</summary>
    (D3 dx, D3 du, double dtau) TestRHS(D3 x, D3 ul, D3 thrust)
    {
        var gu = new double[6];
        Metric(x, out var al, out var be, gu);
        var W = Math.Sqrt(1 + Contract(gu, ul, ul));
        var dx = Raise(gu, ul) * (al / W) - be;
        var e = .5 * (_gs!.Finest(x) ?? _gs.Grids[0]).Spacing(x);
        var du = default(D3);
        var gp = new double[6]; var gm = new double[6];
        for (var a = 0; a < 3; a++)
        {
            var o = D3.Axis(a) * e;
            Metric(x + o, out var ap, out var bp, gp);
            Metric(x - o, out var am, out var bm, gm);
            var dal = (ap - am) / (2 * e); var dbe = (bp - bm) * (1 / (2 * e));
            var dg = (Contract(gp, ul, ul) - Contract(gm, ul, ul)) / (2 * e);
            var comp = -W * dal + D3.Dot(ul, dbe) - al / (2 * W) * dg;
            du += D3.Axis(a) * comp;
        }
        // thrust: a proper acceleration of magnitude |A| in its direction, lowered with the spatial metric
        if (thrust.Length > 0)
        {
            var gl = Inv(gu); var al2 = Contract(gl, thrust, thrust);
            var aLow = Lower(gl, thrust) * (thrust.Length / Math.Sqrt(Math.Max(al2, 1e-30)));
            du += aLow * (al / W);
        }
        return (dx, du, al / W);
    }

    // ── wormholes ───────────────────────────────────────────────────────────────────────────
    /// <summary>A body whose centre has gone inside a mouth's sphere is, from then on, tracked where it comes out.</summary>
    void Cross(B b, int m, double time)
    {
        var at = _atlas!; var mc = at.Mouths[m]; var w = _w[mc.Wormhole];
        var J = new double[9]; at.Jacobian(m, b.X, J);
        D3 Push(D3 v) => new(J[0] * v.X + J[1] * v.Y + J[2] * v.Z, J[3] * v.X + J[4] * v.Y + J[5] * v.Z, J[6] * v.X + J[7] * v.Y + J[8] * v.Z);
        if (b.Kind == Kind.Test)
        {
            // a covector goes the other way: u′ = J⁻ᵀ u, and J⁻¹ = Jᵀ/Ω² (J is Ω times a reflection)
            var om = mc.A * mc.A / Math.Max(D3.Dot(b.X - mc.C, b.X - mc.C), 1e-300);
            b.Ul = Push(b.Ul) * (1 / (om * om));
        }
        b.V = Push(b.V); b.Ez = Push(b.Ez).Normalized; b.X = at.Map(m, b.X);
        var i = Array.IndexOf(_b, b); if (i >= 0 && _hz is not null) _hz[i] = null;
        b.Crossings++;
        if (w.Fate == -1 || w.Pinched || w.HorizonSaid[0] || w.HorizonSaid[1])
            Events.Add($"{b.Src.Name} entered {w.Src.Name}'s collapsing throat at mouth {(mc.Side == 0 ? "A" : "B")} at film time {time / LightSpeed:0.###} s: it is caught inside and does not come out.");
        else
            Events.Add($"{b.Src.Name} went through {w.Src.Name} (in at mouth {(mc.Side == 0 ? "A" : "B")}, out at mouth {(mc.Side == 0 ? "B" : "A")}) at film time {time / LightSpeed:0.###} s.");
    }

    bool _dbgBad; static readonly double DebugFrom = double.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_DEBUG_FROM"), System.Globalization.CultureInfo.InvariantCulture, out var df) ? df : 1e30;
    static readonly int[] ThroatVars = [0, 1, 2, 3, 4, 5, 6, 17];
    /// <summary>The areal radius √(area/4π) of the coordinate sphere of radius rho about c, and the mean lapse on it
    /// (−1 where the grids do not reach, NaN where the fields are no longer finite). The area element of a surface with unit coordinate normal n is
    /// χ⁻¹ √(γ̃^ij n_i n_j) times the flat one.</summary>
    (double Radius, double Lapse) SphereRadius(D3 c, double rho)
    {
        const int NT = 12, NP = 24; double area = 0, la = 0; Span<double> v = stackalloc double[8];
        for (var i = 0; i < NT; i++) for (var j = 0; j < NP; j++)
        {
            double ct = -1 + (i + .5) * 2 / NT, st = Math.Sqrt(1 - ct * ct), ph = 2 * Math.PI * (j + .5) / NP;
            var n = new D3(st * Math.Cos(ph), st * Math.Sin(ph), ct);
            if (!Cubic(c + n * rho, ThroatVars, v)) return (-1, -1);                 // off the grids
            if (!double.IsFinite(v[0] + v[1] + v[4] + v[6] + v[7])) return (double.NaN, double.NaN);
            double xx = v[1], xy = v[2], xz = v[3], yy = v[4], yz = v[5], zz = v[6];
            double ixx = yy * zz - yz * yz, ixy = xz * yz - xy * zz, ixz = xy * yz - xz * yy, iyy = xx * zz - xz * xz, iyz = xy * xz - xx * yz, izz = xx * yy - xy * xy;
            var det = xx * ixx + xy * ixy + xz * ixz;
            var q = (ixx * n.X * n.X + iyy * n.Y * n.Y + izz * n.Z * n.Z + 2 * (ixy * n.X * n.Y + ixz * n.X * n.Z + iyz * n.Y * n.Z)) / Math.Max(det, 1e-12);
            var dA = Math.Sqrt(Math.Max(q, 0)) / Math.Max(v[0], 1e-8);
            area += dA; la += v[7] * dA;
        }
        return (rho * Math.Sqrt(area / (NT * NP)), la / Math.Max(area, 1e-300));
    }

    /// <summary>
    /// The mean expansions of the outgoing and ingoing light rays leaving the coordinate sphere of radius rho about c
    /// at right angles: θ± = ±(2/R) dR/dl − (K − K_ij s^i s^j), R the areal radius, l proper distance along the
    /// normal s. Both negative: trapped (inside a black hole). Both positive: anti-trapped (inflating). NaN off the grids.
    /// </summary>
    internal (double Out, double In, double Radius) SphereExpansion(D3 c, double rho)
    {
        const int NT = 10, NP = 20; double kap = 0, dl = 0, w = 0;
        for (var i = 0; i < NT; i++) for (var j = 0; j < NP; j++)
        {
            double ct = -1 + (i + .5) * 2 / NT, st = Math.Sqrt(1 - ct * ct), ph = 2 * Math.PI * (j + .5) / NP;
            var n = new D3(st * Math.Cos(ph), st * Math.Sin(ph), ct);
            if (Slice(c + n * rho) is not { } q || !double.IsFinite(q[0] + q[6])) return (double.NaN, double.NaN, double.NaN);
            var gu = Inv([q[0], q[1], q[2], q[3], q[4], q[5]]);
            var su = Raise(gu, n); var nn = D3.Dot(su, n); su = su * (1 / Math.Sqrt(nn));       // unit normal, index up
            double K = gu[0] * q[6] + gu[3] * q[9] + gu[5] * q[11] + 2 * (gu[1] * q[7] + gu[2] * q[8] + gu[4] * q[10]);
            double Kss = q[6] * su.X * su.X + q[9] * su.Y * su.Y + q[11] * su.Z * su.Z + 2 * (q[7] * su.X * su.Y + q[8] * su.X * su.Z + q[10] * su.Y * su.Z);
            kap += K - Kss; dl += 1 / Math.Sqrt(nn); w++;
        }
        var e = .02 * rho; double rp = SphereRadius(c, rho + e).Radius, rm = SphereRadius(c, rho - e).Radius, r0 = SphereRadius(c, rho).Radius;
        if (!(rp > 0 && rm > 0 && r0 > 0)) return (double.NaN, double.NaN, double.NaN);
        var grow = 2 * (rp - rm) / (2 * e * (dl / w)) / r0;
        return (grow - kap / w, -grow - kap / w, r0);
    }

    /// <summary>A throat's radius: the smallest areal radius among the coordinate spheres about each mouth from the
    /// join sphere out to 1.4 a (the two sides of the throat), the lapse there, and where: the side (0: about mouth A)
    /// and the sphere's coordinate radius.</summary>
    internal (double Radius, double Lapse, double Rho, int Side) ThroatRadius(int wormhole)
    {
        const int NR = 9; Span<double> r = stackalloc double[2 * NR], al = stackalloc double[2 * NR]; var best = 0;
        var a0 = _atlas!.Mouths[2 * wormhole].A; double Rho(int i) => a0 * (1 + .4 * (i % NR) / (NR - 1.0));
        for (var i = 0; i < 2 * NR; i++)
        {
            (r[i], al[i]) = SphereRadius(_atlas.Mouths[2 * wormhole + i / NR].C, Rho(i));
            if (double.IsNaN(r[i]) || r[i] < 0) return (r[i], r[i], 0, 0);
            if (r[i] < r[best]) best = i;
        }
        int q = best % NR, side = best / NR;
        if (q == 0 || q == NR - 1) return (r[best], al[best], Rho(best), side);
        // the parabola through the smallest and its neighbours
        double a = r[best - 1], b = r[best], c = r[best + 1], den = a - 2 * b + c, t = den > 1e-14 ? .5 * (a - c) / den : 0;
        return (b - .25 * (a - c) * t, al[best] + .5 * t * (al[best + 1] - al[best - 1]), a0 * (1 + .4 * (q + t) / (NR - 1.0)), side);
    }

    /// <summary>False when the fields at a throat are no longer finite.</summary>
    /// <summary>Cut the join of each wormhole whose throat is trapped with a horizon round both mouths (see Atlas.Severed).</summary>
    void Sever(double time)
    {
        var at = _atlas!; var gs = _gs!; var any = false;
        for (var wi = 0; wi < _w.Length; wi++)
        {
            var w = _w[wi];
            if (at.Severed[wi] || NoSever) continue;
            if (!(_severAt >= 0 && time >= _severAt) && (!(w.Fate == -1 || w.Pinched) || !w.HorizonSaid[0] || !w.HorizonSaid[1])) continue;
            at.Closing[wi] = true; any = true;
        }
        if (!any) return;
        gs.SetAtlas(at);
        var bt = gs.M.Begin(); gs.Sync(bt, g => g.U); bt.Commit();
        gs.PatchHeld();
        for (var wi = 0; wi < _w.Length; wi++)
        {
            if (!at.Closing[wi]) continue;
            at.Closing[wi] = false; at.Severed[wi] = true; _w[wi].SeveredT = time;
            Events.Add($"{_w[wi].Src.Name} closed at film time {time / LightSpeed:0.###} s: each mouth is a black hole from here on, and the two sides no longer meet.");
        }
        at.Bulges.RemoveAll(b => at.IsSevered(b.Mouth));
        gs.SetAtlas(at);
        bt = gs.M.Begin(); gs.Sync(bt, g => g.U); bt.Commit();
    }
    double _severAt = -1;

    /// <summary>Bodies that end inside the black hole a closed wormhole's mouth has become.</summary>
    void Remnants(double time)
    {
        var at = _atlas!;
        foreach (var b in _b.Where(b => !b.FellIn && b.MergedInto < 0 && !(b.Kind != Kind.Hole && b.Swallowed)))
            for (var m = 0; m < at.Mouths.Count; m++)
            {
                if (!at.IsSevered(m)) continue;
                var mc = at.Mouths[m]; var w = _w[mc.Wormhole]; var rh = w.Hz[mc.Side]?.MeanRadius ?? 1.2 * mc.A;
                if ((b.X - mc.C).Length > .8 * rh) continue;
                b.FellIn = true; b.FellAt = time; if (b.Kind == Kind.Test) b.Swallowed = true;
                Events.Add($"{b.Src.Name} fell into the black hole left at mouth {(mc.Side == 0 ? "A" : "B")} of {w.Src.Name} at film time {time / LightSpeed:0.###} s.");
            }
    }
    static readonly bool NoSever = Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOSEVER") == "1";

    bool MeasureThroats(double time, int tick)
    {
        var at = _atlas!;
        for (var wi = 0; wi < _w.Length; wi++)
        {
            var w = _w[wi]; if (at.Severed[wi]) continue; var (r, al, rhoMin, sideMin) = ThroatRadius(wi);
            if (double.IsNaN(r)) return false;
            double eo = double.NaN, ei = double.NaN;
            if (r > 0 && tick % 4 == 1) { (eo, ei, _) = SphereExpansion(at.Mouths[2 * wi + sideMin].C, rhoMin); if (sideMin == 1) (eo, ei) = (ei, eo); }
            Throats[wi].Add(new ThroatSample(time, r, al, at.Mouths[2 * wi].C, at.Mouths[2 * wi + 1].C, eo, ei));
            if (!double.IsNaN(eo) && Math.Abs(r / w.B - 1) > .03)
            {
                // three samples running, so that a passing disturbance is not called a fate
                w.TrappedRun = eo < -.02 / w.B && ei < -.02 / w.B ? w.TrappedRun + 1 : 0;
                w.InflatingRun = eo > .02 / w.B && ei > .02 / w.B ? w.InflatingRun + 1 : 0;
                if (w.TrappedRun == 3 && w.Fate == 0)
                {
                    w.Fate = -1; if (w.ClosedT < 0) w.ClosedT = time;
                    Events.Add($"{w.Src.Name}'s throat became trapped at film time {time / LightSpeed:0.###} s (radius {r:0.###}): it is collapsing into a black hole, and nothing that enters from here on comes out.");
                }
                if (w.InflatingRun == 3 && w.Fate == 0) { w.Fate = 1; Events.Add($"{w.Src.Name}'s throat began to inflate at film time {time / LightSpeed:0.###} s (radius {r:0.###})."); }
            }
            if (Debug && (tick % 32 == 0 || time > DebugFrom) && !_dbgBad)
            {
                // on each mouth's finest grid, among evolved nodes: the extremes of each kind of variable and where
                for (var side = 0; side < 2; side++)
                {
                    var mcA = at.Mouths[2 * wi + side]; var g = _gs!.Holding(mcA.C, 1.05 * mcA.A)!; int n = g.N; long N = g.N3; var u = g.u;
                    string[] names = ["χ", "γ̃", "K", "Ã", "Γ̃", "α", "β", "φ", "Π"]; int[] first = [0, 1, 7, 8, 14, 17, 18, 30, 31], count = [1, 6, 1, 6, 3, 1, 3, 1, 1];
                    var ext = new double[9]; var rho = new double[9]; var bad = new int[9]; double cmin = 9, rc = 0, rb = -1;
                    for (var k = 3; k < n - 3; k++) for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
                    {
                        var x = g.Node(i, j, k); var r0 = (x - mcA.C).Length; if (r0 < mcA.AIn - mcA.Depth) continue;
                        long p = ((long)k * n + j) * n + i;
                        for (var q = 0; q < 9; q++) for (var c = 0; c < count[q]; c++)
                        {
                            var v = u[(first[q] + c) * N + p];
                            if (!float.IsFinite(v)) { bad[q]++; if (rb < 0 || r0 < rb) rb = r0; continue; }
                            if (q == 1 && c is 0 or 3 or 5) v -= 1;
                            if (Math.Abs(v) > Math.Abs(ext[q])) { ext[q] = v; rho[q] = r0; }
                        }
                        if (u[p] < cmin) { cmin = u[p]; rc = r0; }
                    }
                    _dbgBad |= bad.Sum() > 0;
                    var holes = string.Join(" ", _b.Where(b => b.Kind == Kind.Hole).Select(b => $"hole ρ={(b.X - mcA.C).Length:0.00}"));
                    Console.Error.WriteLine($"[dbg] T={time:0.00} {(side == 0 ? "A" : "B")} L{g.Box.Level} {n}³ r={r:0.000} α={al:0.000} {holes} | min χ {cmin:0.00000}@{rc:0.00} | " + string.Join(" ", Enumerable.Range(1, 8).Where(q => q != 5 && q != 7).Select(q => $"{names[q]} {ext[q]:0.00}@{rho[q]:0.00}")) + (bad.Sum() > 0 ? $" | BAD (nearest ρ={rb:0.00}) " + string.Join(" ", Enumerable.Range(0, 9).Where(q => bad[q] > 0).Select(q => $"{names[q]}:{bad[q]}")) : ""));
                }
            }
            if (Debug && tick is 4 or 16 or 32 or 64 && Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_PROFILE") == "1")
            {
                // by distance from mouth A: the largest |Ã| and |γ̃ − δ| on each level (nodes not covered by a finer grid)
                var mcA = at.Mouths[2 * wi];
                for (var gi = _gs!.Grids.Count - 1; gi >= 1; gi--)
                {
                    var g = _gs.Grids[gi]; if (!g.Box.Holds(mcA.C)) continue;
                    int n = g.N; long N = g.N3; var u = g.u; var A = new double[40]; var G = new double[40]; var P = new double[40];
                    for (var k = 3; k < n - 3; k++) for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
                    {
                        var x = g.Node(i, j, k); var r0 = (x - mcA.C).Length; if (r0 < mcA.AIn || _gs.Covered(gi, x)) continue;
                        var bin = (int)(r0 / .125); if (bin >= 40) continue; long p = ((long)k * n + j) * n + i;
                        for (var c = 0; c < 6; c++) { A[bin] = Math.Max(A[bin], Math.Abs(u[(8 + c) * N + p])); G[bin] = Math.Max(G[bin], Math.Abs(u[(1 + c) * N + p] - (c is 0 or 3 or 5 ? 1 : 0))); }
                        P[bin] = Math.Max(P[bin], Math.Abs(u[31 * N + p]));
                    }
                    Console.Error.WriteLine($"[prof] T={time:0.00} level {g.Box.Level} (h {g.Box.H}) |Ã| by ρ/0.125 from bin 6: " + string.Join(" ", Enumerable.Range(6, 34).Select(b => A[b] == 0 ? "-" : (1000 * A[b]).ToString("0"))) + "  ×1e-3");
                    Console.Error.WriteLine($"[prof] T={time:0.00} level {g.Box.Level} |Π|: " + string.Join(" ", Enumerable.Range(6, 34).Select(b => P[b] == 0 ? "-" : (1000 * P[b]).ToString("0"))) + "  ×1e-3");
                }
            }
            if (Debug && tick % 24 == 0 && Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_SPHERES") == "1")
            {
                var mcA = at.Mouths[2 * wi];
                Console.Error.WriteLine($"[sph] T={time:0.00} areal radius (lapse) at ρ: " + string.Join("  ", new[] { .8, .9, 1, 1.1, 1.2, 1.35, 1.5, 1.75, 2, 2.5, 3, 4 }.Select(q => { var (ar, la) = SphereRadius(mcA.C, q * mcA.A); return $"{q}: {ar:0.00} ({la:0.00})"; })));
                Console.Error.WriteLine($"[sph] T={time:0.00} expansions out/in at ρ: " + string.Join("  ", new[] { .8, .9, 1, 1.1, 1.2, 1.35, 1.5, 1.75, 2, 2.5, 3, 4 }.Select(q => { var (o, i, _) = SphereExpansion(mcA.C, q * mcA.A); return $"{q}: {o:+0.00;-0.00}/{i:+0.00;-0.00}"; })));
            }
            if (r < 0) continue;
            var when = $"film time {time / LightSpeed:0.###} s";
            if (!w.HalfSaid && r < .5 * w.B) { w.HalfSaid = true; Events.Add($"{w.Src.Name}'s throat has narrowed to half its starting radius by {when}."); }
            if (!w.DoubleSaid && r > 2 * w.B) { w.DoubleSaid = true; Events.Add($"{w.Src.Name}'s throat has grown to twice its starting radius by {when}."); }
            if (!w.Pinched && (r < .05 * w.B || al < .05))
            {
                w.Pinched = true; if (w.ClosedT < 0) w.ClosedT = time;
                Events.Add($"{w.Src.Name} pinched off at {when} (throat radius {r:0.###}, lapse there {al:0.###}).");
            }
            // horizons around the mouths, once the throat has left its starting radius
            if (tick % 8 != 0 || (Math.Abs(r / w.B - 1) < .1 && al > .6)) continue;
            for (var side = 0; side < 2; side++)
            {
                var mc = at.Mouths[2 * wi + side]; var sp = (_gs!.Finest(mc.C) ?? _gs.Grids[0]).Box.H;
                Horizon? h = null;
                if (w.Hz[side] is { } last) h = HorizonFinder.Find(Slice, mc.C, last.MeanRadius, mc.Ez, sp, 1e-5, last, 200);
                foreach (var guess in new[] { 1.5, 1.15, 2.2 }) h ??= HorizonFinder.Find(Slice, mc.C, guess * mc.A, mc.Ez, sp, 1e-5, null, 300);
                // a throat at rest is itself a surface of zero expansion: a horizon is one that has left it (larger, and further out)
                if (h is not null && Debug) Console.Error.WriteLine($"[dbg] T={time:0.00} mouth {(side == 0 ? "A" : "B")}: zero-expansion surface at ρ = {h.MeanRadius:0.000} (smallest sphere at {rhoMin:0.000}), areal radius {Math.Sqrt(h.Area / (4 * Math.PI)):0.000} (throat {r:0.000})");
                if (h is not null && !(Math.Sqrt(h.Area / (4 * Math.PI)) > 1.03 * r && h.MeanRadius > (side == sideMin ? rhoMin : mc.A) + 2 * sp)) h = null;
                w.Hz[side] = h;
                if (h is null || w.HorizonSaid[side]) continue;
                w.HorizonSaid[side] = true; if (w.ClosedT < 0) w.ClosedT = time;
                Events.Add($"A horizon formed around mouth {(side == 0 ? "A" : "B")} of {w.Src.Name} at {when} (mass ≈ {h.Mass:0.###}): nothing crosses it from this side any more.");
            }
        }
        return true;
    }
    /// <summary>The horizons around a wormhole's mouths, where found (null: none).</summary>
    internal Horizon? MouthHorizon(int wormhole, int side) => _w[wormhole].Hz[side];

    // ── tracking between GPU batches ────────────────────────────────────────────────────────
    bool Track(double dtSync, double time, bool stats)
    {
        var g0 = _gs!.Grids[0]; var u = g0.u; int n = g0.N, N = g0.N3;
        // punctures move with the shift: dx/dt = −β
        foreach (var b in _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0))
        {
            if (!Interp(18, b.X, out var bx)) continue;
            Interp(19, b.X, out var by); Interp(20, b.X, out var bz);
            if (!double.IsFinite(bx + by + bz)) { if (Debug) Console.Error.WriteLine($"[dbg] T={time:0.00} the shift at {b.Src.Name} ({b.X.X:0.00}, {b.X.Y:0.00}, {b.X.Z:0.00}) is not finite"); return false; }
            var v = new D3(-bx, -by, -bz);
            b.X += v * dtSync; b.V = v;
            if (_atlas?.InsideA(b.X) is int through and >= 0) Cross(b, through, time);
            if (Debug && (int)(time / 5) != (int)((time - dtSync) / 5))
            {
                Interp(17, b.X, out var al); Interp(0, b.X, out var chi); Interp(7, b.X, out var Kc); Interp(17, b.X + new D3(1.5 * b.M, 0, 0), out var a15); Interp(14, b.X + new D3(1.5 * b.M, 0, 0), out var g15); Interp(18, b.X + new D3(1.5 * b.M, 0, 0), out var b15);
                if (b == _b.First(x => x.Kind == Kind.Hole))
                {
                    var mins = new List<string>();
                    for (var k = 4; k < n - 4; k++) for (var j = 4; j < n - 4; j++) for (var i = 4; i < n - 4; i++)
                    {
                        if (Math.Abs(Map.X[i]) > 8 || Math.Abs(Map.X[j]) > 8 || Math.Abs(Map.X[k]) > 2) continue;
                        var p = (k * n + j) * n + i; var c0 = u[p];
                        if (c0 > .2) continue;
                        if (c0 <= u[p + 1] && c0 <= u[p - 1] && c0 <= u[p + n] && c0 <= u[p - n] && c0 <= u[p + n * n] && c0 <= u[p - n * n])
                            mins.Add($"({Map.Center.X + Map.X[i]:0.00},{Map.Center.Y + Map.X[j]:0.00},{Map.Center.Z + Map.X[k]:0.00}) χ={c0:0.000} α={u[17L * N + p]:0.00}");
                    }
                    Console.Error.WriteLine("[dbg]   χ minima: " + string.Join("  ", mins));
                }
                Console.Error.WriteLine($"[dbg]   K={Kc:0.0000} at 1.5M: α={a15:0.000} Γx={g15:0.0000} βx={b15:0.0000}");
                // where is χ smallest (the true puncture) near the tracked point?
                double cmin = 9; D3 pm = b.X;
                for (var dz = -6; dz <= 6; dz++) for (var dy = -6; dy <= 6; dy++) for (var dx = -6; dx <= 6; dx++)
                {
                    var x = b.X + new D3(dx, dy, dz) * (.1 * b.M);
                    if (Interp(0, x, out var cc) && cc < cmin) { cmin = cc; pm = x; }
                }
                Console.Error.WriteLine($"[dbg] T={time:0.0} {b.Src.Name} tracked ({b.X.X:0.000},{b.X.Y:0.000}) |β|={v.Length:0.0000} α={al:0.000} χ={chi:0.0000}  χmin {cmin:0.0000} at ({pm.X:0.000},{pm.Y:0.000})");
            }
        }
        // mergers: a common horizon forms when the lapse between two holes collapses
        var hs = _b.Where(b => b.Kind == Kind.Hole && b.MergedInto < 0).ToList();
        for (var i = 0; i < hs.Count; i++) for (var j = i + 1; j < hs.Count; j++)
        {
            var A = hs[i]; var Bh = hs[j];
            if (A.MergedInto >= 0 || Bh.MergedInto >= 0) continue;
            var d = (A.X - Bh.X).Length;
            if (d > 2.5 * (A.M + Bh.M)) continue;
            // Merged: one horizon around both. Where horizons cannot be measured (a hole with too few cells across it),
            // or the punctures have all but met, the old rule stands in: the lapse between them has collapsed.
            var mid = (A.X * A.M + Bh.X * Bh.M) * (1 / (A.M + Bh.M));
            Horizon? common = null;
            var measurable = _hz[Array.IndexOf(_b, A)] is not null && _hz[Array.IndexOf(_b, Bh)] is not null && d > .3 * (A.M + Bh.M);
            if (measurable)
            {
                if (!stats) continue;
                var ax = D3.Cross(A.X - mid, A.V - Bh.V);
                common = HorizonFinder.Find(Slice, mid, 1.3 * (A.M + Bh.M), ax.Length > 1e-9 ? ax.Normalized : A.Ez, (_gs.Finest(mid) ?? g0).Spacing(mid), 1e-5, null, 300);
                if (common is null) continue;
            }
            else if (!Interp(17, mid, out var amid) || amid > .3) continue;
            var (big, small) = A.M >= Bh.M ? (A, Bh) : (Bh, A);
            var Mt = A.M + Bh.M; var nu = A.M * Bh.M / (Mt * Mt);
            var com = (A.X * A.M + Bh.X * Bh.M) * (1 / Mt);
            var L = D3.Cross(A.X - com, A.V) * A.M + D3.Cross(Bh.X - com, Bh.V) * Bh.M;
            var Lz = L.Length > 1e-12 ? L.Normalized : big.Ez;
            var q = small.M / big.M;
            var a1 = big.Spin * D3.Dot(big.Ez, Lz); var a2 = small.Spin * D3.Dot(small.Ez, Lz);
            var at = (a1 + a2 * q * q) / (1 + q * q);
            var af = at + at * nu * (-.1229 * at + .4537 * nu - 2.8904) + nu * (2 * Math.Sqrt(3) - 3.5171 * nu + 2.5763 * nu * nu);
            // that fit is for pairs that spiral in; a pair with less orbital angular momentum (a head-on hit has none)
            // cannot end with more spin than it brought, and radiates less
            var brought = (L.Length + Math.Abs(a1) * big.M * big.M + Math.Abs(a2) * small.M * small.M) / (Mt * Mt);
            var less = Math.Abs(af) > 1e-9 ? Math.Min(1, brought / Math.Abs(af)) : 1;
            af *= less;
            var Erad = Mt * (.0484 * 16 * nu * nu) * less * less;
            big.Spin = Math.Clamp(Math.Abs(af), 0, .998); big.Ez = af >= 0 ? Lz : -Lz; big.FitSpin = big.Spin; big.MergedAt = time;
            var measured = common is not null;
            if (common is not null) { big.M = Math.Sqrt(common.Area / (8 * Math.PI * (1 + Math.Sqrt(1 - big.Spin * big.Spin)))); _hz[Array.IndexOf(_b, big)] = common; }
            else big.M = Mt - Erad;
            big.X = com; small.MergedInto = Array.IndexOf(_b, big); small.Swallowed = true;
            Events.Add(measured
                ? $"{big.Src.Name} and {small.Src.Name} merged at film time {time / LightSpeed:0.###} s: one horizon now surrounds both (mass by its area ≈ {big.M:0.###}, still growing as it settles; spin ≈ {big.Spin:0.##})."
                : $"{big.Src.Name} and {small.Src.Name} merged at film time {time / LightSpeed:0.###} s: one hole of mass ≈ {big.M:0.###} and spin ≈ {big.Spin:0.##} (≈ {Erad:0.###} radiated as gravitational waves).");
        }
        foreach (var b in _b.Where(b => b.MergedInto >= 0)) { var t = _b[b.MergedInto]; b.X = t.X; b.V = t.V; }
        if (stats) FindHorizons(time);
        // stars: their matter's centre of mass, from the tracers
        if (stats && _b.Any(b => b.Kind == Kind.Star && !b.Swallowed)) StarStats(time);
        // test bodies: geodesics of the solved metric (RK4 over the interval, metric at its end)
        foreach (var b in _b.Where(b => b.Kind == Kind.Test && !b.Swallowed))
        {
            var th = b.Src.At(time / LightSpeed).Thrust * (1 / (LightSpeed * LightSpeed));
            var h = dtSync;
            var k1 = TestRHS(b.X, b.Ul, th);
            var k2 = TestRHS(b.X + k1.dx * (h / 2), b.Ul + k1.du * (h / 2), th);
            var k3 = TestRHS(b.X + k2.dx * (h / 2), b.Ul + k2.du * (h / 2), th);
            var k4 = TestRHS(b.X + k3.dx * h, b.Ul + k3.du * h, th);
            var nx = b.X + (k1.dx + k2.dx * 2 + k3.dx * 2 + k4.dx) * (h / 6);
            if (!double.IsFinite(nx.X + nx.Y + nx.Z)) { b.Swallowed = true; continue; }
            b.V = (nx - b.X) * (1 / h);
            b.X = nx; b.Ul += (k1.du + k2.du * 2 + k3.du * 2 + k4.du) * (h / 6);
            b.Tau += (k1.dtau + 2 * k2.dtau + 2 * k3.dtau + k4.dtau) * (h / 6);
            if (_atlas?.InsideA(b.X) is int through and >= 0) Cross(b, through, time);
            // inside a horizon (the lapse has collapsed near a hole): continue on that hole's exact Kerr geodesic
            if (Interp(17, b.X, out var al) && al < .3)
            {
                var hi = -1; var best = double.MaxValue;
                for (var j = 0; j < _b.Length; j++)
                    if (_b[j].Kind == Kind.Hole && _b[j].MergedInto < 0 && (b.X - _b[j].X).Length is var dd && dd < 2.5 * _b[j].M && dd < best) { best = dd; hi = j; }
                if (hi >= 0) EnterHole(b, hi, time);
            }
        }
        // a cheap blow-up check: the middle of every grid
        foreach (var g in _gs.Grids) if (!Interp(0, g.Node(g.N / 2, g.N / 2, g.N / 2) + new D3(.37, .21, .13) * g.Box.H, out var cv) || !double.IsFinite(cv)) { if (Debug) { var c = g.Node(g.N / 2, g.N / 2, g.N / 2); Console.Error.WriteLine($"[dbg] T={time:0.00} not finite at the centre of the level {g.Box.Level} grid ({g.N}³) at ({c.X:0.00}, {c.Y:0.00}, {c.Z:0.00})"); } return false; }
        return true;
    }

    void EnterHole(B b, int hi, double time)
    {
        var H = _b[hi];
        var rel = b.X - H.X; var M = H.M; var a = H.Spin;
        var rPlus = M + Math.Sqrt(Math.Max(M * M - a * a * M * M, 0));
        var rr = Math.Max(rel.Length, 1e-9);
        var x0 = rel * (.97 * rPlus / rr);                       // just inside the Kerr–Schild horizon
        var v0 = (b.V - H.V) * LightSpeed;
        var ez = H.Ez; var ex = Math.Abs(ez.Z) < .9 ? D3.Cross(new D3(0, 0, 1), ez).Normalized : D3.Cross(new D3(1, 0, 0), ez).Normalized;
        var st = new BodyState(M, a, 0, ez, ex, default);
        var hole = new DynamicBody { Id = "__hole", Name = H.Src.Name, Free = false, Path = _ => default, At = _ => st };
        var body = new DynamicBody { Id = b.Src.Id, Name = b.Src.Name, Free = true, X0 = x0, V0 = v0, At = _ => new BodyState(0, 0, .01, new D3(0, 0, 1), new D3(1, 0, 0), default) };
        b.Inside = new Dynamics([hole, body], LightSpeed); b.InsideT0 = time; b.InsideHole = hi; b.Swallowed = true;
        Events.Add($"{b.Src.Name} crossed {H.Src.Name}'s horizon at film time {time / LightSpeed:0.###} s; inside, it follows that hole's exact Kerr geometry.");
    }

    void StarStats(double time)
    {
        var stars = _b.Where(b => b.Kind == Kind.Star && !b.Swallowed).ToList();
        var m = new double[4]; var cx = new double[4]; var cy = new double[4]; var cz = new double[4]; var amin = new double[4];
        Array.Fill(amin, 9);
        var lk = new object();
        // every grid, each node counted where no finer grid covers it (level 0 alone may not resolve a star at all)
        var gs = _gs!; var c0 = Map.Center;
        for (var gi = 0; gi < gs.Grids.Count; gi++)
        {
            var g = gs.Grids[gi]; int n = g.N; long N = g.N3; var u = MetalCompute.Ptr<float>(g.U); var several = gs.Grids.Count > 1; var gIndex = gi;
            Parallel.For(3, n - 3, k =>
            {
                var lm = new double[4]; var lx = new double[4]; var ly = new double[4]; var lz = new double[4]; var la = new double[4]; Array.Fill(la, 9);
                for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
                {
                    var p = ((long)k * n + j) * n + i;
                    if (!(u[21 * N + p] > 0)) continue;
                    D3 x = default; var have = false; double dv = 0;
                    for (var s = 0; s < 4; s++)
                    {
                        double q = u[(26 + s) * N + p];
                        if (q <= 0) continue;
                        if (!have) { x = g.Node(i, j, k); if (several && gs.Covered(gIndex, x)) break; dv = g.Cell(i, j, k); x -= c0; have = true; }
                        var w = q * dv; lm[s] += w; lx[s] += w * x.X; ly[s] += w * x.Y; lz[s] += w * x.Z;
                        if (q > 1e-3 * u[21 * N + p] && q > .5 * u[21 * N + p]) la[s] = Math.Min(la[s], u[17 * N + p]);
                    }
                }
                lock (lk) for (var s = 0; s < 4; s++) { m[s] += lm[s]; cx[s] += lx[s]; cy[s] += ly[s]; cz[s] += lz[s]; amin[s] = Math.Min(amin[s], la[s]); }
            });
        }
        foreach (var b in stars)
        {
            var s = b.Tag; if (s < 0) continue;
            if (m[s] <= 0) { b.Swallowed = true; continue; }
            var c = Map.Center + new D3(cx[s], cy[s], cz[s]) * (1 / m[s]);
            if (b.Tau > 0) b.V = (c - b.X) * (1 / Math.Max(time - b.Tau, 1e-9));
            b.X = c; b.Tau = time;
            // a horizon inside the star itself: the lapse collapses at its centre of mass, away from any hole
            var nearHole = _b.Any(h => h.Kind == Kind.Hole && h.MergedInto < 0 && (h.X - c).Length < 3 * h.M + b.R * .5);
            if (!b.Collapsed && amin[s] < .3 && !nearHole && Interp(17, c, out var ac) && ac < .3) { b.Collapsed = true; Events.Add($"{b.Src.Name} collapsed: a horizon formed inside it at film time {time / LightSpeed:0.###} s."); }
            if (!_rest.ContainsKey(b)) _rest[b] = m[s];
            var initial = b.M0;
            if (b.R > 0 && m[s] < .3 * InitialRest(b))
            {
                b.Swallowed = true;
                var hole = _b.Where(h => h.Kind == Kind.Hole && h.MergedInto < 0).OrderBy(h => (h.X - c).Length).FirstOrDefault();
                if (hole is not null) { hole.M += initial; Events.Add($"{b.Src.Name} fell into {hole.Src.Name} at film time {time / LightSpeed:0.###} s."); }
                else Events.Add($"{b.Src.Name} was torn apart (most of its matter has spread out) by film time {time / LightSpeed:0.###} s.");
            }
        }
    }
    readonly Dictionary<B, double> _rest = [];
    double InitialRest(B b) => _rest.TryGetValue(b, out var v) ? v : double.MaxValue;

    void Record(double time)
    {
        var row = new BodySample[_b.Length];
        for (var i = 0; i < _b.Length; i++)
        {
            var b = _b[i];
            var mass = b.Kind == Kind.Test ? 0 : b.MergedInto >= 0 ? 0 : b.Swallowed && b.Kind == Kind.Star ? 0 : b.M;
            var tau = b.Kind == Kind.Test ? b.Tau / LightSpeed : time / LightSpeed;
            row[i] = new BodySample(b.X, b.V * LightSpeed, mass, tau, b.Swallowed);
        }
        _t.Add(time); _s.Add(row); _c.Add([.. _b.Select(b => b.Crossings)]);
    }
}
