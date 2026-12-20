namespace Mograph.Controls.Preview;

// The CPU half of the Kerr preview: scene constants, coordinates, the camera and keyframe interpolation.
// Positions are ingoing Kerr–Schild Cartesian in units of M with z along the spin axis, the chart the kernel traces in,
// which stays regular across both horizons:  x + iy = (r + ia) sinθ e^{iΦ},  z = r cosθ  (Φ = φ + ∫a/Δ dr).

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Vec3 Cross(Vec3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public Vec3 Normalized => Length is var l && l > 0 ? this * (1 / l) : this;
    public double this[int i] => i switch { 0 => X, 1 => Y, _ => Z };
    public System.Numerics.Vector4 ToVector4() => new((float)X, (float)Y, (float)Z, 0);
    public System.Numerics.Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
}

/// <summary>Camera pose: degrees for yaw about +z from +x, pitch up from the equator, roll about the view axis; fov is vertical.</summary>
public readonly record struct KerrCamera(Vec3 Position, double Yaw, double Pitch, double Roll, double Fov)
{
    public static KerrCamera Default => KerrMath.Preset("classic", 0.6);
}

public sealed class CameraKey
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public double Time { get; set; }
    public KerrCamera Camera { get; set; }
}

public readonly record struct KerrConstants(double Horizon, double Isco, double FluxMax);

public static class KerrMath
{
    /// <summary>The narrowest vertical field of view a camera may have, in degrees (a telephoto of a few arc-minutes of sky).</summary>
    public const double MinFov = 0.1;

    const double D2R = Math.PI / 180;

    public static KerrConstants Constants(double a)
    {
        var rh = 1 + Math.Sqrt(1 - a * a);
        var z1 = 1 + Math.Cbrt(1 - a * a) * (Math.Cbrt(1 + a) + Math.Cbrt(1 - a));
        var z2 = Math.Sqrt(3 * a * a + z1 * z1);
        var risco = 3 + z2 - Math.Sqrt((3 - z1) * (3 + z1 + 2 * z2));
        double fmax = 0;
        for (var r = risco * 1.001; r < risco * 4; r += risco * .002) fmax = Math.Max(fmax, (1 - Math.Sqrt(risco / r)) / (r * r * r));
        return new KerrConstants(rh, risco, fmax);
    }

    /// <summary>Kerr–Schild r of a point (the same r as Boyer–Lindquist), θ, and the Kerr–Schild azimuth Φ.</summary>
    public static (double R, double Theta, double Phi) ToBL(Vec3 p, double a)
    {
        var a2 = a * a; var w = p.Dot(p) - a2; var s = Math.Sqrt(.25 * w * w + a2 * p.Z * p.Z);
        var r2 = w >= 0 ? .5 * w + s : a2 * p.Z * p.Z / Math.Max(s - .5 * w, 1e-300);
        var r = Math.Sqrt(Math.Max(r2, 1e-24));
        return (r, Math.Acos(Math.Clamp(p.Z / r, -1, 1)), Math.Atan2(p.Y, p.X) - Math.Atan2(a, r));
    }

    public static Vec3 FromBL(double r, double th, double ph, double a)
    {
        double s = Math.Sin(th), c = Math.Cos(ph), n = Math.Sin(ph);
        return new((r * c - a * n) * s, (r * n + a * c) * s, r * Math.Cos(th));
    }

    /// <summary>
    /// The camera's 4-velocity and orthonormal frame legs (forward, right, up), contravariant Kerr–Schild (T, x, y, z).
    /// The observer is the one at rest in the T = const slices, n_μ = (−N, 0, 0, 0): static far away, falling inwards near
    /// the hole and regular across the horizons, so the view changes smoothly as the camera crosses them.
    /// </summary>
    public static (double[] U, double[] F, double[] R, double[] Up) Frame(KerrCamera c, double a)
    {
        var p = c.Position; var r = ToBL(p, a).R; var den = r * r + a * a;
        var f = 2 * r * r * r / (r * r * r * r + a * a * p.Z * p.Z);
        double[] l = [1, (r * p.X + a * p.Y) / den, (r * p.Y - a * p.X) / den, p.Z / r];
        double Dot(double[] u, double[] v)
        {
            var lu = l[0] * u[0] + l[1] * u[1] + l[2] * u[2] + l[3] * u[3];
            var lv = l[0] * v[0] + l[1] * v[1] + l[2] * v[2] + l[3] * v[3];
            return -u[0] * v[0] + u[1] * v[1] + u[2] * v[2] + u[3] * v[3] + f * lu * lv;
        }
        var N = 1 / Math.Sqrt(1 + f);
        double[] U = [N * (1 + f), -N * f * l[1], -N * f * l[2], -N * f * l[3]];
        var (fw, rt, up) = Basis(c);
        var legs = new List<double[]>();
        double[] Leg(Vec3 d)
        {
            double[] v = [0, d.X, d.Y, d.Z];
            var k = Dot(v, U); for (var i = 0; i < 4; i++) v[i] += k * U[i];          // orthogonal to U (U·U = −1)
            foreach (var e in legs) { var q = Dot(v, e); for (var i = 0; i < 4; i++) v[i] -= q * e[i]; }
            var n = Math.Sqrt(Math.Max(Dot(v, v), 1e-30)); for (var i = 0; i < 4; i++) v[i] /= n;
            legs.Add(v); return v;
        }
        var F = Leg(fw); var Up = Leg(up); var R = Leg(rt);
        return (U, F, R, Up);
    }

    /// <summary>Forward, right and up axes for a camera.</summary>
    public static (Vec3 F, Vec3 Right, Vec3 Up) Basis(KerrCamera c)
    {
        double y = c.Yaw * D2R, p = c.Pitch * D2R, r = c.Roll * D2R;
        var f = new Vec3(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p));
        var rt = f.Cross(new Vec3(0, 0, 1)).Normalized;
        var up = rt.Cross(f);
        return (f, rt * Math.Cos(r) + up * Math.Sin(r), up * Math.Cos(r) - rt * Math.Sin(r));
    }

    /// <summary>The camera at <paramref name="position"/> whose <see cref="Basis"/> gives this forward and up (up is
    /// taken perpendicular to forward): the inverse of <see cref="Basis"/> away from the poles, where yaw and roll merge.</summary>
    public static KerrCamera FromBasis(Vec3 position, Vec3 forward, Vec3 up, double fov)
    {
        var f = forward.Normalized;
        var yaw = Math.Atan2(f.Y, f.X); var pitch = Math.Asin(Math.Clamp(f.Z, -1, 1));
        // Basis's unrolled right and up for that forward; roll turns up from up₀ toward −right₀
        var rt0 = f.Cross(new Vec3(0, 0, 1)).Normalized; var up0 = rt0.Cross(f);
        var roll = Math.Atan2(-up.Dot(rt0), up.Dot(up0));
        return new KerrCamera(position, yaw / D2R, pitch / D2R, roll / D2R, fov);
    }

    public static KerrCamera LookAt(KerrCamera c, Vec3 target = default)
    {
        var f = (target - c.Position).Normalized;
        return c with { Yaw = Math.Atan2(f.Y, f.X) / D2R, Pitch = Math.Asin(Math.Clamp(f.Z, -1, 1)) / D2R };
    }

    /// <summary>
    /// Keep the camera out of the disc bounded by the ring singularity (Kerr–Schild r → 0), where the chart
    /// changes sheet. Everywhere else, inside the horizons included, is allowed.
    /// </summary>
    public static KerrCamera KeepOutside(KerrCamera c, double a)
    {
        var (r, th, ph) = ToBL(c.Position, a);
        const double rmin = .2;
        return r < rmin ? c with { Position = FromBL(rmin, th, ph, a) } : c;
    }

    public static readonly string[] PresetNames = ["film", "classic", "edge", "pole", "close", "under"];

    public static KerrCamera Preset(string name, double a)
    {
        var (r, th, ph) = name switch
        {
            "film" => (74.0, 82.0, 200.0), "edge" => (28, 89.2, 0), "pole" => (26, 6, 0),
            "close" => (7, 84, 0), "under" => (22, 104, 30), _ => (30, 78, 0),
        };
        return LookAt(new KerrCamera(FromBL(r, th * D2R, ph * D2R, a), 0, 0, 0, name == "film" ? 45 : 50));
    }

    /// <summary>
    /// Per-component cubic Hermite with Catmull–Rom tangents scaled by segment length, yaw unwrapped to the nearest turn,
    /// held before the first key and after the last. Matches the <c>kerr-camera/1</c> export description.
    /// </summary>
    public static KerrCamera? Interpolate(IReadOnlyList<CameraKey> keys, double time)
    {
        if (keys.Count == 0) return null;
        var ks = keys.OrderBy(k => k.Time).Select(k => (k.Time, C: k.Camera)).ToArray();
        for (var i = 1; i < ks.Length; i++)
        {
            var d = ks[i].C.Yaw - ks[i - 1].C.Yaw; d -= 360 * Math.Round(d / 360);
            ks[i].C = ks[i].C with { Yaw = ks[i - 1].C.Yaw + d };
        }
        var n = ks.Length;
        if (n == 1 || time <= ks[0].Time) return ks[0].C;
        if (time >= ks[n - 1].Time) return ks[n - 1].C;
        var j = 0; while (ks[j + 1].Time < time) j++;
        var k0 = ks[Math.Max(0, j - 1)]; var k1 = ks[j]; var k2 = ks[j + 1]; var k3 = ks[Math.Min(n - 1, j + 2)];
        var h = k2.Time - k1.Time; var u = (time - k1.Time) / h;
        double h00 = 2 * u * u * u - 3 * u * u + 1, h10 = u * u * u - 2 * u * u + u, h01 = -2 * u * u * u + 3 * u * u, h11 = u * u * u - u * u;
        double Tan((double Time, KerrCamera C) a, (double Time, KerrCamera C) b, Func<KerrCamera, double> f) => (f(b.C) - f(a.C)) / Math.Max(1e-6, b.Time - a.Time) * h;
        double H(Func<KerrCamera, double> f) => h00 * f(k1.C) + h10 * Tan(k0, k2, f) + h01 * f(k2.C) + h11 * Tan(k1, k3, f);
        return new KerrCamera(new Vec3(H(c => c.Position.X), H(c => c.Position.Y), H(c => c.Position.Z)),
            H(c => c.Yaw), Math.Clamp(H(c => c.Pitch), -89.5, 89.5), H(c => c.Roll), Math.Clamp(H(c => c.Fov), MinFov, 110));
    }
}
