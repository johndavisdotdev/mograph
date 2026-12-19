# Wormholes: the joins. A node just inside a mouth's ball is the point x′ = T(x) near the other mouth (the atlas). Its
# fields are read there and brought over by the rules of what each is:
#   scalars α, K, Π as read; φ gains its period; physical γ_ij and K_ij as tensors (JᵀγJ), then split again;
#   β = J⁻¹(β′ + ∂_t T); Γ̃^i = J⁻¹(Ω² Γ̃′ + γ̃^jk ∂_j∂_k T) − γ̃^il ∂_l ln ρ²  (γ̃ is the pulled-back γ̃′ over Ω²);
#   the fluid's densities are interpolated as densities (each donor's over its own √γ = χ^-3/2) and densitized again
#   with the filled node's √γ, its momentum a covector. (Interpolated densitized, beside a puncture's image, where √γ
#   varies by orders of magnitude across six nodes, they no longer matched the filled χ: hot, superluminal gas.)
#
# Tables, one entry per node filled: `idx` (4 integers: the node, 1-based, and the first donor index along each axis,
# 0-based) and `e` (64 numbers; by 0-based position: 4–21 the six weights along x, y, z; 22–30 the Jacobian J, by
# rows; 31–33 ∂_t T; 34 φ's period; 35–52 ∂_j∂_k T^m (m, then the symmetric pair); 53–55 ∂_l ln ρ²; 56 Ω;
# 57–59 the donor's fractional position in its stencil; 60–62 the donor point).

"Six-point interpolation of the variable starting at `base` in `f`."
@inline function interp6(f, base::Int32, ns::Int32, a0::Int32, b0::Int32, c0::Int32, wx, wy, wz)
    acc = zero(eltype(f))
    @inbounds for c in Int32(0):Int32(5), b in Int32(0):Int32(5)
        wb = wy[b+1] * wz[c+1]
        row = base + ((c0 + c) * ns + b0 + b) * ns + a0
        acc += wb * @s6(a, wx[a] * f[row+a-1])
    end
    acc
end
@generated function interp_all(src, Ns::Int32, ns::Int32, a0::Int32, b0::Int32, c0::Int32, wx, wy, wz, ::Val{NV}) where NV
    Expr(:tuple, (:(interp6(src, Int32($k) * Ns + Int32(1), ns, a0, b0, c0, wx, wy, wz)) for k in 0:NV-1)...)
end
"Six-point interpolation of the variable starting at `base` over √γ = χ^-3/2 at each donor (χ starts at `cbase`)."
@inline function interp6d(f, base::Int32, cbase::Int32, ns::Int32, a0::Int32, b0::Int32, c0::Int32, wx, wy, wz)
    acc = zero(eltype(f)); lo = eltype(f)(1e-6)
    @inbounds for c in Int32(0):Int32(5), b in Int32(0):Int32(5)
        wb = wy[b+1] * wz[c+1]
        row = ((c0 + c) * ns + b0 + b) * ns + a0
        acc += wb * @s6(a, (ch = max(f[cbase+row+a-1], lo); wx[a] * f[base+row+a-1] * ch * sqrt(ch)))
    end
    acc
end
"Weights of a fill that is linear between the two nearest nodes, for a donor at fractional position `fr` in its stencil."
@inline function linear6(fr::T) where T
    f = clamp(fr, zero(T), T(4.999)); i0 = unsafe_trunc(Int32, floor(f)); t = f - i0
    @t6(a, (a - 1) == i0 ? 1 - t : (a - 1) == i0 + 1 ? t : zero(T))
end

@inline function join_node!(dst, src, idx, e, soft, Nd::Int32, Ns::Int32, ns::Int32, nvv::Val{NV}, ::Val{F}, i::Int32) where {NV,F}
    T = eltype(dst)
    @inbounds begin
        ib = Int32(4) * (i - Int32(1)); eb = Int32(64) * (i - Int32(1)) + Int32(1)       # e[eb + k] is entry k (0-based)
        p = idx[ib+1]; a0 = idx[ib+2]; b0 = idx[ib+3]; c0 = idx[ib+4]
        wx = @t6(a, e[eb+3+a]); wy = @t6(a, e[eb+9+a]); wz = @t6(a, e[eb+15+a])
        # Where the donor is beside a black hole's centre (or the centre's image through the mouth) the fill is linear
        # between the two nearest nodes each way. Six points across a puncture overshoot (χ below zero, Γ̃ swinging),
        # and what is filled there is inside the horizon, where only staying bounded matters. soft: count, then
        # x y z radius each.
        lin = false; nsoft = unsafe_trunc(Int32, soft[1]); s = Int32(0)
        while s < nsoft
            dx = e[eb+60] - soft[2+4s]; dy = e[eb+61] - soft[3+4s]; dz = e[eb+62] - soft[4+4s]
            lin |= dx * dx + dy * dy + dz * dz < soft[5+4s] * soft[5+4s]
            s += Int32(1)
        end
        if lin
            wx = linear6(e[eb+57]); wy = linear6(e[eb+58]); wz = linear6(e[eb+59])
        end
        v = interp_all(src, Ns, ns, a0, b0, c0, wx, wy, wz, nvv)
        J = @t3(i, @t3(k, e[eb+22+3*(i-1)+(k-1)]))
        dJ = J[1][1] * (J[2][2] * J[3][3] - J[2][3] * J[3][2]) - J[1][2] * (J[2][1] * J[3][3] - J[2][3] * J[3][1]) + J[1][3] * (J[2][1] * J[3][2] - J[2][2] * J[3][1])
        Ji = (((J[2][2] * J[3][3] - J[2][3] * J[3][2]) / dJ, (J[1][3] * J[3][2] - J[1][2] * J[3][3]) / dJ, (J[1][2] * J[2][3] - J[1][3] * J[2][2]) / dJ),
              ((J[2][3] * J[3][1] - J[2][1] * J[3][3]) / dJ, (J[1][1] * J[3][3] - J[1][3] * J[3][1]) / dJ, (J[1][3] * J[2][1] - J[1][1] * J[2][3]) / dJ),
              ((J[2][1] * J[3][2] - J[2][2] * J[3][1]) / dJ, (J[1][2] * J[3][1] - J[1][1] * J[3][2]) / dJ, (J[1][1] * J[2][2] - J[1][2] * J[2][1]) / dJ))
        # the physical metric and extrinsic curvature there, pulled back
        chiS = max(v[CHI+1], T(1e-6))
        g = @t6(q, v[GT+q] / chiS); Kd = @t6(q, (v[AT+q] + v[GT+q] * v[KK+1] / 3) / chiS)
        G = @t6(q, @s3(k, @s3(l, J[k][PA[q]] * J[l][PB[q]] * g[SYM[k][l]])))
        Kp = @t6(q, @s3(k, @s3(l, J[k][PA[q]] * J[l][PB[q]] * Kd[SYM[k][l]])))
        chi = exp(-log(max(det3(G), floatmin(T) * 1000)) / 3)
        gt = @t6(q, chi * G[q]); gtu = inv3(gt)
        trK = tr(gtu, Kp) * chi
        dst[off(Nd, p, CHI)] = chi; dst[off(Nd, p, KK)] = trK; dst[off(Nd, p, ALP)] = v[ALP+1]
        @each6 q begin
            dst[off(Nd, p, GT + q - 1)] = gt[q]
            dst[off(Nd, p, AT + q - 1)] = chi * Kp[q] - gt[q] * trK / 3
        end
        om2 = e[eb+56] * e[eb+56]
        @each3 i begin
            b = @s3(m, Ji[i][m] * (v[BET+m] + e[eb+30+m]))
            gm = @s3(m, Ji[i][m] * (om2 * v[GAM+m] + @s6(q, WQ[q] * gtu[q] * e[eb+35+6*(m-1)+(q-1)]))) - @s3(l, gtu[SYM[i][l]] * e[eb+52+l])
            dst[off(Nd, p, BET + i - 1)] = b; dst[off(Nd, p, GAM + i - 1)] = gm
        end
        if (F & F_HYDRO) != 0
            # undensitized at the donor, then with this node's √γ (= det J times the donor's, where both are smooth)
            sgd = 1 / (chi * sqrt(chi)); cb = Int32(CHI) * Ns + Int32(1)
            dst[off(Nd, p, HD)] = sgd * interp6d(src, HD * Ns + Int32(1), cb, ns, a0, b0, c0, wx, wy, wz)
            dst[off(Nd, p, HT)] = sgd * interp6d(src, HT * Ns + Int32(1), cb, ns, a0, b0, c0, wx, wy, wz)
            for s2 in Int32(0):Int32(3)
                dst[off(Nd, p, HX + s2)] = sgd * interp6d(src, (HX + s2) * Ns + Int32(1), cb, ns, a0, b0, c0, wx, wy, wz)
            end
            Sd = @t3(k, interp6d(src, (HS + Int32(k - 1)) * Ns + Int32(1), cb, ns, a0, b0, c0, wx, wy, wz))
            @each3 i begin
                dst[off(Nd, p, HS + i - 1)] = sgd * @s3(k, J[k][i] * Sd[k])
            end
        end
        if (F & F_PHANTOM) != 0
            dst[off(Nd, p, PH)] = v[PH+1] + e[eb+34]; dst[off(Nd, p, PP)] = v[PP+1]
            if (F & F_WINDING) != 0
                # the winding pair: scalars, no period (their per-mouth seeds carry the frames' sign, see Winding.jl)
                for q in PH1:PP2
                    dst[off(Nd, p, q)] = v[q+1]
                end
            end
        end
    end
    nothing
end

"Fill the listed nodes of `dst` from `src` through the wormhole. `nv`: `Val` of how many variables the grids hold."
@kernel function join!(dst, @Const(src), @Const(idx), @Const(e), @Const(soft), Nd, Ns, ns, nv, mode)
    join_node!(dst, src, idx, e, soft, Nd, Ns, ns, nv, mode, @index(Global, Linear) % Int32)
end

"""
The joins for the starting data: ψ(x) = √Ω ψ(T x) (a conformal factor's weight), φ gains its period. `src`, `dst`
hold u, φ and their steps; `ssrc`, `sdst` hold ψ_p.
"""
@kernel function wh_join!(dst, @Const(src), @Const(sdst), @Const(ssrc), @Const(idx), @Const(e), Nd, Ns, ns)
    i = @index(Global, Linear) % Int32
    @inbounds begin
        ib = Int32(4) * (i - Int32(1)); eb = Int32(64) * (i - Int32(1)) + Int32(1)
        p = idx[ib+1]; a0 = idx[ib+2]; b0 = idx[ib+3]; c0 = idx[ib+4]
        wx = @t6(a, e[eb+3+a]); wy = @t6(a, e[eb+9+a]); wz = @t6(a, e[eb+15+a])
        v = interp_all(src, Ns, ns, a0, b0, c0, wx, wy, wz, Val(4))
        psip = interp6(ssrc, Int32(1), ns, a0, b0, c0, wx, wy, wz)
        sq = sqrt(e[eb+56])
        dst[p] = sq * (v[1] + psip) - sdst[p]
        dst[Nd+p] = v[2] + e[eb+34]
        dst[Int32(2)*Nd+p] = sq * v[3]
        dst[Int32(3)*Nd+p] = v[4]
    end
end
