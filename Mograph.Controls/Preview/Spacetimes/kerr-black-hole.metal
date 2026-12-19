// Kerr black hole: a spacetime layer for Mograph.
//
// A spacetime layer replaces the straight rays of the flat scene with curved ones. Mograph traces every light ray back
// from the camera in steps; this file says how a ray moves (null geodesics of the Kerr metric in ingoing Kerr–Schild
// Cartesian coordinates, M = 1), what it meets on the way that is part of the spacetime itself (a thin Novikov–Thorne
// accretion disk), where it ends (inside the horizon, or far away under the stars), and how the camera's frame is set
// up (the metric and the observer). Meshes, lights and volume layers are drawn along the bent rays by Mograph.
//
//   g^{μν} = η^{μν} − f k^μ k^ν,  k_μ = (1, (rx + ay)/(r² + a²), (ry − ax)/(r² + a²), z/r),  f = 2r³/(r⁴ + a²z²)
//   x + iy = (r + ia) sinθ e^{iΦ},  z = r cosθ,  T = t + ∫2r/Δ dr,  Φ = φ + ∫a/Δ dr
// Photon state: position, covariant momentum p_i with p_T = −1 (conserved), and T. With L = 1 + k·p,
//   dx/dλ = p − f L k,  dT/dλ = 1 + f L,  dp/dλ = ½ ∇(f L²)   (gradient by forward-mode autodiff), RK4.
//
// The spacetime interface (all four are needed for a layer to count as a spacetime; the first visible one is used):
//   float4 metric_lower(float4 v, float3 x, constant Params& p)   lower a contravariant 4-vector (T, x, y, z) at x
//   float4 observer(float3 x, constant Params& p)                  the camera's 4-velocity at x (contravariant)
//   int trace(thread Ray& ray, thread float4& emit, thread float& emitT, constant Params& p)
//       advance the ray one step back in time. emit/emitT: light met on this step (rgb, alpha) and where along the
//       step (0…1; leave emitT at 2 for none). Return 0 to go on, 1 to stop before this step (black), 2 to stop after
//       it (black), 3 to stop after it and show the background. Set ray.open = 1 when a ray still going at the step
//       limit may show the background.
//   float3 background(float3 dir, constant Params& p)              optional: what escaping rays see (here, stars)

struct Params {
float spin;        // @param min=0 max=0.998 default=0.6 label="Spin a/M"
float diskOuter;   // @param min=8 max=60 default=24 label="Disk outer radius"
float temperature; // @param min=2500 max=20000 default=6500 label="Disk temperature"
float diskRate;    // @param min=0 max=20 default=4 label="Disk rotation"
float disk;        // @param min=0 max=1 default=1 label="Disk"
float doppler;     // @param min=0 max=1 default=1 label="Doppler"
float stars;       // @param min=0 max=2 default=1 label="Stars"
};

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

struct Hole { float a, rh, risco, fmax; };
static Hole hole(constant Params& p) {
    Hole h; float a = clamp(p.spin, 0.f, .998f); h.a = a;
    h.rh = 1.f + sqrt(1.f - a * a);
    float z1 = 1.f + pow(1.f - a * a, 1.f / 3.f) * (pow(1.f + a, 1.f / 3.f) + pow(1.f - a, 1.f / 3.f));
    float z2 = sqrt(3.f * a * a + z1 * z1);
    h.risco = 3.f + z2 - sqrt((3.f - z1) * (3.f + z1 + 2.f * z2));
    // the flux (1 − √(r_isco/r))/r³ peaks where √(r_isco/r) = 6/7
    float rpk = h.risco * 49.f / 36.f; h.fmax = (1.f / 7.f) / (rpk * rpk * rpk);
    return h;
}

// Emission where the ray pierces the equatorial plane: Keplerian orbit, Novikov–Thorne flux, Doppler and gravitational shift.
static float4 diskAt(constant Params& P, Hole H, float time, float r, float ph, float L, float El) {
    float a = H.a, Om = 1.f / (pow(r, 1.5f) + a);
    float gtt = -(1.f - 2.f / r), gtp = -2.f * a / r, gpp = r * r + a * a + 2.f * a * a / r;
    float den = -(gtt + 2.f * Om * gtp + Om * Om * gpp);
    if (den <= 0.f) return 0;
    bool dop = P.doppler > .5f;
    float g = El / (rsqrt(den) * (1.f - Om * L));
    float Fl = (1.f - sqrt(H.risco / r)) / (r * r * r) / H.fmax;
    float Tobs = P.temperature * pow(max(Fl, 0.f), .25f) * (dop ? g : 1.f);
    float I = Fl * (dop ? g * g * g * g : 1.f);
    float p2 = ph - Om * time * P.diskRate;
    float3 q = float3(cos(p2) * r, sin(p2) * r, 0.f);
    float n = fbm(q * .9f + float3(0, 0, log(r) * 3.f)), streak = vnoise(float3(log(r) * 22.f, p2 * 2.f, 0.f));
    float tex = .45f + .9f * n * (.7f + .5f * streak);
    float edge = smoothstep(H.risco, H.risco * 1.12f, r) * (1.f - smoothstep(P.diskOuter * .7f, P.diskOuter, r));
    float alpha = clamp(edge * (.55f + .55f * n), 0.f, .96f);
    return float4(blackbody(Tobs) * I * tex * 2.2f, alpha);
}

float4 metric_lower(float4 v, float3 x, constant Params& p) { return ksLower(v, x, clamp(p.spin, 0.f, .998f)); }

/// At rest in the T = const slices, n_μ = (−N, 0, 0, 0): static far away, falling inwards near the hole and regular
/// across the horizons, so the view changes smoothly as the camera crosses them.
float4 observer(float3 x, constant Params& p) {
    float a = clamp(p.spin, 0.f, .998f), r = ksR(x, a), den = r * r + a * a;
    float f = 2.f * r * r * r / (r * r * r * r + a * a * x.z * x.z);
    float3 l = float3((r * x.x + a * x.y) / den, (r * x.y - a * x.x) / den, x.z / r);
    float N = rsqrt(1.f + f);
    return float4(N * (1.f + f), -N * f * l);
}

int trace(thread Ray& ray, thread float4& emit, thread float& emitT, constant Params& P) {
    Hole H = hole(P); float a = H.a;
    // aux.x: the conserved L = p_Φ = x p_y − y p_x; aux.y: how far out a ray has escaped
    if (ray.n == 0) { ray.aux.x = ray.x.x * ray.p.y - ray.x.y * ray.p.x; ray.aux.y = max(length(ray.camera) * 1.25f + 15.f, 60.f); }
    float sg = ray.sheet;
    KR y; y.x = ray.x; y.p = ray.p; y.T = ray.T;
    float r = ksR(y.x, a);
    KR d = ksRHS(y, a, sg);
    float sp = length(d.x);
    if (!(sp < 300.f)) return 1;
    // step length in coordinate distance: proportional to r far out, finer by the ring singularity
    float ds = clamp(.07f * r, .004f, .12f * r + 1.5f);
    float rho = length(y.x.xy), dring = sqrt((rho - a) * (rho - a) + y.x.z * y.x.z);
    ds = min(ds, max(.3f * dring, .002f));
    float Tp = y.T; float3 xp = y.x;
    y = ksStep(y, -ds / max(sp, 1e-4f), a, sg);
    float3 dir = y.x - xp;
    if (!(length(dir) < 3.f * ds + 1e-3f)) return 1;
    ray.x = y.x; ray.p = y.p; ray.T = y.T;
    float rn = ksR(y.x, a);
    if (xp.z * y.x.z < 0.f) {                             // through the equatorial plane
        float t = xp.z / (xp.z - y.x.z); float3 xs = mix(xp, y.x, t);
        if (dot(xs.xy, xs.xy) < a * a) { ray.sheet = -sg; emitT = t; }   // through the disc bounded by the ring: onto the other sheet
        else if (P.disk > .5f && sg > 0.f) {
            float rc = ksR(xs, a);
            if (rc > H.risco && rc < P.diskOuter) {
                float ph = atan2(xs.y, xs.x) - atan2(a, rc) - ksG(rc, a);
                emit = diskAt(P, H, ray.time, rc, ph, ray.aux.x, ray.E); emitT = t;
            }
        }
    }
    float rho1 = length(y.x.xy);
    if ((rho1 - a) * (rho1 - a) + y.x.z * y.x.z < 4e-4f) return 2;          // the ring singularity
    ray.open = (ray.sheet > 0.f && rn > H.rh * 3.f && dot(dir, y.x) > 0.f) ? 1.f : 0.f;
    if (sg > 0.f) {
        if (ksHorizonBlack(r, rn, Tp, y.T, H.rh)) return 2;
        if (-y.T > 40.f && fabs(rn - H.rh) < .25f) return 2;                 // stuck on the past horizon
    }
    if (ray.sheet > 0.f && rn > ray.aux.y && dot(dir, y.x) > 0.f) return 3;  // escaped
    return 0;
}

float3 background(float3 d, constant Params& p) { return sky(d) * p.stars; }
