# synth_1 pre-hook (project.tcl): one synthesis process, as in the combine's own flow (viv_ooc.tcl, 19.7 GB peak).
# Parallel synthesis keeps a copy of large data in each helper: 8 processes passed 48 GB in technology mapping
# (22:30, 2026-12-19); 3 got through only with the cap raised to 58 GB: scope peak 53.0 GB (main 21-23 GB, helpers
# 7-10 GB each), 838 MB of physical memory left at the end of technology mapping (23:10).
set_param general.maxThreads 1
