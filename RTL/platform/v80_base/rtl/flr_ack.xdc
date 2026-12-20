# flr_ack timing exceptions
# Async PL reset into the reset synchroniser, and dma reset observation.
set_false_path -to [get_pins -hier -filter {NAME =~ *flr_ack_0/inst/rst_sync_reg[*]/CLR}]
set_false_path -to [get_pins -hier -filter {NAME =~ *flr_ack_0/inst/dma_rst_sync_reg[0]/D}]
# Debug status word is sampled by the PF1 GPIO on pl0_ref_clk: quasi-static, debug only.
set_false_path -from [get_cells -hier -filter {NAME =~ *flr_ack_0/inst/status_reg[*]}]
