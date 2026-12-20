# A stand-in for the card, for developing and checking the host side without silicon: HBM as host memory, the
# registers of §4 with the HLS control handshake, and, when eng_rd is started, the CPU solver's own kernels
# (`crossfirst!`, `bssn_rhs!`) on what the host put in HBM. It checks what the real blocks would silently get wrong:
# the start order, that every block is idle before it starts, that n and the flags agree across blocks, that every
# buffer lies in its region, and that the gauge words in GZ/GH are the ones the solver would compute.

"""
    SimulatedCard(; mouths = [0.0], ramps = zeros(RAMP_HEAD + 1))

`mouths`, `ramps`: the solver's mouth and ramp tables. The real engine gets the gauge only through GZ and GH; the
simulation runs the solver's kernel, which takes the tables, and checks that GZ and GH hold the same gauge.
"""
mutable struct SimulatedCard <: EngineTransport
    const hbm::Dict{Symbol,Vector{UInt8}}
    const regs::Dict{UInt32,UInt32}
    const state::Dict{UInt32,Symbol}         # control register => :idle, :running, :done
    const started::Vector{UInt32}            # start order in the current call
    mouths::Vector{Float64}
    ramps::Vector{Float64}
    calls::Int
    check_gauge::Bool
    function SimulatedCard(; mouths = [0.0], ramps = zeros(MographSolver.RAMP_HEAD + 1), check_gauge::Bool = true)
        new(Dict(r.name => UInt8[] for r in REGIONS), Dict{UInt32,UInt32}(),
            Dict(UInt32(c) => :idle for c in CONTROL_START_ORDER), UInt32[], collect(Float64, mouths), collect(Float64, ramps), 0, check_gauge)
    end
end

Base.close(::SimulatedCard) = nothing

# ── HBM ──

function hbm_span(s::SimulatedCard, addr::Integer, nbytes::Integer)
    r = region_of(addr)
    r !== nothing && contains_range(r, addr, nbytes) ||
        error("simulated card: $nbytes bytes at 0x$(string(addr, base = 16)) do not lie inside one HBM region")
    mem = s.hbm[r.name]
    off = Int(addr - r.base)
    length(mem) < off + nbytes && resize!(mem, off + nbytes)   # new bytes are undefined, as fresh HBM is
    mem, off
end

function transfer!(s::SimulatedCard, jobs::AbstractVector{DmaJob})
    for j in jobs
        nb = sizeof(j.buffer)
        mem, off = hbm_span(s, j.address, nb)
        bytes = reinterpret(UInt8, vec(j.buffer))
        j.direction == H2C ? copyto!(mem, off + 1, bytes, 1, nb) : copyto!(bytes, 1, mem, off + 1, nb)
    end
    nothing
end

"`words` HBM words at `addr`, as an 8 × words matrix (a copy)."
function hbm_words(s::SimulatedCard, addr::Integer, words::Integer)
    mem, off = hbm_span(s, addr, words * WORD_BYTES)
    m = Matrix{Float64}(undef, LANES, words)
    copyto!(reinterpret(UInt8, vec(m)), 1, mem, off + 1, words * WORD_BYTES)
    m
end
function hbm_store!(s::SimulatedCard, addr::Integer, m::Matrix{Float64})
    mem, off = hbm_span(s, addr, sizeof(m))
    copyto!(mem, off + 1, reinterpret(UInt8, vec(m)), 1, sizeof(m))
end

# ── Registers ──

function reg_read(s::SimulatedCard, off::Integer)
    o = UInt32(off)
    if haskey(s.state, o)
        st = s.state[o]
        return st == :idle ? AP_IDLE : st == :done ? AP_DONE : UInt32(0)
    end
    get(s.regs, o, UInt32(0))
end

function reg_write(s::SimulatedCard, off::Integer, v::Integer)
    o = UInt32(off); v = UInt32(v)
    haskey(s.state, o) || (s.regs[o] = v; return nothing)
    if v & AP_CONTINUE != 0
        s.state[o] == :done && (s.state[o] = :idle)
    end
    if v & AP_START != 0
        s.state[o] == :idle || error("simulated card: block 0x$(string(o, base = 16)) started while $(s.state[o]) (write ap_continue after a call)")
        s.state[o] = :running
        push!(s.started, o)
        if o == ENG_RD
            collect(s.started) == collect(UInt32.(CONTROL_START_ORDER)) ||
                error("simulated card: blocks started in the order $(string.(s.started, base = 16)); the consumers go first: s1, s0, eng_wr, then eng_rd")
            empty!(s.started)
            simulate_call!(s)
            for c in CONTROL_START_ORDER
                s.state[UInt32(c)] = :done
            end
        end
    end
    nothing
end

r64(s::SimulatedCard, off) = UInt64(get(s.regs, UInt32(off), 0)) | (UInt64(get(s.regs, UInt32(off + 4), 0)) << 32)
f64(s::SimulatedCard, off) = reinterpret(Float64, r64(s, off))

function check_address(r::HbmRegion, addr::UInt64, words::Integer)
    contains_range(r, addr, words * WORD_BYTES) ||
        error("simulated card: the $(r.name) buffer (0x$(string(addr, base = 16)), $words words) is not inside region $(r.name)")
end

"What the engine computes for one call, from the registers and HBM."
function simulate_call!(s::SimulatedCard)
    S = MographSolver
    g(o) = get(s.regs, UInt32(o), UInt32(0))
    n = Int(g(REG_CTL_N))
    all(==(n), Int.((g(REG_RD_N), g(REG_WR_N), g(REG_S0_N), g(REG_S1_N)))) ||
        error("simulated card: n differs between the blocks: ctl $(g(REG_CTL_N)), rd $(g(REG_RD_N)), wr $(g(REG_WR_N)), s0 $(g(REG_S0_N)), s1 $(g(REG_S1_N))")
    MIN_N <= n <= MAX_N || error("simulated card: n = $n")
    flags = Int(g(REG_RD_FLAGS)); nv = Int(g(REG_RD_NV))
    flags == Int(g(REG_S0_FLAGS)) || error("simulated card: eng_rd flags $flags, s0 flags $(g(REG_S0_FLAGS))")
    check_flags(flags)
    sigma, sigmain, eta, chifloor = (f64(s, REG_S0_P + 8k) for k in 0:3)
    N = n^3; B = map_words(n)
    a = Dict(k => r64(s, getproperty(REG_RD_ADDR, k)) for k in keys(REG_RD_ADDR))
    w = Dict(k => r64(s, getproperty(REG_WR_ADDR, k)) for k in keys(REG_WR_ADDR))
    for k in (:FA, :FB, :FC, :GH); check_address(REGION_BY_NAME[k], a[k], N); end
    check_address(REGION_GZ, a[:GZ], B + 2N)
    hydro = flags & F_HYDRO != 0
    hydro && check_address(REGION_MAT, a[:MAT], 2N)
    for k in (:KA, :KB, :KC); check_address(REGION_BY_NAME[k], w[k], N); end

    # the state, field-major as the solver keeps it; slots ≥ nv read as 0
    nvs = 32
    u = zeros(Float64, nvs * N)
    fa = hbm_words(s, a[:FA], N); fb = hbm_words(s, a[:FB], N); fc = hbm_words(s, a[:FC], N)
    for p in 1:N, c in 1:LANES
        u[ENGINE_SLOTS[c]*N+p] = fa[c, p]
        ENGINE_SLOTS[8+c] < nv && (u[ENGINE_SLOTS[8+c]*N+p] = fb[c, p])
        c < LANES && ENGINE_SLOTS[16+c] < nv && (u[ENGINE_SLOTS[16+c]*N+p] = fc[c, p])
    end
    gz = hbm_words(s, a[:GZ], B + 2N); gh = hbm_words(s, a[:GH], N)
    map = zeros(Float64, 12n)
    for q in 0:3n-1, c in 1:4
        map[4q+c] = gz[4*(q&1)+c, (q>>1)+1]
    end
    if s.check_gauge
        for p in 1:N
            q = gauge_terms(map, s.mouths, s.ramps, n, p, sigma, sigmain, eta, flags)
            got = (gz[:, B+2(p-1)+1]..., gz[:, B+2(p-1)+2]..., gh[:, p]...)
            all(i -> q[i] === got[i] || (isnan(q[i]) && isnan(got[i])), 1:19) ||
                error("simulated card: the gauge words of node $p are not the solver's ($(collect(got[1:19])) ≠ $(collect(q[1:19])))")
        end
    end
    mat = zeros(Float64, 10N)
    if hydro
        mw = hbm_words(s, a[:MAT], 2N)
        for p in 1:N
            for c in 1:LANES; mat[(c-1)*N+p] = mw[c, 2p-1]; end
            mat[8N+p] = mw[1, 2p]; mat[9N+p] = mw[2, 2p]
        end
    end
    k = zeros(Float64, nvs * N); ham = zeros(Float64, N)
    reference_rhs!(k, ham, u, map, mat, s.mouths, s.ramps, n, EngineParams(sigma, sigmain, eta, chifloor), flags)

    ka = zeros(LANES, N); kb = zeros(LANES, N); kc = zeros(LANES, N)
    for p in 1:N, c in 1:LANES
        ka[c, p] = k[ENGINE_SLOTS[c]*N+p]
        kb[c, p] = ENGINE_SLOTS[8+c] < nv ? k[ENGINE_SLOTS[8+c]*N+p] : 0.0
        kc[c, p] = c < LANES ? (ENGINE_SLOTS[16+c] < nv ? k[ENGINE_SLOTS[16+c]*N+p] : 0.0) : (flags & F_HAM != 0 ? ham[p] : 0.0)
    end
    hbm_store!(s, w[:KA], ka); hbm_store!(s, w[:KB], kb); hbm_store!(s, w[:KC], kc)
    s.calls += 1
    nothing
end

"""
    reference_rhs!(k, ham, u, map, mat, mouths, ramps, n, params, flags)

The CPU solver's right-hand side for the card fields (`crossfirst!` then `bssn_rhs!`, MographSolver's kernels on the
CPU): what the engine is bit-exact to. `u`, `k`: field-major with at least 32 slots of N (the phantom field's 30, 31).
"""
function reference_rhs!(k, ham, u, map, mat, mouths, ramps, n::Integer, P::EngineParams, flags::Integer)
    S = MographSolver
    be = KernelAbstractions.CPU()
    N = n^3
    nf = S.crossfields(flags)
    cross = zeros(Float64, 2nf * N)
    S.crossfirst!(be, 64)(cross, u, Int32(n), Int32(nf); ndrange = N)
    KernelAbstractions.synchronize(be)
    S.bssn_rhs!(be, 64)(k, u, cross, map, mat, ham, mouths, ramps, Int32(n), P.sigma, P.sigmain, P.eta, P.chifloor, Val(Int32(flags)); ndrange = N)
    KernelAbstractions.synchronize(be)
    nothing
end
