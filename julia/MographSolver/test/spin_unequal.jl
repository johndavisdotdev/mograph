# Unequal spins (stage 3): the winding pair. In vacuum the throat passes angular momentum through (J_A + J_B = 0, each
# outward about its mouth's own axis); any other pair of spins needs matter in the throat carrying the rest,
# L = J_A + J_B. The pair (φ₁ + iφ₂) = ε f(σ) sinθ e^{i(ϕ − ωt)}, σ = ln(ρ/ā), sits on the throat and carries it; its
# amplitude follows from L (the momentum constraint is linear in ε²). Being massless it is expected to radiate away.

@testset "unequal spins: the winding pair" begin
    b = 2.0; a = b / 2; hf = a / 16
    cut(c, side, ex, ey, ez) = MS.MouthCut(c, MS.ZERO3, ex, ey, ez, a, a - 4hf, 4hf, 1, side)
    at = MS.Atlas([cut((-40.0, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)), cut((40.0, 3.0, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
    psi(x) = 1 + MS.wormholeseed(at, x)[1]

    @testset "the pair carries what the spins leave over, and is one field through the join" begin
        W = MS.Wormhole("W", b, (-40, 0, 0), (40, 3, 0); spina = 0.3, spinb = 0.1)
        wp = MS.windingfor(W, at, 1, psi)
        @test wp !== nothing
        L = (0.3 + 0.1) * b^2 / 2
        @test MS.pairangular(wp, at, psi) ≈ L rtol = 1e-3
        # a scalar through the join: the same values at x and T x (the per-chart seeds carry the frames' sign)
        for d in ((0.9, 0.2, 0.1), (0.3, -0.8, 0.4), (-0.2, 0.1, -0.95))
            x = at.mouths[1].c .+ d; y = MS.mapthrough(at, 1, x)
            @test all(isapprox.(MS.pairfield(wp, at, x)[[1, 3]], MS.pairfield(wp, at, y)[[1, 3]]; atol = 1e-12))
        end
        # nothing far from the throat
        @test all(iszero, MS.pairfield(wp, at, at.mouths[1].c .+ (12.0, 0.0, 0.0)))
        # equal and opposite spins (spinning as one) need no pair
        @test MS.windingfor(MS.Wormhole("W", b, (-40, 0, 0), (40, 3, 0); spina = 0.2, spinb = -0.2), at, 1, psi) === nothing
        @test MS.stage3refusal(W) === nothing
    end

    if BACKEND_NAME == "metal"
        draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
        @testset "unequal spins are held at the start" begin
            got = Ref{Any}(nothing)
            q = draft(atend = (s, f) -> (got[] = [(m, MS.enclosedspin(s, f, m, 2.5b)) for m in 1:2]))
            s = MS.solve(BE, FT, MS.Body[], 10, 0.0005, q; wormholes = [MS.Wormhole("W", b, (-40, 0, 0), (40, 0, 0); spina = 0.3, spinb = 0.1)])
            @test s !== nothing && !s.crashed
            @test any(n -> occursin("winding pair", n), s.notes)
            for (m, Jm) in got[]
                want = (m == 1 ? 0.3 : 0.1) * b^2 / 2
                @info "angular momentum about mouth $m at the start" solved = Jm asked = want
                @test abs(Jm - want) < 0.05 * want
            end
        end
        @testset "spinning as one has no pair" begin
            s = MS.solve(BE, FT, MS.Body[], 10, 0.0005, draft(); wormholes = [MS.Wormhole("W", b, (-40, 0, 0), (40, 0, 0); spina = 0.2, spinb = -0.2)])
            @test !any(n -> occursin("winding pair", n), s.notes)
        end
    else
        @info "the winding pair's solves: run with MOGRAPH_BACKEND=metal"
    end
end
