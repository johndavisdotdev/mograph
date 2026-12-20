// What the right-hand side needs from a node's position and the tables alone, not from the state: the closed-mouth
// dissipation weight, the other chart's shift-driver weight (mouthweight), and the stationary gauge of tilted slices,
// moving mouths' templates and turning mouths (rampgauge, templategauge, rotgauge). Mirrors ref/.../Kernels/common.jl
// and bssn.jl in Julia's operation order.
//
// On the card these are not in the right-hand side's pipeline: their loops run over mouths and templates (trip counts
// known only at run time), and they need log, atan, cbrt, sqrt and a 64-tap gather. A separate gauge pass computes them
// per node where they are not the defaults, and the pipeline streams them in (`Gauge`).
//
// Table indices: Julia's `mouths[b + j]` with b = 1 + 14k is C's m[14k + j]; m[0] is the count. Julia's ramps[j] is C's
// r[j − 1].
#pragma once
#include <cmath>
#include "fields.h"

namespace bssn {

struct Gauge {
  double sigma;                 // dissipation here (σ, raised toward σ_in inside closed mouths; boxes only)
  double gw, gOm, gs[3], gv[3]; // mouthweight (boxes only): weight, Ω⁻², ∇ln ρ², the mouth's frame velocity
  double K0, Gt0[3], be0[3], tc[3];   // the stationary gauge the drivers hold to, and the templates' C
};

inline double clamp01(double x) { return x > 1.0 ? 1.0 : (x < 0.0 ? 0.0 : x); }
inline double fmaxj(double a, double b) { return a > b ? a : b; }   // Julia max for ordinary (non-NaN) numbers

inline double closedweight(const double *m, const double X[3]) {
  double w = 0.0;
  const int nm = (int)m[0];
  for (int k = 0; k < nm; k++) {
    const int b = MOUTH_ROW * k;
    if (m[b + 5] < -1e8) {
      const double dx = X[0] - m[b + 1], dy = X[1] - m[b + 2], dz = X[2] - m[b + 3], a = m[b + 4];
      const double t = clamp01((a - std::sqrt(dx * dx + dy * dy + dz * dz)) / (a / 4.0));
      w = fmaxj(w, t * t * (3.0 - 2.0 * t));
    }
  }
  return w;
}

inline void mouthweight(const double *m, const double X[3], Gauge &g) {
  g.gw = 0.0; g.gOm = 1.0;
  for (int i = 0; i < 3; i++) { g.gs[i] = 0.0; g.gv[i] = 0.0; }
  const int nm = (int)m[0];
  for (int k = 0; k < nm; k++) {
    const int b = MOUTH_ROW * k;
    const double dx = X[0] - m[b + 1], dy = X[1] - m[b + 2], dz = X[2] - m[b + 3], a = m[b + 4], dl = m[b + 5];
    const double r2 = fmaxj(dx * dx + dy * dy + dz * dz, 1e-12);
    const double lu = std::log(r2 / (a * a)) / 2.0;
    if (lu < dl) {
      const double t = clamp01((dl - lu) / (2.0 * dl));
      g.gw = t * t * t * (10.0 - 15.0 * t + 6.0 * t * t);
      g.gs[0] = 2.0 * dx / r2; g.gs[1] = 2.0 * dy / r2; g.gs[2] = 2.0 * dz / r2;
      g.gOm = r2 / (a * a); g.gOm *= g.gOm;
      g.gv[0] = m[b + 6] + m[b + 13] * dz - m[b + 14] * dy;
      g.gv[1] = m[b + 7] + m[b + 14] * dx - m[b + 12] * dz;
      g.gv[2] = m[b + 8] + m[b + 12] * dy - m[b + 13] * dx;
      break;
    }
  }
}

// rampq: the step q(s), q′, q″ (e = 0.5, k = 1/(1 − e))
inline void rampq(double s, double &q, double &q1, double &q2) {
  const double e = 0.5, k = 1.0 / (1.0 - e);
  if (s <= 0) { q = 0; q1 = 0; q2 = 0; return; }
  if (s >= 1) { q = 1; q1 = 0; q2 = 0; return; }
  if (s < e) {
    const double u = s / e;
    q = k * e * (u * u * u - u * u * u * u / 2.0); q1 = k * (3.0 * u * u - 2.0 * u * u * u); q2 = k / e * (6.0 * u - 6.0 * u * u);
    return;
  }
  if (s > 1 - e) {
    const double u = (1 - s) / e;
    q = 1.0 - k * e * (u * u * u - u * u * u * u / 2.0); q1 = k * (3.0 * u * u - 2.0 * u * u * u); q2 = -k / e * (6.0 * u - 6.0 * u * u);
    return;
  }
  q = k * (s - e / 2.0); q1 = k; q2 = 0.0;
}

// rampgauge: the tilted slice's stationary gauge at d; adds K₀, Γ̃₀, β₀ into the sums
inline void rampgauge(double R, double L, double fB, const double d[3], double &K0, double G[3], double B[3]) {
  const double r = std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
  double k0 = 0.0, g[3] = {0, 0, 0}, bb[3] = {0, 0, 0};
  if (!(r <= R || r >= R + L)) {
    double q, q1, q2;
    rampq((r - R) / L, q, q1, q2);
    const double g1 = -fB * q1 / L, g2 = -fB * q2 / (L * L);
    const double w = 1.0 - g1 * g1, a0sq = 1.0 / w, a0 = std::sqrt(a0sq);
    k0 = a0 * (a0sq * g2 + 2.0 * g1 / r);
    const double a = std::cbrt(w), b = a * a0sq * g1 * g1;
    const double da = -(2.0 * g1 * g2) / (3.0 * a * a);
    const double db = 2.0 * g1 * g2 / (a * a) + g1 * g1 * (4.0 / 3.0) * g1 * g2 / (a * a * w);
    const double gm = -(da + db + 2.0 * b / r);
    const double n[3] = {d[0] / r, d[1] / r, d[2] / r};
    for (int i = 0; i < 3; i++) { g[i] = gm * n[i]; bb[i] = a0sq * g1 * n[i]; }
    (void)q;
  }
  K0 += k0;
  for (int i = 0; i < 3; i++) { G[i] += g[i]; B[i] += bb[i]; }
}

inline void catmullrom(double t, double w[4]) {
  w[0] = t * ((2.0 - t) * t - 1.0) / 2.0;
  w[1] = (t * t * (3.0 * t - 5.0) + 2.0) / 2.0;
  w[2] = t * ((4.0 - 3.0 * t) * t + 1.0) / 2.0;
  w[3] = t * t * (t - 1.0) / 2.0;
}

// templategauge: moving mouths' (and a lone moving hole's) stationary gauge, read from their templates
inline void templategauge(const double *r, const double *m, const double X[3], double &K0o, double G[3], double B[3], double C[3]) {
  double K0 = 0.0;
  for (int i = 0; i < 3; i++) { G[i] = 0.0; B[i] = 0.0; C[i] = 0.0; }
  const int nt = (int)r[RAMP_HEAD];
  for (int t = 0; t < nt; t++) {
    const int hb = RAMP_HEAD + 1 + 5 * t;   // C index of the template's header
    const int mm = (int)r[hb], n = (int)r[hb + 1];
    const double h = r[hb + 2];
    const long st = (long)r[hb + 3];         // Julia's 1-based start
    const bool far = r[hb + 4] > 0.5;
    const double half = (n - 1) * h / 2.0;
    double ddx, ddy, ddz, am;
    if (mm == 0) {
      ddx = X[0] - r[HOLE_AT]; ddy = X[1] - r[HOLE_AT + 1]; ddz = X[2] - r[HOLE_AT + 2]; am = r[HOLE_AT + 3];
    } else {
      const int mb = MOUTH_ROW * (mm - 1);
      ddx = X[0] - m[mb + 1]; ddy = X[1] - m[mb + 2]; ddz = X[2] - m[mb + 3]; am = m[mb + 4];
    }
    const double tw = clamp01((4.0 * am - std::sqrt(ddx * ddx + ddy * ddy + ddz * ddz)) / am);
    const double wn = tw * tw * tw * (10.0 + tw * (6.0 * tw - 15.0)), wt = far ? 1.0 - wn : wn;
    const double gx = (ddx + half) / h, gy = (ddy + half) / h, gz = (ddz + half) / h;
    if (wt > 0 && gx >= 1 && gy >= 1 && gz >= 1 && gx < n - 2 && gy < n - 2 && gz < n - 2) {
      const int i0 = (int)gx, j0 = (int)gy, k0 = (int)gz;
      double wx[4], wy[4], wz[4];
      catmullrom(gx - i0, wx); catmullrom(gy - j0, wy); catmullrom(gz - k0, wz);
      const long n3 = (long)n * n * n;
      double s[10] = {0, 0, 0, 0, 0, 0, 0, 0, 0, 0};
      for (int c = 0; c < 64; c++) {
        const int di = c & 3, dj = (c >> 2) & 3, dk = c >> 4;
        const double w = wx[di] * wy[dj] * wz[dk];
        const long q = st - 1 + ((long)(k0 + dk - 1) * n + (j0 + dj - 1)) * n + i0 + di - 1;
        for (int f = 0; f < 10; f++) s[f] += w * r[q + f * n3];
      }
      K0 += wt * s[0];
      for (int i = 0; i < 3; i++) { G[i] += wt * s[1 + i]; B[i] += wt * s[4 + i]; C[i] += wt * s[7 + i]; }
    }
  }
  K0o = K0;
}

// rotgauge: the shift a turning mouth's coordinates turn with, less its own advection over η
inline void rotgauge(const double *m, const double X[3], double eta, double out[3]) {
  double bx = 0.0, by = 0.0, bz = 0.0;
  const int nm = (int)m[0];
  for (int k = 0; k < nm; k++) {
    const int b = MOUTH_ROW * k;
    const double wx = m[b + 9], wy = m[b + 10], wz = m[b + 11];
    if (m[b + 5] > -1e8 && (wx != 0 || wy != 0 || wz != 0)) {
      const double dx = X[0] - m[b + 1], dy = X[1] - m[b + 2], dz = X[2] - m[b + 3], a = m[b + 4];
      const double r2 = fmaxj(dx * dx + dy * dy + dz * dz, 1e-12), r = std::sqrt(r2), s2 = r2 + a * a;
      double P = 1.0 - (2.0 / M_PI) * (std::atan(r / a) + a * r * (r2 - a * a) / (s2 * s2));
      for (int j = 0; j < nm; j++) {
        if (j != k) {
          const int c = MOUTH_ROW * j;
          const double ex = X[0] - m[c + 1], ey = X[1] - m[c + 2], ez = X[2] - m[c + 3];
          const double u = clamp01((std::sqrt(ex * ex + ey * ey + ez * ez) / m[c + 4] - 2.5) / 2.5);
          P *= u * u * u * (10.0 - 15.0 * u + 6.0 * u * u);
        }
      }
      const double cx = wy * dz - wz * dy, cy = wz * dx - wx * dz, cz = wx * dy - wy * dx;
      const double ax = wy * cz - wz * cy, ay = wz * cx - wx * cz, az = wx * cy - wy * cx;
      const double c2 = eta > 0 ? P * P / eta : 0.0;
      bx += P * cx - c2 * ax; by += P * cy - c2 * ay; bz += P * cz - c2 * az;
    }
  }
  out[0] = bx; out[1] = by; out[2] = bz;
}

// Everything above for one node at X (the map's offsets: level 0's are from its centre, boxes' are positions).
inline Gauge gauge_node(const double X[3], const double *mouths, const double *ramps, double sigma, double sigmain,
                        double eta, int flags) {
  Gauge g;
  const bool box = (flags & F_BOX) != 0;
  g.sigma = sigma;
  if (box) {
    const double wc = closedweight(mouths, X);
    g.sigma = sigma + wc * (sigmain - sigma);
  }
  g.gw = 0.0; g.gOm = 1.0;
  for (int i = 0; i < 3; i++) { g.gs[i] = 0.0; g.gv[i] = 0.0; }
  if (box) mouthweight(mouths, X, g);
  g.K0 = 0.0;
  for (int i = 0; i < 3; i++) { g.Gt0[i] = 0.0; g.be0[i] = 0.0; g.tc[i] = 0.0; }
  const int nr = (int)ramps[0];
  if (nr > 0) {
    const double o[3] = {box ? 0.0 : ramps[1], box ? 0.0 : ramps[2], box ? 0.0 : ramps[3]};
    const double Xr[3] = {X[0] + o[0], X[1] + o[1], X[2] + o[2]};
    for (int kr = 0; kr < nr; kr++) {
      const int b = 4 + 6 * kr;   // Julia's b = 5 + 6kr, as a C index
      const double d[3] = {Xr[0] - ramps[b], Xr[1] - ramps[b + 1], Xr[2] - ramps[b + 2]};
      rampgauge(ramps[b + 3], ramps[b + 4], ramps[b + 5], d, g.K0, g.Gt0, g.be0);
    }
  }
  if (mouths[0] > 0 || ramps[RAMP_HEAD] > 0) {
    const double Xt[3] = {X[0] + (box ? 0.0 : ramps[1]), X[1] + (box ? 0.0 : ramps[2]), X[2] + (box ? 0.0 : ramps[3])};
    if (ramps[RAMP_HEAD] > 0) {
      double tk, tg[3], tb[3];
      templategauge(ramps, mouths, Xt, tk, tg, tb, g.tc);
      g.K0 += tk;
      for (int i = 0; i < 3; i++) { g.Gt0[i] += tg[i]; g.be0[i] += tb[i]; }
    }
    if (mouths[0] > 0) {
      double rb[3];
      rotgauge(mouths, Xt, eta, rb);
      for (int i = 0; i < 3; i++) g.be0[i] += rb[i];
    }
  }
  return g;
}

}  // namespace bssn
