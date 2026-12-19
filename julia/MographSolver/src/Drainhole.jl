# Mouth mass (stage 3): the Ellis–Bronnikov drainhole, the static massless phantom-field wormhole with mass. With
# r² = s² + a², α(s) = (π/2 − atan(s/a))/a and n² = a² + m²:
#   ds² = −e^{−2mα} dt² + e^{2mα} (ds² + r² dΩ²),   φ = −(n/√4π) α,
# mouth A (s → +∞) has mass m, mouth B (s → −∞) −m e^{mπ/a}, the throat (at s = m) areal radius n e^{mα(m)}, and the
# field changes by P = (n/a)·PERIOD from end to end. In isotropic radius on each side, ρ_A = (s + r)/2 and
# ρ_B = e^{mπ/a}(r − s)/2, so ρ_A ρ_B = ā² with ā = e^{mπ/2a} a/2: the solver's join (equal radii, ψ(x) = (ā/ρ)ψ(Tx))
# holds as it is. m = 0 is the Ellis wormhole, with ā = b/2.

"A wormhole's drainhole: throat radius b, A's mass m, and what follows (see the top of Drainhole.jl)."
struct Drain
    b::Float64; m::Float64; n::Float64; a::Float64; abar::Float64; P::Float64; mB::Float64
end

dhalpha(s, a) = (pi / 2 - atan(s / a)) / a

"The exact drainhole at s: (areal radius, φ, lapse)."
function drainhole(l; m, n)
    a = sqrt(n * n - m * m); al = dhalpha(l, a)
    exp(m * al) * sqrt(l * l + a * a), -n * al / sqrt(4pi), exp(-m * al)
end

"The drainhole with throat (areal) radius b and mouth A's mass m."
function drainholeparams(b, m)
    m == 0 && return Drain(b, 0.0, b, b, b / 2, PERIOD, 0.0)
    g(n) = (a = sqrt(n * n - m * m); n * exp(m * dhalpha(m, a)) - b)
    lo = abs(m) * (1 + 1e-12); hi = b + 2abs(m)
    while g(hi) < 0; hi *= 2; end
    g(lo) < 0 || error("A mouth mass of $m is too large for a throat of radius $b.")
    for _ in 1:200
        mid = (lo + hi) / 2; g(mid) < 0 ? (lo = mid) : (hi = mid)
    end
    n = (lo + hi) / 2; a = sqrt(n * n - m * m)
    Drain(b, m, n, a, exp(m * pi / (2a)) * a / 2, PERIOD * n / a, -m * exp(m * pi / a))
end

"""
ψ and the field about one mouth of a drainhole, at conformal radius ρ on its side (side 0: A, 1: B), each side's
field taken → 0 at its own infinity (so A's runs 0 → −P/2·… and B's is A's plus P), as the Ellis seed is.
"""
function drainholelocal(rho, side, d::Drain)
    a = d.a; m = d.m
    if side == 0
        s = rho - a * a / (4rho)
    else
        q = rho * exp(-m * pi / a); s = -(q - a * a / (4q))
    end
    r = sqrt(s * s + a * a); al = dhalpha(s, a)
    psi = sqrt(exp(m * al) * r / rho)
    phi = -d.n * al / sqrt(4pi) + (side == 0 ? 0.0 : d.P)
    psi, phi
end

"""
The drainhole for a wormhole as asked: A's mass if A has one (B's then follows, and a different asked B is noted),
else B's (A's follows from it).
"""
function drainholefor(w::Wormhole, notes)
    ma, mb = w.mass
    if ma != 0 || mb == 0
        d = drainholeparams(w.b, ma)
        mb != 0 && !isapprox(mb, d.mB; rtol = 1e-6) && push!(notes, "$(w.name): mouth B's mass follows from A's: asked $(upto(mb, 4)), it is $(upto(d.mB, 4)) (a throat held by a massless field has one free mass)")
        return d
    end
    # B only: mB(m) = −m e^{mπ/a} falls as m rises; the family needs m < b/e (the throat closes on a mass of b/e)
    lo = -10.0 * w.b; hi = 0.999 * w.b / exp(1)
    for _ in 1:200
        mid = (lo + hi) / 2; drainholeparams(w.b, mid).mB > mb ? (lo = mid) : (hi = mid)
    end
    d = drainholeparams(w.b, (lo + hi) / 2)
    push!(notes, "$(w.name): mouth A's mass follows from B's: it is $(upto(d.m, 4))")
    d
end

"""
A mouth's mass on the grids: ψ = χ^-¼ averaged over spheres about it (which leaves the other mouths' and bodies'
fields a constant and nothing else, to first order) at ρ = 4a … 10a, fitted to c₀ + M/2ρ + c₂/ρ² + c₃/ρ³.
"""
function mouthmass(s::Solved, f::Field, mouth)
    mc = s.atlas.mouths[mouth]; mu, wt = gausslegendre(8)
    rows = Vector{Float64}[]; ys = Float64[]
    for rho in range(4mc.a, 10mc.a; length = 13)
        acc = 0.0; tot = 0.0
        for (ct, w) in zip(mu, wt), k in 0:15
            st = sqrt(1 - ct * ct); ph = 2pi * (k + 0.5) / 16
            x = mc.c .+ (mc.ex .* (st * cos(ph)) .+ mc.ey .* (st * sin(ph)) .+ mc.ez .* ct) .* rho
            v = something(interp(f, 0, x), NaN); acc += w * v^-0.25; tot += w
        end
        push!(rows, [1.0, 1 / (2rho), 1 / rho^2, 1 / rho^3]); push!(ys, acc / tot)
    end
    A = reduce(vcat, permutedims.(rows))
    (A \ ys)[2]
end
