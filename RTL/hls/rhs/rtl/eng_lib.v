// Small blocks for the engine's Verilog top (tools/gen_engine.py): register stages for the AXI paths and the
// engine's one control register. Everything here is registered on both sides, so a path into or out of it is one
// register to one register.
`timescale 1ns / 1ps
`default_nettype none

// A two-entry register stage (skid buffer) on a valid/ready channel: s_ready and m_valid are flip-flops, and the
// data passes unchanged and in order, one word a cycle at full rate.
module skid #(parameter integer W = 32) (
  input  wire         clk,
  input  wire         rst_n,
  input  wire [W-1:0] s_data,
  input  wire         s_valid,
  output wire         s_ready,
  output wire [W-1:0] m_data,
  output wire         m_valid,
  input  wire         m_ready
);
  reg [W-1:0] d0, d1;
  reg v0, v1;
  assign s_ready = !v1;
  assign m_valid = v0;
  assign m_data = d0;
  always @(posedge clk) begin
    if (!rst_n) begin v0 <= 1'b0; v1 <= 1'b0; end
    else if (m_ready || !v0) begin
      if (v1) begin v0 <= 1'b1; v1 <= 1'b0; end
      else v0 <= s_valid;
    end else if (s_valid && !v1) v1 <= 1'b1;
    if (m_ready || !v0) d0 <= v1 ? d1 : s_data;
    if (!(m_ready || !v0) && !v1) d1 <= s_data;
  end
endmodule

// NS skid stages in a row (NS >= 1)
module chpipe #(parameter integer W = 32, NS = 2) (
  input  wire         clk,
  input  wire         rst_n,
  input  wire [W-1:0] s_data,
  input  wire         s_valid,
  output wire         s_ready,
  output wire [W-1:0] m_data,
  output wire         m_valid,
  input  wire         m_ready
);
  wire [W-1:0] d [0:NS];
  wire v [0:NS], r [0:NS];
  assign d[0] = s_data; assign v[0] = s_valid; assign s_ready = r[0];
  genvar g;
  generate for (g = 0; g < NS; g = g + 1) begin : st
    skid #(.W(W)) k (.clk(clk), .rst_n(rst_n), .s_data(d[g]), .s_valid(v[g]), .s_ready(r[g]),
                     .m_data(d[g+1]), .m_valid(v[g+1]), .m_ready(r[g+1]));
  end endgenerate
  assign m_data = d[NS]; assign m_valid = v[NS]; assign r[NS] = m_ready;
endmodule

// The engine's control register (AXI4-Lite slave, 32-bit): 0x10 n, the box side the blocks without a control
// interface (windows, units, eng_node) take at each restart. Written only while the engine is idle. n_q is a register
// that reaches each SLR's copy (gen_engine.py) through a false path (the value is static while the blocks run).
module eng_ctl (
  input  wire        clk,
  input  wire        rst_n,
  input  wire [11:0] awaddr, input wire awvalid, output reg awready,
  input  wire [31:0] wdata, input wire [3:0] wstrb, input wire wvalid, output reg wready,
  output wire [1:0]  bresp, output reg bvalid, input wire bready,
  input  wire [11:0] araddr, input wire arvalid, output reg arready,
  output reg  [31:0] rdata, output wire [1:0] rresp, output reg rvalid, input wire rready,
  output reg  [31:0] n_q
);
  assign bresp = 2'b00; assign rresp = 2'b00;
  reg [11:0] wa; reg haw, hw; reg [31:0] wd;
  always @(posedge clk) begin
    if (!rst_n) begin
      awready <= 1'b0; wready <= 1'b0; bvalid <= 1'b0; arready <= 1'b0; rvalid <= 1'b0; haw <= 1'b0; hw <= 1'b0;
      n_q <= 32'd0;
    end else begin
      awready <= !haw && !awready && awvalid;
      wready <= !hw && !wready && wvalid;
      if (awvalid && awready) begin haw <= 1'b1; wa <= awaddr; end
      if (wvalid && wready) begin hw <= 1'b1; wd <= wdata; end
      if (haw && hw && !bvalid) begin
        if (wa[7:0] == 8'h10) n_q <= wd;
        bvalid <= 1'b1; haw <= 1'b0; hw <= 1'b0;
      end else if (bvalid && bready) bvalid <= 1'b0;
      arready <= !rvalid && !arready && arvalid;
      if (arvalid && arready) begin rvalid <= 1'b1; rdata <= araddr[7:0] == 8'h10 ? n_q : 32'h454e4731; end   // 'ENG1'
      else if (rvalid && rready) rvalid <= 1'b0;
    end
  end
endmodule

`default_nettype wire
