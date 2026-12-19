# From the constraint solve to the grids: the starting state of every grid, and the relaxation that removes what
# sampling the box solve onto grids of other spacings leaves behind.

"""
The starting state of grid g: ψ = ψ_p + u (u from the box solve, or `urelaxed`: one value per node), γ̃ = δ, K = 0,
Ã_ij = ψ⁻⁶ Ā_ij, the lapse collapsed to ψ⁻², no shift, and the fluid in balance with the constraints. `collapse[tag]`
is set for a star too compact to hold itself up.

With wormholes (`at`): Ā has its images through the mouths, `phi` is the phantom field per node, and the lapse starts
as (ψ₀/ψ)², ψ₀ = 1 + `u0` the same space without the bodies: 1 for the wormholes alone (static), collapsed at punctures.
"""
function fillstart!(gs::GridSet{T}, g::Grid, id::InitialData, rhoatm, collapse::Vector{Bool}, urelaxed = nothing; at = nothing, phi = nothing, u0 = nothing, abar = nothing, pair = nothing, pulsepi = nothing, tilt = nothing, moving = false, tori = Torus[], trumpet = nothing) where T
    n = g.n; N = g.N; nv = gs.nv; u = zeros(T, nv * N); hydro = gs.hydro
    Threads.@threads for k in 0:n-1
        for j in 0:n-1, i in 0:n-1
            p = (k * n + j) * n + i + 1; x = node(g, i, j, k)
            psi = psi0(id, x) + (urelaxed === nothing ? sampleu(id, x) : Float64(urelaxed[p]))
            A = abar !== nothing ? abar(x) : at === nothing ? totalabar(id, x) : totalabarw(id, at, x)
            p4 = psi^4; p6 = p4 * psi * psi
            u[p] = 1 / p4
            for q in 1:6
                u[q*N+p] = q in (1, 4, 6) ? 1 : 0; u[(7+q)*N+p] = A[q] / p6
            end
            u[17N+p] = at === nothing ? 1 / (psi * psi) : u0 === nothing ? 1.0 : min(((1 + Float64(u0[p])) / psi)^2, 1.0)
            nv > 30 && phi !== nothing && (u[30N+p] = phi[p])
            sgt = 1.0
            if trumpet !== nothing
                # a lone moving hole on its boosted trumpet (Trumpet.jl): every field and the gauge, from the closed form
                M, vh, ch = trumpet; d = x .- ch
                norm3(d) < 1e-6 * M && (d = (1e-6 * M, 0.0, 0.0))
                tb = trumpetbssn(M, vh, d); sgt = tb.chi^-1.5
                u[p] = tb.chi; u[7N+p] = tb.trK; u[17N+p] = tb.alpha
                for q in 1:6; u[q*N+p] = tb.gt[q]; u[(7+q)*N+p] = tb.At[q]; end
                for i in 1:3; u[(13+i)*N+p] = tb.Gt[i]; u[(17+i)*N+p] = tb.beta[i]; end
            end
            if tilt !== nothing && at !== nothing
                # a time offset: where the slice turns, the tilted slice of the static data (Offset.jl)
                for o in tilt
                    seed(y) = wormholeseed(at, y); s0 = seed(x)
                    ps(y) = psi + (seed(y)[1] - s0[1])
                    hh = 1e-3; dphi = ntuple(a -> (dx = ntuple(i -> i == a ? hh : 0.0, 3); (seed(x .+ dx)[2] - seed(x .- dx)[2]) / 2hh), 3)
                    r = tiltedslice(o, x, ps, A ./ (psi * psi), dphi)
                    r === nothing && continue
                    chi, gt, trK, At, Gt, Pi = r
                    u[p] = chi; u[7N+p] = trK
                    for q in 1:6; u[q*N+p] = gt[q]; u[(7+q)*N+p] = At[q]; end
                    for i in 1:3; u[(13+i)*N+p] = Gt[i]; end
                    nv > 31 && (u[31N+p] = Pi)
                    # and the gauge in which the tilted slice stands still (the one the evolution is held to)
                    al0, _, _, be0 = rampgauge(Float64, o.R, o.L, o.fB, x .- o.cB)
                    u[17N+p] *= al0
                    for i in 1:3; u[(17+i)*N+p] += be0[i]; end
                end
            end
            mw = moving && at !== nothing && nv > 31 ? movingwindow(at, x) : nothing
            if mw !== nothing
                # a moving mouth (Mouths.jl): the static throat on the tilted slice T = t − f, f = v·(x − c), which moves it at v;
                # in its window, in the gauge that carries the pattern with the cut (β = γ^ij∂_jf − u)
                m, P = mw; mc = at.mouths[m]
                seedm(y) = wormholeseed(at, y); s0m = seedm(x)
                psm(y) = psi + (seedm(y)[1] - s0m[1])
                hm = 1e-3; dphim = ntuple(a -> (dx = ntuple(i -> i == a ? hm : 0.0, 3); (seedm(x .+ dx)[2] - seedm(x .- dx)[2]) / 2hm), 3)
                r = tiltedslice(y -> movingf(at, m, y), x, psm, A ./ (psi * psi), dphim)
                if r !== nothing
                    chi, gt, trK, At, Gt, Pi, al, bu = r
                    mix(old, new) = (1 - P) * old + P * new
                    u[p] = mix(u[p], chi); u[7N+p] = mix(u[7N+p], trK)
                    for q in 1:6; u[q*N+p] = mix(u[q*N+p], gt[q]); u[(7+q)*N+p] = mix(u[(7+q)*N+p], At[q]); end
                    for i in 1:3; u[(13+i)*N+p] = mix(u[(13+i)*N+p], Gt[i]); end
                    u[31N+p] = mix(u[31N+p], Pi)
                    u[17N+p] *= 1 + P * (al - 1)
                    for i in 1:3; u[(17+i)*N+p] += P * (bu[i] - mc.v[i]); end
                end
            end
            if at !== nothing && nv > 31
                # turning mouths: their coordinates turn, carried by the shift (Mouths.jl `rotshift`)
                rs = rotshift(at, x)
                for i in 1:3; u[(17+i)*N+p] += rs[i]; end
            end
            if nv > 31 && pulsepi !== nothing
                # pulses (Pulses.jl): their φ is in `phi` already (held at φ_s + φ_p); Π = Π̃ψ⁻², the scaling their energy
                # and momentum were solved with
                u[31N+p] += pulsepi(x) / (psi * psi)
            end
            if nv >= 36 && pair !== nothing
                # the winding pair: φ as seeded, Π = Π̃ψ⁻² (the scaling its energy was solved with)
                q = pair(x); u[32N+p] = q[1]; u[33N+p] = q[2] / (psi * psi); u[34N+p] = q[3]; u[35N+p] = q[4] / (psi * psi)
            end
            hydro || continue
            # the fluid: energy density, momentum and pressure consistent with the constraints just solved
            rt, st = starrho(id, x, psi)
            E = rt / (p4 * p4); pr = 0.0; tag = -1; best = 0.0
            for s in id.stars
                w = starprofile(norm3(x .- s.x), s.radius, id.hb)
                w > best && (best = w; tag = s.tag)
                if w > 1e-6
                    e0 = 3 * s.mass / (4π * s.radius^3) / (psi0(id, s.x) + sampleu(id, s.x))^8
                    pw, col = tovpressure(norm3(x .- s.x), s.radius, s.mass, e0)
                    pr += w * pw
                    col && (collapse[s.tag+1] = true)
                end
            end
            sg = trumpet === nothing ? p6 : sgt; sl = st ./ p6; w2 = 1.0
            if E < rhoatm * 2
                rho0 = rhoatm; pr = 1e-3 * rhoatm * rhoatm; sl = ZERO3; E = rho0 + pr; tag = -1
            else
                s2 = dot3(sl, sl) / p4
                w2 = 0.5 * (1 + sqrt(1 + 4 * s2 / ((E + pr) * (E + pr))))
                pr = min(pr, 0.45 * E)
                rho0 = max((E + pr) / w2 - 2 * pr, 1e-3 * E)
            end
            D = sg * rho0 * sqrt(w2)
            for tr in tori
                # a hole's torus (Torus.jl): its fluid as the normal observers see it. A test fluid: it does not source
                # the constraints just solved (its mass is ~1e-3 of the hole's), so it is laid on the data as they are
                # (on a lone moving hole's trumpet, the torus stationary in its rest frame on that slice, exactly)
                fl = trumpet === nothing ? torusat(tr, x) : torusontrumpet(tr, x .- trumpet[3])
                (fl === nothing || fl[1] <= rhoatm) && continue
                if trumpet === nothing
                    rt0, pt, wt, Wt = fl
                    ul = wt .* (psi * psi)                          # u_i = ψ² ŵ
                else
                    rt0, pt, Wt, ul = fl
                end
                ht = 1 + tr.gamma / (tr.gamma - 1) * pt / rt0
                D = sg * rt0 * Wt; tag = tr.tag
                sl = ul .* (rt0 * ht * Wt)                          # S_i = ρhW u_i
                E = rt0 * ht * Wt * Wt - pt
                break
            end
            u[21N+p] = D
            u[22N+p] = sg * sl[1]; u[23N+p] = sg * sl[2]; u[24N+p] = sg * sl[3]
            u[25N+p] = sg * E - D
            for s in 0:3
                u[(26+s)*N+p] = s == tag ? D : 0
            end
        end
    end
    copyto!(g.u, u)
    g
end

"""
The regular part u of the starting conformal factor, solved on the grids themselves: the box solve's u (one uniform
box, blind to sources outside it) is the first guess; sampling it onto grids of other spacings leaves a constraint
error that this removes. A damped wave in a made-up time, each node with its own step (Jacobi sweeps with momentum),
the step passed between grids along with u. Returns u per grid (on the host), the residual's rms over the nodes `within`
picks before and after, and the sweeps taken. If a momentum does not settle, a smaller one is tried from the first
guess again (0 is plain smoothing, which cannot grow); `after` is NaN if none settles.
"""
function relaxstartingdata(gs::GridSet{T}, id::InitialData, within; ct = nothing, maxsweeps = 2000) where T
    be = gs.backend; grids = gs.grids
    w = map(grids) do g
        n = g.n; N = g.N; wh = zeros(T, 3N); sh = zeros(T, 3N)
        Threads.@threads for k in 0:n-1
            for j in 0:n-1, i in 0:n-1
                p = (k * n + j) * n + i + 1; x = node(g, i, j, k)
                wh[p] = sampleu(id, x)
                sh[p] = min(psi0(id, x), 1e30); sh[N+p] = min(abarsquared(id, x), 1e30); sh[2N+p] = starrho(id, x, 1.0)[1]
            end
        end
        (todevice(be, wh), todevice(be, sh))
    end
    omega = T(0.7)
    residual() = gridrms(gs, g -> (gi = findfirst(==(g), grids); view(tohost(w[gi][1]), 2g.N+1:3g.N)), within, x -> false; byvolume = true)
    function sweep(mu, move)
        for (gi, g) in enumerate(grids)
            relax_res!(be, GROUP)(w[gi][1], w[gi][2], g.mapbuf, Int32(g.n), omega, T(mu); ndrange = g.N)
        end
        move || return
        for (gi, g) in enumerate(grids)
            relax_add!(be, GROUP)(w[gi][1], Int32(g.N); ndrange = g.N)
        end
        for i in length(grids):-1:2
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 2, p.box, w[g.parent][1], g.box, w[i][1], g.covertab, false)
        end
        for i in 2:length(grids)
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 1, g.box, w[i][1], p.box, w[g.parent][1], g.edgetab, true)
        end
    end
    sweep(0, false); wait!(gs)
    before = residual(); after = before; sweeps = 0
    if before > 0
        first = [tohost(w[gi][1])[1:g.N] for (gi, g) in enumerate(grids)]          # the first guess, to start over from
        chunk = 50
        for (mu, most) in ((0.9, maxsweeps), (0.5, maxsweeps ÷ 4), (0.0, 50))
            for (gi, g) in enumerate(grids)
                h = tohost(w[gi][1]); h[1:g.N] .= first[gi]; h[g.N+1:2g.N] .= 0; copyto!(w[gi][1], h)
            end
            best = before; last = before; settled = true; sweeps = 0; after = before
            while sweeps < most
                checkpoint(ct)
                for _ in 1:chunk
                    sweep(mu, true)
                end
                sweep(mu, false); wait!(gs)
                sweeps += chunk; after = residual()
                if !isfinite(after) || after > 4 * best
                    settled = false
                    break
                end
                best = min(best, after)
                (after < 2e-2 * before || (sweeps >= 6 * chunk && after > 0.98 * last)) && break
                last = after
            end
            settled && after <= before && break
            after = NaN
        end
    end
    [tohost(w[gi][1])[1:g.N] for (gi, g) in enumerate(grids)], before, after, sweeps
end
