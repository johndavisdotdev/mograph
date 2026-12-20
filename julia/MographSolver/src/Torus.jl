# The solved accretion disk (stage 3): a Fishbone–Moncrief torus round a hole.
#
# The torus is the constant-ℓ (ℓ = u^t u_φ) equilibrium of a perfect fluid round a Schwarzschild hole of the hole's
# mass, in Boyer–Lindquist radius r (Fishbone & Moncrief 1976, a = 0): its enthalpy h is closed form, ln h = 0 at its
# inner edge rin on the equator and largest at rmax, where the fluid is Keplerian; the polytrope p = κρ^Γ gives the
# density, scaled so that its largest is rhomax. The solve's hole is a puncture in isotropic radius ρ, with
# r = ρ(1 + M/2ρ)²; a moving hole carries its torus boosted (the torus as it is in the hole's rest frame, its position
# and 4-velocity Lorentz-transformed to the solve's frame). A spinning hole's torus is the spinless one (a note says
# so). No magnetic fields: the torus orbits, and is torn by tides, but does not accrete.

"A torus as the scene asks for it round a hole: inner edge and pressure maximum (Boyer–Lindquist radii, in the hole's mass units times its mass) and largest rest-mass density."
struct TorusSpec
    rin::Float64; rmax::Float64; rhomax::Float64
end

"A torus set up round a hole: what `torusat` needs (its tag, which tracer carries its fluid, is set once the solve knows its stars)."
mutable struct Torus
    c::V3; ez::V3; v::V3; M::Float64
    ell::Float64; lnhin::Float64; hmax::Float64; rhomax::Float64; gamma::Float64
    rin::Float64; rmax::Float64; rout::Float64            # Boyer–Lindquist, on the equator
    rcusp::Float64                                        # the potential's cusp: inside it, h > 1 again (not torus)
    tag::Int
end

"FM's constant ℓ = u^t u_φ for a pressure maximum at Boyer–Lindquist radius r (Keplerian there): √M r^{3/2}/(r − 3M)."
fmell(M, r) = sqrt(M) * r^1.5 / (r - 3M)

"FM's ln h(r, θ) before its constant: ½ ln[(1 + √(1 + 4ℓ²Δ/(r⁴ sin²θ))) r²/Δ] − ½ √(1 + 4ℓ²Δ/(r⁴ sin²θ))."
function fmlnh0(M, ell, r, s2)
    D = r * r - 2M * r
    q = sqrt(1 + 4 * ell * ell * D / (r^4 * s2))
    0.5 * log((1 + q) * r * r / D) - 0.5 * q
end

"The fluid's proper speed round the axis as a static observer measures it, r sinθ u^φ: √((√(1 + 4ℓ²Δ/(r⁴ sin²θ)) − 1)/2)."
function fmspeed(M, ell, r, s2)
    D = r * r - 2M * r
    sqrt((sqrt(1 + 4 * ell * ell * D / (r^4 * s2)) - 1) / 2)
end

"Boyer–Lindquist (Schwarzschild areal) radius of isotropic radius ρ."
arealr(M, rho) = rho * (1 + M / (2rho))^2
"Isotropic radius of areal radius r ≥ 2M (the outer branch)."
isor(M, r) = (r - M + sqrt(max(r * r - 2M * r, 0.0))) / 2

"""
    fmtorus(hole::Body, spec::TorusSpec; gamma = 4/3, tag = 0) -> Torus

The torus round `hole` (its mass, centre, axis and velocity as it starts). Refuses an inner edge inside the marginally
bound orbit (4M), a pressure maximum not outside both it and the innermost stable orbit (6M), and an inner edge inside
the cusp of ℓ's potential (h falls outward from it: that torus overflows onto the hole rather than closing — round a
spinless hole the cusp is at 7.07M for a maximum at 12M, so the (6, 12) of tori round fast-spinning holes is refused).
"""
function fmtorus(hole, spec::TorusSpec; gamma = 4 / 3, tag = 0)
    M = hole.m; rin = spec.rin * M; rmax = spec.rmax * M
    rin >= 4M || error("$(hole.name)'s torus: its inner edge must be at least 4 (the marginally bound orbit, in the hole's mass)")
    rmax > max(rin, 6M) || error("$(hole.name)'s torus: its pressure maximum must lie outside its inner edge and outside 6 (the innermost stable orbit)")
    ell = fmell(M, rmax)
    lnhin = fmlnh0(M, ell, rin, 1.0)
    hmax = exp(fmlnh0(M, ell, rmax, 1.0) - lnhin)
    hmax > 1 || error("$(hole.name)'s torus: no fluid between its inner edge and its pressure maximum")
    all(r -> fmlnh0(M, ell, r, 1.0) > lnhin, range(rin, rmax, length = 401)[2:end]) ||
        error("$(hole.name)'s torus: its inner edge is inside the cusp of its potential, so it would overflow onto the hole; move the inner edge out (round a spinless hole with the maximum at 12, beyond 7.1)")
    # the outer edge on the equator: ln h back to 0 beyond rmax
    a = rmax; b = 2rmax
    while fmlnh0(M, ell, b, 1.0) - lnhin > 0
        b *= 2
        b > 1e4 * M && error("$(hole.name)'s torus is not bound: start its inner edge further in or its pressure maximum further out")
    end
    for _ in 1:80
        m = (a + b) / 2
        fmlnh0(M, ell, m, 1.0) - lnhin > 0 ? (a = m) : (b = m)
    end
    # the cusp: where ln h is least between the marginally bound orbit and the maximum (inside it ln h rises again,
    # a lobe round the hole that is no part of the torus)
    rs = range(4M, rmax, length = 2001); rcusp = rs[argmin([fmlnh0(M, ell, r, 1.0) for r in rs])]
    Torus(hole.x, hole.ez, hole.v, M, ell, lnhin, hmax, spec.rhomax, Float64(gamma), rin, rmax, (a + b) / 2, rcusp, tag)
end

"""
A torus's state at a sync: film-free solver time; its rest mass (∫D over the grids, the tracer's share); its
density-weighted radius and rms height in the hole's rest frame, both proper (coordinate lengths over √χ, so that the
puncture's gauge settling — which moves coordinate radii by several per cent in the first 50 M — does not read as the
torus changing shape); and rest mass that left (0: the torus is held well inside the grid, and no fluid leaves it).
"""
struct TorusStat
    t::Float64; mass::Float64; radius::Float64; height::Float64; outflow::Float64
    inflow::Float64          # the rest mass a unit of time carries in through the shell now (see `torusstats!`)
end

"""
The outer edge on the equator, in the hole's mass, of the Fishbone–Moncrief torus round a spinless hole with inner edge
`rin` and pressure maximum `rmax` (both in its mass); NaN when there is no fluid between them, Inf when it is unbound.
"""
function fmouter(rin, rmax)
    ell = fmell(1.0, rmax); lnhin = fmlnh0(1.0, ell, rin, 1.0)
    fmlnh0(1.0, ell, rmax, 1.0) > lnhin || return NaN
    a = rmax; b = 2rmax
    while fmlnh0(1.0, ell, b, 1.0) - lnhin > 0
        b *= 2
        b > 1e4 && return Inf
    end
    for _ in 1:80
        m = (a + b) / 2
        fmlnh0(1.0, ell, m, 1.0) - lnhin > 0 ? (a = m) : (b = m)
    end
    (a + b) / 2
end

"The pressure maximum (in the hole's mass) that puts the outer edge of a torus with inner edge `rin` at `rout`."
function fmrmaxfor(rin, rout)
    lo = max(rin, 6.0) * (1 + 1e-9); hi = rout
    for _ in 1:100
        m = (lo + hi) / 2; o = fmouter(rin, m)
        (isnan(o) || o < rout) ? (lo = m) : (hi = m)
    end
    (lo + hi) / 2
end

"""
The spacing a torus's boxes are asked for: 1/28 of its radial extent in the solve's coordinates (0.33 for the torus
from 8M to 17.2M round a hole of mass 1, about 6 cells across its rms height). Halving it changed nothing measurable in
120 M: what moved the torus then was its hole's resolution, not its own.
"""
torusspacing(t::Torus) = (isor(t.M, t.rout) - isor(t.M, t.rin)) / 28

"The torus's reach from the hole's centre in the solve's (isotropic) coordinates, as it starts: its outer edge, Lorentz-contracted along no axis (the larger)."
torusreach(t::Torus) = isor(t.M, t.rout)

"Where x is in the hole's rest frame (the lab's slice through the hole's centre, Lorentz-transformed): offset from the hole."
function restoffset(t::Torus, d)
    v2 = dot3(t.v, t.v)
    v2 < 1e-12 && return d
    g = 1 / sqrt(1 - v2); n = t.v .* (1 / sqrt(v2))
    d .+ n .* ((g - 1) * dot3(d, n))
end

"""
    torusat(t::Torus, x) -> nothing or (ρ, p, ŵ, W)

The torus's fluid at x on the starting slice: rest-mass density ρ and pressure p, and its 4-velocity as the solve's
normal observers see it — W their Lorentz factor and ŵ its spatial part, in an orthonormal frame (the covariant
components are ψ² ŵ in conformally flat data). Nothing outside the torus.
"""
function torusat(t::Torus, x)
    d = restoffset(t, x .- t.c)
    rho = norm3(d)
    rho < 1e-9 && return nothing
    r = arealr(t.M, rho)
    r <= t.rcusp && return nothing
    z = dot3(d, t.ez); cyl = d .- t.ez .* z; R = norm3(cyl)
    R < 1e-9 && return nothing
    s2 = (R / rho)^2
    lnh = fmlnh0(t.M, t.ell, r, s2) - t.lnhin
    lnh > 0 || return nothing
    h = exp(lnh); n = 1 / (t.gamma - 1)
    rh = t.rhomax * ((h - 1) / (t.hmax - 1))^n
    p = rh * (h - 1) * (t.gamma - 1) / t.gamma
    # round the axis, the static observer's frame (who is the normal observer of the hole's rest frame)
    sp = fmspeed(t.M, t.ell, r, s2)
    e = cross3(t.ez, cyl) .* (1 / R)
    w = e .* sp; W = sqrt(1 + sp * sp)
    v2 = dot3(t.v, t.v)
    if v2 >= 1e-12
        # boosted with the hole: u'^0 = W, u' = w in the rest frame
        g = 1 / sqrt(1 - v2); vn = t.v .* (1 / sqrt(v2)); vm = sqrt(v2)
        par = dot3(w, vn)
        W2 = g * (W + vm * par)
        w = w .+ vn .* ((g - 1) * par + g * vm * W)
        W = W2
    end
    (rh, p, w, W)
end

"""
Each torus's state now (appended to `s.torusstats`): its rest mass, ∫D of its tracer over every node no finer grid
covers, and its density-weighted cylindrical radius and rms height about its hole, in the hole's rest frame (the lab's
slice Lorentz-transformed by the hole's velocity now; the torus being stationary there, its shape is the same at every
rest-frame time the slice crosses).

Its gas that falls into the hole is deleted where the lapse is below `alphaexc`, so the mass is counted outside a shell
from 2M to 3M round the hole (weight w rising 0 → 1 across it) and what crosses the shell inward is its outflow: from
∂_t D + ∂_i F^i = 0, d/dt ∫w D = ∫F·∇w, F = D(αv − β − V) in a frame moving with the hole (V its velocity), and the
outflow is −∫F·∇w integrated in time between statistics (trapezoids). Gas leaving the grid's outer boundary is not
counted (the tori sit far inside it).
"""
function torusstats!(s, f, time)
    gs = f.gs; bs = s.bodies; nt = length(s.tori)
    m = zeros(nt); R = zeros(nt); Z = zeros(nt); F = zeros(nt)
    # Mouths: nodes inside a mouth's ball hold the far side's fluid (counted there), so they are skipped; a shell just
    # outside each ball (weight 0 at its edge, 1 a quarter radius out) measures the net flux into that mouth, and the
    # mass is split by the side of the mouth it is nearest (wormhole side A 0, B 1).
    mcs = s.atlas === nothing ? MouthCut[] : s.atlas.mouths; nm = length(mcs)
    FM = zeros(nt, nm); MS2 = zeros(nt, 2)
    lk = ReentrantLock()
    several = length(gs.grids) > 1
    for (gi, g) in enumerate(gs.grids)
        n = g.n
        tr = [hostvar(f, gi, 26 + t.tag) for (_, t) in s.tori]; chi = hostvar(f, gi, 0)
        al = hostvar(f, gi, 17); be = (hostvar(f, gi, 18), hostvar(f, gi, 19), hostvar(f, gi, 20))
        prim = tohost(g.prim); N = g.N
        Threads.@threads for k in 3:n-4
            lm = zeros(nt); lR = zeros(nt); lZ = zeros(nt); lF = zeros(nt); lFM = zeros(nt, nm); lMS = zeros(nt, 2)
            wm = zeros(nm); rm = zeros(nm)
            for j in 3:n-4, i in 3:n-4
                p = (k * n + j) * n + i + 1
                x = nothing; inball = false; wall = 1.0; side = 1
                for (ti, (bi, t)) in enumerate(s.tori)
                    q = Float64(tr[ti][p])
                    q > 0 || continue
                    if x === nothing
                        x = node(g, i, j, k)
                        several && covered(gs, gi, x) && break
                        near = Inf
                        for (mi, mc) in enumerate(mcs)
                            rm[mi] = norm3(x .- mc.c)
                            rm[mi] < mc.a && (inball = true)
                            wm[mi] = clamp((rm[mi] - mc.a) / (0.25 * mc.a), 0.0, 1.0); wall *= wm[mi]
                            rm[mi] < near && (near = rm[mi]; side = mc.side + 1)
                        end
                    end
                    inball && break
                    b = bs[bi]; dv = cell(g, i, j, k)
                    d = boostoffset(x .- b.x, b.v)
                    # the shell: weight 0 within 2M of the hole, 1 beyond 3M (in its rest frame)
                    rd = norm3(d); r1 = 2 * t.M; r2 = 3 * t.M
                    rd <= r1 && continue
                    ws = min((rd - r1) / (r2 - r1), 1.0)
                    if rd < r2
                        # in it: F·∇w, F = D(αv − β − V) the tracer's flux in a frame moving with the hole
                        ud = d ./ rd; vv = b.v; v2 = dot3(vv, vv)
                        gw = v2 < 1e-12 ? ud : ud .+ vv .* ((1 / sqrt(1 - v2) - 1) * dot3(ud, vv) / v2)
                        a = Float64(al[p])
                        Fv = ntuple(ax -> a * Float64(prim[ax*N+p]) - Float64(be[ax][p]) - vv[ax], 3)
                        lF[ti] -= q * dv * dot3(Fv, gw) / (r2 - r1) * wall
                    end
                    for (mi, mc) in enumerate(mcs)
                        rr = rm[mi]
                        (rr > mc.a && rr < 1.25 * mc.a) || continue
                        others = 1.0
                        for (mj, w2) in enumerate(wm)
                            mj == mi || (others *= w2)
                        end
                        a = Float64(al[p]); ud = (x .- mc.c) ./ rr
                        Fv = ntuple(ax -> a * Float64(prim[ax*N+p]) - Float64(be[ax][p]) - mc.v[ax], 3)
                        lFM[ti, mi] -= q * dv * dot3(Fv, ud) / (0.25 * mc.a) * ws * others
                    end
                    ws *= wall
                    nm > 0 && (lMS[ti, side] += q * dv * ws)
                    z = dot3(d, b.ez); c = d .- b.ez .* z; sc = 1 / sqrt(max(Float64(chi[p]), 1e-6))
                    w = q * dv * ws; lm[ti] += w; lR[ti] += w * norm3(c) * sc; lZ[ti] += w * (z * sc)^2
                end
            end
            lock(lk) do
                m .+= lm; R .+= lR; Z .+= lZ; F .+= lF; FM .+= lFM; MS2 .+= lMS
            end
        end
    end
    for ti in 1:nt
        M = max(m[ti], 1e-300)
        st = s.torusstats[ti]
        out = isempty(st) ? 0.0 : st[end].outflow + (st[end].inflow + F[ti]) / 2 * (time - st[end].t)
        push!(st, TorusStat(time, m[ti], R[ti] / M, sqrt(Z[ti] / M), out, F[ti]))
        nm == 0 && continue
        fa = sum(FM[ti, mi] for mi in 1:nm if mcs[mi].side == 0; init = 0.0)
        fb = sum(FM[ti, mi] for mi in 1:nm if mcs[mi].side == 1; init = 0.0)
        if length(s.torusaccount) < ti
            # the side the disk starts on: that of the mouth nearest its hole
            hb = bs[s.tori[ti][1]]
            from = mcs[argmin([norm3(hb.x .- mc.c) for mc in mcs])].side
            push!(s.torusaccount, TorusAccount(from, time, m[ti], 0.0, m[ti], 0.0, 0.0, 0.0, fa, fb))
        else
            acc = s.torusaccount[ti]; dt = time - acc.t
            acc.swallowedA += (acc.fa + fa) / 2 * dt; acc.swallowedB += (acc.fb + fb) / 2 * dt
            acc.fa = fa; acc.fb = fb; acc.t = time
        end
        acc = s.torusaccount[ti]
        acc.left = MS2[ti, acc.from+1]; acc.arrived = MS2[ti, 2-acc.from]; acc.hole = out
    end
end

"""
Where a disk carried through a wormhole went, in rest mass: `start`; now `arrived` (outside the mouths, nearer the far
side's), `left` (nearer the side it started on), swallowed by side A's and side B's mouths (the net flux into their
balls since the start: what goes in at A and comes out at B counts +m at A and −m at B), and into its `hole`.
"""
mutable struct TorusAccount
    from::Int; t::Float64
    start::Float64; arrived::Float64; left::Float64; swallowedA::Float64; swallowedB::Float64; hole::Float64
    fa::Float64; fb::Float64             # the net fluxes into the mouths at time t
end

"An offset d on the lab's slice, as it is in the rest frame of something moving at v (Lorentz contraction undone)."
function boostoffset(d, v)
    v2 = dot3(v, v)
    v2 < 1e-12 && return d
    g = 1 / sqrt(1 - v2); n = v .* (1 / sqrt(v2))
    d .+ n .* ((g - 1) * dot3(d, n))
end
