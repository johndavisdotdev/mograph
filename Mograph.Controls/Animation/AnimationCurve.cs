using Avalonia.Media;

namespace Mograph.Controls.Animation;

/// <summary>How a key moves to the next one. Belongs to the key at the start of the segment.</summary>
public enum CurveInterpolation
{
    /// <summary>Keep this key's value until the next key.</summary>
    Hold,
    Linear,
    /// <summary>Automatic cubic Hermite with Catmull–Rom tangents scaled by segment length (no handles to edit).</summary>
    Smooth,
    /// <summary>Cubic Bézier: this key's out handle and the next key's in handle.</summary>
    Bezier,
    /// <summary>Quadratic Bézier: one control point, this key's out handle.</summary>
    Quadratic,
}

/// <summary>A handle as an offset from its key: seconds and value units.</summary>
public readonly record struct CurveHandle(double Dt, double Dv);

public sealed class CurveKey
{
    public double Time { get; set; }
    public double Value { get; set; }
    /// <summary>The outgoing segment's interpolation.</summary>
    public CurveInterpolation Interpolation { get; set; } = CurveInterpolation.Smooth;
    /// <summary>Used when the previous key's segment is <see cref="CurveInterpolation.Bezier"/>.</summary>
    public CurveHandle In { get; set; }
    /// <summary>Used when this key's segment is <see cref="CurveInterpolation.Bezier"/> or <see cref="CurveInterpolation.Quadratic"/>.</summary>
    public CurveHandle Out { get; set; }

    public CurveKey Clone() => (CurveKey)MemberwiseClone();
}

/// <summary>One animated scalar property: keys sorted by time, evaluated per segment.</summary>
public sealed class AnimationCurve
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public Color Color { get; set; } = Colors.White;
    public bool Visible { get; set; } = true;
    public List<CurveKey> Keys { get; } = [];

    public void Sort() => Keys.Sort((a, b) => a.Time.CompareTo(b.Time));

    /// <summary>The value at a time; held before the first key and after the last. NaN with no keys.</summary>
    public double Evaluate(double t)
    {
        var n = Keys.Count;
        if (n == 0) return double.NaN;
        if (n == 1 || t <= Keys[0].Time) return Keys[0].Value;
        if (t >= Keys[n - 1].Time) return Keys[n - 1].Value;
        var i = SegmentAt(t);
        return EvaluateSegment(i, t);
    }

    /// <summary>Index of the key starting the segment that contains <paramref name="t"/>.</summary>
    public int SegmentAt(double t)
    {
        int lo = 0, hi = Keys.Count - 1;
        while (hi - lo > 1) { var mid = (lo + hi) / 2; if (Keys[mid].Time <= t) lo = mid; else hi = mid; }
        return lo;
    }

    /// <summary>Catmull–Rom slope at a key; the end keys take the slope of their one segment.</summary>
    public double SmoothSlope(int i)
    {
        var n = Keys.Count;
        if (n < 2) return 0;
        var a = Keys[Math.Max(0, i - 1)]; var b = Keys[Math.Min(n - 1, i + 1)];
        if (i == 0) a = Keys[0];
        return (b.Value - a.Value) / Math.Max(1e-6, b.Time - a.Time);
    }

    double EvaluateSegment(int i, double t)
    {
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        var h = k1.Time - k0.Time;
        if (h <= 1e-9) return k1.Value;
        var u = (t - k0.Time) / h;
        switch (k0.Interpolation)
        {
            case CurveInterpolation.Hold: return k0.Value;
            case CurveInterpolation.Linear: return k0.Value + (k1.Value - k0.Value) * u;
            case CurveInterpolation.Smooth:
            {
                double m0 = SmoothSlope(i) * h, m1 = SmoothSlope(i + 1) * h;
                double u2 = u * u, u3 = u2 * u;
                return (2 * u3 - 3 * u2 + 1) * k0.Value + (u3 - 2 * u2 + u) * m0 + (-2 * u3 + 3 * u2) * k1.Value + (u3 - u2) * m1;
            }
            case CurveInterpolation.Quadratic:
            {
                var (ct, cv) = QuadControl(i);
                var s = Solve(x => Quad(k0.Time, ct, k1.Time, x), t);
                return Quad(k0.Value, cv, k1.Value, s);
            }
            default:
            {
                var (p1t, p1v, p2t, p2v) = BezierControls(i);
                var s = Solve(x => Cubic(k0.Time, p1t, p2t, k1.Time, x), t);
                return Cubic(k0.Value, p1v, p2v, k1.Value, s);
            }
        }
    }

    /// <summary>Bézier control points for segment i, with handle times clamped inside the segment so time stays monotonic.</summary>
    public (double P1t, double P1v, double P2t, double P2v) BezierControls(int i)
    {
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        var p1t = Math.Clamp(k0.Time + k0.Out.Dt, k0.Time, k1.Time);
        var p2t = Math.Clamp(k1.Time + k1.In.Dt, k0.Time, k1.Time);
        return (p1t, k0.Value + k0.Out.Dv, p2t, k1.Value + k1.In.Dv);
    }

    public (double Ct, double Cv) QuadControl(int i)
    {
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        return (Math.Clamp(k0.Time + k0.Out.Dt, k0.Time, k1.Time), k0.Value + k0.Out.Dv);
    }

    static double Cubic(double a, double b, double c, double d, double s)
    {
        var r = 1 - s;
        return r * r * r * a + 3 * r * r * s * b + 3 * r * s * s * c + s * s * s * d;
    }
    static double Quad(double a, double b, double c, double s) { var r = 1 - s; return r * r * a + 2 * r * s * b + s * s * c; }

    /// <summary>Parameter s in [0, 1] where a monotonic x(s) reaches <paramref name="target"/>.</summary>
    static double Solve(Func<double, double> x, double target)
    {
        double lo = 0, hi = 1;
        for (var it = 0; it < 30; it++) { var mid = (lo + hi) / 2; if (x(mid) < target) lo = mid; else hi = mid; }
        return (lo + hi) / 2;
    }

    /// <summary>Insert or replace the key at a time (within half a frame at 30 fps).</summary>
    public CurveKey SetKey(double time, double value, CurveInterpolation? interpolation = null)
    {
        var hit = Keys.FirstOrDefault(k => Math.Abs(k.Time - time) < 0.5 / 30);
        if (hit is not null) { hit.Value = value; return hit; }
        var key = new CurveKey { Time = time, Value = value, Interpolation = interpolation ?? InterpolationAround(time) };
        Keys.Add(key); Sort();
        return key;
    }

    CurveInterpolation InterpolationAround(double t) =>
        Keys.Count == 0 ? CurveInterpolation.Smooth : Keys[Math.Clamp(SegmentAt(t), 0, Keys.Count - 1)].Interpolation;

    /// <summary>
    /// Add a key on the curve without changing its shape where that is exact: Bézier and quadratic segments are split
    /// with de Casteljau, linear and hold segments are unchanged by construction; smooth segments re-derive their tangents.
    /// </summary>
    public CurveKey InsertOnCurve(double t)
    {
        if (Keys.Count < 2 || t <= Keys[0].Time || t >= Keys[^1].Time) return SetKey(t, Evaluate(t));
        var i = SegmentAt(t);
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        var key = new CurveKey { Time = t, Value = Evaluate(t), Interpolation = k0.Interpolation };
        if (k0.Interpolation == CurveInterpolation.Bezier)
        {
            var (p1t, p1v, p2t, p2v) = BezierControls(i);
            var s = Solve(x => Cubic(k0.Time, p1t, p2t, k1.Time, x), t);
            (double, double) L((double t, double v) a, (double t, double v) b) => (a.t + (b.t - a.t) * s, a.v + (b.v - a.v) * s);
            var a0 = (k0.Time, k0.Value); var a1 = (p1t, p1v); var a2 = (p2t, p2v); var a3 = (k1.Time, k1.Value);
            var b0 = L(a0, a1); var b1 = L(a1, a2); var b2 = L(a2, a3);
            var c0 = L(b0, b1); var c1 = L(b1, b2);
            var d = L(c0, c1);
            k0.Out = new CurveHandle(b0.Item1 - k0.Time, b0.Item2 - k0.Value);
            key.Time = d.Item1; key.Value = d.Item2;
            key.In = new CurveHandle(c0.Item1 - d.Item1, c0.Item2 - d.Item2);
            key.Out = new CurveHandle(c1.Item1 - d.Item1, c1.Item2 - d.Item2);
            k1.In = new CurveHandle(b2.Item1 - k1.Time, b2.Item2 - k1.Value);
        }
        else if (k0.Interpolation == CurveInterpolation.Quadratic)
        {
            var (ct, cv) = QuadControl(i);
            var s = Solve(x => Quad(k0.Time, ct, k1.Time, x), t);
            var q0 = (t: k0.Time + (ct - k0.Time) * s, v: k0.Value + (cv - k0.Value) * s);
            var q1 = (t: ct + (k1.Time - ct) * s, v: cv + (k1.Value - cv) * s);
            var r = (t: q0.t + (q1.t - q0.t) * s, v: q0.v + (q1.v - q0.v) * s);
            k0.Out = new CurveHandle(q0.t - k0.Time, q0.v - k0.Value);
            key.Time = r.t; key.Value = r.v;
            key.Out = new CurveHandle(q1.t - r.t, q1.v - r.v);
        }
        Keys.Insert(i + 1, key);
        return key;
    }

    /// <summary>Change a key's outgoing interpolation, seeding handles from the smooth shape so the curve does not jump.</summary>
    public void SetInterpolation(CurveKey key, CurveInterpolation mode)
    {
        var i = Keys.IndexOf(key);
        if (i < 0 || key.Interpolation == mode) { if (i >= 0) key.Interpolation = mode; return; }
        if (i < Keys.Count - 1)
        {
            var next = Keys[i + 1]; var h = next.Time - key.Time;
            double m0 = SmoothSlope(i), m1 = SmoothSlope(i + 1);
            if (mode == CurveInterpolation.Bezier)
            {
                key.Out = new CurveHandle(h / 3, m0 * h / 3);
                next.In = new CurveHandle(-h / 3, -m1 * h / 3);
            }
            else if (mode == CurveInterpolation.Quadratic)
            {
                // where the two end tangents meet, if that lies inside the segment; else the midpoint of the chord
                var dm = m0 - m1;
                var tc = Math.Abs(dm) > 1e-9 ? (next.Value - key.Value - m1 * h) / dm : double.NaN;
                if (!(tc > h * 0.05 && tc < h * 0.95)) { tc = h / 2; key.Out = new CurveHandle(tc, (next.Value - key.Value) / 2); }
                else key.Out = new CurveHandle(tc, m0 * tc);
            }
        }
        key.Interpolation = mode;
    }

    public (double Min, double Max) ValueRange(double from = double.NegativeInfinity, double to = double.PositiveInfinity)
    {
        if (Keys.Count == 0) return (0, 1);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var k in Keys) { min = Math.Min(min, k.Value); max = Math.Max(max, k.Value); }
        // sample between keys so overshooting Bézier or smooth segments stay in view
        var t0 = Math.Max(from, Keys[0].Time); var t1 = Math.Min(to, Keys[^1].Time);
        for (var s = 0; s <= 200 && t1 > t0; s++) { var v = Evaluate(t0 + (t1 - t0) * s / 200); min = Math.Min(min, v); max = Math.Max(max, v); }
        return (min, max);
    }
}
