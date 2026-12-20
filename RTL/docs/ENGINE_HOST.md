# Using the RHS engine from the host

This covers the 350 MHz engine + shell image (`hw/v80/project_eng.tcl`, 2026-12-20). It explains what to put in HBM, how
to start one evaluation of the right-hand side, and how a host solver uses that evaluation inside its time step.

> **Status (2026-12-20):** nothing here has run on silicon yet. The build is still in place and route. The layouts and
> registers below are the ones the system simulation (`tools/gen_tb_eng.py`) uses, and the C model checks the numbers
> bit for bit against the CPU vectors. Two things are still to confirm: the whole-engine RTL simulation with the
> deadlock fix, and back-to-back calls (see "Repeated calls").

## 1. What one call computes

For a grid of `n³` nodes (`n ≤ 128`), one call reads the state `u` and the per-node inputs from HBM. It writes `F(u)`,
the rate of change of every evolved field on the card, plus the Hamiltonian constraint, back to HBM.

- **On the card (23 fields):** solver slots 0–20 (χ, γ̃ij ×6, K, Ãij ×6, Γ̃i ×3, α, βi ×3) and, with the phantom field,
  slots 30–31 (φ, Π).
- **Not on the card:** the fluid (slots 21–29) and the phantom winding pair (slots 32–35). The host evolves those itself.
  For the fluid, the host also sends its sources (E, Sj, Sij) to the card.
- The engine treats its `n³` box as the whole grid. Nodes within 3 of a face get the solver's boundary treatment
  (`radiative!`, or the box's zeros with `F_BOX`), the same as the CPU solver.
- **Throughput:** 4 cycles a node at 350 MHz, so about 11.4 ns a node: 24 ms for 128³. A fill and drain of about
  3n² + 3n nodes is added at the start.

## 2. Memory map

Each region is one HBM pseudo-channel. The engine's port for that region reaches **only** its own 1 GB, so every buffer
the engine reads or writes must lie in `[base, base + 1 GB)`. The QDMA (memory-mapped queue; file offset = card address)
reaches the same addresses.

| Region | Port | HBM PC | Base address | Contents (one 64-byte word = 8 doubles) | Words |
|---|---|---|---|---|---|
| FA  | eng_rd | HBM1_PC0 | `0x40_8000_0000` | fields 0–7 of each node | N |
| FB  | eng_rd | HBM2_PC0 | `0x41_0000_0000` | fields 8–15 | N |
| FC  | eng_rd | HBM3_PC0 | `0x41_8000_0000` | fields 16–22 (lane 7 unused) | N |
| GZ  | eng_rd | HBM4_PC0 | `0x42_0000_0000` | the map, then gauge words 0–1 of each node | ⌈3n/2⌉ + 2N |
| MAT | eng_rd | HBM5_PC0 | `0x42_8000_0000` | the fluid's sources, 2 words a node (read only with `F_HYDRO`) | 2N |
| KA  | eng_wr | HBM6_PC0 | `0x43_0000_0000` | result: rates of fields 0–7 | N |
| KB  | eng_wr | HBM7_PC0 | `0x43_8000_0000` | result: rates of fields 8–15 | N |
| KC  | eng_wr | HBM8_PC0 | `0x44_0000_0000` | result: rates of fields 16–22, **ham in lane 7** | N |
| GH  | eng_rd | HBM9_PC0 | `0x44_8000_0000` | gauge word 2 of each node | N |

`N = n³`. Lane `c` of a word is bytes `8c … 8c+7`, a little-endian IEEE double. A plain `double[8]` in host memory is
one word.

**Node order:** `p = (k·n + j)·n + i`, with `i` (the x index) fastest. This is the solver's own order (`u[v·N + p]`).
The host only has to transpose from field-major to node-major.

## 3. Loading the state

### 3.1 Fields: FA, FB, FC (every stage)

Each node's 23 card fields are in a fixed order, called the *engine field index* `w`:

| w | 0 | 1–6 | 7 | 8–13 | 14–16 | 17 | 18–20 | 21 | 22 |
|---|---|---|---|---|---|---|---|---|---|
| solver slot | 0 χ | 1–6 γ̃ | 7 K | 8–13 Ã | 14–16 Γ̃ | 17 α | 18–20 β | 30 φ | 31 Π |

- FA word `p` = `w` 0–7.
- FB word `p` = `w` 8–15.
- FC word `p` = `w` 16–22, then a 0.

The `nv` register is the solver's variable count. A field whose slot is ≥ `nv` reads as 0, so without the phantom field
(`nv` ≤ 30) `w` 21–22 can be left as anything.

```c
// u: the solver's state, field-major, u[slot*N + p]
static const int SLOT[23] = {0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,30,31};
for (long p = 0; p < N; p++) {
  double a[8], b[8], c[8] = {0};
  for (int w = 0; w < 8; w++)  a[w]      = u[SLOT[w] * N + p];
  for (int w = 8; w < 16; w++) b[w - 8]  = SLOT[w] < nv ? u[SLOT[w] * N + p] : 0.0;
  for (int w = 16; w < 23; w++) c[w - 16] = SLOT[w] < nv ? u[SLOT[w] * N + p] : 0.0;
  memcpy(fa + 8 * p, a, 64); memcpy(fb + 8 * p, b, 64); memcpy(fc + 8 * p, c, 64);
}
// then DMA fa → FA, fb → FB, fc → FC (N·64 bytes each)
```

### 3.2 The map: start of GZ (once per grid)

There are `3n` entries: x indices 0…n−1, then y, then z. Each entry is the solver's 4 map doubles for that axis and
index: the coordinate X, 1/J, c2, and a fourth value that is copied but not read. Two entries go in each word, in lanes
0–3 and 4–7, so the map takes `⌈3n/2⌉` words.

```c
// map: the solver's map array, 4 doubles per (axis, index), axis-major (as tb_engine.cpp reads map.f64)
for (int e = 0; e < 3 * n; e++) memcpy(gz + 8 * (e >> 1) + 4 * (e & 1), map + 4 * e, 32);
```

### 3.3 Gauge terms: rest of GZ, and GH

These are 24 doubles a node (19 used). They depend only on the node's position, the mouth and ramp tables, and
σ, σ_in, η. They do not depend on the state, so the host computes them once per grid and again only when the mouths
or ramps change. `hls/rhs/gauge.h` is the C++ version of the solver's code (`gauge_node(X, mouths, ramps, sigma,
sigmain, eta, flags)`, the same operation order as Julia).

| q index | 0 | 1 | 2 | 3–5 | 6–8 | 9 | 10–12 | 13–15 | 16–18 | 19–23 |
|---|---|---|---|---|---|---|---|---|---|---|
| term | σ | gw | gΩ | gs | gv | K0 | Γ̃0 | β0 | tc | 0 |

- GZ word `B + 2p` = q 0–7, where `B = ⌈3n/2⌉`.
- GZ word `B + 2p + 1` = q 8–15.
- GH word `p` = q 16–23.

`tb_engine.cpp` (`dump`) builds exactly these words and is the reference for any host code.

### 3.4 Fluid sources: MAT (every stage, with `F_HYDRO` only)

Two words a node: word `2p` = E, Sx, Sy, Sz, Sxx, Sxy, Sxz, Syy; word `2p+1` = Syz, Szz, then 0. These are the same 10
values as the solver's `mat` array, in the same order. They come from the host's fluid state, so the host sends them
again for every stage. Without `F_HYDRO` the engine does not read MAT.

## 4. Registers

Everything is on **PF1 BAR2**. Map `/sys/bus/pci/devices/<pf1 bdf>/resource2` with `mmap` and use 32-bit accesses.

> **Warning:** touch BAR2 only while this PL image is loaded. A BAR2 access with no PL hangs the card until a power
> cycle. `hw/v80/host/run_card.sh` has the check.

| Block | BAR2 offset | Registers (32-bit; a 64-bit value is low word first) |
|---|---|---|
| eng_ctl | `0x30000` | `0x10` n (the windows', units' and node's size; set it while the engine is idle) |
| eng_rd | `0x40000` | `0x00` control; `0x10/14` FA, `0x1c/20` FB, `0x28/2c` FC, `0x34/38` GZ, `0x40/44` GH, `0x4c/50` MAT, `0x58` n, `0x60` nv, `0x68` flags |
| eng_wr | `0x50000` | `0x00` control; `0x10/14` KA, `0x1c/20` KB, `0x28/2c` KC, `0x34` n |
| s0 (combine, SLR1) | `0x60000` | `0x00` control; `0x10` n, `0x18` flags, `0x20…0x3c` P = σ, σ_in, η, χ_floor (4 doubles, as 8 words) |
| s1 (combine, SLR2) | `0x70000` | `0x00` control; `0x10` n |

The addresses are full card addresses, for example FA = `0x40_8000_0000`. Any address inside the region works, so
double buffers fit in the same region.

Control register bits: bit 0 ap_start, bit 1 ap_done, bit 2 ap_idle, bit 4 ap_continue.

**Flags** (`hls/rhs/fields.h`): `F_HAM` 1 (compute ham; otherwise lane 7 is 0), `F_FROZEN_SHIFT` 2, `F_NO_LAPSE_DISS` 4,
`F_BOX` 8, `F_PHANTOM` 32, `F_HYDRO` 128, `F_DIRECT_CROSS` 256. These are the solver's compile-time flags; give the
same value to eng_rd and s0. For example, the box_hydro test set uses 137 (`F_HAM | F_BOX | F_HYDRO`).

## 5. One call

```c
#define R(off) (*(volatile uint32_t *)(bar + (off)))
static void w64(uint8_t *bar, uint32_t off, uint64_t v) { R(off) = (uint32_t)v; R(off + 4) = v >> 32; }

void rhs_call(uint8_t *bar, int n, int nv, int flags, const double P[4], const uint64_t in[6], const uint64_t out[3]) {
  // in: FA FB FC GZ GH MAT card addresses; out: KA KB KC (each inside its region)
  R(0x30010) = n;
  R(0x70010) = n;
  R(0x60010) = n; R(0x60018) = flags;
  for (int k = 0; k < 4; k++) { uint64_t b; memcpy(&b, &P[k], 8); w64(bar, 0x60020 + 8 * k, b); }
  w64(bar, 0x50010, out[0]); w64(bar, 0x5001c, out[1]); w64(bar, 0x50028, out[2]); R(0x50034) = n;
  static const uint32_t RD[6] = {0x40010, 0x4001c, 0x40028, 0x40034, 0x40040, 0x4004c};
  for (int r = 0; r < 6; r++) w64(bar, RD[r], in[r]);
  R(0x40058) = n; R(0x40060) = nv; R(0x40068) = flags;
  // start the consumers before the producer: s1, s0, eng_wr, then eng_rd
  R(0x70000) = 1; R(0x60000) = 1; R(0x50000) = 1; R(0x40000) = 1;
  while (!(R(0x50000) & 2)) ;   // eng_wr done: every result word is in HBM (poll gently, or sleep ~n³·11 ns first)
}
```

Then DMA KA, KB and KC back (N·64 bytes each) and undo the layout of §3.1: lane `c` of KA word `p` is the rate of slot
`SLOT[c]`, and so on. KC lane 7 is the Hamiltonian constraint at node `p`.

### Repeated calls

The control blocks have the `ap_continue` bit (HLS chained control). After a call, write `0x10` to each control register
(`0x40000`, `0x50000`, `0x60000`, `0x70000`) to let the blocks go idle again, then start the next call.

- The windows, units and node have no control register. They restart by themselves and stay in step with the data.
- `n` (`0x30010`) may only change between calls.
- Back-to-back calls have not been simulated yet. Before relying on them, check that each block reports ap_idle
  (bit 2) after the continue.

## 6. Using it inside the solver's time step

The engine replaces the solver's RHS function for the 23 card fields. The host does everything between RHS calls.

```text
for each step:
  for each Runge–Kutta stage s:
    host:  u_s = u + Σ a_sj · k_j       (all fields; the fluid's too)
    host:  fluid RHS on the CPU (slots 21–29), and E, S_j, S_ij from u_s
    DMA →  FA FB FC from u_s (3 words a node);  MAT (2 words a node, with F_HYDRO)
    card:  rhs_call   → k_s for the 23 card fields (+ ham)
    DMA ←  KA KB KC (3 words a node)
  host:  u ← u + Σ b_s · k_s;  reductions, output, sampling
```

The map and gauge words (GZ, GH) are loaded once per grid, and again only when the mouths or ramps change.

### Where the time goes

| Per stage, n = 128 (2.1 M nodes) | Bytes | PCIe Gen5 x8 (~25 GB/s) | Thunderbolt 5 (~6 GB/s) |
|---|---|---|---|
| fields in (3 words a node) | 403 MB | ~16 ms | ~67 ms |
| sources in (2 words, hydro only) | 268 MB | ~11 ms | ~45 ms |
| results out (3 words a node) | 403 MB | ~16 ms | ~67 ms |
| engine | — | 24 ms | 24 ms |

The bandwidths are rough planning figures, not measurements. With the join on the host, data movement is the same size
as the compute, or larger. Three ways to hide it:

- **Overlap across grids or patches:** give each grid its own buffers within the regions. While the engine computes
  grid g, DMA uploads grid g+1 and downloads grid g−1. Each region holds several 128³ buffers (134 MB each).
- **Overlap within a grid:** the engine consumes nodes in order and writes results in order. Uploading the next z slabs
  while the engine works on earlier ones would need a start-before-complete handshake, which this image does not have.
- **Move the join onto the card:** do `u + a·k` and the final combination in HBM. Then each stage moves only the fluid
  sources, and the fields stay on the card. This is the sequencer/join work planned after this build. It is the change
  that makes a Thunderbolt link workable.

## 7. Checking a first run

Before using the card in the solver, check one call bit for bit against the CPU:

1. `hls/rhs/build/tb_engine --dump <vector set> <dir> <m> <off>` writes the six input regions as hex (one word a line,
   lane 7 first), the expected KA/KB/KC, and `params.txt` (n, nv, flags, and σ, σ_in, η, χ_floor as bit patterns).
2. Load those words, run `rhs_call` with those registers, read KA/KB/KC back, and compare. The words must be
   **identical**: the engine is bit-exact to the C model, and the C model matches the CPU solver to rounding (`0` on
   box_hydro, at most 1.3e-16 relative on box_phantom).
