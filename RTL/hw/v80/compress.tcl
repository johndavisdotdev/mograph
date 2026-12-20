# write_device_image pre-hook (project.tcl): compress the image if this Vivado allows it; never fail the step
if {[catch {set_property BITSTREAM.GENERAL.COMPRESS TRUE [current_design]} e]} {
  puts "compress: not set ($e)"
} else {
  puts "compress: BITSTREAM.GENERAL.COMPRESS TRUE"
}
