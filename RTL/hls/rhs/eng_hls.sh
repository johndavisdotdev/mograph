#!/bin/bash
# HLS of one engine block for the 350 MHz build: eng_hls.sh <top>...  (engine.cpp's tops, or part_comb_s0/part_comb_s1
# from parts.cpp), in the card's configuration (-DBSSN_NPH=1), II = 4, scheduled at 2.222 ns with 9-stage adders as
# Measurement 18's combine. Result: hls_out/<top>_n1; the large work files go, the Verilog and reports stay.
cd "$(dirname "$0")"
source ~/AMD/2026.1/Vitis/settings64.sh >/dev/null 2>&1
for TOP in "$@"; do
  case $TOP in part_*) SRC=parts.cpp ;; *) SRC=engine.cpp ;; esac
  # the blocks without a control interface (ap_ctrl_none, n a plain input): the vivado flow, since the vitis flow
  # puts every scalar behind AXI4-Lite (RTGEN 206-500: 's_axilite & ap_none')
  case $TOP in eng_win_*|eng_unit_*|eng_node) FLOW=vivado ;; *) FLOW=vitis ;; esac
  tag=${TOP}_n1
  cat > $tag.cfg <<CFG
part=xcv80-lsva4737-2MHP-e-S
[hls]
flow_target=$FLOW
syn.file=$SRC
syn.file_cflags=$SRC,-DRHS_II=4 -DBSSN_NPH=1
syn.top=$TOP
clock=2.222ns
syn.compile.pipeline_style=flp
syn.op=op:dadd impl:fabric latency:9
syn.op=op:dsub impl:fabric latency:9
CFG
  s=$(date +%s); echo "$TOP: start $(date +%T)"
  v++ -c --mode hls --config $tag.cfg --work_dir hls_out/$tag > hls_out_$tag.log 2>&1; rc=$?
  echo "$TOP: exit $rc after $(( $(date +%s) - s )) s; $(grep -m1 'Estimated Fmax' hls_out_$tag.log | sed 's/.*Fmax/Fmax/')"
  find hls_out/$tag -name '*.adb' -o -name '*.bc' -o -name '*.o' 2>/dev/null | xargs rm -f
done
