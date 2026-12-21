namespace Mograph.Controls.Preview;

// Motion under gravity, from the field equations. Units are geometric (G = c = 1): lengths are scene units, coordinate
// time T is a length too, and film seconds are T / c where c is the scene's light speed (scene units per second).
//
// Every body is a source: the Kerr metric of its mass and spin in Kerr–Schild form, g = η + f l⊗l, Lorentz-boosted to
// the body's velocity (a boosted Kerr–Schild metric is still an exact vacuum solution, so a lone moving hole is exact),
// and the bodies' fields are superposed. A body that moves freely follows a geodesic of the field of all the others:
//
//     d²xᵏ/dT² = −Γᵏ_αβ uᵅuᵝ + Γ⁰_αβ uᵅuᵝ uᵏ,     u = (1, dx/dT),
//
// which is what the field equations demand of a body small enough not to change the field it moves through (the
// Einstein–Infeld–Hoffmann result: the equations of motion follow from the field equations' own consistency, ∇·T = 0).
// With a thrust the right side gains the projected proper acceleration: aᵏ_⊥ − a⁰_⊥ uᵏ, scaled by −g(u, u).
// The metric's time dependence comes from the sources' motion: ∂_T g_j = −v_j · ∇g_j for each source j.
//
// A body whose centre crosses the event horizon of a hole at least as heavy is swallowed there: its mass and momentum go
// to the hole and its own field switches off; it keeps falling on a geodesic of the field. Without spin it ends at r = 0.
// With spin the singularity is a ring: a body crossing the disc it spans (z = 0, x² + y² < a²) passes to r < 0, where f
// changes sign and gravity repels it (out into the hole's negative-r region); only a body that meets the ring stops.

public readonly record struct D3(double X, double Y, double Z)
{
    public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static D3 operator -(D3 a, D3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static D3 operator -(D3 a) => new(-a.X, -a.Y, -a.Z);
    public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static D3 operator *(double s, D3 a) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(D3 a, D3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static D3 Cross(D3 a, D3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public D3 Normalized => Length > 0 ? this * (1 / Length) : new(0, 0, 1);
    public double this[int i] => i == 0 ? X : i == 1 ? Y : Z;
    public static D3 Axis(int i) => i == 0 ? new(1, 0, 0) : i == 1 ? new(0, 1, 0) : new(0, 0, 1);
    public System.Numerics.Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    public static D3 From(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    // the generated ToString would print Normalized, itself a D3, without end
    public override string ToString() => FormattableString.Invariant($"({X}, {Y}, {Z})");
}

/// <summary>What a body is at one film time: mass, spin a/M, radius, spin axes, and (for free bodies) its thrust.</summary>
public readonly record struct BodyState(double Mass, double Spin, double Radius, D3 Ez, D3 Ex, D3 Thrust);

/// <summary>A hole's accretion disk for the Julia solver to solve as gas: its inner and outer edges on the equator (in the
/// hole's mass) and its peak rest-mass density (solver units).</summary>
public sealed record SolvedDisk(double Inner, double Outer, double Density);

/// <summary>One body for the simulation: free (initial centre and velocity) or following a keyframed path.</summary>
public sealed class DynamicBody
{
    /// <summary>A hole's disk to be solved as gas (the Julia solver's alone), or null.</summary>
    public SolvedDisk? Disk { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Free { get; init; }
    /// <summary>Free bodies: centre and velocity (scene units, scene units per second) at film time 0.</summary>
    public D3 X0 { get; init; }
    public D3 V0 { get; init; }
    /// <summary>Keyframed bodies: the centre at a film time.</summary>
    public Func<double, D3>? Path { get; init; }
    public required Func<double, BodyState> At { get; init; }
}

/// <summary>What a mouth is at one film time: axes (z = spin axis), spin, and the mass it was given.</summary>
public readonly record struct MouthFrame(D3 Ex, D3 Ey, D3 Ez, double Spin, double Mass);

/// <summary>One mouth for the simulation: free (start centre and velocity) or following a keyframed path.</summary>
public sealed class DynamicMouth
{
    public bool Free { get; init; }
    public D3 X0 { get; init; }
    public D3 V0 { get; init; }
    public Func<double, D3>? Path { get; init; }
    public required Func<double, MouthFrame> At { get; init; }
}

/// <summary>One wormhole for the simulation: throat radius B and length L, how much later mouth B's side is than mouth
/// A's at film time 0 (film seconds), and its mouths. A mouth is body "Id/a" or "Id/b" of the simulation.</summary>
public sealed class DynamicWormhole
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public double B { get; init; } = 1;
    public double L { get; init; }
    public double Offset { get; init; }
    /// <summary>Throat radius, length and the offset given, when they are keyed over film time (else the fixed values).</summary>
    public Func<double, double>? BAt { get; init; }
    public Func<double, double>? LAt { get; init; }
    public Func<double, double>? OffsetGivenAt { get; init; }
    public double BOf(double t) => Math.Max(BAt?.Invoke(t) ?? B, 1e-9);
    public double LOf(double t) => Math.Max(LAt?.Invoke(t) ?? L, 0);
    public double OffsetOf(double t) => OffsetGivenAt?.Invoke(t) ?? Offset;
    /// <summary>The collapse's settling, film seconds: the flux masses crossings left on the mouths fade to 0 from the
    /// pinch (From) to flat space (To), carried off by the burst (spec E3). Null: they stay.</summary>
    public (double From, double To)? Settle { get; init; }
    public required DynamicMouth A { get; init; }
    public required DynamicMouth Bm { get; init; }
    public DynamicMouth Mouth(int side) => side == 0 ? A : Bm;
}

/// <summary>A body at a film time: centre, velocity (scene units per second), its mass now, proper time so far. Sheet
/// is 1 normally, or −(j + 1) when it is on the r &lt; 0 side of body j. Absent: it has gone into a wormhole whose far
/// side is later, and has not come out yet. Turn: how going through wormholes has turned it (null: not at all). Carry:
/// every crossing so far composed, translation included, so that Carry⁻¹ takes it back to the chart it started in
/// (null: it has not crossed).</summary>
public readonly record struct BodySample(D3 X, D3 V, double Mass, double ProperTime, bool Swallowed, int Sheet = 1, bool Absent = false, Rigid? Turn = null, Rigid? Carry = null);

/// <summary>A body through a wormhole's mid-throat: which body, wormhole and mouth (0: in at A), the film time, the point
/// on the mid-throat sphere it met, and the wormhole as it was then.</summary>
public readonly record struct Crossing(int Body, int Wormhole, int Side, double Time, D3 At, WormholeState Throat);

public sealed class Dynamics : Relativity.IMotion
{
    public const int Rate = 240;                       // samples per film second
    readonly DynamicBody[] _b;
    readonly double _c;                                 // light speed, scene units per second
    readonly List<BodySample[]> _samples = [];          // [sample][body]
    // integration state, in geometric units
    readonly D3[] _x, _u; readonly double[] _tau, _extra; readonly bool[] _swallowed, _stopped;
    readonly int[] _sheet;                              // per body: 1, or −(j + 1) on body j's r < 0 side
    double _T;                                          // coordinate time reached
    // Wormholes. Each mouth is one more body of the simulation, after the meshes: body _nb + 2 × wormhole + side. It
    // falls as a body does (through everything's field but its own), and its mass is its strength as a source.
    readonly int _nb;                                   // the bodies that are not mouths
    readonly DynamicWormhole[] _w;
    readonly int[] _ball;                               // per body: the mouth (2 × wormhole + side) whose ball it is in, or −1
    readonly int[] _ride; readonly D3[] _rideAt, _heldU; // per body: the mouth (body index) it is held against, where, and its speed past it
    readonly double[] _absentUntil;                     // per body: the coordinate time it comes out of a later mouth (0: it is here)
    readonly (int Mouth, double M)[] _pending;          // the mass the exit mouth gives up when it does
    readonly double[][] _own;                           // per body: the flux its own crossings left on each mouth (2 × wormhole + side)
    readonly Rigid[] _turn;                             // per body: how going through has turned it
    readonly Rigid[] _carry;                            // per body: every crossing so far, translation included
    readonly List<Crossing> _crossings = [];
    readonly List<int> _crossedAt = [];                 // per crossing: the first sample that holds it
    (D3 A, D3 B)[]? _dips;                              // the mouths' dipoles, for the step in hand
    uint _off;                                          // the mouths of wormholes that are not there now (their mouths overlap): as the renderer's rule
    readonly HashSet<int> _offSaid = [];
    List<GravityBody> _grav = [];                       // the massive bodies as the wormholes' helpers take them, for the step in hand
    static readonly GravityBody[] NoGrav = [];
    static readonly List<WormholeState> NoWorms = [];
    public List<string> Events { get; } = [];
    public bool Stalled { get; private set; }

    public Dynamics(IReadOnlyList<DynamicBody> bodies, double lightSpeed, IReadOnlyList<DynamicWormhole>? wormholes = null)
        : this(bodies, lightSpeed, wormholes, past: false) { }

    // ── film time before 0 (Ruling O1, RHI-2166) ──
    // The same bodies, field and integrator, run backwards from the t = 0 state with negative steps: sample k is film
    // time −k / PastRate. Made on the first question about a time before 0, so the forward run is untouched.
    /// <summary>Samples per film second before 0: nothing moves fast out there (the hole is ≥ 10 Mkm from the mouths).</summary>
    public const int PastRate = 30;
    readonly bool _isPast;
    readonly int _rate = Rate;
    readonly (IReadOnlyList<DynamicBody> B, double C, IReadOnlyList<DynamicWormhole>? W) _made;
    Dynamics? _past;
    Dynamics Past => _past ??= new Dynamics(_made.B, _made.C, _made.W, past: true);

    Dynamics(IReadOnlyList<DynamicBody> bodies, double lightSpeed, IReadOnlyList<DynamicWormhole>? wormholes, bool past)
    {
        _isPast = past; if (past) _rate = PastRate;
        _made = (bodies, lightSpeed, wormholes);
        _w = [.. wormholes ?? []]; _nb = bodies.Count;
        _b = [.. bodies, .. _w.SelectMany(w => Enumerable.Range(0, 2).Select(sd =>
        {
            var m = w.Mouth(sd);
            return new DynamicBody
            {
                Id = w.Id + (sd == 0 ? "/a" : "/b"), Name = w.Name + (sd == 0 ? " mouth A" : " mouth B"), Free = m.Free, X0 = m.X0, V0 = m.V0, Path = m.Path,
                At = t => { var f = m.At(t); return new BodyState(f.Mass, 0, 0, f.Ez, f.Ex, default); },
            };
        }))];
        _c = lightSpeed > 0 ? lightSpeed : 10;
        var n = _b.Length;
        _x = new D3[n]; _u = new D3[n]; _tau = new double[n]; _extra = new double[n]; _swallowed = new bool[n]; _stopped = new bool[n]; _sheet = Enumerable.Repeat(1, n).ToArray();
        _ball = Enumerable.Repeat(-1, n).ToArray(); _ride = Enumerable.Repeat(-1, n).ToArray(); _rideAt = new D3[n]; _heldU = new D3[n];
        _absentUntil = new double[n]; _pending = new (int, double)[n]; _turn = Enumerable.Repeat(Rigid.Identity, n).ToArray();
        _carry = Enumerable.Repeat(Rigid.Identity, n).ToArray();
        _own = [.. Enumerable.Range(0, n).Select(_ => new double[2 * _w.Length])];
        for (var i = 0; i < n; i++)
        {
            if (_b[i].Free) { _x[i] = _b[i].X0; _u[i] = _b[i].V0 * (1 / _c); }
            else (_x[i], _u[i]) = PathState(i, 0);
        }
        if (_w.Length > 0)
        {
            var ws = Worms(_x, _u, 0);
            for (var i = 0; i < _nb; i++) _ball[i] = Wormholes.BallAt(ws, _x[i], Skip(i, 0));
        }
        // a start faster than light (or than the local light cone allows) is slowed to just under it
        for (var i = 0; i < n; i++)
        {
            if (!_b[i].Free) continue;
            var g = Metric(i, _x[i], 0);
            if (Norm(g, _u[i]) < 0) continue;
            var s = 1.0;
            while (s > 1e-3 && Norm(g, _u[i] * s) >= -1e-6) s *= .9;
            if (s <= 1e-3) Events.Add($"{_b[i].Name} starts where nothing can stand still (inside a horizon or an ergosphere); its start velocity is used as given.");
            else { _u[i] *= s; Events.Add($"{_b[i].Name}'s start velocity is faster than light there; slowed to {s:0.###} of it."); }
        }
        Record();
    }

    public double LightSpeed => _c;
    public int Count => _b.Length;
    public int IndexOf(string id) => Array.FindIndex(_b, b => b.Id == id);

    /// <summary>The crossings of wormholes the simulation has made so far, in order (it extends as later times are asked for).</summary>
    public IReadOnlyList<Crossing> Crossings => _crossings;

    /// <summary>A body's latest crossing as <see cref="At"/> sees it at film time t (the one its sample's Carry holds
    /// last), or null.</summary>
    public Crossing? LastCrossing(int body, double t)
    {
        if (t < 0 || _isPast) return null;               // nothing crosses before 0 (Ruling O1)
        var k = (int)Math.Floor(t * Rate);
        Extend(k + 1);
        // At gives the nearer sample across a crossing: the one it reads from
        var sample = k + 1 >= _samples.Count ? _samples.Count - 1 : t * Rate - k < .5 ? k : k + 1;
        for (var j = _crossings.Count - 1; j >= 0; j--)
            if (_crossings[j].Body == body && _crossedAt[j] <= sample) return _crossings[j];
        return null;
    }

    /// <summary>A body's n-th crossing (counted from 0), simulating on as far as film time <paramref name="until"/> to
    /// find it; null when it makes no such crossing by then.</summary>
    public Crossing? CrossingOf(int body, int n, double until)
    {
        while (true)
        {
            var seen = 0;
            foreach (var x in _crossings) if (x.Body == body && seen++ == n) return x;
            if (Stalled || _samples.Count > until * Rate) return null;
            Extend(_samples.Count + Rate / 10 - 1);
        }
    }

    /// <summary>What a body is (mass, spin, size, axes) at a film time, as it was given.</summary>
    public BodyState StateOf(int body, double t) => _b[body].At(t);

    /// <summary>How much later (film seconds) a wormhole's mouth B side is than its mouth A side at a film time: the
    /// offset it was given, plus how far mouth A's clock has got ahead of mouth B's.</summary>
    /// <summary>A wormhole's throat radius and length at film time t (keyed, or fixed).</summary>
    public (double B, double L) ThroatAt(int wormhole, double t) => (_w[wormhole].BOf(t), _w[wormhole].LOf(t));
    public double OffsetAt(int wormhole, double t) => _w[wormhole].OffsetOf(t) + At(_nb + 2 * wormhole, t).ProperTime - At(_nb + 2 * wormhole + 1, t).ProperTime;

    /// <summary>A body at a film time (computed up to there on first use), interpolated between samples.</summary>
    public BodySample At(int body, double t)
    {
        if (_isPast) return PastAt(body, t);
        if (t < 0) return Past.PastAt(body, t);
        var k = (int)Math.Floor(t * Rate);
        Extend(k + 1);
        if (k + 1 >= _samples.Count) return _samples[^1][body];
        var a = _samples[k][body]; var b = _samples[k + 1][body];
        var s = t * Rate - k; var h = 1.0 / Rate;
        // cubic Hermite on position with the velocities as tangents
        double s2 = s * s, s3 = s2 * s;
        double h00 = 2 * s3 - 3 * s2 + 1, h10 = s3 - 2 * s2 + s, h01 = -2 * s3 + 3 * s2, h11 = s3 - s2;
        var x = a.X * h00 + a.V * (h10 * h) + b.X * h01 + b.V * (h11 * h);
        var near = s < .5 ? a : b;
        // across a wormhole the two samples are in different places: no curve joins them
        if (a.Absent != b.Absent || a.Turn != b.Turn || a.Carry != b.Carry || _w.Length > 0 && (b.X - a.X).Length > 4 * h * (a.V.Length + b.V.Length + 1e-9)) return near;
        return new BodySample(x, a.V * (1 - s) + b.V * s, near.Mass, a.ProperTime + (b.ProperTime - a.ProperTime) * s, near.Swallowed, near.Sheet, near.Absent, near.Turn, near.Carry);
    }

    /// <summary>A body's centre and velocity at a film time in the chart it started in: each sample mapped back by its
    /// own Carry⁻¹, then interpolated as <see cref="At"/> does. Across a crossing the two samples are then on one unbroken
    /// line, so this runs on smoothly where At has to hold the nearer sample.</summary>
    public (D3 X, D3 V) StartChartAt(int body, double t)
    {
        if (t < 0) { var p = At(body, t); return (p.X, p.V); }   // no crossing before 0 (Ruling O1)
        var k = (int)Math.Floor(t * Rate);
        Extend(k + 1);
        static (D3 X, D3 V) Back(BodySample s)
        {
            if (s.Carry is not { } c) return (s.X, s.V);
            var r = c.Inverse(); return (r.Point(s.X), r.Vector(s.V));
        }
        if (k + 1 >= _samples.Count) return Back(_samples[^1][body]);
        var a = _samples[k][body]; var b = _samples[k + 1][body];
        if (a.Carry == b.Carry) return Back(At(body, t));
        var s = t * Rate - k; var h = 1.0 / Rate;
        var (xa, va) = Back(a); var (xb, vb) = Back(b);
        // a body that is nowhere for a while (a later far side) has no line to follow
        if (a.Absent != b.Absent) return s < .5 ? (xa, va) : (xb, vb);
        double s2 = s * s, s3 = s2 * s;
        double h00 = 2 * s3 - 3 * s2 + 1, h10 = s3 - 2 * s2 + s, h01 = -2 * s3 + 3 * s2, h11 = s3 - s2;
        return (xa * h00 + va * (h10 * h) + xb * h01 + vb * (h11 * h), va * (1 - s) + vb * s);
    }

    /// <summary>The past run's body at film time t ≤ 0 (sample k at −k / PastRate), by the same cubic Hermite as At.</summary>
    BodySample PastAt(int body, double t)
    {
        var tau = Math.Max(0, -t);
        var k = (int)Math.Floor(tau * _rate);
        Extend(k + 1);
        if (k + 1 >= _samples.Count) return _samples[^1][body];
        var a = _samples[k][body]; var b = _samples[k + 1][body];
        var s = tau * _rate - k; var h = -1.0 / _rate;
        double s2 = s * s, s3 = s2 * s;
        double h00 = 2 * s3 - 3 * s2 + 1, h10 = s3 - 2 * s2 + s, h01 = -2 * s3 + 3 * s2, h11 = s3 - s2;
        var x = a.X * h00 + a.V * (h10 * h) + b.X * h01 + b.V * (h11 * h);
        var near = s < .5 ? a : b;
        return new BodySample(x, a.V * (1 - s) + b.V * s, near.Mass, a.ProperTime + (b.ProperTime - a.ProperTime) * s, near.Swallowed, near.Sheet, near.Absent, near.Turn, near.Carry);
    }

    void Record()
    {
        var row = new BodySample[_b.Length];
        for (var i = 0; i < _b.Length; i++)
            row[i] = new BodySample(_x[i], _u[i] * _c, Mass(i, _T / _c), _tau[i] / _c, _swallowed[i], _sheet[i], _absentUntil[i] > 0, _turn[i].IsIdentity ? null : _turn[i],
                _carry[i].IsIdentity ? null : _carry[i]);
        _samples.Add(row);
    }

    void Extend(int samples)
    {
        var dT = _c / _rate;
        while (_samples.Count <= samples && !Stalled)
        {
            var target = _isPast ? -(_samples.Count * dT) : _samples.Count * dT;
            var guard = 0;
            // (forward, the comparison and the step are written exactly as they always were: bit for bit the same run)
            while (_isPast ? _T > target + 1e-12 : _T < target - 1e-12)
            {
                var h = _isPast ? -Math.Min(StepSize(), _T - target) : Math.Min(StepSize(), target - _T);
                Step(h);
                if (++guard > 200_000) { Stalled = true; Events.Add($"The simulation stalled near film time {_T / _c:0.###} s (bodies too close to integrate)."); break; }
            }
            Swallow();
            Record();
        }
    }

    // ── the field ──────────────────────────────────────────────────────────────────────────────────────────────────

    double Mass(int j, double t) => _swallowed[j] || _absentUntil[j] > 0 ? 0 : _b[j].At(t).Mass + _extra[j] * Fade(j, t);

    /// <summary>How much of the flux crossings left on body j (a mouth) is still there at film time t: 1 until its
    /// wormhole's collapse settles, then down to 0 by flat space (C² in time). 1 for every other body.</summary>
    double Fade(int j, double t)
    {
        if (j < _nb || _w[(j - _nb) >> 1].Settle is not { } q || t <= q.From) return 1;
        if (t >= q.To) return 0;
        var x = (t - q.From) / (q.To - q.From);
        return 1 - x * x * x * (x * (6 * x - 15) + 10);
    }

    /// <summary>The wormholes as body i feels them: the flux its own crossings left on the mouths is its own field
    /// threading the throat, so it does not act on it (the self-force left is a Smith–Will-type term, dropped).</summary>
    List<WormholeState> Seen(int i, List<WormholeState> ws, double T)
    {
        if (i >= _nb || ws.Count == 0 || Array.TrueForAll(_own[i], v => v == 0)) return ws;
        var t = T / _c; var o = new List<WormholeState>(ws.Count);
        for (var w = 0; w < ws.Count; w++)
        {
            double ka = _own[i][2 * w] * Fade(_nb + 2 * w, t), kb = _own[i][2 * w + 1] * Fade(_nb + 2 * w + 1, t);
            o.Add(ka == 0 && kb == 0 ? ws[w] : ws[w] with { A = ws[w].A with { Mass = ws[w].A.Mass - ka }, Bm = ws[w].Bm with { Mass = ws[w].Bm.Mass - kb } });
        }
        return o;
    }

    /// <summary>Rulings DB, DF: a body wider than hole j's horizon (a star) is not a point to it. It feels the hole's
    /// linearised harmonic-gauge field (Harmonic) with a Plummer-softened potential, a = ExtendedSoftening × its radius (which holds its centre of mass for a path through
    /// it), and the hole never captures it.</summary>
    public const double ExtendedSoftening = 0.6;

    /// <summary>The softening length body i feels hole j's field with: 0 unless j is a hole narrower than i, and i is
    /// not itself a hole. A hole is a point mass by kind, whatever its mesh radius against another hole's horizon.</summary>
    double Soft(int i, int j, double t)
    {
        if (i >= _nb || j >= _nb || IsHole(i, t)) return 0;
        var R = _b[i].At(t).Radius;
        return Wider(R, j, t) ? ExtendedSoftening * R : 0;
    }

    /// <summary>Whether body i is a hole: massive, and no wider than its own horizon.</summary>
    bool IsHole(int i, double t)
    {
        var st = _b[i].At(t); var M = Mass(i, t); if (M <= 0) return false;
        var a = st.Spin * M;
        return st.Radius <= M + Math.Sqrt(Math.Max(M * M - a * a, 0));
    }

    /// <summary>Whether a body of radius R is wider than hole j's horizon (false when j is not a hole).</summary>
    bool Wider(double R, int j, double t)
    {
        var st = _b[j].At(t); var M = Mass(j, t); if (M <= 0) return false;
        var a = st.Spin * M; var rPlus = M + Math.Sqrt(Math.Max(M * M - a * a, 0));
        return st.Radius <= rPlus && R > rPlus;
    }

    /// <summary>Integrated this step: free, not ended at a singularity, not held against a mouth.</summary>
    bool Moves(int i) => _b[i].Free && !_stopped[i] && _ride[i] < 0;

    /// <summary>The wormholes with their mouths where the bodies xs, us have them.</summary>
    List<WormholeState> Worms(D3[] xs, D3[] us, double T)
    {
        if (_w.Length == 0) return NoWorms;
        var t = T / _c; var o = new List<WormholeState>(_w.Length);
        for (var w = 0; w < _w.Length; w++)
        {
            MouthState M(int sd)
            {
                var i = _nb + 2 * w + sd; var f = _w[w].Mouth(sd).At(t);
                var ez = f.Ez.Normalized; var ex = (f.Ex - ez * D3.Dot(f.Ex, ez)).Normalized;
                var v = us[i]; if (v.Length > .999) v *= .999 / v.Length;
                return new MouthState(xs[i], ex, D3.Cross(ez, ex), ez, f.Spin, Mass(i, t), v);
            }
            var st = new WormholeState(_w[w].Id, _w[w].BOf(t), _w[w].LOf(t), M(0), M(1), 0);
            o.Add(_dips is { } d ? st with { DipA = d[w].A, DipB = d[w].B } : st);
        }
        return o;
    }

    /// <summary>The mouths that are no part of what body i moves through: itself, if it is a mouth; and both mouths of
    /// a wormhole narrower than its horizon, if it is a hole (it engulfs them).</summary>
    uint Skip(int i, double T)
    {
        if (i >= _nb) return 1u << (i - _nb) | _off;
        uint m = 0; var st = _b[i].At(T / _c); var M = st.Mass + _extra[i]; if (M <= 0) return _off;
        var a = st.Spin * M; var rPlus = M + Math.Sqrt(Math.Max(M * M - a * a, 0));
        if (st.Radius > rPlus) return _off;
        for (var w = 0; w < _w.Length; w++) if (rPlus >= _w[w].BOf(T / _c)) m |= 3u << (2 * w);
        return m | _off;
    }

    /// <summary>Where body j's field comes from: itself, or, while it is in a mouth's ball, that mouth's centre.</summary>
    (D3 X, D3 U) From(int j, D3[] xs, D3[] us) => _ball[j] >= 0 ? (xs[_nb + _ball[j]], us[_nb + _ball[j]]) : (xs[j], us[j]);

    /// <summary>The massive bodies now, as the wormholes' helpers take them.</summary>
    List<GravityBody> GravNow(D3[] xs, D3[] us, double T)
    {
        var o = new List<GravityBody>(); var t = T / _c;
        for (var j = 0; j < _nb; j++)
        {
            var M = Mass(j, t); if (M <= 0) continue;
            var st = _b[j].At(t); var ez = st.Ez.Normalized; var ex = (st.Ex - ez * D3.Dot(st.Ex, ez)).Normalized;
            o.Add(new GravityBody(_b[j].Id, From(j, xs, us).X.ToVector3(), ex.ToVector3(), D3.Cross(ez, ex).ToVector3(), ez.ToVector3(), M, st.Spin * M, st.Radius));
        }
        return o;
    }

    /// <summary>A keyframed body's acceleration d²x/dT², from its path.</summary>
    D3 PathAccel(int j, double T)
    {
        const double e = 1.0 / 240; var t = T / _c; if (t >= 0) t = Math.Max(t, e); var p = _b[j].Path!;
        return (p(t + e) - p(t) * 2 + p(t - e)) * (1 / (e * e * _c * _c));
    }

    (D3 X, D3 U) PathState(int j, double T)
    {
        var t = T / _c; const double e = 1.0 / 480;
        var p = _b[j].Path!;
        var x = p(t);
        var lo = t < 0 ? t - e : Math.Max(0, t - e);     // before 0 (the past run): a central difference
        var v = (p(t + e) - p(lo)) * (1 / (t + e - lo));
        return (x, v * (1 / _c));
    }

    /// <summary>The superposed metric at x seen by body `self` (its own field excluded), at coordinate time T.</summary>
    double[,] Metric(int self, D3 x, double T)
    {
        var g = new double[4, 4]; g[0, 0] = -1; g[1, 1] = g[2, 2] = g[3, 3] = 1;
        var xb = x;
        if (_w.Length > 0)
        {
            var ws = Seen(self, Worms(_x, _u, T), T); var skip = Skip(self, T);
            var ball = self < _nb && _ball[self] >= 0 && (skip >> _ball[self] & 1) == 0 ? _ball[self] : -1;
            g = Wormholes.Invert(Wormholes.InverseMetric(ws, NoGrav, x, ball, skip));
            if (ball >= 0) xb = Wormholes.BodyPoint(ws, x, ball);
        }
        for (var j = 0; j < _nb; j++)
        {
            if (j == self || (self >= _nb && _ball[j] == self - _nb)) continue;
            var (xj, uj) = From(j, _x, _u);
            if (Term(j, xb, T, xj, uj, _sheet[self] == -(j + 1), Soft(self, j, T / _c)) is not { } k) continue;
            for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) g[m, n] += k[m, n];
        }
        return g;
    }

    /// <summary>One source's f and covector l at x: its Kerr–Schild field in its rest frame, boosted to velocity u.</summary>
    (double F, double[] L) Source(int j, D3 x, double T, D3 xj, D3 uj, bool negative = false)
    {
        var st = _b[j].At(T / _c);
        var M = Mass(j, T / _c); if (M <= 0) return (0, []);
        var a = st.Spin * M;
        var rPlus = M + Math.Sqrt(Math.Max(M * M - a * a, 0));
        var hole = st.Radius <= rPlus;
        var d = x - xj;
        var v2 = D3.Dot(uj, uj);
        double gam = 1; D3 nv = default;
        if (v2 > 1e-14) { v2 = Math.Min(v2, .999999); gam = 1 / Math.Sqrt(1 - v2); nv = uj * (1 / Math.Sqrt(v2)); d += nv * ((gam - 1) * D3.Dot(nv, d)); }
        var ez = st.Ez.Normalized; var ex = (st.Ex - ez * D3.Dot(st.Ex, ez)).Normalized; var ey = D3.Cross(ez, ex);
        double qx = D3.Dot(d, ex), qy = D3.Dot(d, ey), qz = D3.Dot(d, ez);
        double a2 = a * a, w = qx * qx + qy * qy + qz * qz - a2;
        var r = Math.Sqrt(Math.Max(.5 * w + Math.Sqrt(.25 * w * w + a2 * qz * qz), 1e-18));
        if (negative && hole && a > 0) r = -r;                   // the other side of the ring's disc
        var f = 2 * M * r * r * r / (r * r * r * r + a2 * qz * qz);
        if (!hole && r < st.Radius) f *= r * r * r / (st.Radius * st.Radius * st.Radius);
        var den = r * r + a2;
        var k = ex * ((r * qx + a * qy) / den) + ey * ((r * qy - a * qx) / den) + ez * (qz / r);
        // boost the covector (1, k) from the rest frame back: l₀ = γ(1 − k·v), l = k⊥ + γ(k·n)n − γv
        if (v2 > 1e-14)
        {
            var kn = D3.Dot(k, nv);
            var l0 = gam * (1 - D3.Dot(k, uj));
            var ls = (k - nv * kn) + nv * (gam * kn) - uj * gam;
            return (f, [l0, ls.X, ls.Y, ls.Z]);
        }
        return (f, [1, k.X, k.Y, k.Z]);
    }

    /// <summary>Source j's metric perturbation at x: its Kerr–Schild f l l, or, for a body that feels it softened
    /// (soft &gt; 0, Ruling DF), its linearised field in harmonic gauge. Null: nothing there.</summary>
    double[,]? Term(int j, D3 x, double T, D3 xj, D3 uj, bool negative, double soft)
    {
        if (soft > 0) return Harmonic(Mass(j, T / _c), x - xj, uj, soft);
        var (f, l) = Source(j, x, T, xj, uj, negative);
        if (f == 0) return null;
        var k = new double[4, 4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) k[m, n] = f * l[m] * l[n];
        return k;
    }

    /// <summary>The linearised field of a mass M moving uniformly at u (fraction of c), d from it, in harmonic gauge:
    /// the static h = (2Φ)(η + 2UU) with Φ = M/√(r′² + a²) (Plummer), boosted, so h_μν = 2Φ (η_μν + 2U_μU_ν), U_μ =
    /// γ(−1, u), and r′ the rest-frame distance (lab-simultaneous: d⊥² + γ²d∥²). Time-symmetric, unlike the ingoing
    /// Kerr–Schild form, so a pass leaves the momentum a field of this strength can give and no more.</summary>
    static double[,]? Harmonic(double M, D3 d, D3 u, double a)
    {
        if (M <= 0) return null;
        var v2 = Math.Min(D3.Dot(u, u), .999999); var g = 1 / Math.Sqrt(1 - v2);
        var dpar = v2 > 1e-14 ? D3.Dot(d, u) / Math.Sqrt(v2) : 0;
        var r2 = D3.Dot(d, d) + (g * g - 1) * dpar * dpar;
        var phi = M / Math.Sqrt(r2 + a * a);
        double[] U = [-g, g * u.X, g * u.Y, g * u.Z];
        var h = new double[4, 4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) h[m, n] = 2 * phi * ((m == n ? (m == 0 ? -1 : 1) : 0) + 2 * U[m] * U[n]);
        return h;
    }

    static double Norm(double[,] g, D3 u)
    {
        double[] U = [1, u.X, u.Y, u.Z]; double s = 0;
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) s += g[m, n] * U[m] * U[n];
        return s;
    }

    /// <summary>d²x/dT² for body i at position x with velocity u. ws: the wormholes as the mouths in xs, us have them;
    /// accM: the mouths' own accelerations at this stage (by body index).</summary>
    D3 Accel(int i, D3 x, D3 u, double T, D3[] xs, D3[] us, List<WormholeState> ws, D3[] accM)
    {
        ws = Seen(i, ws, T);
        var skip = ws.Count > 0 ? Skip(i, T) : 0;
        var ball = ws.Count > 0 && i < _nb && _ball[i] >= 0 && (skip >> _ball[i] & 1) == 0 ? _ball[i] : -1;
        // In a mouth's ball the body is followed in that mouth's frame: the throat is charted around the mouth, so it
        // goes where the mouth goes.
        D3 frameU = default, carried = default;
        if (ball >= 0) { frameU = us[_nb + ball]; carried = accM[_nb + ball]; u -= frameU; }
        D3 Bp(D3 p) => ball >= 0 ? Wormholes.BodyPoint(ws, p, ball) : p;
        double[] U = [1, u.X, u.Y, u.Z];
        var g = new double[4, 4]; g[0, 0] = -1; g[1, 1] = g[2, 2] = g[3, 3] = 1;
        var dg = new double[4, 4, 4];          // dg[α, μ, ν] = ∂_α g_μν
        if (ws.Count > 0)
        {
            // the mouths' space, dragging, masses and dipoles, with this body's own mouth (if it is one) left out
            double[,] Bg(D3 p, List<WormholeState> s) => Wormholes.Invert(Wormholes.InverseMetric(s, NoGrav, p, ball, skip));
            g = Bg(x, ws);
            var near = 1.0;
            foreach (var w in ws) for (var sd = 0; sd < 2; sd++) near = Math.Min(near, Math.Max((x - w.Mouth(sd).C).Length, .05 * w.B));
            var hb = 1e-5 * near;
            for (var ax = 0; ax < 3; ax++)
            {
                var e = D3.Axis(ax) * hb; var gp = Bg(x + e, ws); var gm = Bg(x - e, ws);
                for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) dg[ax + 1, m, n] += (gp[m, n] - gm[m, n]) / (2 * hb);
            }
            if (ball < 0 && ws.Any(w => w.A.V != default || w.Bm.V != default))
            {
                // their fields are carried along with them
                List<WormholeState> At(double dt) => [.. ws.Select(w => w with { A = w.A with { C = w.A.C + w.A.V * dt }, Bm = w.Bm with { C = w.Bm.C + w.Bm.V * dt } })];
                var gp = Bg(x, At(hb)); var gm = Bg(x, At(-hb));
                for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) dg[0, m, n] += (gp[m, n] - gm[m, n]) / (2 * hb);
            }
        }
        for (var j = 0; j < _nb; j++)
        {
            if (j == i || (i >= _nb && _ball[j] == i - _nb)) continue;
            var neg = _sheet[i] == -(j + 1); var soft = Soft(i, j, T / _c);
            var (xj, uj) = From(j, xs, us);
            if (Term(j, Bp(x), T, xj, uj, neg, soft) is not { } k0) continue;
            for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) g[m, n] += k0[m, n];
            var dist = (x - xj).Length;
            var h = Math.Max(1e-5, 1e-4 * dist);
            for (var ax = 0; ax < 3; ax++)
            {
                var e = D3.Axis(ax) * h;
                var kp = Term(j, Bp(x + e), T, xj, uj, neg, soft); var km = Term(j, Bp(x - e), T, xj, uj, neg, soft);
                for (var m = 0; m < 4; m++)
                    for (var n = 0; n < 4; n++)
                    {
                        var p = kp?[m, n] ?? 0; var q = km?[m, n] ?? 0;
                        var dk = (p - q) / (2 * h);
                        dg[ax + 1, m, n] += dk;
                        dg[0, m, n] -= (uj[ax] - frameU[ax]) * dk;          // the field is carried along with its source
                    }
            }
        }
        // B_ν = (∂_α g_νβ − ½ ∂_ν g_αβ) uᵅuᵝ ;  Γᵘ_αβ uᵅuᵝ = g^{μν} B_ν
        var B = new double[4];
        for (var n = 0; n < 4; n++)
        {
            double s = 0;
            for (var al = 0; al < 4; al++) for (var be = 0; be < 4; be++) s += (dg[al, n, be] - .5 * dg[n, al, be]) * U[al] * U[be];
            B[n] = s;
        }
        var gi = Invert(g);
        var A = new double[4];
        for (var m = 0; m < 4; m++) { double s = 0; for (var n = 0; n < 4; n++) s += gi[m, n] * B[n]; A[m] = s; }
        var acc = new D3(-A[1] + A[0] * u.X, -A[2] + A[0] * u.Y, -A[3] + A[0] * u.Z);

        // thrust: proper acceleration α (scene units/s², so α/c² geometric), made orthogonal to the 4-velocity
        var thrust = _swallowed[i] ? default : _b[i].At(T / _c).Thrust;
        if (thrust != default)
        {
            var norm = 0.0; for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) norm += g[m, n] * U[m] * U[n];
            if (norm < 0)
            {
                var k = 1 / Math.Sqrt(-norm);
                double[] Uh = [U[0] * k, U[1] * k, U[2] * k, U[3] * k];
                double[] W = [0, thrust.X / (_c * _c), thrust.Y / (_c * _c), thrust.Z / (_c * _c)];
                double wu = 0; for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) wu += g[m, n] * W[m] * Uh[n];
                var ap = new double[4]; for (var m = 0; m < 4; m++) ap[m] = W[m] + wu * Uh[m];
                // the thrust's size is what an accelerometer on board reads: scale the projected vector to it
                double an = 0; for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) an += g[m, n] * ap[m] * ap[n];
                var want = thrust.Length / (_c * _c);
                if (an > 1e-30) { var sc = want / Math.Sqrt(an); for (var m = 0; m < 4; m++) ap[m] *= sc; }
                acc += new D3(ap[1] - ap[0] * u.X, ap[2] - ap[0] * u.Y, ap[3] - ap[0] * u.Z) * (-norm);
            }
        }
        return acc + carried;
    }

    static double[,] Invert(double[,] m)
    {
        var a = new double[4, 8];
        for (var i = 0; i < 4; i++) { for (var j = 0; j < 4; j++) a[i, j] = m[i, j]; a[i, 4 + i] = 1; }
        for (var c = 0; c < 4; c++)
        {
            var p = c; for (var r = c + 1; r < 4; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (p != c) for (var k = 0; k < 8; k++) (a[c, k], a[p, k]) = (a[p, k], a[c, k]);
            var d = a[c, c]; if (Math.Abs(d) < 1e-300) d = 1e-300;
            for (var k = 0; k < 8; k++) a[c, k] /= d;
            for (var r = 0; r < 4; r++)
            {
                if (r == c) continue;
                var f = a[r, c]; if (f == 0) continue;
                for (var k = 0; k < 8; k++) a[r, k] -= f * a[c, k];
            }
        }
        var inv = new double[4, 4];
        for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) inv[i, j] = a[i, 4 + j];
        return inv;
    }

    // ── stepping ───────────────────────────────────────────────────────────────────────────────────────────────────

    double StepSize()
    {
        var h = _c / _rate;
        for (var i = 0; i < _b.Length; i++)
        {
            if (!Moves(i)) continue;
            // near and inside a mouth: a fraction of the way to its surface, and of the shell
            for (var w = 0; w < _w.Length && i < _nb; w++)
                for (var sd = 0; sd < 2; sd++)
                {
                    var mi = _nb + 2 * w + sd; var rel = (_u[i] - _u[mi]).Length; if (rel < 1e-12) continue;
                    double b = _w[w].BOf(_T / _c), rho = (_x[i] - _x[mi]).Length, shell = b / 2 - RhoIn(w);
                    h = Math.Min(h, (rho >= b / 2 ? Math.Max(.1 * (rho - b / 2), .02 * b) : Math.Max(.05 * shell, 1e-4 * b)) / rel);
                }
            for (var j = 0; j < _b.Length; j++)
            {
                if (j == i || (j < _nb && i >= _nb && _ball[j] == i - _nb)) continue;
                var M = Mass(j, _T / _c); if (M <= 0) continue;
                var d = Math.Max((_x[i] - _x[j]).Length, 1e-6);
                var rel = (_u[i] - _u[j]).Length;
                // a fraction of the local dynamical time and of the time to cross the distance
                h = Math.Min(h, .02 * d / (rel + Math.Sqrt(M / d)));
                h = Math.Min(h, .05 * Math.Sqrt(d * d * d / M));
            }
        }
        return Math.Max(h, 1e-7);
    }

    /// <summary>The wormholes the renderer leaves out (mouths overlapping each other or another wormhole's) are left
    /// out here too: nothing goes through them and their mouths hold no chart.</summary>
    void NoteUnusable(D3[] xs, D3[] us, double T)
    {
        _dips = null; _off = 0;
        var all = Worms(xs, us, T); var dropped = new List<string>(); Wormholes.Usable(all, dropped);
        for (var w = 0; w < _w.Length; w++)
        {
            if (!dropped.Contains(_w[w].Id)) continue;
            _off |= 3u << (2 * w);
            if (_offSaid.Add(w)) Events.Add($"{_w[w].Name}'s mouths overlap from film time {T / _c:0.###} s: it is left out, as in the picture.");
        }
    }

    double RhoIn(int w) => new WormholeState("", _w[w].BOf(_T / _c), _w[w].LOf(_T / _c), default, default, 0).RhoIn;

    void Step(double h)
    {
        var n = _b.Length; var T = _T;
        var x0 = (D3[])_x.Clone(); var u0 = (D3[])_u.Clone();
        var kx = new D3[4][]; var ku = new D3[4][];
        double[] cs = [0, .5, .5, 1];
        var xs = x0; var us = u0;
        if (_w.Length > 0)
        {
            NoteUnusable(x0, u0, T);
            // what the wormholes' helpers need of the bodies, and the dipoles their field leaves on the mouths
            _dips = null; _grav = GravNow(x0, u0, T);
            _dips = [.. Wormholes.WithDipoles(Worms(x0, u0, T), _grav).Select(w => (w.DipA, w.DipB))];
        }
        for (var s = 0; s < 4; s++)
        {
            var t = T + cs[s] * h;
            if (s > 0)
            {
                xs = new D3[n]; us = new D3[n];
                for (var i = 0; i < n; i++)
                {
                    if (Moves(i)) { xs[i] = x0[i] + kx[s - 1][i] * (cs[s] * h); us[i] = u0[i] + ku[s - 1][i] * (cs[s] * h); }
                    else if (!_b[i].Free) (xs[i], us[i]) = PathState(i, t);
                    else { xs[i] = x0[i]; us[i] = u0[i]; }
                }
                for (var i = 0; i < n; i++) if (_ride[i] >= 0) { xs[i] = xs[_ride[i]] + _rideAt[i]; us[i] = us[_ride[i]]; }
            }
            var ws = Worms(xs, us, t);
            kx[s] = new D3[n]; ku[s] = new D3[n];
            // the mouths first: what is in a mouth's ball is carried with it
            for (var i = _nb; i < n; i++)
            {
                if (!_b[i].Free) { ku[s][i] = PathAccel(i, t); continue; }
                if (!Moves(i)) continue;
                kx[s][i] = us[i]; ku[s][i] = Accel(i, xs[i], us[i], t, xs, us, ws, ku[s]);
            }
            for (var i = 0; i < _nb; i++)
            {
                if (!Moves(i)) continue;
                kx[s][i] = us[i]; ku[s][i] = Accel(i, xs[i], us[i], t, xs, us, ws, ku[s]);
            }
        }
        List<WormholeState>? after = null;
        foreach (var i in Enumerable.Range(_nb, n - _nb).Concat(Enumerable.Range(0, _nb)))   // the mouths first, as above
        {
            if (i == 0 && _w.Length > 0) after = Worms(_x, _u, T + h);
            if (!_b[i].Free) { (_x[i], _u[i]) = PathState(i, T + h); continue; }
            if (_stopped[i])
            {
                // swallowed and at the singularity: it stays with the hole that swallowed it
                if (_holeOf[i] is var o and >= 0) { _x[i] = _x[o]; _u[i] = _u[o]; }
                continue;
            }
            if (_ride[i] >= 0)
            {
                // held against a mouth, or inside a wormhole whose far side is later: it goes where the mouth goes
                _x[i] = _x[_ride[i]] + _rideAt[i]; _u[i] = _u[_ride[i]];
                if (_absentUntil[i] > 0 && T + h >= _absentUntil[i])
                {
                    _absentUntil[i] = 0; _u[i] += _heldU[i]; _extra[_pending[i].Mouth] -= _pending[i].M; _own[i][_pending[i].Mouth - _nb] -= _pending[i].M; _ride[i] = -1;
                    Events.Add($"{_b[i].Name} came out of {_b[_pending[i].Mouth].Name} at film time {(T + h) / _c:0.###} s.");
                }
                continue;
            }
            _x[i] = x0[i] + (kx[0][i] + 2 * kx[1][i] + 2 * kx[2][i] + kx[3][i]) * (h / 6);
            _u[i] = u0[i] + (ku[0][i] + 2 * ku[1][i] + 2 * ku[2][i] + ku[3][i]) * (h / 6);
            if (!double.IsFinite(_x[i].X + _x[i].Y + _x[i].Z + _u[i].X + _u[i].Y + _u[i].Z) || AtSingularity(i, T + h))
            {
                // the step ran into a singularity: the worldline ends there
                _x[i] = x0[i]; _u[i] = default; _stopped[i] = true;
                var j = _holeOf[i] >= 0 ? _holeOf[i] : Nearest(i);
                Events.Add($"{_b[i].Name} reached {(j >= 0 ? _b[j].Name + "'s" : "a")} singularity at film time {(T + h) / _c:0.###} s.");
                continue;
            }
            CrossDisc(i, x0, T + h);
            if (i >= _nb) continue;                         // a mouth's clock is kept below
            if (after is not null && AtMouths(i, x0[i], u0[i], after, T, h)) continue;
            var g = Metric(i, _x[i], T + h);
            var nn = Norm(g, _u[i]);
            _tau[i] += Math.Sqrt(Math.Max(-nn, 0)) * h;
        }
        // each mouth's clock: an observer riding it at mid-throat
        if (_w.Length > 0)
        {
            var ws = Worms(_x, _u, T + h);
            for (var m = 0; m < 2 * _w.Length; m++)
            {
                // a body in this mouth's ball is placed at its centre, where its own field has no meaning for the clock
                var others = _grav;
                for (var j = 0; j < _nb; j++) if (_ball[j] == m) others = [.. others.Where(g => g.LayerId != _b[j].Id)];
                _tau[_nb + m] += Wormholes.ClockRate(ws[m >> 1], m & 1, others) * h;
            }
        }
        _T = T + h;
    }

    /// <summary>How much later (film seconds) wormhole w's mouth B side is than its mouth A side, now.</summary>
    double Offset(int w) => _w[w].OffsetOf(_T / _c) + (_tau[_nb + 2 * w] - _tau[_nb + 2 * w + 1]) / _c;

    /// <summary>What a step that took body i from `from` to where it is now did at the mouths: stopped it at one it is
    /// too wide for, took it through mid-throat to the other mouth, or moved it into or out of a ball. True when the
    /// body is now held (its clock stands still).</summary>
    bool AtMouths(int i, D3 from, D3 fromU, List<WormholeState> ws, double T, double h)
    {
        var t = (T + h) / _c; var skip = Skip(i, T + h); var st = _b[i].At(t);
        // too wide: ordinary matter wider than the throat cannot pass intact
        for (var m = 0; m < 2 * ws.Count; m++)
        {
            var w = ws[m >> 1]; var c = w.Mouth(m & 1).C;
            if ((skip >> m & 1) != 0 || st.Radius <= w.B || (_x[i] - c).Length >= w.Rho0) continue;
            var dir = ((from - c).Length >= w.Rho0 ? from - c : _x[i] - c).Normalized;
            _ride[i] = _nb + m; _rideAt[i] = dir * w.Rho0; _x[i] = c + _rideAt[i]; _u[i] = _u[_nb + m];
            Events.Add($"{_b[i].Name} is too wide for {_w[m >> 1].Name}'s throat (radius {st.Radius:0.###} against {w.B:0.###}): it stops at {_b[_nb + m].Name} at film time {t:0.###} s. Real matter would be crushed here.");
            return true;
        }
        if (Wormholes.Enters(ws, from, _x[i], out var wi, out var side, out var xc) && (skip >> (2 * wi + side) & 1) == 0)
        {
            var wh = ws[wi]; int min = _nb + 2 * wi + side, mout = _nb + 2 * wi + (1 - side);
            var done = (xc - from).Length / Math.Max((_x[i] - from).Length, 1e-300);
            var uc = fromU + (_u[i] - fromU) * done;          // its velocity where it met mid-throat, part of the way through the step
            // the frames at mid-throat are those of the other bodies' field: its own does not act on it
            var (y, q) = Wormholes.CrossFourVector(Seen(i, ws, T + h), [.. _grav.Where(g => g.LayerId != _b[i].Id)], wh, side, xc, [1, uc.X, uc.Y, uc.Z]);
            var u = Math.Abs(q[0]) > 1e-12 ? new D3(q[1] / q[0], q[2] / q[0], q[3] / q[0]) : _u[mout];
            var M = Mass(i, t); var later = (side == 0 ? 1 : -1) * Offset(wi);
            // its field lines stay threaded through the throat: the mouth it went into gains its mass, the one it
            // leaves by gives it up
            _extra[min] += M; _own[i][min - _nb] += M;
            _turn[i] = (Rigid.Through(wh, side, xc) with { T = default }).After(_turn[i]);
            _carry[i] = Rigid.Through(wh, side, xc).After(_carry[i]);
            // (the next sample recorded is the first to hold it)
            _crossings.Add(new Crossing(i, wi, side, (T + done * h) / _c, xc, wh)); _crossedAt.Add(_samples.Count);
            _ball[i] = wh.Shell > 0 ? 2 * wi + (1 - side) : -1;
            var msg = $"{_b[i].Name} went through {_w[wi].Name} at film time {t:0.###} s, in at {_b[min].Name} and out at {_b[mout].Name}";
            if (later > 1.0 / Rate)
            {
                // the far side is later: it is nowhere until then
                _absentUntil[i] = T + h + later * _c; _pending[i] = (mout, M);
                _ride[i] = mout; _rideAt[i] = y - wh.Mouth(1 - side).C; _heldU[i] = u - _u[mout]; _x[i] = y; _u[i] = _u[mout];
                Events.Add(msg + $", whose side is {later:0.###} s later: it comes out at {t + later:0.###} s.");
                return true;
            }
            _extra[mout] -= M; _own[i][mout - _nb] -= M;
            // the rest of the step, from the other mouth (a midpoint step: the chart changes fast in the throat)
            {
                var dt = (1 - done) * h; var none = new D3[_b.Length];
                _x[i] = y; _u[i] = u;
                var a1 = Accel(i, y, u, T + h, _x, _u, ws, none);
                D3 xm = y + u * (dt / 2), um = u + a1 * (dt / 2);
                var a2 = Accel(i, xm, um, T + h, _x, _u, ws, none);
                _x[i] = y + um * dt; _u[i] = u + a2 * dt;
            }
            Events.Add(msg + (later < -1.0 / Rate ? $", whose side is {-later:0.###} s earlier: it would come out before it went in. The simulation runs forward only, so it comes out at once." : ".")
                + (M != 0 ? $" {_b[min].Name} is now {Mass(min, t):0.###} M, {_b[mout].Name} {Mass(mout, t):0.###} M." : ""));
            return false;
        }
        _ball[i] = Wormholes.BallAt(ws, _x[i], skip);
        return false;
    }

    /// <summary>Flip a body's sheet when its step crossed a spinning hole's ring disc (z = 0 inside x² + y² &lt; a²).</summary>
    void CrossDisc(int i, D3[] before, double T)
    {
        var t = T / _c;
        for (var j = 0; j < _nb; j++)
        {
            if (j == i) continue;
            var st = _b[j].At(t); var M = Mass(j, t); var a = st.Spin * M;
            if (M <= 0 || a <= 0 || st.Radius > M + Math.Sqrt(Math.Max(M * M - a * a, 0))) continue;
            var ez = st.Ez.Normalized; var ex = (st.Ex - ez * D3.Dot(st.Ex, ez)).Normalized; var ey = D3.Cross(ez, ex);
            D3 p0 = before[i] - before[j], p1 = _x[i] - _x[j];
            double z0 = D3.Dot(p0, ez), z1 = D3.Dot(p1, ez);
            if ((z0 >= 0) == (z1 >= 0)) continue;
            var s = z0 / (z0 - z1); var pc = p0 + (p1 - p0) * s;
            double px = D3.Dot(pc, ex), py = D3.Dot(pc, ey);
            if (px * px + py * py >= a * a) continue;
            var other = _sheet[i] == -(j + 1);
            _sheet[i] = other ? 1 : -(j + 1);
            Events.Add(other
                ? $"{_b[i].Name} came back through {_b[j].Name}'s ring disc at film time {t:0.###} s, to r > 0."
                : $"{_b[i].Name} passed through {_b[j].Name}'s ring disc at film time {t:0.###} s, into the r < 0 side, where gravity repels.");
        }
    }

    int Nearest(int i)
    {
        var best = -1; var bd = double.MaxValue;
        for (var j = 0; j < _nb; j++) if (j != i && (_x[i] - _x[j]).Length is var d && d < bd) { bd = d; best = j; }
        return best;
    }

    /// <summary>At r ≈ 0 of a non-spinning hole, or on a spinning hole's ring itself (r ≈ 0 with x² + y² ≈ a²).</summary>
    bool AtSingularity(int i, double T)
    {
        var t = T / _c;
        for (var j = 0; j < _nb; j++)
        {
            if (j == i || Soft(i, j, t) > 0) continue;                // an extended body passes through (Ruling DB)
            var st = _b[j].At(t); var M = Mass(j, t); if (M <= 0) continue;
            var a = st.Spin * M;
            if (st.Radius > M + Math.Sqrt(Math.Max(M * M - a * a, 0))) continue;
            var d = _x[i] - _x[j]; var z = D3.Dot(d, st.Ez.Normalized);
            double w = D3.Dot(d, d) - a * a, r = Math.Sqrt(Math.Max(.5 * w + Math.Sqrt(.25 * w * w + a * a * z * z), 0));
            var rho = Math.Sqrt(Math.Max(D3.Dot(d, d) - z * z, 0));
            if (a <= 1e-9 ? r < .02 * M : r < .02 * M && Math.Abs(rho - a) < .03 * M) return true;
        }
        return false;
    }

    int[]? _holeOfArr;
    int[] _holeOf => _holeOfArr ??= Enumerable.Repeat(-1, _b.Length).ToArray();

    /// <summary>Hand a body to a hole once its centre is inside the hole's event horizon; stop it near r = 0.</summary>
    void Swallow()
    {
        var t = _T / _c;
        for (var i = 0; i < _b.Length; i++)
        {
            if (!Moves(i)) continue;
            for (var j = 0; j < _nb; j++)
            {
                if (j == i || _swallowed[j]) continue;
                var st = _b[j].At(t); var M = Mass(j, t); if (M <= 0) continue;
                var a = st.Spin * M; var rPlus = M + Math.Sqrt(Math.Max(M * M - a * a, 0));
                if (st.Radius > rPlus) continue;                          // not a hole
                if (i < _nb && !IsHole(i, t) && _b[i].At(t).Radius > rPlus) continue;   // an extended body wider than its horizon: never captured as a point (Ruling DB); a hole is a point by kind
                // a hole narrower than a throat passes through it like any body; a wider one engulfs the mouth
                if (i >= _nb && rPlus < _w[(i - _nb) >> 1].BOf(t)) continue;
                var d = _x[i] - _x[j];
                var ez = st.Ez.Normalized; var z = D3.Dot(d, ez);
                double w = D3.Dot(d, d) - a * a, r = Math.Sqrt(Math.Max(.5 * w + Math.Sqrt(.25 * w * w + a * a * z * z), 0));
                if (!_swallowed[i] && _sheet[i] == 1 && r < rPlus && Math.Abs(Mass(i, t)) <= M)
                {
                    var mi = Mass(i, t);
                    if (_b[j].Free && mi > 0) _u[j] = (_u[j] * M + _u[i] * mi) * (1 / (M + mi));
                    _extra[j] += mi; _swallowed[i] = true; _holeOf[i] = j;
                    if (i < _nb) for (var m = 0; m < _own[i].Length; m++) { _own[j][m] += _own[i][m]; _own[i][m] = 0; }   // its image is the hole's now
                    Events.Add($"{_b[i].Name} crossed {_b[j].Name}'s event horizon at film time {t:0.###} s{(mi > 0 ? $"; {_b[j].Name} is now {M + mi:0.###} M" : "")}.");
                }
                if (_swallowed[i] && _holeOf[i] == j)
                {
                    var rho = Math.Sqrt(Math.Max(D3.Dot(d, d) - z * z, 0));
                    var hit = a <= 1e-9 ? r < .02 * M : r < .02 * M && Math.Abs(rho - a) < .03 * M;   // r = 0, or the ring itself
                    if (hit) { _stopped[i] = true; Events.Add($"{_b[i].Name} reached {_b[j].Name}'s singularity at film time {t:0.###} s."); }
                }
            }
        }
    }
}
