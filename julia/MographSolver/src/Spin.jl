# Spinning mouths (stage 3). A mouth's spin is Bowen–York spin curvature about its centre, Ā^ij = (3/ρ³)(ε^ikl S_k n_l n^j +
# ε^jkl S_k n_l n^i): divergence-free, so it needs no source. Through the join (`withimages`) the term about one mouth
# becomes a spin term about the other with the opposite sign, so with S_m = χ_m b²/4 ez_m and χ_B = −χ_A each mouth's
# term and the other's image add to J_m = χ_m b²/2 about each. In vacuum the throat cannot do otherwise: the
# angular momentum flowing in through one mouth flows out through the other (outward from each, J_B = −J_A). Any
# other pair of spins needs matter in the throat that carries angular momentum (Task 4).

"""
Each mouth's spin vector S (a 3-vector, in the outer chart) for the wormholes' asked spins χ per side (`chis`: per
wormhole (χ_A, χ_B)) and throat radii `bs`. The spin terms with their images give J_A = 2s = −J_B (s = S_A·ez_A =
−S_B·ez_B), so they carry the difference: s = (J_A − J_B)/4, J = χ b²/2. The sum, if any, is the winding pair's
(Winding.jl), which the solve sizes and then corrects s for.
"""
function mouthspins(at::Atlas, chis, bs)
    map(at.mouths) do m
        ca, cb = chis[m.wormhole]
        s = (ca - cb) * bs[m.wormhole]^2 / 8
        m.ez .* (m.side == 0 ? s : -s)
    end
end

"The mouths' spin curvature at x (no images; `withimages` adds them). (Kept inside the mouths too: coarser levels read
those nodes, and cutting the term off there doubled the violation the evolution makes.)"
spinabar(at::Atlas, S, x) = foldl((A, (m, s)) -> s == ZERO3 ? A : addby(A, x .- m.c, ZERO3, s), zip(at.mouths, S); init = ZERO6)

"""
ADM angular momentum about `c` of the curvature `abar(x)` on the coordinate sphere of radius r (flat-space surface
integral J_i = (1/8π) ∮ ε_ijk x^j Ā^kl n_l dA, x measured from c; Ā falls off fast enough that it is exact for
Bowen–York terms).
"""
function admangular(abar, c, r; nt = 24, np = 48)
    mu, wt = gausslegendre(nt); J = ZERO3
    for (ct, w) in zip(mu, wt), k in 0:np-1
        st = sqrt(1 - ct * ct); ph = 2pi * (k + 0.5) / np
        n = (st * cos(ph), st * sin(ph), ct); x = n .* r
        A = abar(c .+ x)
        An = (A[1] * n[1] + A[2] * n[2] + A[3] * n[3], A[2] * n[1] + A[4] * n[2] + A[5] * n[3], A[3] * n[1] + A[5] * n[2] + A[6] * n[3])
        J = J .+ cross3(x, An) .* (w * (2pi / np) * r * r)
    end
    J ./ (8pi)
end

"""
The angular momentum about mouth m's axis inside the coordinate sphere of radius ρ about it, from the evolved
curvature: J = (1/8π) ∮ K_ij φ^i n^j dA, with the physical K_ij = Ã_ij/χ, n^j = χ^½ n̂^j and dA = χ⁻¹ ρ² dΩ, so that
the integrand is Ã_ij φ^i n̂^j χ^-3/2 (φ·n = 0 drops K's trace). In slow rotation this fixes how fast frames are
dragged there: ω = 2J/r³ (r the areal radius), the engine tier's Lense–Thirring rate. Gauge-invariant, unlike the
shift, which the Gamma-driver grows from zero.
"""
function enclosedspin(s::Solved, f::Field, m, rho; nt = 16, np = 32)
    mc = s.atlas.mouths[m]; mu, wt = gausslegendre(nt); J = 0.0
    for (ct, w) in zip(mu, wt), k in 0:np-1
        st = sqrt(1 - ct * ct); ph = 2pi * (k + 0.5) / np
        n = mc.ex .* (st * cos(ph)) .+ mc.ey .* (st * sin(ph)) .+ mc.ez .* ct
        x = mc.c .+ n .* rho; phi = cross3(mc.ez, n .* rho)
        chi = something(interp(f, 0, x), NaN)
        A = ntuple(q -> something(interp(f, 7 + q, x), NaN), 6)
        An = (A[1] * n[1] + A[2] * n[2] + A[3] * n[3], A[2] * n[1] + A[4] * n[2] + A[5] * n[3], A[3] * n[1] + A[5] * n[2] + A[6] * n[3])
        J += dot3(phi, An) * chi^-1.5 * w * (2pi / np) * rho * rho
    end
    J / (8pi)
end
