using System.Numerics;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// An M dwarf's flare (RHI-2044): a hot blackbody kernel on the photosphere whose filling factor follows Davenport et al.
/// (2014)'s empirical white-light template (GJ 1243, M4, 885 classical flares; ApJ 797:122). The kernel radiates at
/// T_flare ≈ 9,000–10,000 K (Kowalski et al. 2013; Shibayama et al. 2013; Günther et al. 2020) and replaces the
/// photosphere under it, so the star brightens most in the blue. The shader twin is <c>flareX</c>/<c>flareBoost</c> in
/// Bodies.metal; this one sets the filling factor from the requested peak and is what the tests check.
/// </summary>
public static class StellarFlare
{
    /// <summary>Davenport et al. 2014, Eqs. 1 and 4: the relative flux at τ = (t − t_peak)/t½, 1 at the peak, 0 before
    /// τ = −1.</summary>
    public static double Template(double tau)
    {
        if (tau <= -1 || double.IsNaN(tau)) return 0;
        if (tau <= 0) return Math.Max(0, 1 + tau * (1.941 + tau * (-0.175 + tau * (-2.246 + tau * -1.125))));
        return .6890 * Math.Exp(-1.600 * tau) + .3030 * Math.Exp(-.2783 * tau);
    }

    /// <summary>A blackbody band's brightness at T relative to Teff, x = c₂/(λ Teff) (the shader's lkPlanckRatio).</summary>
    public static double PlanckRatio(double x, double teff, double t) => (Math.Exp(x) - 1) / (Math.Exp(x * teff / Math.Max(t, 500)) - 1);

    /// <summary>The disc-integrated flux in each band (r, g, b) relative to the quiet star, with a kernel of filling
    /// factor x (its area over the disc's, πR²) seen at μ (cosine from the disc's centre): the kernel's own light, not
    /// limb-darkened, less the photosphere it covers.</summary>
    public static Vector3 Boost(double x, double mu, StarPhotometry ph, double tFlare)
    {
        if (x <= 0 || mu <= 0) return Vector3.One;
        var u = 1 - mu; var c = new[] { ph.Centre.X, ph.Centre.Y, ph.Centre.Z }; var m = new[] { ph.Mean.X, ph.Mean.Y, ph.Mean.Z };
        var o = new float[3];
        for (var k = 0; k < 3; k++)
        {
            var limb = Math.Max(1 - ph.LimbA[k] * u - ph.LimbB[k] * u * u, 0);
            o[k] = (float)(1 + x * mu * c[k] * (PlanckRatio(ph.X[k], ph.Teff, tFlare) - limb) / m[k]);
        }
        return new Vector3(o[0], o[1], o[2]);
    }

    /// <summary>The filling factor whose kernel, at the disc's centre, raises the green (≈ 550 nm, V-like) band by
    /// <paramref name="peak"/> (1: it doubles). 0 for no flare.</summary>
    public static double FillingFactor(double peak, StarPhotometry ph, double tFlare)
    {
        if (peak <= 0) return 0;
        var per = Boost(1, 1, ph, tFlare).Y - 1;
        return per > 0 ? Math.Min(peak / per, .5) : 0;
    }
}
