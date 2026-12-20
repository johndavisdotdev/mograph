# The grids stepping together.
const L0 = MS.GridMap(48, 0.5, 12.0, 40.0, (0.0, 0.0, 0.0))
"Set every grid's state from f(x, v) (v: 0-based variable)."
function fillgrids!(gs, f)
    for g in gs.grids
        n = g.n; u = zeros(FT, gs.nv * g.N)
        for v in 0:gs.nv-1, k in 0:n-1, j in 0:n-1, i in 0:n-1
            u[v*g.N+(k*n+j)*n+i+1] = f(MS.node(g, i, j, k), v)
        end
        copyto!(g.u, u)
    end
end
flatvalue(x, v) = v in (0, 1, 4, 6, 17) ? 1.0 : 0.0
function puncturevalue(x, v; M = 1.0)
    psi = 1 + M / (2 * sqrt(sum(abs2, x)))
    v == 0 ? psi^-4 : v == 17 ? psi^-2 : flatvalue(x, v)
end
function makeset(levels; kw...)
    c = [MS.Centre((0.0, 0.0, 0.0), 0.5 / 2^levels, 1.0)]
    boxes = MS.layout(L0, c, 24, levels, 1 << 40, String[])
    MS.GridSet(BE, FT, L0, boxes, MS.Params{FT}(dt = 0.25 * 0.5 / 2^levels); centres = c, kw...)
end
hostu(g) = host(g.u)

@testset "grid set" begin
    @testset "the layout it is given" begin
        gs = makeset(2)
        @test [g.box.level for g in gs.grids] == [0, 1, 2] && [g.parent for g in gs.grids] == [0, 1, 2]
        @test MS.finest(gs, (0.1, 0.0, 0.0)) === gs.grids[3] && MS.finest(gs, (5.0, 0.0, 0.0)) === gs.grids[1] && MS.finest(gs, (1e3, 0.0, 0.0)) === nothing
        @test MS.holding(gs, (0.0, 0.0, 0.0), 0.5) === gs.grids[3] && MS.holding(gs, (0.0, 0.0, 0.0), 2.5) === gs.grids[2] && MS.holding(gs, (0.0, 0.0, 0.0), 30.0) === nothing
        @test MS.covered(gs, 1, (0.0, 0.0, 0.0)) && MS.covered(gs, 2, (0.0, 0.0, 0.0)) && !MS.covered(gs, 3, (0.0, 0.0, 0.0)) && !MS.covered(gs, 1, (5.5, 0.0, 0.0))
        @test MS.spacing(gs.grids[1], (30.0, 0.0, 0.0)) > 1 && MS.spacing(gs.grids[3], (0.0, 0.0, 0.0)) == 0.125
    end

    @testset "tying the grids: parents take their children's interiors, children their parents' edges" begin
        gs = makeset(2)
        f(x, v) = (v + 1) * (1 + 0.1 * x[1] - 0.05 * x[2] * x[3] + 0.01 * x[1]^3)       # the tables reproduce this exactly
        fillgrids!(gs, f)
        for (gi, mark) in ((2, -3.0), (3, 5.0))          # spoil a child's edge and its parent's covered nodes
            g = gs.grids[gi]; u = hostu(g); u[1:g.n^2] .= mark; copyto!(g.u, u)
        end
        p = gs.grids[2]; up = hostu(p); c = (p.n ÷ 2 * p.n + p.n ÷ 2) * p.n + p.n ÷ 2 + 1; up[c] = 99; copyto!(p.u, up)
        MS.sync!(gs, g -> g.u); MS.wait!(gs)
        for (gi, g) in enumerate(gs.grids)
            u = hostu(g); n = g.n; worst = 0.0
            for v in (0, 20), k in 0:n-1, j in 0:n-1, i in 0:n-1
                g.map === nothing || maximum(abs, MS.node(g, i, j, k)) < 5 || continue      # level 0's stretched part is not polynomial in the index
                worst = max(worst, abs(u[v*g.N+(k*n+j)*n+i+1] - f(MS.node(g, i, j, k), v)) / (v + 1))
            end
            # level 1's edge is read from level 0, whose nodes are (slightly) stretched even in its core: sixth order, not exact
            @test worst < (gi == 2 ? 1e-4 : tolr(1e-11, 2e-5))
            gi == 2 && @test worst > 0
        end
    end

    @testset "flat space stays flat on three levels" begin
        gs = makeset(2); fillgrids!(gs, flatvalue)
        MS.step!(gs, 3); MS.wait!(gs)
        for g in gs.grids
            u = hostu(g)
            @test maximum(abs(u[v*g.N+p] - flatvalue(nothing, v)) for v in 0:20, p in 1:97:g.N) <= tolr(1e-13, 1e-5)
        end
        @test MS.hamnorm(gs) <= tolr(1e-11, 1e-3)
    end

    @testset "a hole at rest: refinement brings the constraint down, and stepping keeps it" begin
        within(x, d) = sum(abs2, d) < 25; skip(x) = sum(abs2, x) < 0.6^2
        norms = Float64[]
        for levels in (0, 2)
            gs = makeset(levels); fillgrids!(gs, puncturevalue)
            push!(norms, MS.hamnorm(gs, within, skip))
            if levels == 2
                MS.step!(gs, 8); MS.wait!(gs)
                after = MS.hamnorm(gs, within, skip)
                @info "hole at rest" coarse = norms[1] refined = norms[2] after8 = after
                @test isfinite(after) && after < 3 * norms[2] + tolr(0, 1e-3)
                a0 = [hostu(g)[17*g.N+(g.n÷2*g.n+g.n÷2)*g.n+g.n÷2+1] for g in gs.grids]
                @test all(isfinite, a0) && all(0 .<= a0 .<= 1)
            end
        end
        @test norms[2] < norms[1] / 4
    end

    @testset "regridding follows a body and carries the data" begin
        gs = makeset(2); notes = String[]
        f(x, v) = (v + 1) * (1 + 0.1 * x[1] - 0.05 * x[2] * x[3] + 0.01 * x[1]^3)
        fillgrids!(gs, f)
        near = [MS.Centre((0.5, 0.0, 0.0), 0.125, 1.0)]                     # 4 finest cells: not far enough
        @test !MS.regrid!(gs, near, 24, 2, 1 << 40, notes) && gs.regrids == 0
        far = [MS.Centre((2.0, -1.0, 0.0), 0.125, 1.0)]
        old = copy(gs.grids)
        @test MS.regrid!(gs, far, 24, 2, 1 << 40, notes) && gs.regrids == 1
        @test gs.grids[1] === old[1] && length(gs.grids) == 3 && MS.holds(gs.grids[3], (2.0, -1.0, 0.0), 8)
        for g in gs.grids[2:end]
            u = hostu(g); n = g.n
            worst = maximum(abs(u[v*g.N+(k*n+j)*n+i+1] - f(MS.node(g, i, j, k), v)) / (v + 1) for v in (0, 20), k in 0:5:n-1, j in 0:n-1, i in 0:n-1)
            @test worst < 1e-4                      # a new box is read from level 0 (stretched: sixth order, not exact)
        end
        @test !MS.regrid!(gs, far, 24, 2, 1 << 40, notes)                   # nothing moved since
        @test MS.regrid!(gs, MS.Centre[], 24, 2, 1 << 40, notes) && length(gs.grids) == 1
    end
end

# The stepping before its copies were taken out (u0 and acc copied from u at the start of a step, u copied from acc at
# its end): what the stepping must still give, bit for bit.
function oldstep!(gs::MS.GridSet{T}, count = 1) where T
    be = gs.backend; par = gs.par
    for _ in 1:count
        for g in gs.grids
            copyto!(g.u0, g.u); copyto!(g.acc, g.u)
        end
        for st in 1:4
            st > 1 && MS.tied(gs) && MS.sync!(gs, g -> g.t)
            for g in gs.grids
                MS.rhsall!(gs, g, st == 1 ? g.u : g.t)
                MS.rk_update!(be, MS.GROUP)(g.t, g.acc, g.k, g.u0, par.dt, T(MS.RK_A[st]), T(MS.RK_B[st]); ndrange = gs.nv * g.N)
            end
        end
        for g in gs.grids
            copyto!(g.u, g.acc)
        end
        MS.tied(gs) && MS.sync!(gs, g -> g.u)
        for g in gs.grids
            MS.enforce!(be, MS.GROUP)(g.u, Int32(g.N), par.chifloor; ndrange = g.N)
        end
    end
end

@testset "a step without its copies is the same step, bit for bit" begin
    a = makeset(2); b = makeset(2)
    for gs in (a, b)
        fillgrids!(gs, puncturevalue); MS.prepare!(gs)
    end
    oldstep!(a, 3); MS.step!(b, 3); MS.wait!(a); MS.wait!(b)
    for (ga, gb) in zip(a.grids, b.grids)
        @test hostu(ga) == hostu(gb)
    end
    @test hostu(a.grids[3]) != (fillgrids!(a, puncturevalue); MS.prepare!(a); hostu(a.grids[3]))      # and the steps did something
end

@testset "subcycling" begin
    within(x, d) = sum(abs2, d) < 25; skip(x) = sum(abs2, x) < 0.6^2
    away(g) = [p for p in 1:g.N if sum(abs2, MS.node(g, (p - 1) % g.n, (p - 1) ÷ g.n % g.n, (p - 1) ÷ g.n^2)) > 1.0]
    worst(a, b, g, nodes, nv) = maximum(abs(a[v*g.N+p] - b[v*g.N+p]) for v in 0:nv-1, p in nodes)

    @testset "the groups" begin
        gs = makeset(2; subcycle = true)
        @test gs.maxgroup == 2 && [g.group for g in gs.grids] == [0, 1, 2] && [g.span for g in gs.grids] == [4, 2, 1]
        @test MS.aligned(gs) && MS.alignedsteps(gs) == 4
        @test gs.grids[1].d1 !== nothing && gs.grids[3].d1 === nothing
        capped = makeset(2; subcycle = true, cap = 1)
        @test capped.maxgroup == 1 && [g.group for g in capped.grids] == [0, 0, 1] && [g.span for g in capped.grids] == [2, 2, 1]
        together = makeset(2)
        @test together.maxgroup == 0 && all(g.group == 0 && g.span == 1 && g.d1 === nothing for g in together.grids)
    end

    @testset "with one level, subcycling changes nothing" begin
        a = makeset(0); b = makeset(0; subcycle = true)
        for gs in (a, b)
            fillgrids!(gs, puncturevalue); MS.prepare!(gs)
        end
        MS.step!(a, 3); MS.step!(b, 3); MS.wait!(a); MS.wait!(b)
        @test hostu(a.grids[1]) == hostu(b.grids[1])
    end

    @testset "a step's dense output: the step at its ends, and a half step in between" begin
        # level 0 takes one step of 2 dt (it is ahead after one finest step); a set stepping together takes dt at a time
        sub = makeset(1; subcycle = true); ref = makeset(1)
        for gs in (sub, ref)
            fillgrids!(gs, puncturevalue); MS.prepare!(gs)
        end
        start = hostu(sub.grids[1])
        MS.substep!(sub); MS.wait!(sub)
        g = sub.grids[1]; nodes = away(g)
        @test MS.ahead(sub, g) && !MS.ahead(sub, sub.grids[2]) && !MS.aligned(sub)
        @test host(g.u0) == start
        scratch = similar(g.u)
        ev(th) = (MS.dense_eval!(sub.backend, MS.GROUP)(scratch, g.u0, g.d1, g.d2, g.d3, FT(sub.par.dt * g.span), FT(th); ndrange = sub.nv * g.N); MS.wait!(sub); host(scratch))
        @test worst(ev(1), hostu(g), g, nodes, sub.nv) <= tolr(1e-13, 2e-6)
        @test ev(0) == start
        # the half-way state against two steps' worth of stepping together (level 0 away from the box: the two differ
        # only by what a step of 2 dt differs from two of dt)
        MS.step!(ref, 1); MS.wait!(ref); mid = hostu(ref.grids[1])
        MS.step!(ref, 1); MS.wait!(ref); fin = hostu(ref.grids[1])
        far = [p for p in nodes if sum(abs2, MS.node(g, (p - 1) % g.n, (p - 1) ÷ g.n % g.n, (p - 1) ÷ g.n^2)) > 8.0^2]
        enddiff = worst(hostu(g), fin, g, far, sub.nv); middiff = worst(ev(0.5), mid, g, far, sub.nv)
        moved = worst(fin, start, g, far, sub.nv)
        @info "dense output" moved enddiff middiff
        @test moved > 0 && middiff <= 20 * enddiff + tolr(1e-12, 2e-6)
        @test host(MS.present!(sub, g)) == ev(0.5) && MS.present!(sub, sub.grids[2]) === sub.grids[2].u
    end

    @testset "flat space stays flat, subcycled on three levels" begin
        gs = makeset(2; subcycle = true); fillgrids!(gs, flatvalue)
        MS.step!(gs, 8); MS.wait!(gs)
        @test MS.aligned(gs)
        for g in gs.grids
            u = hostu(g)
            @test maximum(abs(u[v*g.N+p] - flatvalue(nothing, v)) for v in 0:20, p in 1:97:g.N) <= tolr(1e-13, 1e-5)
        end
        @test MS.hamnorm(gs) <= tolr(1e-11, 1e-3)
    end

    @testset "a hole at rest, subcycled: the constraint and the state as when stepping together" begin
        a = makeset(2); b = makeset(2; subcycle = true)
        for gs in (a, b)
            fillgrids!(gs, puncturevalue); MS.prepare!(gs)
        end
        h0 = MS.hamnorm(a, within, skip)
        MS.step!(a, 16); MS.step!(b, 16); MS.wait!(a); MS.wait!(b)
        ha = MS.hamnorm(a, within, skip); hb = MS.hamnorm(b, within, skip)
        diffs = [worst(hostu(ga), hostu(gb), ga, away(ga), 21) for (ga, gb) in zip(a.grids, b.grids)]
        lapse = [maximum(abs(hostu(ga)[17*ga.N+p] - hostu(gb)[17*gb.N+p]) for p in away(ga)) for (ga, gb) in zip(a.grids, b.grids)]
        @info "hole at rest, subcycled" start = h0 together = ha subcycled = hb diffs lapse
        @test isfinite(hb) && hb <= 1.5 * ha + tolr(0, 1e-3)
        @test maximum(lapse) <= 2e-3
    end

    @testset "the boxes move only when all grids are at one time" begin
        gs = makeset(2; subcycle = true); fillgrids!(gs, puncturevalue); MS.prepare!(gs)
        MS.substep!(gs)
        @test_throws ErrorException MS.regrid!(gs, [MS.Centre((2.0, 0.0, 0.0), 0.125, 1.0)], 24, 2, 1 << 40, String[])
        MS.step!(gs, 3); MS.wait!(gs)
        @test MS.aligned(gs)
        @test MS.regrid!(gs, [MS.Centre((2.0, 0.0, 0.0), 0.125, 1.0)], 24, 2, 1 << 40, String[])
        @test MS.aligned(gs) && [g.span for g in gs.grids] == [4, 2, 1]
        MS.step!(gs, 4); MS.wait!(gs)
        @test all(isfinite, hostu(gs.grids[end]))
    end
end
