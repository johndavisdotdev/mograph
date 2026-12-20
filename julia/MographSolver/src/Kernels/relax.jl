# Starting data on the grids. The Hamiltonian constraint for the regular part u of the conformal factor ψ = ψ_p + u
# (ψ_p: the punctures' part),
#   ∇²u + ⅛ Ā_ijĀ^ij ψ⁻⁷ + 2π ρ̃ ψ⁻³ = 0,
# relaxed as a damped wave in a made-up time whose step is each node's own (so every grid, and the stretched part of
# level 0, settles at its own pace): the step keeps a fraction mu of itself and gains omega × residual / diagonal
# (relax_res!), then u takes the step (relax_add!). mu = 0 is damped Jacobi. w holds u, the step and the residual;
# s holds ψ_p, Ā_ijĀ^ij and ρ̃. Edge nodes are not touched: level 0's keep the first guess, a box's are filled from
# its parent.

@inline function relax_node!(w, s, map, n::Int32, omega, mu, p::Int32)
    T = eltype(w); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds begin
        if isedge(ix, iy, iz, n)
            w[N+p] = zero(T); w[Int32(2)*N+p] = zero(T)
            return nothing
        end
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        c2 = (map[mi(n, 0, ix, 3)], map[mi(n, 1, iy, 3)], map[mi(n, 2, iz, 3)])
        lap = @s3(a, d2(w, p, st, iJ, c2, a, a))
        psi = max(s[p] + w[p], T(1e-6)); src = zero(T); dsrc = zero(T)
        if psi < T(1e5)
            i3 = 1 / (psi * psi * psi); a7 = s[N+p] * i3 * i3 / psi / 8; r3 = 2 * T(π) * s[Int32(2)*N+p] * i3
            src = a7 + r3; dsrc = (7 * a7 + 3 * r3) / psi          # −d(src)/du
        end
        R = lap + src
        diag = T(2.5) * @s3(a, iJ[a] * iJ[a]) + dsrc
        w[Int32(2)*N+p] = R
        w[N+p] = mu * w[N+p] + omega * R / diag
    end
    nothing
end
@kernel function relax_res!(w, @Const(s), @Const(map), n, omega, mu)
    relax_node!(w, s, map, n, omega, mu, @index(Global, Linear) % Int32)
end
"u takes its step: the first `count` values of w gain the `count` after them shifted by `shift`."
@kernel function relax_add!(w, shift)
    i = @index(Global, Linear) % Int32
    @inbounds w[i] += w[shift+i]
end

# Starting data with wormholes: the conformal factor ψ = ψ_p + u and the phantom field φ together (K_ij from the holes
# only, Π = 0):   ∇²u = π|∂φ|²ψ − ⅛ Ā² ψ⁻⁷ − 2π ρ̃ ψ⁻³,   ∇·(ψ²∇φ) = 0  (∇²φ = −2 ∂ψ·∂φ/ψ),
# relaxed as above. w holds u, φ, their steps, their residuals; s holds ψ_p, Ā_ijĀ^ij, ρ̃, ∂_iψ_p.
@inline function wh_node!(w, s, map, n::Int32, omega, mu, hold::Int32, p::Int32)
    T = eltype(w); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds begin
        if isedge(ix, iy, iz, n)
            for v in Int32(2):Int32(5)
                w[v*N+p] = zero(T)
            end
            return nothing
        end
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        c2 = (map[mi(n, 0, ix, 3)], map[mi(n, 1, iy, 3)], map[mi(n, 2, iz, 3)])
        pf = N + p
        lapU = @s3(a, d2(w, p, st, iJ, c2, a, a)); lapF = @s3(a, d2(w, pf, st, iJ, c2, a, a))
        psi = max(s[p] + w[p], T(1e-6))
        df = @t3(a, d1(w, pf, st, iJ, a)); dp = @t3(a, s[(Int32(2)+a)*N+p] + d1(w, p, st, iJ, a))
        g2 = @s3(a, df[a] * df[a]); gpf = @s3(a, dp[a] * df[a])
        # (s[6N+p]: other matter that enters as the field's gradient does, π e ψ: the winding pair, Π̃² + |∂φ|²)
        ge = g2 + s[Int32(6)*N+p]
        src = -T(π) * ge * psi; dsrc = T(π) * ge
        if psi < T(1e5)
            i3 = 1 / (psi * psi * psi); a7 = s[N+p] * i3 * i3 / psi / 8; r3 = 2 * T(π) * s[Int32(2)*N+p] * i3
            src += a7 + r3; dsrc += (7 * a7 + 3 * r3) / psi
        end
        d0 = T(2.5) * @s3(a, iJ[a] * iJ[a])
        # hold ≠ 0: φ stays as seeded (a drainhole's field is the static one, ∇·(Nψ²∇φ) = 0 with its lapse, not this)
        Ru = lapU + src; Rf = psi < T(1e5) && hold == 0 ? lapF + 2 * gpf / psi : zero(T)
        w[Int32(4)*N+p] = Ru; w[Int32(5)*N+p] = Rf
        w[Int32(2)*N+p] = mu * w[Int32(2)*N+p] + omega * Ru / (d0 + dsrc)
        w[Int32(3)*N+p] = mu * w[Int32(3)*N+p] + omega * Rf / d0
    end
    nothing
end
@kernel function wh_res!(w, @Const(s), @Const(map), n, omega, mu, hold)
    wh_node!(w, s, map, n, omega, mu, hold, @index(Global, Linear) % Int32)
end

# The momentum constraint's vector potential, as scalar Poisson problems ∇²f = s for `nc` components at once (the
# V/U split: ∇²V^i = 8πS̃^i, ∇²U = ∂_iV^i, W = V − ¼∇U). w holds the nc values, their steps and their residuals; s the
# sources. Relaxed as the Hamiltonian constraint is.
@inline function poisson_node!(w, s, map, n::Int32, nc::Int32, omega, mu, p::Int32)
    T = eltype(w); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds begin
        if isedge(ix, iy, iz, n)
            for c in Int32(0):nc-Int32(1)
                w[(nc+c)*N+p] = zero(T); w[(Int32(2)*nc+c)*N+p] = zero(T)
            end
            return nothing
        end
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        c2 = (map[mi(n, 0, ix, 3)], map[mi(n, 1, iy, 3)], map[mi(n, 2, iz, 3)])
        d0 = T(2.5) * @s3(a, iJ[a] * iJ[a])
        for c in Int32(0):nc-Int32(1)
            q = c * N + p
            R = @s3(a, d2(w, q, st, iJ, c2, a, a)) - s[q]
            w[(Int32(2)*nc+c)*N+p] = R
            w[(nc+c)*N+p] = mu * w[(nc+c)*N+p] + omega * R / d0
        end
    end
    nothing
end
@kernel function poisson_res!(w, @Const(s), @Const(map), n, nc, omega, mu)
    poisson_node!(w, s, map, n, nc, omega, mu, @index(Global, Linear) % Int32)
end
"∂_iV^i of the three components at the start of `w` (zero at the edges)."
@kernel function divergence!(out, @Const(w), @Const(map), n)
    p = @index(Global, Linear) % Int32
    T = eltype(out); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds if isedge(ix, iy, iz, n)
        out[p] = zero(T)
    else
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        out[p] = @s3(a, d1(w, (a - 1) * N + p, st, iJ, a))
    end
end
"W = V − ¼∇U (V: the three components at the start of `wv`; U: the first values of `wu`)."
@kernel function potential!(W, @Const(wv), @Const(wu), @Const(map), n)
    p = @index(Global, Linear) % Int32
    T = eltype(W); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds if isedge(ix, iy, iz, n)
        @each3 a W[(a-1)*N+p] = wv[(a-1)*N+p]
    else
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        @each3 a W[(a-1)*N+p] = wv[(a-1)*N+p] - d1(wu, p, st, iJ, a) / 4
    end
end
"Ā^ij = ∂_iW_j + ∂_jW_i − ⅔ δ_ij ∂_kW^k (xx xy xz yy yz zz; zero at the edges)."
@kernel function conformalkilling!(A, @Const(W), @Const(map), n)
    p = @index(Global, Linear) % Int32
    T = eltype(A); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds if isedge(ix, iy, iz, n)
        @each6 q A[(q-1)*N+p] = zero(T)
    else
        st = (Int32(1), n, n * n)
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        dw = @t3(b, @t3(a, d1(W, (a - 1) * N + p, st, iJ, b)))       # dw[b][a] = ∂_b W^a
        dv = dw[1][1] + dw[2][2] + dw[3][3]
        @each6 q A[(q-1)*N+p] = dw[PA[q]][PB[q]] + dw[PB[q]][PA[q]] - (PA[q] == PB[q] ? 2 * dv / 3 : zero(T))
    end
end
