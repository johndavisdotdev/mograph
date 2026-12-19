# The momentum constraint ∂_jĀ^ij = 8πS̃^i for moving matter, on the solver's own grids (the box solve of
# InitialData is one uniform box, too coarse near a wormhole's mouth). Ā = Ā_BY + LW with the vector potential W of the
# matter, by the split the box solve uses: ∇²V^i = 8πS̃^i, ∇²U = ∂_iV^i, W = V − ¼∇U. W is solved on the outer chart as
# flat space, wormhole balls included: in a space with wormholes each source is restricted to its own side of every
# mouth (ρ ≥ a) and Ā_W enters with one image per mouth (`withimages`), as the holes' Bowen–York terms do. That is
# consistent across a join: under the inversion a vector potential does not carry over (a pushed-forward W gives
# Ω⁻²JᵀLW′J where Ā needs ΩJᵀĀ′J), but the curvature does.

"""
`f(x)` (a symmetric tensor, xx xy xz yy yz zz) plus its image through every mouth, Ω Jᵀ f(T x) J (Ω = a²/ρ², J = ∂T/∂x).
Mouths are skipped where x is a held node (deeper than the filled band: never read). For one wormhole the result is
exactly what the join asks of a tensor (Ω(Tx) = 1/Ω(x), J(Tx) J(x) = 1).
"""
function withimages(f, at::Atlas, x)
    A = collect(f(x))
    for (m, mc) in enumerate(at.mouths)
        rho = norm3(x .- mc.c)
        rho < mc.ain - mc.depth && continue
        Bm = f(mapthrough(at, m, x)); J = jacobian(at, m, x)
        om = mc.a * mc.a / (rho * rho)
        for i in 1:3, j in i:3
            s = 0.0
            for k in 1:3, l in 1:3
                s += J[3*(k-1)+i] * Bm[IX9[3*(k-1)+l]] * J[3*(l-1)+j]
            end
            A[IX9[3*(i-1)+j]] += om * s
        end
    end
    (A[1], A[2], A[3], A[4], A[5], A[6])
end

"Relax ∇²f = s for `nc` components per grid (w: values, steps, residuals; s: sources). Returns (before, after, sweeps)."
function relaxpoisson!(gs::GridSet{T}, w, s, nc, within; ct = nothing, maxsweeps = 4000) where T
    be = gs.backend; grids = gs.grids
    omega = T(0.7)
    function tie()
        for i in length(grids):-1:2
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 2nc, p.box, w[g.parent], g.box, w[i], g.covertab, false)
        end
        for i in 2:length(grids)
            g = grids[i]; p = grids[g.parent]
            runtransfer!(gs, 2nc, g.box, w[i], p.box, w[g.parent], g.edgetab, true)
        end
    end
    function sweep(mu, move)
        for (gi, g) in enumerate(grids)
            poisson_res!(be, GROUP)(w[gi], s[gi], g.mapbuf, Int32(g.n), Int32(nc), omega, T(mu); ndrange = g.N)
        end
        move || return
        for (gi, g) in enumerate(grids)
            relax_add!(be, GROUP)(w[gi], Int32(nc * g.N); ndrange = nc * g.N)
        end
        tie()
    end
    function residual()
        acc = 0.0; vol = 0.0
        for (gi, g) in enumerate(grids)
            n = g.n; N = g.N; r = tohost(w[gi])
            for k in 3:n-4, j in 3:n-4, i in 3:n-4
                x = node(g, i, j, k)
                (!within(x) || covered(gs, gi, x)) && continue
                p = (k * n + j) * n + i + 1; q = cell(g, i, j, k)
                acc += q * sum(Float64(r[(2nc+c)*N+p])^2 for c in 0:nc-1); vol += q
            end
        end
        sqrt(acc / max(vol, 1e-300))
    end
    tie(); sweep(0, false); wait!(gs)
    before = residual(); after = before; sweeps = 0
    first = [tohost(w[gi])[1:nc*g.N] for (gi, g) in enumerate(grids)]
    chunk = 50
    for (mu, most) in ((0.9, maxsweeps), (0.5, maxsweeps), (0.0, maxsweeps))
        for (gi, g) in enumerate(grids)
            h = tohost(w[gi]); h[1:nc*g.N] .= first[gi]; h[nc*g.N+1:end] .= 0; copyto!(w[gi], h)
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
            (after < 1e-4 * before || (sweeps >= 6 * chunk && after > 0.98 * last)) && break
            last = after
        end
        settled && after <= before && break
        after = NaN
    end
    before, after, sweeps
end

"""
The curvature LW of moving matter on every grid: `source(x)` is 8πS̃^i at x (with whatever power of ψ the caller's
scaling puts in it), `P` the total conformal momentum and `cm` where it is centred (for the far-field first guess and
the level-0 edges: V → −2P/r, U → −P·n). `within(x)`: where the residuals are measured. Returns (Ā per grid: 6
values per node, on the host), the residual of the V solve before and after, and its sweeps.
"""
function relaxmomentum(gs::GridSet{T}, source, P, cm, within; ct = nothing, maxsweeps = 4000) where T
    be = gs.backend; grids = gs.grids
    wv = []; sv = []; wu = []
    for g in grids
        n = g.n; N = g.N; h = zeros(T, 9N); s = zeros(T, 3N); hu = zeros(T, 3N)
        Threads.@threads for k in 0:n-1
            for j in 0:n-1, i in 0:n-1
                p = (k * n + j) * n + i + 1; x = node(g, i, j, k)
                d = x .- cm; r = max(norm3(d), 1.0)
                f = source(x)
                for a in 1:3
                    h[(a-1)*N+p] = -2 * P[a] / r; s[(a-1)*N+p] = f[a]
                end
                hu[p] = -dot3(P, d) / r
            end
        end
        push!(wv, todevice(be, h)); push!(sv, todevice(be, s)); push!(wu, todevice(be, hu))
    end
    before, after, sweeps = relaxpoisson!(gs, wv, sv, 3, within; ct, maxsweeps)
    su = [todevice(be, zeros(T, g.N)) for g in grids]
    for (gi, g) in enumerate(grids)
        divergence!(be, GROUP)(su[gi], wv[gi], g.mapbuf, Int32(g.n); ndrange = g.N)
    end
    relaxpoisson!(gs, wu, su, 1, within; ct, maxsweeps)
    # W and then Ā on every grid; a box's three edge layers, where the stencils of ∇U and of LW would leave the box, are
    # filled from its parent, as the evolution fills them (without that a box's Ā is wrong within five nodes of its faces)
    Ws = [todevice(be, zeros(T, 3g.N)) for g in grids]; As = [todevice(be, zeros(T, 6g.N)) for g in grids]
    for (gi, g) in enumerate(grids)
        potential!(be, GROUP)(Ws[gi], wv[gi], wu[gi], g.mapbuf, Int32(g.n); ndrange = g.N)
    end
    for i in 2:length(grids)
        g = grids[i]; p = grids[g.parent]
        runtransfer!(gs, 3, g.box, Ws[i], p.box, Ws[g.parent], g.edgetab, true)
    end
    for (gi, g) in enumerate(grids)
        conformalkilling!(be, GROUP)(As[gi], Ws[gi], g.mapbuf, Int32(g.n); ndrange = g.N)
    end
    for i in 2:length(grids)
        g = grids[i]; p = grids[g.parent]
        runtransfer!(gs, 6, g.box, As[i], p.box, As[g.parent], g.edgetab, true)
    end
    wait!(gs)
    [tohost(A) for A in As], before, after, sweeps
end

"""
A function x → `nc` values, read from per-grid host arrays (nc values per node, variable-major) by trilinear
interpolation on the finest grid holding x four nodes in; zeros outside every grid. `atnodes`: where x is a node of a
grid (edge layers included), the finest such grid's value there, as it is: for filling a state node by node with
something that will be differenced (trilinear values from a parent spoil the derivatives near a box's faces).
"""
function gridsampler(gs::GridSet, arrays, nc; atnodes = false)
    function (x)
        for gi in length(gs.grids):-1:1
            g = gs.grids[gi]
            if atnodes && holds(g, x, 0)
                q = index(g, x); r = round.(Int, q)
                if all(abs.(q .- r) .< 1e-6)
                    n = g.n; N = g.N; a = arrays[gi]; p = (r[3] * n + r[2]) * n + r[1] + 1
                    return ntuple(c -> Float64(a[(c-1)*N+p]), nc)
                end
            end
            holds(g, x, 4) || continue
            q = index(g, x); n = g.n; N = g.N; a = arrays[gi]
            i0 = floor.(Int, q); t = q .- i0
            return ntuple(nc) do c
                v = 0.0
                for dz in 0:1, dy in 0:1, dx in 0:1
                    wgt = (dx == 0 ? 1 - t[1] : t[1]) * (dy == 0 ? 1 - t[2] : t[2]) * (dz == 0 ? 1 - t[3] : t[3])
                    v += wgt * Float64(a[(c-1)*N+((i0[3]+dz)*n+i0[2]+dy)*n+i0[1]+dx+1])
                end
                v
            end
        end
        ntuple(_ -> 0.0, nc)
    end
end

"""
The rms of the momentum constraint in its conformal form, ∂_jĀ^ij − `source(x)` (Ā = χ^(−3/2) Ã: the starting slice,
conformally flat, K = 0), by centred differences of the state, over the nodes of uniform grids `within(x)` picks
(each point on the finest grid that has the say there).
"""
function momentumnorm(gs::GridSet, within, source)
    acc = 0.0; count = 0
    for (gi, g) in enumerate(gs.grids)
        g.map === nothing || continue
        n = g.n; N = g.N; u = tohost(g.u); h = g.box.h
        Ab(p, q) = Float64(u[(7+q)*N+p]) * Float64(u[p])^-1.5
        for k in 3:n-4, j in 3:n-4, i in 3:n-4
            x = node(g, i, j, k)
            (!within(x) || covered(gs, gi, x)) && continue
            p = (k * n + j) * n + i + 1; st = (1, n, n * n); s = source(x)
            for a in 1:3
                d = sum((Ab(p + st[b], IX9[3*(a-1)+b]) - Ab(p - st[b], IX9[3*(a-1)+b])) / (2h) for b in 1:3) - s[a]
                acc += d * d
            end
            count += 1
        end
    end
    sqrt(acc / max(count, 1))
end
