# Wormholes in a solve: their starting data, relaxed on the solver's own grids with its own joins, and what is measured
# of them as the solve runs (throats, horizons round the mouths, bodies going through, the join's end).

# ── starting data ───────────────────────────────────────────────────────────────────────────
# The conformal factor ψ = ψ_p + u and the phantom field φ together, for mouths at rest (Π = 0) and K_ij from the
# holes only:
#   ∇²u = π|∂φ|²ψ − ⅛ Ā_ijĀ^ij ψ⁻⁷ − 2π ρ̃ ψ⁻³,   ∇·(ψ²∇φ) = 0,
# with ψ(x) = (a/ρ) ψ(T x) and φ(x) = φ(T x) ∓ P at the joined nodes. P is what fixes the solution: it is the Ellis
# field's total change, and with it a lone wormhole comes out as the Ellis wormhole of radius b = 2a. The field's
# gradient enters the first equation with the sign that makes it well-posed (a maximum principle holds).

"The Ellis field about one mouth as a function of conformal radius (→ 0 far away, −P/2 at the join)."
ellisphi(rho, a) = (atan((rho - a * a / rho) / (2a)) - pi / 2) / sqrt(4pi)

"The first guess: Ellis conformal factors and fields about every mouth, added up. Returns (u, φ)."
function wormholeseed(at::Atlas, x)
    s = 0.0; f = 0.0
    for m in at.mouths
        rho = max(norm3(x .- m.c), 0.25 * m.a)
        d = at.drains[m.wormhole]
        if d === nothing || d.m == 0
            s += m.a * m.a / (rho * rho)
            f += (m.side == 0 ? 1 : -1) * ellisphi(rho, m.a)
        else
            # a drainhole: its own exact slice about each mouth (the asymmetry mass brings is not the relaxation's to find)
            p, q = drainholelocal(rho, m.side, d)
            s += p * p - 1; f += q
        end
    end
    sqrt(1 + s) - 1, f
end

"""
The period of each wormhole's field for which the first guess closes up across its join: minus the mean, over mouth
A's join sphere, of φ_seed(x) − φ_seed(T x). (The Ellis period plus twice the other mouth's far field.)
"""
function seedperiods(at::Atlas)
    map(1:length(at.mouths)÷2) do w
        m = at.mouths[2w-1]; sum = 0.0; n = 0
        for i in 0:7, j in 0:15
            ct = -1 + (i + 0.5) / 4; st = sqrt(1 - ct * ct); ph = 2pi * (j + 0.5) / 16
            # a hair outside the sphere on A's side, so that the seed's own clamp inside the ball plays no part
            x = m.c .+ (st * cos(ph), st * sin(ph), ct) .* (m.a * 1.0000001)
            sum += wormholeseed(at, x)[2] - wormholeseed(at, mapthrough(at, 2w - 1, x))[2]; n += 1
        end
        -sum / n
    end
end

"""
Relax u and φ. `psip`: the holes' part of ψ (1 + Σ m/2r) and `gradpsip` its gradient; `abar2`: Ā_ijĀ^ij of the holes'
momenta and spins (with their images through the mouths); `rho`: the stars' conformal density; `seedextra`: added to
the first guess of u (or nothing); `within(x)`: where the residual is measured. The residual is the rms of both
equations' residuals. Sets the atlas's periods (`seedperiods`) first. Returns (u, φ) per grid on the host, the
residual before and after, the sweeps taken and the momentum used; `after` is NaN if nothing settled.

It stops at a thousandth of the starting residual, below 2e-6, or once it has stalled: less than `stall`^`stallwindow`
gained over the last `stallwindow` chunks of 50 sweeps (1: chunk to chunk). The heavy ball's descent has slow stretches
before it speeds up again, which a window of several chunks rides through.
"""
function relaxwormholedata(gs::GridSet{T}, at::Atlas, psip, gradpsip, abar2, rho, seedextra, within; ct = nothing, maxsweeps = 4000, stall = 0.98, debug = false, extra = nothing,
                           holdphi = false, seedgrid = nothing, stallwindow = 1) where T
    be = gs.backend; grids = gs.grids
    at.periods .= seedperiods(at)
    # with a drainhole the field is held as seeded (its exact static field), and only ψ is solved: at a moment of time
    # symmetry only the Hamiltonian constraint binds, and the static field equation needs the lapse, which this has not
    # (`holdphi`: φ held as seeded on request, as for the pulses: φ_s + φ_p is chosen data, and ψ is solved for it)
    hold = Int32(holdphi || any(d -> d !== nothing && d.m != 0, at.drains))
    hj, _, hi = jointables(gs, at)
    joins = [(gi, si, length(idx) ÷ 4, todevice(be, idx), todevice(be, ev)) for (gi, si, idx, ev) in hj]
    insides = [(gi, length(list), todevice(be, list)) for (gi, list) in hi]
    cl(v) = clamp(v, -1e30, 1e30)
    # `seedgrid(gi, p, x)` → (u, φ): the seed at node p of grid gi, in place of the closed-form one (a later pass's start)
    w = map(eachindex(grids)) do gi
        g = grids[gi]; n = g.n; N = g.N; wh = zeros(T, 6N); sh = zeros(T, 7N)
        Threads.@threads for k in 0:n-1
            for j in 0:n-1, i in 0:n-1
                p = (k * n + j) * n + i + 1; x = node(g, i, j, k)
                u, f = seedgrid === nothing ? wormholeseed(at, x) : seedgrid(gi, p, x); gp = gradpsip(x)
                wh[p] = u + (seedextra === nothing ? 0.0 : seedextra(x)); wh[N+p] = f
                sh[p] = min(psip(x), 1e30); sh[N+p] = min(abar2(x), 1e30); sh[2N+p] = rho(x)
                sh[3N+p] = cl(gp[1]); sh[4N+p] = cl(gp[2]); sh[5N+p] = cl(gp[3])
                extra === nothing || (sh[6N+p] = cl(extra(x)))
            end
        end
        (todevice(be, wh), todevice(be, sh))
    end
    omega = T(0.7)
    function tie()
        for (gi, si, count, idx, ev) in joins
            wh_join!(be, GROUP)(w[gi][1], w[si][1], w[gi][2], w[si][2], idx, ev, Int32(grids[gi].N), Int32(grids[si].N), Int32(grids[si].n); ndrange = count)
        end
        for i in length(grids):-1:2
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 4, p.box, w[g.parent][1], g.box, w[i][1], g.covertab, false)
        end
        for i in 2:length(grids)
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 2, g.box, w[i][1], p.box, w[g.parent][1], g.edgetab, true)
        end
    end
    function sweep(mu, move)
        for (gi, g) in enumerate(grids)
            wh_res!(be, GROUP)(w[gi][1], w[gi][2], g.mapbuf, Int32(g.n), omega, T(mu), hold; ndrange = g.N)
        end
        move || return
        # no step inside the mouths: those nodes are the joins' to set, and the other mouth's joins read them
        for (gi, count, list) in insides
            zero_nodes!(be, GROUP)(w[gi][1], list, Int32(grids[gi].N), Int32(2), Int32(2); ndrange = count)
        end
        for (gi, g) in enumerate(grids)
            relax_add!(be, GROUP)(w[gi][1], Int32(2 * g.N); ndrange = 2 * g.N)
        end
        tie()
    end
    function residual()
        s = 0.0; vol = 0.0
        for (gi, g) in enumerate(grids)
            n = g.n; N = g.N; r = tohost(w[gi][1]); wu = 0.0; wf = 0.0; xu = ZERO3; xf = ZERO3
            for k in 3:n-4, j in 3:n-4, i in 3:n-4
                x = node(g, i, j, k)
                (!within(x) || insideain(at, x) != 0 || covered(gs, gi, x)) && continue
                p = (k * n + j) * n + i + 1; q = cell(g, i, j, k); a = Float64(r[4N+p]); b = Float64(r[5N+p])
                s += q * (a * a + b * b); vol += q
                abs(a) > wu && (wu = abs(a); xu = x)
                abs(b) > wf && (wf = abs(b); xf = x)
            end
            debug && wu + wf > 0 && println(stderr, "[dbg]   level $(g.box.level): worst ψ residual $(sci(wu)) at ρ = $(fixed(minimum(m -> norm3(xu .- m.c), at.mouths), 3)), worst φ residual $(sci(wf)) at ρ = $(fixed(minimum(m -> norm3(xf .- m.c), at.mouths), 3))")
        end
        sqrt(s / max(vol, 1e-300))
    end
    tie(); sweep(0, false); wait!(gs)
    before = residual(); after = before; sweeps = 0; used = 0.0
    first = [tohost(w[gi][1])[1:2g.N] for (gi, g) in enumerate(grids)]
    chunk = 50
    for (mu, most) in ((0.9, maxsweeps), (0.5, maxsweeps ÷ 2), (0.0, 100))
        for (gi, g) in enumerate(grids)
            h = tohost(w[gi][1]); h[1:2g.N] .= first[gi]; h[2g.N+1:4g.N] .= 0; copyto!(w[gi][1], h)
        end
        best = before; last = before; settled = true; sweeps = 0; after = before; used = mu; hist = Float64[]
        while sweeps < most
            checkpoint(ct)
            for _ in 1:chunk
                sweep(mu, true)
            end
            sweep(mu, false); wait!(gs)
            sweeps += chunk; after = residual()
            debug && println(stderr, "[dbg] wormhole starting data (momentum $mu): residual $(sci(after, 2)) after $sweeps sweeps")
            if !isfinite(after) || after > 4 * best
                settled = false
                break
            end
            best = min(best, after)
            stalled = stallwindow == 1 ? after > stall * last :
                      length(hist) >= stallwindow && after > stall^stallwindow * hist[end-stallwindow+1]
            (after < 1e-3 * before || after < 2e-6 || (sweeps >= 6 * chunk && stalled)) && break
            last = after; push!(hist, after)
        end
        settled && after <= before && break
        after = NaN
    end
    hosts = [tohost(w[gi][1]) for gi in eachindex(grids)]
    [h[1:g.N] for (h, g) in zip(hosts, grids)], [h[g.N+1:2g.N] for (h, g) in zip(hosts, grids)], before, after, sweeps, used
end

const IX9 = (1, 2, 3, 2, 4, 5, 3, 5, 6)
"""
Ā_ij of holes and stars in a space with wormholes: the plain Ā plus, for each mouth, its image through that mouth,
Ω Jᵀ Ā(T x) J (Ω = a²/ρ², J = ∂T/∂x). An inversion is a conformal map, so each image is transverse and traceless in
these coordinates like Ā itself, and the sum agrees across each join up to the images' own images (smaller by
(a/distance between mouths)⁶).
"""
totalabarw(id::InitialData, at::Atlas, x) = withimages(y -> totalabar(id, y), at, x)

# ── in the solve ────────────────────────────────────────────────────────────────────────────
"How far from its centre a mouth's finest box reaches: past the joins' donors, and the throat's surroundings."
mouthbox(m::MouthCut) = max(1.2 * donorreach(m), 2.5 * m.a)
sidename(side) = side == 0 ? "A" : "B"

"A body whose centre has gone inside a mouth's sphere is, from then on, tracked where it comes out."
function cross!(s::Solved, b::Body, m, time)
    at = s.atlas; mc = at.mouths[m]; w = s.wormholes[mc.wormhole]
    J = jacobian(at, m, b.x)
    push3(v) = (J[1] * v[1] + J[2] * v[2] + J[3] * v[3], J[4] * v[1] + J[5] * v[2] + J[6] * v[3], J[7] * v[1] + J[8] * v[2] + J[9] * v[3])
    if b.kind == TEST
        # a covector goes the other way: u′ = J⁻ᵀ u, and J⁻¹ = Jᵀ/Ω² (J is Ω times a reflection)
        om = mc.a * mc.a / max(dot3(b.x .- mc.c, b.x .- mc.c), 1e-300)
        b.ul = push3(b.ul) .* (1 / (om * om))
    end
    # the map moves with the mouths: what was at rest by mouth m comes out moving at ∂_t T, v′ = J v + ∂_t T
    b.v = push3(b.v) .+ maprate(at, m, b.x); b.ez = unit3(push3(b.ez)); b.x = mapthrough(at, m, b.x)
    i = findfirst(o -> o === b, s.bodies)
    i === nothing || isempty(s.horizons) || (s.horizons[i] = nothing)
    b.crossings += 1
    if w.fate == -1 || w.pinched || w.horizonsaid[1] || w.horizonsaid[2]
        push!(s.events, "$(b.name) entered $(w.name)'s collapsing throat at mouth $(sidename(mc.side)) at film time $(filmtime(s, time)) s: it is caught inside and does not come out.")
    else
        push!(s.events, "$(b.name) went through $(w.name) (in at mouth $(sidename(mc.side)), out at mouth $(sidename(1 - mc.side))) at film time $(filmtime(s, time)) s.")
    end
end

const THROAT_VARS = (0, 1, 2, 3, 4, 5, 6, 17)
"""
The areal radius √(area/4π) of the coordinate sphere of radius rho about c, and the mean lapse on it (−1 where the
grids do not reach, NaN where the fields are no longer finite). The area element of a surface with unit coordinate
normal n is χ⁻¹ √(γ̃^ij n_i n_j) times the flat one.
"""
function sphereradius(f::Field, c, rho)
    NT = 12; NP = 24; area = 0.0; la = 0.0
    for i in 0:NT-1, j in 0:NP-1
        ct = -1 + (i + 0.5) * 2 / NT; st = sqrt(1 - ct * ct); ph = 2pi * (j + 0.5) / NP
        n = (st * cos(ph), st * sin(ph), ct)
        v = cubic(f, c .+ n .* rho, THROAT_VARS)
        v === nothing && return -1.0, -1.0                   # off the grids
        isfinite(v[1] + v[2] + v[5] + v[7] + v[8]) || return NaN, NaN
        xx, xy, xz, yy, yz, zz = v[2], v[3], v[4], v[5], v[6], v[7]
        ixx = yy * zz - yz * yz; ixy = xz * yz - xy * zz; ixz = xy * yz - xz * yy; iyy = xx * zz - xz * xz; iyz = xy * xz - xx * yz; izz = xx * yy - xy * xy
        det = xx * ixx + xy * ixy + xz * ixz
        q = (ixx * n[1]^2 + iyy * n[2]^2 + izz * n[3]^2 + 2 * (ixy * n[1] * n[2] + ixz * n[1] * n[3] + iyz * n[2] * n[3])) / max(det, 1e-12)
        dA = sqrt(max(q, 0.0)) / max(v[1], 1e-8)
        area += dA; la += v[8] * dA
    end
    rho * sqrt(area / (NT * NP)), la / max(area, 1e-300)
end

"""
The mean expansions of the outgoing and ingoing light rays leaving the coordinate sphere of radius rho about c at
right angles: θ± = ±(2/R) dR/dl − (K − K_ij s^i s^j), R the areal radius, l proper distance along the normal s. Both
negative: trapped (inside a black hole). Both positive: anti-trapped (inflating). NaN off the grids. Returns
(out, in, R).
"""
function sphereexpansion(f::Field, c, rho)
    NT = 10; NP = 20; kap = 0.0; dl = 0.0; w = 0.0
    for i in 0:NT-1, j in 0:NP-1
        ct = -1 + (i + 0.5) * 2 / NT; st = sqrt(1 - ct * ct); ph = 2pi * (j + 0.5) / NP
        n = (st * cos(ph), st * sin(ph), ct)
        q = slice(f, c .+ n .* rho)
        (q === nothing || !isfinite(q[1] + q[7])) && return NaN, NaN, NaN
        gu = inverse6(q)
        su = raise6(gu, n); nn = dot3(su, n); su = su .* (1 / sqrt(nn))        # unit normal, index up
        K = gu[1] * q[7] + gu[4] * q[10] + gu[6] * q[12] + 2 * (gu[2] * q[8] + gu[3] * q[9] + gu[5] * q[11])
        Kss = q[7] * su[1]^2 + q[10] * su[2]^2 + q[12] * su[3]^2 + 2 * (q[8] * su[1] * su[2] + q[9] * su[1] * su[3] + q[11] * su[2] * su[3])
        kap += K - Kss; dl += 1 / sqrt(nn); w += 1
    end
    e = 0.02 * rho; rp = sphereradius(f, c, rho + e)[1]; rm = sphereradius(f, c, rho - e)[1]; r0 = sphereradius(f, c, rho)[1]
    (rp > 0 && rm > 0 && r0 > 0) || return NaN, NaN, NaN
    grow = 2 * (rp - rm) / (2 * e * (dl / w)) / r0
    grow - kap / w, -grow - kap / w, r0
end

"""
A throat's radius: the smallest areal radius among the coordinate spheres about each mouth from the join sphere out to
1.4 a (the two sides of the throat), the lapse there, and where: the sphere's coordinate radius and the side (0: about
mouth A). Returns (radius, lapse, rho, side).
"""
function throatradius(s::Solved, f::Field, wormhole)
    NR = 9; at = s.atlas; r = zeros(2NR); al = zeros(2NR); best = 0
    a0 = at.mouths[2wormhole-1].a; rhoat(i) = a0 * (1 + 0.4 * (i % NR) / (NR - 1.0))
    for i in 0:2NR-1
        r[i+1], al[i+1] = sphereradius(f, at.mouths[2wormhole-1+i÷NR].c, rhoat(i))
        (isnan(r[i+1]) || r[i+1] < 0) && return r[i+1], r[i+1], 0.0, 0
        r[i+1] < r[best+1] && (best = i)
    end
    q = best % NR; side = best ÷ NR
    (q == 0 || q == NR - 1) && return r[best+1], al[best+1], rhoat(best), side
    # the parabola through the smallest and its neighbours
    a = r[best]; b = r[best+1]; c = r[best+2]; den = a - 2b + c; t = den > 1e-14 ? 0.5 * (a - c) / den : 0.0
    b - 0.25 * (a - c) * t, al[best+1] + 0.5 * t * (al[best+2] - al[best]), a0 * (1 + 0.4 * (q + t) / (NR - 1.0)), side
end

"Cut the join of each wormhole whose throat is trapped with a horizon round both mouths (see `Atlas`)."
function sever!(s::Solved, f::Field, time, q::SolveOptions)
    at = s.atlas; gs = f.gs; any = false
    for (wi, w) in enumerate(s.wormholes)
        (at.severed[wi] || q.nosever) && continue
        forced = q.severat !== nothing && time >= q.severat
        !forced && (!(w.fate == -1 || w.pinched) || !w.horizonsaid[1] || !w.horizonsaid[2]) && continue
        at.closing[wi] = true; any = true
    end
    any || return
    setatlas!(gs, at)
    sync!(gs, g -> g.u); wait!(gs)
    patchheld!(gs)
    if q.precollapse
        for (m, mc) in enumerate(at.mouths)
            at.closing[mc.wormhole] && precollapse!(gs, mc)
        end
    end
    for (wi, w) in enumerate(s.wormholes)
        at.closing[wi] || continue
        at.closing[wi] = false; at.severed[wi] = true; w.severedt = time
        push!(s.events, "$(w.name) closed at film time $(filmtime(s, time)) s: each mouth is a black hole from here on, and the two sides no longer meet.")
    end
    filter!(b -> !issevered(at, b.mouth), at.bulges)
    setatlas!(gs, at)
    sync!(gs, g -> g.u); wait!(gs); stale!(f)
    nothing
end

"Bodies that end inside the black hole a closed wormhole's mouth has become."
function remnants!(s::Solved, time)
    at = s.atlas
    for b in s.bodies
        (!b.fellin && b.mergedinto == 0 && !(b.kind != HOLE && b.swallowed)) || continue
        for (m, mc) in enumerate(at.mouths)
            issevered(at, m) || continue
            w = s.wormholes[mc.wormhole]; hz = w.hz[mc.side+1]; rh = hz === nothing ? 1.2 * mc.a : hz.meanradius
            norm3(b.x .- mc.c) > 0.8 * rh && continue
            b.fellin = true; b.fellat = time; b.kind == TEST && (b.swallowed = true)
            push!(s.events, "$(b.name) fell into the black hole left at mouth $(sidename(mc.side)) of $(w.name) at film time $(filmtime(s, time)) s.")
        end
    end
end

"""
A throat's lifetime: the first sampled time (solver time) at which its radius is more than `band`·b from the radius b it
was given, or no longer measured (a closed throat samples r < 0); `Inf` while it has stayed inside.
"""
function throatlifetime(s::Solved, wi; band = 0.1)
    b = s.wormholes[wi].b
    for x in s.throats[wi]
        (x.radius < 0 || abs(x.radius / b - 1) > band) && return x.t
    end
    Inf
end

"Measure every open wormhole's throat, and say what has become of it. False when the fields at a throat are no longer finite."
function measurethroats!(s::Solved, f::Field, time, tick; debug = false)
    at = s.atlas; gs = f.gs
    for (wi, w) in enumerate(s.wormholes)
        at.severed[wi] && continue
        r, al, rhomin, sidemin = throatradius(s, f, wi)
        isnan(r) && return false
        eo = NaN; ei = NaN
        if r > 0 && tick % 4 == 1
            eo, ei, _ = sphereexpansion(f, at.mouths[2wi-1+sidemin].c, rhomin)
            sidemin == 1 && ((eo, ei) = (ei, eo))
        end
        push!(s.throats[wi], ThroatSample(time, r, al, at.mouths[2wi-1].c, at.mouths[2wi].c, eo, ei))
        if !isnan(eo) && abs(r / w.b - 1) > 0.03
            # three samples running, so that a passing disturbance is not called a fate
            w.trappedrun = eo < -0.02 / w.b && ei < -0.02 / w.b ? w.trappedrun + 1 : 0
            w.inflatingrun = eo > 0.02 / w.b && ei > 0.02 / w.b ? w.inflatingrun + 1 : 0
            if w.trappedrun == 3 && w.fate == 0
                w.fate = -1; w.closedt < 0 && (w.closedt = time)
                push!(s.events, "$(w.name)'s throat became trapped at film time $(filmtime(s, time)) s (radius $(upto(r, 3))): it is collapsing into a black hole, and nothing that enters from here on comes out.")
            end
            if w.inflatingrun == 3 && w.fate == 0
                w.fate = 1
                push!(s.events, "$(w.name)'s throat began to inflate at film time $(filmtime(s, time)) s (radius $(upto(r, 3))).")
            end
        end
        debug && tick % 32 == 0 && println(stderr, "[dbg] T=$(fixed(time, 2)) $(w.name): throat radius $(fixed(r, 3)), lapse $(fixed(al, 3)), expansions $(eo) / $(ei)")
        r < 0 && continue
        when = "film time $(filmtime(s, time)) s"
        if !w.halfsaid && r < 0.5 * w.b
            w.halfsaid = true; push!(s.events, "$(w.name)'s throat has narrowed to half its starting radius by $when.")
        end
        if !w.doublesaid && r > 2 * w.b
            w.doublesaid = true; push!(s.events, "$(w.name)'s throat has grown to twice its starting radius by $when.")
        end
        if !w.pinched && (r < 0.05 * w.b || al < 0.05)
            w.pinched = true; w.closedt < 0 && (w.closedt = time)
            push!(s.events, "$(w.name) pinched off at $when (throat radius $(upto(r, 3)), lapse there $(upto(al, 3))).")
        end
        # horizons around the mouths, once the throat has left its starting radius
        (tick % 8 != 0 || (abs(r / w.b - 1) < 0.1 && al > 0.6)) && continue
        for side in 0:1
            mc = at.mouths[2wi-1+side]; sp = finestor0(f, mc.c).box.h; sample = x -> slice(f, x); prepare = xs -> fetchslice!(f, xs)
            h = nothing; last = w.hz[side+1]
            last !== nothing && (h = findhorizon(sample, mc.c, last.meanradius, mc.ez, sp; tolerance = 1e-5, start = last, maxiterations = 200, prepare))
            for guess in (1.5, 1.15, 2.2)
                h === nothing && (h = findhorizon(sample, mc.c, guess * mc.a, mc.ez, sp; tolerance = 1e-5, maxiterations = 300, prepare))
            end
            # a throat at rest is itself a surface of zero expansion: a horizon is one that has left it (larger, and further out)
            h !== nothing && debug && println(stderr, "[dbg] T=$(fixed(time, 2)) mouth $(sidename(side)): zero-expansion surface at ρ = $(fixed(h.meanradius, 3)) (smallest sphere at $(fixed(rhomin, 3))), areal radius $(fixed(sqrt(h.area / (4pi)), 3)) (throat $(fixed(r, 3)))")
            h !== nothing && !(sqrt(h.area / (4pi)) > 1.03 * r && h.meanradius > (side == sidemin ? rhomin : mc.a) + 2 * sp) && (h = nothing)
            w.hz[side+1] = h
            (h === nothing || w.horizonsaid[side+1]) && continue
            w.horizonsaid[side+1] = true; w.closedt < 0 && (w.closedt = time)
            push!(s.events, "A horizon formed around mouth $(sidename(side)) of $(w.name) at $when (mass ≈ $(upto(h.mass, 3))): nothing crosses it from this side any more.")
        end
    end
    true
end

"""
Before a batch of steps: black holes near a mouth have the joins go linear around their centres and the centres'
images, and the cut bends round them (the ball about each is evolved whole in the chart its centre is in). The joins
are made again when the bends change.
"""
function cutupkeep!(s::Solved, f::Field, q::SolveOptions)
    at = s.atlas; gs = f.gs; bs = s.bodies
    softs = Tuple{V3,Float64}[]
    for b in bs, (m, mc) in enumerate(at.mouths)
        unmergedhole(b) || continue
        rho = norm3(b.x .- mc.c)
        (rho > 2.5 * mc.a || rho < 0.2 * mc.a || (q.cutaidsoff & 1) != 0 || issevered(at, m)) && continue
        hf = finestor0(f, b.x).box.h; rs = max(0.35 * b.m, 3 * hf)
        push!(softs, (b.x, rs)); push!(softs, (mapthrough(at, m, b.x), max(rs * mc.a * mc.a / (rho * rho), 3 * hf)))
    end
    setsoftpoints!(gs, softs)
    want = Bulge[]
    for b in bs, (m, mc) in enumerate(at.mouths)
        unmergedhole(b) || continue
        rho = norm3(b.x .- mc.c)
        rb = min(max(1.25 * b.m, 2 * mc.depth), 0.75 * mc.a - mc.depth)
        (rho < mc.a || rho > mc.a + rb + 2 * mc.depth || (q.cutaidsoff & 2) != 0 || issevered(at, m)) && continue
        push!(want, Bulge(m, b.x, rb))
    end
    have = at.bulges; same = length(have) == length(want)
    for i in eachindex(want)
        same || break
        same = have[i].mouth == want[i].mouth && norm3(have[i].x .- want[i].x) < 0.125 * at.mouths[want[i].mouth].depth
    end
    if !same
        t0 = time_ns(); empty!(have); append!(have, want); setatlas!(gs, at); s.rejoins += 1
        s.phases[8] += (time_ns() - t0) / 1e9
    end
    nothing
end

"""
A hole near a mouth also has boxes where it is seen through the wormhole (inside the other mouth's sphere): the join
fills those from the hole's own boxes, so that when the hole's centre crosses, and that side becomes the one evolved,
it is handed over as finely resolved as it was.
"""
function imagecentres(s::Solved, q::SolveOptions, qh)
    out = Centre[]; at = s.atlas
    ((q.cutaidsoff & 4) != 0 || at === nothing) && return out
    for b in s.bodies, (i, m) in enumerate(at.mouths)
        unmergedhole(b) || continue
        o = at.mouths[othermouth(i)]; d = b.x .- m.c; rho = norm3(d)
        issevered(at, i) && continue
        (rho < 0.5 * m.a || rho > m.a + 6 * b.m + 2.5 * m.a / 4) && continue
        push!(out, Centre(o.c .+ toworld(o, tolocal(m, d) .* (-m.a * m.a / (rho * rho))), b.m / qh, 3 * b.m))
    end
    out
end
