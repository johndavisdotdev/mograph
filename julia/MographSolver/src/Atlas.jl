# Space with wormholes as the solver holds it: the outer Cartesian chart minus a ball around every mouth, the
# surroundings of a wormhole's two balls identified by an inversion in the join sphere composed with the antipodal map
# (point to opposite point in the mouths' frames):
#   T(x) = c_o + F_o ( −(a²/ρ²) F_mᵀ (x − c_m) ),  ρ = |x − c_m|.
# T is conformal (factor Ω = a²/ρ²), keeps orientation, and with the mouths exchanged is its own inverse.
# Mouths are numbered from 1, in pairs (1 and 2 are wormhole 1's sides A and B, and so on).

"""
One mouth of a solved wormhole: the ball cut out of the outer chart. `c`: centre, `v`: its velocity, `ex/ey/ez`: the
mouth's frame, `a`: the conformal radius of the join sphere (b/2), `ain`: the radius down to which nodes are evolved
(below it they are filled from the other mouth), `depth`: how far below `ain` nodes are filled.

`ain` is 4 cells inside `a`, so that a filled node's donors, and their stencils, are all nodes the other mouth's chart
evolves outside its own sphere: the fill is explicit. Each chart therefore also evolves a strip of the other's side
(ain ≤ ρ < a), squeezed by the inversion. Near a black hole the cut bends (`Atlas.bulges`) so that neither the hole
nor its image is ever in a strip.
"""
struct MouthCut
    c::V3; v::V3; ex::V3; ey::V3; ez::V3
    a::Float64; ain::Float64; depth::Float64
    wormhole::Int; side::Int            # wormhole from 1; side 0 (A) or 1 (B)
    omega::V3                           # the frame's angular velocity (its axes turn as ė = ω × e)
end
MouthCut(c, v, ex, ey, ez, a, ain, depth, wormhole, side) = MouthCut(c, v, ex, ey, ez, a, ain, depth, wormhole, side, ZERO3)

"The cut dt later: its centre moved by v dt, its frame turned about ω by |ω| dt (Rodrigues)."
function advancemouth(m::MouthCut, dt; v = m.v)
    w = norm3(m.omega); ang = w * dt
    turn(e) = ang == 0 ? e : (k = m.omega ./ w; par = k .* dot3(k, e); per = e .- par;
                              par .+ per .* cos(ang) .+ cross3(k, per) .* sin(ang))
    MouthCut(V3(m.c .+ v .* dt), m.v, turn(m.ex), turn(m.ey), turn(m.ez), m.a, m.ain, m.depth, m.wormhole, m.side, m.omega)
end
"The cut moved to centre c with velocity v (its frame and the rest kept)."
movedcut(m::MouthCut, c, v) = MouthCut(V3(c), V3(v), m.ex, m.ey, m.ez, m.a, m.ain, m.depth, m.wormhole, m.side, m.omega)

"""
Steps in a sync (at most 4) such that no mouth moves a whole finest cell `h` in one (`dt`: the finest time step).
(Between syncs the fills follow each cut as it moves: `followcuts!`.)
"""
syncsteps(vs, h, dt) = clamp(floor(Int, (h * (1 - 1e-9)) / (dt * max(maximum(norm3, vs; init = 0.0), 1e-12))), 1, 4)
"The largest radius, about the other mouth, that this mouth's filled nodes read from."
donorreach(m::MouthCut) = m.a * m.a / (m.ain - m.depth)
tolocal(m::MouthCut, v) = (dot3(v, m.ex), dot3(v, m.ey), dot3(v, m.ez))
toworld(m::MouthCut, v) = m.ex .* v[1] .+ m.ey .* v[2] .+ m.ez .* v[3]
withcut(m::MouthCut; ain = m.ain, depth = m.depth) = MouthCut(m.c, m.v, m.ex, m.ey, m.ez, m.a, ain, depth, m.wormhole, m.side, m.omega)

"Where the cut bends round a black hole near a mouth: the ball of radius r about x is evolved in mouth `mouth`'s chart."
struct Bulge
    mouth::Int; x::V3; r::Float64
end

"What φ gains going once round a wormhole's handle: the Ellis field's total change, π/√(4π)."
const PERIOD = 0.886226925452758014

"""
The mouths and what is known of each wormhole.

`periods`: per wormhole, what φ gains going once round its handle. A lone wormhole between two spaces has `PERIOD`;
with both mouths in one space each mouth's field reaches the other (as b/distance), and the period that keeps the
throat at the radius asked for is a little less. It is fixed for the whole solve: nothing local can change it.

`bulges`: near a black hole the cut bends: the ball of radius r about x is evolved in the chart of the mouth the hole
is at, all of it, including the part inside that mouth's join sphere; the image of the ball 4 cells smaller is filled
at the other mouth instead (so that the fill stays explicit; the rim between is evolved by both).

`severed`: wormholes whose join has been cut for good. Once the throat is trapped and a horizon stands round each
mouth, nothing that happens inside can reach either outside. So each mouth is filled one last time, all the way in
(`closing`: the far side, turned inside out, is what a puncture is), and from then on evolves by itself as an
ordinary black hole.
"""
mutable struct Atlas
    mouths::Vector{MouthCut}
    periods::Vector{Float64}
    bulges::Vector{Bulge}
    severed::Vector{Bool}
    closing::Vector{Bool}
    drains::Vector{Any}                 # per wormhole, its drainhole (a `Drain`; mass 0: Ellis), set by the solve
    anchor::Vector{MouthCut}            # the cuts as last set (at an alignment), which `followcuts!` advances from
    anchortau::Float64                  # when, in finest steps
    tplv::Vector{V3}                    # the mouths' velocities the gauge templates were made for (Mouths.jl)
end
function Atlas(mouths::Vector{MouthCut})
    why = checkmouths(mouths)
    why === nothing || error(why)
    w = length(mouths) ÷ 2
    Atlas(mouths, fill(PERIOD, w), Bulge[], fill(false, w), fill(false, w), Any[nothing for _ in 1:w], copy(mouths), 0.0, [m.v for m in mouths])
end

"The cuts as they are now are where `followcuts!` advances from; `tau` the time, in finest steps."
anchorcuts!(at::Atlas, tau) = (at.anchor = copy(at.mouths); at.anchortau = Float64(tau); at)

"""
Between the mouths' updates (each alignment, Mouths.jl `movemouths!`) the fine steps fill the joins where each cut is
at that moment: its anchor advanced by its velocity and turning over the time since (`tau` in finest steps of `dt`).
Always from the anchor, so nothing compounds. True when a cut changed (the joins' tables must then be made again).
"""
function followcuts!(at::Atlas, tau, dt)
    moved = false
    for (m, an) in enumerate(at.anchor)
        (norm3(an.v) == 0 && norm3(an.omega) == 0) && continue
        nc = advancemouth(an, (Float64(tau) - at.anchortau) * dt)
        nc == at.mouths[m] && continue
        at.mouths[m] = nc; moved = true
    end
    moved
end

"The mouth joined to mouth m."
othermouth(m) = ((m - 1) ⊻ 1) + 1
issevered(at::Atlas, m) = at.severed[at.mouths[m].wormhole]

"Nothing, or why these mouths cannot be held."
function checkmouths(mouths)
    length(mouths) % 2 != 0 && return "Mouths come in pairs."
    for (i, m) in enumerate(mouths)
        (m.wormhole != (i - 1) ÷ 2 + 1 || m.side != (i - 1) % 2) && return "Mouths must be listed wormhole by wormhole, side A then side B."
        (!(m.ain - m.depth > 0.25 * m.a) || !(m.ain <= m.a)) && return "A mouth is too coarsely resolved to be joined: use a higher quality."
        for j in i+1:length(mouths)
            o = mouths[j]; d = norm3(m.c .- o.c); need = 1.25 * (donorreach(m) + donorreach(o))
            d < need && return "Two wormhole mouths are too close to solve: $(upto(d, 3)) apart, and they need $(upto(need, 3)) (about $(upto(need / (m.a + o.a), 1)) throat radii each side) for the regions that join them not to overlap."
        end
    end
    nothing
end

"T: the point about the other mouth that x (near mouth m) is."
function mapthrough(at::Atlas, m, x)
    a = at.mouths[m]; o = at.mouths[othermouth(m)]
    d = x .- a.c; om = a.a * a.a / dot3(d, d)
    o.c .+ toworld(o, tolocal(a, d) .* -om)
end

"J = ∂T/∂x (row-major, j[3(i−1)+k] = ∂T^i/∂x^k) = −Ω F_o F_mᵀ (1 − 2 n nᵀ)."
function jacobian(at::Atlas, m, x)
    a = at.mouths[m]; o = at.mouths[othermouth(m)]
    d = x .- a.c; r2 = dot3(d, d); om = a.a * a.a / r2
    t = ntuple(3) do k
        v = axis3(k)
        w = v .- d .* (2 * dot3(d, v) / r2)             # (1 − 2 n nᵀ) e_k
        toworld(o, tolocal(a, w) .* -om)
    end
    (t[1][1], t[2][1], t[3][1], t[1][2], t[2][2], t[3][2], t[1][3], t[2][3], t[3][3])
end

"The map's second derivatives, h[9(m−1) + 3(j−1) + k] = ∂²T^m/∂x^j∂x^k."
function hessian(at::Atlas, m, x)
    a = at.mouths[m]; o = at.mouths[othermouth(m)]
    d = x .- a.c; r2 = dot3(d, d); a2 = a.a * a.a
    h = zeros(27)
    for j in 1:3, k in 1:3
        # ∂_j∂_k (d_p/ρ²) = −2(δ_pk d_j + δ_pj d_k + δ_jk d_p)/ρ⁴ + 8 d_p d_j d_k/ρ⁶
        v = ntuple(p -> -2 * ((p == k ? d[j] : 0.0) + (p == j ? d[k] : 0.0) + (j == k ? d[p] : 0.0)) / (r2 * r2) + 8 * d[p] * d[j] * d[k] / (r2 * r2 * r2), 3)
        t = toworld(o, tolocal(a, v) .* -a2)
        h[3*(j-1)+k] = t[1]; h[9+3*(j-1)+k] = t[2]; h[18+3*(j-1)+k] = t[3]
    end
    h
end

"""
∂T/∂t at fixed x, from the mouths' motion and turning: T = c_o + F_o(−Ω F_mᵀ d), d = x − c_m, so
∂_t T = v_o + ω_o × (T − c_o) − J (v_m + ω_m × d).
"""
function maprate(at::Atlas, m, x)
    j = jacobian(at, m, x); mc = at.mouths[m]; oc = at.mouths[othermouth(m)]
    d = x .- mc.c; u = mc.v .+ cross3(mc.omega, d)
    oc.v .+ cross3(oc.omega, mapthrough(at, m, x) .- oc.c) .-
        (j[1] * u[1] + j[2] * u[2] + j[3] * u[3], j[4] * u[1] + j[5] * u[2] + j[6] * u[3], j[7] * u[1] + j[8] * u[2] + j[9] * u[3])
end

"The mouth whose ball of radius `radius(mouth)` holds x, or 0."
function insidemouth(at::Atlas, x, radius)
    for (i, mc) in enumerate(at.mouths)
        issevered(at, i) && continue
        d = x .- mc.c; r = radius(mc)
        dot3(d, d) < r * r && return i
    end
    0
end
"The mouth whose join sphere holds x, or 0."
insidea(at::Atlas, x) = insidemouth(at, x, m -> m.a)
"The mouth below whose evolved radius x lies, or 0."
insideain(at::Atlas, x) = insidemouth(at, x, m -> m.ain)

"x moved through joins until it is where nodes are evolved; how many joins it went through."
function resolve(at::Atlas, x)
    for c in 0:3
        m = insideain(at, x)
        m == 0 && return x, c
        x = mapthrough(at, m, x)
    end
    x, 4
end

"Is the node at x, at distance rho from mouth m's centre, filled from the other mouth (not evolved)?"
function filled(at::Atlas, m, x, rho)
    mc = at.mouths[m]; inside = rho < mc.ain
    issevered(at, m) && return false
    for b in at.bulges
        if b.mouth == m
            inside && norm3(x .- b.x) < b.r && return false
        elseif b.mouth == othermouth(m) && rho < 3 * mc.a && norm3(mapthrough(at, m, x) .- b.x) < b.r - (mc.a - mc.ain)
            return true
        end
    end
    inside
end

"""
Among filled nodes: is this one kept valid (filled by the join), rather than held flat? Those within `depth` of the
join sphere, of a bulge, or of where a bulge will be once its hole has crossed.
"""
function keptvalid(at::Atlas, m, x, rho)
    mc = at.mouths[m]
    (rho >= mc.ain - mc.depth || at.closing[mc.wormhole]) && return true
    for b in at.bulges
        b.mouth == m && norm3(x .- b.x) < b.r + mc.depth && return true
        b.mouth == othermouth(m) && norm3(x .- mapthrough(at, b.mouth, b.x)) < b.r + mc.depth && return true
    end
    false
end

# ── the joins' tables ───────────────────────────────────────────────────────────────────────
const JOIN_ROW = 64
const PAIR_J = (1, 1, 1, 2, 2, 3)
const PAIR_K = (1, 2, 3, 2, 3, 3)

# One k-slice's share of a mouth's tables on one grid: made apart (on any thread), then merged in k order, so that the
# tables come out as a one-thread scan would make them, row for row.
mutable struct JoinSlice{T}
    rows::Vector{Tuple{Int,Vector{Int32},Vector{T}}}; held::Vector{Int32}; inside::Vector{Int32}; err::Union{Nothing,String}
end
JoinSlice{T}() where T = JoinSlice{T}(Tuple{Int,Vector{Int32},Vector{T}}[], Int32[], Int32[], nothing)

"""
The nodes inside the mouths' balls, on the mouth's grid and every finer grid reaching into it (coarser grids under
them are overwritten from them). Joined nodes are filled from the other mouth's surroundings; per node, 4 integers
(the node, from 1; the first donor node per axis, from 0) and 64 numbers: [4–21] six weights per axis, [22–30] J,
[31–33] ∂T/∂t, [34] what φ gains, [35–52] ∂²T^m/∂x^j∂x^k for (jk) = xx xy xz yy yz zz, [53–55] ∂_l ln ρ² (the gradient
of the conformal weight), [56] Ω, [57–59] where the donor is within its stencil (cells from its first node), [60–62]
the donor's place in space (these places count from 0, as the C# solver's rows do). Deeper nodes are held at flat
values and never read.
Returns per (grid, donor grid) the rows, per grid the held nodes, and per grid all the nodes inside. `threaded`: the
k-slices on Julia's threads (the tables are the same either way).
"""
function jointables(gs::GridSet{T}, at::Atlas; threaded = Threads.nthreads() > 1) where T
    joins = Tuple{Int,Int,Vector{Int32},Vector{T}}[]; holds = Tuple{Int,Vector{Int32}}[]; insides = Tuple{Int,Vector{Int32}}[]
    for (m, mc) in enumerate(at.mouths)
        issevered(at, m) && continue
        closing = at.closing[mc.wormhole]
        # the mouth's own grid holds the whole join sphere; finer grids (a passing body's boxes) that reach into the
        # mouth are joined as well, node for node by the same rule
        gm = holding(gs, mc.c, 1.05 * mc.a)
        if gm === nothing
            fc = finest(gs, mc.c)
            error(fc !== nothing && fc.map === nothing ? "A wormhole mouth is not inside one refinement box." : "A wormhole mouth has no refinement box: use a quality with boxes.")
        end
        hm = gm.box.h
        (mc.depth < 3 * hm - 1e-9 || mc.a - mc.ain < 3.5 * hm) && error("A wormhole mouth is too coarsely resolved to be joined (grid spacing $(upto(hm, 4)) at level $(gm.box.level), join radius $(upto(mc.a, 3))).")
        # a bulge at the other mouth has its image here, outside the sphere: within a²/(a − R) of the centre
        span = mc.ain
        for b in at.bulges
            b.mouth == othermouth(m) && (span = max(span, min(3 * mc.a, mc.a * mc.a / max(mc.a - b.r, mc.a / 3)) + hm))
        end
        for (gi, g) in enumerate(gs.grids)
            (g.map !== nothing || g.box.level < gm.box.level) && continue
            h = g.box.h; n = g.n
            rel = mc.c .- g.box.origin
            lo(c) = max(0, floor(Int, (c - span) / h)); hi(c) = min(n - 1, ceil(Int, (c + span) / h))
            ks = lo(rel[3]):hi(rel[3]); js = lo(rel[2]):hi(rel[2]); is = lo(rel[1]):hi(rel[1])
            slices = [JoinSlice{T}() for _ in ks]
            if threaded
                Threads.@threads for s in eachindex(ks)
                    joinslice!(slices[s], gs, at, m, g, ks[s], js, is, closing)
                end
            else
                for s in eachindex(ks)
                    joinslice!(slices[s], gs, at, m, g, ks[s], js, is, closing)
                end
            end
            rows = Tuple{Int,Vector{Int32},Vector{T}}[]; held = Int32[]; inside = Int32[]
            for sl in slices
                sl.err === nothing || error(sl.err)
                append!(inside, sl.inside); append!(held, sl.held)
                for (si, idx, ev) in sl.rows
                    r = findfirst(q -> q[1] == si, rows)
                    r === nothing ? push!(rows, (si, idx, ev)) : (append!(rows[r][2], idx); append!(rows[r][3], ev))
                end
            end
            for (si, idx, ev) in rows
                push!(joins, (gi, si, idx, ev))
            end
            isempty(held) || push!(holds, (gi, held))
            isempty(inside) || push!(insides, (gi, inside))
        end
    end
    joins, holds, insides
end

"Mouth m's nodes on grid g in the slice k (see `jointables`); an error is kept in the slice, not thrown."
function joinslice!(sl::JoinSlice{T}, gs::GridSet{T}, at::Atlas, m, g, k, js, is, closing) where T
    mc = at.mouths[m]; other = at.mouths[othermouth(m)]; h = g.box.h; n = g.n
    rows = sl.rows; held = sl.held; inside = sl.inside
    for j in js, i in is
        x = node(g, i, j, k); d = x .- mc.c; rho = norm3(d)
        filled(at, m, x, rho) || continue
        p = Int32((k * n + j) * n + i + 1); push!(inside, p)
        if !keptvalid(at, m, x, rho) || (closing && rho < 0.5 * h)
            push!(held, p); continue
        end
        y = mapthrough(at, m, x)
        src = finest(gs, y, 3; group = g.group)
        if src === nothing
            closing || (sl.err = "A wormhole's join reaches outside the grids."; return sl)
            push!(held, p); continue
        end
        si = findfirst(q -> q === src, gs.grids)
        outward = unit3(y .- other.c); near = norm3(y .- other.c) < other.a + 4 * src.box.h
        r = findfirst(q -> q[1] == si, rows)
        r === nothing && (push!(rows, (si, Int32[], T[])); r = length(rows))
        idx = rows[r][2]; ev = rows[r][3]
        push!(idx, p)
        e0 = length(ev); resize!(ev, e0 + JOIN_ROW); fill!(view(ev, e0+1:e0+JOIN_ROW), zero(T))
        for a in 1:3
            q = indexof(src.box, src.map, a, y[a])
            # Near the other join sphere the stencil is moved outward (up to 2 cells along each axis, by the
            # outward normal), so that as few of its nodes as possible are that mouth's own filled nodes:
            # those are what make the two mouths' joins depend on each other (see MouthCut).
            shift = !near ? 0 : Int(sign(outward[a])) * (abs(outward[a]) > 0.3 ? 2 : abs(outward[a]) > 0.12 ? 1 : 0)
            b0 = Int(clamp(floor(q) - 2 + shift, 0, src.n - 6))
            push!(idx, Int32(b0))
            for c in 0:5
                w = 1.0
                for nn in 0:5
                    nn != c && (w *= (q - (b0 + nn)) / (c - nn))
                end
                ev[e0+4+6*(a-1)+c+1] = w
            end
            ev[e0+57+a] = q - b0; ev[e0+60+a] = y[a]
        end
        jac = jacobian(at, m, x); hes = hessian(at, m, x); rate = maprate(at, m, x)
        for c in 1:9
            ev[e0+22+c] = jac[c]
        end
        ev[e0+32] = rate[1]; ev[e0+33] = rate[2]; ev[e0+34] = rate[3]
        ev[e0+35] = mc.side == 0 ? -at.periods[mc.wormhole] : at.periods[mc.wormhole]
        for c in 0:2, q in 1:6
            ev[e0+35+6*c+q] = hes[9*c+3*(PAIR_J[q]-1)+PAIR_K[q]]
        end
        r2 = rho * rho; ev[e0+54] = 2 * d[1] / r2; ev[e0+55] = 2 * d[2] / r2; ev[e0+56] = 2 * d[3] / r2
        ev[e0+57] = mc.a * mc.a / r2
    end
    sl
end

"""
The kernels' mouth table: the count, then per mouth (`MOUTH_ROW` floats, up to 8 mouths) its centre, join radius a,
ln(a/a_in) (−1e9 once severed), velocity, the turning its coordinates carry (Ω̃, Mouths.jl `relrot`; none once
severed) and its own turning ω.
"""
function mouthtable(::Type{T}, at) where T
    mo = zeros(T, 1 + 8 * MOUTH_ROW); nm = at === nothing ? 0 : min(length(at.mouths), 8); mo[1] = nm
    for i in 1:nm
        c = at.mouths[i]; o = MOUTH_ROW * (i - 1) + 1
        mo[o+1] = c.c[1]; mo[o+2] = c.c[2]; mo[o+3] = c.c[3]; mo[o+4] = c.a; mo[o+5] = issevered(at, i) ? T(-1e9) : T(log(c.a / c.ain))
        mo[o+6] = c.v[1]; mo[o+7] = c.v[2]; mo[o+8] = c.v[3]
        w = issevered(at, i) ? ZERO3 : relrot(at, i)
        mo[o+9] = w[1]; mo[o+10] = w[2]; mo[o+11] = w[3]
        mo[o+12] = c.omega[1]; mo[o+13] = c.omega[2]; mo[o+14] = c.omega[3]
    end
    mo
end

"Set or move the joins: the tables are made again for the present grids and mouths (nothing: no wormholes)."
function setatlas!(gs::GridSet{T,B,A,AI}, at) where {T,B,A,AI}
    be = gs.backend
    empty!(gs.joins); empty!(gs.holds); empty!(gs.insides); gs.atlas = at
    copyto!(gs.mouths, mouthtable(T, at))
    at === nothing && return gs
    joins, holds, insides = jointables(gs, at)
    for (gi, si, idx, ev) in joins
        push!(gs.joins, JoinGroup{AI,A}(gi, si, length(idx) ÷ 4, todevice(be, idx), todevice(be, ev)))
    end
    for (gi, list) in holds
        push!(gs.holds, Held{AI}(gi, length(list), todevice(be, list), list))
    end
    for (gi, list) in insides
        push!(gs.insides, Held{AI}(gi, length(list), todevice(be, list), list))
    end
    gs
end

"""
Where the joins fill by linear interpolation: within each radius of each point (black holes' centres near a mouth,
and their images through it). At most 8; set between batches. `points`: (x, radius) pairs.
"""
function setsoftpoints!(gs::GridSet{T}, points) where T
    f = zeros(T, 33); n = min(length(points), 8); f[1] = n
    for i in 1:n
        x, r = points[i]; o = 4 * (i - 1) + 1
        f[o+1] = x[1]; f[o+2] = x[2]; f[o+3] = x[3]; f[o+4] = r
    end
    copyto!(gs.soft, f)
    gs
end

"""
At closing: mouth mc's lapse pre-collapsed. The closing fill puts the far side's distant region (where α ≈ 1) at the
centre of what is now a puncture (χ → 0 there); left so, the gauge does not collapse and its shocks, faster than light
where α is large, form at the centre. As moving-puncture data start, α becomes √χ within 3a/4 of the centre, blended
(smoothstep) back to the evolved lapse by a; a lapse already lower is kept. All of it is inside the horizon.
"""
function precollapse!(gs::GridSet{T}, mc) where T
    for g in gs.grids
        n = g.n
        qlo = index(g, mc.c .- mc.a); qhi = index(g, mc.c .+ mc.a)
        r(a) = max(0, floor(Int, qlo[a])):min(n - 1, ceil(Int, qhi[a]))
        (isempty(r(1)) || isempty(r(2)) || isempty(r(3))) && continue
        u = tohost(g.u); changed = false
        for k in r(3), j in r(2), i in r(1)
            rho = norm3(node(g, i, j, k) .- mc.c)
            rho < mc.a || continue
            t = clamp((mc.a - rho) / (mc.a / 4), 0.0, 1.0); w = t * t * (3 - 2t)
            p = (k * n + j) * n + i + 1; ia = 17 * g.N + p
            al = Float64(u[ia]); s = sqrt(max(Float64(u[p]), 0.0))
            s < al || continue
            u[ia] = T(al + w * (s - al)); changed = true
        end
        changed && copyto!(g.u, u)
    end
    gs
end

"""
After a closing join (and before the atlas is set again): the few nodes the last fill could not reach (a mouth's very
centre, and nodes whose far side lies off the grids) take the values of the nearest filled node along +x (or −x). They
are deep inside a horizon; only smoothness matters.
"""
function patchheld!(gs::GridSet{T}) where T
    for h in gs.holds
        g = gs.grids[h.grid]; n = g.n; set = Set(h.nodes)
        u = tohost(g.u); changed = false
        for p in h.nodes
            q = p; i = (p - 1) % n
            while q in set && i < n - 1
                q += Int32(1); i += 1
            end
            if q in set
                q = p; i = (p - 1) % n
                while q in set && i > 0
                    q -= Int32(1); i -= 1
                end
            end
            (q == p || q in set) && continue
            for v in 0:gs.nv-1
                u[v*g.N+p] = u[v*g.N+q]
            end
            changed = true
        end
        changed && copyto!(g.u, u)
    end
    gs
end
