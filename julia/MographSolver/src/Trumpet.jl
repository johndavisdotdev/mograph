# Starting data for a moving hole: the R0 = M trumpet slice of Schwarzschild (Dennison & Baumgarte 2014,
# arXiv:1403.5484), Lorentz-boosted. At rest, in isotropic coordinates,
#
#   ds² = −(r − M)/(r + M) dt² + (2M/r) dt dr + (1 + M/r)² (dr² + r² dΩ²):
#   α = r/(r + M), β^r = rM/(r + M)², γ_ij = ψ⁴δ_ij with ψ⁴ = (1 + M/r)², areal radius R = r + M,
#
# stationary, through the horizon smoothly, with a trumpet at the puncture (χ ~ r²). A moving hole's Bowen–York data are
# not a boosted stationary slice (g_xx/ψ⁴ differs by 27% at r = 12M for 0.7c), and their puncture starts at rest in the
# coordinates; this slice is the stationary one, boosted exactly, with the lapse and shift that carry the hole at v.
#
# The boost: the hole's rest frame moves at v in the lab. Its coordinates (T, X) of a lab event (t, x) are
# T = γ(t − v·x), X = x + n((γ − 1)(n·x) − γ|v|t) (n = v/|v|), so on the lab's t = 0 the fields at x are the rest
# frame's at X = x + n(γ − 1)(n·x), transformed by Λ = ∂(T, X)/∂(t, x); and, the rest frame's being independent of T,
# the lab's depend on x − vt: ∂_t = −v·∇. The extrinsic curvature is then K_ij = (−∂_tγ_ij + D_iβ_j + D_jβ_i)/2α.

"The areal radius of the trumpet's isotropic radius r."
trumpetareal(M, r) = r + M

"The rest frame's 4-metric (T, X, Y, Z) at the point X (relative to the hole): a 4×4 tuple of tuples."
function trumpetrest4(M, X)
    r = norm3(X); psi4 = (1 + M / r)^2; a = r / (r + M); br = r * M / (r + M)^2
    b = X .* (br / r); bl = b .* psi4
    g00 = -a * a + dot3(bl, b)
    ((g00, bl[1], bl[2], bl[3]), (bl[1], psi4, 0.0, 0.0), (bl[2], 0.0, psi4, 0.0), (bl[3], 0.0, 0.0, psi4))
end

"Λ^μ_ν = ∂(T, X)^μ/∂(t, x)^ν for a rest frame moving at v (4×4, tuple of rows), and the rest point of lab x at t = 0."
function trumpetboost(v, x)
    v2 = dot3(v, v)
    v2 < 1e-24 && return (((1.0, 0.0, 0.0, 0.0), (0.0, 1.0, 0.0, 0.0), (0.0, 0.0, 1.0, 0.0), (0.0, 0.0, 0.0, 1.0)), x)
    g = 1 / sqrt(1 - v2); n = v ./ sqrt(v2)
    row(i) = (-g * v[i], ntuple(j -> (i == j ? 1.0 : 0.0) + (g - 1) * n[i] * n[j], 3)...)
    ((g, -g * v[1], -g * v[2], -g * v[3]), row(1), row(2), row(3)), x .+ n .* ((g - 1) * dot3(n, x))
end

"The lab's 4-metric at x (relative to the hole, at t = 0): Λᵀ g(X) Λ."
function trumpetlab4(M, v, x)
    L, X = trumpetboost(v, x); G = trumpetrest4(M, X)
    ntuple(m -> ntuple(nn -> sum(L[a][m] * G[a][b] * L[b][nn] for a in 1:4, b in 1:4), 4), 4)
end

"""
The lab's lapse and shift β^i at x, from the inverse 4-metric (g^{μν} = Λ⁻¹ g_rest^{ab} Λ⁻ᵀ; at rest
g^{TT} = −1/α², g^{Ti} = β^i/α², g^{ij} = γ^{ij} − β^iβ^j/α²): α = (−g^{00})^(−1/2), β^i = −g^{0i}/g^{00}. Not from
α² = β_iβ^i − g₀₀, which near the puncture is a difference of numbers ~ψ⁴ (10¹² at r = 10⁻⁶M) to get one ~r².
"""
function trumpetgauge(M, v, x)
    Li, _ = trumpetboost(.-v, ZERO3)
    _, X = trumpetboost(v, x)
    r = norm3(X); a = r / (r + M); ia2 = 1 / (a * a); ip4 = 1 / (1 + M / r)^2
    b = X .* (M / (r + M)^2)
    gr(p, q) = p == 1 && q == 1 ? -ia2 : p == 1 ? b[q-1] * ia2 : q == 1 ? b[p-1] * ia2 :
               (p == q ? ip4 : 0.0) - b[p-1] * b[q-1] * ia2
    g0(m) = sum(Li[1][p] * Li[m][q] * gr(p, q) for p in 1:4, q in 1:4)
    g00 = g0(1)
    1 / sqrt(-g00), (-g0(2) / g00, -g0(3) / g00, -g0(4) / g00)
end

"The lab's spatial metric (xx xy xz yy yz zz) at x."
trumpetgamma(M, v, x) = (g = trumpetlab4(M, v, x); (g[2][2], g[2][3], g[2][4], g[3][3], g[3][4], g[4][4]))

"∂_a f(x) by fourth-order central differences (f tuple-valued)."
function trumpetdiff(f, x, a, h)
    e(s) = ntuple(i -> i == a ? x[i] + s * h : x[i], 3)
    (f(e(-2)) .- 8 .* f(e(-1)) .+ 8 .* f(e(1)) .- f(e(2))) ./ (12h)
end

const TSIX = ((1, 1), (1, 2), (1, 3), (2, 2), (2, 3), (3, 3))
tsix(i, j) = (i > j && ((i, j) = (j, i)); i == 1 ? j : i == 2 ? 2 + j : 6)

"""
    trumpetfields(M, v, x) -> (alpha, beta, gamma, K)

The boosted trumpet of mass M moving at v, at x relative to its puncture, on the lab's t = 0: the lapse, the shift β^i,
the spatial metric and the extrinsic curvature (xx xy xz yy yz zz). Derivatives by finite differences of the closed
forms (step 10⁻³ of the distance from the puncture: error ~10⁻¹²).
"""
function trumpetfields(M, v, x)
    gam = trumpetgamma(M, v, x); gu = inv3(gam)
    alpha, bu = trumpetgauge(M, v, x)
    h = 1e-3 * max(norm3(x), 1e-6)
    dg = ntuple(a -> trumpetdiff(y -> trumpetgamma(M, v, y), x, a, h), 3)
    db = ntuple(a -> trumpetdiff(y -> (ab = trumpetgauge(M, v, y); g = trumpetgamma(M, v, y);
                                     ntuple(i -> sum(g[tsix(i, j)] * ab[2][j] for j in 1:3), 3)), x, a, h), 3)
    K = ntuple(q -> begin
        i, j = TSIX[q]
        dtg = -sum(v[k] * dg[k][q] for k in 1:3)                              # ∂_t = −v·∇
        # Γ^k_ij β_k = ½ (∂_iγ_jl + ∂_jγ_il − ∂_lγ_ij) β^l
        Gb = sum((dg[i][tsix(j, l)] + dg[j][tsix(i, l)] - dg[l][q]) * bu[l] for l in 1:3) / 2
        (-dtg + db[i][j] + db[j][i] - 2Gb) / (2alpha)
    end, 6)
    (; alpha, beta = bu, gamma = gam, K)
end

"""
    trumpetbssn(M, v, x) -> (chi, gt, trK, At, Gt, alpha, beta)

The same in the BSSN variables: χ = (det γ)^(−1/3), γ̃ = χγ, K, Ã = χ(K_ij − γ_ij K/3), Γ̃^i = −∂_jγ̃^ij.
"""
function trumpetbssn(M, v, x)
    f = trumpetfields(M, v, x)
    chi = det3(f.gamma)^(-1 / 3); gt = f.gamma .* chi
    gu = inv3(f.gamma); trK = sum(gu[q] * f.K[q] * (TSIX[q][1] == TSIX[q][2] ? 1 : 2) for q in 1:6)
    At = chi .* (f.K .- f.gamma .* (trK / 3))
    h = 1e-3 * max(norm3(x), 1e-6)
    gtu(y) = (g = trumpetgamma(M, v, y); inv3(g .* det3(g)^(-1 / 3)))
    dgu = ntuple(a -> trumpetdiff(gtu, x, a, h), 3)
    Gt = ntuple(i -> -sum(dgu[j][tsix(i, j)] for j in 1:3), 3)
    (; chi, gt, trK, At, Gt, alpha = f.alpha, beta = f.beta)
end

"""
    torusontrumpet(t::Torus, d) -> nothing or (ρ, p, W, u_i)

The torus's fluid at offset d from its hole on the hole's boosted trumpet (`trumpetfields`): the Fishbone–Moncrief
torus stationary in the hole's rest frame, where the trumpet's time T is Schwarzschild's plus a function of radius, so
its Killing vector is ∂_T and its 4-velocity u = u^t(∂_T + Ω∂_φ), at areal radius R = r + M (`trumpetareal`, not the
puncture's r(1 + M/2r)²); carried to the lab by the inverse boost. Rest-mass density ρ and pressure p; W = αu^t, the
normal observers' Lorentz factor, and u_i, the 4-velocity's covariant spatial part, on the lab's slice. Nothing
outside the torus.
"""
function torusontrumpet(t::Torus, d)
    M = t.M
    _, X = trumpetboost(t.v, d)
    r = norm3(X); r < 1e-9 && return nothing
    R = trumpetareal(M, r)
    R <= t.rcusp && return nothing
    z = dot3(X, t.ez); cyl = X .- t.ez .* z; Rc = norm3(cyl)
    Rc < 1e-9 && return nothing
    s2 = (Rc / r)^2
    lnh = fmlnh0(M, t.ell, R, s2) - t.lnhin
    lnh > 0 || return nothing
    h = exp(lnh); n = 1 / (t.gamma - 1)
    rh = t.rhomax * ((h - 1) / (t.hmax - 1))^n
    p = rh * (h - 1) * (t.gamma - 1) / t.gamma
    # in the rest frame: the static observer's speed round the axis (FM's), so u^T = √(1 + sp²)/√(1 − 2M/R) and
    # u^φ = sp/(R sinθ); ∂_φ is ez × X in the trumpet's isotropic coordinates
    sp = fmspeed(M, t.ell, R, s2)
    uT = sqrt(1 + sp * sp) / sqrt(1 - 2M / R); uphi = sp / (R * sqrt(s2))
    Ur = (uT, (cross3(t.ez, X) .* uphi)...)
    # to the lab: the inverse boost is the boost the other way
    Li, _ = trumpetboost(.-t.v, ZERO3)
    U = ntuple(m -> sum(Li[m][a] * Ur[a] for a in 1:4), 4)
    g4 = trumpetlab4(M, t.v, d)
    ul = ntuple(i -> sum(g4[i+1][a] * U[a] for a in 1:4), 3)
    alpha = trumpetgauge(M, t.v, d)[1]
    (rh, p, alpha * U[1], ul)
end

"""
The stationary gauge of the boosted trumpet at x (offset from its puncture), what the kernel holds its drivers to:
the 1+log ∂_tα = β·∂α − 2α(K − K₀) and the shift ∂_tβ = β·∂β + ¾(Γ̃ − Γ̃₀) − η(β − β₀) give ∂_t = −v·∂ (the trumpet
carried at v, unchanged) with K₀ = K − (β + v)·∂α/2α, Γ̃₀ = Γ̃ + (4/3)(β + v)·∂β and β₀ = β.
"""
function trumpetheld(M, v, x)
    r = norm3(x); r < 1e-6 * M && (x = (1e-6 * M, 0.0, 0.0); r = 1e-6 * M)
    b = trumpetbssn(M, v, x); h = 1e-3 * r
    d = ntuple(a -> trumpetdiff(y -> (gb = trumpetgauge(M, v, y); (gb[1], gb[2]...)), x, a, h), 3)
    w = b.beta .+ v
    K0 = b.trK - sum(w[a] * d[a][1] for a in 1:3) / (2 * b.alpha)
    G0 = ntuple(i -> b.Gt[i] + 4 / 3 * sum(w[a] * d[a][1+i] for a in 1:3), 3)
    K0, G0, b.beta
end

"""
    trumpettemplates(M, v, far) -> [(0, n, h, data, kind)]

A lone moving hole's gauge templates (`trumpetheld`) for the kernel (`templategauge`, mouth 0: read about the hole's
centre in the ramps' fixed block, which `movehole!` keeps with it), out to `far` from it: a near cube ±4M of 129 nodes
(spacing M/16, kind 0: counted to 3M, blended out by 4M) and nested far ones (kind 1) of 97 nodes, ±16M, ±64M, … until
one reaches `far`, each weighed in where the last is weighed out (between 0.75 and 0.95 of its half-width), so that
they sum to one and the spacing grows with the distance as the trumpet's scale does. Held everywhere: a free gauge
beyond the templates (the 1+log there takes the trumpet's lapse to its own slice, ∂_tα ≈ −2M/r²) reached the hole and
let it fall behind (0.7c held to ±8M: from 5.5 M on, to 0.19c by 30 M; to ±20M: from 12 M). Fields K₀, Γ̃₀, β₀ and C
(zero: no join), n³ each.
"""
function trumpettemplates(M, v, far)
    window(r, half) = (t = clamp((r / half - 0.75) / 0.2, 0.0, 1.0); 1 - t * t * t * (10 + t * (6t - 15)))
    # (half-width, nodes, kind, the last one's half-width (0: none), whether it is the outermost)
    cubes = [(4M, 129, 0, 0.0, true)]
    half = 16M; inner = 0.0
    while true
        last = half >= far
        push!(cubes, (half, 97, 1, inner, last))
        last && break
        inner = half; half *= 4
    end
    out = []
    for (half, n, kind, inner, last) in cubes
        weight(r) = kind == 0 ? 1.0 : (last ? 1.0 : window(r, half)) * (inner == 0 ? 1.0 : 1 - window(r, inner))
        h = 2half / (n - 1); n3 = n^3; data = zeros(10 * n3)
        Threads.@threads for idx in 0:n3-1
            i = idx % n; j = (idx ÷ n) % n; k = idx ÷ (n * n)
            d = (i * h - half, j * h - half, k * h - half)
            w = weight(norm3(d)); w > 0 || continue
            K0, G0, B0 = trumpetheld(M, v, d)
            data[idx+1] = w * K0
            for a in 1:3
                data[a*n3+idx+1] = w * G0[a]; data[(3+a)*n3+idx+1] = w * B0[a]
            end
        end
        push!(out, (0, n, h, data, kind))
    end
    out
end
