# Resume the engine build's implementation from a step (default place_design), keeping the earlier steps' results:
#   vivado -mode batch -source hw/v80/resume_eng.tcl -tclargs [step]
# Used after the machine restarted during placement on 2026-12-20 (opt_design's checkpoint was kept).
set here [file dirname [file normalize [info script]]]
set build $here/build/eng_build
set from [expr {[llength $argv] > 0 ? [lindex $argv 0] : "place_design"}]
open_project $build/project/v80_base.xpr
set impl [get_runs impl_1]
puts "resume_eng: impl_1 status [get_property STATUS $impl], restarting from $from"
reset_run impl_1 -from_step $from
launch_runs impl_1 -to_step write_device_image -jobs 4
wait_on_run impl_1
open_run impl_1
report_timing_summary -max_paths 20 -file $build/timing_routed.rpt
report_utilization -file $build/utilization_routed.rpt
report_utilization -hierarchical -hierarchical_depth 3 -file $build/utilization_hier_routed.rpt
write_hw_platform -force -fixed $build/project/v80_base.xsa
puts "resume_eng: build done"
