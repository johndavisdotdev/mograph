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
    float step, float dip, float erode, float ridge, float detail) {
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
    return h + rough * detail;
}

/// halCompose in df64 (the detail sum in float), line for line.
static float2 halComposeD(constant World& W, float fp, float2 prov, float2 belt, float2 riftBelt, float2 rift, float2 branch,
    float2 dome, float2 step, float2 dip, float2 erode, float2 ridge, float detail) {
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
    return dfAdd(h, dfMulF(rough, detail));
}

/// The terrain height (km above the datum) in float, its detail faded at the footprint fp (planet radii). Unanchored, at
/// unit direction q; anchored, at the direction whose offset from the anchor's is dq.
/// Not inlined (nor halHeightKmD): the kernel reaches the heights from many places (the march's samples, for the frame
/// and for the shadow rays, and the normal's three), and inlined copies of the 22 octaves took the Kerr kernel's pipeline
/// from 9 s to 274 s to compile, cold; called, 16 s.
__attribute__((noinline)) static float halHeightKmF(constant World& W, float3 q, float3 dq, bool anchored, float fp) {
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
    float prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, step = 0.f, dip = 0.f, erode = 0.f, detail = 0.f;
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
        if (k == 6 || k == 7) erode += wk * halN(c, o, sErode) * (k == 6 ? 1.f / 1.5f : .5f / 1.5f);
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
    return halCompose(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, erode, ridge / ridgeN, detail);
}

/// The anchored height (km, df64) at the direction whose offset from the anchor's is dq (df64): halHeightKmF line for
/// line, with every land octave's noise, the warp and the composition in df64 and the detail in float.
__attribute__((noinline)) static float2 halHeightKmD(constant World& W, HalD3 dq, float fp) {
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
    float2 prov = 0.f, belt = 0.f, riftBelt = 0.f, rift = 0.f, branch = 0.f, dome = 0.f, step = 0.f, dip = 0.f, erode = 0.f;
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
            if (k == 6 || k == 7) erode = dfAdd(erode, dfMulF(dfMulF(halND(c, o, sErode), wk), k == 6 ? 1.f / 1.5f : .5f / 1.5f));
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
    return halComposeD(W, fp, prov, belt, riftBelt, rift, branch, dome, step, dip, erode, dfDiv(ridge, float2(ridgeN, 0.f)), detail);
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
static float2 halHeightAt(constant World& W, HalD3 dq, bool anchored, float fp) {
    HAL_PRECISE
    if (halPrecise(anchored, fp)) return halHeightKmD(W, dq, fp);
    float3 q = hd3Hi(dq);
    return float2(halHeightKmF(W, q, q, anchored, fp), 0.f);
}

/// halClear's anchored part: the point o + d·t formed and its clearance taken in df64.
static float halClearAnchored(constant World& W, float3 o, float3 d, float t, float fp) {
    HAL_PRECISE
    HalD3 p = HalD3{dfAddF(dfTwoProd(d.x, t), o.x), dfAddF(dfTwoProd(d.y, t), o.y), dfAddF(dfTwoProd(d.z, t), o.z)};
    HalD3 dq;
    float2 alt = halAnchorFrameD(W, p, dq);
    float2 g = dfSub(alt, dfDiv(halHeightAt(W, dq, true, fp), float2(W.phys[0].x, 0.f)));
    return g.x + g.y;
}

/// The clearance over the terrain (altitude less height, planet radii) of the ray's point o + d·t (anchored, o is
/// relative to the anchor and the point is formed in df64), the detail faded at footprint fp.
static float halClear(constant World& W, float3 o, float3 d, float t, bool anchored, float fp) {
    float R = W.phys[0].x;
    if (!anchored) {
        float3 p = o + d * t;
        float r = length(p);
        return r - 1.f - halHeightKmF(W, p / r, p / r, false, fp) / R;
    }
    return halClearAnchored(W, o, d, t, fp);
}

/// March the ray o + d·t (planet radii; anchored, o is relative to the anchor) over [t0, t1] to the terrain: steps of
/// clearance/L, at least half the pixel footprint pix·t, up to halMaxStepsFor(pix); the first step that ends under the terrain
/// bisected 8 times, then a secant. Each sample's detail is faded at its own footprint. Returns whether it hit; t is the
/// hit (or t1).
static bool halMarchN(constant World& W, float3 o, float3 d, float t0, float t1, bool anchored, float pix, thread float& t, thread int& steps) {
    float ta = t0, ga = halClear(W, o, d, ta, anchored, pix * ta);
    steps = 0;
    if (ga <= 0.f) { t = ta; return true; }
    int cap = halMaxStepsFor(pix);
    while (ta < t1 && steps < cap) {
        float tb = min(ta + max(ga / halSlopeBound, pix * ta * .5f), t1);
        float gb = halClear(W, o, d, tb, anchored, pix * tb);
        steps++;
        if (gb <= 0.f) {
            for (int i = 0; i < 8; i++) {
                float tm = .5f * (ta + tb), gm = halClear(W, o, d, tm, anchored, pix * tm);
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

static bool halMarch(constant World& W, float3 o, float3 d, float t0, float t1, bool anchored, float pix, thread float& t) {
    int steps;
    return halMarchN(W, o, d, t0, t1, anchored, pix, t, steps);
}

/// The terrain's outward normal at p (on it; anchored, relative to the anchor) and the curvature of its height there,
/// from the height's central differences a footprint apart — at least 1 mm where the height is df64, 10 cm where it is
/// anchored float, 10 m unanchored. Central, not one-sided: the twin's normal is the central difference, so this is the
/// same definition on both sides, and a one-sided slope is out by half the second derivative times the step, which on the
/// finest strata band was most of the degree the parity test allows.
/// The curvature is the Laplacian over the same stencil, scaled by the footprint (so it is dimensionless and about the
/// same size at every scale, and a material mask reads alike from orbit and from the ground): under 0 in a hollow, over 0
/// on an edge.
static float3 halNormalCurv(constant World& W, float3 p, bool anchored, float fp, thread float& curv,
    thread HalD3& dq, thread float3& qOut, thread float& hKm) {
    HAL_PRECISE
    float R = W.phys[0].x;
    float3 q;
    if (anchored) { halAnchorFrameD(W, hd3(p), dq); q = normalize(W.anchor.xyz + p); }
    else { q = normalize(p); dq = hd3(q); }
    qOut = q;
    float3 e1 = normalize(cross(q, abs(q.x) < .9f ? float3(1, 0, 0) : float3(0, 1, 0))), e2 = cross(q, e1);
    float eps = max(fp, halPrecise(anchored, fp) ? 3e-10f : anchored ? 3e-8f : 3e-6f);
    float2 h0 = halHeightAt(W, dq, anchored, fp);
    float2 p1 = halHeightAt(W, hd3Add(dq, hd3(e1 * eps)), anchored, fp);
    float2 m1 = halHeightAt(W, hd3Add(dq, hd3(e1 * -eps)), anchored, fp);
    float2 p2 = halHeightAt(W, hd3Add(dq, hd3(e2 * eps)), anchored, fp);
    float2 m2 = halHeightAt(W, hd3Add(dq, hd3(e2 * -eps)), anchored, fp);
    float2 d1 = dfSub(p1, m1), d2 = dfSub(p2, m2);
    curv = (dfSub(dfAdd(p1, m1), dfMulF(h0, 2.f)).x + dfSub(dfAdd(p2, m2), dfMulF(h0, 2.f)).x) / (R * eps);
    hKm = h0.x + h0.y;
    float r = 1.f + h0.x / R;
    return normalize(r * q - (d1.x + d1.y) / (2.f * R * eps) * e1 - (d2.x + d2.y) / (2.f * R * eps) * e2);
}

static float3 halNormal(constant World& W, float3 p, bool anchored, float fp) {
    float curv, hKm; HalD3 dq; float3 q;
    return halNormalCurv(W, p, anchored, fp, curv, dq, q, hKm);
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

/// Heights (km, as hi + lo). Per point two float4s: (x, y, z, footprint), (anchored, world, mode, 0); xyz is the unit
/// direction, or anchored the point relative to its world's anchor. Mode 0: as the march chooses (df64 where anchored
/// and the footprint is under halPreciseFp); 1: float; 2: df64.
kernel void halogen_height_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float2* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    constant World& W = worlds[int(b.y)];
    if (b.x < .5f) { out[i] = float2(halHeightKmF(W, a.xyz, a.xyz, false, a.w), 0.f); return; }
    HalD3 dq;
    halAnchorFrameD(W, hd3(a.xyz), dq);
    int mode = int(b.z);
    bool precise = mode == 2 || (mode == 0 && halPrecise(true, a.w));
    out[i] = precise ? halHeightKmD(W, dq, a.w) : float2(halHeightKmF(W, hd3Hi(dq), hd3Hi(dq), true, a.w), 0.f);
}

/// Normals (halNormal). Per point two float4s: (x, y, z, footprint), (anchored, world, 0, 0); xyz is a point on or near
/// the ground (its direction is what counts), or anchored that point relative to its world's anchor; out (normal, 0).
kernel void halogen_normal_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float4* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[2 * i], b = in[2 * i + 1];
    out[i] = float4(halNormal(worlds[int(b.y)], a.xyz, b.x > .5f, a.w), 0.f);
}

/// Marches. Per ray three float4s: (o, t0), (d, t1), (pix, anchored, world, 0); out (t, hit, steps, 0).
kernel void halogen_march_probe(constant int& n [[buffer(0)]], constant World* worlds [[buffer(1)]],
    device const float4* in [[buffer(2)]], device float4* out [[buffer(3)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    float4 a = in[3 * i], b = in[3 * i + 1], c = in[3 * i + 2];
    constant World& W = worlds[int(c.z)];
    float t; int steps;
    bool hit = halMarchN(W, a.xyz, b.xyz, a.w, b.w, c.y > .5f, c.x, t, steps);
    out[i] = float4(t, hit ? 1.f : 0.f, float(steps), 0.f);
}

/// halTurn, row-major (9 floats); halTurnPow (22 × 9); halTurnPowLo (11 × 9); then halSlopeBound, halMaxSteps,
/// halPreciseFp, halBasePix, halMaxStepsCeil.
kernel void halogen_turn_probe(constant int& n [[buffer(0)]], device float* out [[buffer(1)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = i < 9 ? halTurn[i % 3][i / 3]
        : i < 207 ? halTurnPow[(i - 9) / 9][(i - 9) % 9]
        : i < 306 ? halTurnPowLo[(i - 207) / 9][(i - 207) % 9]
        : i == 306 ? halSlopeBound : i == 307 ? float(halMaxSteps) : i == 308 ? halPreciseFp
        : i == 309 ? halBasePix : i == 310 ? float(halMaxStepsCeil)
        : i == 311 ? halStrataKm : i == 312 ? halStrataDip : i == 313 ? halStrataHard : i == 314 ? halStrataAmp
        : i == 315 ? float(halStrataOcts) : i == 316 ? halStrataFade : i == 317 ? halStrataGateLo
        : i == 318 ? halStrataGateHi : halNoLake;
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
