# The momentum constraint on the solver's own grids: the vector potential W of moving matter, relaxed on the grid
# hierarchy (∇²V = 8πS̃, ∇²U = ∂·V, W = V − ¼∇U, Ā_W = LW), and the curvature's images through wormhole mouths.

@testset "the momentum constraint on the grids" begin
    @testset "a moving star's curvature matches the box solve" begin
        star = MS.StarData((0.3, -0.2, 0.1), 2.0, 0.1, (0.3, 0.1, 0.0), 0, 2.0)
        id = MS.solveinitialdata(MS.Puncture[], [star], star.x, 8.0, 0.1)
        map = MS.GridMap(96, 0.5, 20.0, 400.0, star.x)
        centres = [MS.Centre(star.x, 0.125, 6.0)]; notes = String[]
        boxes = MS.layout(map, centres, 64, 2, 400 << 20, notes)
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); centres)
        source(x) = 8π .* MS.starrho(id, x, MS.psiguess(id, x))[2]
        abar, before, after, sweeps = MS.relaxmomentum(gs, source, id.starp, MS.starcentre(id), x -> MS.norm3(x .- star.x) < 6)
        @info "W relaxation" before after sweeps
        @test after < 1e-2 * before
        sample = MS.gridsampler(gs, abar, 6)
        worst = 0.0; biggest = 0.0
        for x in (star.x .+ r .* d for r in (0.5, 1.0, 1.5, 2.5, 4.0) for d in ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (0.6, -0.8, 0.0)))
            a = sample(x); b = MS.totalabar(id, x)
            worst = max(worst, maximum(abs.(a .- b))); biggest = max(biggest, maximum(abs.(b)))
        end
        @info "grid Ā against the box solve" worst biggest
        @test worst < 0.02 * biggest
    end

    @testset "the curvature satisfies the constraint up to a refinement box's edge, on both sides" begin
        # a radial shell of momentum (no total momentum) whose middle runs through the finest box's faces: the curvature
        # solved on the grids, and the curvature starting data are filled with (each node read from the finest grid it
        # is a node of), must satisfy ∂_jĀ^ij = S within 6 fine spacings of the faces, inside and out, as they do elsewhere
        c = (0.1, -0.2, 0.05)
        gm = MS.GridMap(96, 0.5, 20.0, 400.0, c)
        centres = [MS.Centre(c, 0.125, 3.0)]; notes = String[]
        boxes = MS.layout(gm, centres, 64, 2, 400 << 20, notes)
        gs = MS.GridSet(BE, FT, gm, boxes, MS.Params{FT}(dt = 0.01); centres)
        fb = gs.grids[end].box; h = fb.h; half = (fb.n - 1) * h / 2; mid = fb.origin .+ half
        r0 = minimum(min(c[a] - fb.origin[a], fb.origin[a] + 2half - c[a]) for a in 1:3); sig = 0.6
        function source(x)
            d = x .- c; r = MS.norm3(d)
            r < 1e-9 ? MS.ZERO3 : (8π * exp(-((r - r0) / sig)^2) / r) .* d
        end
        abar, before, after, _ = MS.relaxmomentum(gs, source, MS.ZERO3, c, x -> abs(MS.norm3(x .- c) - r0) < 3sig)
        @test after < 1e-3 * before
        function residual(arrays)
            acc = 0.0; ref = 0.0
            for (gi, g) in enumerate(gs.grids)
                g.map === nothing || continue
                n = g.n; N = g.N; hg = g.box.h; st = (1, n, n * n); A = arrays[gi]
                for k in 3:n-4, j in 3:n-4, i in 3:n-4
                    x = MS.node(g, i, j, k)
                    MS.covered(gs, gi, x) && continue
                    abs(MS.norm3(x .- c) - r0) < 2.5sig || continue
                    abs(maximum(abs.(x .- mid)) - half) <= 6h || continue
                    p = (k * n + j) * n + i + 1; s = source(x)
                    for a in 1:3
                        dv = 0.0
                        for b in 1:3
                            o = (MS.IX9[3*(a-1)+b] - 1) * N + p; t = st[b]
                            dv += (Float64(A[o-2t]) - 8Float64(A[o-t]) + 8Float64(A[o+t]) - Float64(A[o+2t])) / (12hg)
                        end
                        acc += (dv - s[a])^2; ref += s[a]^2
                    end
                end
            end
            sqrt(acc / ref)
        end
        raw = residual(abar)
        @info "momentum constraint about the finest box's faces, on the solved curvature (rms, relative to the source's)" raw
        @test raw <= 0.05
        sample = MS.gridsampler(gs, abar, 6; atnodes = true)
        filled = map(gs.grids) do g
            n = g.n; N = g.N; A = zeros(6N)
            for k in 0:n-1, j in 0:n-1, i in 0:n-1
                p = (k * n + j) * n + i + 1; v = sample(MS.node(g, i, j, k))
                for q in 1:6; A[(q-1)*N+p] = v[q]; end
            end
            A
        end
        laid = residual(filled)
        @info "momentum constraint about the finest box's faces, on the curvature laid (rms, relative to the source's)" laid
        @test laid <= 0.05
    end

    @testset "images keep the curvature consistent across a join (to round-off)" begin
        cutA = MS.MouthCut((-40.0, 0.0, 0.0), MS.ZERO3, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), 1.0, 0.75, 0.25, 1, 0)
        cutB = MS.MouthCut((40.0, 3.0, 0.0), MS.ZERO3, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0), 1.0, 0.75, 0.25, 1, 1)
        at = MS.Atlas([cutA, cutB])
        # any smooth symmetric field will do: a Bowen–York momentum term of a point well away from both mouths
        f(x) = MS.addby(MS.ZERO6, x .- (0.0, 12.0, 5.0), (0.3, -0.2, 0.4), (0.0, 0.1, 0.2))
        g(x) = MS.withimages(f, at, x)
        for x in (cutA.c .+ (0.9, 0.1, 0.0), cutA.c .+ (0.0, -0.95, 0.2), cutA.c .+ (0.5, 0.5, 0.6))
            m = 1; y = MS.mapthrough(at, m, x); J = MS.jacobian(at, m, x); rho = MS.norm3(x .- cutA.c); om = cutA.a^2 / rho^2
            By = g(y); A = g(x)
            for i in 1:3, j in i:3
                s = sum(J[3*(k-1)+i] * By[MS.IX9[3*(k-1)+l]] * J[3*(l-1)+j] for k in 1:3, l in 1:3)
                @test A[MS.IX9[3*(i-1)+j]] ≈ om * s rtol = 1e-8 atol = 1e-12
            end
        end
    end

    @testset "a moving star near a wormhole: the curvature agrees across the join" begin
        a = 1.0; hf = a / 16
        cut(c, side, ex, ey, ez) = MS.MouthCut(c, MS.ZERO3, ex, ey, ez, a, a - 4hf, 4hf, 1, side)
        at = MS.Atlas([cut((-40.0, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)), cut((40.0, 0.0, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
        star = MS.StarData((-37.0, 0.0, 0.0), 1.0, 0.01, (0.0, 0.3, 0.1), 0, 2.0)
        id = MS.solveinitialdata(MS.Puncture[], [star], star.x, 4.0, 0.05)
        map = MS.GridMap(96, 1.0, 50.0, 400.0, (0.0, 0.0, 0.0))
        centres = vcat([MS.Centre(m.c, hf, 1.5 * MS.donorreach(m)) for m in at.mouths], [MS.Centre(star.x, 0.125, 3.0)]); notes = String[]
        boxes = MS.layout(map, centres, 64, 4, 800 << 20, notes)
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); nv = 32, centres)
        source(x) = MS.insidea(at, x) != 0 ? MS.ZERO3 : 8π .* MS.starrho(id, x, MS.psiguess(id, x))[2]
        abar, _ = MS.relaxmomentum(gs, source, id.starp, MS.starcentre(id), x -> MS.norm3(x .- star.x) < 3)
        sample = MS.gridsampler(gs, abar, 6)
        psi(x) = sqrt(1 + sum(a^2 / max(MS.norm3(x .- m.c), 0.05)^2 for m in at.mouths))
        near(x) = (r = MS.norm3(x .- at.mouths[1].c); at.mouths[1].ain <= r <= at.mouths[1].ain + 3hf)
        function measure(A)
            for g in gs.grids
                n = g.n; N = g.N; u = zeros(FT, 32N)
                for k in 0:n-1, j in 0:n-1, i in 0:n-1
                    p = (k * n + j) * n + i + 1; x = MS.node(g, i, j, k); ps = psi(x); Ab = A(x)
                    u[p] = ps^-4; u[N+p] = 1; u[4N+p] = 1; u[6N+p] = 1; u[17N+p] = 1
                    for q in 1:6; u[(7+q)*N+p] = Ab[q] / ps^6; end
                end
                copyto!(g.u, u)
            end
            MS.setatlas!(gs, at); MS.join!(gs, g -> g.u); MS.wait!(gs)
            MS.momentumnorm(gs, near, x -> MS.ZERO3)
        end
        plain = measure(sample)
        imaged = measure(x -> MS.withimages(sample, at, x))
        @info "momentum constraint where the join's nodes are read" plain imaged
        @test isfinite(imaged) && imaged < 0.05 * plain
    end

    @testset "a solve with a moving star near a wormhole takes the star's curvature from the grids" begin
        bodies = [MS.Body("s", 0.02, 0, 1.5, (0, 0, 1), (-34, 0, 0), (0, 0.3, 0))]
        s = MS.solve(BE, FT, bodies, 10, 0.01, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 8, levels = 3, boxn = 48); wormholes = [MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0))])
        @test s !== nothing && !s.crashed && isfinite(s.hamstart)
        @test any(n -> occursin("moving matter's curvature solved on the grids", n), s.notes)
    end
end

