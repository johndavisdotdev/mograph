# The V80 project with the RHS engine (the 350 MHz all-inclusive build): the base design (platform/v80_base, read in
# place) plus add_eng.tcl, then the RTL top (gen_top.py --engine) with eng_top (tools/gen_engine.py) and its blocks.
# vivado -mode batch -source hw/v80/project_eng.tcl -tclargs <step> [jobs]
#   step bd:    the block design, its wrapper and the generated top only (checks the design; minutes)
#   step build: synthesis, implementation and the device image (write_device_image) at COMB_MHZ (default 350);
#               env BUILD_DIRECTIVE (default Explore)
# The engine's blocks are not synthesized here: each kind is a netlist from its own out-of-context synthesis at
# 2.857 ns (hls/rhs/eng_ooc.sh -> hls/rhs/build/eng_dcp/<module>.dcp), which fills every instance of the module. So
# synth_1 has only the shell, eng_top's channels, skid stages and registers: hours and tens of GB less.
# Builds in hw/v80/build/eng_<step>[_BUILD_TAG].
lassign $argv step jobs
if {$jobs eq ""} { set jobs 4 }
set here [file normalize [file dirname [info script]]]
set root [file normalize $here/../..]
set plat $root/platform/v80_base
set rhs $root/hls/rhs
if {![info exists ::env(COMB_MHZ)]} { set ::env(COMB_MHZ) 350 }
set build $here/build/eng_$step[expr {[info exists ::env(BUILD_TAG)] ? "_$::env(BUILD_TAG)" : ""}]
file mkdir $build
cd $build

set part xcv80-lsva4737-2MHP-e-S
set proj_name v80_base
create_project -name $proj_name -force -dir $build/project -part $part
set_property board_part [get_board_parts "*:v80:*" -latest_file_version] [current_project]
add_files -fileset constrs_1 [list $plat/xdc/impl.xdc $plat/xdc/impl.pins.xdc]
set_property ip_repo_paths [list $plat/ip] [current_project]
update_ip_catalog
set_property segmented_configuration true [current_project]
add_files -norecurse $plat/rtl/flr_ack.v
add_files -fileset constrs_1 -norecurse $plat/rtl/flr_ack.xdc
update_compile_order -fileset sources_1
source $plat/scripts/config_bd.tcl
source $here/add_eng.tcl
set_property used_in_synthesis false [get_files *impl*.xdc]
set wrapper [make_wrapper -files [get_files ${proj_name}.bd] -top]
puts "project_eng: wrapper $wrapper"
puts [exec python3 $here/gen_top.py $wrapper $build/fastdbl_top.v --engine]
add_files -norecurse [list $wrapper $build/fastdbl_top.v $rhs/rtl/eng_top.v $rhs/rtl/eng_lib.v $rhs/rtl/xing.v]
# the blocks' netlists
set mods {eng_rd eng_wr eng_node eng_win_c eng_win_p eng_win_t eng_unit_full eng_unit_d1 eng_unit_plain part_comb_s0 part_comb_s1}
foreach m $mods {
  set d $rhs/build/eng_dcp/$m.dcp
  if {![file exists $d]} {
    if {$step eq "bd"} { puts "project_eng: (bd) no netlist yet for $m"; continue }
    error "project_eng: no netlist $d (hls/rhs/eng_ooc.sh $m)"
  }
  add_files -norecurse $d
}
set_property top fastdbl_top [current_fileset]
update_compile_order -fileset sources_1
if {$step eq "bd"} { puts "project_eng: bd done"; exit }

set dir [expr {[info exists ::env(BUILD_DIRECTIVE)] ? $::env(BUILD_DIRECTIVE) : "Explore"}]
puts "project_eng: build at $::env(COMB_MHZ) MHz, directive $dir"
set_property STEPS.SYNTH_DESIGN.ARGS.KEEP_EQUIVALENT_REGISTERS true [get_runs synth_1]
set_property STEPS.SYNTH_DESIGN.ARGS.FLATTEN_HIERARCHY rebuilt [get_runs synth_1]
set_property STEPS.SYNTH_DESIGN.TCL.PRE $here/synth_pre.tcl [get_runs synth_1]
set impl [get_runs impl_1]
set_property STEPS.OPT_DESIGN.TCL.PRE $here/impl_pre_eng.tcl $impl
set_property STEPS.OPT_DESIGN.ARGS.DIRECTIVE Explore $impl
set_property STEPS.PLACE_DESIGN.ARGS.DIRECTIVE $dir $impl
set_property STEPS.PHYS_OPT_DESIGN.IS_ENABLED true $impl
set_property STEPS.PHYS_OPT_DESIGN.ARGS.DIRECTIVE $dir $impl
set_property STEPS.ROUTE_DESIGN.ARGS.DIRECTIVE $dir $impl
set_property STEPS.POST_ROUTE_PHYS_OPT_DESIGN.IS_ENABLED true $impl
set_property STEPS.POST_ROUTE_PHYS_OPT_DESIGN.ARGS.DIRECTIVE $dir $impl
set_property STEPS.WRITE_DEVICE_IMAGE.TCL.PRE $here/compress.tcl $impl
generate_target all [get_files ${proj_name}.bd]
launch_runs synth_1 -jobs $jobs
wait_on_run synth_1
if {[get_property PROGRESS [get_runs synth_1]] ne "100%"} { error "project_eng: synthesis failed" }
launch_runs impl_1 -to_step write_device_image -jobs $jobs
wait_on_run impl_1
open_run impl_1
report_timing_summary -max_paths 20 -file $build/timing_routed.rpt
report_utilization -file $build/utilization_routed.rpt
report_utilization -hierarchical -hierarchical_depth 3 -file $build/utilization_hier_routed.rpt
write_hw_platform -force -fixed $build/project/${proj_name}.xsa
puts "project_eng: build done"
