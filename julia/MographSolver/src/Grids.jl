# Refinement: the solver's outermost grid (level 0, stretched) is too coarse near the bodies, so every massive body
# ("centre") carries a tower of uniform cubes, each with half its parent's spacing. This file is the CPU side: where
# the cubes are, and the tables by which one grid's nodes are filled from another's.
#
# Node indices here are 0-based (node i of a box is at origin + i·h), as the kernels' tables expect.

const V3 = NTuple{3,Float64}
v3(x) = (Float64(x), Float64(x), Float64(x))

"The stretched grid's node positions along one axis (the same on all three), centred on `center`."
struct GridMap
    n::Int; h::Float64; corecells::Float64; k::Float64; center::V3
    x::Vector{Float64}; j::Vector{Float64}; c2::Vector{Float64}
end
const STRETCH_WIDTH = 4.0
function gp(xi, c, k)
    z = (abs(xi) - c) / STRETCH_WIDTH
    exp(k * STRETCH_WIDTH * (z > 30 ? z : log(1 + exp(z))))
end
gpp(xi, c, k) = (z = (abs(xi) - c) / STRETCH_WIDTH; gp(xi, c, k) * k / (1 + exp(-z)) * sign(xi))
simpson(a, b, c, k) = (b - a) / 6 * (gp(a, c, k) + 4 * gp((a + b) / 2, c, k) + gp(b, c, k))
outer(g::GridMap) = g.x[end]

"A grid of n nodes whose core (±`core` cells) has spacing h and whose edge is at `rout`."
function GridMap(n::Integer, h, core, rout, center)
    half = (n - 1) / 2
    function reach(k)
        s = 0.0; xi = 0.0
        for _ in 1:ceil(Int, half * 8)
            b = min(half, xi + 1 / 8); s += simpson(xi, b, core, k); xi = b
        end
        h * s
    end
    K = 0.0
    if reach(0.0) < rout
        lo = 0.0; hi = 1.0
        while reach(hi) < rout && hi < 8; hi *= 2; end
        for _ in 1:50
            m = (lo + hi) / 2
            reach(m) < rout ? (lo = m) : (hi = m)
        end
        K = hi
    end
    x = zeros(n); j = zeros(n); c2 = zeros(n)
    for i in 0:n-1
        xi = i - half; s = 0.0; a0 = 0.0
        for _ in 1:ceil(Int, abs(xi) * 16)
            b = min(abs(xi), a0 + 1 / 16); s += simpson(a0, b, core, K); a0 = b
        end
        x[i+1] = sign(xi) * h * s
        jv = h * gp(xi, core, K); jd = h * gpp(xi, core, K)
        j[i+1] = jv; c2[i+1] = -jd / (jv * jv * jv)
    end
    GridMap(n, h, core, K, Float64.(Tuple(center)), x, j, c2)
end

"Fractional node index of offset x from the centre (clamped to the grid), reading between nodes linearly."
function xi(g::GridMap, x)
    x <= g.x[1] && return 0.0
    x >= g.x[end] && return Float64(g.n - 1)
    lo = 0; hi = g.n - 1
    while hi - lo > 1
        m = (lo + hi) >> 1
        g.x[m+1] <= x ? (lo = m) : (hi = m)
    end
    lo + (x - g.x[lo+1]) / (g.x[hi+1] - g.x[lo+1])
end
"""
Fractional node index of offset x from the centre, to the accuracy of the map itself (`xi` reads between nodes
linearly, which is not enough to interpolate fields to sixth order): Newton steps on x(ξ), integrated from the nearest
node.
"""
function xismooth(g::GridMap, x)
    q = xi(g, x)
    (q <= 0 || q >= g.n - 1) && return q
    half = (g.n - 1) / 2
    for _ in 1:4
        i = round(Int, q, RoundNearestTiesAway); a = i - half; b = q - half
        s = 0.0
        for k in 0:3
            s += simpson(a + (b - a) * k / 4, a + (b - a) * (k + 1) / 4, g.corecells, g.k)
        end
        q -= (g.x[i+1] + g.h * s - x) / (g.h * gp(b, g.corecells, g.k))
    end
    clamp(q, 0.0, g.n - 1.0)
end

"A body the grids must resolve: where it is, the finest spacing it needs, and the radius to cover at that spacing."
struct Centre
    x::V3; spacing::Float64; reach::Float64
end
"""
A cube of n nodes per side; node (i, j, k) is at origin + (i, j, k)·h. Level 0 is the stretched outer grid (its h is
the core spacing and its nodes come from its GridMap). `parent` indexes the layout's list (0 for level 0).
"""
struct Box
    level::Int; n::Int; h::Float64; origin::V3; parent::Int
end
lo(b::Box) = b.origin
hi(b::Box) = b.origin .+ (b.n - 1) * b.h
"Whether x lies at least `margin` cells inside every face."
holds(b::Box, x, margin = 0) = all(x .>= lo(b) .+ margin * b.h) && all(x .<= hi(b) .- margin * b.h)

"Cells a box keeps between its faces and any child's, and the gap under which two boxes of one level are made one."
const MARGIN = 8

mutable struct Cube
    lo::V3; hi::V3; centres::Vector{Int}; index::Int
end
gap(a::Cube, b::Cube) = maximum(max.(a.lo .- b.hi, b.lo .- a.hi))

"""
Make q a cube whose faces lie on the lattice of spacing hp anchored at `anchor` (so its origin is a node of its parent
and it has an even number of cells), moved inside ±limit of `mid` if it sticks out.
"""
function snap!(q::Cube, anchor, hp, limit, mid)
    cells = ceil(maximum(q.hi .- q.lo) / hp - 1e-9)
    l = zeros(3); u = zeros(3)
    a = 1
    while a <= 3
        c = (q.lo[a] + q.hi[a]) / 2
        j = floor((c - cells * hp / 2 - anchor[a]) / hp + 0.5)
        # keep what the cube already held inside it
        anchor[a] + j * hp > q.lo[a] + 1e-9 * hp && (j = floor((q.lo[a] - anchor[a]) / hp + 1e-9))
        l[a] = anchor[a] + j * hp; u[a] = l[a] + cells * hp
        if u[a] < q.hi[a] - 1e-9 * hp        # not wide enough once snapped: one more cell, start over
            cells += 1; a = 1
            continue
        end
        a += 1
    end
    for a in 1:3
        u[a] = l[a] + cells * hp
        if isfinite(limit) && u[a] - l[a] <= 2 * limit
            over = u[a] - (mid[a] + limit)
            if over > 0; s = ceil(over / hp - 1e-9) * hp; l[a] -= s; u[a] -= s; end
            under = mid[a] - limit - l[a]
            if under > 0; s = ceil(under / hp - 1e-9) * hp; l[a] += s; u[a] += s; end
        end
    end
    q.lo = (l[1], l[2], l[3]); q.hi = (u[1], u[2], u[3])
    q
end

function build(g0::GridMap, top::Box, centres, depth::Vector{Int}, boxn, notes, anchor)
    maxl = isempty(depth) ? 0 : maximum(depth)
    per = [Cube[] for _ in 1:maxl]
    core = g0.corecells * g0.h                       # half-width of level 0's (nearly) uniform core
    owner(l, c) = per[l][findfirst(q -> c in q.centres, per[l])]
    for l in maxl:-1:1
        h = g0.h / 2.0^l; hp = 2h
        cubes = Cube[]
        for (c, ce) in enumerate(centres)
            depth[c] < l && continue
            half = max((boxn ÷ 2) * h, depth[c] == l ? ce.reach + 4h : 0.0)
            push!(cubes, Cube(ce.x .- half, ce.x .+ half, [c], 0))
        end
        if l < maxl                                  # hold the children with a margin
            for ch in per[l+1]
                o = cubes[findfirst(q -> ch.centres[1] in q.centres, cubes)]
                o.lo = min.(o.lo, ch.lo .- MARGIN * h); o.hi = max.(o.hi, ch.hi .+ MARGIN * h)
            end
        end
        changed = true
        while changed
            changed = false
            foreach(q -> snap!(q, anchor, hp, l == 1 ? core : Inf, g0.center), cubes)
            a = 1
            while a <= length(cubes) && !changed
                b = a + 1
                while b <= length(cubes) && !changed
                    if gap(cubes[a], cubes[b]) < MARGIN * h
                        cubes[a].lo = min.(cubes[a].lo, cubes[b].lo); cubes[a].hi = max.(cubes[a].hi, cubes[b].hi)
                        append!(cubes[a].centres, cubes[b].centres); deleteat!(cubes, b); changed = true
                    end
                    b += 1
                end
                a += 1
            end
        end
        per[l] = cubes
    end
    # Level-1 boxes may have been moved inward to stay in level 0's core; their children follow, so that every box
    # keeps its margin inside its parent (a body near the core's edge is then off-centre in its boxes).
    for l in 2:maxl
        hp = g0.h / 2.0^(l - 1)
        for q in per[l]
            o = owner(l - 1, q.centres[1]); l3 = collect(q.lo); h3 = collect(q.hi)
            for a in 1:3
                over = h3[a] - (o.hi[a] - MARGIN * hp)
                if over > 1e-9 * hp; s = ceil(over / hp - 1e-9) * hp; l3[a] -= s; h3[a] -= s; end
                under = o.lo[a] + MARGIN * hp - l3[a]
                if under > 1e-9 * hp; s = ceil(under / hp - 1e-9) * hp; l3[a] += s; h3[a] += s; end
            end
            q.lo = Tuple(l3); q.hi = Tuple(h3)
        end
    end
    if maxl >= 1
        # a tower that does not fit inside level 0's core loses its levels (all of them: a box cannot hang over the edge)
        toobig = Set(c for q in per[1] if q.hi[1] - q.lo[1] > 2core + 1e-9 for c in q.centres)
        # … and a body so near the core's edge that some of its boxes, pushed inward, no longer hold it (3 cells
        # inside) keeps only the levels that do
        keep = Dict{Int,Int}()
        for l in maxl:-1:1
            hl = g0.h / 2.0^l
            for q in per[l], c in q.centres, a in 1:3
                x = centres[c].x
                (x[a] - 3hl < q.lo[a] || x[a] + 3hl > q.hi[a]) && (keep[c] = l - 1)
            end
        end
        if !isempty(keep) && isempty(toobig)
            notes === nothing || push!(notes, "$(length(keep)) bod$(length(keep) > 1 ? "ies are" : "y is") too far out for all the refinement boxes asked for to fit inside the outer grid's core: solved more coarsely there")
            d2 = copy(depth); for (c, l) in keep; d2[c] = min(d2[c], l); end
            return build(g0, top, centres, d2, boxn, nothing, anchor)
        end
        if !isempty(toobig)
            notes === nothing || push!(notes, "$(length(toobig)) bod$(length(toobig) > 1 ? "ies are" : "y is") too far from the others for refinement boxes to fit inside the outer grid's core: solved at the outer grid's spacing")
            d2 = copy(depth); for c in toobig; d2[c] = 0; end
            return build(g0, top, centres, d2, boxn, nothing, anchor)
        end
    end
    list = [top]
    for l in 1:maxl
        h = g0.h / 2.0^l
        for q in per[l]
            parent = l == 1 ? 1 : owner(l - 1, q.centres[1]).index
            q.index = length(list) + 1
            push!(list, Box(l, round(Int, (q.hi[1] - q.lo[1]) / h) + 1, h, q.lo, parent))
        end
    end
    list
end

"""
The boxes for these centres: level 0 first, then each level's boxes. Level l has spacing (level 0's core spacing) / 2^l
and its nodes lie on one lattice anchored at level 0's centre, so a box's nodes coincide with its parent's wherever the
parent is a box. A centre's tower goes down to the first level whose spacing is no more than the centre asks for. Boxes
of one level that touch are replaced by the smallest cube holding both. Every box lies inside its parent by MARGIN
parent cells, and inside level 0's core. `parent` is an index into the list (1-based; 0 for level 0).
"""
function layout(level0::GridMap, centres, boxn, maxlevels, maxbytespervar, notes::Vector{String}; anchor = nothing)
    # The boxes' common lattice: by default half a finest cell off level 0's centre, where a lone body sits, so that
    # the body is in the middle of a finest cell. A puncture on a node is singular there, and one placed unevenly
    # within its cell drifts and sheds noise at this resolution (measured: 0.01 M in 10 M, constraint 5× higher).
    org = anchor === nothing ? level0.center .+ 0.5 * (level0.h / 2.0^max(maxlevels, 1)) : anchor
    top = Box(0, level0.n, level0.h, level0.center .+ level0.x[1], 0)
    depth = Int[clamp(ceil(Int, log2(level0.h / max(c.spacing, 1e-300)) - 1e-9), 0, maxlevels) for c in centres]
    cut = 0
    while true
        d = Int[max(0, min(x, maxlevels - cut)) for x in depth]
        boxes = build(level0, top, centres, d, boxn, cut == 0 ? notes : nothing, org)
        bytes = sum(4 * b.n^3 for b in boxes)
        if bytes <= maxbytespervar || all(==(0), d)
            cut > 0 && push!(notes, "the finest $cut level$(cut > 1 ? "s" : "") of refinement would not fit in memory: bodies asking for spacing below $(round(level0.h / 2.0^(maxlevels - cut), sigdigits = 4)) are solved more coarsely than asked")
            return boxes
        end
        cut += 1
    end
end

"What a transfer fills."
@enum TransferKind begin
    Edges       # the destination's nodes within 3 of a face, from the source (a box from its parent)
    All         # every destination node the source holds
    Covered     # destination = parent, source = child: the parent's nodes well inside the child (6 child nodes from its faces)
end

"Position along axis a (1–3) of node i (0-based) of a box (level 0's nodes come from its map)."
nodex(b::Box, map, a, i) = map === nothing ? b.origin[a] + i * b.h : map.center[a] + map.x[i+1]
"Fractional node index (0-based) in a box of position x along axis a."
indexof(b::Box, map, a, x) = map === nothing ? (x - b.origin[a]) / b.h : xismooth(map, x - map.center[a])

"""
How one grid's nodes are filled from another's: per axis and destination index, 8 numbers: the first source index
(0-based) of a six-node stencil (−1: this node is not filled) and its six weights. Where a destination node coincides
with a source node the weights are a single 1; elsewhere they are the sixth-order Lagrange weights in the source's index
space (which is how the stretched level 0 is read, and written).
"""
function transfertable(::Type{T}, dst::Box, dstmap, src::Box, srcmap, kind::TransferKind) where T
    t = zeros(T, 3 * dst.n * 8)
    for a in 1:3, i in 0:dst.n-1
        o = ((a - 1) * dst.n + i) * 8; t[o+1] = -1
        x = nodex(dst, dstmap, a, i)
        srcmap !== nothing && (x <= srcmap.center[a] + srcmap.x[1] || x >= srcmap.center[a] + srcmap.x[end]) && continue
        q = indexof(src, srcmap, a, x)
        inset = kind == Covered ? 6 : 0
        (q < inset - 1e-6 || q > src.n - 1 - inset + 1e-6) && continue
        near = round(q, RoundNearestTiesAway)
        if abs(q - near) < 1e-6
            b0 = Int(clamp(near - 2, 0, src.n - 6))
            t[o+1] = b0; t[o+2+(Int(near)-b0)] = 1
            continue
        end
        b = Int(clamp(floor(q) - 2, 0, src.n - 6))
        t[o+1] = b
        for k in 0:5
            w = 1.0
            for m in 0:5
                m != k && (w *= (q - (b + m)) / (k - m))
            end
            t[o+2+k] = w
        end
    end
    t
end
