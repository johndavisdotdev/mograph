# add_eng.tcl: adds to the V80 base block design (platform/v80_base, the v2 parent design) what the RHS engine
# (hls/rhs/rtl/eng_top.v, tools/gen_engine.py) needs. The engine stays RTL outside the block design (fastdbl_top.v,
# gen_top.py --engine). Exported:
#   clk_comb, rstn_comb   the engine clock, an MMCM from pl0_ref_clk (100 MHz) at COMB_MHZ (default 350), its reset
#   M_CTL_E, M_CTL_RD, M_CTL_WR, M_CTL_S0, M_CTL_S1
#                         AXI4-Lite masters (behind the PF1 SmartConnect, each through its own clock crossing) to
#                         eng_ctl and the control registers of eng_rd, eng_wr and the combine's halves; PF1 BAR2:
#                         0x30000 eng_ctl  0x40000 eng_rd  0x50000 eng_wr  0x60000 s0  0x70000 s1
#   S_HBM_FA ... S_HBM_GH nine AXI4 slave ports on the CIPS NoC (axi_noc_cips), 512 bits, on the engine clock, one
#                         HBM pseudo-channel each (1 GB): FA HBM1_PC0, FB HBM2_PC0, FC HBM3_PC0, GZ HBM4_PC0,
#                         MAT HBM5_PC0, KA HBM6_PC0, KB HBM7_PC0, KC HBM8_PC0,
#                         GH HBM9_PC0 (the gauge's third word: one port carries at most 16 GB/s), each at its own address
#                         (0x40_0000_0000 + k x 2 GB, the address the host's DMA uses, config_bd.tcl CPM_PCIE_NOC_0/1)
# This changes the NoC: a new boot image (a parent), not a PL child of the v2 parent.
set comb_mhz [expr {[info exists ::env(COMB_MHZ)] ? $::env(COMB_MHZ) : 350}]
puts "add_eng: engine clock $comb_mhz MHz"

# ---- combine clock and reset
set cw [create_bd_cell -type ip -vlnv xilinx.com:ip:clk_wizard clk_comb_wiz]
set_property -dict [list \
  CONFIG.PRIM_SOURCE {Global_buffer} CONFIG.PRIM_IN_FREQ {100.000} \
  CONFIG.CLKOUT_USED {true,false,false,false,false,false,false} \
  CONFIG.CLKOUT_REQUESTED_OUT_FREQUENCY [format "%.3f,100.000,100.000,100.000,100.000,100.000,100.000" $comb_mhz] \
  CONFIG.USE_LOCKED {true} CONFIG.USE_RESET {true} CONFIG.RESET_TYPE {ACTIVE_LOW} \
] $cw
foreach p {CLKFBOUT_MULT DIVCLK_DIVIDE CLKOUT1_DIVIDE} { puts "add_eng: $p = [get_property CONFIG.$p $cw]" }
connect_bd_net [get_bd_pins cips/pl0_ref_clk] [get_bd_pins clk_comb_wiz/clk_in1]
connect_bd_net [get_bd_pins cips/pl0_resetn] [get_bd_pins -of $cw -filter {DIR == I && NAME =~ *reset*}]
set rs [create_bd_cell -type ip -vlnv xilinx.com:ip:proc_sys_reset rst_comb]
connect_bd_net [get_bd_pins clk_comb_wiz/clk_out1] [get_bd_pins rst_comb/slowest_sync_clk]
connect_bd_net [get_bd_pins cips/pl0_resetn] [get_bd_pins rst_comb/ext_reset_in]
connect_bd_net [get_bd_pins clk_comb_wiz/locked] [get_bd_pins rst_comb/dcm_locked]
create_bd_port -dir O -type clk clk_comb
create_bd_port -dir O -type rst rstn_comb
connect_bd_net [get_bd_pins clk_comb_wiz/clk_out1] [get_bd_ports clk_comb]
connect_bd_net [get_bd_pins rst_comb/peripheral_aresetn] [get_bd_ports rstn_comb]

# ---- five more SmartConnect masters (the engine's control ports) in PF1. The SmartConnect stays on the shell's clock alone (pl0_ref_clk, 100
# MHz): each new master reaches the combine clock through its own 1 x 1 SmartConnect with both clocks, an
# asynchronous clock converter placed next to its endpoint (axi_clock_converter is not offered for Versal). (Given
# the combine clock as a second clock, the shell's SmartConnect ran its whole 512-bit switchboard at 350 MHz across
# SLRs: the first full build's worst routed paths, 4.4-5.4 ns, 2026-12-20.)
set sc [get_bd_cells PF1/smartconnect_pf1]
set_property -dict [list CONFIG.NUM_MI 6] $sc
create_bd_pin -dir I -type clk PF1/clk_comb
create_bd_pin -dir I -type rst PF1/rstn_comb
connect_bd_net [get_bd_pins clk_comb_wiz/clk_out1] [get_bd_pins PF1/clk_comb]
connect_bd_net [get_bd_pins rst_comb/peripheral_aresetn] [get_bd_pins PF1/rstn_comb]
set sc_clk [get_bd_nets -of_objects [get_bd_pins PF1/smartconnect_pf1/aclk]]
set sc_rst [get_bd_nets -of_objects [get_bd_pins PF1/smartconnect_pf1/aresetn]]
puts "add_eng: SmartConnect clock net $sc_clk, reset net $sc_rst, NUM_CLKS [get_property CONFIG.NUM_CLKS $sc]"
# SmartConnect master i -> a 1 x 1 SmartConnect (aclk: the shell's clock, aclk1: the combine clock; each side takes
# the clock its connected interface is associated with) -> returns its master side, on the combine clock
proc comb_cc {tag i} {
  global sc_clk sc_rst
  set cc [create_bd_cell -type ip -vlnv xilinx.com:ip:smartconnect PF1/cc_$tag]
  set_property -dict [list CONFIG.NUM_SI {1} CONFIG.NUM_MI {1} CONFIG.NUM_CLKS {2}] $cc
  connect_bd_intf_net [get_bd_intf_pins PF1/smartconnect_pf1/M0${i}_AXI] [get_bd_intf_pins $cc/S00_AXI]
  connect_bd_net -net $sc_clk [get_bd_pins $cc/aclk]
  connect_bd_net [get_bd_pins PF1/clk_comb] [get_bd_pins $cc/aclk1]
  connect_bd_net -net $sc_rst [get_bd_pins $cc/aresetn]
  return [get_bd_intf_pins $cc/M00_AXI]
}
set ctl {M_CTL_E 1 0x020200030000 M_CTL_RD 2 0x020200040000 M_CTL_WR 3 0x020200050000 M_CTL_S0 4 0x020200060000 \
         M_CTL_S1 5 0x020200070000}
foreach {name i off} $ctl {
  create_bd_intf_pin -mode Master -vlnv xilinx.com:interface:aximm_rtl:1.0 PF1/$name
  connect_bd_intf_net [comb_cc $name $i] [get_bd_intf_pins PF1/$name]
  set p [create_bd_intf_port -mode Master -vlnv xilinx.com:interface:aximm_rtl:1.0 $name]
  set_property -dict [list CONFIG.PROTOCOL {AXI4LITE} CONFIG.DATA_WIDTH {32} CONFIG.ADDR_WIDTH {12} \
    CONFIG.HAS_PROT {0}] $p
  connect_bd_intf_net [get_bd_intf_pins PF1/$name] $p
}
set busif [join [lmap {a b c} $ctl {set a}] :]

# ---- the HBM ports: eight NoC slave ports on the engine clock. Requested bandwidth (MB/s) at 350 MHz, II = 4:
# a 512-bit word a node on FA..FC, GH and KA..KC (5.6 GB/s), GZ and MAT 2 (11.2 GB/s); at most 16000 a port or channel
set noc [get_bd_cells axi_noc_cips]
set nsi [get_property CONFIG.NUM_SI $noc]
set ncl [get_property CONFIG.NUM_CLKS $noc]
set_property -dict [list CONFIG.NUM_SI [expr {$nsi + 9}] CONFIG.NUM_CLKS [expr {$ncl + 1}]] $noc
set hbm {}
set k 0
foreach {name hk rd wr} {S_HBM_FA 1 6000 32 S_HBM_FB 2 6000 32 S_HBM_FC 3 6000 32 S_HBM_GZ 4 12000 32 \
                         S_HBM_MAT 5 12000 32 S_HBM_KA 6 32 6000 S_HBM_KB 7 32 6000 S_HBM_KC 8 32 6000 \
                         S_HBM_GH 9 6000 32} {
  lappend hbm $name [format S%02d_AXI [expr {$nsi + $k}]] $hk $rd $wr
  incr k
}
set sis {}
foreach {name si hk rd wr} $hbm {
  set_property -dict [list CONFIG.CATEGORY {pl} CONFIG.CONNECTIONS [list HBM${hk}_PORT0 \
    "read_bw {$rd} write_bw {$wr} read_avg_burst {64} write_avg_burst {64}"]] [get_bd_intf_pins axi_noc_cips/$si]
  set p [create_bd_intf_port -mode Slave -vlnv xilinx.com:interface:aximm_rtl:1.0 $name]
  set_property -dict [list CONFIG.PROTOCOL {AXI4} CONFIG.DATA_WIDTH {512} CONFIG.ADDR_WIDTH {64} \
    CONFIG.ID_WIDTH {1} CONFIG.ARUSER_WIDTH {0} CONFIG.AWUSER_WIDTH {0} CONFIG.WUSER_WIDTH {0} \
    CONFIG.RUSER_WIDTH {0} CONFIG.BUSER_WIDTH {0} CONFIG.HAS_REGION {0} \
    CONFIG.NUM_READ_OUTSTANDING {16} CONFIG.NUM_WRITE_OUTSTANDING {16}] $p
  connect_bd_intf_net $p [get_bd_intf_pins axi_noc_cips/$si]
  lappend sis $si
  append busif ":$name"
}
set ck [format aclk%d $ncl]
connect_bd_net [get_bd_pins clk_comb_wiz/clk_out1] [get_bd_pins axi_noc_cips/$ck]
set_property CONFIG.ASSOCIATED_BUSIF [join $sis :] [get_bd_pins axi_noc_cips/$ck]
puts "add_eng: HBM ports [join $sis { }] on $ck"
set_property -dict [list CONFIG.ASSOCIATED_BUSIF $busif CONFIG.ASSOCIATED_RESET {rstn_comb}] [get_bd_ports clk_comb]

# ---- addresses: the control registers in every address space that sees the PF1 test GPIO; each HBM port its PC
set spaces {CPM_PCIE_NOC_1 FPD_CCI_NOC_0 FPD_CCI_NOC_1 FPD_CCI_NOC_2 FPD_CCI_NOC_3}
foreach {name i off} $ctl {
  foreach sp $spaces {
    assign_bd_address -offset $off -range 0x1000 -target_address_space [get_bd_addr_spaces cips/$sp] \
      [get_bd_addr_segs $name/Reg] -force
  }
}
foreach {name si hk rd wr} $hbm {
  set seg [get_bd_addr_segs axi_noc_cips/$si/HBM${hk}_PC0]
  if {[llength $seg] != 1} {
    puts "add_eng: $si CONNECTIONS [get_property CONFIG.CONNECTIONS [get_bd_intf_pins axi_noc_cips/$si]]"
    puts "add_eng: $si CATEGORY [get_property CONFIG.CATEGORY [get_bd_intf_pins axi_noc_cips/$si]]"
    puts "add_eng: segments named *HBM${hk}_PC0: [get_bd_addr_segs -quiet */HBM${hk}_PC0]"
    puts "add_eng: S08 related [get_bd_addr_segs -quiet axi_noc_cips/S08_AXI/*] / [get_bd_addr_segs -quiet axi_noc_cips/S00_AXI/HBM1*]"
    error "add_eng: no HBM${hk}_PC0 segment on $si"
  }
  set base [format 0x%012x [expr {0x004000000000 + $hk * 0x80000000}]]
  assign_bd_address -offset $base -range 0x40000000 -target_address_space [get_bd_addr_spaces $name] $seg -force
  puts "add_eng: $name -> HBM${hk}_PC0 at $base"
}

validate_bd_design
save_bd_design
puts "add_eng: done"
