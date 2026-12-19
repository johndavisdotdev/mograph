# Perfect fluid. p = (Γ − 1) ρ ε. Valencia conserved variables (densitized): D = √γ ρW, S_i = √γ ρhW² v_i,
# τ = √γ (ρhW² − p) − D. Primitives (buffer prim): ρ, v^i (the velocity the normal observers measure), p, X_s.
# Matter terms (buffer mat): E = ρhW² − p, S_i = ρhW² v_i, S_ij = ρhW² v_i v_j + p γ_ij.

macro t9(v, ex); esc(Expr(:tuple, (:(let $v = $k; $ex end) for k in 1:9)...)); end
macro each9(v, ex); esc(Expr(:block, (:(let $v = $k; $ex end) for k in 1:9)..., :nothing)); end

@inline minmod(a, b) = a * b <= 0 ? zero(a) : (abs(a) < abs(b) ? a : b)

"A cold, thin atmosphere at node p."
@inline function atmosphere!(u, prim, mat, N::Int32, p::Int32, sg, rhoAtm, gamma)
    T = eltype(u)
    @inbounds begin
        rho = rhoAtm; pr = T(1e-3) * rho * rho
        u[off(N, p, HD)] = sg * rho; u[off(N, p, HT)] = sg * pr / (gamma - 1)
        @each3 i begin
            u[off(N, p, HS + i - 1)] = zero(T); prim[off(N, p, i)] = zero(T); mat[off(N, p, i)] = zero(T)
        end
        for s in Int32(0):Int32(3)
            u[off(N, p, HX + s)] = zero(T); prim[off(N, p, Int32(5) + s)] = zero(T)
        end
        prim[p] = rho; prim[off(N, p, 4)] = pr
        mat[p] = rho + pr / (gamma - 1)
        chi = u[off(N, p, CHI)]
        @each6 q begin
            mat[off(N, p, 3 + q)] = pr * u[off(N, p, GT + q - 1)] / chi
        end
    end
    nothing
end

"""
Conserved → primitive (Newton–Raphson on the pressure), with the atmosphere where there is (almost) no matter, inside
horizons and at the outermost grid's edge. Also writes the matter terms the BSSN equations need.

The atmosphere's density is ρ_atm min(χ^-k, 1000): with k = 0 the same everywhere; with k > 0 it rises toward holes (deep
in χ). A disk's thin surface needs a low floor (each reset deletes its gas), the fast thin gas falling past 4M of a hole
a higher one (at a floor of 1e-12 it blew up there at 78 M; at 1e-10, it held for 300 M).
"""
@inline function c2p_node!(u, prim, mat, n::Int32, gamma, rhoAtm, atmK, alphaExc, wMax, chiFloor, ::Val{F}, p::Int32) where F
    T = eltype(u); N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds begin
        chi = max(u[off(N, p, CHI)], chiFloor); alpha = u[off(N, p, ALP)]; sg = 1 / (chi * sqrt(chi))
        rhoAtm = atmK > 0 ? rhoAtm * min(exp(-atmK * log(chi)), T(1000)) : rhoAtm
        # the outermost grid's edge is atmosphere; a refinement box's edge holds what its parent has there
        if (isedge(ix, iy, iz, n) && (F & F_BOX) == 0) || alpha < alphaExc
            atmosphere!(u, prim, mat, N, p, sg, rhoAtm, gamma); return nothing
        end
        Dh = u[off(N, p, HD)] / sg; th = u[off(N, p, HT)] / sg
        Sh = @t3(i, u[off(N, p, HS + i - 1)] / sg)
        if !(Dh > 2 * rhoAtm) || !isfinite(Dh + th + Sh[1] + Sh[2] + Sh[3])
            atmosphere!(u, prim, mat, N, p, sg, rhoAtm, gamma); return nothing
        end
        gt = @t6(q, u[off(N, p, GT + q - 1)]); gtu = inv3(gt)
        # (≥ 0 exactly; in Float32 a nearly singular γ̃ can round it below, and √ of that is a DomainError on the GPU)
        S2 = max(chi * @s3(l, @s3(m, gtu[SYM[l][m]] * Sh[l] * Sh[m])), zero(T))
        Gm = gamma
        th = max(th, T(1e-12) * Dh)
        pr = max(max((Gm - 1) * th, sqrt(S2) - th - Dh + T(1e-7) * Dh), zero(T))
        W = one(T); rho = Dh; eps = zero(T); Q = zero(T); v2 = zero(T)
        ok = false; it = Int32(0)
        while it < Int32(40)
            Q = th + Dh + pr; v2 = min(S2 / (Q * Q), 1 - T(1e-6))
            W = 1 / sqrt(1 - v2); rho = Dh / W; eps = (Q - pr * W * W) / (Dh * W) - 1
            f = (Gm - 1) * rho * eps - pr
            h = 1 + eps + pr / rho; cs2 = clamp(Gm * pr / (rho * h), zero(T), one(T))
            np = max(pr - f / (v2 * cs2 - 1), zero(T))
            if abs(np - pr) <= T(1e-6) * max(np, T(1e-12))
                pr = np; ok = true
                break
            end
            pr = np; it += Int32(1)
        end
        Q = th + Dh + pr; v2 = min(S2 / (Q * Q), 1 - T(1e-6)); W = 1 / sqrt(1 - v2); rho = Dh / W
        eps = (Q - pr * W * W) / (Dh * W) - 1
        if !ok || !(eps > 0)
            eps = max(eps, T(1e-6)); pr = (Gm - 1) * rho * eps
        end
        # the velocity normal observers see, and a cap on the Lorentz factor
        vl = @t3(i, Sh[i] / Q)
        vu = @t3(i, chi * @s3(j, gtu[SYM[i][j]] * vl[j]))
        if W > wMax
            sc = sqrt((1 - 1 / (wMax * wMax)) / v2)
            vu = @t3(i, vu[i] * sc); vl = @t3(i, vl[i] * sc)
            v2 = 1 - 1 / (wMax * wMax); W = wMax
            rho = Dh / W
            hW2 = (rho + Gm / (Gm - 1) * pr) * W * W
            @each3 i begin
                u[off(N, p, HS + i - 1)] = sg * hW2 * vl[i]
            end
            u[off(N, p, HT)] = sg * (hW2 - pr) - u[off(N, p, HD)]
        end
        rhW2 = (rho * (1 + eps) + pr) * W * W
        prim[p] = rho; prim[off(N, p, 4)] = pr
        @each3 i begin
            prim[off(N, p, i)] = vu[i]; mat[off(N, p, i)] = rhW2 * vl[i]
        end
        for s in Int32(0):Int32(3)
            prim[off(N, p, Int32(5) + s)] = clamp(u[off(N, p, HX + s)] / u[off(N, p, HD)], zero(T), one(T))
        end
        mat[p] = rhW2 - pr
        @each6 q begin
            mat[off(N, p, 3 + q)] = rhW2 * vl[PA[q]] * vl[PB[q]] + pr * gt[q] / chi
        end
    end
    nothing
end
@kernel function hydro_c2p!(u, prim, mat, n, gamma, rhoAtm, atmK, alphaExc, wMax, chiFloor, mode)
    c2p_node!(u, prim, mat, n, gamma, rhoAtm, atmK, alphaExc, wMax, chiFloor, mode, @index(Global, Linear) % Int32)
end

"One side of a face: the conserved state, its flux along axis a, and the fastest right- and left-going speeds."
@inline function faceside(q, gl, gaa, alpha, ba, sg, Gm, a)
    T = typeof(alpha)
    rho = q[1]; pr = q[5]; vu = (q[2], q[3], q[4])
    vl = @t3(i, @s3(j, gl[SYM[i][j]] * vu[j]))
    v2 = min(vu[1] * vl[1] + vu[2] * vl[2] + vu[3] * vl[3], 1 - T(1e-6)); W = 1 / sqrt(1 - v2)
    eps = pr / ((Gm - 1) * rho); h = 1 + eps + pr / rho; cs2 = clamp(Gm * pr / (rho * h), zero(T), one(T))
    D = sg * rho * W; hW2 = rho * h * W * W
    Us = (D, sg * hW2 * vl[1], sg * hW2 * vl[2], sg * hW2 * vl[3], sg * (hW2 - pr) - D, D * q[6], D * q[7], D * q[8], D * q[9])
    vt = alpha * vu[a] - ba
    Fs = @t9(v, vt * Us[v] + (v == 1 + a ? sg * alpha * pr : zero(T)) + (v == 5 ? sg * alpha * pr * vu[a] : zero(T)))
    disc = sqrt(max(cs2 * (1 - v2) * (gaa * (1 - v2 * cs2) - vu[a] * vu[a] * (1 - cs2)), zero(T)))
    den = 1 - v2 * cs2
    Fs, Us, alpha / den * (vu[a] * (1 - cs2) + disc) - ba, alpha / den * (vu[a] * (1 - cs2) - disc) - ba
end

"HLLE flux through the face between nodes pl and pl + s along axis a (piecewise-linear, minmod)."
@inline function faceflux(u, prim, N::Int32, pl::Int32, s::Int32, a, gamma, rhoAtm, chiFloor)
    T = eltype(u); pr = pl + s
    @inbounds begin
        qL = @t9(v, let b = Int32(v - 1) * N
            a1 = prim[b+pl]; a2 = prim[b+pr]
            a1 + minmod(a1 - prim[b+pl-s], a2 - a1) / 2
        end)
        qR = @t9(v, let b = Int32(v - 1) * N
            a1 = prim[b+pl]; a2 = prim[b+pr]
            a2 - minmod(a2 - a1, prim[b+pr+s] - a2) / 2
        end)
        qL = (max(qL[1], rhoAtm), qL[2], qL[3], qL[4], max(qL[5], zero(T)), qL[6], qL[7], qL[8], qL[9])
        qR = (max(qR[1], rhoAtm), qR[2], qR[3], qR[4], max(qR[5], zero(T)), qR[6], qR[7], qR[8], qR[9])
        # the metric at the face
        chi = max((u[off(N, pl, CHI)] + u[off(N, pr, CHI)]) / 2, chiFloor)
        alpha = (u[off(N, pl, ALP)] + u[off(N, pr, ALP)]) / 2; ba = (u[off(N, pl, BET + a - 1)] + u[off(N, pr, BET + a - 1)]) / 2
        gt = @t6(q, (u[off(N, pl, GT + q - 1)] + u[off(N, pr, GT + q - 1)]) / 2)
        gl = @t6(q, gt[q] / chi); gtu = inv3(gt)
        sg = 1 / (chi * sqrt(chi)); gaa = chi * gtu[SYM[a][a]]
        FL, UL, lpL, lmL = faceside(qL, gl, gaa, alpha, ba, sg, gamma, a)
        FR, UR, lpR, lmR = faceside(qR, gl, gaa, alpha, ba, sg, gamma, a)
        ap = max(zero(T), max(lpL, lpR)); am = min(zero(T), min(lmL, lmR))
        id = 1 / max(ap - am, T(1e-12))
        @t9(v, (ap * FL[v] - am * FR[v] + ap * am * (UR[v] - UL[v])) * id)
    end
end

"The fluid's right-hand side: −∂_i F^i plus the gravitational sources, into variables 21…29 of r."
@inline function hydro_node!(r, u, prim, mat, map, n::Int32, gamma, rhoAtm, alphaExc, chiFloor, p::Int32)
    T = eltype(u); N = n * n * n
    ix, iy, iz = node(p, n); st = (Int32(1), n, n * n)
    @inbounds begin
        thin = 2 * rhoAtm
        if isedge(ix, iy, iz, n) || u[off(N, p, ALP)] < alphaExc ||
           (prim[p] <= thin && prim[p+1] <= thin && prim[p-1] <= thin && prim[p+n] <= thin && prim[p-n] <= thin && prim[p+n*n] <= thin && prim[p-n*n] <= thin)
            for v in Int32(0):Int32(8)
                r[off(N, p, HD + v)] = zero(T)
            end
            return nothing
        end
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        Fp = @t3(a, faceflux(u, prim, N, p, st[a], a, gamma, rhoAtm, chiFloor))
        Fm = @t3(a, faceflux(u, prim, N, p - st[a], st[a], a, gamma, rhoAtm, chiFloor))
        # sources: √γ (−E ∂_jα + S_k ∂_jβ^k + ½ α S^ik ∂_jγ_ik)  and  √γ (α S^ij K_ij − S^j ∂_jα)
        chi = max(u[off(N, p, CHI)], chiFloor); alpha = u[off(N, p, ALP)]; K = u[off(N, p, KK)]; sg = 1 / (chi * sqrt(chi))
        gt = @t6(q, u[off(N, p, GT + q - 1)]); At = @t6(q, u[off(N, p, AT + q - 1)]); gtu = inv3(gt)
        E = mat[p]; Sl = @t3(i, mat[off(N, p, i)]); Sll = @t6(q, mat[off(N, p, 3 + q)])
        gu = @t6(q, chi * gtu[q])
        Su = @t3(i, @s3(j, gu[SYM[i][j]] * Sl[j]))
        Suu = @t6(q, @s3(k, @s3(l, gu[SYM[PA[q]][k]] * gu[SYM[PB[q]][l]] * Sll[SYM[k][l]])))
        da = @t3(j, d1(u, off(N, p, ALP), st, iJ, j)); dchi = @t3(j, d1(u, off(N, p, CHI), st, iJ, j))
        mom = @t3(j, let
            s = -E * da[j] + @s3(k, Sl[k] * d1(u, off(N, p, BET + k - 1), st, iJ, j))
            t = @s6(q, WQ[q] * Suu[q] * (d1(u, off(N, p, GT + q - 1), st, iJ, j) - gt[q] * dchi[j] / chi) / chi)   # S^ik ∂_jγ_ik
            sg * (s + alpha * t / 2)
        end)
        SK = @s6(q, WQ[q] * Suu[q] * (At[q] + gt[q] * K / 3) / chi)
        Sda = @s3(j, Su[j] * da[j])
        @each9 v begin
            r[off(N, p, HD + v - 1)] = -@s3(a, (Fp[a][v] - Fm[a][v]) * iJ[a]) +
                                       (v == 2 ? mom[1] : v == 3 ? mom[2] : v == 4 ? mom[3] : v == 5 ? sg * (alpha * SK - Sda) : zero(T))
        end
    end
    nothing
end
@kernel function hydro_rhs!(r, @Const(u), @Const(prim), @Const(mat), @Const(map), n, gamma, rhoAtm, alphaExc, chiFloor)
    hydro_node!(r, u, prim, mat, map, n, gamma, rhoAtm, alphaExc, chiFloor, @index(Global, Linear) % Int32)
end

"""
The gas a renderer reads, 5 a node at the nodes `snapshot!` keeps: the disks' rest-mass density over `rs`, their
temperature p/ρ over `ts`, and the Eulerian velocity v^i. `mask`: which tracers are disks' (bit s: tracer s).
"""
@kernel function gassnapshot!(out, @Const(prim), n, stride, ns, mask, rs, ts)
    i = @index(Global, Linear) % Int32
    T = eltype(prim); N = n * n * n
    @inbounds begin
        a, b, c = node(i, ns)
        p = ((c * stride) * n + b * stride) * n + a * stride + Int32(1)
        rho = prim[p]; f = zero(T)
        for s in Int32(0):Int32(3)
            ((mask >> s) & Int32(1)) != Int32(0) && (f += prim[off(N, p, Int32(5) + s)])
        end
        o = Int32(5) * (i - Int32(1))
        out[o+1] = rho * f / rs
        out[o+2] = rho > T(1e-30) ? min(prim[off(N, p, Int32(4))] / rho / ts, T(60000)) : zero(T)
        @each3 k begin
            out[o+2+k] = prim[off(N, p, k)]
        end
    end
end

"""
Downsampled lapse, shift and physical spatial metric for storage: 10 values per node, every `stride` nodes, `ns` a side.
"""
@kernel function snapshot!(out, @Const(u), n, stride, ns)
    i = @index(Global, Linear) % Int32
    T = eltype(u); N = n * n * n
    @inbounds begin
        a, b, c = node(i, ns)
        p = ((c * stride) * n + b * stride) * n + a * stride + Int32(1)
        chi = max(u[off(N, p, CHI)], T(1e-4)); o = Int32(10) * (i - Int32(1))
        out[o+1] = u[off(N, p, ALP)]
        @each3 k begin
            out[o+1+k] = u[off(N, p, BET + k - 1)]
        end
        @each6 q begin
            out[o+4+q] = clamp(u[off(N, p, GT + q - 1)] / chi, T(-60000), T(60000))
        end
    end
end
