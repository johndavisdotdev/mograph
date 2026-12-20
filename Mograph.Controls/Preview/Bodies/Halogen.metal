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

// the layers' seeds (offsets of the integer lattice)
constant int halLProv = 0, halLBelt = 1, halLRiftBelt = 2, halLRift = 3, halLStep = 4, halLDip = 5, halLRidge = 6,
    halLDetail = 7, halLWarp = 8, halLErode = 11, halLDome = 12, halLBranch = 13;
constant int halLGully = 14;               // the erosion filter's own lattice offset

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
constant int halEroOctaves = 5;            // the published default, over 48 → 2.8 km
constant float halEroGain = .5f;           // the published gain, with the ladder's own lacunarity 2.03
constant float halEroLift = -.65f;         // the lift/carve magnitude; negative carves, read as an offset (see the twin)
constant float halEroPhase = 6.2831855f;   // one stripe per cell
constant float halEroDepth = .15f;         // the first octave's amplitude, as a fraction of its wavelength times the slope
constant float halEroSlopeFull = .35f;     // the slope the amplitude saturates at (19.3°)
constant float halEroBasinKm = 1.5f;       // the basin depth that suppresses the gullies entirely
constant float halEroFloorKm = 4.f;        // the base-level guard: the rock under the ground that the carve needs
constant float halEroTaper = 3.f;          // the cost taper: an octave goes once its relief is under this many footprints
constant int halEroDepthStep = 4;          // the basin-depth plane's cells, in lake-map cells (3600×1800 → 900×450)
constant float halEroGradFp = .0115f;      // the footprint the gradient's own field is band-limited to (38.9 km)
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
    float step, float dip, float erode, float ridge, float detail, thread float& landKm) {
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
    return h + rough * detail;
}

/// halCompose in df64 (the detail sum in float), line for line.
static float2 halComposeD(constant World& W, float fp, float2 prov, float2 belt, float2 riftBelt, float2 rift, float2 branch,
    float2 dome, float2 step, float2 dip, float2 erode, float2 ridge, float detail, thread float& landKm) {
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
    return dfAdd(h, dfMulF(rough, detail));
}

/// halCompose for the erosion filter's gradient: the land's height and, beside it, its analytic gradient with respect to
/// q, by the chain rule through every expression. Neither the strata nor the detail are in it — the detail is not land,
/// and the strata have faded to nothing by the footprint this field is read at (see HalogenErosion.GradFp), so leaving
/// them out is not an approximation. HalogenTerrain.ComposeGrad.
static float halComposeG(constant World& W, float prov, float belt, float riftBelt, float rift, float branch, float dome,
    float erode, float ridge, float3 gProv, float3 gBelt, float3 gRiftBelt, float3 gRift, float3 gBranch, float3 gDome,
    float3 gErode, float3 gRidge, thread float3& grad) {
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
    float a1 = d1 - 2.f * max(erode, 0.f);
    float c1 = 1.f - smoothstep(.3f, 1.f, a1);
    float3 gc1 = (gd1 - (erode > 0.f ? gErode * 2.f : float3(0.f))) * -halSmoothD(.3f, 1.f, a1);
    float near = 1.f - smoothstep(1.f, 2.5f, d1);
    float3 gnear = gd1 * -halSmoothD(1.f, 2.5f, d1);
    float tau = .05f * (.5f + near);
    float u = abs(branch) / tau;
    float c2 = .65f * near * (1.f - smoothstep(.2f, 1.f, u));
    float3 gc2 = gnear * (.65f * (1.f - smoothstep(.2f, 1.f, u)))
        + (gBranch * ((branch < 0.f ? -1.f : 1.f) / tau) + gnear * (-u * .05f / tau)) * (-.65f * near * halSmoothD(.2f, 1.f, u));
    float cm = max(c1, c2);
    float c = cm * rm;
    float3 gc = (c1 >= c2 ? gc1 : gc2) * rm + grm * cm;
    float hUncut = h;
    h = mix(h, -depth, c);
    grad = gh * (1.f - c) + gc * (-depth - hUncut);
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
        sDome = halLayer(seed, halLDome), sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge);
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
    float ridge = 0.f, ridgeW = 1.f, ridgeA = 1.f, ridgeN = 0.f;
    float3 gProv = 0.f, gBelt = 0.f, gRiftBelt = 0.f, gRift = 0.f, gBranch = 0.f, gDome = 0.f, gErode = 0.f, gRidge = 0.f;
    float3 gRidgeW = 0.f;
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
            gRidgeW = 2.f * r2 <= 1.f ? dr2 * 2.f : float3(0.f);
            ridgeW = 2.f * r2 > 1.f ? 1.f : 2.f * r2; ridgeA *= .5f;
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
    landKm = halComposeG(W, prov, belt, riftBelt, rift, branch, dome, erode, ridgeN > 0.f ? ridge / ridgeN : 0.f,
        gProv, gBelt, gRiftBelt, gRift, gBranch, gDome, gErode, gRidge, grad);
    return grad;
}

/// One gully octave's eight cells: the extruded sine's cosine half (the height offset) and sine half (the slope change),
/// each cell's phase measured from its own random pivot and the eight blended by the lattice's own quintic weights — the
/// published filter's smooth neighbour blend, with the lattice supplying it. HalogenErosion.Cells.
static void halEroCells(int3 cell, float3 o, float3 across, uint s, thread float& cs, thread float& sn) {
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
        cs += w * cos(phi); sn += w * sin(phi);
    }
}

/// Gully octave j's amplitude (km) and its weight. The weight is two laws multiplied: the band limit every octave of
/// this terrain fades by, which keeps the field one function of the footprint, and the taper, which drops an octave once
/// its own relief has fallen under halEroTaper footprints — the cost control, so the march pays for the filter only near
/// the ground. HalogenErosion.Amplitude, HalogenErosion.Weight.
static float halEroAmp(constant World& W, int j, float slope) {
    float lamKm = W.phys[0].x / halEroPowFrom;                        // octave halEroFrom's cell, in km
    float g = 1.f;
    for (int i = 0; i < j; i++) g *= halEroGain;
    return halEroDepth * min(slope, halEroSlopeFull) * lamKm * g;
}

static float halEroWeight(constant World& W, int j, float fp, float slope, bool taper) {
    float a = halEroAmp(W, j, slope);
    if (!(a > 0.f)) return 0.f;
    float fk = halEroPowFrom;
    for (int i = 0; i < j; i++) fk *= 2.03f;
    float band = clamp(2.f - fk * fp * 2.5f, 0.f, 1.f);
    return band * (taper ? clamp(2.f - halEroTaper * fp * W.phys[0].x / a, 0.f, 1.f) : 1.f);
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
/// buffer: lake.w is its offset, and it is the lake map decimated by halEroDepthStep, so a cell is 23.7 km. Zero where
/// the ground drains freely. HalogenErosion.PlaneKm.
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

/// The erosion delta (km) added to the base height at a unit direction q: the gradient pass, then the ladder of extruded
/// sines laid across it. Returns a change in height, never a height — and never a rise, because (1 − cos) is one-sided,
/// which is what makes a V-valley instead of a corrugation. HalogenErosion.DeltaKm.
/// Not inlined, for the same reason halHeightKmF is not.
__attribute__((noinline)) static float halEroDelta(constant World& W, device const float* lakes, float3 q, float3 dq,
    bool anchored, float fp, float landKm, bool taper) {
    float fade = halEroFade(halEroDepthAt(W, lakes, q), landKm + W.phys[2].y + 1.f);
    if (fade <= 0.f) return 0.f;
    float soft;
    float3 g0 = halEroGrad(W, q, dq, anchored, fp, soft);
    float3 grad = g0 - q * dot(q, g0);
    float slope = length(grad) / W.phys[0].x;
    if (!(slope > 0.f)) return 0.f;
    uint s = uint(int(floor(W.phys[3].x + .5f)) * 16 + halLGully);
    float3 g = grad;
    float delta = 0.f;
    for (int j = 0; j < halEroOctaves; j++) {
        float wk = halEroWeight(W, j, fp, slope, taper);
        if (wk <= 0.f) break;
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
        halEroCells(c, o, ta * (1.f / fk), s, cs, sn);
        delta += halEroLift * a * wk * (1.f - cs);
        // the slope this octave leaves, turned sideways for the next one: the published branching mechanism
        g += across * (halEroLift * a * wk * -halEroPhase * sn * fk);
    }
    return delta * fade;
}

/// The terrain height (km above the datum) in float, its detail faded at the footprint fp (planet radii). Unanchored, at
/// unit direction q; anchored, at the direction whose offset from the anchor's is dq.
/// Not inlined (nor halHeightKmD): the kernel reaches the heights from many places (the march's samples, for the frame
/// and for the shadow rays, and the normal's three), and inlined copies of the 22 octaves took the Kerr kernel's pipeline
/// from 9 s to 274 s to compile, cold; called, 16 s.
__attribute__((noinline)) static float halHeightKmF(constant World& W, device const float* lakes, float3 q, float3 dq,
        bool anchored, float fp, bool erode, bool taper) {
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sDip = halLayer(seed, halLDip), sStep = halLayer(seed, halLStep),
        sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch), sDome = halLayer(seed, halLDome),
        sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge), sDetail = halLayer(seed, halLDetail);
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
    float ridge = 0.f, ridgeW = 1.f, ridgeA = 1.f, ridgeN = 0.f, detailA = .3f;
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
        if (k >= 6) { detail += detailA * wk * halN(c, o, sDetail); detailA *= .55f; }
        f *= 2.03f;
    }
    float landKm;
    float km = halCompose(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, eroN, ridge / ridgeN, detail, landKm);
    if (!erode) return km;
    return km + halEroDelta(W, lakes, anchored ? normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + dq) : q, dq, anchored,
        fp, landKm, taper);
}

/// The anchored height (km, df64) at the direction whose offset from the anchor's is dq (df64): halHeightKmF line for
/// line, with every land octave's noise, the warp and the composition in df64 and the detail in float.
__attribute__((noinline)) static float2 halHeightKmD(constant World& W, device const float* lakes, HalD3 dq, float fp,
        bool erode, bool taper) {
    HAL_PRECISE
    int seed = int(floor(W.phys[3].x + .5f));
    uint sWarp = halLayer(seed, halLWarp), sProv = halLayer(seed, halLProv), sBelt = halLayer(seed, halLBelt),
        sRiftBelt = halLayer(seed, halLRiftBelt), sDip = halLayer(seed, halLDip), sStep = halLayer(seed, halLStep),
        sRift = halLayer(seed, halLRift), sBranch = halLayer(seed, halLBranch), sDome = halLayer(seed, halLDome),
        sErode = halLayer(seed, halLErode), sRidge = halLayer(seed, halLRidge), sDetail = halLayer(seed, halLDetail);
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
    float ridgeA = 1.f, ridgeN = 0.f, detailA = .3f, detail = 0.f;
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
            if (k >= 6) { detail += detailA * wk * halN(c, hd3Hi(o), sDetail); detailA *= .55f; }
        } else {
            detail += detailA * wk * halN(c, W.oct[k].frac.xyz + halTurned(k, dqHi), sDetail); detailA *= .55f;
        }
        f *= 2.03f;
    }
    float landKm;
    float2 km = halComposeD(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, eroN,
        dfDiv(ridge, float2(ridgeN, 0.f)), detail, landKm);
    if (!erode) return km;
    // the delta in float even here, exactly as the detail is: it is a difference of kilometres, not a position, and the
    // precision it needs is the precision of a height change (HalogenErosion's own note on this).
    float3 q = normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + dqHi);
    return dfAddF(km, halEroDelta(W, lakes, q, dqHi, true, fp, landKm, taper));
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
    if (halPrecise(anchored, fp)) return halHeightKmD(W, lakes, dq, fp, true, true);
    float3 q = hd3Hi(dq);
    return float2(halHeightKmF(W, lakes, q, q, anchored, fp, true, true), 0.f);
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
        return r - 1.f - halHeightKmF(W, lakes, p / r, p / r, false, fp, true, true) / R;
    }
    return halClearAnchored(W, lakes, o, d, t, fp);
}

/// March the ray o + d·t (planet radii; anchored, o is relative to the anchor) over [t0, t1] to the terrain: steps of
/// clearance/L, at least half the pixel footprint pix·t, up to halMaxStepsFor(pix); the first step that ends under the terrain
/// bisected 8 times, then a secant. Each sample's detail is faded at its own footprint. Returns whether it hit; t is the
/// hit (or t1).
static bool halMarchN(constant World& W, device const float* lakes, float3 o, float3 d, float t0, float t1, bool anchored,
        float pix, thread float& t, thread int& steps) {
    float ta = t0, ga = halClear(W, lakes, o, d, ta, anchored, pix * ta);
    steps = 0;
    if (ga <= 0.f) { t = ta; return true; }
    int cap = halMaxStepsFor(pix);
    while (ta < t1 && steps < cap) {
        float tb = min(ta + max(ga / halSlopeBound, pix * ta * .5f), t1);
        float gb = halClear(W, lakes, o, d, tb, anchored, pix * tb);
        steps++;
        if (gb <= 0.f) {
            for (int i = 0; i < 8; i++) {
                float tm = .5f * (ta + tb), gm = halClear(W, lakes, o, d, tm, anchored, pix * tm);
                if (gm > 0.f) { ta = tm; ga = gm; } else { tb = tm; gb = gm; }
            }
            t = ta + (tb - ta) * ga / (ga - gb);
            return true;
        }
        ta = tb; ga = gb;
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

/// The slope the detail octaves the footprint has faded out would have carried, root mean square. Folded into the
/// shading's roughness, so relief that is too fine to draw is still seen as roughness instead of turning glassy — and so
/// nothing shimmers at the footprint where it fades. The detail's own roughness multiplier (.6 to 1.2 in halCompose) is
/// taken as 1 here: the shading does not recompute the massif and canyon masks for it.
static float halDroppedSlope(constant World& W, float fp) {
    float R = W.phys[0].x, f = 1.f, a = .3f, s2 = 0.f;
    for (int k = 0; k < halOctaves; k++) {
        if (k >= 6) {
            float wk = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
            float g = a * f / R;                                  // the octave's own slope (km per km)
            s2 += (1.f - wk) * (1.f - wk) * g * g;
            a *= .55f;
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


// ── probes (HalogenTerrainTests): Halogen.metal compiled on its own, after HalogenProbe.metal's copy of the structs ──

/// Heights (km, as hi + lo). Per point two float4s: (x, y, z, footprint), (anchored, world, mode, erosion); xyz is the
/// unit direction, or anchored the point relative to its world's anchor. Mode 0: as the march chooses (df64 where
/// anchored and the footprint is under halPreciseFp); 1: float; 2: df64. Erosion 0: on, tapered — what the march reads;
/// 1: off, the base field alone; 2: on, untapered, as HalogenLakes reads it.
kernel void halogen_height_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float2* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.y)];
    int ero = int(b.w);
    bool erode = ero != 1, taper = ero != 2;
    if (b.x < .5f) { out[i] = float2(halHeightKmF(W, lakes, a.xyz, a.xyz, false, a.w, erode, taper), 0.f); return; }
    HalD3 dq;
    halAnchorFrameD(W, hd3(a.xyz), dq);
    int mode = int(b.z);
    bool precise = mode == 2 || (mode == 0 && halPrecise(true, a.w));
    out[i] = precise ? halHeightKmD(W, lakes, dq, a.w, erode, taper)
        : float2(halHeightKmF(W, lakes, hd3Hi(dq), hd3Hi(dq), true, a.w, erode, taper), 0.f);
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
/// fourteen (halEroFrom … halEroPowFrom, halLGully). n = 335.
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
        : i == 328 ? halEroFloorKm : i == 329 ? halEroTaper : i == 330 ? float(halEroDepthStep) : i == 331 ? halEroGradFp
        : i == 332 ? halEroRidgeSoft : i == 333 ? halEroPowFrom : float(halLGully);
}

/// The lake map as the shader reads it. Per point two float4s: (x, y, z, 0) a unit direction, (world, 0, 0, 0); out
/// (level km, frozen, has a lake, the cell read). Frozen where the air at the lake's own level is below chlorine's
/// triple point — that is, where the level is above the world's frost line, phys[1].w.
/// Its own kernel rather than an output on halogen_height_probe: that one's float2 stride and its buffer arguments are
/// read by six of HalogenTerrainTests' tests, and the lakes buffer is nothing to do with a height.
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
    float groundKm = (length(p) - 1.f) * W.phys[0].x;                   // the sample point's own altitude stands in for the ground
    float lat = asin(clamp(q.z, -1.f, 1.f)), lon = atan2(q.y, q.x);
    if (lon < 0.f) lon += 2.f * M_PI_F;
    int j = clamp(int(floor((lat + M_PI_F * .5f) * (float(W.lake.z) / M_PI_F))), 0, W.lake.z - 1);
    int c = clamp(int(floor(lon * (float(W.lake.y) / (2.f * M_PI_F)))), 0, W.lake.y - 1);
    out[i] = float4(map ? level : 0.f, map && halFrozen(W, level) ? 1.f : 0.f, map && level > groundKm ? 1.f : 0.f,
        float(j * W.lake.y + c));
}

/// The land's analytic gradient and the field it is the gradient of (halEroGrad), and the erosion delta beside them
/// (halEroDelta). Per point two float4s: (x, y, z, footprint), (anchored, world, taper, 0); xyz is the unit direction,
/// or anchored the point relative to its world's anchor. Out (gradient km per radian, the soft land height km); and in
/// the second float4, (the tangential gradient's length, the delta km, the basin depth km, the fade).
kernel void halogen_grad_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float* lakes [[buffer(2)]], device const float4* in [[buffer(3)]], device float4* out [[buffer(4)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.y)];
    bool anchored = b.x > .5f;
    float3 q = a.xyz, dq = a.xyz;
    if (anchored) {
        HalD3 d;
        halAnchorFrameD(W, hd3(a.xyz), d);
        dq = hd3Hi(d);
        q = normalize(W.anchor.xyz * rsqrt(1.f + W.anchor.w) + dq);
    }
    float soft;
    float3 g = halEroGrad(W, q, dq, anchored, a.w, soft);
    float3 gt = g - q * dot(q, g);
    float depthKm = halEroDepthAt(W, lakes, q);
    // the delta as the heights take it: the difference the filter makes to the one field, so the land height the fade
    // reads is the real one and not the gradient field's own
    float on = halHeightKmF(W, lakes, q, dq, anchored, a.w, true, b.z > .5f);
    float off = halHeightKmF(W, lakes, q, dq, anchored, a.w, false, true);
    out[2 * i] = float4(g, soft);
    out[2 * i + 1] = float4(length(gt), on - off, depthKm, length(g) / max(length(gt), 1e-30f));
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

/// The df64 primitives on pairs (a, b): out (TwoSum hi, lo, TwoProd hi, lo), (a/b hi, lo, √a hi, lo).
kernel void halogen_df_probe(constant int& n [[buffer(0)]], device const float2* in [[buffer(1)]], device float4* out [[buffer(2)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float a = in[i].x, b = in[i].y;
    out[2 * i] = float4(dfTwoSum(a, b), dfTwoProd(a, b));
    out[2 * i + 1] = float4(dfDiv(float2(a, 0.f), float2(b, 0.f)), dfSqrt(float2(a, 0.f)));
}
