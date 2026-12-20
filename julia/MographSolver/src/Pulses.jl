# Maintenance pulses (stage 5): ingoing spherical shells of a wormhole's own phantom field, laid in its starting data, that
# reach the throat when it would otherwise start to leave its radius and push it back. Each pulse is mirrored through
# the throat, as the static field φ_s is (+ about mouth A, − about mouth B), so it adds to that field's gradient where the
# two overlap: one sign of amplitude widens the throat on arrival, the other narrows it; the search (searchpulses) picks.

"""
A maintenance pulse of wormhole `wormhole`: an ingoing shell that arrives at the join sphere (radius a) at solver time
`arrival` (α = 1, flat: it starts at R₀ = a + arrival). Profile F(u) = amplitude·a·exp(−((u − R₀)/width)²), cut at 4·width.
"""
struct Pulse
    wormhole::Int; arrival::Float64; amplitude::Float64; width::Float64
end

pulsestart(p::Pulse, m) = m.a + p.arrival

"""
The pulses' field at x: (φ_p, Π̃_p), summed over every pulse and both mouths of its wormhole. About a mouth with sign s
(A +1, B −1): φ_p = s F(ρ)/ρ and Π̃_p = −s F′(ρ)/ρ, the t = 0 values of the ingoing wave s F(ρ + t)/ρ (Π̃ = −∂_t φ).
"""
function pulsefield(ps, at, x)
    phi = 0.0; pit = 0.0
    for p in ps, m in at.mouths
        m.wormhole == p.wormhole || continue
        rho = norm3(x .- m.c); R0 = pulsestart(p, m); u = (rho - R0) / p.width
        (abs(u) > 4 || rho < 1e-12) && continue
        s = m.side == 0 ? 1.0 : -1.0
        F = p.amplitude * m.a * exp(-u^2); dF = -2u / p.width * F
        phi += s * F / rho; pit -= s * dF / rho
    end
    (phi, pit)
end

"The pulses' energy term in the Hamiltonian constraint's source (`extra`): Π̃² (the gradient terms come from the held φ)."
pulseenergy(ps, at, x) = pulsefield(ps, at, x)[2]^2

const PULSE_POINTS = 6          # grid points across a pulse's width 2w, on the coarsest level it crosses on its way in

"""
Why these pulses cannot be laid on these grids (nothing: they can). A pulse is refused if its inner tail (R₀ − 4w) reaches
the join sphere (1.1a); if it has fewer than $PULSE_POINTS points across 2w on the coarsest grid its path crosses (R₀ + 4w
down to 1.1a); if its outer tail (R₀ + 4w) leaves level 0's core (naming the farthest arrival possible at that width); or
if it reaches another mouth.
"""
function pulsecheck(ps, at, gs)
    why = String[]
    level0 = gs.grids[1].map; core = level0 === nothing ? Inf : level0.h * level0.corecells
    dirs = [(i, j, k) ./ sqrt(i^2 + j^2 + k^2) for i in -1:1 for j in -1:1 for k in -1:1 if (i, j, k) != (0, 0, 0)]
    r2(x) = round(x; digits = 2)
    for (n, p) in enumerate(ps)
        name = "pulse $n (arriving at t = $(r2(p.arrival)))"
        own = [m for m in at.mouths if m.wormhole == p.wormhole]
        if isempty(own)
            push!(why, "$name belongs to no wormhole $(p.wormhole)"); continue
        end
        if !(p.width > 0) || p.arrival < 0
            push!(why, "$name needs a positive width and an arrival at or after the start"); continue
        end
        for m in own
            side = m.side == 0 ? "A" : "B"; R0 = pulsestart(p, m); outer = R0 + 4p.width
            if R0 - 4p.width < 1.1m.a
                push!(why, "$name reaches the join sphere of mouth $side (its inner edge, $(r2(R0 - 4p.width)), inside $(r2(1.1m.a))): arrive later or make it narrower")
            end
            room = level0 === nothing ? Inf : minimum(core - abs(m.c[i] - level0.center[i]) for i in 1:3)
            if outer > room
                push!(why, "$name starts beyond level 0's core about mouth $side (it reaches $(r2(outer)), the core $(r2(room))): the farthest arrival possible at width $(r2(p.width)) is $(r2(room - 4p.width - m.a))")
            end
            hmax = 0.0
            for r in range(1.1m.a, max(outer, 1.1m.a), length = 24), d in dirs
                x = m.c .+ r .* d; g = finest(gs, x)
                hmax = max(hmax, g === nothing ? Inf : spacing(g, x))
            end
            if 2p.width < PULSE_POINTS * hmax
                pts = isfinite(hmax) ? r2(2p.width / hmax) : 0.0
                push!(why, "$name has $pts points across its width (2w = $(r2(2p.width))) on the coarsest grid it crosses about mouth $side (h = $(r2(hmax))), at least $PULSE_POINTS needed: widen it or arrive sooner")
            end
            for o in at.mouths
                o === m && continue
                if abs(norm3(o.c .- m.c) - R0) < 4p.width + 1.1o.a
                    push!(why, "$name, laid about mouth $side, reaches the other mouth at $(r2.(o.c)): it would be laid across that mouth's join")
                end
            end
        end
    end
    isempty(why) ? nothing : join(why, "; ")
end
