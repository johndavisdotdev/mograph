# ENGINE_HOST.md §5–6: one RHS call, and the per-stage path a host solver runs inside its Runge–Kutta step.

"""
One grid on the engine: its HBM buffers and its page-aligned host staging words. Make it with `add_grid!`.
"""
struct EngineGrid
    n::Int
    hydro::Bool
    buffers::GridBuffers
    fa::Matrix{Float64}; fb::Matrix{Float64}; fc::Matrix{Float64}   # N words each, uploaded every stage
    ka::Matrix{Float64}; kb::Matrix{Float64}; kc::Matrix{Float64}   # N words each, downloaded every stage
    mat::Union{Nothing,Matrix{Float64}}                              # 2N words, with F_HYDRO
end
nodes(g::EngineGrid) = g.n^3

"""
The host side of the RHS engine: a transport (the card's provisioned QDMA queues and registers, or a
`SimulatedCard`), the HBM buffers of the grids it holds, and the handshake state of the blocks. Close it to
deprovision: the queues it added are stopped and deleted, and qmax is put back.

```julia
open_engine(expected_pdi = "…") do eng
    g = add_grid!(eng, 128; hydro = true)
    load_grid!(eng, g, map, mouths, ramps, params; flags)    # once per grid: map and gauge into GZ, GH
    for stage in stages
        rhs!(eng, g, k, u, params; nv, flags, mat, ham)       # FA FB FC (+MAT) up, one call, KA KB KC down
    end
end
```
"""
mutable struct RhsEngine{T<:EngineTransport}
    const transport::T
    const alloc::HbmAllocator
    const grids::Vector{EngineGrid}
    called::Bool          # a call has been started since the blocks were last idle
    running::Bool         # started and not yet waited for
    last_n::Int
    poll_interval::Float64
    closed::Bool
end
RhsEngine(t::EngineTransport) = RhsEngine(t, HbmAllocator(), EngineGrid[], false, false, 0, 1e-4, false)

"""
    open_engine(; card, expected_pdi, queues = 3, allow_unverified_image = false, …) -> RhsEngine
    open_engine(f; …)

Opens the card's engine: provisions the QDMA queues and verifies the engine image (`open_transport`). The do-block
form deprovisions when `f` returns or throws.
"""
open_engine(; kw...) = RhsEngine(open_transport(; kw...))
function open_engine(f::Function; kw...)
    e = open_engine(; kw...)
    try
        f(e)
    finally
        close(e)
    end
end

"An engine on a `SimulatedCard` (the CPU solver's kernel behind the same registers and HBM layout)."
simulated_engine(; kw...) = RhsEngine(SimulatedCard(; kw...))

function Base.close(e::RhsEngine)
    e.closed && return nothing
    e.closed = true
    close(e.transport)
end
Base.isopen(e::RhsEngine) = !e.closed
check_open(e::RhsEngine) = e.closed && throw(ArgumentError("the engine is closed"))

"""
    add_grid!(eng, n; hydro = true) -> EngineGrid

Room for one grid of side n in every HBM region, and its host staging buffers. Several grids fit (for overlap across
grids: upload grid g+1 and download grid g−1 while the engine computes grid g).
"""
function add_grid!(e::RhsEngine, n::Integer; hydro::Bool = true)
    check_open(e)
    b = allocate!(e.alloc, n; hydro)
    N = n^3
    g = EngineGrid(n, hydro, b, word_buffer(N), word_buffer(N), word_buffer(N), word_buffer(N), word_buffer(N), word_buffer(N),
                   hydro ? word_buffer(2N) : nothing)
    push!(e.grids, g)
    g
end

"""
    load_grid!(eng, grid, map, mouths, ramps, params; flags)

§3.2–3.3: the map and every node's gauge terms into GZ and GH. Once per grid, and again only when the mouths or
ramps change. `map`, `mouths`, `ramps`: the solver's `Grid.mapbuf`, `GridSet.mouths`, `GridSet.ramps` (on the CPU).
"""
function load_grid!(e::RhsEngine, g::EngineGrid, map::AbstractVector, mouths::AbstractVector, ramps::AbstractVector,
                    P::EngineParams; flags::Integer)
    check_open(e); check_flags(flags)
    n = g.n; N = n^3
    gz = word_buffer(map_words(n) + 2N); gh = word_buffer(N)
    pack_map!(gz, map, n)
    pack_gauge!(gz, gh, Vector{Float64}(map), Vector{Float64}(mouths), Vector{Float64}(ramps), n;
                sigma = P.sigma, sigmain = P.sigmain, eta = P.eta, flags)
    transfer!(e.transport, [DmaJob(H2C, g.buffers[:GZ], gz), DmaJob(H2C, g.buffers[:GH], gh)])
    nothing
end

"""
    upload_state!(eng, grid, u; nv, mat = nothing)

§3.1 and §3.4: the stage's state `u` (field-major, nv·N) into FA, FB, FC and, with `mat` (the fluid's sources,
10·N), into MAT; the three or four regions go up on separate queues at once.
"""
function upload_state!(e::RhsEngine, g::EngineGrid, u::AbstractVector; nv::Integer, mat::Union{Nothing,AbstractVector} = nothing)
    check_open(e)
    pack_fields!(g.fa, g.fb, g.fc, u, g.n, nv)
    jobs = [DmaJob(H2C, g.buffers[:FA], g.fa), DmaJob(H2C, g.buffers[:FB], g.fb), DmaJob(H2C, g.buffers[:FC], g.fc)]
    if mat !== nothing
        g.hydro || throw(ArgumentError("this grid was added with hydro = false: it has no MAT buffer"))
        pack_sources!(g.mat, mat, g.n)
        push!(jobs, DmaJob(H2C, g.buffers[:MAT], g.mat))
    end
    transfer!(e.transport, jobs)
    nothing
end

"""
    download_rates!(eng, grid, k; nv, ham = nothing)

§5: KA, KB, KC back (on separate queues at once) and into the solver's field-major rates `k` for the 23 card fields
(slot < nv), and the Hamiltonian constraint into `ham`.
"""
function download_rates!(e::RhsEngine, g::EngineGrid, k::AbstractVector; nv::Integer, ham::Union{Nothing,AbstractVector} = nothing)
    check_open(e)
    transfer!(e.transport, [DmaJob(C2H, g.buffers[:KA], g.ka), DmaJob(C2H, g.buffers[:KB], g.kb), DmaJob(C2H, g.buffers[:KC], g.kc)])
    unpack_rates!(k, ham, g.ka, g.kb, g.kc, g.n, nv)
    nothing
end

const CONTROLS = CONTROL_START_ORDER

"Waits until every block reports ap_idle; throws after `timeout` seconds."
function await_idle(e::RhsEngine; timeout::Real = 1.0)
    t0 = time()
    while true
        busy = [c for c in CONTROLS if reg_read(e.transport, c) & AP_IDLE == 0]
        isempty(busy) && return nothing
        time() - t0 > timeout &&
            error("engine blocks $(join(("0x" * string(c, base = 16) for c in busy), ", ")) did not report ap_idle within $(timeout) s")
        sleep(e.poll_interval)
    end
end

"""
Estimated engine time for one call, seconds: 4 cycles a node at 350 MHz, plus the fill and drain of about 3n² + 3n
nodes.
"""
engine_seconds(n::Integer) = (n^3 + 3n^2 + 3n) * 4 / 350e6

"""
    start_rhs!(eng, grid, params; nv, flags)

§5 up to the start: writes every block's registers and starts s1, s0, eng_wr, then eng_rd. After an earlier call it
first writes ap_continue to each control register and requires each block to report ap_idle (§5 "Repeated calls").
`n` changes only between calls. Pair with `wait_rhs!`.
"""
function start_rhs!(e::RhsEngine, g::EngineGrid, P::EngineParams; nv::Integer, flags::Integer)
    check_open(e); check_flags(flags); check_nv(nv)
    e.running && throw(ArgumentError("a call is still running: wait_rhs! first"))
    g.hydro || flags & F_HYDRO == 0 || throw(ArgumentError("F_HYDRO on a grid added with hydro = false"))
    t = e.transport
    if e.called
        for c in CONTROLS
            reg_write(t, c, AP_CONTINUE)
        end
    end
    await_idle(e)
    n = g.n; b = g.buffers
    reg_write(t, REG_CTL_N, n)
    reg_write(t, REG_S1_N, n)
    reg_write(t, REG_S0_N, n); reg_write(t, REG_S0_FLAGS, flags)
    for (k, v) in enumerate((P.sigma, P.sigmain, P.eta, P.chifloor))
        reg_write64(t, REG_S0_P + 8(k - 1), v)
    end
    reg_write64(t, REG_WR_ADDR.KA, b[:KA]); reg_write64(t, REG_WR_ADDR.KB, b[:KB]); reg_write64(t, REG_WR_ADDR.KC, b[:KC])
    reg_write(t, REG_WR_N, n)
    for k in (:FA, :FB, :FC, :GZ, :GH, :MAT)
        reg_write64(t, getproperty(REG_RD_ADDR, k), b[k])
    end
    reg_write(t, REG_RD_N, n); reg_write(t, REG_RD_NV, nv); reg_write(t, REG_RD_FLAGS, flags)
    # the consumers before the producer: s1, s0, eng_wr, then eng_rd
    for c in CONTROL_START_ORDER
        reg_write(t, c, AP_START)
    end
    e.called = true; e.running = true; e.last_n = n
    nothing
end

"""
    wait_rhs!(eng; timeout = nothing)

Waits for eng_wr's ap_done: every result word is in HBM. Sleeps most of the estimated engine time first, then polls
gently. `timeout` (seconds) defaults to 1 s plus 20 times the estimate.
"""
function wait_rhs!(e::RhsEngine; timeout::Union{Nothing,Real} = nothing)
    check_open(e)
    e.running || throw(ArgumentError("no call is running"))
    est = engine_seconds(e.last_n)
    limit = something(timeout, 1.0 + 20est)
    t0 = time()
    est > 2e-3 && sleep(0.9est)
    while reg_read(e.transport, ENG_WR) & AP_DONE == 0
        time() - t0 > limit && error("the engine did not finish within $(limit) s (n = $(e.last_n))")
        sleep(e.poll_interval)
    end
    e.running = false
    nothing
end

"""
    rhs!(eng, grid, k, u, params; nv, flags, mat = nothing, ham = nothing) -> NamedTuple of seconds

One evaluation of the right-hand side for the 23 card fields, as §6 has it inside each Runge–Kutta stage: FA FB FC
(and MAT, with F_HYDRO) up, one call, KA KB KC down. `u`, `k`: the solver's field-major state and rates (nv·N, on the
CPU); `mat`: the fluid's sources (10·N), required with F_HYDRO; `ham`: where the Hamiltonian constraint goes (with
F_HAM). The fluid's rates (slots 21–29) and the winding pair's (32–35) are left for the host. Returns the time spent
packing, uploading, computing, downloading and unpacking.
"""
function rhs!(e::RhsEngine, g::EngineGrid, k::AbstractVector, u::AbstractVector, P::EngineParams;
              nv::Integer, flags::Integer, mat::Union{Nothing,AbstractVector} = nothing, ham::Union{Nothing,AbstractVector} = nothing)
    flags & F_HYDRO != 0 && mat === nothing && throw(ArgumentError("F_HYDRO needs the fluid's sources (mat)"))
    t0 = time()
    upload_state!(e, g, u; nv, mat = flags & F_HYDRO != 0 ? mat : nothing)
    t1 = time()
    start_rhs!(e, g, P; nv, flags)
    wait_rhs!(e)
    t2 = time()
    download_rates!(e, g, k; nv, ham = flags & F_HAM != 0 ? ham : nothing)
    t3 = time()
    (upload = t1 - t0, engine = t2 - t1, download = t3 - t2, total = t3 - t0)
end
