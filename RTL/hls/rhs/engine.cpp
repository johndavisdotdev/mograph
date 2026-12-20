// The right-hand-side engine as separate blocks, for the 350 MHz full-chip build (2026-12-20, John: "streamline the
// design so that a high clock speed attempt can be performed; pipeline anything that is pipelineable").
//
// rhs_top.cpp builds the whole RHS as one HLS dataflow region: one start/done handshake spans every process, and its
// FIFOs are HLS's, unregistered on both sides. Here each process is its own HLS top, and the Verilog top
// (tools/gen_engine.py) joins them through registered, credit-based channels (rtl/xing.v), so that no wire between
// two blocks is combinational and no control signal spans the chip:
//
//   eng_rd ──► 23 × window ──► 23 × unit ──► comb_s0 ◄──► comb_s1      (comb_s0, comb_s1: parts.cpp, Measurement 18)
//     │          (β: tap) ──► eng_node ─┘ (NodeIn to every unit, NodeC to comb_s0)        │
//     └── gauge, map ─────────► eng_node                                                eng_wr ◄─ out, ham
//     └── the fluid's sources ─────────────────────────────────► comb_s0
//
// - eng_rd and eng_wr are the engine's only AXI masters: the node-major layout puts a node's 23 fields in three 512-bit
//   words (fields 0–7, 8–15, 16–22), each in its own region and on its own master (one HBM pseudo-channel each), the
//   gauge terms in three words, the fluid's sources in two; the map (3n entries, 2 a word) precedes the gauge words on
//   their master. Results: three words a node (fields 0–7, 8–15, 16–22 and ham).
// - The windows, units and eng_node have no control interface (ap_ctrl_none): each restarts by itself and takes n at
//   each start. n is 0 out of reset (every loop empty) and is set while the engine is idle (gen_engine.py's register).
// - Every stream port is without a register slice (register_mode = off): the channels' ends are registers.
// Bits: the same functions as rhs_top in the same order; tb_engine.cpp checks the outputs against the CPU vectors.
#include "rhs_top.cpp"

#define AXISN(p) _Pragma(HLS_STR(HLS INTERFACE axis port = p register_mode = off))
#define NOCTRL _Pragma(HLS_STR(HLS INTERFACE ap_ctrl_none port = return)) _Pragma(HLS_STR(HLS INTERFACE ap_none port = n))

struct MapE { double X, iJ, c2; };
static const int NWA = 8, NWC = NW - 16;   // fields in words A and B (8 each) and C (NW − 16, with ham after them)
static int wslot_e(int w) { return w < NBV ? w : PH + (w - NBV); }

// node as in rhs_top, with the map from a stream instead of its own AXI master
// The node in two parts. node_s (the geometry: rr, x/rr, the map's terms, σ/64) needs only the map and the gauge, which
// eng_rd delivers long before the windows' first lines (3n² + 3n + 3 nodes of lag), so it runs ahead and waits, its
// pipeline full, on its FIFO to node_b. node_b adds β, the only term from the windows' taps, and is a few cycles deep.
// (One node process did all of it after reading β: its first NodeIn came more than 32 nodes after the first tap, and
// each window can run only 32 lines ahead of its unit, which waits for that NodeIn: a deadlock in RTL simulation,
// 2026-12-20, that C simulation's unbounded streams do not show.) node_b writes 3 copies of NodeIn and fan_nd copies
// each to 7-8 units, so no pipeline waits on 23 readies (eng_node: +0.002 → +0.477 ns at 2.857 ns).
static void node_s(hls::stream<Gauge> &gin, hls::stream<MapE> &min, hls::stream<NodeIn> &ndp, hls::stream<NodeC> &cout,
                   int n) {
  double Xa[3][NMAX], iJa[3][NMAX], c2a[3][NMAX];
#pragma HLS ARRAY_PARTITION variable = Xa dim = 1 complete
#pragma HLS ARRAY_PARTITION variable = iJa dim = 1 complete
#pragma HLS ARRAY_PARTITION variable = c2a dim = 1 complete
  for (int a = 0; a < 3; a++)
    for (int i = 0; i < n; i++) {
#pragma HLS PIPELINE II = 1
      const MapE e = min.read();
      Xa[a][i] = e.X; iJa[a][i] = e.iJ; c2a[a][i] = e.c2;
    }
  const int N = n * n * n;
  int oi = 0, oj = 0, ok = 0;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = RHS_II style = RHS_PSTYLE
    const double beta[3] = {0.0, 0.0, 0.0};
    NodeC C;
    C.G = gin.read();
    const int I[3] = {oi, oj, ok};
    const double X[3] = {Xa[0][oi], Xa[1][oj], Xa[2][ok]};
    const double iJ[3] = {iJa[0][oi], iJa[1][oj], iJa[2][ok]}, c2[3] = {c2a[0][oi], c2a[1][oj], c2a[2][ok]};
    NodeIn Nd;
    make_node(X, I, iJ, c2, beta, C.G.sigma, Nd, C.rr);
    for (int a = 0; a < 3; a++) C.I[a] = I[a];
    ndp.write(Nd);
    cout.write(C);
    if (++oi == n) { oi = 0; if (++oj == n) { oj = 0; ++ok; } }
  }
}
static void node_b(hls::stream<double> btap[3], hls::stream<NodeIn> &ndp, hls::stream<NodeIn> nd[3], int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 1
    NodeIn Nd = ndp.read();
    for (int a = 0; a < 3; a++) Nd.beta[a] = btap[a].read();
    for (int k = 0; k < 3; k++) nd[k].write(Nd);
  }
}
// ---- eng_rd's processes ----
template <int W0, int CNT>
static void rd_fields(const w512 *f, hls::stream<double> in[NW], int N, int nv) {
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 1
    const w512 x = f[p];
    for (int c = 0; c < CNT; c++) in[W0 + c].write(wslot_e(W0 + c) < nv ? lane(x, c) : 0.0);
  }
}
// The gauge, 19 doubles a node, in two regions on two HBM channels: one channel and one NoC port carry at most
// 16 GB/s, and three words a node at 350 MHz and II = 4 are 16.8 GB/s (NoC compiler, 2026-12-20). gz: the map, then
// words 0-1 of each node (q[0..15]); gh: word 2 (q[16..23]).
static void rd_gauge(const w512 *g, const w512 *h, hls::stream<Gauge> &s, hls::stream<MapE> &ms, int n, int N) {
  for (int e = 0; e < 3 * n; e++) {   // the map: entry e (axis e / n, index e % n), 2 a word, 4 doubles each
#pragma HLS PIPELINE II = 1
    const w512 x = g[e >> 1];
    const int o = (e & 1) * 4;
    MapE m;
    m.X = lane(x, o); m.iJ = lane(x, o + 1); m.c2 = lane(x, o + 2);
    ms.write(m);
  }
  const int base = (3 * n + 1) >> 1;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 2
    const w512 w0 = g[base + 2 * p], w1 = g[base + 2 * p + 1], w2 = h[p];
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
static void rd_mat(const w512 *m, hls::stream<Mat> &s, int N, int flags) {
  const bool on = (flags & F_HYDRO) != 0;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 2
    w512 w0 = 0, w1 = 0;
    if (on) { w0 = m[2 * p]; w1 = m[2 * p + 1]; }
    Mat M;
    for (int f = 0; f < 10; f++) M.m[f] = f < 8 ? lane(w0, f) : lane(w1, f - 8);
    s.write(M);
  }
}

template <int W0, int CNT>
static void fan_nd(hls::stream<NodeIn> &s, hls::stream<NodeIn> nout[NW], int n) {
  const int N = n * n * n;
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 1
    const NodeIn x = s.read();
    for (int c = 0; c < CNT; c++) nout[W0 + c].write(x);
  }
}

// ---- eng_wr's processes ----
static ap_uint<64> d2b(double d) { union { double d; unsigned long long u; } c; c.d = d; return c.u; }
template <int W0, int CNT>
static void wr_fields(hls::stream<double> out[NW], w512 *k, int N) {
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 1
    w512 x = 0;
    for (int c = 0; c < CNT; c++) x.range(64 * c + 63, 64 * c) = d2b(out[W0 + c].read());
    k[p] = x;
  }
}
static void wr_fields_h(hls::stream<double> out[NW], hls::stream<double> &hout, w512 *k, int N) {   // word C and ham
  for (int p = 0; p < N; p++) {
#pragma HLS PIPELINE II = 1
    w512 x = 0;
    for (int c = 0; c < NWC; c++) x.range(64 * c + 63, 64 * c) = d2b(out[2 * NWA + c].read());
    x.range(64 * 7 + 63, 64 * 7) = d2b(hout.read());
    k[p] = x;
  }
}

extern "C" {
// The engine's input: n³ nodes of a box from the three field regions, the gauge region (the map first) and, with
// F_HYDRO, the fluid's sources. Fields with slot ≥ nv read as 0, as rhs_top's read_field.
void eng_rd(const w512 *fa, const w512 *fb, const w512 *fc, const w512 *gz, const w512 *gh, const w512 *mat,
            hls::stream<double> in[NW],
            hls::stream<Gauge> &gin, hls::stream<MapE> &min, hls::stream<Mat> &mtin, int n, int nv, int flags) {
#pragma HLS INTERFACE m_axi port = fa bundle = ga offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE m_axi port = fb bundle = gb offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE m_axi port = fc bundle = gc offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE m_axi port = gz bundle = gg offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE m_axi port = gh bundle = gh offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE m_axi port = mat bundle = gm offset = slave depth = 4096 max_read_burst_length = 64 num_read_outstanding = 16
#pragma HLS INTERFACE s_axilite port = n
#pragma HLS INTERFACE s_axilite port = nv
#pragma HLS INTERFACE s_axilite port = flags
#pragma HLS INTERFACE s_axilite port = return
  AXISN(in) AXISN(gin) AXISN(min) AXISN(mtin)
#pragma HLS DATAFLOW
  const int N = n * n * n;
  rd_fields<0, NWA>(fa, in, N, nv);
  rd_fields<NWA, NWA>(fb, in, N, nv);
  rd_fields<2 * NWA, NWC>(fc, in, N, nv);
  rd_gauge(gz, gh, gin, min, n, N);
  rd_mat(mat, mtin, N, flags);
}

// The engine's output: three words a node, fields 0–7, 8–15, and 16–22 with ham in lane 7.
void eng_wr(hls::stream<double> out[NW], hls::stream<double> &hout, w512 *ka, w512 *kb, w512 *kc, int n) {
#pragma HLS INTERFACE m_axi port = ka bundle = ka offset = slave depth = 4096 max_write_burst_length = 64 num_write_outstanding = 16
#pragma HLS INTERFACE m_axi port = kb bundle = kb offset = slave depth = 4096 max_write_burst_length = 64 num_write_outstanding = 16
#pragma HLS INTERFACE m_axi port = kc bundle = kc offset = slave depth = 4096 max_write_burst_length = 64 num_write_outstanding = 16
#pragma HLS INTERFACE s_axilite port = n
#pragma HLS INTERFACE s_axilite port = return
  AXISN(out) AXISN(hout)
#pragma HLS DATAFLOW
  const int N = n * n * n;
  wr_fields<0, NWA>(out, ka, N);
  wr_fields<NWA, NWA>(out, kb, N);
  wr_fields_h(out, hout, kc, N);
}

void eng_win_c(hls::stream<double> &in, hls::stream<Lines> &out, int n) {
  NOCTRL AXISN(in) AXISN(out)
  window<true>(in, out, n);
}
void eng_win_p(hls::stream<double> &in, hls::stream<Lines> &out, int n) {
  NOCTRL AXISN(in) AXISN(out)
  window<false>(in, out, n);
}
void eng_win_t(hls::stream<double> &in, hls::stream<Lines> &out, hls::stream<double> &tap, int n) {
  NOCTRL AXISN(in) AXISN(out) AXISN(tap)
  window_tap(in, out, tap, n);
}
void eng_unit_full(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  NOCTRL AXISN(l) AXISN(nd) AXISN(d)
  unit<U_FULL>(l, nd, d, n);
}
void eng_unit_d1(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  NOCTRL AXISN(l) AXISN(nd) AXISN(d)
  unit<U_D1>(l, nd, d, n);
}
void eng_unit_plain(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  NOCTRL AXISN(l) AXISN(nd) AXISN(d)
  unit<U_PLAIN>(l, nd, d, n);
}
void eng_node(hls::stream<double> btap[3], hls::stream<Gauge> &gin, hls::stream<MapE> &min, hls::stream<NodeIn> nout[NW],
              hls::stream<NodeC> &cout, int n) {
  NOCTRL AXISN(btap) AXISN(gin) AXISN(min) AXISN(nout) AXISN(cout)
#pragma HLS DATAFLOW
  hls::stream<NodeIn> ndp, nd[3];
#pragma HLS STREAM variable = ndp depth = 4
#pragma HLS STREAM variable = nd depth = 4
  node_s(gin, min, ndp, cout, n);
  node_b(btap, ndp, nd, n);
  fan_nd<0, 8>(nd[0], nout, n);
  fan_nd<8, 8>(nd[1], nout, n);
  fan_nd<16, NW - 16>(nd[2], nout, n);
}
}
