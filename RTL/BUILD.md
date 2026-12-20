# bssn: the V80 χ-BSSN RHS engine + shell (350 MHz build), sources only

Taken from fastdbl at commit `8f6bbe6` (2026-12-20). There are no build outputs here: no HLS output, no netlists, no
checkpoints. Everything below regenerates them.

## Requirements
- AMD Vivado and Vitis 2026.1, with the Alveo V80 board files (the project uses `board_part *:v80:*`).
- The scripts source `~/AMD/2026.1/{Vitis,Vivado}/settings64.sh`. Edit `hls/rhs/eng_hls.sh` and `hls/rhs/eng_ooc.sh`
  if your install is elsewhere.
- Memory:
  - HLS: about 2–10 GB per block.
  - Out-of-context synthesis: up to about 15 GB per block (part_comb_s0/s1).
  - The full build: about 50 GB of RAM plus swap for placement and routing (peak over 54 GB on a 61 GB machine).
- Time: HLS about 1–2 h in all; out-of-context synthesis about 2 h; the full build 5–7 h at 4 threads.
- `tools/run.sh` runs a command in a systemd scope with a memory cap (`MEM=<n>G CPUS=<n> [SWAP=<n>G] tools/run.sh <log>
  <cmd>`). Using it is optional.

## Steps

```bash
B="eng_rd eng_wr eng_node eng_win_c eng_win_p eng_win_t eng_unit_full eng_unit_d1 eng_unit_plain part_comb_s0 part_comb_s1"
# 1. HLS of the 11 block kinds (II = 4, 2.222 ns schedule) -> hls/rhs/hls_out/<top>_n1
hls/rhs/eng_hls.sh $B
# 2. (optional) regenerate the engine top and floorplan from the HLS ports; the committed files are this result
python3 tools/gen_engine.py hls/rhs/hls_out hls/rhs/fifo_depths.h hls/rhs/rtl/eng_top.v hls/rhs/floorplan_eng.tcl
# 3. out-of-context synthesis at 2.857 ns (350 MHz) -> hls/rhs/build/eng_dcp/<top>.dcp
hls/rhs/eng_ooc.sh $B
# 4. block design check (minutes), then the full build (synthesis, implementation, device image, xsa)
vivado -mode batch -source hw/v80/project_eng.tcl -tclargs bd
vivado -mode batch -source hw/v80/project_eng.tcl -tclargs build 4
#    env COMB_MHZ (default 350) sets the engine clock; BUILD_DIRECTIVE (default Explore)
#    results: hw/v80/build/eng_build/ (timing_routed.rpt, project/v80_base.xsa, the PDI in project/v80_base.runs/impl_1)
# 5. if the build is interrupted after opt_design: restart from placement
vivado -mode batch -source hw/v80/resume_eng.tcl -tclargs place_design
```

## Checks (optional)
- `hls/rhs/tb_engine.cpp`: C test of the engine blocks against the CPU solver's vectors. The vectors are **not**
  included. Build it with
  `g++ -O2 -std=c++17 -ffp-contract=off -DBSSN_NPH=1 -I <Vitis>/include hls/rhs/tb_engine.cpp`.
- `tools/gen_tb_eng.py`: whole-engine RTL simulation in xsim. Its inputs are a `tb_engine --dump` of a vector set.

## Contents
- `hls/rhs/`: engine.cpp (the engine's block tops), parts.cpp (the combine halves), rhs_top.cpp, bssn.h, fields.h,
  gauge.h, fifo_depths.h; the HLS and OOC scripts; rtl/eng_top.v (generated), rtl/eng_lib.v, rtl/xing.v (credit
  channels); floorplan_eng.tcl (generated).
- `hls/common/`: fpx.h, stencil.h.
- `hw/v80/`: project_eng.tcl, add_eng.tcl (clock, control ports, 9 HBM NoC ports), gen_top.py, and the synthesis and
  implementation hooks.
- `platform/v80_base/`: the base shell design (CIPS/QDMA, NoC, HBM, DDR4, SMBus IP, constraints).
- `tools/`: gen_engine.py, gen_tb_eng.py, run.sh.
- `docs/ENGINE_HOST.md`: the HBM layout, the registers, and how a host uses the engine.
