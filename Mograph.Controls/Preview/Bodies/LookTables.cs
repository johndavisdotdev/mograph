using System.Globalization;
using System.Numerics;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// The star and air tables julia/MographLook computes (look-tables.txt, regenerated with
/// <c>julia -t auto --project=julia/MographLook julia/MographLook/gen.jl</c>): for each temperature, a star's disk
/// (centre and mean radiance in linear sRGB with the mean disk at unit luminance, per-channel quadratic limb-darkening
/// coefficients, x_c = c₂/(λ_c Teff)) and its light's three-band air coefficients per metre for Earth's air. The
/// physics, and its tests, are in Julia; this only reads the rows and interpolates between temperatures.
/// </summary>
public static class LookTables
{
    sealed record Row(double Teff, double[] V);
    static readonly Lazy<Row[]> _rows = new(Load);

    static Row[] Load()
    {
        using var s = typeof(LookTables).Assembly.GetManifestResourceStream("Mograph.Controls.look-tables.txt")
            ?? throw new InvalidOperationException("look-tables.txt is not embedded");
        using var r = new StreamReader(s);
        var rows = new List<Row>();
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var v = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            rows.Add(new Row(v[0], v));
        }
        return [.. rows.OrderBy(x => x.Teff)];
    }

    /// <summary>The temperatures the table covers (K).</summary>
    public static (double Lo, double Hi) Range => (_rows.Value[0].Teff, _rows.Value[^1].Teff);

    /// <summary>Column <paramref name="col"/> (0 = Teff) at <paramref name="teff"/>, linear between rows, clamped to the table.</summary>
    static double At(double teff, int col)
    {
        var rows = _rows.Value;
        teff = Math.Clamp(teff, rows[0].Teff, rows[^1].Teff);
        int lo = 0, hi = rows.Length - 1;
        while (hi - lo > 1) { var m = (lo + hi) / 2; if (rows[m].Teff <= teff) lo = m; else hi = m; }
        var f = rows[hi].Teff > rows[lo].Teff ? (teff - rows[lo].Teff) / (rows[hi].Teff - rows[lo].Teff) : 0;
        return rows[lo].V[col] + (rows[hi].V[col] - rows[lo].V[col]) * f;
    }
    static Vector3 V3(double teff, int col) => new((float)At(teff, col), (float)At(teff, col + 1), (float)At(teff, col + 2));
    static double[] D3(double teff, int col) => [At(teff, col), At(teff, col + 1), At(teff, col + 2)];

    /// <summary>A star's disk at Teff.</summary>
    public static StarPhotometry Star(double teff)
    {
        var t = Math.Clamp(teff, Range.Lo, Range.Hi);
        // x_c ∝ 1/Teff: x_c Teff is the same in every row
        var r0 = _rows.Value[0];
        var x = new[] { 0, 1, 2 }.Select(c => r0.V[13 + c] * r0.Teff / t).ToArray();
        return new StarPhotometry(t, V3(t, 1), V3(t, 4), D3(t, 7), D3(t, 10), x);
    }

    /// <summary>The air's band coefficients (per metre at the ground, Earth's air at unit density, haze and ozone) for
    /// light with a star at Teff's spectrum: Rayleigh, Mie scattering, Mie extinction, ozone absorption.</summary>
    public static (Vector3 Rayleigh, Vector3 MieScatter, Vector3 MieExtinction, Vector3 Ozone) Air(double teff) =>
        (V3(teff, 16), V3(teff, 19), V3(teff, 22), V3(teff, 25));

    public static double Luminance(Vector3 c) => .2126 * c.X + .7152 * c.Y + .0722 * c.Z;
}

/// <summary>A star's disk (from <see cref="LookTables"/>).</summary>
public sealed record StarPhotometry(double Teff, Vector3 Centre, Vector3 Mean, double[] LimbA, double[] LimbB, double[] X);
