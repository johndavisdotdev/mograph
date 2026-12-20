# eng_ooc.tcl: viv_ooc.tcl plus the checkpoint (the 350 MHz build reads it as the block's netlist).
# Vivado out-of-context synthesis of an HLS module in one process (no project runs): the HLS Verilog and its
# floating-point cores (from the *_ip.tcl scripts HLS writes), synthesized together, timing-driven at the HLS clock.
# vivado -mode batch -source viv_ooc.tcl -tclargs <hls verilog dir> <top> <clock ns> <report dir>
# env VIV_SYNTH_ARGS: extra synth_design options; VIV_XDC: extra constraint lines
lassign $argv vdir top clk out
set_param general.maxThreads 1
file mkdir $out
create_project -in_memory -part xcv80-lsva4737-2MHP-e-S
foreach f [glob -nocomplain $vdir/*_ip.tcl] { source $f }
if {[llength [get_ips]]} {
  set_property GENERATE_SYNTH_CHECKPOINT false [get_files -all *.xci]
  generate_target {synthesis} [get_ips]
}
read_verilog [glob $vdir/*.v]
set xdc $out/clock.xdc
set fh [open $xdc w]; puts $fh "create_clock -name ap_clk -period $clk \[get_ports ap_clk\]"; close $fh
if {[info exists ::env(VIV_XDC)] && $::env(VIV_XDC) ne ""} { set fh [open $xdc a]; puts $fh $::env(VIV_XDC); close $fh }
read_xdc -mode out_of_context $xdc
# -keep_equivalent_registers by default: HLS writes one clock-enable register per shared FP core, and merging them
# makes one net of 36k-470k loads that fails timing (PROGRESS.md, Measurements 10-12). VIV_SYNTH_ARGS replaces it.
set extra {-keep_equivalent_registers}
if {[info exists ::env(VIV_SYNTH_ARGS)]} { set extra $::env(VIV_SYNTH_ARGS) }
synth_design -top $top -mode out_of_context -flatten_hierarchy rebuilt {*}$extra
report_utilization -file $out/utilization.rpt
report_utilization -hierarchical -hierarchical_depth 3 -file $out/utilization_hier.rpt
report_timing_summary -max_paths 5 -file $out/timing_summary.rpt
# Where the failing endpoints are: by process (hierarchy), by endpoint pin, by kind of start register; worst slack each
set fails [get_timing_paths -setup -max_paths 300000 -nworst 1 -slack_lesser_than 0]
array set nh {}; array set wh {}; array set np {}; array set ns {}; array set ws {}
foreach p $fails {
  set sl [get_property SLACK $p]
  set ep [split [get_property ENDPOINT_PIN $p] /]
  if {[lindex $ep 0] eq "grp_combine_fu_196" && [llength $ep] > 3} { set h [join [lrange $ep 0 1] /] } else { set h [lindex $ep 0] }
  regsub -all {[0-9]+} $h {N} h
  incr nh($h); if {![info exists wh($h)] || $sl < $wh($h)} { set wh($h) $sl }
  incr np([lindex $ep end])
  set sc [lindex [split [get_property STARTPOINT_PIN $p] /] end-1]
  regsub -all {\[[0-9]+\]} $sc {} sc; regsub -all {[0-9]+} $sc {N} sc
  incr ns($sc); if {![info exists ws($sc)] || $sl < $ws($sc)} { set ws($sc) $sl }
}
set fh [open $out/failing.rpt w]
puts $fh "failing setup endpoints: [llength $fails]"
puts $fh "\nby process (count, worst slack):"
foreach k [lsort [array names nh]] { puts $fh [format "  %-60s %7d %8.3f" $k $nh($k) $wh($k)] }
puts $fh "\nby endpoint pin:"
foreach k [lsort [array names np]] { puts $fh [format "  %-10s %7d" $k $np($k)] }
puts $fh "\nby start register (top 40 by count; worst slack):"
set l {}; foreach k [array names ns] { lappend l [list $k $ns($k) $ws($k)] }
foreach e [lrange [lsort -integer -decreasing -index 1 $l] 0 39] { puts $fh [format "  %-60s %7d %8.3f" {*}$e] }
close $fh
report_high_fanout_nets -timing -max_nets 40 -file $out/fanout.rpt
write_checkpoint -force $out/$top.dcp
puts "VIVADO_OOC_DONE"
