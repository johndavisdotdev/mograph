# Einstein's equations: the right-hand side of the 21 BSSN variables (and of the phantom field, with wormholes).
# Gauge: 1+log slicing ∂_t α = β^k∂_kα − 2α(K − K₀), Gamma-driver ∂_t β^i = β^k∂_kβ^i + ¾(Γ̃^i − Γ̃₀^i) − η(β^i − β₀^i);
# K₀, Γ̃₀, β₀ are zero but on a time offset's tilted slice (`rampgauge`), whose stationary gauge they are.
# The outermost grid's edge nodes are radiative (Sommerfeld); a refinement box's are left to its parent.

"The right-hand side at an edge node of the outermost grid: every field an outgoing wave f = f∞ + w(r − t)/r."
@inline function radiative!(r, u, map, n, N, p, I, st, iJ, ::Val{F}) where F
    T = eltype(u)
    @inbounds begin
        X = (map[mi(n, 0, I[1], 1)], map[mi(n, 1, I[2], 1)], map[mi(n, 2, I[3], 1)])
        rr = max(sqrt(X[1] * X[1] + X[2] * X[2] + X[3] * X[3]), T(1e-6))
        nvar = (F & F_WINDING) != 0 ? NBV + Int32(6) : (F & F_PHANTOM) != 0 ? NBV + Int32(2) : NBV
        vv = Int32(0)
        while vv < nvar
            v = vv < NBV ? vv : PH + vv - NBV
            q = off(N, p, v); f0 = u[q]
            dr = @s3(a, let s = st[a], i = I[a]
                # one-sided at the faces, as differences from the node itself (see the stencils in common.jl)
                d = i < 1 ? (4 * (u[q+s] - f0) - (u[q+Int32(2)*s] - f0)) / 2 :
                    i > n - 2 ? (4 * (f0 - u[q-s]) - (f0 - u[q-Int32(2)*s])) / 2 : (u[q+s] - u[q-s]) / 2
                X[a] / rr * d * iJ[a]
            end)
            r[q] = -dr - (f0 - (v < NBV ? farvalue(T, v) : zero(T))) / rr
            vv += Int32(1)
        end
    end
    nothing
end

"""
Near a wormhole mouth (refinement boxes only; `mouths`: count, then centre, a, δ = ln(a/a_in), velocity each): the
weight of the other chart's shift driver, s = ∇ln ρ², Ω⁻² = (ρ/a)⁴, and the mouth's velocity.
"""
@inline function mouthweight(mouths, X)
    T = eltype(mouths)
    gw = zero(T); gOm = one(T); gs = (zero(T), zero(T), zero(T)); gv = (zero(T), zero(T), zero(T))
    @inbounds begin
        nm = unsafe_trunc(Int32, mouths[1]); k = Int32(0)
        while k < nm
            b = Int32(1) + Int32(MOUTH_ROW) * k
            dx = X[1] - mouths[b+1]; dy = X[2] - mouths[b+2]; dz = X[3] - mouths[b+3]; a = mouths[b+4]; dl = mouths[b+5]
            r2 = max(dx * dx + dy * dy + dz * dz, T(1e-12))
            lu = log(r2 / (a * a)) / 2
            if lu < dl
                t = clamp((dl - lu) / (2 * dl), zero(T), one(T))
                gw = t * t * t * (10 - 15 * t + 6 * t * t)
                gs = (2 * dx / r2, 2 * dy / r2, 2 * dz / r2)
                gOm = r2 / (a * a); gOm *= gOm
                # the mouth's frame velocity here: v + ω × d (where the map stands still)
                gv = (mouths[b+6] + mouths[b+13] * dz - mouths[b+14] * dy, mouths[b+7] + mouths[b+14] * dx - mouths[b+12] * dz,
                      mouths[b+8] + mouths[b+12] * dy - mouths[b+13] * dx)
                break
            end
            k += Int32(1)
        end
    end
    gw, gOm, gs, gv
end

"""
How far X is inside a closed mouth (δ = −1e9 in the table): 1 within 0.75 a of its centre, 0 from a out, smooth
between. The mouth's horizon stands outside a, so the stronger dissipation this weighs stays inside it.
"""
@inline function closedweight(mouths, X)
    T = eltype(mouths)
    w = zero(T)
    @inbounds begin
        nm = unsafe_trunc(Int32, mouths[1]); k = Int32(0)
        while k < nm
            b = Int32(1) + Int32(MOUTH_ROW) * k
            if mouths[b+5] < T(-1e8)
                dx = X[1] - mouths[b+1]; dy = X[2] - mouths[b+2]; dz = X[3] - mouths[b+3]; a = mouths[b+4]
                t = clamp((a - sqrt(dx * dx + dy * dy + dz * dz)) / (a / 4), zero(T), one(T))
                w = max(w, t * t * (3 - 2 * t))
            end
            k += Int32(1)
        end
    end
    w
end

"""
The right-hand side at node `p` (1-based). `u`: the state; `D`: its first differences along y and z (see
`crossfirst!`); `r`: where the right-hand side goes; `mat`: the fluid's
energy, momentum and stress (with F_HYDRO); `ham`: the Hamiltonian constraint (with F_HAM); `mouths`: see
`mouthweight`.
"""
@inline function bssn_node!(r, u, D, map, mat, ham, mouths, ramps, n::Int32, sigma, sigmain, eta, chiFloor, mode::Val{F}, p::Int32) where F
    T = eltype(u)
    N = n * n * n
    ix, iy, iz = node(p, n)
    I = (ix, iy, iz); st = (Int32(1), n, n * n)
    phantom = (F & F_PHANTOM) != 0
    nfield = (F & F_WINDING) != 0 ? Int32(3) : Int32(1)
    @inbounds begin
        iJ = (map[mi(n, 0, ix, 2)], map[mi(n, 1, iy, 2)], map[mi(n, 2, iz, 2)])
        if isedge(ix, iy, iz, n)
            if (F & F_BOX) != 0
                for v in Int32(0):NBV-Int32(1)
                    r[off(N, p, v)] = zero(T)
                end
                if phantom
                    for c in Int32(0):nfield-Int32(1)
                        r[off(N, p, phslot(c))] = zero(T); r[off(N, p, phslot(c) + Int32(1))] = zero(T)
                    end
                end
            else
                radiative!(r, u, map, n, N, p, I, st, iJ, mode)
            end
            if (F & F_HAM) != 0
                ham[p] = zero(T)
            end
            return nothing
        end
        c2 = (map[mi(n, 0, ix, 3)], map[mi(n, 1, iy, 3)], map[mi(n, 2, iz, 3)])
        chi = max(u[off(N, p, CHI)], chiFloor); K = u[off(N, p, KK)]; alpha = u[off(N, p, ALP)]
        ichi = 1 / chi; third = one(T) / 3
        gt = @t6(q, u[off(N, p, GT + q - 1)]); At = @t6(q, u[off(N, p, AT + q - 1)])
        Gt = @t3(i, u[off(N, p, GAM + i - 1)]); beta = @t3(i, u[off(N, p, BET + i - 1)])
        gtu = inv3(gt)
        # inside a closed mouth (behind its horizon) the remnant's centre throws up grid-scale spikes: damp them harder
        if (F & F_BOX) != 0
            wc = closedweight(mouths, (map[mi(n, 0, ix, 1)], map[mi(n, 1, iy, 1)], map[mi(n, 2, iz, 1)]))
            sigma = sigma + wc * (sigmain - sigma)
        end
        # advection and dissipation first, straight into r: their wide stencils need not stay live through the rest
        for v in Int32(0):NBV-Int32(1)
            r[off(N, p, v)] = adv(u, off(N, p, v), st, iJ, beta) + diss(u, off(N, p, v), st, iJ, sigma)
        end
        if (F & F_NO_LAPSE_DISS) != 0
            r[off(N, p, ALP)] = adv(u, off(N, p, ALP), st, iJ, beta)
        end
        gw = zero(T); gOm = one(T); gs = (zero(T), zero(T), zero(T)); gv = (zero(T), zero(T), zero(T))
        if (F & F_BOX) != 0
            gw, gOm, gs, gv = mouthweight(mouths, (map[mi(n, 0, ix, 1)], map[mi(n, 1, iy, 1)], map[mi(n, 2, iz, 1)]))
        end
        # a time offset's tilted slice: the stationary gauge the 1+log and shift drivers are held to (zero elsewhere)
        K0 = zero(T); Gt0 = (zero(T), zero(T), zero(T)); be0 = (zero(T), zero(T), zero(T))
        nr = unsafe_trunc(Int32, ramps[1])
        if nr > 0
            # level 0's table holds offsets from its centre; the boxes' hold positions
            ox = (F & F_BOX) != 0 ? zero(T) : ramps[2]; oy = (F & F_BOX) != 0 ? zero(T) : ramps[3]; oz = (F & F_BOX) != 0 ? zero(T) : ramps[4]
            Xr = (map[mi(n, 0, ix, 1)] + ox, map[mi(n, 1, iy, 1)] + oy, map[mi(n, 2, iz, 1)] + oz)
            kr = Int32(0)
            while kr < nr
                b = Int32(5) + Int32(6) * kr
                _, k0, g0, bb0 = rampgauge(T, ramps[b+3], ramps[b+4], ramps[b+5], (Xr[1] - ramps[b], Xr[2] - ramps[b+1], Xr[3] - ramps[b+2]))
                K0 += k0; Gt0 = (Gt0[1] + g0[1], Gt0[2] + g0[2], Gt0[3] + g0[3]); be0 = (be0[1] + bb0[1], be0[2] + bb0[2], be0[3] + bb0[3])
                kr += Int32(1)
            end
        end
        # moving mouths: the stationary gauge of their tilted slices, carried with their cuts (Mouths.jl), on every grid:
        # a moving mouth's slice tilts out through its window, beyond the boxes (level 0's table: offsets from its centre);
        # and turning mouths: the shift that turns their coordinates (`rotgauge`); and a lone moving hole's trumpet
        # (Trumpet.jl `trumpettemplates`), carried with the hole
        tc = (zero(T), zero(T), zero(T))
        if mouths[1] > 0 || ramps[RAMP_HEAD+1] > 0
            bx = (F & F_BOX) != 0
            Xt = (map[mi(n, 0, ix, 1)] + (bx ? zero(T) : ramps[2]), map[mi(n, 1, iy, 1)] + (bx ? zero(T) : ramps[3]), map[mi(n, 2, iz, 1)] + (bx ? zero(T) : ramps[4]))
            if ramps[RAMP_HEAD+1] > 0
                tk, tg, tb, tc = templategauge(ramps, mouths, Xt)
                K0 += tk; Gt0 = (Gt0[1] + tg[1], Gt0[2] + tg[2], Gt0[3] + tg[3]); be0 = (be0[1] + tb[1], be0[2] + tb[2], be0[3] + tb[3])
            end
            if mouths[1] > 0
                rb = rotgauge(mouths, Xt, eta)
                be0 = (be0[1] + rb[1], be0[2] + rb[2], be0[3] + rb[3])
            end
        end
        # first and second derivatives; γ̃^{ab}∂_a∂_b of γ̃_q and of β^i, and ∂_a(∂_kβ^k), are summed as they are computed
        dchi = @t3(a, d1(u, off(N, p, CHI), st, iJ, a)); dK = @t3(a, d1(u, off(N, p, KK), st, iJ, a)); da = @t3(a, d1(u, off(N, p, ALP), st, iJ, a))
        dgt = @t3(a, @t6(q, d1(u, off(N, p, GT + q - 1), st, iJ, a)))
        dGt = @t3(a, @t3(i, d1(u, off(N, p, GAM + i - 1), st, iJ, a)))
        db = @t3(a, @t3(i, d1(u, off(N, p, BET + i - 1), st, iJ, a)))
        ddchi = @t6(pq, d2c(u, D, N, p, CHI, st, iJ, c2, PA[pq], PB[pq], mode)); dda = @t6(pq, d2c(u, D, N, p, ALP, st, iJ, c2, PA[pq], PB[pq], mode))
        lapg = @t6(q, @s6(pq, WQ[pq] * gtu[pq] * d2c(u, D, N, p, GT + q - 1, st, iJ, c2, PA[pq], PB[pq], mode)))
        lapb = @t3(i, @s6(pq, WQ[pq] * gtu[pq] * d2c(u, D, N, p, BET + i - 1, st, iJ, c2, PA[pq], PB[pq], mode)))
        gdiv = @t3(a, @s3(k, d2c(u, D, N, p, BET + k - 1, st, iJ, c2, min(a, k), max(a, k), mode)))
        # Christoffel symbols of γ̃: lowered Γ̃_ijk and raised Γ̃^i_jk, and Γ̃^i computed from them
        Gl = @t3(i, @t6(jk, (dgt[PB[jk]][SYM[i][PA[jk]]] + dgt[PA[jk]][SYM[i][PB[jk]]] - dgt[i][jk]) / 2))
        Gu = @t3(i, @t6(jk, @s3(l, gtu[SYM[i][l]] * Gl[l][jk])))
        GD = @t3(i, tr(gtu, Gu[i]))
        # Ricci tensor: conformal part plus the χ part; and D_iD_jα with the physical connection
        DDchi = @t6(q, ddchi[q] - @s3(k, Gu[k][q] * dchi[k]))
        trDDchi = tr(gtu, DDchi)
        dchi2 = @s3(l, @s3(m, gtu[SYM[l][m]] * dchi[l] * dchi[m]))
        gul = @t3(k, @s3(l, gtu[SYM[k][l]] * dchi[l]))
        Rij = @t6(q, let i = PA[q], j = PB[q]
            t2 = @s3(k, gt[SYM[k][i]] * dGt[j][k] + gt[SYM[k][j]] * dGt[i][k])
            t3 = @s3(k, GD[k] * (Gl[i][SYM[j][k]] + Gl[j][SYM[i][k]]))
            t4 = @s3(l, @s3(m, gtu[SYM[l][m]] * @s3(k, Gu[k][SYM[l][i]] * Gl[j][SYM[k][m]] + Gu[k][SYM[l][j]] * Gl[i][SYM[k][m]] + Gu[k][SYM[i][m]] * Gl[k][SYM[l][j]])))
            (-lapg[q] / 2 + t2 / 2 + t3 / 2 + t4) + (DDchi[q] + gt[q] * trDDchi) * ichi / 2 - (dchi[i] * dchi[j] + 3 * gt[q] * dchi2) * ichi * ichi / 4
        end)
        DDa = @t6(q, let i = PA[q], j = PB[q]
            dda[q] - @s3(k, (Gu[k][q] - ((k == i ? dchi[j] : zero(T)) + (k == j ? dchi[i] : zero(T)) - gt[q] * gul[k]) * ichi / 2) * da[k])
        end)
        trDDa = tr(gtu, DDa) * chi; trR = tr(gtu, Rij) * chi
        # matter (ADM energy, momentum and stress, lower indices): the fluid's, then the phantom field's
        E = zero(T); Sj = (zero(T), zero(T), zero(T)); Sij = (zero(T), zero(T), zero(T), zero(T), zero(T), zero(T))
        if (F & F_HYDRO) != 0
            E = mat[p]; Sj = @t3(i, mat[off(N, p, i)]); Sij = @t6(q, mat[off(N, p, 3 + q)])
        end
        # each component of the phantom field (the one that holds the throat; with the winding pair, two more) obeys the
        # same wave equation, and their stresses add
        if phantom
          for c in Int32(0):nfield-Int32(1)
            ph = phslot(c); pp = ph + Int32(1)
            Pi = u[off(N, p, pp)]
            dph = @t3(a, d1(u, off(N, p, ph), st, iJ, a))
            dd = chi * @s3(l, @s3(m, gtu[SYM[l][m]] * dph[l] * dph[m]))                      # D_iφ D^iφ
            dadp = @s3(l, @s3(m, gtu[SYM[l][m]] * da[l] * dph[m])); dcdp = @s3(l, @s3(m, gtu[SYM[l][m]] * dchi[l] * dph[m]))
            lapf = @s6(pq, WQ[pq] * gtu[pq] * d2c(u, D, N, p, ph, st, iJ, c2, PA[pq], PB[pq], mode))
            gdp = @s3(k, Gt[k] * dph[k])
            D2 = chi * (lapf - gdp) - dcdp / 2                                               # D²φ for γ_ij = γ̃_ij/χ
            r[off(N, p, ph)] = adv(u, off(N, p, ph), st, iJ, beta) - alpha * Pi + diss(u, off(N, p, ph), st, iJ, sigma)
            r[off(N, p, pp)] = adv(u, off(N, p, pp), st, iJ, beta) - alpha * D2 - chi * dadp + alpha * K * Pi + diss(u, off(N, p, pp), st, iJ, sigma)
            sg = (F & F_ORDINARY) != 0 ? one(T) : -one(T)
            E += sg * (Pi * Pi + dd) / 2
            Sj = @t3(i, Sj[i] + sg * Pi * dph[i])
            Sij = @t6(q, Sij[q] + sg * (dph[PA[q]] * dph[PB[q]] + gt[q] * ichi * (Pi * Pi - dd) / 2))
          end
        end
        trS = tr(gtu, Sij) * chi
        # Ã with raised indices
        Amix = @t3(i, @t3(j, @s3(k, gtu[SYM[i][k]] * At[SYM[k][j]])))
        Atu = @t6(q, @s3(l, Amix[PA[q]][l] * gtu[SYM[l][PB[q]]]))
        AA = tr(At, Atu)
        divb = db[1][1] + db[2][2] + db[3][3]
        pi8 = 8 * T(π)
        # right-hand sides (advection and dissipation are already in r)
        r[off(N, p, CHI)] += (T(2) / 3) * chi * (alpha * K - divb)
        Xtf = @t6(q, -DDa[q] + alpha * (Rij[q] - pi8 * Sij[q]))
        trX = tr(gtu, Xtf)
        @each6 q begin
            i = PA[q]; j = PB[q]
            lie = @s3(k, gt[SYM[i][k]] * db[j][k] + gt[SYM[j][k]] * db[i][k])
            lieA = @s3(k, At[SYM[i][k]] * db[j][k] + At[SYM[j][k]] * db[i][k])
            AAij = @s3(k, At[SYM[i][k]] * Amix[k][j])
            r[off(N, p, GT + q - 1)] += lie - (T(2) / 3) * gt[q] * divb - 2 * alpha * At[q]
            r[off(N, p, AT + q - 1)] += lieA - (T(2) / 3) * At[q] * divb + chi * (Xtf[q] - gt[q] * trX * third) + alpha * (K * At[q] - 2 * AAij)
        end
        r[off(N, p, KK)] += -trDDa + alpha * (AA + K * K * third) + (pi8 / 2) * alpha * (E + trS)
        # the shift seen from a moving mouth's own frame (the map between the charts is still in it): ŝ = β + v
        sh = (beta[1] + gv[1], beta[2] + gv[2], beta[3] + gv[3])
        sb = @s3(j, gs[j] * sh[j]); bb = @s3(j, sh[j] * sh[j]); trgtu = gtu[1] + gtu[4] + gtu[6]
        @each3 i begin
            s = (T(2) / 3) * Gt[i] * divb - @s3(k, Gt[k] * db[k][i]) + lapb[i] + third * @s3(j, gtu[SYM[i][j]] * gdiv[j]) -
                @s3(j, 2 * Atu[SYM[i][j]] * da[j]) - 2 * pi8 * alpha * @s3(j, gtu[SYM[i][j]] * Sj[j])
            t = tr(Gu[i], Atu) - @s3(j, T(1.5) * Atu[SYM[i][j]] * dchi[j] * ichi + (T(2) / 3) * gtu[SYM[i][j]] * dK[j])
            r[off(N, p, GAM + i - 1)] += s + 2 * alpha * t
            # The shift's driver. Γ̃ is not a vector, so "∂_tβ = ¾Γ̃ − ηβ + β·∂β" means one thing in this chart and
            # another in the chart beyond a wormhole mouth, and around a mouth both charts hold the same region. Were
            # each to use its own, their coordinates there would drift apart and the fill between them would tear. So
            # inside the join sphere the driver is the other chart's, written in this one's coordinates (the map between
            # them is an inversion, factor Ω = a²/ρ², s = ∇ln ρ²):
            #   ¾ Ω⁻² (Γ̃^i + 3 γ̃^ij s_j − γ̃^kk s_i) − (2 ŝ^i s·ŝ − ŝ·ŝ s_i) − C^i,
            # ŝ = β + v the shift in the mouth's frame (where the map stands still) and C the same on a moving mouth's
            # stationary slice less its own driver there (Mouths.jl `movingtemplates`; zero at rest), and across the
            # overlap the two are blended by a weight both charts compute alike (w(ρ) + w(a²/ρ) = 1).
            drive = T(0.75) * (Gt[i] - Gt0[i])
            if gw > 0
                gts = @s3(j, gtu[SYM[i][j]] * gs[j])
                drive = T(0.75) * ((1 - gw) * (Gt[i] - Gt0[i]) + gw * gOm * (Gt[i] + 3 * gts - trgtu * gs[i])) - gw * (2 * sh[i] * sb - bb * gs[i] + tc[i])
            end
            if (F & F_FROZEN_SHIFT) != 0
                r[off(N, p, BET + i - 1)] = zero(T)
            else
                r[off(N, p, BET + i - 1)] += drive - eta * (beta[i] - be0[i])
            end
        end
        r[off(N, p, ALP)] += -2 * alpha * (K - K0)
        if (F & F_HAM) != 0
            ham[p] = trR + (T(2) / 3) * K * K - AA - 2 * pi8 * E
        end
    end
    nothing
end

"The BSSN right-hand side over a whole grid."
@kernel function bssn_rhs!(r, @Const(u), @Const(D), @Const(map), @Const(mat), ham, @Const(mouths), @Const(ramps), n, sigma, sigmain, eta, chiFloor, mode)
    bssn_node!(r, u, D, map, mat, ham, mouths, ramps, n, sigma, sigmain, eta, chiFloor, mode, @index(Global, Linear) % Int32)
end

"""
The first differences along y and z (unscaled) of the `nf` fields with cross derivatives, into D (2 slots each, see
`crossslot`), at every node with their stencil along that axis; the rest are 0 and never read.
"""
@kernel function crossfirst!(D, @Const(u), n, nf)
    p = @index(Global, Linear) % Int32
    N = n * n * n
    ix, iy, iz = node(p, n)
    @inbounds for k in Int32(0):nf-Int32(1)
        q = off(N, p, crossfield(k))
        D[(k * Int32(2)) * N + p] = (iy >= Int32(2) && iy < n - Int32(2)) ? D1x(u, q, n) : zero(eltype(D))
        D[(k * Int32(2) + Int32(1)) * N + p] = (iz >= Int32(2) && iz < n - Int32(2)) ? D1x(u, q, n * n) : zero(eltype(D))
    end
end

