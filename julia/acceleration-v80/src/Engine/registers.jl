# ENGINE_HOST.md §4: the engine's registers, all on PF1 BAR2 (32-bit; a 64-bit value is low word first).

"The BAR that carries the engine's registers on PF1."
const ENGINE_BAR = 2

const ENG_CTL = 0x30000     # eng_ctl: 0x10 n (set it while the engine is idle)
const ENG_RD = 0x40000      # eng_rd: control, FA FB FC GZ GH MAT addresses, n, nv, flags
const ENG_WR = 0x50000      # eng_wr: control, KA KB KC addresses, n
const S0 = 0x60000          # combine, SLR1: control, n, flags, P = σ, σ_in, η, χ_floor
const S1 = 0x70000          # combine, SLR2: control, n

"The control registers, in the order the blocks are started: consumers before the producer."
const CONTROL_START_ORDER = (S1, S0, ENG_WR, ENG_RD)

const REG_CTL_N = ENG_CTL + 0x10
const REG_RD_ADDR = (FA = ENG_RD + 0x10, FB = ENG_RD + 0x1c, FC = ENG_RD + 0x28, GZ = ENG_RD + 0x34, GH = ENG_RD + 0x40, MAT = ENG_RD + 0x4c)
const REG_RD_N = ENG_RD + 0x58
const REG_RD_NV = ENG_RD + 0x60
const REG_RD_FLAGS = ENG_RD + 0x68
const REG_WR_ADDR = (KA = ENG_WR + 0x10, KB = ENG_WR + 0x1c, KC = ENG_WR + 0x28)
const REG_WR_N = ENG_WR + 0x34
const REG_S0_N = S0 + 0x10
const REG_S0_FLAGS = S0 + 0x18
const REG_S0_P = S0 + 0x20          # 4 doubles, as 8 words
const REG_S1_N = S1 + 0x10

# Control register bits (HLS chained control).
const AP_START = UInt32(1) << 0
const AP_DONE = UInt32(1) << 1
const AP_IDLE = UInt32(1) << 2
const AP_CONTINUE = UInt32(1) << 4

# Flags (hls/rhs/fields.h): the solver's compile-time flags. Give the same value to eng_rd and s0.
const F_HAM = 1
const F_FROZEN_SHIFT = 2
const F_NO_LAPSE_DISS = 4
const F_BOX = 8
const F_PHANTOM = 32
const F_HYDRO = 128
const F_DIRECT_CROSS = 256
"The flags the engine knows (not the winding pair's 64: that pair stays on the host)."
const ENGINE_FLAGS_MASK = F_HAM | F_FROZEN_SHIFT | F_NO_LAPSE_DISS | F_BOX | F_PHANTOM | F_HYDRO | F_DIRECT_CROSS
check_flags(flags) = flags & ~ENGINE_FLAGS_MASK == 0 ||
    throw(ArgumentError("flags 0x$(string(flags, base = 16)) has bits the engine does not know: 0x$(string(flags & ~ENGINE_FLAGS_MASK, base = 16))"))

"The parameters s0 takes: σ, σ_in, η, χ_floor (the solver's `Params`)."
Base.@kwdef struct EngineParams
    sigma::Float64
    sigmain::Float64 = sigma
    eta::Float64
    chifloor::Float64 = 1e-6
end
"From the solver's `Params` (`GridSet.par`)."
EngineParams(par) = EngineParams(Float64(par.sigma), Float64(par.sigmain), Float64(par.eta), Float64(par.chifloor))

# ── Transports ───────────────────────────────────────────────────────────────

"""
How the host reaches the engine: 32-bit register access to PF1 BAR2 (`reg_read`, `reg_write`) and DMA to and from
HBM (`transfer!`). `QdmaTransport` is the card; `SimulatedCard` is a stand-in that runs the CPU solver's kernel.
"""
abstract type EngineTransport end

"One DMA: the whole of `buffer` to (H2C) or from (C2H) the card address."
struct DmaJob
    direction::QdmaDirections
    address::UInt64
    buffer::Matrix{Float64}
end

function reg_write64(t::EngineTransport, off, v::UInt64)
    reg_write(t, off, v % UInt32)
    reg_write(t, off + 4, (v >> 32) % UInt32)
end
reg_write64(t::EngineTransport, off, v::Float64) = reg_write64(t, off, reinterpret(UInt64, v))
reg_read64(t::EngineTransport, off) = UInt64(reg_read(t, off)) | (UInt64(reg_read(t, off + 4)) << 32)

"The engine image is not (known to be) loaded: BAR2 must not be touched."
struct EngineImageError <: Exception
    msg::String
end
Base.showerror(io::IO, e::EngineImageError) = print(io, "EngineImageError: ", e.msg)

normalize_uuid(s::AbstractString) = lowercase(replace(strip(s), "-" => "", "0x" => ""))

"""
The card, through the QDMA driver: PF1 BAR2 for registers (through the driver's register selectors, not mmap), and
QDMA memory-mapped queues for HBM. Every register access first requires `verified`: a BAR2 access with no PL hangs the
card until a power cycle, so nothing reaches BAR2 until `verify_image!` has seen the expected PDI loaded.
"""
mutable struct QdmaTransport <: EngineTransport
    const card::XilinxAcceleratorCard
    const regfn::XilinxPcieFunction            # PF1: the engine's registers
    const manager::QdmaQueueManager            # the DMA function's queues
    const queues::Vector{QdmaQueue}            # provisioned by this transport
    const expected_pdi::Union{Nothing,String}
    const allow_unverified::Bool
    restore_qmax::Union{Nothing,Int}           # qmax before provisioning, set once this transport has changed it
    verified::Bool
    closed::Bool
end

"""
    verify_image!(t::QdmaTransport)

Checks, without touching BAR2, that the engine image is loaded: the AMC (PF0 BAR0) is present and READY and reports
the expected PDI logic UUID, and PF1 implements BAR2. Throws `EngineImageError` otherwise. With no expected UUID
given, refuses unless the transport was opened with `allow_unverified_image = true`.
"""
function verify_image!(t::QdmaTransport)
    t.verified = false
    t.closed && throw(ArgumentError("the transport is closed"))
    pf0 = primary_function(t.card)
    pf0.address.func == 0 || throw(EngineImageError("PF0 of $(name(t.card)) is not bound to the driver; cannot read the AMC"))
    amc = read_amc(pf0.connection; version = false)
    amc.present || throw(EngineImageError("the AMC is not detected on $(name(pf0)) BAR0"))
    amc.ready || throw(EngineImageError("the AMC is not READY (status $(amc_state(amc)))"))
    loaded = amc.logic_uuid
    if t.expected_pdi !== nothing
        loaded !== nothing && normalize_uuid(loaded) == normalize_uuid(t.expected_pdi) ||
            throw(EngineImageError("the loaded PDI is $(something(loaded, "unknown")), not the engine image $(t.expected_pdi)"))
    elseif !t.allow_unverified
        throw(EngineImageError("no engine PDI UUID to check against (the loaded PDI is $(something(loaded, "unknown"))). " *
                               "Pass expected_pdi (or set ENV[\"V80_ENGINE_PDI\"]) to the engine image's logic UUID, " *
                               "or allow_unverified_image = true if you have checked the image some other way"))
    end
    hasbar(t.regfn, ENGINE_BAR) || throw(EngineImageError("$(name(t.regfn)) does not implement BAR$ENGINE_BAR"))
    ub = t.regfn.qdma.user_bar
    ub == ENGINE_BAR || @warn "$(name(t.regfn)): the QDMA reports its AXI-Lite master on BAR$(something(ub, "-")), the guide puts the engine on BAR$ENGINE_BAR"
    t.verified = true
    nothing
end

function require_verified(t::QdmaTransport)
    t.closed && throw(ArgumentError("the transport is closed"))
    t.verified || throw(EngineImageError("BAR$ENGINE_BAR access refused: the engine image has not been verified (verify_image!)"))
end
reg_read(t::QdmaTransport, off::Integer) = (require_verified(t); Native.read_register(t.regfn.connection, ENGINE_BAR, off))
reg_write(t::QdmaTransport, off::Integer, v::Integer) = (require_verified(t); Native.write_register(t.regfn.connection, ENGINE_BAR, off, v))

"""
Runs the jobs, spread round-robin over the transport's queues, one task per queue (each queue's transfers are
serialized by the driver; different queues run at once). Every job lands in one region.
"""
function transfer!(t::QdmaTransport, jobs::AbstractVector{DmaJob})
    t.closed && throw(ArgumentError("the transport is closed"))
    isempty(jobs) && return nothing
    for j in jobs
        r = region_of(j.address)
        r !== nothing && contains_range(r, j.address, sizeof(j.buffer)) ||
            throw(ArgumentError("a $(sizeof(j.buffer))-byte transfer at 0x$(string(j.address, base = 16)) does not lie inside one HBM region"))
    end
    nq = length(t.queues)
    lanes = [DmaJob[] for _ in 1:nq]
    for (i, j) in enumerate(jobs)
        push!(lanes[mod1(i, nq)], j)
    end
    tasks = map(1:nq) do k
        q = t.queues[k]
        Threads.@spawn for j in lanes[k]
            j.direction == H2C ? write_card(q, j.address, j.buffer) : read_card!(j.buffer, q, j.address)
        end
    end
    foreach(wait, tasks)    # a failed task rethrows here as a TaskFailedException
    nothing
end

function Base.close(t::QdmaTransport)
    t.closed && return nothing
    t.closed = true; t.verified = false
    try
        foreach(close, t.queues)          # stops and deletes exactly what we added and started
        empty!(t.queues)
        if t.restore_qmax !== nothing
            try
                if any(inuse, list_queues(t.manager))
                    @warn "$(device_name(t.manager)): other queues are still up; leaving qmax as it is"
                else
                    set_qmax!(t.manager, t.restore_qmax)
                end
            catch e
                e isa QdmaDriverError || rethrow()
                @warn "$(device_name(t.manager)): restoring qmax = $(t.restore_qmax) failed" exception = e
            end
        end
    finally
        close(t.card)
    end
    nothing
end

"""
    open_transport(; card = nothing, expected_pdi = get(ENV, "V80_ENGINE_PDI", nothing), queues = 3,
                   allow_unverified_image = false, ring_size_index = 0, timeout_ms = 10_000) -> QdmaTransport

Finds the card (`card`: any dma-ctl spelling of one of its functions, or nothing for the first card), provisions
verifies the engine image (reading only PF0 BAR0: with the wrong image nothing is changed), then provisions `queues`
bidirectional memory-mapped QDMA queues on its DMA function (assigning queues with qmax first if the function has
fewer than needed and none in use; the old qmax is restored on close).
Close it to stop and delete the queues and restore qmax.
"""
function open_transport(; card::Union{Nothing,AbstractString} = nothing,
                        expected_pdi::Union{Nothing,AbstractString} = get(ENV, "V80_ENGINE_PDI", nothing),
                        queues::Integer = 3, allow_unverified_image::Bool = false,
                        ring_size_index::Integer = 0, timeout_ms::Integer = 10_000)
    queues >= 1 || throw(ArgumentError("at least one queue"))
    c = if card === nothing
        cs = enumerate_cards()
        isempty(cs) && throw(ArgumentError("no card is bound to the QDMA driver"))
        foreach(close, cs[2:end]); cs[1]
    else
        find_card(card)
    end
    c === nothing && throw(ArgumentError("no card matches \"$card\""))
    t = nothing
    try
        regfn = findfirst(f -> f.address.func == 1, c.functions)
        regfn === nothing && throw(EngineImageError("PF1 of $(name(c)) is not bound to the driver; the engine's registers are on PF1 BAR2"))
        dmafn = qdma_function(c)
        dmafn.qdma.present || throw(ArgumentError("$(name(c)) has no function with the QDMA IP"))
        dmafn.qdma.mm_enabled || throw(ArgumentError("$(name(dmafn)): memory-mapped DMA is not enabled in the QDMA IP"))
        m = AccelerationV80.queues(dmafn)
        info = qdma_info(m)
        raise = info.queue_count < queues
        raise && any(inuse, list_queues(m)) &&
            throw(ArgumentError("$(name(dmafn)) has qmax = $(info.queue_count) with queues in use; cannot raise it to $queues"))
        # from here on `close(t)` undoes whatever was done: queues it holds, qmax, the card's connections
        t = QdmaTransport(c, c.functions[regfn], m, QdmaQueue[], expected_pdi, allow_unverified_image, nothing, false, false)
        # the image first (PF0 BAR0 only): with the wrong image, nothing on the card has been changed
        verify_image!(t)
        if raise
            set_qmax!(m, queues)
            t.restore_qmax = info.queue_count       # only now is there something to put back
        end
        free = free_queue_indices(m)
        length(free) >= queues || throw(ArgumentError("$(name(dmafn)): only $(length(free)) free queues, need $queues"))
        opts = QdmaQueueOptions(ring_size_index = ring_size_index)
        for k in free[1:queues]
            push!(t.queues, connect(m, k; directions = BIDIRECTIONAL, options = opts, timeout_ms = timeout_ms))
        end
        t
    catch
        t === nothing ? close(c) : close(t)
        rethrow()
    end
end
