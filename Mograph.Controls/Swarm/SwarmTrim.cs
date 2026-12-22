using System.Numerics;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>One station-keeping arm: where its thrust acts (craft metres, craft axes) and the way its thrust pushes
/// (unit; the exhaust goes the other way). Gimbal: how far off that axis its thrust can point (tan of the angle), for
/// the torque trims.</summary>
public readonly record struct TrimArm(D3 R, D3 Axis, double Gimbal = .35);

/// <summary>The arms' solution (Ruling 40): each arm's thrust (acceleration of the craft, m/s²), the force and torque the
/// solution did not cancel (m/s² and m²/s²), and each arm's start offset (s) at the pulse key.</summary>
public readonly record struct TrimResult(double[] Thrust, double ResidualForce, double ResidualTorque, double[] StartOffset);

/// <summary>
/// The kickback trims (John, 2026-12-21). Each arm takes a slightly different share of the pulse's recoil because it
/// trims to hold the craft (and the mouth) against the local tide and gravity: a small force/torque balance, solved by
/// least squares over the arm sockets' thrust axes and clamped to each arm's maximum and rate, so the total force and
/// torque hold the craft on station while the pulse fires and the momentum cancels on average. Differences come from the
/// craft's station, attitude and the seeded arm layout, never from noise.
/// </summary>
public static class SwarmTrim
{
    /// <summary>The pulse's recoil (m/s²) at full `pulse`: the nominal thrust every station-keeping set shares.</summary>
    public const double PulseKick = .02;
    /// <summary>An arm's greatest thrust (m/s²) at full trim effort (v2's high-end electric propulsion).</summary>
    public const double MaxArm = .05;
    /// <summary>How much an arm's thrust may change per second (m/s³): a quick trim, but not an instantaneous one.</summary>
    public const double MaxRate = .5;
    /// <summary>Start offsets are ± this many milliseconds, scaled by effort.</summary>
    public const double MaxOffset = .030;

    static double Dot(D3 a, D3 b) => D3.Dot(a, b);
    static D3 Cross(D3 a, D3 b) => D3.Cross(a, b);

    /// <summary>Solve the small balance over the arms (positions and thrust axes in one frame), for the force and torque
    /// they must supply. Least squares (6 × n), 60 projected-gradient steps with the thrusts clamped to [0, max[i]]; the
    /// result is then limited by the rate it may change at, and deterministic.</summary>
    public static TrimResult Solve(IReadOnlyList<TrimArm> arms, D3 force, D3 torque, IReadOnlyList<double> max, IReadOnlyList<double> rate, int seed)
    {
        var n = arms.Count;
        // each arm: forward thrust, and two gimballed side thrusts (bounded by its gimbal angle)
        var m = 3 * n; var A = new double[6, m]; var lo = new double[m]; var hi = new double[m];
        for (var i = 0; i < n; i++)
        {
            var t = arms[i].Axis.Normalized; var armR = arms[i].R;
            var e1 = D3.Cross(t, Math.Abs(t.Z) < .9 ? new D3(0, 0, 1) : new D3(1, 0, 0)).Normalized; var e2 = D3.Cross(t, e1);
            for (var j = 0; j < 3; j++)
            {
                var d = j == 0 ? t : j == 1 ? e1 : e2;
                A[0, 3 * i + j] = d.X; A[1, 3 * i + j] = d.Y; A[2, 3 * i + j] = d.Z;
                var tau = Cross(armR, d); A[3, 3 * i + j] = tau.X; A[4, 3 * i + j] = tau.Y; A[5, 3 * i + j] = tau.Z;
                if (j == 0) { lo[3 * i] = 0; hi[3 * i] = max[i]; }
                else { lo[3 * i + j] = -arms[i].Gimbal * max[i]; hi[3 * i + j] = arms[i].Gimbal * max[i]; }
            }
        }
        // weights: a torque row counts as a force row over a 3 m lever arm, so force and torque are balanced together
        const double lever = 3;
        double[] b = [force.X, force.Y, force.Z, torque.X / lever, torque.Y / lever, torque.Z / lever];
        for (var i = 0; i < m; i++) { A[3, i] /= lever; A[4, i] /= lever; A[5, i] /= lever; }
        // the box-constrained least-squares problem ½ xᵀGx − cᵀx, solved coordinate by coordinate (it is small and convex)
        var G = new double[m, m]; var c = new double[m];
        for (var i = 0; i < m; i++)
        {
            for (var k = 0; k < 6; k++) c[i] += A[k, i] * b[k];
            for (var j = 0; j < m; j++) { double q = 0; for (var k = 0; k < 6; k++) q += A[k, i] * A[k, j]; G[i, j] = q; }
            G[i, i] += 1e-3;   // a tiny ridge: the least-effort trim (symmetric arms share equally, gimbals stay quiet)
        }
        // least squares with bounds: an active set over the clamped variables, each step an exact solve over the free
        // ones (a small dense system); the tiny ridge makes the free solution the least-effort one
        var state = new int[m];   // 0: free, −1: at its lower bound, +1: at its upper
        var x2 = new double[m];
        var free = new List<int>(); var rhs = new double[m];
        for (var iter = 0; iter < 8 * m + 8; iter++)
        {
            free.Clear();
            for (var i = 0; i < m; i++) if (state[i] == 0) free.Add(i);
            var nf = free.Count;
            var a = new double[nf, nf]; var b2 = new double[nf];
            for (var p = 0; p < nf; p++)
            {
                int i = free[p];
                for (var q = 0; q < nf; q++) a[p, q] = G[i, free[q]];
                double s = c[i]; for (var k = 0; k < m; k++) if (state[k] != 0) s -= G[i, k] * x2[k];
                b2[p] = s;
            }
            var sol = SolveLinear(a, b2);
            if (sol is null) break;
            bool inside = true; var alpha = 1.0; var block = -1; var toUpper = false;
            for (var p = 0; p < nf; p++)
            {
                int i = free[p];
                if (sol[p] < lo[i]) { inside = false; var den = sol[p] - x2[i]; if (den < 0) { var a2 = (lo[i] - x2[i]) / den; if (a2 < alpha) { alpha = a2; block = i; toUpper = false; } } }
                else if (sol[p] > hi[i]) { inside = false; var den = sol[p] - x2[i]; if (den > 0) { var a2 = (hi[i] - x2[i]) / den; if (a2 < alpha) { alpha = a2; block = i; toUpper = true; } } }
            }
            for (var p = 0; p < nf; p++) { int i = free[p]; x2[i] += alpha * (sol[p] - x2[i]); x2[i] = Math.Clamp(x2[i], lo[i], hi[i]); }
            if (!inside) { if (block < 0) break; state[block] = toUpper ? 1 : -1; x2[block] = toUpper ? hi[block] : lo[block]; continue; }
            // KKT: a clamped variable may be let free when the objective would fall
            var worst = 0.0; var pick = -1;
            for (var i = 0; i < m; i++)
            {
                if (state[i] == 0) continue;
                double g = -c[i]; for (var k = 0; k < m; k++) g += G[i, k] * x2[k];
                var want = state[i] < 0 ? -g : g;
                if (want > worst) { worst = want; pick = i; }
            }
            if (pick < 0 || worst < 1e-12) break;
            state[pick] = 0;
        }
        // an arm's effort is its thrust's magnitude (forward and gimbal together), kept inside its limit
        var x = new double[n];
        for (var i = 0; i < n; i++)
        {
            double mag = Math.Sqrt(x2[3 * i] * x2[3 * i] + x2[3 * i + 1] * x2[3 * i + 1] + x2[3 * i + 2] * x2[3 * i + 2]);
            if (mag > max[i] && mag > 0) { var sc = max[i] / mag; x2[3 * i] *= sc; x2[3 * i + 1] *= sc; x2[3 * i + 2] *= sc; mag = max[i]; }
            x[i] = mag;
        }
        var r = new double[6];
        var rf = Math.Sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2]); var rt = lever * Math.Sqrt(r[3] * r[3] + r[4] * r[4] + r[5] * r[5]);
        // the seeded layout: each arm's own limit and rate; the offsets spread the starts within ±30 ms, scaled by effort
        var rnd = new Random(seed);
        var off = new double[n];
        for (var i = 0; i < n; i++)
        {
            var effort = max[i] > 0 ? x[i] / max[i] : 0;
            off[i] = (rnd.NextDouble() * 2 - 1) * MaxOffset * Math.Clamp(effort, 0, 1);
            x[i] = Math.Min(x[i], rate[i]);
        }
        return new TrimResult(x, rf, rt, off);
    }

    /// <summary>Gaussian elimination with partial pivoting; null when the system is singular.</summary>
    static double[]? SolveLinear(double[,] a, double[] b)
    {
        var n = b.Length; if (n == 0) return [];
        var m = new double[n, n + 1];
        for (var i = 0; i < n; i++) { for (var j = 0; j < n; j++) m[i, j] = a[i, j]; m[i, n] = b[i]; }
        for (var c = 0; c < n; c++)
        {
            var p = c; for (var r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
            if (Math.Abs(m[p, c]) < 1e-14) return null;
            if (p != c) for (var k = c; k <= n; k++) (m[c, k], m[p, k]) = (m[p, k], m[c, k]);
            for (var r = 0; r < n; r++)
            {
                if (r == c) continue;
                var f = m[r, c] / m[c, c];
                for (var k = c; k <= n; k++) m[r, k] -= f * m[c, k];
            }
        }
        var x = new double[n]; for (var i = 0; i < n; i++) x[i] = m[i, n] / m[i, i];
        return x;
    }

    /// <summary>An arm's maximum thrust and rate, from the seeded layout (each arm a little different: ±10 %).</summary>
    public static (double[] Max, double[] Rate) Limits(int n, int seed)
    {
        var rnd = new Random(seed * 7919 + 13);
        var max = new double[n]; var rate = new double[n];
        for (var i = 0; i < n; i++) { max[i] = MaxArm * (1 + .1 * (2 * rnd.NextDouble() - 1)); rate[i] = MaxRate * (1 + .1 * (2 * rnd.NextDouble() - 1)); }
        return (max, rate);
    }

    /// <summary>The arms of a craft in craft axes: its pod/RCS sockets' positions and the way they push (opposite the
    /// exhaust). Main engines are not station-keeping arms.</summary>
    public static List<TrimArm> Arms(KeystoneAsset a, Matrix4x4[] pose)
    {
        var arms = new List<TrimArm>();
        foreach (var so in a.Nozzles.Where(s => s.Kind == "pod" && s.Name != "dock_service"))
        {
            var m = pose[a.PartOfJoint(so.Joint)];
            arms.Add(new TrimArm(D3.From(Vector3.Transform(so.Local, m)), D3.From(-Vector3.Normalize(Vector3.TransformNormal(so.Axis, m)))));
        }
        return arms;
    }

    /// <summary>A crew's arm trims at one clip time: the external acceleration the station-keeping must cancel (tide and
    /// the mouth's motion, craft frame, m/s²), the pulse's recoil on its axis, and the torque they make about the craft's
    /// centre. The pulse fires along the nose from the emitter; its recoil is the nominal share, the trim the correction.</summary>
    public static TrimResult ForCraft(IReadOnlyList<TrimArm> arms, D3 nose, D3 external, double pulse, D3 emitter, int seed, D3 tideTorque = default)
    {
        var (max, rate) = Limits(arms.Count, seed);
        // the recoil is aft (−nose), so the arms push forward (+nose) to hold the craft; the tide is cancelled as well
        var force = new D3(nose.X * PulseKick * pulse - external.X, nose.Y * PulseKick * pulse - external.Y, nose.Z * PulseKick * pulse - external.Z);
        var recoil = new D3(-nose.X * PulseKick * pulse, -nose.Y * PulseKick * pulse, -nose.Z * PulseKick * pulse);
        var torque = Cross(emitter, recoil) * -1 + tideTorque;
        return Solve(arms, force, torque, max, rate, seed);
    }
}
