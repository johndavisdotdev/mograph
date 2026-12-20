# Wormholes: the atlas (the C# AtlasTests carried over), the joins on real grids (JoinTests) and the starting data
# (WormholeDataTests).
const WA = 1.0            # the join radius a = b/2
const WH = WA / 16
cut(c, side, ex, ey, ez; v = (0.0, 0.0, 0.0)) = MS.MouthCut(c, v, ex, ey, ez, WA, WA - 4WH, 4WH, 1, side)
# mouth B's frame is turned, so that the frames matter
turned(apart = 12.0; c = 1.0) = MS.Atlas([cut((-apart / 2 * c, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)),
                                          cut((apart / 2 * c, 0.5 * c, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
const OFFSETS = ((0.9, 0.2, -0.3), (-0.4, 0.8, 0.5), (0.1, -0.6, 0.7), (1.2, 0.1, 0.2))
len3(a) = sqrt(sum(abs2, a))
ellispsi2(rho) = 1 + WA^2 / rho^2

@testset "wormholes" begin
    @testset "the map is its own inverse" begin
        at = turned()
        for o in OFFSETS, m in 1:2
            x = at.mouths[m].c .+ o
            @test len3(MS.mapthrough(at, MS.othermouth(m), MS.mapthrough(at, m, x)) .- x) < 1e-12
        end
    end

    @testset "the Jacobian is the map's derivative, conformal, and keeps orientation" begin
        at = turned()
        for o in OFFSETS
            x = at.mouths[1].c .+ o; j = MS.jacobian(at, 1, x)
            for k in 1:3
                e = MS.axis3(k) .* 1e-5
                d = (MS.mapthrough(at, 1, x .+ e) .- MS.mapthrough(at, 1, x .- e)) ./ 2e-5
                @test d[1] ≈ j[k] atol = 1e-6
                @test d[2] ≈ j[3+k] atol = 1e-6
                @test d[3] ≈ j[6+k] atol = 1e-6
            end
            om = WA^2 / sum(abs2, o)
            for a in 1:3, b in 1:3
                @test j[a] * j[b] + j[3+a] * j[3+b] + j[6+a] * j[6+b] ≈ (a == b ? om^2 : 0) atol = 1e-10
            end
            det = j[1] * (j[5] * j[9] - j[6] * j[8]) - j[2] * (j[4] * j[9] - j[6] * j[7]) + j[3] * (j[4] * j[8] - j[5] * j[7])
            @test det ≈ om^3 atol = 1e-10
        end
    end

    @testset "the second derivatives are the Jacobian's derivatives" begin
        at = turned()
        for o in OFFSETS
            x = at.mouths[1].c .+ o; h = MS.hessian(at, 1, x)
            for k in 1:3
                e = MS.axis3(k) .* 1e-5
                d = (MS.jacobian(at, 1, x .+ e) .- MS.jacobian(at, 1, x .- e)) ./ 2e-5
                for m in 1:3, j in 1:3
                    @test d[3*(m-1)+j] ≈ h[9*(m-1)+3*(j-1)+k] atol = 1e-6
                end
            end
        end
    end

    @testset "the join sphere goes to the other one, point to opposite point" begin
        at = turned(); a = at.mouths[1]; b = at.mouths[2]; n = (0.6, 0.0, 0.8)
        @test len3(MS.mapthrough(at, 1, a.c .+ MS.toworld(a, n) .* WA) .- (b.c .+ MS.toworld(b, n .* -1.0) .* WA)) < 1e-12
    end

    @testset "exact Ellis obeys the fill rules" begin
        at = turned(); psi(rho) = sqrt(ellispsi2(rho))
        for o in OFFSETS
            x = at.mouths[1].c .+ o; rho = len3(o); rho2 = len3(MS.mapthrough(at, 1, x) .- at.mouths[2].c)
            @test rho2 ≈ WA^2 / rho atol = 1e-12
            @test psi(rho) ≈ WA / rho * psi(rho2) atol = 1e-12
            @test MS.ellisphi(rho, WA) ≈ -MS.ellisphi(rho2, WA) - MS.PERIOD atol = 1e-12        # going through gains the period
        end
    end

    @testset "mouths that are too close are refused" begin
        @test_throws ErrorException turned(2.2 * WA)
        @test turned(6 * WA) isa MS.Atlas
        @test occursin("too close", MS.checkmouths([MS.MouthCut(m.c .* 0.15, m.v, m.ex, m.ey, m.ez, m.a, m.ain, m.depth, m.wormhole, m.side) for m in turned().mouths]))
    end

    @testset "a point inside a ball is moved to the other mouth" begin
        at = turned()
        y, c = MS.resolve(at, at.mouths[1].c .+ (0.3, 0.0, 0.0))
        @test c == 1
        @test len3(y .- at.mouths[2].c) ≈ WA^2 / 0.3 atol = 1e-12
        @test MS.resolve(at, at.mouths[1].c .+ (0.9, 0.0, 0.0))[2] == 0
    end

    @testset "exact Ellis is a fixed point of the join" begin
        map = MS.GridMap(96, 0.5, 26.0, 60.0, (0.0, 0.0, 0.0))
        at = MS.Atlas([cut((-6.0, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)), cut((6.0, 0.5, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
        centres = [MS.Centre(m.c, WH, 1.5 * MS.donorreach(m)) for m in at.mouths]; notes = String[]
        boxes = MS.layout(map, centres, 32, 3, 400 << 20, notes)
        @test isempty(notes)
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); nv = 32, centres)
        value(g, x, v) = begin
            m = len3(x .- at.mouths[1].c) < len3(x .- at.mouths[2].c) ? 1 : 2
            rho = max(len3(x .- at.mouths[m].c), 0.05)
            v == 0 ? 1 / ellispsi2(rho)^2 : v in (1, 4, 6, 17) ? 1.0 : v == 30 ? (m == 1 ? 1 : -1) * MS.ellisphi(rho, WA) : 0.0
        end
        for g in gs.grids
            n = g.n; u = zeros(FT, 32 * g.N)
            for v in 0:31, k in 0:n-1, j in 0:n-1, i in 0:n-1
                u[v*g.N+(k*n+j)*n+i+1] = value(g, MS.node(g, i, j, k), v)
            end
            copyto!(g.u, u)
        end
        joins, holds, insides = MS.jointables(gs, at)
        @test length(unique(j[1] for j in joins)) == 2
        @testset "made on several threads, the tables are the one-thread tables, row for row" begin
            push!(at.bulges, MS.Bulge(1, at.mouths[1].c .+ (0.9, 0.1, 0.0), 0.3))
            try
                for closing in (false, true)
                    at.closing[1] = closing
                    one = MS.jointables(gs, at; threaded = false); many = MS.jointables(gs, at)
                    @test !isempty(one[1]) && !isempty(one[3]) && (closing || !isempty(one[2]))   # (closing, no node is held)
                    @test one == many
                end
            finally
                at.closing[1] = false; empty!(at.bulges)      # the tests below want the plain atlas
            end
        end
        # spoil the nodes the join must fill, so that passing means it filled them, from evolved nodes alone, in one pass
        for (gi, _, idx, _) in joins
            g = gs.grids[gi]; u = host(g.u)
            for e in 1:4:length(idx), v in 0:31
                u[v*g.N+idx[e]] += 0.2
            end
            copyto!(g.u, u)
        end
        MS.setatlas!(gs, at)
        MS.join!(gs, g -> g.u); MS.wait!(gs)
        worst = 0.0; worstgam = 0.0; count = 0
        for (gi, _, idx, _) in joins
            g = gs.grids[gi]; u = host(g.u); n = g.n; mid = g.box.origin .+ (n - 1) * g.box.h / 2
            m = len3(mid .- at.mouths[1].c) < len3(mid .- at.mouths[2].c) ? 1 : 2
            for e in 1:4:length(idx)
                p = idx[e]; q = p - 1; count += 1
                x = MS.node(g, q % n, q ÷ n % n, q ÷ (n * n))
                for v in 0:31
                    v in 14:16 && (worstgam = max(worstgam, abs(u[v*g.N+p])); continue)
                    v in 21:29 && continue
                    want = value(g, x, v)
                    worst = max(worst, abs(u[v*g.N+p] - want) / (v == 0 ? want : 1))
                end
            end
        end
        @test count > 2000
        @test worst < 2e-4
        @test worstgam < 2e-3                              # Γ̃ vanishes for exact Ellis
        for (gi, list) in holds                            # held nodes are flat
            @test host(gs.grids[gi].u)[list[1]] == 1
        end
        @test sum(length(l) for (_, l) in insides) > count
    end

    @testset "at closing, a mouth's lapse is pre-collapsed: √χ within 3a/4, blended back to the evolved lapse by a" begin
        map = MS.GridMap(96, 0.5, 26.0, 60.0, (0.0, 0.0, 0.0))
        at = MS.Atlas([cut((-6.0, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)), cut((6.0, 0.5, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
        centres = [MS.Centre(m.c, WH, 1.5 * MS.donorreach(m)) for m in at.mouths]; notes = String[]
        boxes = MS.layout(map, centres, 32, 3, 400 << 20, notes)
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); nv = 32, centres)
        mc = at.mouths[1]
        # a puncture-like χ, a lapse of 1, except a pocket already below √χ (it stays: the lapse is only ever lowered)
        chi(x) = (r2 = sum(abs2, x .- mc.c); r2 / (r2 + 0.25))
        low(x) = len3(x .- (mc.c .+ (0.4, 0.0, 0.0))) < 0.1
        for g in gs.grids
            n = g.n; u = zeros(FT, 32 * g.N)
            for k in 0:n-1, j in 0:n-1, i in 0:n-1
                x = MS.node(g, i, j, k); p = (k * n + j) * n + i + 1
                u[p] = chi(x); u[17*g.N+p] = low(x) ? 0.05 : 1.0
            end
            copyto!(g.u, u)
        end
        MS.precollapse!(gs, mc)
        worst = 0.0; seen = 0
        for g in gs.grids
            u = host(g.u); n = g.n
            for k in 0:n-1, j in 0:n-1, i in 0:n-1
                x = MS.node(g, i, j, k); p = (k * n + j) * n + i + 1; rho = len3(x .- mc.c); al = u[17*g.N+p]; s = sqrt(chi(x))
                if low(x)
                    worst = max(worst, abs(al - 0.05))
                elseif rho <= 0.75 * WA
                    worst = max(worst, abs(al - s)); seen += 1
                elseif rho >= WA
                    worst = max(worst, abs(al - 1))
                else
                    (al < s - 1e-6 || al > 1 + 1e-6) && (worst = Inf)
                end
            end
        end
        @test seen > 1000
        @test worst < 1e-5
    end

    @testset "the starting data of a lone wormhole are the Ellis wormhole" begin
        apart = 80.0; n0 = 128
        at = MS.Atlas([cut((-apart / 2, 0.0, 0.0), 0, MS.UNIT_FRAME...), cut((apart / 2, 0.0, 0.0), 1, MS.UNIT_FRAME...)])
        centres = [MS.Centre(m.c, WH, 1.5 * MS.donorreach(m)) for m in at.mouths]
        half = apart / 2 + 1.5 * MS.donorreach(at.mouths[1]) + 1
        levels = 1
        while WH * 2.0^levels * (n0 ÷ 2 - 22 - 12) < half
            levels += 1
        end
        map = MS.GridMap(n0, WH * 2.0^levels, Float64(n0 ÷ 2 - 22), max(60.0, 6 * half), (0.0, 0.0, 0.0)); notes = String[]
        boxes = MS.layout(map, centres, 32, levels, 600 << 20, notes)
        @test isempty(notes) && maximum(b.level for b in boxes) == levels
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); nv = 32, centres)
        u, phi, before, after, sweeps, mu = MS.relaxwormholedata(gs, at, x -> 1.0, x -> (0.0, 0.0, 0.0), x -> 0.0, x -> 0.0, nothing, x -> any(m -> len3(x .- m.c) < 4 * m.a, at.mouths))
        @info "wormhole starting data" grids = length(gs.grids) before after sweeps mu
        @test after < 2e-2 * before || after < 1e-5
        worstpsi = 0.0; worstphi = 0.0
        for m in 1:2
            mc = at.mouths[m]; g = MS.finest(gs, mc.c); gi = findfirst(q -> q === g, gs.grids); offset = nothing; n = g.n
            for k in 4:2:n-5, j in 4:2:n-5, i in 4:2:n-5
                rho = len3(MS.node(g, i, j, k) .- mc.c)
                (rho < WA || rho > 4WA) && continue
                p = (k * n + j) * n + i + 1; psi = 1 + u[gi][p]
                worstpsi = max(worstpsi, abs(psi^2 / ellispsi2(rho) - 1))
                exact = (m == 1 ? 1 : -1) * MS.ellisphi(rho, WA)
                offset === nothing && (offset = phi[gi][p] - exact)
                worstphi = max(worstphi, abs(phi[gi][p] - exact - offset))
            end
        end
        @test worstpsi < 0.01
        @test worstphi < 0.01 * MS.PERIOD
    end
end

@testset "light: picking slices, and a ray through a mouth" begin
    t = collect(0.0:1.0:99.0)
    @test MS.pickslices(t, 1, 100, 4, Tuple{Float64,Float64}[], Tuple{Float64,Float64}[]) == [1, 34, 67, 100]
    p = MS.pickslices(t, 1, 100, 20, [(40.0, 49.0)], Tuple{Float64,Float64}[])
    @test length(p) == 20 && issorted(p) && count(i -> 40 <= t[i] <= 49, p) >= 10 && p[1] == 1 && p[end] == 100
    @test MS.thintobudget([1, 2, 3, 4, 5], i -> 10, 30) == [1, 3, 5]
    @test MS.thintobudget([1, 2, 3], i -> 10, 5) == [3]
    @test MS.recordbefore([0.0, 1.0, 2.0, 3.0], 2.5) == 2
    # the blocks kept between frames: the least recently used go first, down to the cap, and none the frame reads
    c = MS.LightCache()
    for (sl, tick) in ((1, 1), (2, 2), (3, 3), (4, 4), (5, 5))
        c.derived[(sl, 0)] = zeros(Float16, 100); c.used[(sl, 0)] = tick       # 200 bytes each
    end
    MS.trim!(c, [1], 600)
    @test sort(first.(collect(keys(c.derived)))) == [1, 4, 5] && sort(first.(collect(keys(c.used)))) == [1, 4, 5]
    MS.trim!(c, [1, 4, 5], 0)
    @test length(c.derived) == 3                                                # what is read now is never dropped
    # how much is kept: 32 GB, or four frames' worth if more, or MOGRAPH_LIGHT_CACHE_GB
    @test MS.lightkeep(1 << 30) == 32 << 30 && MS.lightkeep(10 << 30) == 40 << 30
    withenv("MOGRAPH_LIGHT_CACHE_GB" => "2") do
        @test MS.lightkeep(1 << 20) == 2 << 30
    end
    # a header with nothing but two mouths (the second's frame turned): a ray is carried as the atlas carries a point,
    # and its momentum by the inverse transpose of the map's derivative, so p·dx is kept
    at = turned()
    h = Float32[1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0]                # the head (LIGHT_HEAD), then level 0's one node time
    for m in at.mouths
        append!(h, (m.c..., m.a, m.ex..., m.ey..., m.ez..., 0, 0, 0))
    end
    x = at.mouths[1].c .+ (0.3, 0.2, -0.1); pin = (0.4, -0.7, 0.2)
    y, q, m = MS.crosslight(x, pin, h)
    @test m == 0
    @test len3(y .- MS.mapthrough(at, 1, x)) < 1e-5
    j = MS.jacobian(at, 1, x)
    for k in 1:3                                           # p_k = q_m ∂y^m/∂x^k
        @test q[1] * j[k] + q[2] * j[3+k] + q[3] * j[6+k] ≈ pin[k] atol = 1e-5
    end
    @test MS.crosslight(at.mouths[1].c .+ (2.0, 0.0, 0.0), pin, h)[3] == -1
end
