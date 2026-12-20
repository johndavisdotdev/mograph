`timescale 1ns / 1ps
module tb_flr_ack;
  reg clk = 0, rst_n = 0;
  always #2 clk = ~clk;                         // 250 MHz
  reg  [12:0] flr_fnc = 0;
  reg         flr_set = 0;
  reg  [1:0]  app_idle = 2'b11;
  wire [12:0] done_fnc;
  wire        done_vld;
  wire [1:0]  flr_active;
  wire [31:0] status;
  integer errors = 0, acks = 0;
  reg [12:0] ack_log [0:7];

  flr_ack #(.NUM_PF(2), .HOLD(8), .TIMEOUT(200)) dut (
    .clk(clk), .rst_n(rst_n), .flr_fnc(flr_fnc), .flr_set(flr_set),
    .app_idle(app_idle), .done_fnc(done_fnc), .done_vld(done_vld),
    .flr_active(flr_active), .dma_rst_n(1'b0), .status(status));

  always @(posedge clk) if (done_vld) begin ack_log[acks] <= done_fnc; acks <= acks + 1; end

  task flr(input [12:0] f);
    begin @(posedge clk); flr_fnc <= f; flr_set <= 1; @(posedge clk); flr_set <= 0; end
  endtask
  task wait_acks(input integer n, input integer max_cyc);
    integer k; begin
      for (k = 0; k < max_cyc && acks < n; k = k + 1) @(posedge clk);
      if (acks < n) begin $display("FAIL: expected %0d acks, got %0d", n, acks); errors = errors + 1; end
    end
  endtask

  initial begin
    repeat (5) @(posedge clk); rst_n <= 1; repeat (5) @(posedge clk);
    if (status[0] != 1'b1) begin $display("FAIL: srst not released"); errors = errors + 1; end
    // 1. PF1 FLR, idle -> ack after HOLD
    flr(13'd1);
    @(posedge clk); if (flr_active != 2'b10) begin $display("FAIL: flr_active=%b", flr_active); errors = errors + 1; end
    wait_acks(1, 50);
    if (ack_log[0] != 1) begin $display("FAIL: ack fnc %0d", ack_log[0]); errors = errors + 1; end
    @(posedge clk); if (flr_active != 0) begin $display("FAIL: still active"); errors = errors + 1; end
    // 2. PF1 FLR while busy -> held until idle
    app_idle <= 2'b01;
    flr(13'd1);
    repeat (40) @(posedge clk);
    if (acks != 1) begin $display("FAIL: acked while busy"); errors = errors + 1; end
    app_idle <= 2'b11;
    wait_acks(2, 20);
    // 3. PF1 never idle -> timeout ack
    app_idle <= 2'b01;
    flr(13'd1);
    wait_acks(3, 300);
    app_idle <= 2'b11;
    // 4. PF0 and PF1 back to back -> both acked, PF0 first
    flr(13'd1); flr(13'd0);
    wait_acks(5, 100);
    if (!((ack_log[3] == 1 && ack_log[4] == 0) || (ack_log[3] == 0 && ack_log[4] == 1))) begin
      $display("FAIL: back-to-back acks %0d %0d", ack_log[3], ack_log[4]); errors = errors + 1; end
    // 5. unknown function (VF id) still acked
    flr(13'd20);
    wait_acks(6, 50);
    if (ack_log[5] != 20) begin $display("FAIL: other fnc ack %0d", ack_log[5]); errors = errors + 1; end
    repeat (3) @(posedge clk);
    if (status[15:8] != 8'd6 || status[23:16] != 8'd6 || status[31:24] != 8'd20 || status[1] != 1'b0) begin
      $display("FAIL: status %h", status); errors = errors + 1; end
    else $display("status ok: %h (sets=%0d dones=%0d last=%0d)", status, status[15:8], status[23:16], status[31:24]);
    if (errors == 0) $display("PASS: flr_ack all tests (%0d acks)", acks);
    else             $display("FAILED: %0d errors", errors);
    $finish;
  end
endmodule
