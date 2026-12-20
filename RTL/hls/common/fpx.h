// Exact, cheap multiplies of a double by the solver's small constants, for the card's datapath.
//
// IEEE multiplication returns the exact product rounded once (to nearest, ties to even). For the constants the
// right-hand side multiplies by most, the exact product needs no multiplier:
//   p2<B>(x)    x · 2^B: the exponent moves, the mantissa does not (×8, ×16, ×2, ÷2, ÷4 …)          ~50 LUT, 0 DSP
//   km<K,B>(x)  x · K · 2^B, K ∈ {3, 5, 9} = 2^a + 1: one shift-add of the mantissa, then one rounding
//               (×3, ×6, ×1.5, ×0.75, ×5, ×10, ×18)                                                  ~190 LUT, 0 DSP
// So the bits are those of `c * x` for every normal input and normal result: the C simulation stays bit-identical
// to the CPU. Subnormal inputs flush to zero (signed), and so does any exact product below 2^-1022, before rounding,
// as the HLS floating-point cores flush subnormals in hardware;
// infinities and NaNs pass as IEEE has them (a NaN comes back quiet).
#pragma once
#include <cstdint>

namespace fpx {

inline uint64_t bits(double d) { union { double d; uint64_t u; } c; c.d = d; return c.u; }
inline double dbl(uint64_t u) { union { double d; uint64_t u; } c; c.u = u; return c.d; }
static const uint64_t SIGN = 0x8000000000000000ull, FRAC = 0x000FFFFFFFFFFFFFull, INF = 0x7FF0000000000000ull,
                      QUIET = 0x0008000000000000ull;

// x · 2^B
template <int B> inline double p2(double x) {
  const uint64_t u = bits(x), s = u & SIGN, f = u & FRAC;
  const int e = (int)((u >> 52) & 0x7FF);
  if (e == 0x7FF) return dbl(f ? (u | QUIET) : u);   // ∞ stays, NaN comes back quiet
  if (e == 0) return dbl(s);                         // ±0, and subnormals flushed
  const int et = e + B;
  if (et >= 0x7FF) return dbl(s | INF);
  if (et <= 0) return dbl(s);                        // the result would be subnormal: flushed
  return dbl(s | ((uint64_t)et << 52) | f);
}

// x · K · 2^B with K = 2^A + 1
template <int K, int B> inline double km(double x) {
  static_assert(K == 3 || K == 5 || K == 9, "km: K must be 3, 5 or 9");
  constexpr int A = K == 3 ? 1 : K == 5 ? 2 : 3;
  const uint64_t u = bits(x), s = u & SIGN, f = u & FRAC;
  const int e = (int)((u >> 52) & 0x7FF);
  if (e == 0x7FF) return dbl(f ? (u | QUIET) : u);
  if (e == 0) return dbl(s);
  const uint64_t M = f | (1ull << 52);               // 53 bits
  const uint64_t P = M + (M << A);                   // the exact mantissa product, in [2^52·K, 2^53·K)
  const int sh = A + (int)((P >> (53 + A)) & 1);     // its top bit is 52+A or 53+A: drop sh bits
  uint64_t m = P >> sh;                              // 53 bits
  const uint64_t rem = P & ((1ull << sh) - 1), half = 1ull << (sh - 1);
  if (e + B + sh <= 0) return dbl(s);                // the exact product is below 2^-1022: flushed
  m += (rem > half || (rem == half && (m & 1))) ? 1 : 0;   // round to nearest, ties to even (may give 2^53)
  const int ef = e + B + sh - 1 + (int)(m >> 52);    // the biased exponent field of the result
  if (ef >= 0x7FF) return dbl(s | INF);
  return dbl(s | ((uint64_t)ef << 52) | (m & FRAC));   // m = 2^53 leaves FRAC bits 0
}

}  // namespace fpx
