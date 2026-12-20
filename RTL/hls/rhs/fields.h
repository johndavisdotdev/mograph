// The solver's state layout and flags (ref/.../Kernels/common.jl), as C++ constants.
#pragma once

namespace bssn {

// variables (0-based slots in u[v*N + p])
enum : int {
  CHI = 0, GT = 1, KK = 7, AT = 8, GAM = 14, ALP = 17, BET = 18, NBV = 21,
  HD = 21, HS = 22, HT = 25, HX = 26,
  PH = 30, PP = 31, PH1 = 32, PP1 = 33, PH2 = 34, PP2 = 35,
  NVMAX = 36
};
// the phantom field's component c (0: the throat's; 1, 2: the winding pair): its φ slot (Π is the next)
inline int phslot(int c) { return c == 0 ? PH : PH1 + 2 * (c - 1); }

// flags (run time on the card; compile time in Julia)
enum : int {
  F_HAM = 1, F_FROZEN_SHIFT = 2, F_NO_LAPSE_DISS = 4, F_BOX = 8, F_PHANTOM = 32, F_WINDING = 64, F_ORDINARY = 64,
  F_HYDRO = 128, F_DIRECT_CROSS = 256
};

// crossslot: χ, γ̃ (6), α, β (3), φ, φ₁, φ₂ → slots 0–13; −1: no cross derivatives
inline int crossslot(int v) {
  if (v == CHI) return 0;
  if (v < KK) return v;
  if (v == ALP) return 7;
  if (v >= BET && v < BET + 3) return v - 10;
  if (v == PH) return 11;
  if (v == PH1) return 12;
  if (v == PH2) return 13;
  return -1;
}
inline double farvalue(int v) { return (v == CHI || v == GT || v == GT + 3 || v == GT + 5 || v == ALP) ? 1.0 : 0.0; }

static const int SYM[3][3] = {{0, 1, 2}, {1, 3, 4}, {2, 4, 5}};
static const int PA[6] = {0, 0, 0, 1, 1, 2};
static const int PB[6] = {0, 1, 2, 1, 2, 2};
inline bool diagpair(int pq) { return pq == 0 || pq == 3 || pq == 5; }   // WQ = 1 on the diagonal, 2 off it

static const int MOUTH_ROW = 14;
static const int RAMP_HEAD = 32;   // C index of the template count: Julia's ramps[RAMP_HEAD+1]
static const int HOLE_AT = 28;     // C index of a lone hole's centre: Julia's ramps[HOLE_AT=29]

}  // namespace bssn
