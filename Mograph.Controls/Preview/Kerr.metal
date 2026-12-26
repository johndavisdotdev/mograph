// Mograph's realtime preview: a compute kernel, compiled at runtime by KerrPreview, with the custom layers spliced in.
//
// Every pixel's light ray is traced back from the camera in short steps. Gravity is part of the engine: every mesh
// with mass bends light. One body is exact (the Kerr metric in ingoing Kerr–Schild Cartesian coordinates); several are
// superposed, g = η + Σ f_i l_i l_i, the usual approximation (exact for one body, accurate away from close pairs). A
// body smaller than its horizon is a black hole. Inside a body that is not, its mass falls off as (r/R)³.
//   k_μ = (1, (rx + ay)/(r² + a²), (ry − ax)/(r² + a²), z/r),  f = 2Mr³/(r⁴ + a²z²),  in each body's own frame
// Photon state: position, covariant momentum p_i with p_T = −1 (conserved), and T. With L_i = 1 + k_i·p,
//   dx/dλ = p − Σ f_i L_i k_i,  dT/dλ = 1 + Σ f_i L_i,  dp/dλ = ½ ∇ Σ f_i L_i²   (gradient by forward-mode autodiff)
// For high-quality renders the numerical mode instead traces through a static, conformally flat metric
// ds² = −α²dt² + ψ⁴dx² solved on a grid from the Einstein constraint equations (punctures for black holes, uniform
// spheres for the other bodies): there rays follow Fermat's principle with index n = ψ²/α. A visible spacetime layer
// (a custom layer defining metric_lower, observer and trace, for wormholes and other exotic metrics) replaces both.
// With a solved spacetime (numerical = 2) rays run through the stored solution of the full Einstein equations, slice
// by slice in time: H = α√(γ^ij p_i p_j) − β^i p_i, dx^i/dt = ∂H/∂p_i, dp_i/dt = −∂H/∂x^i (traced back in time).
// Every step is a short straight segment, tested against the meshes' BVHs and the volume layers, so the whole scene is
// seen along the bent rays.
#include <metal_stdlib>
using namespace metal;

struct Uniforms {
    float4 X;                    // camera position (x, y, z)
    float4 U, eF, eR, eU;        // U: the camera's coordinate velocity dx/dT (xyz), w = 1 when it moves; its forward, right and up (xyz)
    float2 res;
    float fieldLo0, fieldLo1;    // numerical mode: the field grid's first node (x, y, z), node spacing and nodes per side
    float fieldLo2, fieldH, fieldN, tanY;
    float stars, camShift, time, debug; // stars: star field scale, negative when the display floor is on (its magnitude is the scale); camShift: film seconds the
                                 // camera's side is later by, its path having gone through wormholes; debug: see the end of the kernel
    float expo;
    int steps, guides, nBody;    // guides: draw the editor's ground grid; nBody: massive bodies
    int grade, nDisk, numerical, nWorm;  // numerical: trace through the solved field instead of the superposition; nWorm: wormholes
    float lightSpeed, histW, histK, chart;   // scene units per film second (0: instantaneous); the motion history's span
                                             // (s) and samples; −1: the chart body is seen in the outgoing chart
    int chartBody, universe, camSheet;       // which universe the camera is in (its sky), and its sheet
    float histLead;                          // how far past the film time the motion history runs (s): wormholes' later sides
};

static float h13(float3 p) { p = fract(p * .1031f); p += dot(p, p.zyx + 31.32f); return fract((p.x + p.y) * p.z); }
static float3 h33(float3 p) { p = fract(p * float3(.1031f, .1030f, .0973f)); p += dot(p, p.yxz + 33.33f); return fract((p.xxy + p.yxx) * p.zyx); }
static float vnoise(float3 p) {
    float3 i = floor(p), f = fract(p); f = f * f * (3.f - 2.f * f);
    return mix(mix(mix(h13(i), h13(i + float3(1, 0, 0)), f.x), mix(h13(i + float3(0, 1, 0)), h13(i + float3(1, 1, 0)), f.x), f.y),
               mix(mix(h13(i + float3(0, 0, 1)), h13(i + float3(1, 0, 1)), f.x), mix(h13(i + float3(0, 1, 1)), h13(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
static float fbm(float3 p) { return .5f * vnoise(p) + .3f * vnoise(p * 2.07f) + .2f * vnoise(p * 4.13f); }

// Blackbody colour (Helland's fit), squared to approximate linear light.
static float3 blackbody(float T) {
    T = clamp(T, 1000.f, 40000.f) / 100.f;
    float3 c;
    c.r = T <= 66.f ? 1.f : clamp(1.292936f * pow(T - 60.f, -.1332047f), 0.f, 1.f);
    c.g = T <= 66.f ? clamp(.3900816f * log(T) - .6318414f, 0.f, 1.f) : clamp(1.1298909f * pow(T - 60.f, -.0755148f), 0.f, 1.f);
    c.b = T >= 66.f ? 1.f : (T <= 19.f ? 0.f : clamp(.5432068f * log(T - 10.f) - 1.1962541f, 0.f, 1.f));
    return c * c;
}

// ── Kerr–Schild helpers ─────────────────────────────────────────────────────────────────────
struct D3 { float v; float3 d; };
static D3 d3(float v, float3 g) { D3 r; r.v = v; r.d = g; return r; }
static D3 operator+(D3 a, D3 b)     { return d3(a.v + b.v, a.d + b.d); }
static D3 operator-(D3 a, D3 b)     { return d3(a.v - b.v, a.d - b.d); }
static D3 operator*(D3 a, D3 b)     { return d3(a.v * b.v, a.d * b.v + b.d * a.v); }
static D3 operator/(D3 a, D3 b)     { float i = 1.0f / b.v; float q = a.v * i; return d3(q, (a.d - b.d * q) * i); }
static D3 operator+(D3 a, float b)  { return d3(a.v + b, a.d); }
static D3 operator*(float b, D3 a)  { return d3(a.v * b, a.d * b); }
static D3 d3sqrt(D3 a)              { float s = sqrt(max(a.v, 1e-30f)); return d3(s, a.d * (0.5f / s)); }

struct KR { float3 x; float3 p; float T; };
static KR operator+(KR a, KR b)    { KR o; o.x = a.x + b.x; o.p = a.p + b.p; o.T = a.T + b.T; return o; }
static KR operator*(float k, KR a) { KR o; o.x = k * a.x; o.p = k * a.p; o.T = k * a.T; return o; }

static float ksR(float3 x, float a) {
    float a2 = a * a, w = dot(x, x) - a2, s = sqrt(0.25f * w * w + a2 * x.z * x.z);
    float r2 = (w >= 0.0f) ? 0.5f * w + s : a2 * x.z * x.z / max(s - 0.5f * w, 1e-30f);
    return sqrt(max(r2, 1e-12f));
}

static KR ksRHS(KR s, float a, float sg) {
    float a2 = a * a;
    D3 X = d3(s.x.x, float3(1, 0, 0)), Y = d3(s.x.y, float3(0, 1, 0)), Z = d3(s.x.z, float3(0, 0, 1));
    D3 Z2 = Z * Z;
    D3 w = X * X + Y * Y + Z2 + (-a2);
    D3 sq = d3sqrt(0.25f * (w * w) + a2 * Z2);
    D3 r2 = (w.v >= 0.0f) ? 0.5f * w + sq : (a2 * Z2) / (sq - 0.5f * w);   // no cancellation inside
    D3 r = sg * d3sqrt(r2);                       // sg = −1: the sheet through the ring (r < 0)
    D3 den = r2 + a2;
    D3 kx = (r * X + a * Y) / den, ky = (r * Y + (-a) * X) / den, kz = Z / r;
    D3 f = 2.0f * (r * r2) / (r2 * r2 + a2 * Z2);
    D3 L = kx * d3(s.p.x, float3(0)) + ky * d3(s.p.y, float3(0)) + kz * d3(s.p.z, float3(0)) + 1.0f;
    D3 Q = f * (L * L);
    float fl = f.v * L.v;
    KR o;
    o.x = s.p - fl * float3(kx.v, ky.v, kz.v);
    o.p = 0.5f * Q.d;
    o.T = 1.0f + fl;
    return o;
}

static KR ksStep(KR y, float h, float a, float sg) {
    KR k1 = ksRHS(y, a, sg);
    KR k2 = ksRHS(y + (0.5f * h) * k1, a, sg);
    KR k3 = ksRHS(y + (0.5f * h) * k2, a, sg);
    KR k4 = ksRHS(y + h * k3, a, sg);
    return y + (h / 6.0f) * (k1 + 2.0f * k2 + 2.0f * k3 + k4);
}

// Φ − φ: shifts the Kerr–Schild azimuth to the Boyer–Lindquist one (for the disk texture; finite off the horizons)
static float ksG(float r, float a) {
    float s = sqrt(max(1.0f - a * a, 0.0f)), rp = 1.0f + s, rm = 1.0f - s;
    return a / max(rp - rm, 1e-4f) * log(max(fabs((r - rp) / (r - rm)), 1e-6f));
}

// Lower a contravariant 4-vector (T, x, y, z): g_{μν} = η_{μν} + f l_μ l_ν with l_μ = k_μ
static float4 ksLower(float4 v, float3 x, float a) {
    float r = ksR(x, a), den = r * r + a * a;
    float f = 2.0f * r * r * r / (r * r * r * r + a * a * x.z * x.z);
    float4 l = float4(1.0f, (r * x.x + a * x.y) / den, (r * x.y - a * x.x) / den, x.z / r);
    return float4(-v.x, v.y, v.z, v.w) + f * dot(l, v) * l;
}

// Traced back in time a ray may only cross the outer horizon outwards, with a finite dr/dT. Rays that only hug r+
// (dr/dT → 0 as T → −∞: they came out of the past horizon) could be pushed across by round-off and wrongly escape.
static bool ksHorizonBlack(float r0, float r1, float T0, float T1, float rp) {
    if ((r0 - rp) * (r1 - rp) >= 0.0f) return false;
    if (r1 < r0) return true;
    return fabs(r1 - r0) < 0.02f * fabs(T1 - T0);
}

static float3 sky(float3 d) {
    float3 c = 0;
    for (int l = 0; l < 2; l++) {
        float S = l == 0 ? 55.f : 130.f;
        float3 q = d * S, ci = floor(q), sp = ci + .2f + .6f * h33(ci);
        float b = pow(h13(ci + 7.1f), l == 0 ? 14.f : 24.f) * (l == 0 ? 9.f : 5.f);
        float k = smoothstep(.16f, 0.f, length(q - sp));
        float3 tint = mix(float3(1.f, .78f, .6f), float3(.7f, .82f, 1.f), h13(ci + 3.3f));
        c += tint * b * k;
    }
    float band = exp(-pow(dot(d, normalize(float3(.25f, .85f, .45f))), 2.f) * 16.f);
    c += float3(.55f, .48f, .42f) * band * (.25f + .75f * fbm(d * 5.f)) * .05f;
    return c;
}


// ── Layers: meshes, lights and custom shaders ─────────────────────────────────────────────
// Meshes are hit by the rays themselves: every step is a short straight segment, tested against each mesh's
// bounding-volume hierarchy, so under a spacetime layer meshes are lensed and hidden like everything else. Lighting is local: lights reach surfaces along straight lines (no
// lensing of the light itself), the usual approximation for small objects. Structs match SceneCompiler.cs.
struct Node  { float4 lo, hi; };
struct Tri   { float4 v0, e1, e2; };
struct TriN  { float4 n0, n1, n2; };
struct Inst  { float4x4 w2o, o2w; float4 lo, hi; int node, tri, mat, nmat; };
struct Mat   { float4 base, emit, extra; int4 tex0; int4 tex1; };   // tex0: colour, opacity, roughness, metalness; tex1.x: emission (texture × 8 + channel, or −1)
struct TriUV { float2 a, b, c; };
struct Tex   { int off, w, h, pad; };
struct Light { int type, shape, shadows, pad; float4 color, pos, dir, u, v; };
struct Scene {
    float4 lo, hi;
    float4 sh[9];
    float4 ambient;
    int nInst, nLights, envW, envH;
    int envSW, envSH, envBg, frame;
    float envRot, envIntensity, aoDist, time;
    int areaSamples, aoSamples, nVol, nScreen;
};
struct CustomHdr { int off; float opacity; int on; int pad; };
/// A star or planet look riding on a mesh instance (matches GpuLook in BodyLooks.cs; drawn in Bodies.metal).
struct Look { int4 info; float4 a, b, c, d, e, f, g, h; };
/// One anchored octave of a halogen planet's terrain (matches GpuOctave in HalogenPack.cs).
struct Octave { int4 cell; float4 frac; };
/// A halogen planet's world block (matches GpuWorld in HalogenPack.cs byte for byte; Look.info.w indexes it, −1: none).
/// phys: (radius km, gravity, O₂ bar, datum K) (lapse K/km, tropopause km, humidity, frost line km) (peak km, rift km,
/// storm cover, storm top km) (seed, Kn, air H km, n₀ in 1e20 cm⁻² per planet radius) (σ_R,Cl₂ 550 nm in 1e-20 cm², O₂
/// Rayleigh β at the datum per planet radius, 0, 0). kt: rgb-flat, xyz-flat, xyz-rayleigh, each k, w, r (3·Kn floats).
/// anchor: xyz the anchor in object space, w |anchor|² − 1 (NaN: not anchored); camRel: camera − anchor, w its altitude km.
/// lake: (offset into lakes, width, height, 0).
struct World { float4 phys[5]; float4 kt[54]; float4 anchor; float4 camRel; int4 lake; Octave oct[24]; };

/// What a custom layer's volume(...) sees at each step of a light ray: the point, the direction the ray runs (back
/// towards its source), the step length, the distance from the origin, film time, camera position and the pixel.
struct VolumeIn { float3 x; float3 dir; float dl; float r; float time; float3 camera; float2 uv; };
/// What a custom layer's screen(...) sees: normalised and pixel coordinates, resolution, time, and the image under it.
struct ScreenIn { float2 uv; float2 px; float2 res; float time; float4 color; };
/// A light ray traced back from the camera, as a spacetime layer's trace(...) moves it. x: position; p: covariant
/// spatial momentum, scaled so p_T = −1; T: coordinate time; E: the photon's energy for the camera; sheet: > 0 in our
/// universe (a spacetime may move rays to another sheet, where nothing is drawn); n: steps taken; open: 1 if a ray
/// still going at the step limit may show the background; aux: the spacetime's own; time: film seconds; camera: where
/// the ray started. Through a wormhole: shift is the film seconds its far side is later by (summed over the mouths
/// passed), hops the mouths passed, pend the mouth (index + 1) whose mid-throat the last step ended on, ball the mouth
/// (index, or −1) whose ball the ray is in.
struct Ray { float3 x; float3 p; float T; float E; float sheet; int n; float open; float4 aux; float time; float3 camera; float shift; int hops; int pend; int ball; int frame; };

struct Refs {
    constant Scene* s;
    device const Node* nodes; device const Tri* tris; device const TriN* trin;
    constant Inst* inst; constant Mat* mats; constant Light* lights;
    device const float4* env; device const float4* envS;
    device const TriUV* tuv; device const Tex* texs; device const uint* texels;
    // every mesh's past: histK samples of (w2o, o2w) over [tFilm − (histW − histLead), tFilm + histLead] (tFilm: the film
    // time; histLead: how far a wormhole's far side runs past it), crowded quadratically on tFilm (histTime), and the film
    // time at which the light being traced left (each ray sees each mesh where it was then: light-travel and Shapiro
    // delay, time dilation, an infalling mesh freezing at the horizon)
    device const float4x4* motion; float tFilm, histW, histLead, tEmit; int histK;
    constant Look* looks; int nLook;     // star and planet looks (Bodies.metal); their meshes' triangles are not drawn
    constant World* worlds; device const float* lakes;   // halogen planets' world blocks and lake maps (Halogen.metal)
};
/// The motion history's sample at the film time (SceneCompiler.HistoryPresent): with a lead, a quarter of the samples
/// cover the lead and the rest the past; with none, sample 0 is the film time.
static int histPresent(Refs R) { return R.histLead > 0.f ? R.histK / 4 : 0; }

/// Sample k's film time less the film time (SceneCompiler.HistoryTime): histLead·((P − k)/P)² up to the present sample
/// P, −back·((k − P)/(histK − 1 − P))² after it.
static float histTime(int k, Refs R) {
    int p = histPresent(R);
    if (k < p) { float a = float(p - k) / float(p); return R.histLead * a * a; }
    float b = float(k - p) / float(max(R.histK - 1 - p, 1)); return -max(R.histW - R.histLead, 0.f) * b * b;
}

/// A mesh's object-to-world pair at a film time, from its motion history: the two samples whose times bracket it, mixed
/// linearly in time (not in the sample index, which the samples' quadratic spacing makes nonlinear in time).
static void instAt(int i, float t, Refs R, thread float4x4& w2o, thread float4x4& o2w) {
    constant Inst& in = R.inst[i];
    if (R.histK < 2 || R.histW <= 0.f) { w2o = in.w2o; o2w = in.o2w; return; }
    int p = histPresent(R), n = R.histK - 1;
    float u = t - R.tFilm, back = max(R.histW - R.histLead, 0.f);   // u: from the film time, exact for t near it
    // the sample index at u, inverting histTime (the bracketing pair is then checked against the samples' times)
    float kf = u > 0.f && p > 0 ? float(p) * (1.f - sqrt(clamp(u / R.histLead, 0.f, 1.f)))
             : back > 0.f ? float(p) + sqrt(clamp(-u / back, 0.f, 1.f)) * float(n - p) : float(p);
    int k = clamp(int(kf), 0, n - 1);
    if (k > 0 && histTime(k, R) < u) k--;                         // rounding at a sample: keep u in [time(k + 1), time(k)]
    if (k < n - 1 && histTime(k + 1, R) > u) k++;
    float ta = histTime(k, R), tb = histTime(k + 1, R);
    float f = ta > tb ? clamp((ta - u) / (ta - tb), 0.f, 1.f) : 0.f;
    int b = (i * R.histK + k) * 2;
    // between these two samples the mesh went through a wormhole (marked by the compiler): it was at one place or the
    // other, never between them
    if (R.motion[b + 1][0].w != 0.f) f = step(.5f, f);
    w2o = R.motion[b] * (1.f - f) + R.motion[b + 2] * f;
    o2w = R.motion[b + 1] * (1.f - f) + R.motion[b + 3] * f;
    o2w[0].w = 0.f;
}

/// The motion history's part of Refs, from the frame's uniforms (the kernel and the probe below set it the same way).
static void motionRefs(thread Refs& R, constant Inst* inst, device const float4x4* motion, float time, float histLead, float histW, float histK) {
    R.inst = inst; R.motion = motion; R.tFilm = time; R.histLead = histLead; R.histW = histW; R.histK = int(histK); R.tEmit = time;
}

/// Probe (MotionHistoryTests): instAt for queries (film time t, instance i, 0, 0); out[2q], out[2q + 1] = w2o, o2w. p is
/// (film time, histLead, histW, histK).
kernel void motion_inst_probe(constant int& n [[buffer(0)]], constant Inst* inst [[buffer(1)]], device const float4x4* motion [[buffer(2)]],
    device const float4* p [[buffer(3)]], device const float4* q [[buffer(4)]], device float4x4* out [[buffer(5)]], uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    Refs R; motionRefs(R, inst, motion, p[0].x, p[0].y, p[0].z, p[0].w);
    float4x4 w2o, o2w; instAt(int(q[i].y), q[i].x, R, w2o, o2w);
    out[2 * i] = w2o; out[2 * i + 1] = o2w;
}

struct Hit { float t; int inst, tri; float u, v; };

static bool slab(float3 o, float3 inv, float3 lo, float3 hi, float tmax, thread float& tn) {
    float3 t0 = (lo - o) * inv, t1 = (hi - o) * inv;
    float3 mn = min(t0, t1), mx = max(t0, t1);
    float a = max(max(mn.x, mn.y), max(mn.z, 0.f)), b = min(min(mx.x, mx.y), min(mx.z, tmax));
    tn = a; return a <= b;
}

/// Nearest triangle on the segment a→b with parameter in (tmin, tmax).
static bool traceSeg(float3 a, float3 b, float tmin, float tmax, thread Hit& h, Refs R) {
    float3 d = b - a; h.t = tmax; bool found = false;
    float3 invw = 1.f / d; float tb;
    if (!slab(a, invw, R.s->lo.xyz - 1e-3f, R.s->hi.xyz + 1e-3f, tmax, tb)) return false;
    for (int i = 0; i < R.s->nInst; i++) {
        constant Inst& in = R.inst[i];
        if (!slab(a, invw, in.lo.xyz, in.hi.xyz, h.t, tb)) continue;
        if (R.mats[in.mat].tex1.y > 0) continue;            // a look draws this mesh as its exact sphere
        float4x4 w2o, o2w; instAt(i, R.tEmit, R, w2o, o2w);
        float3 o = (w2o * float4(a, 1.f)).xyz, od = (w2o * float4(d, 0.f)).xyz, inv = 1.f / od;
        int stack[48]; int sp = 0; int ni = 0;
        for (int guard = 0; guard < 4096; guard++) {
            Node n = R.nodes[in.node + ni];
            int cnt = as_type<int>(n.hi.w), first = as_type<int>(n.lo.w);
            if (cnt > 0) {
                for (int k = 0; k < cnt; k++) {
                    int ti = in.tri + first + k; Tri T = R.tris[ti];
                    float3 pv = cross(od, T.e2.xyz); float det = dot(T.e1.xyz, pv);
                    if (fabs(det) < 1e-14f) continue;
                    float id = 1.f / det; float3 tv = o - T.v0.xyz;
                    float u = dot(tv, pv) * id; if (u < 0.f || u > 1.f) continue;
                    float3 qv = cross(tv, T.e1.xyz); float v = dot(od, qv) * id; if (v < 0.f || u + v > 1.f) continue;
                    float t = dot(T.e2.xyz, qv) * id;
                    if (t > tmin && t < h.t) { h.t = t; h.inst = i; h.tri = ti; h.u = u; h.v = v; found = true; }
                }
            } else {
                float ta, tc;
                bool ha = slab(o, inv, R.nodes[in.node + first].lo.xyz, R.nodes[in.node + first].hi.xyz, h.t, ta);
                bool hc = slab(o, inv, R.nodes[in.node + first + 1].lo.xyz, R.nodes[in.node + first + 1].hi.xyz, h.t, tc);
                if (ha && hc) { int nearer = ta <= tc ? first : first + 1; if (sp < 48) stack[sp++] = ta <= tc ? first + 1 : first; ni = nearer; continue; }
                if (ha) { ni = first; continue; }
                if (hc) { ni = first + 1; continue; }
            }
            if (sp == 0) break;
            ni = stack[--sp];
        }
    }
    return found;
}

/// A texture's texel at uv (v down from the top row), bilinear, repeating. Raw 0–1 values (sRGB not decoded).
static float4 texSample(int t, float2 uv, Refs R) {
    Tex T = R.texs[t];
    float2 f = uv * float2(T.w, T.h) - .5f; float2 i0 = floor(f); float2 w = f - i0;
    int x0 = int(i0.x) % T.w, y0 = int(i0.y) % T.h; x0 += x0 < 0 ? T.w : 0; y0 += y0 < 0 ? T.h : 0;
    int x1 = (x0 + 1) % T.w, y1 = (y0 + 1) % T.h;
    device const uint* p = R.texels + T.off;
    float4 a = unpack_unorm4x8_to_float(p[y0 * T.w + x0]), b = unpack_unorm4x8_to_float(p[y0 * T.w + x1]);
    float4 c = unpack_unorm4x8_to_float(p[y1 * T.w + x0]), d = unpack_unorm4x8_to_float(p[y1 * T.w + x1]);
    return mix(mix(a, b, w.x), mix(c, d, w.x), w.y);
}
static float3 srgbToLinear(float3 c) { return select(pow((c + .055f) / 1.055f, 2.4f), c / 12.92f, c <= .04045f); }
/// A map's colour (sRGB decoded), or 1 when there is none.
static float3 mapRgb(int packed, float2 uv, Refs R) { return packed < 0 ? float3(1) : srgbToLinear(texSample(packed >> 3, uv, R).rgb); }
/// A map's channel (data, not decoded), or 1 when there is none.
static float mapScalar(int packed, float2 uv, Refs R) {
    if (packed < 0) return 1.f;
    float4 c = texSample(packed >> 3, uv, R); int ch = packed & 7;
    return ch == 0 ? c.r : ch == 1 ? c.g : ch == 2 ? c.b : ch == 3 ? c.a : ch == 5 ? 1.f - c.r : dot(c.rgb, float3(.2126f, .7152f, .0722f));
}

/// The material of a hit with its maps applied.
struct Surf { float3 base; float alpha; float rough, metal; float3 emit; };
static float2 hitUV(Hit h, Refs R) { TriUV t = R.tuv[h.tri]; return t.a * (1.f - h.u - h.v) + t.b * h.u + t.c * h.v; }
static float surfAlpha(constant Mat& m, float2 uv, float layerOpacity, Refs R) {
    float a = m.base.a * mapScalar(m.tex0.y, uv, R);
    if (m.extra.y >= 0.f) a = a >= m.extra.y ? 1.f : 0.f;     // alpha test
    return clamp(a * layerOpacity, 0.f, 1.f);
}
static Surf surface(constant Mat& m, float2 uv, float layerOpacity, Refs R) {
    Surf s;
    s.base = m.base.rgb * mapRgb(m.tex0.x, uv, R);
    s.alpha = surfAlpha(m, uv, layerOpacity, R);
    s.rough = clamp(m.emit.a * mapScalar(m.tex0.z, uv, R), .04f, 1.f);
    s.metal = clamp(m.extra.x * mapScalar(m.tex0.w, uv, R), 0.f, 1.f);
    s.emit = m.emit.rgb * mapRgb(m.tex1.x, uv, R);
    return s;
}

static float hitOpacity(Hit h, Refs R) {
    constant Inst& in = R.inst[h.inst];
    int sub = clamp(as_type<int>(R.tris[h.tri].v0.w), 0, max(in.nmat - 1, 0));
    constant Mat& m = R.mats[in.mat + sub];
    return surfAlpha(m, hitUV(h, R), in.lo.w, R);
}

static float looksTransmit(float3 a, float3 b, Refs R);   // Bodies.metal: planets' solid spheres

/// Light let through along a straight segment: the product of (1 − opacity) of what it passes.
static float transmit(float3 a, float3 b, Refs R) {
    if (R.s->nInst == 0) return 1.f;
    float T = R.nLook > 0 ? looksTransmit(a, b, R) : 1.f, t0 = 1e-4f; Hit h;
    for (int k = 0; k < 6 && T > .01f; k++) {
        if (!traceSeg(a, b, t0, 1.f, h, R)) break;
        T *= 1.f - hitOpacity(h, R); t0 = h.t + 1e-4f;
    }
    return T;
}

static float rnd(uint2 gid, float k) { return h13(float3(gid.x + .5f, gid.y + .5f, k * 7.31f + .17f)); }

static float3 envLookup(float3 d, Refs R, bool small) {
    constant Scene& s = *R.s;
    int w = small ? s.envSW : s.envW, h = small ? s.envSH : s.envH;
    if (w == 0) return 0;
    float u = .5f + (atan2(d.y, d.x) - s.envRot) / (2.f * M_PI_F); u -= floor(u);
    float v = acos(clamp(d.z, -1.f, 1.f)) / M_PI_F;
    float fx = u * w - .5f, fy = clamp(v * h - .5f, 0.f, h - 1.f);
    int x0 = int(floor(fx)), y0 = int(floor(fy)); float tx = fx - x0, ty = fy - y0;
    int x1 = (x0 + 1) % w; x0 = (x0 % w + w) % w; int y1 = min(y0 + 1, h - 1);
    device const float4* img = small ? R.envS : R.env;
    float4 c = mix(mix(img[y0 * w + x0], img[y0 * w + x1], tx), mix(img[y1 * w + x0], img[y1 * w + x1], tx), ty);
    return c.rgb;
}

static float3 shIrradiance(float3 n, Refs R) {
    constant float4* c = R.s->sh;
    float3 r = c[0].rgb * .282095f + c[1].rgb * .488603f * n.y + c[2].rgb * .488603f * n.z + c[3].rgb * .488603f * n.x
             + c[4].rgb * 1.092548f * n.x * n.y + c[5].rgb * 1.092548f * n.y * n.z + c[6].rgb * .315392f * (3.f * n.z * n.z - 1.f)
             + c[7].rgb * 1.092548f * n.x * n.z + c[8].rgb * .546274f * (n.x * n.x - n.y * n.y);
    return max(r, 0.f);
}

static float3 brdf(float3 N, float3 V, float3 L, float3 diff, float3 F0, float rough) {
    float NL = dot(N, L); if (NL <= 0.f) return 0;
    float3 H = normalize(L + V); float NH = max(dot(N, H), 0.f), NV = max(dot(N, V), 1e-3f), VH = max(dot(V, H), 0.f);
    float a = rough * rough, a2 = a * a, dd = NH * NH * (a2 - 1.f) + 1.f;
    float D = a2 / (M_PI_F * dd * dd);
    float3 F = F0 + (1.f - F0) * pow(1.f - VH, 5.f);
    float k = (rough + 1.f) * (rough + 1.f) / 8.f;
    float Vis = .25f / ((NL * (1.f - k) + k) * (NV * (1.f - k) + k));
    return (diff / M_PI_F + D * F * Vis) * NL;
}

static float rangeWindow(float d, float range) { if (range <= 0.f) return 1.f; float q = d / range; q = clamp(1.f - q * q * q * q, 0.f, 1.f); return q * q; }

static float3 shadeSurface(float3 P, float3 N, float3 V, Surf m, float3 camera, Refs R, uint2 gid) {
    constant Scene& s = *R.s;
    float3 base = m.base; float rough = m.rough, metal = m.metal;
    float3 diff = base * (1.f - metal), F0 = mix(float3(.04f), base, metal);
    float3 o = P + N * 2e-3f;
    float3 c = m.emit;
    float span = length(s.hi.xyz - s.lo.xyz) * 2.f + 1.f;
    for (int i = 0; i < s.nLights; i++) {
        constant Light& l = R.lights[i];
        float3 rad = l.color.rgb;
        switch (l.type) {
        case 0: case 1: {   // point, spot
            float3 Lv = l.pos.xyz - P; float d = length(Lv); float3 L = Lv / max(d, 1e-5f);
            float att = rangeWindow(d, l.color.w) / max(d * d, 1e-4f);
            if (l.type == 1) att *= smoothstep(l.dir.w, l.u.w, dot(-L, l.dir.xyz));
            if (att <= 0.f || dot(N, L) <= 0.f) break;
            float3 f = brdf(N, V, L, diff, F0, rough);
            float vis = 1.f;
            if (l.shadows) {
                float3 j = l.pos.w > 0.f ? l.pos.w * normalize(float3(rnd(gid, i * 3.1f) - .5f, rnd(gid, i * 3.1f + 1.f) - .5f, rnd(gid, i * 3.1f + 2.f) - .5f) + 1e-4f) : 0;
                vis = transmit(o, l.pos.xyz + j, R);
            }
            c += f * rad * att * vis;
            break;
        }
        case 2: {           // directional
            float3 L = -l.dir.xyz; if (dot(N, L) <= 0.f) break;
            float vis = l.shadows ? transmit(o, o + L * span, R) : 1.f;
            c += brdf(N, V, L, diff, F0, rough) * rad * vis;
            break;
        }
        case 3: {           // area: rectangle, disk or sphere, sampled
            int S = max(s.areaSamples, 1); float3 acc = 0;
            for (int k = 0; k < S; k++) {
                float r1 = (k + rnd(gid, i * 11.f + k)) / S, r2 = rnd(gid, i * 11.f + k + 5.5f);
                float3 q; float cosL;
                if (l.shape == 2) {
                    // sphere: sample the cap facing the point; radiance L of a sphere gives E = L π (R/d)² cos
                    float3 toP = normalize(P - l.pos.xyz);
                    float3 dirS = normalize(toP + (float3(r1, r2, rnd(gid, i * 13.f + k)) - .5f) * 1.6f);
                    q = l.pos.xyz + dirS * l.pos.w;
                    float3 Lc = l.pos.xyz - P; float dc = length(Lc);
                    float3 Ld = Lc / dc; if (dot(N, Ld) <= 0.f) continue;
                    float E = M_PI_F * (l.pos.w * l.pos.w) / max(dc * dc, l.pos.w * l.pos.w) * rangeWindow(dc, l.color.w);
                    float vis = l.shadows ? transmit(o, q, R) : 1.f;
                    acc += brdf(N, V, Ld, diff, F0, rough) * E * vis;
                    continue;
                }
                if (l.shape == 0) q = l.pos.xyz + (2.f * r1 - 1.f) * l.u.xyz + (2.f * r2 - 1.f) * l.v.xyz;
                else { float rr = sqrt(r1), ph = 2.f * M_PI_F * r2; q = l.pos.xyz + rr * cos(ph) * l.u.xyz + rr * sin(ph) * l.v.xyz; }
                float3 Lv = q - P; float d = length(Lv); float3 L = Lv / max(d, 1e-5f);
                cosL = dot(l.dir.xyz, -L);                    // one-sided: lights the side it faces
                if (cosL <= 0.f || dot(N, L) <= 0.f) continue;
                float vis = l.shadows ? transmit(o, q, R) : 1.f;
                acc += brdf(N, V, L, diff, F0, rough) * cosL * l.v.w / max(d * d, 1e-3f) * rangeWindow(d, l.color.w) * vis;
            }
            c += acc * rad / S;
            break;
        }
        case 4: {           // a point on an emissive mesh
            float3 Lv = l.pos.xyz - P; float d2 = max(dot(Lv, Lv), .02f); float3 L = Lv * rsqrt(d2);
            float cosL = dot(l.dir.xyz, -L); if (cosL <= 0.f || dot(N, L) <= 0.f) break;
            float vis = l.shadows ? transmit(o, l.pos.xyz, R) : 1.f;
            c += brdf(N, V, L, diff, F0, rough) * rad * cosL / d2 * vis;
            break;
        }
        case 5: {           // headlight from the camera, when the scene has no lights
            float3 L = normalize(camera - P);
            c += brdf(N, V, L, diff, F0, rough) * rad * 1.6f;
            break;
        }
        }
    }
    // environment: irradiance from its spherical harmonics, reflections from the map
    if (s.envW > 0) {
        c += diff * shIrradiance(N, R);
        float3 Rr = reflect(-V, N); float NV = max(dot(N, V), 0.f);
        float3 F = F0 + (max(float3(1.f - rough), F0) - F0) * pow(1.f - NV, 5.f);
        float3 spec = mix(envLookup(Rr, R, false), envLookup(Rr, R, true), smoothstep(.1f, .55f, rough));
        c += spec * F * s.envIntensity * (1.f - .6f * rough);
    }
    // ambient fill, darkened by nearby geometry
    if (any(s.ambient.rgb > 0.f)) {
        float ao = 1.f;
        if (s.aoSamples > 0 && s.ambient.w > 0.f) {
            float3 t = normalize(cross(abs(N.z) < .9f ? float3(0, 0, 1) : float3(1, 0, 0), N)), bt = cross(N, t);
            float occl = 0.f;
            for (int k = 0; k < s.aoSamples; k++) {
                float r1 = (k + rnd(gid, 91.f + k)) / s.aoSamples, r2 = rnd(gid, 97.f + k);
                float rr = sqrt(r1), ph = 2.f * M_PI_F * r2;
                float3 dirA = rr * cos(ph) * t + rr * sin(ph) * bt + sqrt(1.f - r1) * N;
                occl += 1.f - transmit(o, o + dirA * s.aoDist, R);
            }
            ao = 1.f - s.ambient.w * occl / s.aoSamples;
        }
        c += diff * s.ambient.rgb * ao;
    }
    return c;
}


// ── Built-in gravity ────────────────────────────────────────────────────────────────────────
/// A massive body (matches GpuBody in Gravity.cs). c: centre, mass M; ex, ey, ez: its axes (ez = spin axis), with
/// ex.w = a (spin × M), ey.w = R (its size), ez.w = 1 if it is a black hole; k: r₊, ISCO radius, a/M, r₋.
struct Body { float4 c, ex, ey, ez, k; };
/// An accretion disk (matches GpuDisk): body index, inner radius (0 = ISCO), outer radius, temperature (K); rotation
/// rate, Doppler on/off, brightness, opacity; c.x 1 for a disk solved as gas (drawn from the solve's gas, when the
/// light data carry it, in place of the painted disk).
struct Disk { float4 a, b, c; };
/// The description each ray is traced in: `chart` −1 describes body `chartBody` by the outgoing (white-hole) chart;
/// a ray's `sheet` −(i + 1) puts it at r < 0 of body i (through its ring), 1 is our sheet.
struct Chart { int chart, body; };

/// A wormhole (matches GpuWorm in Wormholes.cs), mouths 0 (A) and 1 (B). c: centre, mass; ex, ey, ez: the mouth's axes
/// (ez = spin axis), ex.w = J on that side; v: velocity (fraction of c); d: the dipole it carries (the other side's
/// field leaking through). k: throat radius b, mid-throat coordinate radius ρ_in, the shell's k, J at the throat.
/// t: film seconds mouth B's side is later than A's.
struct Worm { float4 c[2], ex[2], ey[2], ez[2], v[2], d[2]; float4 k, t; };

static float3 toBody(float3 x, Body B) { float3 d = x - B.c.xyz; return float3(dot(d, B.ex.xyz), dot(d, B.ey.xyz), dot(d, B.ez.xyz)); }

/// Right-hand side of the superposed Kerr–Schild geodesic equations (forward-mode autodiff gives ∇ of f L²).
static KR bodyRHS(KR s, constant Body* B, int nb, float sheet, Chart C) {
    KR o; o.x = s.p; o.T = 1.f; float3 gp = 0;
    for (int i = 0; i < nb; i++) {
        Body b = B[i]; float M = b.c.w; if (M <= 0.f) continue;
        bool outg = C.chart < 0 && C.body == i, neg = sheet == -float(i + 1);
        float a = outg ? -b.ex.w : b.ex.w, a2 = a * a, sgn = outg ? -1.f : 1.f;
        float3 d = s.x - b.c.xyz;
        D3 X = d3(dot(d, b.ex.xyz), b.ex.xyz), Y = d3(dot(d, b.ey.xyz), b.ey.xyz), Z = d3(dot(d, b.ez.xyz), b.ez.xyz);
        D3 Z2 = Z * Z;
        D3 w = X * X + Y * Y + Z2 + (-a2);
        D3 sq = d3sqrt(0.25f * (w * w) + a2 * Z2);
        D3 r2 = (w.v >= 0.0f) ? 0.5f * w + sq : (a2 * Z2) / (sq - 0.5f * w);
        D3 r = (neg ? -1.f : 1.f) * d3sqrt(r2);
        D3 den = r2 + a2;
        D3 kx = sgn * ((r * X + a * Y) / den), ky = sgn * ((r * Y + (-a) * X) / den), kz = sgn * (Z / r);
        D3 f = (2.0f * M) * ((r * r2) / (r2 * r2 + a2 * Z2));      // r < 0: f < 0, gravity repels
        float R = b.ey.w;
        if (b.ez.w < .5f && !neg && r.v < R) f = f * ((1.f / (R * R * R)) * (r * r2));   // inside a body that is not a hole
        float3 pl = float3(dot(s.p, b.ex.xyz), dot(s.p, b.ey.xyz), dot(s.p, b.ez.xyz));
        D3 L = pl.x * kx + pl.y * ky + pl.z * kz + 1.0f;
        D3 Q = f * (L * L);
        float fl = f.v * L.v;
        o.x -= fl * (kx.v * b.ex.xyz + ky.v * b.ey.xyz + kz.v * b.ez.xyz);
        gp += 0.5f * Q.d; o.T += fl;
    }
    o.p = gp;
    return o;
}

// ── Wormholes (see Wormholes.cs for the model) ──────────────────────────────────────────────
// Each mouth owns a ball of coordinate radius b/2 about its centre: outside it space is the Ellis wormhole's in its
// isotropic radius ρ (A = S = 1 + b²/4ρ²); inside, down to ρ_in, lies that mouth's half of the throat (areal radius b,
// S = b/ρ, A = 2 + 4u/b + k u², u = b/2 − ρ); the two inner spheres are one sphere (wormCross). With the bodies,
//   H = ½[−(1 + β·p)² + (1 + 2φ_d) γ^{ij} p_i p_j] − ½ Σ f L² + φ_d
// γ^{ij} = Ω⁻² [δ − e n n]: Ω the product of every mouth's S, e = 1 − S²/A² and n for the mouth whose ball holds the
// point (e = 0 outside them all). β: the mouths' frame dragging; f L²: the bodies' and the mouths' masses' Kerr–Schild
// terms (their null covectors made null under γ); φ_d: the dipoles.
static D3 d3c(float v) { return d3(v, float3(0.f)); }

/// What a Kerr–Schild term needs of the mouths' space at a point.
struct WormSpace { D3 iO, e, pn, rho; float3 d; };   // 1/Ω; e; p·n, ρ and x − c for the ball's mouth

/// One Kerr–Schild term: strength f and its flat unit covector l (world components, with gradients).
static void wormKS(D3 f, D3 lx, D3 ly, D3 lz, float3 p, thread const WormSpace& G, thread D3& Q, thread float3& fLk, thread float& fL) {
    D3 lp = p.x * lx + p.y * ly + p.z * lz;
    float3 l0 = float3(lx.v, ly.v, lz.v), d = G.d;
    D3 ln = d3(dot(l0, d), lx.d * d.x + ly.d * d.y + lz.d * d.z + l0) / G.rho;
    D3 iq = G.iO / d3sqrt(d3c(1.f) - G.e * (ln * ln));       // 1 / (Ω √(1 − e (l·n)²))
    D3 L = (lp - G.e * (ln * G.pn)) * iq + 1.f;
    Q = Q + f * (L * L);
    float fl = f.v * L.v;
    fLk += (fl * iq.v) * (l0 - (G.e.v * ln.v / G.rho.v) * d); fL += fl;
}

/// Hamilton's equations with wormholes; Hv: the Hamiltonian's value (0 on a light ray).
/// ball: the mouth (2 × wormhole + side) whose ball the point is taken to lie in, −1 for none, −2 to go by position.
/// Both forms of a mouth's chart run on smoothly past its surface, so a whole step can be taken in one of them.
static KR wormRHS(KR s, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C, int ball, thread float& Hv) {
    float3 p = s.p; float pp = dot(p, p);
    int nm = 2 * min(nw, 4);
    float3 beta = 0.f;
    D3 bp = d3c(0.f), phi = d3c(0.f), Om = d3c(1.f);
    WormSpace G; G.e = d3c(0.f); G.pn = d3c(0.f); G.rho = d3c(1.f); G.d = float3(0.f);
    float jk = 1.f; float3 jn = 0.f, xb = s.x;             // inside a ball the bodies are read on its surface
    for (int m = 0; m < nm; m++) {
        constant Worm& w = W[m >> 1]; int sd = m & 1;
        float b = w.k.x, rin = w.k.y, r0 = .5f * b;
        float3 d = s.x - w.c[sd].xyz; float rv = max(length(d), 1e-6f * b); float3 n = d / rv;
        float rc = max(rv, .5f * rin);
        D3 R = d3(rc, rv > .5f * rin ? n : float3(0.f)), Rt = d3(rv, n);
        D3 S, sP, rA;
        bool inside = ball == -2 ? rc < r0 : ball == m;
        if (!inside) {
            S = d3c(.25f * b * b) / (R * R) + 1.f;
            sP = R - d3c(.25f * b * b) / R; rA = R * S;
        } else {
            D3 u = d3(r0 - rc, -R.d);
            D3 A = (4.f / b) * u + w.k.z * (u * u) + 2.f;
            S = d3c(b) / R; sP = d3c(0.f); rA = d3c(b);
            G.e = d3c(1.f) - (S * S) / (A * A); G.pn = d3(dot(p, d), p) / Rt; G.rho = Rt; G.d = d;
            xb = w.c[sd].xyz + d * (r0 / rv); jk = r0 / rv; jn = n;
        }
        Om = Om * S;
        // frame dragging: ω = 2J/r³ about the mouth's axis, J running from the throat's to this side's over s = 0 … b
        float tt = sP.v / b; D3 sm = tt <= 0.f ? d3c(0.f) : tt >= 1.f ? d3c(1.f) : d3(tt * tt * (3.f - 2.f * tt), sP.d * (6.f * tt * (1.f - tt) / b));
        D3 J = (w.ex[sd].w - w.k.w) * sm + w.k.w;
        D3 om = (2.f * J) / (rA * rA * rA);
        float3 ez = w.ez[sd].xyz, ezd = cross(ez, d);
        bp = bp - om * d3(dot(ezd, p), cross(p, ez));
        beta -= om.v * ezd;
        float3 Dp = w.d[sd].xyz;
        if (dot(Dp, Dp) > 0.f) phi = phi + (d3(dot(Dp, d), Dp) / Rt) / (rA * rA);
    }
    G.iO = d3c(1.f) / Om;
    D3 iO2 = G.iO * G.iO;
    D3 Hk = .5f * (iO2 * ((-1.f) * (G.e * (G.pn * G.pn)) + pp));          // ½ γ^{ij} p_i p_j
    float3 gp = iO2.v * (p - (G.e.v * G.pn.v / G.rho.v) * G.d);            // γ^{ij} p_j
    D3 Q = d3c(0.f); float3 fLk = 0.f; float fL = 0.f;
    for (int m = 0; m < nm; m++) {
        // a mouth's own mass (few have one): U = (m/b) atan(b/s), π m / 2b at and inside the mouth; its covector is the radius
        float M = W[m >> 1].c[m & 1].w; if (M == 0.f) continue;
        float b = W[m >> 1].k.x, rin = W[m >> 1].k.y, r0 = .5f * b;
        float3 d = s.x - W[m >> 1].c[m & 1].xyz; float rv = max(length(d), 1e-6f * b); float3 n = d / rv;
        float rc = max(rv, .5f * rin);
        bool inside = ball == -2 ? rc < r0 : ball == m;
        D3 R = d3(rc, rv > .5f * rin ? n : float3(0.f)), sP = R - d3c(.25f * b * b) / R;
        D3 f = !inside ? (2.f * M / b) * d3(atan2(b, sP.v), sP.d * (-b / (b * b + sP.v * sP.v))) : d3c(M_PI_F * M / b);
        float ir = 1.f / rv;
        wormKS(f, d3(n.x, (float3(1.f, 0.f, 0.f) - n * n.x) * ir), d3(n.y, (float3(0.f, 1.f, 0.f) - n * n.y) * ir), d3(n.z, (float3(0.f, 0.f, 1.f) - n * n.z) * ir), p, G, Q, fLk, fL);
    }
    for (int i = 0; i < nb; i++) {
        Body b = B[i]; float M = b.c.w; if (M <= 0.f) continue;
        bool outg = C.chart < 0 && C.body == i, neg = sheet == -float(i + 1);
        float a = outg ? -b.ex.w : b.ex.w, a2 = a * a, sgn = outg ? -1.f : 1.f;
        float3 d = xb - b.c.xyz;
        float3 ex = b.ex.xyz, ey = b.ey.xyz, ez = b.ez.xyz;
        D3 X = d3(dot(d, ex), jk * (ex - jn * dot(jn, ex))), Y = d3(dot(d, ey), jk * (ey - jn * dot(jn, ey))), Z = d3(dot(d, ez), jk * (ez - jn * dot(jn, ez)));
        D3 Z2 = Z * Z;
        D3 w = X * X + Y * Y + Z2 + (-a2);
        D3 sq = d3sqrt(0.25f * (w * w) + a2 * Z2);
        D3 r2 = (w.v >= 0.0f) ? 0.5f * w + sq : (a2 * Z2) / (sq - 0.5f * w);
        D3 r = (neg ? -1.f : 1.f) * d3sqrt(r2);
        D3 den = r2 + a2;
        D3 kx = sgn * ((r * X + a * Y) / den), ky = sgn * ((r * Y + (-a) * X) / den), kz = sgn * (Z / r);
        D3 f = (2.0f * M) * ((r * r2) / (r2 * r2 + a2 * Z2));
        float Rb = b.ey.w;
        if (b.ez.w < .5f && !neg && r.v < Rb) f = f * ((1.f / (Rb * Rb * Rb)) * (r * r2));
        wormKS(f, ex.x * kx + ey.x * ky + ez.x * kz, ex.y * kx + ey.y * ky + ez.y * kz, ex.z * kx + ey.z * ky + ez.z * kz, p, G, Q, fLk, fL);
    }
    float b1 = 1.f + bp.v, c2 = 1.f + 2.f * phi.v;
    Hv = c2 * Hk.v - .5f * b1 * b1 - .5f * Q.v + phi.v;
    KR o;
    o.x = c2 * gp - b1 * beta - fLk;
    o.T = b1 + fL - 2.f * phi.v;
    o.p = -(c2 * Hk.d + (2.f * Hk.v + 1.f) * phi.d - b1 * bp.d - .5f * Q.d);
    return o;
}
/// The collapse's gravitational-wave burst (an artistic shortcut, not a solution of Einstein's equations): from the
/// pinch-off an outgoing shell about each mouth, seen by light as a weak potential
///   Φ = A (λ / max(R, λ)) sin(2πu) sin²(πu/3) sin²θ   for −3 ≤ u ≤ 0, else 0,   u = (R − R_s)/λ,
/// R_s the front's radius at the ray's time (T − T_pinch), θ from the mouth's spin axis (an axisymmetric pinch radiates
/// most about its equator): three wavelengths trailing a front that moves at c, nothing ahead of it (causal), and Φ and
/// ∇Φ both vanish at the train's ends (no edges in the image). Light is bent as in the weak field: dp/dλ = −2 ∇⊥Φ |p|².
/// Worm.t: y T_pinch (ray time), z A, w λ.
static float3 rippleKick(KR s, constant Worm* W, int nw) {
    float3 kick = 0.f;
    for (int w = 0; w < nw; w++) {
        float A = W[w].t.z; if (A <= 0.f) continue;
        float Rs = s.T - W[w].t.y; if (Rs <= 0.f) continue;
        float lam = W[w].t.w;
        for (int m = 0; m < 2; m++) {
            float3 d = s.x - W[w].c[m].xyz; float R = length(d); if (R < 1e-4f) continue;
            float u = (R - Rs) / lam; if (u > 0.f || u < -3.f) continue;
            float3 n = d / R; float c = dot(n, W[w].ez[m].xyz), s2 = 1.f - c * c;
            float sn = sin(6.2831853f * u), cs = cos(6.2831853f * u), wn = sin(1.0471976f * u), wc = cos(1.0471976f * u);
            float e = wn * wn, de = 2.0943951f * wn * wc;
            float S = sn * e, dS = 6.2831853f * cs * e + sn * de;
            float g = lam / max(R, lam), dg = R > lam ? -lam / (R * R) : 0.f;
            float dPhi = A * s2 * (dg * S + g * dS / lam);
            kick -= 2.f * dPhi * n;
        }
    }
    float3 ph = normalize(s.p);                                // bend only: the burst leaves the ray's energy alone
    return (kick - dot(kick, ph) * ph) * dot(s.p, s.p);
}
static KR gravRHS(KR s, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C, int ball) {
    if (nw == 0) return bodyRHS(s, B, nb, sheet, C);
    float H; KR o = wormRHS(s, B, nb, W, nw, sheet, C, ball, H);
    o.p += rippleKick(s, W, nw);
    return o;
}
static KR gravStep(KR y, float h, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C, int ball) {
    KR k1 = gravRHS(y, B, nb, W, nw, sheet, C, ball);
    KR k2 = gravRHS(y + (0.5f * h) * k1, B, nb, W, nw, sheet, C, ball);
    KR k3 = gravRHS(y + (0.5f * h) * k2, B, nb, W, nw, sheet, C, ball);
    KR k4 = gravRHS(y + h * k3, B, nb, W, nw, sheet, C, ball);
    return y + (h / 6.0f) * (k1 + 2.0f * k2 + 2.0f * k3 + k4);
}

static float4x4 inv4(float4x4 M) {
    float m[16], v[16];
    for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) m[c * 4 + r] = M[c][r];
    v[0]  =  m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
    v[4]  = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
    v[8]  =  m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
    v[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
    v[1]  = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
    v[5]  =  m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
    v[9]  = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
    v[13] =  m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
    v[2]  =  m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
    v[6]  = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
    v[10] =  m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
    v[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
    v[3]  = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
    v[7]  =  m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
    v[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
    v[15] =  m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
    float det = m[0] * v[0] + m[1] * v[4] + m[2] * v[8] + m[3] * v[12];
    float id = 1.f / (fabs(det) > 1e-30f ? det : 1e-30f);
    float4x4 o;
    for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) o[c][r] = v[c * 4 + r] * id;
    return o;
}
/// The inverse metric g^{μν} at x (index 0 is T), read off the Hamiltonian, which is ½ g^{μν} P_μ P_ν for P = (−1, p).
static float4x4 wormGinv(float3 x, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C, int ball) {
    KR s; s.x = x; s.T = 0.f; float h0, hp[3], hm[3];
    s.p = 0.f; wormRHS(s, B, nb, W, nw, sheet, C, ball, h0);
    for (int i = 0; i < 3; i++) {
        float3 e = float3(i == 0, i == 1, i == 2);
        s.p = e; wormRHS(s, B, nb, W, nw, sheet, C, ball, hp[i]);
        s.p = -e; wormRHS(s, B, nb, W, nw, sheet, C, ball, hm[i]);
    }
    float4x4 g; float gtt = 2.f * h0; g[0][0] = gtt;
    float gt[3], gd[3];
    for (int i = 0; i < 3; i++) { gt[i] = .5f * (hm[i] - hp[i]); gd[i] = hp[i] + hm[i] - gtt; g[0][i + 1] = gt[i]; g[i + 1][0] = gt[i]; g[i + 1][i + 1] = gd[i]; }
    for (int i = 0; i < 3; i++) for (int j = i + 1; j < 3; j++) {
        float hij; s.p = float3(i == 0 || j == 0, i == 1 || j == 1, i == 2 || j == 2); wormRHS(s, B, nb, W, nw, sheet, C, ball, hij);
        float v = hij - .5f * gtt + gt[i] + gt[j] - .5f * (gd[i] + gd[j]);
        g[i + 1][j + 1] = v; g[j + 1][i + 1] = v;
    }
    return g;
}
static float gdot(float4x4 g, float4 a, float4 b) { return dot(g * a, b); }
/// A frame at a point: 4-velocity u and three unit legs made from the given directions, in order, orthonormal under g.
struct Frame4 { float4 e[4]; };
static Frame4 frameOf(float4x4 g, float4 u, float3 a0, float3 a1, float3 a2) {
    Frame4 F; F.e[0] = u; float3 ax[3] = { a0, a1, a2 };
    for (int i = 0; i < 3; i++) {
        float4 a = float4(0.f, ax[i]);
        a += gdot(g, a, u) * u;
        for (int j = 1; j <= i; j++) a -= gdot(g, a, F.e[j]) * F.e[j];
        F.e[i + 1] = a * rsqrt(max(gdot(g, a, a), 1e-30f));
    }
    return F;
}
/// Who is at rest at a point (∂_T where that is timelike, else the fall along the normals of the T = const slices).
static float4 wormRest(float4x4 g, float4x4 gi) {
    float4 u = float4(1.f, 0.f, 0.f, 0.f); float nn = gdot(g, u, u);
    if (nn > -1e-4f) { u = -gi[0]; nn = gdot(g, u, u); }
    return u * rsqrt(max(-nn, 1e-30f));
}
/// The frame of the observer riding a mouth that moves at v (a fraction of c) past the one at rest there.
static Frame4 wormFrame(float4x4 g, float4x4 gi, float3 v, float3 a0, float3 a1, float3 a2) {
    float4 u = wormRest(g, gi); float v2 = dot(v, v);
    if (v2 > 1e-12f) {
        Frame4 r = frameOf(g, u, float3(1.f, 0.f, 0.f), float3(0.f, 1.f, 0.f), float3(0.f, 0.f, 1.f));
        v2 = min(v2, .9999f);
        u = rsqrt(1.f - v2) * (u + v.x * r.e[1] + v.y * r.e[2] + v.z * r.e[3]);
    }
    return frameOf(g, u, a0, a1, a2);
}
/// A direction at a point of mouth sd's inner sphere, carried to the other mouth: the spheres are joined point to
/// opposite point in the mouths' own axes, so a vector turns half a turn about the radius.
static float3 wormTurn(Worm w, int sd, float3 nl, float3 v) {
    float3 vl = float3(dot(v, w.ex[sd].xyz), dot(v, w.ey[sd].xyz), dot(v, w.ez[sd].xyz));
    vl = 2.f * dot(vl, nl) * nl - vl;
    return vl.x * w.ex[1 - sd].xyz + vl.y * w.ey[1 - sd].xyz + vl.z * w.ez[1 - sd].xyz;
}
/// Moving mouths (Wormholes.MotionFrame on the CPU, line for line): within 4b of a moving mouth, a sphere that moves
/// with it, a ray is followed in the frame the mouth is at rest in, where the geometry is the static snapshot's; going
/// in and out the photon is Lorentz-transformed about the mouth's worldline. The snapshot is the mouths at T = 0.
static bool wormMoves(constant Worm& w, int sd) { float3 v = w.v[sd].xyz; return dot(v, v) > 1e-12f; }
static int wormMotionAt(float3 x, float T, constant Worm* W, int nw) {
    for (int m = 0; m < 2 * nw; m++) {
        constant Worm& w = W[m >> 1]; int sd = m & 1; if (!wormMoves(w, sd)) continue;
        if (length(x - (w.c[sd].xyz + w.v[sd].xyz * T)) < 4.f * w.k.x) return m;
    }
    return -1;
}
static float wormMotionOut(constant Worm& w, int sd) {     // out beyond γR and a little: the way in stretched by up to γ
    float3 v = w.v[sd].xyz; return 4.04f * w.k.x * rsqrt(1.f - min(dot(v, v), .999999f));
}
static bool wormStays(int frame, float3 x, float T, constant Worm* W, int nw) {   // still in the frame it is in
    return frame < 0 ? wormMotionAt(x, T, W, nw) < 0 : length(x - W[frame >> 1].c[frame & 1].xyz) <= wormMotionOut(W[frame >> 1], frame & 1);
}
static void wormBallOf(thread Ray& ray, constant Worm* W, int nw) {
    ray.ball = -1;
    for (int m = 0; m < 2 * nw; m++) { constant Worm& w = W[m >> 1]; if (w.k.y < .5f * w.k.x && length(ray.x - w.c[m & 1].xyz) < .5f * w.k.x) ray.ball = m; }
}
static void wormMotion(thread Ray& ray, int m, bool into, constant Body* B, int nb, constant Worm* W, int nw, Chart C) {
    constant Worm& w = W[m >> 1]; float3 c = w.c[m & 1].xyz, V = w.v[m & 1].xyz;
    float v2 = min(dot(V, V), .999999f), sv = sqrt(v2), gam = rsqrt(1.f - v2);
    float3 vh = (into ? V : -V) / sv;
    // the event: separation from the mouth's worldline, contracted or stretched along v, and the clock's tilt
    float3 x = ray.x, x2; float T2;
    if (into) { float3 d = x - (c + V * ray.T); T2 = ray.T / gam - gam * dot(V, d); x2 = c + d + vh * ((gam - 1.f) * dot(d, vh)); }
    else { float3 d = x - c; T2 = gam * (ray.T + dot(V, d)); x2 = c + V * T2 + d - vh * ((1.f - 1.f / gam) * dot(d, vh)); }
    // the momentum: components in the static observer's frame here, boosted by v, rebuilt in the frame there
    float3 X1 = float3(1.f, 0.f, 0.f), Y1 = float3(0.f, 1.f, 0.f), Z1 = float3(0.f, 0.f, 1.f);
    float4x4 gi = wormGinv(x, B, nb, W, nw, ray.sheet, C, -2), g = inv4(gi);
    Frame4 e = frameOf(g, wormRest(g, gi), X1, Y1, Z1);
    float4 gk = g * (gi * float4(-1.f, ray.p));
    float c0 = -dot(gk, e.e[0]); float3 cv = float3(dot(gk, e.e[1]), dot(gk, e.e[2]), dot(gk, e.e[3]));
    float cp = dot(cv, vh);
    float b0 = gam * (c0 - sv * cp); float3 bv = cv + vh * ((gam - 1.f) * cp - gam * sv * c0);
    float4x4 gi2 = wormGinv(x2, B, nb, W, nw, ray.sheet, C, -2), g2 = inv4(gi2);
    Frame4 e2 = frameOf(g2, wormRest(g2, gi2), X1, Y1, Z1);
    float4 q = g2 * (b0 * e2.e[0] + bv.x * e2.e[1] + bv.y * e2.e[2] + bv.z * e2.e[3]);
    float en = max(-q.x, 1e-6f);
    ray.x = x2; ray.p = q.yzw / en; ray.E /= en; ray.T = T2;
    wormBallOf(ray, W, nw);
}
/// Carry a ray at mouth sd's inner sphere through mid-throat: what the observer riding the first mouth measures (its
/// components in that frame) is what the one riding the second measures. The momentum is rescaled to p_T = −1 on the
/// far side, the ray's energy for the camera with it: mouths that move, or sit at different potentials, shift light.
static void wormCross(thread Ray& ray, int m, constant Body* B, int nb, constant Worm* W, int nw, Chart C) {
    constant Worm& w = W[m >> 1]; int sd = m & 1; bool shell = w.k.y < .5f * w.k.x;
    float3 x = ray.x, d = x - w.c[sd].xyz, n = normalize(d);
    float3 t1 = normalize(cross(n, fabs(n.z) < .9f ? float3(0.f, 0.f, 1.f) : float3(1.f, 0.f, 0.f))), t2 = cross(n, t1);
    float4x4 gi = wormGinv(x, B, nb, W, nw, ray.sheet, C, shell ? m : -1), g = inv4(gi);
    float4 k = gi * float4(-1.f, ray.p), gk = g * k;
    Frame4 e = wormFrame(g, gi, float3(0.f), n, t1, t2);     // (a moving mouth's motion is its sphere's: wormMotion)
    float c0 = -dot(gk, e.e[0]), c1 = dot(gk, e.e[1]), c2 = dot(gk, e.e[2]), c3 = dot(gk, e.e[3]);
    float3 nl = float3(dot(n, w.ex[sd].xyz), dot(n, w.ey[sd].xyz), dot(n, w.ez[sd].xyz));
    float3 y = w.c[1 - sd].xyz - length(d) * (nl.x * w.ex[1 - sd].xyz + nl.y * w.ey[1 - sd].xyz + nl.z * w.ez[1 - sd].xyz);
    float4x4 gi2 = wormGinv(y, B, nb, W, nw, ray.sheet, C, shell ? (m ^ 1) : -1), g2 = inv4(gi2);
    Frame4 e2 = wormFrame(g2, gi2, float3(0.f), wormTurn(w, sd, nl, n), wormTurn(w, sd, nl, t1), wormTurn(w, sd, nl, t2));
    float4 q = g2 * (c0 * e2.e[0] + c1 * e2.e[1] + c2 * e2.e[2] + c3 * e2.e[3]);
    float en = max(-q.x, 1e-6f);
    ray.x = y; ray.p = q.yzw / en; ray.E /= en;
    ray.shift += (sd == 0 ? 1.f : -1.f) * w.t.x; ray.hops++; ray.ball = shell ? (m ^ 1) : -1;
    ray.frame = wormMoves(w, 1 - sd) ? (m ^ 1) : -1;        // now in the other mouth's rest frame, if it moves
}
/// f and the covariant null vector l of body i at x, in world axes.
static void bodyKS(float3 x, Body b, int i, float sheet, Chart C, thread float& f, thread float4& l) {
    bool outg = C.chart < 0 && C.body == i, neg = sheet == -float(i + 1);
    float M = b.c.w, a = outg ? -b.ex.w : b.ex.w; float3 q = toBody(x, b);
    float r = ksR(q, a) * (neg ? -1.f : 1.f), den = r * r + a * a;
    f = 2.f * M * r * r * r / (r * r * r * r + a * a * q.z * q.z);
    if (b.ez.w < .5f && !neg && r < b.ey.w) f *= r * r * r / (b.ey.w * b.ey.w * b.ey.w);
    float3 k = (outg ? -1.f : 1.f) * float3((r * q.x + a * q.y) / den, (r * q.y - a * q.x) / den, q.z / r);
    l = float4(1.f, k.x * b.ex.xyz + k.y * b.ey.xyz + k.z * b.ez.xyz);
}
static float4 gravLower(float4 v, float3 x, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C) {
    if (nw > 0) return inv4(wormGinv(x, B, nb, W, nw, sheet, C, -2)) * v;
    float4 o = float4(-v.x, v.y, v.z, v.w);
    for (int i = 0; i < nb; i++) { if (B[i].c.w <= 0.f) continue; float f; float4 l; bodyKS(x, B[i], i, sheet, C, f, l); o += f * dot(l, v) * l; }
    return o;
}
/// The observer whose worldline is normal to the T = const slices: n^μ ∝ −g^{μν}∂_νT. For g = η + f l l the inverse is
/// η − f l^♯ l^♯ (l null), so n ∝ (1 + Σf, −Σ f l) — exact for one body; the slices stay spacelike inside the horizons.
static float4 gravObserver(float3 x, constant Body* B, int nb, constant Worm* W, int nw, float sheet, Chart C) {
    if (nw > 0) { float4x4 gi = wormGinv(x, B, nb, W, nw, sheet, C, -2); return wormRest(inv4(gi), gi); }
    float4 U = float4(1.f, 0.f, 0.f, 0.f);
    for (int i = 0; i < nb; i++) { if (B[i].c.w <= 0.f) continue; float f; float4 l; bodyKS(x, B[i], i, sheet, C, f, l); U += float4(f, -f * l.yzw); }
    return U * rsqrt(max(-dot(gravLower(U, x, B, nb, W, nw, sheet, C), U), 1e-12f));
}

// Emission where a ray pierces a disk's plane: Keplerian orbit, Novikov–Thorne flux, Doppler and gravitational shift.
// r, L and time are in units of the body's mass.
static float4 diskAt(Disk D, float a, float risco, float rout, float time, float r, float ph, float L, float El) {
    float Om = 1.f / (pow(r, 1.5f) + a);
    float gtt = -(1.f - 2.f / r), gtp = -2.f * a / r, gpp = r * r + a * a + 2.f * a * a / r;
    float den = -(gtt + 2.f * Om * gtp + Om * Om * gpp);
    if (den <= 0.f) return 0;
    bool dop = D.b.y > .5f;
    float g = El / (rsqrt(den) * (1.f - Om * L));
    float rpk = risco * 49.f / 36.f, fmax = (1.f / 7.f) / (rpk * rpk * rpk);   // the flux peaks where √(r_isco/r) = 6/7
    float Fl = (1.f - sqrt(risco / r)) / (r * r * r) / fmax;
    float Tobs = D.a.w * pow(max(Fl, 0.f), .25f) * (dop ? g : 1.f);
    float I = Fl * (dop ? g * g * g * g : 1.f) * D.b.z;
    float p2 = ph - Om * time * D.b.x;
    float3 q = float3(cos(p2) * r, sin(p2) * r, 0.f);
    float n = fbm(q * .9f + float3(0, 0, log(r) * 3.f)), streak = vnoise(float3(log(r) * 22.f, p2 * 2.f, 0.f));
    float tex = .45f + .9f * n * (.7f + .5f * streak);
    float edge = smoothstep(risco, risco * 1.12f, r) * (1.f - smoothstep(rout * .7f, rout, r));
    float alpha = clamp(edge * (.55f + .55f * n), 0.f, .96f) * D.b.w;
    return float4(blackbody(Tobs) * I * tex * 2.2f, alpha);
}

/// The nearest disk crossing on the segment xp → x, on our sheet (emitT = 2 when none). `numerical`: the field's
/// isotropic radius is turned into an areal one for the disk physics, and the spin is ignored. `time`: the film time
/// the light left (the retarded time), so each disk turns on its own clock.
static void diskOne(Disk D, Body b, float3 xp, float3 x, float3 p, float El, float time, bool numerical, thread float4& emit, thread float& emitT);
static void diskEvent(float3 xp, float3 x, float3 p, float El, float time, float sheet, constant Body* B, constant Disk* Ds, int nd, bool numerical,
                      thread float4& emit, thread float& emitT) {
    if (sheet <= 0.f) return;
    for (int i = 0; i < nd; i++) { Disk D = Ds[i]; diskOne(D, B[int(D.a.x)], xp, x, p, El, time, numerical, emit, emitT); }
}
static void diskOne(Disk D, Body b, float3 xp, float3 x, float3 p, float El, float time, bool numerical, thread float4& emit, thread float& emitT) {
    {
        float M = b.c.w; if (M <= 0.f) return;
        float3 q0 = toBody(xp, b), q1 = toBody(x, b);
        if (q0.z * q1.z >= 0.f) return;
        float t = q0.z / (q0.z - q1.z); if (t >= emitT) return;
        float3 qs = mix(q0, q1, t);
        float a = numerical ? 0.f : b.k.z;
        float iso = length(qs), rc = numerical ? iso * (1.f + M / (2.f * iso)) * (1.f + M / (2.f * iso)) / M : ksR(qs / M, a);
        float risco = numerical ? 6.f : b.k.y / M;
        float rin = max(D.a.y > 0.f ? D.a.y : risco, b.ez.w < .5f ? b.ey.w / M : 0.f), rout = D.a.z;
        if (rc <= rin || rc >= rout || (!numerical && dot(qs.xy, qs.xy) < b.ex.w * b.ex.w)) return;
        float3 pq = float3(dot(p, b.ex.xyz), dot(p, b.ey.xyz), dot(p, b.ez.xyz));
        float L = (qs.x * pq.y - qs.y * pq.x) / M;
        float ph = atan2(qs.y, qs.x) - (numerical ? 0.f : atan2(a, rc) + ksG(rc, a));
        emit = diskAt(D, a, max(rin, risco), rout, time, rc, ph, L, El); emitT = t;
    }
}

/// One step of a ray under the bodies' superposed gravity and through the wormholes (the same return codes as a
/// spacetime layer's trace, and 4: the ray went through mid-throat to the other mouth without travelling).
static int gravTrace(thread Ray& ray, thread float4& emit, thread float& emitT, constant Body* B, int nb, constant Disk* Ds, int nd, constant Worm* W, int nw, Chart C) {
    if (ray.n == 0) {                                      // how far out a ray counts as escaped: aux.y; mass centre: aux.zwx
        float Rc = 0.f, Mx = 0.f, Mt = 0.f; float3 cm = 0;
        for (int i = 0; i < nb; i++) { Rc = max(Rc, length(ray.camera - B[i].c.xyz)); Mx = max(Mx, B[i].c.w); Mt += B[i].c.w; cm += B[i].c.w * B[i].c.xyz; }
        ray.aux.y = max(max(Rc * 1.25f + 15.f, 60.f * Mx), 60.f);
        if (Mt > 0.f) cm /= Mt;
        if (nw > 0) {                                      // the mouths are places a ray may come out of: all inside the escape radius
            if (!(Mt > 0.f)) { for (int m = 0; m < 2 * nw; m++) cm += W[m >> 1].c[m & 1].xyz; cm /= float(2 * nw); }
            for (int m = 0; m < 2 * nw; m++) { constant Worm& w = W[m >> 1]; ray.aux.y = max(ray.aux.y, max(length(w.c[m & 1].xyz - cm), length(w.c[m & 1].xyz - ray.camera)) * 1.25f + 15.f + 20.f * w.k.x); }
        }
        ray.aux.z = cm.x; ray.aux.w = cm.y; ray.aux.x = cm.z;
        wormBallOf(ray, W, nw);
        ray.frame = wormMotionAt(ray.x, 0.f, W, nw);         // a camera in a moving mouth's sphere sees from its frame
        if (ray.frame >= 0) wormMotion(ray, ray.frame, true, B, nb, W, nw, C);
    }
    if (ray.pend < 0) {                                    // the last step ended on a moving mouth's sphere: change frames
        int m = -ray.pend - 1; ray.pend = 0;
        if (ray.frame < 0) { wormMotion(ray, m, true, B, nb, W, nw, C); ray.frame = m; }
        else { wormMotion(ray, ray.frame, false, B, nb, W, nw, C); ray.frame = -1; }
        return 4;
    }
    if (ray.pend > 0) {                                    // the last step ended on a mid-throat sphere: come out of the other mouth
        int m = ray.pend - 1; ray.pend = 0;
        if (ray.hops >= 8) return 2;
        wormCross(ray, m, B, nb, W, nw, C); ray.open = 0.f;
        return 4;
    }
    float3 cm = float3(ray.aux.z, ray.aux.w, ray.aux.x);
    KR y; y.x = ray.x; y.p = ray.p; y.T = ray.T;
    KR d = gravRHS(y, B, nb, W, nw, ray.sheet, C, ray.ball);
    float sp = length(d.x);
    if (!(sp < 300.f)) return 1;
    // step: proportional to the distance from the nearest body, finer by ring singularities, never longer than flat
    float ds = clamp(.06f * length(ray.x - ray.camera) + .05f, .05f, 60.f);
    for (int i = 0; i < nb; i++) {
        Body b = B[i]; float M = b.c.w; if (M <= 0.f) continue;
        float3 q = toBody(y.x, b); float a = b.ex.w, r = ksR(q, a);
        float dsi = max(.07f * r, .004f * M);
        if (a > 0.f) { float rho = length(q.xy), dr = sqrt((rho - a) * (rho - a) + q.z * q.z); dsi = min(dsi, max(.3f * dr, .002f * M)); }
        ds = min(ds, dsi);
    }
    for (int m = 0; m < 2 * nw; m++) {                     // by a mouth: fine against its curvature; in its throat: against the shell's
        constant Worm& w = W[m >> 1]; float b = w.k.x, r0 = .5f * b, rv = length(y.x - w.c[m & 1].xyz);
        if (rv >= r0) ds = min(ds, max(.08f * (rv - r0), .01f * b));
        else { float u = r0 - rv; ds = min(ds, max(min(.06f * (r0 - w.k.y), .1f * (2.f + 4.f * u / b + w.k.z * u * u) / (4.f / b + 2.f * w.k.z * u)), 1e-4f * b)); }
    }
    for (int w = 0; w < nw; w++) {                         // by a collapse's wave shell: fine against its wavelength
        if (W[w].t.z <= 0.f) continue;
        float Rs = y.T - W[w].t.y, lam = W[w].t.w; if (Rs <= 0.f) continue;
        for (int m = 0; m < 2; m++) { float dR = fabs(length(y.x - W[w].c[m].xyz) - max(Rs, 0.f)); ds = min(ds, max(.12f * lam, .45f * (dR - 4.f * lam))); }
    }
    float Tp = y.T; float3 xp = y.x; float sh0 = ray.sheet;
    KR y0 = y; float hs = -ds / max(sp, 1e-4f);
    y = gravStep(y, hs, B, nb, W, nw, ray.sheet, C, ray.ball);
    float3 dir = y.x - xp;
    if (!(length(dir) < 3.f * ds + 1e-3f)) return 1;
    bool surf = false;
    for (int m = 0; m < 2 * nw; m++) {                     // across a mouth's surface the chart changes form, and a mouth's mass
        constant Worm& w = W[m >> 1]; float3 c = w.c[m & 1].xyz; float rs = .5f * w.k.x;   // sits on it (the force jumps): end the step
        if (!(w.k.y < rs)) continue;                       // on the surface, taken wholly in the form it started in
        bool in0 = ray.ball == m;
        if ((length(y.x - c) < rs) == in0) continue;
        float lo = 0.f, hi = 1.f;
        for (int it = 0; it < 8; it++) {
            float mid = .5f * (lo + hi); KR t = gravStep(y0, mid * hs, B, nb, W, nw, ray.sheet, C, ray.ball);
            if ((length(t.x - c) < rs) == in0) lo = mid; else { hi = mid; y = t; }
        }
        ray.ball = in0 ? -1 : m; dir = y.x - xp; surf = true;
        break;
    }
    for (int m = 0; m < 2 * nw && !surf; m++) {            // through a mid-throat sphere: end the step on it
        constant Worm& w = W[m >> 1]; float3 c = w.c[m & 1].xyz; float rin = w.k.y;
        float r1 = length(y.x - c), r0 = length(xp - c);
        if (r1 >= rin || r1 >= r0) continue;
        if (r0 > rin) {
            float lo = 0.f, hi = 1.f; KR ys = y0;
            for (int it = 0; it < 10; it++) {
                float mid = .5f * (lo + hi); KR t = gravStep(y0, mid * hs, B, nb, W, nw, ray.sheet, C, ray.ball);
                if (length(t.x - c) >= rin) { lo = mid; ys = t; } else hi = mid;
            }
            y = ys;
        } else y = y0;
        ray.pend = m + 1; dir = y.x - xp;
        break;
    }
    if (!surf && ray.pend == 0 && nw > 0 && !wormStays(ray.frame, y.x, y.T, W, nw)) {
        // into or out of a moving mouth's sphere: end the step on it (where frames change is then the same whatever the
        // step), and change frames at the start of the next, which travels nothing
        float lo = 0.f, hi = 1.f; KR ys = y;
        for (int it = 0; it < 12; it++) {
            float mid = .5f * (lo + hi); KR t = gravStep(y0, mid * hs, B, nb, W, nw, ray.sheet, C, ray.ball);
            if (wormStays(ray.frame, t.x, t.T, W, nw)) lo = mid; else { hi = mid; ys = t; }
        }
        y = ys; dir = y.x - xp;
        ray.pend = ray.frame < 0 ? -(wormMotionAt(y.x, y.T, W, nw) + 1) : -(ray.frame + 1);
    }
    ray.x = y.x; ray.p = y.p; ray.T = y.T;
    bool far = true;
    for (int m = 0; m < 2 * nw; m++) {                     // a mouth whose mass has outgrown its throat is a black hole: f = 1 at s_h
        constant Worm& w = W[m >> 1]; float b = w.k.x, M = w.c[m & 1].w;
        if (M * M_PI_F < b) continue;
        float sh = b / tan(min(b / (2.f * M), 1.5697f)), rh = .5f * (sh + sqrt(sh * sh + b * b));
        float r0 = length(xp - w.c[m & 1].xyz), r1 = length(y.x - w.c[m & 1].xyz);
        if (ksHorizonBlack(r0 / M, r1 / M, Tp / M, y.T / M, rh / M)) return 2;
        if (-y.T > 40.f * M && fabs(r1 - rh) < .1f * rh) return 2;
        if (r1 < 3.f * rh) far = false;
    }
    for (int i = 0; i < nb; i++) {
        Body b = B[i]; float M = b.c.w; if (M <= 0.f || b.ez.w < .5f) continue;      // only black holes have horizons and rings
        float a = b.ex.w; float3 q0 = toBody(xp, b), q1 = toBody(y.x, b);
        bool neg = sh0 == -float(i + 1), outg = C.chart < 0 && C.body == i;
        if (a > 0.f && q0.z * q1.z < 0.f) {                // through the disc the ring spans: onto the other sheet
            float t = q0.z / (q0.z - q1.z); float3 qs = mix(q0, q1, t);
            if (dot(qs.xy, qs.xy) < a * a) { ray.sheet = neg ? 1.f : -float(i + 1); if (t < emitT) { emitT = t; emit = 0; } }
        }
        float rho1 = length(q1.xy); if ((rho1 - a) * (rho1 - a) + q1.z * q1.z < 4e-4f * M * M) return 2;   // the ring singularity
        if (neg) continue;                                 // no horizons at r < 0
        float r0 = ksR(q0, a), r1 = ksR(q1, a), rp = b.k.x, rm = b.k.w;
        if (outg) {
            // the outgoing chart covers the white hole (between the horizons) and our new universe; it ends at r₋,
            // beyond which lie the region we came through and the universe before
            if (r1 < rm * 1.02f) return 2;
        } else {
            if (ksHorizonBlack(r0 / M, r1 / M, Tp / M, y.T / M, rp / M)) return 2;
            if (rm > 1e-3f * M && ksHorizonBlack(r0 / M, r1 / M, Tp / M, y.T / M, rm / M)) return 2;   // the Cauchy horizon's other branch
            if (-y.T > 40.f * M && (fabs(r1 - rp) < .25f * M || fabs(r1 - rm) < .1f * M)) return 2;   // stuck on a horizon
        }
        if (r1 < 3.f * rp) far = false;
    }
    diskEvent(xp, y.x, y.p, ray.E, ray.time, sh0 > 0.f && ray.sheet > 0.f ? 1.f : -1.f, B, Ds, nd, false, emit, emitT);
    bool out = dot(dir, y.x - cm) > 0.f;
    ray.open = far && out ? 1.f : 0.f;
    if (length(y.x - cm) > ray.aux.y && out) return 3;
    return 0;
}

// ── Numerical mode: the constraint equations solved for one moment (see FieldSolver in Gravity.cs) ────────────────
struct Field { float3 lo; float h; int n; };
static float2 fieldSample(float3 x, Field F, device const float2* g) {
    if (F.n < 2) return 0;
    float3 q = (x - F.lo) / F.h; float m = float(F.n - 1);
    if (any(q < 0.f) || any(q > m)) return 0;
    int3 i = min(int3(q), int3(F.n - 2)); float3 t = q - float3(i);
    int n = F.n;
    #define G(dx, dy, dz) g[((i.z + dz) * n + (i.y + dy)) * n + (i.x + dx)]
    float2 c00 = mix(G(0,0,0), G(1,0,0), t.x), c10 = mix(G(0,1,0), G(1,1,0), t.x), c01 = mix(G(0,0,1), G(1,0,1), t.x), c11 = mix(G(0,1,1), G(1,1,1), t.x);
    #undef G
    return mix(mix(c00, c10, t.y), mix(c01, c11, t.y), t.z);
}
/// ψ and αψ at x, and their gradients: analytic punctures and spheres, plus the solved remainders.
static void fieldAt(float3 x, constant Body* B, int nb, Field F, device const float2* g, thread float& psi, thread float& aps, thread float3& gpsi, thread float3& gaps) {
    float2 w = fieldSample(x, F, g);
    psi = 1.f + w.x; aps = 1.f + w.y; gpsi = 0; gaps = 0;
    if (F.n >= 2) {
        float e = .5f * F.h;
        for (int k = 0; k < 3; k++) {
            float3 o = 0; o[k] = e;
            float2 dd = (fieldSample(x + o, F, g) - fieldSample(x - o, F, g)) / (2.f * e);
            gpsi[k] = dd.x; gaps[k] = dd.y;
        }
    }
    for (int i = 0; i < nb; i++) {
        Body b = B[i]; float M = b.c.w; if (M <= 0.f) continue;
        float3 d = x - b.c.xyz; float r = max(length(d), 1e-4f);
        float phi; float3 gr;
        if (b.ez.w > .5f) { phi = .5f * M / r; gr = -.5f * M * d / (r * r * r); }          // a puncture
        else {
            float R = b.ey.w;
            if (r >= R) { phi = .5f * M / r; gr = -.5f * M * d / (r * r * r); }
            else { phi = M * (3.f * R * R - r * r) / (4.f * R * R * R); gr = -M * d / (2.f * R * R * R); }
        }
        psi += phi; aps -= phi; gpsi += gr; gaps -= gr;
    }
}
/// Fermat's principle with n = ψ²/α = ψ³/(αψ), for H = ½(p² − n²): dx/dλ = −p, dp/dλ = −n∇n (traced back in time);
/// coordinate time runs dt = n |dx|.
static KR numRHS(KR s, constant Body* B, int nb, Field F, device const float2* g) {
    float psi, aps; float3 gpsi, gaps; fieldAt(s.x, B, nb, F, g, psi, aps, gpsi, gaps);
    aps = max(aps, 1e-4f);
    float n = psi * psi * psi / aps; float3 gn = n * (3.f * gpsi / psi - gaps / aps);
    KR o; o.x = -s.p; o.p = -n * gn; o.T = -n * length(s.p); return o;
}
static float4 numLower(float4 v, float3 x, constant Body* B, int nb, Field F, device const float2* g) {
    float psi, aps; float3 a, b; fieldAt(x, B, nb, F, g, psi, aps, a, b); float al = aps / psi, p4 = psi * psi * psi * psi;
    return float4(-al * al * v.x, p4 * v.yzw);
}
static float4 numObserver(float3 x, constant Body* B, int nb, Field F, device const float2* g) {
    float psi, aps; float3 a, b; fieldAt(x, B, nb, F, g, psi, aps, a, b); return float4(psi / max(aps, 1e-4f), 0.f, 0.f, 0.f);
}
static int numTrace(thread Ray& ray, thread float4& emit, thread float& emitT, constant Body* B, int nb, constant Disk* Ds, int nd, Field F, device const float2* g) {
    if (ray.n == 0) {
        float Rc = 0.f, Mx = 0.f, Mt = 0.f; float3 cm = 0;
        for (int i = 0; i < nb; i++) { Rc = max(Rc, length(ray.camera - B[i].c.xyz)); Mx = max(Mx, B[i].c.w); Mt += B[i].c.w; cm += B[i].c.w * B[i].c.xyz; }
        ray.aux.y = max(max(Rc * 1.25f + 15.f, 60.f * Mx), 60.f);
        if (Mt > 0.f) cm /= Mt; ray.aux.z = cm.x; ray.aux.w = cm.y; ray.aux.x = cm.z;
    }
    float3 cm = float3(ray.aux.z, ray.aux.w, ray.aux.x);
    float ds = clamp(.06f * length(ray.x - ray.camera) + .05f, .05f, 60.f);
    for (int i = 0; i < nb; i++) { Body b = B[i]; if (b.c.w <= 0.f) continue; ds = min(ds, max(.07f * length(ray.x - b.c.xyz), .004f * b.c.w)); }
    if (F.n >= 2) ds = min(ds, max(F.h, .07f * length(ray.x - ray.camera)));
    KR y; y.x = ray.x; y.p = ray.p; y.T = ray.T;
    float n0 = length(y.p); float h = ds / max(n0, 1e-4f);
    KR k1 = numRHS(y, B, nb, F, g), k2 = numRHS(y + (.5f * h) * k1, B, nb, F, g), k3 = numRHS(y + (.5f * h) * k2, B, nb, F, g), k4 = numRHS(y + h * k3, B, nb, F, g);
    float3 xp = y.x;
    y = y + (h / 6.f) * (k1 + 2.f * k2 + 2.f * k3 + k4);
    float3 dir = y.x - xp;
    if (!(length(dir) < 3.f * ds + 1e-3f)) return 1;
    ray.x = y.x; ray.p = y.p; ray.T = y.T;
    diskEvent(xp, y.x, y.p, ray.E, ray.time, 1.f, B, Ds, nd, true, emit, emitT);
    float psi, aps; float3 a, b; fieldAt(y.x, B, nb, F, g, psi, aps, a, b);
    if (aps / psi < .01f) return 2;                       // at a horizon: the lapse vanishes
    bool out = dot(dir, y.x - cm) > 0.f;
    ray.open = out && aps / psi > .5f ? 1.f : 0.f;
    if (length(y.x - cm) > ray.aux.y && out) return 3;
    return 0;
}


// ── The solved spacetime ────────────────────────────────────────────────────────────────────
// Buffer nrh (see SolvedSpacetime.LightData): [0] level 0's nodes a side, [1] slices S, [2] table size, [3] [4] level 0's
// extent (offsets from the centre), [5–7] the centre, [8] box slots per slice G, [9] mouths, [10] the gas halves a node
// carries after the 40 (0, or 5: the disks' density and temperature over their peaks, Eulerian velocity); from
// NR_HEAD (11): slice times (S), level 0's node
// offsets (ns), the node index as a function of offset (table); then per slice: level 0's data offset (2 floats: low 24
// bits, the rest) and G slots of 8 floats, finest first: present, nodes a side, origin (3), spacing, data offset (2).
// Buffer nrd: 40 halves per node (45 with gas). SolvedSpacetime.SampleLight is this function on the CPU, line for line.
struct NRD { device const float* h; device const half* d; };
constant int NR_HEAD = 11;
/// Fields k0 … k0 + nk − 1 of the nodes about x at time t, interpolated (linear in time, trilinear in space).
static bool nrSampleK(float3 x, float t, NRD D, thread float* f, int k0, int nk) {
    int ns = int(D.h[0]), nsl = int(D.h[1]), tn = int(D.h[2]), G = int(D.h[8]);
    float lo = D.h[3], hi = D.h[4]; float3 d = x - float3(D.h[5], D.h[6], D.h[7]);
    if (nsl < 1 || any(d <= lo) || any(d >= hi)) return false;
    device const float* times = D.h + NR_HEAD; device const float* tab = times + nsl + ns; device const float* dir = tab + tn;
    int S = 40 + int(D.h[10]);
    float3 q0;
    for (int a = 0; a < 3; a++) { float sv = (d[a] - lo) / (hi - lo) * float(tn - 1); int i0 = clamp(int(sv), 0, tn - 2); q0[a] = mix(tab[i0], tab[i0 + 1], sv - float(i0)); }
    q0 = clamp(q0, 0.f, float(ns) - 1.001f);
    int s0 = 0, s1 = 0; float wt = 0.f;
    if (t >= times[nsl - 1]) { s0 = s1 = nsl - 1; }
    else if (t > times[0]) { int a = 0, b = nsl - 1; while (b - a > 1) { int m = (a + b) / 2; if (times[m] <= t) a = m; else b = m; } s0 = a; s1 = b; wt = (t - times[a]) / max(times[b] - times[a], 1e-6f); }
    for (int k = 0; k < nk; k++) f[k] = 0.f;
    for (int sl = 0; sl < 2; sl++) {
        float ws = sl == 0 ? 1.f - wt : wt; if (ws <= 0.f) continue;
        device const float* e = dir + (sl == 0 ? s0 : s1) * (2 + 8 * G);
        int n = ns; float3 q = q0; long off = long(e[0]) + (long(e[1]) << 24);
        for (int g = 0; g < G; g++) {                      // the finest box holding x, else level 0
            device const float* b = e + 2 + 8 * g; if (b[0] == 0.f) continue;
            int bn = int(b[1]); float3 qb = (x - float3(b[2], b[3], b[4])) / b[5];
            if (any(qb < 1.f) || any(qb > float(bn - 2))) continue;
            n = bn; q = qb; off = long(b[6]) + (long(b[7]) << 24); break;
        }
        int3 i = int3(q); float3 w = q - float3(i);
        device const half* base = D.d + off * S + k0;
        for (int c8 = 0; c8 < 8; c8++) {
            int ox = c8 & 1, oy = (c8 >> 1) & 1, oz = c8 >> 2;
            float wc = ws * (ox ? w.x : 1.f - w.x) * (oy ? w.y : 1.f - w.y) * (oz ? w.z : 1.f - w.z);
            if (wc <= 0.f) continue;
            device const half* nd = base + (long(long(i.z + oz) * n + i.y + oy) * n + i.x + ox) * S;
            for (int k = 0; k < nk; k++) f[k] += wc * float(nd[k]);
        }
    }
    return true;
}
static bool nrSample(float3 x, float t, NRD D, thread float* f) { return nrSampleK(x, t, D, f, 0, 40); }
/// The disks' gas about x at time t (header [10] says whether the data carry it): density and temperature over their
/// peaks at the start, Eulerian velocity v^i.
static bool nrGas(float3 x, float t, NRD D, thread float* g) { return int(D.h[10]) >= 5 && nrSampleK(x, t, D, g, 40, 5); }
/// The stored node spacing near x at time t (the slices are coarser than the solve): the finest box's that holds x.
static float nrSpacing(float3 x, float t, NRD D) {
    int ns = int(D.h[0]), nsl = int(D.h[1]), tn = int(D.h[2]), G = int(D.h[8]); float lo = D.h[3], hi = D.h[4];
    device const float* times = D.h + NR_HEAD; device const float* tab = times + nsl + ns; device const float* dir = tab + tn;
    if (G > 0 && nsl > 0) {
        int s = nsl - 1;
        if (t < times[nsl - 1]) { int a = 0, b = nsl - 1; while (b - a > 1) { int m = (a + b) / 2; if (times[m] <= t) a = m; else b = m; } s = t > times[0] ? b : 0; }
        device const float* e = dir + s * (2 + 8 * G);
        for (int g = 0; g < G; g++) {
            device const float* b = e + 2 + 8 * g; if (b[0] == 0.f) continue;
            float3 qb = (x - float3(b[2], b[3], b[4])) / b[5];
            if (any(qb < 1.f) || any(qb > b[1] - 2.f)) continue;
            return b[5];
        }
    }
    float3 d = x - float3(D.h[5], D.h[6], D.h[7]);
    float sp = 1e9f;
    for (int a = 0; a < 3; a++) {
        float sv = clamp((d[a] - lo) / (hi - lo) * float(tn - 1), 0.f, float(tn - 2)); int i0 = int(sv);
        float slope = (tab[i0 + 1] - tab[i0]) / ((hi - lo) / float(tn - 1));
        sp = min(sp, 1.f / max(slope, 1e-6f));
    }
    return sp;
}
static float3 nrRaise(thread const float* f, float3 p) {
    return float3(f[16] * p.x + f[17] * p.y + f[18] * p.z, f[17] * p.x + f[19] * p.y + f[20] * p.z, f[18] * p.x + f[20] * p.y + f[21] * p.z);
}
static KR nrRHS(KR s, float tcam, NRD D) {
    float f[40]; KR o; o.T = 1.f;
    if (!nrSample(s.x, tcam + s.T, D, f)) { o.x = normalize(s.p); o.p = 0; return o; }   // outside the grid: flat
    float al = max(f[0], 1e-5f); float3 gp = nrRaise(f, s.p);
    float pp = sqrt(max(dot(s.p, gp), 1e-20f));
    o.x = al * gp / pp - float3(f[4], f[5], f[6]);
    float3 p = s.p;
    for (int i = 0; i < 3; i++) {
        float dbp = f[7 + 3 * i] * p.x + f[8 + 3 * i] * p.y + f[9 + 3 * i] * p.z;
        int b = 22 + 6 * i;
        float dg = f[b] * p.x * p.x + f[b + 3] * p.y * p.y + f[b + 5] * p.z * p.z + 2.f * (f[b + 1] * p.x * p.y + f[b + 2] * p.x * p.z + f[b + 4] * p.y * p.z);
        o.p[i] = -pp * f[1 + i] + dbp - al / (2.f * pp) * dg;
    }
    return o;
}
static float4 nrLower(float4 v, float3 x, float t, NRD D) {
    float f[40]; if (!nrSample(x, t, D, f)) return float4(-v.x, v.yzw);
    float g0 = f[16], g1 = f[17], g2 = f[18], g3 = f[19], g4 = f[20], g5 = f[21];
    float c0 = g3 * g5 - g4 * g4, c1 = g2 * g4 - g1 * g5, c2 = g1 * g4 - g2 * g3, id = 1.f / (g0 * c0 + g1 * c1 + g2 * c2);
    float l01 = c1 * id, l02 = c2 * id, l12 = (g1 * g2 - g0 * g4) * id;
    float3x3 gl = float3x3(float3(c0 * id, l01, l02), float3(l01, (g0 * g5 - g2 * g2) * id, l12), float3(l02, l12, (g0 * g3 - g1 * g1) * id));
    float3 be = float3(f[4], f[5], f[6]), bl = gl * be; float al = f[0];
    return float4((-al * al + dot(bl, be)) * v.x + dot(bl, v.yzw), bl * v.x + gl * v.yzw);
}
static float4 nrObserver(float3 x, float t, NRD D) {
    float f[40]; if (!nrSample(x, t, D, f)) return float4(1.f, 0.f, 0.f, 0.f);
    float al = max(f[0], 1e-4f); return float4(1.f, -f[4], -f[5], -f[6]) / al;
}
// Wormhole mouths the solve holds (header [9] of them, 16 floats each after everything else: centre, join radius a,
// the frame's axes; a mouth's partner is the next or the one before). A ray inside a mouth's join sphere is carried to
// the other mouth: x → T(x) (inversion in the sphere, then the antipodal map between the frames), and its momentum, a
// covector, by the inverse transpose of T's derivative. SolvedSpacetime.CrossLight is this on the CPU, line for line.
static device const float* nrMouths(NRD D) {
    int ns = int(D.h[0]), nsl = int(D.h[1]), tn = int(D.h[2]), G = int(D.h[8]);
    return D.h + NR_HEAD + nsl + ns + tn + nsl * (2 + 8 * G);
}
/// The tilt of the solver's slices that a wormhole's time offset makes (Offset.jl's offsetf): film time at x is
/// (solver time + f(x))/c. Mouth B's entry carries the ramp in its last three floats (R, L, f_B; zeros: no offset):
/// f = f_B inside R of the mouth, 0 beyond R + L, and between them a smooth step (C²) whose slope stays below light's.
static float nrOffsetF(float3 x, NRD D) {
    int M = int(D.h[9]); device const float* mo = nrMouths(D); float f = 0.f;
    for (int m = 0; m < M; m++) {
        device const float* e = mo + 16 * m; float R = e[13], L = e[14], fB = e[15];
        if (fB == 0.f || L <= 0.f) continue;
        const float ee = .5f, k = 1.f / (1.f - ee);       // Offset.jl's OFFSET_E
        float s = (length(x - float3(e[0], e[1], e[2])) - R) / L, q;
        if (s <= 0.f) q = 0.f; else if (s >= 1.f) q = 1.f;
        else if (s < ee) { float v = s / ee; q = k * ee * (v * v * v - .5f * v * v * v * v); }
        else if (s > 1.f - ee) { float v = (1.f - s) / ee; q = 1.f - k * ee * (v * v * v - .5f * v * v * v * v); }
        else q = k * (s - .5f * ee);
        f += fB * (1.f - q);
    }
    return f;
}
/// The mouths a ray meets at solver time t: when they moved (mouth 0's slot 13 is 1) each slice's own, 13 floats a
/// mouth after the tracks, from the slice nearest t; else the mouths' block (16 floats a mouth). `st`: the stride.
static device const float* nrMouthsAt(float t, NRD D, thread int& st) {
    device const float* mo = nrMouths(D); int M = int(D.h[9]); st = 16;
    if (M == 0 || mo[13] != 1.f) return mo;
    int nsl = int(D.h[1]), best = 0; float bd = 1e30f;
    for (int s = 0; s < nsl; s++) { float dd = fabs(D.h[NR_HEAD + s] - t); if (dd < bd) { bd = dd; best = s; } }
    device const float* tr = mo + 16 * M; int ntr = int(tr[0]), nsm = int(tr[1]);
    st = 13; return tr + 4 + ntr * (1 + 4 * nsm) + 13 * M * best;
}
static bool nrCross(thread float3& x, thread float3& p, float t, NRD D) {
    int M = int(D.h[9]), st; device const float* mo = nrMouthsAt(t, D, st);
    for (int m = 0; m < M; m++) {
        device const float* e = mo + st * m;
        float3 d = x - float3(e[0], e[1], e[2]); float r2 = dot(d, d), a = e[3];
        if (r2 >= a * a || r2 < 1e-12f) continue;
        device const float* o = mo + st * (m ^ 1);
        float3 ex = float3(e[4], e[5], e[6]), ey = float3(e[7], e[8], e[9]), ez = float3(e[10], e[11], e[12]);
        float3 ox = float3(o[4], o[5], o[6]), oy = float3(o[7], o[8], o[9]), oz = float3(o[10], o[11], o[12]);
        float om = a * a / r2;
        float3 dl = float3(dot(d, ex), dot(d, ey), dot(d, ez)), pl = float3(dot(p, ex), dot(p, ey), dot(p, ez));
        float3 yl = -om * dl, ql = (pl - dl * (2.f * dot(dl, pl) / r2)) * (-1.f / om);
        x = float3(o[0], o[1], o[2]) + ox * yl.x + oy * yl.y + oz * yl.z;
        p = ox * ql.x + oy * ql.y + oz * ql.z;
        return true;
    }
    return false;
}
/// Disks in the solved spacetime: each is drawn round its hole where the hole was when the light passed (the holes'
/// tracks follow the mouths in the header; between two samples either side of a wormhole crossing the nearer one is
/// taken; a hole that has fallen into a closed mouth has no place, and its disk is gone).
static void nrDiskEvent(float3 xp, float3 x, float3 p, float El, float time, float T, NRD D, constant Body* B, constant Disk* Ds, int nd,
                        thread float4& emit, thread float& emitT) {
    if (nd < 1) return;
    device const float* tr = nrMouths(D) + 16 * int(D.h[9]);
    int nt = int(tr[0]), K = int(tr[1]); float t0 = tr[2], dt = tr[3];
    for (int i = 0; i < nd; i++) {
        Disk Dk = Ds[i]; int bi = int(Dk.a.x); Body b = B[bi];
        if (Dk.c.x > .5f && int(D.h[10]) >= 5) continue;       // solved: its gas is drawn (nrGasStep)
        for (int k = 0; k < nt; k++) {
            device const float* e = tr + 4 + k * (1 + 4 * K);
            if (int(e[0]) != bi) continue;
            float s = clamp((T - t0) / dt, 0.f, float(K) - 1.001f); int j = int(s); float f = s - float(j);
            device const float* a = e + 1 + 4 * j;
            if (a[3] != a[7]) f = step(.5f, f);
            float3 c = mix(float3(a[0], a[1], a[2]), float3(a[4], a[5], a[6]), f);
            if (!all(isfinite(c))) { b.c.w = 0.f; break; }
            b.c.xyz = c; break;
        }
        diskOne(Dk, b, xp, x, p, El, time, true, emit, emitT);
    }
}

/// The solved disks' gas on one step of a ray (xp → x, the metric `f` at x, −p_t = 1 there), by Kirchhoff's law: a
/// blackbody source at the gas's temperature (the first solved disk layer's temperature where p/ρ is at its starting
/// peak, in proportion to p/ρ; brightness as T⁴), and an opacity in proportion to the density (the layer's opacity: an
/// optical depth of 0.4 per hole mass of path at the starting peak density). Both are the gas's own: the step's length
/// is the one the gas measures (the Eulerian length times −p·u over −p·n), and its colour and brightness are shifted by
/// g = E_camera / (−p·u) and g⁴ (the layer's Doppler switch). u = W(1/α, v − β/α) from the solve's Eulerian velocity.
static void nrGasStep(float3 xp, float3 x, float3 p, float El, float t, NRD D, thread const float* f, constant Body* B, constant Disk* Ds, int nd,
                      thread float4& emit, thread float& emitT) {
    if (int(D.h[10]) < 5) return;
    int k = -1; for (int i = 0; i < nd; i++) if (Ds[i].c.x > .5f) { k = i; break; }
    if (k < 0) return;
    float q[5]; if (!nrGas(.5f * (xp + x), t, D, q)) return;
    float rho = q[0]; if (!(rho > 1e-4f)) return;
    Disk Dk = Ds[k]; float M = max(B[int(Dk.a.x)].c.w, 1e-6f);
    float g0 = f[16], g1 = f[17], g2 = f[18], g3 = f[19], g4 = f[20], g5 = f[21];
    float c0 = g3 * g5 - g4 * g4, c1 = g2 * g4 - g1 * g5, c2 = g1 * g4 - g2 * g3, id = 1.f / (g0 * c0 + g1 * c1 + g2 * c2);
    float l01 = c1 * id, l02 = c2 * id, l12 = (g1 * g2 - g0 * g4) * id;
    float3x3 gl = float3x3(float3(c0 * id, l01, l02), float3(l01, (g0 * g5 - g2 * g2) * id, l12), float3(l02, l12, (g0 * g3 - g1 * g1) * id));
    float3 dx = x - xp; float ell = sqrt(max(dot(dx, gl * dx), 0.f));
    float al = max(f[0], 1e-4f); float3 be = float3(f[4], f[5], f[6]);
    float3 v = float3(q[2], q[3], q[4]); float W = rsqrt(max(1.f - dot(v, gl * v), 1e-4f));
    float3 ui = W * (v - be / al);
    float Efl = W / al - dot(p, ui), Eeu = sqrt(max(dot(p, nrRaise(f, p)), 1e-20f));
    if (!(Efl > 1e-6f)) return;
    float tau = .4f * Dk.b.w / M * rho * ell * Efl / Eeu;
    if (!(tau > 1e-6f)) return;
    bool dop = Dk.b.y > .5f; float g = El / Efl, th = clamp(q[1], 0.f, 4.f);
    float Tobs = Dk.a.w * th * (dop ? g : 1.f);
    float I = th * th * th * th * (dop ? g * g * g * g : 1.f) * Dk.b.z;
    float a = 1.f - exp(-tau); float3 rgb = blackbody(Tobs) * I * 2.2f;
    if (emitT < 2.f) {                                     // a painted disk on this step too: it in front, the gas behind
        float a0 = emit.a, at = 1.f - (1.f - a0) * (1.f - a);
        emit = float4((emit.rgb * a0 + (1.f - a0) * rgb * a) / max(at, 1e-6f), at);
    } else { emit = float4(rgb, a); emitT = .5f; }
}

static int nrTrace(thread Ray& ray, thread float4& emit, thread float& emitT, float tcam, NRD D, constant Body* B, int nb, constant Disk* Ds, int nd) {
    // (after a mouth, ray.camera is where the ray came out: the steps start small again there)
    float dist = length(ray.x - ray.camera);
    float ds = clamp(.04f * dist + .03f, .03f, 40.f);
    for (int i = 0; i < nb; i++) { Body b = B[i]; if (b.c.w <= 0.f) continue; ds = min(ds, max(.06f * length(ray.x - b.c.xyz), .01f * b.c.w)); }
    { int M = int(D.h[9]); device const float* mo = nrMouths(D);
      for (int m = 0; m < M; m++) { device const float* e = mo + 16 * m; ds = min(ds, max(.1f * length(ray.x - float3(e[0], e[1], e[2])), .02f * e[3])); } }
    float f0[40]; bool inside = nrSample(ray.x, tcam + ray.T, D, f0);
    if (inside) ds = min(ds, max(.5f * nrSpacing(ray.x, tcam + ray.T, D), .02f * dist + .01f));
    float3 cm = float3(D.h[5], D.h[6], D.h[7]);
    KR y; y.x = ray.x; y.p = ray.p; y.T = ray.T;
    float h = -ds;
    float3 xp = y.x;
    if (!inside) { y.x -= normalize(y.p) * ds; y.T -= ds; }
    else {
        KR k1 = nrRHS(y, tcam, D), k2 = nrRHS(y + (.5f * h) * k1, tcam, D), k3 = nrRHS(y + (.5f * h) * k2, tcam, D), k4 = nrRHS(y + h * k3, tcam, D);
        y = y + (h / 6.f) * (k1 + 2.f * k2 + 2.f * k3 + k4);
    }
    if (!all(isfinite(y.x)) || !all(isfinite(y.p))) return 1;
    bool crossed = nrCross(y.x, y.p, tcam + y.T, D);
    float f[40]; bool now = nrSample(y.x, tcam + y.T, D, f);
    float al = 1.f;
    if (now) {
        al = f[0];
        // keep −p_t = 1 (it changes along the ray in a changing spacetime); E carries the change, for the redshifts
        float H = al * sqrt(max(dot(y.p, nrRaise(f, y.p)), 1e-20f)) - dot(float3(f[4], f[5], f[6]), y.p);
        if (H > 1e-6f) { y.p /= H; ray.E /= H; }
    }
    ray.x = y.x; ray.p = y.p; ray.T = y.T;
    if (crossed) { ray.hops++; ray.camera = y.x; ray.open = 0.f; return 4; }                // through a mouth: nothing is hit across the jump
    nrDiskEvent(xp, y.x, y.p, ray.E, ray.time, tcam + y.T, D, B, Ds, nd, emit, emitT);
    if (now) nrGasStep(xp, y.x, y.p, ray.E, tcam + y.T, D, f, B, Ds, nd, emit, emitT);
    if (now && al < .03f) return 2;                       // at a horizon: the lapse has collapsed
    bool out = dot(y.x - xp, y.x - cm) > 0.f;
    ray.open = out && (!now || al > .5f) ? 1.f : 0.f;
    float hiR = D.h[4];
    if (!now && out && length(y.x - cm) > max(3.f * hiR, length(ray.camera - cm) * 1.5f + 50.f)) return 3;
    return 0;
}

// ── The flat scene ──────────────────────────────────────────────────────────────────────────
// Without a spacetime layer rays are straight: Minkowski metric, the camera at rest. The steps grow with the distance
// from the camera (each is still an exact straight segment); volume layers are sampled along them.
static float4 flatLower(float4 v) { return float4(-v.x, v.y, v.z, v.w); }
static int flatTrace(thread Ray& r, thread float4& emit, thread float& emitT) {
    float dist = length(r.x - r.camera);
    float ds = clamp(.06f * dist + .05f, .05f, 60.f);
    r.x += normalize(-r.p) * ds; r.T -= ds; r.open = 1.f;
    return dist > 4000.f ? 3 : 0;
}

/// The editor's ground grid on the plane z = 0, at a point p seen from the camera with a pixel of `pix` radians:
/// lines every unit and every ten units, fading out where they would alias, the x axis red and the y axis green.
/// Returns a display-space colour and coverage; it is drawn along the rays, so meshes hide it and spacetimes bend it.
static float4 gridAt(float3 p, float3 cam, float pix) {
    float d = length(p - cam), w = max(d * pix, 1e-4f);
    float2 q = p.xy;
    float2 g1 = abs(fract(q + .5f) - .5f), g10 = abs(fract(q * .1f + .5f) - .5f) * 10.f;
    float a1 = (1.f - smoothstep(.5f * w, 1.5f * w, min(g1.x, g1.y))) * clamp(1.f - w / .2f, 0.f, 1.f) * .28f;
    float a10 = (1.f - smoothstep(.5f * w, 1.5f * w, min(g10.x, g10.y))) * clamp(1.f - w / 2.f, 0.f, 1.f) * .5f;
    float ax = (1.f - smoothstep(.7f * w, 2.f * w, fabs(q.y))) * clamp(1.f - w / 6.f, 0.f, 1.f);
    float ay = (1.f - smoothstep(.7f * w, 2.f * w, fabs(q.x))) * clamp(1.f - w / 6.f, 0.f, 1.f);
    float3 c = float3(.62f); float a = max(a1, a10);
    if (ax > 0.f) { c = mix(c, float3(.95f, .32f, .32f), ax); a = max(a, ax * .85f); }
    if (ay > ax) { c = mix(c, float3(.45f, .88f, .36f), ay); a = max(a, ay * .85f); }
    return float4(c, a * exp(-d / 600.f));
}

// @@CUSTOM_LAYERS@@

// ── Clocks and colours ──────────────────────────────────────────────────────────────────────
/// Everything a ray needs to know about the geometry, for measuring 4-vectors away from the ray loop.
struct Grav { int st; constant uchar* cp; constant CustomHdr* ch; constant Body* B; int nb; bool num; Field F; device const float2* field; Chart C; float c; bool relativistic; bool nr; NRD D; float tnr;
              constant Worm* W; int nw; float4x4 gCam; float3 xCam; };   // with wormholes: the metric at the camera, kept
static float4 lowerG(float4 v, float3 x, float sheet, thread const Grav& G) {
    if (G.st < 0 && G.nr) return nrLower(v, x, G.tnr, G.D);
    if (G.st < 0 && G.nw > 0 && all(x == G.xCam)) return G.gCam * v;
    return G.st >= 0 ? stLower(G.st, v, x, G.cp, G.ch) : G.nb == 0 && G.nw == 0 ? flatLower(v) : G.num ? numLower(v, x, G.B, G.nb, G.F, G.field) : gravLower(v, x, G.B, G.nb, G.W, G.nw, sheet, G.C);
}
/// Who is "at rest" at x: the static observer u ∝ ∂_T where that is timelike (hovering: outside every ergosphere);
/// where it is not, nothing can stay still and the observer falls along the normals to the T = const slices.
static float4 observerG(float3 x, float sheet, thread const Grav& G) {
    if (G.st < 0 && G.nr) return nrObserver(x, G.tnr, G.D);
    if (G.st < 0 && G.nw > 0) return gravObserver(x, G.B, G.nb, G.W, G.nw, sheet, G.C);
    if (G.st < 0 && G.nb > 0 && !G.num) {
        float4 V = float4(1.f, 0.f, 0.f, 0.f); float nn = -dot(gravLower(V, x, G.B, G.nb, G.W, G.nw, sheet, G.C), V);
        if (nn > 1e-4f) return V * rsqrt(nn);
    }
    return G.st >= 0 ? stObserver(G.st, x, G.cp, G.ch) : G.nb == 0 ? float4(1.f, 0.f, 0.f, 0.f) : G.num ? numObserver(x, G.B, G.nb, G.F, G.field) : gravObserver(x, G.B, G.nb, G.W, G.nw, sheet, G.C);
}
/// Light whose frequency is multiplied by g (g < 1 redshift): the spectrum, read as three bands at 610, 550 and 465 nm
/// with tails into the infrared and ultraviolet, is resampled at λ·g, and the intensity scales as g⁴ (I_ν/ν³ is the
/// same for every observer, and the band itself narrows by g).
static float bandAt(float3 c, float l) {
    if (l >= 610.f) return c.r * max(1.f - (l - 610.f) / 900.f, 0.f);
    if (l >= 550.f) return mix(c.g, c.r, (l - 550.f) / 60.f);
    if (l >= 465.f) return mix(c.b, c.g, (l - 465.f) / 85.f);
    return c.b * max(1.f - (465.f - l) / 250.f, 0.f);
}
static float3 shiftColor(float3 c, float g) {
    if (fabs(g - 1.f) < 1e-3f) return c;
    g = clamp(g, 1e-3f, 1e3f);
    float3 o = float3(bandAt(c, 610.f * g), bandAt(c, 550.f * g), bandAt(c, 465.f * g));
    float g2 = g * g; return o * g2 * g2;
}

/// Surfaces on the segment a→b between parameters lo and hi, nearest first, composited into (col, Tr).
static void meshSegment(float3 a, float3 b, float lo, float hi, thread float3& col, thread float& Tr, float3 camera, Refs R, uint2 gid, thread const Ray& ray, thread const Grav& G, float sheet) {
    float t0 = lo; Hit h;
    for (int k = 0; k < 6 && Tr > .02f; k++) {
        if (!traceSeg(a, b, t0, hi, h, R)) return;
        constant Inst& in = R.inst[h.inst];
        Tri T = R.tris[h.tri]; TriN TN = R.trin[h.tri];
        int sub = clamp(as_type<int>(T.v0.w), 0, max(in.nmat - 1, 0));
        Surf m = surface(R.mats[in.mat + sub], hitUV(h, R), in.lo.w, R);
        float alpha = m.alpha;
        t0 = h.t + 1e-5f;
        if (alpha < .002f || abs(in.hi.w - sheet) > .5f) continue;   // a mesh on the other side of a ring is not here
        float3 P = mix(a, b, h.t), V = normalize(a - b);
        float3 n = TN.n0.xyz * (1.f - h.u - h.v) + TN.n1.xyz * h.u + TN.n2.xyz * h.v;
        float4x4 w2o, o2w; instAt(h.inst, R.tEmit, R, w2o, o2w);
        float3x3 wt = float3x3(w2o[0].xyz, w2o[1].xyz, w2o[2].xyz);
        float3 N = transpose(wt) * n;
        if (!(dot(N, N) > 1e-20f)) N = transpose(wt) * cross(T.e1.xyz, T.e2.xyz);
        N = normalize(N);
        if (dot(N, V) < 0.f) N = -N;                       // both sides render
        float3 c = shadeSurface(P, N, V, m, camera, R, gid);
        // the surface's own clock and motion: its velocity from where this point of it was a moment earlier, its
        // 4-velocity u = γ(1, v), and the photon's frequency ratio g = E_camera / E_surface = E / (−p·u)
        if (G.relativistic) {
            float dt = max(R.histW / max(float(R.histK * R.histK), 1.f), 1e-3f), c0 = max(G.c, 1e-6f);
            float4x4 w2b, o2b; instAt(h.inst, R.tEmit - dt, R, w2b, o2b);
            float3 Pl = (w2o * float4(P, 1.f)).xyz, Pb = (o2b * float4(Pl, 1.f)).xyz;
            float3 v = G.c > 0.f ? (P - Pb) / (dt * c0) : float3(0);
            float4 Uv = float4(1.f, v); float nn = -dot(lowerG(Uv, P, ray.sheet, G), Uv);
            float4 us = nn > 1e-6f ? Uv * rsqrt(nn) : observerG(P, ray.sheet, G);   // a mesh held still inside a horizon cannot be: it falls
            float Ee = -(-us.x + dot(ray.p, us.yzw));
            c = shiftColor(c, ray.E / max(Ee, 1e-6f));
        }
        col += Tr * alpha * c;
        Tr *= 1.f - alpha;
    }
}

// @@HALOGEN@@

// @@BODIES@@

/// Where a ray escapes: the environment light's map when it is shown as the background, else a layer's background
/// (the black hole's stars), else the empty stage.
/// `universe`: 0 for ours; every other universe (past a white hole, or the r < 0 side of a ring) has its own sky.
// RHI-2167 Ruling S8: the fine octaves of the floored star field. A narrow (telephoto) field is smaller than one cell
// of sky()'s octaves, so it could hold no star at all. These two finer fixed-direction octaves give it stable coverage:
// every cell has a star, most faint, a few bright, drawn only when the floor is on (stars < 0). They are directions
// like sky()'s, so the same lensing, Doppler shift, aberration and occlusion apply; their area is small, so the sky
// between them stays dark.
static float3 fineStars(float3 d, float pixel) {
    float3 c = 0;
    for (int l = 0; l < 2; l++) {
        float S = l == 0 ? 500.f : 900.f;
        float3 q = d * S, ci = floor(q), sp = ci + .2f + .6f * h33(ci + (l == 0 ? 0.f : 17.3f));
        float h = h13(ci + (l == 0 ? 7.1f : 43.7f));
        float b = (l == 0 ? .08f : .06f) + pow(h, l == 0 ? 18.f : 26.f) * (l == 0 ? .9f : .6f);
        // the pixel's footprint in cells. A star resolved in a narrow field keeps its profile; one smaller than a
        // pixel spreads over it with its flux kept, so zooming out or rendering at another size does not sparkle
        float r = l == 0 ? .12f : .09f, support = r + .5f * pixel * S;
        float k = smoothstep(support, 0.f, length(q - sp)) * min(1.f, r * r / (support * support));
        float3 tint = mix(float3(1.f, .78f, .6f), float3(.7f, .82f, 1.f), h13(ci + (l == 0 ? 3.3f : 29.1f)));
        c += tint * b * k;
    }
    return c;
}

static float3 background(float3 d, Refs R, constant uchar* cp, constant CustomHdr* ch, float stars, int universe, float pixel) {
    if (universe == 0) {
        if (R.s->envBg && R.s->envW > 0) return envLookup(d, R, false) * R.s->envIntensity;
        bool has = false; float3 c = customBackground(d, has, cp, ch);
        if (has) return c;
    }
    float3 stage = float3(.010f, .011f, .013f) * (1.f + .8f * (1.f - fabs(d.z)));
    float a = fabs(stars);   // the CPU sends a floored field negative: its magnitude is the scale, its sign asks for the fine octaves
    if (universe != 0) {
        float u = float(universe) * 2.399963f;              // another sky: turned and tilted its own way, its own tint
        float3 e = float3(cos(u) * d.x - sin(u) * d.y, sin(u) * d.x + cos(u) * d.y, d.z);
        float c2 = cos(1.3f * u), s2 = sin(1.3f * u); e = float3(e.x, c2 * e.y - s2 * e.z, s2 * e.y + c2 * e.z).zxy;
        float3 tint = .6f + .4f * cos(float3(0.f, 2.1f, 4.2f) + u);
        return sky(e) * tint * max(a, 1.f) * 1.4f + stage * tint;
    }
    if (stars < 0.f) return (sky(d) + fineStars(d, pixel)) * a;
    return stars > 0.f ? sky(d) * a : stage;
}

/// The sky a ray reaches: our universe's, or (on the far side of a ring, or past a white hole) another's, its light
/// shifted by g = E_camera / E_infinity = E (p_T = −1 is a photon of unit energy at infinity).
static float3 skyFor(float3 d, thread const Ray& ray, Refs R, constant uchar* cp, constant CustomHdr* ch, constant Uniforms& u, thread const Grav& G) {
    int uni = ray.sheet > 0.f ? u.universe : 1000 + int(-ray.sheet) + 7 * u.universe;
    float3 c = background(d, R, cp, ch, u.stars, uni, 2.f * u.tanY / u.res.y);
    return G.relativistic && G.st < 0 ? shiftColor(c, ray.E) : c;
}

kernel void kerr(texture2d<float, access::write> out [[texture(0)]],
                 constant Uniforms& u [[buffer(0)]],
                 constant Scene& scene [[buffer(1)]],
                 device const Node* nodes [[buffer(2)]],
                 device const Tri* tris [[buffer(3)]],
                 device const TriN* trin [[buffer(4)]],
                 constant Inst* inst [[buffer(5)]],
                 constant Mat* mats [[buffer(6)]],
                 constant Light* lights [[buffer(7)]],
                 device const float4* env [[buffer(8)]],
                 device const float4* envS [[buffer(9)]],
                 constant uchar* customParams [[buffer(10)]],
                 constant CustomHdr* customHdr [[buffer(11)]],
                 device const TriUV* tuv [[buffer(12)]],
                 device const Tex* texs [[buffer(13)]],
                 device const uint* texels [[buffer(14)]],
                 constant Body* bodies [[buffer(15)]],
                 constant Disk* disks [[buffer(16)]],
                 device const float2* field [[buffer(17)]],
                 device const float4x4* motion [[buffer(18)]],
                 device const float* nrh [[buffer(19)]],
                 device const half* nrd [[buffer(20)]],
                 constant Worm* worms [[buffer(21)]],
                 constant Look* looks [[buffer(22)]],
                 constant World* worlds [[buffer(23)]],
                 device const float* lakes [[buffer(24)]],
                 uint2 gid [[thread_position_in_grid]]) {
    Refs R; R.s = &scene; R.nodes = nodes; R.tris = tris; R.trin = trin; R.inst = inst; R.mats = mats; R.lights = lights; R.env = env; R.envS = envS; R.tuv = tuv; R.texs = texs; R.texels = texels;
    motionRefs(R, inst, motion, scene.time, u.histLead, u.histW, u.histK);
    R.worlds = worlds; R.lakes = lakes;
    R.looks = looks; R.nLook = 0; while (R.nLook < 8 && looks[R.nLook].info.y != 0) R.nLook++;
    const bool meshes = scene.nInst > 0 && u.universe == 0;   // the scene's meshes live in our universe
    if (gid.x >= out.get_width() || gid.y >= out.get_height()) return;
    constant uchar* cp = customParams; constant CustomHdr* ch = customHdr;
    const int st = stActive(ch);                      // a spacetime layer in use, or −1 for the engine's own gravity
    const int nb = u.nBody, nd = u.universe == 0 ? u.nDisk : 0; const bool num = u.numerical == 1, nrm = u.numerical == 2;   // disks orbit in our universe
    const int nw = st < 0 && u.numerical == 0 ? min(u.nWorm, 4) : 0;   // wormholes are part of the engine's own superposed gravity
    Field F; F.lo = float3(u.fieldLo0, u.fieldLo1, u.fieldLo2); F.h = u.fieldH; F.n = int(u.fieldN);
    Chart C; C.chart = u.chart < 0.f ? -1 : 1; C.body = u.chartBody;
    const float sheet0 = u.camSheet < 0 ? float(u.camSheet) : 1.f;
    Grav G; G.st = st; G.cp = cp; G.ch = ch; G.B = bodies; G.nb = nb; G.num = num; G.F = F; G.field = field; G.C = C; G.c = u.lightSpeed;
    G.relativistic = st >= 0 || nb > 0 || nw > 0 || u.U.w > 0.f;
    G.W = worms; G.nw = 0; G.xCam = u.X.xyz;
    if (nw > 0) { G.gCam = inv4(wormGinv(u.X.xyz, bodies, nb, worms, nw, sheet0, C, -2)); G.nw = nw; }
    NRD ND; ND.h = nrh; ND.d = nrd; G.nr = nrm; G.D = ND;
    // the camera's time on the solved slices: film time less the tilt a wormhole's time offset gives them where it is
    const float fcam = nrm ? nrOffsetF(u.X.xyz, ND) : 0.f;
    const float tcam = u.time * max(u.lightSpeed, .5f) - fcam; G.tnr = tcam;
    #define LOWER(v, x) lowerG(v, x, sheet0, G)
    const float3 X = u.X.xyz;
    float2 uv = float2((gid.x + .5f) / u.res.x * 2.f - 1.f, 1.f - (gid.y + .5f) / u.res.y * 2.f);
    float sx = uv.x * u.tanY * u.res.x / u.res.y, sy = uv.y * u.tanY;
    // the camera's frame: its 4-velocity U and three legs orthonormal under the spacetime's metric (Gram–Schmidt)
    // the camera moves with coordinate velocity dx/dT: U = γ(1, v), when that is timelike here; else (or at rest in a
    // place nothing can be at rest, as inside a horizon) the observer falling along the T = const normals
    float4 U = observerG(X, sheet0, G);
    if (u.U.w > 0.f) { float4 V = float4(1.f, u.U.xyz); float nn = -dot(LOWER(V, X), V); if (nn > 1e-6f) U = V * rsqrt(nn); }
    float4 legs[3]; float3 axes[3] = { u.eF.xyz, u.eU.xyz, u.eR.xyz };
    for (int k = 0; k < 3; k++) {
        float4 v = float4(0.f, axes[k]);
        v += dot(LOWER(v, X), U) * U;                      // U·U = −1
        for (int j = 0; j < k; j++) v -= dot(LOWER(v, X), legs[j]) * legs[j];
        legs[k] = v * rsqrt(max(dot(LOWER(v, X), v), 1e-30f));
    }
    float4 D = (legs[0] + sx * legs[2] + sy * legs[1]) * rsqrt(1.f + sx * sx + sy * sy);   // unit look direction
    // the photon arrives moving against the look direction: p^μ = U^μ − D^μ (camera-measured energy 1), lowered and
    // rescaled to p_T = −1; its energy for the camera is then E
    float4 pl = LOWER(U - D, X);
    Ray ray; ray.E = 1.f / max(-pl.x, 1e-6f); ray.x = X; ray.p = pl.yzw * ray.E; ray.T = 0.f; ray.sheet = sheet0; ray.n = 0;
    ray.open = 0.f; ray.aux = 0.f; ray.time = scene.time; ray.camera = X; ray.shift = nw > 0 ? u.camShift : 0.f; ray.hops = 0; ray.pend = 0; ray.ball = -1; ray.frame = -1;
    const float pix = 2.f * u.tanY / u.res.y;
    float3 col = 0, guide = 0; float Tr = 1.f; bool done = false, escaped = false;
    float3 Tc = 1.f;                                   // colour the air of planet looks has let through (Tr is grey)
    LookCtx LC; LC.cam = X; LC.pix = 2.f * u.tanY / u.res.y; LC.time = scene.time; LC.gid = gid; LC.first = true;
    float3 dir = 0;
    for (int i = 0; i < u.steps && !done; i++) {
        float3 xp = ray.x; float sg0 = ray.sheet;
        LC.first = i == 0;                                 // the step from the camera (a halogen planet's anchor, Bodies.metal)
        float4 em = 0; float te = 2.f;
        float Tp = ray.T;
        int s = st >= 0 ? stTrace(st, ray, em, te, cp, ch) : nb == 0 && nw == 0 && !nrm ? flatTrace(ray, em, te)
              : nrm ? nrTrace(ray, em, te, tcam, ND, bodies, nb, disks, nd)
              : num ? numTrace(ray, em, te, bodies, nb, disks, nd, F, field) : gravTrace(ray, em, te, bodies, nb, disks, nd, worms, nw, C);
        G.tnr = tcam + ray.T;
        // every mesh is seen where it was when this light left it: film time now + T/c (T < 0, traced back), and later
        // by the offset of every wormhole the ray has come through
        if (u.lightSpeed > 0.f) { R.tEmit = scene.time + .5f * (Tp + ray.T) / u.lightSpeed; ray.time = scene.time + ray.T / u.lightSpeed; }
        if (nw > 0) { R.tEmit += ray.shift; ray.time += ray.shift; }
        // in a solved spacetime the film time where the light is follows the slices' tilt (it is later round an offset
        // wormhole's mouth B)
        if (nrm && u.lightSpeed > 0.f) { float df = (nrOffsetF(ray.x, ND) - fcam) / u.lightSpeed; R.tEmit += df; ray.time += df; }
        ray.n++;
        if (s == 1) break;
        if (s == 4) continue;                              // through mid-throat: nothing was travelled
        dir = ray.x - xp;
        if (sg0 > 0.f && scene.nVol > 0) {
            VolumeIn vin; vin.x = (xp + ray.x) * .5f; vin.dl = length(dir); vin.dir = dir / max(vin.dl, 1e-6f); vin.r = length(ray.x); vin.time = scene.time; vin.camera = X; vin.uv = uv;
            float3 c0 = col; customVolumes(col, Tr, vin, cp, ch); col = c0 + (col - c0) * Tc;
            if (Tr < .02f) break;
        }
        // two events may sit on this step: the spacetime's (te: a disk, or a change of sheet) and the grid's plane z = 0;
        // meshes are drawn in the pieces between them, nearest first
        float tg = 2.f; float4 gc = 0;
        if (u.guides && u.universe == 0 && sg0 > 0.f && ray.sheet > 0.f && xp.z * ray.x.z < 0.f) { tg = xp.z / (xp.z - ray.x.z); gc = gridAt(mix(xp, ray.x, tg), X, pix); }
        float e1 = min(te, tg), e2 = max(te, tg), lo = 0.f;
        for (int k = 0; k < 3; k++) {
            float hi = k == 0 ? min(e1, 1.f) : k == 1 ? min(e2, 1.f) : 1.f;
            float sgk = lo < te ? sg0 : ray.sheet;
            if (meshes && hi > lo) { drawPiece(xp, ray.x, lo, hi, col, Tr, Tc, LC, R, ray, G, sgk); if (Tr < .02f) { done = true; break; } }
            float ev = k == 0 ? e1 : e2;
            if (k < 2 && ev <= 1.f) {
                if ((k == 0) == (te <= tg)) { col += Tr * Tc * em.rgb * em.a; Tr *= 1.f - em.a; }
                else { guide += Tr * gc.rgb * gc.a; Tr *= 1.f - .6f * gc.a; }
                if (Tr < .02f) { done = true; break; }
            }
            lo = hi;
        }
        if (done || s == 2) { done = true; break; }
        if (s == 3) { col += Tr * Tc * skyFor(normalize(dir), ray, R, cp, ch, u, G); done = true; escaped = true; break; }
    }
    if (u.debug > 0.f) {
        // a check of the tracer against the reference one (KerrPreview.CheckRaysAsync): the direction the ray left in,
        // 16 bits a component over two frames (1: high bytes, 2: low bytes), and (3) mouths passed, escaped or not
        float3 q = clamp(length(dir) > 0.f ? normalize(dir) * .5f + .5f : float3(0.f), 0.f, 1.f) * 255.f, hi = floor(q);
        float3 o = u.debug < 1.5f ? hi / 255.f : u.debug < 2.5f ? floor((q - hi) * 255.f) / 255.f : float3(float(ray.hops) / 255.f, escaped ? 1.f : 0.f, 0.f);
        out.write(float4(o, 1.f), gid); return;
    }
    if (!done && ray.open > 0.f && length(dir) > 0.f) col += Tr * Tc * skyFor(normalize(dir), ray, R, cp, ch, u, G);
    if (R.nLook > 0 && u.debug <= 0.f) col += lensFlare(float2(sx, sy), u.tanY, u.res.x / u.res.y, X, u.eF.xyz, u.eR.xyz, u.eU.xyz, scene.time, u.lightSpeed, R);
    col *= exp2(u.expo) * .9f;
    if (u.grade) { float l = dot(col, float3(.2126f, .7152f, .0722f)); col = mix(col, l * float3(1.15f, .78f, .45f), .55f); }
    col = col * (2.51f * col + .03f) / (col * (2.43f * col + .59f) + .14f);   // ACES fit
    col = pow(clamp(col, 0.f, 1.f), float3(1.f / 2.2f));
    if (scene.nScreen > 0) {
        ScreenIn si; si.uv = float2((gid.x + .5f) / u.res.x, (gid.y + .5f) / u.res.y); si.px = float2(gid); si.res = u.res; si.time = scene.time;
        col = clamp(customScreens(col, si, customParams, customHdr), 0.f, 1.f);
    }
    col = clamp(col + guide, 0.f, 1.f);              // the grid is an editor guide: not exposed, graded or tone-mapped
    out.write(float4(col, 1.f), gid);
}
