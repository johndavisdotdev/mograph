# The solve: bodies → grids → starting data → time steps, with the bodies tracked, horizons found and slices kept.
# Times and lengths are in the solver's units (c = 1) unless a name says film: film time = solver time / light speed.

@enum BodyKind HOLE STAR TEST

"A test body that has crossed a hole's horizon: from then on it follows that hole's exact Kerr geometry (worked out by the caller)."
struct Entered
    t::Float64; hole::Int        # the hole's place among the bodies (1-based)
    x0::V3; v0::V3               # where it starts, just inside the Kerr–Schild horizon, relative to the hole; velocity per film second
    mass::Float64; spin::Float64; ez::V3
end

mutable struct Body
    name::String; kind::BodyKind
    m::Float64; spin::Float64; r::Float64; ez::V3
    x::V3; v::V3                 # v in units of c
    thrust::Any                  # test bodies: film seconds -> proper acceleration (film units), or nothing
    tag::Int                     # stars: which tracer (0-based; −1 none)
    tau::Float64; m0::Float64
    ul::V3                       # test bodies: covariant spatial 4-velocity
    swallowed::Bool; mergedinto::Int        # 0: not merged; else the body it merged into (1-based)
    collapsed::Bool
    inside::Union{Nothing,Entered}
    crossings::Int; horizonmisses::Int; settledsaid::Bool; leftsaid::Bool
    mergedat::Float64; fitspin::Float64     # a remnant: when it formed, and the fit's spin until its horizon has settled
    fellin::Bool; fellat::Float64           # into the black hole a closed wormhole's mouth became
    torus::Union{Nothing,TorusSpec}         # a hole's solved accretion disk (Torus.jl), or none
end

"""
    Body(name, mass, spin, radius, ez, x, v; thrust, torus)

A body as the scene gives it at the start (v in units of c). No mass: a test body. A radius within its own horizon: a
hole. Otherwise a star. `torus = (rin, rmax, rhomax)`: a hole's solved accretion disk, a Fishbone–Moncrief torus
(Torus.jl) with its inner edge and pressure maximum at those Boyer–Lindquist radii in the hole's mass and rhomax its
densest; ignored on anything but a hole.
"""
function Body(name, mass, spin, radius, ez, x, v; thrust = nothing, torus = nothing)
    m = max(Float64(mass), 0.0); a = clamp(Float64(spin), 0.0, 0.95)
    v = V3(v); norm3(v) > 0.95 && (v = unit3(v) .* 0.95)
    kind = m <= 0 ? TEST : radius <= m + sqrt(max(m * m - a * a * m * m, 0.0)) ? HOLE : STAR
    Body(String(name), kind, m, a, Float64(radius), unit3(V3(ez)), V3(x), v, thrust, -1, 0.0, m, ZERO3, false, 0, false, nothing, 0, 0, false, false, -1.0, 0.0, false, 0.0,
         torus === nothing ? nothing : torus isa TorusSpec ? torus : TorusSpec(Float64.(torus)...))
end

"""
A wormhole as the scene gives it at the start: its throat's radius b, and each mouth's centre and frame (side A, then
B). What the solve finds out about it is kept here too.
"""
mutable struct Wormhole
    name::String; b::Float64
    x::NTuple{2,V3}; frames::NTuple{2,NTuple{3,V3}}
    pinched::Bool; halfsaid::Bool; doublesaid::Bool
    closedt::Float64; severedt::Float64      # when it could no longer be crossed, when its join was cut (−1: not)
    trappedrun::Int; inflatingrun::Int
    fate::Int                                # −1 its throat became trapped (collapse), +1 it began to inflate, 0 neither yet
    horizonsaid::Vector{Bool}; hz::Vector{Union{Nothing,Horizon}}       # per side
    # what each mouth is asked to be at the start (stage 3), per side: velocity (fraction of c), spin χ (the throat
    # equator's speed over c, seen from that side), mass, the frame's angular velocity (radians per solver time); and
    # how much later mouth B's side is than A's (film seconds)
    v::NTuple{2,V3}; spin::NTuple{2,Float64}; mass::NTuple{2,Float64}; omega::NTuple{2,V3}; offset::Float64
end
const UNIT_FRAME = ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0))
Wormhole(name, b, xa, xb; framea = UNIT_FRAME, frameb = UNIT_FRAME, va = ZERO3, vb = ZERO3, spina = 0.0, spinb = 0.0,
         massa = 0.0, massb = 0.0, omegaa = ZERO3, omegab = ZERO3, offset = 0.0) =
    Wormhole(String(name), Float64(b), (V3(xa), V3(xb)), (map(e -> unit3(V3(e)), framea), map(e -> unit3(V3(e)), frameb)), false, false, false, -1.0, -1.0, 0, 0, 0, [false, false], Union{Nothing,Horizon}[nothing, nothing],
             (V3(va), V3(vb)), (Float64(spina), Float64(spinb)), (Float64(massa), Float64(massb)), (V3(omegaa), V3(omegab)), Float64(offset))

"How many doubles the host gives per wormhole: b; centres A, B (3 each); frames A, B (9 each: ex, ey, ez); per mouth A
then B: velocity (3), spin, mass, frame angular velocity (3); the offset; seven reserved (0)."
const WORMHOLE_DOUBLES = 49
"A wormhole from the host's `WORMHOLE_DOUBLES` doubles."
function wormholefromdoubles(name, d)
    length(d) >= WORMHOLE_DOUBLES || error("$WORMHOLE_DOUBLES doubles per wormhole expected, $(length(d)) given")
    v(k) = (Float64(d[k]), Float64(d[k+1]), Float64(d[k+2]))
    frame(k) = (v(k), v(k + 3), v(k + 6))
    Wormhole(name, d[1], v(2), v(5); framea = frame(8), frameb = frame(17), va = v(26), spina = d[29], massa = d[30], omegaa = v(31),
             vb = v(34), spinb = d[37], massb = d[38], omegab = v(39), offset = d[42])
end
"Is this wormhole asked to be anything stage 2 could not solve?"
has_stage3(w::Wormhole) = any(!iszero, (w.v[1]..., w.v[2]..., w.spin..., w.mass..., w.omega[1]..., w.omega[2]..., w.offset))
"Nothing, or why this wormhole cannot be solved yet (what is asked of it that the solver does not do)."
function stage3refusal(w::Wormhole)
    what = String[]
    isempty(what) ? nothing : "$(w.name): $(join(what, ", ")) cannot be solved from the field equations yet"
end

"""
A throat at a coordinate time: its areal radius (the smallest sphere about either mouth), the lapse there, the mouths'
centres, and (every few samples) the expansions of the light rays leaving the smallest sphere outward and inward as
seen from mouth A's side: both negative is a trapped throat (a black hole has formed around it), both positive an
inflating one.
"""
struct ThroatSample
    t::Float64; radius::Float64; lapse::Float64; centrea::V3; centreb::V3; expansionout::Float64; expansionin::Float64
end

"""
How finely to solve: level 0's nodes per side, grid cells across a hole's mass and a star's radius at the finest
level, how many levels of refinement boxes follow each body (0: one grid) and their nodes per side.
"""
Base.@kwdef struct SolveOptions
    n::Int
    holepoints::Float64
    starpoints::Float64
    levels::Int = 0
    boxn::Int = 64
    probes::Vector{V3} = V3[]                     # places where the lapse is read off at the end (for tests)
    atend::Any = nothing                          # (s, field) -> anything: called with the grids at the end (for tests)
    atstart::Any = nothing                        # (s, gs) -> anything: called once the starting data are laid on the grids (for tests)
    watch::Any = nothing                          # (s, field, time) -> anything: called after each interval (for measurements)
    relaxdata::Union{Nothing,Bool} = nothing      # relax the starting data on the grids (default: when there are boxes)
    restframe::Union{Nothing,Bool} = nothing      # a lone moving hole with a solved disk is solved in its rest frame and seen from the lab (RestFrame.jl); default: yes, unless trumpet = true
    trumpet::Union{Nothing,Bool} = nothing        # a lone moving hole starts on a boosted trumpet (Trumpet.jl); default: when it has a solved disk
    maxtravel::Float64 = 40.0                     # how far ahead along the bodies' paths level 0's core is laid, in total masses
    sigma::Float64 = 0.05                         # dissipation
    sigmainside::Union{Float64,Nothing} = nothing  # dissipation inside a closed mouth, behind its horizon (nothing: sigma)
    frozenshift::Bool = false
    nolapsedissipation::Bool = false
    debug::Bool = false
    movemouths::Bool = true              # mouths follow geodesics (Mouths.jl); false: held where they start, as stage 2 did
    inspect::Any = nothing               # for diagnostics: inspect(time, grids) at the start and after each batch the grids are in step
    severat::Union{Nothing,Float64} = nothing     # for tests: cut every wormhole's join at this time, whatever its throat is doing
    nosever::Bool = false
    stopband::Union{Nothing,Float64} = nothing    # stop once every wormhole's throat has left this fraction of its radius (trial solves)
    precollapse::Bool = true                      # at closing, each mouth's lapse becomes √χ inside it (see `precollapse!`)
    cutaidsoff::Int = 0                           # for diagnosis: 1 no linear fill, 2 no bent cut, 4 no image boxes round a hole near a mouth
    subcycle::Bool = false                        # each of the finest `subcyclelevels` levels at its own time step (off: all at the finest's)
    subcyclelevels::Int = 5
end

"For diagnosis: on each grid, how many nodes are not finite (in χ) and where they lie, and the largest |K| and where."
function whereunstable(gs::GridSet, time)
    for (gi, g) in enumerate(gs.grids)
        u = tohost(present!(gs, g)); n = g.n; bad = 0; lo = [Inf, Inf, Inf]; hi = [-Inf, -Inf, -Inf]; kmax = 0.0; kat = (0.0, 0.0, 0.0)
        for p in 1:g.N
            x = node(g, (p - 1) % n, (p - 1) ÷ n % n, (p - 1) ÷ (n * n))
            if !isfinite(u[p])
                bad += 1
                for a in 1:3
                    lo[a] = min(lo[a], x[a]); hi[a] = max(hi[a], x[a])
                end
            elseif isfinite(u[7*g.N+p]) && abs(u[7*g.N+p]) > kmax
                kmax = abs(Float64(u[7*g.N+p])); kat = x
            end
        end
        println(stderr, "[dbg] T=$(fixed(time, 2)) grid $gi level $(g.box.level) group $(g.group) $(n)³ h $(upto(g.box.h, 4)) from ($(fixed(g.box.origin[1], 2)), $(fixed(g.box.origin[2], 2)), $(fixed(g.box.origin[3], 2))): ",
                bad == 0 ? "all finite" : "$bad not finite, within ($(fixed(lo[1], 2)), $(fixed(lo[2], 2)), $(fixed(lo[3], 2)))–($(fixed(hi[1], 2)), $(fixed(hi[2], 2)), $(fixed(hi[3], 2)))",
                "; largest |K| $(sci(kmax)) at ($(fixed(kat[1], 2)), $(fixed(kat[2], 2)), $(fixed(kat[3], 2)))", ahead(gs, g) ? " (ahead)" : "")
    end
end

"A body at a recorded time: v per film second, the time on its own clock in film seconds."
struct BodySample
    x::V3; v::V3; mass::Float64; propertime::Float64; swallowed::Bool
end

"A refinement box's part of a snapshot: 10 halves per node, ns nodes a side from `origin` at `spacing`."
struct BoxSnap
    level::Int; ns::Int; origin::V3; spacing::Float64; data::Vector{Float16}
end

"The grids while the solve runs, with the parts of the state the host has asked for since the last step."
mutable struct Field{T,G}
    gs::G
    host::Vector{Vector{Union{Nothing,Vector{T}}}}       # per grid, per variable
end
Field(gs::GridSet{T}) where T = Field{T,typeof(gs)}(gs, [Union{Nothing,Vector{T}}[nothing for _ in 1:gs.nv] for _ in gs.grids])
"Forget what the host holds (the state has moved on, or the grids have changed)."
stale!(f::Field{T}) where T = (f.host = [Union{Nothing,Vector{T}}[nothing for _ in 1:f.gs.nv] for _ in f.gs.grids]; f)
"Variable v (0-based) of grid gi, on the host."
function hostvar(f::Field{T}, gi, v) where T
    a = f.host[gi][v+1]
    if a === nothing
        g = f.gs.grids[gi]
        a = f.host[gi][v+1] = tohost(view(present!(f.gs, g), v*g.N+1:(v+1)*g.N))::Vector{T}       # a grid that is ahead: its state now
    end
    a
end

mutable struct Solved
    lightspeed::Float64
    bodies::Vector{Body}
    events::Vector{String}; notes::Vector{String}; summary::String
    endt::Float64                        # coordinate time reached
    crashed::Bool
    hamstart::Float64; hamend::Float64   # the Hamiltonian constraint (rms outside horizons, near the bodies) at the start and the end
    probelapse::Vector{Float64}
    horizons::Vector{Union{Nothing,Horizon}}       # each body's apparent horizon as last found
    levels::Int; gridcount::Int
    holelevels::Vector{Int}              # at every sync, the coarsest level any unmerged hole was resolved on
    regrids::Int; boxhistory::Vector{String}
    finestspacing::Float64
    map::Union{Nothing,GridMap}          # level 0's map
    field::Any                           # the grids, while the solve runs
    snapn::Int; stride::Int
    snapt::Vector{Float64}; snaps::Vector{Vector{Float16}}; boxsnaps::Vector{Vector{BoxSnap}}
    totalmass::Float64
    t::Vector{Float64}; s::Vector{Vector{BodySample}}; c::Vector{Vector{Int}}
    rest::Dict{Int,Float64}              # stars: the rest mass each began with (by body)
    hztick::Int; hzseconds::Float64
    deviceseconds::Float64; phases::Vector{Float64}; syncs::Int
    wormholes::Vector{Wormhole}
    atlas::Union{Nothing,Atlas}          # the mouths' cuts as they are now
    throats::Vector{Vector{ThroatSample}}        # per wormhole, the throat through the solve
    rejoins::Int                         # how many times the joins were rebuilt round a black hole near a mouth
    light::Any                           # what lightdata keeps between calls (a LightCache), or nothing
    offsets::Vector{Any}                 # per wormhole with a time offset, its slice (an `OffsetSlice`, Offset.jl)
    mouthmotion::Vector{Any}             # per mouth, how it is moving (a `MouthMotion`, Mouths.jl)
    snapmouths::Vector{Vector{MouthCut}} # per snapshot, the mouths' cuts then (moving mouths; empty without wormholes)
    tori::Vector{Tuple{Int,Torus}}       # the holes' solved accretion disks: (the hole's index, its torus)
    torusstats::Vector{Vector{TorusStat}}            # per torus, its state at every sync with statistics
    torusaccount::Vector{Any}            # per torus carried through a wormhole, where its mass went (`TorusAccount`)
    gas::Vector{Vector{Vector{Float16}}} # per snapshot, when there are disks: level 0's gas then each box's (`gassnapshot!`)
    gasscale::NTuple{2,Float64}          # the density and temperature the gas is stored over (the disks' peaks at the start)
end
Solved(bodies, c, wormholes = Wormhole[]) = Solved(c, bodies, String[], String[], "", 0.0, false, 0.0, 0.0, Float64[], Union{Nothing,Horizon}[], 0, 0, Int[], 0, String[], 0.0,
                           nothing, nothing, 0, 0, Float64[], Vector{Float16}[], Vector{BoxSnap}[], 0.0, Float64[], Vector{BodySample}[], Vector{Int}[],
                           Dict{Int,Float64}(), 0, 0.0, 0.0, zeros(8), 0, wormholes, nothing, [ThroatSample[] for _ in wormholes], 0, nothing, Any[], Any[], Vector{MouthCut}[],
                           Tuple{Int,Torus}[], Vector{TorusStat}[], Any[], Vector{Vector{Float16}}[], (1.0, 1.0))

const MAX_LEVELS = 10                    # the most refinement levels a solve adds on its own to hold bodies far apart
const MAX_BYTES_PER_VAR = 160 << 20      # device memory for one variable over all grids may not pass this
const NV_VACUUM = 21
const NV_HYDRO = 30

# ── numbers in notes, as the C# solver writes them ──────────────────────────────────────────
"Up to d decimals, trailing zeros dropped (C#'s 0.###)."
function upto(x, d)
    s = Printf.format(Printf.Format("%.$(d)f"), x)
    d > 0 && (s = rstrip(rstrip(s, '0'), '.'))
    s == "-0" ? "0" : String(s)
end
"Exactly d decimals (C#'s 0.0000)."
fixed(x, d) = Printf.format(Printf.Format("%.$(d)f"), x)
"Scientific with d mantissa decimals and a bare exponent (C#'s 0.0e0); `trim`: trailing zeros dropped (0.##e0)."
function sci(x, d = 1; trim = false)
    (isfinite(x) && x != 0) || return isfinite(x) ? "0" * (trim || d == 0 ? "" : "." * "0"^d) * "e0" : string(x)
    s = Printf.format(Printf.Format("%.$(d)e"), x)
    m, e = split(s, 'e')
    trim && occursin('.', m) && (m = rstrip(rstrip(m, '0'), '.'))
    string(m, "e", parse(Int, e))
end
filmtime(s::Solved, t, d = 3) = upto(t / s.lightspeed, d)
"The film time at x when the solver's time is T (solver units): (T + Σ f(x))/c over the wormholes' offsets."
filmtime(s::Solved, x::Tuple, T::Real) = (T + sum(o -> offsetf(o, x)[1], s.offsets; init = 0.0)) / s.lightspeed

# ── the field at a point ────────────────────────────────────────────────────────────────────
"Variable v at x, linear on the finest grid holding it (nothing outside the grids)."
function interp(f::Field, v, x)
    all(isfinite, x) || return nothing
    grids = f.gs.grids
    for gi in length(grids):-1:1
        g = grids[gi]; n = g.n
        q = index(g, x)
        (q[1] < 3 || q[2] < 3 || q[3] < 3 || q[1] > n - 4 || q[2] > n - 4 || q[3] > n - 4) && continue
        i = trunc(Int, q[1]); j = trunc(Int, q[2]); k = trunc(Int, q[3]); tx = q[1] - i; ty = q[2] - j; tz = q[3] - k
        u = hostvar(f, gi, v)
        L(a, b, c) = Float64(@inbounds u[((k+c)*n+j+b)*n+i+a+1])
        return ((L(0, 0, 0) * (1 - tx) + L(1, 0, 0) * tx) * (1 - ty) + (L(0, 1, 0) * (1 - tx) + L(1, 1, 0) * tx) * ty) * (1 - tz) +
               ((L(0, 0, 1) * (1 - tx) + L(1, 0, 1) * tx) * (1 - ty) + (L(0, 1, 1) * (1 - tx) + L(1, 1, 1) * tx) * ty) * tz
    end
    nothing
end

cubicweights(t) = (-t * (t - 1) * (t - 2) / 6, (t + 1) * (t - 1) * (t - 2) / 2, -(t + 1) * t * (t - 2) / 2, (t + 1) * t * (t - 1) / 6)

"The grid `cubic` reads at x: the finest whose stencil there is whole (0 outside them all)."
function cubicgrid(f::Field, x)
    all(isfinite, x) || return 0
    grids = f.gs.grids
    for gi in length(grids):-1:1
        g = grids[gi]; n = g.n
        q = index(g, x)
        (q[1] < 3 || q[2] < 3 || q[3] < 3 || q[1] > n - 4 || q[2] > n - 4 || q[3] > n - 4) && continue
        return gi
    end
    0
end

"Cubic values of variables `vars` (0-based) at x on the finest grid holding it (nothing outside)."
function cubic(f::Field, x, vars::NTuple{M,Int}) where M
    gi = cubicgrid(f, x)
    gi == 0 && return nothing
    begin
        g = f.gs.grids[gi]; n = g.n
        q = index(g, x)
        i = trunc(Int, q[1]); j = trunc(Int, q[2]); k = trunc(Int, q[3])
        wx = cubicweights(q[1] - i); wy = cubicweights(q[2] - j); wz = cubicweights(q[3] - k)
        return ntuple(M) do m
            u = hostvar(f, gi, vars[m]); acc = 0.0
            @inbounds for c in 0:3, b in 0:3
                row = ((k - 1 + c) * n + j - 1 + b) * n + i - 1 + 1; wcb = wz[c+1] * wy[b+1]
                acc += wcb * (wx[1] * u[row] + wx[2] * u[row+1] + wx[3] * u[row+2] + wx[4] * u[row+3])
            end
            acc
        end
    end
end

const SLICE_VARS = ntuple(i -> i - 1, 14)
"The slice at x for the horizon finder: γ_ij and K_ij (nothing outside the grids)."
function slice(f::Field, x)
    v = cubic(f, x, SLICE_VARS)
    v === nothing && return nothing
    chi = max(v[1], 1e-8)
    ntuple(q -> q <= 6 ? v[1+q] / chi : (v[8+q-6] + v[1+q-6] * v[8] / 3) / chi, 12)
end

"Fetch to the host what `slice` reads at points xs (here, before threads sample them)."
function fetchslice!(f::Field, xs)
    seen = falses(length(f.gs.grids))
    for x in xs
        gi = cubicgrid(f, x)
        (gi == 0 || seen[gi]) && continue
        seen[gi] = true
        foreach(v -> hostvar(f, gi, v), SLICE_VARS)
    end
    f
end

finestor0(f::Field, x) = (g = finest(f.gs, x); g === nothing ? f.gs.grids[1] : g)

"Lapse, shift and inverse spatial metric at x; outside the grids, isotropic Schwarzschild of the total mass."
function metric(s::Solved, f::Field, x)
    al = interp(f, 17, x)
    if al === nothing
        r = max(norm3(x .- s.map.center), 1e-6); m = s.totalmass / (2r)
        ip = 1 / (1 + m)^4
        return (1 - m) / (1 + m), ZERO3, (ip, 0.0, 0.0, ip, 0.0, ip)
    end
    beta = (interp(f, 18, x), interp(f, 19, x), interp(f, 20, x))
    chi = max(interp(f, 0, x), 1e-6)
    g = ntuple(q -> interp(f, q, x), 6)
    c0 = g[4] * g[6] - g[5] * g[5]; c1 = g[3] * g[5] - g[2] * g[6]; c2 = g[2] * g[5] - g[3] * g[4]
    id = chi / (g[1] * c0 + g[2] * c1 + g[3] * c2)
    al, beta, (c0 * id, c1 * id, c2 * id, (g[1] * g[6] - g[3] * g[3]) * id, (g[2] * g[3] - g[1] * g[5]) * id, (g[1] * g[4] - g[2] * g[2]) * id)
end
contract6(gu, a, b) = gu[1] * a[1] * b[1] + gu[4] * a[2] * b[2] + gu[6] * a[3] * b[3] + gu[2] * (a[1] * b[2] + a[2] * b[1]) + gu[3] * (a[1] * b[3] + a[3] * b[1]) + gu[5] * (a[2] * b[3] + a[3] * b[2])
raise6(gu, a) = (gu[1] * a[1] + gu[2] * a[2] + gu[3] * a[3], gu[2] * a[1] + gu[4] * a[2] + gu[5] * a[3], gu[3] * a[1] + gu[5] * a[2] + gu[6] * a[3])

"A test body's covariant 4-velocity from its coordinate velocity."
function inittest!(s::Solved, f::Field, b::Body)
    al, be, gu = metric(s, f, b.x)
    # coordinate velocity dx/dt = α γ^ij u_j / W − β^i: invert for u_j with γ_ij from the inverse
    gl = inverse6(gu)
    w = (b.v .+ be) .* (1 / max(al, 1e-6))             # = γ^ij u_j / W
    w2 = contract6(gl, w, w)
    if w2 >= 0.99
        w = w .* sqrt(0.99 / w2); w2 = 0.99
    end
    b.ul = raise6(gl, w) .* (1 / sqrt(1 - w2))
end

"A test body's Hamiltonian equations, H = α√(1 + γ^ij u_i u_j) − β^i u_i, with thrust: dx/dt, du/dt, dτ/dt."
function testrhs(s::Solved, f::Field, x, ul, thrust)
    al, be, gu = metric(s, f, x)
    W = sqrt(1 + contract6(gu, ul, ul))
    dx = raise6(gu, ul) .* (al / W) .- be
    e = 0.5 * spacing(finestor0(f, x), x)
    du = ntuple(3) do a
        o = axis3(a) .* e
        ap, bp, gp = metric(s, f, x .+ o); am, bm, gm = metric(s, f, x .- o)
        dal = (ap - am) / (2e); dbe = (bp .- bm) .* (1 / (2e))
        dg = (contract6(gp, ul, ul) - contract6(gm, ul, ul)) / (2e)
        -W * dal + dot3(ul, dbe) - al / (2W) * dg
    end
    # thrust: a proper acceleration of magnitude |A| in its direction, lowered with the spatial metric
    if norm3(thrust) > 0
        gl = inverse6(gu); al2 = contract6(gl, thrust, thrust)
        alow = raise6(gl, thrust) .* (norm3(thrust) / sqrt(max(al2, 1e-30)))
        du = du .+ alow .* (al / W)
    end
    dx, du, al / W
end

# ── horizons ────────────────────────────────────────────────────────────────────────────────
unmergedhole(b::Body) = b.kind == HOLE && b.mergedinto == 0
kerrmass(area, chi) = sqrt(area / (8pi * (1 + sqrt(1 - chi * chi))))

"Find every unmerged hole's apparent horizon (starting from the last one found)."
function findhorizons!(s::Solved, f::Field, time, always = false; debug = false)
    s.hztick += 1; bs = s.bodies
    # every fourth time, unless a remnant is settling or two holes are close (when mergers are being looked for)
    busy = any(b -> unmergedhole(b) && (b.mergedat >= 0 && time - b.mergedat < 60 * b.m || any(o -> o !== b && unmergedhole(o) && norm3(o.x .- b.x) < 3 * (o.m + b.m), bs)), bs)
    !always && !busy && s.hztick % 4 != 1 && return
    t0 = time_ns()
    for (i, b) in enumerate(bs)
        if !unmergedhole(b)
            s.horizons[i] = nothing; continue
        end
        # a hole whose horizon keeps not being found (too few cells across it) is looked at less often
        !always && b.horizonmisses >= 3 && s.hztick % 12 != 1 && continue
        sp = spacing(finestor0(f, b.x), b.x); sample = x -> slice(f, x); prepare = xs -> fetchslice!(f, xs)
        h = nothing; last = s.horizons[i]
        last !== nothing && (h = findhorizon(sample, b.x, last.meanradius, b.ez, sp; tolerance = 1e-5, start = last, maxiterations = 200, prepare))
        for guess in (1.2, 0.65, 1.8)
            h === nothing && (h = findhorizon(sample, b.x, guess * b.m, b.ez, sp; tolerance = 1e-5, maxiterations = 300, prepare))
        end
        s.horizons[i] = h; b.horizonmisses = h === nothing ? b.horizonmisses + 1 : 0
        debug && println(stderr, h === nothing ? "[dbg] T=$(fixed(time, 2)) $(b.name): no horizon found" : "[dbg] T=$(fixed(time, 2)) $(b.name): horizon mass $(fixed(h.mass, 4)), mean radius $(fixed(h.meanradius, 3)), pole/equator $(fixed(h.polartoequator, 3))")
        (h === nothing || b.mergedat < 0) && continue
        # a remnant: its mass is its horizon's (with the fit's spin until the horizon has settled, 40 M on)
        settled = time - b.mergedat > 40 * b.m
        if settled && !b.settledsaid
            b.settledsaid = true
            push!(s.events, "$(b.name) has settled by film time $(filmtime(s, time)) s: mass ≈ $(upto(h.mass, 3)), spin ≈ $(upto(h.spin, 2)) (from its horizon).")
        end
        chi = settled ? h.spin : b.fitspin
        b.m = kerrmass(h.area, chi); b.spin = min(chi, 0.998)
    end
    s.hzseconds += (time_ns() - t0) / 1e9
    nothing
end

# ── tracking ────────────────────────────────────────────────────────────────────────────────
"""
Move the bodies over an interval `dtsync` ending at `time`, from the state at its end: punctures with the shift,
mergers, horizons and stars' centres of mass (when `stats`), test bodies along geodesics. False if the state is no
longer finite.
"""
function track!(s::Solved, f::Field, dtsync, time, stats; debug = false)
    bs = s.bodies; gs = f.gs
    # punctures move with the shift: dx/dt = −β
    for b in bs
        unmergedhole(b) || continue
        bx = interp(f, 18, b.x)
        bx === nothing && continue
        by = interp(f, 19, b.x); bz = interp(f, 20, b.x)
        if !isfinite(bx + by + bz)
            debug && println(stderr, "[dbg] T=$(fixed(time, 2)) the shift at $(b.name) ($(fixed(b.x[1], 2)), $(fixed(b.x[2], 2)), $(fixed(b.x[3], 2))) is not finite")
            return false
        end
        v = (-bx, -by, -bz)
        b.x = b.x .+ v .* dtsync; b.v = v
        if s.atlas !== nothing
            through = insidea(s.atlas, b.x)
            through != 0 && cross!(s, b, through, time)
        end
    end
    # mergers: a common horizon forms when the lapse between two holes collapses
    hs = [i for (i, b) in enumerate(bs) if unmergedhole(b)]
    for ii in 1:length(hs), jj in ii+1:length(hs)
        ia = hs[ii]; ib = hs[jj]; A = bs[ia]; B = bs[ib]
        (A.mergedinto != 0 || B.mergedinto != 0) && continue
        d = norm3(A.x .- B.x)
        d > 2.5 * (A.m + B.m) && continue
        # Merged: one horizon around both. Where horizons cannot be measured (a hole with too few cells across it),
        # or the punctures have all but met, the old rule stands in: the lapse between them has collapsed.
        mid = (A.x .* A.m .+ B.x .* B.m) .* (1 / (A.m + B.m))
        common = nothing
        measurable = s.horizons[ia] !== nothing && s.horizons[ib] !== nothing && d > 0.3 * (A.m + B.m)
        if measurable
            stats || continue
            ax = cross3(A.x .- mid, A.v .- B.v)
            common = findhorizon(x -> slice(f, x), mid, 1.3 * (A.m + B.m), norm3(ax) > 1e-9 ? unit3(ax) : A.ez, spacing(finestor0(f, mid), mid); tolerance = 1e-5, maxiterations = 300, prepare = xs -> fetchslice!(f, xs))
            common === nothing && continue
        else
            amid = interp(f, 17, mid)
            (amid === nothing || amid > 0.3) && continue
        end
        big, small, ibig = A.m >= B.m ? (A, B, ia) : (B, A, ib)
        Mt = A.m + B.m; nu = A.m * B.m / (Mt * Mt)
        com = (A.x .* A.m .+ B.x .* B.m) .* (1 / Mt)
        L = cross3(A.x .- com, A.v) .* A.m .+ cross3(B.x .- com, B.v) .* B.m
        Lz = norm3(L) > 1e-12 ? unit3(L) : big.ez
        q = small.m / big.m
        a1 = big.spin * dot3(big.ez, Lz); a2 = small.spin * dot3(small.ez, Lz)
        at = (a1 + a2 * q * q) / (1 + q * q)
        af = at + at * nu * (-0.1229 * at + 0.4537 * nu - 2.8904) + nu * (2 * sqrt(3) - 3.5171 * nu + 2.5763 * nu * nu)
        # that fit is for pairs that spiral in; a pair with less orbital angular momentum (a head-on hit has none)
        # cannot end with more spin than it brought, and radiates less
        brought = (norm3(L) + abs(a1) * big.m^2 + abs(a2) * small.m^2) / (Mt * Mt)
        less = abs(af) > 1e-9 ? min(1.0, brought / abs(af)) : 1.0
        af *= less
        Erad = Mt * (0.0484 * 16 * nu * nu) * less * less
        big.spin = clamp(abs(af), 0.0, 0.998); big.ez = af >= 0 ? Lz : Lz .* -1.0; big.fitspin = big.spin; big.mergedat = time
        if common !== nothing
            big.m = kerrmass(common.area, big.spin); s.horizons[ibig] = common
        else
            big.m = Mt - Erad
        end
        big.x = com; small.mergedinto = ibig; small.swallowed = true
        push!(s.events, common !== nothing ?
            "$(big.name) and $(small.name) merged at film time $(filmtime(s, time)) s: one horizon now surrounds both (mass by its area ≈ $(upto(big.m, 3)), still growing as it settles; spin ≈ $(upto(big.spin, 2)))." :
            "$(big.name) and $(small.name) merged at film time $(filmtime(s, time)) s: one hole of mass ≈ $(upto(big.m, 3)) and spin ≈ $(upto(big.spin, 2)) (≈ $(upto(Erad, 3)) radiated as gravitational waves).")
    end
    for b in bs
        b.mergedinto != 0 && (t = bs[b.mergedinto]; b.x = t.x; b.v = t.v)
    end
    stats && findhorizons!(s, f, time; debug)
    # stars: their matter's centre of mass, from the tracers
    stats && any(b -> b.kind == STAR && !b.swallowed, bs) && starstats!(s, f, time)
    stats && !isempty(s.tori) && torusstats!(s, f, time)
    # test bodies: geodesics of the solved metric (RK4 over the interval, metric at its end)
    for b in bs
        (b.kind == TEST && !b.swallowed) || continue
        th = b.thrust === nothing ? ZERO3 : V3(b.thrust(time / s.lightspeed)) .* (1 / (s.lightspeed * s.lightspeed))
        h = dtsync
        k1 = testrhs(s, f, b.x, b.ul, th)
        k2 = testrhs(s, f, b.x .+ k1[1] .* (h / 2), b.ul .+ k1[2] .* (h / 2), th)
        k3 = testrhs(s, f, b.x .+ k2[1] .* (h / 2), b.ul .+ k2[2] .* (h / 2), th)
        k4 = testrhs(s, f, b.x .+ k3[1] .* h, b.ul .+ k3[2] .* h, th)
        nx = b.x .+ (k1[1] .+ k2[1] .* 2 .+ k3[1] .* 2 .+ k4[1]) .* (h / 6)
        if !isfinite(nx[1] + nx[2] + nx[3])
            b.swallowed = true; continue
        end
        b.v = (nx .- b.x) .* (1 / h)
        b.x = nx; b.ul = b.ul .+ (k1[2] .+ k2[2] .* 2 .+ k3[2] .* 2 .+ k4[2]) .* (h / 6)
        b.tau += (k1[3] + 2 * k2[3] + 2 * k3[3] + k4[3]) * (h / 6)
        if s.atlas !== nothing
            through = insidea(s.atlas, b.x)
            if through != 0
                cross!(s, b, through, time)
                # (the step's mean velocity ended deep in the join, where the path bends most: from the carried u_i its
                # velocity where it now is, the other side's)
                b.v = testrhs(s, f, b.x, b.ul, ZERO3)[1]
            end
        end
        # inside a horizon (the lapse has collapsed near a hole): continue on that hole's exact Kerr geodesic
        al = interp(f, 17, b.x)
        if al !== nothing && al < 0.3
            hi = 0; best = Inf
            for (j, o) in enumerate(bs)
                unmergedhole(o) || continue
                dd = norm3(b.x .- o.x)
                dd < 2.5 * o.m && dd < best && (best = dd; hi = j)
            end
            hi > 0 && enterhole!(s, b, hi, time)
        end
    end
    # a cheap blow-up check: the middle of every grid
    for g in gs.grids
        m = g.n ÷ 2; c = node(g, m, m, m)
        cv = interp(f, 0, c .+ (0.37, 0.21, 0.13) .* g.box.h)
        if cv === nothing || !isfinite(cv)
            debug && println(stderr, "[dbg] T=$(fixed(time, 2)) not finite at the centre of the level $(g.box.level) grid ($(g.n)³) at ($(fixed(c[1], 2)), $(fixed(c[2], 2)), $(fixed(c[3], 2)))")
            return false
        end
    end
    true
end

function enterhole!(s::Solved, b::Body, hi, time)
    H = s.bodies[hi]
    rel = b.x .- H.x; M = H.m; a = H.spin
    rplus = M + sqrt(max(M * M - a * a * M * M, 0.0))
    rr = max(norm3(rel), 1e-9)
    b.inside = Entered(time, hi, rel .* (0.97 * rplus / rr), (b.v .- H.v) .* s.lightspeed, M, a, H.ez)       # just inside the Kerr–Schild horizon
    b.swallowed = true
    push!(s.events, "$(b.name) crossed $(H.name)'s horizon at film time $(filmtime(s, time)) s; inside, it follows that hole's exact Kerr geometry.")
end

function starstats!(s::Solved, f::Field, time)
    bs = s.bodies; gs = f.gs; c0 = s.map.center
    m = zeros(4); cx = zeros(4); cy = zeros(4); cz = zeros(4); amin = fill(9.0, 4)
    lk = ReentrantLock()
    # every grid, each node counted where no finer grid covers it (level 0 alone may not resolve a star at all)
    several = length(gs.grids) > 1
    for (gi, g) in enumerate(gs.grids)
        n = g.n
        D = hostvar(f, gi, 21); al = hostvar(f, gi, 17); dx = ntuple(q -> hostvar(f, gi, 25 + q), 4)
        Threads.@threads for k in 3:n-4
            lm = zeros(4); lx = zeros(4); ly = zeros(4); lz = zeros(4); la = fill(9.0, 4)
            for j in 3:n-4, i in 3:n-4
                p = (k * n + j) * n + i + 1
                D[p] > 0 || continue
                x = ZERO3; have = false; dv = 0.0
                for t in 1:4
                    q = Float64(dx[t][p])
                    q <= 0 && continue
                    if !have
                        x = node(g, i, j, k)
                        several && covered(gs, gi, x) && break
                        dv = cell(g, i, j, k); x = x .- c0; have = true
                    end
                    w = q * dv; lm[t] += w; lx[t] += w * x[1]; ly[t] += w * x[2]; lz[t] += w * x[3]
                    q > 1e-3 * D[p] && q > 0.5 * D[p] && (la[t] = min(la[t], Float64(al[p])))
                end
            end
            lock(lk) do
                for t in 1:4
                    m[t] += lm[t]; cx[t] += lx[t]; cy[t] += ly[t]; cz[t] += lz[t]; amin[t] = min(amin[t], la[t])
                end
            end
        end
    end
    for (bi, b) in enumerate(bs)
        (b.kind == STAR && !b.swallowed) || continue
        t = b.tag + 1
        t < 1 && continue
        if m[t] <= 0
            b.swallowed = true; continue
        end
        c = c0 .+ (cx[t], cy[t], cz[t]) .* (1 / m[t])
        b.tau > 0 && (b.v = (c .- b.x) .* (1 / max(time - b.tau, 1e-9)))
        b.x = c; b.tau = time
        # a horizon inside the star itself: the lapse collapses at its centre of mass, away from any hole
        nearhole = any(h -> unmergedhole(h) && norm3(h.x .- c) < 3 * h.m + b.r * 0.5, bs)
        if !b.collapsed && amin[t] < 0.3 && !nearhole
            ac = interp(f, 17, c)
            if ac !== nothing && ac < 0.3
                b.collapsed = true
                push!(s.events, "$(b.name) collapsed: a horizon formed inside it at film time $(filmtime(s, time)) s.")
            end
        end
        haskey(s.rest, bi) || (s.rest[bi] = m[t])
        if b.r > 0 && m[t] < 0.3 * s.rest[bi]
            b.swallowed = true
            hole = nothing; best = Inf
            for h in bs
                unmergedhole(h) && norm3(h.x .- c) < best && (best = norm3(h.x .- c); hole = h)
            end
            if hole !== nothing
                hole.m += b.m0
                push!(s.events, "$(b.name) fell into $(hole.name) at film time $(filmtime(s, time)) s.")
            else
                push!(s.events, "$(b.name) was torn apart (most of its matter has spread out) by film time $(filmtime(s, time)) s.")
            end
        end
    end
end

function record!(s::Solved, time)
    row = map(s.bodies) do b
        mass = b.kind == TEST ? 0.0 : b.mergedinto != 0 ? 0.0 : (b.swallowed && b.kind == STAR) ? 0.0 : b.m
        BodySample(b.x, b.v .* s.lightspeed, mass, (b.kind == TEST ? b.tau : time) / s.lightspeed, b.swallowed)
    end
    push!(s.t, time); push!(s.s, row); push!(s.c, [b.crossings for b in s.bodies])
end

"""
The mouths' cuts at solver time T, as the solve had them: the last snapshot's at or before T advanced to T by its
velocity and turning (the first snapshot's, before it). Empty without wormholes.
"""
function mouthswhen(s::Solved, T)
    isempty(s.snapmouths) && return MouthCut[]
    k = clamp(searchsortedlast(s.snapt, T), 1, length(s.snapt))
    [advancemouth(m, T - s.snapt[k]) for m in s.snapmouths[k]]
end

"A body's sample at solver time T (linear between the recorded ones; coasting past the last)."
function sampleat(s::Solved, body, T)
    isempty(s.t) && return BodySample(ZERO3, ZERO3, 0.0, 0.0, false)
    T <= s.t[1] && return s.s[1][body]
    if T >= s.t[end]
        l = s.s[end][body]
        return l.swallowed ? l : BodySample(l.x .+ l.v .* ((T - s.t[end]) / s.lightspeed), l.v, l.mass, l.propertime, l.swallowed)      # v is per film second
    end
    lo = searchsortedlast(s.t, T); hi = lo + 1
    f = (T - s.t[lo]) / (s.t[hi] - s.t[lo]); a = s.s[lo][body]; c = s.s[hi][body]
    s.c[lo][body] != s.c[hi][body] && return f < 0.5 ? a : c       # it went through a wormhole between the two: no straight line joins them
    BodySample(a.x .+ (c.x .- a.x) .* f, a.v .+ (c.v .- a.v) .* f, f < 0.5 ? a.mass : c.mass, a.propertime + (c.propertime - a.propertime) * f, f < 0.5 ? a.swallowed : c.swallowed)
end

# ── slices for light ────────────────────────────────────────────────────────────────────────
function snapgrid(gs::GridSet{T}, g::Grid, stride, ns) where T
    out = KA.zeros(gs.backend, T, 10 * ns^3)
    snapshot!(gs.backend, GROUP)(out, present!(gs, g), Int32(g.n), Int32(stride), Int32(ns); ndrange = ns^3)
    out
end

function gasgrid(gs::GridSet{T}, g::Grid, stride, ns, mask, scale) where T
    out = KA.zeros(gs.backend, T, 5 * ns^3)
    gassnapshot!(gs.backend, GROUP)(out, g.prim, Int32(g.n), Int32(stride), Int32(ns), Int32(mask), T(scale[1]), T(scale[2]); ndrange = ns^3)
    out
end

"""
Keep the lapse, shift and metric now: level 0 every `stride` nodes, each box at a stride that keeps it to 49 nodes a
side; and, when there are disks, their gas at the same nodes.
"""
function takesnapshot!(s::Solved, f::Field, time)
    gs = f.gs
    s0 = snapgrid(gs, gs.grids[1], s.stride, s.snapn)
    parts = Tuple{Grid,Int,Int,Any}[]
    for g in sort(gs.grids[2:end]; by = g -> -g.box.level)          # finest first (a stable sort, as the C# solver's)
        st = max(1, cld(g.n - 1, 48))
        # A box reaching into a mouth: rays are read (value and slope: two stored nodes) up to a tenth of a radius
        # inside the join sphere, and only 8 of the mouth grid's cells in there hold the far side's field.
        if s.atlas !== nothing
            for mc in s.atlas.mouths
                reaches = holds(g, mc.c .+ mc.ex .* mc.a, 0) || holds(g, mc.c .- mc.ex .* mc.a, 0) || holds(g, mc.c, 0)
                mg = holding(gs, mc.c, 1.05 * mc.a)
                reaches && g.box.level >= (mg === nothing ? 0 : mg.box.level) && (st = min(st, max(1, trunc(Int, (mc.a - mc.ain + mc.depth - 0.1 * mc.a) / (2 * g.box.h)))))
            end
        end
        ns = (g.n - 1) ÷ st + 1
        push!(parts, (g, ns, st, snapgrid(gs, g, st, ns)))
    end
    gas = nothing
    if !isempty(s.tori)
        mask = sum(1 << t.tag for (_, t) in s.tori)
        isempty(s.snapt) && (s.gasscale = (maximum(t.rhomax for (_, t) in s.tori), maximum((t.hmax - 1) * (t.gamma - 1) / t.gamma for (_, t) in s.tori)))
        gas = Any[gasgrid(gs, gs.grids[1], s.stride, s.snapn, mask, s.gasscale)]
        for (g, ns, st, _) in parts
            push!(gas, gasgrid(gs, g, st, ns, mask, s.gasscale))
        end
    end
    wait!(gs)
    gas === nothing || push!(s.gas, [Float16.(clamp.(tohost(b), -60000, 60000)) for b in gas])
    push!(s.snaps, Float16.(tohost(s0)))
    push!(s.boxsnaps, [BoxSnap(g.box.level, ns, g.box.origin, st * g.box.h, Float16.(tohost(buf))) for (g, ns, st, buf) in parts])
    push!(s.snapt, time)
    s.atlas === nothing || push!(s.snapmouths, copy(s.atlas.mouths))
end

# ── the solve ───────────────────────────────────────────────────────────────────────────────
boxtally(gs) = (ls = [g.box.level for g in gs.grids[2:end]]; join(("$l:$(count(==(l), ls))" for l in unique(ls)), " "))

"""
    solve(backend, T, bodies, lightspeed, filmseconds, options; progress, ct)

Solve the field equations for these bodies over the film, on `backend` in precision T. `progress(fraction, note)` is
called as it goes; `ct()` throws to cancel. Nothing if no body has mass and there is no wormhole. Mouths stay where
they start and keep their frames; a throat's radius is an outcome.
"""
function solve(backend, ::Type{T}, bodies::Vector{Body}, lightspeed, filmseconds, q::SolveOptions; wormholes = Wormhole[], pulses::Vector{Pulse} = Pulse[], progress = nothing, ct = nothing, start = nothing) where T
    c = max(Float64(lightspeed), 0.5)
    isempty(pulses) || !isempty(wormholes) || error("Pulses fall into a wormhole's mouths, and this scene has no wormholes.")
    (any(b -> b.kind != TEST, bodies) || !isempty(wormholes)) || return nothing
    for w in wormholes
        why = stage3refusal(w); why === nothing || error(why)
    end
    rh = start === nothing ? restframehole(bodies, wormholes, q) : nothing
    rh === nothing || return solveatrest(backend, T, rh, c, filmseconds * c, q, progress, ct)
    s = Solved(bodies, c, collect(Wormhole, wormholes))
    run!(s, backend, T, q, filmseconds * c, progress, ct, start; pulses)
    s
end

# `start(gi)`: for comparisons, grid gi's starting state (a host array) in place of the one worked out here.
"""
The grid points across a hole's mass the solve uses, given `qh` asked for (more than asked is kept), the holes, the
solve's length `tend` and whether a hole has a solved disk; each raise, and a film too long for holes, noted in `notes`.
"""
function holepoints(qh, holes, tend, tori, notes)
    isempty(holes) && return qh
    # A hole that travels is asked for at least 7.5 points across its mass: at 6 it slows, stops after about 25 M of
    # travel and gains mass (measured: 0.5 c, mass 1.05 and stalled at 50 M; at 7.5 it coasts).
    if qh < 7.5 && any(b -> norm3(b.v) * tend > 10 * b.m, holes)
        qh = 7.5; push!(notes, "a hole travels far in this film: holes are given 7.5 grid points across their mass (6 lets a moving hole stall)")
    end
    # ... and one that travels further still, 15: at 7.5 a hole at 0.7 c (mass 0.115) slowed from the start, stopped
    # after 22 M of travel and came back, gaining 7% in mass; at 15 it coasts at a steady speed.
    if qh < 15 && any(b -> norm3(b.v) * tend > 30 * b.m, holes)
        qh = 15.0; push!(notes, "a hole travels very far in this film: holes are given 15 grid points across their mass (7.5 lets a fast hole stall after about 20 M of travel)")
    end
    # A hole with a solved disk, at least 15: a draft hole (6) loses 16% of its mass in 120 M (its horizon's; an
    # orbiting test body drifts out as the torus does), 10 loses 2.5%; from 15 a circular orbit at 12M holds to 1%
    # in 120 M, the rest the gauge's settling (20 the same). The same in Float64: it is resolution, not precision.
    if qh < 15 && tori
        qh = 15.0; push!(notes, "a hole with a solved accretion disk is given 15 grid points across its mass (with fewer it loses mass over a long film, and its disk drifts outward)")
    end
    # A hole at rest loses mass in a long solve: a growing mode near it (e-folding about every 60 M whatever the
    # resolution; finer grids start it smaller, so later). Horizon mass at 120 M: 0.842 at 6 points, 0.975 at 10, 0.993
    # at 15; at 15, 0.903 by 300 M. Not precision, the boundaries, dissipation, the boxes or the coarse grids (2026-12-16).
    long = maximum(b -> tend / b.m, holes)
    if qh < 15 && long > 100
        qh = 15.0; push!(notes, "a hole lives longer than 100 of its masses in this film: holes are given 15 grid points across their mass (with fewer a hole loses mass over a long film)")
    end
    long > 150 && push!(notes, "a hole lives longer than 150 of its masses in this film: from about then a solved hole slowly loses mass (a lone hole at 15 points: 1% by 150 M, 10% by 300 M), and orbits round it drift outward")
    qh
end

function run!(s::Solved, backend, ::Type{T}, q::SolveOptions, tend, progress, ct, start = nothing; pulses::Vector{Pulse} = Pulse[]) where T
    started = time_ns(); elapsed() = (time_ns() - started) / 1e9
    report(fr, note) = progress === nothing ? nothing : progress(fr, note)
    n = q.n; qh = q.holepoints; qs = q.starpoints; bs = s.bodies; notes = s.notes
    holes = [b for b in bs if b.kind == HOLE]
    stars = [b for b in bs if b.kind == STAR]
    for st in stars[5:end]
        st.kind = TEST; push!(notes, "$(st.name): only four stars can be fluid at once; it moves as a test body")
    end
    stars = stars[1:min(4, end)]
    # holes with a solved accretion disk (Torus.jl): fluid as the stars are, each torus with a tracer after theirs
    for b in bs
        b.torus === nothing || b.kind == HOLE || (push!(notes, "$(b.name): only a hole can have a solved accretion disk; its torus is ignored"); b.torus = nothing)
        b.torus !== nothing && b.spin > 0 && push!(notes, "$(b.name)'s torus is set up as round a hole without spin (the Fishbone–Moncrief torus for a = 0)")
    end
    for (bi, b) in enumerate(bs)
        b.torus === nothing || push!(s.tori, (bi, fmtorus(b, b.torus)))
    end
    massive = [b for b in bs if b.kind != TEST]
    s.totalmass = sum(b -> b.m, massive; init = 0.0)
    ishole(b) = b.kind == HOLE
    # the mouths' cuts: joined at conformal radius a = b/2, evolved down to 4 cells inside it and filled 4 cells deeper
    cuts = MouthCut[]
    drains = [drainholefor(w, notes) for w in s.wormholes]
    for (wi, w) in enumerate(s.wormholes), side in 0:1
        a = drains[wi].abar; hf = a / 16; fr = w.frames[side+1]
        held = !q.movemouths
        push!(cuts, MouthCut(w.x[side+1], held ? ZERO3 : w.v[side+1], fr[1], fr[2], fr[3], a, a - 4 * hf, 4 * hf, wi, side, held ? ZERO3 : w.omega[side+1]))
        held && (!all(iszero, w.v[side+1]) || !all(iszero, w.omega[side+1])) &&
            push!(notes, "$(w.name)'s mouth $(sidename(side)) is held where it starts (mouths not moved in this solve): its starting velocity and turning are not used")
    end
    # time offsets: refused if a time machine from the start; else the starting slice tilts round mouth B, and the
    # bodies stand where they will be at the film time the slice has where they are
    for (wi, w) in enumerate(s.wormholes)
        why = offsetrefusal(w, cuts, wi, s.lightspeed); why === nothing || error(why)
        o = offsetslice(w, cuts, wi, s.lightspeed); o === nothing && continue
        push!(s.offsets, o)
        push!(notes, "$(w.name): mouth B's side is $(upto(w.offset, 3)) film seconds later than mouth A's; the starting slice turns from one to the other between $(upto(o.R, 3)) and $(upto(o.R + o.L, 3)) from mouth B")
    end
    for o in s.offsets, b in bs
        b.x = offsetplace(o, b.x, b.v)
    end
    if !isempty(cuts)
        bad = checkmouths(cuts)
        bad === nothing || error(bad)
    end
    for b in massive, m in cuts
        # a hole within 1.78 radii has its image through the mouth in the band of filled nodes that evolved ones read
        room = ishole(b) ? 1.8 * m.a + 2 * b.m : 1.5 * m.a + b.r
        norm3(b.x .- m.c) < room && error("$(b.name) starts inside or against a wormhole mouth: start it at least $(upto(room, 2)) from the mouth's centre.")
    end
    # the grid: uniform core around the massive bodies, stretched outside
    lo = (1e30, 1e30, 1e30); hi = (-1e30, -1e30, -1e30)
    for b in massive
        lo = min.(lo, b.x); hi = max.(hi, b.x)
    end
    for m in cuts
        lo = min.(lo, m.c); hi = max.(hi, m.c)
    end
    qh = holepoints(qh, holes, tend, !isempty(s.tori), notes)
    center = (lo .+ hi) .* 0.5
    startcentre = center                                  # level 0 may be re-centred over the bodies' paths; the starting data are not
    Lc = 0.0; h = Inf
    for b in massive
        reach = maximum(abs.(b.x .- center))
        Lc = max(Lc, reach + (ishole(b) ? 3 * b.m : 1.5 * b.r))
        h = min(h, ishole(b) ? b.m / qh : b.r / qs)
    end
    for m in cuts
        Lc = max(Lc, maximum(abs.(m.c .- center)) + mouthbox(m))
        h = min(h, m.a / 16)
    end
    for (bi, t) in s.tori
        Lc = max(Lc, maximum(abs.(bs[bi].x .- center)) + 1.05 * torusreach(t))
    end
    Lc = max(Lc * 1.15, 4 * min(minimum(b -> ishole(b) ? b.m : b.r, massive; init = Inf), minimum(m -> m.a, cuts; init = Inf)))
    maxcore = n ÷ 2 - 22
    rout = max(6 * Lc, 40 * s.totalmass)
    levels = max(isempty(cuts) ? 0 : 1, q.levels)          # a mouth's joins need a uniform box
    anchor = nothing; core = 0.0; boxes = Box[]
    wanted(b) = ishole(b) ? b.m / qh : b.r / qs
    centres() = vcat([Centre(b.x, wanted(b), ishole(b) ? 3 * b.m : 1.5 * b.r) for b in bs if b.kind != TEST && b.mergedinto == 0 && !(b.kind == STAR && b.swallowed)],
                     [Centre(m.c, m.a / 16, mouthbox(m)) for m in (s.atlas === nothing ? cuts : s.atlas.mouths)], imagecentres(s, q, qh),
                     # pulses (Pulses.jl): the grids resolve each shell, PULSE_POINTS across its width, out to its outer edge
                     [Centre(m.c, 2p.width / PULSE_POINTS, pulsestart(p, m) + 4p.width) for p in pulses for m in (s.atlas === nothing ? cuts : s.atlas.mouths) if m.wormhole == p.wormhole],
                     # a torus: boxes at its own spacing (`torusspacing`), out to its outer edge (they follow the hole)
                     [Centre(bs[bi].x, max(wanted(bs[bi]), torusspacing(t)), 1.05 * torusreach(t)) for (bi, t) in s.tori if bs[bi].mergedinto == 0])
    function smallnotes(hf)
        for b in massive
            pts = (ishole(b) ? b.m : b.r) / hf
            pts < (ishole(b) ? 5.5 : 4) && push!(notes, "$(b.name) is small for this scene: $(upto(pts, 1)) grid cells across its $(ishole(b) ? "mass (below about 6 a hole smears out and its orbit stalls)" : "radius"); use a higher quality or bring the bodies closer")
        end
    end
    local map::GridMap
    if levels == 0
        if Lc / h > maxcore
            h = Lc / maxcore; smallnotes(h)
        end
        core = ceil(Lc / h)
        map = GridMap(n, h, core, rout, center)
        boxes = [Box(0, n, h, center .+ map.x[1], 0)]
    else
        # level 0 is 2^levels coarser than the bodies ask for; its core must hold every body's tower of boxes
        cs = centres()
        h0 = h * 2.0^levels; grew = false
        # Level 0's fine core is laid over where the bodies are going as well as where they are (straight lines at
        # their starting velocities), as far as the grid allows: a box cannot follow a body out of the core.
        travel = 1.0
        ahead(b) = b.x .+ b.v .* (min(tend, q.maxtravel * s.totalmass / max(norm3(b.v), 1e-9)) * travel)
        function centre0()
            lo2 = (1e30, 1e30, 1e30); hi2 = (-1e30, -1e30, -1e30)
            for b in massive, x in (b.x, ahead(b))
                lo2 = min.(lo2, x); hi2 = max.(hi2, x)
            end
            for m in cuts, x in (m.c, m.c .+ m.v .* tend)        # where a mouth is going, at its starting velocity
                lo2 = min.(lo2, x); hi2 = max.(hi2, x)
            end
            center = (lo2 .+ hi2) .* 0.5
        end
        function need(h0)
            nd = 0.0
            for (ci, cn) in enumerate(cs)
                depth = clamp(ceil(Int, log2(h0 / cn.spacing) - 1e-9), 0, levels)
                depth == 0 && continue
                w = 0.0
                for l in depth:-1:1
                    hl = h0 / 2.0^l
                    w = max(q.boxn ÷ 2 * hl, l == depth ? cn.reach + 4 * hl : w + MARGIN * hl) + 2 * hl
                end
                nd = max(nd, maximum(abs.(cn.x .- center)) + w)
                if ci > length(cs) - length(s.tori)          # a torus: where its hole is going too
                    bi = s.tori[ci-(length(cs)-length(s.tori))][1]
                    nd = max(nd, maximum(abs.(ahead(bs[bi]) .- center)) + w)
                    continue
                end
                if ci > length(massive)                       # a mouth: where it is going too
                    mi = ci - length(massive)
                    mi <= length(cuts) && (nd = max(nd, maximum(abs.(cuts[mi].c .+ cuts[mi].v .* tend .- center)) + w))
                    continue
                end
                nd = max(nd, maximum(abs.(ahead(massive[ci]) .- center)) + w)
            end
            max(nd, Lc)
        end
        extra = 0; found = false
        for _ in 1:200
            centre0()
            core = ceil(need(h0) / h0) + 8 + extra          # 8 cells in from where the stretching sets in
            # too wide for level 0 at this spacing: first coarsen level 0 and add a level (the bodies stay as finely
            # resolved), then give up covering the whole path, and only then coarsen everything
            if core > maxcore && levels < MAX_LEVELS
                levels += 1; h0 *= 2; extra = 0; continue
            end
            if core > maxcore && travel > 0
                travel = travel > 0.05 ? travel * 0.8 : 0.0; continue          # first give up covering the whole path
            end
            if core > maxcore
                h0 *= 1.08; extra = 0; grew = true; continue
            end
            map = GridMap(n, h0, core, rout, center)
            said = String[]
            # the lattice is set so that the heaviest hole starts in the middle of a finest cell
            anchor = (isempty(holes) ? center : holes[argmax([b.m for b in holes])].x) .+ 0.5 * (h0 / 2.0^levels)
            boxes = layout(map, cs, q.boxn, levels, MAX_BYTES_PER_VAR, said; anchor)
            if !any(x -> occursin("too far", x), said)
                append!(notes, said); found = true; break
            end
            extra += 4
        end
        (found && !isempty(boxes)) || error("No grid layout holds these bodies.")
        if travel < 1 && any(b -> norm3(b.v) * tend > 2 * h0, massive)
            push!(notes, "the finely resolved region covers $(travel > 0 ? "the first $(round(Int, 100 * travel)) % of" : "only the start of") the bodies' straight-line paths: use a larger grid (higher quality) to follow them farther")
        end
        h = minimum(b -> b.h, boxes)
        grew && smallnotes(h)
    end
    s.map = map
    h0f = map.h
    for st in [st for st in stars if st.r < 2.5 * h]
        st.kind = TEST; filter!(x -> x !== st, stars); push!(notes, "$(st.name) is too small to resolve as fluid; it moves as a test body")
    end
    for (k, (bi, t)) in enumerate(s.tori)
        t.tag = length(stars) + k - 1
        t.gamma = isempty(stars) ? 4 / 3 : 2.0
        t.tag > 3 && error("$(bs[bi].name)'s torus: at most four stars and tori together can be fluid")
        push!(s.torusstats, TorusStat[])
    end
    !isempty(s.tori) && !isempty(stars) && push!(notes, "the tori are solved with the stars' Γ = 2 (one equation of state for all the fluid), not 4/3")
    hydro = !isempty(stars) || !isempty(s.tori)
    # the winding pair (unequal spins: matter in the throat carrying angular momentum) is two more field components
    nv = !isempty(cuts) ? (any(w -> w.spin[1] != -w.spin[2], s.wormholes) ? 36 : 32) : hydro ? NV_HYDRO : NV_VACUUM
    dt = 0.25 * h                                          # every grid steps with the finest one
    for (i, st) in enumerate(stars)
        st.tag = i - 1
    end
    report(0.0, "initial data")

    # initial data
    punct = [Puncture(b.x, b.m, b.v .* (b.m / sqrt(max(1 - dot3(b.v, b.v), 1e-6))), b.ez .* (b.spin * b.m * b.m)) for b in holes]
    sd = [StarData(b.x, b.r, b.m, b.v, b.tag, 2.0) for b in stars]
    idata = solveinitialdata(punct, sd, startcentre, Lc * 1.25 + 2 * h0f, h; ct)
    rhomax = max(maximum((3 * st.mass / (4pi * st.radius^3) for st in sd); init = 0.0), maximum(t.rhomax for (_, t) in s.tori; init = 0.0))
    # The atmosphere: no thinner than 1e-10 for stars (a floor of 1e-13 put its pressure, 1e-3ρ², near Float32's least,
    # and deep in a puncture, √γ ~ 1e9, the fluid there blew up after 55 M). With a torus, 1e-12 rising toward holes as
    # χ^-12, to 1e-10 within about 4M (`c2p_node!`): each reset deletes a torus's thin surface, and its mass fell with
    # the floor (27 M at rest: −1.31% at 1e-9, −0.58% at 1e-10, −0.19% at 1e-11; at 1e-12 everywhere, −0.08% in 78 M,
    # then the thin gas 4M from the hole blew up).
    torusatm = hydro && !isempty(s.tori)
    rhoatm = hydro ? max(1e-7 * rhomax, torusatm ? 1e-13 : 1e-10) : 1e-12
    etamass = !isempty(holes) ? 2 * minimum(b -> b.m, holes) : s.totalmass > 0 ? s.totalmass : 2 * minimum(m -> m.a, cuts)
    par = Params{T}(sigma = q.sigma, sigmain = something(q.sigmainside, q.sigma), eta = 1 / max(etamass, 1e-6), gamma = isempty(stars) && !isempty(s.tori) ? 4 / 3 : 2, rhoatm = rhoatm, atmk = torusatm ? 18.0 : 0.0, dt = dt, alphaexc = 0.15, wmax = 10, chifloor = 1e-6)
    flags = (q.frozenshift ? F_FROZEN_SHIFT : 0) | (q.nolapsedissipation ? F_NO_LAPSE_DISS : 0)
    gs = GridSet(backend, T, map, boxes, par; hydro, nv, flags, centres = levels > 0 ? centres() : Centre[], anchor, subcycle = q.subcycle, cap = q.subcyclelevels)
    f = Field(gs); s.field = f
    s.horizons = Union{Nothing,Horizon}[nothing for _ in bs]
    s.gridcount = length(gs.grids); s.finestspacing = h; s.levels = levels
    g0 = gs.grids[1]
    at = nothing
    if !isempty(cuts)
        # each chart is evolved down to 4 cells inside the sphere of radius a and filled 4 cells deeper, on the grid each mouth has
        for (i, m) in enumerate(cuts)
            mg = holding(gs, m.c, 1.05 * m.a); hf = (mg === nothing ? g0 : mg).box.h
            cuts[i] = withcut(m; ain = m.a - 4 * hf, depth = 4 * hf)
        end
        at = s.atlas = Atlas(cuts); at.drains .= drains
        for (w, d) in zip(s.wormholes, drains)
            d.m == 0 || push!(notes, "$(w.name) is a drainhole: mouth A's mass $(upto(d.m, 4)), mouth B's $(upto(d.mB, 4)); the field's period is $(fixed(d.P / PERIOD, 4))× the massless one")
        end
    end
    if !isempty(pulses)
        # pulses (Pulses.jl) are laid only where the grids resolve them and they reach neither a join sphere nor another mouth
        plwhy = pulsecheck(pulses, at, gs)
        plwhy === nothing || error("The pulses cannot be laid: $plwhy")
    end
    levels > 0 && push!(s.boxhistory, boxtally(gs))
    # where the constraint is measured: with one grid, the cube of half-width Lc about its centre; with boxes,
    # wherever a body is near (4 M of a hole, 2 R of a star), so that the measure follows the bodies
    function measured(x, d)
        levels == 0 && return abs(d[1]) <= Lc && abs(d[2]) <= Lc && abs(d[3]) <= Lc
        for b in bs
            (b.kind == TEST || b.mergedinto != 0) && continue
            w = ishole(b) ? 4 * b.m : 2 * b.r
            maximum(abs.(x .- b.x)) <= w && return true
        end
        for m in cuts
            maximum(abs.(x .- m.c)) <= 4 * m.a && return true
        end
        false
    end
    # inside horizons the constraint means nothing
    inahole(x) = any(b -> b.kind == HOLE && !b.swallowed && norm3(x .- b.x) < 1.5 * b.m, bs) ||
                 (at !== nothing && (insideain(at, x) != 0 || any(m -> at.severed[m.wormhole] && norm3(x .- m.c) < 1.5 * m.a, at.mouths)))
    collapse = fill(false, length(sd))
    relaxed = nothing
    # a lone moving hole (no other massive body, no wormhole) on a boosted trumpet: the stationary slice, exactly
    # (Trumpet.jl); by default when it carries a solved disk, which needs a slice it is in balance on
    th = length(massive) == 1 && ishole(massive[1]) && isempty(s.wormholes) && dot3(massive[1].v, massive[1].v) > 1e-8 ? massive[1] : nothing
    trumpet = th !== nothing && something(q.trumpet, !isempty(s.tori)) ? (th.m, th.v, th.x) : nothing
    trumpet === nothing || push!(notes, "$(th.name) starts on a boosted trumpet slice: the stationary slice of a hole moving at $(upto(norm3(th.v), 3)) c, with the lapse and shift that carry it")
    if at === nothing && trumpet === nothing && (q.relaxdata === nothing ? length(gs.grids) > 1 : q.relaxdata)
        ur, before, after, sweeps = relaxstartingdata(gs, idata, measured; ct)
        if before == 0                                     # already exact (holes at rest without spin)
        elseif isfinite(after) && after <= before
            relaxed = ur; push!(notes, "starting data relaxed on the grids: residual $(sci(before)) → $(sci(after)) in $sweeps sweeps")
        else
            push!(notes, "relaxing the starting data on the grids did not settle (residual $(sci(before)) → $(sci(after))): the sampled data are used")
        end
    end
    wu = nothing; wphi = nothing; u0 = nothing; abarfn = nothing; pairs = WindingPair[]
    if at !== nothing
        # with wormholes the conformal factor and the phantom field are solved together on these grids, joins and all
        report(0.0, "initial data: wormholes")
        bare = isempty(punct) && isempty(sd)
        S = mouthspins(at, [w.spin for w in s.wormholes], [w.b for w in s.wormholes])
        # unequal spins: the winding pair, its curvature solved on the grids and scaled to carry L = J_A + J_B (the
        # momentum constraint is linear in ε²), then the spin terms set to give each mouth the rest
        pairW = x -> ZERO6
        for (wi, w) in enumerate(s.wormholes)
            wp = windingfor(w, at, wi, x -> 1 + wormholeseed(at, x)[1])
            wp === nothing && continue
            psis(x) = 1 + wormholeseed(at, x)[1]
            psrc(x) = insidea(at, x) != 0 ? ZERO3 : pairmomentum(wp, at, x, psis(x))
            pw, pb, pa, psw = relaxmomentum(gs, psrc, ZERO3, ZERO3, x -> measured(x, ZERO3); ct)
            isfinite(pa) || error("The momentum constraint for $(w.name)'s winding pair did not settle on the grids.")
            sp = gridsampler(gs, pw, 6; atnodes = true); mA = at.mouths[2wi-1]; mB = at.mouths[2wi]
            jw(m) = dot3(admangular(x -> withimages(sp, at, x), m.c, 6m.a), m.ez)
            JWA = jw(mA); JWB = jw(mB); k = wp.L / (JWA + JWB)
            wp.eps *= sqrt(k); push!(pairs, wp)
            sA = (wp.JA - k * JWA) / 2; S[2wi-1] = mA.ez .* sA; S[2wi] = mB.ez .* (-sA)
            prev = pairW; pairW = x -> prev(x) .+ k .* sp(x)
            push!(notes, "$(w.name)'s mouths spin unequally (J = $(upto(wp.JA, 4)) and $(upto(wp.JB, 4)), each outward about its own axis): a winding pair in the throat carries L = $(upto(wp.L, 4)) (amplitude $(upto(wp.eps, 3)), turning at ω = $(upto(wp.omega, 3)); its curvature: residual $(sci(pb)) → $(sci(pa)) in $psw sweeps, split $(upto(k * JWA, 3)) / $(upto(k * JWB, 3))). Being massless it is expected to radiate away.")
        end
        # moving mouths: the static data, then (in fillstart!) each moving wormhole's tilted slice about its mouths
        movingmouths(at) && push!(notes, "moving mouths start as the static throat on a slice tilted by their velocities (exact for the throat; the step back to the static slice between the mouths carries their relative motion)")
        # turning mouths: each a spinning throat in the gauge that turns with it (Mouths.jl `rotshift`, `turnspins`)
        St = turnspins(at)
        if any(t -> t != ZERO3, St)
            S = [s .+ t for (s, t) in zip(S, St)]
            push!(notes, "turning mouths start as throats spinning with them, in coordinates that turn with each mouth (the frame dragging of a slowly rotating throat)")
        end
        abarfn = x -> withimages(y -> totalabar(idata, y) .+ spinabar(at, S, y) .+ pairW(y), at, x)
        spun = any(sp -> sp != ZERO3, S) || !isempty(pairs)
        any(w -> w.spin[1] != 0 && w.spin[1] == -w.spin[2], s.wormholes) && push!(notes, "spinning mouths: " * join(("$(w.name) χ = $(upto(w.spin[1], 3)) (J = $(upto(w.spin[1] * w.b^2 / 2, 4)))" for w in s.wormholes if w.spin[1] != 0 && w.spin[1] == -w.spin[2]), ", ") * " (seen from mouth A; mouth B's is the opposite as seen from its side)")
        if any(st -> norm3(st.v) > 0, sd)
            # moving matter: its curvature from the grids (the box solve is too coarse at the mouths), each source on its
            # own side of the mouths, with its images through them
            src(x) = insidea(at, x) != 0 ? ZERO3 : 8π .* starrho(idata, x, psiguess(idata, x))[2]
            aw, mb, ma, ms = relaxmomentum(gs, src, idata.starp, starcentre(idata), x -> measured(x, ZERO3); ct)
            isfinite(ma) || error("The momentum constraint for the moving matter did not settle on the grids.")
            sampled = gridsampler(gs, aw, 6; atnodes = true)
            abarfn = x -> withimages(y -> holeabar(idata, y) .+ sampled(y) .+ spinabar(at, S, y) .+ pairW(y), at, x)
            push!(notes, "the moving matter's curvature solved on the grids: residual $(sci(mb)) → $(sci(ma)) in $ms sweeps")
        end
        wu, wphi, before, after, sweeps, _ = relaxwormholedata(gs, at, x -> psi0(idata, x), x -> gradpsi0(idata, x), x -> square6(abarfn(x)), x -> starrho(idata, x, 1.0)[1],
                                                               bare ? nothing : x -> sampleu(idata, x), x -> measured(x, ZERO3); ct, debug = q.debug,
                                                               # the spin's correction to ψ is long-ranged and slow to build: let it
                                                               maxsweeps = spun ? 16000 : 4000, stall = spun ? 0.995 : 0.98,
                                                               extra = isempty(pairs) ? nothing : x -> sum(wp -> pairenergy(wp, at, x), pairs))
        isfinite(after) || error("The starting data for the wormholes did not settle. Move the bodies further from the mouths, or the mouths further apart.")
        push!(notes, "starting data with wormholes solved on the grids: residual $(sci(before)) → $(sci(after)) in $sweeps sweeps; the phantom field's period is $(join((fixed(p, 4) for p in at.periods), ", ")) (a lone wormhole's: $(fixed(PERIOD, 4)))")
        if !isempty(pulses)
            # pulses (Pulses.jl): fields falling into the mouths, laid on the static data in two more passes.
            # (2) their momentum, ∂_jĀ^ij = −8πψ⁴Π̃∂_j(φ_s + φ_p) (Π = Π̃ψ⁻², the winding pair's scaling), with ψ and φ_s from
            # the static data, solved on the grids, each mouth's pulse on its own side, with its images through the mouths;
            # (3) ψ again with φ held at φ_s + φ_p (chosen data, as Π is: only the constraints bind), the pulses' energy Π̃²
            # beside the gradients', and Ā with the pulses' part
            plu1 = wu; plphi1 = wphi
            plpsi = gridsampler(gs, plu1, 1); plphis = gridsampler(gs, plphi1, 1)
            plphi(y) = plphis(y)[1] + pulsefield(pulses, at, y)[1]
            function plsrc(x)
                local pit, gf, hf, dphi, psx     # (locals: solve has names of its own these must not rebind)
                insidea(at, x) != 0 && return ZERO3
                pit = pulsefield(pulses, at, x)[2]
                pit == 0 && return ZERO3
                gf = finest(gs, x); hf = spacing(gf === nothing ? gs.grids[1] : gf, x)
                dphi = ntuple(k -> plphi(x .+ ntuple(i -> i == k ? hf : 0.0, 3)) - plphi(x .- ntuple(i -> i == k ? hf : 0.0, 3)), 3) ./ 2hf
                psx = psi0(idata, x) + plpsi(x)[1]
                (-8π * psx^4 * pit) .* dphi
            end
            plw, plb, pla, pls = relaxmomentum(gs, plsrc, ZERO3, ZERO3, x -> measured(x, ZERO3); ct)
            isfinite(pla) || error("The momentum constraint for the pulses did not settle on the grids.")
            plsamp = gridsampler(gs, plw, 6; atnodes = true); plprev = abarfn
            abarfn = x -> plprev(x) .+ withimages(plsamp, at, x)
            plpi(y) = pulsefield(pulses, at, y)[2]
            wu, wphi, plb3, pla3, pls3, _ = relaxwormholedata(gs, at, x -> psi0(idata, x), x -> gradpsi0(idata, x), x -> square6(abarfn(x)), x -> starrho(idata, x, 1.0)[1],
                                                              nothing, x -> measured(x, ZERO3); ct, debug = q.debug,
                                                              # the pulses' energy changes ψ out to the far field (their mass): long-ranged and slow
                                                              # to build, as the spin's correction is, so this pass gets the sweeps spinning data get,
                                                              # and its stall is judged over 500 sweeps (with −A it slows for a while near 600)
                                                              maxsweeps = 16000, stall = 0.995, stallwindow = 10,
                                                              holdphi = true, seedgrid = (gi, p, x) -> (Float64(plu1[gi][p]), Float64(plphi1[gi][p]) + pulsefield(pulses, at, x)[1]),
                                                              extra = x -> plpi(x)^2 + (isempty(pairs) ? 0.0 : sum(wp -> pairenergy(wp, at, x), pairs)))
            isfinite(pla3) || error("The starting data with pulses did not settle. Make the pulses weaker or wider.")
            push!(notes, "$(length(pulses)) pulse$(length(pulses) == 1 ? "" : "s") falling into the mouths laid on the static data: their momentum solved on the grids (residual $(sci(plb)) → $(sci(pla)) in $pls sweeps), then ψ again with φ held at φ_s + φ_p (residual $(sci(plb3)) → $(sci(pla3)) in $pls3 sweeps)")
        end
        # the lapse starts as (ψ₀/ψ)², ψ₀ the same space without the bodies: 1 for the wormholes alone (static), collapsed at punctures
        bare || (u0 = relaxwormholedata(gs, at, x -> 1.0, x -> ZERO3, x -> 0.0, x -> 0.0, nothing, x -> measured(x, ZERO3); ct, debug = q.debug)[1])
    end
    for (gi, g) in enumerate(gs.grids)
        fillstart!(gs, g, idata, rhoatm, collapse, wu !== nothing ? wu[gi] : relaxed === nothing ? nothing : relaxed[gi];
                   at, phi = wphi === nothing ? nothing : wphi[gi], u0 = u0 === nothing ? nothing : u0[gi], abar = abarfn,
                   pair = isempty(pairs) ? nothing : x -> reduce((p, q) -> p .+ q, (pairfield(wp, at, x) for wp in pairs)),
                   pulsepi = isempty(pulses) ? nothing : x -> pulsefield(pulses, at, x)[2],
                   tilt = isempty(s.offsets) ? nothing : s.offsets, moving = at !== nothing && movingmouths(at), tori = [t for (_, t) in s.tori], trumpet)
    end
    at === nothing || (setatlas!(gs, at); anchorcuts!(at, gs.fine))
    # the gauge held near time offsets' ramps and moving mouths: their tilted slices' stationary gauge
    movetpl = at !== nothing && movingmouths(at) ? movingtemplates(at) : []
    # a lone moving hole on its trumpet: its gauge held to the trumpet's stationary one, carried with it (Trumpet.jl),
    # over the whole outer grid wherever the hole is in the film
    holetpl = trumpet === nothing ? [] :
              trumpettemplates(trumpet[1], trumpet[2], sqrt(3) * maximum(abs, map.x) + norm3(trumpet[3] .- map.center) + norm3(trumpet[2]) * tend)
    setramps!(gs, s.offsets, map.center; templates = vcat(movetpl, holetpl),       # always: templates may come later (Mouths.jl `retemplate!`)
              hole = trumpet === nothing ? nothing : (trumpet[3], trumpet[1]))
    if start !== nothing
        for (gi, g) in enumerate(gs.grids)
            copyto!(g.u, convert(Vector{T}, start(gi)))
        end
    end
    q.atstart === nothing || q.atstart(s, gs)
    for (i, st) in enumerate(stars)
        collapse[i] && push!(notes, "$(st.name) is too compact for any pressure to hold up (2M/R ≥ 8/9): it will collapse")
        st.m0 = st.m
    end
    s.stride = max(2, cld(n, 64)); s.snapn = (n - 1) ÷ s.stride + 1
    # a sync is short enough that no mouth moves a finest cell in it (the joins are made again between syncs)
    ks = at === nothing ? 4 : syncsteps([m.v for m in at.mouths], minimum(m -> m.a / 16, at.mouths), dt); syncdt = ks * dt
    snapevery = max(1, round(Int, max(tend / 300, levels > 0 ? 4 * h : s.stride * h0f) / syncdt))
    statevery = max(1, round(Int, 0.5 * s.totalmass / syncdt))
    steps = ceil(Int, tend / dt)
    # Subcycling, the grids are all at one time only every `alignedsteps` finest steps: what changes the grids or the
    # joins (the boxes following the bodies, the cut's upkeep, a wormhole closing) and the constraint's norm wait for
    # such a time, and the solve ends on one. The trackers look in every `ks` steps as always: a grid that is ahead
    # of the finest is read at the present time from its step's dense output.
    gs.maxgroup > 0 && (steps = cld(steps, alignedsteps(gs)) * alignedsteps(gs))
    gs.maxgroup > 0 && push!(notes, "subcycling: the finest $(gs.maxgroup) levels each at their own time step, the coarser ones at $(alignedsteps(gs))× the finest's")
    prepare!(gs); stale!(f)
    # test bodies: initial covariant 4-velocity from the coordinate velocity
    for b in bs
        b.kind == TEST && inittest!(s, f, b)
    end
    movers = at !== nothing && q.movemouths
    if movers
        startmouths!(s, f)
        for (wi, w) in enumerate(s.wormholes)
            mA = at.mouths[2wi-1]; mB = at.mouths[2wi]
            how(m) = join(filter(!isempty, [norm3(m.v) > 0 ? "starting at $(upto(norm3(m.v), 3)) c" : "",
                                            norm3(m.omega) > 0 ? "turning at $(upto(norm3(m.omega), 3)) rad per unit time" : ""]), ", ")
            push!(notes, "each of $(w.name)'s mouths moves as a test body does in the metric averaged over a sphere of $(upto(1.5 * w.b, 3)) about it, and its cut re-centres on the neck when they drift $(upto(0.1 * w.b, 3)) apart" *
                         (isempty(how(mA)) ? "" : "; mouth A $(how(mA))") * (isempty(how(mB)) ? "" : "; mouth B $(how(mB))"))
        end
    end
    lastmove = 0.0
    haminit = s.hamstart = hamnorm(gs, measured, inahole)
    q.inspect !== nothing && q.inspect(0.0, gs)
    push!(notes, "grid $(n)³, spacing $(upto(h0f, 3)) in the core (±$(upto(core * h0f, 1))), outer boundary $(upto(outer(map), 0)) units, time step $(upto(dt, 4))")
    if length(gs.grids) > 1
        ls = unique(g.box.level for g in gs.grids[2:end])
        push!(notes, "refinement: " * join(("level $l (spacing $(upto(first(g for g in gs.grids if g.box.level == l).box.h, 4))): " * join(("$(g.n)³" for g in gs.grids[2:end] if g.box.level == l), " ") for l in ls), ", "))
    end
    record!(s, 0.0)
    at === nothing || measurethroats!(s, f, 0.0, 1; debug = q.debug)
    takesnapshot!(s, f, 0.0)
    time = 0.0; syncs = 0; ph = s.phases; lapt = time_ns()
    lap(i) = (now = time_ns(); ph[i] += (now - lapt) / 1e9; lapt = now)
    step = 0
    while step < steps
        checkpoint(ct); lapt = time_ns()
        at === nothing || !aligned(gs) || cutupkeep!(s, f, q)
        lap(1)
        nsteps = min(ks, steps - step)
        if trumpet === nothing
            step!(gs, nsteps)
        else
            # the trumpet's gauge templates move with the hole, at its constant speed (from where it was tracked
            # instead, nothing held its speed: 0.50c on average and horizon mass 0.87 by 95 M at 0.7c)
            for i in 0:nsteps-1
                movehole!(gs, trumpet[3] .+ trumpet[2] .* (time + i * dt)); step!(gs, 1)
            end
        end
        lap(2)
        wait!(gs); stale!(f)
        lap(3)
        time += nsteps * dt; syncs += 1
        # trackers, from the state at the end of the interval
        if !track!(s, f, nsteps * dt, time, syncs % statevery == 0; debug = q.debug)
            s.crashed = true
            push!(s.events, "The solve became unstable at film time $(filmtime(s, time, 2)) s; after that the bodies coast on as they were.")
            q.debug && whereunstable(gs, time)
            break
        end
        lap(4)
        record!(s, time)
        q.watch === nothing || q.watch(s, f, time)
        if at !== nothing
            aligned(gs) && sever!(s, f, time, q)
            remnants!(s, time)
            if !measurethroats!(s, f, time, syncs; debug = q.debug)
                s.crashed = true
                push!(s.events, "The solve became unstable at a wormhole's throat at film time $(filmtime(s, time, 2)) s; after that the bodies coast on as they were.")
                break
            end
            if q.stopband !== nothing && !isempty(s.wormholes) && all(wi -> isfinite(throatlifetime(s, wi; band = q.stopband)), eachindex(s.wormholes))
                for (wi, w) in enumerate(s.wormholes)
                    push!(s.events, "$(w.name)'s throat left $(upto(100 * q.stopband, 3))% of its starting radius at film time $(filmtime(s, throatlifetime(s, wi; band = q.stopband), 2)) s; the solve stops there, as asked.")
                end
                break
            end
        end
        # the mouths: carried along geodesics, turned, re-centred on the neck (Mouths.jl); the joins follow
        if movers && aligned(gs) && !s.crashed
            movemouths!(s, f, gs, time - lastmove) && (s.rejoins += 1)
            lastmove = time
        end
        lap(5)
        if levels > 0
            # the boxes follow the bodies
            if aligned(gs) && regrid!(gs, centres(), q.boxn, levels, MAX_BYTES_PER_VAR, notes)
                stale!(f); s.regrids = gs.regrids
                push!(s.boxhistory, boxtally(gs))
                q.debug && println(stderr, "[dbg] T=$(fixed(time, 1)): boxes moved: ", join(("L$(g.box.level) $(g.n)³" for g in gs.grids[2:end]), ", "))
            end
            lv = [finestor0(f, b.x).box.level for b in bs if unmergedhole(b)]
            push!(s.holelevels, isempty(lv) ? 0 : minimum(lv))
            for b in bs
                (b.kind != TEST && b.mergedinto == 0 && !b.swallowed && !b.leftsaid) || continue
                on = finestor0(f, b.x).box.level; want = min(levels, ceil(Int, log2(h0f / wanted(b)) - 1e-9))
                on >= want && continue
                b.leftsaid = true
                push!(notes, "$(b.name) left the finely resolved region at film time $(filmtime(s, time)) s: from there it is resolved $(round(Int, 2.0^(want - on)))× more coarsely and what it does is not to be trusted; use a larger grid (higher quality) or a shorter film")
            end
        end
        if q.debug && at !== nothing && aligned(gs)
            # for diagnosis: at every aligned time, each field's extreme inside a closed mouth and where
            for (m, mc) in enumerate(at.mouths)
                issevered(at, m) || continue
                g = finest(gs, mc.c); g === nothing && continue
                gi = findfirst(x -> x === g, gs.grids); n = g.n
                inside = [p for p in 1:g.N if sum(abs2, node(g, (p - 1) % n, (p - 1) ÷ n % n, (p - 1) ÷ (n * n)) .- mc.c) < (0.9 * mc.a)^2]
                at3(p) = (x = node(g, (p - 1) % n, (p - 1) ÷ n % n, (p - 1) ÷ (n * n)) .- mc.c; "($(fixed(x[1], 2)), $(fixed(x[2], 2)), $(fixed(x[3], 2)))")
                ext(vs, pick) = begin
                    best = 0.0; bp = inside[1]
                    for v in vs
                        a = hostvar(f, gi, v)
                        for p in inside
                            val = pick * Float64(a[p]); val = isfinite(val) ? val : Inf
                            (pick == 0 ? abs(Float64(a[p])) : val) > best && (best = pick == 0 ? abs(Float64(a[p])) : val; bp = p)
                        end
                    end
                    "$(sci(best)) at $(at3(bp))"
                end
                K = hostvar(f, gi, 7); rough = 0.0; rp = inside[1]
                for p in inside
                    (p - 1) % n in 1:n-2 || continue
                    d = abs(Float64(K[p-1]) - 2 * Float64(K[p]) + Float64(K[p+1])); d > rough && (rough = d; rp = p)
                end
                println(stderr, "[dbg] T=$(fixed(time, 3)) mouth $m fields (level $(g.box.level), a $(fixed(mc.a, 2))): |χ| $(ext((0,), 0)); |K| $(ext((7,), 0)); |Ã| $(ext(8:13, 0)); |Γ̃| $(ext(14:16, 0)); |α| $(ext((17,), 0)); |β| $(ext(18:20, 0)); K's node-to-node jump $(sci(rough)) at $(at3(rp))")
            end
        end
        if q.debug && at !== nothing && aligned(gs) && trunc(Int, time * 8) != trunc(Int, (time - nsteps * dt) * 8)
            # for diagnosis: how stiff the lapse's collapse is inside a closed mouth (dα/dt = −2αK against the grid's step)
            for (m, mc) in enumerate(at.mouths)
                issevered(at, m) || continue
                g = finest(gs, mc.c); g === nothing && continue
                gi = findfirst(x -> x === g, gs.grids); K = hostvar(f, gi, 7); al = hostvar(f, gi, 17); n = g.n; kmax = 0.0; amin = Inf; kal = 0.0
                ch = hostvar(f, gi, 0); gt = [hostvar(f, gi, v) for v in 1:6]; cmax = 0.0; crho = 0.0; cal = 0.0
                for p in 1:g.N
                    x = node(g, (p - 1) % n, (p - 1) ÷ n % n, (p - 1) ÷ (n * n))
                    sum(abs2, x .- mc.c) < (0.7 * mc.a)^2 || continue
                    isfinite(K[p]) || (kmax = Inf; continue)
                    abs(K[p]) > kmax && (kmax = abs(Float64(K[p])); kal = Float64(al[p])); amin = min(amin, Float64(al[p]))
                    # the coordinate speed of light along the axes: lapse·√(γ^ii), γ^ij = χ·γ̃^ij (γ̃ of unit determinant)
                    xx, xy, xz, yy, yz, zz = (Float64(gt[v][p]) for v in 1:6)
                    inv = max(yy * zz - yz * yz, xx * zz - xz * xz, xx * yy - xy * xy)
                    c = abs(Float64(al[p])) * sqrt(max(Float64(ch[p]) * inv, 0.0))
                    c > cmax && (cmax = c; crho = sqrt(sum(abs2, x .- mc.c)); cal = Float64(al[p]))
                end
                println(stderr, "[dbg] T=$(fixed(time, 3)) closed mouth $m: level $(g.box.level): light's coordinate speed up to $(sci(cmax)) at ρ = $(fixed(crho, 3)) (lapse $(sci(cal))); times step/spacing: $(sci(cmax * dt * g.span / g.box.h)) (explicit stepping holds to about 1.2)")
                println(stderr, "[dbg] T=$(fixed(time, 3)) closed mouth $m: level $(g.box.level) (step $(upto(dt * g.span, 4))): largest |K| $(sci(kmax)) (lapse there $(sci(kal))), 2|K|·step $(sci(2 * kmax * dt * g.span)), smallest lapse $(sci(amin))")
            end
        end
        q.debug && aligned(gs) && trunc(Int, time / 2) != trunc(Int, (time - nsteps * dt) / 2) && println(stderr, "[dbg] T=$(fixed(time, 1)): constraint $(sci(hamnorm(gs, measured, inahole)))")
        q.inspect !== nothing && aligned(gs) && q.inspect(time, gs)
        lap(6)
        syncs % snapevery == 0 && takesnapshot!(s, f, time)
        lap(7)
        report(time / tend, "T = $(upto(time, 1)) of $(upto(tend, 1))  ($(round(Int, elapsed())) s)")
        step += ks
    end
    s.endt = time; s.syncs = syncs; s.deviceseconds = ph[2] + ph[3]
    push!(notes, "time by part over $syncs batches of $ks steps: joins and cut upkeep $(fixed(ph[1], 1)) s, queueing $(fixed(ph[2], 1)) s, waiting on the device $(fixed(ph[3], 1)) s, tracking $(fixed(ph[4], 1)) s, record/closure/throats $(fixed(ph[5], 1)) s, regrid $(fixed(ph[6], 1)) s, slices $(fixed(ph[7], 1)) s; of the upkeep, rebuilding the joins $(s.rejoins) times took $(fixed(ph[8], 1)) s")
    !s.crashed && s.snapt[end] < time && takesnapshot!(s, f, time)          # the last moment is always kept
    hamend = s.hamend = hamnorm(gs, measured, inahole)
    s.probelapse = [something(interp(f, 17, x), NaN) for x in q.probes]
    q.atend === nothing || q.atend(s, f)
    if !s.crashed
        findhorizons!(s, f, time, true; debug = q.debug)
        for (i, b) in enumerate(bs)
            hz = s.horizons[i]
            if hz !== nothing
                push!(notes, "$(b.name): horizon mass $(upto(hz.mass, 4)) at the end (asked $(upto(b.m0, 4))), spin from its shape $(upto(hz.spin, 2)), coordinate radius $(upto(hz.meanradius, 3))")
            elseif unmergedhole(b)
                push!(notes, "$(b.name): no horizon was found at the end")
            end
        end
    end
    for (ti, acc) in enumerate(s.torusaccount)
        b = bs[s.tori[ti][1]]; pc(x) = upto(100 * x / max(acc.start, 1e-300), 1) * "%"
        push!(notes, "$(b.name)'s torus through the wormhole, of its rest mass $(sci(acc.start, 2; trim = true)): $(pc(acc.arrived)) arrived on the far side, $(pc(acc.left)) left on the side it started on; mouth A swallowed $(pc(acc.swallowedA)) and mouth B $(pc(acc.swallowedB)) (net: in at one, out at the other), its hole $(pc(acc.hole)); unaccounted $(pc(acc.start - acc.arrived - acc.left - acc.swallowedA - acc.swallowedB - acc.hole))")
    end
    s.summary = "Solved $(upto(s.endt / s.lightspeed, 2)) s of film ($(upto(s.endt, 1)) units of time) on a $(n)³ grid" *
                (length(gs.grids) > 1 ? " with $(length(gs.grids) - 1) refinement boxes (finest spacing $(upto(h, 4)))" : "") *
                " in $(round(Int, elapsed())) s (device $(round(Int, s.deviceseconds)) s, horizons $(fixed(s.hzseconds, 1)) s); Hamiltonian constraint (rms, core) $(sci(haminit, 2; trim = true)) at the start, $(sci(hamend, 2; trim = true)) at the end."
    s.field = nothing
    s
end
