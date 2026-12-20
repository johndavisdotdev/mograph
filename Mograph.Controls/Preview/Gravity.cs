using System.Numerics;
using System.Runtime.InteropServices;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview;

// Gravity is part of the engine: every mesh with mass is a body. Units are geometric (G = c = 1), so a mass is a length
// in scene units and coordinate time T is measured in scene units too; film seconds are T divided by the light speed.
//
// One body is exact: the Kerr metric in Kerr–Schild Cartesian coordinates, g = η + f l⊗l, with
//   r⁴ − (x² + y² + z² − a²) r² − a² z² = 0,  f = 2Mr³/(r⁴ + a²z²),
//   l = (1, (rx + ay)/(r² + a²), (ry − ax)/(r² + a²), z/r)        (ingoing: covers our universe, the region between the
//                                                                 horizons and the region inside the inner horizon)
//   l = (1, −(rx − ay)/(r² + a²), −(ry + ax)/(r² + a²), −z/r)     (outgoing: the time reverse, which covers a white hole
//                                                                 and the universe it opens into)
// The horizons are where Δ = r² − 2Mr + a² = 0: r± = M ± √(M² − a²). The outer one is the event horizon; the inner one,
// r−, is the Cauchy horizon. Inside it r can pass through the disc spanned by the ring singularity to r < 0, where
// f < 0 (gravity repels) and, close to the ring, g_φφ = r² + a² + 2Ma² sin²θ / r < 0: the circles of constant t, r and θ
// are closed timelike curves. A worldline that leaves r < r− outward cannot return to the ingoing chart's region it came
// from: it comes out of the inner horizon of a white hole, in the outgoing chart, and on into a new universe.
//
// Several bodies are superposed, g = η + Σ f_i l_i⊗l_i: exact for one, the usual approximation for more (accurate away
// from close pairs). Inside a body that has not collapsed its mass falls off as (r/R)³.

[StructLayout(LayoutKind.Sequential)]
internal struct GpuBody { public Vector4 C, Ex, Ey, Ez, K; }   // matches Body in Kerr.metal

[StructLayout(LayoutKind.Sequential)]
internal struct GpuDisk { public Vector4 A, B, C; }             // matches Disk in Kerr.metal (C.x: 1 for a solved disk)

/// <summary>A massive mesh at one moment: centre, axes (z = spin axis), mass, spin parameter a = spin × M, size R.</summary>
public sealed record GravityBody(string LayerId, Vector3 Centre, Vector3 Ex, Vector3 Ey, Vector3 Ez, double M, double A, double R)
{
    /// <summary>Event (outer) horizon radius r₊ and Cauchy (inner) horizon radius r₋.</summary>
    public double RPlus => M + Math.Sqrt(Math.Max(M * M - A * A, 0));
    public double RMinus => M - Math.Sqrt(Math.Max(M * M - A * A, 0));
    /// <summary>Smaller than its own horizon: a black hole.</summary>
    public bool IsHole => M > 0 && R <= RPlus;
    /// <summary>Prograde innermost stable circular orbit.</summary>
    public double Isco
    {
        get
        {
            if (M <= 0) return 0;
            var a = A / M;
            var z1 = 1 + Math.Cbrt(1 - a * a) * (Math.Cbrt(1 + a) + Math.Cbrt(1 - a));
            var z2 = Math.Sqrt(3 * a * a + z1 * z1);
            return M * (3 + z2 - Math.Sqrt((3 - z1) * (3 + z1 + 2 * z2)));
        }
    }
    public Vector3 ToLocal(Vector3 x) { var d = x - Centre; return new(Vector3.Dot(d, Ex), Vector3.Dot(d, Ey), Vector3.Dot(d, Ez)); }

    internal GpuBody Gpu() => new()
    {
        C = new Vector4(Centre, (float)M), Ex = new Vector4(Ex, (float)A), Ey = new Vector4(Ey, (float)R), Ez = new Vector4(Ez, IsHole ? 1 : 0),
        K = new Vector4((float)RPlus, (float)Isco, (float)(M > 0 ? A / M : 0), (float)RMinus),
    };
}

/// <summary>Where the camera is in the maximally extended spacetime: which chart, which universe, which sheet.</summary>
/// <summary>Carry: where the camera's keyed pose really is once its path has gone through wormholes (the identity
/// until then); TimeShift: how much later (film seconds) the side it is now on is than the side it started on.</summary>
public readonly record struct CameraPlace(int Chart, int ChartBody, int Universe, int Sheet, double ProperTime, bool Superluminal, string Where, Matrix4x4 Carry, double TimeShift)
{
    public static CameraPlace Outside => new(1, -1, 0, 1, 0, false, "", Matrix4x4.Identity, 0);
}

public static class Gravity
{
    /// <summary>The Kerr–Schild radius r ≥ 0 at a point in a body's own axes.</summary>
    public static double KsR(Vector3 q, double a)
    {
        double a2 = a * a, z2 = (double)q.Z * q.Z, w = (double)q.X * q.X + (double)q.Y * q.Y + z2 - a2;
        var r2 = .5 * w + Math.Sqrt(.25 * w * w + a2 * z2);
        return Math.Sqrt(Math.Max(r2, 0));
    }

    /// <summary>
    /// g(v, v) for a 4-vector v = (vᵀ, v) at x under the superposed metric, with the camera's chart and sheet: the
    /// chart body is described by the outgoing chart when chart = −1, and `sheet` = −(i + 1) puts body i at r &lt; 0.
    /// </summary>
    public static double Norm(IReadOnlyList<GravityBody> bodies, Vector3 x, double vt, Vector3 v, int chart = 1, int chartBody = -1, int sheet = 1)
    {
        var n = -vt * vt + (double)v.LengthSquared();
        for (var i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i]; if (b.M <= 0) continue;
            var (f, l) = Ks(b, x, chart == -1 && i == chartBody, sheet == -(i + 1));
            var lv = vt * 1 + Vector3.Dot(l, v);
            n += f * lv * lv;
        }
        return n;
    }

    /// <summary>f and the spatial part of l for one body at x (l_T = 1), in world axes.</summary>
    public static (double F, Vector3 L) Ks(GravityBody b, Vector3 x, bool outgoing = false, bool negative = false)
    {
        var q = b.ToLocal(x); var a = outgoing ? -b.A : b.A;
        var r = KsR(q, a); if (negative) r = -r;
        if (Math.Abs(r) < 1e-9) r = 1e-9;
        var den = r * r + a * a;
        var f = 2 * b.M * r * r * r / (r * r * r * r + a * a * q.Z * q.Z);
        if (!b.IsHole && !negative && r < b.R) f *= r * r * r / (b.R * b.R * b.R);
        var k = new Vector3((float)((r * q.X + a * q.Y) / den), (float)((r * q.Y - a * q.X) / den), (float)(q.Z / r));
        if (outgoing) k = -k;
        return (f, k.X * b.Ex + k.Y * b.Ey + k.Z * b.Ez);
    }

    /// <summary>
    /// Follow the camera's path from film time 0 to <paramref name="t"/> through the bodies (as they are now): count its
    /// crossings of each hole's ring disc (to the r &lt; 0 sheet and back) and of the inner horizon (out of r &lt; r₋ into a
    /// white hole and a new universe), and add up its proper time dτ = √(−g(V, V)) dt with V = (1, dx/dT). Where the
    /// path reaches a wormhole's mid-throat sphere it goes on from the other mouth's: from then on the keyed pose is
    /// carried by the rigid motion that takes the crossing point and directions to the ones they are joined to.
    /// <para>A camera that rides a body (<paramref name="rides"/>: the body's n-th crossing, counted from 0, given the
    /// film time the camera's own path made its n-th) is carried instead by the body's own map when it goes through the
    /// same mouth: it is rigidly fixed to the body, so it crosses with it and its offset stays rigid in the body's frame.
    /// Its crossing is still found on its own path, which is unbroken in the chart it started in, so it changes charts
    /// where it reaches mid-throat itself. A crossing the body does not make is taken by the path's own map.</para>
    /// </summary>
    public static CameraPlace Track(IReadOnlyList<GravityBody> bodies, Func<double, Vector3> path, double t, double lightSpeed, bool moving,
        IReadOnlyList<WormholeState>? wormholes = null, Func<double, IReadOnlyList<WormholeState>>? wormholesAt = null,
        Func<int, double, Crossing?>? rides = null)
    {
        // the wormholes as they are now, or (given wormholesAt) as they were at each moment of the path: a mouth that has
        // since moved on was still where the path met it
        IReadOnlyList<WormholeState> ws = wormholes ?? [];
        var holes = Enumerable.Range(0, bodies.Count).Where(i => bodies[i].IsHole).ToList();
        int chart = 1, chartBody = -1, universe = 0, sheet = 1; double tau = 0; var fast = false;
        var inside = new Dictionary<int, bool>();           // r < r₋ on the positive sheet, per hole
        var carry = Rigid.Identity; double shift = 0; var through = new List<int>();   // mouths entered (2 × wormhole + side), net
        var crossings = 0;                                  // the path's crossings so far (for rides)
        var a0 = path(0); var p0 = a0;                      // the keyed position, and where that really is
        // far from every mouth (50 throat radii) a wormhole is a point mass at most: the cheap norm, with the mouths' masses
        bool Near(Vector3 x)
        {
            foreach (var w in ws) for (var sd = 0; sd < 2; sd++) if ((D3.From(x) - w.Mouth(sd).C).Length < 50 * w.B) return true;
            return false;
        }
        IReadOnlyList<GravityBody> WithMouths()
        {
            if (!ws.Any(w => w.A.Mass > 0 || w.Bm.Mass > 0)) return bodies;
            var o = bodies.ToList();
            foreach (var w in ws) for (var sd = 0; sd < 2; sd++)
                if (w.Mouth(sd) is { Mass: > 0 } m) o.Add(new GravityBody(w.LayerId, m.C.ToVector3(), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, m.Mass, 0, w.B));
            return o;
        }
        IReadOnlyList<GravityBody>? far = null;
        double G(Vector3 x, Vector3 v) => ws.Count > 0 && chart == 1 && sheet == 1 && Near(x)
            ? Wormholes.Norm(ws, bodies, D3.From(x), 1, D3.From(v)) : Norm(ws.Count > 0 ? far ??= WithMouths() : bodies, x, 1, v, chart, chartBody, sheet);
        foreach (var i in holes) inside[i] = KsR(bodies[i].ToLocal(p0), bodies[i].A) < bodies[i].RMinus;
        if (moving && t > 0 && (lightSpeed > 0 || ws.Count > 0 || wormholesAt is not null))
        {
            var steps = (int)Math.Clamp(t * 240, 1, 20000); var dt = t / steps;
            FrameProfile.Count("track.steps", steps);
            for (var s = 1; s <= steps; s++)
            {
                if (wormholesAt is not null) { ws = wormholesAt(s * dt); far = null; }
                var a1 = path(s * dt); var p1 = ws.Count > 0 ? carry.Point(D3.From(a1)).ToVector3() : a1;
                var crossed = false;
                if (ws.Count > 0 && Wormholes.Enters(ws, D3.From(p0), D3.From(p1), out var wi, out var side, out var xc))
                {
                    // riding a body that went (or will go) through this same mouth: carried by the body's map
                    carry = (rides?.Invoke(crossings, s * dt) is { } bc && bc.Side == side && bc.Throat.LayerId == ws[wi].LayerId
                        ? Rigid.Through(bc.Throat, bc.Side, bc.At) : Rigid.Through(ws[wi], side, xc)).After(carry);
                    crossings++;
                    shift += side == 0 ? ws[wi].Offset : -ws[wi].Offset;
                    var m = 2 * wi + side;
                    if (through.Count > 0 && through[^1] == (m ^ 1)) through.RemoveAt(through.Count - 1); else through.Add(m);
                    p1 = carry.Point(D3.From(a1)).ToVector3(); p0 = p1; crossed = true;
                }
                foreach (var i in holes)
                {
                    var b = bodies[i];
                    Vector3 q0 = b.ToLocal(p0), q1 = b.ToLocal(p1);
                    if (b.A > 0 && (q0.Z >= 0) != (q1.Z >= 0))
                    {
                        var u = q0.Z / (q0.Z - q1.Z); var qs = Vector3.Lerp(q0, q1, u);
                        if (qs.X * qs.X + qs.Y * qs.Y < b.A * b.A) sheet = sheet == -(i + 1) ? 1 : -(i + 1);
                    }
                    if (sheet == -(i + 1)) continue;
                    var nowIn = KsR(q1, b.A) < b.RMinus;
                    if (inside[i] && !nowIn)
                    {
                        // out through the inner horizon: in the ingoing chart a future-directed path cannot do this, so
                        // it leaves through the other branch, into the white hole of the next universe
                        if (chart == 1 || chartBody != i) { chart = -1; chartBody = i; universe++; }
                        else chart = 1;
                    }
                    else if (!inside[i] && nowIn && chart == -1 && chartBody == i) chart = 1;   // back into the ingoing description
                    inside[i] = nowIn;
                }
                if (lightSpeed > 0)
                {
                    var v = (crossed || !carry.IsIdentity ? carry.Vector(D3.From(a1 - a0)).ToVector3() : a1 - a0) / (float)(dt * lightSpeed);
                    var g = G((p0 + p1) * .5f, v);
                    if (g < 0) tau += Math.Sqrt(-g) * dt; else fast = true;
                }
                p0 = p1; a0 = a1;
            }
        }
        else if (lightSpeed > 0 || !moving)
        {
            var g = G(p0, Vector3.Zero);
            tau = g < 0 ? Math.Sqrt(-g) * t : 0;
        }
        var where = "";
        foreach (var i in holes)
        {
            var b = bodies[i]; var r = KsR(b.ToLocal(p0), b.A);
            if (sheet == -(i + 1)) { where = "  through the ring: r < 0, gravity repels"; break; }
            if (r < b.RMinus) { where = chart == -1 && chartBody == i ? "  inside a white hole's inner horizon" : "  inside the Cauchy horizon"; break; }
            if (r < b.RPlus) { where = chart == -1 && chartBody == i ? "  inside a white hole" : "  inside the event horizon"; break; }
        }
        if (universe > 0) where += $"  · universe {universe + 1}";
        if (ws.Count > 0 && where == "" && Wormholes.InsideBall(ws, D3.From(p0), out _) is var ball and >= 0) where = $"  in the throat of wormhole {ball + 1}";
        if (through.Count > 0) where += $"  · through wormhole {through[^1] / 2 + 1}" + (through.Count > 1 ? $" ({through.Count} deep)" : "");
        return new CameraPlace(chart, chartBody, universe, sheet, tau, fast, where, carry.ToMatrix(), shift);
    }
}

/// <summary>
/// The numerical mode's field, for high-quality renders: the geometry of one moment of time symmetry, solved from the
/// Einstein constraint equations. The metric is ds² = −α²dt² + ψ⁴(dx² + dy² + dz²); with no momentum the Hamiltonian
/// constraint is ∇²ψ = −2π ψ⁵ ρ and maximal slicing gives the lapse from ∇²(αψ) = 2π αψ⁵ ρ (dust: no pressure). With
/// the density held fixed that equation can run away (it has no unique solution for compact bodies), so, as is
/// standard, the conformally scaled density ρ̃ = ψ⁶ρ is the one given: ∇²ψ = −2π ρ̃ / ψ and ∇²(αψ) = 2π αψ ρ̃ / ψ², which
/// have exactly one solution. Black holes are punctures: ψ = 1 + Σ M/(2r) + … (Brill–Lindquist, an exact solution for any
/// number of holes at rest), and the other bodies are uniform spheres with ρ̃ = 3M/(4πR³). Writing φ for each sphere's
/// Newtonian solution of ∇²φ = −2πρ̃, ψ = 1 + Σ_holes M/(2r) + Σ φ + u and αψ = 1 − Σ_holes M/(2r) − Σ φ + w, and the
/// solver finds the nonlinear remainders u and w on a grid (zero at its edges) by red–black Gauss–Seidel relaxation:
///   ∇²u = −2πρ̃ (1/ψ − 1),   ∇²w = 2πρ̃ (αψ/ψ² − 1).
/// The kernel adds the analytic terms back and traces light by Fermat's principle with index n = ψ²/α. Spin is not part
/// of this data (it would need extrinsic curvature): spinning holes are traced as if at rest.
/// </summary>
public sealed class FieldSolver
{
    public Vector3 Lo; public float H; public int N;
    public Vector2[] Grid = [];
    string _key = "";

    /// <summary>Solve again if the bodies changed. Returns false when there is no matter to solve for (punctures only).</summary>
    public bool Solve(IReadOnlyList<GravityBody> bodies, int n)
    {
        var key = n + ";" + string.Join(";", bodies.Select(b => $"{b.Centre}{b.M}{b.R}{b.IsHole}"));
        if (key == _key && N > 0) return true;
        var ok = SolveOn(bodies, n, null, 0);
        _key = ok ? key : "";
        return ok;
    }

    /// <summary>The solved remainders (u, w) at a point, trilinear; zero outside the grid.</summary>
    public Vector2 Sample(Vector3 x)
    {
        if (N < 2) return default;
        var q = (x - Lo) / H; float m = N - 1;
        if (q.X < 0 || q.Y < 0 || q.Z < 0 || q.X > m || q.Y > m || q.Z > m) return default;
        int i = Math.Min((int)q.X, N - 2), j = Math.Min((int)q.Y, N - 2), k = Math.Min((int)q.Z, N - 2);
        float fx = q.X - i, fy = q.Y - j, fz = q.Z - k;
        Vector2 G(int a, int b, int c) => Grid[((k + c) * N + (j + b)) * N + (i + a)];
        var c00 = Vector2.Lerp(G(0, 0, 0), G(1, 0, 0), fx); var c10 = Vector2.Lerp(G(0, 1, 0), G(1, 1, 0), fx);
        var c01 = Vector2.Lerp(G(0, 0, 1), G(1, 0, 1), fx); var c11 = Vector2.Lerp(G(0, 1, 1), G(1, 1, 1), fx);
        return Vector2.Lerp(Vector2.Lerp(c00, c10, fy), Vector2.Lerp(c01, c11, fy), fz);
    }

    bool SolveOn(IReadOnlyList<GravityBody> bodies, int n, Vector3? fixedLo, float fixedExt)
    {
        var matter = bodies.Where(b => b.M > 0 && !b.IsHole).ToList();
        if (matter.Count == 0) { N = 0; Grid = []; return false; }
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var b in matter) { lo = Vector3.Min(lo, b.Centre - new Vector3((float)b.R * 2.5f)); hi = Vector3.Max(hi, b.Centre + new Vector3((float)b.R * 2.5f)); }
        var size = hi - lo; var ext = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        Lo = (lo + hi) * .5f - new Vector3(ext * .5f);
        if (fixedLo is { } flo) { Lo = flo; ext = fixedExt; }
        N = n; H = ext / (n - 1);
        var holes = bodies.Where(b => b.IsHole).ToList();
        int nn = n * n * n;
        var rho = new float[nn]; var psi0 = new float[nn]; var aps0 = new float[nn];
        Parallel.For(0, n, k =>
        {
            for (var j = 0; j < n; j++)
                for (var i = 0; i < n; i++)
                {
                    var x = Lo + new Vector3(i, j, k) * H; var id = (k * n + j) * n + i;
                    double ps = 1, ap = 1, rh = 0;
                    foreach (var b in holes) { var r = Math.Max((x - b.Centre).Length(), H * .5); ps += b.M / (2 * r); ap -= b.M / (2 * r); }
                    foreach (var b in matter)
                    {
                        var r = (x - b.Centre).Length();
                        var phi = r >= b.R ? b.M / (2 * r) : b.M * (3 * b.R * b.R - r * r) / (4 * b.R * b.R * b.R);
                        ps += phi; ap -= phi;
                        if (r < b.R) rh += 3 * b.M / (4 * Math.PI * b.R * b.R * b.R);
                    }
                    rho[id] = (float)rh; psi0[id] = (float)ps; aps0[id] = (float)ap;
                }
        });
        // coarse to fine: a half-resolution solution, interpolated, starts the relaxation close to the answer
        var u = new float[nn]; var w = new float[nn];
        var iterations = 600;
        if (n > 40)
        {
            var coarse = new FieldSolver();
            if (coarse.SolveOn(bodies, (n + 1) / 2, Lo, ext))
                Parallel.For(0, n, k =>
                {
                    for (var j = 0; j < n; j++)
                        for (var i = 0; i < n; i++)
                        {
                            var v = coarse.Sample(Lo + new Vector3(i, j, k) * H);
                            u[(k * n + j) * n + i] = v.X; w[(k * n + j) * n + i] = v.Y;
                        }
                });
            iterations = 150;
        }
        Relax(n, H, rho, psi0, aps0, u, w, iterations);
        Grid = new Vector2[nn];
        for (var id = 0; id < nn; id++) Grid[id] = new Vector2(u[id], w[id]);
        return true;
    }

    /// <summary>Red–black Gauss–Seidel sweeps of ∇²u = −2πρ̃(1/ψ − 1), ∇²w = 2πρ̃(αψ/ψ² − 1), zero on the boundary.</summary>
    static void Relax(int n, float h, float[] rho, float[] psi0, float[] aps0, float[] u, float[] w, int iterations)
    {
        var h2 = h * h;
        for (var iter = 0; iter < iterations; iter++)
        {
            float maxd = 0; object gate = new();
            for (var colour = 0; colour < 2; colour++)
                Parallel.For(1, n - 1, () => 0f, (k, _, local) =>
                {
                    for (var j = 1; j < n - 1; j++)
                        for (var i = 1 + ((j + k + colour) & 1); i < n - 1; i += 2)
                        {
                            var id = (k * n + j) * n + i;
                            var ps = psi0[id] + u[id]; var ap = aps0[id] + w[id];
                            var su = -2 * MathF.PI * rho[id] * (1 / ps - 1);
                            var sw = 2 * MathF.PI * rho[id] * (ap / (ps * ps) - 1);
                            var nu = (u[id - 1] + u[id + 1] + u[id - n] + u[id + n] + u[id - n * n] + u[id + n * n] - h2 * su) / 6;
                            var nw = (w[id - 1] + w[id + 1] + w[id - n] + w[id + n] + w[id - n * n] + w[id + n * n] - h2 * sw) / 6;
                            local = MathF.Max(local, MathF.Abs(nu - u[id]) + MathF.Abs(nw - w[id]));
                            u[id] = nu; w[id] = nw;
                        }
                    return local;
                }, local => { lock (gate) maxd = MathF.Max(maxd, local); });
            if (iter > 20 && maxd < 1e-7f) break;
        }
    }
}
