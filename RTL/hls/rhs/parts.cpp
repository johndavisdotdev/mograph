// Each process of the streamed RHS (rhs_top.cpp) as its own top, for separate, quick syntheses: resources, II and
// clock per module. The full design instantiates these: 14 + 4 + 9 units, 27 windows, one node and one combine.
#include "rhs_top.cpp"

#define AXIS(p) _Pragma(HLS_STR(HLS INTERFACE axis port = p))
extern "C" {
void part_unit_full(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  AXIS(l) AXIS(nd) AXIS(d)
  unit<U_FULL>(l, nd, d, n);
}
void part_unit_d1(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  AXIS(l) AXIS(nd) AXIS(d)
  unit<U_D1>(l, nd, d, n);
}
void part_unit_plain(hls::stream<Lines> &l, hls::stream<NodeIn> &nd, hls::stream<Deriv> &d, int n) {
  AXIS(l) AXIS(nd) AXIS(d)
  unit<U_PLAIN>(l, nd, d, n);
}
void part_window_c(hls::stream<double> &in, hls::stream<Lines> &out, int n) {
  AXIS(in) AXIS(out)
  window<true>(in, out, n);
}
void part_window_p(hls::stream<double> &in, hls::stream<Lines> &out, int n) {
  AXIS(in) AXIS(out)
  window<false>(in, out, n);
}
void part_node(hls::stream<double> btap[3], hls::stream<Gauge> &gin, const double *map, hls::stream<NodeIn> nout[NW],
               hls::stream<NodeC> &cout, int n) {
  AXIS(btap) AXIS(gin) AXIS(nout) AXIS(cout)
#pragma HLS INTERFACE m_axi port = map bundle = gmap depth = 4096
  node(btap, gin, map, nout, cout, n);
}
void part_combine(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<Mat> &mtin, hls::stream<double> out[NW],
                  hls::stream<double> &hout, int n, int flags, double sigma, double sigmain, double eta, double chiFloor) {
  AXIS(din) AXIS(cin) AXIS(mtin) AXIS(out) AXIS(hout)
  const Params P{sigma, sigmain, eta, chiFloor};
  combine(din, cin, mtin, out, hout, n, flags, P);
}
// combine with its AXIS ports without register slices (register_mode = off), as inside rhs_top where FIFOs feed it and
// FIFOs take its results: with the default slices, every input bit hangs on the first stage's read enable, a path the
// full design does not have (Measurement 14, -0.82 ns). Ports are unconstrained out of context.
#define AXISN(p) _Pragma(HLS_STR(HLS INTERFACE axis port = p register_mode = off))
// (for place and route: Measurements 16, 17)
void part_combine_f(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<Mat> &mtin,
                    hls::stream<double> out[NW], hls::stream<double> &hout, int n, int flags, double sigma,
                    double sigmain, double eta, double chiFloor) {
  AXISN(din) AXISN(cin) AXISN(mtin) AXISN(out) AXISN(hout)
  const Params P{sigma, sigmain, eta, chiFloor};
  combine(din, cin, mtin, out, hout, n, flags, P);
}
// combine's two halves (Measurement 18), every stream port without a register slice: xing.v's channels and the
// units' FIFOs meet them with registered signals. Each top is itself a dataflow region (one process, the half), so its
// ports go straight to the stages: a top with a state machine around the call gates every port's handshake with its
// state register, which then reaches every stage's stall enable (fanout 12,317, −0.527 ns after synthesis). Params
// comes whole for the same reason: a statement building it would not be a process.
void part_comb_s0(hls::stream<Deriv> din[NW], hls::stream<NodeC> &cin, hls::stream<Mat> &mtin, hls::stream<ChrU> &x_c_kb,
                  hls::stream<RicP> x_r_fin[3], hls::stream<DdaOut> &x_dd_fin, hls::stream<double> out[NW],
                  hls::stream<double> &hout, hls::stream<ChrIn> &x_d_chr, hls::stream<RicD> x_d_ric[3],
                  hls::stream<DdaIn> &x_d_dda, hls::stream<Inv> &x_v_chr, hls::stream<Inv> x_v_ric[3], hls::stream<Inv> &x_v_dda,
                  hls::stream<LapR> x_l_ric[3], hls::stream<Vec3> &x_l_dda, int n, int flags, Params P) {
  AXISN(din) AXISN(cin) AXISN(mtin) AXISN(x_c_kb) AXISN(x_r_fin) AXISN(x_dd_fin) AXISN(out) AXISN(hout)
  AXISN(x_d_chr) AXISN(x_d_ric) AXISN(x_d_dda) AXISN(x_v_chr) AXISN(x_v_ric) AXISN(x_v_dda) AXISN(x_l_ric) AXISN(x_l_dda)
#pragma HLS DATAFLOW
  comb_s0(din, cin, mtin, x_c_kb, x_r_fin, x_dd_fin, out, hout, x_d_chr, x_d_ric, x_d_dda, x_v_chr, x_v_ric, x_v_dda, x_l_ric,
          x_l_dda, n, flags, P);
}
void part_comb_s1(hls::stream<ChrIn> &x_d_chr, hls::stream<RicD> x_d_ric[3], hls::stream<DdaIn> &x_d_dda,
                  hls::stream<Inv> &x_v_chr, hls::stream<Inv> x_v_ric[3], hls::stream<Inv> &x_v_dda, hls::stream<LapR> x_l_ric[3],
                  hls::stream<Vec3> &x_l_dda, hls::stream<ChrU> &x_c_kb, hls::stream<RicP> x_r_fin[3],
                  hls::stream<DdaOut> &x_dd_fin, int n) {
  AXISN(x_d_chr) AXISN(x_d_ric) AXISN(x_d_dda) AXISN(x_v_chr) AXISN(x_v_ric) AXISN(x_v_dda) AXISN(x_l_ric) AXISN(x_l_dda)
  AXISN(x_c_kb) AXISN(x_r_fin) AXISN(x_dd_fin)
#pragma HLS DATAFLOW
  comb_s1(x_d_chr, x_d_ric, x_d_dda, x_v_chr, x_v_ric, x_v_dda, x_l_ric, x_l_dda, x_c_kb, x_r_fin, x_dd_fin, n);
}
}
