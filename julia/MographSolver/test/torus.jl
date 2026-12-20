# The solved accretion disk (stage 3, Task 8): a Fishbone–Moncrief torus round a hole, evolved by the solve's fluid.
# The spec's checks: it keeps its shape for ten orbits of its inner edge round a hole at rest, and round one moving at
# 0.7 c; a disk carried through a wormhole is accounted (Review focus 5).

"The density-weighted radius and height and the rest mass of a torus's record, at its first and last entries."
endsof(st) = (first(st), last(st))

@testset "the solved accretion disk" begin
    @testset "the Fishbone–Moncrief torus as set up" begin
        # round a spinless hole, with the maximum at 12M ℓ's potential has its cusp at 7.07M: an inner edge at 8
        hole = MS.Body("hole", 1.0, 0.0, 0.5, (0, 0, 1), (0.0, 0.0, 0.0), (0.0, 0.0, 0.0); torus = (8.0, 12.0, 1e-4))
        @test hole.torus == MS.TorusSpec(8.0, 12.0, 1e-4)
        t = MS.fmtorus(hole, hole.torus)
        @test t.ell ≈ 12^1.5 / 9                                  # Keplerian at the pressure maximum
        @test 17 < t.rout < 17.5                                   # the outer edge, where h is back to 1
        iso(r) = MS.isor(1.0, r)
        # nothing inside the inner edge or on the axis; the densest at the pressure maximum, as asked
        @test MS.torusat(t, (iso(7.9), 0.0, 0.0)) === nothing
        @test MS.torusat(t, (iso(17.6), 0.0, 0.0)) === nothing
        @test MS.torusat(t, (iso(4.5), 0.0, 0.0)) === nothing          # inside the cusp ln h rises again: no torus there
        @test 7.0 < t.rcusp < 7.15
        @test MS.torusat(t, (0.0, 0.0, iso(12.0))) === nothing
        rho, p, w, W = MS.torusat(t, (iso(12.0), 0.0, 0.0))
        @test rho ≈ 1e-4 rtol = 1e-9
        @test all(r -> MS.torusat(t, (iso(r), 0.0, 0.0))[1] < rho, (8.5, 11.0, 13.0, 17.0))
        # it orbits the axis (here +z, counter-clockwise), and at the maximum a static observer sees the circular
        # orbit's speed, √(M/(r − 2M))
        @test w[1] ≈ 0 atol = 1e-12
        @test w[2] > 0
        @test W ≈ sqrt(1 + 1 / (12 - 2) / (1 - 1 / (12 - 2))) rtol = 1e-9
        @test p ≈ rho * (t.hmax - 1) * (1 / 3) / (4 / 3) rtol = 1e-9
        # an inner edge inside the marginally bound orbit, or inside the cusp (it would overflow), is refused
        @test_throws ErrorException MS.fmtorus(hole, MS.TorusSpec(3.5, 12.0, 1e-4))
        @test_throws ErrorException MS.fmtorus(hole, MS.TorusSpec(6.0, 12.0, 1e-4))
        # round a hole moving at 0.7 c: the torus as it is in the hole's rest frame, contracted along the motion
        mv = MS.Body("hole", 1.0, 0.0, 0.5, (0, 0, 1), (0.0, 0.0, 0.0), (0.7, 0.0, 0.0); torus = (8.0, 12.0, 1e-4))
        tm = MS.fmtorus(mv, mv.torus); g = 1 / sqrt(1 - 0.49)
        @test MS.torusat(tm, (iso(12.0) / g, 0.0, 0.0))[1] ≈ 1e-4 rtol = 1e-9
        @test MS.torusat(tm, (0.0, iso(12.0), 0.0))[1] ≈ 1e-4 rtol = 1e-9
        # its Lorentz factor is the boosted one: at (0, r, 0) the fluid moves along −x in the rest frame
        _, _, wm, Wm = MS.torusat(tm, (0.0, iso(12.0), 0.0))
        @test Wm ≈ g * (W - 0.7 * w[2]) rtol = 1e-9
        @test Wm^2 ≈ 1 + MS.dot3(wm, wm) rtol = 1e-9
    end

    @testset "a disk given by its edges: the torus whose outer edge is there" begin
        hole = MS.Body("hole", 2.0, 0.0, 1.0, (0, 0, 1), (0.0, 0.0, 0.0), (0.0, 0.0, 0.0))
        t = MS.fmtorus(hole, MS.TorusSpec(8.0, 12.0, 1e-6))
        rout = t.rout / hole.m
        @test MS.fmouter(8.0, 12.0) ≈ rout rtol = 1e-9
        @test MS.fmrmaxfor(8.0, rout) ≈ 12.0 rtol = 1e-6
        for (rin, ro) in ((8.0, 24.0), (10.0, 40.0), (7.0, 20.0))
            rm = MS.fmrmaxfor(rin, ro)
            @test MS.fmouter(rin, rm) ≈ ro rtol = 1e-6
            @test MS.fmtorus(hole, MS.TorusSpec(rin, rm, 1e-6)).rout ≈ ro * hole.m rtol = 1e-6
        end
    end

    if BACKEND_NAME == "metal"
        draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
        # one orbit of the inner edge (r = 8M: 142M): the fluid there turns at Ω = u^φ/u^t. (Ten, as the spec asks,
        # is past what a solved hole holds its mass for: 10% lost by 300M; John chose one orbit for now, 2026-12-16.)
        function oneorbit(t)
            r = t.rin; sp = MS.fmspeed(t.M, t.ell, r, 1.0)
            ut = sqrt(1 + sp^2) / sqrt(1 - 2t.M / r)                 # dt/dτ of a static observer, times W
            2π / ((sp / r) / ut)
        end
        function keeps(name, v)
            hole = MS.Body("hole", 1.0, 0.0, 0.5, (0, 0, 1), (0.0, 0.0, 0.0), v; torus = (8.0, 12.0, 1e-6))
            T = oneorbit(MS.fmtorus(hole, hole.torus))
            # an orbit is in the disk's own time: a moving hole's film is γ longer (the record is in its rest frame)
            s = MS.solve(BE, FT, [hole], 1.0, T / sqrt(1 - MS.dot3(v, v)), draft())
            @test !s.crashed
            @test length(s.torusstats) == 1
            a, b = endsof(s.torusstats[1])
            @info name orbits_time = T start = a finish = b notes = s.notes
            @test b.t ≈ T rtol = 0.05
            @test abs(b.radius - a.radius) < 0.05 * a.radius
            @test abs(b.height - a.height) < 0.05 * a.height
            @test abs(b.mass + b.outflow - a.mass) < 0.01 * a.mass
        end
        @testset "a torus round a hole at rest keeps its shape for an inner orbit" begin
            keeps("the torus round a hole at rest", (0.0, 0.0, 0.0))
        end
        @testset "a torus round a hole moving at 0.7 c keeps its shape for an inner orbit" begin
            keeps("the torus round a hole at 0.7 c (in its rest frame)", (0.7, 0.0, 0.0))
        end
        @testset "a disk carried through a wormhole is accounted" begin
            # a hole of mass 0.1 with a torus (inner edge 0.8, out to about 1.7) at 0.6 c into mouth A of a wormhole
            # whose throat (b = 12) is wider than the torus: arrived + swallowed by each mouth + left = start
            hole = MS.Body("hole", 0.1, 0.0, 0.05, (1, 0, 0), (-40.0, 0.0, -14.0), (0.0, 0.0, 0.6); torus = (8.0, 12.0, 1e-6))
            s = MS.solve(BE, FT, [hole], 1.0, 40.0, draft(); wormholes = [MS.Wormhole("W", 12, (-40, 0, 0), (40, 0, 0))])
            @test !s.crashed
            acc = s.torusaccount[1]
            @info "the disk through W" acc notes = s.notes
            @test abs(acc.arrived + acc.swallowedA + acc.swallowedB + acc.left + acc.hole - acc.start) < 0.02 * acc.start
            @test acc.arrived > 0.5 * acc.start
            @test any(n -> occursin("hole's torus", n) && occursin("arrived", n), s.notes)
        end
    else
        @info "the solved disk's evolutions: run with MOGRAPH_BACKEND=metal"
    end
end
