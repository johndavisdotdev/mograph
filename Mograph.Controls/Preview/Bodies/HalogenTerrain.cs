using System.Numerics;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// The halogen planet's terrain, the twin in double of Halogen.metal (line for line the same algorithm; the shader runs it
/// in float): integer-hash gradient noise on a ladder of octaves, the height field built from it, and the anchor that
/// keeps it exact near the camera.
/// <para>
/// Octave k of the ladder samples the noise at <c>Tᵏ q</c>: q the unit direction, T Bodies.metal's lkTurn (a rotation
/// times 2.03), so octave k has 2.03ᵏ lattice cells per planet radius: 3390 km at k = 0, 2.8 km at k = 10 and 1.2 m at
/// k = 21, the finest. Float can't hold a metre at planet scale, so when the camera is near, the CPU anchors every octave
/// (<see cref="Anchor"/>): it computes the anchor direction's lattice cell and fraction in double, and the shader adds
/// <c>Tᵏ dq</c>, dq the small, precise offset of the point's direction from the anchor's. Octaves 0–10 (wavelengths over
/// 2 km) shape the land and may be domain-warped; octaves 11–21 are detail and never are.
/// </para>
/// <para>
/// The height (km above the datum), as layers: provinces (−2 to +4 km); massifs, a ridged multifractal at ~200 km in
/// mountain belts, peaks to <see cref="HalogenWorld.PeakKm"/>; rifts, canyons ~100 km wide along the warped zero lines of
/// a noise, floors to −<see cref="HalogenWorld.RiftKm"/>, their walls eroded into alcoves and terraced into strata in
/// steps of 300–600 m; the province roughness from 199 km down — the cratered south's relief on the highland side of the
/// province midline, the smooth northern plains' on the other; and detail down to the pixel footprint. The detail and the
/// province roughness follow Mars' measured spectral regimes (<see cref="ShortGain"/>, <see cref="PlainsGain"/>). Every octave fades to its mean as its cells near the footprint,
/// as lkFbm's do. The height stays within [−RiftKm − 1, PeakKm + 1] by construction.
/// </para>
/// </summary>
public static class HalogenTerrain
{
    /// <summary>Octaves on the ladder (k = 0 … 21), all anchored when the camera is near.</summary>
    public const int Octaves = 22;
    /// <summary>The last octave that shapes the land (warped; 2.8 km); octaves above it are detail.</summary>
    public const int Land = 10;
    /// <summary>The march's slope bound L (halSlopeBound): a step is (altitude − height)/L, at least half a pixel. The
    /// steepest slopes, terrace risers in the rift walls, reach about 3 (measured from 1 m to 10 km baselines); with L = 3 a
    /// step can't pass through a crest, so massifs keep their silhouettes against the sky.</summary>
    public const float SlopeBound = 3f;
    /// <summary>The march's step cap at a 1080p pixel, <see cref="BasePix"/> (halMaxSteps): about twice what any such ray
    /// takes, at most 2108 steps, a ray from 10 km up that skims the land beyond the visible horizon and misses it, out to
    /// 600 km (hits take at most 1112).</summary>
    public const int MaxSteps = 4096;
    /// <summary>A 1080p pixel (rad), 60° across 1920 px (halBasePix): the pixel <see cref="MaxSteps"/> is for.</summary>
    public const float BasePix = 5.45e-4f;
    /// <summary>The step cap's ceiling (halMaxStepsCeil), reached at a pixel 16 times finer than <see cref="BasePix"/>.</summary>
    public const int MaxStepsCeiling = 65536;

    /// <summary>The march's step cap for a pixel of <paramref name="pix"/> radians (halMaxStepsFor): MaxSteps ·
    /// max(1, BasePix/pix), up to MaxStepsCeiling. Steps are at least half a pixel's footprint, so a finer pixel takes
    /// proportionally more of them along a grazing ray (at 8K, 60° across 7680 px, a ray from 10 km takes up to 4603).
    /// pix is floored first, so 0 can't divide by zero. In float, as the shader computes it.</summary>
    public static int MaxStepsFor(float pix)
    {
        var p = MathF.Max(pix, 1e-9f);
        return (int)MathF.Min(MaxSteps * MathF.Max(1f, BasePix / p), MaxStepsCeiling);
    }
    /// <summary>The footprint (planet radii, 6.78 m) under which an anchored height runs in double-float (df64), not float
    /// (halPreciseFp). The float height's error is nearly constant in metres — up to 0.092 m at every footprint from 0.21 m
    /// to 868 m (measured 0 to 300 km from the anchor; 99th percentile 0.06 m) — since it comes from the float fraction of
    /// large lattice coordinates, not from the distance. So the gate is not an absolute length but the point where that
    /// error stops being a significant part of a pixel: the footprint it is given is the pixel's own footprint at the
    /// sample (pix·t), and from this footprint up the error is under a tenth of it (1.4% here). No pixel size enters:
    /// pix·t already carries it.
    /// The error used to be four times this (0.35 m), because the old terrace profile multiplied a slope — and with it the
    /// height's own float error — by up to 3.3; the strata that replaced it add a bounded displacement instead. The gate
    /// could now sit a doubling lower, at 5e-7, but Ruling AS pins it: it is a doubling more conservative than it needs to
    /// be, which costs df64 over a wider band and is safe.</summary>
    public const float PreciseFootprint = 2e-6f;

    // The recipe's constants are the shader's floats (Halogen.metal writes them as float literals), so that the twin, in
    // double, and the shader's double-float path compute the same function to ~1e-14.
    /// <summary>The octave frequency ratio: octave k has 2.03ᵏ lattice cells to the planet radius.</summary>
    public const double Lacunarity = 2.03f;
    const double WarpAmp = .015f / 1.5f;             // the warp's first amplitude (planet radii; .015 over the octaves' 1.5)
    const double ProvScale = .15f;                   // provinces: the fBm value that gives ±0.7 of the −2…+4 km range
    const double BeltLo = -.04f, BeltHi = .12f;      // mountain belts where the belt noise rises through these
    const double DomeHi = .22f;                      // a massif's dome is full where the dome noise reaches this
    const double CrestTop = .8f;                     // km under the peak height that the highest crests reach
    const double RiftLo = .05f, RiftHi = .15f;       // rift provinces where the rift-belt noise rises through these
    const double Tau1 = .07f, Tau2 = .05f;           // the canyon fields' values at the rims: main canyons, tributaries
    const double FloorEdge = .3f;                    // a canyon's flat floor reaches .3 of the way to its rim
    const double Alcove = 2;                         // alcoves cut back into the walls, in units of the rim distance
    const double Branch = .65f;                      // tributaries' depth, of the main canyons'
    const double DetailAmp = .3f;                    // detail: amplitude at octave 6 (48 km)
    // Mars' two spectral regimes. Aharonson, Zuber and Rothman, JGR 106 (E10) (2001) 23723, doi:10.1029/2000JE001403, §8:
    // MOLA's profiles fall as k^−β with β ≈ 2.1 at 20–200 km in the cratered southern highlands and β ≈ 3.4 at 0.7–7 km
    // in both the highlands and the northern plains. An fBm whose amplitude falls by g an octave, at the ladder's
    // lacunarity 2.03, has the 1-D spectrum k^−β, β = 1 + 2H, H = −ln g / ln 2.03; so g = 2.03^−(β−1)/2. Pinned to the
    // shader's by ProbeStructs_AreKerrs_AndTheTurnsAreLkTurns.
    /// <summary>The detail's gain from octave 6 to <see cref="ShortFrom"/> (as it was before the regimes were measured).</summary>
    public const float DetailGain = .55f;
    /// <summary>The gain into every octave from <see cref="ShortFrom"/> on, the detail's and the highland roughness's:
    /// 2.03^−1.2, β = 3.4.</summary>
    public const float ShortGain = .4276f;
    /// <summary>The first octave of the short regime: octave 9, 5.8 km, the coarsest in the 0.7–7 km band (octaves 9–12).</summary>
    public const int ShortFrom = 9;
    /// <summary>The highland roughness's gain from <see cref="HighlandFrom"/> up to <see cref="ShortFrom"/>: 2.03^−0.55,
    /// β = 2.1.</summary>
    public const float HighlandGain = .6774f;
    /// <summary>The highland roughness's first octave, 4 (199 km, the long band's top), and its amplitude there (km): the
    /// amplitude puts the median highland window's RMS slope at MOLA's spacing near 4°, inside Aharonson's 3–10° for the
    /// southern highlands (SlopeClasses_ByRegion_AreMars).</summary>
    public const int HighlandFrom = 4;
    /// <summary>See <see cref="HighlandFrom"/>.</summary>
    public const float HighlandAmp = 4f;
    /// <summary>The highland weight's ramp in province height P (km): 0 under HighlandLo, 1 over HighlandHi. It straddles
    /// the province midline, P = 1 km (the province noise's zero, the middle of its −2…+4 km range), so the two sides of
    /// the dichotomy are the plains and the highlands.</summary>
    public const float HighlandLo = .85f, HighlandHi = 1.15f;
    /// <summary>The plains roughness's gain from <see cref="HighlandFrom"/> up to <see cref="ShortFrom"/>: 2.03^−0.2, β = 1.4
    /// — Aharonson's region B, the smooth northern plains, at 20–200 km (Ruling BV) — and <see cref="ShortGain"/> from there
    /// on. It is the highland roughness's other side: the same octaves of the same noise, weighted by one minus the highland
    /// weight, so the two meet across the province midline as one layer whose spectrum changes with the province.</summary>
    public const float PlainsGain = .868f;
    /// <summary>The plains roughness's amplitude at <see cref="HighlandFrom"/> (km). Three of Aharonson's plains statistics
    /// bound it, measured by region (PowerSpectrum_Plains_AreRegionB, SlopeClasses_ByRegion_AreMars): β at 20–200 km
    /// inside region B's 1.4 ± 0.35 needs at least about 0.13 km (1.81 at 0.1); the plains' RMS slope class, at least half
    /// of the 35 km windows at 0.2–0.8°, holds to about 0.3 km (56% there, 1% at 0.5); β at 0.7–7 km is 3.4 throughout.
    /// 0.2 is the smallest round amplitude inside region B, and the middle of that range: β 1.65, 98% of the windows in
    /// class, their median 0.55°.</summary>
    public const float PlainsAmp = .2f;

    // The strata, after Terragen's Strata and Outcrops geometry: see halStrataKm in Halogen.metal, which carries the
    // reasoning. Pinned to the shader's by GpuStrataConstants_MatchTheTwin.
    public const float StrataKm = .3f;               // half the band: 300 m where the step layer is low, 600 m where high
    public const float StrataDipKm = .4f;            // the bands' slow dip (km)
    public const float StrataHard = .25f;            // the hard layer, a quarter of the band
    public const float StrataAmp = .03f;             // its relief, as a fraction of the band it sits in
    public const int StrataOctaves = 3;              // bands, each half the one before
    public const float StrataFade = 2.5f;            // the footprint fade's slope, as every octave's
    public const float StrataGateLo = .25f, StrataGateHi = .6f;   // the slope gate, on 4c(1−c) and m·ridge

    // the layers' seeds (offsets of the integer lattice)
    // (the warp takes 8, 9 and 10; the erosion's gullies 14, HalogenErosion.LGully)
    const int LProv = 0, LBelt = 1, LRiftBelt = 2, LRift = 3, LStep = 4, LDip = 5, LRidge = 6, LDetail = 7, LWarp = 8, LErode = 11,
        LDome = 12, LBranch = 13;
    /// <summary>The highland roughness's layer (halLHighland).</summary>
    public const int LHighland = 15;

    /// <summary>lkTurn's entries, row-major, as the float the shader has: Bodies.metal's float3x3 of columns
    /// (0, 1.6, 1.2), (−1.6, .72, −.96), (−1.2, −.96, 1.28), times 2.03/2 (halTurn in Halogen.metal is the same).</summary>
    public static readonly IReadOnlyList<float> Turn = TurnEntries();
    static readonly double T0 = Turn[0], T1 = Turn[1], T2 = Turn[2], T3 = Turn[3], T4 = Turn[4], T5 = Turn[5], T6 = Turn[6], T7 = Turn[7], T8 = Turn[8];

    /// <summary>Tᵏ for k = 0 … 21, row-major, 9 entries an octave: each computed in double from <see cref="Turn"/>'s float
    /// entries, then rounded to float. The shader turns a direction to octave k with one product by its table (halTurnPow),
    /// not k products by T, whose float errors would grow with k (to a metre at planet scale).</summary>
    public static readonly IReadOnlyList<float> TurnPowers = TurnPowerEntries(false);

    /// <summary>The rest of Tᵏ for the land octaves k = 0 … <see cref="Land"/>: Tᵏ − <see cref="TurnPowers"/>, rounded to
    /// float (halTurnPowLo). With it the shader's double-float path turns dq by Tᵏ to ~48 bits.</summary>
    public static readonly IReadOnlyList<float> TurnPowersLo = TurnPowerEntries(true);

    static float[] TurnPowerEntries(bool lo)
    {
        var r = new float[(lo ? Land + 1 : Octaves) * 9];
        double[] m = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        for (var k = 0; k < r.Length / 9; k++)
        {
            for (var i = 0; i < 9; i++) r[9 * k + i] = lo ? (float)(m[i] - (float)m[i]) : (float)m[i];
            var n = new double[9];
            for (var row = 0; row < 3; row++)
                for (var col = 0; col < 3; col++)
                    n[3 * row + col] = Turn[3 * row] * m[col] + Turn[3 * row + 1] * m[3 + col] + (double)Turn[3 * row + 2] * m[6 + col];
            m = n;
        }
        return r;
    }

    static float[] TurnEntries()
    {
        const float s = 2.03f / 2f;
        float[] cols = [0f, 1.6f, 1.2f, -1.6f, .72f, -.96f, -1.2f, -.96f, 1.28f];
        var m = new float[9];
        for (var row = 0; row < 3; row++) for (var col = 0; col < 3; col++) m[3 * row + col] = (float)(cols[3 * col + row] * s);
        return m;
    }

    /// <summary>T·y: one step of the octave ladder, in double, as the base field and the anchor iterate it.</summary>
    internal static D3 Turned(D3 y) => new(T0 * y.X + T1 * y.Y + T2 * y.Z, T3 * y.X + T4 * y.Y + T5 * y.Z, T6 * y.X + T7 * y.Y + T8 * y.Z);

    /// <summary>The shell the terrain lies in, as radii of the planet: [1 + (−RiftKm − 1)/R, 1 + (PeakKm + 1)/R].</summary>
    public static (double Inner, double Outer) Shell(HalogenWorld w) => (1 + (-w.RiftKm - 1) / w.RadiusKm, 1 + (w.PeakKm + 1) / w.RadiusKm);

    // ── noise ──

    const float Inv32 = 1f / 4294967296f;

    /// <summary>A layer's lattice offset s = seed·16 + layer; the lattice is shifted by int3(s·7919, s·104729, s·1299709).</summary>
    static uint Layer(int seed, int layer) => unchecked((uint)(seed * 16 + layer));

    /// <summary>
    /// Gradient (Perlin) noise with the quintic fade at octave coordinate (x, y, z), within ±√3/2: the cell is floor of the
    /// coordinate, offset by layer s's shift; each corner's gradient is normalize(float3(h)/2³² − .5) for h = PCG3D of the
    /// corner (Jarzynski and Olano 2020: v = v·1664525 + 1013904223; v.x += v.y·v.z, …; v ^= v ≫ 16; v.x += v.y·v.z, …),
    /// its components made in float exactly as the shader makes them (they are the lattice's constants), then normalized in
    /// double. Written out in full, since the tests run a debug build, where the JIT inlines nothing.
    /// </summary>
    static double N(double x, double y, double z, uint s)
    {
        double cx = Math.Floor(x), cy = Math.Floor(y), cz = Math.Floor(z);
        double fx = x - cx, fy = y - cy, fz = z - cz;
        return Cell((int)cx, (int)cy, (int)cz, fx, fy, fz, s);
    }

    /// <summary>The noise at fraction f of the integer cell c (of layer s's lattice).</summary>
    static double Cell(int cx, int cy, int cz, double fx, double fy, double fz, uint s)
    {
        uint bx, by, bz, hx, hy, hz;
        double gx, gy, gz, l;
        unchecked { bx = (uint)cx + s * 7919u; by = (uint)cy + s * 104729u; bz = (uint)cz + s * 1299709u; }
        double ux = fx * fx * fx * (fx * (fx * 6 - 15) + 10), uy = fy * fy * fy * (fy * (fy * 6 - 15) + 10), uz = fz * fz * fz * (fz * (fz * 6 - 15) + 10);
        unchecked
        {
            hx = (bx) * 1664525u + 1013904223u; hy = (by) * 1664525u + 1013904223u; hz = (bz) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n000 = (gx * (fx) + gy * (fy) + gz * (fz)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx + 1) * 1664525u + 1013904223u; hy = (by) * 1664525u + 1013904223u; hz = (bz) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n100 = (gx * (fx - 1) + gy * (fy) + gz * (fz)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx) * 1664525u + 1013904223u; hy = (by + 1) * 1664525u + 1013904223u; hz = (bz) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n010 = (gx * (fx) + gy * (fy - 1) + gz * (fz)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx + 1) * 1664525u + 1013904223u; hy = (by + 1) * 1664525u + 1013904223u; hz = (bz) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n110 = (gx * (fx - 1) + gy * (fy - 1) + gz * (fz)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx) * 1664525u + 1013904223u; hy = (by) * 1664525u + 1013904223u; hz = (bz + 1) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n001 = (gx * (fx) + gy * (fy) + gz * (fz - 1)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx + 1) * 1664525u + 1013904223u; hy = (by) * 1664525u + 1013904223u; hz = (bz + 1) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n101 = (gx * (fx - 1) + gy * (fy) + gz * (fz - 1)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx) * 1664525u + 1013904223u; hy = (by + 1) * 1664525u + 1013904223u; hz = (bz + 1) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n011 = (gx * (fx) + gy * (fy - 1) + gz * (fz - 1)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            hx = (bx + 1) * 1664525u + 1013904223u; hy = (by + 1) * 1664525u + 1013904223u; hz = (bz + 1) * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            gx = (float)((float)hx * Inv32 - .5f); gy = (float)((float)hy * Inv32 - .5f); gz = (float)((float)hz * Inv32 - .5f); l = gx * gx + gy * gy + gz * gz;
            var n111 = (gx * (fx - 1) + gy * (fy - 1) + gz * (fz - 1)) / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            double x00 = n000 + (n100 - n000) * ux, x10 = n010 + (n110 - n010) * ux, x01 = n001 + (n101 - n001) * ux, x11 = n011 + (n111 - n011) * ux;
            double y0 = x00 + (x10 - x00) * uy, y1 = x01 + (x11 - x01) * uy;
            return y0 + (y1 - y0) * uz;
        }
    }

    /// <summary>A lattice point's random pivot in [0,1)³: PCG3D's three words over 2³², the same hash
    /// <see cref="Cell"/> takes its corner gradients from, without the −½ and the normalize. The erosion filter's cells
    /// pivot on it (halPivot).</summary>
    public static void Pivot(uint bx, uint by, uint bz, out double px, out double py, out double pz)
    {
        unchecked
        {
            uint hx = bx * 1664525u + 1013904223u, hy = by * 1664525u + 1013904223u, hz = bz * 1664525u + 1013904223u;
            hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            px = (float)hx * Inv32; py = (float)hy * Inv32; pz = (float)hz * Inv32;
        }
    }

    /// <summary>
    /// The analytic gradient of <see cref="N"/> with respect to its own octave coordinate (halNG).
    /// <para>IQ's <i>morenoise</i> form: the trilinear blend of the eight corner gradients, plus the interpolation's own
    /// derivative through the quintic fade, <c>u'(f) = 30 f²(f−1)²</c>. The quintic is required — with the cubic
    /// <c>3f²−2f³</c> the second derivative jumps at the cell walls and the gradient is discontinuous. Exact, so a gully
    /// aligned to it is aligned to the real slope, and about five times cheaper than the five samples a central difference
    /// would take.</para>
    /// </summary>
    internal static double NG(double x, double y, double z, uint s, out D3 grad)
    {
        double cx = Math.Floor(x), cy = Math.Floor(y), cz = Math.Floor(z);
        double fx = x - cx, fy = y - cy, fz = z - cz;
        uint bx, by, bz;
        unchecked { bx = (uint)(int)cx + s * 7919u; by = (uint)(int)cy + s * 104729u; bz = (uint)(int)cz + s * 1299709u; }
        double ux = fx * fx * fx * (fx * (fx * 6 - 15) + 10), uy = fy * fy * fy * (fy * (fy * 6 - 15) + 10),
            uz = fz * fz * fz * (fz * (fz * 6 - 15) + 10);
        double dx1 = 30 * fx * fx * (fx * (fx - 2) + 1), dy1 = 30 * fy * fy * (fy * (fy - 2) + 1), dz1 = 30 * fz * fz * (fz * (fz - 2) + 1);
        Span<double> n = stackalloc double[8];
        double sgx = 0, sgy = 0, sgz = 0;
        for (var i = 0; i < 8; i++)
        {
            int dx = i & 1, dy = (i >> 1) & 1, dz = (i >> 2) & 1;
            uint hx, hy, hz;
            unchecked
            {
                hx = (bx + (uint)dx) * 1664525u + 1013904223u; hy = (by + (uint)dy) * 1664525u + 1013904223u; hz = (bz + (uint)dz) * 1664525u + 1013904223u;
                hx += hy * hz; hy += hz * hx; hz += hx * hy; hx ^= hx >> 16; hy ^= hy >> 16; hz ^= hz >> 16; hx += hy * hz; hy += hz * hx; hz += hx * hy;
            }
            double gx = (float)((float)hx * Inv32 - .5f), gy = (float)((float)hy * Inv32 - .5f), gz = (float)((float)hz * Inv32 - .5f);
            var l = gx * gx + gy * gy + gz * gz;
            var inv = 1 / Math.Sqrt(l > 1e-20 ? l : 1e-20);
            gx *= inv; gy *= inv; gz *= inv;
            n[i] = gx * (fx - dx) + gy * (fy - dy) + gz * (fz - dz);
            var wgt = (dx == 0 ? 1 - ux : ux) * (dy == 0 ? 1 - uy : uy) * (dz == 0 ? 1 - uz : uz);
            sgx += wgt * gx; sgy += wgt * gy; sgz += wgt * gz;
        }
        double x00 = n[0] + (n[1] - n[0]) * ux, x10 = n[2] + (n[3] - n[2]) * ux, x01 = n[4] + (n[5] - n[4]) * ux, x11 = n[6] + (n[7] - n[6]) * ux;
        double y0 = x00 + (x10 - x00) * uy, y1 = x01 + (x11 - x01) * uy;
        var du = ((n[1] - n[0]) + ((n[3] - n[2]) - (n[1] - n[0])) * uy) * (1 - uz) + ((n[5] - n[4]) + ((n[7] - n[6]) - (n[5] - n[4])) * uy) * uz;
        grad = new D3(sgx + du * dx1, sgy + (x10 - x00) * (1 - uz) * dy1 + (x11 - x01) * uz * dy1, sgz + (y1 - y0) * dz1);
        return y0 + (y1 - y0) * uz;
    }

    /// <summary>Tᵏ·v, by octave k's table (halTurned, the direction form).</summary>
    public static D3 TurnedPow(int k, D3 v)
    {
        var m = TurnPowers; var o = 9 * k;
        return new D3((double)m[o] * v.X + (double)m[o + 1] * v.Y + (double)m[o + 2] * v.Z,
            (double)m[o + 3] * v.X + (double)m[o + 4] * v.Y + (double)m[o + 5] * v.Z,
            (double)m[o + 6] * v.X + (double)m[o + 7] * v.Y + (double)m[o + 8] * v.Z);
    }

    /// <summary>(Tᵏ)ᵀ·g (halTurnedT): a gradient with respect to octave k's coordinate taken back to q. T is a rotation
    /// times 2.03, so (Tᵏ)⁻ᵀ = Tᵏ/2.03²ᵏ and turning a gradient needs only the transposed read of the same table — no
    /// inverse, and the angles a gradient makes are carried unchanged.</summary>
    public static D3 TurnedPowT(int k, D3 g)
    {
        var m = TurnPowers; var o = 9 * k;
        return new D3((double)m[o] * g.X + (double)m[o + 3] * g.Y + (double)m[o + 6] * g.Z,
            (double)m[o + 1] * g.X + (double)m[o + 4] * g.Y + (double)m[o + 7] * g.Z,
            (double)m[o + 2] * g.X + (double)m[o + 5] * g.Y + (double)m[o + 8] * g.Z);
    }

    static double Mix(double a, double b, double t) => a + (b - a) * t;
    static double Smoothstep(double e0, double e1, double x) { var t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }
    /// <summary>d(smoothstep)/dx, zero outside the band (halSmoothD).</summary>
    static double SmoothstepD(double e0, double e1, double x)
    {
        var t = (x - e0) / (e1 - e0);
        return t <= 0 || t >= 1 ? 0 : 6 * t * (1 - t) / (e1 - e0);
    }

    static int SeedOf(HalogenWorld w) => (int)Math.Floor((double)(float)w.Seed + .5);

    // ── the height field ──

    /// <summary>
    /// One evaluation of the height field: the height (km above the datum), the land height under it (the same field with
    /// its detail octaves left off), the erosion filter's own contribution, and the analytic tangential gradient
    /// (km per planet radius of arc) that orients and scales the gullies.
    /// <para><see cref="GradKm"/> is the exact gradient of a <em>nearby</em> field and not of
    /// <see cref="Km"/>: the height at a footprint no finer than <see cref="HalogenErosion.GradFp"/>, with the ridged
    /// crests rounded by <see cref="HalogenErosion.RidgeSoft"/>, and without the strata or the detail. Both departures
    /// are forced and both are measured — read those two constants. The height field's own slope is genuinely
    /// discontinuous (abs() at every crestline) and unbounded in its rate of change (the detail octaves reach 1.2 m), and
    /// a gully amplitude read from it is a cliff, not a gully.</para>
    /// </summary>
    public readonly record struct Ground(double Km, double LandKm, double ErosionKm, D3 GradKm);

    /// <summary>The composition's own masks at a point (Ruling BS), as <see cref="Compose"/> computes them: the province's
    /// height P (km, −2 to +4); the highland weight, which is 1 on the highland side of the province midline and 0 on the
    /// plains side (<see cref="HighlandLo"/>, <see cref="HighlandHi"/>); the massif weight m; and the canyon weight c.
    /// Where m and c are both exactly 0 there is no massif, canyon or strata term: the height is the province and the
    /// terms the highland weight gates.</summary>
    public readonly record struct Masks(double ProvinceKm, double Highland, double Massif, double Canyon);

    /// <summary>The footprint <see cref="MasksAt"/> reads at (planet radii, 3.4 km): every layer a mask uses ends at octave
    /// 7 (the alcoves' noise), which is whole here and at every finer footprint, so the masks are the same at all of
    /// them.</summary>
    const double MaskFp = 1e-3;

    /// <summary>The composition's masks at unit direction q (<see cref="Masks"/>), the same at every footprint under
    /// 3.4 km.</summary>
    public static Masks MasksAt(HalogenWorld w, D3 q)
    {
        Layers(w, q, MaskFp, out _, out var masks);
        return masks;
    }

    /// <summary>The noise basis's slope across the ground, root mean square, per unit of amplitude per lattice cell: the
    /// RMS gradient of <c>N</c> (the PCG3D gradient noise, unit corner gradients, quintic fade), 0.8623 per lattice unit
    /// measured from the noise itself over 400,000 random points (HalogenTerrainTests.NoiseSlopeRms_IsTheBasissOwn), times
    /// √(2/3) for the part of an isotropic 3-D gradient that lies in the tangent plane: 0.7040. A property of the basis,
    /// not of the terrain (halNoiseSlopeRms).</summary>
    public const float NoiseSlopeRms = .7040f;

    /// <summary>
    /// The slope the octaves the footprint fp has faded out would have carried, root mean square, as the shading folds it
    /// into its roughness (halDroppedSlope). Every layer that runs through the dropped octaves is in it (Ruling CM): the
    /// detail, and the province roughness — the highland layer on the highland side of the province midline, the plains'
    /// on the other, weighted by the province height at q as <see cref="Compose"/> weights them. The two share one noise,
    /// so their amplitudes add; the detail is a noise of its own, so its slope adds in quadrature, as each octave's does
    /// (the octaves are independent noises). Each octave's RMS slope is its amplitude over its cell times the basis's own
    /// <see cref="NoiseSlopeRms"/> (Ruling CR: until then it was taken as 1, which over-predicted by 1.4–1.6). The two
    /// multipliers the shading does not recompute take their values off the massifs and the canyons, which is where
    /// most ground is: the detail's 0.6 (it rises to 1.2 on the crests and walls) and the province roughness's
    /// (1 − m)(1 − c) = 1 (it falls to 0 on the massifs and the canyon floors).
    /// </summary>
    public static double DroppedSlope(HalogenWorld w, D3 q, double fp)
    {
        // the province height at q: the first four octaves of the province layer, unwarped, as Layers sums them
        var sProv = Layer(SeedOf(w), LProv);
        double prov = 0, yx = q.X, yy = q.Y, yz = q.Z, f = 1, t0, t1;
        for (var k = 0; k <= 3; k++)
        {
            var wk = Math.Clamp(2 - f * fp * 2.5, 0, 1);
            prov += wk * N(yx, yy, yz, sProv) * (k == 0 ? 1f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
            t0 = T0 * yx + T1 * yy + T2 * yz; t1 = T3 * yx + T4 * yy + T5 * yz; yz = T6 * yx + T7 * yy + T8 * yz; yx = t0; yy = t1;
            f *= Lacunarity;
        }
        var pv = prov / ProvScale;
        var hw = Smoothstep(HighlandLo, HighlandHi, 1 + 3 * pv / Math.Sqrt(1 + pv * pv));

        double R = (float)w.RadiusKm, a = DetailAmp, highA = HighlandAmp, plainA = PlainsAmp, s2 = 0;
        f = 1;
        for (var k = 0; k < Octaves; k++)
        {
            var wk = Math.Clamp(2 - f * fp * 2.5, 0, 1);
            var drop = (1 - wk) * f / R * NoiseSlopeRms;     // per km of amplitude, the octave's faded RMS slope
            if (k >= 6)
            {
                s2 += drop * drop * (.6 * a) * (.6 * a);
                a *= k + 1 >= ShortFrom ? ShortGain : DetailGain;
            }
            if (k >= HighlandFrom)
            {
                var ap = hw * highA + (1 - hw) * plainA;
                s2 += drop * drop * ap * ap;
                highA *= k + 1 >= ShortFrom ? ShortGain : HighlandGain;
                plainA *= k + 1 >= ShortFrom ? ShortGain : PlainsGain;
            }
            f *= Lacunarity;
        }
        return Math.Sqrt(s2);
    }

    /// <summary>The terrain height (km above the datum) at unit direction q, its detail faded at the footprint fp (planet
    /// radii; 0 keeps every octave). Includes the erosion filter.</summary>
    public static double HeightKm(HalogenWorld w, D3 q, double footprintRadii) => GroundAt(w, q, footprintRadii, true).Km;

    /// <summary>The height before the erosion filter. This is the field the basin-depth plane is flooded from — the filter
    /// needs a depth, and the depth needs a field, so the field it floods must be the one without it. Every other caller
    /// wants <see cref="HeightKm"/>.</summary>
    public static double BaseHeightKm(HalogenWorld w, D3 q, double footprintRadii) => GroundAt(w, q, footprintRadii, false).Km;

    /// <summary>
    /// The height field at unit direction q and footprint fp.
    /// <para><paramref name="erode"/> false leaves the erosion filter out (and with it the gradient it needs, so this is
    /// also the cheap path). There is one eroded field for every caller: the filter's only view-dependent law is the band
    /// limit every octave fades by (Ruling BJ), so the lake map and the renderer read the same heights at the same
    /// footprint.</para>
    /// </summary>
    public static Ground GroundAt(HalogenWorld w, D3 q, double footprintRadii, bool erode)
    {
        var fp = footprintRadii;
        var km = Layers(w, q, fp, out var landKm, out _);
        if (!erode) return new Ground(km, landKm, 0, default);
        var delta = HalogenErosion.DeltaKm(w, q, fp, landKm, out var gradKm);
        return new Ground(km + delta, landKm, delta, gradKm);
    }

    /// <summary>The height before the erosion filter at q and footprint fp: the warp, the octaves and their
    /// composition (halHeightKmF up to halCompose), with the land under the detail and the composition's masks beside
    /// it.</summary>
    static double Layers(HalogenWorld w, D3 q, double fp, out double landKm, out Masks masks)
    {
        var seed = SeedOf(w);
        uint sWarp = Layer(seed, LWarp), sProv = Layer(seed, LProv), sBelt = Layer(seed, LBelt), sRiftBelt = Layer(seed, LRiftBelt),
            sDip = Layer(seed, LDip), sStep = Layer(seed, LStep), sRift = Layer(seed, LRift), sBranch = Layer(seed, LBranch),
            sDome = Layer(seed, LDome), sErode = Layer(seed, LErode), sRidge = Layer(seed, LRidge), sDetail = Layer(seed, LDetail),
            sHigh = Layer(seed, LHighland);
        double yx, yy, yz, t0, t1, f, wk;

        // the warp: three noises over octaves 1–2, a displacement (planet radii) of the land layers that are warped
        double wx = 0, wy = 0, wz = 0, a = WarpAmp;
        yx = q.X; yy = q.Y; yz = q.Z; f = 1;
        for (var k = 0; k <= 2; k++)
        {
            wk = 2 - f * fp * 2.5; wk = wk < 0 ? 0 : wk > 1 ? 1 : wk;
            if (k >= 1)
            {
                var aw = a * wk;
                wx += aw * N(yx, yy, yz, sWarp); wy += aw * N(yx, yy, yz, sWarp + 1); wz += aw * N(yx, yy, yz, sWarp + 2);
                a *= .5;
            }
            t0 = T0 * yx + T1 * yy + T2 * yz; t1 = T3 * yx + T4 * yy + T5 * yz; yz = T6 * yx + T7 * yy + T8 * yz; yx = t0; yy = t1;
            f *= Lacunarity;
        }

        // the octaves; each layer's sum is normalized by its amplitudes' total, so a faded octave leaves its mean
        double prov = 0, belt = 0, riftBelt = 0, rift = 0, branch = 0, dome = 0, step = 0, dip = 0, erodeN = 0, detail = 0;
        double ridge = 0, ridgeW = 1, ridgeA = 1, ridgeN = 0, detailA = DetailAmp, high = 0, highA = HighlandAmp,
            plain = 0, plainA = PlainsAmp;
        yx = q.X; yy = q.Y; yz = q.Z; f = 1;
        for (var k = 0; k < Octaves; k++)
        {
            wk = 2 - f * fp * 2.5; wk = wk < 0 ? 0 : wk > 1 ? 1 : wk;
            if (k > Land && wk <= 0) break;
            double xx = yx + wx, xy = yy + wy, xz = yz + wz;                       // the warped coordinate
            if (k <= 3) prov += wk * N(yx, yy, yz, sProv) * (k == 0 ? 1f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
            if (k <= 2) belt += wk * N(yx, yy, yz, sBelt) * (k == 0 ? 1f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f);
            if (k <= 1) riftBelt += wk * N(yx, yy, yz, sRiftBelt) * (k == 0 ? 1f / 1.5f : .5f / 1.5f);
            if (k == 1) dip = wk * N(yx, yy, yz, sDip);
            if (k == 2) step = wk * N(yx, yy, yz, sStep);
            if (k == 2 || k == 3) rift += wk * N(xx, xy, xz, sRift) * (k == 2 ? 1f / 1.4f : .4f / 1.4f);
            if (k == 4 || k == 5) branch += wk * N(xx, xy, xz, sBranch) * (k == 4 ? 1f / 1.4f : .4f / 1.4f);
            if (k >= 3 && k <= 5) dome += wk * N(xx, xy, xz, sDome) * (k == 3 ? 1f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f);
            if (k == 6 || k == 7) erodeN += wk * N(yx, yy, yz, sErode) * (k == 6 ? 1f / 1.5f : .5f / 1.5f);
            if (k >= 5 && k <= Land)
            {
                // ridged multifractal (Musgrave): crests where the noise is 0, each octave weighted by the last one's crest
                var r = 1 - 2 * Math.Abs(N(xx, xy, xz, sRidge));
                r = r < 0 ? 0 : r;
                r = (.4f + (r * r - .4f) * wk) * ridgeW;
                ridge += ridgeA * r; ridgeN += ridgeA;
                ridgeW = 2 * r > 1 ? 1 : 2 * r; ridgeA *= .5;
            }
            if (k >= 6) { detail += detailA * wk * N(yx, yy, yz, sDetail); detailA *= k + 1 >= ShortFrom ? ShortGain : DetailGain; }
            if (k >= HighlandFrom)
            {
                var nh = wk * N(yx, yy, yz, sHigh);
                high += highA * nh; plain += plainA * nh;
                highA *= k + 1 >= ShortFrom ? ShortGain : HighlandGain;
                plainA *= k + 1 >= ShortFrom ? ShortGain : PlainsGain;
            }
            t0 = T0 * yx + T1 * yy + T2 * yz; t1 = T3 * yx + T4 * yy + T5 * yz; yz = T6 * yx + T7 * yy + T8 * yz; yx = t0; yy = t1;
            t0 = T0 * wx + T1 * wy + T2 * wz; t1 = T3 * wx + T4 * wy + T5 * wz; wz = T6 * wx + T7 * wy + T8 * wz; wx = t0; wy = t1;
            f *= Lacunarity;
        }
        return Compose(w, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, erodeN, ridge / ridgeN, detail, high,
            plain, out landKm, out masks);
    }

    /// <summary>
    /// The analytic gradient of the land, as the erosion filter needs it: its own pass over the octaves, at its own
    /// footprint, with its own copy of the land composition (halEroGrad).
    /// <para>It is a separate pass and not a second accumulation beside the height's because the shader has to be able
    /// to write it as one function — the kernel reaches the heights from a dozen places and an inlined copy of the
    /// octave loop took the pipeline from 9 s to 274 s to compile cold (Ruling BD's neighbourhood), so the filter is one
    /// `noinline` function and pays for its own noise rather than sharing the height's.</para>
    /// <para>Returns the gradient with respect to q (km per planet radius of arc, before the tangential projection) and,
    /// as <paramref name="landKm"/>, the height of the very field it is the gradient of — which is what lets a test
    /// compare the two against a central difference and find them equal.</para>
    /// </summary>
    public static D3 LandGradient(HalogenWorld w, D3 q, double footprintRadii, out double landKm)
    {
        var fp = Math.Max(footprintRadii, HalogenErosion.GradFp);
        var seed = SeedOf(w);
        uint sWarp = Layer(seed, LWarp), sProv = Layer(seed, LProv), sBelt = Layer(seed, LBelt), sRiftBelt = Layer(seed, LRiftBelt),
            sRift = Layer(seed, LRift), sBranch = Layer(seed, LBranch), sDome = Layer(seed, LDome),
            sErode = Layer(seed, LErode), sRidge = Layer(seed, LRidge), sHigh = Layer(seed, LHighland);
        double yx, yy, yz, t0, t1, f, wk;

        // the warp, and the rows of its Jacobian ∂w/∂q, for the warped layers' chain rule
        double wx = 0, wy = 0, wz = 0, a = WarpAmp;
        D3 jw0 = default, jw1 = default, jw2 = default;
        yx = q.X; yy = q.Y; yz = q.Z; f = 1;
        for (var k = 0; k <= 2; k++)
        {
            wk = 2 - f * fp * 2.5; wk = wk < 0 ? 0 : wk > 1 ? 1 : wk;
            if (k >= 1 && wk > 0)
            {
                var aw = a * wk;
                wx += aw * NG(yx, yy, yz, sWarp, out var gw0);
                wy += aw * NG(yx, yy, yz, sWarp + 1, out var gw1);
                wz += aw * NG(yx, yy, yz, sWarp + 2, out var gw2);
                jw0 += TurnedPowT(k, gw0) * aw; jw1 += TurnedPowT(k, gw1) * aw; jw2 += TurnedPowT(k, gw2) * aw;
            }
            if (k >= 1) a *= .5;
            t0 = T0 * yx + T1 * yy + T2 * yz; t1 = T3 * yx + T4 * yy + T5 * yz; yz = T6 * yx + T7 * yy + T8 * yz; yx = t0; yy = t1;
            f *= Lacunarity;
        }

        double prov = 0, belt = 0, riftBelt = 0, rift = 0, branch = 0, dome = 0, erodeN = 0;
        double ridge = 0, ridgeW = 1, ridgeA = 1, ridgeN = 0, high = 0, highA = HighlandAmp;
        var g = new LayerGrad();
        D3 gRidgeW = default;
        yx = q.X; yy = q.Y; yz = q.Z; f = 1;
        for (var k = 0; k < Octaves; k++)
        {
            wk = 2 - f * fp * 2.5; wk = wk < 0 ? 0 : wk > 1 ? 1 : wk;
            if (wk <= 0) break;
            double xx = yx + wx, xy = yy + wy, xz = yz + wz;
            if (k <= 3)
            {
                var amp = wk * (k == 0 ? 1f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
                prov += amp * NG(yx, yy, yz, sProv, out var gp);
                g.Prov += TurnedPowT(k, gp) * amp;
            }
            if (k <= 2)
            {
                var amp = wk * (k == 0 ? 1f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f);
                belt += amp * NG(yx, yy, yz, sBelt, out var gb);
                g.Belt += TurnedPowT(k, gb) * amp;
            }
            if (k <= 1)
            {
                var amp = wk * (k == 0 ? 1f / 1.5f : .5f / 1.5f);
                riftBelt += amp * NG(yx, yy, yz, sRiftBelt, out var grb);
                g.RiftBelt += TurnedPowT(k, grb) * amp;
            }
            if (k == 2 || k == 3)
            {
                var amp = wk * (k == 2 ? 1f / 1.4f : .4f / 1.4f);
                rift += amp * NG(xx, xy, xz, sRift, out var grf);
                g.Rift += TurnedPowT(k, grf) * amp;
            }
            if (k == 4 || k == 5)
            {
                var amp = wk * (k == 4 ? 1f / 1.4f : .4f / 1.4f);
                branch += amp * NG(xx, xy, xz, sBranch, out var gbr);
                g.Branch += TurnedPowT(k, gbr) * amp;
            }
            if (k >= 3 && k <= 5)
            {
                var amp = wk * (k == 3 ? 1f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f);
                dome += amp * NG(xx, xy, xz, sDome, out var gdm);
                g.Dome += TurnedPowT(k, gdm) * amp;
            }
            if (k == 6 || k == 7)
            {
                var amp = wk * (k == 6 ? 1f / 1.5f : .5f / 1.5f);
                erodeN += amp * NG(yx, yy, yz, sErode, out var ger);
                g.Erode += TurnedPowT(k, ger) * amp;
            }
            if (k >= 5 && k <= Land)
            {
                // the ridged multifractal's chain rule: through the shaping and its clamp, and on through the damping
                // weight, which carries this octave's gradient into every later one. sign() is replaced by its rounded
                // form, which makes this the exact gradient of the field with SoftAbs in place of abs (see GradFp).
                var nr = NG(xx, xy, xz, sRidge, out var gnr);
                var r = 1 - 2 * SoftAbs(nr);
                r = r < 0 ? 0 : r;
                var dr = r > 0 ? TurnedPowT(k, gnr) * (-2 * SoftSign(nr)) : default;
                var r2 = (.4f + (r * r - .4f) * wk) * ridgeW;
                var dr2 = dr * (2 * r * wk * ridgeW) + gRidgeW * (.4f + (r * r - .4f) * wk);
                ridge += ridgeA * r2; ridgeN += ridgeA;
                g.Ridge += dr2 * ridgeA;
                // the next octave's weight min(2·r2, 1), rounded as abs() is (SoftPos): its corner is a crease in every
                // later octave's gradient once the footprint admits them (Ruling CC)
                gRidgeW = dr2 * (2 * (1 - SoftPosD(2 * r2 - 1)));
                ridgeW = 2 * r2 - SoftPos(2 * r2 - 1); ridgeA *= .5;
            }
            if (k >= HighlandFrom)
            {
                // the highland roughness (Ruling CC): unwarped, as Layers has it, so no Jacobian
                var amp = highA * wk;
                high += amp * NG(yx, yy, yz, sHigh, out var gHigh);
                g.High += TurnedPowT(k, gHigh) * amp;
                highA *= k + 1 >= ShortFrom ? ShortGain : HighlandGain;
            }
            t0 = T0 * yx + T1 * yy + T2 * yz; t1 = T3 * yx + T4 * yy + T5 * yz; yz = T6 * yx + T7 * yy + T8 * yz; yx = t0; yy = t1;
            t0 = T0 * wx + T1 * wy + T2 * wz; t1 = T3 * wx + T4 * wy + T5 * wz; wz = T6 * wx + T7 * wy + T8 * wz; wx = t0; wy = t1;
            f *= Lacunarity;
        }
        if (ridgeN > 0) g.Ridge *= 1 / ridgeN;
        // the warped layers are sampled at Tᵏ(q + w(q)), so their gradient carries the warp's own Jacobian:
        // ∇_q N = (I + ∂w/∂q)ᵀ (Tᵏ)ᵀ ∇N. The displacement is only 0.015 radii, but it is not negligible where the rift
        // field's terms cancel — which is exactly the canyon walls, the steepest ground the filter is given.
        g.Rift += jw0 * g.Rift.X + jw1 * g.Rift.Y + jw2 * g.Rift.Z;
        g.Branch += jw0 * g.Branch.X + jw1 * g.Branch.Y + jw2 * g.Branch.Z;
        g.Dome += jw0 * g.Dome.X + jw1 * g.Dome.Y + jw2 * g.Dome.Z;
        g.Ridge += jw0 * g.Ridge.X + jw1 * g.Ridge.Y + jw2 * g.Ridge.Z;
        landKm = ComposeGrad(w, prov, belt, riftBelt, rift, branch, dome, erodeN, ridgeN > 0 ? ridge / ridgeN : 0, high,
            g, out var grad);
        return grad;
    }

    /// <summary>abs() with its corner rounded over <see cref="HalogenErosion.RidgeSoft"/>, and its derivative beside it:
    /// <c>√(x² + δ²) − δ</c> and <c>x/√(x² + δ²)</c>. The height field's own ridged abs stays sharp — the crestlines are
    /// the point of it — but the gradient the gullies are read from is the gradient of this rounded field.</summary>
    static double SoftAbs(double x) => Math.Sqrt(x * x + HalogenErosion.RidgeSoft * HalogenErosion.RidgeSoft) - HalogenErosion.RidgeSoft;
    static double SoftSign(double x) => x / Math.Sqrt(x * x + HalogenErosion.RidgeSoft * HalogenErosion.RidgeSoft);

    /// <summary>max(x, 0) with its corner rounded over the same <see cref="HalogenErosion.RidgeSoft"/>, and its derivative:
    /// <c>(x + √(x² + δ²))/2</c> and <c>(1 + x/√(x² + δ²))/2</c> — x itself far above the corner, 0 far below it. The gradient
    /// field's alcoves and the ridged octaves' weights take it in place of max() and min() (Ruling CC).</summary>
    static double SoftPos(double x) => .5 * (x + Math.Sqrt(x * x + HalogenErosion.RidgeSoft * HalogenErosion.RidgeSoft));
    static double SoftPosD(double x) => .5 * (1 + SoftSign(x));

    /// <summary>The land layers' analytic gradients with respect to q (dimensionless per radian of arc), as
    /// <see cref="Compose"/> needs them.</summary>
    struct LayerGrad
    {
        public D3 Prov, Belt, RiftBelt, Rift, Branch, Dome, Step, Dip, Erode, Ridge, High;
    }

    /// <summary>
    /// The hard layer's relief across one band, as a fraction of the band: nothing through the soft rock, a smooth rise
    /// and fall over the lowest <see cref="StrataHard"/> of it. Zero in value and in slope at both edges of the layer and
    /// so at both ends of the band, which is what makes the sum C1 in the height.
    /// </summary>
    public static double Hard(double fr)
    {
        var t = fr / StrataHard;
        if (t >= 1) return 0;
        var s = t * (1 - t);
        return 16 * s * s;
    }

    /// <summary>The strata's displacement (km) at a height h (km), for bands of sigma km dipping through phi km.</summary>
    public static double Strata(HalogenWorld w, double fp, double h, double sigma, double phi)
    {
        double r = (float)w.RadiusKm, sp = sigma, disp = 0;
        for (var j = 0; j < StrataOctaves; j++)
        {
            var wk = Math.Clamp(2 - StrataFade * fp * r / sp, 0, 1);
            if (wk <= 0) break;
            var u = (h - phi) / sp;
            disp += StrataAmp * sp * wk * Hard(u - Math.Floor(u));
            sp *= .5;
        }
        return disp;
    }

    /// <summary>The layers made into a height (km), with the land height under the detail beside it (halCompose).</summary>
    static double Compose(HalogenWorld w, double fp, double prov, double belt, double riftBelt, double rift, double branch,
        double dome, double step, double dip, double erode, double ridge, double detail, double high, double plain,
        out double landKm, out Masks masks)
    {
        double peak = (float)w.PeakKm, depth = (float)w.RiftKm;    // as the shader has them
        // provinces: −2 to +4 km
        var pv = prov / ProvScale;
        var P = 1 + 3 * pv / Math.Sqrt(1 + pv * pv);
        // massifs: domes in the mountain belts, carved by the ridges, their crests up to CrestTop under the peak height
        var m = Smoothstep(BeltLo, BeltHi, belt) * Smoothstep(0, DomeHi, dome);
        var h = P + m * Math.Sqrt(m) * (.45f + .55f * ridge) * (peak - CrestTop - P);
        // rifts: main canyons along the zero lines of the warped rift field, alcoves cut back into their walls, tributaries
        // along the zero lines of a finer field near them; in rift provinces, seldom through the massifs
        var rm = Smoothstep(RiftLo, RiftHi, riftBelt) * (1 - .8f * m);
        var d1 = Math.Abs(rift) / Tau1;
        var c1 = 1 - Smoothstep(FloorEdge, 1, d1 - Alcove * Math.Max(erode, 0));
        var near = 1 - Smoothstep(1, 2.5, d1);
        var c2 = Branch * near * (1 - Smoothstep(.2f, 1, Math.Abs(branch) / (Tau2 * (.5 + near))));
        var c = Math.Max(c1, c2) * rm;
        h = Mix(h, -depth, c);
        // strata: the hard layer in each band stands proud of the softer rock around it, gated to where rock really
        // outcrops: the canyon walls and the massif crests, not the plains or the canyon floors
        var gate = Smoothstep(StrataGateLo, StrataGateHi, Math.Max(4 * c * (1 - c), m * ridge));
        if (gate > 0) h += gate * Strata(w, fp, h, StrataKm * (1 + Smoothstep(-.25f, .25f, step)), StrataDipKm * dip);
        // detail: rougher on the massifs and the canyon walls
        var rough = .6f + .6f * Math.Clamp(m * ridge + 4 * c * (1 - c), 0, 1);
        landKm = h;
        masks = new Masks(P, Smoothstep(HighlandLo, HighlandHi, P), m, c);
        // the province roughness: the cratered south's relief on the highland side of the province midline, the plains'
        // on the other, off the massifs and the canyon floors. Not land, as the detail is not; but the erosion's gradient
        // does see the highland part (Ruling CC, ComposeGrad), so the gullies follow the cratered south's relief.
        return h + rough * detail + (1 - m) * (1 - c) * (masks.Highland * high + (1 - masks.Highland) * plain);
    }

    /// <summary>
    /// <see cref="Compose"/> for the erosion filter's gradient: the land's height and, beside it, its analytic gradient
    /// with respect to q, by the chain rule through every expression (halComposeG).
    /// <para>Neither the strata nor the detail are in it. The detail is not land. The strata are: but the gradient is read
    /// at <see cref="HalogenErosion.GradFp"/>, 4.66 km, and the strata have faded to nothing by 3.4 km of footprint — they
    /// are identically zero in this field, so leaving them out is not an approximation, and leaving them in would make the
    /// shader carry the strata's own chain rule for a term that cannot be anything but zero. Their risers are a
    /// sub-kilometre feature of the surface in any case, not the slope a gully follows.</para>
    /// <para>One expression differs from <see cref="Compose"/>'s, as the ridged crests' abs() does in the octaves
    /// (<see cref="SoftAbs"/>): the canyons' union is <c>c1 + c2 − c1·c2</c>, not <c>max(c1, c2)</c>, so that the field
    /// has a continuous gradient everywhere and the gullies laid along it a continuous carve (Ruling BY).</para>
    /// <para>The highland roughness is in it (Ruling CC), laid as <see cref="Compose"/> lays it,
    /// <c>(1 − m)(1 − c)·hw·high</c>, with this field's c: the gullies read the slope of the cratered south's relief. The
    /// plains' roughness is not: its 0.2 km is not a slope that cuts valleys (Mars' northern plains are largely
    /// undissected).</para>
    /// </summary>
    static double ComposeGrad(HalogenWorld w, double prov, double belt, double riftBelt, double rift, double branch,
        double dome, double erode, double ridge, double high, in LayerGrad g, out D3 grad)
    {
        double peak = (float)w.PeakKm, depth = (float)w.RiftKm;
        var pv = prov / ProvScale;
        var P = 1 + 3 * pv / Math.Sqrt(1 + pv * pv);
        var gP = g.Prov * (3 / (ProvScale * Math.Pow(1 + pv * pv, 1.5)));
        double sb = Smoothstep(BeltLo, BeltHi, belt), sd = Smoothstep(0, DomeHi, dome);
        var m = sb * sd;
        var gm = g.Belt * (SmoothstepD(BeltLo, BeltHi, belt) * sd) + g.Dome * (sb * SmoothstepD(0, DomeHi, dome));
        double A = m * Math.Sqrt(m), B = .45f + .55f * ridge, C = peak - CrestTop - P;
        var h = P + A * B * C;
        var gh = gP * (1 - A * B) + gm * (1.5 * Math.Sqrt(m) * B * C) + g.Ridge * (.55f * A * C);
        var srb = Smoothstep(RiftLo, RiftHi, riftBelt);
        var rm = srb * (1 - .8f * m);
        var grm = g.RiftBelt * (SmoothstepD(RiftLo, RiftHi, riftBelt) * (1 - .8f * m)) + gm * (-.8f * srb);
        var d1 = Math.Abs(rift) / Tau1;
        var gd1 = g.Rift * ((rift < 0 ? -1 : 1) / Tau1);
        var a1 = d1 - Alcove * SoftPos(erode);
        var c1 = 1 - Smoothstep(FloorEdge, 1, a1);
        var gc1 = (gd1 - g.Erode * (Alcove * SoftPosD(erode))) * -SmoothstepD(FloorEdge, 1, a1);
        var near = 1 - Smoothstep(1, 2.5, d1);
        var gnear = gd1 * -SmoothstepD(1, 2.5, d1);
        var tau = Tau2 * (.5 + near);
        var u = Math.Abs(branch) / tau;
        var c2 = Branch * near * (1 - Smoothstep(.2f, 1, u));
        var gc2 = gnear * (Branch * (1 - Smoothstep(.2f, 1, u)))
            + (g.Branch * ((branch < 0 ? -1 : 1) / tau) + gnear * (-u * Tau2 / tau)) * (-Branch * near * SmoothstepD(.2f, 1, u));
        // the canyons' union, smooth (Ruling BY): the height takes max(c1, c2), whose gradient jumps from one canyon's
        // to the other's where the two are equal — and a gully ladder laid along that gradient jumped with it, by up to
        // 490 m within a micrometre of ground. 1 − (1 − c1)(1 − c2) is max(c1, c2) wherever either is 0 or 1, and has no
        // crease anywhere; its gradient turns from one canyon's to the other's as fast as the canyon walls themselves
        // turn, with no constant to choose.
        var cm = c1 + c2 - c1 * c2;
        var c = cm * rm;
        var gc = (gc1 * (1 - c2) + gc2 * (1 - c1)) * rm + grm * cm;
        var hUncut = h;
        h = Mix(h, -depth, c);
        grad = gh * (1 - c) + gc * (-depth - hUncut);
        // the highland roughness, as Compose lays it — (1 − m)(1 − c)·hw·high — with this field's c (Ruling CC): the
        // gullies read a slope that includes the cratered south's relief
        double hw = Smoothstep(HighlandLo, HighlandHi, P), om = 1 - m, oc = 1 - c;
        var ghw = gP * SmoothstepD(HighlandLo, HighlandHi, P);
        h += om * oc * hw * high;
        grad += (gm * (-oc) + gc * (-om)) * (hw * high) + (ghw * high + g.High * hw) * (om * oc);
        return h;
    }

    // ── the anchor ──

    /// <summary>
    /// The anchor for a camera at <paramref name="cameraObject"/> (object space, planet radii): its direction rounded to a
    /// 1/4096-radius grid (exact in float), with w = |anchor|² − 1 (computed in double; a small integer over 2²⁴, so exact
    /// in float too); the camera relative to it (w its altitude in km); and every octave's lattice cell and fraction at the
    /// anchor direction, in double, for the shader to add its precise Tᵏ·dq to. The fraction F goes as float hi + lo
    /// (lo = F − hi, rounded) for the land octaves k = 0 … <see cref="Land"/>, whose noise the shader runs in double-float
    /// near the camera: in the spare slots, lo.x in cell.w (as float bits), lo.y in frac.w, and lo.z in octave 22 + k/8,
    /// slot k % 8 (cell.xyzw as float bits, then frac.xyzw). Octave 23's last four slots (frac.xyzw) carry the anchor
    /// direction's own longitude (in [0, 2π)) and latitude, each as hi + lo: the precise path indexes the erosion
    /// filter's basin-depth plane from them (halEroDepthAtD). The World layout is unchanged.
    /// </summary>
    public static (Vector4 Anchor, Vector4 CamRel, GpuOctave[] Oct) Anchor(HalogenWorld w, D3 cameraObject) => Anchor(w.RadiusKm, cameraObject);

    /// <summary><see cref="Anchor(HalogenWorld, D3)"/> for a planet of <paramref name="radiusKm"/> (all the anchor needs of
    /// the world: the camera's altitude in km).</summary>
    public static (Vector4 Anchor, Vector4 CamRel, GpuOctave[] Oct) Anchor(double radiusKm, D3 cameraObject)
    {
        var dir = cameraObject.Normalized;
        var a = new D3(Math.Round(dir.X * 4096) / 4096, Math.Round(dir.Y * 4096) / 4096, Math.Round(dir.Z * 4096) / 4096);
        var a2 = D3.Dot(a, a);
        var rel = cameraObject - a;
        var anchor = new Vector4((float)a.X, (float)a.Y, (float)a.Z, (float)(a2 - 1));
        var camRel = new Vector4((float)rel.X, (float)rel.Y, (float)rel.Z, (float)((cameraObject.Length - 1) * radiusKm));
        var oct = new GpuOctave[GpuWorld.Octaves];
        var loZ = new float[16];
        var y = a * (1 / Math.Sqrt(a2));
        for (var k = 0; k < Octaves; k++, y = Turned(y))
        {
            double cx = Math.Floor(y.X), cy = Math.Floor(y.Y), cz = Math.Floor(y.Z);
            double fx = y.X - cx, fy = y.Y - cy, fz = y.Z - cz;
            float hx = (float)fx, hy = (float)fy, hz = (float)fz;
            bool land = k <= Land;
            oct[k] = new GpuOctave
            {
                Cell = new LookInfo { X = (int)cx, Y = (int)cy, Z = (int)cz, W = land ? BitConverter.SingleToInt32Bits((float)(fx - hx)) : 0 },
                Frac = new Vector4(hx, hy, hz, land ? (float)(fy - hy) : 0),
            };
            if (land) loZ[k] = (float)(fz - hz);
        }
        // the anchor direction's longitude and latitude, as HalogenErosion.PlaneKm takes them, in double-float
        var n = a * (1 / Math.Sqrt(a2));
        var lon = Math.Atan2(n.Y, n.X);
        if (lon < 0) lon += 2 * Math.PI;
        var lat = Math.Asin(Math.Clamp(n.Z, -1, 1));
        loZ[12] = (float)lon; loZ[13] = (float)(lon - loZ[12]); loZ[14] = (float)lat; loZ[15] = (float)(lat - loZ[14]);
        for (var j = 0; j < 2; j++)
            oct[Octaves + j] = new GpuOctave
            {
                Cell = new LookInfo
                {
                    X = BitConverter.SingleToInt32Bits(loZ[8 * j]), Y = BitConverter.SingleToInt32Bits(loZ[8 * j + 1]),
                    Z = BitConverter.SingleToInt32Bits(loZ[8 * j + 2]), W = BitConverter.SingleToInt32Bits(loZ[8 * j + 3]),
                },
                Frac = new Vector4(loZ[8 * j + 4], loZ[8 * j + 5], loZ[8 * j + 6], loZ[8 * j + 7]),
            };
        return (anchor, camRel, oct);
    }

    /// <summary>Anchor a world block at a camera (<see cref="Anchor(HalogenWorld, D3)"/>).</summary>
    public static void AnchorInto(ref GpuWorld g, HalogenWorld w, D3 cameraObject) => AnchorInto(ref g, w.RadiusKm, cameraObject);

    /// <summary>Anchor a world block of a planet of <paramref name="radiusKm"/> at a camera.</summary>
    public static void AnchorInto(ref GpuWorld g, double radiusKm, D3 cameraObject)
    {
        var (anchor, camRel, oct) = Anchor(radiusKm, cameraObject);
        g.Anchor = anchor; g.CamRel = camRel;
        for (var i = 0; i < oct.Length; i++) g.SetOctave(i, oct[i]);
    }
}
