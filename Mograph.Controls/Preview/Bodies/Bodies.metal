// ── Star and planet looks ─────────────────────────────────────────────────────────────────────
// Spliced into Kerr.metal before the kernel (at @@BODIES@@). A look rides on a mesh instance: it is drawn as the exact
// sphere about that mesh's origin, in the mesh's own (object) space, so it is wherever the mesh is at the moment the
// light being traced left it (the motion history), turns with the mesh, and is lensed like everything else. Lengths
// inside are in units of the body's radius. The planet's air here is the twin of Atmosphere.cs (tested there).

/// What a look needs of the ray being traced: the camera, the pixel's angle, the film time, the pixel, and whether this
/// is the ray's first step (it starts at the camera).
struct LookCtx { float3 cam; float pix; float time; uint2 gid; bool first; };

/// A look's body when the light left it: world↔object transforms, world centre and radius.
struct LookBody { float4x4 w2o, o2w; float3 c; float rad; };
static LookBody lookBody(constant Look& L, Refs R) {
    LookBody b; instAt(L.info.x, R.tEmit, R, b.w2o, b.o2w);
    b.c = (b.o2w * float4(0.f, 0.f, 0.f, 1.f)).xyz; b.rad = L.a.x * length(b.o2w[0].xyz);
    return b;
}
/// The segment a→b in a body's object space scaled to its radius: o + t d, t the segment's own parameter.
static void lookSpace(constant Look& L, LookBody b, float3 a, float3 bb, thread float3& o, thread float3& d) {
    o = (b.w2o * float4(a, 1.f)).xyz / L.a.x; d = (b.w2o * float4(bb - a, 0.f)).xyz / L.a.x;
}
/// Where o + t d meets the sphere |x| = r (t0 ≤ t1), without cancellation.
static bool lkSphere(float3 o, float3 d, float r, thread float& t0, thread float& t1) {
    float A = dot(d, d), B = dot(o, d), C = dot(o, o) - r * r, D = B * B - A * C;
    if (D <= 0.f || A <= 0.f) return false;
    float q = -(B + (B >= 0.f ? 1.f : -1.f) * sqrt(D));
    float x0 = q / A, x1 = q != 0.f ? C / q : x0;
    t0 = min(x0, x1); t1 = max(x0, x1);
    return true;
}
/// How far out a look has anything to draw (body radii): a planet's air, or a halogen planet's terrain shell where it
/// reaches higher.
static float lookOuter(constant Look& L, Refs R) {
    if (L.info.y == 2) return max(max(L.a.z, 1.f), L.info.w >= 0 ? halShell(R.worlds[L.info.w]).y : 1.f);
    return L.d.x > 0.f ? 3.f : 1.f + 12.f * L.c.w;
}

// ── noise ──
static float lkNoise(float3 p) { return vnoise(p); }
/// Each octave turned (and scaled by about 2), so value noise's lattice never lines up between octaves.
constant float3x3 lkTurn = float3x3(float3(.00f, 1.6f, 1.2f), float3(-1.6f, .72f, -.96f), float3(-1.2f, -.96f, 1.28f)) * (2.03f / 2.f);
/// fBm of value noise from frequency f0 over n octaves; octaves whose wavelength nears the pixel footprint fp fade to
/// their mean, so detail goes down to the pixel and no further at any distance.
static float lkFbm(float3 p, float f0, int n, float fp, float gain) {
    float s = 0.f, a = 1.f, norm = 0.f, f = f0; float3 x = p * f0;
    for (int i = 0; i < n; i++) {
        float w = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        s += a * (w > 0.f ? mix(.5f, lkNoise(x + float(i) * 17.13f), w) : .5f);
        norm += a; a *= gain; f *= 2.03f; x = lkTurn * x;
    }
    return s / norm;
}
/// Ridged fBm (sharp crests), faded by footprint the same way.
static float lkRidged(float3 p, float f0, int n, float fp) {
    float s = 0.f, a = 1.f, norm = 0.f, f = f0, prev = 1.f; float3 x = p * f0;
    for (int i = 0; i < n; i++) {
        float w = clamp(2.f - f * fp * 2.5f, 0.f, 1.f);
        float r = 1.f - fabs(2.f * lkNoise(x + float(i) * 31.7f) - 1.f); r *= r;
        s += a * prev * mix(.35f, r, w); prev = clamp(r * 1.6f, 0.f, 1.f);
        norm += a; a *= .5f; f *= 2.03f; x = lkTurn * x;
    }
    return s / norm;
}

// ── the star ──
/// Convection cells: Voronoi cells (bright upflows) parted by dark lanes, the points drifting so cells form and fade.
/// Returns a zero-mean, roughly unit-RMS brightness pattern.
static float lkCells(float3 p, float t) {
    float3 i0 = floor(p); float f1 = 9.f, f2 = 9.f, id = 0.f;
    for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) {
        float3 c = i0 + float3(x, y, z); float3 h = h33(c);
        float3 j = .5f + .38f * sin(6.2831f * h + t * (.6f + .5f * h.zxy));
        float dd = length(p - c - j);
        if (dd < f1) { f2 = f1; f1 = dd; id = h13(c + 3.7f); } else if (dd < f2) f2 = dd;
    }
    // a granule is brightest at its centre (the upflow) and falls off into soft, narrow intergranular lanes
    float lane = smoothstep(0.f, .45f, f2 - f1);
    float dome = 1.f - .55f * f1 * f1;
    float g = sqrt(lane) * dome * (.8f + .4f * id) * (.8f + .4f * lkNoise(p * 2.3f + t * .2f));
    return (g - .55f) * 3.f;
}
/// Starspots: −1 umbra … 0 outside, and a facular ring around each (returned in y, 0–1).
static float2 lkSpots(float3 q, float fs, float prob, float seed) {
    float3 p = q * fs + seed * 1.37f; float3 i0 = floor(p);
    float best = 9.f; float3 dirv = 0.f;
    for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) {
        float3 c = i0 + float3(x, y, z);
        if (h13(c * 1.71f + 5.3f) > prob) continue;
        float rs = mix(.1f, .5f, pow(h13(c + 9.1f), 3.f));
        float3 dv = p - c - h33(c);
        // spots are ragged, not round: the radius wanders with direction
        float r = length(dv) / rs * (.8f + .45f * lkNoise(normalize(dv) * 3.f + c * 7.1f));
        if (r < best) { best = r; dirv = dv; }
    }
    if (best >= 2.f) return 0.f;
    // penumbral filaments: radial streaks
    float ang = atan2(dirv.y, dirv.x) + dirv.z * 2.f;
    float fil = .75f + .5f * lkNoise(float3(ang * 9.f, best * 2.f, seed));
    float umbra = 1.f - smoothstep(.32f, .45f, best);
    float pen = 1.f - smoothstep(.85f, 1.f, best);
    float s = -(umbra + (1.f - umbra) * pen * .42f * fil);
    float fac = smoothstep(.95f, 1.15f, best) * (1.f - smoothstep(1.3f, 2.f, best));
    return float2(s, fac);
}
/// A blackbody channel's brightness at T relative to Teff (x = c₂/(λ Teff)).
static float3 lkPlanckRatio(float3 x, float Teff, float T) { return (exp(x) - 1.f) / (exp(x * Teff / max(T, 500.f)) - 1.f); }

/// The photosphere seen at q (unit, object space) from direction V: limb darkening, granules, spots and faculae.
static float3 starSurface(constant Look& L, float3 q, float3 V, float fp, float time) {
    float mu = clamp(dot(q, V), 0.f, 1.f), u = 1.f - mu;
    float3 limb = max(1.f - L.f.xyz * u - L.g.xyz * u * u, 0.f);
    float Teff = L.a.z, seed = L.a.y;
    float fg = 1.f / max(L.b.y, 1e-6f);                       // granules per radius
    float tt = time * L.b.z * .35f;
    // granulation, fading to its mean where cells are smaller than the pixel; corrugation softens it at the limb
    float wg = clamp(1.6f - fp * fg * 1.6f, 0.f, 1.f);
    float dT = 0.f;
    float2 sp0 = lkSpots(q, 5.f, clamp(L.b.w * 1.2f, 0.f, 1.f), seed);
    float calm = 1.f + .85f * sp0.x;                           // the strong field in a spot stops convection
    if (wg > 0.f) dT += L.b.x * wg * calm * lkCells(q * fg + seed, tt) * (.35f + .65f * sqrt(mu));
    // the supergranular network: cells ~25× larger, its lanes faintly bright (magnetic network)
    float fsg = fg / 25.f; float ws = clamp(1.6f - fp * fsg * 1.6f, 0.f, 1.f);
    if (ws > 0.f) dT += .07f * L.b.x * ws * -lkCells(q * fsg + seed * 2.1f, tt * .05f);
    // starspots at two scales, and faculae around them that show toward the limb
    float2 sp = sp0;
    float2 sp2 = lkSpots(q, 11.f, clamp(L.b.w * .4f, 0.f, 1.f), seed + 7.f);
    float spot = min(sp.x, sp2.x * .8f);
    dT += L.c.x * spot;
    dT += L.c.y * 90.f * max(sp.y, sp2.y * .6f) * pow(u, 1.5f) * (1.f + spot);
    // the photosphere's bulk mottling at the largest scales (giant cells), very faint
    dT += .15f * L.b.x * (lkFbm(q + seed, 3.f, 4, fp, .5f) - .5f) * 4.f;
    return L.e.xyz * limb * lkPlanckRatio(L.h.xyz, Teff, Teff + dT);
}

// ── the star's own flare (RHI-2044; the twin is StellarFlare.cs) ──
/// Davenport et al. 2014's white-light template at τ = (t − t_peak)/t½: 0 before τ = −1, 1 at the peak.
static float flareTemplate(float tau) {
    if (tau <= -1.f) return 0.f;
    if (tau <= 0.f) return max(0.f, 1.f + tau * (1.941f + tau * (-.175f + tau * (-2.246f + tau * -1.125f))));
    return .6890f * exp(-1.6f * tau) + .3030f * exp(-.2783f * tau);
}
/// The flare kernel's filling factor (its area over πR²) in the light that left the star at film time t.
static float flareX(constant Look& S, float t) { return S.d.w > 0.f ? S.d.w * flareTemplate((t - S.a.w) / max(S.d.z, 1e-3f)) : 0.f; }
/// Where the kernel sits, in the star's object space (latitude F.w, longitude G.w).
static float3 flareDir(constant Look& S) { return float3(cos(S.f.w) * cos(S.g.w), cos(S.f.w) * sin(S.g.w), sin(S.f.w)); }
/// The photosphere's radiance c at q with the kernel on it: a blackbody at T_flare (E.w), not limb-darkened, over a cap of
/// area X·πR² that replaces the photosphere under it. Below the pixel's footprint fp it spreads to the footprint keeping
/// its flux (a Gaussian of the same integral), so a kernel smaller than a pixel neither flickers nor vanishes.
static float3 starFlared(constant Look& L, float3 q, float fp, float t, float3 c) {
    float x = flareX(L, t);
    if (x <= 0.f) return c;
    float e2 = x + fp * fp;
    float3 dq = q - flareDir(L);
    float w = min(x / e2 * exp(-dot(dq, dq) / e2), 1.f);
    return mix(c, L.e.xyz * lkPlanckRatio(L.h.xyz, L.a.z, L.e.w), w);
}
/// The flux the star sends along `toward` (unit, world) relative to the quiet star, with the kernel as it was at film
/// time t (StellarFlare.Boost).
static float3 flareBoost(constant Look& S, LookBody sb, float3 toward, float t) {
    float x = flareX(S, t);
    if (x <= 0.f) return 1.f;
    float mu = dot(normalize((sb.o2w * float4(flareDir(S), 0.f)).xyz), toward);
    if (mu <= 0.f) return 1.f;
    float u = 1.f - mu;
    float3 limb = max(1.f - S.f.xyz * u - S.g.xyz * u * u, 0.f), mean = S.e.xyz * (1.f - S.f.xyz / 3.f - S.g.xyz / 6.f);
    return 1.f + x * mu * S.e.xyz * (lkPlanckRatio(S.h.xyz, S.a.z, S.e.w) - limb) / max(mean, 1e-20f);
}

/// The chromosphere (an Hα rim with spicules) and the faint corona, emitting along o + t d for t in [t0, t1].
static float3 starGlow(constant Look& L, float3 o, float3 d, float t0, float t1) {
    float hc = max(L.c.w, 1e-5f), chromo = L.c.z, corona = L.d.x;
    if (chromo <= 0.f && corona <= 0.f) return 0.f;
    float lum = dot(L.e.xyz, float3(.2126f, .7152f, .0722f));
    float3 halpha = float3(1.f, .1f, .16f) * lum;             // Hα 656 nm with a little Hβ and Ca II: deep pink-red
    float3 photo = L.e.xyz;                                   // the corona scatters the photosphere's own light
    float dl = length(d);
    float tc = clamp(-dot(o, d) / max(dot(d, d), 1e-20f), t0, t1);
    float3 sum = 0.f; float prev = t0;
    const int N = 10;
    for (int k = 1; k <= 2 * N; k++) {
        float s = k <= N ? 1.f - float(k) / N : float(k - N) / N;
        float t = k <= N ? tc - (tc - t0) * s * s : tc + (t1 - tc) * s * s;
        float dt = t - prev; if (dt <= 0.f) { prev = t; continue; }
        float3 x = o + d * (.5f * (prev + t)); prev = t;
        float r = length(x), h = max(r - 1.f, 0.f);
        float3 q = x / r;
        float spic = .55f + .9f * lkNoise(q * 900.f) * lkNoise(q * 230.f + 4.f);
        float jc = chromo * .07f / sqrt(hc / .0133f) * exp(-h / hc) * spic;
        float stream = .4f + 1.6f * pow(lkNoise(q * 3.f + float3(0.f, 0.f, r * .3f)), 3.f);
        float jk = corona * 2e-5f * pow(r, -5.f) * stream;
        sum += (halpha * jc + photo * jk) * dt * dl;
    }
    return sum;
}

// ── the planet's air (twin of Atmosphere.cs) ──
struct Air { float3 ray, mieS, mieE, oz; float top, hr, hm, g, ozc, ozw, ms; };
static Air airOf(constant Look& L) {
    Air a; a.ray = L.b.xyz; a.hr = L.b.w; a.mieS = L.c.xyz; a.hm = L.c.w; a.mieE = L.d.xyz; a.g = L.d.w; a.oz = L.e.xyz; a.ozc = L.e.w;
    a.ozw = L.f.x; a.top = L.a.z; a.ms = L.a.w; return a;
}
static float lkErfcx(float y) {
    if (y >= 2.5f) { float q = 1.f / (2.f * y * y); return (1.f - q * (1.f - 3.f * q * (1.f - 5.f * q * (1.f - 7.f * q)))) / (y * 1.7724539f); }
    float t = 1.f / (1.f + .3275911f * y);
    return t * (.254829592f + t * (-.284496736f + t * (1.421413741f + t * (-1.453152027f + t * 1.061405429f))));
}
/// ∫ exp(−(r(s) − 1)/H) ds to space from radius r along zenith cosine μ (Chapman); −1 when the ground is in the way.
static float lkDepth(float r, float mu, float H) {
    float x = r / H;
    if (mu >= 0.f) return H * exp(-(r - 1.f) / H) * sqrt(M_PI_F * x * .5f) * lkErfcx(sqrt(x * .5f) * mu);
    float r0 = r * sqrt(max(1.f - mu * mu, 0.f));
    if (r0 < 1.f) return -1.f;
    return H * (2.f * exp(-(r0 - 1.f) / H) * sqrt(M_PI_F * r0 / H * .5f) - exp(-(r - 1.f) / H) * sqrt(M_PI_F * x * .5f) * lkErfcx(sqrt(x * .5f) * -mu));
}
static float lkOzoneColumn(float h, float c, float w) {
    if (h <= c - w) return w;
    if (h >= c + w) return 0.f;
    float below = h < c ? (h - c + w) * (h - c + w) / (2.f * w) : w - (c + w - h) * (c + w - h) / (2.f * w);
    return w - below;
}
/// Transmittance to space from radius r along zenith cosine μ.
static float3 airTransmit(Air a, float r, float mu) {
    if (r >= a.top) return 1.f;
    float tr = lkDepth(r, mu, a.hr);
    if (tr < 0.f) return 0.f;
    float tm = lkDepth(r, mu, a.hm);
    float rl = 1.f + a.ozc, ml = r < rl ? sqrt(max(0.f, 1.f - r * r / (rl * rl) * (1.f - mu * mu))) : mu;
    float to = lkOzoneColumn(r - 1.f, a.ozc, a.ozw) / max(ml, .05f);
    return exp(-(a.ray * tr + a.mieE * tm + a.oz * to));
}
/// The fraction of the star's disk (angular radius ang) above the horizon at radius r, zenith cosine μ.
static float diskAbove(float r, float mu, float ang) {
    float muH = -sqrt(max(0.f, 1.f - 1.f / (r * r))), sinH = sqrt(max(1e-6f, 1.f - muH * muH));
    return clamp((mu - muH) / (2.f * ang * sinH) + .5f, 0.f, 1.f);
}
static float phaseR(float c) { return 3.f / (16.f * M_PI_F) * (1.f + c * c); }
static float phaseM(float c, float g) { return 3.f / (8.f * M_PI_F) * (1.f - g * g) * (1.f + c * c) / ((2.f + g * g) * pow(1.f + g * g - 2.f * g * c, 1.5f)); }

/// Single (and roughly multiple) scattering along o + s d (d unit) for s in [s0, s1], lit by irradiance E from l.
static void airScatter(Air a, float3 o, float3 d, float s0, float s1, float3 l, float3 E, float ang, thread float3& L, thread float3& T) {
    if (s1 <= s0 || a.top <= 1.f) return;
    const int N = 14;
    float sc = clamp(-dot(o, d), s0, s1);
    float mu = dot(d, l), pr = phaseR(mu), pm = phaseM(mu, a.g);
    float prev = s0;
    for (int k = 1; k <= 2 * N; k++) {
        float f = k <= N ? 1.f - float(k) / N : float(k - N) / N;
        float s = k <= N ? sc - (sc - s0) * f * f : sc + (s1 - sc) * f * f;
        float ds = s - prev; if (ds <= 0.f) { prev = s; continue; }
        float3 x = o + d * (.5f * (prev + s)); prev = s;
        float r = length(x), h = r - 1.f;
        float rr = exp(-h / a.hr), rm = exp(-h / a.hm), ro = max(0.f, 1.f - fabs(h - a.ozc) / a.ozw);
        float3 ext = a.ray * rr + a.mieE * rm + a.oz * ro;
        float3 step = exp(-ext * ds);
        float muS = dot(x, l) / r;
        float3 sun = airTransmit(a, r, muS) * diskAbove(r, muS, ang);
        float3 scat = a.ray * rr * pr + a.mieS * rm * pm;
        float3 col = a.ray * (a.hr * rr) + a.mieS * (a.hm * rm);
        float lit = clamp((muS + .15f) / 1.15f, 0.f, 1.f);
        float3 ms = (a.ray * rr + a.mieS * rm) * (1.f - exp(-col)) * (lit * a.ms / (4.f * M_PI_F));
        float3 src = (scat * sun + ms) * E;
        float3 w = select((1.f - step) / max(ext, 1e-12f), float3(ds), ext < 1e-9f);
        L += T * src * w; T *= step;
    }
}

// ── the planet's ground and clouds ──
/// Terrain height in units of the relief (sea level 0) at q (unit, object space).
static float terrain(constant Look& L, float3 q, float fp) {
    float seed = L.a.y, ocean = L.f.y;
    float3 p = q + float3(seed * .37f, seed * .71f, seed * .13f);
    float3 w = float3(lkFbm(p, 1.1f, 4, fp, .5f), lkFbm(p + 3.1f, 1.1f, 4, fp, .5f), lkFbm(p + 7.7f, 1.1f, 4, fp, .5f)) - .5f;
    float cont = lkFbm(p + w * 1.1f, 1.3f, 7, fp, .52f);
    float e = cont - mix(.34f, .62f, ocean);                 // signed: above or below the sea
    float inland = smoothstep(0.f, .1f, e);
    float m = lkRidged(p + w * .3f, 5.f, 9, fp) * inland;
    float hills = lkFbm(p, 30.f, 6, fp, .55f) - .5f;
    float fine = lkFbm(p, 900.f, 9, fp, .5f) - .5f;
    return e * 6.f + m * 3.2f * (.4f + .6f * lkFbm(p, 2.5f, 3, fp, .5f)) + hills * .5f + fine * .06f;
}
static float cloudCover(constant Look& L, float3 q, float fp, float time) {
    float seed = L.a.y, cover = L.g.y;
    if (cover <= 0.f) return 0.f;
    float3 p = q + float3(seed * .53f, seed * .19f, seed * .87f) + float3(time * .002f, 0.f, 0.f);
    float3 w = float3(lkFbm(p, 1.7f, 4, fp, .5f), lkFbm(p + 5.2f, 1.7f, 4, fp, .5f), lkFbm(p + 9.4f, 1.7f, 4, fp, .5f)) - .5f;
    // circulation: cloudy near the equator and at 50–65°, clearer subtropics and poles
    float lat = fabs(q.z);
    float band = .82f + .22f * exp(-pow(lat / .18f, 2.f)) - .22f * exp(-pow((lat - .45f) / .14f, 2.f)) + .16f * exp(-pow((lat - .82f) / .12f, 2.f));
    float n = lkFbm(p * 1.f + w * 1.6f, 3.f, 10, fp, .55f);
    float swirl = lkFbm(p + w * 3.f, 14.f, 6, fp, .5f);
    n = .5f + (n - .5f) * 2.2f;                                  // value-noise fBm clusters near ½: widen it
    n = n * band + (swirl - .5f) * .3f;
    return smoothstep(1.f - cover - .04f, 1.f - cover + .1f, n);
}
static float3 groundAlbedo(constant Look& L, float3 q, float h, float fp, thread float& water) {
    float seed = L.a.y, ice = L.f.w, veg = L.g.x;
    float3 p = q + seed * .29f;
    float lat = fabs(q.z);
    float cold = lat * lat * 1.25f + max(h, 0.f) * .07f + (lkFbm(p, 6.f, 4, fp, .5f) - .5f) * .3f;
    float moist = lkFbm(p * 1.f + 11.f, 3.f, 7, fp, .55f) + (h < .6f ? .08f : -.05f);
    water = h < 0.f ? 1.f : 0.f;
    if (water > 0.f) {
        float frozen = smoothstep(1.f - ice * .55f, 1.f - ice * .45f, cold + .15f);
        float3 sea = mix(float3(.006f, .012f, .018f), float3(.03f, .06f, .055f), exp(h * 14.f));   // shelves near the coast
        if (frozen > 0.f) water = 1.f - frozen;
        return mix(sea, float3(.62f, .66f, .7f), frozen);
    }
    float v = lkFbm(p, 140.f, 8, fp, .5f);
    float region = lkFbm(p + 21.f, 1.6f, 6, fp, .5f);             // provinces: basalt plains, old weathered crust, dune seas
    float3 rock = mix(float3(.07f, .065f, .06f), float3(.2f, .17f, .14f), v);
    rock = mix(rock, float3(.16f, .1f, .07f) * (.7f + .6f * v), smoothstep(.45f, .6f, region));
    float3 sand = mix(float3(.36f, .28f, .19f), float3(.5f, .4f, .29f), lkFbm(p + 2.f, 60.f, 6, fp, .5f));
    // plants under a red sun: dark, absorbing nearly all of what little blue and green there is
    float3 plant = mix(float3(.035f, .03f, .02f), float3(.07f, .035f, .04f), lkFbm(p + 5.f, 40.f, 6, fp, .5f));
    moist = .5f + (moist - .5f) * 2.2f;                          // value-noise fBm clusters near ½: widen it
    float3 c = mix(sand, rock, smoothstep(.3f, .5f, moist + h * .08f));
    c = mix(c, plant, veg * smoothstep(.55f, .7f, moist) * (1.f - smoothstep(.5f, .9f, cold)) * (1.f - smoothstep(1.8f, 3.f, h)));
    c = mix(c, rock * 1.2f, smoothstep(2.f, 3.5f, h) * .7f);
    // ranges: bare dark rock on the ridges, pale sediment in the valleys between them
    float ridge = lkRidged(p, 5.f, 9, fp);
    c = mix(c, rock * .8f, smoothstep(.45f, .7f, ridge) * smoothstep(.2f, 1.f, h) * .8f);
    float snow = smoothstep(1.f - ice * .6f, 1.f - ice * .45f, cold);
    return mix(c, float3(.78f, .8f, .84f), snow);
}

/// The planet's ground at q (unit), seen from V, lit from l by irradiance E (star of angular radius ang).
static float3 planetGround(constant Look& L, float3 q, float3 V, float3 l, float3 E, float ang, float fp, float time) {
    Air a = airOf(L);
    float relief = L.f.z;
    float h = terrain(L, q, fp);
    float water; float3 alb = groundAlbedo(L, q, h, fp, water);
    // the normal from the height field's slope (finite differences at the footprint's scale)
    float3 t1 = normalize(cross(fabs(q.z) < .9f ? float3(0, 0, 1) : float3(1, 0, 0), q)), t2 = cross(q, t1);
    float e = max(fp * 1.5f, 2e-6f);
    float hx = terrain(L, normalize(q + t1 * e), fp), hy = terrain(L, normalize(q + t2 * e), fp);
    float3 N = water > .5f ? q : normalize(q - relief * ((max(hx, 0.f) - max(h, 0.f)) / e * t1 + (max(hy, 0.f) - max(h, 0.f)) / e * t2));
    float muS = dot(q, l);
    float r = 1.f + relief * max(h, 0.f);
    float3 sunT = a.top > 1.f ? airTransmit(a, max(r, 1.f + 1e-6f), muS) : float3(1.f);
    sunT *= diskAbove(r, muS, ang);
    // the clouds' shadow: where the line to the star crosses the cloud deck
    float rc = 1.f + L.g.z;
    if (L.g.y > 0.f && muS > -.2f) {
        float b = dot(q * r, l), cc = r * r - rc * rc, disc = b * b - cc;
        if (disc > 0.f) { float t = -b + sqrt(disc); float3 qc = normalize(q * r + l * t); sunT *= 1.f - .85f * L.g.w * cloudCover(L, qc, max(fp, 2e-4f), time); }
    }
    float3 Ed = E * sunT;
    // skylight: half of what the air took out of the beam comes down as diffuse light, fading through twilight
    float3 Tz = a.top > 1.f ? airTransmit(a, 1.f + 1e-6f, max(muS, .03f)) : float3(1.f);
    float3 Es = E * .5f * (1.f - Tz) * clamp((muS + .12f) / .4f, 0.f, 1.f) * (.6f + .4f * dot(N, q));
    float3 c = alb / M_PI_F * (Ed * max(dot(N, l), 0.f) + Es);
    if (water > 0.f) {
        // the sea's glint: GGX, a little rough, and the sky in it (Fresnel)
        float3 Hh = normalize(l + V); float NH = max(dot(q, Hh), 0.f), NV = max(dot(q, V), 1e-3f), NL = max(dot(q, l), 0.f), VH = max(dot(V, Hh), 0.f);
        float rough = .09f, a2 = rough * rough * rough * rough, dd = NH * NH * (a2 - 1.f) + 1.f;
        float D = a2 / (M_PI_F * dd * dd), F = .02f + .98f * pow(1.f - VH, 5.f), k = (rough + 1.f) * (rough + 1.f) / 8.f;
        float Vis = .25f / ((NL * (1.f - k) + k) * (NV * (1.f - k) + k));
        float Fv = .02f + .98f * pow(1.f - NV, 5.f);
        c += water * (Ed * D * F * Vis * NL + Fv * Es * 2.f / M_PI_F);
    }
    // night: airglow and starlight, a sliver of the day
    c += alb * dot(E, float3(.2126f, .7152f, .0722f)) * L.h.x;
    return c;
}

/// A cloud deck crossing at qc (unit) seen from V: colour and opacity.
static float4 planetCloud(constant Look& L, float3 qc, float3 V, float3 l, float3 E, float ang, float fp, float time) {
    float cov = cloudCover(L, qc, fp, time);
    if (cov <= .001f) return 0.f;
    Air a = airOf(L);
    float rc = 1.f + L.g.z, muS = dot(qc, l), cv = dot(V, qc);
    float alpha = 1.f - pow(max(1.f - cov * L.g.w, 0.f), 1.f / max(fabs(cv), .12f));
    float3 sunT = (a.top > 1.f ? airTransmit(a, rc, muS) : float3(1.f)) * diskAbove(rc, muS, ang);
    // self-shadowing toward the star, and the deck's base dimmer than its top
    float3 lt = l - qc * muS;
    float sh = 1.f - .55f * cloudCover(L, normalize(qc + lt * .006f), max(fp, 1e-3f), time);
    float side = cv > 0.f ? 1.f : .35f;
    float fwd = 1.f + 2.f * pow(max(-dot(V, l), 0.f), 10.f);
    float3 Tz = a.top > 1.f ? airTransmit(a, rc, max(muS, .03f)) : float3(1.f);
    float3 Es = E * .5f * (1.f - Tz) * clamp((muS + .12f) / .4f, 0.f, 1.f);
    float3 c = .9f / M_PI_F * (E * sunT * (max(muS, 0.f) * .75f + .25f * smoothstep(-.05f, .2f, muS)) * sh * side * fwd + Es);
    c += .9f * dot(E, float3(.2126f, .7152f, .0722f)) * L.h.x;
    return float4(c * alpha, alpha);
}

// ── lighting, shifts and drawing ──
/// The star look lighting a planet: direction (object space of the planet), irradiance at the planet and angular radius.
static bool planetLight(constant Look& P, LookBody pb, Refs R, thread float3& l, thread float3& E, thread float& ang) {
    int si = P.info.z;
    if (si < 0 || si >= R.nLook) return false;
    constant Look& S = R.looks[si];
    LookBody sb = lookBody(S, R);
    float3 dw = sb.c - pb.c; float dist = length(dw);
    if (dist <= sb.rad) return false;
    l = normalize((pb.w2o * float4(dw, 0.f)).xyz);
    float u = 1.f;
    float3 mean = S.e.xyz * (1.f - S.f.xyz / 3.f - S.g.xyz / 6.f);
    float sr = sb.rad / dist; ang = asin(min(sr, 1.f));
    E = mean * M_PI_F * sr * sr * u;
    // a flare, as it was when the light now here left the star (H.w: the light speed; 0: no delay)
    E *= flareBoost(S, sb, -dw / dist, R.tEmit - (S.h.w > 0.f ? dist / S.h.w : 0.f));
    return true;
}

/// The frequency ratio camera/emitter for light leaving a look's body at P (as meshSegment does for meshes).
static float lookShift(int inst, float3 P, thread const Ray& ray, thread const Grav& G, Refs R) {
    if (!G.relativistic) return 1.f;
    float dt = max(R.histW / max(float(R.histK * R.histK), 1.f), 1e-3f), c0 = max(G.c, 1e-6f);
    float4x4 w2o, o2w; instAt(inst, R.tEmit, R, w2o, o2w);
    float4x4 w2b, o2b; instAt(inst, R.tEmit - dt, R, w2b, o2b);
    float3 Pl = (w2o * float4(P, 1.f)).xyz, Pb = (o2b * float4(Pl, 1.f)).xyz;
    float3 v = G.c > 0.f ? (P - Pb) / (dt * c0) : float3(0);
    float4 Uv = float4(1.f, v); float nn = -dot(lowerG(Uv, P, ray.sheet, G), Uv);
    float4 us = nn > 1e-6f ? Uv * rsqrt(nn) : observerG(P, ray.sheet, G);
    float Ee = -(-us.x + dot(ray.p, us.yzw));
    return ray.E / max(Ee, 1e-6f);
}

// ── a halogen planet's terrain on a segment ──
/// The march's frame for the segment a→b (o + t·d in look space): the point at the segment's parameter t is
/// ov + dn·(s0 + t·dl), and s0 + t·dl is its distance from the camera (planet radii), so the march's footprint is the
/// pixel's angle times its parameter. Anchored (the camera within 2 radii), ov is relative to the anchor: on the camera's
/// first step from camRel (the camera less the anchor, computed in double on the CPU), so a planet far from the world's
/// origin is drawn about the camera as finely as one at it; on later steps from the segment's start less the anchor, in
/// float. Unanchored, ov is about the planet's centre.
struct HalSeg { float3 ov, dn; float s0, dl; bool anchored; };
static HalSeg halSeg(constant Look& L, LookBody lb, constant World& W, float3 o, float3 d, float3 a, LookCtx X) {
    HalSeg s; s.dl = max(length(d), 1e-30f); s.dn = d / s.dl;
    s.anchored = worldAnchored(W);
    if (s.anchored && X.first) { s.s0 = 0.f; s.ov = W.camRel.xyz; return s; }   // a is the camera
    if (s.anchored) {
        // one frame throughout: the step's start and the camera both as offsets from the anchor, so s0 and ov carry the
        // same rounding and the footprint the march is handed is the distance in the frame it marches in. (It is no more
        // precise than taking s0 in world space — o itself arrives as a world float through a transform — but it is the
        // same arithmetic as the position, which the world-space form was not.)
        float3 ov = o - W.anchor.xyz;
        s.s0 = length(ov - W.camRel.xyz);
        s.ov = ov - s.dn * s.s0;
        return s;
    }
    s.s0 = X.first ? 0.f : length((lb.w2o * float4(a - X.cam, 0.f)).xyz) / L.a.x;
    s.ov = o - s.dn * s.s0;
    return s;
}

/// Where the segment a→b first meets a halogen planet's terrain in [lo, hi] (the segment's parameter, th): marched
/// through the part of it in the terrain's shell. A piece that starts inside the rock (it entered on a step that ended
/// a hair under the ground, or the camera is underground) hits at its start; the shell's floor is all rock.
static bool halSegHit(constant Look& L, LookBody lb, constant World& W, device const float* lakes, float3 a, float3 b,
    float lo, float hi, LookCtx X, thread float& th, thread float& wet) {
    wet = 0.f;
    float3 o, d; lookSpace(L, lb, a, b, o, d);
    float2 sh = halShell(W);
    float t0, t1;
    if (!lkSphere(o, d, sh.y, t0, t1)) return false;
    float ta = max(t0, lo), tb = min(t1, hi);
    if (tb <= ta) return false;
    bool floorHit = false; float f0, f1;
    if (lkSphere(o, d, sh.x, f0, f1) && f1 > ta) {
        if (f0 <= ta) { th = ta; return true; }
        if (f0 < tb) { tb = f0; floorHit = true; }
    }
    HalSeg s = halSeg(L, lb, W, o, d, a, X);
    float Rk = W.phys[0].x;
    float sa = s.s0 + ta * s.dl, sb = s.s0 + tb * s.dl;       // the segment in the march's own parameter
    // In the march's own frame throughout — the anchor plus a small offset, as the height is read — because the object
    // space the segment arrives in is a world float taken through a transform, and a planet 1000 units from the origin
    // loses a float ulp of it (52 m at scale 4): enough to read the wrong cell of the map and to compare the pool
    // against ground that is not under it.
    float3 oA = s.anchored ? W.anchor.xyz + s.ov : s.ov;

    float tau = 0.f;
    bool hit = false;
    if (halMarch(W, lakes, s.ov, s.dn, sa, sb, s.anchored, X.pix, tau)) hit = true;
    else if (floorHit) { tau = sb; hit = true; }

    // ── the chlorine, found on its own and not from the march's hit, because the pool's surface can be the visible
    // surface where the march finds no bed at all. A ray tangent to a pool over a 2 km basin stays within 2 km of its
    // surface for 116 km of a 3390 km planet, so it crosses the whole lake under the surface, finds no ground, and comes
    // out over the far shore: testing only at the hit draws no chlorine there, and nothing at all where there is no hit.
    // Two places to ask the map, and the pool the ray meets first wins:
    //   · the hit, where a ray that ends on a bed went in over that bed. This is the one that matters for a shoreline:
    //     the level it finds is compared against the ground the march actually hit, so the shore is a contour of the
    //     ground and not a staircase of the map's 5.92 km cells.
    //   · the ray's lowest point, for the tangential crossing. Radius falls to its minimum at −dot(oA, dn) and rises
    //     either side, so no point of the segment is deeper under a basin than that one. (It is no use on its own: for
    //     a ray that descends onto the ground the minimum is under the rock, beyond the hit and often tens of km past
    //     the lake, so the cell it reads has nothing to do with the water the ray crossed.)
    float level = 0.f, tw = 0.f, twOut = 0.f;
    bool pool = false;
    float probe[2] = { hit ? tau : clamp(-dot(oA, s.dn), sa, sb), clamp(-dot(oA, s.dn), sa, sb) };
    for (int k = 0; k < 2; k++) {
        float lv = halLevelAt(W, lakes, normalize(oA + s.dn * probe[k]));
        if (!(lv > halNoLake * .5f)) continue;
        float w0, w1;
        if (!lkSphere(oA, s.dn, 1.f + lv / Rk, w0, w1) || w1 <= sa) continue;
        float e = max(w0, sa);                                // w0 under the start: the camera itself is in the chlorine
        if (e >= sb || (pool && e >= tw)) continue;
        pool = true; level = lv; tw = e; twOut = min(w1, sb);
    }

    // The ground wins only where it stands above the pool along the ray: a hit before the crossing is dry land in front
    // of the water. Otherwise the surface is the chlorine's, whether the ray ends on the bed or leaves the pool without
    // touching it, and the ground the shading reads is a further `wet` of the ray away, at the bed.
    // The chlorine ends at the pool's exit even when the ray goes on past it. Run the column to the hit instead and the
    // bed the shading reads lands on the dry ground beyond the lake, whose height is above the level, so the depth
    // comes out zero and the pool's own surface is drawn as that ground's bare rock — and the path handed to the
    // absorption is that much too long with it.
    if (pool && (!hit || tau > tw)) {
        wet = max(min(hit ? tau : twOut, twOut) - tw, 0.f) * Rk;
        th = clamp((tw - s.s0) / s.dl, ta, tb);
        return true;
    }
    if (!hit) return false;
    th = clamp((tau - s.s0) / s.dl, ta, tb);
    return true;
}

// ── a halogen planet's materials ──

/// EON (Portsmouth, Kutz and Hill, JCGT 14(1) 2025), the energy-preserving rough diffuse that OpenPBR's base layer took:
/// Oren–Nayar's single scattering plus a closed form for the multiple scattering Oren–Nayar throws away, so rough rock
/// keeps its albedo instead of darkening as it roughens. r is the roughness, 0 for Lambert.
constant float halFonC1 = .5f - 2.f / (3.f * M_PI_F);
constant float halFonC2 = 2.f / 3.f - 28.f / (15.f * M_PI_F);
static float halEonE(float mu, float r) {
    float m = 1.f - mu;
    float g = m * (.0571085289f + m * (.491881867f + m * (-.332181442f + m * .0714429953f)));
    return (1.f + r * g) / (1.f + halFonC1 * r);
}
static float3 halEon(float3 rho, float r, float mu_i, float mu_o, float s) {
    float AF = 1.f / (1.f + halFonC1 * r);
    float3 fss = rho * (1.f / M_PI_F) * AF * (1.f + r * (s > 0.f ? s / max(mu_i, mu_o) : s));
    float avg = AF * (1.f + halFonC2 * r);
    float3 ms = rho * rho * avg / max(1.f - rho * (1.f - avg), 1e-4f);
    return fss + ms * (1.f / M_PI_F) * max(1e-7f, 1.f - halEonE(mu_o, r)) * max(1e-7f, 1.f - halEonE(mu_i, r))
        / max(1e-7f, 1.f - avg);
}

/// The lunar-Lambert weighting (McEwen 1991): a regolith scatters closer to Lommel–Seeliger's mu0/(mu0+mu) than to
/// Lambert's mu0, which is why a dusty world keeps its brightness out to the limb instead of falling off as a cosine.
/// L of 1 is pure Lommel–Seeliger, 0 pure Lambert.
/// <para>Written the way Ruling AH asks, mu0/(mu0+mu) with no factor on it, because this multiplies an energy-preserving
/// BRDF. McEwen's own form carries a 2 on the Lommel–Seeliger term, which makes it 1 at nadir but 1+L — 1.8 here — at
/// the limb, where it would return 80% more light than the albedo allows; his fitted A absorbs that, and there is no A
/// here. Lommel–Seeliger's physical form carries 1/4, not 2, and is darker at nadir than Lambert for the same reason:
/// the brightness scale belongs to the albedo, which is what rho already is. So this is at most 1, reaching it only at
/// the limb, and 1-L/2 — 0.6 — at normal incidence.
constant float halLunarL = .8f;
static float halLunar(float mu0, float mu) {
    return mix(mu0, mu0 / max(mu0 + mu, 1e-4f), halLunarL);
}

/// Schlick's Fresnel for a dielectric of reflectance f0 at normal incidence.
static float halFresnel(float c, float f0) { float m = 1.f - clamp(c, 0.f, 1.f); float m2 = m * m; return f0 + (1.f - f0) * m2 * m2 * m; }

/// A near-mirror lobe (GGX) widened to at least the star's own disc, so the glint on a chlorine lake is the star's
/// image, not a point.
static float halGlint(float3 N, float3 l, float3 V, float rough, float ang, float f0) {
    float3 H = normalize(l + V);
    float a = max(rough, max(ang, 1e-3f)), a2 = a * a;
    float nh = max(dot(N, H), 0.f);
    float den = nh * nh * (a2 - 1.f) + 1.f;
    float D = a2 / (M_PI_F * max(den * den, 1e-8f));
    float nl = max(dot(N, l), 1e-3f), nv = max(dot(N, V), 1e-3f);
    float G = .5f / max(nl * sqrt(nv * nv * (1.f - a2) + a2) + nv * sqrt(nl * nl * (1.f - a2) + a2), 1e-6f);
    return halFresnel(max(dot(H, V), 0.f), f0) * D * G * 2.f * nl;
}

/// What a column of liquid chlorine lets through, per camera channel. The brief's e^(−depth·κ) with κ the k-terms' first
/// moment cannot be used: the camera's red response has a second lobe in the blue, so a twentieth of the red channel's
/// weight sits on a k four orders over the rest, and the mean it drags up (0.037, against 1.5e-9 for the band's own floor)
/// puts red's 1/e at two millimetres. A mean k is the wrong summary of a k-distribution for a thick medium — the thicker
/// it gets the more the smallest k rules — and summing the distribution is what the table is for: 8 terms a channel, only
/// on a wet pixel. Red then runs tens of km and dies last, which is the amber.
/// <para>A k-term is a cross-section in 1e-20 cm², and halCl2Liquid carries one to 1/km of the liquid: 1.56 g/cm³ at
/// 239 K over 70.9 g/mol is n = 1.325e22 molecules per cm³, and 1e-20 cm² · 1.325e22 cm⁻³ · 1e5 cm/km = 1.325e7.</para>
constant float halCl2Liquid = 1.325e7f;
static float3 halCl2Through(constant World& W, float colKm) {
    int Kn = int(W.phys[3].y + .5f);
    float3 T = 0.f, wsum = 0.f;
    for (int c = 0; c < 3; c++)
        for (int j = 0; j < Kn; j++) {
            int ik = c * Kn + j, iw = 3 * Kn + ik;
            float wj = W.kt[iw / 4][iw % 4];
            T[c] += wj * exp(-W.kt[ik / 4][ik % 4] * halCl2Liquid * colKm);
            wsum[c] += wj;
        }
    return T / max(wsum, float3(1e-20f));
}

/// A halogen planet's rock at a hit: dark basalt where it is fresh and steep, pale chloride dust where it has weathered
/// and settled, banded by the strata the height raised, with chlorine frost over ground the air leaves below the triple
/// point. Out: the single-scattering albedo, and the roughness it is to be lit with.
static float3 halRock(constant World& W, float3 q, float3 N, float hKm, float curv, float fp, float sigma, float phi,
    thread float& rough) {
    float mu = clamp(dot(N, q), 1e-3f, 1.f);
    float slope = sqrt(max(1.f - mu * mu, 0.f)) / mu;                    // the tangent of the slope angle
    float3 p = q + W.phys[3].x * .37f;                                   // the seed moves the breakup with the shape
    float grain = lkFbm(p, 900.f, 5, fp, .66f);                          // breakup from a few km down to the footprint
    float patch = lkFbm(p + 7.f, 9.f, 5, fp, .55f);                      // provinces of the surface, not of the shape
    // The strata: the hard layer is the fresh, dark rock that stands proud; the soft bands weather to dust. Three things
    // keep them from drawing as contour lines over the whole planet. They outcrop where the ground is steep enough to cut
    // them and are buried under their own waste where it is not; the hard layer is read through a square root, so the dark
    // is a band and not a hairline; and the contrast fades on the same law as every octave, by the footprint against the
    // band's own spacing across the ground (sigma / slope), so what is thinner than a pixel is gone before it can moire.
    float u = (hKm - phi) / sigma;
    float band = floor(u), fr = u - band;
    float cut = smoothstep(.12f, .5f, slope) * clamp(2.f - halStrataFade * fp * W.phys[0].x * slope / sigma, 0.f, 1.f);
    float hard = cut * sqrt(halHard(fr));
    // band to band, the rock's own shade, carried across the soft rock so that the contact falls on the hard layer and no
    // band edge is a step in the colour: a step there would alias along every contour the bands cut, and shimmer at 8K
    float tone = mix(fract(sin(band * 12.9898f) * 43758.5453f), fract(sin((band + 1.f) * 12.9898f) * 43758.5453f),
        smoothstep(halStrataHard, 1.f, fr));
    float3 basalt = mix(float3(.050f, .047f, .042f), float3(.105f, .096f, .082f), tone);
    // the dust's own shade: the province it belongs to, broken up at the metre scale so that flat ground is not one flat
    // colour — on a plain with no slope to outcrop and no curvature to strip, this breakup is all the detail there is
    float3 dust = mix(float3(.17f, .155f, .115f), float3(.34f, .31f, .23f), clamp(.45f * patch + .75f * grain - .1f, 0.f, 1.f));
    float settle = clamp((1.f - smoothstep(.22f, .7f, slope)) * (1.f - smoothstep(0.f, 2.f, curv)) * (.35f + .8f * grain), 0.f, 1.f);
    float3 c = mix(basalt, dust, settle * (1.f - .85f * hard));
    rough = mix(.45f, .85f, settle);
    // chlorine frost: a pale yellow bloom on the gentle ground above the frost line, where the air never reaches 172.17 K
    float fl = W.phys[1].w;
    if (fl < 1e9f) {
        float frost = clamp((1.f - smoothstep(.5f, 1.1f, slope)) * smoothstep(fl - .4f, fl + .6f, hKm) * (.55f + .6f * grain), 0.f, 1.f);
        c = mix(c, float3(.80f, .78f, .52f), frost);
        rough = mix(rough, .6f, frost);
    }
    return c;
}

/// A halogen planet's ground at a hit: the rock, and over it the chlorine the basin holds — frost where the air at the
/// pool's own level is below the triple point, otherwise the liquid, amber over its shallows and red-black over its deeps.
/// deepKm is the chlorine standing over the bed, measured straight down (0 where none does); levelKm its surface.
/// Out of line on purpose. Inlined, its registers reshape the whole kernel: the compiler schedules every other body's
/// arithmetic differently and six grazing pixels of the earth-like golden frame moved by up to 23/255, on a 2/255 budget.
/// Nothing about them is halogen — the ground they draw has no chlorine planet anywhere near it.
__attribute__((noinline))
static float3 halogenGround(constant World& W, float3 q, float3 N, float3 qw, float3 V, float3 l, float3 E, float hKm,
    float curv, float fp, float sigma, float phi, float deepKm, float levelKm, float ang) {
    float rough;
    float3 rho = halRock(W, q, N, hKm, curv, fp, sigma, phi, rough);
    rough = clamp(rough + 2.f * halDroppedSlope(W, fp), 0.f, 1.f);
    float mu0 = dot(N, l), mu = max(dot(N, V), 1e-3f);
    float3 ground = mu0 <= 0.f ? float3(0.f)
        : halEon(rho, rough, mu0, mu, dot(l, V) - mu0 * mu) * E * halLunar(mu0, mu);
    if (deepKm <= 0.f) return ground;                                 // no pool stands here: the rock is the surface
    float s0 = dot(qw, l), sv = max(dot(qw, V), 1e-3f);
    if (halFrozen(W, levelKm)) {                                      // frost: pale yellow, faintly glossy, over the bed
        if (s0 <= 0.f) return float3(0.f);
        float3 ice = float3(.82f, .80f, .55f);
        float3 lit = halEon(ice, .6f, s0, sv, dot(l, V) - s0 * sv) * E * halLunar(s0, sv)
            + E * halGlint(qw, l, V, .25f, ang, .04f);
        return mix(ground, lit, smoothstep(0.f, 5e-5f, deepKm));      // 5 cm of it is already opaque
    }
    // Both legs of the path through the chlorine, each on its own obliquity: down to the bed along the view and back up
    // to the star. The depth is vertical, so neither leg carries the other's cosine.
    float3 Tw = halCl2Through(W, deepKm * (1.f / max(sv, .08f) + 1.f / max(s0, .25f)));
    float3 body = s0 <= 0.f ? float3(0.f) : ground * Tw;
    return body + (s0 > 0.f ? E * halGlint(qw, l, V, .02f, ang, .025f) : float3(0.f));
}

/// Light from a to b passing every planet's solid ground (for shadows on meshes); a halogen planet's terrain is marched
/// coarsely (a milliradian footprint from a), anchored as the frame is. Its heights go through halHeightAt like the
/// frame's, so the same footprint gates apply: df64 within 6.8 km of a (halPreciseFp), and the erosion's gradient in
/// df64 only within 1.7 km (halPreciseGradFp, Ruling BN).
static float looksTransmit(float3 a, float3 b, Refs R) {
    for (int i = 0; i < R.nLook; i++) {
        constant Look& L = R.looks[i];
        if (L.info.y != 2) continue;
        LookBody lb = lookBody(L, R);
        if (L.info.w >= 0) {
            LookCtx X; X.cam = a; X.pix = 1e-3f; X.time = 0.f; X.gid = uint2(0); X.first = false;
            float th, wet;
            if (halSegHit(L, lb, R.worlds[L.info.w], R.lakes, a, b, 1e-4f, 1.f, X, th, wet)) return 0.f;
            continue;
        }
        float3 o, d; lookSpace(L, lb, a, b, o, d);
        float t0, t1;
        if (lkSphere(o, d, 1.f, t0, t1) && t1 > 1e-4f && t0 < 1.f) return 0.f;
    }
    return 1.f;
}

/// The nearest look surface (photosphere, ground or a halogen planet's terrain) on the segment in (lo, hi]: its parameter
/// (hi if none).
static float looksSurfaceT(float3 a, float3 b, float lo, float hi, LookCtx X, Refs R, thread int& which, thread float& wet) {
    which = -1; float best = hi; wet = 0.f;
    for (int i = 0; i < R.nLook; i++) {
        constant Look& L = R.looks[i];
        LookBody lb = lookBody(L, R);
        if (L.info.y == 2 && L.info.w >= 0) {
            float th, w;
            if (halSegHit(L, lb, R.worlds[L.info.w], R.lakes, a, b, lo, best, X, th, w) && th <= best) { best = th; which = i; wet = w; }
            continue;
        }
        float3 o, d; lookSpace(L, lb, a, b, o, d);
        float t0, t1;
        float3 xl = o + d * lo;
        if (dot(xl, xl) <= 1.f && lo <= best) { best = lo; which = i; continue; }   // already inside: it entered on a step that missed it
        if (!lkSphere(o, d, 1.f, t0, t1) || t1 <= lo) continue;
        // a step may end a hair past the surface, the next starting just inside it: still a hit, at its start
        float tol = 2e-5f / max(length(d), 1e-12f);
        if (t0 > lo - tol && max(t0, lo) <= best) { best = max(t0, lo); which = i; }
    }
    if (which >= 0 && R.looks[which].info.y != 2) wet = 0.f;   // a nearer photosphere or ground won: no chlorine on the way
    return best;
}
static bool looksNear(float3 a, float3 b, float lo, float hi, Refs R) {
    for (int i = 0; i < R.nLook; i++) {
        constant Look& L = R.looks[i];
        LookBody lb = lookBody(L, R); float3 o, d; lookSpace(L, lb, a, b, o, d);
        float t0, t1;
        if (lkSphere(o, d, lookOuter(L, R), t0, t1) && t1 > lo && t0 < hi) return true;
    }
    return false;
}

/// Everything in the looks' air and glow on [lo, hi] of the segment a→b, composited in front of what lies behind.
static void looksVolume(float3 a, float3 b, float lo, float hi, thread float3& col, thread float& Tr, thread float3& Tc, LookCtx X, Refs R, thread const Ray& ray, thread const Grav& G) {
    for (int i = 0; i < R.nLook; i++) {
        constant Look& L = R.looks[i];
        LookBody lb = lookBody(L, R); float3 o, d; lookSpace(L, lb, a, b, o, d);
        float t0, t1;
        if (!lkSphere(o, d, lookOuter(L, R), t0, t1)) continue;
        t0 = max(t0, lo); t1 = min(t1, hi);
        if (t1 <= t0) continue;
        float g = lookShift(L.info.x, mix(a, b, .5f * (t0 + t1)), ray, G, R);
        if (L.info.y == 1) {
            // stop at the photosphere
            float s0, s1; if (lkSphere(o, d, 1.f, s0, s1) && s0 > t0) t1 = min(t1, s0);
            if (t1 > t0) col += Tr * Tc * shiftColor(starGlow(L, o, d, t0, t1), g);
            continue;
        }
        // a planet: its air, split where the line crosses the cloud deck
        float3 l, E; float ang;
        if (!planetLight(L, lb, R, l, E, ang)) continue;
        Air air = airOf(L);
        float dl = length(d); float3 dn = d / dl;
        float rc = 1.f + L.g.z;
        float cuts[3] = { t1, t1, t1 }; int nc = 0;
        float c0, c1;
        if (L.g.y > 0.f && lkSphere(o, d, rc, c0, c1)) {
            if (c0 > t0 && c0 < t1) cuts[nc++] = c0;
            if (c1 > t0 && c1 < t1) cuts[nc++] = c1;
        }
        cuts[nc] = t1;
        float from = t0;
        for (int k = 0; k <= nc; k++) {
            float to = cuts[k];
            float3 Ls = 0.f, Ts = 1.f;
            airScatter(air, o, dn, from * dl, to * dl, l, E, ang, Ls, Ts);
            col += Tr * Tc * shiftColor(Ls, g); Tc *= Ts;
            if (k < nc) {
                float3 x = o + d * to; float3 qc = normalize(x);
                float fp = X.pix * length(mix(a, b, to) - X.cam) / lb.rad;
                float4 cl = planetCloud(L, qc, -dn, l, E, ang, fp, X.time);
                col += Tr * Tc * shiftColor(cl.rgb, g); Tr *= 1.f - cl.a;
                if (Tr < .02f) return;
            }
            from = to;
        }
    }
}

/// A look's surface hit at t on a→b: the photosphere, the planet's ground, or a halogen planet's terrain (black seen from
/// inside the rock, where the camera's first step starts in it).
static void looksSurface(int which, float3 a, float3 b, float t, float wet, thread float3& col, thread float& Tr, thread float3& Tc, LookCtx X, Refs R, thread const Ray& ray, thread const Grav& G) {
    constant Look& L = R.looks[which];
    LookBody lb = lookBody(L, R); float3 o, d; lookSpace(L, lb, a, b, o, d);
    float3 q = normalize(o + d * t), V = -normalize(d);
    float3 P = mix(a, b, t);
    float fp = X.pix * length(P - X.cam) / lb.rad / max(fabs(dot(q, V)), .08f);
    float3 c;
    if (L.info.y == 2 && L.info.w >= 0) {
        constant World& W = R.worlds[L.info.w];
        c = 0.f;
        float3 l, E; float ang;
        if (!(X.first && t <= 0.f) && planetLight(L, lb, R, l, E, ang)) {
            HalSeg s = halSeg(L, lb, W, o, d, a, X);
            float tau = s.s0 + t * s.dl;
            // The hit is the pool's surface where the ray went into chlorine, so the rock is read a further `wet` of it
            // along the ray, at the bed. Reading it at the surface instead shades the ground under the near shore and
            // then flips to the bed the moment the pool is dropped, which across a shallow shelf draws the ground in
            // stripes. The two meet as the water thins, so nothing steps at the shoreline.
            float3 base = (s.anchored ? W.anchor.xyz : float3(0.f)) + s.ov;
            float tauBed = tau + wet / W.phys[0].x;
            float fpg = X.pix * tauBed;
            float curv, hKm; HalD3 dq; float3 qg;
            float3 N = halNormalCurv(W, R.lakes, s.ov + s.dn * tauBed, s.anchored, fpg, curv, dq, qg, hKm);
            float sigma, phi;
            halStrataBands(W, dq, s.anchored, fpg, sigma, phi);
            // the pool's own surface is the level sphere, so its normal is the radial one where the ray went in
            float3 pw = base + s.dn * tau;
            // The chlorine's own thickness straight down, not the length the march measured. The march stops within a
            // tolerance along the ray, and at grazing incidence that whole tolerance lands in the column, which is why
            // taking tau − tw for it draws the pool in streaks. The surface is the level the ray went in through and
            // the bed's height is the height field, both smooth, so the depth between them is smooth; halogenGround
            // turns it into the two paths the light actually takes.
            float level = halLevelAt(W, R.lakes, normalize(pw));
            float deep = wet > 0.f && level > halNoLake * .5f ? max(level - hKm, 0.f) : 0.f;
            c = halogenGround(W, qg, N, normalize(pw), V, l, E, hKm, curv, fpg, sigma, phi, deep, level, ang);
        }
    }
    else if (L.info.y == 1) c = starFlared(L, q, fp, R.tEmit, starSurface(L, q, V, fp, X.time));
    else {
        float3 l, E; float ang;
        c = planetLight(L, lb, R, l, E, ang) ? planetGround(L, q, V, l, E, ang, fp, X.time) : float3(0.f);
    }
    col += Tr * Tc * shiftColor(c, lookShift(L.info.x, P, ray, G, R));
    Tr = 0.f;
}

/// One piece [lo, hi] of a ray step: meshes, and where looks are near, their air and surfaces in depth order.
static void drawPiece(float3 a, float3 b, float lo, float hi, thread float3& col, thread float& Tr, thread float3& Tc, LookCtx X, Refs R, thread const Ray& ray, thread const Grav& G, float sheet) {
    if (R.nLook == 0 || sheet <= 0.f || !looksNear(a, b, lo, hi, R)) {
        float3 c0 = 0.f; meshSegment(a, b, lo, hi, c0, Tr, X.cam, R, X.gid, ray, G, sheet); col += Tc * c0;
        return;
    }
    int which; float wet; float tl = looksSurfaceT(a, b, lo, hi, X, R, which, wet);
    float tFront = tl; Hit h;
    if (traceSeg(a, b, lo, tl, h, R)) tFront = h.t;           // an opaque mesh in front hides the air behind it
    looksVolume(a, b, lo, tFront, col, Tr, Tc, X, R, ray, G);
    if (Tr < .02f) return;
    float3 c0 = 0.f; meshSegment(a, b, lo, tl, c0, Tr, X.cam, R, X.gid, ray, G, sheet); col += Tc * c0;
    if (which >= 0 && tl < hi && Tr >= .02f) looksSurface(which, a, b, tl, wet, col, Tr, Tc, X, R, ray, G);
}

// ── the lens: glare, starburst and ghosts from a star look in view ──
/// How much of a star's light reaches the camera along straight lines past every planet: a few points over its disk,
/// each stopped by a planet's ground or reddened through its air.
static float3 starVisible(float3 X, float3 c, float rad, Refs R, float3 right, float3 up) {
    float3 sum = 0.f;
    const int N = 13;
    for (int k = 0; k < N; k++) {
        float2 o = k == 0 ? float2(0.f) : (k <= 6 ? .5f : .92f) * float2(cos(float(k) * 1.0472f + (k > 6 ? .52f : 0.f)), sin(float(k) * 1.0472f + (k > 6 ? .52f : 0.f)));
        float3 tgt = c + (right * o.x + up * o.y) * rad;
        float3 T = 1.f;
        for (int i = 0; i < R.nLook; i++) {
            constant Look& L = R.looks[i];
            if (L.info.y != 2) continue;
            LookBody lb = lookBody(L, R); float3 oo, d; lookSpace(L, lb, X, tgt, oo, d);
            float t0, t1;
            if (lkSphere(oo, d, 1.f, t0, t1) && t1 > 0.f && t0 < 1.f) { T = 0.f; break; }
            Air a = airOf(L);
            if (a.top <= 1.f) continue;
            float3 dn = normalize(d); float rc = length(oo);
            if (rc < a.top) T *= airTransmit(a, rc, dot(oo, dn) / rc);
            else {
                float tca = -dot(oo, dn); float b = length(oo + dn * tca);
                if (tca > 0.f && b < a.top) { float3 h = airTransmit(a, max(b, 1.f + 1e-6f), 0.f); T *= h * h; }
            }
        }
        sum += T;
    }
    return sum / float(N);
}
static float lkHex(float2 p, float r, float rot) {
    float d = 0.f;
    for (int i = 0; i < 3; i++) { float a = rot + float(i) * 1.0472f; d = max(d, fabs(dot(p, float2(cos(a), sin(a))))); }
    return d / r;                                                // 1 on the hexagon's edge
}
/// The flare at the pixel whose direction is (sx, sy) on the camera's tangent plane (x right, y up): HDR radiance.
static float3 lensFlare(float2 s, float tanY, float aspect, float3 X, float3 eF, float3 eR, float3 eU, float tNow, float lightSpeed, Refs R) {
    float3 out = 0.f;
    for (int i = 0; i < R.nLook; i++) {
        constant Look& S = R.looks[i];
        if (S.info.y != 1 || S.d.y <= 0.f) continue;
        R.tEmit = tNow;
        LookBody sb = lookBody(S, R);
        if (lightSpeed > 0.f) { R.tEmit = tNow - length(sb.c - X) / lightSpeed; sb = lookBody(S, R); }
        float3 dw = sb.c - X; float dist = length(dw);
        if (dist <= sb.rad * 1.02f) continue;
        dw /= dist;
        float f = dot(dw, eF);
        if (f <= .05f) continue;
        float2 P = float2(dot(dw, eR), dot(dw, eU)) / f;          // the star on the tangent plane
        float2 edge = float2(tanY * aspect, tanY);
        float2 out2 = max(fabs(P) - edge, 0.f);
        float inFrame = exp(-dot(out2, out2) / (.04f * tanY * tanY)); // ghosts fade as the star leaves the frame
        float sr = sb.rad / dist;
        float3 V = starVisible(X, sb.c, sb.rad, R, normalize(cross(dw, eU)), normalize(cross(normalize(cross(dw, eU)), dw)));
        if (dot(V, 1.f) <= 0.f) continue;
        float3 mean = S.e.xyz * (1.f - S.f.xyz / 3.f - S.g.xyz / 6.f);
        float3 Phi = mean * M_PI_F * sr * sr * V * S.d.y;            // the irradiance on the lens
        // a point-like star makes the sharp halo and the starburst; a disk many degrees wide smears them out
        float point = 1.f - smoothstep(.01f, .06f, sr);
        float2 q = s - P; float th = length(q);
        float th0 = clamp(sr, 2e-4f, 4e-3f);
        // glare: a tight halo, the veiling glare of the glass and a wide faint skirt (each integrates to its fraction)
        float h = .025f / (2.f * M_PI_F * th0 * th0 * 4.f) * exp(-th * th / (8.f * th0 * th0));
        float tv = .035f, tw = .35f;
        float veil = .006f * tv * tv / (M_PI_F * (th * th + tv * tv) * (th * th + tv * tv));
        float wide = .004f * tw * tw / (M_PI_F * (th * th + tw * tw) * (th * th + tw * tw));
        out += Phi * (h * point + veil + wide);
        // the starburst: a six-bladed iris diffracts into six spikes; their reach scales with wavelength
        float3 lam = float3(610.f, 550.f, 465.f) / 550.f;
        float rot = .26f;
        for (int k = 0; k < 3; k++) {
            float a = rot + float(k) * 1.0472f; float2 n = float2(cos(a), sin(a));
            float along = fabs(dot(q, n)), perp = fabs(dot(q, float2(-n.y, n.x)));
            float w = th0 * .35f + along * .004f;
            float3 reach = .06f * lam;
            float3 fall = exp(-along / reach) / (along + th0);
            out += Phi * point * 1.5e-4f * exp(-perp * perp / (w * w)) / w * fall;
        }
        // ghosts: images of the iris reflected between the lens's surfaces, along the line through the centre. Real ones
        // are not perfect: each colour is imaged a little apart (lateral colour, growing off-axis), edges are soft, the
        // shape and rotation differ between reflections, the rim is brighter on one side, the coating tints them
        // magenta, green or amber, dust and coating texture mottle the large ones, and they sit slightly off the line.
        const float gs[7] = { -.28f, .22f, .5f, .78f, 1.f, 1.35f, 1.9f };
        const float gr[7] = { .018f, .035f, .09f, .05f, .022f, .16f, .3f };
        const float gk[7] = { 6e-5f, 5e-5f, 5e-5f, 6e-5f, 8e-5f, 4e-5f, 3e-5f };
        const float3 gt[7] = { float3(1.f, .62f, .3f), float3(.45f, 1.f, .55f), float3(1.f, .45f, .95f), float3(.5f, .75f, 1.f),
                               float3(1.f, .8f, .45f), float3(.65f, 1.f, .45f), float3(.95f, .5f, .85f) };
        const float gRound[7] = { 0.f, .35f, .15f, .6f, 0.f, .45f, .8f };      // 0: the iris's hexagon, 1: round (out of focus)
        const float gSoft[7] = { .16f, .14f, .2f, .16f, .15f, .24f, .32f };     // edge width, as a fraction of the radius
        float2 axis = length(P) > 1e-6f ? P / length(P) : float2(1.f, 0.f), across = float2(-axis.y, axis.x);
        if (inFrame > .001f)
            for (int k = 0; k < 7; k++) {
                float r = gr[k] * tanY;
                float rk = rot + float(k) * .37f;
                float jit = (h13(float3(float(k), 3.1f, 7.7f)) - .5f) * .012f * tanY;   // fixed: no flicker
                float3 g3 = 0.f;
                for (int ch = 0; ch < 3; ch++) {
                    // lateral colour: red imaged farther out along the axis and a touch larger than blue
                    float sp = float(1 - ch);                                     // R +1, G 0, B −1
                    float2 off = -P * gs[k] * .03f;                               // grows with distance from the centre…
                    off *= min(1.f, .3f * r / max(length(off), 1e-6f));          // …but a fringe, never a separate image
                    float2 c = -P * gs[k] + off * sp + across * jit;
                    float rc = r * (1.f + .025f * sp * (.5f + fabs(gs[k])));
                    float2 q2 = s - c;
                    float d = mix(lkHex(q2, rc, rk), length(q2) / rc, gRound[k]);
                    float w = gSoft[k];
                    float body = 1.f - smoothstep(1.f - w, 1.f + w * .5f, d);
                    float rim = exp(-pow((d - (1.f - w * .4f)) / max(w * .6f, .03f), 2.f));
                    // the reflection is brighter on the side toward the star
                    float side = .65f + .35f * dot(q2 / max(length(q2), 1e-6f), axis) * sign(gs[k]);
                    // mottled coating and dust in the larger ghosts
                    float tex = 1.f;
                    if (gr[k] > .04f) {
                        float2 u = q2 / rc;
                        tex = .8f + .4f * lkNoise(float3(u * 2.5f, float(k) * 5.3f));
                        tex *= 1.f - .35f * smoothstep(.62f, .8f, lkNoise(float3(u * 9.f, float(k) * 11.1f + 3.f)));
                    }
                    g3[ch] = (body * .6f + rim * .55f * side) * tex;
                }
                float2 c0 = -P * gs[k];
                float vig = 1.f - smoothstep(.6f, 1.2f, length(c0 / edge));
                out += Phi * gt[k] * g3 * gk[k] / (M_PI_F * r * r) * inFrame * vig;
            }
    }
    return out;
}
