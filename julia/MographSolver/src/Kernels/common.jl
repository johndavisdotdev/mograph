# What every kernel shares: the layout of the state, the stencils, and small tensor helpers.
#
# Rules these kernels keep (each one measured; see the design's "What the spike settled"):
#   • no closures inside a kernel: GPUs cannot compile them. Small loops are unrolled by the macros below, so tensor
#     indices are constants and nothing lives in memory;
#   • 32-bit indices;
#   • reciprocals are computed once, contracted sums are accumulated as they are computed, and wide stencils are
#     written out early: a kernel that holds too many values at once spills them to memory and runs many times slower.
#
# State: 21 BSSN variables, then 9 fluid variables (conserved, densitized by √γ), then the phantom field:
#   χ, γ̃_ij (6), K, Ã_ij (6), Γ̃^i (3), α, β^i (3),   D, S_i (3), τ, D·X_s (4),   φ, Π.
# A grid is n³ nodes; variable v of node p (1-based) is at v·N + p. Symmetric tensors keep (xx xy xz yy yz zz).
# The map buffer holds, per axis and node, four numbers: the node's offset, 1/J, the second-derivative term, J.

macro t3(v, ex); esc(:((let $v = 1; $ex end, let $v = 2; $ex end, let $v = 3; $ex end))); end
macro t6(v, ex); esc(:((let $v = 1; $ex end, let $v = 2; $ex end, let $v = 3; $ex end, let $v = 4; $ex end, let $v = 5; $ex end, let $v = 6; $ex end))); end
macro s3(v, ex); esc(:((let $v = 1; $ex end) + (let $v = 2; $ex end) + (let $v = 3; $ex end))); end
macro s4(v, ex); esc(:((let $v = 1; $ex end) + (let $v = 2; $ex end) + (let $v = 3; $ex end) + (let $v = 4; $ex end))); end
macro s6(v, ex); esc(:((let $v = 1; $ex end) + (let $v = 2; $ex end) + (let $v = 3; $ex end) + (let $v = 4; $ex end) + (let $v = 5; $ex end) + (let $v = 6; $ex end))); end
macro each3(v, ex); esc(quote let $v = 1; $ex end; let $v = 2; $ex end; let $v = 3; $ex end; nothing end); end
macro each6(v, ex); esc(quote let $v = 1; $ex end; let $v = 2; $ex end; let $v = 3; $ex end; let $v = 4; $ex end; let $v = 5; $ex end; let $v = 6; $ex end; nothing end); end

const SYM = ((1, 2, 3), (2, 4, 5), (3, 5, 6))
const PA = (1, 1, 1, 2, 2, 3)
const PB = (1, 2, 3, 2, 3, 3)
"The weight of a symmetric pair in a full contraction: 1 on the diagonal, 2 off it."
const WQ = (1, 2, 2, 1, 2, 1)

const NBV = Int32(21)
const CHI = Int32(0); const GT = Int32(1); const KK = Int32(7); const AT = Int32(8); const GAM = Int32(14); const ALP = Int32(17); const BET = Int32(18)
const HD = Int32(21); const HS = Int32(22); const HT = Int32(25); const HX = Int32(26)
const PH = Int32(30); const PP = Int32(31)
# the winding pair (stage 3, unequal spins): two more components of the phantom field, (φ₁, Π₁), (φ₂, Π₂)
const PH1 = Int32(32); const PP1 = Int32(33); const PH2 = Int32(34); const PP2 = Int32(35)
"The phantom field's component c (0: the field that holds the throat; 1, 2: the winding pair): its φ slot (Π is next)."
@inline phslot(c) = c == Int32(0) ? PH : PH1 + Int32(2) * (c - Int32(1))

# What a kernel is asked to do, as bits of a number known when it is compiled (`Val{F}`), so that the parts not asked
# for cost nothing.
const F_HAM = 1          # also write the Hamiltonian constraint
const F_FROZEN_SHIFT = 2
const F_NO_LAPSE_DISS = 4
const F_BOX = 8          # a refinement box: its edge nodes are filled from the parent grid
const F_PHANTOM = 32
const F_WINDING = 64     # the phantom field has the winding pair too (nv 36)
const F_ORDINARY = 64    # the phantom field with an ordinary scalar's sign (tests)
const F_HYDRO = 128
const F_DIRECT_CROSS = 256   # cross derivatives straight from the state, not from `crossfirst!`'s table (tests)

const W4 = (1, -8, 8, -1); const O4 = (Int32(-2), Int32(-1), Int32(1), Int32(2))

@inline off(N, p, v) = (v % Int32) * N + p
@inline mi(n, a, i, c) = Int32(4) * (Int32(a) * n + i) + Int32(c)
"The value a field tends to far away."
@inline farvalue(::Type{T}, v) where T = (v == CHI || v == GT || v == GT + Int32(3) || v == GT + Int32(5) || v == ALP) ? one(T) : zero(T)

# Fourth-order centred differences, fourth-order lopsided ones for advection, sixth-order Kreiss–Oliger dissipation.
#
# Each is written as a weighted sum of differences of neighbouring values, not of the values themselves. The values
# along a stencil are nearly equal, so their differences are exact in floating point (or nearly), and the rounding that
# is left is a fraction of the differences, not of the values. Summing the values with their weights (which is the same
# number in exact arithmetic) left single precision 4–5 times further from double than the C# solver's Metal kernel,
# whose compiler fuses each multiply into the add after it; this form does not depend on what the compiler fuses.
@inline D1x(u, q, s) = @inbounds ((u[q-Int32(2)*s] - u[q+Int32(2)*s]) + 8 * (u[q+s] - u[q-s])) * (one(eltype(u)) / 12)
@inline function D2x(u, q, s)
    @inbounds begin
        c = u[q]
        (16 * ((u[q-s] - c) + (u[q+s] - c)) - ((u[q-Int32(2)*s] - c) + (u[q+Int32(2)*s] - c))) * (one(eltype(u)) / 12)
    end
end
"D1x along t, at the node `q`."
@inline function DXY(u, q, s, t)
    T = eltype(u)
    @inbounds ((D1x(u, q - Int32(2) * s, t) - D1x(u, q + Int32(2) * s, t)) + 8 * (D1x(u, q + s, t) - D1x(u, q - s, t))) * (one(T) / 12)
end
@inline function ADV(u, q, s, b)
    T = eltype(u)
    @inbounds begin
        c = u[q]
        b >= 0 ? (18 * (u[q+s] - c) - 3 * (u[q-s] - c) - 6 * (u[q+Int32(2)*s] - c) + (u[q+Int32(3)*s] - c)) * (one(T) / 12) :
                 (18 * (c - u[q-s]) - 3 * (c - u[q+s]) - 6 * (c - u[q-Int32(2)*s]) + (c - u[q-Int32(3)*s])) * (one(T) / 12)
    end
end
"The sixth difference, as the fifth difference of the first differences."
@inline function KO(u, q, s)
    @inbounds begin
        a = u[q-Int32(2)*s] - u[q-Int32(3)*s]; b = u[q-s] - u[q-Int32(2)*s]; c = u[q] - u[q-s]
        d = u[q+s] - u[q]; e = u[q+Int32(2)*s] - u[q+s]; f = u[q+Int32(3)*s] - u[q+Int32(2)*s]
        (f - a) + 5 * (b - e) + 10 * (d - c)
    end
end

# Derivatives in space: only they see a stretched grid, ∂_x = ξ' ∂_ξ, ∂_x² = ξ'² ∂_ξ² − (J'/J³) ∂_ξ.
@inline d1(u, q, st, iJ, a) = D1x(u, q, st[a]) * iJ[a]
@inline d2(u, q, st, iJ, c2, a, b) = a == b ? D2x(u, q, st[a]) * iJ[a] * iJ[a] + D1x(u, q, st[a]) * c2[a] : DXY(u, q, st[a], st[b]) * iJ[a] * iJ[b]
# Cross derivatives. ∂_a∂_b f (a < b) is a first difference along a of first differences along b, and b is y or z: so
# the first differences along y and z of the fields that have cross derivatives are worked out once per node and kept
# (`crossfirst!`), and each cross derivative reads 4 of them instead of 16 values of the state. The same numbers, in the
# same order: the right-hand side is the same to the bit (and twice as fast: the stencils were most of its time).
"Where a field's first differences along y and z are kept: χ, γ̃ (6), α, β (3), φ, φ₁, φ₂ → slots 0–13 (2 each)."
@inline crossslot(v) = v == CHI ? Int32(0) : v < KK ? v % Int32 : v == ALP ? Int32(7) : v == PH ? Int32(11) : v == PH1 ? Int32(12) : v == PH2 ? Int32(13) : v % Int32 - Int32(10)
"The field kept in slot k (see `crossslot`)."
@inline crossfield(k) = k == Int32(0) ? CHI : k < Int32(7) ? k : k == Int32(7) ? ALP : k == Int32(11) ? PH : k == Int32(12) ? PH1 : k == Int32(13) ? PH2 : k + Int32(10)
"How many slots: with the phantom field, 12; with the winding pair too, 14."
crossfields(flags) = (flags & F_WINDING) != 0 ? 14 : (flags & F_PHANTOM) != 0 ? 12 : 11
"Second derivative of field v at node p: across axes, from the kept first differences D (unless F_DIRECT_CROSS)."
@inline function d2c(u, D, N, p, v, st, iJ, c2, a, b, ::Val{F}) where F
    (a == b || (F & F_DIRECT_CROSS) != 0) && return d2(u, off(N, p, v), st, iJ, c2, a, b)
    D1x(D, (crossslot(v) * Int32(2) + Int32(b - 2)) * N + p, st[a]) * iJ[a] * iJ[b]
end

@inline adv(u, q, st, iJ, beta) = @s3(a, beta[a] * ADV(u, q, st[a], beta[a]) * iJ[a])
@inline diss(u, q, st, iJ, sigma) = sigma * (one(eltype(u)) / 64) * @s3(a, KO(u, q, st[a]) * iJ[a])

@inline det3(g) = g[1] * (g[4] * g[6] - g[5] * g[5]) - g[2] * (g[2] * g[6] - g[3] * g[5]) + g[3] * (g[2] * g[5] - g[3] * g[4])
"The inverse of a symmetric 3×3 matrix."
@inline function inv3(g)
    c0 = g[4] * g[6] - g[5] * g[5]; c1 = g[3] * g[5] - g[2] * g[6]; c2 = g[2] * g[5] - g[3] * g[4]
    id = 1 / (g[1] * c0 + g[2] * c1 + g[3] * c2)
    (c0 * id, c1 * id, c2 * id, (g[1] * g[6] - g[3] * g[3]) * id, (g[2] * g[3] - g[1] * g[5]) * id, (g[1] * g[4] - g[2] * g[2]) * id)
end
"The full contraction A^{ij} B_ij of two symmetric tensors."
@inline tr(A, B) = A[1] * B[1] + A[4] * B[4] + A[6] * B[6] + 2 * (A[2] * B[2] + A[3] * B[3] + A[5] * B[5])
@inline isedge(ix, iy, iz, n) = ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3
@inline function node(p, n)
    p0 = p - Int32(1)
    (p0 % n, (p0 ÷ n) % n, p0 ÷ (n * n))
end

# ── A time offset's tilted slice (Offset.jl): the ramp f = f_B(1 − q((r − R)/L)) round mouth B, and the stationary gauge
# of the flat space sliced along it, which the evolution's gauge is held to (1+log driven by K − K₀, the shift driver by
# Γ̃ − Γ̃₀ and β − β₀), so that a slice which is only tilted stays as it is. With g₁ = f′, g₂ = f″, n the radial unit vector:
# γ = δ − g₁² nn, α₀ = 1/√(1 − g₁²), β₀ = α₀² g₁ n, K₀ = α₀(α₀² g₂ + 2g₁/r), γ̃^ij = a δ + b nn with a = (1 − g₁²)^⅓,
# b = a α₀² g₁², Γ̃₀ = −(a′ + b′ + 2b/r) n.

"The step q(s), q′, q″ of Offset.jl (e = 0.5: q′ = 2(3u² − 2u³), u = s/e, rising to 2 at the middle and falling back)."
@inline function rampq(s::T) where T
    e = T(0.5); k = 1 / (1 - e)
    s <= 0 && return zero(T), zero(T), zero(T)
    s >= 1 && return one(T), zero(T), zero(T)
    if s < e
        u = s / e; return k * e * (u * u * u - u * u * u * u / 2), k * (3 * u * u - 2 * u * u * u), k / e * (6 * u - 6 * u * u)
    elseif s > 1 - e
        u = (1 - s) / e; return 1 - k * e * (u * u * u - u * u * u * u / 2), k * (3 * u * u - 2 * u * u * u), -k / e * (6 * u - 6 * u * u)
    end
    k * (s - e / 2), k, zero(T)
end

"The tilted slice's stationary gauge at d (from mouth B's centre): (α₀, K₀, Γ̃₀, β₀); (1, 0, 0, 0) where f is flat."
@inline function rampgauge(::Type{T}, R, L, fB, d) where T
    z3 = (zero(T), zero(T), zero(T))
    r = sqrt(T(d[1]) * d[1] + T(d[2]) * d[2] + T(d[3]) * d[3])
    (r <= R || r >= R + L) && return one(T), zero(T), z3, z3
    q, q1, q2 = rampq(T((r - R) / L))
    g1 = -T(fB) * q1 / T(L); g2 = -T(fB) * q2 / (T(L) * T(L))
    w = 1 - g1 * g1; a0sq = 1 / w; a0 = sqrt(a0sq)
    K0 = a0 * (a0sq * g2 + 2 * g1 / r)
    a = cbrt(w); b = a * a0sq * g1 * g1               # = g₁² w^(−2/3)
    da = -(2 * g1 * g2) / (3 * a * a)                 # (w^⅓)′
    db = 2 * g1 * g2 / (a * a) + g1 * g1 * (T(4) / 3) * g1 * g2 / (a * a * w)
    gm = -(da + db + 2 * b / r)
    n = (T(d[1]) / r, T(d[2]) / r, T(d[3]) / r)
    a0, K0, (gm * n[1], gm * n[2], gm * n[3]), (a0sq * g1 * n[1], a0sq * g1 * n[2], a0sq * g1 * n[3])
end

"How wide (in σ = ln(ρ/a)) the step is that takes a throat's field from one mouth's velocity to the other's (Mouths.jl)."
const BOOST_WIDTH = 1.0
"The C² step itself: 0 below σ = −`BOOST_WIDTH`, 1 above +`BOOST_WIDTH`, ½ at the join sphere, w(−σ) = 1 − w(σ)."
@inline function throatstep(sigma::T) where T
    t = clamp((sigma + T(BOOST_WIDTH)) / (2 * T(BOOST_WIDTH)), zero(T), one(T))
    t * t * t * (10 + t * (6t - 15))
end

"Floats per mouth in the kernels' mouth table (Atlas.jl `mouthtable`): centre, a, ln(a/a_in), velocity."
const MOUTH_ROW = 14
"The ramps buffer's fixed block (time offsets, then a lone moving hole's centre and mass at `HOLE_AT`); the gauge templates follow it (Mouths.jl, Trumpet.jl)."
const RAMP_HEAD = 32
"Where in the ramps buffer's fixed block a lone moving hole's centre (3) and mass are: its gauge templates (mouth 0) are read about it."
const HOLE_AT = 29

"Catmull–Rom weights for the four nodes about a point a fraction t past the second."
@inline catmullrom(t::T) where T = (t * ((2 - t) * t - 1) / 2, (t * t * (3t - 5) + 2) / 2, t * ((4 - 3t) * t + 1) / 2, t * t * (t - 1) / 2)

"""
A moving mouth's stationary gauge (K₀, Γ̃₀, β₀), read from its template in the ramps buffer (after `RAMP_HEAD`: the
count, then per template its mouth, nodes a side n, spacing h, where its data start and its kind; the data are 10
fields of n³,
about the mouth's centre in its comoving frame) where the mouth's cut is now (the mouth table), tricubically
(Catmull–Rom: trilinear erred by a few percent across the throat, enough to make the lapse and shift drift). Zero
outside every template. The last three fields are C, what the other chart's shift driver (written here inside the
join sphere, Kernels/bssn.jl) gives on the slice beyond its own: subtracted, both drivers hold the slice still.
A mouth's near template (kind 0, ±4a, fine) counts with weight w(ρ), 1 to 3a and 0 from 4a, its far one (kind 1, out
through its window, coarse) with 1 − w(ρ): weighed here, so the coarse one's reads inside 3a count for nothing.
"""
@inline function templategauge(ramps, mouths, X)
    T = eltype(ramps)
    K0 = zero(T); G = (zero(T), zero(T), zero(T)); B = (zero(T), zero(T), zero(T)); C = (zero(T), zero(T), zero(T))
    @inbounds begin
        nt = unsafe_trunc(Int32, ramps[RAMP_HEAD+1]); t = Int32(0)
        while t < nt
            hb = Int32(RAMP_HEAD + 1) + Int32(5) * t
            m = unsafe_trunc(Int32, ramps[hb+1]); n = unsafe_trunc(Int32, ramps[hb+2]); h = ramps[hb+3]; st = unsafe_trunc(Int32, ramps[hb+4])
            far = ramps[hb+5] > T(0.5)
            half = (n - 1) * h / 2
            # mouth 0: a lone moving hole's (Trumpet.jl), about its centre in the fixed block
            if m == Int32(0)
                ddx = X[1] - ramps[HOLE_AT]; ddy = X[2] - ramps[HOLE_AT+1]; ddz = X[3] - ramps[HOLE_AT+2]; am = ramps[HOLE_AT+3]
            else
                mb = Int32(1) + Int32(MOUTH_ROW) * (m - Int32(1))
                ddx = X[1] - mouths[mb+1]; ddy = X[2] - mouths[mb+2]; ddz = X[3] - mouths[mb+3]; am = mouths[mb+4]
            end
            tw = clamp((4 * am - sqrt(ddx * ddx + ddy * ddy + ddz * ddz)) / am, zero(T), one(T))
            wn = tw * tw * tw * (10 + tw * (6 * tw - 15)); wt = far ? 1 - wn : wn
            gx = (ddx + half) / h; gy = (ddy + half) / h; gz = (ddz + half) / h
            if wt > 0 && gx >= 1 && gy >= 1 && gz >= 1 && gx < n - 2 && gy < n - 2 && gz < n - 2
                i0 = unsafe_trunc(Int32, gx); j0 = unsafe_trunc(Int32, gy); k0 = unsafe_trunc(Int32, gz)
                wx = catmullrom(gx - i0); wy = catmullrom(gy - j0); wz = catmullrom(gz - k0); n3 = n * n * n
                # one plain loop over the 64 taps, seven sums (a closure over the fields gave NaN under Metal)
                s1 = zero(T); s2 = zero(T); s3 = zero(T); s4 = zero(T); s5 = zero(T); s6 = zero(T); s7 = zero(T)
                s8 = zero(T); s9 = zero(T); s10 = zero(T)
                c = Int32(0)
                while c < Int32(64)
                    di = c & Int32(3); dj = (c >> Int32(2)) & Int32(3); dk = c >> Int32(4)
                    w = (di == 0 ? wx[1] : di == 1 ? wx[2] : di == 2 ? wx[3] : wx[4]) *
                        (dj == 0 ? wy[1] : dj == 1 ? wy[2] : dj == 2 ? wy[3] : wy[4]) *
                        (dk == 0 ? wz[1] : dk == 1 ? wz[2] : dk == 2 ? wz[3] : wz[4])
                    q = st + ((k0 + dk - Int32(1)) * n + (j0 + dj - Int32(1))) * n + i0 + di - Int32(1)
                    s1 += w * ramps[q]; s2 += w * ramps[q+n3]; s3 += w * ramps[q+2n3]; s4 += w * ramps[q+3n3]
                    s5 += w * ramps[q+4n3]; s6 += w * ramps[q+5n3]; s7 += w * ramps[q+6n3]
                    s8 += w * ramps[q+7n3]; s9 += w * ramps[q+8n3]; s10 += w * ramps[q+9n3]
                    c += Int32(1)
                end
                K0 += wt * s1; G = (G[1] + wt * s2, G[2] + wt * s3, G[3] + wt * s4); B = (B[1] + wt * s5, B[2] + wt * s6, B[3] + wt * s7)
                C = (C[1] + wt * s8, C[2] + wt * s9, C[3] + wt * s10)
            end
            t += Int32(1)
        end
    end
    K0, G, B, C
end


"""
The shift a turning mouth's coordinates turn with (Mouths.jl `rotshift`, `rotprofile`), less what the shift's own advection adds
(β·∂β = P² Ω̃ × (Ω̃ × d)) over η: the Gamma-driver's target, so that β·∂β − η(β − β₀) = 0 there. `mouths`: the table
(Ω̃ at 9–11 of each row; severed mouths, δ = −1e9, carry none).
"""
@inline function rotgauge(mouths, X, eta)
    T = eltype(mouths)
    bx = zero(T); by = zero(T); bz = zero(T)
    @inbounds begin
        nm = unsafe_trunc(Int32, mouths[1]); k = Int32(0)
        while k < nm
            b = Int32(1) + Int32(MOUTH_ROW) * k
            wx = mouths[b+9]; wy = mouths[b+10]; wz = mouths[b+11]
            if mouths[b+5] > T(-1e8) && (wx != 0 || wy != 0 || wz != 0)
                dx = X[1] - mouths[b+1]; dy = X[2] - mouths[b+2]; dz = X[3] - mouths[b+3]; a = mouths[b+4]
                r2 = max(dx * dx + dy * dy + dz * dz, T(1e-12)); r = sqrt(r2); s2 = r2 + a * a
                P = 1 - (2 / T(pi)) * (atan(r / a) + a * r * (r2 - a * a) / (s2 * s2))              # Mouths.jl `rotprofile`
                j = Int32(0)                                                                        # and `rotwindow`
                while j < nm
                    if j != k
                        c = Int32(1) + Int32(MOUTH_ROW) * j
                        ex = X[1] - mouths[c+1]; ey = X[2] - mouths[c+2]; ez = X[3] - mouths[c+3]
                        u = clamp((sqrt(ex * ex + ey * ey + ez * ez) / mouths[c+4] - T(2.5)) / T(2.5), zero(T), one(T))
                        P *= u * u * u * (10 - 15 * u + 6 * u * u)
                    end
                    j += Int32(1)
                end
                cx = wy * dz - wz * dy; cy = wz * dx - wx * dz; cz = wx * dy - wy * dx              # Ω̃ × d
                ax = wy * cz - wz * cy; ay = wz * cx - wx * cz; az = wx * cy - wy * cx              # Ω̃ × (Ω̃ × d)
                c2 = eta > 0 ? P * P / eta : zero(T)
                bx += P * cx - c2 * ax; by += P * cy - c2 * ay; bz += P * cz - c2 * az
            end
            k += Int32(1)
        end
    end
    (bx, by, bz)
end
