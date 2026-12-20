using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The chlorine world's air as the shader draws it: the Cl₂ profile, the column to space, the correlated-k transmittance
/// of a column (Ruling K: the O₂ and Cl₂ Rayleigh extinction rides on the k-terms), the starlight it carries through CIE
/// XYZ (Ruling G), and the sky colour that comes out — measured as linear radiance through the probe, never from an
/// 8-bit tone-mapped frame (Ruling DA).
/// <para>The reference numbers are Julia's (julia --project=julia/MographLook, <c>const M = MographLook</c>):</para>
/// <code>
///   w = M.HalogenWorld(); Teff = 3100.0; sun = [cosd(20), 0, sind(20)]
///   M.cl2_column(w) / 1e20            = 10032.045241493248      # the vertical column from the datum
///   M.cl2_column(w, 12.0) / 1e20      =   291.4166696546305
///   M.cl2_column(w, 26.0) / 1e20      =    17.047028775856234
///   M.cl2_density(w, 0) * 3390e5/1e20 =     7.464581142387598e6 # the density, per planet radius (phys[3].w)
///   M.sky_cl2(w, Teff, 1e-6,  [0,0,1], sun) = [0.014258338541565618, 0.0015969178964110556, 0.0]  # G/R 0.11199888
///   M.sky_cl2(w, Teff, 26/3390, [0,0,1], sun) = [0.0018799104998144744, 0.001659046941436425, 0.0] # G/R 0.88251379
/// </code>
/// </summary>
public class HalogenAirTests(ITestOutputHelper log)
{
    const double Teff = 3100;
    static readonly HalogenWorld W = new(StormCover: 0);   // Task 7's storms off: this is the clear air's contract
    /// <summary>The Cl₂ density at the datum in the shader's units: 10²⁰ cm⁻² per planet radius (Julia's n₀).</summary>
    const double N0 = 7.464581142387598e6;
    /// <summary>Julia's vertical Cl₂ columns (10²⁰ cm⁻²) from the datum, from 12 km and from 26 km.</summary>
    const double Col0 = 10032.045241493248, Col12 = 291.4166696546305, Col26 = 17.047028775856234;
    /// <summary>Julia's zenith sky with the star 20° up, at the datum and at 26 km: the green-over-red ratio.</summary>
    const double GoverR0 = 0.11199887642979953, GoverR26 = 0.8825137907363962;

    static GpuWorld[] Worlds() => [HalogenPack.Pack(W, Teff), default];

    /// <summary>The per-channel transmittance of a Cl₂ column N (10²⁰ cm⁻²) and an O₂ Rayleigh depth τR at 550 nm, from
    /// the C# tables: Σⱼ wⱼ exp(−kⱼ N − rⱼ τR), the sum Ruling BA and Ruling K ask for.</summary>
    static Vector3 KTermSum((float[] K, float[] W, float[] R) t, double n, double tauR)
    {
        var kn = HalogenTables.Kn;
        var o = new float[3];
        for (var c = 0; c < 3; c++)
            for (var j = 0; j < kn; j++)
                o[c] += (float)(t.W[c * kn + j] * Math.Exp(-t.K[c * kn + j] * n - t.R[c * kn + j] * tauR));
        return new Vector3(o[0], o[1], o[2]);
    }

    static (float[] K, float[] W, float[] R) Table(int i) =>
        i == 0 ? HalogenTables.RgbFlat(Teff) : i == 1 ? HalogenTables.XyzFlat(Teff) : HalogenTables.XyzRayleigh(Teff);

    /// <summary>MographLook's <c>xyz_to_srgb</c> matrix and its inverse, row-major (the module's own numbers).</summary>
    static readonly double[] XyzToSrgb = [3.2406, -1.5372, -.4986, -.9689, 1.8758, .0415, .0557, -.2040, 1.0570];
    static readonly double[] SrgbToXyz =
    [
        0.4123955889674142, 0.3575834307637148, 0.18049264738170157,
        0.21258623078559552, 0.7151703037034108, 0.0722004986433362,
        0.019297215491746934, 0.11918386458084851, 0.9504971251315798,
    ];
    static Vector3 Mul(double[] m, Vector3 v)
    {
        var o = new float[3];
        for (var r = 0; r < 3; r++) o[r] = (float)(m[3 * r] * v.X + m[3 * r + 1] * v.Y + m[3 * r + 2] * v.Z);
        return new Vector3(o[0], o[1], o[2]);
    }

    /// <summary>Ruling G's form for light coming toward the camera: the source colour (linear sRGB) into XYZ, times the
    /// XYZ band transmittance of the joint column, and back with the module's matrix. Signed.</summary>
    static Vector3 LightTwin(Vector3 src, double n, double tauR, bool rayleigh)
    {
        var t = KTermSum(Table(rayleigh ? 2 : 1), n, tauR);
        var xyz = Mul(SrgbToXyz, src);
        return Mul(XyzToSrgb, new Vector3(t.X * xyz.X, t.Y * xyz.Y, t.Z * xyz.Z));
    }

    static void Rel(double expected, double actual, double tol, string what)
        => Assert.True(Math.Abs(actual - expected) <= tol * Math.Abs(expected),
            $"{what}: expected {expected:R}, got {actual:R} ({(actual - expected) / expected * 100:0.0000}%, allowed {tol * 100:0.###}%)");

    // ── the profile ───────────────────────────────────────────────────────────

    [Fact]
    public void Density_MatchesTheTwin()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // both branches of the saturation curve (liquid to 9.28 km, solid above), the tropopause, the frozen mixing ratio
        // above it, and a rift floor below the datum, where Ruling N's lapse goes on warming the air
        double[] alts = [-9, 0, 5, 9.2, 9.4, 12, 19, 20, 25, 40];
        var inp = new List<Vector4>();
        foreach (var z in alts) { inp.Add(new Vector4((float)z, 1, 0, 0)); inp.Add(new Vector4(0, 1, 1, 1)); }
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(Worlds(), [.. inp]);
                for (var i = 0; i < alts.Length; i++)
                {
                    var want = HalogenAir.Cl2Density(W, alts[i]) * W.RadiusKm * 1e5 / 1e20;
                    Rel(want, got[i].Density, 1e-4, $"{p}: density at {alts[i]} km");
                    Rel(HalogenAir.TemperatureK(W, alts[i]), got[i].TempK, 1e-6, $"{p}: temperature at {alts[i]} km");
                    Rel(HalogenAir.Cl2ScaleHeightKm(W, alts[i]), got[i].ScaleKm, 1e-4, $"{p}: Cl₂ scale height at {alts[i]} km");
                }
                Rel(N0, got[1].Density, 1e-5, $"{p}: the datum density against Julia");
            }
    }

    [Fact]
    public void VerticalColumn_MatchesJulia()
    {
        if (!OperatingSystem.IsMacOS()) return;
        (double Alt, double Want)[] cases = [(0, Col0), (12, Col12), (26, Col26)];
        var inp = new List<Vector4>();
        foreach (var c in cases) { inp.Add(new Vector4((float)c.Alt, 1, 0, 0)); inp.Add(new Vector4(0, 1, 1, 1)); }
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(Worlds(), [.. inp]);
                for (var i = 0; i < cases.Length; i++)
                {
                    log.WriteLine($"{p}: vertical column from {cases[i].Alt} km = {got[i].Column:R} (Julia {cases[i].Want:R})");
                    Rel(cases[i].Want, got[i].Column, .03, $"{p}: the vertical column from {cases[i].Alt} km");
                }
            }
    }

    [Fact]
    public void SlantColumn_GrowsAsTheStarSinks()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // the column grows as the star sinks, and at 60° it is near the flat-slab secant (1.998–2.0 of the vertical).
        // (Task 8a: the slant is the path's own column now, not the vertical times Chapman's factor —
        // HalogenStarTests.SlantColumn_MatchesJuliasMarch holds it to Julia's march.)
        double[] mus = [1, .5, .2, .05];
        var inp = new List<Vector4>();
        foreach (var mu in mus) { inp.Add(new Vector4(12, (float)mu, 0, 0)); inp.Add(new Vector4(0, 1, 1, 1)); }
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(Worlds(), [.. inp]);
                for (var i = 1; i < mus.Length; i++)
                    Assert.True(got[i].Column > got[i - 1].Column, $"{p}: the column must grow as μ falls ({mus[i]})");
                Rel(2, got[1].Column / got[0].Column, .01, $"{p}: the secant at μ = 0.5");
                log.WriteLine($"{p}: slant/vertical at μ = 1, .5, .2, .05 = {string.Join(", ", got.Select(g => (g.Column / got[0].Column).ToString("0.000")))}");
            }
    }

    [Fact]
    public void StarBelowHorizon_ColumnIsInfinite_TransmittanceZero()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // at 26 km the horizon is at μ = −0.1232: −0.05 still sees the star past the limb, −0.5 is solid ground
        var inp = new List<Vector4>
        {
            new(26, -.5f, 0, 0), new(0, 1, 1, 1),
            new(26, -.05f, 0, 0), new(0, 1, 1, 1),
            new(26, 0, 0, 0), new(0, 1, 1, 1),
        };
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(Worlds(), [.. inp]);
                Assert.True(got[0].Column >= 1e30, $"{p}: a star behind the planet must give a blocked column, not {got[0].Column:R}");
                var blocked = p.Air(Worlds(), [new Vector4(26, -.5f, 1e30f, 0), new Vector4(0, 1, 1, 1)])[0];
                foreach (var (t, name) in new[] { (blocked.Flat, "rgb-flat"), (blocked.XyzFlat, "xyz-flat"), (blocked.XyzRay, "xyz-rayleigh") })
                    Assert.True(t.X == 0 && t.Y == 0 && t.Z == 0, $"{p}: {name} must pass nothing through a blocked column, not {t}");
                Assert.True(double.IsFinite(got[1].Column) && got[1].Column > got[2].Column,
                    $"{p}: just past the limb the column is finite and longer than the horizontal one ({got[1].Column:R} vs {got[2].Column:R})");
            }
    }

    // ── the k-terms ───────────────────────────────────────────────────────────

    [Fact]
    public void Transmittance_IsTheKTermSum()
    {
        if (!OperatingSystem.IsMacOS()) return;
        double[] ns = [0, 1, 1e4];
        double[] taus = [0, .3];
        var src = new Vector3(.9f, .35f, .08f);
        var inp = new List<Vector4>();
        foreach (var n in ns)
            foreach (var tau in taus) { inp.Add(new Vector4(0, 1, (float)n, (float)tau)); inp.Add(new Vector4(0, src.X, src.Y, src.Z)); }
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(Worlds(), [.. inp]);
                var i = 0;
                foreach (var n in ns)
                    foreach (var tau in taus)
                    {
                        var g = got[i++];
                        foreach (var (table, actual, name) in new[] { (0, g.Flat, "rgb-flat"), (1, g.XyzFlat, "xyz-flat"), (2, g.XyzRay, "xyz-rayleigh") })
                        {
                            var want = KTermSum(Table(table), n, tau);
                            for (var c = 0; c < 3; c++)
                                Assert.True(Math.Abs(actual[c] - want[c]) <= 1e-5 + 1e-5 * Math.Abs(want[c]),
                                    $"{p}: {name} channel {c} at N = {n}, τR = {tau}: expected {want[c]:R}, got {actual[c]:R}");
                        }
                        foreach (var (rayleigh, actual) in new[] { (false, g.LightFlat), (true, g.LightRay) })
                        {
                            var want = LightTwin(src, n, tau, rayleigh);
                            for (var c = 0; c < 3; c++)
                                Assert.True(Math.Abs(actual[c] - want[c]) <= 1e-5 + 1e-5 * Math.Abs(want[c]),
                                    $"{p}: halCl2Light ({(rayleigh ? "rayleigh" : "flat")}) channel {c} at N = {n}, τR = {tau}: "
                                    + $"expected {want[c]:R}, got {actual[c]:R}");
                        }
                    }
                // the light keeps its sign: this source is out of gamut through the band, and nothing clamps it here
                var deep = p.Air(Worlds(), [new Vector4(0, 1, 300, 0), new Vector4(0, 0, .6f, .9f)])[0];
                log.WriteLine($"{p}: a blue source through 300 of Cl₂ comes back {deep.LightFlat}");
                Assert.True(deep.LightFlat.Y < 0 || deep.LightFlat.Z < 0, $"{p}: an out-of-gamut result must keep its sign, not {deep.LightFlat}");
            }
    }

    [Fact]
    public void AirConstants_AreTheSpecs()
    {
        if (!OperatingSystem.IsMacOS()) return;
        double[] want = [172.17, 14.2483, 2087.76, 22.32, 6406, 8.314462618, 1e30, 4, 4];
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.AirConstants();
                for (var i = 0; i < want.Length; i++) Rel(want[i], got[i], 1e-6, $"{p}: air constant {i}");
                for (var i = 0; i < 9; i++)
                {
                    Rel(XyzToSrgb[i], got[9 + i], 1e-6, $"{p}: xyz→sRGB entry {i}");
                    Rel(SrgbToXyz[i], got[18 + i], 1e-6, $"{p}: sRGB→xyz entry {i}");
                }
                // the camera-side guard: the floor below which a channel of T_f counts as having let nothing through,
                // so the ratio rule divides by it no further (a 0/0 once produced a NaN that spread over the frame)
                Rel(1e-30, got[27], 1e-6, $"{p}: the transmittance guard");
            }
    }

    // ── the sky ───────────────────────────────────────────────────────────────

    /// <summary>A halogen planet and its star packed as the renderer packs them (<see cref="BodyLook.Pack"/>), with the
    /// air on and no haze or ozone — the twin's own air (<c>halogen_air</c>: grey haze off, no ozone), so the sky the
    /// probe draws is the sky Julia computes.</summary>
    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) SkyScene(double haze = 0, double density = 1)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        star.Params().First(q => q.Id == "temperature").Set(Teff);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", haze), ("ozone", 0.0), ("multiScatter", 1.0),
            ("density", density), ("stormCover", 0.0) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }

    /// <summary>The sky looking along <paramref name="view"/> from <paramref name="altKm"/> above the datum, with the
    /// star along <paramref name="sun"/>: linear sRGB radiance, signed, before any clamp.</summary>
    static Vector4[] SkyRay(double altKm, D3 view, D3 sun)
    {
        var o = new Vector4(0, 0, (float)(1 + altKm / W.RadiusKm), 1);          // look index 1: the planet
        var v = view.Normalized; var s = sun.Normalized;
        var mean = BodyLook.StarAt(Teff).Mean;
        return
        [
            o,
            new Vector4((float)v.X, (float)v.Y, (float)v.Z, 0),                 // world index 0
            new Vector4((float)s.X, (float)s.Y, (float)s.Z, .02f),              // the twin's star_angle
            new Vector4(mean, 0),
        ];
    }

    [Fact]
    public void LowlandsAreOrange_SummitsYellowGreen()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = SkyScene();
        var sun = new D3(Math.Cos(20 * Math.PI / 180), 0, Math.Sin(20 * Math.PI / 180));
        var zenith = new D3(0, 0, 1);
        var inp = new List<Vector4>();
        inp.AddRange(SkyRay(1e-6 * W.RadiusKm, zenith, sun));
        inp.AddRange(SkyRay(26, zenith, sun));
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var got = p.Sky(worlds, looks, lakes, [.. inp]);
        var (lo, hi) = (got[0].Radiance, got[1].Radiance);
        static double GR(Vector3 c) => c.Y / c.X;
        static double BR(Vector3 c) => c.Z / c.X;
        log.WriteLine($"datum: {lo} (G/R {GR(lo):0.0000}, B/R {BR(lo):0.0000}); 26 km: {hi} (G/R {GR(hi):0.0000}, B/R {BR(hi):0.0000})");
        log.WriteLine($"Julia: datum G/R {GoverR0:0.0000}, B/R 0; 26 km G/R {GoverR26:0.0000}, B/R 0");
        Assert.True(lo.X > 0 && hi.X > 0, $"the sky must carry red at both altitudes ({lo}, {hi})");
        // Ruling F: Julia's numbers govern, with a 25% margin
        Rel(GoverR0, GR(lo), .25, "the lowland sky's G/R");
        Rel(GoverR26, GR(hi), .25, "the summit sky's G/R");
        // No blue: the probe reports the signed radiance before the clamp (Ruling G keeps the sign through the air
        // piece's sum), so the test asks both that the blue is nowhere near a channel of its own and that what the
        // renderer's own clamp writes to the pixel is nothing at all — Julia's clamped B/R is exactly 0.
        Assert.True(Math.Abs(BR(lo)) < .02, $"the lowland sky has no blue in it (B/R {BR(lo):R})");
        Assert.True(lo.Z <= 0 && hi.Z <= 0, $"the clamp leaves no blue at either altitude ({lo.Z:R}, {hi.Z:R})");
        Assert.True(GR(hi) >= 2 * GR(lo), $"the summit sky is at least twice as green as the lowlands' ({GR(hi):R} against {GR(lo):R})");
    }

    [Fact]
    public void CameraSideTransmittance_StaysFiniteAndUnderOne()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = SkyScene();
        var sun = new D3(Math.Cos(20 * Math.PI / 180), 0, Math.Sin(20 * Math.PI / 180));
        var inp = new List<Vector4>();
        inp.AddRange(SkyRay(1e-6 * W.RadiusKm, new D3(-1, 0, .02), sun));   // the long horizontal path the guard broke once
        inp.AddRange(SkyRay(1e-6 * W.RadiusKm, new D3(0, 0, 1), sun));
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        foreach (var g in p.Sky(worlds, looks, lakes, [.. inp]))
        {
            log.WriteLine($"L = {g.Radiance}, Tc = {g.Transmittance}, Ncl = {g.Ncl:R}, τR = {g.TauR:R}");
            for (var c = 0; c < 3; c++)
                Assert.True(float.IsFinite(g.Transmittance[c]) && g.Transmittance[c] >= 0 && g.Transmittance[c] <= 1,
                    $"the camera-side transmittance must stay finite in [0, 1], not {g.Transmittance}");
            Assert.True(double.IsFinite(g.Ncl) && g.Ncl > 0 && double.IsFinite(g.TauR) && g.TauR > 0,
                $"the ray state must be finite and positive ({g.Ncl:R}, {g.TauR:R})");
        }
    }

    [Fact]
    public void Haze_IsGreyOnAHalogenWorld()
    {
        // Ruling Q: the haze is dust, Ångström 0, and its density is the layer's haze alone — not scaled by the layer's
        // air density, which is the O₂ physics' on a halogen world
        var (_, looks, _) = SkyScene(haze: 1);
        var planet = looks.First(l => l.Info.Y == BodyLook.Planet);
        var s = planet.C; var e = planet.D;
        Rel(s.X, s.Y, 1e-6, "the Mie scattering is grey (G against R)");
        Rel(s.X, s.Z, 1e-6, "the Mie scattering is grey (B against R)");
        Rel(e.X, e.Y, 1e-6, "the Mie extinction is grey (G against R)");
        Rel(e.X, e.Z, 1e-6, "the Mie extinction is grey (B against R)");
        // 3.996e-6 per metre at the ground for haze 1 (MographLook's mie_scatter at Ångström 0), per planet radius here,
        // and the single-scattering albedo is 0.9
        Rel(3.996e-6 * W.RadiusKm * 1000, s.X, 1e-5, "the grey Mie scattering coefficient");
        Rel(s.X / .9, e.X, 1e-5, "the Mie extinction is the scattering over the albedo");
        var (_, dense, _) = SkyScene(haze: 1, density: 5);
        var d = dense.First(l => l.Info.Y == BodyLook.Planet);
        Rel(s.X, d.C.X, 1e-9, "the haze does not move with the layer's air density");
        Rel(planet.B.X, d.B.X, 1e-9, "nor does the O₂ Rayleigh, which is the world's own physics");
    }
}
