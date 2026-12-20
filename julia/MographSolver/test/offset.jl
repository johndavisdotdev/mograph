# Time offset (stage 3): the tilted slice. A wormhole whose mouth B is Δ film seconds later than mouth A (the engine
# tier's convention: a ray or body going in at A comes out of B Δ later) is started on a slice that is film time 0
# near A and far away and film time Δ in a ball round B, with a ramp between it that light outruns (|∇f| < 1). Near
# each mouth that slice is the static data stage 2 solves; in the ramp it is the tilted slice of that static space.

@testset "time offset: the tilted slice" begin
    c = 1.0; D = 2.0                           # light speed (units per film second) and the offset (film seconds)
    w = MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0); offset = D)
    a = 1.0; hf = a / 16
    cut(x, side) = MS.MouthCut(x, MS.ZERO3, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), a, a - 4hf, 4hf, 1, side)
    at = MS.Atlas([cut((-40.0, 0.0, 0.0), 0), cut((40.0, 0.0, 0.0), 1)])

    @testset "the ramp: Δ round B, 0 round A and far away, and light outruns it" begin
        o = MS.offsetslice(w, at, 1, c)
        @test o !== nothing
        @test MS.offsetf(o, at.mouths[2].c .+ (o.R * 0.99, 0.0, 0.0))[1] ≈ c * D
        @test MS.offsetf(o, at.mouths[2].c .+ (0.0, 0.0, 0.5))[1] ≈ c * D
        @test MS.offsetf(o, at.mouths[1].c .+ (0.0, o.R, 0.0))[1] == 0
        @test MS.offsetf(o, (0.0, 300.0, 0.0))[1] == 0
        worst = maximum(MS.norm3(MS.offsetf(o, at.mouths[2].c .+ (r, 0.3r, -0.2r) ./ 1.0583)[2]) for r in range(0, 80; length = 4001))
        @info "steepest ramp" worst
        @test 0.45 < worst <= 0.5 + 1e-9
        # film time on the slice: Δ inside B's ball, 0 at A
        @test MS.filmtimeat(o, at.mouths[2].c .+ (1.5, 0.0, 0.0), 0.0, c) ≈ D
        @test MS.filmtimeat(o, at.mouths[1].c .+ (1.5, 0.0, 0.0), 3.0, c) ≈ 3.0 / c
        # a body near B is where it will be Δ later
        @test all(MS.offsetplace(o, at.mouths[2].c .+ (2.0, 0.0, 0.0), (0.1, 0.0, 0.0)) .≈ at.mouths[2].c .+ (2.0 + 0.1 * c * D, 0.0, 0.0))
    end

    @testset "the stationary gauge of the tilted slice (what the evolution's gauge is held to)" begin
        o = MS.offsetslice(w, at, 1, c)
        for r in (o.R + 0.1o.L, o.R + 0.5o.L, o.R + 0.85o.L)
            x = at.mouths[2].c .+ (0.6r, 0.0, 0.8r)
            al, K, Gt, be = MS.rampgauge(Float64, o.R, o.L, o.fB, x .- at.mouths[2].c)
            chi, gt, trK, At, Gtn, Pi = MS.tiltedslice(o, x, _ -> 1.0, ntuple(_ -> 0.0, 6), MS.ZERO3)
            _, df, _ = MS.offsetf(o, x)
            g = gt ./ chi; gi, _ = MS.inv3sym(g); G = MS.sym3(gi)
            @test K ≈ trK rtol = 1e-6
            @test all(isapprox.(Gt, Gtn; atol = 1e-6 * (1 + maximum(abs, Gtn))))
            @test all(isapprox.(be, ntuple(i -> sum(G[i][j] * df[j] for j in 1:3), 3); rtol = 1e-9, atol = 1e-12))
            @test al ≈ sqrt(1 + sum(be .* df)) rtol = 1e-9
        end
        @test MS.rampgauge(Float64, o.R, o.L, o.fB, (0.5o.R, 0.0, 0.0)) == (1.0, 0.0, (0.0, 0.0, 0.0), (0.0, 0.0, 0.0))
    end

    @testset "a tilted slice stands still in its own gauge: 2αK_ij = (L_β γ)_ij, and Π = β·∂φ/α" begin
        # T = t − f of a static spacetime, β^i = γ^ij∂_j f, α = √(1 + β·∂f): nothing in it changes with t, so
        # ∂_t γ_ij = −2αK_ij + L_β γ_ij = 0 and ∂_t φ = β·∂φ − αΠ = 0. The vacuum constraints hold for either sign
        # of K; this does not. Flat (ψ = 1) and about a throat, with a curved f
        e(i, h) = ntuple(k -> k == i ? h : 0.0, 3)
        fq(y) = (0.1 * y[1]^2 + 0.05 * y[1] * y[2] - 0.2 * y[3], (0.2 * y[1] + 0.05 * y[2], 0.05 * y[1], -0.2), (0.2, 0.05, 0.0, 0.0, 0.0, 0.0))
        for (psi, dphi, x) in ((_ -> 1.0, MS.ZERO3, (0.3, 0.2, 0.1)), (y -> 1 + 0.5 / MS.norm3(y), (0.1, -0.05, 0.02), (1.1, 0.7, -0.4)))
            sl(y) = MS.tiltedslice(fq, y, psi, MS.ZERO6, dphi)
            gam(y) = (r = sl(y); r[2] ./ r[1])
            chi, gt, trK, At, _, Pi, al, bu = sl(x)
            K = (At .+ gt .* (trK / 3)) ./ chi; g = gam(x); h = 1e-4
            dg = [(gam(x .+ e(k, h)) .- gam(x .- e(k, h))) ./ 2h for k in 1:3]
            db = [(sl(x .+ e(k, h))[8] .- sl(x .- e(k, h))[8]) ./ 2h for k in 1:3]
            G(i, j) = g[i == j ? (i == 1 ? 1 : i == 2 ? 4 : 6) : (min(i, j) == 1 ? max(i, j) : 5)]
            for q in 1:6
                i = MS.PA[q]; j = MS.PB[q]
                L = sum(bu[k] * dg[k][q] + G(k, j) * db[i][k] + G(i, k) * db[j][k] for k in 1:3)
                @test 2 * al * K[q] ≈ L atol = 1e-6
            end
            @test Pi ≈ sum(bu .* dphi) / al rtol = 1e-9
        end
    end

    @testset "too little room is refused: it would be a time machine from the start" begin
        cr = 10.0                                   # light 20 units in the offset: the mouths (a = 1) fit inside that
        o = MS.offsetslice(w, at, 1, cr)
        need = o.RA + o.R + o.L                      # room for the two balls and the ramp
        # closer than cΔ a signal round the outside beats the throat (a time machine); 1.1 × that has too little room
        for (d, refused) in ((0.9cr * D, true), (1.1cr * D, true), (1.1need, false))
            far = d / 2
            at2 = MS.Atlas([cut((-far, 0.0, 0.0), 0), cut((far, 0.0, 0.0), 1)])
            w2 = MS.Wormhole("W", 2, (-far, 0, 0), (far, 0, 0); offset = D)
            msg = MS.offsetrefusal(w2, at2, 1, cr)
            @test (msg !== nothing) == refused
            refused && @test occursin("time machine", msg) && occursin("film time 0", msg)
        end
    end

    if BACKEND_NAME == "metal"
        draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
        @testset "the tilted slice keeps the constraints" begin
            s = MS.solve(BE, FT, MS.Body[], c, 0.0005, draft(); wormholes = [w])
            still = MS.solve(BE, FT, MS.Body[], c, 0.0005, draft(); wormholes = [MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0))])
            @info "constraint at the start" offset = s.hamstart still = still.hamstart
            @test any(n -> occursin("film seconds later", n), s.notes)
            @test s.hamstart <= 2 * still.hamstart
            # the light header carries the ramp on mouth B's entry (its three reserved floats: R, L, f_B), none on A's
            h, _ = MS.lightdata(s, 0.0)
            ns, nsl, tn, G = Int(h[1]), Int(h[2]), Int(h[3]), Int(h[9])
            mo = 10 + nsl + ns + tn + nsl * (2 + 8G)
            o = s.offsets[1]
            @test h[mo+15:mo+16] == zeros(Float32, 2)          # (slot 13 of mouth 0 says whether the mouths moved)
            @test h[mo+16+14:mo+16+16] ≈ Float32[o.R, o.L, o.fB]
            # film time 0 at a camera inside B's ball is solver time −f_B there: the slices picked start at the start
            @test MS.filmtime(s, Tuple(s.atlas.mouths[2].c .+ (2.0, 0.0, 0.0)), 0.0) ≈ D
        end
        @testset "a body through an offset wormhole comes out Δ later than through a plain one" begin
            # in at A at 0.9 c, out of B: the film time it is first 1.5 beyond B's centre (B stays at (40, 0, 0); the
            # throat closes later, at about film time 13)
            function arrival(wh)
                # (a fresh probe each time: a solve moves the bodies it is given)
                # (it goes through early, at film time ~3, while the throat is young: an Ellis throat is unstable,
                # and how far along its own way each run's throat has gone by then changes the transit's coordinate time)
                body = MS.Body("probe", 0, 0, 0.05, (0, 0, 1), (-43, 0.05, 0.02), (0.9, 0, 0))
                s = MS.solve(BE, FT, [body], c, 7.0, draft(); wormholes = [wh])
                @test any(e -> occursin("probe went through W", e), s.events)
                for T in range(0, s.endt; length = 4001)
                    x = MS.sampleat(s, 1, T).x
                    x[1] > 0 && MS.norm3(x .- (40.0, 0.0, 0.0)) > 1.5 && return MS.filmtime(s, Tuple(x), T)
                end
                NaN
            end
            t0 = arrival(MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0))); t1 = arrival(w)
            @info "arrival beyond B (film s)" plain = t0 offset = t1 difference = t1 - t0 engine = D
            @test abs((t1 - t0) - D) < 0.05 * D
        end
    else
        @info "the offset's solves: run with MOGRAPH_BACKEND=metal"
    end
end
