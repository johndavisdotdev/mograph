#!/bin/bash
# eng_ooc.sh <top>...: Vivado out-of-context synthesis of engine blocks (hls_out/<top>_n1) at 2.857 ns (350 MHz),
# keeping the checkpoint: build/eng_dcp/<top>.dcp, reports in reports/parts/<top>_n1_viv350.
cd "$(dirname "$0")"
source ~/AMD/2026.1/Vivado/settings64.sh >/dev/null 2>&1
for TOP in "$@"; do
  out=$PWD/../../reports/parts/${TOP}_n1_viv350; mkdir -p $out build/eng_dcp
  s=$(date +%s); echo "$TOP: start $(date +%T)"
  ( cd hls_out/${TOP}_n1 && vivado -mode batch -nojournal -log vivado_ooc.log -source ../../eng_ooc.tcl \
      -tclargs hls/syn/verilog $TOP 2.857 $out > /dev/null 2>&1 ); rc=$?
  mv -f $out/$TOP.dcp build/eng_dcp/ 2>/dev/null
  echo "$TOP: exit $rc after $(( $(date +%s) - s )) s; $(grep -E 'peak =' hls_out/${TOP}_n1/vivado_ooc.log | tail -1 | sed 's/.*peak = /peak /')"
  grep -E "^\| (CLB LUTs|LUTs)\*? " $out/utilization.rpt | head -1
  grep -A3 "Design Timing Summary" $out/timing_summary.rpt | tail -1
done
