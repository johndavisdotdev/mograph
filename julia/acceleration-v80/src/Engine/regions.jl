# ENGINE_HOST.md §2: the HBM memory map. Each region is one HBM pseudo-channel; the engine's port for a region
# reaches only its own 1 GB, so every buffer the engine reads or writes must lie in [base, base + 1 GB). The QDMA
# (memory-mapped queue; file offset = card address) reaches the same addresses.

"One 64-byte HBM word: 8 doubles, lane c at bytes 8c … 8c+7 (little-endian IEEE)."
const WORD_BYTES = 64
const LANES = 8
const REGION_BYTES = UInt64(1) << 30

"An HBM region (pseudo-channel) of the engine."
struct HbmRegion
    name::Symbol
    base::UInt64
    writer::Bool     # true: the engine writes it (eng_wr); false: the engine reads it (eng_rd)
    channel::String  # HBM pseudo-channel
end
Base.show(io::IO, r::HbmRegion) = print(io, r.name, " @0x", string(r.base, base = 16))
contains_range(r::HbmRegion, addr::Integer, nbytes::Integer) = r.base <= addr && addr + nbytes <= r.base + REGION_BYTES

const REGION_FA = HbmRegion(:FA, 0x40_8000_0000, false, "HBM1_PC0")    # fields 0–7 of each node
const REGION_FB = HbmRegion(:FB, 0x41_0000_0000, false, "HBM2_PC0")    # fields 8–15
const REGION_FC = HbmRegion(:FC, 0x41_8000_0000, false, "HBM3_PC0")    # fields 16–22 (lane 7 unused)
const REGION_GZ = HbmRegion(:GZ, 0x42_0000_0000, false, "HBM4_PC0")    # the map, then gauge words 0–1 of each node
const REGION_MAT = HbmRegion(:MAT, 0x42_8000_0000, false, "HBM5_PC0")  # the fluid's sources, 2 words a node (F_HYDRO)
const REGION_KA = HbmRegion(:KA, 0x43_0000_0000, true, "HBM6_PC0")     # result: rates of fields 0–7
const REGION_KB = HbmRegion(:KB, 0x43_8000_0000, true, "HBM7_PC0")     # result: rates of fields 8–15
const REGION_KC = HbmRegion(:KC, 0x44_0000_0000, true, "HBM8_PC0")     # result: rates of fields 16–22, ham in lane 7
const REGION_GH = HbmRegion(:GH, 0x44_8000_0000, false, "HBM9_PC0")    # gauge word 2 of each node

"The regions, in the order of the guide's table."
const REGIONS = (REGION_FA, REGION_FB, REGION_FC, REGION_GZ, REGION_MAT, REGION_KA, REGION_KB, REGION_KC, REGION_GH)
const REGION_BY_NAME = Dict(r.name => r for r in REGIONS)
"The region that holds `addr`, or nothing."
region_of(addr::Integer) = (i = findfirst(r -> r.base <= addr < r.base + REGION_BYTES, REGIONS); i === nothing ? nothing : REGIONS[i])

"The largest grid side the engine takes."
const MAX_N = 128
"Nodes within 3 of a face get the boundary treatment, so the interior needs n ≥ 7."
const MIN_N = 7

"Words of the map at the start of GZ: two (axis, index) entries a word."
map_words(n::Integer) = cld(3n, 2)

"Words each region holds for a grid of side n."
function region_words(r::HbmRegion, n::Integer)
    N = n^3
    r === REGION_GZ ? map_words(n) + 2N : r === REGION_MAT ? 2N : N
end

"""
Where one grid's buffers lie in HBM: one card address per region. Several grids (or double buffers) fit side by side
inside the regions.
"""
struct GridBuffers
    n::Int
    address::Dict{Symbol,UInt64}
end
Base.getindex(b::GridBuffers, s::Symbol) = b.address[s]

"Hands out buffers inside the regions, each aligned to `align` bytes (a 4 KiB DMA page by default)."
mutable struct HbmAllocator
    const next::Dict{Symbol,UInt64}   # bytes used from each region's base
    const align::Int
    HbmAllocator(; align::Integer = 4096) = new(Dict(r.name => UInt64(0) for r in REGIONS), align)
end

"Room left in each region, bytes."
free_bytes(a::HbmAllocator) = Dict(r.name => REGION_BYTES - a.next[r.name] for r in REGIONS)

"""
    allocate!(alloc, n; hydro = true) -> GridBuffers

Buffers for one grid of side `n` in every region (MAT only with `hydro`). Throws if a region has no room left: each
region is 1 GB, which holds several 128³ grids (134 MB a region, 268 MB in GZ).
"""
function allocate!(a::HbmAllocator, n::Integer; hydro::Bool = true)
    MIN_N <= n <= MAX_N || throw(ArgumentError("the engine takes $MIN_N ≤ n ≤ $MAX_N; got n = $n"))
    want = Dict{Symbol,UInt64}()
    for r in REGIONS
        (r === REGION_MAT && !hydro) && continue
        bytes = UInt64(region_words(r, n) * WORD_BYTES)
        at = a.next[r.name]
        at + bytes <= REGION_BYTES || throw(ArgumentError("HBM region $(r.name) is full: $(Base.format_bytes(REGION_BYTES - at)) left, a grid of n = $n needs $(Base.format_bytes(bytes))"))
        want[r.name] = at
    end
    addr = Dict{Symbol,UInt64}()
    for (name, at) in want
        r = REGION_BY_NAME[name]
        addr[name] = r.base + at
        a.next[name] = cld(at + UInt64(region_words(r, n) * WORD_BYTES), a.align) * a.align
    end
    hydro || (addr[:MAT] = REGION_MAT.base)   # never read without F_HYDRO; any address inside the region will do
    GridBuffers(n, addr)
end
