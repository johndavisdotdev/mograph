# ENGINE_HOST.md §7: check one call bit for bit against the C model's vectors before using the card in the solver.
#
# `hls/rhs/build/tb_engine --dump <vector set> <dir> <m> <off>` writes the six input regions as hex, one word a line,
# lane 7 first, the expected KA/KB/KC, and params.txt (n, nv, flags, then σ, σ_in, η, χ_floor as bit patterns). The
# file names below are this package's assumption: pass `files` if tb_engine names them otherwise.

"One word a line, 128 hex digits, lane 7 first → an 8 × words matrix (lane 0 in row 1)."
function read_word_hex(path::AbstractString)
    lines = filter(!isempty, strip.(readlines(path)))
    m = Matrix{Float64}(undef, LANES, length(lines))
    for (w, l) in enumerate(lines)
        h = replace(l, r"^0x"i => "", r"[\s_]" => "")
        length(h) == 16LANES || error("$path:$w: a word is $(16LANES) hex digits, got $(length(h))")
        for c in 0:LANES-1                     # lane 7 is the first 16 digits
            bits = parse(UInt64, h[16(LANES-1-c)+1:16(LANES-c)], base = 16)
            m[c+1, w] = reinterpret(Float64, bits)
        end
    end
    m
end

"params.txt: n, nv, flags (decimal), then σ, σ_in, η, χ_floor as 64-bit patterns (hex), in that order; labels ignored."
function read_dump_params(path::AbstractString)
    toks = [m.match for m in eachmatch(r"(0x)?[0-9a-fA-F]+", read(path, String))]
    # labels like "nv" or "eta" hold no digits after the letters this regex takes; keep the tokens with a digit
    toks = filter(t -> any(isdigit, t), toks)
    length(toks) >= 7 || error("$path: expected n, nv, flags and four bit patterns, found $(length(toks)) numbers")
    n, nv, flags = parse.(Int, toks[1:3])
    bits = [parse(UInt64, replace(t, r"^0x"i => ""), base = 16) for t in toks[4:7]]
    (n = n, nv = nv, flags = flags, params = EngineParams(reinterpret.(Float64, bits)...))
end

const DUMP_FILES = (FA = "fa.hex", FB = "fb.hex", FC = "fc.hex", GZ = "gz.hex", GH = "gh.hex", MAT = "mat.hex",
                    KA = "ka.hex", KB = "kb.hex", KC = "kc.hex", params = "params.txt")

"""
    first_run_check(eng, dir; files = DUMP_FILES) -> NamedTuple

Loads a tb_engine dump into a fresh grid's buffers, runs one call with its registers, reads KA/KB/KC back and
compares every word bit for bit with the expected ones. Returns the number of differing lanes per region and the
first few differences; the words must be identical (the engine is bit-exact to the C model).
"""
function first_run_check(e::RhsEngine, dir::AbstractString; files = DUMP_FILES)
    pr = read_dump_params(joinpath(dir, files.params))
    n = pr.n; N = n^3
    hydro = pr.flags & F_HYDRO != 0
    g = add_grid!(e, n; hydro)
    words(k) = read_word_hex(joinpath(dir, getproperty(files, k)))
    need = Dict(:FA => N, :FB => N, :FC => N, :GZ => map_words(n) + 2N, :GH => N, :MAT => 2N)
    jobs = DmaJob[]
    for k in (hydro ? (:FA, :FB, :FC, :GZ, :GH, :MAT) : (:FA, :FB, :FC, :GZ, :GH))
        m = words(k)
        size(m, 2) == need[k] || error("$(getproperty(files, k)): $(size(m, 2)) words, a grid of n = $n needs $(need[k])")
        buf = word_buffer(need[k]); copyto!(buf, m)
        push!(jobs, DmaJob(H2C, g.buffers[k], buf))
    end
    transfer!(e.transport, jobs)
    start_rhs!(e, g, pr.params; nv = pr.nv, flags = pr.flags)
    wait_rhs!(e)
    transfer!(e.transport, [DmaJob(C2H, g.buffers[:KA], g.ka), DmaJob(C2H, g.buffers[:KB], g.kb), DmaJob(C2H, g.buffers[:KC], g.kc)])
    diffs = Dict{Symbol,Int}(); first = Tuple{Symbol,Int,Int,Float64,Float64}[]
    for (k, got) in ((:KA, g.ka), (:KB, g.kb), (:KC, g.kc))
        want = words(k)
        size(want, 2) == N || error("$(getproperty(files, k)): $(size(want, 2)) words, expected $N")
        d = 0
        for p in 1:N, c in 1:LANES
            if reinterpret(UInt64, got[c, p]) != reinterpret(UInt64, want[c, p])
                d += 1
                length(first) < 10 && push!(first, (k, p - 1, c - 1, got[c, p], want[c, p]))
            end
        end
        diffs[k] = d
    end
    (identical = all(iszero, values(diffs)), differing_lanes = diffs, first_differences = first, n, nv = pr.nv, flags = pr.flags)
end
