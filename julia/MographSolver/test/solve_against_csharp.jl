isdefined(Main, :readbin) || (readbin(path, ::Type{T}) where T = (a = Vector{T}(undef, filesize(path) ÷ sizeof(T)); read!(path, a); a))   # so the file runs alone
# Level C, second half: the solve over a few M against the C# solver's (its outcome.txt beside each dumped scene), from
# the C# solver's starting state. Needs MOGRAPH_CSHARP_REF, as against_csharp.jl does.
using TOML, Printf

const SOLVE_REF = get(ENV, "MOGRAPH_CSHARP_REF", "")
hole(name, x, v, m) = MS.Body(name, m, 0, 0.5 * m, (0, 0, 1), x, v ./ 10)
star(name, x, v, m, r) = MS.Body(name, m, 0, r, (0, 0, 1), x, v ./ 10)
# (mouths held where they start: the C# solver, which these are compared with, does not move them)
draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, movemouths = false, kw...)
# the scenes of Mograph.Tests/SolverDumpTests.cs (light speed 10)
const SOLVE_SCENES = Dict(
    "rest" => (() -> [hole("h", (0, 0, 0), (0, 0, 0), 1)], 0.5, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 6, levels = 2, boxn = 32)),
    "orbit" => (() -> [hole("a", (3, 0, 0), (0, 0.9, 0), 1), hole("b", (-3, 0, 0), (0, -1.8, 0), 0.5)], 0.5, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 6, levels = 2, boxn = 32)),
    "star" => (() -> [hole("h", (0, 0, 0), (0, 0, 0), 1), star("s", (60, 0, 0), (0, 0, 0), 0.2, 3)], 0.5, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 6, levels = 3, boxn = 32)),
    "movingstar" => (() -> [hole("h", (0, 0, 0), (0, 0, 0), 1), star("s", (14, 0, 0), (0, 2, 0), 0.2, 3)], 0.3, MS.SolveOptions(n = 96, holepoints = 6, starpoints = 6, levels = 2, boxn = 32)),
    "onegrid" => (() -> [hole("h", (0, 0, 0), (0, 0, 0), 1)], 0.4, MS.SolveOptions(n = 64, holepoints = 3, starpoints = 3)),
    # with a wormhole (throat radius 2, mouths at ∓40), at the draft quality
    "ellis" => (() -> MS.Body[], 0.3, draft()),
    "holeworm" => (() -> [hole("h", (-46, 0, 0), (3, 0, 0), 0.3)], 0.1, draft()),
    # (C# has no pre-collapse of a closing mouth's lapse: Julia's, on by default since 2026-12-14, is off to compare)
    "cut" => (() -> MS.Body[], 0.4, draft(severat = 1.0, precollapse = false)),
    "ball" => (() -> [MS.Body("ball", 0, 0, 0.05, (0, 0, 1), (-43, 0.3, 0.15), (0.5, 0, 0))], 1.2, draft()))
const WORMHOLE_SCENES = ("ellis", "holeworm", "cut", "ball")
worm() = MS.Wormhole("W", 2, (-40, 0, 0), (40, 0, 0))

function readoutcome(path)
    o = Dict{String,Any}("track" => Tuple{Int,Float64,NTuple{3,Float64}}[], "horizon" => Dict{Int,NTuple{3,Float64}}(), "note" => String[], "event" => String[], "throat" => Tuple{Int,Vector{Float64}}[])
    for l in eachline(path)
        k, rest = split(l, ' '; limit = 2)
        if k == "track"
            w = split(rest); push!(o["track"], (parse(Int, w[1]) + 1, parse(Float64, w[2]), Tuple(parse.(Float64, w[3:5]))))
        elseif k == "horizon"
            w = split(rest); o["horizon"][parse(Int, w[1])+1] = Tuple(parse.(Float64, w[2:4]))
        elseif k == "note" || k == "event"
            push!(o[k], rest)
        elseif k == "throat"
            w = split(rest); push!(o["throat"], (parse(Int, w[1]) + 1, parse.(Float64, w[2:6])))
        else
            o[k] = k == "crashed" ? rest == "True" : parse(Float64, rest)
        end
    end
    o
end

if !isempty(SOLVE_REF)
    @testset "the solve over a few M, against the C# solver's" begin
        picked = split(get(ENV, "MOGRAPH_SCENES", ""), ','; keepempty = false)
        for name in sort(collect(keys(SOLVE_SCENES)))
            dir = joinpath(SOLVE_REF, name)
            (isfile(joinpath(dir, "outcome.txt")) && (isempty(picked) || name in picked)) || continue
            @testset "$name" begin
                make, seconds, opts = SOLVE_SCENES[name]
                o = readoutcome(joinpath(dir, "outcome.txt")); m = TOML.parsefile(joinpath(dir, "manifest.toml"))
                bodies = make(); x0 = [b.x for b in bodies]
                wormholes = name in WORMHOLE_SCENES ? [worm()] : MS.Wormhole[]
                took = @elapsed s = MS.solve(BE, FT, bodies, 10, seconds, opts; wormholes, start = gi -> readbin(joinpath(dir, "start_$(gi-1).bin"), Float32))
                io = IOBuffer()
                println(io, "$name on $(BACKEND_NAME) $(FT): $(round(took; digits = 1)) s; ", s.summary)
                @test s.crashed == o["crashed"] && s.endt ≈ o["endt"]
                @test s.gridcount == length(m["box"])
                println(io, @sprintf("  constraint at the start %.4e (C# %.4e), at the end %.4e (C# %.4e)", s.hamstart, o["hamstart"], s.hamend, o["hamend"]))
                @test s.hamstart ≈ o["hamstart"] rtol = 0.1
                @test s.hamend ≈ o["hamend"] rtol = 0.1
                # where each body is at four times: within 0.5% of how far it has gone (see the ledger for the floor)
                for (b, t, xc) in o["track"]
                    xj = MS.sampleat(s, b, t * 10).x; gone = sqrt(sum(abs2, xc .- x0[b])); off = sqrt(sum(abs2, xj .- xc))
                    println(io, @sprintf("  %s at %.3f s: (%.6f, %.6f, %.6f), C# (%.6f, %.6f, %.6f): apart %.2e, gone %.2e", bodies[b].name, t, xj..., xc..., off, gone))
                    @test off <= 0.005 * gone + 1e-3 * s.finestspacing
                end
                for (b, (mass, spin, radius)) in o["horizon"]
                    h = s.horizons[b]
                    @test h !== nothing
                    h === nothing && continue
                    println(io, @sprintf("  %s's horizon: mass %.6f (C# %.6f, %+.3f%%), spin %.4f (C# %.4f), radius %.5f (C# %.5f)", bodies[b].name, h.mass, mass, 100 * (h.mass / mass - 1), h.spin, spin, h.meanradius, radius))
                    @test h.mass ≈ mass rtol = 0.002
                end
                @test count(!isnothing, s.horizons) == length(o["horizon"])
                # throats: the radius and the lapse there at every sample, and the expansions where they were measured
                if !isempty(o["throat"])
                    mine = s.throats[1]; theirs = [v for (w, v) in o["throat"] if w == 1]
                    @test length(mine) == length(theirs)
                    dr = 0.0; da = 0.0; de = 0.0
                    for (a, b) in zip(mine, theirs)
                        @test a.t ≈ b[1] atol = 1e-9
                        dr = max(dr, abs(a.radius / b[2] - 1)); da = max(da, abs(a.lapse - b[3]))
                        @test isnan(a.expansionout) == isnan(b[4])
                        isnan(b[4]) || (de = max(de, abs(a.expansionout - b[4]), abs(a.expansionin - b[5])))
                    end
                    println(io, @sprintf("  throat over %d samples: radius apart by at most %.2e of itself, lapse by %.2e, expansions by %.2e; at the end r = %.5f (C# %.5f), lapse %.5f (C# %.5f)", length(theirs), dr, da, de, mine[end].radius, theirs[end][2], mine[end].lapse, theirs[end][3]))
                    @test dr < 0.005
                    @test da < 0.005
                    @test de < 0.01
                end
                # light data: what a render at the end reads. Headers field by field (times and offsets exactly, other
                # floats to 1e-6, holes' places as tracks are held above); blocks within 2e-3 of each field's largest value
                if isfile(joinpath(dir, "light_header.bin"))
                    hc = readbin(joinpath(dir, "light_header.bin"), Float32); dc = readbin(joinpath(dir, "light_data.bin"), Float16)
                    h, d = MS.lightdata(s, seconds; maxslices = 6, camera = (0.0, -30.0, 5.0), sceneindex = collect(0:length(bodies)-1))
                    @test length(h) == length(hc)
                    @test length(d) == length(dc)
                    if length(h) == length(hc) && length(d) == length(dc)
                        ns = Int(hc[1]); nsl = Int(hc[2]); tn = Int(hc[3]); G = Int(hc[9]); M = Int(hc[10])
                        tracks = MS.LIGHT_HEAD + nsl + ns + tn + nsl * (2 + MS.LIGHT_SLOT * G) + MS.LIGHT_MOUTH * M
                        same(a, b, tol) = (isnan(a) && isnan(b)) || abs(a - b) <= tol * max(1, abs(b))
                        @test h[1:10] == hc[1:10]
                        @test h[11:10+nsl] == hc[11:10+nsl]                                        # the slices' times
                        blocks = MS.LIGHT_HEAD+nsl+ns+tn+1:tracks-MS.LIGHT_MOUTH*M
                        @test h[blocks] == hc[blocks]                                              # where each block is, and its box
                        @test all(same(h[i], hc[i], 1e-6) for i in 1:tracks+4)
                        worsttrack = maximum(i -> isnan(hc[i]) ? 0.0 : abs(Float64(h[i]) - hc[i]), tracks+5:length(hc); init = 0.0)
                        @test all(isnan(h[i]) == isnan(hc[i]) for i in tracks+5:length(hc))
                        @test worsttrack <= 1e-4
                        a = reshape(d, MS.LIGHT_FIELDS, :); b = reshape(dc, MS.LIGHT_FIELDS, :)
                        # Per field, the worst difference as a part of the field's largest value. The values a slice
                        # stores (lapse 0, shift 4–6, inverse metric 16–21) are held to the design's 2e-3. Their
                        # derivatives are not: each is a difference of two stored halves over twice the spacing, so one
                        # last-bit flip in a stored half (the two solvers differ by rounding) moves it by a whole
                        # half-ulp/2h, which is more than 2e-3 of a derivative field's largest value. They are checked
                        # below instead: the same derivation on the same stored slice must give the same bits.
                        # A stored value is measured against the largest of what it belongs to: a shift component against
                        # the largest lapse or shift (light's speed is lapse against shift; in a still wormhole the shift
                        # is rounding, 1e-4 or less, and against itself compares noise with noise), a component of the
                        # inverse metric against the largest component of that tensor.
                        worst = zeros(MS.LIGHT_FIELDS); exact = count(i -> d[i] === dc[i], eachindex(d)) / length(d)
                        bigof(f) = maximum(x -> isfinite(x) ? abs(Float64(x)) : 0.0, view(b, f, :))
                        bigshift = maximum(bigof, (1, 5, 6, 7)); bigmetric = maximum(bigof, 17:22)
                        for f in 1:MS.LIGHT_FIELDS
                            big = f in 5:7 ? bigshift : f in 17:22 ? bigmetric : bigof(f); df = 0.0
                            for (x, y) in zip(view(a, f, :), view(b, f, :))
                                x === y && continue
                                df = max(df, abs(Float64(x) - Float64(y)))
                            end
                            worst[f] = big > 0 ? df / big : 0.0
                        end
                        stored = [1; 5:7; 17:22]; derivs = setdiff(1:MS.LIGHT_FIELDS, stored)
                        println(io, @sprintf("  light data: %d slices, %d box slots, header %d floats (tracks apart by at most %.1e), %d nodes; %.2f%% of the halves are the same bits; stored values differ by at most %.2e of a field's largest (field %d), their derivatives by %.2e (field %d)",
                                             nsl, G, length(h), worsttrack, size(a, 2), 100 * exact, maximum(worst[stored]), stored[argmax(worst[stored])] - 1, maximum(worst[derivs]), derivs[argmax(worst[derivs])] - 1))
                        haskey(ENV, "MOGRAPH_KEEP_LIGHT") && (write(joinpath(dir, "julia_light_header.bin"), h); write(joinpath(dir, "julia_light_data.bin"), d))
                        @test maximum(worst[stored]) <= 2e-3
                        if isfile(joinpath(dir, "snap_last.bin"))
                            # the last slice as each solver stored it (10 halves a node): within 2e-3 of each field's largest
                            raw = readbin(joinpath(dir, "snap_last.bin"), Float16)
                            mine = vcat(s.snaps[end], (bx.data for bx in s.boxsnaps[end])...)
                            @test length(raw) == length(mine)
                            if length(raw) == length(mine)
                                ra = reshape(mine, 10, :); rb = reshape(raw, 10, :)
                                bg(f) = maximum(x -> isfinite(x) ? abs(Float64(x)) : 0.0, view(rb, f, :))
                                scale(f) = f <= 4 ? maximum(bg, 1:4) : maximum(bg, 5:10)
                                ws = [maximum(abs.(Float64.(view(ra, f, :)) .- Float64.(view(rb, f, :)))) / scale(f) for f in 1:10]
                                @test maximum(ws) <= 2e-3
                                # and the light blocks worked out here from the C# solver's slice are the C# solver's blocks
                                keep = (s.snaps[end], s.boxsnaps[end]); at0 = length(s.snaps[end])
                                s.snaps[end] = raw[1:at0]
                                s.boxsnaps[end] = map(s.boxsnaps[end]) do bx
                                    r = raw[at0+1:at0+length(bx.data)]; at0 += length(bx.data)
                                    MS.BoxSnap(bx.level, bx.ns, bx.origin, bx.spacing, r)
                                end
                                s.light = nothing
                                d2 = MS.lightdata(s, seconds; maxslices = 6, camera = (0.0, -30.0, 5.0), sceneindex = collect(0:length(bodies)-1))[2]
                                s.snaps[end], s.boxsnaps[end] = keep; s.light = nothing
                                lastat = MS.LIGHT_HEAD + nsl + ns + tn + (nsl - 1) * (2 + MS.LIGHT_SLOT * G)
                                from = (Int(hc[lastat+1]) + (Int(hc[lastat+2]) << 24)) * MS.LIGHT_FIELDS + 1
                                x = view(d2, from:length(d2)); y = view(dc, from:length(dc))
                                differ = count(i -> !(x[i] === y[i] || (isnan(x[i]) && isnan(y[i]))), eachindex(x))
                                far = maximum(i -> x[i] === y[i] || isnan(y[i]) ? 0.0 : abs(Float64(x[i]) - Float64(y[i])) / max(Float64(eps(y[i])), 1e-30), eachindex(x); init = 0.0)
                                println(io, @sprintf("  the last slice as stored: within %.2e of each field's largest; its light blocks worked out here from the C# slice: %d of %d halves differ from the C# solver's (by at most %.0f in the last place)", maximum(ws), differ, length(x), far))
                                @test differ <= 1e-5 * length(x)
                                @test far <= 1
                            end
                        end
                        # the same arrays come back for the same moment
                        again = MS.lightdata(s, seconds; maxslices = 6, camera = (0.0, -30.0, 5.0), sceneindex = collect(0:length(bodies)-1))[2]
                        @test MS.lightdata(s, seconds; maxslices = 6, camera = (0.0, -30.0, 5.0), sceneindex = collect(0:length(bodies)-1))[2] === again
                    end
                end
                println(io, "  C# events: ", isempty(o["event"]) ? "none" : join(o["event"], " | "))
                @test s.events == o["event"]
                for (a, b) in zip(filter(n -> !occursin("time by part", n), s.notes), filter(n -> !occursin("time by part", n) && !occursin("its mouths stay where they start", n), o["note"]))
                    a == b || println(io, "  note differs: C# has: ", b)
                end
                for n in s.notes
                    println(io, "  note ", n)
                end
                for e in s.events
                    println(io, "  event ", e)
                end
                print(String(take!(copy(io))))
                write(joinpath(dir, "julia-solve-$(BACKEND_NAME)-$(FT).txt"), take!(io))
            end
        end
    end
end
