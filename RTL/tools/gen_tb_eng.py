#!/usr/bin/env python3
"""The engine's system simulation: eng_top (tools/gen_engine.py) with every block's HLS RTL, its eight AXI masters
served by memory models, its five control ports driven as the host will drive them, on a sub-box that
tb_engine --dump wrote (the HBM regions and the C model's results).

Usage: gen_tb_eng.py <hls_out dir> <dump dir> <out dir> [stall%]
Writes <out dir>/tb_eng.sv and run.tcl (vivado -mode batch -source run.tcl: a project in <out dir>/proj, xsim).
The testbench writes n to eng_ctl, the halves' and eng_wr's and eng_rd's registers, starts s1, s0, eng_wr, eng_rd,
waits for eng_wr's done, and compares every result word with the C model's. With stall% > 0 the memories answer with
random gaps (that many percent of cycles).
"""
import os
import re
import sys

REGIONS = ["FA", "FB", "FC", "GZ", "GH", "MAT", "KA", "KB", "KC"]


def regmap(vdir, top):
    txt = open(os.path.join(vdir, top + "_control_s_axi.v")).read()
    out = {}
    for m in re.finditer(r"// (0x[0-9a-f]+) : Data signal of (\w+)", txt):
        out.setdefault(m.group(2), []).append(int(m.group(1), 16))
    return out


def main():
    hls, dump, out = sys.argv[1:4]
    stall = int(sys.argv[4]) if len(sys.argv) > 4 else 0
    os.makedirs(out, exist_ok=True)
    par = {}
    for line in open(os.path.join(dump, "params.txt")):
        k, *v = line.split()
        par[k] = [int(x) for x in v]
    n, nv, flags = par["n"][0], par["nv"][0], par["flags"][0]
    words = {r: sum(1 for _ in open(os.path.join(dump, ("exp_" if r[0] == "K" else "") + r.lower() + ".hex")))
             for r in REGIONS}
    base = {r: (k + 1) << 32 for k, r in enumerate(REGIONS)}
    v = lambda t: os.path.join(hls, t + "_n1", "hls", "syn", "verilog")
    R = {"rd": regmap(v("eng_rd"), "eng_rd"), "wr": regmap(v("eng_wr"), "eng_wr"),
         "s0": regmap(v("part_comb_s0"), "part_comb_s0"), "s1": regmap(v("part_comb_s1"), "part_comb_s1")}

    root = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    W = []   # (port, address, 32-bit value)

    def w64(port, name, val):
        a = R[port][name]
        W.append((port, a[0], val & 0xFFFFFFFF))
        W.append((port, a[1], val >> 32))

    W.append(("E", 0x10, n))
    W.append(("S1", R["s1"]["n"][0], n))
    W += [("S0", R["s0"]["n"][0], n), ("S0", R["s0"]["flags"][0], flags)]
    P = [par["sigma"][0], par["sigmain"][0], par["eta"][0], par["chiFloor"][0]]
    for k, a in enumerate(R["s0"]["P"]):
        W.append(("S0", a, (P[k // 2] >> (32 * (k % 2))) & 0xFFFFFFFF))
    for r, name in (("KA", "ka_r"), ("KB", "kb_r"), ("KC", "kc_r")):
        for k, a in enumerate(R["wr"][name]):
            W.append(("WR", a, (base[r] >> (32 * k)) & 0xFFFFFFFF))
    W.append(("WR", R["wr"]["n"][0], n))
    for r, name in (("FA", "fa"), ("FB", "fb"), ("FC", "fc"), ("GZ", "gz"), ("GH", "gh_r"), ("MAT", "mat")):
        for k, a in enumerate(R["rd"][name]):
            W.append(("RD", a, (base[r] >> (32 * k)) & 0xFFFFFFFF))
    W += [("RD", R["rd"]["n"][0], n), ("RD", R["rd"]["nv"][0], nv), ("RD", R["rd"]["flags"][0], flags)]

    T = ["`timescale 1ns / 1ps", "",
         "// an AXI4 slave memory of 512-bit words at BASE (INCR bursts; one burst at a time; random gaps)",
         "module axi_mem #(parameter longint BASE = 0, parameter integer WORDS = 1, parameter STALL = 0) (",
         "  input wire clk, input wire rst_n,",
         "  input wire [63:0] araddr, input wire [7:0] arlen, input wire arvalid, output reg arready,",
         "  output reg [511:0] rdata, output reg rlast, output reg rvalid, input wire rready,",
         "  input wire [63:0] awaddr, input wire [7:0] awlen, input wire awvalid, output reg awready,",
         "  input wire [511:0] wdata, input wire [63:0] wstrb, input wire wlast, input wire wvalid, output reg wready,",
         "  output reg bvalid, input wire bready, output reg [31:0] errors);",
         "  reg [511:0] mem [0:WORDS-1];",
         "  longint ra, wa; integer rl, wl; reg rbusy, wbusy;",
         "  function automatic integer idx(longint a); idx = (a - BASE) >> 6; endfunction",
         "  always @(posedge clk) begin",
         "    if (!rst_n) begin arready <= 0; rvalid <= 0; rlast <= 0; awready <= 0; wready <= 0; bvalid <= 0;",
         "      rbusy <= 0; wbusy <= 0; errors <= 0; end",
         "    else begin",
         "      arready <= !rbusy && !arready && arvalid;",
         "      if (arvalid && arready) begin rbusy <= 1; ra = araddr; rl = arlen; end",
         "      if (rvalid && rready) begin rvalid <= 0; if (rlast) rbusy <= 0; end",
         "      if (rbusy && (!rvalid || rready) && !(rvalid && rready && rlast) && ($urandom % 100 >= STALL)) begin",
         "        if (idx(ra) < 0 || idx(ra) >= WORDS) begin errors <= errors + 1; rdata <= 0; end",
         "        else rdata <= mem[idx(ra)];",
         "        rvalid <= 1; rlast <= rl == 0; ra = ra + 64; rl = rl - 1;",
         "      end",
         "      awready <= !wbusy && !awready && awvalid;",
         "      if (awvalid && awready) begin wbusy <= 1; wa = awaddr; wl = awlen; end",
         "      wready <= wbusy && !bvalid && ($urandom % 100 >= STALL);",
         "      if (wvalid && wready) begin",
         "        if (idx(wa) < 0 || idx(wa) >= WORDS || wstrb != {64{1'b1}}) errors <= errors + 1;",
         "        else mem[idx(wa)] <= wdata;",
         "        wa = wa + 64; if (wlast) begin bvalid <= 1; wready <= 0; end",
         "      end",
         "      if (bvalid && bready) begin bvalid <= 0; wbusy <= 0; end",
         "    end",
         "  end",
         "endmodule", "",
         "module tb_eng;",
         "  reg clk = 0, rst_n = 0;",
         "  always #1.4285 clk = !clk;   // 350 MHz",
         ]
    for c in ["E", "RD", "WR", "S0", "S1"]:
        T += [f"  reg [11:0] {c}_awaddr = 0, {c}_araddr = 0; reg {c}_awvalid = 0, {c}_wvalid = 0, {c}_bready = 1, "
              f"{c}_arvalid = 0, {c}_rready = 1;",
              f"  reg [31:0] {c}_wdata = 0; wire {c}_awready, {c}_wready, {c}_bvalid, {c}_arready, {c}_rvalid; "
              f"wire [1:0] {c}_bresp, {c}_rresp; wire [31:0] {c}_rdata;"]
    for r in REGIONS:
        T += [f"  wire [63:0] {r}_araddr, {r}_awaddr; wire [7:0] {r}_arlen, {r}_awlen; wire [511:0] {r}_rdata, {r}_wdata; "
              f"wire [63:0] {r}_wstrb; wire [31:0] {r}_err;",
              f"  wire {r}_arvalid, {r}_arready, {r}_rlast, {r}_rvalid, {r}_rready, {r}_awvalid, {r}_awready, {r}_wlast, "
              f"{r}_wvalid, {r}_wready, {r}_bvalid, {r}_bready;",
              f"  axi_mem #(.BASE(64'h{base[r]:x}), .WORDS({words[r]}), .STALL({stall})) mem_{r} (.clk(clk), .rst_n(rst_n), "
              f".araddr({r}_araddr), .arlen({r}_arlen), .arvalid({r}_arvalid), .arready({r}_arready), .rdata({r}_rdata), "
              f".rlast({r}_rlast), .rvalid({r}_rvalid), .rready({r}_rready), .awaddr({r}_awaddr), .awlen({r}_awlen), "
              f".awvalid({r}_awvalid), .awready({r}_awready), .wdata({r}_wdata), .wstrb({r}_wstrb), .wlast({r}_wlast), "
              f".wvalid({r}_wvalid), .wready({r}_wready), .bvalid({r}_bvalid), .bready({r}_bready), .errors({r}_err));"]
    conn = [".clk(clk)", ".rst_n(rst_n)"]
    for c in ["E", "RD", "WR", "S0", "S1"]:
        for s in ["awaddr", "awvalid", "awready", "wdata", "wvalid", "wready", "bresp", "bvalid", "bready", "araddr",
                  "arvalid", "arready", "rdata", "rresp", "rvalid", "rready"]:
            conn.append(f".M_CTL_{c}_{s}({c}_{s})")
        conn.append(f".M_CTL_{c}_wstrb(4'hf)")
    for r in REGIONS:
        for s in ["araddr", "arlen", "arvalid", "arready", "rdata", "rlast", "rvalid", "rready", "awaddr", "awlen",
                  "awvalid", "awready", "wdata", "wstrb", "wlast", "wvalid", "wready", "bvalid", "bready"]:
            conn.append(f".S_HBM_{r}_{s}({r}_{s})")
        for s, val in [("rresp", "2'b00"), ("rid", "1'b0"), ("bresp", "2'b00"), ("bid", "1'b0")]:
            conn.append(f".S_HBM_{r}_{s}({val})")
        for s in ["arsize", "arburst", "arlock", "arcache", "arprot", "arqos", "arid", "awsize", "awburst", "awlock",
                  "awcache", "awprot", "awqos", "awid"]:
            conn.append(f".S_HBM_{r}_{s}()")
    T.append("  eng_top dut (" + ", ".join(conn) + ");")
    T += ["  task automatic wr32(input string p, input [11:0] a, input [31:0] d);",
          "    case (p)"]
    for c in ["E", "RD", "WR", "S0", "S1"]:
        T += [f"      \"{c}\": begin @(negedge clk); {c}_awaddr = a; {c}_wdata = d; {c}_awvalid = 1; {c}_wvalid = 1;",
              f"        fork begin wait ({c}_awready); @(negedge clk); {c}_awvalid = 0; end "
              f"begin wait ({c}_wready); @(negedge clk); {c}_wvalid = 0; end join",
              f"        wait ({c}_bvalid); @(negedge clk); end"]
    T += ["    endcase", "  endtask",
          "  task automatic rd32(input string p, input [11:0] a, output [31:0] d);",
          "    case (p)"]
    for c in ["E", "RD", "WR", "S0", "S1"]:
        T += [f"      \"{c}\": begin @(negedge clk); {c}_araddr = a; {c}_arvalid = 1; wait ({c}_arready); @(negedge clk); "
              f"{c}_arvalid = 0; wait ({c}_rvalid); d = {c}_rdata; @(negedge clk); end"]
    T += ["    endcase", "  endtask",
          f"  reg [511:0] exp_ka [0:{words['KA'] - 1}], exp_kb [0:{words['KB'] - 1}], exp_kc [0:{words['KC'] - 1}];",
          "  integer cyc = 0, t0 = 0, bad, i; reg [31:0] st;",
          "  always @(posedge clk) cyc <= cyc + 1;",
          "  // deadlock probe: words into (s) and out of (m) every channel; no transfer for 2000 cycles: print, stop",
          "  integer last_move = 0;"]
    xs = re.findall(r"^\s*xing #\(.*?\)\)\s+(\w+)\s*\(", open(os.path.join(root, "hls/rhs/rtl/eng_top.v")).read(), re.M)
    for x in xs:
        T += [f"  integer ns_{x} = 0, nm_{x} = 0;",
              f"  always @(posedge clk) begin if (dut.{x}.s_tvalid && dut.{x}.s_tready) begin ns_{x} <= ns_{x} + 1; "
              f"last_move <= cyc; end if (dut.{x}.m_tvalid && dut.{x}.m_tready) nm_{x} <= nm_{x} + 1; end"]
    T += ["  task automatic dump_counts;"]
    for x in xs:
        T.append(f"    $display(\"TB_ENG: %-24s in %6d out %6d  s_valid %b s_ready %b m_valid %b m_ready %b\", "
                 f"\"{x}\", ns_{x}, nm_{x}, dut.{x}.s_tvalid, dut.{x}.s_tready, dut.{x}.m_tvalid, dut.{x}.m_tready);")
    T += ["  endtask",
          "  always @(posedge clk) if (rst_n && t0 > 0 && cyc - last_move > 2000 && cyc - t0 > 3000) begin",
          "    $display(\"TB_ENG: DEADLOCK: no channel moved since cycle %0d (now %0d)\", last_move - t0, cyc - t0);",
          "    dump_counts; $finish; end",
          "  initial begin"]
    for r in REGIONS:
        f = os.path.join(os.path.abspath(dump), r.lower() + ".hex")
        if r[0] != "K":
            T.append(f"    $readmemh(\"{f}\", mem_{r}.mem);")
    for r in ("KA", "KB", "KC"):
        T.append(f"    $readmemh(\"{os.path.join(os.path.abspath(dump), 'exp_' + r.lower() + '.hex')}\", exp_{r.lower()});")
    T.append("    repeat (40) @(posedge clk); rst_n = 1; repeat (80) @(posedge clk);")
    for p, a, d in W:
        T.append(f"    wr32(\"{p}\", 12'h{a:x}, 32'h{d:x});")
    T += ["    t0 = cyc;",
          "    wr32(\"S1\", 12'h0, 32'h1); wr32(\"S0\", 12'h0, 32'h1); wr32(\"WR\", 12'h0, 32'h1); wr32(\"RD\", 12'h0, 32'h1);",
          "    st = 0;",
          f"    while (!st[1] && cyc - t0 < {200000 + 40 * words['KA']}) begin repeat (200) @(posedge clk); rd32(\"WR\", 12'h0, st); "
          "if ((cyc - t0) % 5000 < 210) $display(\"TB_ENG: cycle %0d, %0t\", cyc - t0, $time); end",
          "    if (!st[1]) begin $display(\"TB_ENG: TIMEOUT after %0d cycles (eng_wr not done)\", cyc - t0); $finish; end",
          "    $display(\"TB_ENG: eng_wr done after %0d cycles\", cyc - t0);",
          "    dump_counts;",
          "    bad = 0;",
          f"    for (i = 0; i < {words['KA']}; i++) begin",
          "      if (mem_KA.mem[i] !== exp_ka[i]) begin bad++; if (bad < 6) $display(\"TB_ENG: ka[%0d] %h, expected %h\", i, mem_KA.mem[i], exp_ka[i]); end",
          "      if (mem_KB.mem[i] !== exp_kb[i]) begin bad++; if (bad < 6) $display(\"TB_ENG: kb[%0d] differs\", i); end",
          "      if (mem_KC.mem[i] !== exp_kc[i]) begin bad++; if (bad < 6) $display(\"TB_ENG: kc[%0d] %h, expected %h\", i, mem_KC.mem[i], exp_kc[i]); end",
          "    end",
          "    $display(\"TB_ENG: %0d of %0d words differ; memory errors %0d %0d %0d %0d %0d %0d %0d %0d %0d; %s\", bad, "
          f"{3 * words['KA']}, FA_err, FB_err, FC_err, GZ_err, GH_err, MAT_err, KA_err, KB_err, KC_err, "
          "(bad == 0 && FA_err + FB_err + FC_err + GZ_err + GH_err + MAT_err + KA_err + KB_err + KC_err == 0) ? \"PASS\" : \"FAIL\");",
          "    $finish;",
          "  end",
          "endmodule", ""]
    open(os.path.join(out, "tb_eng.sv"), "w").write("\n".join(T))

    blocks = ["eng_rd", "eng_wr", "eng_node", "eng_win_c", "eng_win_p", "eng_win_t", "eng_unit_full", "eng_unit_d1",
              "eng_unit_plain", "part_comb_s0", "part_comb_s1"]
    tcl = [f"create_project -force proj {os.path.abspath(out)}/proj -part xcv80-lsva4737-2MHP-e-S",
           "set_property target_language Verilog [current_project]"]
    for b in blocks:
        d = v(b) if False else os.path.join(os.path.abspath(hls), b + "_n1", "hls", "syn", "verilog")
        tcl += [f"foreach f [glob -nocomplain {d}/*_ip.tcl] {{ source $f }}",
                f"add_files -norecurse [glob {d}/*.v]",
                f"foreach f [glob -nocomplain {d}/*.dat] {{ add_files -norecurse $f }}"]
    tcl += [f"add_files -norecurse [list {root}/hls/rhs/rtl/eng_top.v {root}/hls/rhs/rtl/eng_lib.v {root}/hls/rhs/rtl/xing.v]",
            f"add_files -fileset sim_1 -norecurse {os.path.abspath(out)}/tb_eng.sv",
            "set_property top tb_eng [get_filesets sim_1]",
            "set_property -name {xsim.simulate.runtime} -value {all} -objects [get_filesets sim_1]",
            "set_property -name {xsim.elaborate.debug_level} -value {off} -objects [get_filesets sim_1]",
            "set_property -name {xsim.elaborate.mt_level} -value {off} -objects [get_filesets sim_1]",   # memory
            "generate_target simulation [get_ips]",
            "launch_simulation",
            "puts \"run: simulation done\""]
    open(os.path.join(out, "run.tcl"), "w").write("\n".join(tcl) + "\n")
    print(f"gen_tb_eng: {out}: n {n}, {len(W)} register writes, result words {3 * words['KA']}, stall {stall}%")


if __name__ == "__main__":
    main()
