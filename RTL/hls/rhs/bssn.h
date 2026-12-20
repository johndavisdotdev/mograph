// The χ-BSSN right-hand side at one node: ref/.../Kernels/bssn.jl `bssn_node!` and `radiative!`, statement by
// statement, in Julia's evaluation order (n-ary sums fold left; `a * b * c` is (a*b)*c; constants sit where Julia
// promotes its integers). A change to the equations is one edit there and the same edit here.
//
// Inputs: the lines of every field about the node (`Lines`: 7 values along each axis, and for fields with cross
// derivatives the kept first differences), the node's position terms (`Gauge`, gauge.h), its index and map, the
// fluid's energy, momentum and stress (with F_HYDRO), the parameters and the flags (run time).
#pragma once
#include "../common/stencil.h"
#include "fields.h"
#include "gauge.h"

namespace bssn {

struct Lines {
  double x[7], y[7], z[7];
  double dyx[4], dzx[4], dzy[4];   // first differences along y at x∓2,x∓1 / along z at x∓2,x∓1 / along z at y∓2,y∓1
};
inline const double *axis(const Lines &L, int a) { return a == 0 ? L.x : a == 1 ? L.y : L.z; }
inline double ctr(const Lines &L) { return L.x[3]; }

// Exact multiplies by the small constants (fpx.h): the same bits as the written `c * x`, without a multiplier.
inline double x2(double a) { return fpx::p2<1>(a); }        // 2a
inline double x4(double a) { return fpx::p2<2>(a); }        // 4a
inline double half(double a) { return fpx::p2<-1>(a); }     // a / 2
inline double quarter(double a) { return fpx::p2<-2>(a); }  // a / 4
inline double x3(double a) { return fpx::km<3, 0>(a); }     // 3a
inline double x1_5(double a) { return fpx::km<3, -1>(a); }  // 1.5a
inline double x0_75(double a) { return fpx::km<3, -2>(a); } // 0.75a
inline double sgnmul(bool plus, double a) { return plus ? a : -a; }   // (±1)·a

inline double tr(const double A[6], const double B[6]) {
  return A[0] * B[0] + A[3] * B[3] + A[5] * B[5] + x2(A[1] * B[1] + A[2] * B[2] + A[4] * B[4]);
}
inline void inv3(const double g[6], double o[6]) {
  const double c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
  const double id = 1.0 / (g[0] * c0 + g[1] * c1 + g[2] * c2);
  o[0] = c0 * id; o[1] = c1 * id; o[2] = c2 * id;
  o[3] = (g[0] * g[5] - g[2] * g[2]) * id; o[4] = (g[1] * g[2] - g[0] * g[4]) * id; o[5] = (g[0] * g[3] - g[1] * g[1]) * id;
}
inline double d1(const Lines &L, int a, const double iJ[3]) { return fd::D1(axis(L, a)) * iJ[a]; }
inline double d2c(const Lines &L, int a, int b, const double iJ[3], const double c2[3]) {
  if (a == b) return fd::D2(axis(L, a)) * iJ[a] * iJ[a] + fd::D1(axis(L, a)) * c2[a];
  const double *D = (a == 0 && b == 1) ? L.dyx : (a == 0) ? L.dzx : L.dzy;
  return fd::D1d(D[0], D[1], D[2], D[3]) * iJ[a] * iJ[b];
}
inline double adv(const Lines &L, const double iJ[3], const double beta[3]) {
  return beta[0] * fd::ADV(L.x, beta[0]) * iJ[0] + beta[1] * fd::ADV(L.y, beta[1]) * iJ[1] + beta[2] * fd::ADV(L.z, beta[2]) * iJ[2];
}
inline double diss(const Lines &L, const double iJ[3], double sigma) {
  return sigma * fd::ONE64 * (fd::KO(L.x) * iJ[0] + fd::KO(L.y) * iJ[1] + fd::KO(L.z) * iJ[2]);
}
// γ̃^{ab}∂_a∂_b f, WQ-weighted, summed in Julia's order
inline double lap(const Lines &L, const double gtu[6], const double iJ[3], const double c2[3]) {
  double s = 0;
  for (int pq = 0; pq < 6; pq++) {
    const double w = diagpair(pq) ? gtu[pq] : x2(gtu[pq]);
    const double t = w * d2c(L, PA[pq], PB[pq], iJ, c2);
    s = pq == 0 ? t : s + t;
  }
  return s;
}
inline double s3(double a, double b, double c) { return a + b + c; }

struct Params { double sigma, sigmain, eta, chiFloor; };

// ---- One field's stencils at one node: the field unit ----
// Every derivative bssn_node! and radiative! take of one field, computed from that field's lines alone. In hardware
// each field has its own unit (3 kinds, each synthesized once); rhs_node below reads only what the units give. The
// expressions are the ones bssn_node! writes inline (d1, d2c, adv, diss, the radiative difference), so the bits are too.
enum : int { U_PLAIN = 0, U_D1 = 1, U_FULL = 2 };   // values, adv and diss only / + first derivatives / + second ones
inline int unit_kind(int v) {
  if (crossslot(v) >= 0) return U_FULL;               // χ, γ̃, α, β, φ, φ₁, φ₂
  if (v == KK || (v >= GAM && v < GAM + 3)) return U_D1;
  return U_PLAIN;                                     // Ã, Π, Π₁, Π₂
}
struct Deriv {
  double c;        // the value at the node
  double d1[3];    // ∂_a f                (U_D1, U_FULL)
  double d2[6];    // ∂_a∂_b f, pair pq = (PA[pq], PB[pq])   (U_FULL)
  double adv;      // β^a ∂_a f, lopsided toward β
  double diss;     // σ/64 · Kreiss–Oliger
  double dr;       // radiative!: Σ_a (x_a / r) ∂_a f, one-sided at the grid's faces
};
// What every unit needs about the node: the map, β there, σ/64 and the position terms of the radiative condition.
struct NodeIn { double iJ[3], c2[3], xr[3], beta[3], s64; int I[3]; };

// rr and x_a / rr as radiative! forms them; σ·(1/64) as diss forms it (one product per node, the same bits)
inline void make_node(const double X[3], const int I[3], const double iJ[3], const double c2[3], const double beta[3],
                      double sigma, NodeIn &Nd, double &rr) {
  rr = fmaxj(std::sqrt(X[0] * X[0] + X[1] * X[1] + X[2] * X[2]), 1e-6);
  for (int a = 0; a < 3; a++) {
    Nd.iJ[a] = iJ[a]; Nd.c2[a] = c2[a]; Nd.xr[a] = X[a] / rr; Nd.beta[a] = beta[a]; Nd.I[a] = I[a];
  }
  Nd.s64 = sigma * fd::ONE64;
}

template <int KIND>
inline void field_unit(const Lines &L, const NodeIn &Nd, int n, Deriv &D) {
  D.c = ctr(L);
  for (int a = 0; a < 3; a++) D.d1[a] = KIND >= U_D1 ? d1(L, a, Nd.iJ) : 0.0;
  for (int pq = 0; pq < 6; pq++) D.d2[pq] = KIND == U_FULL ? d2c(L, PA[pq], PB[pq], Nd.iJ, Nd.c2) : 0.0;
  D.adv = adv(L, Nd.iJ, Nd.beta);
  D.diss = Nd.s64 * (fd::KO(L.x) * Nd.iJ[0] + fd::KO(L.y) * Nd.iJ[1] + fd::KO(L.z) * Nd.iJ[2]);
  const double f0 = D.c;
  double dr = 0;
  for (int a = 0; a < 3; a++) {
    const double *l = axis(L, a);
    const int i = Nd.I[a];
    // radiative!'s three cases, as one datapath with its operands chosen (the same operations on the same values,
    // so the same bits; 3 subtractions an axis in hardware instead of 7):
    //   i < 1:      half(x4(l[4] - f0) - (l[5] - f0))
    //   i > n - 2:  half(x4(f0 - l[2]) - (f0 - l[1]))
    //   otherwise:  half(l[4] - l[2])
    const bool lo = i < 1, hi = !lo && i > n - 2;
    const double t1 = (hi ? f0 : l[4]) - (lo ? f0 : l[2]);
    const double t2 = (lo ? l[5] : f0) - (lo ? f0 : l[1]);
    const double d = (lo || hi) ? half(x4(t1) - t2) : half(t1);
    const double t = Nd.xr[a] * d * Nd.iJ[a];   // radiative!: X[a] / rr * d * iJ[a]
    dr = a == 0 ? t : dr + t;
  }
  D.dr = dr;
}
inline void field_unit_rt(int kind, const Lines &L, const NodeIn &Nd, int n, Deriv &D) {   // the kind at run time (C only)
  if (kind == U_FULL) field_unit<U_FULL>(L, Nd, n, D);
  else if (kind == U_D1) field_unit<U_D1>(L, Nd, n, D);
  else field_unit<U_PLAIN>(L, Nd, n, D);
}
// γ̃^{ab}∂_a∂_b f from a unit's second derivatives: lap above, term for term
inline double lapd(const double d2[6], const double gtu[6]) {
  double s = 0;
  for (int pq = 0; pq < 6; pq++) {
    const double w = diagpair(pq) ? gtu[pq] : x2(gtu[pq]);
    const double t = w * d2[pq];
    s = pq == 0 ? t : s + t;
  }
  return s;
}
inline double lapD(const Deriv &D, const double gtu[6]) { return lapd(D.d2, gtu); }

// ---- rhs_node in sixteen stages ----
// The hardware runs each stage as its own process (rhs_top.cpp, combine), FIFOs between them, so that each stage is
// small: its stall enable reaches few registers, it fits in one region of one SLR, and no value rides a long pipeline.
// C runs them in turn (rhs_node below). Stage, what it computes, where its results go:
//
//   dist    (no arithmetic) the units' values and the node's, to each stage that reads them; the edge flag
//   inv     χ (floored), 1/χ, γ̃^{-1}                                     → nearly every stage
//   rad     advection + dissipation; at an edge, radiative! (21 divisions) → kin_a, kin_b
//   lap     the Laplacians of γ̃ and β, ∂_k∂_aβ^k, |∂χ|², γ̃^{kl}∂_lχ         → ric ×3, dda, kin_b
//   chris   the Christoffel symbols, their trace, D_iD_jχ and its trace    → ric ×3, dda, kin_b
//   ric<P>  R_ij for the pair q = 2P, 2P+1 (three stages)                  → final
//   dda     D_iD_jα, its trace                                             → final
//   mf<c>   phantom field c's right-hand sides and terms of E, S_j, S_ij   → macc
//   macc    the matter sums, in their order; at an edge, radiative! for the phantom fields → final
//   kin_a   Ã raised, ÃÃ, ∇·β; χ's and γ̃'s right-hand sides; Ã's first and last terms → kin_b
//   kin_b   K's and Γ̃'s terms, the gauge drivers, α's and β's right-hand sides → final
//   final   tr R, and the rest
//
// Every stage inlines everything it calls (INLINE recursive), so the helpers' operators join its shared pool. The
// field units keep the helpers as functions: inlined there, a FULL unit grew from 51.2k to 55.5k LUT.
// The statements are bssn_node!'s, in its order. Where a stage hands on part of a sum, it is the left-to-right fold's
// own partial (the comment at each says which), so the sums and their rounding are unchanged. A value one stage
// computes and another reads is the same value: only where it is computed changes.
// (A FIFO word is at most 4096 bits (HLS 214-256), hence some results travel in more than one struct.)

// dist → each stage: the units' values it reads, and the node's
struct InvIn { double chi0, gt[6]; };                                   // χ before the floor, γ̃
struct RadA { double c[NBV], dr[NBV], rr; bool edge; };
struct RadB { double adv[NBV], diss[NBV]; };
struct LapIn { double d2g[6][6], d2b[3][6], dchi[3]; };                 // ∂∂γ̃, ∂∂β, ∂χ
struct ChrIn { double dgt[3][6], dchi[3], ddchi[6]; };                  // ∂_a γ̃_q, ∂χ, ∂∂χ
struct RicD { double gt[6], dGt[3][3], dchi[3]; };
struct DdaIn { double gt[6], dchi[3], da[3], dda[6]; };
// The phantom field's components built: 3 as the CPU solver has them (the default, and the C model), 1 on the card,
// where the winding pair (fields 32-35) stays off (John, 2026-12-20): -DBSSN_NPH=1. Scenes with F_WINDING then run on
// the CPU; the host refuses them for the card.
#ifndef BSSN_NPH
#define BSSN_NPH 3
#endif
static const int NPH = BSSN_NPH;
static_assert(NPH == 1 || NPH == 3, "the phantom field has 1 or 3 components");

struct MfIn { Deriv ph, pp; double gt[6], Gt[3], dchi[3], da[3], alpha, K; };   // field c: units PH+2c, PH+2c+1
struct MacIn { double c[6], dr[6], rr; bool edge; };                    // the phantom units' values, for radiative!
struct KaIn { double gt[6], At[6], db[3][3], alpha, K; bool edge; };
struct KbIn { double Gt[3], beta[3], db[3][3], da[3], dchi[3], dK[3], alpha, K, gt[6]; Gauge G; bool edge; };
// the stages' results
struct Inv { double chi, ichi, gtu[6]; };
struct Rhs0 { double r[NBV]; };   // advection + dissipation; at an edge, radiative! (or the box's zeros)
struct LapR { double lapg[6], dchi2; };                     // lap → ric
struct LapK { double lapb[3], gdiv[3]; };                   // lap → kin_b
struct Vec3 { double v[3]; };                               // lap → dda: γ̃^{kl}∂_lχ
struct ChrR { double Gl[3][6], Gu[3][6], GD[3], DDchi[6], trDDchi; };   // chris → ric: Γ̃_ijk, Γ̃^i_jk, Γ̃^i, D_iD_jχ
struct ChrU { double Gu[3][6]; };                           // chris → dda, kin_b
struct RicP { double Rij[2]; };                             // ric<P> → final: R_ij for q = 2P, 2P+1
struct DdaOut { double DDa[6], trDDa; };
struct MfOut { double r[2], eE, eSj[3], eSij[6]; };         // mf<c> → macc: φ_c's and Π_c's right-hand sides, terms
struct MatOut { double r[6], E, Sj[3], Sij[6]; };           // macc → final; r[k]: slot PH + k
struct KaOut { double r[7], aL[6], aR[6], Atu[6], AA, divb; };   // kin_a → kin_b; r: χ's, γ̃'s (the edge applied)
struct FinIn {     // kin_b → final
  double r[NBV];   // χ, γ̃, α, β: done; Ã, K, Γ̃: advection + dissipation (at an edge, all as rad left them)
  double aL[6], aR[6], kA, kB, gL[3], gT[3], gS, hK, AA;   // the partial sums (kin_a, kin_b)
  double chi, alpha, gt[6], gtu[6];
  bool edge;
};

inline void rhs_dist(const Deriv D[NBV], const Deriv Dp[6], const Gauge &G, const int I[3], int n, double rr,
                     InvIn &Iv, RadA &Ra, RadB &Rb, LapIn &Lp, ChrIn &Ch, RicD &Rd, DdaIn &Dd, MfIn Mf[3], MacIn &Mc,
                     KaIn &Ka, KbIn &Kb) {
#pragma HLS INLINE
  const bool edge = I[0] < 3 || I[1] < 3 || I[2] < 3 || I[0] >= n - 3 || I[1] >= n - 3 || I[2] >= n - 3;
  Iv.chi0 = D[CHI].c;
  for (int v = 0; v < NBV; v++) { Ra.c[v] = D[v].c; Ra.dr[v] = D[v].dr; Rb.adv[v] = D[v].adv; Rb.diss[v] = D[v].diss; }
  Ra.rr = rr; Ra.edge = edge;
  for (int q = 0; q < 6; q++) {
    Iv.gt[q] = D[GT + q].c; Rd.gt[q] = D[GT + q].c; Dd.gt[q] = D[GT + q].c; Ka.gt[q] = D[GT + q].c; Kb.gt[q] = D[GT + q].c;
    Ka.At[q] = D[AT + q].c;
    Ch.ddchi[q] = D[CHI].d2[q]; Dd.dda[q] = D[ALP].d2[q];
    for (int pq = 0; pq < 6; pq++) Lp.d2g[q][pq] = D[GT + q].d2[pq];
  }
  for (int i = 0; i < 3; i++) {
    for (int pq = 0; pq < 6; pq++) Lp.d2b[i][pq] = D[BET + i].d2[pq];
    Kb.Gt[i] = D[GAM + i].c; Kb.beta[i] = D[BET + i].c;
  }
  for (int a = 0; a < 3; a++) {
    Lp.dchi[a] = D[CHI].d1[a]; Ch.dchi[a] = D[CHI].d1[a]; Rd.dchi[a] = D[CHI].d1[a]; Dd.dchi[a] = D[CHI].d1[a];
    Kb.dchi[a] = D[CHI].d1[a];
    Dd.da[a] = D[ALP].d1[a]; Kb.da[a] = D[ALP].d1[a]; Kb.dK[a] = D[KK].d1[a];
    for (int q = 0; q < 6; q++) Ch.dgt[a][q] = D[GT + q].d1[a];
    for (int i = 0; i < 3; i++) {
      Rd.dGt[a][i] = D[GAM + i].d1[a]; Ka.db[a][i] = D[BET + i].d1[a]; Kb.db[a][i] = D[BET + i].d1[a];
    }
  }
  for (int c = 0; c < NPH; c++) {
    Mf[c].ph = Dp[2 * c]; Mf[c].pp = Dp[2 * c + 1];
    Mf[c].alpha = D[ALP].c; Mf[c].K = D[KK].c;
    for (int q = 0; q < 6; q++) Mf[c].gt[q] = D[GT + q].c;
    for (int i = 0; i < 3; i++) { Mf[c].Gt[i] = D[GAM + i].c; Mf[c].dchi[i] = D[CHI].d1[i]; Mf[c].da[i] = D[ALP].d1[i]; }
  }
  for (int k = 0; k < 6; k++) { Mc.c[k] = Dp[k].c; Mc.dr[k] = Dp[k].dr; }
  Mc.rr = rr; Mc.edge = edge;
  Ka.alpha = D[ALP].c; Ka.K = D[KK].c; Ka.edge = edge;
  Kb.alpha = D[ALP].c; Kb.K = D[KK].c; Kb.G = G; Kb.edge = edge;
}

inline void rhs_inv(const InvIn &In, const Params &P, Inv &O) {
#pragma HLS INLINE recursive
  O.chi = fmaxj(In.chi0, P.chiFloor);
  O.ichi = 1.0 / O.chi;
  inv3(In.gt, O.gtu);
}

// advection and dissipation; at an edge node of the outermost grid, radiative!: every field an outgoing wave (a box's
// edge: zeros, its parent fills it)
inline void rhs_rad(const RadA &Ra, const RadB &Rb, int flags, Rhs0 &A) {
#pragma HLS INLINE recursive
  for (int v = 0; v < NBV; v++) A.r[v] = Rb.adv[v] + Rb.diss[v];   // σ: G.sigma, closedweight applied (gauge.h)
  if (flags & F_NO_LAPSE_DISS) A.r[ALP] = Rb.adv[ALP];
  if (Ra.edge)
    for (int v = 0; v < NBV; v++) A.r[v] = (flags & F_BOX) ? 0.0 : -Ra.dr[v] - (Ra.c[v] - farvalue(v)) / Ra.rr;
}

inline void rhs_lap(const LapIn &L, const Inv &V, LapR &R, LapK &K, Vec3 &U) {
#pragma HLS INLINE recursive
  const double(&gtu)[6] = V.gtu, (&dchi)[3] = L.dchi;
  for (int q = 0; q < 6; q++) R.lapg[q] = lapd(L.d2g[q], gtu);
  for (int i = 0; i < 3; i++) K.lapb[i] = lapd(L.d2b[i], gtu);
  for (int a = 0; a < 3; a++) {
    double s = 0;
    for (int k = 0; k < 3; k++) {
      const double t = L.d2b[k][SYM[a][k]];   // d2c(β^k, min(a,k), max(a,k))
      s = k == 0 ? t : s + t;
    }
    K.gdiv[a] = s;
  }
  double dchi2 = 0;
  for (int l = 0; l < 3; l++) {
    const double s = s3(gtu[SYM[l][0]] * dchi[l] * dchi[0], gtu[SYM[l][1]] * dchi[l] * dchi[1], gtu[SYM[l][2]] * dchi[l] * dchi[2]);
    dchi2 = l == 0 ? s : dchi2 + s;
  }
  R.dchi2 = dchi2;
  for (int k = 0; k < 3; k++) U.v[k] = s3(gtu[SYM[k][0]] * dchi[0], gtu[SYM[k][1]] * dchi[1], gtu[SYM[k][2]] * dchi[2]);
}

inline void rhs_chris(const ChrIn &C, const Inv &V, ChrR &R, ChrU &U) {
#pragma HLS INLINE recursive
  const double(&gtu)[6] = V.gtu, (&dgt)[3][6] = C.dgt, (&dchi)[3] = C.dchi;
  double Gl[3][6], Gu[3][6];
  for (int i = 0; i < 3; i++)
    for (int jk = 0; jk < 6; jk++) Gl[i][jk] = half(dgt[PB[jk]][SYM[i][PA[jk]]] + dgt[PA[jk]][SYM[i][PB[jk]]] - dgt[i][jk]);
  for (int i = 0; i < 3; i++)
    for (int jk = 0; jk < 6; jk++) Gu[i][jk] = s3(gtu[SYM[i][0]] * Gl[0][jk], gtu[SYM[i][1]] * Gl[1][jk], gtu[SYM[i][2]] * Gl[2][jk]);
  for (int i = 0; i < 3; i++) R.GD[i] = tr(gtu, Gu[i]);
  double DDchi[6];
  for (int q = 0; q < 6; q++) DDchi[q] = C.ddchi[q] - s3(Gu[0][q] * dchi[0], Gu[1][q] * dchi[1], Gu[2][q] * dchi[2]);
  R.trDDchi = tr(gtu, DDchi);
  for (int q = 0; q < 6; q++) R.DDchi[q] = DDchi[q];
  for (int i = 0; i < 3; i++)
    for (int jk = 0; jk < 6; jk++) { R.Gl[i][jk] = Gl[i][jk]; R.Gu[i][jk] = Gu[i][jk]; U.Gu[i][jk] = Gu[i][jk]; }
}

// R_ij for q = 2QP and 2QP + 1
template <int QP>
inline void rhs_ric(const RicD &D, const Inv &V, const LapR &L, const ChrR &C, RicP &O) {
#pragma HLS INLINE recursive
  const double ichi = V.ichi, trDDchi = C.trDDchi, dchi2 = L.dchi2;
  const double(&gt)[6] = D.gt, (&gtu)[6] = V.gtu, (&dchi)[3] = D.dchi, (&lapg)[6] = L.lapg, (&GD)[3] = C.GD;
  const double(&DDchi)[6] = C.DDchi, (&dGt)[3][3] = D.dGt, (&Gl)[3][6] = C.Gl, (&Gu)[3][6] = C.Gu;
  for (int s = 0; s < 2; s++) {
    const int q = 2 * QP + s, i = PA[q], j = PB[q];
    double t2 = 0, t3 = 0, t4 = 0;
    for (int k = 0; k < 3; k++) {
      const double a2 = gt[SYM[k][i]] * dGt[j][k] + gt[SYM[k][j]] * dGt[i][k];
      t2 = k == 0 ? a2 : t2 + a2;
      const double a3 = GD[k] * (Gl[i][SYM[j][k]] + Gl[j][SYM[i][k]]);
      t3 = k == 0 ? a3 : t3 + a3;
    }
    for (int l = 0; l < 3; l++) {
      double sl = 0;
      for (int m = 0; m < 3; m++) {
        double sk = 0;
        for (int k = 0; k < 3; k++) {
          const double a4 = Gu[k][SYM[l][i]] * Gl[j][SYM[k][m]] + Gu[k][SYM[l][j]] * Gl[i][SYM[k][m]] + Gu[k][SYM[i][m]] * Gl[k][SYM[l][j]];
          sk = k == 0 ? a4 : sk + a4;
        }
        const double am = gtu[SYM[l][m]] * sk;
        sl = m == 0 ? am : sl + am;
      }
      t4 = l == 0 ? sl : t4 + sl;
    }
    O.Rij[s] = (half(-lapg[q]) + half(t2) + half(t3) + t4) + half((DDchi[q] + gt[q] * trDDchi) * ichi) -
               quarter((dchi[i] * dchi[j] + x3(gt[q]) * dchi2) * ichi * ichi);
  }
}

inline void rhs_dda(const DdaIn &D, const Inv &V, const Vec3 &U, const ChrU &X, DdaOut &O) {
#pragma HLS INLINE recursive
  const double chi = V.chi, ichi = V.ichi;
  const double(&gt)[6] = D.gt, (&gtu)[6] = V.gtu, (&dchi)[3] = D.dchi, (&da)[3] = D.da, (&gul)[3] = U.v;
  const double(&Gu)[3][6] = X.Gu;
  double DDa[6];
  for (int q = 0; q < 6; q++) {
    const int i = PA[q], j = PB[q];
    double s = 0;
    for (int k = 0; k < 3; k++) {
      const double t = (Gu[k][q] - half(((k == i ? dchi[j] : 0.0) + (k == j ? dchi[i] : 0.0) - gt[q] * gul[k]) * ichi)) * da[k];
      s = k == 0 ? t : s + t;
    }
    DDa[q] = D.dda[q] - s;
  }
  O.trDDa = tr(gtu, DDa) * chi;
  for (int q = 0; q < 6; q++) O.DDa[q] = DDa[q];
}

// the phantom field's component CF: its right-hand sides, and its terms of E, S_j and S_ij (macc adds them in order)
template <int CF>
inline void rhs_mf(const MfIn &M, const Inv &V, int flags, MfOut &O) {
#pragma HLS INLINE recursive
  const double chi = V.chi, ichi = V.ichi, alpha = M.alpha, K = M.K;
  const double(&gt)[6] = M.gt, (&gtu)[6] = V.gtu, (&Gt)[3] = M.Gt, (&dchi)[3] = M.dchi, (&da)[3] = M.da;
  const double Pi = M.pp.c;
  double dph[3];
  for (int a = 0; a < 3; a++) dph[a] = M.ph.d1[a];
  double dd = 0, dadp = 0, dcdp = 0;
  for (int l = 0; l < 3; l++) {
    const double s1 = s3(gtu[SYM[l][0]] * dph[l] * dph[0], gtu[SYM[l][1]] * dph[l] * dph[1], gtu[SYM[l][2]] * dph[l] * dph[2]);
    const double s2 = s3(gtu[SYM[l][0]] * da[l] * dph[0], gtu[SYM[l][1]] * da[l] * dph[1], gtu[SYM[l][2]] * da[l] * dph[2]);
    const double s4 = s3(gtu[SYM[l][0]] * dchi[l] * dph[0], gtu[SYM[l][1]] * dchi[l] * dph[1], gtu[SYM[l][2]] * dchi[l] * dph[2]);
    dd = l == 0 ? s1 : dd + s1; dadp = l == 0 ? s2 : dadp + s2; dcdp = l == 0 ? s4 : dcdp + s4;
  }
  dd = chi * dd;
  const double lapf = lapD(M.ph, gtu);
  const double gdp = s3(Gt[0] * dph[0], Gt[1] * dph[1], Gt[2] * dph[2]);
  const double D2 = chi * (lapf - gdp) - half(dcdp);
  O.r[0] = M.ph.adv - alpha * Pi + M.ph.diss;
  O.r[1] = M.pp.adv - alpha * D2 - chi * dadp + alpha * K * Pi + M.pp.diss;
  const bool sg = (flags & F_ORDINARY) != 0;   // the sign sg = ±1: a sign flip, not a multiply
  O.eE = half(sgnmul(sg, Pi * Pi + dd));                                     // E += …
  for (int i = 0; i < 3; i++) O.eSj[i] = sgnmul(sg, Pi) * dph[i];          // S_j = S_j + …
  for (int q = 0; q < 6; q++) O.eSij[q] = sgnmul(sg, dph[PA[q]] * dph[PB[q]] + half(gt[q] * ichi * (Pi * Pi - dd)));
}

// matter: the fluid's, then the phantom field's components in order; radiative! for the phantom fields at an edge of
// the outermost grid (a box's edge: zeros)
inline void rhs_macc(const MacIn &M, const MfOut F[3], const double mat[10], int flags, MatOut &O) {
#pragma HLS INLINE recursive
  const bool phantom = (flags & F_PHANTOM) != 0;
  const int nfield = (flags & F_WINDING) ? 3 : 1;
  for (int k = 0; k < 6; k++) O.r[k] = 0.0;
  double E = 0.0, Sj[3] = {0, 0, 0}, Sij[6] = {0, 0, 0, 0, 0, 0};
  if (flags & F_HYDRO) {
    E = mat[0];
    for (int i = 0; i < 3; i++) Sj[i] = mat[1 + i];
    for (int q = 0; q < 6; q++) Sij[q] = mat[4 + q];
  }
  if (phantom) {
    for (int c = 0; c < NPH; c++) {   // a fixed bound with a guard, so the hardware can unroll it
      if (c >= nfield) continue;
      const int ph = phslot(c) - PH, pp = ph + 1;
      O.r[ph] = F[c].r[0];
      O.r[pp] = F[c].r[1];
      E += F[c].eE;
      for (int i = 0; i < 3; i++) Sj[i] = Sj[i] + F[c].eSj[i];
      for (int q = 0; q < 6; q++) Sij[q] = Sij[q] + F[c].eSij[q];
    }
  }
  if (M.edge) {
    const int nvar = (flags & F_WINDING) ? NBV + 6 : (flags & F_PHANTOM) ? NBV + 2 : NBV;
    for (int k = 0; k < 6; k++) O.r[k] = ((flags & F_BOX) || NBV + k >= nvar) ? 0.0 : -M.dr[k] - (M.c[k] - 0.0) / M.rr;
  }
  O.E = E;
  for (int i = 0; i < 3; i++) O.Sj[i] = Sj[i];
  for (int q = 0; q < 6; q++) O.Sij[q] = Sij[q];
}

inline void rhs_kin_a(const KaIn &F, const Inv &V, const Rhs0 &A, KaOut &O) {
#pragma HLS INLINE recursive
  const double chi = V.chi, K = F.K, alpha = F.alpha;
  const double(&gt)[6] = F.gt, (&At)[6] = F.At, (&gtu)[6] = V.gtu, (&db)[3][3] = F.db;
  const double c23 = 2.0 / 3.0;
  // Ã with raised indices
  double Amix[3][3], Atu[6];
  for (int i = 0; i < 3; i++)
    for (int j = 0; j < 3; j++) Amix[i][j] = s3(gtu[SYM[i][0]] * At[SYM[0][j]], gtu[SYM[i][1]] * At[SYM[1][j]], gtu[SYM[i][2]] * At[SYM[2][j]]);
  for (int q = 0; q < 6; q++) Atu[q] = s3(Amix[PA[q]][0] * gtu[SYM[0][PB[q]]], Amix[PA[q]][1] * gtu[SYM[1][PB[q]]], Amix[PA[q]][2] * gtu[SYM[2][PB[q]]]);
  const double AA = tr(At, Atu);
  const double divb = db[0][0] + db[1][1] + db[2][2];
  // right-hand sides (advection and dissipation are already in A.r): r[CHI] += c23 * chi * (alpha * K - divb)
  const double rchi = A.r[CHI] + c23 * chi * (alpha * K - divb);
  O.r[0] = F.edge ? A.r[CHI] : rchi;
  for (int q = 0; q < 6; q++) {
    const int i = PA[q], j = PB[q];
    const double lie = s3(gt[SYM[i][0]] * db[j][0] + gt[SYM[j][0]] * db[i][0], gt[SYM[i][1]] * db[j][1] + gt[SYM[j][1]] * db[i][1],
                          gt[SYM[i][2]] * db[j][2] + gt[SYM[j][2]] * db[i][2]);
    const double lieA = s3(At[SYM[i][0]] * db[j][0] + At[SYM[j][0]] * db[i][0], At[SYM[i][1]] * db[j][1] + At[SYM[j][1]] * db[i][1],
                           At[SYM[i][2]] * db[j][2] + At[SYM[j][2]] * db[i][2]);
    const double AAij = s3(At[SYM[i][0]] * Amix[0][j], At[SYM[i][1]] * Amix[1][j], At[SYM[i][2]] * Amix[2][j]);
    const double rgt = A.r[GT + q] + (lie - c23 * gt[q] * divb - x2(alpha) * At[q]);   // r[GT + q] += …
    O.r[1 + q] = F.edge ? A.r[GT + q] : rgt;
    // r[AT + q] += lieA - c23 * At[q] * divb + chi * (Xtf[q] - gt[q] * trX * third) + alpha * (K * At[q] - x2(AAij)):
    // its first and last terms
    O.aL[q] = lieA - c23 * At[q] * divb;
    O.aR[q] = alpha * (K * At[q] - x2(AAij));
  }
  for (int q = 0; q < 6; q++) O.Atu[q] = Atu[q];
  O.AA = AA; O.divb = divb;
}

inline void rhs_kin_b(const KbIn &F, const Inv &V, const LapK &L, const ChrU &X, const KaOut &Ka, const Rhs0 &A,
                      const Params &P, int flags, FinIn &O) {
#pragma HLS INLINE recursive
  const double chi = V.chi, ichi = V.ichi, K = F.K, alpha = F.alpha;
  const double(&Gt)[3] = F.Gt, (&beta)[3] = F.beta, (&gtu)[6] = V.gtu, (&dchi)[3] = F.dchi, (&dK)[3] = F.dK;
  const double(&da)[3] = F.da, (&db)[3][3] = F.db, (&lapb)[3] = L.lapb, (&gdiv)[3] = L.gdiv, (&Gu)[3][6] = X.Gu;
  const double(&Atu)[6] = Ka.Atu;
  const double AA = Ka.AA, divb = Ka.divb;
  const Gauge &G = F.G;
  const double third = 1.0 / 3.0, c23 = 2.0 / 3.0;
  const double pi8 = 8.0 * M_PI;
  double r[NBV];
  for (int v = 0; v < NBV; v++) r[v] = A.r[v];
  // r[KK] += -trDDa + alpha * (AA + K * K * third) + (pi8 / 2.0) * alpha * (E + trS): the second term, the third's factor
  O.kA = alpha * (AA + K * K * third);
  O.kB = (pi8 / 2.0) * alpha;
  // the shift seen from a moving mouth's own frame: ŝ = β + v
  const double sh[3] = {beta[0] + G.gv[0], beta[1] + G.gv[1], beta[2] + G.gv[2]};
  const double sb = s3(G.gs[0] * sh[0], G.gs[1] * sh[1], G.gs[2] * sh[2]);
  const double bb = s3(sh[0] * sh[0], sh[1] * sh[1], sh[2] * sh[2]);
  const double trgtu = gtu[0] + gtu[3] + gtu[5];
  // s = c23 * Gt[i] * divb - s3(Gt·db) + lapb[i] + third * s3(gtu·gdiv) - s3(2Atu·da) - 2.0 * pi8 * alpha * s3(gtu·Sj):
  // all but the last term, and the last's factor
  O.gS = 2.0 * pi8 * alpha;
  for (int i = 0; i < 3; i++) {
    O.gL[i] = c23 * Gt[i] * divb - s3(Gt[0] * db[0][i], Gt[1] * db[1][i], Gt[2] * db[2][i]) + lapb[i] +
              third * s3(gtu[SYM[i][0]] * gdiv[0], gtu[SYM[i][1]] * gdiv[1], gtu[SYM[i][2]] * gdiv[2]) -
              s3(x2(Atu[SYM[i][0]]) * da[0], x2(Atu[SYM[i][1]]) * da[1], x2(Atu[SYM[i][2]]) * da[2]);
    double ti[3];
    for (int j = 0; j < 3; j++) ti[j] = x1_5(Atu[SYM[i][j]]) * dchi[j] * ichi + c23 * gtu[SYM[i][j]] * dK[j];
    const double t = tr(Gu[i], Atu) - s3(ti[0], ti[1], ti[2]);
    O.gT[i] = x2(alpha) * t;   // r[GAM + i] += s + x2(alpha) * t
    double drive = x0_75(Gt[i] - G.Gt0[i]);
    if (G.gw > 0) {
      const double gts = s3(gtu[SYM[i][0]] * G.gs[0], gtu[SYM[i][1]] * G.gs[1], gtu[SYM[i][2]] * G.gs[2]);
      drive = x0_75((1.0 - G.gw) * (Gt[i] - G.Gt0[i]) + G.gw * G.gOm * (Gt[i] + x3(gts) - trgtu * G.gs[i])) -
              G.gw * (x2(sh[i]) * sb - bb * G.gs[i] + G.tc[i]);
    }
    if (flags & F_FROZEN_SHIFT) r[BET + i] = 0.0;
    else r[BET + i] += drive - P.eta * (beta[i] - G.be0[i]);
  }
  r[ALP] += -x2(alpha) * (K - G.K0);   // (−2α)(K − K₀)
  O.hK = c23 * K * K;   // ham = trR + c23 * K * K - AA - 2.0 * pi8 * E
  O.AA = AA;
  // hand on (at an edge, r as rad left it: final stops there); χ's and γ̃'s from kin_a, the edge applied there
  for (int v = 0; v < NBV; v++) O.r[v] = F.edge ? A.r[v] : r[v];
  O.r[CHI] = Ka.r[0];
  for (int q = 0; q < 6; q++) O.r[GT + q] = Ka.r[1 + q];
  for (int q = 0; q < 6; q++) { O.aL[q] = Ka.aL[q]; O.aR[q] = Ka.aR[q]; O.gt[q] = F.gt[q]; O.gtu[q] = gtu[q]; }
  O.chi = chi; O.alpha = alpha; O.edge = F.edge;
}

inline void rhs_final(const FinIn &F, const RicP Rp[3], const DdaOut &Dd, const MatOut &Mo, int flags, double r[NVMAX],
                      bool wrote[NVMAX], double &ham) {
#pragma HLS INLINE recursive
  const bool phantom = (flags & F_PHANTOM) != 0;
  const int nfield = (flags & F_WINDING) ? 3 : 1;
  for (int v = 0; v < NVMAX; v++) { r[v] = 0.0; wrote[v] = false; }
  for (int v = 0; v < NBV; v++) wrote[v] = true;
  if (phantom)
    for (int c = 0; c < NPH; c++) if (c < nfield) { wrote[phslot(c)] = true; wrote[phslot(c) + 1] = true; }
  ham = 0.0;
  for (int v = 0; v < NBV; v++) r[v] = F.r[v];
  for (int k = 0; k < 6; k++) r[PH + k] = Mo.r[k];
  if (F.edge) return;
  const double chi = F.chi, alpha = F.alpha;
  double Rij[6];
  for (int q = 0; q < 6; q++) Rij[q] = Rp[q / 2].Rij[q % 2];
  const double(&gt)[6] = F.gt, (&gtu)[6] = F.gtu, (&DDa)[6] = Dd.DDa;
  const double trDDa = Dd.trDDa, E = Mo.E;
  const double(&Sj)[3] = Mo.Sj, (&Sij)[6] = Mo.Sij;
  const double third = 1.0 / 3.0;
  const double pi8 = 8.0 * M_PI;
  const double trS = tr(gtu, Sij) * chi;
  double Xtf[6];
  for (int q = 0; q < 6; q++) Xtf[q] = -DDa[q] + alpha * (Rij[q] - pi8 * Sij[q]);
  const double trX = tr(gtu, Xtf);
  for (int q = 0; q < 6; q++) r[AT + q] += F.aL[q] + chi * (Xtf[q] - gt[q] * trX * third) + F.aR[q];
  r[KK] += -trDDa + F.kA + F.kB * (E + trS);
  for (int i = 0; i < 3; i++) {
    const double s = F.gL[i] - F.gS * s3(gtu[SYM[i][0]] * Sj[0], gtu[SYM[i][1]] * Sj[1], gtu[SYM[i][2]] * Sj[2]);
    r[GAM + i] += s + F.gT[i];
  }
  const double trR = tr(gtu, Rij) * chi;
  if (flags & F_HAM) ham = trR + F.hK - F.AA - 2.0 * pi8 * E;
}

// The right-hand side of node (I[0], I[1], I[2]) of an n³ grid, from the field units' derivatives: the stages in
// turn. Writes r[v] for the variables bssn_node! writes (the 21 BSSN ones and the phantom field's); `wrote[v]` says
// which. ham: the Hamiltonian constraint (with F_HAM). rr: the node's radius as make_node forms it.
inline void rhs_node(const Deriv D[NVMAX], const Gauge &G, const int I[3], int n, double rr, const double mat[10],
                     const Params &P, int flags, double r[NVMAX], bool wrote[NVMAX], double &ham) {
  InvIn Ii; RadA Ra; RadB Rb; LapIn Li; ChrIn Ci; RicD Rd; DdaIn Di; MfIn Mi[3]; MacIn Mc; KaIn Ka; KbIn Kb;
  rhs_dist(D, D + PH, G, I, n, rr, Ii, Ra, Rb, Li, Ci, Rd, Di, Mi, Mc, Ka, Kb);
  Inv V; rhs_inv(Ii, P, V);
  Rhs0 A; rhs_rad(Ra, Rb, flags, A);
  LapR Lr; LapK Lk; Vec3 gul; rhs_lap(Li, V, Lr, Lk, gul);
  ChrR Cr; ChrU Cu; rhs_chris(Ci, V, Cr, Cu);
  RicP Rp[3];
  rhs_ric<0>(Rd, V, Lr, Cr, Rp[0]); rhs_ric<1>(Rd, V, Lr, Cr, Rp[1]); rhs_ric<2>(Rd, V, Lr, Cr, Rp[2]);
  DdaOut Do; rhs_dda(Di, V, gul, Cu, Do);
  MfOut Mf[3];
  rhs_mf<0>(Mi[0], V, flags, Mf[0]);
  if (NPH > 1) { rhs_mf<1>(Mi[1], V, flags, Mf[1]); rhs_mf<2>(Mi[2], V, flags, Mf[2]); }
  MatOut Mo; rhs_macc(Mc, Mf, mat, flags, Mo);
  KaOut Ko; rhs_kin_a(Ka, V, A, Ko);
  FinIn Fi; rhs_kin_b(Kb, V, Lk, Cu, Ko, A, P, flags, Fi);
  rhs_final(Fi, Rp, Do, Mo, flags, r, wrote, ham);
}

// The same from the lines of every field (C only: the per-node test bench). Hardware has a unit per field instead.
inline void rhs_node_lines(const Lines L[NVMAX], const Gauge &G, const double X[3], const int I[3], int n, const double iJ[3],
                           const double c2[3], const double mat[10], const Params &P, int flags, double r[NVMAX],
                           bool wrote[NVMAX], double &ham) {
  const double beta[3] = {ctr(L[BET]), ctr(L[BET + 1]), ctr(L[BET + 2])};
  NodeIn Nd; double rr;
  make_node(X, I, iJ, c2, beta, G.sigma, Nd, rr);
  Deriv D[NVMAX];
  for (int v = 0; v < NVMAX; v++) field_unit_rt(unit_kind(v), L[v], Nd, n, D[v]);
  rhs_node(D, G, I, n, rr, mat, P, flags, r, wrote, ham);
}

}  // namespace bssn
