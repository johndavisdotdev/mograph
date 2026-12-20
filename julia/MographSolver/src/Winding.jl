# Unequal spins (stage 3): the winding pair. In vacuum a throat passes angular momentum through: outward about each
# mouth's own axis, J_A + J_B = 0 (Spin.jl). Any other pair of spins needs matter in the throat carrying the rest,
# L = J_A + J_B: two more components of the phantom field, rotating,
#   φ₁ + iφ₂ = ε f(σ) sinθ e^{i(ϕ − ωt)},   f = exp(−σ²/w²),  σ = ln(ρ/ā)   (θ, ϕ about the mouth's own axis),
# which is even in σ, so one formula about each mouth is the same field through the join once mouth B's carries a
# minus sign (the join takes a point to the opposite point of the other sphere: sinθ e^{iϕ} changes sign). With
# Π = −∂_tφ/α at t = 0 and the conformal scaling Π = Π̃ψ⁻² (so that the pair's energy enters the Hamiltonian
# constraint as π(Π̃² + |∂φ|²)ψ, which damps, as the field's gradient does), Π̃₁ + iΠ̃₂ = iω(φ₁ + iφ₂), and the pair's
# angular momentum about the axis is L = −ω ∫ψ⁴|φ₁ + iφ₂|² d³x (a phantom's momentum density is −Π∂φ). Being massless
# it is expected to radiate away within about a light-crossing time; stage 3 reports how long the difference lasts.

const PAIRWIDTH = 0.5           # w, in σ = ln(ρ/ā)

mutable struct WindingPair
    wormhole::Int
    eps::Float64; omega::Float64; L::Float64
    JA::Float64; JB::Float64    # what is asked of each mouth (outward, about its own axis)
end

"The pair (φ₁, Π̃₁, φ₂, Π̃₂) at x in the outer chart (each mouth's formula near it; zero far from both)."
function pairfield(wp::WindingPair, at::Atlas, x)
    f1 = 0.0; f2 = 0.0
    for m in at.mouths
        m.wormhole == wp.wormhole || continue
        d = x .- m.c; rho = norm3(d); rho < 1e-9 && continue
        sg = log(rho / m.a); abs(sg) > 4PAIRWIDTH && continue
        amp = wp.eps * exp(-(sg / PAIRWIDTH)^2) / rho * (m.side == 0 ? 1.0 : -1.0)
        f1 += amp * dot3(d, m.ex); f2 += amp * dot3(d, m.ey)
    end
    f1, -wp.omega * f2, f2, wp.omega * f1
end

"""
The pair's angular momentum about its throat's axis, L = −ω ∫ψ⁴(φ₁² + φ₂²) d³x over both sides (ρ ≥ ā about each
mouth), with ψ the conformal factor given.
"""
function pairangular(wp::WindingPair, at::Atlas, psi; nr = 48, nt = 16, np = 32)
    mu, wt = gausslegendre(nt); xr, wr = gausslegendre(nr); L = 0.0
    for m in at.mouths
        m.wormhole == wp.wormhole || continue
        smax = 4PAIRWIDTH
        for (xs, ws) in zip(xr, wr)
            sg = smax * (xs + 1) / 2; rho = m.a * exp(sg); jac = smax / 2 * rho          # dρ = ρ dσ
            for (ct, w) in zip(mu, wt), k in 0:np-1
                st = sqrt(1 - ct * ct); ph = 2pi * (k + 0.5) / np
                x = m.c .+ (m.ex .* (st * cos(ph)) .+ m.ey .* (st * sin(ph)) .+ m.ez .* ct) .* rho
                q = pairfield(wp, at, x)
                L += -wp.omega * psi(x)^4 * (q[1]^2 + q[3]^2) * rho^2 * jac * ws * w * (2pi / np)
            end
        end
    end
    L
end

"""
The winding pair a wormhole needs for its asked spins (nothing when spin B = −spin A: the throat passes the angular
momentum through by itself), sized so that it carries L = J_A + J_B with the conformal factor `psi`.
"""
function windingfor(w::Wormhole, at::Atlas, wi, psi)
    w.spin[1] == -w.spin[2] && return nothing
    JA = w.spin[1] * w.b^2 / 2; JB = w.spin[2] * w.b^2 / 2; L = JA + JB
    abar = at.mouths[2wi-1].a
    wp = WindingPair(wi, 1.0, -sign(L) / abar, L, JA, JB)
    unit = pairangular(wp, at, psi)
    wp.eps = sqrt(L / unit)
    wp
end

"The pair's energy in the Hamiltonian constraint, Π̃₁² + Π̃₂² + |∂φ₁|² + |∂φ₂|² (∇²ψ gains π times this times ψ)."
function pairenergy(wp::WindingPair, at::Atlas, x; h = 1e-4)
    q = pairfield(wp, at, x); e = q[2]^2 + q[4]^2
    for a in 1:3
        dx = ntuple(i -> i == a ? h : 0.0, 3)
        qp = pairfield(wp, at, x .+ dx); qm = pairfield(wp, at, x .- dx)
        e += ((qp[1] - qm[1]) / 2h)^2 + ((qp[3] - qm[3]) / 2h)^2
    end
    e
end

"The pair's source for the momentum constraint in the conformal form, 8π ψ⁶S_j = −8π ψ⁴ (Π̃₁∂_jφ₁ + Π̃₂∂_jφ₂)."
function pairmomentum(wp::WindingPair, at::Atlas, x, psi; h = 1e-4)
    q = pairfield(wp, at, x); (q[2] == 0 && q[4] == 0) && return ZERO3
    p4 = psi^4
    ntuple(3) do a
        dx = ntuple(i -> i == a ? h : 0.0, 3)
        qp = pairfield(wp, at, x .+ dx); qm = pairfield(wp, at, x .- dx)
        -8pi * p4 * (q[2] * (qp[1] - qm[1]) + q[4] * (qp[3] - qm[3])) / 2h
    end
end
