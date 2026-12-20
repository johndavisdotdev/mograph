// Copyright (C) 2026, Advanced Micro Devices, Inc.
// SPDX-License-Identifier: MIT
//
// flr_ack: completes the CPM5 QDMA user-side FLR handshake (PG347 "FLR Ports").
//
// CPM pulses dma1_usr_flr_set for one cycle with the function number on
// dma1_usr_flr_fnc (on pre-FLR and/or PCIe FLR). Until user logic pulses
// dma1_usr_flr_done_vld with the same function on dma1_usr_flr_done_fnc, the
// function stays in reset (pre_flr_st stays 1 / config reads return CRS).
//
// Per pending function this block:
//   1. asserts flr_active[fn] (user logic reset/isolation for that PF),
//   2. waits at least HOLD cycles AND until app_idle[fn] is high
//      (or TIMEOUT cycles, so an FLR can never hang forever),
//   3. pulses done_vld for that function, then deasserts flr_active[fn].
//
// Reset: rst_n is the PL reset (pl0_resetn, released when the PL is configured),
// synchronised here into clk. It deliberately does NOT use dma1_axi_aresetn,
// which may be held while the DMA engine is not brought up; dma_rst_n is only
// observed and reported in status.
//
// status[31:0] (debug, read via the PF1 test GPIO channel 2):
//   [0]     internal reset released (rst_n synchronised)
//   [1]     dma_rst_n level (dma1_axi_aresetn)
//   [3:2]   pending[1:0]
//   [4]     busy
//   [5]     other_pend
//   [7:6]   flr_active[1:0]
//   [15:8]  count of flr_set pulses seen (wraps)
//   [23:16] count of done_vld pulses sent (wraps)
//   [31:24] last flr_fnc[7:0]
//
// Every whole-PL child must contain this block with the same connections,
// because a PL Reload replaces all PL logic.
`timescale 1ns / 1ps
module flr_ack #(
  parameter integer NUM_PF  = 2,       // PF0 (management) and PF1 (user)
  parameter integer HOLD    = 64,      // minimum reset hold, clk cycles
  parameter integer TIMEOUT = 250000   // 1 ms at 250 MHz
) (
  (* X_INTERFACE_INFO = "xilinx.com:signal:clock:1.0 clk CLK" *)
  input  wire              clk,
  input  wire              rst_n,       // async PL reset (pl0_resetn)
  input  wire              dma_rst_n,   // dma1_axi_aresetn, observed only
  input  wire [12:0]       flr_fnc,     // dma1_usr_flr_fnc
  input  wire              flr_set,     // dma1_usr_flr_set (1-cycle pulse)
  input  wire [NUM_PF-1:0] app_idle,    // 1 = no outstanding AXI for that PF
  output reg  [12:0]       done_fnc,    // dma1_usr_flr_done_fnc
  output reg               done_vld,    // dma1_usr_flr_done_vld (1-cycle pulse)
  output wire [NUM_PF-1:0] flr_active,  // reset/isolate user logic per PF
  output reg  [31:0]       status       // debug status (async to reader)
);
  localparam integer CW = $clog2(TIMEOUT + 1);

  // reset synchroniser: async assert, sync release
  (* ASYNC_REG = "TRUE" *) reg [2:0] rst_sync;
  always @(posedge clk or negedge rst_n)
    if (!rst_n) rst_sync <= 3'b000;
    else        rst_sync <= {rst_sync[1:0], 1'b1};
  wire srst_n = rst_sync[2];

  (* ASYNC_REG = "TRUE" *) reg [1:0] dma_rst_sync;
  always @(posedge clk) dma_rst_sync <= {dma_rst_sync[0], dma_rst_n};

  reg [NUM_PF-1:0] pending;
  reg              other_pend;          // FLR for a function >= NUM_PF (no VFs here)
  reg [12:0]       other_fnc;
  reg              busy;
  reg [12:0]       cur;
  reg [CW-1:0]     cnt;
  reg [7:0]        set_cnt, done_cnt, last_fnc;

  assign flr_active = pending;

  // lowest pending PF index
  reg [12:0] next_pf;
  integer i;
  always @* begin
    next_pf = 13'd0;
    for (i = NUM_PF - 1; i >= 0; i = i - 1)
      if (pending[i]) next_pf = i;
  end

  wire cur_is_pf = (cur < NUM_PF);
  wire cur_idle  = cur_is_pf ? app_idle[cur] : 1'b1;
  wire ack_now   = busy && (cnt >= HOLD) && (cur_idle || cnt >= TIMEOUT);

  always @(posedge clk) begin
    done_vld <= 1'b0;
    if (!srst_n) begin
      pending    <= {NUM_PF{1'b0}};
      other_pend <= 1'b0;
      other_fnc  <= 13'd0;
      busy       <= 1'b0;
      cur        <= 13'd0;
      cnt        <= {CW{1'b0}};
      done_fnc   <= 13'd0;
      set_cnt    <= 8'd0;
      done_cnt   <= 8'd0;
      last_fnc   <= 8'd0;
    end else begin
      if (!busy) begin
        cnt <= {CW{1'b0}};
        if (|pending)        begin busy <= 1'b1; cur <= next_pf;   end
        else if (other_pend) begin busy <= 1'b1; cur <= other_fnc; end
      end else if (ack_now) begin
        done_fnc <= cur;
        done_vld <= 1'b1;
        done_cnt <= done_cnt + 1'b1;
        busy     <= 1'b0;
        if (cur_is_pf) pending[cur] <= 1'b0;
        else           other_pend   <= 1'b0;
      end else if (cnt != TIMEOUT[CW-1:0]) begin
        cnt <= cnt + 1'b1;
      end

      // capture new requests last so a request arriving in the same cycle as
      // an ack for the same function is not lost (later assignment wins)
      if (flr_set) begin
        set_cnt  <= set_cnt + 1'b1;
        last_fnc <= flr_fnc[7:0];
        if (flr_fnc < NUM_PF) pending[flr_fnc] <= 1'b1;
        else begin other_pend <= 1'b1; other_fnc <= flr_fnc; end
      end
    end
  end

  always @(posedge clk)
    status <= {last_fnc, done_cnt, set_cnt, pending[1:0], other_pend, busy,
               pending[1:0], dma_rst_sync[1], srst_n};
endmodule
