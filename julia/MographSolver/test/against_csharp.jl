# The Julia solver against the C# one, from what the C# solver wrote (Mograph.Tests/SolverDumpTests.cs with
# MOGRAPH_DUMP_DIR set; give the same directory here as MOGRAPH_CSHARP_REF). Levels A and C of the design's "Equality":
# one right-hand side and the constraint on the C# starting state, and the state 16 steps on. Each is evaluated here in
# single and in double precision (the one that is not this run's precision, on the CPU).
using TOML, Printf

const REF = get(ENV, "MOGRAPH_CSHARP_REF", "")
readbin(path, ::Type{T}) where T = (a = Vector{T}(undef, filesize(path) ÷ sizeof(T)); read!(path, a); a)
v3t(a) = (Float64(a[1]), Float64(a[2]), Float64(a[3]))

"The grids of a dump on a backend, holding its starting state."
function loadset(be, ::Type{T}, dir, m) where T
    mp = m["map"]
    map = MS.GridMap(mp["n"], mp["h"], mp["core"], mp["k"], v3t(mp["center"]), readbin(joinpath(dir, "map_x.bin"), Float64), readbin(joinpath(dir, "map_j.bin"), Float64), readbin(joinpath(dir, "map_c2.bin"), Float64))
    boxes = [MS.Box(b["level"], b["n"], b["h"], v3t(b["origin"]), b["parent"] + 1) for b in m["box"]]
    par = MS.Params{T}(m["sigma"], m["sigma"], m["eta"], m["gamma"], m["rhoatm"], m["dt"], m["alphaexc"], m["wmax"], m["chifloor"], 0.0)
    gs = MS.GridSet(be, T, map, boxes, par; hydro = m["hydro"], nv = m["nv"], flags = m["flags"])
    for (gi, g) in enumerate(gs.grids)
        copyto!(g.u, T.(readbin(joinpath(dir, "start_$(gi-1).bin"), Float32)))
        gs.hydro && MS.c2p!(gs, g, g.u)          # the fluid's primitives and matter terms (the dumped state has been through this already)
    end
    at = atlasof(m)
    if at !== nothing
        at.periods .= Float64.(m["atlas"]["periods"])
        MS.setatlas!(gs, at)
    end
    MS.wait!(gs)
    gs
end
"The mouths' cuts a dump was made with (nothing: no wormholes); the phantom field's periods are not set."
atlasof(m) = haskey(m, "mouth") ? MS.Atlas([MS.MouthCut(v3t(c["c"]), (0.0, 0.0, 0.0), v3t(c["ex"]), v3t(c["ey"]), v3t(c["ez"]), c["a"], c["ain"], c["depth"], c["wormhole"] + 1, c["side"]) for c in m["mouth"]]) : nothing

const VACUUM = (("χ", 0:0), ("γ̃", 1:6), ("K", 7:7), ("Ã", 8:13), ("Γ̃", 14:16), ("α", 17:17), ("β", 18:20))
const FLUID = (("D", 21:21), ("S", 22:24), ("τ", 25:25), ("DX", 26:29))
const PHANTOM = (("φ", 30:30), ("Π", 31:31))

"Nodes (1-based) of a grid more than 3 nodes from every puncture, and where a mouth's chart is evolved (not inside its cut)."
function awaynodes(g, punctures, at = nothing)
    n = g.n; keep = Int[]
    for k in 0:n-1, j in 0:n-1, i in 0:n-1
        x = MS.node(g, i, j, k); q = MS.index(g, x)
        at !== nothing && MS.insideain(at, x) != 0 && continue
        any(maximum(abs.(MS.index(g, c) .- q)) <= 3.5 for c in punctures) || push!(keep, (k * n + j) * n + i + 1)
    end
    keep
end
"""
Largest difference of a group of variables over the nodes, as a fraction of the group's largest magnitude in `b` (or in
`state`, if that is larger: a right-hand side that vanishes is measured against the field it changes).
"""
function dist(a, b, N, vars, nodes, state = nothing; floor = 0.0)
    d = 0.0; s = floor
    for v in vars, p in nodes
        x = Float64(a[v*N+p]); y = Float64(b[v*N+p])
        d = max(d, abs(x - y)); s = max(s, abs(y))
        state === nothing || (s = max(s, abs(Float64(state[v*N+p]))))
    end
    s == 0 ? d : d / s
end

"""
The size of the terms in a right-hand side on a grid with a phantom field: the largest second difference of φ, and of χ
over χ, per h². In a static wormhole the right-hand sides of K, Ã and Π are sums of terms this large that cancel, and
what is left is rounding and truncation: measured against itself, that says nothing.
"""
function termscale(g, u, nodes)
    n = g.n; N = g.N; h2 = g.box.h^2; c = 0.0
    for p in nodes
        q = p - 1; i = q % n; j = q ÷ n % n; k = q ÷ (n * n)
        (1 <= i <= n - 2 && 1 <= j <= n - 2 && 1 <= k <= n - 2) || continue
        for st in (1, n, n * n)
            c = max(c, abs(u[30N+p+st] - 2 * u[30N+p] + u[30N+p-st]) / h2, abs(u[p+st] - 2 * u[p] + u[p-st]) / (h2 * abs(u[p])))
        end
    end
    c
end

if isempty(REF)
    @info "MOGRAPH_CSHARP_REF not set: the comparison with the C# solver is skipped"
else
    other = FT == Float32 ? Float64 : Float32
    @testset "against the C# solver" begin
    @testset "$scene" for scene in filter(s -> isfile(joinpath(REF, s, "manifest.toml")) && (!haskey(ENV, "MOGRAPH_SCENES") || s in split(ENV["MOGRAPH_SCENES"], ",")), readdir(REF))
        dir = joinpath(REF, scene); m = TOML.parsefile(joinpath(dir, "manifest.toml"))
        punctures = [v3t(c["x"]) for c in get(m, "puncture", [])]
        GROUPS = m["hydro"] ? (VACUUM..., FLUID...) : m["nv"] == 32 ? (VACUUM..., PHANTOM...) : VACUUM
        cuts = atlasof(m)
        # the C# solver's measure of the constraint: with boxes, within 4 M of a hole or 2 R of a star (a cube); with one
        # grid, the cube of half-width lc about its centre; nowhere within 1.5 M of a hole
        bodies = vcat([(v3t(c["x"]), 4 * c["mass"]) for c in get(m, "puncture", [])], [(v3t(c["x"]), 2 * c["radius"]) for c in get(m, "star", [])],
                      [(v3t(c["c"]), 4 * c["a"]) for c in get(m, "mouth", [])])
        within(x, d) = m["levels"] == 0 ? maximum(abs.(d)) <= m["start"]["lc"] : any(maximum(abs.(x .- c)) <= w for (c, w) in bodies)
        inhole(x) = any(sqrt(sum(abs2, x .- v3t(c["x"]))) < 1.5 * c["mass"] for c in get(m, "puncture", [])) || (cuts !== nothing && MS.insideain(cuts, x) != 0)
        sets = Dict(FT => loadset(BE, FT, dir, m), other => loadset(KA.CPU(), other, dir, m))
        s32 = sets[Float32]; s64 = sets[Float64]
        away = [awaynodes(g, punctures, cuts) for g in s64.grids]

        @testset "the grids it laid out" begin
            mp = m["map"]; g = MS.GridMap(mp["n"], mp["h"], mp["core"], mp["outer"], v3t(mp["center"])); r = s64.grids[1].map
            @test g.k ≈ r.k rtol = 1e-9
            @test maximum(abs, g.x .- r.x) < 1e-8 * mp["outer"] && maximum(abs, g.j ./ r.j .- 1) < 1e-8 && maximum(abs, g.c2 .- r.c2) < 1e-8
            if haskey(m, "centre")
                cs = [MS.Centre(v3t(c["x"]), c["spacing"], c["reach"]) for c in m["centre"]]
                boxes = MS.layout(r, cs, m["boxn"], m["levels"], m["maxbytespervar"], String[]; anchor = haskey(m, "anchor") ? v3t(m["anchor"]) : nothing)
                want = [g.box for g in s64.grids]
                @test length(boxes) == length(want)
                @test all(a.level == b.level && a.n == b.n && a.parent == b.parent && a.h ≈ b.h && maximum(abs.(a.origin .- b.origin)) < 1e-9 for (a, b) in zip(boxes, want))
            end
        end

        report = String[]; misses = Tuple{Float64,String}[]

        # Level B: the starting data, made here from what the C# solver made its own from
        @testset "starting data" begin
            st = m["start"]
            holes = [MS.Puncture(v3t(h["x"]), h["mass"], v3t(h["p"]), v3t(h["s"])) for h in get(m, "puncture", [])]
            stars = [MS.StarData(v3t(h["x"]), h["radius"], h["mass"], v3t(h["v"]), h["tag"], h["gamma"]) for h in get(m, "star", [])]
            id = MS.solveinitialdata(holes, stars, v3t(st["centre"]), st["halfwidth"], st["htarget"])
            ucs = readbin(joinpath(dir, "id_u.bin"), Float64)
            @test id.nb == st["nb"] && id.hb ≈ st["hb"] && length(ucs) == length(id.u)
            du = maximum(abs, id.u .- ucs) / max(maximum(abs, ucs), 1e-300)
            @test du < 1e-9
            @test id.monopole ≈ st["monopole"] rtol = 1e-9 atol = 1e-14
            @test id.m ≈ Float64.(st["baremass"]) rtol = 1e-10
            push!(report, @sprintf("box solve: u differs from C#'s by %.1e of its largest value; monopole %.12g (C# %.12g)", du, id.monopole, st["monopole"]))
            gs = loadset(BE, FT, dir, m)                       # the grids; their state is replaced below
            relaxed = nothing
            if st["relaxed"]
                ur, before, after, sweeps = MS.relaxstartingdata(gs, id, within)
                r = match(r"residual ([0-9.e+-]+) → ([0-9.e+-]+) in (\d+) sweeps", st["relaxnote"])
                push!(report, @sprintf("relaxation on the grids: residual %.2e → %.2e in %d sweeps (C#: %s → %s in %s)", before, after, sweeps, r[1], r[2], r[3]))
                # the residual within 10% of C#'s (which is printed to two figures)
                @test before ≈ parse(Float64, r[1]) rtol = 0.15
                @test after ≈ parse(Float64, r[2]) rtol = 0.15
                @test sweeps == parse(Int, r[3])
                relaxed = ur
            end
            collapse = fill(false, max(length(stars), 1))
            at = atlasof(m); wphi = nothing; u0 = nothing
            if at !== nothing
                # with wormholes the conformal factor and the phantom field are solved together on the grids, as the solve does it
                bare = isempty(holes) && isempty(stars); ZERO = (0.0, 0.0, 0.0)
                relaxed, wphi, before, after, sweeps, _ = MS.relaxwormholedata(gs, at, x -> MS.psi0(id, x), x -> MS.gradpsi0(id, x), x -> MS.square6(MS.totalabarw(id, at, x)), x -> MS.starrho(id, x, 1.0)[1],
                                                                             bare ? nothing : x -> MS.sampleu(id, x), x -> within(x, ZERO))
                r = match(r"residual ([0-9.e+-]+) → ([0-9.e+-]+) in (\d+) sweeps; the phantom field's period is ([0-9.]+)", st["relaxnote"])
                push!(report, @sprintf("wormhole starting data on the grids: residual %.2e → %.2e in %d sweeps, period %.4f (C#: %s → %s in %s, period %s)", before, after, sweeps, at.periods[1], r[1], r[2], r[3], r[4]))
                @test before ≈ parse(Float64, r[1]) rtol = 0.15
                @test after ≈ parse(Float64, r[2]) rtol = 0.15
                @test sweeps == parse(Int, r[3])
                @test at.periods ≈ Float64.(m["atlas"]["periods"]) rtol = 1e-4
                bare || (u0 = MS.relaxwormholedata(gs, at, x -> 1.0, x -> ZERO, x -> 0.0, x -> 0.0, nothing, x -> within(x, ZERO))[1])
            end
            for (gi, g) in enumerate(gs.grids)
                MS.fillstart!(gs, g, id, m["rhoatm"], collapse, relaxed === nothing ? nothing : relaxed[gi]; at, phi = wphi === nothing ? nothing : wphi[gi], u0 = u0 === nothing ? nothing : u0[gi])
            end
            at === nothing || MS.setatlas!(gs, at)
            MS.prepare!(gs)
            for (gi, g) in enumerate(gs.grids)
                cs = readbin(joinpath(dir, "start_$(gi-1).bin"), Float32); mine = host(g.u)
                for (name, vars) in GROUPS
                    d = dist(mine, cs, g.N, vars, away[gi])
                    push!(report, @sprintf("start      grid %d %-2s  C#–Julia %.2e", gi - 1, name, d))
                    @test d <= 1e-4
                end
            end
        end
        """
        Compare a field of every grid with the C# solver's. `level`: :A (kernels) or :C (after steps); `state`: for a
        right-hand side, the field it changes.
        """
        terms = m["nv"] == 32 ? [termscale(s64.grids[gi], host(s64.grids[gi].u), away[gi]) for gi in eachindex(s64.grids)] : nothing
        # with a phantom field, K, Ã and Π are measured against the terms that make up their right-hand sides as well
        # (over 16 steps: against what those terms would add in that time)
        floorof(gi, name, level) = terms === nothing || !(name in ("K", "Ã", "Π")) ? 0.0 : level == :A ? terms[gi] : terms[gi] * 16 * m["dt"]
        function compare(what, file, field32, field64, groups, level; state = gi -> nothing)
            for gi in eachindex(s64.grids)
                N = s64.grids[gi].N; cs = readbin(joinpath(dir, "$(file)_$(gi-1).bin"), Float32); a32 = field32(gi); a64 = field64(gi); st = state(gi)
                for (name, vars) in groups
                    fl = what == "constraint" ? 0.0 : floorof(gi, name, level)
                    dc = dist(cs, a64, N, vars, away[gi], st; floor = fl); dj = dist(a32, a64, N, vars, away[gi], st; floor = fl); dcj = dist(cs, a32, N, vars, away[gi], st; floor = fl)
                    push!(report, @sprintf("%-10s grid %d %-2s  C#–double %.2e   Julia single–double %.2e   C#–Julia single %.2e", what, gi - 1, name, dc, dj, dcj))
                    if level == :A
                        # as approved: Julia in single is no further from double than the C# solver is (factor 1.2) …
                        @test dj <= 1.2 * dc + 1e-6
                        # … and the C# solver is within single precision's reach of Julia in double: a mistake in the port's
                        # formulas would put them far apart however well Julia agrees with itself. (The C# kernel's rounding
                        # comes to 6e-3 of a right-hand side on the finest grids; the stencils here round far less, so
                        # Julia's own distance is no guide to what is in reach.) Not asked of the constraint: where the
                        # starting data have been relaxed it is all but zero, and rounding is all of it; its norm over
                        # the measured region is compared below instead.
                        what == "constraint" || @test dc <= 1e-2
                    else
                        # The design's figure for Level C is 1e-4 between the two. Both solvers miss it alike, in the fields
                        # that start at zero (K, Ã, Γ̃, β): each is as far from the double-precision answer as from the
                        # other. Recorded as a miss for John to rule on; what is held to meanwhile is Level A's form.
                        dcj > 1e-4 && push!(misses, (dcj, "$what grid $(gi-1) $name"))
                        # (twice, not Level A's 1.2: after 16 steps these distances are rounding that has grown, and scatter
                        # by tens of percent from one grid to the next; with wormholes Julia came out at up to 1.7 times C#'s)
                        # … asked only where the designed 1e-4 is missed: a group that meets it needs no excuse
                        @test dcj <= 1e-4 || dj <= 2 * dc + 1e-6
                        @test dcj <= dc + dj + 1e-6
                    end
                end
            end
        end

        # Level A: one right-hand side, and the Hamiltonian constraint, on the starting state
        for gs in (s32, s64)
            foreach(g -> MS.rhsall!(gs, g, g.u), gs.grids); MS.wait!(gs)
        end
        compare("rhs", "rhs", gi -> host(s32.grids[gi].k), gi -> host(s64.grids[gi].k), GROUPS, :A; state = gi -> host(s64.grids[gi].u))
        hams = Dict(T => MS.hamnorm(sets[T], within, inhole) for T in (Float32, Float64))
        hamcs = MS.gridrms(s64, g -> readbin(joinpath(dir, "ham_$(findfirst(==(g), s64.grids)-1).bin"), Float32), within, inhole)
        @test hamcs ≈ m["ham"] rtol = 1e-6           # the same nodes are measured here as there
        @test hams[Float32] ≈ m["ham"] rtol = 0.1
        compare("constraint", "ham", gi -> host(s32.grids[gi].ham), gi -> host(s64.grids[gi].ham), (("H", 0:0),), :A)

        # Level C: 16 steps on
        for gs in (s32, s64)
            MS.step!(gs, m["steps"]); MS.wait!(gs)
        end
        compare("16 steps", "after", gi -> host(s32.grids[gi].u), gi -> host(s64.grids[gi].u), GROUPS, :C)
        if isempty(misses)
            @test true
        else
            worst = maximum(misses)
            push!(report, @sprintf("Level C as designed (C#–Julia single ≤ 1e-4): missed in %d of %d field groups, worst %.2e (%s)", length(misses), length(GROUPS) * length(s64.grids), worst[1], worst[2]))
            @test_broken isempty(misses)
        end
        push!(report, @sprintf("constraint norm at the start: C# %.4e (its own measure), Julia single %.4e, double %.4e ", m["ham"], hams[Float32], hams[Float64]))
        @info "against the C# solver: $scene ($(BACKEND_NAME) single, CPU double)\n" * join(report, "\n")
        write(joinpath(dir, "julia-$(BACKEND_NAME).txt"), join(report, "\n") * "\n")
    end
    end
end
