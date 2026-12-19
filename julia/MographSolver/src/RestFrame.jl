# A lone moving hole with a solved disk, solved in its rest frame and seen from the lab.
#
# In the lab, a fast puncture's coordinates do not keep up with it (Bowen–York data and the moving-puncture gauge: a
# 0.7c hole crawls at 0.45c and its disk starts 10–15% out of balance), and a gauge held to its boosted trumpet drifts
# without converging (Trumpet.jl). At rest the hole and its disk hold (one inner orbit: radius +1.4%, height +3.7%).
# The spacetime of a lone hole moving at v is the rest one, Lorentz-transformed: exact. So the solve is done at rest,
# and every lab snapshot is rebuilt from it: each lab event (t, x) is the rest event (T, X) = Λ(t, x − x₀) (x₀ the hole
# at film start), where the rest snapshots are read (linear in time, trilinear in space, the finest box first) and the
# 4-metric carried back. Lab points whose rest event lies outside the rest grid read the static hole (isotropic
# Schwarzschild); rest times before the first snapshot or after the last read the nearest (the hole and disk are
# stationary there to the solve's own accuracy).

"A rest-frame solve: the hole's lab velocity, where it is at film start, and the rest solver time of that event."
struct RestFrame
    v::V3; x0::V3; Ts0::Float64
end

lorentz(v) = 1 / sqrt(1 - dot3(v, v))

"""
    restevent(rf, t, x) -> (Ts, Y)

The rest solve's time and position of the lab event (t, x): Ts = Ts0 + γ(t − v·(x − x₀)), and Y = x₀ + X with
X = d + n((γ − 1)(n·d) − γ|v|t), d = x − x₀ (the hole at rest at x₀ in the rest solve).
"""
function restevent(rf::RestFrame, t, x)
    v = rf.v; v2 = dot3(v, v); d = x .- rf.x0
    v2 < 1e-24 && return (rf.Ts0 + t, x)
    g = lorentz(v); vm = sqrt(v2); n = v ./ vm
    (rf.Ts0 + g * (t - dot3(v, d)), rf.x0 .+ d .+ n .* ((g - 1) * dot3(n, d) - g * vm * t))
end

"""
    labfromrest(v, f) -> (α, β¹, β², β³, γ_xx, γ_xy, γ_xz, γ_yy, γ_yz, γ_zz)

The lab's lapse, shift and spatial metric from the rest frame's `f` (the same ten) at the same event: the inverse
4-metric carried by Λ⁻¹ gives α = (−g^00)^(−½) and β^i = −g^0i/g^00 (no difference of large numbers near a puncture),
the lower one by Λ the spatial metric.
"""
labfromrest(v, f) = labfromrest(trumpetboost(v, ZERO3)[1], trumpetboost(.-v, ZERO3)[1], f)
function labfromrest(L, Li, f)
    a = max(f[1], 1e-6); b = (f[2], f[3], f[4]); gm = (f[5], f[6], f[7], f[8], f[9], f[10])
    gu = inv3(gm); ia2 = 1 / (a * a)
    bl = ntuple(i -> sum(gm[tsix(i, j)] * b[j] for j in 1:3), 3)
    gr(p, q) = p == 1 && q == 1 ? -a * a + dot3(bl, b) : p == 1 ? bl[q-1] : q == 1 ? bl[p-1] : gm[tsix(p - 1, q - 1)]
    gri(p, q) = p == 1 && q == 1 ? -ia2 : p == 1 ? b[q-1] * ia2 : q == 1 ? b[p-1] * ia2 : gu[tsix(p - 1, q - 1)] - b[p-1] * b[q-1] * ia2
    up(m, n) = sum(Li[m][p] * Li[n][q] * gri(p, q) for p in 1:4, q in 1:4)
    lo(m, n) = sum(L[p][m] * L[q][n] * gr(p, q) for p in 1:4, q in 1:4)
    g00 = min(up(1, 1), -1e-12)          # timelike lab normal: −g^00 > 0 (guarded against rounding at a puncture)
    (1 / sqrt(-g00), -up(1, 2) / g00, -up(1, 3) / g00, -up(1, 4) / g00,
     lo(2, 2), lo(2, 3), lo(2, 4), lo(3, 3), lo(3, 4), lo(4, 4))
end

lower3(gm, v) = (gm[1] * v[1] + gm[2] * v[2] + gm[3] * v[3], gm[2] * v[1] + gm[4] * v[2] + gm[5] * v[3], gm[3] * v[1] + gm[5] * v[2] + gm[6] * v[3])

"""
    labgas(Li, rest, lab, q) -> (ρ, Θ, v¹, v², v³)

The gas at an event as the lab has it, from the rest solve's `q` = (density, temperature, Eulerian velocity) and the two
frames' ten there (`rest`, `lab`): density and temperature are the fluid's own (scalars); its 4-velocity
u = W(1/α, v − β/α) is carried by Λ⁻¹ (`Li`) and split again on the lab's slices, v = (u^i/u^t + β^i)/α.
"""
function labgas(Li, rest, lab, q)
    a = max(rest[1], 1e-6); b = (rest[2], rest[3], rest[4]); gm = (rest[5], rest[6], rest[7], rest[8], rest[9], rest[10])
    v = (q[3], q[4], q[5]); v2 = dot3(v, lower3(gm, v))
    W = 1 / sqrt(max(1 - v2, 1e-6))
    u = (W / a, W * (v[1] - b[1] / a), W * (v[2] - b[2] / a), W * (v[3] - b[3] / a))
    ul = ntuple(m -> sum(Li[m][p] * u[p] for p in 1:4), 4)
    al = max(lab[1], 1e-6)
    (q[1], q[2], (ul[2] / ul[1] + lab[2]) / al, (ul[3] / ul[1] + lab[3]) / al, (ul[4] / ul[1] + lab[4]) / al)
end

"The lab's lapse, shift and metric at the lab event (t, x), from `restfield(Ts, Y)` (the rest solve's ten)."
labfields(rf::RestFrame, restfield, t, x) = labfromrest(rf.v, restfield(restevent(rf, t, x)...))

"One rest snapshot, as `snapsample` reads it: level 0 on its map every `stride` nodes (`ns` a side), and its boxes."
struct RestSnap
    map::GridMap; stride::Int; ns::Int; data::Vector{Float16}; boxes::Vector{BoxSnap}
    gas::Vector{Vector{Float16}}         # level 0's gas then each box's (5 a node), or none
    xs::Vector{Float64}                  # level 0's stored node positions along an axis, from the map's centre
end
RestSnap(map, stride, ns, data, boxes, gas = Vector{Float16}[]) = RestSnap(map, stride, ns, data, boxes, gas, [map.x[i*stride+1] for i in 0:ns-1])

"Where Y is read in a rest snapshot: (block: 0 level 0, else the box's index; nodes a side; i, j, k; fx, fy, fz), or nothing outside."
function locate(s::RestSnap, Y)
    for (bi, b) in enumerate(s.boxes)
        g = (Y .- b.origin) ./ b.spacing
        all(q -> 0 <= q <= b.ns - 1, g) || continue
        i = clamp.(floor.(Int, g), 0, b.ns - 2)
        return (bi, b.ns, i..., (g .- i)...)
    end
    d = Y .- s.map.center
    bx = bracket(s.xs, d[1]); by = bracket(s.xs, d[2]); bz = bracket(s.xs, d[3])
    (bx === nothing || by === nothing || bz === nothing) && return nothing
    (0, s.ns, bx[1] - 1, by[1] - 1, bz[1] - 1, bx[2], by[2], bz[2])
end

"Index i and fraction f with xs[i] ≤ x ≤ xs[i+1] (1-based), or nothing outside."
function bracket(xs, x)
    (x < xs[1] || x > xs[end]) && return nothing
    i = clamp(searchsortedlast(xs, x), 1, length(xs) - 1)
    (i, (x - xs[i]) / (xs[i+1] - xs[i]))
end

"Trilinear read of K fields, node-major (K a node, ns a side), at fractional node (i, j, k) + (fx, fy, fz) (0-based i)."
function trilinear(data, ::Val{K}, ns, i, j, k, fx, fy, fz) where K
    out = zeros(K)
    for c in 0:1, b in 0:1, a in 0:1
        w = (a == 0 ? 1 - fx : fx) * (b == 0 ? 1 - fy : fy) * (c == 0 ? 1 - fz : fz)
        w == 0 && continue
        o = K * (((k + c) * ns + (j + b)) * ns + (i + a))
        for q in 1:K
            out[q] += w * Float64(data[o+q])
        end
    end
    NTuple{K,Float64}(out)
end

"The static hole of mass M at c (isotropic Schwarzschild: α = (1 − M/2r)/(1 + M/2r), β = 0, γ = ψ⁴δ) at Y."
function statichole(c, M, Y)
    r = max(norm3(Y .- c), 1e-6); q = M / (2r); p4 = (1 + q)^4
    ((1 - q) / (1 + q), 0.0, 0.0, 0.0, p4, 0.0, 0.0, p4, 0.0, p4)
end

"""
    snapsample(snap, Y; hole = nothing) -> the ten fields at Y

From the finest box holding Y (they are stored finest first), else level 0, else the static hole `hole` = (centre,
mass) (flat without one).
"""
function snapsample(s::RestSnap, Y; hole = nothing)
    at = locate(s, Y)
    at === nothing && return hole === nothing ? (1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 0.0, 1.0) : statichole(hole[1], hole[2], Y)
    trilinear(at[1] == 0 ? s.data : s.boxes[at[1]].data, Val(10), at[2:end]...)
end

"The gas at Y in a rest snapshot (none outside the grid)."
function gassample(s::RestSnap, Y)
    at = locate(s, Y)
    at === nothing && return (0.0, 0.0, 0.0, 0.0, 0.0)
    trilinear(s.gas[at[1]+1], Val(5), at[2:end]...)
end

"The two snapshots about time t and the weight of the second (the nearest one alone outside their range)."
function timeweights(ts, t)
    t <= ts[1] && return (1, 1, 0.0)
    t >= ts[end] && return (length(ts), length(ts), 0.0)
    k = searchsortedlast(ts, t)
    (k, k + 1, (t - ts[k]) / (ts[k+1] - ts[k]))
end

# ── the solve ─────────────────────────────────────────────────────────────────────────────────

"""
The body a solve may do in its rest frame (a lone hole, moving, with a solved disk, no wormholes and nothing else), or
nothing. `q.restframe` false turns it off; an explicit `q.trumpet = true` asks for the lab-frame route instead.
"""
function restframehole(bodies, wormholes, q)
    something(q.restframe, q.trumpet !== true) || return nothing
    (isempty(wormholes) && length(bodies) == 1) || return nothing
    b = bodies[1]; v2 = dot3(b.v, b.v)
    (b.kind == HOLE && b.torus !== nothing && v2 > 1e-8 && v2 < 1) ? b : nothing
end

"""
The lab's ten at lab event (t, x), from the rest snapshots `snaps` at rest times `ts` (Λ and Λ⁻¹ in L, Li); with
`gas`, also the gas there as the lab has it (`labgas`).
"""
function labsample(rf::RestFrame, L, Li, snaps, ts, hole, t, x; gas = false)
    Ts, Y = restevent(rf, t, x)
    k1, k2, w = timeweights(ts, Ts)
    f = snapsample(snaps[k1], Y; hole)
    w > 0 && (f = f .+ w .* (snapsample(snaps[k2], Y; hole) .- f))
    lab = labfromrest(L, Li, f)
    gas || return lab
    q = gassample(snaps[k1], Y)
    w > 0 && (q = q .+ w .* (gassample(snaps[k2], Y) .- q))
    (lab, q[1] > 0 ? labgas(Li, f, lab, q) : (0.0, q[2], 0.0, 0.0, 0.0))
end

function putten!(out, p, f)
    K = length(f); o = K * p
    @inbounds for q in 1:K
        out[o+q] = Float16(clamp(f[q], -60000.0, 60000.0))
    end
end

"""
The lab's snapshot at lab time t: level 0 on the lab map, and each of the rest solve's boxes (as they were at the hole's
own time then), the same size and spacing, centred where the hole is in the lab.
"""
function labsnapshot!(s::Solved, rf::RestFrame, L, Li, snaps, ts, hole, t)
    ns = s.snapn; xs = [s.map.x[i*s.stride+1] for i in 0:ns-1]; c = s.map.center
    gas = !isempty(snaps[1].gas)
    lev0 = Vector{Float16}(undef, 10ns^3); gas0 = gas ? Vector{Float16}(undef, 5ns^3) : Float16[]
    Threads.@threads for p in 0:ns^3-1
        i = p % ns; j = (p ÷ ns) % ns; k = p ÷ (ns * ns)
        r = labsample(rf, L, Li, snaps, ts, hole, t, c .+ (xs[i+1], xs[j+1], xs[k+1]); gas)
        gas ? (putten!(lev0, p, r[1]); putten!(gas0, p, r[2])) : putten!(lev0, p, r)
    end
    gs = [gas0]
    _, near, _ = timeweights(ts, rf.Ts0 + t / lorentz(rf.v))         # the rest snapshot at the hole's own time
    here = rf.x0 .+ rf.v .* t
    bs = BoxSnap[]
    for b in snaps[near].boxes
        o = here .+ (b.origin .- rf.x0); bn = b.ns; sp = b.spacing
        data = Vector{Float16}(undef, 10bn^3); gd = gas ? Vector{Float16}(undef, 5bn^3) : Float16[]
        Threads.@threads for p in 0:bn^3-1
            i = p % bn; j = (p ÷ bn) % bn; k = p ÷ (bn * bn)
            r = labsample(rf, L, Li, snaps, ts, hole, t, o .+ (i, j, k) .* sp; gas)
            gas ? (putten!(data, p, r[1]); putten!(gd, p, r[2])) : putten!(data, p, r)
        end
        push!(bs, BoxSnap(b.level, bn, o, sp, data)); push!(gs, gd)
    end
    push!(s.snaps, lev0); push!(s.boxsnaps, bs); push!(s.snapt, t)
    gas && push!(s.gas, gs)
end

"""
    solveatrest(backend, T, hole, c, tend, q, progress, ct) -> Solved

Solve a lone moving hole with its solved disk in its rest frame and return the solve as the lab sees it: the hole at
x₀ + vt, snapshots rebuilt by Lorentz transform (see the top of this file), the disk's record in its own time.
"""
function solveatrest(backend, ::Type{T}, hole::Body, c, tend, q::SolveOptions, progress, ct) where T
    v = hole.v; g = lorentz(v); rf = RestFrame(v, hole.x, 0.0)
    rb = deepcopy(hole); rb.v = ZERO3
    reach = torusreach(fmtorus(rb, rb.torus)) + 2 * rb.m
    trest = tend / g + g * norm3(v) * reach          # the disk's trailing side at film end is that late in its own time
    names = fieldnames(SolveOptions)
    rq = SolveOptions(; merge(NamedTuple{names}(Tuple(getfield(q, f) for f in names)), (restframe = false, trumpet = false))...)
    rs = Solved([rb], c)
    run!(rs, backend, T, rq, trest, progress === nothing ? nothing : (fr, note) -> progress(0.9 * fr, note), ct)
    progress === nothing || progress(0.9, "seeing the hole and its disk from the lab")

    s = Solved([hole], c)
    s.crashed = rs.crashed
    s.endt = min(tend, g * rs.endt)
    for f in (:events, :hamstart, :hamend, :levels, :gridcount, :holelevels, :regrids, :boxhistory, :finestspacing,
              :totalmass, :rest, :hztick, :hzseconds, :deviceseconds, :phases, :syncs, :tori)
        setfield!(s, f, getfield(rs, f))
    end
    s.notes = copy(rs.notes)
    push!(s.notes, "$(hole.name) moves at $(upto(norm3(v), 3)) c alone with its solved accretion disk: solved in its rest frame (its own time 0 to $(upto(trest, 1)), the disk's trailing side included) and seen from the lab by Lorentz transform, exact for a lone hole; the disk's record is in its own time")
    s.torusstats = [filter(st -> st.t <= s.endt / g + 1e-9, sts) for sts in rs.torusstats]
    hz = rs.horizons[1]
    s.horizons = Union{Nothing,Horizon}[hz === nothing ? nothing :
                 Horizon(rf.x0 .+ v .* s.endt, hz.area, hz.mass, hz.spin, hz.meanradius, hz.polartoequator, hz.shape)]

    # the track: the hole's own clock reads t/γ where it is
    for (k, Ts) in enumerate(rs.t)
        t = g * Ts; t > s.endt + 1e-9 && break
        a = rs.s[k][1]
        push!(s.t, t); push!(s.s, [BodySample(rf.x0 .+ v .* t, v .* c, a.mass, t / c, a.swallowed)]); push!(s.c, [0])
    end
    if isempty(s.t) || s.t[end] < s.endt - 1e-9
        a = sampleat(rs, 1, s.endt / g)
        push!(s.t, s.endt); push!(s.s, [BodySample(rf.x0 .+ v .* s.endt, v .* c, a.mass, s.endt / c, a.swallowed)]); push!(s.c, [0])
    end

    # level 0 covers the lab path: the rest map, widened by half the path, centred on its middle
    rm = rs.map; half = norm3(v) * s.endt / 2; extra = ceil(Int, half / rm.h)
    n = rm.n + 2extra
    s.map = GridMap(n, rm.h, rm.corecells + extra, rm.x[end] + half, rf.x0 .+ v .* (s.endt / 2))
    s.stride = max(2, cld(n, 64)); s.snapn = (n - 1) ÷ s.stride + 1
    snaps = [RestSnap(rm, rs.stride, rs.snapn, rs.snaps[i], rs.boxsnaps[i], isempty(rs.gas) ? Vector{Float16}[] : rs.gas[i]) for i in eachindex(rs.snapt)]
    s.gasscale = rs.gasscale
    L, _ = trumpetboost(v, ZERO3); Li, _ = trumpetboost(.-v, ZERO3)
    holeat = (rf.x0, rb.m)
    dt = length(rs.snapt) > 1 ? rs.snapt[2] - rs.snapt[1] : s.endt
    times = collect(0.0:dt:s.endt); (isempty(times) || times[end] < s.endt - 1e-9) && push!(times, s.endt)
    for (i, t) in enumerate(times)
        labsnapshot!(s, rf, L, Li, snaps, rs.snapt, holeat, t)
        progress === nothing || progress(0.9 + 0.1 * i / length(times), "seeing the hole and its disk from the lab")
    end
    s.probelapse = [labsample(rf, L, Li, snaps, rs.snapt, holeat, s.endt, x)[1] for x in q.probes]
    s.summary = "Solved in the hole's rest frame and seen from the lab ($(upto(s.endt / c, 2)) s of film, $(length(times)) slices rebuilt): " * rs.summary
    s
end
