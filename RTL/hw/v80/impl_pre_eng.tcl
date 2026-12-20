# impl_1 opt_design pre-hook (project_eng.tcl): 4 threads, then the engine's floorplan (hls/rhs/floorplan_eng.tcl,
# tools/gen_engine.py: its blocks in their SLRs, each channel's halves with their producer and consumer).
set_param general.maxThreads 4
set ::ENG eng
source [file normalize [file join [file dirname [info script]] ../../hls/rhs/floorplan_eng.tcl]]
