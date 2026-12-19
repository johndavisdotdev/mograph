# Light: the stored slices with the derivatives a ray needs, packed for the renderer.
# Per node 40 values: α, ∂_iα (3), β^i (3), ∂_iβ^j (9, i major), γ^ij (6), ∂_iγ^jk (18, i major). Rays use the
# Hamiltonian H = α√(γ^ij p_i p_j) − β^i p_i, which needs nothing else (not even K_ij). A solve with disks adds 5 a
# node: the disks' gas (density and temperature over their peaks at the start, Eulerian velocity: `gassnapshot!`).

const LIGHT_FIELDS = 40
"Floats before the slice times in the light header, per box slot in a slice's entry, and per mouth."
const LIGHT_HEAD = 11
const LIGHT_SLOT = 8
const LIGHT_MOUTH = 16
"The gas a node carries in the light data of a solve with disks (0 without)."
const LIGHT_GAS = 5
lightfields(s) = LIGHT_FIELDS + (isempty(s.gas) ? 0 : LIGHT_GAS)
const TRACK_SAMPLES = 384
"The most nodes one render's slices may hold (40 halves each, in one array)."
const LIGHT_BUDGET = 1_600_000_000 ÷ LIGHT_FIELDS

mutable struct LightCache
    derived::Dict{Tuple{Int,Int},Vector{Float16}}       # (slice, slot) → the block with derivatives (slot 0: level 0)
    pick::Vector{Int}; scene::Union{Nothing,Vector{Int}}     # what the header and data last handed out were made for
    header::Vector{Float32}; data::Vector{Float16}
    lock::ReentrantLock
    used::Dict{Tuple{Int,Int},Int}                            # block → the call that last read it
    tick::Int; computed::Int                                  # calls so far; blocks worked out so far
end
LightCache() = LightCache(Dict{Tuple{Int,Int},Vector{Float16}}(), Int[], nothing, Float32[], Float16[], ReentrantLock(),
                          Dict{Tuple{Int,Int},Int}(), 0, 0)

"""
Drop blocks least recently read first until those kept come to at most `cap` bytes; never one of the slices `keep`.
(The slices a film reads move by a step a frame, and those thinned to the budget alternate: a block dropped as soon as
a frame did not read it was worked out again a frame or two later, a hundred blocks and more a frame.)
"""
function trim!(cache::LightCache, keep, cap)
    lock(cache.lock) do
        total = sum(length, values(cache.derived); init = 0) * 2
        total <= cap && return
        for k in sort!(collect(keys(cache.derived)); by = k -> get(cache.used, k, 0))
            total <= cap && break
            k[1] in keep && continue
            total -= 2 * length(cache.derived[k])
            delete!(cache.derived, k); delete!(cache.used, k)
        end
    end
end

"How many times the bytes a frame reads the blocks kept between frames may come to, at least."
const LIGHT_KEEP = 4

"""
The bytes of blocks kept between frames, for frames that read `frame` bytes: MOGRAPH_LIGHT_CACHE_GB if set, else 32 GB,
or four frames' worth if that is more. (Where light reaches the camera from far back and many ways, the slices a film
reads spread over a hundred and more, thinned differently each frame: all of them have to stay, or every frame works
most of them out again.)
"""
function lightkeep(frame)
    gb = tryparse(Float64, get(ENV, "MOGRAPH_LIGHT_CACHE_GB", ""))
    max(LIGHT_KEEP * frame, gb === nothing ? 32 << 30 : round(Int, gb * (1 << 30)))
end

"The slices that fit in `budget` nodes: every 2nd, 3rd, … counted back from the latest, which is kept."
function thintobudget(pick::Vector{Int}, nodes, budget)
    for every in 1:length(pick)
        kept = reverse!([pick[i] for i in length(pick):-every:1])
        (sum(nodes, kept) <= budget || length(kept) == 1) && return kept
    end
    pick
end

"""
Which stored slices a render reads, n of them between `first` and `last`: a few spread over the whole span, most where
things change as the camera sees them (`hot`: a hole's place at the time its light left; `warm`: a wormhole's mouths
likewise; each a list of (from, to) times). Light blends linearly between slices, and a hole that moves several of its
own widths between two is drawn twice, faintly.
"""
function pickslices(snapt, first, last, n, hot, warm)
    within(w) = [i for i in first:last if any(q -> snapt[i] >= q[1] && snapt[i] <= q[2], w)]
    function spread(from, k)
        (isempty(from) || k <= 0) && return Int[]
        k >= length(from) && return collect(from)
        [from[round(Int, (length(from) - 1) * i / max(1, k - 1))+1] for i in 0:k-1]
    end
    all = collect(first:last)
    n = max(2, min(n, length(all)))
    h = within(hot); w = within(warm)
    isempty(h) && isempty(w) && return unique(spread(all, n))
    sparse = max(2, n ÷ 10); rest = n - sparse
    nh = isempty(h) ? 0 : isempty(w) ? rest : rest * 5 ÷ 8
    set = Set(spread(all, sparse))
    union!(set, spread(h, nh))
    union!(set, spread(w, n - length(set)))
    for i in spread(all, n)
        length(set) >= n && break
        push!(set, i)
    end
    sort!(collect(set))
end

"One block (level 0 for slot 0, else a box) of slice `sl` with the derivatives a ray needs."
function derived(s::Solved, cache::LightCache, sl, slot)
    got = lock(cache.lock) do
        g = get(cache.derived, (sl, slot), nothing)
        g === nothing || (cache.used[(sl, slot)] = cache.tick)
        g
    end
    got === nothing || return got
    if slot == 0
        ns = s.snapn; src = s.snaps[sl]; xs = [s.map.x[i*s.stride+1] for i in 0:ns-1]
    else
        b = s.boxsnaps[sl][slot]; ns = b.ns; src = b.data; xs = [i * b.spacing for i in 0:ns-1]
    end
    nn = ns^3
    gu = Vector{Float32}(undef, 6nn); al = Vector{Float32}(undef, nn); be = Vector{Float32}(undef, 3nn)
    Threads.@threads for p in 0:nn-1
        @inbounds begin
            o = 10p
            al[p+1] = src[o+1]
            for i in 1:3
                be[3p+i] = src[o+1+i]
            end
            g0 = Float64(src[o+5]); g1 = Float64(src[o+6]); g2 = Float64(src[o+7]); g3 = Float64(src[o+8]); g4 = Float64(src[o+9]); g5 = Float64(src[o+10])
            c0 = g3 * g5 - g4 * g4; c1 = g2 * g4 - g1 * g5; c2 = g1 * g4 - g2 * g3
            det = g0 * c0 + g1 * c1 + g2 * c2; id = abs(det) > 1e-30 ? 1 / det : 0.0
            gu[6p+1] = c0 * id; gu[6p+2] = c1 * id; gu[6p+3] = c2 * id
            gu[6p+4] = (g0 * g5 - g2 * g2) * id; gu[6p+5] = (g1 * g2 - g0 * g4) * id; gu[6p+6] = (g0 * g3 - g1 * g1) * id
        end
    end
    F = lightfields(s); gb = F > LIGHT_FIELDS ? s.gas[sl][slot+1] : nothing
    out = Vector{Float16}(undef, nn * F)
    Threads.@threads for k in 0:ns-1
        @inbounds for j in 0:ns-1, i in 0:ns-1
            p = (k * ns + j) * ns + i; I = (i, j, k); o = p * F
            out[o+1] = al[p+1]
            for a in 0:2
                st = a == 0 ? 1 : a == 1 ? ns : ns * ns; ia = I[a+1]
                pm = ia > 0 ? p - st : p; pp = ia < ns - 1 ? p + st : p
                inv = 1 / (xs[min(ia + 1, ns - 1)+1] - xs[max(ia - 1, 0)+1])
                out[o+2+a] = (al[pp+1] - al[pm+1]) * inv
                for b in 0:2
                    out[o+8+3a+b] = (be[3pp+b+1] - be[3pm+b+1]) * inv
                end
                for q in 0:5
                    out[o+23+6a+q] = clamp((gu[6pp+q+1] - gu[6pm+q+1]) * inv, -60000.0, 60000.0)
                end
            end
            for b in 0:2
                out[o+5+b] = be[3p+b+1]
            end
            for q in 0:5
                out[o+17+q] = clamp(gu[6p+q+1], -60000.0f0, 60000.0f0)
            end
            if gb !== nothing
                for q in 1:LIGHT_GAS
                    out[o+LIGHT_FIELDS+q] = gb[LIGHT_GAS*p+q]
                end
            end
        end
    end
    lock(cache.lock) do
        cache.derived[(sl, slot)] = out; cache.used[(sl, slot)] = cache.tick; cache.computed += 1
    end
    out
end

"The index (from 0) of the last recorded time at or before tk, as the C# solver's search finds it."
function recordbefore(t, tk)
    lo = 0; hi = length(t) - 1
    while hi - lo > 1
        mid = (lo + hi) >> 1
        t[mid+1] <= tk ? (lo = mid) : (hi = mid)
    end
    lo
end

"""
    lightdata(s, t; maxslices, camera, sceneindex) -> (header, data)

The slices a render at film time t needs (the latest few up to t), and the lookup tables, for the GPU.

Header: [0] level 0's nodes a side, [1] slices S, [2] table size, [3] [4] level 0's extent (offsets from the centre),
[5–7] the centre, [8] box slots per slice G, [9] the number of wormhole mouths, [10] the gas halves a node carries
after the 40 (0, or 5 with disks); from 11: the slice times (S), level
0's node offsets, the table (node index as a function of offset); then per slice: level 0's data offset (two floats:
low 24 bits, the rest), and G slots of 8 floats, finest first: present, nodes a side, origin (3), spacing, data offset
(2). Offsets count nodes; data are 40 halves per node (45 with gas). Then the mouths, 16 floats each: centre, join radius a, the
frame's three axes (a mouth's partner is the next or the one before), and on mouth B of a wormhole with a time offset
the starting slice's ramp (R, L, f_B; Offset.jl), zeros otherwise. Then where each of the scene's holes was over
the slices' span (for what is painted round a hole: its disk is drawn where the light finds the hole, not where the
hole is now): count, samples, first time, time between; per track the scene's body index, then (x, y, z, crossings) per
sample. A hole that fell into a closed mouth has no place from then on (NaN).

`camera`: where the camera is (slices are then picked where its light left the holes and mouths). `sceneindex`: per
body, its index in the scene (−1: not drawn), for the tracks. The same arrays come back while the same slices are
needed (so the renderer need not upload them again).
"""
function lightdata(s::Solved, t; maxslices = 96, camera = nothing, sceneindex = nothing)
    cache = s.light === nothing ? (s.light = LightCache()) : s.light::LightCache
    lock(() -> cache.tick += 1, cache.lock)
    # the camera's time on the solver's slices: film time t less the offsets' tilt where it stands (Offset.jl)
    T = t * s.lightspeed - (camera === nothing ? 0.0 : sum(o -> offsetf(o, Tuple(camera))[1], s.offsets; init = 0.0))
    snapt = s.snapt; map = s.map; at = s.atlas
    last = findfirst(x -> x > T, snapt); last === nothing && (last = length(snapt))
    # the slices light seen now could have crossed: back as far as light takes to cross the grid, spread evenly
    lookback = 2 * outer(map)
    first = findfirst(x -> x >= snapt[last] - lookback, snapt); first === nothing && (first = 1)
    nodes(sl) = s.snapn^3 + sum(b -> b.ns^3, s.boxsnaps[sl]; init = 0)
    hot = Tuple{Float64,Float64}[]; warm = Tuple{Float64,Float64}[]
    if camera !== nothing && at !== nothing
        # when the light now reaching the camera left each mouth, and each hole (straight, or by way of a wormhole)
        cl(x) = clamp(x, s.t[1], s.t[end])
        for (m, mc) in enumerate(at.mouths)
            oc = at.mouths[othermouth(m)]; dm = norm3(camera .- mc.c)
            push!(warm, (T - dm - 3 * mc.a, T - dm + mc.a))
            for (bi, b) in enumerate(s.bodies)
                b.kind == HOLE || continue
                direct = T; through = T
                for _ in 1:3
                    direct = T - norm3(camera .- sampleat(s, bi, cl(direct)).x)
                    through = T - dm - norm3(sampleat(s, bi, cl(through)).x .- oc.c)
                end
                push!(hot, (direct - mc.a, direct + mc.a)); push!(hot, (through - mc.a, through + mc.a))
            end
        end
    end
    fit = max(2, min(maxslices, LIGHT_BUDGET ÷ max(1, maximum(nodes, first:last))))
    pick = thintobudget(pickslices(snapt, first, last, fit, hot, warm), nodes, LIGHT_BUDGET)
    # the header holds the holes' tracks, for the scene's bodies: the same slices for other bodies are a new header (and
    # new data arrays, which is how a host holding the last ones learns that they changed)
    scene = sceneindex === nothing ? nothing : collect(Int, sceneindex)
    lock(cache.lock) do
        cache.pick == pick && cache.scene == scene && !isempty(cache.header)
    end && return cache.header, cache.data
    ns = s.snapn; nsl = length(pick)
    G = maximum(sl -> length(s.boxsnaps[sl]), pick)
    xs = [map.x[i*s.stride+1] for i in 0:ns-1]
    tablen = 4096
    F = lightfields(s)
    header = Float32[ns, nsl, tablen, xs[1], xs[end], map.center[1], map.center[2], map.center[3], G, at === nothing ? 0 : length(at.mouths), F - LIGHT_FIELDS]
    append!(header, (snapt[sl] for sl in pick))
    append!(header, xs)
    for i in 0:tablen-1
        x = xs[1] + (xs[end] - xs[1]) * i / (tablen - 1)
        lo = 0; hi = ns - 1
        while hi - lo > 1
            m = (lo + hi) >> 1
            xs[m+1] <= x ? (lo = m) : (hi = m)
        end
        push!(header, lo + clamp((x - xs[lo+1]) / (xs[hi+1] - xs[lo+1]), 0.0, 1.0))
    end
    # where each block goes
    blocks = Tuple{Int,Int,Int}[]; total = 0
    offset(o) = (push!(header, o & 0xFFFFFF); push!(header, o >> 24))
    for sl in pick
        push!(blocks, (sl, 0, total)); offset(total); total += ns^3
        for g in 1:G
            if g > length(s.boxsnaps[sl])
                append!(header, zeros(Float32, LIGHT_SLOT)); continue
            end
            b = s.boxsnaps[sl][g]
            append!(header, (1, b.ns, b.origin[1], b.origin[2], b.origin[3], b.spacing))
            push!(blocks, (sl, g, total)); offset(total); total += b.ns^3
        end
    end
    if at !== nothing
        for (m, mc) in enumerate(at.mouths)
            # a time offset's ramp rides on mouth B's entry (R, L, f_B: Offset.jl), zeros otherwise
            o = iseven(m) ? findfirst(o -> o.wormhole == m ÷ 2, s.offsets) : nothing
            ramp = o === nothing ? (0.0, 0.0, 0.0) : (s.offsets[o].R, s.offsets[o].L, s.offsets[o].fB)
            append!(header, (mc.c..., mc.a, mc.ex..., mc.ey..., mc.ez..., ramp...))
        end
        # mouths that moved: mouth 0's slot 13 says that each slice's mouths follow the tracks (`slicemouths`)
        moved = length(s.snapmouths) == length(snapt) && any(sl -> s.snapmouths[sl] != at.mouths, pick)
        moved && (header[mouthsat(header)+14] = 1)

    end
    tracks = Tuple{Int,Int}[]
    if sceneindex !== nothing
        for (bi, b) in enumerate(s.bodies)
            b.kind == HOLE && sceneindex[bi] >= 0 && push!(tracks, (sceneindex[bi], bi))
        end
    end
    ta = snapt[pick[1]]; tb = max(snapt[pick[end]], ta + 1e-6); dtk = (tb - ta) / (TRACK_SAMPLES - 1)
    append!(header, (length(tracks), TRACK_SAMPLES, ta, dtk))
    for (si, bi) in tracks
        push!(header, si)
        for k in 0:TRACK_SAMPLES-1
            tk = clamp(ta + k * dtk, s.t[1], s.t[end]); sm = sampleat(s, bi, tk); b = s.bodies[bi]
            gone = b.fellin && tk >= b.fellat
            append!(header, (gone ? NaN : sm.x[1], sm.x[2], sm.x[3], s.c[recordbefore(s.t, tk)+1][bi]))
        end
    end
    if at !== nothing && header[mouthsat(header)+14] == 1
        # per slice (as picked), each mouth then: centre, join radius a, the frame's axes (13 floats)
        for sl in pick, mc in s.snapmouths[sl]
            append!(header, (mc.c..., mc.a, mc.ex..., mc.ey..., mc.ez...))
        end
        # then per slice each mouth's velocity and turning (6 floats: `slicemotion`)
        for sl in pick, mc in s.snapmouths[sl]
            append!(header, (mc.v..., mc.omega...))
        end
    end
    data = Vector{Float16}(undef, total * F)
    for (sl, slot, off) in blocks
        d = derived(s, cache, sl, slot)
        copyto!(data, off * F + 1, d, 1, length(d))
    end
    trim!(cache, pick, lightkeep(2 * length(data)))
    lock(cache.lock) do
        cache.pick = pick; cache.scene = scene; cache.header = header; cache.data = data
    end
    header, data
end

"Where the mouths' block starts in a light header (0-based)."
mouthsat(h) = LIGHT_HEAD + Int(h[2]) + Int(h[1]) + Int(h[3]) + Int(h[2]) * (2 + LIGHT_SLOT * Int(h[9]))
"""
Where slice `sl`'s (1-based, as picked) mouths start (0-based) and their stride: the per-slice block after the tracks
when the header has one (mouth 0's slot 13 is 1), else the mouths' block.
"""
function slicemouths(h, sl)
    at = mouthsat(h); M = Int(h[10])
    (sl == 0 || M == 0 || h[at+14] != 1) && return at, LIGHT_MOUTH
    tr = at + LIGHT_MOUTH * M; ntr = Int(h[tr+1]); nsmp = Int(h[tr+2])
    tr + 4 + ntr * (1 + 4 * nsmp) + 13 * M * (sl - 1), 13
end

"""
Where slice `sl`'s (1-based, as picked) mouths' velocities and turning start (0-based) and their stride (6: v, ω), or
−1 when the header holds no per-slice mouths (none moved: all at rest).
"""
function slicemotion(h, sl)
    at = mouthsat(h); M = Int(h[10])
    (M == 0 || h[at+14] != 1) && return -1, 6
    first, _ = slicemouths(h, 1)
    first + 13 * M * Int(h[2]) + 6 * M * (sl - 1), 6
end

"""
A ray inside a mouth's join sphere is carried to the other mouth (the render kernel's nrCross, line for line):
x → T(x), and its momentum, a covector, by the inverse transpose of T's derivative,
p → −(ρ²/a²) F_o (1 − 2 n nᵀ) F_mᵀ p. `h`: a light header; `sl`: the slice (1-based, as picked) whose mouths
to use, 0 the mouths' block. Returns (x, p, the mouth it left by from 0, or −1).
"""
function crosslight(x, p, h, sl = 0)
    M = Int(h[10]); at, st = slicemouths(h, sl)
    v(e) = (Float64(h[e+1]), Float64(h[e+2]), Float64(h[e+3]))
    for m in 0:M-1
        e = at + st * m
        d = x .- v(e); r2 = dot3(d, d); a = Float64(h[e+4])
        (r2 >= a * a || r2 < 1e-12) && continue
        o = at + st * (m ⊻ 1)
        ex = v(e + 4); ey = v(e + 7); ez = v(e + 10); ox = v(o + 4); oy = v(o + 7); oz = v(o + 10)
        om = a * a / r2
        dl = (dot3(d, ex), dot3(d, ey), dot3(d, ez)); pl = (dot3(p, ex), dot3(p, ey), dot3(p, ez))
        yl = dl .* -om; ql = (pl .- dl .* (2 * dot3(dl, pl) / r2)) .* (-1 / om)
        return v(o) .+ ox .* yl[1] .+ oy .* yl[2] .+ oz .* yl[3], ox .* ql[1] .+ oy .* ql[2] .+ oz .* ql[3], m
    end
    x, p, -1
end
