# The solve's driver: a small solve end to end, and its bookkeeping.

@testset "the solve" begin
    @testset "numbers in notes are written as the C# solver writes them" begin
        @test MS.upto(0.6667, 3) == "0.667" && MS.upto(16.0, 1) == "16" && MS.upto(0.5, 3) == "0.5" && MS.upto(60.2, 0) == "60"
        @test MS.fixed(1.00723, 4) == "1.0072"
        @test MS.sci(9.84e-6) == "9.8e-6" && MS.sci(1.6272e-5, 2; trim = true) == "1.63e-5" && MS.sci(3.0e-4, 2; trim = true) == "3e-4" && MS.sci(12345.0) == "1.2e4"
    end

    @testset "a hole that lives long in the film is resolved finer, and a very long film is noted" begin
        hole(m, v = (0.0, 0.0, 0.0)) = MS.Body("h", m, 0, 0.5m, (0, 0, 1), (0.0, 0.0, 0.0), v)
        res(qh, holes, tend; tori = false) = (notes = String[]; (MS.holepoints(qh, holes, tend, tori, notes), notes))
        # short: as asked
        @test res(6.0, [hole(1.0)], 90.0) == (6.0, String[])
        # past 100 of its masses: 15, with a note saying why
        qh, notes = res(6.0, [hole(1.0)], 120.0)
        @test qh == 15.0 && length(notes) == 1 && occursin("100 of its masses", notes[1])
        # it is the lightest hole's mass that counts: a hole of mass 0.1 for 12 time units is 120 of its masses
        @test res(9.0, [hole(1.0), hole(0.1)], 12.0)[1] == 15.0
        # more than asked is kept
        @test res(20.0, [hole(1.0)], 120.0) == (20.0, String[])
        # past 150: the mass loss is noted too, with the measured numbers
        qh, notes = res(15.0, [hole(1.0)], 200.0)
        @test qh == 15.0 && length(notes) == 1 && occursin("150 of its masses", notes[1]) && occursin("10%", notes[1])
        # the earlier rules still hold: far travel, and a solved disk
        @test res(6.0, [hole(1.0, (0.5, 0.0, 0.0))], 30.0)[1] == 7.5
        @test res(6.0, [hole(1.0, (0.5, 0.0, 0.0))], 70.0)[1] == 15.0
        @test res(6.0, [hole(1.0)], 10.0; tori = true)[1] == 15.0
        # no hole: as asked, no notes
        @test res(6.0, MS.Body[], 500.0) == (6.0, String[])
    end

    @testset "what a body is" begin
        @test MS.Body("h", 1, 0, 0.5, (0, 0, 1), (0, 0, 0), (0, 0, 0)).kind == MS.HOLE
        @test MS.Body("s", 0.2, 0, 3, (0, 0, 1), (0, 0, 0), (0, 0, 0)).kind == MS.STAR
        @test MS.Body("t", 0, 0, 0.1, (0, 0, 1), (0, 0, 0), (0, 0, 0)).kind == MS.TEST
        fast = MS.Body("f", 1, 2.0, 0.5, (0, 0, 2), (0, 0, 0), (3, 0, 0))
        @test fast.v == (0.95, 0.0, 0.0) && fast.spin == 0.95 && fast.ez == (0.0, 0.0, 1.0)
    end

    @testset "samples between the recorded times" begin
        s = MS.Solved([MS.Body("h", 1, 0, 0.5, (0, 0, 1), (0, 0, 0), (0, 0, 0))], 10.0)
        for (t, x) in ((0.0, 0.0), (1.0, 2.0), (2.0, 3.0))
            push!(s.t, t); push!(s.s, [MS.BodySample((x, 0.0, 0.0), (10.0, 0.0, 0.0), 1.0, t / 10, false)]); push!(s.c, [0])
        end
        @test MS.sampleat(s, 1, -1.0).x[1] == 0 && MS.sampleat(s, 1, 0.5).x[1] ≈ 1 && MS.sampleat(s, 1, 1.5).x[1] ≈ 2.5
        @test MS.sampleat(s, 1, 4.0).x[1] ≈ 3 + 10 * (2 / 10)          # coasting on at its last velocity (per film second)
    end

    @testset "a hole at rest with a test body near it, on one grid" begin
        bodies = [MS.Body("h", 1, 0, 0.5, (0, 0, 1), (0, 0, 0), (0, 0, 0)), MS.Body("t", 0, 0, 0.1, (0, 0, 1), (6, 0, 0), (0, 0, 0))]
        said = Tuple{Float64,String}[]
        s = MS.solve(BE, FT, bodies, 10, 0.1, MS.SolveOptions(n = 64, holepoints = 3, starpoints = 3); progress = (f, n) -> push!(said, (f, n)))
        @test !s.crashed && s.endt ≈ 1 && s.levels == 0 && s.gridcount == 1
        @test s.hamend < 3 * s.hamstart && isfinite(s.hamend)
        @test length(s.t) == s.syncs + 1 && s.t[end] ≈ 1
        @test sqrt(sum(abs2, s.s[end][1].x)) < 1e-3                        # the hole stays put
        fall = s.s[end][2].x[1] - 6                                          # the test body starts to fall: −M t²/2r² to first order
        @test -0.03 < fall < -0.005 && abs(s.s[end][2].x[2]) < 1e-6
        @test s.s[end][2].propertime < 0.1 && s.s[end][2].propertime > 0.07   # its clock runs slow
        @test s.horizons[1] !== nothing && isapprox(s.horizons[1].mass, 1; rtol = 0.05)
        @test length(s.snaps) >= 2 && length(s.snaps[1]) == 10 * s.snapn^3 && s.snapt[end] ≈ 1
        @test s.snaps[1][1] ≈ 1 atol = 0.1                                   # the lapse far out
        @test said[1] == (0.0, "initial data") && said[end][1] ≈ 1
        @test any(startswith("grid 64³"), s.notes) && occursin("Solved 0.1 s of film", s.summary)
        @test s.field === nothing
    end

    @testset "no massive body: nothing to solve" begin
        @test MS.solve(BE, FT, [MS.Body("t", 0, 0, 0.1, (0, 0, 1), (6, 0, 0), (0, 0, 0))], 10, 0.1, MS.SolveOptions(n = 64, holepoints = 3, starpoints = 3)) === nothing
    end
end
