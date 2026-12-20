// One AXI4-Stream from one SLR to another (Measurement 18). Every wire that crosses runs from a register to a register,
// and flow control is by credits, so neither end waits on a combinational signal from the other SLR. Toward the
// producer and the consumer (HLS stall pipelines, whose stall enables have a huge fanout) the channel shows only
// registers: s_tready and m_tvalid are flip-flops, and the producer's write and the consumer's read reach only a few
// small registers here, never the enables of wide ones (Measurement 18, first synthesis: −0.625 ns from a credit
// compare in front of the stall).
//
//   xing_src (producer's SLR): takes a word when it holds a credit, sends it as K beats of WB bits
//   S - 2 middle register stages each way (free to sit at the boundary)
//   xing_dst (consumer's SLR): assembles the K beats, writes the word into a FIFO of D words (first word fall
//   through), drains it into a two-word buffer that the consumer reads, and returns one credit for each word drained
//
// K >= 2. The source starts with D - 2 credits (an xpm_fifo_sync of FIFO_WRITE_DEPTH D holds at least D - 1 words),
// so the FIFO never overflows and arriving beats are never refused. D is also the bypass depth the stream needs
// (FD_* plus the round trip of a credit, tools/gen_comb2.py). Words pass in order and unchanged; one word every K cycles
// at most.
`timescale 1ns / 1ps
`default_nettype none

module xing_src #(parameter integer W = 64, K = 2, D = 16) (
  input  wire              clk,
  input  wire              rst_n,
  input  wire [W-1:0]      s_tdata,
  input  wire              s_tvalid,
  output wire              s_tready,
  output reg               b_valid,    // the beat out (first forward stage)
  output reg               b_last,
  output reg  [(W+K-1)/K-1:0] b_data,
  input  wire              c_ret       // a credit back (last backward stage)
);
  // s_tready is a register: the producer's stall enable (a net of huge fanout) sees no logic from this channel.
  // The word register loads whenever s_tready is high, so its clock enable is a register too, not the producer's
  // write enable (s_tvalid comes from the producer's stall logic).
  localparam integer WB = (W + K - 1) / K, WP = WB * K, CW = $clog2(D + 1), BW = $clog2(K + 1);
  reg [CW-1:0] credits;
  reg [WP-1:0] dreg;       // the word being sent: loads at every edge after a cycle with s_tready high
  reg [BW-1:0] bk;         // the beat sent this cycle (b_* take it at the next edge), while snd
  reg snd, rdy, cr;
  reg [5:0] wake;          // some cycles after reset before the first word (xpm_fifo_sync's reset is busy that long)
  assign s_tready = rdy;
  wire take = s_tvalid && rdy;
  // the next cycle's state. A word taken in cycle c is in dreg from c + 1 and is sent as beats in cycles c + 1 to
  // c + K. dreg may load again after a cycle that sends no beat or the last one, so s_tready is high only then.
  wire snd_n = take || (snd && bk != K - 1);
  wire [BW-1:0] bk_n = take ? {BW{1'b0}} : snd ? bk + 1'b1 : bk;
  wire [CW-1:0] credits_n = credits - (take ? 1'b1 : 1'b0) + (cr ? 1'b1 : 1'b0);
  wire rdy_n = wake[5] && credits_n != 0 && (!snd_n || bk_n == K - 1);
  always @(posedge clk) begin
    if (!rst_n) begin
      credits <= D - 2; cr <= 1'b0; snd <= 1'b0; bk <= 0; rdy <= 1'b0; wake <= 6'd0; b_valid <= 1'b0; b_last <= 1'b0;
    end else begin
      if (!wake[5]) wake <= wake + 1'b1;
      cr <= c_ret;
      credits <= credits_n;
      snd <= snd_n;
      bk <= bk_n;
      rdy <= rdy_n;
      b_valid <= snd;
      b_last <= snd && bk == K - 1;
    end
    if (rdy) dreg <= {{(WP - W){1'b0}}, s_tdata};
    b_data <= dreg[bk * WB +: WB];
  end
endmodule

module xing_dst #(parameter integer W = 64, K = 2, D = 16) (
  input  wire              clk,
  input  wire              rst_n,
  input  wire              b_valid,    // the beat in (last forward stage)
  input  wire              b_last,
  input  wire [(W+K-1)/K-1:0] b_data,
  output reg               c_ret,      // a credit back (first backward stage)
  output wire [W-1:0]      m_tdata,
  output wire              m_tvalid,
  input  wire              m_tready
);
  // m_tvalid is a register, and the consumer's read enable (from its stall logic) reaches only a few small
  // registers here: the FIFO is drained into a two-word buffer by registered state alone.
  localparam integer WB = (W + K - 1) / K, WP = WB * K;
  reg iv, il;            // the arriving beat, registered on arrival (the wires before it may cross)
  reg [WB-1:0] id;
  always @(posedge clk) begin iv <= rst_n && b_valid; il <= b_last; id <= b_data; end
  reg [WP-1:0] areg;
  wire [WP-1:0] word = {id, areg[WP-1:WB]};   // K >= 2
  always @(posedge clk) if (iv) areg <= word;
  wire empty;
  wire [W-1:0] dout;
  // the two-word buffer: slots q0, q1 written at wp, read at rp; n words held; sp: room for a word this cycle
  reg [W-1:0] q0, q1;
  reg [1:0] n;
  reg v, sp, wp, rp;
  wire rd = !empty && sp;
  wire pop = m_tready && v;
  wire [1:0] n_n = n + (rd ? 2'd1 : 2'd0) - (pop ? 2'd1 : 2'd0);
  always @(posedge clk) begin
    if (!rst_n) begin n <= 0; v <= 1'b0; sp <= 1'b0; wp <= 1'b0; rp <= 1'b0; c_ret <= 1'b0; end
    else begin
      n <= n_n; v <= n_n != 0; sp <= n_n < 2;
      if (rd) wp <= !wp;
      if (pop) rp <= !rp;
      c_ret <= rd;
    end
    if (rd && !wp) q0 <= dout;
    if (rd && wp) q1 <= dout;
  end
  assign m_tvalid = v;
  assign m_tdata = rp ? q1 : q0;
  xpm_fifo_sync #(
    .FIFO_MEMORY_TYPE("auto"), .ECC_MODE("no_ecc"), .FIFO_WRITE_DEPTH(D), .WRITE_DATA_WIDTH(W),
    .READ_DATA_WIDTH(W), .READ_MODE("fwft"), .FIFO_READ_LATENCY(0), .FULL_RESET_VALUE(0),
    .USE_ADV_FEATURES("0000"), .DOUT_RESET_VALUE("0"), .WAKEUP_TIME(0)
  ) fifo (
    .rst(!rst_n), .wr_clk(clk), .wr_en(iv && il), .din(word[W-1:0]), .rd_en(rd), .dout(dout),
    .empty(empty), .full(), .sleep(1'b0), .injectsbiterr(1'b0), .injectdbiterr(1'b0), .overflow(), .underflow(),
    .wr_ack(), .data_valid(), .almost_empty(), .almost_full(), .prog_empty(), .prog_full(), .rd_data_count(),
    .wr_data_count(), .wr_rst_busy(), .rd_rst_busy(), .sbiterr(), .dbiterr()
  );
endmodule

module xing #(parameter integer W = 64, K = 2, S = 3, D = 16) (
  input  wire          clk,
  input  wire          rst_n,
  input  wire [W-1:0]  s_tdata,
  input  wire          s_tvalid,
  output wire          s_tready,
  output wire [W-1:0]  m_tdata,
  output wire          m_tvalid,
  input  wire          m_tready
);
  localparam integer WB = (W + K - 1) / K, M = S - 2;   // M middle stages each way
  wire          v0, l0, r0;
  wire [WB-1:0] d0;
  wire          vN, lN, rN;
  wire [WB-1:0] dN;
  // the middle stages: plain registers, never shift registers (an SRL cannot sit on both sides of the boundary).
  // Forward (valid, last, data) runs through stages 1..M from the source; the credit return runs from the
  // destination back through stages 1..M. One generate block per stage: xsim 2026.1 fails to elaborate the earlier
  // loop over indexed register vectors once M > 1.
  wire          cv [0:M], cl [0:M], cr [0:M];
  wire [WB-1:0] cd [0:M];
  assign cv[0] = v0; assign cl[0] = l0; assign cd[0] = d0; assign cr[0] = rN;
  genvar g;
  generate for (g = 1; g <= M; g = g + 1) begin : st
    (* shreg_extract = "no" *) reg          v, l, r;
    (* shreg_extract = "no" *) reg [WB-1:0] d;
    always @(posedge clk) begin
      if (!rst_n) begin v <= 1'b0; r <= 1'b0; end
      else begin v <= cv[g-1]; r <= cr[g-1]; end
      l <= cl[g-1]; d <= cd[g-1];
    end
    assign cv[g] = v; assign cl[g] = l; assign cd[g] = d; assign cr[g] = r;
  end endgenerate
  assign vN = cv[M]; assign lN = cl[M]; assign dN = cd[M]; assign r0 = cr[M];
  xing_src #(.W(W), .K(K), .D(D)) src (.clk(clk), .rst_n(rst_n), .s_tdata(s_tdata), .s_tvalid(s_tvalid),
    .s_tready(s_tready), .b_valid(v0), .b_last(l0), .b_data(d0), .c_ret(r0));
  xing_dst #(.W(W), .K(K), .D(D)) dst (.clk(clk), .rst_n(rst_n), .b_valid(vN), .b_last(lN), .b_data(dN), .c_ret(rN),
    .m_tdata(m_tdata), .m_tvalid(m_tvalid), .m_tready(m_tready));
endmodule

`default_nettype wire
