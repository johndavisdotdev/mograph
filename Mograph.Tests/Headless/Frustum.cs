using Mograph.Controls.Preview;

namespace Mograph.Tests;

/// <summary>A camera's flat pinhole, as the renderer lays out its rays (no lensing, no aberration): where a point falls
/// in the frame, the ray through a pixel's centre, and whether a ray meets a sphere. No GPU.</summary>
static class Frustum
{
    static D3 D(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Normalized frame coordinates of a point: inside the frame when |X| ≤ 1 and |Y| ≤ 1 (X right, Y up), and
    /// Front when the point is ahead of the camera. <paramref name="aspect"/> is width over height (fov is vertical).</summary>
    public static (double X, double Y, bool Front) Project(KerrCamera c, D3 p, double aspect)
    {
        var (f, r, u) = KerrMath.Basis(c);
        var d = p - D(c.Position);
        var z = D3.Dot(d, D(f));
        var ty = Math.Tan(c.Fov * Math.PI / 360);
        return (D3.Dot(d, D(r)) / z / (ty * aspect), D3.Dot(d, D(u)) / z / ty, z > 0);
    }

    /// <summary>The unit ray through pixel (i, j)'s centre of a w×h frame (j counts down from the top).</summary>
    public static D3 Ray(KerrCamera c, int i, int j, int w, int h)
    {
        var (f, r, u) = KerrMath.Basis(c);
        var ty = Math.Tan(c.Fov * Math.PI / 360);
        double sx = ((i + .5) / w * 2 - 1) * ty * w / h, sy = (1 - (j + .5) / h * 2) * ty;
        return (D(f) + D(r) * sx + D(u) * sy).Normalized;
    }

    /// <summary>Whether the ray origin + λ·dir (λ ≥ 0, dir a unit vector) meets the sphere.</summary>
    public static bool HitsSphere(D3 origin, D3 dir, D3 centre, double r) => HitDistance(origin, dir, centre, r) is not null;

    /// <summary>How far along the ray it first meets the sphere, or null.</summary>
    public static double? HitDistance(D3 origin, D3 dir, D3 centre, double r)
    {
        var oc = origin - centre; var b = D3.Dot(oc, dir); var q = D3.Dot(oc, oc) - r * r; var disc = b * b - q;
        if (disc < 0) return null;
        var s = Math.Sqrt(disc);
        var lam = -b - s >= 0 ? -b - s : -b + s;
        return lam >= 0 ? lam : null;
    }
}
