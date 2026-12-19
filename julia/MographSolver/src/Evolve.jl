# The solver's grids and how they step together. Level 0 (stretched, with outgoing-wave edges) holds everything; each
# refinement box is filled at its edge nodes from its parent, and its parent's nodes under it are overwritten from it.
# At every Runge–Kutta stage the grids are tied together (covered nodes, finest first; then edges, coarsest first)
# before the right-hand sides are evaluated.
#
# Stepping together, all grids take the finest grid's time step. Subcycling (`subcycle`), the finest `cap` levels each
# take their own (half their parent's), and the coarser levels share one, 2^cap finest steps long: these are the
# "groups", group 0 the coarsest. A group that has stepped is ahead of the finer ones until they catch up, and keeps
# its step's dense output: a finer grid's edge, or a join that reads a coarser grid, takes the coarser grid's state at
# its own stage's time from that. The schedule is worked one finest step at a time (`substep!`), so whoever drives it
# can look in every few finest steps as before; everything is at one time every 2^cap of them ("aligned").

"The numbers every kernel of a solve shares."
struct Params{T}
    sigma::T; sigmain::T; eta::T; gamma::T; rhoatm::T; dt::T; alphaexc::T; wmax::T; chifloor::T
    atmk::T          # the atmosphere's density rises toward holes as χ^-atmk (0: the same everywhere; see `c2p_node!`)
end
# `sigmain`: the dissipation inside a closed mouth (see `closedweight`).
Params{T}(; sigma = 0.05, sigmain = sigma, eta = 1.0, gamma = 2.0, rhoatm = 1e-12, dt, alphaexc = 0.15, wmax = 10.0, chifloor = 1e-6, atmk = 0.0) where T =
    Params{T}(sigma, sigmain, eta, gamma, rhoatm, dt, alphaexc, wmax, chifloor, atmk)

"One grid of the solver: a box, its state and work arrays (on the device), and the tables that tie it to its parent."
mutable struct Grid{A}
    box::Box; map::Union{GridMap,Nothing}; n::Int; N::Int; parent::Int      # parent: index in the set's list, 0 for level 0
    u::A; u0::A; t::A; k::A; acc::A; prim::A; mat::A; ham::A; mapbuf::A
    edgetab::Union{A,Nothing}       # fills this grid's edge nodes from its parent
    covertab::Union{A,Nothing}      # fills the parent's nodes under this grid
    flags::Int32
    # subcycling
    d1::Union{A,Nothing}; d2::Union{A,Nothing}; d3::Union{A,Nothing}      # the dense output of its last step (grids that can be ahead)
    group::Int                      # 0 the coarsest
    span::Int                       # finest steps in one of its steps
    s0::Int                         # the finest step its last step started at
    dense::Float64                  # the fraction of its step its `t` holds the dense output at (NaN: none)
end
"Position of node (i, j, k), 0-based."
node(g::Grid, i, j, k) = g.map === nothing ? g.box.origin .+ (i, j, k) .* g.box.h : g.map.center .+ (g.map.x[i+1], g.map.x[j+1], g.map.x[k+1])
"Volume of the cell around node (i, j, k)."
cell(g::Grid, i, j, k) = g.map === nothing ? g.box.h^3 : g.map.j[i+1] * g.map.j[j+1] * g.map.j[k+1]
"""
Fractional node index (0-based) of x. (Times 1/h, not over h: nodes of a parent lie exactly on the faces this is tested
against, and the two round differently there. The C# solver multiplies; so does this, to count the same nodes.)
"""
index(g::Grid, x) = g.map === nothing ? (x .- g.box.origin) .* (1 / g.box.h) : (d = x .- g.map.center; (xi(g.map, d[1]), xi(g.map, d[2]), xi(g.map, d[3])))
"Whether x is at least `margin` nodes inside every face."
holds(g::Grid, x, margin = 3) = (q = index(g, x); all(q .>= margin) && all(q .<= g.n - 1 - margin))
"Node spacing at x along the first axis."
spacing(g::Grid, x) = g.map === nothing ? g.box.h : g.map.j[clamp(trunc(Int, xi(g.map, x[1] - g.map.center[1])), 0, g.n - 1)+1]

"Nodes of one grid filled through a wormhole from another (see Kernels/join.jl for the tables)."
struct JoinGroup{AI,A}
    dst::Int; src::Int; count::Int; idx::AI; e::A
end
"Listed nodes of one grid (1-based node numbers, on the device and on the host)."
struct Held{AI}
    grid::Int; count::Int; list::AI; nodes::Vector{Int32}
end

"Nodes a child's data must be inside the child before the parent takes it."
const INSET = 6
const RK_B = (1 / 6, 1 / 3, 1 / 3, 1 / 6)
const RK_A = (0.5, 0.5, 1.0, 0.0)
const RK_C = (0.0, 0.5, 0.5, 1.0)             # where in the step each stage's state is
const GROUP = 256

mutable struct GridSet{T,B,A,AI}
    backend::B; grids::Vector{Grid{A}}; hydro::Bool; nv::Int; par::Params{T}; flags::Int32
    laid::Vector{Centre}                 # the centres the present boxes were laid out for
    regrids::Int; anchor::Union{V3,Nothing}
    atlas::Any                           # the wormholes' joins (nothing: none)
    joins::Vector{JoinGroup{AI,A}}; holds::Vector{Held{AI}}; insides::Vector{Held{AI}}
    joinpasses::Int
    mouths::A                            # for the shift's driver near a mouth: the mouth table (Atlas.jl `mouthtable`)
    soft::A                              # where the joins fill linearly: count, then x y z radius each (at most 8)
    subcycle::Bool; cap::Int             # each of the finest `cap` levels at its own time step
    maxgroup::Int                        # the finest group (0: all grids step together)
    fine::Int                            # finest steps taken since the groups were last set (a multiple of 2^maxgroup: aligned)
    cross::A                             # the first differences the right-hand side's cross derivatives read (see `crossfirst!`), for one grid at a time
    ramps::A                             # time offsets' tilted slices: count, level 0's centre (3), then per ramp mouth B's centre (3), R, L, f_B; then the moving mouths' gauge templates (`rampbuffer`)
end

todevice(be, a::AbstractArray) = (g = KA.allocate(be, eltype(a), length(a)); copyto!(g, a); g)
tohost(a) = Array(a)

function makegrid(gs_backend, ::Type{T}, nv, hydro, b::Box, map, flags::Int32, parent::Union{Grid,Nothing}) where T
    be = gs_backend; n = b.n; N = n^3
    z(len) = KA.zeros(be, T, len)
    mp = zeros(T, 3n * 4)       # one table per axis: offset from the centre, 1/J, the second-derivative term, J
    for a in 1:3, i in 0:n-1
        o = 4 * ((a - 1) * n + i)
        if map !== nothing
            mp[o+1] = map.x[i+1]; mp[o+2] = 1 / map.j[i+1]; mp[o+3] = map.c2[i+1]; mp[o+4] = map.j[i+1]
        else
            mp[o+1] = b.origin[a] + i * b.h; mp[o+2] = 1 / b.h; mp[o+4] = b.h
        end
    end
    u = z(nv * N); A = typeof(u)
    g = Grid{A}(b, map, n, N, b.parent, u, z(nv * N), z(nv * N), z(nv * N), z(nv * N), z(hydro ? 9N : 4), z(hydro ? 10N : 4), z(N),
                todevice(be, mp), nothing, nothing, flags, nothing, nothing, nothing, 0, 1, 0, NaN)
    if parent !== nothing
        g.flags |= Int32(F_BOX)
        g.edgetab = todevice(be, transfertable(T, b, nothing, parent.box, parent.map, Edges))
        g.covertab = todevice(be, transfertable(T, parent.box, parent.map, b, nothing, Covered))
    end
    g
end

"""
The grids for these boxes (level 0 first, as `layout` gives them) on a backend, in precision T. `flags`: the solve's
kernel flags (F_FROZEN_SHIFT, F_NO_LAPSE_DISS, F_ORDINARY); the fluid's and the phantom field's are set from `hydro`
and `nv`.
"""
function GridSet(backend, ::Type{T}, level0::GridMap, boxes, par::Params{T}; hydro = false, nv = hydro ? 30 : 21, flags = 0, centres = Centre[], anchor = nothing,
                 subcycle = false, cap = 5) where T
    f = Int32(Int(flags) | (nv >= 32 ? Int(F_PHANTOM) : 0) | (nv >= 36 ? Int(F_WINDING) : 0) | (hydro ? Int(F_HYDRO) : 0))
    g0 = makegrid(backend, T, nv, hydro, boxes[1], level0, f, nothing)
    A = typeof(g0.u); AI = typeof(KA.zeros(backend, Int32, 1))
    grids = Grid{A}[g0]
    for b in boxes[2:end]
        push!(grids, makegrid(backend, T, nv, hydro, b, nothing, f, grids[b.parent]))
    end
    gs = GridSet{T,typeof(backend),A,AI}(backend, grids, hydro, nv, par, f, collect(Centre, centres), 0, anchor, nothing,
                                         JoinGroup{AI,A}[], Held{AI}[], Held{AI}[], 1, KA.zeros(backend, T, 1 + 8 * MOUTH_ROW), KA.zeros(backend, T, 33),
                                         subcycle, cap, 0, 0, KA.zeros(backend, T, 1), KA.zeros(backend, T, RAMP_HEAD + 1))
    setgroups!(gs)
end

"""
Put the grids into their groups (after the grids are made or changed; only when all are at one time). A grid that can
be ahead of a finer one gets the buffers for its step's dense output.
"""
function setgroups!(gs::GridSet{T}) where T
    aligned(gs) || error("the grids' groups can only be set when all grids are at one time")
    L = maximum(g.box.level for g in gs.grids); C = gs.subcycle ? min(L, gs.cap) : 0
    gs.maxgroup = C; gs.fine = 0
    gs.atlas === nothing || anchorcuts!(gs.atlas, 0)          # the cuts' anchors count from this clock: restart them with it
    for g in gs.grids
        g.group = max(0, g.box.level - (L - C)); g.span = 1 << (C - g.group); g.s0 = -g.span; g.dense = NaN
        if g.group < C && g.d1 === nothing
            g.d1 = KA.zeros(gs.backend, T, gs.nv * g.N); g.d2 = KA.zeros(gs.backend, T, gs.nv * g.N); g.d3 = KA.zeros(gs.backend, T, gs.nv * g.N)
        end
    end
    gs
end
"Whether every grid is at the same time."
aligned(gs::GridSet) = gs.fine % (1 << gs.maxgroup) == 0
"Finest steps from one aligned time to the next."
alignedsteps(gs::GridSet) = 1 << gs.maxgroup
"Whether grid g's state `u` is at a later time than the finest grids' (it has stepped and they have not caught up)."
ahead(gs::GridSet, g::Grid) = g.s0 + g.span > gs.fine
"Grid g's state at the time `tau` (in finest steps) inside its last step, from the step's dense output."
function dense!(gs::GridSet{T}, g::Grid, tau) where T
    th = (tau - g.s0) / g.span
    th >= 1 && return g.u
    th <= 0 && return g.u0
    if g.dense != th
        dense_eval!(gs.backend, GROUP)(g.t, g.u0, g.d1, g.d2, g.d3, T(gs.par.dt * g.span), T(th); ndrange = gs.nv * g.N)
        g.dense = th
    end
    g.t
end
"Grid g's state at the present time (the finest grids'): `u`, or for a grid that is ahead its dense output there."
present!(gs::GridSet, g::Grid) = ahead(gs, g) ? dense!(gs, g, gs.fine) : g.u
precision(::GridSet{T}) where T = T
wait!(gs::GridSet) = KA.synchronize(gs.backend)

"Queue a transfer of nv variables from src to dst by a table."
function runtransfer!(gs::GridSet, nv, dst::Box, dstbuf, src::Box, srcbuf, table, edgesonly)
    transfer!(gs.backend, GROUP)(dstbuf, srcbuf, table, Int32(dst.n), Int32(dst.n^3), Int32(src.n), Int32(src.n^3), Int32(nv), Int32(edgesonly); ndrange = dst.n^3)
end

"Fill the nodes inside the mouths' balls from the other mouth's surroundings (the grids `inset` picks; `src`: where a grid is read from)."
function join!(gs::GridSet, buf, inset = g -> true, src = buf)
    for _ in 1:gs.joinpasses, j in gs.joins
        d = gs.grids[j.dst]; s = gs.grids[j.src]
        inset(d) || continue
        join!(gs.backend, GROUP)(buf(d), src(s), j.idx, j.e, gs.soft, Int32(d.N), Int32(s.N), Int32(s.n), Val(gs.nv), Val(Int32(gs.flags & (F_HYDRO | F_PHANTOM | F_WINDING))); ndrange = j.count)
    end
    for h in gs.holds
        inset(gs.grids[h.grid]) || continue
        hold!(gs.backend, GROUP)(buf(gs.grids[h.grid]), h.list, Int32(gs.grids[h.grid].N), Int32(gs.nv); ndrange = h.count)
    end
end

"""
Tie the grids together in the arrays `buf` picks: the joins, then parents take their children's interiors (finest
first), then boxes take their edges from their parents (coarsest first).
"""
sync!(gs::GridSet, buf) = tie!(gs, g -> true, buf, gs.fine)

"""
The same for the grids `inset` picks, at the time `tau` (in finest steps): a grid outside them that one of them reads (a
parent, a join's source) is a coarser one that is ahead, read from its step's dense output at that time.
"""
function tie!(gs::GridSet, inset, buf, tau)
    src(g) = inset(g) ? buf(g) : dense!(gs, g, tau)
    # moving and turning mouths: the joins fill where each cut is now, not where the last alignment left it (Atlas.jl)
    gs.atlas !== nothing && followcuts!(gs.atlas, tau, Float64(gs.par.dt)) && setatlas!(gs, gs.atlas)
    gs.atlas === nothing || join!(gs, buf, inset, src)
    for i in length(gs.grids):-1:2
        g = gs.grids[i]; p = gs.grids[g.parent]
        inset(g) && inset(p) || continue
        runtransfer!(gs, gs.nv, p.box, buf(p), g.box, buf(g), g.covertab, false)
    end
    for i in 2:length(gs.grids)
        g = gs.grids[i]; p = gs.grids[g.parent]
        inset(g) || continue
        runtransfer!(gs, gs.nv, g.box, buf(g), p.box, src(p), g.edgetab, true)
    end
end
tied(gs::GridSet) = length(gs.grids) > 1 || gs.atlas !== nothing

c2p!(gs::GridSet{T}, g::Grid, cur) where T =
    hydro_c2p!(gs.backend, GROUP)(cur, g.prim, g.mat, Int32(g.n), gs.par.gamma, gs.par.rhoatm, gs.par.atmk, gs.par.alphaexc, gs.par.wmax, gs.par.chifloor, Val(g.flags); ndrange = g.N)
function rhs!(gs::GridSet{T}, g::Grid, cur, flags = g.flags) where T
    nf = crossfields(flags)
    length(gs.cross) < 2nf * g.N && (gs.cross = KA.zeros(gs.backend, T, 2nf * maximum(x -> x.N, gs.grids)))
    crossfirst!(gs.backend, GROUP)(gs.cross, cur, Int32(g.n), Int32(nf); ndrange = g.N)
    bssn_rhs!(gs.backend, GROUP)(g.k, cur, gs.cross, g.mapbuf, g.mat, g.ham, gs.mouths, gs.ramps, Int32(g.n), gs.par.sigma, gs.par.sigmain, gs.par.eta, gs.par.chifloor, Val(flags); ndrange = g.N)
end

"The whole right-hand side of grid g for the state `cur` (the fluid's primitives must be current)."
function rhsall!(gs::GridSet, g::Grid, cur)
    rhs!(gs, g, cur)
    gs.hydro && hydro_rhs!(gs.backend, GROUP)(g.k, cur, g.prim, g.mat, g.mapbuf, Int32(g.n), gs.par.gamma, gs.par.rhoatm, gs.par.alphaexc, gs.par.chifloor; ndrange = g.N)
end
"After the state has been set from outside: tie the grids together and work out the fluid's primitives."
function prepare!(gs::GridSet)
    tied(gs) && sync!(gs, g -> g.u)
    if gs.hydro
        for g in gs.grids
            c2p!(gs, g, g.u)
        end
    end
    wait!(gs)
end

"Queue `count` steps of the finest grids' time step (classical Runge–Kutta). `wait!` to have them done."
function step!(gs::GridSet, count = 1)
    for _ in 1:count
        substep!(gs)
    end
end

"""
Queue one step of the finest grids' time step: every group whose turn it is steps first (coarsest first; with all
grids in one group that is every grid, every time), and the groups that are at the new time afterwards are tied there.
"""
function substep!(gs::GridSet{T}) where T
    s = gs.fine; C = gs.maxgroup
    for grp in 0:C
        s % (1 << (C - grp)) == 0 && stepgroup!(gs, grp, s)
    end
    gs.fine = s + 1
    m = findfirst(grp -> (s + 1) % (1 << (C - grp)) == 0, 0:C) - 1          # the coarsest group that is at the new time
    inset = m == 0 ? (g -> true) : (g -> g.group >= m)
    (tied(gs) || m > 0) && tie!(gs, inset, g -> g.u, s + 1)
    for g in gs.grids
        inset(g) || continue
        enforce!(gs.backend, GROUP)(g.u, Int32(g.N), gs.par.chifloor; ndrange = g.N)
        gs.hydro && c2p!(gs, g, g.u)
    end
end

"One step of the grids of group `grp`, from the finest step s. No stage changes u: it is the step's starting state throughout."
function stepgroup!(gs::GridSet{T}, grp, s) where T
    be = gs.backend; par = gs.par; one = gs.maxgroup == 0
    ingroup = one ? (g -> true) : (g -> g.group == grp)
    for st in 1:4
        st > 1 && (tied(gs) || !one) && tie!(gs, ingroup, g -> g.t, s + RK_C[st] * (1 << (gs.maxgroup - grp)))
        for (gi, g) in enumerate(gs.grids)
            ingroup(g) || continue
            dt = T(par.dt * g.span)
            cur = st == 1 ? g.u : g.t
            gs.hydro && st > 1 && c2p!(gs, g, cur)
            rhsall!(gs, g, cur)
            for h in gs.insides
                h.grid == gi && zero_nodes!(be, GROUP)(g.k, h.list, Int32(g.N), Int32(0), Int32(gs.nv); ndrange = h.count)
            end
            nd = gs.nv * g.N
            if g.d1 === nothing
                if st == 1
                    rk_first!(be, GROUP)(g.t, g.acc, g.k, g.u, dt, T(RK_A[1]), T(RK_B[1]); ndrange = nd)
                elseif st < 4
                    rk_update!(be, GROUP)(g.t, g.acc, g.k, g.u, dt, T(RK_A[st]), T(RK_B[st]); ndrange = nd)
                else
                    rk_last!(be, GROUP)(g.u, g.acc, g.k, dt, T(RK_B[4]); ndrange = nd)
                end
            elseif st == 1
                rk_first_dense!(be, GROUP)(g.t, g.acc, g.u0, g.d1, g.d2, g.d3, g.k, g.u, dt, T(RK_A[1]), T(RK_B[1]); ndrange = nd)
            elseif st < 4
                rk_update_dense!(be, GROUP)(g.t, g.acc, g.d2, g.d3, g.k, g.u0, dt, T(RK_A[st]), T(RK_B[st]); ndrange = nd)
            else
                rk_last_dense!(be, GROUP)(g.u, g.d2, g.d3, g.acc, g.k, dt, T(RK_B[4]); ndrange = nd)
            end
        end
    end
    for g in gs.grids
        ingroup(g) && (g.s0 = s; g.dense = NaN)
    end
end

"""
The finest grid holding x at least `margin` nodes inside its faces (nothing: outside every grid). `group`: no grid of a
finer group than this (a join reads no finer grid than it fills: a finer one may not have reached the time yet).
"""
function finest(gs::GridSet, x, margin = 3; group = typemax(Int))
    for i in length(gs.grids):-1:1
        gs.grids[i].group <= group && holds(gs.grids[i], x, margin) && return gs.grids[i]
    end
    nothing
end
"""
The finest uniform grid holding the whole cube of half-width r about c (nothing: none does). A mouth's grid: the joins
are laid out on it and on every finer grid that reaches into the mouth.
"""
function holding(gs::GridSet, c, r)
    for i in length(gs.grids):-1:1
        g = gs.grids[i]
        g.map === nothing || continue
        all(holds(g, c .+ (sx * r, sy * r, sz * r), 3) for sx in (-1, 1), sy in (-1, 1), sz in (-1, 1)) && return g
    end
    nothing
end
"Whether a finer grid has the say at x (so grid `index`'s value there is a copy)."
covered(gs::GridSet, index, x) = any(gs.grids[i].parent == index && holds(gs.grids[i], x, INSET) for i in index+1:length(gs.grids))

"""
A weighted rms over the grids of one value per node (`field(g)`: a host array of each grid's nodes), over the nodes
`within(x, x − level 0's centre)` picks that `skip(x)` does not exclude, each point counted on the finest grid that
has the say there. With one grid every node counts the same; with several, by its cell's volume. NaN if a value is not
finite.
"""
function gridrms(gs::GridSet, field, within, skip; byvolume = length(gs.grids) > 1)
    c = gs.grids[1].map.center; s = 0.0; w = 0.0
    for (gi, g) in enumerate(gs.grids)
        n = g.n; f = field(g)
        for k in 3:n-4, j in 3:n-4, i in 3:n-4
            x = node(g, i, j, k)
            within(x, x .- c) || continue
            byvolume && length(gs.grids) > 1 && covered(gs, gi, x) && continue
            skip(x) && continue
            v = Float64(f[(k*n+j)*n+i+1])
            isfinite(v) || return NaN
            q = byvolume ? cell(g, i, j, k) : 1.0
            s += q * v * v; w += q
        end
    end
    sqrt(s / max(w, 1e-300))
end

"The Hamiltonian constraint, rms (see `gridrms`)."
function hamnorm(gs::GridSet, within = (x, d) -> true, skip = x -> false)
    for g in gs.grids
        rhs!(gs, g, g.u, Int32((g.flags & (F_BOX | F_PHANTOM | F_ORDINARY | F_HYDRO)) | F_HAM))
    end
    wait!(gs)
    gridrms(gs, g -> tohost(g.ham), within, skip)
end

"""
Move the boxes to where the bodies are now. Nothing happens until a body is 4 parent cells (8 of its finest) from where
its boxes were laid out, or the set of bodies changes. Boxes that come out the same are kept; a new box is filled from
its parent everywhere, then from the old boxes of its level wherever they held data. Returns whether the boxes changed.
"""
function regrid!(gs::GridSet{T}, centres, boxn, maxlevels, maxbytespervar, notes::Vector{String}) where T
    aligned(gs) || error("the boxes can only be moved when all grids are at one time")
    moved = length(centres) != length(gs.laid)
    if !moved
        for (c, l) in zip(centres, gs.laid)
            far = maximum(abs.(c.x .- l.x)); f = finest(gs, l.x)
            moved = far > 8 * (f === nothing ? gs.grids[1] : f).box.h || c.spacing != l.spacing || c.reach != l.reach
            moved && break
        end
    end
    moved || return false
    gs.laid = collect(Centre, centres)
    said = String[]
    boxes = layout(gs.grids[1].map, centres, boxn, maxlevels, maxbytespervar, said; anchor = gs.anchor)
    for x in said
        x in notes || push!(notes, x)
    end
    same(a::Box, b::Box) = a.level == b.level && a.n == b.n && sqrt(sum(abs2, a.origin .- b.origin)) < 1e-9 * a.h
    old = copy(gs.grids); kept = IdDict{Any,Int}(old[1] => 1); fresh = eltype(old)[]; next = [old[1]]
    for i in 2:length(boxes)
        b = boxes[i]
        q = findfirst(o -> o.parent >= 1 && !haskey(kept, o) && same(o.box, b) && get(kept, old[o.parent], 0) == b.parent, old)
        if q !== nothing
            old[q].box = b; kept[old[q]] = i; push!(next, old[q])
            continue
        end
        g = makegrid(gs.backend, T, gs.nv, gs.hydro, b, nothing, gs.flags, next[b.parent]); push!(fresh, g); push!(next, g)
    end
    isempty(fresh) && length(next) == length(old) && return false          # the same boxes
    for (g, i) in kept
        g.parent = i == 1 ? 0 : boxes[i].parent
    end
    for g in fresh                                                           # coarsest first: a new box's parent is ready before it
        p = next[g.parent]
        runtransfer!(gs, gs.nv, g.box, g.u, p.box, p.u, todevice(gs.backend, transfertable(T, g.box, nothing, p.box, p.map, All)), false)
        for o in old
            o.box.level == g.box.level || continue
            runtransfer!(gs, gs.nv, g.box, g.u, o.box, o.u, todevice(gs.backend, transfertable(T, g.box, nothing, o.box, nothing, All)), false)
        end
    end
    gs.grids = next
    setgroups!(gs)
    gs.atlas === nothing || setatlas!(gs, gs.atlas)                          # the joins' tables name grids and nodes
    (length(gs.grids) > 1 || gs.atlas !== nothing) && sync!(gs, g -> g.u)
    if gs.hydro
        for g in fresh
            c2p!(gs, g, g.u)
        end
    end
    wait!(gs)
    gs.regrids += 1
    true
end

"""
Hold the gauge to the stationary gauge of these time offsets' tilted slices (Offset.jl; at most 4), and of moving
mouths' tilted slices (`templates`: Mouths.jl `movingtemplates`, read where each cut is, `templategauge`), and of a lone
moving hole's trumpet (`hole` = (centre, mass); its templates are mouth 0's: Trumpet.jl `trumpettemplates`).
"""
function setramps!(gs::GridSet{T}, offsets, centre; templates = [], hole = nothing) where T
    ra = zeros(T, RAMP_HEAD); n = min(length(offsets), 4); ra[1] = n; ra[2:4] .= centre
    hole === nothing || (ra[HOLE_AT:HOLE_AT+2] .= hole[1]; ra[HOLE_AT+3] = hole[2])
    for (k, o) in enumerate(offsets[1:n])
        b = 4 + 6 * (k - 1); ra[b+1:b+3] .= o.cB; ra[b+4] = o.R; ra[b+5] = o.L; ra[b+6] = o.fB
    end
    full = rampbuffer(T, ra, templates)
    length(full) == length(gs.ramps) || (gs.ramps = KA.zeros(gs.backend, T, length(full)))
    copyto!(gs.ramps, full); gs
end

"Move a lone moving hole's gauge templates (Trumpet.jl) to where the hole is now: its centre in the ramps' fixed block."
movehole!(gs::GridSet{T}, c) where T = (copyto!(gs.ramps, HOLE_AT, T[c[1], c[2], c[3]], 1, 3); gs)

"Replace the moving mouths' gauge templates, keeping the ramps' fixed block (the time offsets and level 0's centre)."
function settemplates!(gs::GridSet{T}, templates) where T
    full = rampbuffer(T, tohost(gs.ramps)[1:RAMP_HEAD], templates)
    length(full) == length(gs.ramps) || (gs.ramps = KA.zeros(gs.backend, T, length(full)))
    copyto!(gs.ramps, full); gs
end

"The ramps buffer: the fixed block, then the templates (count, a header of 5 floats each, their data)."
function rampbuffer(::Type{T}, head, templates) where T
    nt = length(templates); out = zeros(T, RAMP_HEAD + 1 + 5nt); out[1:RAMP_HEAD] .= head; out[RAMP_HEAD+1] = nt
    for (k, (m, n, h, data, kind)) in enumerate(templates)
        hb = RAMP_HEAD + 1 + 5 * (k - 1)
        out[hb+1] = m; out[hb+2] = n; out[hb+3] = h; out[hb+4] = length(out) + 1; out[hb+5] = kind
        append!(out, T.(data))
    end
    out
end
