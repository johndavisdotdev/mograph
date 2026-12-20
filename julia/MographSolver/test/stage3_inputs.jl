# Stage 3's wormhole inputs (each mouth's velocity, spin, mass and turning, and the time offset) as the library reads
# them from the host's doubles.

@testset "stage 3: what a wormhole is asked to be" begin
    # b, A's centre, B's centre, A's frame, B's frame: the stage-2 layout
    stage2 = Float64[2, -40, 0, 0, 40, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0, 0, 0, 1, 1, 0, 0]
    @test length(stage2) == 25
    @test MS.WORMHOLE_DOUBLES == 49

    @testset "stage-2 wormholes are read as before" begin
        w = MS.wormholefromdoubles("W", vcat(stage2, zeros(MS.WORMHOLE_DOUBLES - 25)))
        old = MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); framea = ((1, 0, 0), (0, 1, 0), (0, 0, 1)), frameb = ((0, 1, 0), (0, 0, 1), (1, 0, 0)))
        @test w.name == old.name && w.b == old.b && w.x == old.x && w.frames == old.frames
        @test w.v == (MS.ZERO3, MS.ZERO3) && w.spin == (0.0, 0.0) && w.mass == (0.0, 0.0) && w.omega == (MS.ZERO3, MS.ZERO3) && w.offset == 0.0
        @test !MS.has_stage3(w)
    end

    @testset "each new input lands where it belongs" begin
        # per mouth after the frames: velocity 3, spin, mass, frame angular velocity 3 (A at 26, B at 34); offset at 42
        d = vcat(stage2, zeros(MS.WORMHOLE_DOUBLES - 25))
        d[26:28] .= (0.1, 0, 0); d[29] = 0.3; d[30] = 0.2; d[31:33] .= (0, 0, 0.05)
        d[34:36] .= (0, -0.1, 0); d[37] = 0.1; d[38] = -0.25; d[39:41] .= (0.01, 0, 0)
        d[42] = 1.5
        w = MS.wormholefromdoubles("W", d)
        @test w.v == ((0.1, 0.0, 0.0), (0.0, -0.1, 0.0))
        @test w.spin == (0.3, 0.1) && w.mass == (0.2, -0.25)
        @test w.omega == ((0.0, 0.0, 0.05), (0.01, 0.0, 0.0)) && w.offset == 1.5
        @test MS.has_stage3(w)
        for k in (26, 29, 30, 33, 37, 42)
            e = vcat(stage2, zeros(MS.WORMHOLE_DOUBLES - 25)); e[k] = 0.1
            @test MS.has_stage3(MS.wormholefromdoubles("W", e))
        end
    end

    @testset "what the solver cannot yet do is refused, not ignored" begin
        # (spins and masses are solved since Tasks 3–4, a time offset since Task 5, mouths that move and turn since 6:
        # nothing a wormhole is asked to be is refused now)
        for w in (MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); va = (0.1, 0, 0)), MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); omegab = (0, 0.1, 0)),
                  MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); offset = 0.5))
            @test MS.stage3refusal(w) === nothing
        end
        @test MS.stage3refusal(MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0))) === nothing
    end

    @testset "a solve saved in the stage-2 layout is refused, not misread" begin
        @test MS.SAVED_FORMAT == 3                         # 3 since Task 8: the disks' gas is saved
    end
end
