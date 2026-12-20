#!/usr/bin/env python3
"""The RHS engine's Verilog top for the 350 MHz full-chip build (hls/rhs/engine.cpp), and its floorplan.

Usage: gen_engine.py <hls_out dir> <fifo_depths.h> <out eng_top.v> <out floorplan .tcl>

Every block is its own HLS top (engine.cpp; part_comb_s0/s1 from parts.cpp), synthesized once per kind. This top
joins them so that the design has no long combinational wire and no control net across the chip:
  - every stream between two blocks is an xing channel (rtl/xing.v): registers on both ends, flow by credits, its
    word sent in K beats; S - 2 middle register stages each way, two for every SLR boundary it crosses;
  - n (the box side) reaches the blocks without a control interface from eng_ctl through a register in each SLR
    (a false path from eng_ctl: n is written only while the engine is idle) and one register per block;
  - the reset reaches each SLR through three registers and each block through two more;
  - every AXI path (the five AXI4-Lite control ports from the shell, the nine AXI4 masters to the NoC) runs through
    skid-buffer stages (rtl/eng_lib.v chpipe): two, plus two for every SLR boundary between the shell's side (SLR0)
    and the block.
Each block, and each channel's source and destination half, goes in its SLR's pblock (the floorplan); the middle
stages are free to sit at the boundaries.

The top's AXI ports carry the names the block design's wrapper gives the exported interfaces (add_eng.tcl):
M_CTL_E/RD/WR/S0/S1_<signal> (AXI4-Lite, from the shell) and S_HBM_<FA|FB|FC|GZ|GH|MAT|KA|KB|KC>_<signal> (AXI4, to the
NoC), so hw/v80/gen_top.py --engine joins them by name.
"""
import math
import os
import re
import sys

NW = 23                       # windowed fields on the card (BSSN_NPH=1): slots 0–20, 30, 31
# window kind (C: cross differences, P: plain, T: cross and the β tap) and unit kind, per field (rhs_top.cpp WFIELDS)
WIN = "C C C C C C C P P P P P P P P P P C T T T C P".split()
UNIT = ("full full full full full full full d1 plain plain plain plain plain plain d1 d1 d1 full full full full full "
        "plain").split()
# SLR of each field's window and unit: β (18–20) with eng_node and the HBM side in SLR0; combine's halves s0 in SLR1,
# s1 in SLR2 (Measurement 18's layout, one SLR up); six FULL units in SLR0, three in each other SLR
SLR_FIELD = {**{w: 0 for w in (0, 1, 2, 7, 14, 15, 16, 18, 19, 20)},
             **{w: 1 for w in (3, 4, 5, 8, 9, 10, 11)},
             **{w: 2 for w in (6, 17, 21, 12, 13, 22)}}
SLR_BLOCK = {"rd": 0, "wr": 0, "node": 0, "ctl": 0, "s0": 1, "s1": 2}
# bypass depth of each stream (rhs_top.cpp's STREAM depths; FD_* for the halves' crossing streams)
DEPTH = {"in": 64, "ln": 8, "nd": 8, "d": 8, "tap": 8, "gin": 8, "min": 8, "mtin": 128, "cin": 128, "out": 64, "hout": 64}
FD = {"x_d_chr": "FD_D_CHR", "x_d_ric": "FD_D_RIC", "x_d_dda": "FD_D_DDA", "x_v_chr": "FD_V_CHR", "x_v_ric": "FD_V_RIC",
      "x_v_dda": "FD_V_DDA", "x_l_ric": "FD_L_RIC", "x_l_dda": "FD_L_DDA", "x_c_kb": "FD_C_KB", "x_r_fin": "FD_R_FIN",
      "x_dd_fin": "FD_DD_FIN"}
CTL = {"E": "ctl", "RD": "rd", "WR": "wr", "S0": "s0", "S1": "s1"}
HBM_RD = {"FA": "ga", "FB": "gb", "FC": "gc", "GZ": "gg", "GH": "gh", "MAT": "gm"}
HBM_WR = {"KA": "ka", "KB": "kb", "KC": "kc"}


def ports(path, top):
    """{name: (direction, width)} of a module's ports, the HLS parameters resolved"""
    txt = open(path).read()
    params = dict(re.findall(r"parameter\s+(\w+)\s*=\s*([^;]+);", txt))
    out = {}
    body = txt[txt.index("module " + top):]
    for m in re.finditer(r"^\s*(input|output)\s+(?:wire\s+|reg\s+)?(\[[^\]]+\]\s*)?(\w+)\s*;", body, re.M):
        d, w, n = m.group(1), m.group(2), m.group(3)
        width = 1
        if w:
            w = w.strip()
            for k, v in params.items():
                w = re.sub(r"\b%s\b" % k, "(%s)" % v.strip(), w)
            hi, lo = w.strip("[] ").split(":")
            width = int(eval(hi)) - int(eval(lo)) + 1
        out[n] = (d, width)
    return out


def pow2(x):
    return 1 << math.ceil(math.log2(x))


def main():
    hls, fdh, vout, tout = sys.argv[1:5]
    fd = {k: int(v) for k, v in re.findall(r"#define (FD_\w+) (\d+)", open(fdh).read())}
    mods = {}

    def module(top):
        if top not in mods:
            mods[top] = ports(os.path.join(hls, top + "_n1", "hls", "syn", "verilog", top + ".v"), top)
        return mods[top]

    # ---- the blocks: instance -> (module, SLR)
    B = {"rd": ("eng_rd", 0), "wr": ("eng_wr", 0), "node": ("eng_node", 0), "s0": ("part_comb_s0", 1),
         "s1": ("part_comb_s1", 2)}
    for w in range(NW):
        B[f"win{w}"] = ("eng_win_" + WIN[w].lower(), SLR_FIELD[w])
        B[f"unit{w}"] = ("eng_unit_" + UNIT[w], SLR_FIELD[w])
    slr = {i: s for i, (m, s) in B.items()}
    slr["ctl"] = 0

    def sport(inst, base):
        """the stream port of a block: base, or base_r (HLS renames C++ keywords such as in)"""
        p = module(B[inst][0])
        for b in (base, base + "_r"):
            if b + "_TDATA" in p:
                return b, p[b + "_TDATA"][1]
        sys.exit(f"gen_engine: {inst} ({B[inst][0]}) has no stream {base}")

    # ---- the streams: (producer, port, consumer, port, depth key)
    S = []
    for w in range(NW):
        S += [("rd", f"in_{w}", f"win{w}", "in", "in"), (f"win{w}", "out", f"unit{w}", "l", "ln"),
              ("node", f"nout_{w}", f"unit{w}", "nd", "nd"), (f"unit{w}", "d", "s0", f"din_{w}", "d"),
              ("s0", f"out_{w}", "wr", f"out_{w}", "out")]
    for a in range(3):
        S.append((f"win{18 + a}", "tap", "node", f"btap_{a}", "tap"))
    S += [("rd", "gin", "node", "gin", "gin"), ("rd", "min", "node", "min", "min"), ("rd", "mtin", "s0", "mtin", "mtin"),
          ("node", "cout", "s0", "cin", "cin"), ("s0", "hout", "wr", "hout", "hout")]
    for n, (d, _) in module("part_comb_s0").items():
        m = re.match(r"(x_\w+?)_TDATA$", n)
        if m:
            b = m.group(1)
            key = re.sub(r"_\d+$", "", b)
            S.append(("s0", b, "s1", b, key) if d == "output" else ("s1", b, "s0", b, key))

    L = ["// Generated by tools/gen_engine.py: do not edit.", "`timescale 1ns / 1ps", "`default_nettype none",
         "module eng_top ("]
    P = ["  input  wire clk", "  input  wire rst_n"]
    lite = [("awaddr", "in", 12), ("awvalid", "in", 1), ("awready", "out", 1), ("wdata", "in", 32), ("wstrb", "in", 4),
            ("wvalid", "in", 1), ("wready", "out", 1), ("bresp", "out", 2), ("bvalid", "out", 1), ("bready", "in", 1),
            ("araddr", "in", 12), ("arvalid", "in", 1), ("arready", "out", 1), ("rdata", "out", 32), ("rresp", "out", 2),
            ("rvalid", "out", 1), ("rready", "in", 1)]
    for c in CTL:
        for s, d, wd in lite:
            P.append(f"  {'input ' if d == 'in' else 'output'} wire {f'[{wd - 1}:0] ' if wd > 1 else ''}M_CTL_{c}_{s}")
    full_r = [("araddr", "out", 64), ("arlen", "out", 8), ("arsize", "out", 3), ("arburst", "out", 2), ("arlock", "out", 1),
              ("arcache", "out", 4), ("arprot", "out", 3), ("arqos", "out", 4), ("arid", "out", 1), ("arvalid", "out", 1),
              ("arready", "in", 1), ("rdata", "in", 512), ("rresp", "in", 2), ("rlast", "in", 1), ("rid", "in", 1),
              ("rvalid", "in", 1), ("rready", "out", 1)]
    full_w = [("awaddr", "out", 64), ("awlen", "out", 8), ("awsize", "out", 3), ("awburst", "out", 2), ("awlock", "out", 1),
              ("awcache", "out", 4), ("awprot", "out", 3), ("awqos", "out", 4), ("awid", "out", 1), ("awvalid", "out", 1),
              ("awready", "in", 1), ("wdata", "out", 512), ("wstrb", "out", 64), ("wlast", "out", 1), ("wvalid", "out", 1),
              ("wready", "in", 1), ("bresp", "in", 2), ("bid", "in", 1), ("bvalid", "in", 1), ("bready", "out", 1)]
    for h in list(HBM_RD) + list(HBM_WR):
        sigs = full_r + full_w   # every port has both halves; the unused half is idle
        for s, d, wd in sigs:
            P.append(f"  {'input ' if d == 'in' else 'output'} wire {f'[{wd - 1}:0] ' if wd > 1 else ''}S_HBM_{h}_{s}")
    L.append(",\n".join(P))
    L.append(");")

    # ---- reset and n, per SLR
    L += ["  // the reset: three registers to each SLR, two more to each block",
          "  (* shreg_extract = \"no\", max_fanout = 64 *) reg [2:0] rsr0, rsr1, rsr2;",
          "  always @(posedge clk) begin rsr0 <= {rsr0[1:0], rst_n}; rsr1 <= {rsr1[1:0], rst_n}; "
          "rsr2 <= {rsr2[1:0], rst_n}; end",
          "  wire [2:0] rst_slr = {rsr2[2], rsr1[2], rsr0[2]};",
          "  wire [31:0] n_q;",
          "  // n: eng_ctl's register -> one register in each SLR (a false path, floorplan file) -> one per block",
          "  (* dont_touch = \"true\" *) reg [31:0] n_slr0, n_slr1, n_slr2;",
          "  always @(posedge clk) begin n_slr0 <= n_q; n_slr1 <= n_q; n_slr2 <= n_q; end",
          ""]

    def rst_of(inst):
        return f"rst_{inst}[1]"

    insts = list(B) + ["ctl"]
    for i in insts:
        L.append(f"  (* shreg_extract = \"no\", max_fanout = 256 *) reg [1:0] rst_{i}; "
                 f"always @(posedge clk) rst_{i} <= {{rst_{i}[0], rst_slr[{slr[i]}]}};")
    L.append("")

    # ---- the channels
    used = {i: set() for i in B}
    xings = []
    for (pi, pp, ci, cp, key) in S:
        pb, w = sport(pi, pp)
        cb, w2 = sport(ci, cp)
        if w != w2:
            sys.exit(f"gen_engine: {pi}.{pb} is {w} bits, {ci}.{cb} {w2}")
        dist = abs(slr[pi] - slr[ci])
        s = 2 + 2 * dist
        k = 4 if w >= 512 else 2
        depth = fd[FD[key]] if key in FD else DEPTH[key]
        d = max(16, pow2(depth + 8 + 2 * s + k))
        name = f"x_{pi}_{pb}"
        xings.append((name, pi, ci))
        used[pi].add(pb)
        used[ci].add(cb)
        L += [f"  wire [{w - 1}:0] {pi}_{pb}_TDATA, {ci}_{cb}_TDATA; wire {pi}_{pb}_TVALID, {pi}_{pb}_TREADY, "
              f"{ci}_{cb}_TVALID, {ci}_{cb}_TREADY;",
              f"  xing #(.W({w}), .K({k}), .S({s}), .D({d})) {name} (.clk(clk), .rst_n({rst_of(pi)}), "
              f".s_tdata({pi}_{pb}_TDATA), .s_tvalid({pi}_{pb}_TVALID), .s_tready({pi}_{pb}_TREADY), "
              f".m_tdata({ci}_{cb}_TDATA), .m_tvalid({ci}_{cb}_TVALID), .m_tready({ci}_{cb}_TREADY));"]
    L.append("")

    # ---- the AXI paths
    def pipe(name, ns, rstx, fwd, back, vf, rf, vb, rb):
        """a chpipe: fields fwd (list of (from, to, width)) travel with valid vf -> vb; ready rb travels back to rf"""
        w = sum(x[2] for x in fwd)
        src = "{" + ", ".join(x[0] for x in fwd) + "}"
        L.append(f"  wire [{w - 1}:0] {name}_d;")
        L.append(f"  chpipe #(.W({w}), .NS({ns})) {name} (.clk(clk), .rst_n({rstx}), .s_data({src}), .s_valid({vf}), "
                 f".s_ready({rf}), .m_data({name}_d), .m_valid({vb}), .m_ready({rb}));")
        o = w
        for f, t, wd in fwd:
            o -= wd
            L.append(f"  assign {t} = {name}_d[{o + wd - 1}:{o}];")

    # AXI4-Lite from the shell (SLR0) to each block's control port
    for c, inst in CTL.items():
        ns = 2 + 2 * slr[inst]
        if inst == "ctl":
            tgt = {s: f"ctl_{s}" for s, _, _ in lite}
            aw = 12
        else:
            pm = module(B[inst][0])
            aw = pm["s_axi_control_AWADDR"][1]
            tgt = {s: f"{inst}_c_{s}" for s, _, _ in lite}
        for s, d, wd in lite:
            ww = aw if s in ("awaddr", "araddr") else wd
            L.append(f"  wire {f'[{ww - 1}:0] ' if ww > 1 else ''}{tgt[s]};")
        mp = f"M_CTL_{c}_"
        r = f"rst_{inst}[1]"
        pipe(f"p_{inst}_aw", ns, r, [(f"{mp}awaddr[{aw - 1}:0]", tgt["awaddr"], aw)], [], f"{mp}awvalid", f"{mp}awready",
             tgt["awvalid"], tgt["awready"])
        pipe(f"p_{inst}_w", ns, r, [(f"{mp}wdata", tgt["wdata"], 32), (f"{mp}wstrb", tgt["wstrb"], 4)], [], f"{mp}wvalid",
             f"{mp}wready", tgt["wvalid"], tgt["wready"])
        pipe(f"p_{inst}_b", ns, r, [(tgt["bresp"], f"{mp}bresp", 2)], [], tgt["bvalid"], tgt["bready"], f"{mp}bvalid",
             f"{mp}bready")
        pipe(f"p_{inst}_ar", ns, r, [(f"{mp}araddr[{aw - 1}:0]", tgt["araddr"], aw)], [], f"{mp}arvalid", f"{mp}arready",
             tgt["arvalid"], tgt["arready"])
        pipe(f"p_{inst}_r", ns, r, [(tgt["rdata"], f"{mp}rdata", 32), (tgt["rresp"], f"{mp}rresp", 2)], [],
             tgt["rvalid"], tgt["rready"], f"{mp}rvalid", f"{mp}rready")
    L.append("")

    # AXI4 masters to the NoC (eng_rd's five, eng_wr's three), two stages each way
    hbm_conn = {}
    for h, (inst, b) in [(h, ("rd", b)) for h, b in HBM_RD.items()] + [(h, ("wr", b)) for h, b in HBM_WR.items()]:
        pm = module(B[inst][0])
        pre = f"m_axi_{b}_"
        loc = f"{inst}_{b}_"
        conn = {}
        for n, (d, wd) in pm.items():
            if n.startswith(pre):
                conn[n] = loc + n[len(pre):]
                L.append(f"  wire {f'[{wd - 1}:0] ' if wd > 1 else ''}{loc}{n[len(pre):]};")
        hbm_conn[(inst, b)] = conn
        hp = f"S_HBM_{h}_"
        r = f"rst_{inst}[1]"
        if h in HBM_RD:
            pipe(f"p_{h}_ar", 2, r, [(f"{loc}ARADDR", f"{hp}araddr", 64), (f"{loc}ARLEN", f"{hp}arlen", 8),
                                     (f"{loc}ARSIZE", f"{hp}arsize", 3), (f"{loc}ARBURST", f"{hp}arburst", 2),
                                     (f"{loc}ARLOCK[0]", f"{hp}arlock", 1), (f"{loc}ARCACHE", f"{hp}arcache", 4),
                                     (f"{loc}ARPROT", f"{hp}arprot", 3), (f"{loc}ARQOS", f"{hp}arqos", 4),
                                     (f"{loc}ARID", f"{hp}arid", 1)], [],
                 f"{loc}ARVALID", f"{loc}ARREADY", f"{hp}arvalid", f"{hp}arready")
            pipe(f"p_{h}_r", 2, r, [(f"{hp}rdata", f"{loc}RDATA", 512), (f"{hp}rresp", f"{loc}RRESP", 2),
                                    (f"{hp}rlast", f"{loc}RLAST", 1), (f"{hp}rid", f"{loc}RID", 1)], [],
                 f"{hp}rvalid", f"{hp}rready", f"{loc}RVALID", f"{loc}RREADY")
            L += [f"  assign {hp}awaddr = 0, {hp}awlen = 0, {hp}awsize = 0, {hp}awburst = 0, {hp}awlock = 0, "
                  f"{hp}awcache = 0, {hp}awprot = 0, {hp}awqos = 0, {hp}awid = 0, {hp}awvalid = 1'b0, {hp}wdata = 0, "
                  f"{hp}wstrb = 0, {hp}wlast = 1'b0, {hp}wvalid = 1'b0, {hp}bready = 1'b1;",
                  f"  assign {loc}AWREADY = 1'b0, {loc}WREADY = 1'b0, {loc}BVALID = 1'b0, {loc}BRESP = 0, {loc}BID = 0, "
                  f"{loc}BUSER = 0, {loc}RUSER = 0;"]
        else:
            pipe(f"p_{h}_aw", 2, r, [(f"{loc}AWADDR", f"{hp}awaddr", 64), (f"{loc}AWLEN", f"{hp}awlen", 8),
                                     (f"{loc}AWSIZE", f"{hp}awsize", 3), (f"{loc}AWBURST", f"{hp}awburst", 2),
                                     (f"{loc}AWLOCK[0]", f"{hp}awlock", 1), (f"{loc}AWCACHE", f"{hp}awcache", 4),
                                     (f"{loc}AWPROT", f"{hp}awprot", 3), (f"{loc}AWQOS", f"{hp}awqos", 4),
                                     (f"{loc}AWID", f"{hp}awid", 1)], [],
                 f"{loc}AWVALID", f"{loc}AWREADY", f"{hp}awvalid", f"{hp}awready")
            pipe(f"p_{h}_w", 2, r, [(f"{loc}WDATA", f"{hp}wdata", 512), (f"{loc}WSTRB", f"{hp}wstrb", 64),
                                    (f"{loc}WLAST", f"{hp}wlast", 1)], [],
                 f"{loc}WVALID", f"{loc}WREADY", f"{hp}wvalid", f"{hp}wready")
            pipe(f"p_{h}_b", 2, r, [(f"{hp}bresp", f"{loc}BRESP", 2), (f"{hp}bid", f"{loc}BID", 1)], [],
                 f"{hp}bvalid", f"{hp}bready", f"{loc}BVALID", f"{loc}BREADY")
            L += [f"  assign {hp}araddr = 0, {hp}arlen = 0, {hp}arsize = 0, {hp}arburst = 0, {hp}arlock = 0, "
                  f"{hp}arcache = 0, {hp}arprot = 0, {hp}arqos = 0, {hp}arid = 0, {hp}arvalid = 1'b0, {hp}rready = 1'b1;",
                  f"  assign {loc}ARREADY = 1'b0, {loc}RVALID = 1'b0, {loc}RDATA = 0, {loc}RRESP = 0, {loc}RLAST = 1'b0, "
                  f"{loc}RID = 0, {loc}RUSER = 0, {loc}BUSER = 0;"]
    L.append("")

    # ---- the blocks
    L.append("  eng_ctl ctl (.clk(clk), .rst_n(rst_ctl[1]), " + ", ".join(f".{s}(ctl_{s})" for s, _, _ in lite) +
             ", .n_q(n_q));")
    for i, (m, s) in B.items():
        pm = module(m)
        c = [".ap_clk(clk)", f".ap_rst_n(rst_{i}[1])"]
        done = {"ap_clk", "ap_rst_n"}
        if "n" in pm:
            L.append(f"  (* dont_touch = \"true\" *) reg [31:0] n_{i}; always @(posedge clk) n_{i} <= n_slr{s};")
            c.append(f".n(n_{i})")
            done.add("n")
        if "interrupt" in pm:
            c.append(".interrupt()")
            done.add("interrupt")
        for n in pm:
            if n.startswith("s_axi_control_"):
                c.append(f".{n}({i}_c_{n[len('s_axi_control_'):].lower()})")
                done.add(n)
        for (inst, b), conn in hbm_conn.items():
            if inst == i:
                for n, wn in conn.items():
                    c.append(f".{n}({wn})")
                    done.add(n)
        for b in sorted(used[i]):
            for x in ("TDATA", "TVALID", "TREADY"):
                c.append(f".{b}_{x}({i}_{b}_{x})")
                done.add(f"{b}_{x}")
        left = sorted(set(pm) - done)
        if left:
            sys.exit(f"gen_engine: {i} ({m}): ports left open: {left[:8]}")
        L.append(f"  {m} {i} (\n    " + ",\n    ".join(c) + "\n  );")
    L += ["endmodule", "`default_nettype wire", ""]
    open(vout, "w").write("\n".join(L))

    # ---- floorplan
    F = ["# Generated by tools/gen_engine.py: the engine's blocks in their SLRs, each channel's source half with its",
         "# producer and its destination half with its consumer (the middle stages are free); n's copies false-pathed.",
         "# ENG: the engine's instance path (fastdbl_top: eng).",
         "set ENG [expr {[info exists ::ENG] ? $::ENG : \"eng\"}]"]
    for k in range(3):
        F += [f"create_pblock pb_eng{k}", f"resize_pblock [get_pblocks pb_eng{k}] -add SLR{k}"]
    F += ["proc fp_cell {n} {", "  set c [get_cells -quiet $n]",
          "  if {[llength $c] != 1} { error \"floorplan: $n matches [llength $c] cells\" }", "  return $c", "}"]
    for i in insts:
        F.append(f"add_cells_to_pblock [get_pblocks pb_eng{slr[i]}] [fp_cell $ENG/{i}]")
    for name, pi, ci in xings:
        F.append(f"add_cells_to_pblock [get_pblocks pb_eng{slr[pi]}] [fp_cell $ENG/{name}/src]")
        F.append(f"add_cells_to_pblock [get_pblocks pb_eng{slr[ci]}] [fp_cell $ENG/{name}/dst]")
    F.append("set_false_path -from [get_cells $ENG/ctl/n_q_reg*] -to [get_cells $ENG/n_slr*_reg*]")
    F.append("puts \"FLOORPLAN engine: [llength [get_cells -of [get_pblocks pb_eng0]]] / "
             "[llength [get_cells -of [get_pblocks pb_eng1]]] / [llength [get_cells -of [get_pblocks pb_eng2]]] cells\"")
    open(tout, "w").write("\n".join(F) + "\n")
    cnt = {k: sum(1 for x in S if abs(slr[x[0]] - slr[x[2]]) == k) for k in range(3)}
    print(f"gen_engine: {vout}: {len(B) + 1} blocks, {len(S)} channels (within an SLR {cnt[0]}, across one boundary "
          f"{cnt[1]}, two {cnt[2]}), {len(CTL)} control ports, {len(HBM_RD) + len(HBM_WR)} AXI masters")


if __name__ == "__main__":
    main()
