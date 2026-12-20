# A solve saved to a file and read back: everything a render reads, the same.

@testset "a saved solve" begin
    bodies = [MS.Body("h", 1, 0, 0.5, (0, 0, 1), (0, 0, 0), (0, 0, 0)), MS.Body("t", 0, 0, 0.1, (0, 0, 1), (6, 0, 0), (0, 0, 0))]
    bodies[2].thrust = t -> (0.0, 0.0, 0.0)                     # a host's function: it is not saved
    s = MS.solve(BE, FT, bodies, 10, 0.1, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 6, levels = 2, boxn = 32))
    @test s !== nothing && !s.crashed && !isempty(s.boxsnaps[end])
    l0 = MS.lightdata(s, 0.05; maxslices = 8)
    header0 = copy(l0[1]); data0 = copy(l0[2])
    path = tempname() * ".mgsolve"
    try
        MS.savesolved(path, s, "scene A")

        @testset "read back: the same record" begin
            r = MS.loadsolved(path, "scene A")
            @test r.summary == s.summary && r.events == s.events && r.notes == s.notes && r.boxhistory == s.boxhistory
            @test r.endt == s.endt && r.crashed == s.crashed && r.hamstart == s.hamstart && r.hamend == s.hamend
            @test r.snapt == s.snapt && r.snaps == s.snaps && length(r.boxsnaps) == length(s.boxsnaps)
            @test all(a.data == b.data && a.origin == b.origin && a.ns == b.ns for (x, y) in zip(r.boxsnaps, s.boxsnaps) for (a, b) in zip(x, y))
            @test r.t == s.t && r.s == s.s && r.c == s.c
            @test r.horizons[1].mass == s.horizons[1].mass
            @test r.bodies[2].thrust === nothing && r.field === nothing && r.light === nothing
            @test s.bodies[2].thrust !== nothing                # the solve in memory keeps its own
            for T in (0.0, 0.37, 1.0, 3.0)
                @test MS.sampleat(r, 2, T) == MS.sampleat(s, 2, T)
            end
            h, d = MS.lightdata(r, 0.05; maxslices = 8)
            @test h == header0 && d == data0
        end

        @testset "the light data are for the bodies asked for now, not for the ones asked for before (same slices)" begin
            fresh = MS.loadsolved(path, "scene A")
            want, _ = MS.lightdata(fresh, 0.05; maxslices = 8, sceneindex = [0, -1])
            r = MS.loadsolved(path, "scene A")
            MS.lightdata(r, 0.05; maxslices = 8, sceneindex = [-1, -1])            # as the preview asks before it knows its bodies
            h, d = MS.lightdata(r, 0.05; maxslices = 8, sceneindex = [0, -1])
            @test h == want
            @test h != MS.lightdata(fresh, 0.05; maxslices = 8, sceneindex = [-1, -1])[1]
            h2, d2 = MS.lightdata(r, 0.05; maxslices = 8, sceneindex = [0, -1])      # asked again the same: the same arrays
            @test h2 === h && d2 === d
        end

        @testset "a file changed after saving, or signed on another machine, is refused before it is read" begin
            bytes = read(path)
            bad = tempname()
            flipped = copy(bytes); flipped[end - 100] ⊻= 0x01          # one bit of the record
            write(bad, flipped)
            @test_throws "not signed" MS.loadsolved(bad, "scene A")
            mine = MS.solvekeypath()
            other = tempname()
            withenv("MOGRAPH_SOLVE_KEY" => other) do                   # another machine: another key
                MS.savesolved(bad, s, "scene A")
                @test isfile(other) && filemode(other) & 0o077 == 0    # the key is the owner's only
            end
            @test_throws "not signed" MS.loadsolved(bad, "scene A")
            @test MS.solvekeypath() == mine
            rm(bad); rm(other)
        end

        @testset "a file made for another scene, or not a saved solve, is refused" begin
            @test_throws "made for another scene" MS.loadsolved(path, "scene B")
            bad = tempname()
            write(bad, "not a solve")
            @test_throws "not a saved solve" MS.loadsolved(bad, "scene A")
            rm(bad)
        end
    finally
        rm(path; force = true)
    end
end
