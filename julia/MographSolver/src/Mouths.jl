# Mouths that move and turn (stage 3). John's rule: mouths follow geodesics. A mouth's centre is not a point of the
# solved space (it is inside the cut), so the centre of its cut sphere is advanced with the test-body equations in the
# metric averaged over a sphere of 1.5 b about it (in weak fields the engine tier's motion; a hole nearby pulls it).
# The rule only places the cut: the neck goes where the equations take it, and the cut re-centres on the measured neck
# (the level set of φ that was the join sphere at the start) when the two drift more than a tenth of b apart. Frames
# turn at the mouth's angular velocity. When a cut has moved (an eighth of a finest cell, or turned as much at its
# join sphere) the joins are made again; between rebuilds the join's shift takes the map's rate (`maprate`).

mutable struct MouthMotion
    ul::V3                  # the centre's covariant velocity (as a test body's)
    built::MouthCut         # the cut the joins were last made for
    level::Float64          # φ on the neck at the start (the level set followed)
    recentred::Int
end

"14 directions: the axes and the cube's diagonals."
const MOUTH_SPHERE = let d = 1 / sqrt(3.0)
    V3[(1.0, 0.0, 0.0), (-1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, -1.0, 0.0), (0.0, 0.0, 1.0), (0.0, 0.0, -1.0),
       (d, d, d), (d, d, -d), (d, -d, d), (d, -d, -d), (-d, d, d), (-d, d, -d), (-d, -d, d), (-d, -d, -d)]
end

mouthradius(s::Solved, mc::MouthCut) = 1.5 * s.wormholes[mc.wormhole].b

"The test-body equations for a mouth's centre: dx/dt and du/dt averaged over the sphere of 1.5 b about x."
function mouthrhs(s::Solved, f::Field, x, ul, R)
    dx = ZERO3; du = ZERO3; k = 0
    for n in MOUTH_SPHERE
        y = x .+ n .* R
        interp(f, 17, y) === nothing && continue
        a, b, _ = testrhs(s, f, y, ul, ZERO3)
        all(isfinite, a) && all(isfinite, b) || continue
        dx = dx .+ a; du = du .+ b; k += 1
    end
    k == 0 ? (ZERO3, ZERO3) : (dx ./ k, du ./ k)
end

"Each mouth's starting covariant velocity, from its velocity, in the metric averaged over its sphere."
function startmouths!(s::Solved, f::Field)
    at = s.atlas; s.mouthmotion = MouthMotion[]
    for mc in at.mouths
        R = mouthradius(s, mc); ul = ZERO3; k = 0
        for n in MOUTH_SPHERE
            y = mc.c .+ n .* R
            interp(f, 17, y) === nothing && continue
            al, be, gu = metric(s, f, y); gl = inverse6(gu)
            w = (mc.v .+ be) .* (1 / max(al, 1e-6)); w2 = contract6(gl, w, w)
            w2 >= 0.99 && (w = w .* sqrt(0.99 / w2); w2 = 0.99)
            ul = ul .+ raise6(gl, w) .* (1 / sqrt(1 - w2)); k += 1
        end
        push!(s.mouthmotion, MouthMotion(k == 0 ? ZERO3 : ul ./ k, mc, neckmean(f, mc), 0))
    end
end

"φ averaged over the join sphere (the neck's level at the start)."
function neckmean(f::Field, mc::MouthCut)
    t = 0.0; k = 0
    for n in MOUTH_SPHERE
        v = interp(f, 30, mc.c .+ n .* mc.a); v === nothing && continue
        t += v; k += 1
    end
    k == 0 ? 0.0 : t / k
end

"""
Where the neck is about mouth m's centre: along rays from the centre, the radius at which φ crosses the level it had
on the join sphere at the start (searched from 0.6 a to 1.6 a), and the first moment of that radius over the sphere,
(3/4π) ∫ (r − a) n dΩ: the offset of the neck's centre. Nothing if the level is not found on enough rays.
"""
function neckoffset(f::Field, mc::MouthCut, level; nt = 6, np = 12, ns = 21)
    mu, wt = gausslegendre(nt); off = ZERO3; found = 0.0
    for (ct, w) in zip(mu, wt), k in 0:np-1
        st = sqrt(1 - ct * ct); ph = 2pi * (k + 0.5) / np
        n = mc.ex .* (st * cos(ph)) .+ mc.ey .* (st * sin(ph)) .+ mc.ez .* ct
        best = NaN; prev = NaN; pr = 0.0
        for i in 0:ns-1
            r = mc.a * (0.6 + i / (ns - 1))
            v = interp(f, 30, mc.c .+ n .* r); v === nothing && (prev = NaN; continue)
            d = v - level
            if isfinite(prev) && (prev <= 0) != (d <= 0)
                rc = pr + (r - pr) * prev / (prev - d)
                (isnan(best) || abs(rc - mc.a) < abs(best - mc.a)) && (best = rc)
            end
            prev = d; pr = r
        end
        isnan(best) && continue
        off = off .+ n .* ((best - mc.a) * w * (2pi / np)); found += w * (2pi / np)
    end
    found < 0.8 * 4pi ? nothing : off .* (3 / (4pi))
end

"""
Advance every mouth over dt: the centre by the test-body equations (RK4, the metric averaged over its sphere), the
frame by ω dt; re-centre on the neck when it has drifted 0.1 b; make the joins again when a cut has moved enough.
Returns whether the joins were made again.
"""
function movemouths!(s::Solved, f::Field, gs, dt)
    at = s.atlas; rebuilt = false
    # from the cuts as the last alignment set them: between alignments the fills advanced them (`followcuts!`)
    for (m, mc) in enumerate(at.anchor)
        issevered(at, m) && continue
        mm = s.mouthmotion[m]; R = mouthradius(s, mc); x = mc.c; ul = mm.ul
        k1 = mouthrhs(s, f, x, ul, R)
        k2 = mouthrhs(s, f, x .+ k1[1] .* (dt / 2), ul .+ k1[2] .* (dt / 2), R)
        k3 = mouthrhs(s, f, x .+ k2[1] .* (dt / 2), ul .+ k2[2] .* (dt / 2), R)
        k4 = mouthrhs(s, f, x .+ k3[1] .* dt, ul .+ k3[2] .* dt, R)
        nx = x .+ (k1[1] .+ k2[1] .* 2 .+ k3[1] .* 2 .+ k4[1]) .* (dt / 6)
        nu = ul .+ (k1[2] .+ k2[2] .* 2 .+ k3[2] .* 2 .+ k4[2]) .* (dt / 6)
        (all(isfinite, nx) && all(isfinite, nu)) || continue
        v = (nx .- x) ./ dt
        nc = advancemouth(movedcut(mc, nx, v), dt; v = ZERO3)      # turned by ω dt, at its new centre
        b = s.wormholes[mc.wormhole].b
        off = neckoffset(f, nc, mm.level)
        if off !== nothing && norm3(off) > 0.1 * b
            nc = movedcut(nc, nc.c .+ off, v); mm.recentred += 1
        end
        mm.ul = nu; at.mouths[m] = nc
        hf = mc.a / 16
        moved = norm3(nc.c .- mm.built.c) + mc.a * (norm3(nc.ex .- mm.built.ex) + norm3(nc.ey .- mm.built.ey))
        if moved > hf / 8
            mm.built = nc; rebuilt = true
        end
    end
    anchorcuts!(at, gs.fine)
    # a mouth that sped up or slowed down: its stationary gauge is another (a falling mouth starts with none)
    staletemplates(at) && retemplate!(gs, at)
    rebuilt && setatlas!(gs, at)
    rebuilt
end

"""
How far through a throat a moving wormhole's slice follows this side's mouth, against σ = ln(ρ/a) about it (the join sphere at
0, this side out): ½ at the throat, w(−σ) = 1 − w(σ), so the other side's weight is the rest. A C² step, exactly 0
and 1 beyond ±`BOOST_WIDTH`: the other mouth's velocity seen through the join grows as (ρ/a)², which no tail of a
softer step outruns.
"""
throatweight(sigma) = throatstep(sigma)

movingmouths(at::Atlas) = any(m -> norm3(m.v) > 0, at.mouths)

"""
Mouth m's side of a moving wormhole's slice: the static throat on T = t − f, f = v_m·(x − c_m) (the throat's own time
runs t − v·x across it, as a moving clock's does; Offset.jl's `tiltedslice` gives the data, exact for any f), going over
through the throat (`throatweight`) to the other mouth's, v_o·(T(x) − c_o): one smooth scalar on both sides of the join.
Returns (f, ∂f, ∂∂f) (∂∂f in PA/PB order), by differences of the formula; all zero when neither mouth moves.
"""
function movingf(at::Atlas, m, x)
    mc = at.mouths[m]; o = othermouth(m); oc = at.mouths[o]
    (norm3(mc.v) == 0 && norm3(oc.v) == 0) && return (0.0, ZERO3, ZERO6)
    function f(y)
        d = y .- mc.c; r2 = dot3(d, d); r2 < 1e-18 && return dot3(oc.v, mapthrough(at, m, mc.c .+ (1e-9, 0.0, 0.0)) .- oc.c)
        w = throatweight(log(r2) / 2 - log(mc.a))
        w * dot3(mc.v, d) + (w < 1 ? (1 - w) * dot3(oc.v, mapthrough(at, m, y) .- oc.c) : 0.0)
    end
    e(a, h) = ntuple(i -> i == a ? h : 0.0, 3)
    h1 = 1e-4; h2 = 1e-3; fx = f(x)
    df = ntuple(a -> (f(x .+ e(a, h1)) - f(x .- e(a, h1))) / 2h1, 3)
    ddf = ntuple(6) do k
        i = PA[k]; j = PB[k]
        i == j ? (f(x .+ e(i, h2)) - 2 * fx + f(x .- e(i, h2))) / h2^2 :
                 (f(x .+ e(i, h2) .+ e(j, h2)) - f(x .+ e(i, h2) .- e(j, h2)) - f(x .- e(i, h2) .+ e(j, h2)) + f(x .- e(i, h2) .- e(j, h2))) / (4h2^2)
    end
    fx, df, ddf
end

"""
Where a moving wormhole's slice applies: the mouth whose window holds x, and the window's weight (1 out to a quarter of
the way to the nearest other mouth, 0 from 0.45 of it, C² between). Outside every window the data are the static ones:
the step is where the mouths' relative motion lives (its error in the constraints is about v²/L², L the step's width).
Nothing when no window holds x or no mouth of x's wormhole moves.
"""
function movingwindow(at::Atlas, x)
    for (m, mc) in enumerate(at.mouths)
        oc = at.mouths[othermouth(m)]
        (norm3(mc.v) == 0 && norm3(oc.v) == 0) && continue
        dn = minimum(norm3(mc.c .- q.c) for (i, q) in enumerate(at.mouths) if i != m)
        r1 = 0.25 * dn; r2 = 0.45 * dn; r = norm3(x .- mc.c)
        r >= r2 && continue
        r < mc.ain && return nothing                     # filled from the other side by the join
        t = clamp((r2 - r) / (r2 - r1), 0.0, 1.0)
        return m, t * t * t * (10 + t * (6t - 15))
    end
    nothing
end

"""
The turning mouth m's coordinates carry: the other mouth's turning as it comes through the throat (a rotation field maps
to one under the inversion: ω′ = F_m F_oᵀ ω_o) less m's own. Zero when neither turns, or both turn alike.
"""
relrot(at::Atlas, m) = (mc = at.mouths[m]; oc = at.mouths[othermouth(m)]; toworld(mc, tolocal(oc, oc.omega)) .- mc.omega)

"""
How far a turning mouth's frames turn at ρ from its centre, as a share of Ω̃: the slowly rotating throat's frame
dragging on the Ellis slice (ψ² = 1 + a²/ρ², α = 1), (ψ⁶ρ⁴P′)′ = 0, so P′ = −(16a³/π) ρ²/(ρ² + a²)³; 0 far out, ½ at
the throat, 1 through it (the far side's frames), and P(ρ) + P(a²/ρ) = 1.
"""
rotprofile(rho, a) = 1 - (2 / pi) * (atan(rho / a) + a * rho * (rho^2 - a^2) / (rho^2 + a^2)^2)

"""
A turning mouth is a spinning throat in the gauge that holds it still. The shift that carries its coordinates: about each
mouth m, P(ρ) Ω̃_m × d (Ω̃_m = `relrot`, P = `rotprofile`). Turning a mouth turns how directions map through the throat;
P(σ) + P(−σ) = 1 makes the join's rule β = J⁻¹(β′ + ∂_t T) hold across it. With it the throat's curvature
Ā = ψ⁶(∂_iβ_j + ∂_jβ_i)/2 (`turnspins`, a Bowen–York spin) keeps γ̃ still, and the momentum constraint holds as it is.
Severed mouths carry none. Near each mouth only its own term: the others' tails are windowed out (`rotwindow`), as
the join's rule holds for a mouth's own term alone.
"""
function rotshift(at::Atlas, x)
    s = ZERO3
    for (m, mc) in enumerate(at.mouths)
        issevered(at, m) && continue
        w = relrot(at, m); all(iszero, w) && continue
        d = x .- mc.c
        s = s .+ (rotprofile(norm3(d), mc.a) * rotwindow(at, m, x)) .* cross3(w, d)
    end
    s
end

"""
How much of mouth m's turning shift is kept at x: 0 within 2.5a of any other mouth, 1 from 5a out, C² between. A
mouth's join reaches out to a²/ρ = 2a on the far side (its fill starts at ρ = a/2), and stencils a little further.
"""
function rotwindow(at::Atlas, m, x)
    w = 1.0
    for (k, kc) in enumerate(at.mouths)
        k == m && continue
        t = clamp((norm3(x .- kc.c) / kc.a - 2.5) / 2.5, 0.0, 1.0)
        w *= t * t * t * (10 - 15t + 6t * t)
    end
    w
end

"""
The Bowen–York spins (one per mouth, the images through the throats added by `withimages`) whose curvature is the
turning throats' Ā = ψ⁶(∂_iβ_j + ∂_jβ_i)/2 for β = `rotshift`: ψ⁶ρP′ = −(16a³/π)/ρ³ makes it exactly a spin term,
S = −(8a³/3π) Ω̃ about each mouth in all; each mouth's own term and the other's image carry half.
"""
turnspins(at::Atlas) = [issevered(at, m) ? ZERO3 : relrot(at, m) .* (-(4 * mc.a^3) / (3pi)) for (m, mc) in enumerate(at.mouths)]

"How far a mouth's velocity may drift from the one its gauge templates were made for before they are made again."
const TEMPLATE_DV = 0.01

"Has a mouth's velocity drifted more than `TEMPLATE_DV` from the one its templates were made for?"
staletemplates(at::Atlas) = any(norm3(m.v .- at.tplv[i]) > TEMPLATE_DV for (i, m) in enumerate(at.mouths))

"Make the gauge templates again for the mouths' velocities now (none if all are at rest), keeping the ramps' fixed block."
function retemplate!(gs, at::Atlas)
    settemplates!(gs, movingmouths(at) ? movingtemplates(at) : [])
    at.tplv = [m.v for m in at.mouths]
    gs
end

"Nodes a side of a moving mouth's gauge template (±4a about it: a/8 apart)."
const TEMPLATE_N = 65

"""
The stationary gauge of each moving wormhole's tilted slices about its mouths (both: the other's tilt comes through the
throat), for the kernel to hold the 1+log and shift drivers to (`templategauge`): with β_s = γ^ij∂_jf and α the
stationary shift and lapse of `tiltedslice`, K₀ = K − β_s·∂α/2α and Γ̃₀ = Γ̃ + (4/3)β_s·∂β_s (what cancels the
kernel's advection of α and β, so the slice stands still in its own gauge), β₀ = β_s − u, and C, the join's term.
Each on cubes of `TEMPLATE_N` nodes in the mouth's comoving frame: a near one (kind 0) ±4a about every mouth, and for
a mouth that moves a far one (kind 1) out through its window, weighed by the window as the start data are; the kernel
blends the two across 3a–4a. Static ψ and φ: the seed's. Returns (mouth, n, h, data, kind) each.
"""
function movingtemplates(at::Atlas)
    out = []
    seed(y) = wormholeseed(at, y); psi(y) = 1 + seed(y)[1]
    for (m, mc) in enumerate(at.mouths)
        oc = at.mouths[othermouth(m)]
        (norm3(mc.v) == 0 && norm3(oc.v) == 0) && continue
        # near (kind 0) and far (kind 1): the kernel weighs them, 1 − w and w across 3a–4a (Kernels/common.jl)
        push!(out, (gaugetemplate(at, m, 4 * mc.a, (r, x) -> 1.0, true, seed, psi)..., 0))
        # out through the mouth's own window, where its slice still tilts (only a mouth that moves tilts far off),
        # weighed as the start data are: coarser, as the slice is smooth there
        norm3(mc.v) == 0 && continue
        dn = minimum(norm3(mc.c .- q.c) for (i, q) in enumerate(at.mouths) if i != m)
        function far(r, x)
            mw = movingwindow(at, x)
            mw === nothing || mw[1] != m ? 0.0 : mw[2]
        end
        push!(out, (gaugetemplate(at, m, 0.46 * dn, far, false, seed, psi)..., 1))
    end
    out
end

"""
One gauge template (see `movingtemplates`): mouth m's stationary gauge on a cube ±`half` about it, each value weighed by
`weight(r, x)`; C (the join's term) only when `withC`. Returns (mouth, n, h, data).
"""
function gaugetemplate(at::Atlas, m, half, weight, withC, seed, psi)
    mc = at.mouths[m]
    n = TEMPLATE_N; h = 2half / (n - 1); n3 = n^3
    data = zeros(10 * n3)
    Threads.@threads for idx in 0:n3-1
        i = idx % n; j = (idx ÷ n) % n; k = idx ÷ (n * n)
        d = (i * h - half, j * h - half, k * h - half); r = norm3(d)
        (r < 0.5 * mc.ain || r >= half) && continue           # down through a_in, where the slice holds (the reads near it)
        x = mc.c .+ d
        w = weight(r, x); w == 0 && continue
        hm = 1e-3; dphi = ntuple(a -> (dx = ntuple(q -> q == a ? hm : 0.0, 3); (seed(x .+ dx)[2] - seed(x .- dx)[2]) / 2hm), 3)
        sl(y) = tiltedslice(z -> movingf(at, m, z), y, psi, ZERO6, dphi)
        rr = sl(x)
        rr === nothing && continue
        _, gt, trK, _, Gt, _, al, bu = rr
        # the advection the kernel adds (β·∂α, β·∂β) must cancel against the drivers for the slice to stand still
        hd = 1e-4; ex(q) = ntuple(c -> c == q ? hd : 0.0, 3)
        nb = ntuple(q -> (sl(x .+ ex(q)), sl(x .- ex(q))), 3)
        any(p -> p[1] === nothing || p[2] === nothing, nb) && continue
        dal = ntuple(q -> (nb[q][1][7] - nb[q][2][7]) / 2hd, 3)
        dbu = ntuple(q -> (nb[q][1][8] .- nb[q][2][8]) ./ 2hd, 3)
        K0 = trK - sum(bu .* dal) / (2al)
        G0 = Gt .+ (4 / 3) .* (bu[1] .* dbu[1] .+ bu[2] .* dbu[2] .+ bu[3] .* dbu[3])
        data[idx+1] = w * K0
        for c in 1:3
            data[c*n3+idx+1] = w * G0[c]; data[(3+c)*n3+idx+1] = w * (bu[c] - mc.v[c])
        end
        withC || continue
        # what the other chart's shift driver (written here inside the join sphere, bssn.jl) gives on this slice less
        # this one's: kept everywhere, smooth, for the kernel weighs it by the join's own weight (zero outside)
        sv = 2 .* d ./ (r * r); om = (r / mc.a)^4; gu = sym3(inv3sym(gt)[1])
        Y = ntuple(q -> Gt[q] + 3 * sum(gu[q][c] * sv[c] for c in 1:3) - (gu[1][1] + gu[2][2] + gu[3][3]) * sv[q], 3)
        adv = bu[1] .* dbu[1] .+ bu[2] .* dbu[2] .+ bu[3] .* dbu[3]
        Q = 2 .* bu .* sum(sv .* bu) .- sum(bu .* bu) .* sv
        C = 0.75 .* om .* Y .+ adv .- Q
        for c in 1:3; data[(6+c)*n3+idx+1] = w * C[c]; end
    end
    (m, n, h, data)
end
