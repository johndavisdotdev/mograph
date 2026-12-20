// The solver's stencils (ref/MographSolver/src/Kernels/common.jl), in the same operation order: differences of
// neighbouring values first, weights after. Do not rewrite them as weighted sums (README §1).
//
// A "line" is the 7 values of one field along one axis about a node: l[3] is the node, l[3+m] is offset m.
// Constants are written as doubles in the same places Julia promotes its integers, so the operations, and with
// -ffp-contract=off the bits, are the same as the CPU solver's. The small-integer weights use fpx.h's exact multiplies
// (the same bits as `c * x`, with no multiplier): ×8, ×16 move the exponent; ×18, ×3, ×6, ×5, ×10 are one shift-add.
#pragma once
#include "fpx.h"

namespace fd {

static const double ONE12 = 1.0 / 12.0;   // Julia: one(T) / 12, folded
static const double ONE64 = 1.0 / 64.0;

// D1x: ((u[q-2s] - u[q+2s]) + 8(u[q+s] - u[q-s])) / 12
inline double D1(const double l[7]) { return ((l[1] - l[5]) + fpx::p2<3>(l[4] - l[2])) * ONE12; }
// The same on the 4 first differences about a node (m2, m1, p1, p2): the outer difference of a cross derivative.
inline double D1d(double m2, double m1, double p1, double p2) { return ((m2 - p2) + fpx::p2<3>(p1 - m1)) * ONE12; }
// D2x: (16((u[q-s] - c) + (u[q+s] - c)) - ((u[q-2s] - c) + (u[q+2s] - c))) / 12
inline double D2(const double l[7]) {
  const double c = l[3];
  return (fpx::p2<4>((l[2] - c) + (l[4] - c)) - ((l[1] - c) + (l[5] - c))) * ONE12;
}
// ADV, lopsided toward the shift. c − u[q−s] is exactly −(u[q−s] − c) in IEEE arithmetic, so choosing the operands by
// the sign of b and negating gives the bits of both of Julia's branches from one set of differences.
// Julia:  b ≥ 0: (18(u[q+s]−c) − 3(u[q−s]−c) − 6(u[q+2s]−c) + (u[q+3s]−c)) / 12
//         b < 0: (18(c−u[q−s]) − 3(c−u[q+s]) − 6(c−u[q−2s]) + (c−u[q−3s])) / 12
// One datapath for both: the operands are selected (a sign flip, no arithmetic), then combined once.
inline double ADV(const double l[7], double b) {
  const double c = l[3];
  const double e0 = l[0] - c, e1 = l[1] - c, e2 = l[2] - c, e4 = l[4] - c, e5 = l[5] - c, e6 = l[6] - c;
  const bool up = b >= 0;
  const double A = up ? e4 : -e2, B = up ? e2 : -e4, C = up ? e5 : -e1, D = up ? e6 : -e0;
  return (fpx::km<9, 1>(A) - fpx::km<3, 0>(B) - fpx::km<3, 1>(C) + D) * ONE12;   // 18A − 3B − 6C + D
}
// KO: the sixth difference as the fifth difference of the first differences.
inline double KO(const double l[7]) {
  const double a = l[1] - l[0], b = l[2] - l[1], c = l[3] - l[2];
  const double d = l[4] - l[3], e = l[5] - l[4], f = l[6] - l[5];
  return (f - a) + fpx::km<5, 0>(b - e) + fpx::km<5, 1>(d - c);   // (f − a) + 5(b − e) + 10(d − c)
}

}  // namespace fd
