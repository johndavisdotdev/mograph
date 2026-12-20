// combine's FIFO depths, in nodes (rhs_top.cpp explains the rule), by tools/fifodepth.py from
// reports/parts/part_combine_f_ii4_2.222ns_add9 at II=4, 12 cycles in each channel between the halves.
// Stage: latency, start, delivery (cycles from dist's start):
//   dist      3     0     3
//   inv     118     3   121
//   rad      85     3    88
//   lap      65   121   186
//   chris   136   133   269
//   ric     134   269   403
//   dda     138   269   407
//   mf      141   121   262
//   macc     77   262   339
//   ka      104   121   225
//   kb      113   281   394
//   final   149   419   568
#pragma once
#define FD_D_INV 2
#define FD_D_RAD 2
#define FD_D_LAP 42
#define FD_D_CHR 42
#define FD_D_RIC 84
#define FD_D_DDA 84
#define FD_D_MF 42
#define FD_D_MAC 86
#define FD_D_KA 42
#define FD_D_KB 92
#define FD_V_LAP 2
#define FD_V_CHR 2
#define FD_V_RIC 47
#define FD_V_DDA 47
#define FD_V_MF 2
#define FD_V_KA 2
#define FD_V_KB 54
#define FD_A_KA 16
#define FD_A_KB 66
#define FD_L_RIC 27
#define FD_L_DDA 27
#define FD_L_KB 34
#define FD_C_RIC 2
#define FD_C_DDA 2
#define FD_C_KB 2
#define FD_M_MAC 2
#define FD_K_KB 22
#define FD_R_FIN 6
#define FD_DD_FIN 2
#define FD_MO_FIN 29
#define FD_KB_FIN 13
