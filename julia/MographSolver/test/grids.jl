# Where the refinement boxes go, and the tables that fill one grid from another (GridLayoutTests and TransferTests of
# the C# solver, carried over).
const G0 = MS.GridMap(96, 1.0, 20.0, 200.0, (3.0, -2.0, 1.0))   # level 0: 96 nodes, core spacing 1, core ±20 cells, edge at 200
const PLENTY = 1 << 40
centre(x, s, r) = MS.Centre(Float64.(x), s, r)

function checknesting(boxes)
    @test boxes[1].level == 0 && boxes[1].parent == 0
    for i in 2:length(boxes)
        b = boxes[i]; p = boxes[b.parent]
        @test p.level == b.level - 1
        @test b.h ≈ G0.h / 2.0^b.level atol = 1e-12
        @test iseven(b.n - 1)
        if p.level == 0
            @test all(MS.lo(b) .>= G0.center .- 20 .- 1e-9) && all(MS.hi(b) .<= G0.center .+ 20 .+ 1e-9)     # inside level 0's core
            continue
        end
        k = (b.origin .- p.origin) ./ p.h
        @test all(abs.(k .- round.(k)) .< 1e-9)                                                             # its origin is a node of its parent
        @test all(MS.lo(b) .>= MS.lo(p) .+ MS.MARGIN * p.h .- 1e-9) && all(MS.hi(b) .<= MS.hi(p) .- MS.MARGIN * p.h .+ 1e-9)
    end
    for i in 2:length(boxes), j in i+1:length(boxes)       # no two boxes of one level overlap or nearly touch
        boxes[i].level == boxes[j].level || continue
        g = maximum(max.(MS.lo(boxes[i]) .- MS.hi(boxes[j]), MS.lo(boxes[j]) .- MS.hi(boxes[i])))
        @test g >= MS.MARGIN * boxes[i].h - 1e-9
    end
end
levelcount(boxes, l) = count(b -> b.level == l, boxes)

@testset "grid map" begin
    @test MS.outer(G0) ≈ 200 rtol = 1e-9
    @test G0.x[49] - G0.x[48] ≈ 1 rtol = 1e-2                    # the core's spacing
    @test G0.x == -reverse(G0.x)
    for x in (-150.3, -19.7, 0.2, 33.3, 120.0)                   # xismooth inverts the map
        q = MS.xismooth(G0, x); i = floor(Int, q)
        # check against the node positions by sixth-order interpolation of x over the index
        b = clamp(i - 2, 0, G0.n - 6); xx = 0.0
        for k in 0:5
            w = 1.0
            for m in 0:5; m != k && (w *= (q - (b + m)) / (k - m)); end
            xx += w * G0.x[b+k+1]
        end
        @test xx ≈ x atol = 2e-4 * max(1, abs(x))
    end
    @test MS.xi(G0, -1e9) == 0 && MS.xi(G0, 1e9) == 95
end

@testset "layout" begin
    @testset "one centre makes a nested tower" begin
        notes = String[]; c = centre((4.3, -1.1, 0.7), 0.125, 1.5)
        boxes = MS.layout(G0, [c], 32, 6, PLENTY, notes)
        @test length(boxes) == 4                                 # level 0 and levels 1–3 (spacing 1/8)
        checknesting(boxes); @test isempty(notes)
        @test all(b -> MS.holds(b, c.x, 8), boxes[2:end])
        @test MS.holds(boxes[end], c.x .+ (1.5, 0, 0)) && MS.holds(boxes[end], c.x .- (0, 0, 1.5))
    end
    @testset "two far centres make two towers that share no level" begin
        boxes = MS.layout(G0, [centre((-9, -2, 1), 0.25, 1), centre((15, -2, 1), 0.25, 1)], 16, 6, PLENTY, String[])
        checknesting(boxes); @test levelcount(boxes, 1) == 2 && levelcount(boxes, 2) == 2
    end
    @testset "two near centres merge at the levels where they touch, and only there" begin
        boxes = MS.layout(G0, [centre((1, -2, 1), 0.125, 0.5), centre((6, -2, 1), 0.125, 0.5)], 16, 6, PLENTY, String[])
        checknesting(boxes); @test levelcount(boxes, 1) == 1 && levelcount(boxes, 3) == 2
        both = only(filter(b -> b.level == 1, boxes))
        @test MS.holds(both, (1.0, -2.0, 1.0), 4) && MS.holds(both, (6.0, -2.0, 1.0), 4)
    end
    @testset "a box never leaves the core" begin
        notes = String[]
        near = MS.layout(G0, [centre((20, -2, 1), 0.5, 1)], 16, 6, PLENTY, notes)
        checknesting(near); @test length(near) == 2 && isempty(notes) && MS.holds(near[2], (20.0, -2.0, 1.0))
        outside = MS.layout(G0, [centre((3, -2, 1), 0.25, 30)], 16, 6, PLENTY, notes)      # must reach ±30: wider than the core
        @test length(outside) == 1 && length(notes) == 1
    end
    @testset "too much memory drops the finest level, with a note" begin
        notes = String[]; c = centre((3, -2, 1), 0.125, 1)
        all_ = MS.layout(G0, [c], 32, 6, PLENTY, String[]); bytes = sum(4 * b.n^3 for b in all_)
        less = MS.layout(G0, [c], 32, 6, bytes - 1, notes)
        @test maximum(b.level for b in less) == maximum(b.level for b in all_) - 1 && length(notes) == 1
        checknesting(less)
    end
    @testset "no centres gives level 0 only" begin
        @test length(MS.layout(G0, MS.Centre[], 32, 6, PLENTY, String[])) == 1
        @test length(MS.layout(G0, [centre((0, 0, 0), 2, 1)], 32, 6, PLENTY, String[])) == 1   # level 0 is fine enough
    end
    @testset "a tower at the core's edge stays nested" begin
        notes = String[]; x = (21.0, -2.0, 1.0)
        boxes = MS.layout(G0, [centre(x, 0.125, 1.5)], 32, 6, PLENTY, notes)
        checknesting(boxes); @test 1 <= length(boxes) <= 3
        @test all(b -> MS.holds(b, x), boxes[2:end]) && any(contains("too far"), notes)
    end
    @testset "a body its boxes cannot reach loses them, with a note" begin
        notes = String[]; x = (22.5, -2.0, 1.0)
        boxes = MS.layout(G0, [centre(x, 1 / 32, 2.5)], 32, 5, PLENTY, notes)
        @test any(contains("too far"), notes) && length(boxes) < 6 && all(b -> MS.holds(b, x), boxes[2:end])
    end
end

@testset "transfers between grids" begin
    nv = 3; GT = MS.GridMap(64, 1.0, 27.0, 120.0, (0.5, 0.0, -1.0)); top = MS.Box(0, GT.n, GT.h, GT.center .+ GT.x[1], 0)
    pos(b, m, i, j, k) = (MS.nodex(b, m, 1, i), MS.nodex(b, m, 2, j), MS.nodex(b, m, 3, k))
    function fill(b, m, f)
        n = b.n; u = zeros(FT, nv * n^3)
        for v in 0:nv-1, k in 0:n-1, j in 0:n-1, i in 0:n-1
            u[v*n^3+(k*n+j)*n+i+1] = f(pos(b, m, i, j, k), v)
        end
        dev(u)
    end
    function run(dst, dm, db, src, sm, sb, kind)
        tab = dev(MS.transfertable(FT, dst, dm, src, sm, kind))
        MS.transfer!(BE, 256)(db, sb, tab, Int32(dst.n), Int32(dst.n^3), Int32(src.n), Int32(src.n^3), Int32(nv), Int32(kind == MS.Edges); ndrange = dst.n^3)
        KA.synchronize(BE)
    end
    function compare(b, m, buf, f, where)
        n = b.n; u = host(buf); err = 0.0; big = 0.0; cnt = 0
        for v in 0:nv-1, k in 0:n-1, j in 0:n-1, i in 0:n-1
            where(i, j, k) || continue
            want = f(pos(b, m, i, j, k), v); cnt += 1
            err = max(err, abs(u[v*n^3+(k*n+j)*n+i+1] - want)); big = max(big, abs(want))
        end
        err / big, cnt
    end
    edge(b, i, j, k) = any(<(3), (i, j, k)) || any(>=(b.n - 3), (i, j, k))
    parent = MS.Box(1, 41, 0.5, (-10.0, -10.0, -10.0), 1); child = MS.Box(2, 33, 0.25, (-4.0, -3.5, -5.0), 2)

    @testset "edges reproduce a polynomial of degree 5 exactly" begin
        f(x, v) = (v + 1) * ((x[1] / 10)^5 - 2 * (x[1] / 10)^2 * (x[2] / 10)^3 + (x[3] / 10)^4)
        pb = fill(parent, nothing, f); cb = fill(child, nothing, (_, _) -> 7)
        run(child, nothing, cb, parent, nothing, pb, MS.Edges)
        e, n = compare(child, nothing, cb, f, (i, j, k) -> edge(child, i, j, k))
        @test n > 0 && e < (FT == Float64 ? 1e-12 : 1e-4)
        @test compare(child, nothing, cb, (_, _) -> 7, (i, j, k) -> !edge(child, i, j, k))[1] == 0     # the interior is untouched
    end
    @testset "edges from the stretched level 0 are sixth order" begin
        function err(scale)
            f(x, v) = sin(x[1] / scale) * cos(2 * x[2] / scale) + 0.3 * sin(x[3] / scale)
            ch = MS.Box(1, 33, 0.5, (-7.25, -8.0, -9.1), 1)
            pb = fill(top, GT, f); cb = fill(ch, nothing, (_, _) -> 0)
            run(ch, nothing, cb, top, GT, pb, MS.Edges)
            compare(ch, nothing, cb, f, (i, j, k) -> edge(ch, i, j, k))[1]
        end
        coarse = err(3); fine = err(6)
        @test fine < coarse / 40
    end
    @testset "covered copies coincident nodes exactly and leaves the rest alone" begin
        f(x, v) = sin(x[1]) + x[2] * x[3] + v
        pb = fill(parent, nothing, (_, _) -> -5); cb = fill(child, nothing, f)
        run(parent, nothing, pb, child, nothing, cb, MS.Covered)
        inn(i, j, k) = MS.holds(child, pos(parent, nothing, i, j, k), 6)
        e, n = compare(parent, nothing, pb, f, inn)
        @test n == 11^3 * nv && e < 1e-6                         # the child 6 nodes in: child nodes 6…26, every other one a parent node
        @test compare(parent, nothing, pb, (_, _) -> -5, (i, j, k) -> !inn(i, j, k))[1] == 0
    end
    @testset "all fills every node the source holds" begin
        moved = MS.Box(2, 33, 0.25, (-3.0, -3.5, -5.0), 2)      # four cells along x
        f(x, v) = cos(x[1]) * x[2] + v * x[3]
        ob = fill(child, nothing, f); nb = fill(moved, nothing, (_, _) -> 9)
        run(moved, nothing, nb, child, nothing, ob, MS.All)
        e, n = compare(moved, nothing, nb, f, (i, j, k) -> i <= 28)
        @test n == 29 * 33 * 33 * nv && e < 1e-6
        @test compare(moved, nothing, nb, (_, _) -> 9, (i, j, k) -> i > 28)[1] == 0
    end
end
