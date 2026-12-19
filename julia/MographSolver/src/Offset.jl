# Time offset (stage 3): the tilted slice. The engine tier's convention: a ray or body going in at mouth A comes out of
# mouth B Δ film seconds later. The join is simultaneous in solver time, so the offset goes into the starting slice:
# film time 0 near A and far away, film time Δ in a ball round B (radius R), and a ramp between, f(x) = cΔ(1 − q(s)),
# s = (|x − c_B| − R)/L, q a smooth step (C², so K_ij has no kinks; e = 0.5: it bends over its whole length) with
# steepest slope 1/(1 − e) = 2, and L = 2 c|Δ| / 0.5, so |∇f| ≤ 0.5: light outruns the ramp twice over. (A steeper ramp,
# |∇f| up to 0.89 bending over a tenth of its length, is a slice boosted to 0.9 c whose bends the refinement levels
# round mouth B cannot hold: it went unstable within one time unit.) The ramp starts R = max(L, mouth B's box) from B: its curvature
# (~|∇f|/r) is then small and spans many of the coarse grid's nodes. Film time at a place is (solver time + f(x))/c.
#
# Near each mouth f is flat and the slice is stage 2's static data. In the ramp it is the slice T = t − f(x) of that
# static space (lapse 1, no shift; t − f, so that what goes in at A comes out of B Δ later): γ = h − ∂f∂f, β_i = ∂_i f,
# α = √(1 + |∂f|²_γ), and ∂_tγ = 0 gives K_ij = D_iD_j f/α (D of γ); the static field, ∂_tφ = 0, has Π = β·∂φ/α =
# γ^ij ∂_j f ∂_i φ/α (it had the other sign until 2026-12-15: the vacuum constraints cannot tell, the momentum
# constraint with the field can). These satisfy the constraints wherever h
# and φ satisfy them as static data. Mouths closer than c|Δ| make a time machine at once (a signal round the outside
# would beat the throat's Δ); the solve refuses those, and any too close to fit the two balls and the ramp.

const OFFSET_E = 0.5
const OFFSET_SLOPE = 0.5          # the ramp's steepest |∇f|

struct OffsetSlice
    wormhole::Int
    cB::V3; R::Float64; RA::Float64; L::Float64; fB::Float64; delta::Float64
end

"A mouth's ball for the offset: f is flat over its finest box and the joins' donors."
offsetball(m::MouthCut) = 1.25 * mouthbox(m)

"The offset slice of wormhole `wi` (nothing without an offset); `c`: light speed (units per film second)."
offsetslice(w::Wormhole, at::Atlas, wi, c) = offsetslice(w, at.mouths, wi, c)
function offsetslice(w::Wormhole, mouths::Vector{MouthCut}, wi, c)
    w.offset == 0 && return nothing
    mA = mouths[2wi-1]; mB = mouths[2wi]
    L = c * abs(w.offset) / ((1 - OFFSET_E) * OFFSET_SLOPE)
    OffsetSlice(wi, mB.c, max(offsetball(mB), L), offsetball(mA), L, c * w.offset, w.offset)
end

"Why the offset cannot be solved (a time machine from the start, or no room for the ramp), or nothing."
offsetrefusal(w::Wormhole, at::Atlas, wi, c) = offsetrefusal(w, at.mouths, wi, c)
function offsetrefusal(w::Wormhole, mouths::Vector{MouthCut}, wi, c)
    o = offsetslice(w, mouths, wi, c); o === nothing && return nothing
    d = norm3(mouths[2wi-1].c .- o.cB)
    need = o.RA + o.R + o.L
    d >= need && return nothing
    what = d < c * abs(w.offset) ? "is a time machine at film time 0" :
           "is too near to being a time machine at film time 0 for the starting slice to turn from one mouth's time to the other's slower than light"
    "$(w.name) $what: its mouths are $(upto(d, 3)) apart, and with an offset of $(upto(w.offset, 3)) film seconds (light goes $(upto(c * abs(w.offset), 3)) in that) a signal going round the outside comes back close to or before when it went through. From a time machine the equations have no single answer: move the mouths at least $(upto(need, 3)) apart, or make the offset smaller."
end

"""
The step q(s) and its first two derivatives (0 below 0, 1 above 1, slope at most 1/(1 − e)): slope k(3u² − 2u³), u =
s/e, rising over the first e, constant k between, falling the same way over the last e (C²).
"""
function offsetq(s)
    e = OFFSET_E; k = 1 / (1 - e)
    s <= 0 && return 0.0, 0.0, 0.0
    s >= 1 && return 1.0, 0.0, 0.0
    up(u) = (k * e * (u^3 - u^4 / 2), k * (3u^2 - 2u^3), k / e * (6u - 6u^2))
    s < e && return up(s / e)
    if s > 1 - e
        a, b, c = up((1 - s) / e); return 1 - a, b, -c
    end
    k * (s - e / 2), k, 0.0
end

"f, ∂f and ∂∂f (6, xx xy xz yy yz zz) at x."
function offsetf(o::OffsetSlice, x)
    d = x .- o.cB; r = norm3(d)
    (r <= o.R || r >= o.R + o.L) && return (r <= o.R ? o.fB : 0.0), ZERO3, ZERO6
    q, q1, q2 = offsetq((r - o.R) / o.L); n = d ./ r
    g1 = -o.fB * q1 / o.L; g2 = -o.fB * q2 / o.L^2
    o.fB * (1 - q), n .* g1, ntuple(k -> (i = PA[k]; j = PB[k]; g2 * n[i] * n[j] + g1 * ((i == j ? 1.0 : 0.0) - n[i] * n[j]) / r), 6)
end

"Film time at x when the solver's time there is T (solver units), light speed c."
filmtimeat(o::Union{Nothing,OffsetSlice}, x, T, c) = (T + (o === nothing ? 0.0 : offsetf(o, x)[1])) / c

"Where a body at x with velocity v (units of c) at film time 0 is on the starting slice (moved by its velocity × f)."
offsetplace(o::Union{Nothing,OffsetSlice}, x, v) = o === nothing ? V3(x) : V3(x .+ v .* offsetf(o, x)[1])

sym3(a) = ((a[1], a[2], a[3]), (a[2], a[4], a[5]), (a[3], a[5], a[6]))
function inv3sym(a)
    xx, xy, xz, yy, yz, zz = a
    c11 = yy * zz - yz * yz; c12 = xz * yz - xy * zz; c13 = xy * yz - xz * yy
    det = xx * c11 + xy * c12 + xz * c13
    (c11 / det, c12 / det, c13 / det, (xx * zz - xz * xz) / det, (xy * xz - xx * yz) / det, (xx * yy - xy * xy) / det), det
end

"""
The tilted slice's BSSN values at x where the ramp runs: (χ, γ̃ (6), K, Ã (6), Γ̃ (3), Π) from the static data's
conformal factor `psi` (a function, ψ⁴δ the static metric h), its K_ij from the mouths' and holes' curvature already
there (`Kst`, 6, lower) and the static field's gradient `dphi`. Nothing where f is flat.
"""
tiltedslice(o::OffsetSlice, x, psi, Kst, dphi; h = 1e-3) = tiltedslice(y -> offsetf(o, y), x, psi, Kst, dphi; h)

# `ff(y)` gives (f, ∂f, ∂∂f) of any tilt (a time offset's ramp, a moving mouth's slice). Also returns the stationary
# lapse √(1 + |∂f|²) and shift β^i = γ^ij∂_jf (the gauge in which the tilted static data stand still).
function tiltedslice(ff::Function, x, psi, Kst, dphi; h = 1e-3)
    _, df, ddf = ff(x)
    df == ZERO3 && return nothing
    gam(y) = (p4 = psi(y)^4; g = ff(y)[2]; ntuple(k -> (PA[k] == PB[k] ? p4 : 0.0) - g[PA[k]] * g[PB[k]], 6))
    G = gam(x); Gi, det = inv3sym(G)
    (det > 0 && G[1] > 0 && G[1] * G[4] - G[2]^2 > 0) || return nothing    # a tilt this steep is no slice here (deep in a join)
    # Christoffels of γ by differences, and D_iD_j f
    dG = ntuple(a -> (dx = ntuple(i -> i == a ? h : 0.0, 3); (gam(x .+ dx) .- gam(x .- dx)) ./ 2h), 3)
    S = sym3; Gl = S(G); Gu = S(Gi)
    chr(k, i, j) = sum(Gu[k][l] * (S(dG[i])[l][j] + S(dG[j])[l][i] - S(dG[l])[i][j]) / 2 for l in 1:3)
    sq = sum(Gu[i][j] * df[i] * df[j] for i in 1:3, j in 1:3)           # |∂f|²_γ = β·β
    al = sqrt(1 + sq)
    K = ntuple(k -> (i = PA[k]; j = PB[k]; Kst[k] + (ddf[k] - sum(chr(l, i, j) * df[l] for l in 1:3)) / al), 6)
    trK = sum((PA[k] == PB[k] ? 1 : 2) * Gi[k] * K[k] for k in 1:6)
    chi = det^(-1 / 3)
    gt = G .* chi
    At = ntuple(k -> chi * (K[k] - G[k] * trK / 3), 6)
    # Γ̃^i = −∂_j γ̃^ij
    function gtu(y)
        gi, dd = inv3sym(gam(y)); gi .* dd^(1 / 3)
    end
    Gt = ntuple(i -> -sum(begin
        dx = ntuple(q -> q == j ? h : 0.0, 3); up = S(gtu(x .+ dx)); dn = S(gtu(x .- dx)); (up[i][j] - dn[i][j]) / 2h
    end for j in 1:3), 3)
    be = ntuple(i -> sum(Gu[i][j] * df[j] for j in 1:3), 3)
    Pi = sum(be[i] * dphi[i] for i in 1:3) / al
    chi, gt, trK, At, Gt, Pi, al, be
end
