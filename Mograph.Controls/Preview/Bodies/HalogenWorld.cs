using System.Globalization;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// A rocky O₂ world with chlorine vapour (the twin of <c>HalogenWorld</c> in julia/MographLook/src/Halogen.jl): datum
/// temperature falling at <paramref name="LapseKPerKm"/> to a tropopause, isothermal above; Cl₂ is <paramref name="Humidity"/>
/// times saturated up to the tropopause (a cold trap), then its mixing ratio is frozen and it falls with the air.
/// <paramref name="PeakKm"/>, <paramref name="RiftKm"/>, <paramref name="StormCover"/>, <paramref name="StormTopKm"/> and
/// <paramref name="Seed"/> shape the terrain and weather the shader draws; they do not enter the air's profile.
/// <paramref name="Erosion"/> is the erosion filter's switch (0.5 and up is on, Ruling BO), which the shader and the twin
/// both honour: <see cref="HalogenErosion"/>.
/// </summary>
public sealed record HalogenWorld(double RadiusKm = 3390, double Gravity = 3.71, double O2Bar = .8, double DatumK = 200, double LapseKPerKm = 3,
    double TropopauseKm = 20, double Humidity = .5, double PeakKm = 25, double RiftKm = 9, double StormCover = .3, double StormTopKm = 12, double Seed = 1,
    double Erosion = 1);

/// <summary>
/// The chlorine world's air, function for function the twin of Halogen.jl (which has the physics, its sources and its tests):
/// Cl₂'s absorption and vapour pressure, the temperature and Cl₂ profile, and the Rayleigh scattering of the O₂ and the Cl₂.
/// Heights in km, densities in cm⁻³, pressures in Pa, σ in cm².
/// </summary>
public static class HalogenAir
{
    const double KB = 1.380649e-23, RGas = 8.314462618, MO2 = 31.998 * 1.66053906660e-27;
    const double TripleT = 172.17, A = 14.2483, B = 2087.76, C = 22.32, DhFus = 6406.0;

    /// <summary>O₂ Rayleigh scattering at 550 nm for Earth's air, per metre (the Julia Air model), Earth's number density
    /// (m⁻³), and the O₂/air ratio of the scattering (ruling: O₂ scatters a little less than the air's mix).</summary>
    const double RayleighEarth550 = 13.558e-6, EarthDensity = 2.547e25, O2OverAir = .89;
    /// <summary>Cl₂'s Rayleigh cross-section over O₂'s, at every wavelength (polarisability squared).</summary>
    public const double Cl2RayleighRatio = 8.5;

    /// <summary>The haze's Mie scattering coefficient per metre at the ground for haze 1 (MographLook's
    /// <c>mie_scatter</c>), and its single-scattering albedo. Grey on a halogen world — Ruling Q's Ångström exponent 0 —
    /// which is what lets its extinction stay an ordinary per-channel factor beside the k-terms (Ruling K).</summary>
    public const double GreyMie = 3.996e-6, MieAlbedo = .9;

    /// <summary>Cl₂'s Rayleigh cross-section at 550 nm in 10⁻²⁰ cm²: 8.5 times the O₂ cross-section the Julia Air model uses
    /// (13.558e-6 · 0.89 / 2.547e25 m²).</summary>
    public const double Cl2Rayleigh550 = Cl2RayleighRatio * RayleighEarth550 * O2OverAir / EarthDensity * 1e4 * 1e20;

    /// <summary>Cl₂ absorption cross-section (cm²), Maric et al. 1993; T is clamped to the fit's range, 195–300 K.</summary>
    public static double Cl2Sigma(double nm, double T)
    {
        var a = Math.Tanh(402.7 / Math.Clamp(T, 195, 300));
        return 1e-20 * Math.Sqrt(a) * (27.3 * Math.Exp(-99.0 * a * Sq(Math.Log(329.5 / nm))) + .932 * Math.Exp(-91.5 * a * Sq(Math.Log(406.5 / nm))));
    }
    static double Sq(double x) => x * x;

    static double DlnpLiquid(double T) => B / Sq(T - C);
    static double DhSub => RGas * TripleT * TripleT * DlnpLiquid(TripleT) + DhFus;
    static double DlnPsat(double T) => T >= TripleT ? DlnpLiquid(T) : DhSub / (RGas * T * T);
    static double Liquid(double T) => 1e3 * Math.Exp(A - B / (T - C));

    /// <summary>Cl₂ vapour pressure (Pa): the liquid fit above 172.17 K, below it Clausius–Clapeyron for the solid from the
    /// liquid fit's own value at 172.17 K (continuous there).</summary>
    public static double Cl2Psat(double T) =>
        T >= TripleT ? Liquid(T) : Liquid(TripleT) * Math.Exp(-DhSub / RGas * (1 / T - 1 / TripleT));

    /// <summary>Temperature (K) at height zKm: the lapse (continued below the datum, no clamp) to the tropopause, then constant.</summary>
    public static double TemperatureK(HalogenWorld w, double zKm) => w.DatumK - w.LapseKPerKm * Math.Min(zKm, w.TropopauseKm);

    /// <summary>Pressure scale height kT/(m g) of the O₂ air at temperature T (km).</summary>
    public static double AirScaleHeightKm(HalogenWorld w, double T) => KB * T / (MO2 * w.Gravity) / 1e3;

    /// <summary>Altitude (km) where the air falls to the Cl₂ triple-point temperature; +Inf if the tropopause stays warmer.</summary>
    public static double FrostLineKm(HalogenWorld w) =>
        TemperatureK(w, w.TropopauseKm) > TripleT ? double.PositiveInfinity : (w.DatumK - TripleT) / w.LapseKPerKm;

    /// <summary>Cl₂ number density (cm⁻³) at height zKm.</summary>
    public static double Cl2Density(HalogenWorld w, double zKm)
    {
        double N(double T) => w.Humidity * Cl2Psat(T) / (KB * T) * 1e-6;
        if (zKm <= w.TropopauseKm) return N(TemperatureK(w, zKm));
        var tt = TemperatureK(w, w.TropopauseKm);
        return N(tt) * Math.Exp(-(zKm - w.TropopauseKm) / AirScaleHeightKm(w, tt));
    }

    /// <summary>Cl₂ density scale height −n/(dn/dz) (km).</summary>
    public static double Cl2ScaleHeightKm(HalogenWorld w, double zKm)
    {
        if (zKm > w.TropopauseKm) return AirScaleHeightKm(w, TemperatureK(w, w.TropopauseKm));
        var T = TemperatureK(w, zKm);
        return 1 / ((DlnPsat(T) - 1 / T) * w.LapseKPerKm);
    }

    /// <summary>O₂ number density at the datum (cm⁻³).</summary>
    public static double O2DensityDatum(HalogenWorld w) => w.O2Bar * 1e5 / (KB * w.DatumK) * 1e-6;

    /// <summary>The O₂ air's Rayleigh density relative to Earth's: n(datum)/2.547e25 m⁻³ times 0.89.</summary>
    public static double AirDensityRelative(HalogenWorld w) => w.O2Bar * 1e5 / (KB * w.DatumK) / EarthDensity * O2OverAir;

    /// <summary>The O₂ air's Rayleigh extinction at 550 nm at the datum, per planet radius.</summary>
    public static double O2RayleighBeta(HalogenWorld w) => RayleighEarth550 * AirDensityRelative(w) * w.RadiusKm * 1000;

    /// <summary>The Rayleigh scattering coefficients (per km, at 550 nm) at height zKm: the O₂ air's, with its own scale
    /// height, and 8.5 σ_O₂ n_Cl₂ for the Cl₂ vapour, which has its own profile. Their sum scatters the starlight.</summary>
    public static (double O2, double Cl2) RayleighCoefficient(HalogenWorld w, double zKm)
    {
        var beta = RayleighEarth550 * AirDensityRelative(w) * 1e3;
        return (beta * Math.Exp(-zKm / AirScaleHeightKm(w, w.DatumK)), beta * Cl2RayleighRatio * Cl2Density(w, zKm) / O2DensityDatum(w));
    }
}

/// <summary>
/// The correlated-k tables julia/MographLook writes (halogen-tables.txt, <c>write_halogen_tables</c>): per star temperature,
/// for each of three weightings (rgb flat, xyz flat, xyz Rayleigh) K terms (k, w, r) per channel, k in 10⁻²⁰ cm² and r the
/// term's mean (550/λ)⁴, so a channel's transmittance of a Cl₂ column N (10²⁰ cm⁻²) and O₂ Rayleigh depth τR (550 nm) is
/// Σⱼ wⱼ exp(−kⱼ N − rⱼ τR). Arrays are 3·K long, channel-major (channel 1's K values, then 2's, then 3's); between rows
/// they are linear in Teff.
/// </summary>
public static class HalogenTables
{
    internal const string Magic = "# mograph-halogen-tables/1";
    internal sealed record Table(int K, double[] Teff, double[][] Rows);
    static readonly Lazy<Table> _table = new(Load);

    static Table Load()
    {
        using var s = typeof(HalogenTables).Assembly.GetManifestResourceStream("Mograph.Controls.halogen-tables.txt")
            ?? throw new InvalidOperationException("halogen-tables.txt is not embedded");
        return Parse(new StreamReader(s));
    }

    /// <summary>Reads a table file; throws <see cref="InvalidDataException"/> on a wrong magic string or a row of the wrong length.</summary>
    internal static Table Parse(TextReader r)
    {
        var first = r.ReadLine() ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(first, @"^# mograph-halogen-tables/1 K=(\d+)\s*$");
        if (!m.Success) throw new InvalidDataException($"halogen-tables.txt: the first line is not \"{Magic} K=n\" (it is \"{first}\")");
        var k = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); var fields = 1 + 27 * k;
        var rows = new List<double[]>();
        for (var n = 2; r.ReadLine() is { } line; n++)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var v = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            if (v.Length != fields) throw new InvalidDataException($"halogen-tables.txt line {n}: {v.Length} numbers, K = {k} needs {fields}");
            rows.Add(v);
        }
        if (rows.Count == 0) throw new InvalidDataException("halogen-tables.txt has no rows");
        rows.Sort((a, b) => a[0].CompareTo(b[0]));
        return new Table(k, [.. rows.Select(x => x[0])], [.. rows]);
    }

    /// <summary>Terms per channel.</summary>
    public static int Kn => _table.Value.K;

    /// <summary>The k-terms for the camera side's transmittance, linear sRGB with the star's flux, negative lobes dropped.</summary>
    public static (float[] K, float[] W, float[] R) RgbFlat(double teff) => Set(teff, 0);
    /// <summary>The k-terms for the star's own light, CIE XYZ.</summary>
    public static (float[] K, float[] W, float[] R) XyzFlat(double teff) => Set(teff, 1);
    /// <summary>The k-terms for light that scattered (Rayleigh) before the Cl₂, CIE XYZ.</summary>
    public static (float[] K, float[] W, float[] R) XyzRayleigh(double teff) => Set(teff, 2);

    static (float[] K, float[] W, float[] R) Set(double teff, int set)
    {
        var t = _table.Value; var n = 3 * t.K;
        var x = Math.Clamp(teff, t.Teff[0], t.Teff[^1]);
        int lo = 0, hi = t.Teff.Length - 1;
        while (hi - lo > 1) { var mid = (lo + hi) / 2; if (t.Teff[mid] <= x) lo = mid; else hi = mid; }
        var f = t.Teff[hi] > t.Teff[lo] ? (x - t.Teff[lo]) / (t.Teff[hi] - t.Teff[lo]) : 0;
        float[] Part(int p)
        {
            var o = 1 + (set * 3 + p) * n; var a = new float[n];
            for (var i = 0; i < n; i++) a[i] = (float)(t.Rows[lo][o + i] + (t.Rows[hi][o + i] - t.Rows[lo][o + i]) * f);
            return a;
        }
        return (Part(0), Part(1), Part(2));
    }
}

/// <summary>
/// The valley gas pools (Task 6c, Ruling CY): a designed render layer for a frozen, still scene, not a model of anything
/// flowing. A thin, level-topped, optically thick Cl₂ layer lies in every basin the lake map holds, on the basin's own
/// surface (the liquid's or the frost's level), its top flat like a lake's so the ridges rise out of it. Its thickness
/// is the basin's depth (Rulings AO, AY, BP: the depth the one priority flood already found — the basin's level over its
/// lowest cell), capped at <see cref="MaxKm"/>; its density is <see cref="DensityCm3"/> up to the last
/// <see cref="TopFraction"/> of the thickness, falling smoothly (a smoothstep) to the background
/// <see cref="HalogenAir.Cl2Density"/> at the top. Its optics are Task 1's k-terms and Task 6's phase and source path;
/// nothing here is a spectral model of its own.
/// </summary>
public static class HalogenPool
{
    /// <summary>POOL_MAX_M: no pool is thicker than this (km).</summary>
    public const double MaxKm = .1;
    /// <summary>The share of the thickness, at the top, over which the density falls to the background.</summary>
    public const double TopFraction = .1;
    /// <summary>The design target: the layer's own vertical optical depth at full thickness in the green k-band — the
    /// rgb-flat table's green channel, −ln Σⱼ wⱼ exp(−kⱼ N − rⱼ σ_R N), for the world's own <see cref="DesignTeff"/> star.
    /// Ruling DG: τ_green ≈ 0.3, a thin layer, so the blue is gone (τ_blue ≈ 7.4) while the green partly survives and the
    /// red passes (τ_red ≈ 0.02) — the look then follows the k-terms, whatever hue they give.</summary>
    public const double DesignTau = .3, DesignTeff = 3100;
    /// <summary>
    /// n_pool, the Cl₂ number density under the smooth top (cm⁻³). Chosen so that the excess over the background, through
    /// a full <see cref="MaxKm"/> (the core's 0.9 at full density and the top's 0.1 at half on average, 0.95 of it in
    /// all), is the column N = 197.5905 × 10²⁰ cm⁻² that the green k-band turns into τ = 0.3 at 3100 K (red 0.0217, blue
    /// 7.446) — solved by bisection on MographLook's <c>cl2_kterms(3100).rgb_flat</c> with the Cl₂ Rayleigh depth
    /// σ_R N — plus the datum's own 2.2019e18 cm⁻³. A designed value: about 1.94 times the datum's saturated vapour,
    /// not a density any physical process here sets.
    /// </summary>
    public const double DensityCm3 = 4.28184e18;

    /// <summary>n_pool in the shader's units: the column it would make over one planet radius (10²⁰ cm⁻²), as
    /// phys[3].w carries the datum's — what phys[4].w carries when a world's pools are on, and 0 when they are off.</summary>
    public static double ShaderDensity(HalogenWorld w) => DensityCm3 * w.RadiusKm * 1e5 / 1e20;

    /// <summary>Each cell's basin: the wet cells (those with a <see cref="HalogenLakes.Map.Level"/>) joined to their
    /// eight neighbours where both hold the same level, longitude wrapping; −1 where no lake stands.</summary>
    public static int[] Basins(HalogenLakes.Map m)
    {
        int w = m.Width, h = m.Height;
        var id = new int[w * h];
        Array.Fill(id, -1);
        var stack = new Stack<int>();
        var next = 0;
        for (var c0 = 0; c0 < id.Length; c0++)
        {
            if (id[c0] >= 0 || float.IsNaN(m.Level[c0])) continue;
            var lv = m.Level[c0];
            id[c0] = next; stack.Push(c0);
            while (stack.TryPop(out var c))
            {
                int x0 = c % w, y0 = c / w;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var y = y0 + dy;
                    if (y < 0 || y >= h) continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nb = y * w + (x0 + dx + w) % w;
                        if (id[nb] >= 0 || m.Level[nb] != lv) continue;
                        id[nb] = next; stack.Push(nb);
                    }
                }
            }
            next++;
        }
        return id;
    }

    /// <summary>The pool's thickness in each cell (km): its basin's depth — the level over the basin's lowest cell, the
    /// largest <see cref="HalogenLakes.Map.Depth"/> in it — capped at <see cref="MaxKm"/>, the same in every cell of the
    /// basin so the top is level; <see cref="HalogenLakes.NoLake"/> where no lake stands. The shader gathers it with
    /// the level, over the same cells, so the top it forms is that basin's one number exactly.</summary>
    public static float[] Thickness(HalogenLakes.Map m)
    {
        var id = Basins(m);
        var deepest = new Dictionary<int, float>();
        for (var c = 0; c < id.Length; c++)
            if (id[c] >= 0) deepest[id[c]] = Math.Max(deepest.GetValueOrDefault(id[c]), m.Depth[c]);
        var th = new float[id.Length];
        for (var c = 0; c < id.Length; c++) th[c] = id[c] < 0 ? HalogenLakes.NoLake : (float)Math.Min(deepest[id[c]], MaxKm);
        return th;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HalogenLakes.Map, float[]> Planes = new();

    /// <summary><see cref="Thickness"/> of a map, built once and kept as long as the map is, so a frame that changed
    /// nothing hands the lakes buffer the same array and nothing is uploaded again.</summary>
    public static float[] Of(HalogenLakes.Map m) => Planes.GetValue(m, Thickness);

    /// <summary>The density's shape through the layer: 1 below the smooth top, falling by a smoothstep to 0 at the top.</summary>
    public static double Profile(double hKm, double topKm, double thickKm)
    {
        var e0 = topKm - TopFraction * thickKm;
        if (hKm <= e0) return 1;
        if (hKm >= topKm) return 0;
        var u = (hKm - e0) / (topKm - e0);
        return 1 - u * u * (3 - 2 * u);
    }

    /// <summary>The pool's excess over the background air (cm⁻³), one number per basin: n_pool less the background at
    /// the layer's middle height.</summary>
    public static double ExcessCm3(HalogenWorld w, double topKm, double thickKm) =>
        Math.Max(DensityCm3 - HalogenAir.Cl2Density(w, topKm - .5 * thickKm), 0);

    /// <summary>The pool's own vertical column (10²⁰ cm⁻²) from <paramref name="fromKm"/> up to its top: the excess times
    /// the profile, integrated (Simpson, 2000 panels).</summary>
    public static double ColumnAbove(HalogenWorld w, double topKm, double thickKm, double fromKm)
    {
        if (fromKm >= topKm) return 0;
        const int n = 2000;
        double a = fromKm, hstep = (topKm - a) / n, s = Profile(a, topKm, thickKm) + Profile(topKm, topKm, thickKm);
        for (var i = 1; i < n; i++) s += (i % 2 == 1 ? 4 : 2) * Profile(a + i * hstep, topKm, thickKm);
        return ExcessCm3(w, topKm, thickKm) * s * hstep / 3 * 1e5 / 1e20;
    }
}

/// <summary>
/// The exposure a halogen world's ground meters to (Task 8a, Ruling BG), in place of one set by hand: the reflected-light
/// meter's rule, the log-average of the ground's linear luminance brought to the key, middle grey's 0.18 (Reinhard et
/// al. 2002, "Photographic tone reproduction for digital images", SIGGRAPH; the calibration of ISO 2720's reflected
/// meters). The renderer scales linear radiance by 2^exposure · 0.9 before its tone curve (Kerr.metal), so the exposure
/// is log₂(0.18 / (0.9 · L̄)), L̄ = exp(mean ln L) over the pixels that see ground.
/// </summary>
public static class HalogenMeter
{
    public const double Key = .18;
    /// <summary>The renderer's fixed scale on top of 2^exposure (Kerr.metal: <c>col *= exp2(u.expo) * .9f</c>).</summary>
    public const double Gain = .9;

    /// <summary>The log-average of luminances (each floored at 1e-9: a black pixel must not send it to −∞).</summary>
    public static double LogAverage(IEnumerable<double> luminance)
    {
        double s = 0; var n = 0;
        foreach (var l in luminance) { s += Math.Log(Math.Max(l, 1e-9)); n++; }
        return n == 0 ? double.NaN : Math.Exp(s / n);
    }

    /// <summary>The exposure (stops, <c>HeadlessScene.Exposure</c>) that puts the ground's log-average luminance on the key.</summary>
    public static double Exposure(IEnumerable<double> groundLuminance) => Math.Log2(Key / (Gain * LogAverage(groundLuminance)));

    /// <summary>Rec. 709 luminance of linear sRGB.</summary>
    public static double Luminance(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;
}
