# A lone moving hole solved in its rest frame (RestFrame.jl): the lab's lapse, shift and metric rebuilt by Lorentz
# transform from the rest frame's, and the rest snapshots sampled anywhere.

MS_restfields_trumpet(d) = (a = MographSolver.trumpetgauge(1.0, (0.0, 0.0, 0.0), d); (a[1], a[2]..., MographSolver.trumpetgamma(1.0, (0.0, 0.0, 0.0), d)...))

@testset "a hole solved in its rest frame, seen from the lab" begin
    M = 1.0; v = (0.7, 0.0, 0.0); x0 = (3.0, -2.0, 1.0)
    # the trumpet at rest (Trumpet.jl), as the rest solve's fields: (α, β, γ) at a rest point, the hole at x0
    restfield(Ts, Y) = (d = Y .- x0; (a, b) = MS.trumpetgauge(M, (0.0, 0.0, 0.0), d); g = MS.trumpetgamma(M, (0.0, 0.0, 0.0), d); (a, b..., g...))
    rf = MS.RestFrame(v, x0, 5.0)
    @testset "the rest event of a lab event" begin
        T, X = MS.restevent(rf, 0.0, x0)
        @test T == 5.0 && all(X .== x0)                          # the hole at film start: rest solver time Ts0
        t = 10.0; T, X = MS.restevent(rf, t, x0 .+ v .* t)
        @test T ≈ 5.0 + t * sqrt(1 - 0.49) && all(isapprox.(X, x0; atol = 1e-12))   # the hole's own clock, where it is
        T, X = MS.restevent(rf, 0.0, x0 .+ (2.0, 1.0, 0.0))
        @test T ≈ 5.0 - 0.7 * 2.0 / sqrt(1 - 0.49) && all(X .≈ x0 .+ (2.0 / sqrt(1 - 0.49), 1.0, 0.0))
    end
    @testset "the lab's lapse, shift and metric are the boosted trumpet's" begin
        for (t, d) in ((0.0, (2.0, 1.0, 0.5)), (7.0, (-3.0, 2.0, 1.0)), (20.0, (0.6, -0.3, 0.2)), (3.0, (9.0, 0.0, -4.0)))
            x = x0 .+ v .* t .+ d
            f = MS.labfields(rf, restfield, t, x)
            a, b = MS.trumpetgauge(M, v, d); g = MS.trumpetgamma(M, v, d)
            @test f[1] ≈ a rtol = 1e-10
            @test all(isapprox.(f[2:4], b; atol = 1e-10))
            @test all(isapprox.(f[5:10], g; rtol = 1e-10))
        end
    end
    @testset "the rest snapshots sampled: boxes first, then the outer grid, then the static hole" begin
        # a linear field on an outer grid and on a box: trilinear sampling gives it back exactly
        L = MS.GridMap(33, 0.5, 8.0, 30.0, x0)
        lin(Y) = (1.0 + 0.01 * Y[1], 0.02 * Y[2], -0.01 * Y[3], 0.003 * (Y[1] + Y[2]), 1.0 + 0.001 * Y[1], 0.0, 0.0, 1.0, 0.0, 1.0 + 0.002 * Y[3])
        stride = 2; ns = (33 - 1) ÷ stride + 1
        xs = [L.x[i*stride+1] for i in 0:ns-1]
        lev0 = zeros(Float16, 10ns^3)
        for k in 0:ns-1, j in 0:ns-1, i in 0:ns-1
            p = (k * ns + j) * ns + i; lev0[10p+1:10p+10] .= Float16.(lin(x0 .+ (xs[i+1], xs[j+1], xs[k+1])))
        end
        bo = x0 .- (2.0, 2.0, 2.0); bn = 17; bh = 0.25
        box = zeros(Float16, 10bn^3)
        for k in 0:bn-1, j in 0:bn-1, i in 0:bn-1
            p = (k * bn + j) * bn + i
            # the box holds a different field, to see which one is read
            box[10p+1:10p+10] .= Float16.(lin(bo .+ (i, j, k) .* bh) .+ (0.5, 0, 0, 0, 0, 0, 0, 0, 0, 0))
        end
        snap = MS.RestSnap(L, stride, ns, lev0, [MS.BoxSnap(1, bn, bo, bh, box)])
        inbox = x0 .+ (0.3, -0.7, 1.1); f = MS.snapsample(snap, inbox)
        @test f[1] ≈ lin(inbox)[1] + 0.5 atol = 2e-3                  # the box's
        @test all(isapprox.(f[2:10], lin(inbox)[2:10]; atol = 2e-3))
        out = x0 .+ (5.3, -3.1, 4.4); f = MS.snapsample(snap, out)
        @test all(isapprox.(f, lin(out); atol = 2e-3))                # the outer grid's
        far = x0 .+ (400.0, 0.0, 0.0); f = MS.snapsample(snap, far; hole = (x0, M))
        r = 400.0; psi = 1 + M / (2r)
        @test f[1] ≈ (1 - M / (2r)) / (1 + M / (2r)) && all(f[2:4] .== 0) && f[5] ≈ psi^4 && f[8] ≈ psi^4 && f[6] == 0
    end
    @testset "the gas seen from the lab: density and temperature as they are, velocities added" begin
        v = (0.6, 0.0, 0.0); g = 1 / sqrt(1 - 0.36)
        L, _ = MS.trumpetboost(v, MS.ZERO3); Li, _ = MS.trumpetboost(.-v, MS.ZERO3)
        flat = (1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 0.0, 1.0)
        lab = MS.labfromrest(L, Li, flat)
        q = MS.labgas(Li, flat, lab, (0.5, 0.2, 0.0, 0.0, 0.0))
        @test q[1] == 0.5 && q[2] == 0.2
        @test all(isapprox.(q[3:5], v; atol = 1e-12))                       # gas at rest moves with the hole
        q = MS.labgas(Li, flat, lab, (0.5, 0.2, 0.0, 0.3, 0.0))
        @test all(isapprox.(q[3:5], (0.6, 0.3 / g, 0.0); atol = 1e-12))     # across the motion: slowed by γ
        q = MS.labgas(Li, flat, lab, (0.5, 0.2, 0.5, 0.0, 0.0))
        @test q[3] ≈ (0.5 + 0.6) / (1 + 0.3) atol = 1e-12                    # along it: added
        # round the boosted trumpet: the lab's Eulerian velocity is below light
        d = (3.0, 1.0, 0.5); rf = MS_restfields_trumpet(d)
        lab = MS.labfromrest(L, Li, rf)
        q = MS.labgas(Li, rf, lab, (1.0, 1.0, 0.0, 0.4, 0.0))
        gl = lab[5:10]; vv = q[3:5]
        @test gl[1] * vv[1]^2 + gl[4] * vv[2]^2 + gl[6] * vv[3]^2 + 2 * (gl[2] * vv[1] * vv[2] + gl[3] * vv[1] * vv[3] + gl[5] * vv[2] * vv[3]) < 1
    end
    @testset "between snapshots, linear in time; before the first and after the last, the nearest" begin
        snaps = [(1.0, 10.0), (3.0, 30.0)]              # (time, value) stand-ins
        @test MS.timeweights([1.0, 3.0], 2.0) == (1, 2, 0.5)
        @test MS.timeweights([1.0, 3.0], 0.0) == (1, 1, 0.0)
        @test MS.timeweights([1.0, 3.0], 9.0) == (2, 2, 0.0)
    end
end

if BACKEND_NAME == "metal"
    @testset "a disk round a 0.7c hole, solved in its rest frame: the lab sees it move" begin
        hole = MS.Body("hole", 1.0, 0.0, 0.5, (0, 0, 1), (0.0, 0.0, 0.0), (0.7, 0.0, 0.0); torus = (8.0, 12.0, 1e-6))
        q = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32)
        tend = 10.0; g = 1 / sqrt(1 - 0.49)
        s = MS.solve(BE, FT, [hole], 1.0, tend, q)
        @test !s.crashed
        @test any(n -> occursin("rest frame", n), s.notes)
        @test s.snapt[1] ≈ 0 atol = 1e-9
        @test s.snapt[end] ≈ tend atol = 1e-6
        # the hole goes at 0.7c in the lab
        @test all(k -> isapprox(s.s[k][1].x[1], 0.7 * s.t[k]; atol = 0.05) && abs(s.s[k][1].x[2]) < 0.05, eachindex(s.t))
        @test s.t[end] ≈ tend atol = 0.5
        @test all(isapprox.(s.s[end][1].v, (0.7, 0.0, 0.0); atol = 1e-6))
        # in the lab's last snapshot the lapse is least at the hole, where it now is
        @test all(isfinite, Float64.(s.snaps[end]))
        b = s.boxsnaps[end][1]; ns = b.ns
        p = argmin([Float64(b.data[10q+1]) for q in 0:ns^3-1]) - 1
        at = b.origin .+ (p % ns, (p ÷ ns) % ns, p ÷ ns^2) .* b.spacing
        @info "the lab's least lapse" at hole = 0.7 * s.snapt[end] spacing = b.spacing
        @test MS.norm3(at .- (0.7 * s.snapt[end], 0.0, 0.0)) < 2 * b.spacing + 0.3
        # the disk's gas rides with the lab's slices and into the light data (5 a node): at film end its densest
        # point is near the disk's pressure maximum (areal 12, isotropic 11 in its rest frame), in the equator
        @test length(s.gas) == length(s.snapt) && length(s.gas[end]) == 1 + length(s.boxsnaps[end])
        h, d = MS.lightdata(s, tend)
        @test h[MS.LIGHT_HEAD] == MS.LIGHT_GAS
        @test length(d) % (MS.LIGHT_FIELDS + MS.LIGHT_GAS) == 0
        # (level 0 is kept every other node, too coarse for the torus's core: the boxes that hold the disk are read too)
        best = -1.0; at0 = MS.ZERO3
        g0 = s.gas[end][1]; ns0 = s.snapn; xs = [s.map.x[i*s.stride+1] for i in 0:ns0-1]
        for q in 0:ns0^3-1
            Float64(g0[5q+1]) > best && (best = Float64(g0[5q+1]); at0 = s.map.center .+ (xs[q%ns0+1], xs[(q÷ns0)%ns0+1], xs[q÷ns0^2+1]))
        end
        for (bi, b) in enumerate(s.boxsnaps[end]), q in 0:b.ns^3-1
            gb = s.gas[end][bi+1]
            Float64(gb[5q+1]) > best && (best = Float64(gb[5q+1]); at0 = b.origin .+ (q % b.ns, (q ÷ b.ns) % b.ns, q ÷ b.ns^2) .* b.spacing)
        end
        rr = MS.boostoffset(at0 .- (0.7 * tend, 0.0, 0.0), (0.7, 0.0, 0.0))
        @info "the lab's densest gas at film end" at0 rest_offset = rr density = best
        @test 0.5 < best < 1.5
        @test 6 < MS.norm3(rr) < 17 && abs(rr[3]) < 4
        # the disk's record is in its rest frame, from film start: its proper time is the film's over γ
        st = s.torusstats[1]
        @test st[1].t ≈ 0 atol = 1.0
        @test st[end].t ≈ tend / g atol = 1.0
    end
end
