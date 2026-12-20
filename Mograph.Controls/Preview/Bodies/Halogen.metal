// The halogen (chlorine) world's shader code, spliced into Kerr.metal at // @@HALOGEN@@ (before Bodies.metal). The structs
// (World, Octave) and the buffers (23: worlds, 24: lakes) are in Kerr.metal; later tasks add the geometry, lakes and air
// here. So far: the helpers that read a world block, and the terrain (its height field, ray march and probe kernels).

static_assert(sizeof(World) == 1760, "World must match GpuWorld in HalogenPack.cs");
static_assert(sizeof(Octave) == 32, "Octave must match GpuOctave in HalogenPack.cs");

/// Whether a planet is anchored for the frame (anchor.w is a number): the geometry fills the anchor in; until then
/// anchor.w = NaN. Tested on the bits, since the kernel is built with fast math, which is free to assume no NaNs.
static bool worldAnchored(constant World& w) {
    uint b = as_type<uint>(w.anchor.w);
    return (b & 0x7f800000u) != 0x7f800000u;
}

// ── the terrain: anchored noise, the height field and the ray march (HalogenTerrain.cs is the twin, in double) ──
//
// Octave k of the ladder samples the noise at Tᵏ·q (q the unit direction): T is lkTurn, a rotation times 2.03 (halTurn
// is a copy, since this file is spliced in before Bodies.metal), so octave k has 2.03ᵏ lattice cells per planet radius:
// 3390 km at k = 0, 2.8 km at k = 10, 1.2 m at k = 21. Anchored (the anchor filled in for the frame), each octave's
// coordinate is the anchor's cell and fraction (computed in double on the CPU) plus Tᵏ·dq, dq the point's direction less
// the anchor's, which float holds near the camera where it can't hold Tᵏ·q.
//
// Near the camera float isn't enough even so: the rift walls and massif flanks move 150–3000 km per unit of the coarse
// noise, so the coarse layers' float rounding (~1e-7) is centimetres to decimetres of height, and it changes when the
// anchor snaps to its next grid point. So an anchored height whose footprint is under halPreciseFp runs in double-float
// (df64, ~48 bits): the anchor frame, every land octave's noise (k ≤ 10: the warp, provinces, belts, rifts, tributaries,
// domes, ridges, erosion, strata) and the composition; only the detail stays in float. It costs about 7× a float
// height (13 ns against 1.9 on an M5 Max), and matches the twin to about 0.1 mm, under either compile option.

constant float3x3 halTurn = float3x3(float3(.00f, 1.6f, 1.2f), float3(-1.6f, .72f, -.96f), float3(-1.2f, -.96f, 1.28f)) * (2.03f / 2.f);
/// Tᵏ for k = 0 … 21, row-major: each computed in double from halTurn's float entries and rounded to float
/// (HalogenTerrain.TurnPowers, which the probe test holds this to). A direction is turned to octave k with one product by
/// its table, not k products by halTurn, whose float errors would grow with k (to a metre at planet scale).
constant float halTurnPow[22][9] = {
    {1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f},
    {0.0f, -1.62399995f, -1.21800005f, 1.62399995f, 0.730800033f, -0.974399984f, 1.21800005f, -0.974399984f, 1.29919994f},
    {-4.12090015f, 1.45196921E-08f, -6.77585561E-08f, -1.45196921E-08f, -1.15385187f, -3.95606399f, 6.77585561E-08f, -3.95606399f, 1.15385163f},
    {-5.89499471E-08f, 6.69234133f, 5.01925611f, -6.69234133f, 3.01155376f, -4.0154047f, -5.01925611f, -4.0154047f, 5.35387278f},
    {16.9818172f, 1.91469411E-07f, 1.4360208E-07f, -1.91469411E-07f, 16.9818153f, 6.12702195E-07f, -1.4360208E-07f, 6.12702195E-07f, 16.9818153f},
    {4.85853661E-07f, -27.5784702f, -20.6838531f, 27.5784702f, 12.4103117f, -16.547081f, 20.6838531f, -16.547081f, 22.0627728f},
    {-69.9803696f, -5.42455609E-07f, -1.74243314E-06f, 5.42455609E-07f, -19.5945015f, -67.1811523f, 1.74243314E-06f, -67.1811523f, 19.5944939f},
    {-3.00323154E-06f, 113.648117f, 85.2360916f, -113.648117f, 51.1416473f, -68.1888657f, -85.2360916f, -68.1888657f, 90.9184723f},
    {288.382111f, 6.50299671E-06f, 4.8772481E-06f, -6.50299671E-06f, 288.38208f, 2.08095917E-05f, -4.87724856E-06f, 2.08095917E-05f, 288.38208f},
    {1.65013553E-05f, -468.33252f, -351.24942f, 468.33252f, 210.749619f, -280.999451f, 351.24942f, -280.999451f, 374.665955f},
    {-1188.3938f, -2.26109823E-05f, -3.9639006E-05f, 2.26109823E-05f, -332.750275f, -1140.85791f, 3.9639006E-05f, -1140.85791f, 332.750061f},
    {-8.50005454E-05f, 1929.95142f, 1447.46362f, -1929.95142f, 868.478027f, -1157.9707f, -1447.46362f, -1157.9707f, 1543.96069f},
    {4897.25195f, 0.000165649049f, 0.000124236802f, -0.000165649049f, 4897.25146f, 0.00053007697f, -0.000124236802f, 0.00053007697f, 4897.25098f},
    {0.000420334487f, -7953.13672f, -5964.85303f, 7953.13672f, 3578.91138f, -4771.88086f, 5964.85303f, -4771.88086f, 6362.5083f},
    {-20181.0859f, -0.000611516647f, -0.000843798101f, 0.000611516647f, -5650.70459f, -19373.8398f, 0.000843798101f, -19373.8398f, 5650.69922f},
    {-0.00202084915f, 32774.082f, 24580.5625f, -32774.082f, 14748.333f, -19664.4453f, -24580.5625f, -19664.4453f, 26219.2559f},
    {83164.2344f, 0.00375069585f, 0.00281302212f, -0.00375069561f, 83164.2266f, 0.012002226f, -0.00281302212f, 0.012002226f, 83164.2188f},
    {0.00951739121f, -135058.719f, -101294.039f, 135058.719f, 60776.4141f, -81035.1953f, 101294.039f, -81035.1953f, 108046.938f},
    {-342711.5f, -0.0142487241f, -0.0172272697f, 0.0142487241f, -95959.2422f, -329002.969f, 0.0172272697f, -329002.969f, 95959.125f},
    {-0.0441227444f, 556563.438f, 417422.594f, -556563.438f, 250453.453f, -333938.0f, -417422.594f, -333938.0f, 445250.562f},
    {1412279.75f, 0.0796170309f, 0.0597127825f, -0.0796170309f, 1412279.62f, 0.254774481f, -0.0597127825f, 0.254774481f, 1412279.38f},
    {0.20202823f, -2293542.25f, -1720156.88f, 2293542.25f, 1032093.81f, -1376124.75f, 1720156.88f, -1376124.75f, 1834833.12f}
};
/// The rest of Tᵏ for the land octaves (Tᵏ − halTurnPow[k], rounded to float; HalogenTerrain.TurnPowersLo): with it the
/// df64 path turns dq by Tᵏ to ~48 bits, as the twin does in double.
constant float halTurnPowLo[11][9] = {
    {0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f},
    {0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f},
    {1.73473353E-07f, 0.0f, 0.0f, 0.0f, 3.47633353E-08f, 1.50575659E-08f, 0.0f, 1.50575659E-08f, 4.8778535E-08f},
    {1.45041687E-15f, 1.24957893E-07f, 1.83290211E-07f, -1.24957893E-07f, -2.78372738E-08f, -1.43225179E-07f, -1.83290211E-07f, -1.43225193E-07f, -1.60986886E-07f},
    {-5.95041229E-07f, 0.0f, -2.66453526E-15f, 1.77635684E-15f, 8.52780772E-07f, -2.57571742E-14f, -8.8817842E-16f, -2.7533531E-14f, 4.95371239E-07f},
    {-7.88962486E-15f, 7.83345399E-07f, -4.53946484E-07f, -7.83345399E-07f, -1.58790002E-07f, 6.00154181E-07f, 4.53946456E-07f, 6.00154181E-07f, 9.18200044E-07f},
    {1.66182485E-06f, 1.77635684E-14f, 3.55271368E-14f, -1.42108547E-14f, -6.50402683E-07f, 1.85964848E-06f, -3.55271368E-14f, 1.85964848E-06f, 3.89533852E-07f},
    {6.15558968E-14f, -1.55479574E-06f, -1.43531213E-06f, 1.55479586E-06f, 9.2191641E-07f, 9.80217237E-07f, 1.43531213E-06f, 9.80217237E-07f, 3.27367684E-06f},
    {-1.38464684E-05f, 1.42108547E-13f, 2.13162821E-13f, -9.9475983E-14f, 1.0639161E-06f, -6.82121026E-13f, 1.98951966E-13f, -6.96331881E-13f, -1.10750098E-05f},
    {6.8844263E-15f, 7.88659872E-06f, 1.06491598E-05f, -7.88659872E-06f, 6.05810419E-06f, -9.57685916E-06f, -1.06491598E-05f, -9.57685916E-06f, -2.53382177E-06f},
    {2.19171598E-05f, 2.84217094E-13f, 1.1937118E-12f, -3.41060513E-13f, -2.95697305E-07f, -2.68534077E-05f, -1.25055521E-12f, -2.68534077E-05f, -9.39958954E-06f}
};

constant int halOctaves = 22;              // k = 0 … 21
constant int halLand = 10;                 // octaves 0–10 shape the land (and may be warped); 11–21 are detail
constant float halSlopeBound = 3.f;        // the march's L: a step is (altitude − height)/L, at least half a pixel
constant int halMaxSteps = 4096;           // the march's step cap at a 1080p pixel, halBasePix (those rays take at most 2108)
constant float halBasePix = 5.45e-4f;      // a 1080p pixel (rad): 60° across 1920 px
constant int halMaxStepsCeil = 65536;      // the cap's ceiling, reached at a pixel 16 times finer than halBasePix
/// The march's step cap for a pixel of pix radians: halMaxSteps · max(1, halBasePix/pix), up to halMaxStepsCeil. A finer
/// pixel takes proportionally more of the half-pixel steps along a grazing ray (at 8K, 60° across 7680 px, a ray needs up
/// to 4603). pix is floored first, so pix = 0 can't divide by zero or march for ever. (HalogenTerrain.MaxStepsFor.)
static int halMaxStepsFor(float pix) {
    float p = max(pix, 1e-9f);
    return int(min(float(halMaxSteps) * max(1.f, halBasePix / p), float(halMaxStepsCeil)));
}
/// The footprint (planet radii, 6.78 m) under which an anchored height runs in df64. The float height's error is nearly
/// constant in metres (measured: up to 0.092 m at every footprint from 0.2 m to 868 m), because it comes from the float
/// fraction of large lattice coordinates, not from the distance. So the gate sits where that error stops being a
/// significant part of a pixel: fp is the pixel's own footprint at the sample (pix·t), and from this fp up the error is
/// under a tenth of it, 1.4% here (HalogenTerrain.PreciseFootprint).
constant float halPreciseFp = 2e-6f;
/// The footprint (planet radii, 1.69 m) under which a df64 height takes the erosion's gradient in df64 too; from it up to
/// halPreciseFp the gradient is taken in float (Ruling BN). The float gradient's error lands on the carve as a nearly
/// constant 67 mm at worst (on a steep rift wall), under a twentieth of the footprint from here up — a tenth, twice over.
/// HalogenErosion.PreciseGradFp.
constant float halPreciseGradFp = 5e-7f;

/// The strata, after Terragen's Strata and Outcrops geometry: a sequence of bands whose hard layer — a quarter of the
/// band — resists erosion and stands proud of the softer rock above and below it, so the rock outcrops along the
/// contours as alternating risers and treads. Octaves each halve the band, as Terragen's do.
/// The relief is a fixed fraction of the band, which is what keeps the profile honest on gentle ground: the outcrop's
/// width is the band divided by the slope, so where the ground is nearly level one band is spread over kilometres and
/// the riser flattens out with it, instead of standing up as an escarpment across a plain. The amplitude is held under
/// the point where the sum's slope could invert, so the strata multiply a slope by at most about 2 and the march's
/// halSlopeBound still holds.
constant float halStrataKm = .3f;          // half the band: 300 m where the step layer is low, 600 m where it is high
constant float halStrataDip = .4f;         // the bands' slow dip (km), off the step layer
constant float halStrataHard = .25f;       // the hard layer, a quarter of the band (Terragen's depth-to-spacing ratio)
constant float halStrataAmp = .03f;        // its relief, as a fraction of the band it sits in
constant int halStrataOcts = 3;            // bands, each half the one before
constant float halStrataFade = 2.5f;       // the footprint fade's slope, as every octave's
constant float halStrataGateLo = .25f;     // the slope gate: 4c(1−c) on the canyon walls, m·ridge on the massif crests
constant float halStrataGateHi = .6f;

// Mars' two spectral regimes (HalogenTerrain.ShortGain and its neighbours carry the reasoning): the gains an octave, from
// Aharonson, Zuber and Rothman 2001's exponents by g = 2.03^−(β−1)/2 — β ≈ 2.1 at 20–200 km in the cratered southern
// highlands, β ≈ 3.4 at 0.7–7 km in both the highlands and the northern plains — and the highland roughness, the
// cratered south's relief, on the highland side of the province midline. Pinned to the twin's by the turn probe.
constant float halDetailGain = .55f;       // the detail's gain from octave 6 up to halShortFrom
constant float halShortGain = .4276f;      // 2.03^−1.2, β = 3.4: the gain into every octave from halShortFrom on
constant int halShortFrom = 9;             // 5.8 km, the coarsest octave of the 0.7–7 km band
constant float halHighGain = .6774f;       // 2.03^−0.55, β = 2.1: the highland roughness's gain up to halShortFrom
constant int halHighFrom = 4;              // the highland roughness's first octave (199 km, the long band's top) ...
constant float halHighAmp = 4.f;           // ... and its amplitude there (km)
constant float halHighLo = .85f;           // the highland weight's ramp in province height (km), across the midline P = 1
constant float halHighHi = 1.15f;
// the plains roughness (Ruling BV): the highland roughness's other side, the same octaves of the same noise weighted by one
// minus the highland weight, at region B's β = 1.4 up to halShortFrom (HalogenTerrain.PlainsAmp carries the amplitude's
// bounds)
constant float halPlainGain = .868f;       // 2.03^−0.2, β = 1.4: the plains roughness's gain up to halShortFrom
constant float halPlainAmp = .2f;          // its amplitude at halHighFrom (km)

// the layers' seeds (offsets of the integer lattice; the warp takes 8, 9 and 10)
constant int halLProv = 0, halLBelt = 1, halLRiftBelt = 2, halLRift = 3, halLStep = 4, halLDip = 5, halLRidge = 6,
    halLDetail = 7, halLWarp = 8, halLErode = 11, halLDome = 12, halLBranch = 13;
constant int halLGully = 14;               // the erosion filter's own lattice offset
constant int halLHighland = 15;            // the highland roughness's

// ── the erosion filter (Task 5b), reimplemented from the published description of Johansen's Advanced Terrain Erosion
// Filter (March 2026) and the lineage behind it: IQ's derivative-damped fBm, guil's Gavoronoise, Clay John's eroded
// terrain noise (2018), Fewes (2023). It is point-wise — it reads no neighbour — and returns a delta added to the base
// height: a ladder of extruded sines whose stripes are laid across the height's own analytic gradient, so the grooves
// run down the slope, and whose sine half turns that gradient sideways for the next octave, which is what makes the
// gullies branch instead of running on as parallel corrugations. See HalogenErosion.cs for the four adaptations this
// renderer forced (a sphere rather than a plane; eight cells per octave rather than sixteen, the lattice's own quintic
// blend serving as the smooth neighbour weighting; the octaves are the base ladder's own, so the anchor is reused; and
// the basin depth replaces the published altitude fade, Ruling BH) and for why each number below is what it is.
constant int halEroFrom = 9;               // the base ladder octave the gullies start at: 5.8 km cells
constant int halEroOctaves = 5;            // the published default, over 5.8 → 0.34 km
constant float halEroGain = .5f;           // the published gain, with the ladder's own lacunarity 2.03
constant float halEroLift = -.65f;         // the lift/carve magnitude; negative carves, read as an offset (see the twin)
constant float halEroPhase = 6.2831855f;   // one stripe per cell
constant float halEroDepth = .15f;         // the first octave's amplitude, as a fraction of its wavelength times the slope
constant float halEroSlopeFull = .35f;     // the slope the amplitude saturates at (19.3°)
constant float halEroBasinKm = 1.5f;       // the basin depth that suppresses the gullies entirely
constant float halEroFloorKm = 4.f;        // the base-level guard: the rock under the ground that the carve needs
constant float halEroAmpLoKm = .000075f;   // the amplitude floor (km): an octave is gone under 7.5 cm of relief ...
constant float halEroAmpHiKm = .0003f;     // ... and whole over 30 cm, where the finest's grooves tilt the ground 0.21° (Ruling BJ)
constant int halEroDepthStep = 4;          // the basin-depth plane's cells, in lake-map cells (3600×1800 → 900×450)
constant float halEroGradFp = .001375f;    // the footprint the gradient's own field is band-limited to (4.66 km; Ruling CC)
constant float halEroRidgeSoft = .1f;      // the ridged abs()'s rounding, in that field only
constant float halEroPowFrom = 585.41565f;    // 2.03^halEroFrom, as a float on both sides (HalogenErosion.PowFrom)

/// PCG3D (Jarzynski and Olano 2020).
static uint3 pcg3d(uint3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

/// The gradient at lattice point b, normalize(float3(h)/2³² − .5) for h = pcg3d(b), dotted with the offset d from it.
static float halCorner(uint3 b, float3 d) {
    float3 g = float3(pcg3d(b)) * (1.f / 4294967296.f) - .5f;
    return dot(g, d) / sqrt(max(dot(g, g), 1e-20f));
}

/// A layer's lattice offset s = seed·16 + layer; the lattice is shifted by int3(s·7919, s·104729, s·1299709).
static uint halLayer(int seed, int layer) { return uint(seed * 16 + layer); }

/// Gradient (Perlin) noise with the quintic fade at fraction f of the integer cell c of layer s's lattice; within ±√3/2.
static float gnoise(int3 c, float3 f, uint s) {
    uint3 b = uint3(c) + s * uint3(7919u, 104729u, 1299709u);
    float3 u = f * f * f * (f * (f * 6.f - 15.f) + 10.f);
    float n000 = halCorner(b, f), n100 = halCorner(b + uint3(1, 0, 0), f - float3(1, 0, 0));
    float n010 = halCorner(b + uint3(0, 1, 0), f - float3(0, 1, 0)), n110 = halCorner(b + uint3(1, 1, 0), f - float3(1, 1, 0));
    float n001 = halCorner(b + uint3(0, 0, 1), f - float3(0, 0, 1)), n101 = halCorner(b + uint3(1, 0, 1), f - float3(1, 0, 1));
    float n011 = halCorner(b + uint3(0, 1, 1), f - float3(0, 1, 1)), n111 = halCorner(b + uint3(1, 1, 1), f - float3(1, 1, 1));
    float x00 = mix(n000, n100, u.x), x10 = mix(n010, n110, u.x), x01 = mix(n001, n101, u.x), x11 = mix(n011, n111, u.x);
    return mix(mix(x00, x10, u.y), mix(x01, x11, u.y), u.z);
}

/// Layer s's noise at octave coordinate c + o: c an integer cell, o the offset from it (any size).
static float halN(int3 c, float3 o, uint s) {
    float3 fl = floor(o);
    return gnoise(c + int3(fl), o - fl, s);
}

/// Tᵏ·v, by octave k's table.
static float3 halTurned(int k, float3 v) {
    constant float* m = halTurnPow[k];
    return float3(m[0] * v.x + m[1] * v.y + m[2] * v.z, m[3] * v.x + m[4] * v.y + m[5] * v.z, m[6] * v.x + m[7] * v.y + m[8] * v.z);
}

/// (Tᵏ)ᵀ·g, by octave k's table read down its columns: a gradient with respect to the octave's coordinate carried back
/// to a gradient with respect to q. Tᵏ is 2.03ᵏ times a rotation, so this is conformal — the turned gradient keeps its
/// direction relative to the turned coordinate and only its length scales. HalogenTerrain.TurnedPowT.
static float3 halTurnedT(int k, float3 g) {
    constant float* m = halTurnPow[k];
    return float3(m[0] * g.x + m[3] * g.y + m[6] * g.z, m[1] * g.x + m[4] * g.y + m[7] * g.z, m[2] * g.x + m[5] * g.y + m[8] * g.z);
}

/// The erosion filter's cell pivot: PCG3D's three words over 2³², a point in the unit cube. Unlike halCorner this is a
/// position and not a direction, so it is neither centred nor normalized. HalogenTerrain.Pivot.
static float3 halPivot(uint3 b) { return float3(pcg3d(b)) * (1.f / 4294967296.f); }

/// gnoise's value and, beside it, its analytic gradient with respect to the octave coordinate (IQ's morenoise): the
/// weighted sum of the corner gradients plus the value's own derivative through the quintic fade, whose derivative is
/// 30f²(f−1)². One pass over the eight corners serves both. HalogenTerrain.NG.
static float halNG(int3 cell, float3 o, uint s, thread float3& grad) {
    float3 fl = floor(o);
    float3 f = o - fl;
    uint3 b = uint3(cell + int3(fl)) + s * uint3(7919u, 104729u, 1299709u);
    float3 u = f * f * f * (f * (f * 6.f - 15.f) + 10.f);
    float3 d1 = 30.f * f * f * (f * (f - 2.f) + 1.f);
    float n[8];
    float3 sg = 0.f;
    for (int i = 0; i < 8; i++) {
        int3 dd = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        float3 g = float3(pcg3d(b + uint3(dd))) * (1.f / 4294967296.f) - .5f;
        g *= 1.f / sqrt(max(dot(g, g), 1e-20f));
        n[i] = dot(g, f - float3(dd));
        float w = (dd.x == 0 ? 1.f - u.x : u.x) * (dd.y == 0 ? 1.f - u.y : u.y) * (dd.z == 0 ? 1.f - u.z : u.z);
        sg += w * g;
    }
    float x00 = n[0] + (n[1] - n[0]) * u.x, x10 = n[2] + (n[3] - n[2]) * u.x,
        x01 = n[4] + (n[5] - n[4]) * u.x, x11 = n[6] + (n[7] - n[6]) * u.x;
    float y0 = x00 + (x10 - x00) * u.y, y1 = x01 + (x11 - x01) * u.y;
    float du = ((n[1] - n[0]) + ((n[3] - n[2]) - (n[1] - n[0])) * u.y) * (1.f - u.z)
        + ((n[5] - n[4]) + ((n[7] - n[6]) - (n[5] - n[4])) * u.y) * u.z;
    grad = float3(sg.x + du * d1.x, sg.y + ((x10 - x00) * (1.f - u.z) + (x11 - x01) * u.z) * d1.y, sg.z + (y1 - y0) * d1.z);
    return y0 + (y1 - y0) * u.z;
}

/// smoothstep's derivative with respect to x. HalogenTerrain.SmoothstepD.
static float halSmoothD(float e0, float e1, float x) {
    float t = (x - e0) / (e1 - e0);
    return t <= 0.f || t >= 1.f ? 0.f : 6.f * t * (1.f - t) / (e1 - e0);
}

/// abs() with its corner rounded over halEroRidgeSoft, and its derivative beside it. The height field's own ridged abs
/// stays sharp — the crestlines are the point of it — but the gradient the gullies are read from is the gradient of this
/// rounded field, because |∇h| itself jumps at every crest and the gullies' amplitude is proportional to it.
static float halSoftAbs(float x) { return sqrt(x * x + halEroRidgeSoft * halEroRidgeSoft) - halEroRidgeSoft; }
static float halSoftSign(float x) { return x / sqrt(x * x + halEroRidgeSoft * halEroRidgeSoft); }
// max(x, 0) with its corner rounded over the same halEroRidgeSoft, and its derivative: the gradient field's alcoves and
// the ridged octaves' weights take it in place of max() and min() (Ruling CC). HalogenTerrain.SoftPos.
static float halSoftPos(float x) { return .5f * (x + sqrt(x * x + halEroRidgeSoft * halEroRidgeSoft)); }
static float halSoftPosD(float x) { return .5f * (1.f + halSoftSign(x)); }

// ── double-float (df64): a value as the unevaluated sum hi + lo of two floats (a float2's x and y), ~48 bits ──
//
// Kerr is built with fast math, and fast math folds the error terms away (measured with Kerr's options: TwoSum's lo = 0 for
// 1 + 1e-8). Two guards, both needed: every function on the df64 path opens with HAL_PRECISE, a scoped safe math mode and
// no contraction (MSL 3.2's #pragma METAL fp, at the start of a function's body: it covers that body alone and leaves the
// rest of Kerr.metal in fast math), which keeps the compiler from folding an error term as it is formed; and each error
// term is passed through dfKeep, which hides it from the back end. The back end reassociates by the global option even
// where the pragma has turned it off (measured: a − b·(a/b) came out 0 with the whole df64 code in safe mode, the right
// residual with dfKeep). The probes check the primitives and the heights compiled with Kerr's own options.
#define HAL_PRECISE _Pragma("METAL fp math_mode(safe)") _Pragma("METAL fp contract(off)")

/// x, its bits passed through an integer select that is never taken (that NaN never arises), which no floating-point
/// rewrite can see through.
static float dfKeep(float x) {
    uint b = as_type<uint>(x);
    return as_type<float>(b == 0x7FC00001u ? 0u : b);
}

/// a + b exactly, as s + e (Knuth's TwoSum).
static float2 dfTwoSum(float a, float b) {
    HAL_PRECISE
    float s = a + b, v = s - a;
    return float2(s, dfKeep((a - (s - v)) + (b - v)));
}
/// a + b exactly, as s + e, when |a| ≥ |b| or a = 0 (Dekker's FastTwoSum): puts a df64 back in normal form.
static float2 dfQuick(float a, float b) {
    HAL_PRECISE
    float s = a + b;
    return float2(s, dfKeep(b - (s - a)));
}
/// a·b exactly, as p + e.
static float2 dfTwoProd(float a, float b) {
    HAL_PRECISE
    float p = a * b;
    return float2(p, dfKeep(fma(a, b, -p)));
}
static float2 dfAdd(float2 a, float2 b) {
    HAL_PRECISE
    float2 s = dfTwoSum(a.x, b.x), t = dfTwoSum(a.y, b.y);
    s = dfQuick(s.x, s.y + t.x);
    return dfQuick(s.x, s.y + t.y);
}
static float2 dfAddF(float2 a, float b) {
    HAL_PRECISE
    float2 s = dfTwoSum(a.x, b);
    return dfQuick(s.x, s.y + a.y);
}
static float2 dfSub(float2 a, float2 b) { HAL_PRECISE return dfAdd(a, -b); }
static float2 dfMul(float2 a, float2 b) {
    HAL_PRECISE
    float2 p = dfTwoProd(a.x, b.x);
    return dfQuick(p.x, p.y + (a.x * b.y + a.y * b.x));
}
static float2 dfMulF(float2 a, float b) {
    HAL_PRECISE
    float2 p = dfTwoProd(a.x, b);
    return dfQuick(p.x, p.y + a.y * b);
}
static float2 dfDiv(float2 a, float2 b) {
    HAL_PRECISE
    float q = a.x / b.x;
    float2 r = dfSub(a, dfMulF(b, q));
    return dfQuick(q, r.x / b.x);
}
/// √a (a ≥ 0): float's root and one Newton step.
static float2 dfSqrt(float2 a) {
    HAL_PRECISE
    if (a.x <= 0.f) return float2(0.f);
    float s = sqrt(a.x);
    float2 e = dfSub(a, dfTwoProd(s, s));
    return dfQuick(s, e.x / (2.f * s));
}
static bool dfLess(float2 a, float2 b) { HAL_PRECISE return a.x < b.x || (a.x == b.x && a.y < b.y); }
static float2 dfAbs(float2 a) { HAL_PRECISE return dfLess(a, float2(0.f)) ? -a : a; }
static float2 dfMax(float2 a, float2 b) { HAL_PRECISE return dfLess(a, b) ? b : a; }
static float2 dfClamp01(float2 a) { HAL_PRECISE return dfLess(a, float2(0.f)) ? float2(0.f) : dfLess(float2(1.f, 0.f), a) ? float2(1.f, 0.f) : a; }
/// floor(a) (|a| < 2²⁴).
static float dfFloor(float2 a) { HAL_PRECISE float f = floor(a.x); return f == a.x ? f + floor(a.y) : f; }
/// a + (b − a)·t.
static float2 dfMix(float2 a, float2 b, float2 t) { HAL_PRECISE return dfAdd(a, dfMul(dfSub(b, a), t)); }
/// smoothstep(e0, e1, x): t = clamp((x − e0)/(e1 − e0), 0, 1), t²(3 − 2t).
static float2 dfSmooth(float e0, float e1, float2 x) {
    HAL_PRECISE
    float2 t = dfClamp01(dfDiv(dfAddF(x, -e0), dfTwoSum(e1, -e0)));
    return dfMul(dfMul(t, t), dfAddF(dfMulF(t, -2.f), 3.f));
}

/// A vector in df64.
struct HalD3 { float2 x, y, z; };
static HalD3 hd3(float3 v) { HAL_PRECISE return HalD3{float2(v.x, 0.f), float2(v.y, 0.f), float2(v.z, 0.f)}; }
static float3 hd3Hi(HalD3 v) { HAL_PRECISE return float3(v.x.x, v.y.x, v.z.x); }
static HalD3 hd3Add(HalD3 a, HalD3 b) { HAL_PRECISE return HalD3{dfAdd(a.x, b.x), dfAdd(a.y, b.y), dfAdd(a.z, b.z)}; }

/// Tᵏ·v in df64, by octave k's table and its rest (k ≤ halLand).
static HalD3 halTurnedD(int k, HalD3 v) {
    HAL_PRECISE
    constant float* m = halTurnPow[k];
    constant float* l = halTurnPowLo[k];
    HalD3 r;
    r.x = dfAdd(dfAdd(dfMul(float2(m[0], l[0]), v.x), dfMul(float2(m[1], l[1]), v.y)), dfMul(float2(m[2], l[2]), v.z));
    r.y = dfAdd(dfAdd(dfMul(float2(m[3], l[3]), v.x), dfMul(float2(m[4], l[4]), v.y)), dfMul(float2(m[5], l[5]), v.z));
    r.z = dfAdd(dfAdd(dfMul(float2(m[6], l[6]), v.x), dfMul(float2(m[7], l[7]), v.y)), dfMul(float2(m[8], l[8]), v.z));
    return r;
}

/// Land octave k's anchored coordinate less its cell, in df64: the anchor's fraction (hi in frac.xyz; lo in cell.w,
/// frac.w and slot k % 8 of octave 22 + k/8, see HalogenTerrain.Anchor) plus Tᵏ·dq.
static HalD3 halOctaveD(constant World& W, int k, HalD3 dq) {
    HAL_PRECISE
    constant Octave& o = W.oct[k];
    constant Octave& z = W.oct[22 + k / 8];
    int i = k % 8;
    float loZ = i < 4 ? as_type<float>(z.cell[i]) : z.frac[i - 4];
    HalD3 y = halTurnedD(k, dq);
    return HalD3{dfAdd(y.x, float2(o.frac.x, as_type<float>(o.cell.w))), dfAdd(y.y, float2(o.frac.y, o.frac.w)), dfAdd(y.z, float2(o.frac.z, loZ))};
}

/// halCorner in df64: dot(g, d)/|g|, g exactly the float path's.
static float2 halCornerD(uint3 b, float2 dx, float2 dy, float2 dz) {
    HAL_PRECISE
    float3 g = float3(pcg3d(b)) * (1.f / 4294967296.f) - .5f;
    float2 gg = dfAdd(dfAdd(dfTwoProd(g.x, g.x), dfTwoProd(g.y, g.y)), dfTwoProd(g.z, g.z));
    if (gg.x < 1e-20f) gg = float2(1e-20f, 0.f);
    float2 n = dfAdd(dfAdd(dfMulF(dx, g.x), dfMulF(dy, g.y)), dfMulF(dz, g.z));
    return dfDiv(n, dfSqrt(gg));
}
/// The quintic fade f³(f(6f − 15) + 10) in df64.
static float2 halFadeD(float2 f) {
    HAL_PRECISE
    return dfMul(dfMul(dfMul(f, f), f), dfAddF(dfMul(f, dfAddF(dfMulF(f, 6.f), -15.f)), 10.f));
}
/// gnoise in df64.
static float2 gnoiseD(int3 c, float2 fx, float2 fy, float2 fz, uint s) {
    HAL_PRECISE
    uint3 b = uint3(c) + s * uint3(7919u, 104729u, 1299709u);
    float2 ux = halFadeD(fx), uy = halFadeD(fy), uz = halFadeD(fz);
    float2 gx = dfAddF(fx, -1.f), gy = dfAddF(fy, -1.f), gz = dfAddF(fz, -1.f);
    float2 n000 = halCornerD(b, fx, fy, fz), n100 = halCornerD(b + uint3(1, 0, 0), gx, fy, fz);
    float2 n010 = halCornerD(b + uint3(0, 1, 0), fx, gy, fz), n110 = halCornerD(b + uint3(1, 1, 0), gx, gy, fz);
    float2 n001 = halCornerD(b + uint3(0, 0, 1), fx, fy, gz), n101 = halCornerD(b + uint3(1, 0, 1), gx, fy, gz);
    float2 n011 = halCornerD(b + uint3(0, 1, 1), fx, gy, gz), n111 = halCornerD(b + uint3(1, 1, 1), gx, gy, gz);
    float2 x00 = dfMix(n000, n100, ux), x10 = dfMix(n010, n110, ux), x01 = dfMix(n001, n101, ux), x11 = dfMix(n011, n111, ux);
    return dfMix(dfMix(x00, x10, uy), dfMix(x01, x11, uy), uz);
}
/// halN in df64.
static float2 halND(int3 c, HalD3 o, uint s) {
    HAL_PRECISE
    float fx = dfFloor(o.x), fy = dfFloor(o.y), fz = dfFloor(o.z);
    return gnoiseD(c + int3(int(fx), int(fy), int(fz)), dfAddF(o.x, -fx), dfAddF(o.y, -fy), dfAddF(o.z, -fz), s);
}

// ── the height field ──

/// The layers made into a height (km); HalogenTerrain.Compose.
/// The hard layer's relief across one band, as a fraction of the band: nothing through the soft rock, a smooth rise and
/// fall over the lowest halStrataHard of it. Zero in value and in slope at both edges of the layer and so at both ends of
/// the band, which is what makes the sum C1 in the height — the bands meet without a step or a kink, wherever the band
/// index changes.
static float halHard(float fr) {
    float t = fr / halStrataHard;
    if (t >= 1.f) return 0.f;
    float s = t * (1.f - t);
    return 16.f * s * s;
}

/// The strata's displacement (km) at a height h (km), for bands of sigma km dipping through phi km: halStrataOcts bands,
/// each half the one before and each faded out as its own outcrop nears the footprint fp (planet radii).
static float halStrata(constant World& W, float fp, float h, float sigma, float phi) {
    float R = W.phys[0].x, sp = sigma, disp = 0.f;
    for (int j = 0; j < halStrataOcts; j++) {
        float wk = clamp(2.f - halStrataFade * fp * R / sp, 0.f, 1.f);
        if (wk <= 0.f) break;
        float u = (h - phi) / sp;
        disp += halStrataAmp * sp * wk * halHard(u - floor(u));
        sp *= .5f;
    }
    return disp;
}

/// halHard in df64.
static float2 halHardD(float2 fr) {
    HAL_PRECISE
    float2 t = dfDiv(fr, float2(halStrataHard, 0.f));
    if (!dfLess(t, float2(1.f, 0.f))) return float2(0.f);
    float2 s = dfMul(t, dfSub(float2(1.f, 0.f), t));
    return dfMulF(dfMul(s, s), 16.f);
}

/// halStrata in df64, line for line.
static float2 halStrataD(constant World& W, float fp, float2 h, float2 sigma, float2 phi) {
    HAL_PRECISE
    float R = W.phys[0].x;
    float2 sp = sigma, disp = float2(0.f);
    for (int j = 0; j < halStrataOcts; j++) {
        float wk = clamp(2.f - halStrataFade * fp * R / sp.x, 0.f, 1.f);
        if (wk <= 0.f) break;
        float2 u = dfDiv(dfSub(h, phi), sp);
        float fl = dfFloor(u);
        disp = dfAdd(disp, dfMul(dfMulF(sp, halStrataAmp * wk), halHardD(dfAddF(u, -fl))));
        sp = dfMulF(sp, .5f);
    }
    return disp;
}

static float halCompose(constant World& W, float fp, float prov, float belt, float riftBelt, float rift, float branch, float dome,
    float step, float dip, float erode, float ridge, float detail, float high, float plain, thread float& landKm) {
    float peak = W.phys[2].x, depth = W.phys[2].y;
    // provinces: −2 to +4 km
    float pv = prov / .15f;
    float P = 1.f + 3.f * pv / sqrt(1.f + pv * pv);
    // massifs: domes in the mountain belts, carved by the ridges, their crests up to .8 km under the peak height
    float m = smoothstep(-.04f, .12f, belt) * smoothstep(0.f, .22f, dome);
    float h = P + m * sqrt(m) * (.45f + .55f * ridge) * (peak - .8f - P);
    // rifts: main canyons along the zero lines of the warped rift field, alcoves cut back into their walls, tributaries
    // along the zero lines of a finer field near them; in rift provinces, seldom through the massifs
    float rm = smoothstep(.05f, .15f, riftBelt) * (1.f - .8f * m);
    float d1 = abs(rift) / .07f;
    float c1 = 1.f - smoothstep(.3f, 1.f, d1 - 2.f * max(erode, 0.f));
    float near = 1.f - smoothstep(1.f, 2.5f, d1);
    float c2 = .65f * near * (1.f - smoothstep(.2f, 1.f, abs(branch) / (.05f * (.5f + near))));
    float c = max(c1, c2) * rm;
    h = mix(h, -depth, c);
    // strata: the hard layer in each band stands proud of the softer rock around it, gated to where rock really outcrops
    // — the canyon walls, where the canyon mask is part way through its transition, and the massif crests the ridged
    // multifractal carved. Not the plains or the canyon floors, where the regolith buries the rock.
    float gate = smoothstep(halStrataGateLo, halStrataGateHi, max(4.f * c * (1.f - c), m * ridge));
    if (gate > 0.f) h += gate * halStrata(W, fp, h, halStrataKm * (1.f + smoothstep(-.25f, .25f, step)), halStrataDip * dip);
    // detail: rougher on the massifs and the canyon walls
    float rough = .6f + .6f * clamp(m * ridge + 4.f * c * (1.f - c), 0.f, 1.f);
    landKm = h;
    // the highland roughness on the highland side of the province midline and the plains roughness on the other, off the
    // massifs and the canyon floors. Not land, as the detail is not; the erosion's gradient sees the highland part
    // (Ruling CC, halComposeG), not the plains'.
    float hw = smoothstep(halHighLo, halHighHi, P);
    return h + rough * detail + (1.f - m) * (1.f - c) * (hw * high + (1.f - hw) * plain);
}

/// halCompose in df64 (the detail sum in float), line for line.
static float2 halComposeD(constant World& W, float fp, float2 prov, float2 belt, float2 riftBelt, float2 rift, float2 branch,
    float2 dome, float2 step, float2 dip, float2 erode, float2 ridge, float detail, float2 high, float2 plain,
    thread float& landKm) {
    HAL_PRECISE
    float peak = W.phys[2].x, depth = W.phys[2].y;
    float2 one = float2(1.f, 0.f);
    float2 pv = dfDiv(prov, float2(.15f, 0.f));
    float2 P = dfAddF(dfDiv(dfMulF(pv, 3.f), dfSqrt(dfAddF(dfMul(pv, pv), 1.f))), 1.f);
    float2 m = dfMul(dfSmooth(-.04f, .12f, belt), dfSmooth(0.f, .22f, dome));
    float2 h = dfAdd(P, dfMul(dfMul(dfMul(m, dfSqrt(m)), dfAddF(dfMulF(ridge, .55f), .45f)), dfSub(dfTwoSum(peak, -.8f), P)));
    float2 rm = dfMul(dfSmooth(.05f, .15f, riftBelt), dfAddF(dfMulF(m, -.8f), 1.f));
    float2 d1 = dfDiv(dfAbs(rift), float2(.07f, 0.f));
    float2 c1 = dfSub(one, dfSmooth(.3f, 1.f, dfSub(d1, dfMulF(dfMax(erode, float2(0.f)), 2.f))));
    float2 near = dfSub(one, dfSmooth(1.f, 2.5f, d1));
    float2 c2 = dfMul(dfMulF(near, .65f), dfSub(one, dfSmooth(.2f, 1.f, dfDiv(dfAbs(branch), dfMulF(dfAddF(near, .5f), .05f)))));
    float2 c = dfMul(dfMax(c1, c2), rm);
    h = dfMix(h, float2(-depth, 0.f), c);
    float2 gate = dfSmooth(halStrataGateLo, halStrataGateHi, dfMax(dfMulF(dfMul(c, dfSub(one, c)), 4.f), dfMul(m, ridge)));
    if (gate.x > 0.f)
        h = dfAdd(h, dfMul(gate, halStrataD(W, fp, h, dfMulF(dfAddF(dfSmooth(-.25f, .25f, step), 1.f), halStrataKm),
            dfMulF(dip, halStrataDip))));
    float2 rough = dfAddF(dfMulF(dfClamp01(dfAdd(dfMul(m, ridge), dfMulF(dfMul(c, dfSub(one, c)), 4.f))), .6f), .6f);
    landKm = h.x + h.y;
    float2 hw = dfSmooth(halHighLo, halHighHi, P);
    float2 rocky = dfAdd(dfMul(hw, high), dfMul(dfSub(one, hw), plain));
    return dfAdd(dfAdd(h, dfMulF(rough, detail)), dfMul(dfMul(dfSub(one, m), dfSub(one, c)), rocky));
}

/// halCompose for the erosion filter's gradient: the land's height and, beside it, its analytic gradient with respect to
/// q, by the chain rule through every expression. Neither the strata nor the detail are in it — the detail is not land,
/// and the strata have faded to nothing by the footprint this field is read at (see HalogenErosion.GradFp), so leaving
/// them out is not an approximation. Where halCompose has a corner this field rounds it, so the field's gradient, and the
/// carve laid along it, are continuous: the canyons' union is c1 + c2 − c1·c2, not max(c1, c2) (Ruling BY); the alcoves'
/// max(erode, 0) and, in halEroGrad, the ridged octaves' weight min(2r, 1) are halSoftPos's rounded forms (Ruling CC).
/// The highland roughness is in it, the plains' is not (Ruling CC).
/// HalogenTerrain.ComposeGrad.
static float halComposeG(constant World& W, float prov, float belt, float riftBelt, float rift, float branch, float dome,
    float erode, float ridge, float high, float3 gProv, float3 gBelt, float3 gRiftBelt, float3 gRift, float3 gBranch,
    float3 gDome, float3 gErode, float3 gRidge, float3 gHigh, thread float3& grad) {
    float peak = W.phys[2].x, depth = W.phys[2].y;
    float pv = prov / .15f;
    float P = 1.f + 3.f * pv / sqrt(1.f + pv * pv);
    float3 gP = gProv * (3.f / (.15f * pow(1.f + pv * pv, 1.5f)));
    float sb = smoothstep(-.04f, .12f, belt), sd = smoothstep(0.f, .22f, dome);
    float m = sb * sd;
    float3 gm = gBelt * (halSmoothD(-.04f, .12f, belt) * sd) + gDome * (sb * halSmoothD(0.f, .22f, dome));
    float A = m * sqrt(m), B = .45f + .55f * ridge, C = peak - .8f - P;
    float h = P + A * B * C;
    float3 gh = gP * (1.f - A * B) + gm * (1.5f * sqrt(m) * B * C) + gRidge * (.55f * A * C);
    float srb = smoothstep(.05f, .15f, riftBelt);
    float rm = srb * (1.f - .8f * m);
    float3 grm = gRiftBelt * (halSmoothD(.05f, .15f, riftBelt) * (1.f - .8f * m)) + gm * (-.8f * srb);
    float d1 = abs(rift) / .07f;
    float3 gd1 = gRift * ((rift < 0.f ? -1.f : 1.f) / .07f);
    float a1 = d1 - 2.f * halSoftPos(erode);
    float c1 = 1.f - smoothstep(.3f, 1.f, a1);
    float3 gc1 = (gd1 - gErode * (2.f * halSoftPosD(erode))) * -halSmoothD(.3f, 1.f, a1);
    float near = 1.f - smoothstep(1.f, 2.5f, d1);
    float3 gnear = gd1 * -halSmoothD(1.f, 2.5f, d1);
    float tau = .05f * (.5f + near);
    float u = abs(branch) / tau;
    float c2 = .65f * near * (1.f - smoothstep(.2f, 1.f, u));
    float3 gc2 = gnear * (.65f * (1.f - smoothstep(.2f, 1.f, u)))
        + (gBranch * ((branch < 0.f ? -1.f : 1.f) / tau) + gnear * (-u * .05f / tau)) * (-.65f * near * halSmoothD(.2f, 1.f, u));
    // the canyons' union, smooth (Ruling BY): halCompose's max(c1, c2) has a gradient that jumps where the two are
    // equal, and the gullies laid along it jumped with it; 1 − (1 − c1)(1 − c2) has no crease anywhere
    float cm = c1 + c2 - c1 * c2;
    float c = cm * rm;
    float3 gc = (gc1 * (1.f - c2) + gc2 * (1.f - c1)) * rm + grm * cm;
    float hUncut = h;
    h = mix(h, -depth, c);
    grad = gh * (1.f - c) + gc * (-depth - hUncut);
    // the highland roughness, as halCompose lays it — (1 − m)(1 − c)·hw·high — with this field's c (Ruling CC)
    float hw = smoothstep(halHighLo, halHighHi, P), om = 1.f - m, oc = 1.f - c;
    float3 ghw = gP * halSmoothD(halHighLo, halHighHi, P);
    h += om * oc * hw * high;
    grad += (gm * (-oc) + gc * (-om)) * (hw * high) + (ghw * high + gHigh * hw) * (om * oc);
    return h;
}

/// The land's analytic gradient (km per planet radius of arc, before the tangential projection) as the erosion filter
/// needs it: its own pass over the octaves, at its own footprint, with its own copy of the land composition. One
/// function, not a second accumulation inside the heights, because the kernel reaches the heights from a dozen places
/// and an inlined copy of the octave loop took the pipeline from 9 s to 274 s to compile cold — so the filter is
/// noinline and pays for its own noise rather than sharing the height's. HalogenTerrain.LandGradient.
static float3 halEroGrad(constant World& W, float3 q, float3 dq, bool anchored, float fpIn, thread float& landKm) {
    float fp = max(fpIn, halEroGradFp);
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch),
        sDome = halLayer(seed, halLDome), sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge),
        sHigh = halLayer(seed, halLHighland);
    float3 v = anchored ? dq : q;
    float f, wk;
    float3 gn;

    // the warp, and the rows of its Jacobian ∂w/∂q, for the warped layers' chain rule
    float3 wv = 0.f, jw0 = 0.f, jw1 = 0.f, jw2 = 0.f;
    float a = .015f / 1.5f;
    f = 1.f;
    for (int k = 0; k <= 2; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k >= 1 && wk > 0.f) {
            int3 c = anchored ? W.oct[k].cell.xyz : int3(0);
            float3 y = halTurned(k, v);
            float3 o = anchored ? W.oct[k].frac.xyz + y : y;
            float aw = a * wk;
            wv.x += aw * halNG(c, o, sWarp, gn);     jw0 += halTurnedT(k, gn) * aw;
            wv.y += aw * halNG(c, o, sWarp + 1, gn); jw1 += halTurnedT(k, gn) * aw;
            wv.z += aw * halNG(c, o, sWarp + 2, gn); jw2 += halTurnedT(k, gn) * aw;
        }
        if (k >= 1) a *= .5f;
        f *= 2.03f;
    }

    float prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, erode = 0.f;
    float ridge = 0.f, ridgeW = 1.f, ridgeA = 1.f, ridgeN = 0.f, high = 0.f, highA = halHighAmp;
    float3 gProv = 0.f, gBelt = 0.f, gRiftBelt = 0.f, gRift = 0.f, gBranch = 0.f, gDome = 0.f, gErode = 0.f, gRidge = 0.f;
    float3 gRidgeW = 0.f, gHigh = 0.f;
    f = 1.f;
    for (int k = 0; k < halOctaves; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (wk <= 0.f) break;
        int3 c = anchored ? W.oct[k].cell.xyz : int3(0);
        float3 y = halTurned(k, v);
        float3 o = anchored ? W.oct[k].frac.xyz + y : y;
        float3 x = o + halTurned(k, wv);
        if (k <= 3) {
            float amp = wk * (k == 0 ? 1.f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
            prov += amp * halNG(c, o, sProv, gn); gProv += halTurnedT(k, gn) * amp;
        }
        if (k <= 2) {
            float amp = wk * (k == 0 ? 1.f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f);
            belt += amp * halNG(c, o, sBelt, gn); gBelt += halTurnedT(k, gn) * amp;
        }
        if (k <= 1) {
            float amp = wk * (k == 0 ? 1.f / 1.5f : .5f / 1.5f);
            riftBelt += amp * halNG(c, o, sRiftBelt, gn); gRiftBelt += halTurnedT(k, gn) * amp;
        }
        if (k == 2 || k == 3) {
            float amp = wk * (k == 2 ? 1.f / 1.4f : .4f / 1.4f);
            rift += amp * halNG(c, x, sRift, gn); gRift += halTurnedT(k, gn) * amp;
        }
        if (k == 4 || k == 5) {
            float amp = wk * (k == 4 ? 1.f / 1.4f : .4f / 1.4f);
            branch += amp * halNG(c, x, sBranch, gn); gBranch += halTurnedT(k, gn) * amp;
        }
        if (k >= 3 && k <= 5) {
            float amp = wk * (k == 3 ? 1.f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f);
            dome += amp * halNG(c, x, sDome, gn); gDome += halTurnedT(k, gn) * amp;
        }
        if (k == 6 || k == 7) {
            float amp = wk * (k == 6 ? 1.f / 1.5f : .5f / 1.5f);
            erode += amp * halNG(c, o, sErode, gn); gErode += halTurnedT(k, gn) * amp;
        }
        if (k >= 5 && k <= halLand) {
            // the ridged multifractal's chain rule: through the shaping and its clamp, and on through the damping weight,
            // which carries this octave's gradient into every later one. sign() is replaced by its rounded form, which
            // makes this the exact gradient of the field with halSoftAbs in place of abs (see halEroGradFp).
            float nr = halNG(c, x, sRidge, gn);
            float r = 1.f - 2.f * halSoftAbs(nr);
            r = r < 0.f ? 0.f : r;
            float3 dr = r > 0.f ? halTurnedT(k, gn) * (-2.f * halSoftSign(nr)) : float3(0.f);
            float r2 = (.4f + (r * r - .4f) * wk) * ridgeW;
            float3 dr2 = dr * (2.f * r * wk * ridgeW) + gRidgeW * (.4f + (r * r - .4f) * wk);
            ridge += ridgeA * r2; ridgeN += ridgeA;
            gRidge += dr2 * ridgeA;
            // the next octave's weight min(2·r2, 1), its corner rounded as abs()'s is (Ruling CC)
            gRidgeW = dr2 * (2.f * (1.f - halSoftPosD(2.f * r2 - 1.f)));
            ridgeW = 2.f * r2 - halSoftPos(2.f * r2 - 1.f); ridgeA *= .5f;
        }
        if (k >= halHighFrom) {
            // the highland roughness (Ruling CC): unwarped, as the heights have it
            float amp = highA * wk;
            high += amp * halNG(c, o, sHigh, gn); gHigh += halTurnedT(k, gn) * amp;
            highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
        }
        f *= 2.03f;
    }
    if (ridgeN > 0.f) gRidge *= 1.f / ridgeN;
    // the warped layers are sampled at Tᵏ(q + w(q)), so their gradient carries the warp's own Jacobian:
    // ∇_q N = (I + ∂w/∂q)ᵀ (Tᵏ)ᵀ ∇N. The displacement is only 0.015 radii, but it is not negligible where the rift
    // field's terms cancel — which is exactly the canyon walls, the steepest ground the filter is given.
    gRift += jw0 * gRift.x + jw1 * gRift.y + jw2 * gRift.z;
    gBranch += jw0 * gBranch.x + jw1 * gBranch.y + jw2 * gBranch.z;
    gDome += jw0 * gDome.x + jw1 * gDome.y + jw2 * gDome.z;
    gRidge += jw0 * gRidge.x + jw1 * gRidge.y + jw2 * gRidge.z;
    float3 grad;
    landKm = halComposeG(W, prov, belt, riftBelt, rift, branch, dome, erode, ridgeN > 0.f ? ridge / ridgeN : 0.f, high,
        gProv, gBelt, gRiftBelt, gRift, gBranch, gDome, gErode, gRidge, gHigh, grad);
    return grad;
}

// ── the erosion filter's gradient in df64, for the precise path alone (Ruling BI) ──
//
// The land composition's chain rule cancels its layers' contributions against each other by up to 24 times, and a last-
// bit difference in its inputs is amplified by as much: measured in the twin, one float rounding on each input moves |∇h|
// by 1.5e-5 at worst, and float arithmetic inside the composition costs about as much again whatever the grouping. A
// gully's phase is read off the gradient's direction with a lever arm of a whole cell, so that is 20 mm of height where the
// parity bound is 1 mm. On the precise path, then, the gradient pass is halEroGrad line for line in df64 — the noise and
// its analytic gradient, the warp and its Jacobian, the ridged chain rule and the composition — and the float pass serves
// everywhere else. HalogenTerrain.LandGradient is the reference both are held to.

static HalD3 hd3Zero() { return HalD3{float2(0.f), float2(0.f), float2(0.f)}; }
static HalD3 hd3Sub(HalD3 a, HalD3 b) { HAL_PRECISE return HalD3{dfSub(a.x, b.x), dfSub(a.y, b.y), dfSub(a.z, b.z)}; }
static HalD3 hd3Scale(HalD3 v, float2 s) { HAL_PRECISE return HalD3{dfMul(v.x, s), dfMul(v.y, s), dfMul(v.z, s)}; }
static HalD3 hd3ScaleF(HalD3 v, float s) { HAL_PRECISE return HalD3{dfMulF(v.x, s), dfMulF(v.y, s), dfMulF(v.z, s)}; }
static float2 hd3Dot(HalD3 a, HalD3 b) { HAL_PRECISE return dfAdd(dfAdd(dfMul(a.x, b.x), dfMul(a.y, b.y)), dfMul(a.z, b.z)); }

/// (Tᵏ)ᵀ·g in df64, by octave k's table and its rest (k ≤ halLand); halTurnedT.
static HalD3 halTurnedTD(int k, HalD3 g) {
    HAL_PRECISE
    constant float* m = halTurnPow[k];
    constant float* l = halTurnPowLo[k];
    HalD3 r;
    r.x = dfAdd(dfAdd(dfMul(float2(m[0], l[0]), g.x), dfMul(float2(m[3], l[3]), g.y)), dfMul(float2(m[6], l[6]), g.z));
    r.y = dfAdd(dfAdd(dfMul(float2(m[1], l[1]), g.x), dfMul(float2(m[4], l[4]), g.y)), dfMul(float2(m[7], l[7]), g.z));
    r.z = dfAdd(dfAdd(dfMul(float2(m[2], l[2]), g.x), dfMul(float2(m[5], l[5]), g.y)), dfMul(float2(m[8], l[8]), g.z));
    return r;
}

/// The quintic fade's derivative 30f²(f(f − 2) + 1) in df64.
static float2 halFadeDerD(float2 f) {
    HAL_PRECISE
    return dfMulF(dfMul(dfMul(f, f), dfAddF(dfMul(f, dfAddF(f, -2.f)), 1.f)), 30.f);
}

/// halNG in df64: the noise at octave coordinate cell + o and its analytic gradient beside it. Not inlined: the gradient
/// pass calls it from over twenty places.
__attribute__((noinline)) static float2 halNGD(int3 cell, HalD3 o, uint s, thread HalD3& grad) {
    HAL_PRECISE
    float flx = dfFloor(o.x), fly = dfFloor(o.y), flz = dfFloor(o.z);
    float2 fx = dfAddF(o.x, -flx), fy = dfAddF(o.y, -fly), fz = dfAddF(o.z, -flz);
    uint3 b = uint3(cell + int3(int(flx), int(fly), int(flz))) + s * uint3(7919u, 104729u, 1299709u);
    float2 one = float2(1.f, 0.f);
    float2 ux = halFadeD(fx), uy = halFadeD(fy), uz = halFadeD(fz);
    float2 vx = dfSub(one, ux), vy = dfSub(one, uy), vz = dfSub(one, uz);
    float2 gx = dfAddF(fx, -1.f), gy = dfAddF(fy, -1.f), gz = dfAddF(fz, -1.f);
    float2 n[8];
    HalD3 sg = hd3Zero();
    for (int i = 0; i < 8; i++) {
        int3 dd = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        float3 g = float3(pcg3d(b + uint3(dd))) * (1.f / 4294967296.f) - .5f;
        float2 gg = dfAdd(dfAdd(dfTwoProd(g.x, g.x), dfTwoProd(g.y, g.y)), dfTwoProd(g.z, g.z));
        if (gg.x < 1e-20f) gg = float2(1e-20f, 0.f);
        float2 inv = dfDiv(one, dfSqrt(gg));
        HalD3 gn = HalD3{dfMulF(inv, g.x), dfMulF(inv, g.y), dfMulF(inv, g.z)};
        n[i] = hd3Dot(gn, HalD3{dd.x ? gx : fx, dd.y ? gy : fy, dd.z ? gz : fz});
        float2 w = dfMul(dfMul(dd.x ? ux : vx, dd.y ? uy : vy), dd.z ? uz : vz);
        sg = hd3Add(sg, hd3Scale(gn, w));
    }
    float2 e10 = dfSub(n[1], n[0]), e32 = dfSub(n[3], n[2]), e54 = dfSub(n[5], n[4]), e76 = dfSub(n[7], n[6]);
    float2 x00 = dfAdd(n[0], dfMul(e10, ux)), x10 = dfAdd(n[2], dfMul(e32, ux));
    float2 x01 = dfAdd(n[4], dfMul(e54, ux)), x11 = dfAdd(n[6], dfMul(e76, ux));
    float2 y0 = dfAdd(x00, dfMul(dfSub(x10, x00), uy)), y1 = dfAdd(x01, dfMul(dfSub(x11, x01), uy));
    float2 du = dfAdd(dfMul(dfAdd(e10, dfMul(dfSub(e32, e10), uy)), vz), dfMul(dfAdd(e54, dfMul(dfSub(e76, e54), uy)), uz));
    grad.x = dfAdd(sg.x, dfMul(du, halFadeDerD(fx)));
    grad.y = dfAdd(sg.y, dfMul(dfAdd(dfMul(dfSub(x10, x00), vz), dfMul(dfSub(x11, x01), uz)), halFadeDerD(fy)));
    grad.z = dfAdd(sg.z, dfMul(dfSub(y1, y0), halFadeDerD(fz)));
    return dfAdd(y0, dfMul(dfSub(y1, y0), uz));
}

/// smoothstep's derivative in df64, zero outside the band; halSmoothD.
static float2 dfSmoothDer(float e0, float e1, float2 x) {
    HAL_PRECISE
    float2 span = dfTwoSum(e1, -e0);
    float2 t = dfDiv(dfAddF(x, -e0), span);
    if (!dfLess(float2(0.f), t) || !dfLess(t, float2(1.f, 0.f))) return float2(0.f);
    return dfDiv(dfMulF(dfMul(t, dfSub(float2(1.f, 0.f), t)), 6.f), span);
}
/// halSoftAbs and halSoftSign in df64.
static float2 dfSoftAbs(float2 x) {
    HAL_PRECISE
    return dfAddF(dfSqrt(dfAddF(dfMul(x, x), halEroRidgeSoft * halEroRidgeSoft)), -halEroRidgeSoft);
}
static float2 dfSoftSign(float2 x) {
    HAL_PRECISE
    return dfDiv(x, dfSqrt(dfAddF(dfMul(x, x), halEroRidgeSoft * halEroRidgeSoft)));
}
/// halSoftPos and halSoftPosD in df64.
static float2 dfSoftPos(float2 x) {
    HAL_PRECISE
    return dfMulF(dfAdd(x, dfSqrt(dfAddF(dfMul(x, x), halEroRidgeSoft * halEroRidgeSoft))), .5f);
}
static float2 dfSoftPosD(float2 x) {
    HAL_PRECISE
    return dfMulF(dfAddF(dfSoftSign(x), 1.f), .5f);
}

/// halComposeG in df64, line for line. HalogenTerrain.ComposeGrad.
static float2 halComposeGD(constant World& W, float2 prov, float2 belt, float2 riftBelt, float2 rift, float2 branch,
    float2 dome, float2 erode, float2 ridge, float2 high, HalD3 gProv, HalD3 gBelt, HalD3 gRiftBelt, HalD3 gRift,
    HalD3 gBranch, HalD3 gDome, HalD3 gErode, HalD3 gRidge, HalD3 gHigh, thread HalD3& grad) {
    HAL_PRECISE
    float peak = W.phys[2].x, depth = W.phys[2].y;
    float2 one = float2(1.f, 0.f);
    float2 pv = dfDiv(prov, float2(.15f, 0.f));
    float2 x = dfAddF(dfMul(pv, pv), 1.f), sx = dfSqrt(x);
    float2 P = dfAddF(dfDiv(dfMulF(pv, 3.f), sx), 1.f);
    HalD3 gP = hd3Scale(gProv, dfDiv(float2(3.f, 0.f), dfMulF(dfMul(x, sx), .15f)));
    float2 sb = dfSmooth(-.04f, .12f, belt), sd = dfSmooth(0.f, .22f, dome);
    float2 m = dfMul(sb, sd);
    HalD3 gm = hd3Add(hd3Scale(gBelt, dfMul(dfSmoothDer(-.04f, .12f, belt), sd)),
        hd3Scale(gDome, dfMul(sb, dfSmoothDer(0.f, .22f, dome))));
    float2 sm = dfSqrt(m);
    float2 A = dfMul(m, sm), B = dfAddF(dfMulF(ridge, .55f), .45f), C = dfSub(dfTwoSum(peak, -.8f), P);
    float2 AB = dfMul(A, B);
    float2 h = dfAdd(P, dfMul(AB, C));
    HalD3 gh = hd3Add(hd3Add(hd3Scale(gP, dfSub(one, AB)), hd3Scale(gm, dfMulF(dfMul(dfMul(sm, B), C), 1.5f))),
        hd3Scale(gRidge, dfMulF(dfMul(A, C), .55f)));
    float2 srb = dfSmooth(.05f, .15f, riftBelt);
    float2 om = dfAddF(dfMulF(m, -.8f), 1.f);
    float2 rm = dfMul(srb, om);
    HalD3 grm = hd3Add(hd3Scale(gRiftBelt, dfMul(dfSmoothDer(.05f, .15f, riftBelt), om)), hd3Scale(gm, dfMulF(srb, -.8f)));
    float2 d1 = dfDiv(dfAbs(rift), float2(.07f, 0.f));
    HalD3 gd1 = hd3Scale(gRift, dfDiv(float2(dfLess(rift, float2(0.f)) ? -1.f : 1.f, 0.f), float2(.07f, 0.f)));
    float2 a1 = dfSub(d1, dfMulF(dfSoftPos(erode), 2.f));
    float2 c1 = dfSub(one, dfSmooth(.3f, 1.f, a1));
    HalD3 gc1 = hd3Scale(hd3Sub(gd1, hd3Scale(gErode, dfMulF(dfSoftPosD(erode), 2.f))), -dfSmoothDer(.3f, 1.f, a1));
    float2 near = dfSub(one, dfSmooth(1.f, 2.5f, d1));
    HalD3 gnear = hd3Scale(gd1, -dfSmoothDer(1.f, 2.5f, d1));
    float2 tau = dfMulF(dfAddF(near, .5f), .05f);
    float2 u = dfDiv(dfAbs(branch), tau);
    float2 su = dfSmooth(.2f, 1.f, u);
    float2 c2 = dfMul(dfMulF(near, .65f), dfSub(one, su));
    HalD3 gc2 = hd3Add(hd3Scale(gnear, dfMulF(dfSub(one, su), .65f)),
        hd3Scale(hd3Add(hd3Scale(gBranch, dfDiv(float2(dfLess(branch, float2(0.f)) ? -1.f : 1.f, 0.f), tau)),
            hd3Scale(gnear, dfDiv(dfMulF(u, -.05f), tau))), dfMulF(dfMul(near, dfSmoothDer(.2f, 1.f, u)), -.65f)));
    float2 cm = dfSub(dfAdd(c1, c2), dfMul(c1, c2));
    float2 c = dfMul(cm, rm);
    HalD3 gc = hd3Add(hd3Scale(hd3Add(hd3Scale(gc1, dfSub(one, c2)), hd3Scale(gc2, dfSub(one, c1))), rm), hd3Scale(grm, cm));
    float2 drop = dfSub(float2(-depth, 0.f), h);
    grad = hd3Add(hd3Scale(gh, dfSub(one, c)), hd3Scale(gc, drop));
    h = dfAdd(h, dfMul(drop, c));
    // the highland roughness (Ruling CC), as in halComposeG
    float2 hw = dfSmooth(halHighLo, halHighHi, P), omh = dfSub(one, m), oc = dfSub(one, c);
    HalD3 ghw = hd3Scale(gP, dfSmoothDer(halHighLo, halHighHi, P));
    float2 hwh = dfMul(hw, high), omoc = dfMul(omh, oc);
    grad = hd3Add(grad, hd3Add(hd3Scale(hd3Add(hd3Scale(gm, dfSub(float2(0.f), oc)), hd3Scale(gc, dfSub(float2(0.f), omh))), hwh),
        hd3Scale(hd3Add(hd3Scale(ghw, high), hd3Scale(gHigh, hw)), omoc)));
    return dfAdd(h, dfMul(omoc, hwh));
}

/// ∇_q N for a warped layer, from its gradient at the warped coordinate: g + J·g with J's rows jw0, jw1, jw2, in df64.
static HalD3 halWarpedD(HalD3 g, HalD3 jw0, HalD3 jw1, HalD3 jw2) {
    HAL_PRECISE
    return hd3Add(g, hd3Add(hd3Add(hd3Scale(jw0, g.x), hd3Scale(jw1, g.y)), hd3Scale(jw2, g.z)));
}

/// The noise for the gradient pass on the precise path above the gate (Ruling CQ): in float at the float octave coordinate
/// where lo — the coarse octaves, whose float error the composition does not amplify past the bound — and in df64
/// (halNGD) otherwise. Promoted to df64 either way, so the sums and the composition run in df64.
static float2 halNGM(int3 cell, HalD3 o, uint s, thread HalD3& grad, bool lo) {
    HAL_PRECISE
    if (!lo) return halNGD(cell, o, s, grad);
    float3 g;
    float v = halNG(cell, hd3Hi(o), s, g);
    grad = hd3(g);
    return float2(v, 0.f);
}

/// halEroGrad in df64, anchored: the land's analytic gradient at the direction whose offset from the anchor's is dq.
/// mixed (Ruling CQ, the precise path from halPreciseGradFp up): the warp and the octaves under 6 take their noise in
/// float at the float coordinate (halNGM), octaves 6 on and the highland layer in df64; the sums, the chain rule and the
/// composition run in df64 either way. HalogenTerrain.LandGradient.
__attribute__((noinline)) static HalD3 halEroGradD(constant World& W, HalD3 dq, float fpIn, bool mixed, thread float2& landKm) {
    HAL_PRECISE
    float fp = max(fpIn, halEroGradFp);
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch),
        sDome = halLayer(seed, halLDome), sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge),
        sHigh = halLayer(seed, halLHighland);
    float2 one = float2(1.f, 0.f);
    float f, wk;
    HalD3 gn;

    // the warp, and the rows of its Jacobian
    HalD3 wv = hd3Zero(), jw0 = hd3Zero(), jw1 = hd3Zero(), jw2 = hd3Zero();
    float a = .015f / 1.5f;
    f = 1.f;
    for (int k = 0; k <= 2; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k >= 1 && wk > 0.f) {
            int3 c = W.oct[k].cell.xyz;
            HalD3 o = halOctaveD(W, k, dq);
            float aw = a * wk;
            bool lo = mixed;
            wv.x = dfAdd(wv.x, dfMulF(halNGM(c, o, sWarp, gn, lo), aw));     jw0 = hd3Add(jw0, hd3ScaleF(halTurnedTD(k, gn), aw));
            wv.y = dfAdd(wv.y, dfMulF(halNGM(c, o, sWarp + 1, gn, lo), aw)); jw1 = hd3Add(jw1, hd3ScaleF(halTurnedTD(k, gn), aw));
            wv.z = dfAdd(wv.z, dfMulF(halNGM(c, o, sWarp + 2, gn, lo), aw)); jw2 = hd3Add(jw2, hd3ScaleF(halTurnedTD(k, gn), aw));
        }
        if (k >= 1) a *= .5f;
        f *= 2.03f;
    }

    float2 prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, erode = 0.f, ridge = 0.f;
    float2 ridgeW = one, high = 0.f;
    float ridgeA = 1.f, ridgeN = 0.f, highA = halHighAmp;
    HalD3 gProv = hd3Zero(), gBelt = hd3Zero(), gRiftBelt = hd3Zero(), gRift = hd3Zero(), gBranch = hd3Zero(),
        gDome = hd3Zero(), gErode = hd3Zero(), gRidge = hd3Zero(), gRidgeW = hd3Zero(), gHigh = hd3Zero();
    f = 1.f;
    for (int k = 0; k <= halLand; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (wk <= 0.f) break;
        int3 c = W.oct[k].cell.xyz;
        HalD3 o = halOctaveD(W, k, dq);
        HalD3 x = hd3Add(o, halTurnedD(k, wv));
        bool lo = mixed && k <= 5;       // Ruling CQ: above the gate, the octaves under 6 in float, the rest in df64
        if (k <= 3) {
            float amp = wk * (k == 0 ? 1.f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
            prov = dfAdd(prov, dfMulF(halNGM(c, o, sProv, gn, lo), amp)); gProv = hd3Add(gProv, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k <= 2) {
            float amp = wk * (k == 0 ? 1.f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f);
            belt = dfAdd(belt, dfMulF(halNGM(c, o, sBelt, gn, lo), amp)); gBelt = hd3Add(gBelt, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k <= 1) {
            float amp = wk * (k == 0 ? 1.f / 1.5f : .5f / 1.5f);
            riftBelt = dfAdd(riftBelt, dfMulF(halNGM(c, o, sRiftBelt, gn, lo), amp));
            gRiftBelt = hd3Add(gRiftBelt, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k == 2 || k == 3) {
            float amp = wk * (k == 2 ? 1.f / 1.4f : .4f / 1.4f);
            rift = dfAdd(rift, dfMulF(halNGM(c, x, sRift, gn, lo), amp)); gRift = hd3Add(gRift, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k == 4 || k == 5) {
            float amp = wk * (k == 4 ? 1.f / 1.4f : .4f / 1.4f);
            branch = dfAdd(branch, dfMulF(halNGM(c, x, sBranch, gn, lo), amp));
            gBranch = hd3Add(gBranch, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k >= 3 && k <= 5) {
            float amp = wk * (k == 3 ? 1.f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f);
            dome = dfAdd(dome, dfMulF(halNGM(c, x, sDome, gn, lo), amp)); gDome = hd3Add(gDome, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k == 6 || k == 7) {
            float amp = wk * (k == 6 ? 1.f / 1.5f : .5f / 1.5f);
            erode = dfAdd(erode, dfMulF(halNGM(c, o, sErode, gn, lo), amp));
            gErode = hd3Add(gErode, hd3ScaleF(halTurnedTD(k, gn), amp));
        }
        if (k >= 5) {
            float2 nr = halNGM(c, x, sRidge, gn, lo);
            float2 r = dfSub(one, dfMulF(dfSoftAbs(nr), 2.f));
            r = dfLess(r, float2(0.f)) ? float2(0.f) : r;
            HalD3 dr = dfLess(float2(0.f), r) ? hd3Scale(halTurnedTD(k, gn), dfMulF(dfSoftSign(nr), -2.f)) : hd3Zero();
            float2 shape = dfAddF(dfMulF(dfAddF(dfMul(r, r), -.4f), wk), .4f);
            float2 r2 = dfMul(shape, ridgeW);
            HalD3 dr2 = hd3Add(hd3Scale(dr, dfMul(dfMulF(r, 2.f * wk), ridgeW)), hd3Scale(gRidgeW, shape));
            ridge = dfAdd(ridge, dfMulF(r2, ridgeA)); ridgeN += ridgeA;
            gRidge = hd3Add(gRidge, hd3ScaleF(dr2, ridgeA));
            // the next octave's weight min(2·r2, 1), rounded (Ruling CC), as in halEroGrad
            float2 twice = dfMulF(r2, 2.f), over = dfAddF(twice, -1.f);
            gRidgeW = hd3Scale(dr2, dfMulF(dfSub(one, dfSoftPosD(over)), 2.f));
            ridgeW = dfSub(twice, dfSoftPos(over)); ridgeA *= .5f;
        }
        if (k >= halHighFrom) {
            float amp = highA * wk;
            high = dfAdd(high, dfMulF(halNGD(c, o, sHigh, gn), amp)); gHigh = hd3Add(gHigh, hd3ScaleF(halTurnedTD(k, gn), amp));
            highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
        }
        f *= 2.03f;
    }
    float2 ridgeMean = float2(0.f);
    if (ridgeN > 0.f) {
        float2 inv = dfDiv(one, float2(ridgeN, 0.f));
        gRidge = hd3Scale(gRidge, inv);
        ridgeMean = dfMul(ridge, inv);
    }
    gRift = halWarpedD(gRift, jw0, jw1, jw2);
    gBranch = halWarpedD(gBranch, jw0, jw1, jw2);
    gDome = halWarpedD(gDome, jw0, jw1, jw2);
    gRidge = halWarpedD(gRidge, jw0, jw1, jw2);
    HalD3 grad;
    landKm = halComposeGD(W, prov, belt, riftBelt, rift, branch, dome, erode, ridgeMean, high,
        gProv, gBelt, gRiftBelt, gRift, gBranch, gDome, gErode, gRidge, gHigh, grad);
    return grad;
}

/// One gully octave's eight cells: the extruded sine's cosine half (the height offset) and sine half (the slope change),
/// each cell's phase measured from its own random pivot and the eight blended by the lattice's own quintic weights — the
/// published filter's smooth neighbour blend, with the lattice supplying it. HalogenErosion.Cells.
static void halEroCells(int3 cell, float3 o, float3 across, uint s, bool precise, thread float& cs, thread float& sn) {
    float3 fl = floor(o);
    float3 f = o - fl;
    uint3 b = uint3(cell + int3(fl)) + s * uint3(7919u, 104729u, 1299709u);
    float3 u = f * f * f * (f * (f * 6.f - 15.f) + 10.f);
    cs = 0.f; sn = 0.f;
    for (int i = 0; i < 8; i++) {
        int3 d = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        float3 r = f - float3(d) - halPivot(b + uint3(d));
        float phi = halEroPhase * dot(r, across);
        float w = (d.x == 0 ? 1.f - u.x : u.x) * (d.y == 0 ? 1.f - u.y : u.y) * (d.z == 0 ? 1.f - u.z : u.z);
        cs += w * (precise ? precise::cos(phi) : cos(phi)); sn += w * (precise ? precise::sin(phi) : sin(phi));
    }
}

/// Gully octave j's amplitude (km), its band limit and its weight. The weight is two laws multiplied, neither of which
/// moves with the camera except as every octave of this terrain does: the band limit, the octave's cells against the
/// footprint, which keeps the field one function of the footprint; and the amplitude floor, a smooth fade in absolute
/// height between halEroAmpLoKm and halEroAmpHiKm, which skips the gullies on level ground — where the slope, and with
/// it the amplitude, is too small for a gully to tilt the ground by a fifth of a degree. (The distance taper it replaces,
/// clamp(2 − Taper·fp·R/a), compared an octave's relief with the footprint; but a gully is seen by its shading, its
/// slope a/λ does not depend on the distance and its width λ stays resolved long after that taper cut it — a detail
/// horizon that travelled with the camera, Ruling BJ.) HalogenErosion.Amplitude, .Band, .Weight.
static float halEroAmp(constant World& W, int j, float slope) {
    float lamKm = W.phys[0].x / halEroPowFrom;                        // octave halEroFrom's cell, in km
    float g = 1.f;
    for (int i = 0; i < j; i++) g *= halEroGain;
    return halEroDepth * min(slope, halEroSlopeFull) * lamKm * g;
}

static float halEroBand(int j, float fp) {
    float fk = halEroPowFrom;
    for (int i = 0; i < j; i++) fk *= 2.03f;
    return clamp(2.f - fk * fp * 2.5f, 0.f, 1.f);
}

static float halEroWeight(constant World& W, int j, float fp, float slope) {
    float t = clamp((halEroAmp(W, j, slope) - halEroAmpLoKm) / (halEroAmpHiKm - halEroAmpLoKm), 0.f, 1.f);
    return halEroBand(j, fp) * (t * t * (3.f - 2.f * t));
}

/// The gullies' fade: out where a closed basin has swallowed them, and out where there is not enough rock under the
/// ground to cut into. The first replaces the published altitude fade with Task 5's basin depth (Ruling BH) — it asks
/// how deep the water over this cell would stand, not how high the cell is, so it does not break where a valley sits
/// higher than a peak. The second is a base-level guard, not an altitude fade: it keeps the field's own floor a bound by
/// construction, since the carve is one-sided and would otherwise push the ground under the shell. HalogenErosion.Fade.
static float halEroFade(float depthKm, float aboveFloorKm) {
    float t = clamp(depthKm / halEroBasinKm, 0.f, 1.f);
    float u = clamp(aboveFloorKm / halEroFloorKm, 0.f, 1.f);
    return (1.f - t * t * (3.f - 2.f * t)) * (u * u * (3.f - 2.f * u));
}

/// The basin depth (km) at a unit direction, read bilinearly from the plane published after the lake levels in the same
/// buffer: lake.w is its offset, and it is the lake map's own Depth (the one flood that found the levels, Rulings AW and
/// AO) with each halEroDepthStep × halEroDepthStep block of cells averaged, so a cell is 23.7 km and the grid is the lake
/// map's divided by halEroDepthStep. Zero where the ground drains freely. HalogenErosion.Plane, .PlaneKm.
static float halEroDepthAt(constant World& W, device const float* lakes, float3 q) {
    int wid = W.lake.y / halEroDepthStep, hgt = W.lake.z / halEroDepthStep;
    if (wid <= 0 || hgt <= 0 || W.lake.w < 0) return 0.f;
    float lat = asin(clamp(q.z, -1.f, 1.f)), lon = atan2(q.y, q.x);
    if (lon < 0.f) lon += 2.f * M_PI_F;
    float x = lon * (float(wid) / (2.f * M_PI_F)) - .5f, y = (lat + M_PI_F * .5f) * (float(hgt) / M_PI_F) - .5f;
    float xf = floor(x), yf = floor(y), fx = x - xf, fy = y - yf;
    int i0 = ((int(xf) % wid) + wid) % wid, i1 = (i0 + 1) % wid;        // longitude wraps
    int j0 = clamp(int(yf), 0, hgt - 1), j1 = clamp(int(yf) + 1, 0, hgt - 1);
    device const float* D = lakes + W.lake.w;
    return mix(mix(D[j0 * wid + i0], D[j0 * wid + i1], fx), mix(D[j1 * wid + i0], D[j1 * wid + i1], fx), fy);
}

/// The gullies laid across a tangential land gradient grad (km per radian of arc) at unit direction q, before the fade:
/// the extruded sines' octave ladder; left, the slope the ladder leaves (grad plus each laid octave's own), which is what
/// the octave after the last would align to. precise: the cells' cosine and sine to the last bit, for the precise path,
/// where the kernel's fast ones would cost more than the df64 gradient saved. HalogenErosion.Gullies.
static float halEroGullies(constant World& W, float3 q, float3 dq, bool anchored, float fp, float3 grad, bool precise,
        thread float3& left) {
    left = grad;
    float slope = length(grad) / W.phys[0].x;
    if (!(slope > 0.f)) return 0.f;
    uint s = uint(int(floor(W.phys[3].x + .5f)) * 16 + halLGully);
    float3 g = grad;
    float delta = 0.f;
    for (int j = 0; j < halEroOctaves; j++) {
        float wk = halEroWeight(W, j, fp, slope);
        if (wk <= 0.f) break;                                          // the weight only falls with j
        int k = halEroFrom + j;
        float a = halEroAmp(W, j, slope);
        // the stripes run across the slope, so the grooves run down it
        float3 ghat = normalize(g - q * dot(q, g));
        float3 across = normalize(cross(q, ghat));
        int3 c = anchored ? W.oct[k].cell.xyz : int3(0);
        float3 y = halTurned(k, anchored ? dq : q);
        float3 o = anchored ? W.oct[k].frac.xyz + y : y;
        // Tᵏ is 2.03ᵏ times a rotation, so the turned across-slope direction carries both the direction the stripes run
        // in and, as its length, this octave's frequency.
        float3 ta = halTurned(k, across);
        float fk = length(ta);
        float cs, sn;
        halEroCells(c, o, ta * (1.f / fk), s, precise, cs, sn);
        delta += halEroLift * a * wk * (1.f - cs);
        // the slope this octave leaves, the derivative of the carve it just laid (blend held): what the next octave
        // aligns to, which turns its grooves into this one's as tributaries — the published branching mechanism
        g += across * (halEroLift * a * wk * halEroPhase * sn * fk);
    }
    left = g;
    return delta;
}

/// halEroDepthAt on the precise path, at the direction whose offset from the anchor's is dq: the plane's cell coordinates
/// in df64, as the anchor direction's own longitude and latitude (df64, octave 23's frac, from HalogenTerrain.Anchor) plus
/// the sample's angular offset from them, which is formed from dq alone. The float lookup takes a float longitude near
/// 6.3 and a float cell coordinate near 900, which is 6e-5 of a 23.7 km cell — 1.4 m of position, and on a basin's flank
/// 0.2 m of depth, which the fade turns into centimetres of carve. HalogenErosion.PlaneKm.
static float halEroDepthAtD(constant World& W, device const float* lakes, HalD3 dqD) {
    HAL_PRECISE
    int wid = W.lake.y / halEroDepthStep, hgt = W.lake.z / halEroDepthStep;
    if (wid <= 0 || hgt <= 0 || W.lake.w < 0) return 0.f;
    float3 a = W.anchor.xyz, dq = hd3Hi(dqD);
    float ia = 1.f / sqrt(1.f + W.anchor.w);                         // 1/|a|; q = a/|a| + dq
    float nx = a.x * ia, ny = a.y * ia;
    // longitude: atan2((a × q)·ẑ, a_h·q_h), whose numerator is a_x·dq_y − a_y·dq_x exactly (the a·a terms cancel)
    float dLon = precise::atan2(a.x * dq.y - a.y * dq.x, a.x * (nx + dq.x) + a.y * (ny + dq.y));
    // latitude: the same form in the meridian plane, with the horizontal length's change δh = h_q − h_n formed from dq
    float ha = sqrt(a.x * a.x + a.y * a.y), hn = ha * ia;
    float hq = sqrt((nx + dq.x) * (nx + dq.x) + (ny + dq.y) * (ny + dq.y));
    float dh = (2.f * (nx * dq.x + ny * dq.y) + dq.x * dq.x + dq.y * dq.y) / (hq + hn);
    float dLat = precise::atan2(dq.z * ha - dh * a.z, hq * ha + (a.z * ia + dq.z) * a.z);
    constant Octave& z = W.oct[23];
    float2 lon = dfAddF(float2(z.frac.x, z.frac.y), dLon), lat = dfAddF(float2(z.frac.z, z.frac.w), dLat);
    float2 x = dfAddF(dfDiv(dfMulF(lon, float(wid)), float2(6.2831854820251465f, -1.7484555314695172e-07f)), -.5f);
    float2 y = dfAddF(dfDiv(dfMulF(dfAdd(lat, float2(1.5707963705062866f, -4.371138828673793e-08f)), float(hgt)),
        float2(3.1415927410125732f, -8.742277657347586e-08f)), -.5f);
    float xf = dfFloor(x), yf = dfFloor(y);
    float2 rx = dfAddF(x, -xf), ry = dfAddF(y, -yf);
    float fx = rx.x + rx.y, fy = ry.x + ry.y;
    int i0 = ((int(xf) % wid) + wid) % wid, i1 = (i0 + 1) % wid;
    int j0 = clamp(int(yf), 0, hgt - 1), j1 = clamp(int(yf) + 1, 0, hgt - 1);
    device const float* D = lakes + W.lake.w;
    float d00 = D[j0 * wid + i0], d10 = D[j0 * wid + i1], d01 = D[j1 * wid + i0], d11 = D[j1 * wid + i1];
    return (d00 + (d10 - d00) * fx) * (1.f - fy) + (d01 + (d11 - d01) * fx) * fy;
}

/// Whether the erosion filter cuts this world (Ruling BO): the planet layer's switch, phys[4].z (HalogenWorld.Erosion,
/// which the twin reads too — it places the camera), and a basin-depth plane to read the fade from. A world block with no
/// plane (lake.w < 0, or no lake grid to derive its size from) erodes nothing: full erosion is not what an unread fade
/// means. A zeroed block is off.
static bool halErodes(constant World& W) {
    return W.phys[4].z > .5f && W.lake.w >= 0 && W.lake.y >= halEroDepthStep && W.lake.z >= halEroDepthStep;
}

/// The erosion delta (km) added to the base height at a unit direction q: the gradient pass, then the ladder of extruded
/// sines laid across it. Returns a change in height, never a height — and never a rise, because (1 − cos) is one-sided,
/// which is what makes a V-valley instead of a corrugation. Two early-outs come before the gradient pass, which is the
/// filter's cost: where the band limit has closed every octave, and where the ground lies at least halEroBasinKm under
/// its local base level, which zeroes the fade whatever the land height. HalogenErosion.DeltaKm.
/// Not inlined, for the same reason halHeightKmF is not.
__attribute__((noinline)) static float halEroDelta(constant World& W, device const float* lakes, float3 q, float3 dq,
    bool anchored, float fp, float landKm) {
    if (!halErodes(W) || halEroBand(0, fp) <= 0.f) return 0.f;
    float depthKm = halEroDepthAt(W, lakes, q);
    if (depthKm >= halEroBasinKm) return 0.f;
    float fade = halEroFade(depthKm, landKm + W.phys[2].y + 1.f);
    if (fade <= 0.f) return 0.f;
    float soft;
    float3 g0 = halEroGrad(W, q, dq, anchored, fp, soft), left;
    return halEroGullies(W, q, dq, anchored, fp, g0 - q * dot(q, g0), false, left) * fade;
}

/// halEroDelta on the precise path (anchored, at the direction whose offset from the anchor's is dq): the gradient pass in
/// df64, its tangential projection in df64 against the direction in df64 — the composed gradient's radial part runs to 21
/// times its tangential part, so a float direction would cost a part in a million — and the gully ladder in float with the
/// precise cosine. Ruling BI.
__attribute__((noinline)) static float halEroDeltaD(constant World& W, device const float* lakes, HalD3 dq, float fp,
    float landKm, bool mixed) {
    HAL_PRECISE
    if (!halErodes(W) || halEroBand(0, fp) <= 0.f) return 0.f;
    float3 a = W.anchor.xyz;
    float2 la = dfSqrt(dfTwoSum(1.f, W.anchor.w));
    HalD3 q = HalD3{dfAdd(dfDiv(float2(a.x, 0.f), la), dq.x), dfAdd(dfDiv(float2(a.y, 0.f), la), dq.y),
        dfAdd(dfDiv(float2(a.z, 0.f), la), dq.z)};
    float3 qf = hd3Hi(q);
    float depthKm = halEroDepthAtD(W, lakes, dq);
    if (depthKm >= halEroBasinKm) return 0.f;
    float fade = halEroFade(depthKm, landKm + W.phys[2].y + 1.f);
    if (fade <= 0.f) return 0.f;
    float2 soft;
    HalD3 g0 = halEroGradD(W, dq, fp, mixed, soft);
    HalD3 gt = hd3Sub(g0, hd3Scale(q, hd3Dot(q, g0)));
    float3 left;
    return halEroGullies(W, qf, hd3Hi(dq), true, fp, hd3Hi(gt), true, left) * fade;
}

/// The terrain height (km above the datum) in float, its detail faded at the footprint fp (planet radii). Unanchored, at
/// unit direction q; anchored, at the direction whose offset from the anchor's is dq.
/// Not inlined (nor halHeightKmD): the kernel reaches the heights from many places (the march's samples, for the frame
/// and for the shadow rays, and the normal's three), and inlined copies of the 22 octaves took the Kerr kernel's pipeline
/// from 9 s to 274 s to compile, cold; called, 16 s.
__attribute__((noinline)) static float halHeightKmF(constant World& W, device const float* lakes, float3 q, float3 dq,
        bool anchored, float fp, bool erode) {
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sDip = halLayer(seed, halLDip), sStep = halLayer(seed, halLStep),
        sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch), sDome = halLayer(seed, halLDome),
        sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge), sDetail = halLayer(seed, halLDetail),
        sHigh = halLayer(seed, halLHighland);
    float3 v = anchored ? dq : q;          // turned to octave k: Tᵏ·v
    float f, wk;

    // the warp: three noises over octaves 1–2, a displacement (planet radii) of the land layers that are warped
    float3 wv = 0.f;
    float a = .015f / 1.5f;
    f = 1.f;
    for (int k = 0; k <= 2; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k >= 1) {
            int3 c = anchored ? W.oct[k].cell.xyz : int3(0);
            float3 y = halTurned(k, v);
            float3 o = anchored ? W.oct[k].frac.xyz + y : y;
            float aw = a * wk;
            wv += aw * float3(halN(c, o, sWarp), halN(c, o, sWarp + 1), halN(c, o, sWarp + 2));
            a *= .5f;
        }
        f *= 2.03f;
    }

    // the octaves; each layer's sum is normalized by its amplitudes' total, so a faded octave leaves its mean
    float prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, step = 0.f, dip = 0.f, eroN = 0.f, detail = 0.f;
    float ridge = 0.f, ridgeW = 1.f, ridgeA = 1.f, ridgeN = 0.f, detailA = .3f, high = 0.f, highA = halHighAmp,
        plain = 0.f, plainA = halPlainAmp;
    f = 1.f;
    for (int k = 0; k < halOctaves; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k > halLand && wk <= 0.f) break;
        int3 c = anchored ? W.oct[k].cell.xyz : int3(0);
        float3 y = halTurned(k, v);
        float3 o = anchored ? W.oct[k].frac.xyz + y : y;
        float3 x = o + (k <= halLand ? halTurned(k, wv) : 0.f);                    // the warped coordinate
        if (k <= 3) prov += wk * halN(c, o, sProv) * (k == 0 ? 1.f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
        if (k <= 2) belt += wk * halN(c, o, sBelt) * (k == 0 ? 1.f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f);
        if (k <= 1) riftBelt += wk * halN(c, o, sRiftBelt) * (k == 0 ? 1.f / 1.5f : .5f / 1.5f);
        if (k == 1) dip = wk * halN(c, o, sDip);
        if (k == 2) step = wk * halN(c, o, sStep);
        if (k == 2 || k == 3) rift += wk * halN(c, x, sRift) * (k == 2 ? 1.f / 1.4f : .4f / 1.4f);
        if (k == 4 || k == 5) branch += wk * halN(c, x, sBranch) * (k == 4 ? 1.f / 1.4f : .4f / 1.4f);
        if (k >= 3 && k <= 5) dome += wk * halN(c, x, sDome) * (k == 3 ? 1.f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f);
        if (k == 6 || k == 7) eroN += wk * halN(c, o, sErode) * (k == 6 ? 1.f / 1.5f : .5f / 1.5f);
        if (k >= 5 && k <= halLand) {
            // ridged multifractal (Musgrave): crests where the noise is 0, each octave weighted by the last one's crest
            float r = 1.f - 2.f * abs(halN(c, x, sRidge));
            r = r < 0.f ? 0.f : r;
            r = (.4f + (r * r - .4f) * wk) * ridgeW;
            ridge += ridgeA * r; ridgeN += ridgeA;
            ridgeW = 2.f * r > 1.f ? 1.f : 2.f * r; ridgeA *= .5f;
        }
        if (k >= 6) { detail += detailA * wk * halN(c, o, sDetail); detailA *= k + 1 >= halShortFrom ? halShortGain : halDetailGain; }
        if (k >= halHighFrom) {
            float nh = wk * halN(c, o, sHigh);
            high += highA * nh; plain += plainA * nh;
            highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
            plainA *= k + 1 >= halShortFrom ? halShortGain : halPlainGain;
        }
        f *= 2.03f;
    }
    float landKm;
    float km = halCompose(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, eroN, ridge / ridgeN, detail, high,
        plain, landKm);
    if (!erode) return km;
    return km + halEroDelta(W, lakes, anchored ? normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + dq) : q, dq, anchored,
        fp, landKm);
}

/// The anchored height (km, df64) at the direction whose offset from the anchor's is dq (df64): halHeightKmF line for
/// line, with every land octave's noise, the warp and the composition in df64 and the detail in float. The erosion's
/// gradient (grad): 0 as the footprint chooses, 1 in float, 2 in df64 (the probes' references).
__attribute__((noinline)) static float2 halHeightKmD(constant World& W, device const float* lakes, HalD3 dq, float fp,
        bool erode, int grad) {
    HAL_PRECISE
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sDip = halLayer(seed, halLDip), sStep = halLayer(seed, halLStep),
        sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch), sDome = halLayer(seed, halLDome),
        sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge), sDetail = halLayer(seed, halLDetail),
        sHigh = halLayer(seed, halLHighland);
    float f, wk;

    // the warp
    HalD3 wv = hd3(float3(0.f));
    float a = .015f / 1.5f;
    f = 1.f;
    for (int k = 0; k <= 2; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k >= 1) {
            int3 c = W.oct[k].cell.xyz;
            HalD3 o = halOctaveD(W, k, dq);
            float aw = a * wk;
            wv.x = dfAdd(wv.x, dfMulF(halND(c, o, sWarp), aw));
            wv.y = dfAdd(wv.y, dfMulF(halND(c, o, sWarp + 1), aw));
            wv.z = dfAdd(wv.z, dfMulF(halND(c, o, sWarp + 2), aw));
            a *= .5f;
        }
        f *= 2.03f;
    }

    // the octaves
    float2 prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, step = 0.f, dip = 0.f, eroN = 0.f;
    float2 ridge = 0.f, ridgeW = float2(1.f, 0.f);
    float ridgeA = 1.f, ridgeN = 0.f, detailA = .3f, detail = 0.f, highA = halHighAmp, plainA = halPlainAmp;
    float2 high = 0.f, plain = 0.f;
    float3 dqHi = hd3Hi(dq);
    f = 1.f;
    for (int k = 0; k < halOctaves; k++) {
        wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        if (k > halLand && wk <= 0.f) break;
        int3 c = W.oct[k].cell.xyz;
        if (k <= halLand) {
            HalD3 o = halOctaveD(W, k, dq);
            HalD3 x = k >= 2 ? hd3Add(o, halTurnedD(k, wv)) : o;                      // the warped coordinate
            if (k <= 3) prov = dfAdd(prov, dfMulF(dfMulF(halND(c, o, sProv), wk), k == 0 ? 1.f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f));
            if (k <= 2) belt = dfAdd(belt, dfMulF(dfMulF(halND(c, o, sBelt), wk), k == 0 ? 1.f / 1.75f : k == 1 ? .5f / 1.75f : .25f / 1.75f));
            if (k <= 1) riftBelt = dfAdd(riftBelt, dfMulF(dfMulF(halND(c, o, sRiftBelt), wk), k == 0 ? 1.f / 1.5f : .5f / 1.5f));
            if (k == 1) dip = dfMulF(halND(c, o, sDip), wk);
            if (k == 2) step = dfMulF(halND(c, o, sStep), wk);
            if (k == 2 || k == 3) rift = dfAdd(rift, dfMulF(dfMulF(halND(c, x, sRift), wk), k == 2 ? 1.f / 1.4f : .4f / 1.4f));
            if (k == 4 || k == 5) branch = dfAdd(branch, dfMulF(dfMulF(halND(c, x, sBranch), wk), k == 4 ? 1.f / 1.4f : .4f / 1.4f));
            if (k >= 3 && k <= 5) dome = dfAdd(dome, dfMulF(dfMulF(halND(c, x, sDome), wk), k == 3 ? 1.f / 1.75f : k == 4 ? .5f / 1.75f : .25f / 1.75f));
            if (k == 6 || k == 7) eroN = dfAdd(eroN, dfMulF(dfMulF(halND(c, o, sErode), wk), k == 6 ? 1.f / 1.5f : .5f / 1.5f));
            if (k >= 5) {
                float2 r = dfSub(float2(1.f, 0.f), dfMulF(dfAbs(halND(c, x, sRidge)), 2.f));
                r = dfLess(r, float2(0.f)) ? float2(0.f) : r;
                r = dfMul(dfAddF(dfMulF(dfAddF(dfMul(r, r), -.4f), wk), .4f), ridgeW);
                ridge = dfAdd(ridge, dfMulF(r, ridgeA)); ridgeN += ridgeA;
                float2 r2 = dfMulF(r, 2.f);
                ridgeW = dfLess(float2(1.f, 0.f), r2) ? float2(1.f, 0.f) : r2; ridgeA *= .5f;
            }
            if (k >= 6) { detail += detailA * wk * halN(c, hd3Hi(o), sDetail); detailA *= k + 1 >= halShortFrom ? halShortGain : halDetailGain; }
            // the highland roughness's land octaves in df64: at 4 km of amplitude a float octave would cost a millimetre
            if (k >= halHighFrom) {
                float2 nh = dfMulF(halND(c, o, sHigh), wk);
                high = dfAdd(high, dfMulF(nh, highA)); plain = dfAdd(plain, dfMulF(nh, plainA));
                highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
                plainA *= k + 1 >= halShortFrom ? halShortGain : halPlainGain;
            }
        } else {
            float3 of = W.oct[k].frac.xyz + halTurned(k, dqHi);
            detail += detailA * wk * halN(c, of, sDetail); detailA *= k + 1 >= halShortFrom ? halShortGain : halDetailGain;
            float nh = wk * halN(c, of, sHigh);
            high = dfAddF(high, highA * nh); plain = dfAddF(plain, plainA * nh);
            highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
            plainA *= k + 1 >= halShortFrom ? halShortGain : halPlainGain;
        }
        f *= 2.03f;
    }
    float landKm;
    float2 km = halComposeD(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, eroN,
        dfDiv(ridge, float2(ridgeN, 0.f)), detail, high, plain, landKm);
    if (!erode) return km;
    // the delta itself in float, as the detail is — it is a change of height, not a position — but read off a gradient
    // taken in df64 (halEroDeltaD)
    if (grad == 2 || (grad == 0 && fp < halPreciseGradFp)) return dfAddF(km, halEroDeltaD(W, lakes, dq, fp, landKm, false));
    // from halPreciseGradFp up (Ruling CQ): the gradient pass with its fine octaves (6 on) and the highland layer in df64,
    // the coarse ones in float, the composition in df64 (halNGM) — the float pass's error had grown past the bound once
    // the highland layer and octaves 6–8 entered the gradient's field (Ruling CC)
    if (grad == 0 || grad == 3) return dfAddF(km, halEroDeltaD(W, lakes, dq, fp, landKm, true));
    // grad 1: the float gradient at the float direction, as halHeightKmF takes it anchored (a reference for the tests)
    return dfAddF(km, halEroDelta(W, lakes, normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + hd3Hi(dq)), hd3Hi(dq), true,
        fp, landKm));
}

// ── the anchor frame, the clearance and the march ──

/// Anchored, point p (relative to the anchor a, df64) → its altitude (planet radii) and dq, its direction less the
/// anchor's, both df64 and both precise near the anchor (a and anchor.w = |a|² − 1 are exact floats):
/// r² − 1 = anchor.w + 2a·p + p·p, altitude = (r² − 1)/(r + 1), dq = p/r − a·(2a·p + p·p)/((r + |a|)·r·|a|).
static float2 halAnchorFrameD(constant World& W, HalD3 p, thread HalD3& dq) {
    HAL_PRECISE
    float3 a = W.anchor.xyz;
    float2 ap = dfAdd(dfAdd(dfMulF(p.x, a.x), dfMulF(p.y, a.y)), dfMulF(p.z, a.z));
    float2 pp = dfAdd(dfAdd(dfMul(p.x, p.x), dfMul(p.y, p.y)), dfMul(p.z, p.z));
    float2 ap2 = dfAdd(dfMulF(ap, 2.f), pp);
    float2 r2m1 = dfAddF(ap2, W.anchor.w);
    float2 r = dfSqrt(dfAddF(r2m1, 1.f)), la = dfSqrt(dfTwoSum(1.f, W.anchor.w));
    float2 ir = dfDiv(float2(1.f, 0.f), r);
    float2 s = dfDiv(ap2, dfMul(dfMul(dfAdd(r, la), r), la));
    dq = HalD3{dfSub(dfMul(p.x, ir), dfMulF(s, a.x)), dfSub(dfMul(p.y, ir), dfMulF(s, a.y)), dfSub(dfMul(p.z, ir), dfMulF(s, a.z))};
    return dfDiv(r2m1, dfAddF(r, 1.f));
}

/// The terrain's shell (planet radii): (its floor, 1 km under the deepest rift; its top, 1 km over the highest peak), as
/// HalogenTerrain.Shell.
static float2 halShell(constant World& W) {
    float R = W.phys[0].x;
    return float2(1.f + (-W.phys[2].y - 1.f) / R, 1.f + (W.phys[2].x + 1.f) / R);
}

/// Whether an anchored height at footprint fp runs in df64.
static bool halPrecise(bool anchored, float fp) { return anchored && fp < halPreciseFp; }

/// The height (km, df64) at dq, a unit direction or (anchored) the direction's offset from the anchor's: in df64 where
/// halPrecise, else in float.
static float2 halHeightAt(constant World& W, device const float* lakes, HalD3 dq, bool anchored, float fp) {
    HAL_PRECISE
    if (halPrecise(anchored, fp)) return halHeightKmD(W, lakes, dq, fp, true, 0);
    float3 q = hd3Hi(dq);
    return float2(halHeightKmF(W, lakes, q, q, anchored, fp, true), 0.f);
}

/// halClear's anchored part: the point o + d·t formed and its clearance taken in df64.
static float halClearAnchored(constant World& W, device const float* lakes, float3 o, float3 d, float t, float fp) {
    HAL_PRECISE
    HalD3 p = HalD3{dfAddF(dfTwoProd(d.x, t), o.x), dfAddF(dfTwoProd(d.y, t), o.y), dfAddF(dfTwoProd(d.z, t), o.z)};
    HalD3 dq;
    float2 alt = halAnchorFrameD(W, p, dq);
    float2 g = dfSub(alt, dfDiv(halHeightAt(W, lakes, dq, true, fp), float2(W.phys[0].x, 0.f)));
    return g.x + g.y;
}

/// The clearance over the terrain (altitude less height, planet radii) of the ray's point o + d·t (anchored, o is
/// relative to the anchor and the point is formed in df64), the detail faded at footprint fp.
static float halClear(constant World& W, device const float* lakes, float3 o, float3 d, float t, bool anchored, float fp) {
    float R = W.phys[0].x;
    if (!anchored) {
        float3 p = o + d * t;
        float r = length(p);
        return r - 1.f - halHeightKmF(W, lakes, p / r, p / r, false, fp, true) / R;
    }
    return halClearAnchored(W, lakes, o, d, t, fp);
}

/// March the ray o + d·t (planet radii; anchored, o is relative to the anchor) over [t0, t1] to the terrain: steps of
/// clearance/L, at least half the pixel footprint pix·t, up to halMaxStepsFor(pix); the first step that ends under the terrain
/// bisected 8 times, then a secant. Each sample's detail is faded at its own footprint. Returns whether it hit; t is the
/// hit (or t1).
/// <para>A step of half a pixel can pass over a crest thinner than itself, the ray in the ground only between two samples
/// that are both above it, and come down on whatever lies behind (Ruling BX: no missed or misplaced hit). So after each step
/// the march fits the parabola through its last three clearances; where that parabola has its lowest point between them
/// and the point is under the ground, the march looks there too, and if the ground is there it is bisected from the sample
/// before it. A grazed crest is near enough quadratic over three samples that the parabola finds it; elsewhere the
/// parabola stays over the ground and the look costs nothing.</para>
static bool halMarchN(constant World& W, device const float* lakes, float3 o, float3 d, float t0, float t1, bool anchored,
        float pix, thread float& t, thread int& steps) {
    float ta = t0, ga = halClear(W, lakes, o, d, ta, anchored, pix * ta);
    steps = 0;
    if (ga <= 0.f) { t = ta; return true; }
    int cap = halMaxStepsFor(pix);
    float tp = ta, gp = ga;                 // the sample before ta (none yet while tp == ta)
    while (ta < t1 && steps < cap) {
        float tb = min(ta + max(ga / halSlopeBound, pix * ta * .5f), t1);
        float gb = halClear(W, lakes, o, d, tb, anchored, pix * tb);
        steps++;
        if (gb > 0.f && tp < ta) {
            // the parabola through (tp, gp), (ta, ga), (tb, gb): gp + (t − tp)(s1 + c(t − ta)), lowest at tv when c > 0
            float s1 = (ga - gp) / (ta - tp), c = ((gb - ga) / (tb - ta) - s1) / (tb - tp);
            if (c > 0.f) {
                float tv = .5f * (tp + ta) - .5f * s1 / c;
                if (tv > tp && tv < tb && gp + (tv - tp) * (s1 + c * (tv - ta)) <= 0.f) {
                    float gv = halClear(W, lakes, o, d, tv, anchored, pix * tv);
                    steps++;
                    if (gv <= 0.f) {
                        if (tv < ta) { ta = tp; ga = gp; }
                        tb = tv; gb = gv;
                    }
                }
            }
        }
        if (gb <= 0.f) {
            for (int i = 0; i < 8; i++) {
                float tm = .5f * (ta + tb), gm = halClear(W, lakes, o, d, tm, anchored, pix * tm);
                if (gm > 0.f) { ta = tm; ga = gm; } else { tb = tm; gb = gm; }
            }
            t = ta + (tb - ta) * ga / (ga - gb);
            return true;
        }
        tp = ta; gp = ga; ta = tb; ga = gb;
    }
    t = t1;
    return false;
}

static bool halMarch(constant World& W, device const float* lakes, float3 o, float3 d, float t0, float t1, bool anchored,
        float pix, thread float& t) {
    int steps;
    return halMarchN(W, lakes, o, d, t0, t1, anchored, pix, t, steps);
}

/// The terrain's outward normal at p (on it; anchored, relative to the anchor) and the curvature of its height there,
/// from the height's central differences a footprint apart — at least 1 mm where the height is df64, 10 cm where it is
/// anchored float, 10 m unanchored. Central, not one-sided: the twin's normal is the central difference, so this is the
/// same definition on both sides, and a one-sided slope is out by half the second derivative times the step, which on the
/// finest strata band was most of the degree the parity test allows.
/// The curvature is the Laplacian over the same stencil, scaled by the footprint (so it is dimensionless and about the
/// same size at every scale, and a material mask reads alike from orbit and from the ground): under 0 in a hollow, over 0
/// on an edge.
static float3 halNormalCurv(constant World& W, device const float* lakes, float3 p, bool anchored, float fp, thread float& curv,
    thread HalD3& dq, thread float3& qOut, thread float& hKm) {
    HAL_PRECISE
    float R = W.phys[0].x;
    float3 q;
    if (anchored) { halAnchorFrameD(W, hd3(p), dq); q = normalize(W.anchor.xyz + p); }
    else { q = normalize(p); dq = hd3(q); }
    qOut = q;
    float3 e1 = normalize(cross(q, abs(q.x) < .9f ? float3(1, 0, 0) : float3(0, 1, 0))), e2 = cross(q, e1);
    float eps = max(fp, halPrecise(anchored, fp) ? 3e-10f : anchored ? 3e-8f : 3e-6f);
    float2 h0 = halHeightAt(W, lakes, dq, anchored, fp);
    float2 p1 = halHeightAt(W, lakes, hd3Add(dq, hd3(e1 * eps)), anchored, fp);
    float2 m1 = halHeightAt(W, lakes, hd3Add(dq, hd3(e1 * -eps)), anchored, fp);
    float2 p2 = halHeightAt(W, lakes, hd3Add(dq, hd3(e2 * eps)), anchored, fp);
    float2 m2 = halHeightAt(W, lakes, hd3Add(dq, hd3(e2 * -eps)), anchored, fp);
    float2 d1 = dfSub(p1, m1), d2 = dfSub(p2, m2);
    curv = (dfSub(dfAdd(p1, m1), dfMulF(h0, 2.f)).x + dfSub(dfAdd(p2, m2), dfMulF(h0, 2.f)).x) / (R * eps);
    hKm = h0.x + h0.y;
    float r = 1.f + h0.x / R;
    return normalize(r * q - (d1.x + d1.y) / (2.f * R * eps) * e1 - (d2.x + d2.y) / (2.f * R * eps) * e2);
}

static float3 halNormal(constant World& W, device const float* lakes, float3 p, bool anchored, float fp) {
    float curv, hKm; HalD3 dq; float3 q;
    return halNormalCurv(W, lakes, p, anchored, fp, curv, dq, q, hKm);
}

/// The strata's bands at a point: the band's thickness sigma (km) and its dip phi (km) — the two layers of the height's
/// own strata, so a colour band falls on the relief band the displacement raised. Two noises, not the height's twenty-two.
static void halStrataBands(constant World& W, HalD3 dq, bool anchored, float fp, thread float& sigma, thread float& phi) {
    int seed = int(floor(W.phys[3].x + .5f));
    float3 v = hd3Hi(dq);
    float f1 = 2.03f, f2 = 2.03f * 2.03f;
    float w1 = clamp(2.f - f1 * fp * 2.5f, 0.f, 1.f), w2 = clamp(2.f - f2 * fp * 2.5f, 0.f, 1.f);
    int3 c1 = anchored ? W.oct[1].cell.xyz : int3(0), c2 = anchored ? W.oct[2].cell.xyz : int3(0);
    float3 y1 = halTurned(1, v), y2 = halTurned(2, v);
    float3 o1 = anchored ? W.oct[1].frac.xyz + y1 : y1, o2 = anchored ? W.oct[2].frac.xyz + y2 : y2;
    float dip = w1 * halN(c1, o1, halLayer(seed, halLDip)), st = w2 * halN(c2, o2, halLayer(seed, halLStep));
    sigma = halStrataKm * (1.f + smoothstep(-.25f, .25f, st));
    phi = halStrataDip * dip;
}

// ── the terrain's own light paths (Task 7): its soft shadow from the star, its horizon (ambient occlusion) and the
// walls the horizon finds, which fill the shade with one bounce. Ruling AK: these rays measure small offsets from an
// already-resolved hit, so they run in camera-relative float and never on the df64 path; every height they read is at a
// footprint of at least halPreciseFp, which is what keeps halHeightAt's gate from sending them to df64.

/// The float anchor frame (Ruling AK): for a point p in the march's own frame (anchored, relative to the anchor; else
/// about the planet's centre), its altitude (planet radii), its unit direction q, and the direction's offset from the
/// anchor's, dq, as halHeightKmF reads it. halAnchorFrameD's arithmetic, in float: the offsets are small, so float
/// carries them to a fraction of a millimetre at planet scale, and only the anchor's own size is a large number.
static float halAltF(constant World& W, float3 p, bool anchored, thread float3& q, thread float3& dq) {
    if (!anchored) { float r = length(p); q = p / r; dq = q; return r - 1.f; }
    float3 a = W.anchor.xyz;
    float la = sqrt(1.f + W.anchor.w);
    float ap2 = 2.f * dot(p, a) + dot(p, p);
    float r2m1 = ap2 + W.anchor.w;
    float r = sqrt(r2m1 + 1.f);
    dq = p / r - a * (ap2 / ((r + la) * r * la));
    q = normalize(a + p);
    return r2m1 / (r + 1.f);
}

/// The clearance (planet radii) of a point p in the march's frame over the terrain, in float at footprint fp.
static float halClearF(constant World& W, device const float* lakes, float3 p, bool anchored, float fp) {
    float3 q, dq;
    float alt = halAltF(W, p, anchored, q, dq);
    return alt - halHeightKmF(W, lakes, anchored ? dq : q, dq, anchored, max(fp, halPreciseFp), true) / W.phys[0].x;
}

/// The fraction of a disk of unit radius on the far side of a chord x radii from its centre (1 for x ≥ 1, 0 for x ≤ −1):
/// how much of the star an edge at signed angular clearance x·ang leaves in view.
static float halDiskSegment(float x) {
    x = clamp(x, -1.f, 1.f);
    return .5f + (x * sqrt(max(1.f - x * x, 0.f)) + asin(x)) / M_PI_F;
}

constant int halShadowSteps = 40;        // the shadow ray's samples, geometrically spaced from the hit to the shell's top
constant float halShadowStart = 2e-6f;   // its first step, at least (planet radii: 6.8 m at 3390 km)
constant int halShadowRefine = 6;        // golden-section steps about the binding sample (halSoftShadow)

/// The star's visible fraction at a terrain point p (march frame) whose normal is N and direction q: one ray toward the
/// star l through the terrain's shell, its samples geometrically spaced from a few footprints out to where it leaves
/// the shell, each sample's height faded at half the star's disc at that distance — what is smaller than the penumbra
/// cannot show in it. At each, the terrain's angular clearance under the ray is the vertical clearance times the cosine
/// of the star's elevation over the distance; the smallest over the ray, against the disc's angular radius ang, is the
/// edge the disc is cut by (halDiskSegment). So the penumbra is as wide as the disc subtends from the occluder, and grows
/// linearly with its distance. occ is the distance (planet radii) to the sample that binds.
static float halSoftShadow(constant World& W, device const float* lakes, float3 p, bool anchored, float3 q, float3 N, float3 l,
        float ang, float fp, thread float& occ) {
    occ = 0.f;
    float mu = dot(q, l);
    if (dot(N, l) <= 0.f) return 0.f;                                   // the slope faces away: its own shadow
    float2 sh = halShell(W);
    float3 pc = anchored ? W.anchor.xyz + p : p;                         // only for the ray's length: float is plenty
    float b = dot(pc, l), c = dot(pc, pc) - sh.y * sh.y;
    float tmax = -b + sqrt(max(b * b - c, 0.f));
    float cosE = sqrt(max(1.f - mu * mu, 1e-6f));
    float t0 = max(halShadowStart, 4.f * fp);
    if (tmax <= t0) return 1.f;
    float3 o = p + N * max(fp, 3e-7f);
    // The point lies on the terrain at the camera's footprint, the ray's first samples see it at theirs (never under
    // halPreciseFp): where the coarser surface stands over the finer one by a metre, a low star's ray starts inside it,
    // and the point shadows itself in runs along the screen's rows. Lift the start onto the surface the samples see.
    float3 qo; float3 dqo;
    float cl0 = halAltF(W, o, anchored, qo, dqo)
        - halHeightKmF(W, lakes, anchored ? dqo : qo, dqo, anchored, max(max(fp, .5f * max(ang, 1e-5f) * t0), halPreciseFp), true) / W.phys[0].x;
    if (cl0 < 0.f) o += qo * -cl0;
    float g = pow(tmax / t0, 1.f / float(halShadowSteps - 1));
    float t = t0, amin = 1e30f;
    float sAng = max(ang, 1e-5f);
    for (int k = 0; k < halShadowSteps; k++) {
        float cl = halClearF(W, lakes, o + l * t, anchored, max(fp, .5f * sAng * t));
        float a = cl * cosE / t;
        if (a < amin) { amin = a; occ = t; }
        t *= g;
    }
    // The samples are a quarter of their distance apart far out, so the crest that binds can lie between two of them:
    // a golden-section search for the smallest angular clearance between the binding sample's neighbours. Without it
    // the edge jumps as the crest passes from one sample to the next, and the penumbra's width follows the sampling
    // instead of the disc.
    // Every thread runs it, needed or not: a branch around these calls (noinline, in divergent control flow) came
    // back from the GPU with whole SIMD groups' results wrong, at random — 32-pixel dashes of false shadow.
    {
        float lo = max(occ / g, t0), hi = min(occ * g, tmax);
        const float gr = .381966f;
        float c1 = lo + gr * (hi - lo), c2 = hi - gr * (hi - lo);
        float a1 = halClearF(W, lakes, o + l * c1, anchored, max(fp, .5f * sAng * c1)) * cosE / c1;
        float a2 = halClearF(W, lakes, o + l * c2, anchored, max(fp, .5f * sAng * c2)) * cosE / c2;
        for (int k = 0; k < halShadowRefine; k++) {
            bool left = a1 < a2;                                        // the minimum lies in [lo, c2]
            float nlo = left ? lo : c1, nhi = left ? c2 : hi;
            float c = left ? nlo + gr * (nhi - nlo) : nhi - gr * (nhi - nlo);
            float a = halClearF(W, lakes, o + l * c, anchored, max(fp, .5f * sAng * c)) * cosE / c;   // one call, unbranched
            lo = nlo; hi = nhi;
            if (left) { c2 = c1; a2 = a1; c1 = c; a1 = a; } else { c1 = c2; a1 = a2; c2 = c; a2 = a; }
        }
        if (a1 < amin) { amin = a1; occ = c1; }
        if (a2 < amin) { amin = a2; occ = c2; }
    }
    return halDiskSegment(amin / sAng);
}

/// Probe only — the minimal repro of Task 7's dashes (fix round 1, I2; for the root cause and an Apple Feedback report).
/// halSoftShadow's refine as it first shipped: behind a data-dependent branch (only where the binding sample is within
/// the disc and past the first), each step an if/else with its own call to the noinline height in each arm; with
/// earlyExit, also its exit from the sampling loop once the ray is under the terrain. Otherwise the shipped function's
/// samples and arithmetic, so where `refined` (and not exited) the two must give the same bits. In the frame's kernel
/// the early exit alone, with the refine unbranched, made Task 5's pose differ between renders (18184 bytes at
/// 960×540); with the gated if/else as well, 67548. In this probe's small kernel neither has misbehaved yet.
static float halSoftShadowBranchedRepro(constant World& W, device const float* lakes, float3 p, bool anchored, float3 q, float3 N,
        float3 l, float ang, float fp, bool earlyExit, thread float& occ, thread bool& refined) {
    refined = false;
    occ = 0.f;
    float mu = dot(q, l);
    if (dot(N, l) <= 0.f) return 0.f;
    float2 sh = halShell(W);
    float3 pc = anchored ? W.anchor.xyz + p : p;
    float b = dot(pc, l), c = dot(pc, pc) - sh.y * sh.y;
    float tmax = -b + sqrt(max(b * b - c, 0.f));
    float cosE = sqrt(max(1.f - mu * mu, 1e-6f));
    float t0 = max(halShadowStart, 4.f * fp);
    if (tmax <= t0) return 1.f;
    float3 o = p + N * max(fp, 3e-7f);
    float3 qo; float3 dqo;
    float cl0 = halAltF(W, o, anchored, qo, dqo)
        - halHeightKmF(W, lakes, anchored ? dqo : qo, dqo, anchored, max(max(fp, .5f * max(ang, 1e-5f) * t0), halPreciseFp), true) / W.phys[0].x;
    if (cl0 < 0.f) o += qo * -cl0;
    float g = pow(tmax / t0, 1.f / float(halShadowSteps - 1));
    float t = t0, amin = 1e30f;
    float sAng = max(ang, 1e-5f);
    for (int k = 0; k < halShadowSteps; k++) {
        float cl = halClearF(W, lakes, o + l * t, anchored, max(fp, .5f * sAng * t));
        float a = cl * cosE / t;
        if (a < amin) { amin = a; occ = t; }
        if (earlyExit && amin < -sAng) return 0.f;                      // the first version's exit, under the terrain
        t *= g;
    }
    if (amin < sAng && occ > t0) {
        refined = true;
        float lo = max(occ / g, t0), hi = min(occ * g, tmax);
        const float gr = .381966f;
        float c1 = lo + gr * (hi - lo), c2 = hi - gr * (hi - lo);
        float a1 = halClearF(W, lakes, o + l * c1, anchored, max(fp, .5f * sAng * c1)) * cosE / c1;
        float a2 = halClearF(W, lakes, o + l * c2, anchored, max(fp, .5f * sAng * c2)) * cosE / c2;
        for (int k = 0; k < halShadowRefine; k++) {
            if (a1 < a2) { hi = c2; c2 = c1; a2 = a1; c1 = lo + gr * (hi - lo); a1 = halClearF(W, lakes, o + l * c1, anchored, max(fp, .5f * sAng * c1)) * cosE / c1; }
            else { lo = c1; c1 = c2; a1 = a2; c2 = hi - gr * (hi - lo); a2 = halClearF(W, lakes, o + l * c2, anchored, max(fp, .5f * sAng * c2)) * cosE / c2; }
        }
        if (a1 < amin) { amin = a1; occ = c1; }
        if (a2 < amin) { amin = a2; occ = c2; }
    }
    return halDiskSegment(amin / sAng);
}

/// ∫ (a cosθ + b sinθ) cosθ dθ from 0 to θ: one horizon slice's cosine-weighted measure (halHorizon).
static float halSliceF(float a, float b, float th) { float s = sin(th); return a * (.5f * th + .25f * sin(2.f * th)) + b * .5f * s * s; }

constant int halAoDirs = 8;              // the horizon's azimuths
constant int halAoSteps = 8;             // its samples along each, geometrically spaced
constant float halAoNear = .03f;         // the first sample (km) ...
constant float halAoGrow = 3.f;          // ... each the last times this: out to 0.03·3⁷ = 66 km

/// The horizon at a terrain point p (march frame; q its direction, N its normal, hKm its height): ambient occlusion by
/// the horizon's elevation along halAoDirs azimuths (each the steepest of halAoSteps samples out to 66 km, heights
/// faded at a quarter of their distance — the horizon is a low-frequency thing), integrated over the hemisphere about
/// N cosine-weighted and slice by slice in closed form, as horizon-based AO is (GTAO). Out:
/// · V, the sky's share: the cosine-weighted fraction of N's hemisphere above both the terrain's horizon and the local
///   horizontal (under it lies the ground, not the sky);
/// · blocked, the rest of N's hemisphere: the terrain over the horizontal plus the ground under it (V + blocked = 1);
/// · lit, the share of it that is a sunlit surface, each blocking wall weighted by its own cosine to the star l: the
///   wall's normal is taken from the slope between the horizon's sample and the one before it in that slice, and the
///   ground under the horizontal is level ground under the same star. That is the report's one-bounce fill: the same
///   directions that give V give 1 − V, and what is there is the rock, lit;
/// · fb, the sky's visible share by elevation, in the four bands of μ = sinθ that halSkyBands bounds: each band's
///   cosine-weighted visible measure over a level surface's open sky in that band. A level, open surface has 1 in every
///   band; the sky is not isotropic (it brightens toward the horizon, where a path through the air is long), so which
///   elevations a slope sees matters as much as how much sky it sees, and halSkyLight weights each band by its own light.
/// With march false no terrain is sampled: the horizon is the horizontal, and only the slope's own tilt hides the sky.
constant float halSkyBands[5] = { 0.f, .1f, .3f, .6f, 1.f };
static void halHorizon(constant World& W, device const float* lakes, float3 p, bool anchored, float3 q, float3 N, float hKm,
        float3 l, float fp, bool march, thread float& V, thread float& blocked, thread float& lit, thread float4& fb) {
    float R = W.phys[0].x;
    float3 e1 = normalize(cross(q, abs(q.x) < .9f ? float3(1, 0, 0) : float3(0, 1, 0))), e2 = cross(q, e1);
    float muL = dot(q, l);
    V = 0.f; blocked = 0.f; lit = 0.f; fb = 0.f;
    float dphi = 2.f * M_PI_F / float(halAoDirs);
    for (int k = 0; k < halAoDirs; k++) {
        float phi = (float(k) + .5f) * dphi;
        float3 t = e1 * cos(phi) + e2 * sin(phi);
        // the horizon along t: the steepest elevation, and the slope of the ground where it was found
        float hz = -1.f, yPrev = 0.f, rPrev = 0.f, wallSlope = 0.f;
        float r = halAoNear;
        for (int i = 0; i < (march ? halAoSteps : 0); i++) {
            float3 pi = p + t * (r / R);
            float y = -halClearF(W, lakes, pi, anchored, max(fp, .25f * r / R)) * R;   // the ground over p's tangent plane, km
            float e = atan2(y, r);
            if (e > hz) { hz = e; wallSlope = (y - yPrev) / max(r - rPrev, 1e-6f); }
            yPrev = y; rPrev = r; r *= halAoGrow;
        }
        // the slice: ω(θ) = cosθ t + sinθ q, dω = cosθ dθ dφ, N·ω = a cosθ + b sinθ. N's own horizon in it is θN; the sky is
        // over max(hz, 0, θN), the terrain between max(θN, 0) and max(hz, θN), the ground under the horizontal between θN
        // and 0. ∫(a cosθ + b sinθ) cosθ dθ = a(θ/2 + sin 2θ/4) + b sin²θ/2.
        float a = dot(N, t), b = dot(N, q);
        float thN = atan2(-a, b);                                       // N·ω = 0 there (in (−π/2, π/2) for b > 0)
        float top = .5f * M_PI_F;
        float lo = max(thN, -top);
        float skyFrom = max(max(hz, 0.f), lo);
        float wallFrom = max(lo, 0.f), wallTo = max(hz, wallFrom);
        float sky = halSliceF(a, b, top) - halSliceF(a, b, skyFrom);
        float wall = halSliceF(a, b, wallTo) - halSliceF(a, b, wallFrom);
        float ground = lo < 0.f ? halSliceF(a, b, 0.f) - halSliceF(a, b, lo) : 0.f;
        V += sky; blocked += wall + ground;
        for (int j = 0; j < 4; j++) {
            float b0 = asin(halSkyBands[j]), b1 = asin(halSkyBands[j + 1]);
            fb[j] += halSliceF(a, b, max(b1, skyFrom)) - halSliceF(a, b, max(b0, skyFrom));
        }
        // the wall's normal in this slice: up, leaning back toward p by its slope; level ground under the star
        float3 nw = normalize(q - t * wallSlope);
        lit += wall * max(dot(nw, l), 0.f) + ground * max(muL, 0.f);
    }
    V *= dphi / M_PI_F; blocked *= dphi / M_PI_F; lit *= dphi / M_PI_F;
    // over a level surface's measure in each band, π(μ₁² − μ₀²) — so 1 in every band for level open ground
    for (int j = 0; j < 4; j++) fb[j] *= dphi / (M_PI_F * (halSkyBands[j + 1] * halSkyBands[j + 1] - halSkyBands[j] * halSkyBands[j]));
}

// the noise basis's RMS slope across the ground per unit amplitude per lattice cell: RMS |∇N| 0.8623 times √(2/3) for
// the tangential part (HalogenTerrain.NoiseSlopeRms, Ruling CR)
constant float halNoiseSlopeRms = .7040f;

/// The slope the octaves the footprint has faded out would have carried, root mean square. Folded into the shading's
/// roughness, so relief that is too fine to draw is still seen as roughness instead of turning glassy — and so nothing
/// shimmers at the footprint where it fades. Every layer that runs through the dropped octaves is in it (Ruling CM): the
/// detail, and the highland and plains roughness weighted by the province height at q (one noise, so their amplitudes
/// add; the detail's is its own, so its slope adds in quadrature, as the octaves' do). Each octave's RMS slope is its
/// amplitude over its cell times the basis's halNoiseSlopeRms (Ruling CR). The detail's multiplier and the province
/// roughness's (1 − m)(1 − c) take their values off the massifs and canyons, .6 and 1: the shading does not recompute
/// the masks.
/// HalogenTerrain.DroppedSlope.
static float halDroppedSlope(constant World& W, float3 q, float fp) {
    int seed = int(floor(W.phys[3].x + .5f));
    uint sProv = halLayer(seed, halLProv);
    float prov = 0.f, f = 1.f;
    for (int k = 0; k <= 3; k++) {
        float wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        prov += wk * halN(int3(0), halTurned(k, q), sProv) * (k == 0 ? 1.f / 1.875f : k == 1 ? .5f / 1.875f : k == 2 ? .25f / 1.875f : .125f / 1.875f);
        f *= 2.03f;
    }
    float pv = prov / .15f;
    float hw = smoothstep(halHighLo, halHighHi, 1.f + 3.f * pv / sqrt(1.f + pv * pv));
    float R = W.phys[0].x, a = .3f, highA = halHighAmp, plainA = halPlainAmp, s2 = 0.f;
    f = 1.f;
    for (int k = 0; k < halOctaves; k++) {
        float wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        float drop = (1.f - wk) * f / R * halNoiseSlopeRms;   // per km of amplitude, the octave's faded RMS slope
        if (k >= 6) {
            s2 += drop * drop * (.6f * a) * (.6f * a);
            a *= k + 1 >= halShortFrom ? halShortGain : halDetailGain;
        }
        if (k >= halHighFrom) {
            float ap = hw * highA + (1.f - hw) * plainA;
            s2 += drop * drop * ap * ap;
            highA *= k + 1 >= halShortFrom ? halShortGain : halHighGain;
            plainA *= k + 1 >= halShortFrom ? halShortGain : halPlainGain;
        }
        f *= 2.03f;
    }
    return sqrt(s2);
}

/// A world's lake map at the unit direction q: the surface of the chlorine standing there (km above the datum), or
/// The chlorine's surface at a direction: the level of the pool standing there, halNoLake where none stands and where
/// the world carries no map. Ground is wet where this is above it, which is the test the march makes.
/// <para>The four cells round the direction are gathered and the weights renormalised over the ones that hold a pool,
/// so the shore is a contour of the ground and not a staircase of the map's 5.92 km cells: every wet cell of one basin
/// holds that basin's one level, so the weighted mean of any subset of them is that level exactly, and it carries
/// unchanged into the dry cells beside them — out to the next cell centre, which is as far as the shore can be.</para>
/// <para>The map is a longitude–latitude grid in object space, rows from the south pole up, z the pole axis, as
/// groundAlbedo's q.z, cell centres at i + .5 and j + .5; lake is (offset into lakes, width, height, 0).</para>
/// Frozen or liquid at a pool's surface: Cl₂ freezes where T(level) < 172.17 K, which on a world with one lapse rate is
/// the altitude of that isotherm — HalogenAir's frost line, computed once per world into phys[1].w (+inf where the whole
/// column is warm enough). Both the shader's ground and the lake probe decide through this, so a test of one is a test
/// of the other.
static bool halFrozen(constant World& W, float levelKm) { return levelKm > W.phys[1].w; }

constant float halNoLake = -1e30f;     // HalogenLakes.NoLake: a sentinel, not a NaN — the kernel has fast math (Ruling B)
static float halLevelAt(constant World& W, device const float* lakes, float3 q) {
    int wid = W.lake.y, hgt = W.lake.z;
    if (wid <= 0 || hgt <= 0) return halNoLake;
    float lat = asin(clamp(q.z, -1.f, 1.f)), lon = atan2(q.y, q.x);
    if (lon < 0.f) lon += 2.f * M_PI_F;
    float x = lon * (float(wid) / (2.f * M_PI_F)) - .5f, y = (lat + M_PI_F * .5f) * (float(hgt) / M_PI_F) - .5f;
    float xf = floor(x), yf = floor(y), fx = x - xf, fy = y - yf;
    int i0 = ((int(xf) % wid) + wid) % wid, i1 = (i0 + 1) % wid;        // longitude wraps
    int j0 = clamp(int(yf), 0, hgt - 1), j1 = clamp(int(yf) + 1, 0, hgt - 1);
    device const float* L = lakes + W.lake.x;
    float v[4] = { L[j0 * wid + i0], L[j0 * wid + i1], L[j1 * wid + i0], L[j1 * wid + i1] };
    float w[4] = { (1.f - fx) * (1.f - fy), fx * (1.f - fy), (1.f - fx) * fy, fx * fy };
    float sum = 0.f, wsum = 0.f;
    for (int k = 0; k < 4; k++)
        if (v[k] > halNoLake * .5f) { sum += w[k] * v[k]; wsum += w[k]; }
    return wsum > 0.f ? sum / wsum : halNoLake;
}

// ── the air: the Cl₂ profile, its column to space, and what a column lets through (HalogenAir.cs and Halogen.jl are the
// twins, in double) ─────────────────────────────────────────────────────────────────────────────────────────────────
//
// Units here are the tables': a Cl₂ column N is in 10²⁰ cm⁻² and a k-term's k in 10⁻²⁰ cm², so τ = k·N; a density is
// the column the gas would make over one planet radius, which is what phys[3].w carries for the datum, so a column is
// the density integrated along the path in planet radii and divided by the radius in km when the integral is in km.
//
// The Rayleigh extinction does not appear per channel anywhere below. It rides on the k-terms as τR, the depth at
// 550 nm (Ruling K): every term carries r_j, its g-interval's mean of (550/λ)⁴, and transmits exp(−k_j N − r_j τR).
// Applying it per RGB to a signed out-of-gamut colour lifts Z and cost 0.0176 in x at the horizon.

constant float halCl2TripleT = 172.17f;            // K, chlorine's triple point
constant float halCl2A = 14.2483f, halCl2B = 2087.76f, halCl2C = 22.32f;   // ln P[kPa] = A − B/(T − C), the liquid branch
constant float halCl2DhFus = 6406.f;               // J/mol, the fusion enthalpy
constant float halRGas = 8.314462618f;             // J/(mol K)
/// What a column comes back as when the planet itself is in the way. A sentinel and not an infinity, for Ruling B's
/// reason: the kernel is built with fast math, which is free to assume no infinities, and every k is positive, so
/// exp(−k·1e30) is 0 in every term and the transmittance of a blocked path is exactly zero.
constant float halColumnBlocked = 1e30f;
/// Where the camera-side rgb-flat transmittance falls under this in a channel, that channel is dead: its contribution is
/// 0 and the telescoping sets it to 0, rather than dividing one underflowed number by another. The camera-side T went
/// NaN (0/0) on a long horizontal path once for want of it. MographLook's `guard`.
constant float halCl2Guard = 1e-30f;
/// The vertical column's quadrature (Ruling CZ): four panels from the point to the tropopause, with the panel edges at
/// the squares of the fractions so the panels are finest where the gas is densest, and four Gauss–Legendre points in
/// each. Above the tropopause the mixing ratio is frozen and the profile is exactly exponential, so that part is the
/// closed form n·H and no quadrature touches it. Measured against Julia's Simpson column: 0.061% at the datum, 0.016%
/// at 5 km, exact from the tropopause up — against Ruling CZ's 3%. (Chapman on the local scale height alone, which the
/// brief asked for, over-counts the datum column by ~20%: the Cl₂ scale height is 5.45 km at the datum but 2.67 km at
/// 12 km, and a single-scale-height Chapman cannot see that the gas thins faster than its local slope says.)
constant int halColumnPanels = 4, halColumnNodes = 4;
constant float halColumnX[4] = { -.8611363115940526f, -.3399810435848563f, .3399810435848563f, .8611363115940526f };
constant float halColumnW[4] = { .3478548451374538f, .6521451548625461f, .6521451548625461f, .3478548451374538f };
/// CIE XYZ to linear sRGB and back — MographLook's `xyz_to_srgb` matrix and its inverse, the module's own numbers
/// (Metal takes a float3x3 by columns, so these are the transposes of the matrices as they are written there).
constant float3x3 halXyzToSrgb = float3x3(float3(3.2406f, -.9689f, .0557f), float3(-1.5372f, 1.8758f, -.2040f),
                                          float3(-.4986f, .0415f, 1.0570f));
constant float3x3 halSrgbToXyz = float3x3(float3(.4123955889674142f, .21258623078559552f, .019297215491746934f),
                                          float3(.3575834307637148f, .7151703037034108f, .11918386458084851f),
                                          float3(.18049264738170157f, .0722004986433362f, .9504971251315798f));

/// The air's temperature (K) at an altitude: the lapse, continued below the datum with no clamp (Ruling N — deep rifts
/// are warmer, as Hellas is), to the tropopause, constant above. HalogenAir.TemperatureK.
static float halTempK(constant World& W, float altKm) {
    return W.phys[0].w - W.phys[1].x * min(altKm, W.phys[1].y);
}

/// The sublimation enthalpy (J/mol): the liquid fit's own vaporisation enthalpy at the triple point, from its slope
/// there, plus the fusion enthalpy. HalogenAir.DhSub.
static float halCl2DhSub() {
    float d = halCl2TripleT - halCl2C;
    return halRGas * halCl2TripleT * halCl2TripleT * (halCl2B / (d * d)) + halCl2DhFus;
}

/// ln of the Cl₂ vapour pressure (Pa): the liquid fit above the triple point, below it Clausius–Clapeyron for the solid
/// starting from the liquid fit's own value there, so the curve is continuous. In logs because the pressure runs over
/// twelve decades between a rift floor and the tropopause. HalogenAir.Cl2Psat.
static float halCl2LnPsat(float T) {
    float lkPa = log(1e3f) + halCl2A;                                  // the fit is in kPa
    if (T >= halCl2TripleT) return lkPa - halCl2B / (T - halCl2C);
    return lkPa - halCl2B / (halCl2TripleT - halCl2C) - halCl2DhSub() / halRGas * (1.f / T - 1.f / halCl2TripleT);
}

/// d ln P/dT of the vapour pressure (1/K): the liquid branch's own derivative above the triple point, ΔH_sub/(R T²)
/// below. HalogenAir.DlnPsat.
static float halCl2DlnPsat(float T) {
    if (T >= halCl2TripleT) { float d = T - halCl2C; return halCl2B / (d * d); }
    return halCl2DhSub() / (halRGas * T * T);
}

/// The Cl₂ number density at an altitude, as the column it would make over one planet radius (10²⁰ cm⁻²): the humidity's
/// share of saturation up to the tropopause (the air is a cold trap, so the vapour follows the saturation curve down),
/// then the mixing ratio is frozen and the gas falls with the air. Taken as a ratio to the datum's own density, which
/// phys[3].w carries, so the shader never forms a pressure. HalogenAir.Cl2Density.
static float halCl2Density(constant World& W, float altKm) {
    float Td = W.phys[0].w, trop = W.phys[1].y;
    float T = halTempK(W, altKm);
    float n = W.phys[3].w * exp(halCl2LnPsat(T) - halCl2LnPsat(Td)) * (Td / T);
    if (altKm > trop) n *= exp(-(altKm - trop) / (W.phys[3].z * T / Td));   // the air's scale height at the tropopause
    return n;
}

/// The Cl₂ density's own scale height, −n/(dn/dz) (km): the vapour pressure's fall with temperature less the 1/T of the
/// gas law, over the lapse; above the tropopause the air's own. HalogenAir.Cl2ScaleHeightKm.
static float halCl2ScaleKm(constant World& W, float altKm) {
    float Td = W.phys[0].w, trop = W.phys[1].y, T = halTempK(W, altKm);
    if (altKm > trop) return W.phys[3].z * T / Td;
    return 1.f / ((halCl2DlnPsat(T) - 1.f / T) * W.phys[1].x);
}

/// The vertical Cl₂ column from an altitude to space (10²⁰ cm⁻²), by Ruling CZ's quadrature.
static float halCl2Vertical(constant World& W, float altKm) {
    float trop = W.phys[1].y, N = 0.f;
    if (altKm < trop) {
        float span = trop - altKm, a = altKm;
        for (int p = 0; p < halColumnPanels; p++) {
            float f = float(p + 1) / float(halColumnPanels);
            float b = altKm + span * f * f;
            float hw = .5f * (b - a), mid = .5f * (a + b);
            for (int j = 0; j < halColumnNodes; j++) N += hw * halColumnW[j] * halCl2Density(W, mid + hw * halColumnX[j]);
            a = b;
        }
    }
    float top = max(altKm, trop);
    N += halCl2Density(W, top) * halCl2ScaleKm(W, top + 1e-3f);        // the frozen-ratio tail, in closed form
    return N / W.phys[0].x;                                            // the panels were in km; the density is per radius
}

/// e^(y²) erfc(y), y ≥ 0: Abramowitz and Stegun 7.1.26 below 2.5, the asymptotic series above — the same form as
/// Bodies.metal's lkErfcx and MographLook's erfcx (this file is spliced in before Bodies.metal, so it carries its own).
static float halErfcx(float y) {
    if (y >= 2.5f) { float q = 1.f / (2.f * y * y); return (1.f - q * (1.f - 3.f * q * (1.f - 5.f * q * (1.f - 7.f * q)))) / (y * 1.7724539f); }
    float t = 1.f / (1.f + .3275911f * y);
    return t * (.254829592f + t * (-.284496736f + t * (1.421413741f + t * (-1.453152027f + t * 1.061405429f))));
}

/// Ch(x, μ) for a star above the horizon: the slant column over the vertical one, x scale heights out from the centre.
static float halChapmanUp(float x, float mu) { return sqrt(M_PI_F * x * .5f) * halErfcx(sqrt(x * .5f) * mu); }

/// Ch(x, μ), the Chapman function: how much longer a path at zenith cosine μ is than the vertical one, for an
/// exponential atmosphere x = r/H scale heights from the centre. Below the horizon the path climbs to its tangent point
/// and back down, which is the second branch. MographLook's `chapman` (written without its recursion, which Metal
/// forbids).
static float halChapman(float x, float mu) {
    if (mu >= 0.f) return halChapmanUp(x, mu);
    float c = sqrt(max(1.f - mu * mu, 0.f));
    float x0 = x * c, dx = x * mu * mu / (1.f + c);                    // x − x0 without the cancellation (Task 8a)
    return 2.f * sqrt(M_PI_F * x0 * .5f) * exp(dx) - halChapmanUp(x, -mu);
}

/// ∫ n(r') r'/√(r'² − b²) dr' over the stretch of a ray whose closest approach to the centre is b, from u = √(r' − b) =
/// ua to ub (planet radii; hb the altitude of b, km): the column of the part of the ray between those radii, on one side
/// of b. In u the 1/√ at the tangent is gone — dr' r'/√(r'² − b²) = 2r'/√(2b + u²) du — so Ruling CZ's panels (edges
/// at the squares of the fractions, finest where the gas is densest) and four Gauss–Legendre points each integrate it
/// whatever the slant, grazing included.
static float halCl2Slab(constant World& W, float b, float hb, float ua, float ub) {
    float R = W.phys[0].x, N = 0.f, a = ua;
    for (int p = 0; p < halColumnPanels; p++) {
        float f = float(p + 1) / float(halColumnPanels);
        float e = ua + (ub - ua) * f * f;
        float hw = .5f * (e - a), mid = .5f * (a + e);
        for (int j = 0; j < halColumnNodes; j++) {
            float u = mid + hw * halColumnX[j], u2 = u * u;
            N += hw * halColumnW[j] * halCl2Density(W, hb + u2 * R) * 2.f * (b + u2) * rsqrt(2.f * b + u2);
        }
        a = e;
    }
    return N;
}

/// The Cl₂ column from an altitude to space along a zenith cosine μ (10²⁰ cm⁻²), or halColumnBlocked where the ground
/// is in the way. Task 8a (Ruling DK): along the slant path itself. Below the tropopause the ray's own path is
/// integrated by halCl2Slab, on the far side of the tangent point twice when the ray first descends to it; above the
/// tropopause the mixing ratio is frozen and the gas is exactly exponential on the air's scale height, so Chapman's
/// function there is exact, not a factor. It replaced Ruling CZ's vertical column times Chapman on the local Cl₂ scale
/// height, which is right overhead but not along a grazing path, whose column is set by gas kilometres below or above
/// the point at scale heights other than its own: that ran 4–11% under Julia's marched column near the ground with the
/// star at the horizon, and up to 3× over it at the tropopause. Through the k-terms a few percent of a grazing column
/// is tens of percent of what gets through, which was the star-rise scatter's 40% (Ruling DK). This is within 0.25% of
/// Julia's `star_column` at every altitude and slant tried (0–26 km, the star from 6° under the horizon to the zenith).
static float halCl2Column(constant World& W, float altKm, float mu) {
    float R = W.phys[0].x, r = 1.f + altKm / R, trop = W.phys[1].y;
    float c = sqrt(max(1.f - mu * mu, 0.f));
    float dr = r * mu * mu / (1.f + c);                                 // r − b, without the cancellation
    float b = r - dr, hb = altKm - dr * R;                              // the closest approach and its altitude
    if (mu < 0.f && hb < 0.f) return halColumnBlocked;
    float Ht = halCl2ScaleKm(W, trop + 1e-3f) / R;                       // the air's scale height over the tropopause
    float lo = mu < 0.f ? hb : altKm;                                    // the lowest point of the path
    if (lo >= trop) return halCl2Density(W, altKm) * Ht * halChapman(r / Ht, mu);   // exponential throughout: exact
    // over the tropopause: the gas there is exponential, so from the crossing r_T, at zenith cosine μ_T, it is Chapman
    float rT = 1.f + trop / R, uT = sqrt((trop - hb) / R);
    float muT = sqrt((trop - hb) / R * (rT + b)) / rT;
    float N = halCl2Density(W, trop) * Ht * halChapmanUp(rT / Ht, muT);
    float uP = sqrt(max(altKm - hb, 0.f) / R);                          // the point itself
    if (altKm < trop) N += halCl2Slab(W, b, hb, uP, uT);                // from the point up to the tropopause
    if (mu < 0.f) N += 2.f * halCl2Slab(W, b, hb, 0.f, min(uP, uT));    // down to the tangent and back up past the point
    // a point over the tropopause looking down: its own way down to the crossing, the column from r_T up less from r up
    if (mu < 0.f && altKm > trop) N += max(halCl2Density(W, trop) * Ht * halChapmanUp(rT / Ht, muT)
                                           - halCl2Density(W, altKm) * Ht * halChapmanUp(r / Ht, -mu), 0.f);
    return N;
}

/// What a path of Cl₂ column N (10²⁰ cm⁻²) and O₂-plus-Cl₂ Rayleigh depth τR (at 550 nm) transmits in each of a set's
/// three channels: Σⱼ wⱼ exp(−kⱼ N − rⱼ τR), the k-distribution's sum and never its first moment (Ruling BA). Table 0
/// is rgb-flat — the camera side's, whose weights are positive so the ratio rule divides by something stable — 1
/// xyz-flat, for the star's own light, and 2 xyz-rayleigh, for light that scattered before the Cl₂ (Ruling G).
static float3 halCl2T(constant World& W, float N, float tauR, int table) {
    int Kn = int(W.phys[3].y + .5f);
    int base = table * 9 * Kn;
    float3 T = 0.f;
    for (int c = 0; c < 3; c++)
        for (int j = 0; j < Kn; j++) {
            int ik = base + c * Kn + j, iw = ik + 3 * Kn, ir = ik + 6 * Kn;
            T[c] += W.kt[iw / 4][iw % 4] * exp(-W.kt[ik / 4][ik % 4] * N - W.kt[ir / 4][ir % 4] * tauR);
        }
    return T;
}

/// Starlight carried to the camera through a Cl₂ column: Ruling G's second basis. The source colour, in the renderer's
/// own linear sRGB, goes to CIE XYZ, is multiplied there by the XYZ band transmittance of the path — x̄ȳz̄ are
/// non-negative, so those band means are exact for the star's light — and comes back with the module's matrix.
/// Rayleigh-weighted for light that scattered, flat for the star's own beam and for the ground's.
/// <para>Signed on purpose: out-of-gamut light has a negative channel and the caller clamps it where it is added to the
/// pixel, not here. Clamping it here, or scaling the source by Tc/T_f before the XYZ step, is the mistake Ruling K
/// forbids — it cost R −23% and G/R +77% at the zenith.</para>
static float3 halCl2Light(constant World& W, float3 src, float N, float tauR, bool rayleigh) {
    float3 xyz = halSrgbToXyz * src;
    float3 T = halCl2T(W, N, tauR, rayleigh ? 2 : 1);
    return halXyzToSrgb * (T * xyz);
}

/// E₂(x) = ∫₀¹ e^(−x/μ) dμ, the exponential integral that carries a plane-parallel layer's light down to a level
/// surface from every direction at once: e^(−x) − x E₁(x), E₁ by its series under 1 and Abramowitz and Stegun 5.1.56's
/// rational form over it (error under 5e-5).
static float halE2(float x) {
    if (x < 1e-12f) return 1.f;
    if (x > 80.f) return 0.f;
    float e1 = x < 1.f
        ? -.5772157f - log(x) + x * (1.f - x * (.25f - x * (1.f / 18.f - x * (1.f / 96.f - x / 600.f))))
        : exp(-x) / x * (x * x + 2.334733f * x + .250621f) / (x * x + 3.330657f * x + 1.681534f);
    return max(exp(-x) - x * e1, 0.f);
}

/// halCl2Light for skylight reaching the ground: the joint column (N1, τ1) — the star's side and the camera's — as a
/// beam, and the column (Nd, τd) of the vertical way down from the scattering layer to the ground taken over every
/// direction of the sky the surface sees: per k-term, per band of halSkyBands, the band's share of ∫ e^(−τ/μ) dμ
/// (μ₁E₂(τ/μ₁) − μ₀E₂(τ/μ₀)) weighted by fb, the surface's visible share of that band (halHorizon). With fb all 1 the
/// bands telescope to E₂ — a level, open surface under the layer — and the correlated terms are summed once, in XYZ, as
/// Ruling G and K ask.
static float3 halCl2LightSky(constant World& W, float3 src, float N1, float t1, float Nd, float td, float4 fb, bool rayleigh) {
    float3 xyz = halSrgbToXyz * src;
    int Kn = int(W.phys[3].y + .5f);
    int base = (rayleigh ? 2 : 1) * 9 * Kn;
    float3 T = 0.f;
    for (int c = 0; c < 3; c++)
        for (int j = 0; j < Kn; j++) {
            int ik = base + c * Kn + j, iw = ik + 3 * Kn, ir = ik + 6 * Kn;
            float k = W.kt[ik / 4][ik % 4], r = W.kt[ir / 4][ir % 4];
            float x = k * Nd + r * td;
            float prev = 0.f, acc = 0.f;
            for (int b = 0; b < 4; b++) {
                float m = halSkyBands[b + 1], cur = m * halE2(x / m);
                acc += fb[b] * (cur - prev);
                prev = cur;
            }
            T[c] += W.kt[iw / 4][iw % 4] * exp(-k * N1 - r * t1) * acc;
        }
    return halXyzToSrgb * (T * xyz);
}


// ── the valley gas pools (Task 6c, Ruling CY; HalogenPool is the twin) ───────────────────────────────────────────────
//
// A designed render layer for a still scene: a thin, level-topped, optically thick Cl₂ layer on the surface every basin
// of the lake map holds (its liquid's or its frost's level), as thick as the basin is deep up to halPoolMaxKm (Rulings
// AO, AY, BP), its density phys[4].w (n_pool) under a smoothstep top over the last halPoolTopFrac of the thickness.
// Nothing here moves or flows. The optics are Task 1's k-terms through halCl2T/halCl2Light and Task 6's phase and source
// path; the pool only adds Cl₂ to the columns they already carry.

constant float halPoolMaxKm = .1f;       // HalogenPool.MaxKm, POOL_MAX_M
constant float halPoolTopFrac = .1f;     // HalogenPool.TopFraction

/// The pool over a unit direction: (top km, thickness km, the gathered wet weight, the excess density over the air's,
/// per planet radius), with top = halNoLake where none stands or the world has no pools (phys[4].w = 0, or no basin-depth
/// plane for the thickness to follow). The thickness plane lies after the depth plane, on the lake map's own grid, and is
/// gathered over the same four cells as the level with the same renormalised weights, so every direction whose cells
/// belong to one basin reads that basin's one top exactly — the level is flat by construction, as halLevelAt's is. The
/// sub-cell part (Ruling BP's fallback) is the march's own: a pool is wherever its point is under this top and over the
/// ground the march found, so its edge is a contour of the ground, not a staircase of the 5.92 km cells.
static float4 halPoolAt(constant World& W, device const float* lakes, float3 q) {
    int wid = W.lake.y, hgt = W.lake.z;
    if (!(W.phys[4].w > 0.f) || W.lake.w < 0 || wid < halEroDepthStep || hgt < halEroDepthStep) return float4(halNoLake, 0.f, 0.f, 0.f);
    float lat = asin(clamp(q.z, -1.f, 1.f)), lon = atan2(q.y, q.x);
    if (lon < 0.f) lon += 2.f * M_PI_F;
    float x = lon * (float(wid) / (2.f * M_PI_F)) - .5f, y = (lat + M_PI_F * .5f) * (float(hgt) / M_PI_F) - .5f;
    float xf = floor(x), yf = floor(y), fx = x - xf, fy = y - yf;
    int i0 = ((int(xf) % wid) + wid) % wid, i1 = (i0 + 1) % wid;
    int j0 = clamp(int(yf), 0, hgt - 1), j1 = clamp(int(yf) + 1, 0, hgt - 1);
    device const float* L = lakes + W.lake.x;
    device const float* P = lakes + W.lake.w + (wid / halEroDepthStep) * (hgt / halEroDepthStep);
    int c[4] = { j0 * wid + i0, j0 * wid + i1, j1 * wid + i0, j1 * wid + i1 };
    float w[4] = { (1.f - fx) * (1.f - fy), fx * (1.f - fy), (1.f - fx) * fy, fx * fy };
    float top = 0.f, th = 0.f, wsum = 0.f;
    for (int k = 0; k < 4; k++) {
        float lv = L[c[k]], pk = P[c[k]];
        if (lv > halNoLake * .5f && pk > 0.f) { top += w[k] * (lv + pk); th += w[k] * pk; wsum += w[k]; }
    }
    if (!(wsum > 0.f)) return float4(halNoLake, 0.f, 0.f, 0.f);
    top /= wsum; th /= wsum;
    return float4(top, th, wsum, max(W.phys[4].w - halCl2Density(W, top - .5f * th), 0.f));
}

/// ∫ of the layer's profile (1 under the smooth top, 1 − smoothstep over it, 0 above) from the start of the smooth top
/// e0 up to h (km): h − e0 below it, Δ(u − u³ + u⁴/2) inside (u the fraction of the way up it), Δ/2 above.
static float halPoolProfileInt(float top, float th, float h) {
    float d = halPoolTopFrac * th, e0 = top - d;
    if (h <= e0) return h - e0;
    if (h >= top) return .5f * d;
    float u = (h - e0) / d;
    return d * (u - u * u * u + .5f * u * u * u * u);
}

/// The profile's mean between two altitudes (km) — exact where the altitude runs linearly between them, which along any
/// stretch of a ray short against the planet is what it does. A vertical ray through the full layer then carries
/// exactly the column the design states, however few samples cross it.
static float halPoolProfileMean(float top, float th, float ha, float hb) {
    float dh = hb - ha;
    if (fabs(dh) > 1e-6f) return (halPoolProfileInt(top, th, hb) - halPoolProfileInt(top, th, ha)) / dh;
    float d = halPoolTopFrac * th, u = clamp((ha - (top - d)) / max(d, 1e-9f), 0.f, 1.f);
    return 1.f - u * u * (3.f - 2.f * u);
}

/// What the wet weight leaves of the pool: all of it where every gathered cell is a pool's, falling to nothing half way
/// to the first dry cell's centre — the edge of the wet cells' own footprint. So a cell whose basin depth is 0 holds no
/// pool anywhere in it, and where flat ground runs on past the last wet cell the layer thins out over half a cell rather
/// than stopping on a line.
static float halPoolFade(float4 pool) { return smoothstep(.5f, 1.f, pool.z); }

/// The pool's own vertical Cl₂ column (10²⁰ cm⁻²) from altitude h up to its top.
static float halPoolColumnUp(constant World& W, float4 pool, float hKm) {
    if (!(pool.x > halNoLake * .5f) || hKm >= pool.x) return 0.f;
    return pool.w * halPoolFade(pool) * (halPoolProfileInt(pool.x, pool.y, pool.x) - halPoolProfileInt(pool.x, pool.y, hKm))
        / W.phys[0].x;
}

/// The pool's Cl₂ on the way to the star from a point at altitude h (km) under its top, along zenith cosine μ: the
/// vertical column times the slant of the path out through the top's sphere. Ruling AK: a secondary ray, so it is formed
/// relative to the point itself — the top's height over the point, in km, never two radii subtracted — in float. A star
/// below the horizon gets the ground's blocked column elsewhere; here the slant only grows.
static float halPoolStar(constant World& W, float4 pool, float hKm, float mu) {
    float up = halPoolColumnUp(W, pool, hKm);
    if (!(up > 0.f)) return 0.f;
    float R = W.phys[0].x, r = 1.f + hKm / R, d = (pool.x - hKm) / R;     // the top over the point, in radii
    float c = d * (2.f * r + d);                                          // r_top² − r²
    float rm = r * mu, root = sqrt(rm * rm + c);
    float s = rm >= 0.f ? c / (root + rm) : root - rm;                    // the path out through the top, without cancelling
    return up * s / max(d, 1e-12f);
}

/// A ray o + s·dn (unit dn, planet radii, s in [s0, s1]) against the pools: the stretch [w0, w1] it spends under a pool's
/// top, found analytically before anything is marched (Ruling AQ). The top is read at two places, as halSegHit reads
/// the level — the end, where a ray that comes down onto a pool went in over it, and the ray's lowest point, for the
/// ray that grazes one and goes on — and the ray is met with the sphere of that top, in km about the ray's start so a
/// 100 m layer is not two radii subtracted; the nearer crossing wins. A ray whose lowest point stands over the terrain's
/// shell, or that meets no top, costs that and nothing more.
static bool halPoolSpan(constant World& W, device const float* lakes, float3 o, float3 dn, float s0, float s1,
        thread float& w0, thread float& w1) {
    if (!(W.phys[4].w > 0.f) || W.lake.w < 0 || s1 <= s0) return false;
    float R = W.phys[0].x;
    float rO = length(o), mu = dot(o, dn) / max(rO, 1e-30f), hO = (rO - 1.f) * R;
    float sl = clamp(-rO * mu, s0, s1);
    float rl2 = rO * rO + 2.f * rO * mu * sl + sl * sl;
    if (rl2 > halShell(W).y * halShell(W).y) return false;                 // the ray stays over every top there is
    float probe[2] = { s1, sl };
    bool found = false;
    for (int k = 0; k < 2; k++) {
        float4 pool = halPoolAt(W, lakes, normalize(o + dn * probe[k]));
        if (!(pool.x > halNoLake * .5f)) continue;
        float rT = 1.f + pool.x / R;
        float cc = (hO - pool.x) / R * (rO + rT);                          // r_O² − r_T², from the heights
        float b = rO * mu, disc = b * b - cc;
        if (disc <= 0.f) continue;
        float sq = sqrt(disc);
        float a0 = -b - sq, a1 = -b + sq;
        float e = max(a0, s0), x = min(a1, s1);
        if (x <= e || (found && e >= w0)) continue;
        found = true; w0 = e; w1 = x;
    }
    return found;
}

// ── probes (HalogenTerrainTests): Halogen.metal compiled on its own, after HalogenProbe.metal's copy of the structs ──

/// Heights (km, as hi + lo). Per point two float4s: (x, y, z, footprint), (anchored, world, mode, erosion); xyz is the
/// unit direction, or anchored the point relative to its world's anchor. Mode 0: as the march chooses (df64 where
/// anchored and the footprint is under halPreciseFp); 1: float; 2: df64, the erosion's gradient as the footprint
/// chooses (halHeightKmD's grad 0); 3: df64 with the gradient in df64 whatever the footprint; 4: df64 with the gradient
/// in float. Erosion 0: on, what the march reads (and, there being no distance taper, what HalogenLakes reads too); 1:
/// off, the base field alone.
// ── Task 7: dust and chlorine-ice storms ──
/// Storm cells: a domain-warped field of gradient noise over the sphere at halStormCellKm, thresholded at the quantile the
/// cover asks for; inside a cell a column of dust lifted off the ground, turning to chlorine ice above the frost line,
/// up to a top ±15% about StormTopKm (phys[2].w), with warped 3D noise for its billows. The whole field turns about the
/// pole at the wind's speed (halStormWindKmS) and slowly evolves (halStormLifeS), so the cells drift and change.
constant float halStormCellKm = 450.f;      // the cells' scale
constant float halStormWindKmS = .025f;     // the steering wind, 25 m/s eastward
constant float halStormLifeS = 86400.f;     // a cell's field evolves through one lattice unit in a day
constant float halStormBillowKm = 5.f;      // the billows' scale
constant float halStormDustKm = .6f;        // the dust's extinction in a storm's core, per km (5 km visibility)
constant float halStormIceKm = .35f;        // the ice's
constant float halStormMean = .0108f, halStormSigma = .2175f;   // the cell field's mean and spread (40,000 points over the sphere)
constant uint halStormLattice = 7777777u;   // the storms' lattice offset from the terrain's layers

/// The highest a storm reaches (km over the datum): the top's +15% and a kilometre.
static float halStormCeilKm(constant World& W) { return W.phys[2].w * 1.15f + 1.f; }

/// q turned back against the steering wind for time t (s): where the storm field now over q was at t = 0.
static float3 halStormDrift(constant World& W, float3 q, float time) {
    float a = halStormWindKmS * time / W.phys[0].x;
    float c = cos(a), s = sin(a);
    return float3(c * q.x + s * q.y, -s * q.x + c * q.y, q.z);
}

/// The cell field at the drifted direction qd (zero mean, halStormSigma).
static float halStormCellRaw(constant World& W, float3 qd, float time) {
    int seed = int(floor(W.phys[3].x + .5f));
    uint s0 = halLayer(seed, 0) + halStormLattice;
    float3 p = qd * (W.phys[0].x / halStormCellKm);
    float ev = time / halStormLifeS;
    float3 w = float3(halN(int3(0), p * .5f + float3(3.1f, 0.f, ev * .5f), s0 + 1u),
                      halN(int3(0), p * .5f + float3(0.f, 7.3f, ev * .5f), s0 + 2u),
                      halN(int3(0), p * .5f + float3(5.7f, 1.9f, ev * .5f), s0 + 3u));
    float3 pw = p + 1.2f * w + float3(0.f, 0.f, ev);
    return halN(int3(0), pw, s0) + .5f * halN(int3(0), pw * 2.03f + 11.f, s0 + 4u) + .25f * halN(int3(0), pw * 4.11f + 23.f, s0 + 5u);
}

/// Φ⁻¹(p), the standard normal quantile (Winitzki's inverse error function: within 2e-3 over the range used here).
static float halNormQuantile(float p) {
    float x = clamp(2.f * p - 1.f, -.999999f, .999999f);
    const float a = .147f;
    float ln = log(1.f - x * x), t = 2.f / (M_PI_F * a) + .5f * ln;
    return M_SQRT2_F * sign(x) * sqrt(max(sqrt(t * t - ln / a) - t, 0.f));
}

/// The storm's cell weight at qd (0 outside a cell, rising to 1 a little inside its edge, more in the core) and its top
/// (km over the datum).
static float halStormCell(constant World& W, float3 qd, float time, thread float& topKm, thread float& core) {
    float cover = W.phys[2].z;
    topKm = 0.f; core = 0.f;
    if (cover <= 0.f) return 0.f;
    int seed = int(floor(W.phys[3].x + .5f));
    uint s0 = halLayer(seed, 0) + halStormLattice;
    // the cells' edges roughened at ~25 km: a front is ragged, not a contour of a smooth field
    float3 pe = qd * (W.phys[0].x / 25.f) + float3(0.f, 0.f, time / (.25f * halStormLifeS));
    float c = halStormCellRaw(W, qd, time) + .1f * halStormSigma * (halN(int3(0), pe, s0 + 7u) + .5f * halN(int3(0), pe * 2.13f, s0 + 8u)) * 2.5f;
    float th = cover >= 1.f ? -1e9f : halStormMean + halStormSigma * halNormQuantile(1.f - cover);
    float m = smoothstep(th - .03f * halStormSigma, th + .03f * halStormSigma, c);
    if (m <= 0.f) return 0.f;
    float nh = halN(int3(0), qd * (W.phys[0].x / 180.f) + float3(0.f, 0.f, time / halStormLifeS), halLayer(seed, 6) + halStormLattice);
    topKm = W.phys[2].w * (1.f + .15f * clamp(nh * 2.5f, -1.f, 1.f));
    core = smoothstep(th, th + halStormSigma, c);
    return m;
}

/// The storm at q (unit direction), altKm over the datum, at time (s): the dust's and the ice's extinction per km.
/// fp is the footprint (planet radii): billows smaller than it are averaged out. The billows — warped 3D noise through
/// the cell at halStormBillowKm, drifting with it — modulate the density and raise and lower the top (cauliflower tops),
/// the top kept within ±15% of StormTopKm.
static float2 halStorm(constant World& W, float3 q, float altKm, float time, float fp) {
    float ceil = halStormCeilKm(W);
    if (W.phys[2].z <= 0.f || altKm >= ceil) return 0.f;
    float3 qd = halStormDrift(W, q, time);
    float topKm, core;
    float m = halStormCell(W, qd, time, topKm, core);
    if (m <= 0.f || altKm >= W.phys[2].w * 1.15f) return 0.f;
    float R = W.phys[0].x;
    float fade = smoothstep(.5f * halStormBillowKm, 2.f * halStormBillowKm, fp * R);
    float bil = 0.f;
    if (fade < 1.f) {
        int seed = int(floor(W.phys[3].x + .5f));
        uint sb = halLayer(seed, 8) + halStormLattice;
        float3 pb = qd * ((R + altKm) / halStormBillowKm) + float3(0.f, 0.f, time / 1800.f);
        float3 wb = float3(halN(int3(0), pb * .3f, sb + 1u), halN(int3(0), pb * .3f + 5.2f, sb + 2u), halN(int3(0), pb * .3f + 9.7f, sb + 3u));
        bil = (1.f - fade) * (halN(int3(0), pb + 2.f * wb, sb) + .5f * halN(int3(0), pb * 2.1f + 2.f * wb, sb + 4u));
    }
    float top = W.phys[2].w * clamp(topKm / W.phys[2].w + .12f * bil, .85f, 1.15f);
    if (altKm >= top) return 0.f;
    float prof = 1.f - smoothstep(.7f * top, top, altKm);
    float detail = clamp(.8f + 2.f * bil, .05f, 2.f);
    float k = m * prof * (.55f + .45f * core) * detail;
    float fl = W.phys[1].w;
    float ice = isfinite(fl) ? smoothstep(fl - 1.f, fl + 1.f, altKm) : 0.f;
    return float2(halStormDustKm * k * (1.f - ice), halStormIceKm * k * ice);
}

/// Storms. Per point two float4s: (x, y, z, altitude km), (time s, footprint, world, mode); mode 0 the extinctions per km
/// at the point (dust, ice, 0, 0); mode 1 the vertical column's optical depths from under the rifts to over the tops
/// (dust, ice, total, 0); mode 2 the raw cell field (halStormCellRaw at the drifted point).
kernel void halogen_storm_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float4* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.z)];
    int mode = int(b.w + .5f);
    float3 q = normalize(a.xyz);
    if (mode == 2) { out[i] = float4(halStormCellRaw(W, halStormDrift(W, q, b.x), b.x), 0.f, 0.f, 0.f); return; }
    if (mode == 0) { out[i] = float4(halStorm(W, q, a.w, b.x, b.y), 0.f, 0.f); return; }
    float lo = -W.phys[2].y - 1.f, hi = halStormCeilKm(W);
    const int K = 240;
    float dz = (hi - lo) / K;
    float2 tau = 0.f;
    for (int k = 0; k < K; k++) tau += halStorm(W, q, lo + (float(k) + .5f) * dz, b.x, b.y) * dz;
    out[i] = float4(tau, tau.x + tau.y, 0.f);
}

kernel void halogen_height_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float2* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.y)];
    bool erode = int(b.w) != 1;
    if (b.x < .5f) { out[i] = float2(halHeightKmF(W, lakes, a.xyz, a.xyz, false, a.w, erode), 0.f); return; }
    HalD3 dq;
    halAnchorFrameD(W, hd3(a.xyz), dq);
    int mode = int(b.z);
    bool precise = mode >= 2 || (mode == 0 && halPrecise(true, a.w));
    out[i] = precise ? halHeightKmD(W, lakes, dq, a.w, erode, mode == 3 ? 2 : mode == 4 ? 1 : mode == 5 ? 3 : 0)
        : float2(halHeightKmF(W, lakes, hd3Hi(dq), hd3Hi(dq), true, a.w, erode), 0.f);
}

/// Normals (halNormal). Per point two float4s: (x, y, z, footprint), (anchored, world, 0, 0); xyz is a point on or near
/// the ground (its direction is what counts), or anchored that point relative to its world's anchor; out (normal, 0).
kernel void halogen_normal_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    out[i] = float4(halNormal(worlds[int(b.y)], lakes, a.xyz, b.x > .5f, a.w), 0.f);
}

/// Marches. Per ray three float4s: (o, t0), (d, t1), (pix, anchored, world, 0); out (t, hit, steps, 0).
kernel void halogen_march_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[3 * i], b = in[3 * i + 1], c = in[3 * i + 2];
    constant World& W = worlds[int(c.z)];
    float t; int steps;
    bool hit = halMarchN(W, lakes, a.xyz, b.xyz, a.w, b.w, c.y > .5f, c.x, t, steps);
    out[i] = float4(t, hit ? 1.f : 0.f, float(steps), 0.f);
}

/// halTurn, row-major (9 floats); halTurnPow (22 × 9); halTurnPowLo (11 × 9); then halSlopeBound, halMaxSteps,
/// halPreciseFp, halBasePix, halMaxStepsCeil; the eight strata constants; halNoLake; then the erosion filter's
/// sixteen (halEroFrom … halEroPowFrom, halLGully); halPreciseGradFp; Mars' spectral regimes' nine (halDetailGain …
/// halLHighland); the plains roughness's two (halPlainGain, halPlainAmp); halNoiseSlopeRms. n = 349.
kernel void halogen_turn_probe(constant int& n [[buffer(0)]], device float* out [[buffer(1)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = i < 9 ? halTurn[i % 3][i / 3]
        : i < 207 ? halTurnPow[(i - 9) / 9][(i - 9) % 9]
        : i < 306 ? halTurnPowLo[(i - 207) / 9][(i - 207) % 9]
        : i == 306 ? halSlopeBound : i == 307 ? float(halMaxSteps) : i == 308 ? halPreciseFp
        : i == 309 ? halBasePix : i == 310 ? float(halMaxStepsCeil)
        : i == 311 ? halStrataKm : i == 312 ? halStrataDip : i == 313 ? halStrataHard : i == 314 ? halStrataAmp
        : i == 315 ? float(halStrataOcts) : i == 316 ? halStrataFade : i == 317 ? halStrataGateLo
        : i == 318 ? halStrataGateHi : i == 319 ? halNoLake
        : i == 320 ? float(halEroFrom) : i == 321 ? float(halEroOctaves) : i == 322 ? halEroGain : i == 323 ? halEroLift
        : i == 324 ? halEroPhase : i == 325 ? halEroDepth : i == 326 ? halEroSlopeFull : i == 327 ? halEroBasinKm
        : i == 328 ? halEroFloorKm : i == 329 ? halEroAmpLoKm : i == 330 ? halEroAmpHiKm : i == 331 ? float(halEroDepthStep)
        : i == 332 ? halEroGradFp : i == 333 ? halEroRidgeSoft : i == 334 ? halEroPowFrom : i == 335 ? float(halLGully)
        : i == 336 ? halPreciseGradFp
        : i == 337 ? halDetailGain : i == 338 ? halShortGain : i == 339 ? float(halShortFrom) : i == 340 ? halHighGain
        : i == 341 ? float(halHighFrom) : i == 342 ? halHighAmp : i == 343 ? halHighLo : i == 344 ? halHighHi
        : i == 345 ? float(halLHighland) : i == 346 ? halPlainGain : i == 347 ? halPlainAmp : halNoiseSlopeRms;
}

/// The lake map as the shader reads it. Per point two float4s: (x, y, z, ground km), (world, ground given, 0, 0); xyz is
/// the sample point, whose own altitude stands in for the ground's unless the second float is 1, when the first's w is
/// the ground's altitude itself — a float point carries its altitude only to an ulp of its length, 0.40 m at the
/// surface of a 3390 km world, coarser than a pool's shore needs. Out (level km, frozen, wet, the cell read). Frozen where the air at the lake's own level is below chlorine's
/// triple point — that is, where the level is above the world's frost line, phys[1].w.
/// Its own kernel rather than an output on halogen_height_probe: that one's float2 stride and its buffer arguments are
/// read by six of HalogenTerrainTests' tests. (Every height reads the lakes buffer now — the erosion fade's basin depth is
/// in it — but this kernel's output is the lake's, not a height.)
kernel void halogen_lake_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.x)];
    float3 p = a.xyz;
    float3 q = normalize(p);
    float level = halLevelAt(W, lakes, q);
    bool map = level > halNoLake * .5f;
    float groundKm = b.y > .5f ? a.w : (length(p) - 1.f) * W.phys[0].x;  // else the sample point's own altitude stands in
    float lat = asin(clamp(q.z, -1.f, 1.f)), lon = atan2(q.y, q.x);
    if (lon < 0.f) lon += 2.f * M_PI_F;
    int j = clamp(int(floor((lat + M_PI_F * .5f) * (float(W.lake.z) / M_PI_F))), 0, W.lake.z - 1);
    int c = clamp(int(floor(lon * (float(W.lake.y) / (2.f * M_PI_F)))), 0, W.lake.y - 1);
    out[i] = float4(map ? level : 0.f, map && halFrozen(W, level) ? 1.f : 0.f, map && level > groundKm ? 1.f : 0.f,
        float(j * W.lake.y + c));
}

/// The land's analytic gradient and the field it is the gradient of (halEroGrad, or halEroGradD on the precise path), and
/// the erosion delta beside them. Per point two float4s: (x, y, z, footprint), (anchored, world, mode, 0); xyz is the unit
/// direction, or anchored the point relative to its world's anchor; mode 0 as the heights choose (the df64 pass where
/// anchored and the footprint is under halPreciseFp), 1 the float pass. Out (gradient km per radian, the soft land height
/// km); and in the second float4, (the tangential gradient's length, the delta km, the basin depth km, |g|/|g_t|).
kernel void halogen_grad_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.y)];
    bool anchored = b.x > .5f;
    bool precise = int(b.z) == 0 && halPrecise(anchored, a.w);
    float3 q = a.xyz, dq = a.xyz;
    HalD3 d = hd3(a.xyz);
    if (anchored) {
        halAnchorFrameD(W, hd3(a.xyz), d);
        dq = hd3Hi(d);
        q = normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + dq);
    }
    float3 g, gt;
    float soft, delta;
    if (precise) {
        float2 softD;
        HalD3 gD = halEroGradD(W, d, a.w, false, softD);
        float2 la = dfSqrt(dfTwoSum(1.f, W.anchor.w));
        float3 an = W.anchor.xyz;
        HalD3 qD = HalD3{dfAdd(dfDiv(float2(an.x, 0.f), la), d.x), dfAdd(dfDiv(float2(an.y, 0.f), la), d.y),
            dfAdd(dfDiv(float2(an.z, 0.f), la), d.z)};
        g = hd3Hi(gD);
        gt = hd3Hi(hd3Sub(gD, hd3Scale(qD, hd3Dot(qD, gD))));
        soft = softD.x + softD.y;
        // the delta as the heights take it: the difference the filter makes to the one field
        float2 dd = dfSub(halHeightKmD(W, lakes, d, a.w, true, 2), halHeightKmD(W, lakes, d, a.w, false, 2));
        delta = dd.x + dd.y;
    } else {
        g = halEroGrad(W, q, dq, anchored, a.w, soft);
        gt = g - q * dot(q, g);
        delta = halHeightKmF(W, lakes, q, dq, anchored, a.w, true) - halHeightKmF(W, lakes, q, dq, anchored, a.w, false);
    }
    out[2 * i] = float4(g, soft);
    out[2 * i + 1] = float4(length(gt), delta, precise ? halEroDepthAtD(W, lakes, d) : halEroDepthAt(W, lakes, q),
        length(g) / max(length(gt), 1e-30f));
}

/// One gully ladder laid across a given gradient, before the fade (halEroGullies), unanchored and in float: the carve and
/// the slope the ladder leaves. Per point two float4s: (x, y, z, footprint), (gradient xyz km per radian, world); xyz is
/// the unit direction. Out (delta km, the slope left xyz) — so a test can set the slope an octave forwards beside a central
/// difference of the octave's own carve, which parity with the twin cannot check when both sides share a sign.
kernel void halogen_gully_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float4* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    float3 left;
    float d = halEroGullies(worlds[int(b.w)], a.xyz, a.xyz, false, a.w, b.xyz, false, left);
    out[i] = float4(d, left);
}

/// The march's step cap for each pixel size: in pix[i], out halMaxStepsFor(pix[i]).
kernel void halogen_cap_probe(constant int& n [[buffer(0)]], device const float* pix [[buffer(1)]], device int* out [[buffer(2)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = halMaxStepsFor(pix[i]);
}

/// The terrain's shell for each world: out (halShell(W).x, halShell(W).y), the floor and the top in planet radii.
kernel void halogen_shell_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device float2* out [[buffer(2)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = halShell(worlds[i]);
}

/// The dropped slope for each point: in two float4s, (x, y, z, fp) a unit direction and a footprint, (world, 0, 0, 0);
/// out halDroppedSlope.
kernel void halogen_dropped_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i];
    out[i] = halDroppedSlope(worlds[int(in[2 * i + 1].x)], a.xyz, a.w);
}

/// The df64 primitives on pairs (a, b): out (TwoSum hi, lo, TwoProd hi, lo), (a/b hi, lo, √a hi, lo).
kernel void halogen_df_probe(constant int& n [[buffer(0)]], device const float2* in [[buffer(1)]], device float4* out [[buffer(2)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float a = in[i].x, b = in[i].y;
    out[2 * i] = float4(dfTwoSum(a, b), dfTwoProd(a, b));
    out[2 * i + 1] = float4(dfDiv(float2(a, 0.f), float2(b, 0.f)), dfSqrt(float2(a, 0.f)));
}

/// The air at a point (HalogenAirTests). Per sample two float4s: (altitude km, zenith cosine μ, the Cl₂ column N in
/// 10²⁰ cm⁻², the Rayleigh depth τR at 550 nm), (world, the source colour rgb that halCl2Light carries, in linear sRGB).
/// Out six float4s: (the density as a column per planet radius, the slant column to space at μ, the temperature K, the
/// Cl₂ scale height km); the three tables' transmittance of (N, τR) — rgb-flat, xyz-flat, xyz-rayleigh; then
/// halCl2Light of the source at (N, τR), flat and then Rayleigh-weighted. The column and the transmittance take their
/// (N, τR) from the input rather than from each other, so a test can ask for a table at a column it names.
kernel void halogen_air_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float4* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.x)];
    float altKm = a.x, mu = a.y, N = a.z, tauR = a.w;
    out[6 * i] = float4(halCl2Density(W, altKm), halCl2Column(W, altKm, mu), halTempK(W, altKm), halCl2ScaleKm(W, altKm));
    out[6 * i + 1] = float4(halCl2T(W, N, tauR, 0), 0.f);
    out[6 * i + 2] = float4(halCl2T(W, N, tauR, 1), 0.f);
    out[6 * i + 3] = float4(halCl2T(W, N, tauR, 2), 0.f);
    out[6 * i + 4] = float4(halCl2Light(W, b.yzw, N, tauR, false), 0.f);
    out[6 * i + 5] = float4(halCl2Light(W, b.yzw, N, tauR, true), 0.f);
}

/// The air's own constants, for the parity tests: the triple point, the liquid fit's A, B and C, the fusion enthalpy,
/// the gas constant, the blocked-column sentinel, the quadrature's panels and nodes; then the two colour matrices,
/// row-major as MographLook writes them (xyz → linear sRGB, then its inverse); then the camera-side guard. n = 28.
kernel void halogen_airconst_probe(constant int& n [[buffer(0)]], device float* out [[buffer(1)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    int k = int(i);
    if (k < 9) {
        out[k] = k == 0 ? halCl2TripleT : k == 1 ? halCl2A : k == 2 ? halCl2B : k == 3 ? halCl2C
            : k == 4 ? halCl2DhFus : k == 5 ? halRGas : k == 6 ? halColumnBlocked
            : k == 7 ? float(halColumnPanels) : float(halColumnNodes);
        return;
    }
    if (k == 27) { out[k] = halCl2Guard; return; }
    int j = (k - 9) % 9;                                     // row-major: the matrix's row j/3, column j%3
    out[k] = (k < 18 ? halXyzToSrgb : halSrgbToXyz)[j % 3][j / 3];
}

/// The valley gas pool at a direction (HalogenPoolTests). Per point two float4s: (unit direction xyz, an altitude km),
/// (world, 0, 0, 0); out (top km, thickness km, the pool's own vertical column from that altitude to its top in
/// 10²⁰ cm⁻², what the wet weight leaves of it — halPoolFade), all zero where no pool stands.
kernel void halogen_pool_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.x)];
    float4 pool = halPoolAt(W, lakes, normalize(a.xyz));
    if (!(pool.x > halNoLake * .5f)) { out[i] = float4(0.f); return; }
    out[i] = float4(pool.x, pool.y, halPoolColumnUp(W, pool, a.w), halPoolFade(pool));
}

/// The repro's dispatch (fix round 1, I2). Per point two float4s: (unit direction, footprint), (to the star, mode), and
/// the star's angular radius in a third's x: the point on the ground (unanchored), its normal halNormal's; mode 0 the
/// shipped halSoftShadow, 1 halSoftShadowBranchedRepro, 2 the repro with its early exit. Out (the star's visible fraction, the binding distance, 1 where
/// the repro took its refine, 0).
kernel void halogen_shadow_repro_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[3 * i], b = in[3 * i + 1], c = in[3 * i + 2];
    constant World& W = worlds[0];
    float3 q = normalize(a.xyz), l = normalize(b.xyz);
    float hKm = halHeightKmF(W, lakes, q, q, false, a.w, true);
    float3 p = q * (1.f + hKm / W.phys[0].x);
    float3 N = halNormal(W, lakes, p, false, a.w);
    float occ;
    bool refined = false;
    float S = b.w > .5f ? halSoftShadowBranchedRepro(W, lakes, p, false, q, N, l, c.x, a.w, b.w > 1.5f, occ, refined)
                        : halSoftShadow(W, lakes, p, false, q, N, l, c.x, a.w, occ);
    out[i] = float4(S, occ, refined ? 1.f : 0.f, 0.f);
}
