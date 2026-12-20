// The whole right-hand side, streamed (README plan, step 2), as a dataflow of small processes so that each is scheduled
// (and placed) on its own, and the repeated ones are synthesized once:
//
//   read ×27 ─► window ×27 ─► field unit ×27 ─┐
//                  │ (β's 3 windows: β there)  ├─► combine (rhs_node) ─► write ×27, ham
//   map, gauge ─► node ───── NodeIn ×27 ──────┘          ▲
//   fluid's sources ──────────────────────────────────────┘          zeros ×9 (the fluid's slots: bssn writes none)
//
// window: one field's z-plane window, the micro-kernel's three levels (hls/micro/micro.cpp), its Lines at each node.
// field unit: that field's stencils (bssn.h field_unit, 3 kinds). node: the map, β, σ/64 and the radiative position
// terms per node, to every unit. combine: the rest of bssn_node! from the units' derivatives. One node every RHS_II
// cycles. The fluid's slots (21–29) have no window: bssn_node! never reads them, and their k is zero.
//
// Ports: one per field in and out (variable-major state, u[v*N + p], as the solver keeps it), the gauge terms and the
// fluid's sources node-major. Fields v ≥ nv are not read (zeros stream in) and not written.
#include <ap_int.h>
#include <hls_stream.h>
#include "bssn.h"

#ifndef RHS_II
#define RHS_II 4
#endif
#ifndef RHS_PSTYLE
#define RHS_PSTYLE stp
#endif
// The arithmetic processes (node, units, combine's stages) are stall pipelines (style = stp): HLS shares an operator
// among the II slots of a stall pipeline, but not of a flushable one (at II=4, ricci alone: 1,014 cores unshared, 266
// shared). Where helper calls remain (the units), HLS falls back to stp by itself (HLS 200-1842).
using namespace bssn;
static const int NMAX = 128;
static const int NW = NBV + 2 * NPH;   // windowed fields: slots 0–20 and 30–35 (27); 0–20, 30, 31 on the card (23)
static const int GSTRIDE = 24;   // doubles per node in the gauge stream (19 used)

struct Mat { double m[10]; };
struct NodeC { Gauge G; double rr; int I[3]; };   // what combine needs about the node
typedef ap_uint<512> w512;   // the gauge terms and the fluid's sources arrive as 512-bit words: 3 and 2 per node
static double b2d(ap_uint<64> b) { union { unsigned long long u; double d; } c; c.u = b.to_uint64(); return c.d; }
static double lane(const w512 &w, int c) { return b2d(w.range(64 * c + 63, 64 * c)); }
static int wslot(int w) { return w < NBV ? w : PH + (w - NBV); }

static void read_field(const double *u, hls::stream<double> &s, int N, int v, int nv) {
  const bool on = v < nv;
  for (int t = 0; t < N; t++) {
#pragma HLS PIPELINE II = 1
    s.write(on ? u[t] : 0.0);
  }
}

static void read_gauge(const w512 *g, hls::stream<Gauge> &s, int N) {
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II
    const w512 w0 = g[3 * p], w1 = g[3 * p + 1], w2 = g[3 * p + 2];
    double q[GSTRIDE];
#pragma HLS ARRAY_PARTITION variable = q complete
    for (int c = 0; c < 8; c++) { q[c] = lane(w0, c); q[8 + c] = lane(w1, c); q[16 + c] = lane(w2, c); }
    Gauge G;
    G.sigma = q[0]; G.gw = q[1]; G.gOm = q[2];
    for (int a = 0; a < 3; a++) {
      G.gs[a] = q[3 + a]; G.gv[a] = q[6 + a]; G.Gt0[a] = q[10 + a]; G.be0[a] = q[13 + a]; G.tc[a] = q[16 + a];
    }
    G.K0 = q[9];
    s.write(G);
  }
}

static void read_mat(const w512 *m, hls::stream<Mat> &s, int N, int flags) {
  const bool on = (flags & F_HYDRO) != 0;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II
    w512 w0 = 0, w1 = 0;
    if (on) { w0 = m[2 * p]; w1 = m[2 * p + 1]; }
    Mat M;
    for (int f = 0; f < 10; f++) M.m[f] = f < 8 ? lane(w0, f) : lane(w1, f - 8);
    s.write(M);
  }
}

static void write_field(hls::stream<double> &s, double *k, int N, int v, int nv) {
  const bool on = v < nv;
  for (int t = 0; t < N; t++) {
#pragma HLS PIPELINE II = 1
    const double x = s.read();
    if (on) k[t] = x;
  }
}

static void write_ham(hls::stream<double> &s, double *h, int N, int flags) {   // written with F_HAM
  const bool on = (flags & F_HAM) != 0;
  for (int t = 0; t < N; t++) {
#pragma HLS PIPELINE II = 1
    const double x = s.read();
    if (on) h[t] = x;
  }
}

static void write_zero(double *k, int N, int v, int nv) {   // a fluid slot: bssn_node! leaves its k zero
  if (v >= nv) return;
  for (int t = 0; t < N; t++) {
#pragma HLS PIPELINE II = 1
    k[t] = 0.0;
  }
}

// One field's window: the last 6 z-planes (URAM), 6 rows of plane k−3, the z lines 3 rows late, and with CROSS the kept
// first differences along y and z for the cross derivatives. Emits the Lines of node t − lag; with TAP also its value
// there (β's windows: the node process hands β to every unit).
template <bool CROSS, bool TAP>
static void window_body(hls::stream<double> &in, hls::stream<Lines> &out, hls::stream<double> &tap, int n) {
#pragma HLS INLINE
  double PB[6][NMAX * NMAX];   // z level: the last 6 planes
#pragma HLS ARRAY_PARTITION variable = PB dim = 1 complete
#pragma HLS BIND_STORAGE variable = PB type = ram_s2p impl = uram
#pragma HLS DEPENDENCE variable = PB inter false
  double LB[6][NMAX];          // y level: the last 6 rows of plane k−3
#pragma HLS ARRAY_PARTITION variable = LB dim = 1 complete
#pragma HLS DEPENDENCE variable = LB inter false
  double ZD[3][7][NMAX];       // the z lines, 3 rows late
#pragma HLS ARRAY_PARTITION variable = ZD dim = 1 complete
#pragma HLS ARRAY_PARTITION variable = ZD dim = 2 complete
#pragma HLS DEPENDENCE variable = ZD inter false
  double LDz[5][NMAX];         // first differences along z, rows j−5 … j−1
#pragma HLS ARRAY_PARTITION variable = LDz dim = 1 complete
#pragma HLS DEPENDENCE variable = LDz inter false
  double XS[7], YS[4][7], ZS[4][7], DyS[6], DzxS[6], DzyS[4][4];
#pragma HLS ARRAY_PARTITION variable = XS complete dim = 0
#pragma HLS ARRAY_PARTITION variable = YS complete dim = 0
#pragma HLS ARRAY_PARTITION variable = ZS complete dim = 0
#pragma HLS ARRAY_PARTITION variable = DyS complete dim = 0
#pragma HLS ARRAY_PARTITION variable = DzxS complete dim = 0
#pragma HLS ARRAY_PARTITION variable = DzyS complete dim = 0

  const int N = n * n * n, lag = 3 * n * n + 3 * n + 3;
  int i = 0, j = 0, a = 0;   // input column, row, index within the plane
  for (int t = 0; t < N + lag; t++) {
#pragma HLS PIPELINE II = RHS_II
    const double x = t < N ? in.read() : 0.0;
    double zc[7];
    for (int m = 0; m < 6; m++) zc[m] = PB[m][a];
    zc[6] = x;
    for (int m = 0; m < 6; m++) PB[m][a] = zc[m + 1];
    double yc[7];
    for (int m = 0; m < 6; m++) yc[m] = LB[m][i];
    yc[6] = zc[3];
    for (int m = 0; m < 6; m++) LB[m][i] = yc[m + 1];
    double zl[7];
    for (int c = 0; c < 7; c++) {
      zl[c] = ZD[0][c][i];
      ZD[0][c][i] = ZD[1][c][i]; ZD[1][c][i] = ZD[2][c][i]; ZD[2][c][i] = zc[c];
    }
    double dzr[5] = {0, 0, 0, 0, 0};
    double dy = 0.0;
    if (CROSS) {
      for (int m = 0; m < 5; m++) dzr[m] = LDz[m][i];
      for (int m = 0; m < 4; m++) LDz[m][i] = dzr[m + 1];
      LDz[4][i] = fd::D1(zc);
      dy = fd::D1(yc);
    }
    for (int m = 0; m < 6; m++) XS[m] = XS[m + 1];
    XS[6] = yc[3];
    for (int s = 0; s < 3; s++)
      for (int c = 0; c < 7; c++) { YS[s][c] = YS[s + 1][c]; ZS[s][c] = ZS[s + 1][c]; }
    for (int c = 0; c < 7; c++) { YS[3][c] = yc[c]; ZS[3][c] = zl[c]; }
    if (CROSS) {
      for (int m = 0; m < 5; m++) { DyS[m] = DyS[m + 1]; DzxS[m] = DzxS[m + 1]; }
      DyS[5] = dy; DzxS[5] = dzr[2];
      for (int s = 0; s < 3; s++)
        for (int c = 0; c < 4; c++) DzyS[s][c] = DzyS[s + 1][c];
      DzyS[3][0] = dzr[0]; DzyS[3][1] = dzr[1]; DzyS[3][2] = dzr[3]; DzyS[3][3] = dzr[4];
    }
    if (t >= lag) {
      Lines L;
      for (int c = 0; c < 7; c++) { L.x[c] = XS[c]; L.y[c] = YS[0][c]; L.z[c] = ZS[0][c]; }
      for (int c = 0; c < 4; c++) { L.dyx[c] = 0.0; L.dzx[c] = 0.0; L.dzy[c] = 0.0; }
      if (CROSS) {
        L.dyx[0] = DyS[0]; L.dyx[1] = DyS[1]; L.dyx[2] = DyS[3]; L.dyx[3] = DyS[4];
        L.dzx[0] = DzxS[0]; L.dzx[1] = DzxS[1]; L.dzx[2] = DzxS[3]; L.dzx[3] = DzxS[4];
        for (int c = 0; c < 4; c++) L.dzy[c] = DzyS[0][c];
      }
      out.write(L);
      if (TAP) tap.write(L.x[3]);
    }
    if (++i == n) { i = 0; if (++j == n) j = 0; }
    if (++a == n * n) a = 0;
  }
}
template <bool CROSS>
static void window(hls::stream<double> &in, hls::stream<Lines> &out, int n) {
  hls::stream<double> none;   // never written (TAP false)
  window_body<CROSS, false>(in, out, none, n);
}
static void window_tap(hls::stream<double> &in, hls::stream<Lines> &out, hls::stream<double> &tap, int n) {
  window_body<true, true>(in, out, tap, n);
}

// Per node: the map (read once), β from its windows, the gauge terms; NodeIn to every unit, NodeC to combine.
static void node(hls::stream<double> btap[3], hls::stream<Gauge> &gin, const double *map, hls::stream<NodeIn> nout[NW],
                 hls::stream<NodeC> &cout, int n) {
  double Xa[3][NMAX], iJa[3][NMAX], c2a[3][NMAX];   // map: offset, 1/J, c2 per axis and index
#pragma HLS ARRAY_PARTITION variable = Xa dim = 1 complete
#pragma HLS ARRAY_PARTITION variable = iJa dim = 1 complete
#pragma HLS ARRAY_PARTITION variable = c2a dim = 1 complete
  for (int a = 0; a < 3; a++)
    for (int i = 0; i < n; i++) {
#pragma HLS PIPELINE II = 3
      Xa[a][i] = map[4 * (a * n + i)]; iJa[a][i] = map[4 * (a * n + i) + 1]; c2a[a][i] = map[4 * (a * n + i) + 2];
    }
  const int N = n * n * n;
  int oi = 0, oj = 0, ok = 0;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const double beta[3] = {btap[0].read(), btap[1].read(), btap[2].read()};
    NodeC C;
    C.G = gin.read();
    const int I[3] = {oi, oj, ok};
    const double X[3] = {Xa[0][oi], Xa[1][oj], Xa[2][ok]};
    const double iJ[3] = {iJa[0][oi], iJa[1][oj], iJa[2][ok]}, c2[3] = {c2a[0][oi], c2a[1][oj], c2a[2][ok]};
    NodeIn Nd;
    make_node(X, I, iJ, c2, beta, C.G.sigma, Nd, C.rr);
    for (int a = 0; a < 3; a++) C.I[a] = I[a];
    for (int w = 0; w < NW; w++) nout[w].write(Nd);
    cout.write(C);
    if (++oi == n) { oi = 0; if (++oj == n) { oj = 0; ++ok; } }
  }
}

template <int KIND>
static void unit(hls::stream<Lines> &lin, hls::stream<NodeIn> &nin, hls::stream<Deriv> &dout, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const Lines L = lin.read();
    const NodeIn Nd = nin.read();
    Deriv D;
    field_unit<KIND>(L, Nd, n, D);
    dout.write(D);
  }
}

// combine: the rest of bssn_node!, as rhs_node's stages (bssn.h), each its own process. dist reads every unit and the
// node; macc, the fluid's sources; final writes the results.
static void comb_dist(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<InvIn> &ivo, hls::stream<RadA> &rao,
                      hls::stream<RadB> &rbo, hls::stream<LapIn> &lpo, hls::stream<ChrIn> &cho, hls::stream<RicD> rdo[3],
                      hls::stream<DdaIn> &ddo, hls::stream<MfIn> mfo[3], hls::stream<MacIn> &mco, hls::stream<KaIn> &kao,
                      hls::stream<KbIn> &kbo, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    Deriv D[NBV], Dp[6];
#pragma HLS ARRAY_PARTITION variable = D complete dim = 0
#pragma HLS ARRAY_PARTITION variable = Dp complete dim = 0
    for (int v = 0; v < NBV; v++) D[v] = din[v].read();        // w = v for the BSSN fields
    for (int k = 0; k < 6; k++) Dp[k] = k < 2 * NPH ? din[NBV + k].read() : Deriv{};   // w = NBV + k: slot PH + k
    const NodeC C = cin.read();
    InvIn Iv; RadA Ra; RadB Rb; LapIn Lp; ChrIn Ch; RicD Rd; DdaIn Dd; MfIn Mf[3]; MacIn Mc; KaIn Ka; KbIn Kb;
    rhs_dist(D, Dp, C.G, C.I, n, C.rr, Iv, Ra, Rb, Lp, Ch, Rd, Dd, Mf, Mc, Ka, Kb);
    ivo.write(Iv); rao.write(Ra); rbo.write(Rb); lpo.write(Lp); cho.write(Ch);
    for (int s = 0; s < 3; s++) rdo[s].write(Rd);
    for (int c = 0; c < NPH; c++) mfo[c].write(Mf[c]);
    ddo.write(Dd); mco.write(Mc); kao.write(Ka); kbo.write(Kb);
  }
}

static void comb_inv(hls::stream<InvIn> &ii, hls::stream<Inv> &vl, hls::stream<Inv> &vc, hls::stream<Inv> vr[3],
                     hls::stream<Inv> &vd, hls::stream<Inv> vm[3], hls::stream<Inv> &vka, hls::stream<Inv> &vkb, int n,
                     Params P) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const InvIn In = ii.read();
    Inv V;
    rhs_inv(In, P, V);
    vl.write(V); vc.write(V); vd.write(V); vka.write(V); vkb.write(V);
    for (int s = 0; s < 3; s++) vr[s].write(V);
    for (int c = 0; c < NPH; c++) vm[c].write(V);
  }
}

static void comb_rad(hls::stream<RadA> &rai, hls::stream<RadB> &rbi, hls::stream<Rhs0> &aka, hls::stream<Rhs0> &akb, int n,
                     int flags) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const RadA Ra = rai.read();
    const RadB Rb = rbi.read();
    Rhs0 A;
    rhs_rad(Ra, Rb, flags, A);
    aka.write(A); akb.write(A);
  }
}

static void comb_lap(hls::stream<LapIn> &li, hls::stream<Inv> &vi, hls::stream<LapR> lro[3], hls::stream<Vec3> &uo,
                     hls::stream<LapK> &lko, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const LapIn L = li.read();
    const Inv V = vi.read();
    LapR R; LapK K; Vec3 U;
    rhs_lap(L, V, R, K, U);
    for (int s = 0; s < 3; s++) lro[s].write(R);
    uo.write(U); lko.write(K);
  }
}

static void comb_chris(hls::stream<ChrIn> &ci, hls::stream<Inv> &vi, hls::stream<ChrR> cro[3], hls::stream<ChrU> &cud,
                       hls::stream<ChrU> &cuk, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const ChrIn C = ci.read();
    const Inv V = vi.read();
    ChrR R; ChrU U;
    rhs_chris(C, V, R, U);
    for (int s = 0; s < 3; s++) cro[s].write(R);
    cud.write(U); cuk.write(U);
  }
}

template <int QP>
static void comb_ric(hls::stream<RicD> &di, hls::stream<Inv> &vi, hls::stream<LapR> &li, hls::stream<ChrR> &ci,
                     hls::stream<RicP> &ro, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const RicD D = di.read();
    const Inv V = vi.read();
    const LapR L = li.read();
    const ChrR C = ci.read();
    RicP O;
    rhs_ric<QP>(D, V, L, C, O);
    ro.write(O);
  }
}

static void comb_dda(hls::stream<DdaIn> &di, hls::stream<Inv> &vi, hls::stream<Vec3> &ui, hls::stream<ChrU> &xi,
                     hls::stream<DdaOut> &dout, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const DdaIn D = di.read();
    const Inv V = vi.read();
    const Vec3 U = ui.read();
    const ChrU X = xi.read();
    DdaOut O;
    rhs_dda(D, V, U, X, O);
    dout.write(O);
  }
}

template <int CF>
static void comb_mf(hls::stream<MfIn> &mi, hls::stream<Inv> &vi, hls::stream<MfOut> &mo, int n, int flags) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const MfIn M = mi.read();
    const Inv V = vi.read();
    MfOut O;
    rhs_mf<CF>(M, V, flags, O);
    mo.write(O);
  }
}

static void comb_macc(hls::stream<MacIn> &mci, hls::stream<MfOut> fi[3], hls::stream<Mat> &mtin, hls::stream<MatOut> &mo,
                      int n, int flags) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const MacIn M = mci.read();
    MfOut F[3];
#pragma HLS ARRAY_PARTITION variable = F complete dim = 0
    for (int c = 0; c < 3; c++) F[c] = c < NPH ? fi[c].read() : MfOut{};
    const Mat X = mtin.read();
    MatOut O;
    rhs_macc(M, F, X.m, flags, O);
    mo.write(O);
  }
}

static void comb_ka(hls::stream<KaIn> &ki, hls::stream<Inv> &vi, hls::stream<Rhs0> &ai, hls::stream<KaOut> &ko, int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const KaIn K = ki.read();
    const Inv V = vi.read();
    const Rhs0 A = ai.read();
    KaOut O;
    rhs_kin_a(K, V, A, O);
    ko.write(O);
  }
}

static void comb_kb(hls::stream<KbIn> &ki, hls::stream<Inv> &vi, hls::stream<LapK> &li, hls::stream<ChrU> &xi,
                    hls::stream<KaOut> &kai, hls::stream<Rhs0> &ai, hls::stream<FinIn> &fo, int n, int flags, Params P) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const KbIn K = ki.read();
    const Inv V = vi.read();
    const LapK L = li.read();
    const ChrU X = xi.read();
    const KaOut Ka = kai.read();
    const Rhs0 A = ai.read();
    FinIn O;
    rhs_kin_b(K, V, L, X, Ka, A, P, flags, O);
    fo.write(O);
  }
}

static void comb_final(hls::stream<FinIn> &fi, hls::stream<RicP> ri[3], hls::stream<DdaOut> &di, hls::stream<MatOut> &mi,
                       hls::stream<double> out[NW], hls::stream<double> &hout, int n, int flags) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const FinIn F = fi.read();
    RicP Rp[3];
#pragma HLS ARRAY_PARTITION variable = Rp complete dim = 0
    for (int s = 0; s < 3; s++) Rp[s] = ri[s].read();
    const DdaOut Dd = di.read();
    const MatOut Mo = mi.read();
    double r[NVMAX], ham;
    bool wrote[NVMAX];
    rhs_final(F, Rp, Dd, Mo, flags, r, wrote, ham);
    for (int w = 0; w < NW; w++) out[w].write(wrote[wslot(w)] ? r[wslot(w)] : 0.0);
    hout.write(ham);
  }
}

// FIFO depths (nodes). A stall pipeline advances only when its next inputs are there, so where paths of different
// latency meet, the shorter path's FIFO must hold every node the longer one has in flight, or the processes deadlock.
// Each depth below is (when the consumer starts a node − when this producer delivers it) / II, from the stages' HLS
// latencies (tools/fifodepth.py), rounded up with a margin. Into a stage on the longest path: 2.
#include "fifo_depths.h"

static void combine(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<Mat> &mtin, hls::stream<double> out[NW],
                    hls::stream<double> &hout, int n, int flags, Params P) {
#pragma HLS DATAFLOW
  hls::stream<InvIn> d_inv;
#pragma HLS STREAM variable = d_inv depth = FD_D_INV
  hls::stream<RadA> d_rada;
#pragma HLS STREAM variable = d_rada depth = FD_D_RAD
  hls::stream<RadB> d_radb;
#pragma HLS STREAM variable = d_radb depth = FD_D_RAD
  hls::stream<LapIn> d_lap;
#pragma HLS STREAM variable = d_lap depth = FD_D_LAP
  hls::stream<ChrIn> d_chr;
#pragma HLS STREAM variable = d_chr depth = FD_D_CHR
  hls::stream<RicD> d_ric[3];
#pragma HLS STREAM variable = d_ric depth = FD_D_RIC
  hls::stream<DdaIn> d_dda;
#pragma HLS STREAM variable = d_dda depth = FD_D_DDA
  hls::stream<MfIn> d_mf[3];
#pragma HLS STREAM variable = d_mf depth = FD_D_MF
  hls::stream<MacIn> d_mac;
#pragma HLS STREAM variable = d_mac depth = FD_D_MAC
  hls::stream<KaIn> d_ka;
#pragma HLS STREAM variable = d_ka depth = FD_D_KA
  hls::stream<KbIn> d_kb;
#pragma HLS STREAM variable = d_kb depth = FD_D_KB
  hls::stream<Inv> v_lap;
#pragma HLS STREAM variable = v_lap depth = FD_V_LAP
  hls::stream<Inv> v_chr;
#pragma HLS STREAM variable = v_chr depth = FD_V_CHR
  hls::stream<Inv> v_ric[3];
#pragma HLS STREAM variable = v_ric depth = FD_V_RIC
  hls::stream<Inv> v_dda;
#pragma HLS STREAM variable = v_dda depth = FD_V_DDA
  hls::stream<Inv> v_mf[3];
#pragma HLS STREAM variable = v_mf depth = FD_V_MF
  hls::stream<Inv> v_ka;
#pragma HLS STREAM variable = v_ka depth = FD_V_KA
  hls::stream<Inv> v_kb;
#pragma HLS STREAM variable = v_kb depth = FD_V_KB
  hls::stream<Rhs0> a_ka;
#pragma HLS STREAM variable = a_ka depth = FD_A_KA
  hls::stream<Rhs0> a_kb;
#pragma HLS STREAM variable = a_kb depth = FD_A_KB
  hls::stream<LapR> l_ric[3];
#pragma HLS STREAM variable = l_ric depth = FD_L_RIC
  hls::stream<Vec3> l_dda;
#pragma HLS STREAM variable = l_dda depth = FD_L_DDA
  hls::stream<LapK> l_kb;
#pragma HLS STREAM variable = l_kb depth = FD_L_KB
  hls::stream<ChrR> c_ric[3];
#pragma HLS STREAM variable = c_ric depth = FD_C_RIC
  hls::stream<ChrU> c_dda;
#pragma HLS STREAM variable = c_dda depth = FD_C_DDA
  hls::stream<ChrU> c_kb;
#pragma HLS STREAM variable = c_kb depth = FD_C_KB
  hls::stream<MfOut> m_mac[3];
#pragma HLS STREAM variable = m_mac depth = FD_M_MAC
  hls::stream<KaOut> k_kb;
#pragma HLS STREAM variable = k_kb depth = FD_K_KB
  hls::stream<RicP> r_fin[3];
#pragma HLS STREAM variable = r_fin depth = FD_R_FIN
  hls::stream<DdaOut> dd_fin;
#pragma HLS STREAM variable = dd_fin depth = FD_DD_FIN
  hls::stream<MatOut> mo_fin;
#pragma HLS STREAM variable = mo_fin depth = FD_MO_FIN
  hls::stream<FinIn> kb_fin;
#pragma HLS STREAM variable = kb_fin depth = FD_KB_FIN
  comb_dist(din, cin, d_inv, d_rada, d_radb, d_lap, d_chr, d_ric, d_dda, d_mf, d_mac, d_ka, d_kb, n);
  comb_inv(d_inv, v_lap, v_chr, v_ric, v_dda, v_mf, v_ka, v_kb, n, P);
  comb_rad(d_rada, d_radb, a_ka, a_kb, n, flags);
  comb_lap(d_lap, v_lap, l_ric, l_dda, l_kb, n);
  comb_chris(d_chr, v_chr, c_ric, c_dda, c_kb, n);
  comb_ric<0>(d_ric[0], v_ric[0], l_ric[0], c_ric[0], r_fin[0], n);
  comb_ric<1>(d_ric[1], v_ric[1], l_ric[1], c_ric[1], r_fin[1], n);
  comb_ric<2>(d_ric[2], v_ric[2], l_ric[2], c_ric[2], r_fin[2], n);
  comb_dda(d_dda, v_dda, l_dda, c_dda, dd_fin, n);
  comb_mf<0>(d_mf[0], v_mf[0], m_mac[0], n, flags);
#if BSSN_NPH > 1
  comb_mf<1>(d_mf[1], v_mf[1], m_mac[1], n, flags);
  comb_mf<2>(d_mf[2], v_mf[2], m_mac[2], n, flags);
#endif
  comb_macc(d_mac, m_mac, mtin, mo_fin, n, flags);
  comb_ka(d_ka, v_ka, a_ka, k_kb, n);
  comb_kb(d_kb, v_kb, l_kb, c_kb, k_kb, a_kb, kb_fin, n, flags, P);
  comb_final(kb_fin, r_fin, dd_fin, mo_fin, out, hout, n, flags);
}

// combine on two SLRs (Measurement 18): the same stages as combine, in two dataflow tops whose streams between them
// leave as ports. comb_s1 (SLR1) holds chris, ric ×3 and dda; comb_s0 (SLR0) the rest. Between them each stream goes
// through a channel (xing.v) whose every SLR-crossing wire runs from a register to a register, with credits for
// flow control, so that no stall pipeline's enable waits on a flag from the other SLR (Measurement 17: −1.38 ns when
// placed, every worst path a FIFO handshake across the SLR boundary). The channel holds the bypass depth (FD_*).
// In C, comb_s0 needs comb_s1's results in its input streams before it is called (tb_comb2.cpp).
static void comb_s1(hls::stream<ChrIn> &x_d_chr, hls::stream<RicD> x_d_ric[3], hls::stream<DdaIn> &x_d_dda,
                    hls::stream<Inv> &x_v_chr, hls::stream<Inv> x_v_ric[3], hls::stream<Inv> &x_v_dda,
                    hls::stream<LapR> x_l_ric[3], hls::stream<Vec3> &x_l_dda, hls::stream<ChrU> &x_c_kb,
                    hls::stream<RicP> x_r_fin[3], hls::stream<DdaOut> &x_dd_fin, int n) {
#pragma HLS DATAFLOW
  hls::stream<ChrR> c_ric[3];
#pragma HLS STREAM variable = c_ric depth = FD_C_RIC
  hls::stream<ChrU> c_dda;
#pragma HLS STREAM variable = c_dda depth = FD_C_DDA
  comb_chris(x_d_chr, x_v_chr, c_ric, c_dda, x_c_kb, n);
  comb_ric<0>(x_d_ric[0], x_v_ric[0], x_l_ric[0], c_ric[0], x_r_fin[0], n);
  comb_ric<1>(x_d_ric[1], x_v_ric[1], x_l_ric[1], c_ric[1], x_r_fin[1], n);
  comb_ric<2>(x_d_ric[2], x_v_ric[2], x_l_ric[2], c_ric[2], x_r_fin[2], n);
  comb_dda(x_d_dda, x_v_dda, x_l_dda, c_dda, x_dd_fin, n);
}
static void comb_s0(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<Mat> &mtin, hls::stream<ChrU> &x_c_kb,
                    hls::stream<RicP> x_r_fin[3], hls::stream<DdaOut> &x_dd_fin, hls::stream<double> out[NW],
                    hls::stream<double> &hout, hls::stream<ChrIn> &x_d_chr, hls::stream<RicD> x_d_ric[3],
                    hls::stream<DdaIn> &x_d_dda, hls::stream<Inv> &x_v_chr, hls::stream<Inv> x_v_ric[3],
                    hls::stream<Inv> &x_v_dda, hls::stream<LapR> x_l_ric[3], hls::stream<Vec3> &x_l_dda, int n, int flags,
                    Params P) {
#pragma HLS DATAFLOW
  hls::stream<InvIn> d_inv;
#pragma HLS STREAM variable = d_inv depth = FD_D_INV
  hls::stream<RadA> d_rada;
#pragma HLS STREAM variable = d_rada depth = FD_D_RAD
  hls::stream<RadB> d_radb;
#pragma HLS STREAM variable = d_radb depth = FD_D_RAD
  hls::stream<LapIn> d_lap;
#pragma HLS STREAM variable = d_lap depth = FD_D_LAP
  hls::stream<MfIn> d_mf[3];
#pragma HLS STREAM variable = d_mf depth = FD_D_MF
  hls::stream<MacIn> d_mac;
#pragma HLS STREAM variable = d_mac depth = FD_D_MAC
  hls::stream<KaIn> d_ka;
#pragma HLS STREAM variable = d_ka depth = FD_D_KA
  hls::stream<KbIn> d_kb;
#pragma HLS STREAM variable = d_kb depth = FD_D_KB
  hls::stream<Inv> v_lap;
#pragma HLS STREAM variable = v_lap depth = FD_V_LAP
  hls::stream<Inv> v_mf[3];
#pragma HLS STREAM variable = v_mf depth = FD_V_MF
  hls::stream<Inv> v_ka;
#pragma HLS STREAM variable = v_ka depth = FD_V_KA
  hls::stream<Inv> v_kb;
#pragma HLS STREAM variable = v_kb depth = FD_V_KB
  hls::stream<Rhs0> a_ka;
#pragma HLS STREAM variable = a_ka depth = FD_A_KA
  hls::stream<Rhs0> a_kb;
#pragma HLS STREAM variable = a_kb depth = FD_A_KB
  hls::stream<LapK> l_kb;
#pragma HLS STREAM variable = l_kb depth = FD_L_KB
  hls::stream<MfOut> m_mac[3];
#pragma HLS STREAM variable = m_mac depth = FD_M_MAC
  hls::stream<KaOut> k_kb;
#pragma HLS STREAM variable = k_kb depth = FD_K_KB
  hls::stream<MatOut> mo_fin;
#pragma HLS STREAM variable = mo_fin depth = FD_MO_FIN
  hls::stream<FinIn> kb_fin;
#pragma HLS STREAM variable = kb_fin depth = FD_KB_FIN
  comb_dist(din, cin, d_inv, d_rada, d_radb, d_lap, x_d_chr, x_d_ric, x_d_dda, d_mf, d_mac, d_ka, d_kb, n);
  comb_inv(d_inv, v_lap, x_v_chr, x_v_ric, x_v_dda, v_mf, v_ka, v_kb, n, P);
  comb_rad(d_rada, d_radb, a_ka, a_kb, n, flags);
  comb_lap(d_lap, v_lap, x_l_ric, x_l_dda, l_kb, n);
  comb_mf<0>(d_mf[0], v_mf[0], m_mac[0], n, flags);
#if BSSN_NPH > 1
  comb_mf<1>(d_mf[1], v_mf[1], m_mac[1], n, flags);
  comb_mf<2>(d_mf[2], v_mf[2], m_mac[2], n, flags);
#endif
  comb_macc(d_mac, m_mac, mtin, mo_fin, n, flags);
  comb_ka(d_ka, v_ka, a_ka, k_kb, n);
  comb_kb(d_kb, v_kb, l_kb, x_c_kb, k_kb, a_kb, kb_fin, n, flags, P);
  comb_final(kb_fin, x_r_fin, x_dd_fin, mo_fin, out, hout, n, flags);
}

// The windowed fields: index w, slot v, window (C: with cross differences, P: without, T: with cross and the β tap),
// unit kind. The fluid's slots 21–29 come after.
#define WFIELDS(M) M(0, 0, C, FULL) M(1, 1, C, FULL) M(2, 2, C, FULL) M(3, 3, C, FULL) M(4, 4, C, FULL) M(5, 5, C, FULL) \
  M(6, 6, C, FULL) M(7, 7, P, D1) M(8, 8, P, PLAIN) M(9, 9, P, PLAIN) M(10, 10, P, PLAIN) M(11, 11, P, PLAIN)              \
  M(12, 12, P, PLAIN) M(13, 13, P, PLAIN) M(14, 14, P, D1) M(15, 15, P, D1) M(16, 16, P, D1) M(17, 17, C, FULL)          \
  M(18, 18, T, FULL) M(19, 19, T, FULL) M(20, 20, T, FULL) M(21, 30, C, FULL) M(22, 31, P, PLAIN) WFIELDS_WIND(M)
#if BSSN_NPH > 1
#define WFIELDS_WIND(M) M(23, 32, C, FULL) M(24, 33, P, PLAIN) M(25, 34, C, FULL) M(26, 35, P, PLAIN)
#else
#define WFIELDS_WIND(M)   // the winding pair stays off the card: slots 32–35 are neither read nor written
#endif
#define HFIELDS(M) M(21) M(22) M(23) M(24) M(25) M(26) M(27) M(28) M(29)
#define REP36(M) M(0) M(1) M(2) M(3) M(4) M(5) M(6) M(7) M(8) M(9) M(10) M(11) M(12) M(13) M(14) M(15) M(16) M(17) \
  M(18) M(19) M(20) M(21) M(22) M(23) M(24) M(25) M(26) M(27) M(28) M(29) M(30) M(31) M(32) M(33) M(34) M(35)
#define UARG(v) const double *u##v,
#define KARG(v) double *k##v,
#define HLS_STR(x) #x
#define UPORT(w, v, W, K) _Pragma(HLS_STR(HLS INTERFACE m_axi port = u##v bundle = gu##v depth = 4096))
#define KPORT(v) _Pragma(HLS_STR(HLS INTERFACE m_axi port = k##v bundle = gk##v depth = 4096))
#define UREAD(w, v, W, K) read_field(u##v, in[w], N, v, nv);
#define WIN_C(w) window<true>(in[w], ln[w], n);
#define WIN_P(w) window<false>(in[w], ln[w], n);
#define WIN_T(w) window_tap(in[w], ln[w], btap[w - BET], n);
#define WIN(w, v, W, K) WIN_##W(w)
#define UNIT(w, v, W, K) unit<U_##K>(ln[w], nin[w], dv[w], n);
#define KWRITE(w, v, W, K) write_field(out[w], k##v, N, v, nv);
#define KZERO(v) write_zero(k##v, N, v, nv);

#ifndef RHS_NO_TOP   // a testbench that includes this file for its C model (tb_comb.cpp) leaves the top out
// u21 … u29 (the fluid's slots) are never read.
extern "C" void rhs_top(REP36(UARG) const w512 *gz, const w512 *mat, const double *map, REP36(KARG) double *hamo,
                        int n, int nv, int flags, double sigma, double sigmain, double eta, double chiFloor) {
  WFIELDS(UPORT)
  REP36(KPORT)
#pragma HLS INTERFACE m_axi port = gz bundle = gg depth = 4096
#pragma HLS INTERFACE m_axi port = mat bundle = gmat depth = 4096
#pragma HLS INTERFACE m_axi port = map bundle = gmap depth = 4096
#pragma HLS INTERFACE m_axi port = hamo bundle = gham depth = 4096
#pragma HLS DATAFLOW
  const int N = n * n * n;
  const Params P{sigma, sigmain, eta, chiFloor};
  hls::stream<double> in[NW], out[NW], btap[3], hout;
#pragma HLS STREAM variable = in depth = 64
#pragma HLS STREAM variable = out depth = 64
#pragma HLS STREAM variable = btap depth = 8
#pragma HLS STREAM variable = hout depth = 64
  hls::stream<Lines> ln[NW];
#pragma HLS STREAM variable = ln depth = 8
  hls::stream<NodeIn> nin[NW];
#pragma HLS STREAM variable = nin depth = 8
  hls::stream<Deriv> dv[NW];
#pragma HLS STREAM variable = dv depth = 8
  hls::stream<NodeC> cin;
#pragma HLS STREAM variable = cin depth = 128   // covers a unit's latency: combine reads it only with the units' output
  hls::stream<Gauge> gin;
  hls::stream<Mat> mtin;
#pragma HLS STREAM variable = gin depth = 8
#pragma HLS STREAM variable = mtin depth = 128
  WFIELDS(UREAD)
  read_gauge(gz, gin, N);
  read_mat(mat, mtin, N, flags);
  WFIELDS(WIN)
  node(btap, gin, map, nin, cin, n);
  WFIELDS(UNIT)
  combine(dv, cin, mtin, out, hout, n, flags, P);
  WFIELDS(KWRITE)
  HFIELDS(KZERO)
  write_ham(hout, hamo, N, flags);
}
#endif
