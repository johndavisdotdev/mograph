# Bodies, holes and the camera through moving, spinning mouths (stage 3, Task 7). A body that goes in at a moving,
# turning mouth comes out where the map of the mouths as they are then puts it, moving as the map carries it (the map's
# own motion included: v′ = J v + ∂_t T).

"""
The engine tier's account of a test body through mouth A (moving at `va` along z, turning at ω about z, B at rest,
both frames the identity at time 0): followed in A's rest frame through the static Ellis throat with the turning
mouths' shift, carried by the map with A's frame turned to the crossing time, then on through B's side. Returns
(crossing time, exit place, B-side position and velocity as functions of time).
"""
function enginethrough(at0, x0, w0, va, om)
    a = at0.mouths[1].a; cA = at0.mouths[1].c; cB = at0.mouths[2].c; k = a * a     # b²/4 = a²
    psim4(r) = (1 + k / (r * r))^-2
    dpsim4(r) = 4k / (r^3 * (1 + k / (r * r))^3)
    function rhs(at, c, x, u)
        d = x .- c; r = MS.norm3(d); n = d .* (1 / r)
        W = sqrt(1 + psim4(r) * MS.dot3(u, u))
        be = MS.rotshift(at, x)
        du = ntuple(3) do i
            e = MS.axis3(i) .* 1e-6
            dbe = (MS.rotshift(at, x .+ e) .- MS.rotshift(at, x .- e)) .* (1 / 2e-6)
            -dpsim4(r) * n[i] * MS.dot3(u, u) / (2W) + MS.dot3(u, dbe)
        end
        u .* (psim4(r) / W) .- be, du
    end
    function step(at, c, x, u, h)
        k1 = rhs(at, c, x, u); k2 = rhs(at, c, x .+ k1[1] .* (h / 2), u .+ k1[2] .* (h / 2))
        k3 = rhs(at, c, x .+ k2[1] .* (h / 2), u .+ k2[2] .* (h / 2)); k4 = rhs(at, c, x .+ k3[1] .* h, u .+ k3[2] .* h)
        x .+ (k1[1] .+ k2[1] .* 2 .+ k3[1] .* 2 .+ k4[1]) .* (h / 6), u .+ (k1[2] .+ k2[2] .* 2 .+ k3[2] .* 2 .+ k4[2]) .* (h / 6)
    end
    # into A's rest frame (A at cA there): the event (0, x0) and the velocity w0 (a coordinate velocity, as the solve
    # takes a test body's: the lab's observers measure ψ² w0 there)
    v = va[3]; g = 1 / sqrt(1 - v * v); d0 = x0 .- cA
    w0 = w0 .* (1 + k / MS.dot3(d0, d0))
    t = g * (0 - v * d0[3]); x = cA .+ (d0[1], d0[2], g * d0[3])
    wz = (w0[3] - v) / (1 - w0[3] * v); wt = (w0[1], w0[2]) .* (1 / (g * (1 - w0[3] * v)))
    w = (wt[1], wt[2], wz); G = 1 / sqrt(1 - MS.dot3(w, w))
    u = w .* (G * sqrt(1 / psim4(MS.norm3(x .- cA))))                    # covariant: ψ² Γ w
    h = 0.002
    while MS.norm3(x .- cA) > a
        xn, un = step(at0, cA, x, u, h)
        if MS.norm3(xn .- cA) <= a                                       # end the step on the sphere
            lo = 0.0; hi = h
            for _ in 1:40
                mid = (lo + hi) / 2; xm, _ = step(at0, cA, x, u, mid)
                MS.norm3(xm .- cA) > a ? (lo = mid) : (hi = mid)
            end
            x, u = step(at0, cA, x, u, hi); t += hi; break
        end
        x, u = xn, un; t += h
    end
    dc = x .- cA
    tc = g * (t + v * dc[3])                                             # the crossing, on the lab's clock
    th = om[3] * tc; R(p) = (cos(th) * p[1] + sin(th) * p[2], -sin(th) * p[1] + cos(th) * p[2], p[3])   # F_Aᵀ at tc
    n = dc .* (1 / MS.norm3(dc))
    refl(p) = p .- n .* (2 * MS.dot3(n, p))
    xo = cB .- R(dc); uo = R(refl(u)) .* -1.0                           # J at ρ = a: −F_B F_Aᵀ (1 − 2nnᵀ), orthogonal
    # on through B's side (at rest: its frame, the lab's)
    track = [(tc, xo, rhs(at0, cB, xo, uo)[1])]; x, u, tt = xo, uo, tc
    for _ in 1:3000
        x, u = step(at0, cB, x, u, h); tt += h
        push!(track, (tt, x, rhs(at0, cB, x, u)[1]))
    end
    tc, xo, track
end

@testset "bodies through moving, spinning mouths" begin
    if BACKEND_NAME == "metal"
        draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
        @testset "a test body through a spinning, moving wormhole as in the engine tier" begin
            # mouth A moves at 0.05 c along z and turns at 0.02 rad per unit about z (its throat spins with it); a test
            # body 4 behind it and 0.4 off its axis, at 0.5 c, catches it up and goes through at about t = 7.5 (A has
            # turned 9° by then: where it comes out of B turns with it, 0.04 off the plane it went in by). Not faster:
            # a turning throat inflates as ω², which the engine tier's static throat does not (at 0.05 the exit
            # direction is 4.6° off the engine's, 1.6° at 0.02, 0.9° still — ledger, Task 7)
            om = (0.0, 0.0, 0.02); va = (0.0, 0.0, 0.05)
            wh = MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); va = va, omegaa = om)
            x0 = (-39.6, 0.0, -4.0); w0 = (0.0, 0.0, 0.5)
            s = MS.solve(BE, FT, [MS.Body("probe", 0, 0, 0.05, (0, 0, 1), x0, w0)], 1.0, 10.0, draft(); wormholes = [wh])
            @test !s.crashed
            @test any(e -> occursin("probe went through W", e), s.events)
            m1 = s.snapmouths[1]; a = m1[1].a
            at0 = MS.Atlas([MS.MouthCut(m1[1].c, MS.ZERO3, (1.0, 0, 0), (0, 1.0, 0), (0, 0, 1.0), a, m1[1].ain, m1[1].depth, 1, 0, om),
                            MS.MouthCut(m1[2].c, MS.ZERO3, (1.0, 0, 0), (0, 1.0, 0), (0, 0, 1.0), a, m1[2].ain, m1[2].depth, 1, 1, MS.ZERO3)])
            tc, xo, track = enginethrough(at0, x0, w0, va, om)
            # the solve's: the first sample after it went through, taken back along its velocity to B's sphere
            k = findfirst(c -> c[1] >= 1, s.c)
            @test k !== nothing
            xk = s.s[k][1].x; vk = s.s[k][1].v; cB = s.atlas.mouths[2].c
            dd = xk .- cB; q = MS.dot3(dd, vk); vv = MS.dot3(vk, vk)
            tau = (q - sqrt(max(q * q - vv * (MS.dot3(dd, dd) - a * a), 0.0))) / vv
            ts = s.t[k] - tau; es = xk .- vk .* tau
            ref = track[argmin([MS.norm3(r[2] .- xk) for r in track])]     # the reference where the solve's body is
            ang = acosd(clamp(MS.dot3(MS.unit3(vk), MS.unit3(ref[3])), -1, 1))
            @info "through the moving, turning mouth" solve_time = ts engine_time = tc solve_exit = es engine_exit = xo direction_error = ang
            # (and the mouths as the solve had them at any moment, for the camera's path: a snapshot's, advanced)
            k2 = length(s.snapt) ÷ 2; tm = (s.snapt[k2] + s.snapt[k2+1]) / 2
            @test MS.mouthswhen(s, s.snapt[k2]) == s.snapmouths[k2]
            @test MS.mouthswhen(s, tm) == [MS.advancemouth(m, tm - s.snapt[k2]) for m in s.snapmouths[k2]]
            @test abs(ts - tc) < 0.05 * tc
            @test MS.norm3(es .- xo) < 0.05 * 2
            @test ang < 3
        end
        @testset "a small hole through a spinning wormhole" begin
            # a hole of mass 0.1 at 0.8 c along mouth A's axis, 2.05 behind it (the closest a hole may start), the
            # throat spinning as one (χ = 0.05 seen from each side): it goes through, or the throat closes on it (it
            # traps at about 2.5 and the hole reaches it at about 3.2); the events say which, once. (Not spina = spinb: with these frames that is the winding pair, whose starting data are
            # far from the constraints — ledger, Task 7)
            hole = MS.Body("hole", 0.1, 0.0, 0.05, (0, 0, 1), (-40.0, 0.0, -2.05), (0.0, 0.0, 0.8))
            s = MS.solve(BE, FT, [hole], 1.0, 4.0, draft(); wormholes = [MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); spina = 0.05, spinb = -0.05)])
            through = count(e -> occursin("hole went through W", e), s.events)
            caught = count(e -> occursin("hole entered W's collapsing throat", e) || occursin("hole fell into the black hole left at mouth", e), s.events)
            @info "the hole" through caught at_end = s.bodies[1].x swallowed = s.bodies[1].swallowed severed = s.atlas.severed
            foreach(e -> println("  event: ", e), s.events)
            @test through + caught == 1
            @test !isempty(s.throats[1])
        end
    else
        @info "bodies through moving mouths: run with MOGRAPH_BACKEND=metal"
    end
end
