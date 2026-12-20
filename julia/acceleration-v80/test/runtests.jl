using Test
using AccelerationV80
using AccelerationV80: Native, MographSolver
const A = AccelerationV80
const S = MographSolver

# ── Fixtures ─────────────────────────────────────────────────────────────────

"A uniform map: X centred on 0, 1/J = 1/h, c2 = 0, J = h (the solver's mapbuf layout)."
function uniform_map(n, h)
    m = zeros(12n)
    for a in 0:2, i in 0:n-1
        b = 4(a * n + i)
        m[b+1] = (i - (n - 1) / 2) * h; m[b+2] = 1 / h; m[b+3] = 0.0; m[b+4] = h
    end
    m
end

"A smooth state near flat space: every card field perturbed, the fluid's slots arbitrary."
function smooth_state(n, nv; seed = 1)
    N = n^3; u = zeros(nv * N)
    for v in 0:nv-1, p in 1:N
        ix, iy, iz = (p - 1) % n, ((p - 1) ÷ n) % n, (p - 1) ÷ n^2
        w = 1e-3 * sin(0.37 * (v + seed) + 0.5ix + 0.3iy + 0.2iz) * cos(0.11v * iz + 0.05 * seed)
        far = v in (0, 1, 4, 6, 17) ? 1.0 : 0.0      # χ, γ̃xx, γ̃yy, γ̃zz, α
        u[v*N+p] = far + w
    end
    u
end

"One mouth (centre, a, δ, velocity, Ω̃, ω) near the box's centre, turning, so every gauge term is nonzero somewhere."
mouth_table() = [1.0, 0.3, -0.2, 0.1, 0.8, 0.6, 0.05, -0.02, 0.01, 0.0, 0.0, 0.1, 0.0, 0.02, 0.0]

"A ramp (one time offset): count, level 0's centre, then mouth B's centre, R, L, f_B; no templates."
function ramp_table()
    r = zeros(S.RAMP_HEAD + 1)
    r[1] = 1; r[2:4] .= (0.1, 0.0, -0.1)
    r[5:7] .= (0.0, 0.0, 0.0); r[8] = 0.5; r[9] = 2.0; r[10] = 0.3
    r
end

"The CPU solver's rates for the card fields (slots < nv), through `reference_rhs!` on a 32-slot copy."
function cpu_rates(u, map, mat, mouths, ramps, n, nv, P, flags)
    N = n^3; u32 = zeros(32N)
    for s in A.ENGINE_SLOTS
        s < nv && (u32[s*N+1:s*N+N] .= u[s*N+1:s*N+N])
    end
    k32 = zeros(32N); ham = zeros(N)
    reference_rhs!(k32, ham, u32, map, mat, mouths, ramps, n, P, flags)
    k32, ham
end

bitsequal(a, b) = length(a) == length(b) && all(i -> reinterpret(UInt64, a[i]) == reinterpret(UInt64, b[i]), eachindex(a, b))

# ── Native layer ─────────────────────────────────────────────────────────────

@testset "ABI" begin
    Native.validate_layout()
    @test sizeof(Native.AqQueueConf) == 24

    # an aq_device_info as the driver lays it out (pack 4), with marker values at every field's offset
    b = zeros(UInt8, Native.SIZEOF_DEVICE_INFO)
    put!(T, off, v) = (GC.@preserve b unsafe_store!(Ptr{T}(pointer(b, off + 1)), T(v)))
    put!(UInt32, 0, 1); put!(UInt16, 4, 0x10ee); put!(UInt16, 6, 0x50b5); put!(UInt16, 8, 0x10ee); put!(UInt16, 10, 0x000e)
    b[13] = 0x02; b[14] = 0x08; b[15] = 0x00; b[16] = 0x01
    b[17:25] .= codeunits("qdma08001")
    put!(UInt64, 32 + 16 * 2, 0x1000_0000); b[32+16*2+9] = 0x0c; b[32+16*2+10] = 0x03
    put!(UInt16, 128, 0x0085); put!(UInt16, 130, 0x0085)
    b[133] = 1; b[134] = 0; b[135] = 0x02; b[136] = 0xff
    b[141] = 1; b[143] = 2; b[144] = 4
    put!(UInt16, 144, 1); put!(UInt16, 146, 4096); put!(UInt16, 148, 8); put!(UInt16, 150, 16); b[153] = 1
    b[157:170] .= codeunits("Versal Hard IP"); b[221:231] .= codeunits("vivado 2024")
    for k in 0:15; put!(UInt32, 252 + 4k, 64 * (k + 1) + 1); end
    i = Native.decode_device_info(b)
    @test (i.vendor_id, i.device_id, i.subsystem_id, i.revision, i.bus, i.func) == (0x10ee, 0x50b5, 0x000e, 0x02, 0x08, 0x01)
    @test i.name == "qdma08001"
    @test i.bars[3].size == 0x1000_0000 && i.bars[3].type == 0x0c && i.bars[3].mem_index == 0x03 && i.bars[1].size == 0
    @test i.qdma_present && i.user_bar == 2 && i.bypass_bar == -1 && i.mm_enabled && !i.st_enabled
    @test (i.mm_channel_max, i.num_pfs, i.function_id, i.hw_num_queues, i.queue_max, i.queue_base) == (2, 4, 1, 4096, 8, 16)
    @test i.initialized && i.ip_string == "Versal Hard IP" && i.version_string == "vivado 2024" && i.device_string == ""
    @test i.ring_sizes[1] == 65 && i.ring_sizes[16] == 1025
    q = QdmaInfo(i)
    @test q.present && q.queue_count == 8 && q.queue_base == 16 && q.user_bar == 2 && q.bypass_bar === nothing && q.ring_sizes[1] == 64
    @test A.link_from_status(0x0085) == PcieLink(5, 8)

    # aq_queue_info: bytes[] at 36, a 4-aligned 64-bit field
    qb = zeros(UInt8, 2Native.SIZEOF_QUEUE_INFO)
    o = Native.SIZEOF_QUEUE_INFO
    GC.@preserve qb begin
        unsafe_store!(Ptr{UInt32}(pointer(qb, o + 1)), 3); unsafe_store!(Ptr{UInt32}(pointer(qb, o + 5)), 19)
        unsafe_store!(Ptr{UInt32}(pointer(qb, o + 13)), 2047)
        qb[o+17] = 2; qb[o+18] = 1
        unsafe_store!(Ptr{UInt32}(pointer(qb, o + 21)), 7); unsafe_store!(Ptr{UInt32}(pointer(qb, o + 33)), 9)
        unsafe_store!(Ptr{UInt64}(pointer(qb, o + 37)), 0x1_0000_0000); unsafe_store!(Ptr{UInt64}(pointer(qb, o + 45)), 5)
        unsafe_store!(Ptr{UInt64}(pointer(qb, o + 77)), 1)
    end
    s = QdmaQueueStatus(Native.decode_queue_info(qb, o))
    @test (s.index, s.hardware_queue_id, s.ring_entries) == (3, 19, 2047)
    @test s.h2c.state == QUEUE_STARTED && s.c2h.state == QUEUE_ADDED
    @test s.h2c.producer_index == 7 && s.c2h.consumer_index == 9
    @test s.h2c.bytes == 0x1_0000_0000 && s.c2h.bytes == 5 && s.c2h.errors == 1 && s[C2H] === s.c2h

    a = dma_alloc(Float64, 8, 1000)
    @test size(a) == (8, 1000) && all(iszero, a) && UInt(pointer(a)) % Native.pagesize() == 0
end

@testset "names, links, AMC" begin
    for s in ("qdma08001", "08001", "08:00.1", "0000:08:00.1", "/dev/qdma08001-MM-0", " QDMA08001 ")
        @test normalize_name(s) == "qdma08001"
    end
    @test sprint(show, PcieLink(4, 8)) == "PCIe Gen4 x8 (16.0 GT/s, 15.75 GB/s)"
    @test !A.isup(PcieLink(0, 0))
    @test A.parse_amc_version("[AMC] AMC v1.2.3 started") == AmcVersion(1, 2, 3)
    @test A.parse_amc_version("AMC: 2.0.15 build") == AmcVersion(2, 0, 15)
    @test A.parse_amc_version("no version") === nothing
    @test A.format_uuid(UInt8[0xea, 0xf6, 0x27, 0xff, zeros(UInt8, 12)...]) == "000000000000000000000000ff27f6ea"
    @test A.format_uuid(UInt8.(1:16)) == "0102030405060708090a0b0c0d0e0f10"
    @test A.normalize_uuid("0x0102-0304") == "01020304"
    @test A.hasdir(BIDIRECTIONAL, H2C) && A.singles(BIDIRECTIONAL) == [H2C, C2H] && (H2C | C2H) == BIDIRECTIONAL
end

# ── Engine layout ────────────────────────────────────────────────────────────

@testset "memory map" begin
    @test A.REGION_FA.base == 0x40_8000_0000 && A.REGION_GH.base == 0x44_8000_0000
    @test A.region_of(0x43_8000_0040) === A.REGION_KB && A.region_of(0x40_0000_0000) === nothing
    al = HbmAllocator()
    g1 = allocate!(al, 128); g2 = allocate!(al, 128)
    @test g1[:FA] == A.REGION_FA.base && g2[:FA] == A.REGION_FA.base + 128^3 * 64
    @test g2[:GZ] - g1[:GZ] == cld((A.map_words(128) + 2 * 128^3) * 64, 4096) * 4096
    @test allocate!(al, 128) isa GridBuffers               # GZ: 3 × 268 MB fit in 1 GB
    @test_throws ArgumentError allocate!(al, 128)           # a fourth does not
    @test_throws ArgumentError allocate!(HbmAllocator(), 129)
    @test_throws ArgumentError allocate!(HbmAllocator(), 6)
    g = allocate!(HbmAllocator(), 16; hydro = false)
    @test g[:MAT] == A.REGION_MAT.base
end

@testset "layouts" begin
    n = 9; N = n^3
    for nv in (21, 30, 32, 36)
        u = randn(nv * N)
        fa, fb, fc = word_buffer(N), word_buffer(N), word_buffer(N)
        pack_fields!(fa, fb, fc, u, n, nv)
        @test fa[3, 5] == u[2N+5] && fb[1, 7] == u[8N+7] && fc[5, 2] == u[20N+2]     # w 2, 8, 20
        @test all(iszero, fc[8, :])
        @test nv >= 32 ? fc[6, 4] == u[30N+4] && fc[7, 4] == u[31N+4] : all(iszero, fc[6:7, :])
        k = fill(NaN, nv * N); ham = zeros(N)
        fc[8, :] .= 1:N
        unpack_rates!(k, ham, fa, fb, fc, n, nv)
        for s in A.ENGINE_SLOTS
            s < nv && @test k[s*N+1:s*N+N] == u[s*N+1:s*N+N]
        end
        @test ham == 1:N
        @test all(isnan, k[21N+1:min(nv, 30)*N])              # the fluid's rates are the host's
    end
    for n in (9, 10)                                         # 3n odd and even
        m = randn(12n); gz = fill(NaN, 8, A.map_words(n))
        pack_map!(gz, m, n)
        @test gz[1:4, 1] == m[1:4] && gz[5:8, 1] == m[5:8] && gz[1:4, 2] == m[9:12]
        @test isodd(3n) ? gz[1:4, end] == m[end-3:end] && all(iszero, gz[5:8, end]) : gz[5:8, end] == m[end-3:end]
    end
    mat = randn(10N); mw = word_buffer(2N)
    pack_sources!(mw, mat, n)
    @test mw[:, 2*4-1] == mat[(0:7)*N .+ 4] && mw[1:2, 2*4] == mat[[8N + 4, 9N + 4]] && all(iszero, mw[3:8, 2*4])
    @test_throws ArgumentError pack_fields!(word_buffer(N), word_buffer(N), word_buffer(N), zeros(20N), n, 20)
    @test_throws DimensionMismatch pack_fields!(word_buffer(N - 1), word_buffer(N), word_buffer(N), zeros(21N), n, 21)
end

@testset "gauge words" begin
    n = 12; N = n^3; map = uniform_map(n, 0.25)
    P = EngineParams(sigma = 0.05, sigmain = 0.4, eta = 1.3)
    gz = word_buffer(A.map_words(n) + 2N); gh = word_buffer(N)
    pack_gauge!(gz, gh, map, mouth_table(), ramp_table(), n; sigma = P.sigma, sigmain = P.sigmain, eta = P.eta, flags = F_BOX)
    B = A.map_words(n)
    q = [vcat(gz[:, B+2p-1], gz[:, B+2p], gh[:, p]) for p in 1:N]
    @test all(x -> all(iszero, x[20:24]), q)
    @test any(x -> x[2] > 0, q)                       # gw: inside the mouth's join sphere
    @test any(x -> x[10] != 0, q)                     # K0: from the ramp
    @test any(x -> x[14] != 0, q)                     # β0: the ramp and the turning mouth
    @test all(x -> x[1] == 0.05, q)                   # σ: no closed mouth
    # without F_BOX: no mouth weight, and the ramp's positions are offsets from level 0's centre
    pack_gauge!(gz, gh, map, mouth_table(), ramp_table(), n; sigma = 0.05, eta = 1.3, flags = 0)
    @test all(p -> gz[2, B+2p-1] == 0 && gz[3, B+2p-1] == 1, 1:N)
end

# ── The engine, on the simulated card ────────────────────────────────────────

@testset "RHS through the engine ≡ CPU solver ($label)" for (label, nv, flags, box) in (
        ("level 0, radiative edges", 21, F_HAM, false),
        ("box + fluid (137)", 30, F_HAM | F_BOX | F_HYDRO, true),
        ("phantom", 32, F_HAM | F_PHANTOM | F_BOX, true),
        ("phantom + fluid, no ham, frozen shift", 32, F_PHANTOM | F_HYDRO | F_FROZEN_SHIFT | F_NO_LAPSE_DISS, false),
        ("winding pair on the host (nv 36)", 36, F_HAM | F_PHANTOM | F_DIRECT_CROSS, false))
    n = 14; N = n^3
    map = uniform_map(n, 0.3)
    mouths = box ? mouth_table() : [0.0]
    ramps = ramp_table()
    P = EngineParams(sigma = 0.05, sigmain = 0.3, eta = 1.1, chifloor = 1e-6)
    hydro = flags & F_HYDRO != 0
    eng = simulated_engine(; mouths, ramps)
    g = add_grid!(eng, n; hydro)
    load_grid!(eng, g, map, mouths, ramps, P; flags)
    for stage in 1:3                                   # repeated calls: ap_continue between them
        u = smooth_state(n, nv; seed = stage)
        mat = hydro ? 1e-4 .* randn(10N) : nothing
        k = fill(NaN, nv * N); ham = fill(NaN, N)
        t = rhs!(eng, g, k, u, P; nv, flags, mat, ham)
        @test t.total >= 0
        kref, href = cpu_rates(u, map, something(mat, zeros(10N)), mouths, ramps, n, nv, P, flags)
        for s in A.ENGINE_SLOTS
            s < nv || continue
            @test bitsequal(k[s*N+1:s*N+N], kref[s*N+1:s*N+N])
        end
        @test all(isfinite, k[1:21N])
        flags & F_HAM != 0 ? (@test bitsequal(ham, href)) : (@test all(isnan, ham))
        nv > 21 && @test all(isnan, k[21N+1:min(nv, 30)*N])   # fluid rates untouched
        nv > 32 && @test all(isnan, k[32N+1:nv*N])            # winding pair untouched
    end
    @test eng.transport.calls == 3
    close(eng)
    @test !isopen(eng)
    @test_throws ArgumentError add_grid!(eng, n)
end

@testset "two grids, alternating" begin
    eng = simulated_engine(ramps = ramp_table())
    P = EngineParams(sigma = 0.1, eta = 1.0)
    gs = [add_grid!(eng, n; hydro = false) for n in (10, 16)]
    maps = [uniform_map(g.n, 0.2) for g in gs]
    for (g, m) in zip(gs, maps); load_grid!(eng, g, m, [0.0], ramp_table(), P; flags = F_HAM); end
    for round in 1:2, (g, m) in zip(gs, maps)
        N = g.n^3; u = smooth_state(g.n, 21; seed = round); k = zeros(21N); ham = zeros(N)
        rhs!(eng, g, k, u, P; nv = 21, flags = F_HAM, ham)
        kref, href = cpu_rates(u, m, zeros(10N), [0.0], ramp_table(), g.n, 21, P, F_HAM)
        @test bitsequal(k, kref[1:21N]) && bitsequal(ham, href)
    end
    @test gs[1].buffers[:FA] != gs[2].buffers[:FA]
end

@testset "the simulated card holds the host to the guide" begin
    T = A
    sim = SimulatedCard()
    # producer before consumers
    @test_throws ErrorException begin
        T.reg_write(sim, T.ENG_RD, T.AP_START)
    end
    # a second call without ap_continue
    eng = RhsEngine(SimulatedCard(ramps = ramp_table()))
    g = add_grid!(eng, 8; hydro = false); P = EngineParams(sigma = 0.1, eta = 1.0)
    load_grid!(eng, g, uniform_map(8, 0.5), [0.0], ramp_table(), P; flags = F_HAM)
    u = smooth_state(8, 21)
    upload_state!(eng, g, u; nv = 21)
    start_rhs!(eng, g, P; nv = 21, flags = F_HAM)
    @test_throws ArgumentError start_rhs!(eng, g, P; nv = 21, flags = F_HAM)   # still running
    wait_rhs!(eng)
    eng.called = false                                  # pretend we forgot the ap_continue
    @test_throws ErrorException start_rhs!(eng, g, P; nv = 21, flags = F_HAM)
    # gauge words that are not the solver's (wrong σ_in given to load_grid! vs the call) are caught
    eng2 = simulated_engine(; mouths = mouth_table(), ramps = ramp_table())
    g2 = add_grid!(eng2, 10; hydro = false)
    load_grid!(eng2, g2, uniform_map(10, 0.3), mouth_table(), ramp_table(), EngineParams(sigma = 0.05, sigmain = 0.2, eta = 1.0); flags = F_BOX)
    u2 = smooth_state(10, 21)
    @test_throws ErrorException rhs!(eng2, g2, zeros(21 * 1000), u2, EngineParams(sigma = 0.07, sigmain = 0.2, eta = 1.0); nv = 21, flags = F_BOX | F_HAM, ham = zeros(1000))
    # flags the engine does not know, and F_HYDRO without sources
    @test_throws ArgumentError rhs!(eng, g, zeros(21 * 512), u, P; nv = 21, flags = 64)
    eng3 = simulated_engine(); g3 = add_grid!(eng3, 8)
    @test_throws ArgumentError rhs!(eng3, g3, zeros(30 * 512), smooth_state(8, 30), P; nv = 30, flags = F_HYDRO)
    @test A.engine_seconds(128) ≈ (128^3 + 3 * 128^2 + 384) * 4 / 350e6
end

@testset "first-run check (§7) on the simulated card" begin
    # write a tb_engine-style dump from the host layout and the CPU solver, then check it through the engine
    n = 10; N = n^3; nv = 30; flags = F_HAM | F_BOX | F_HYDRO
    P = EngineParams(sigma = 0.05, sigmain = 0.3, eta = 1.2)
    map = uniform_map(n, 0.3); mouths = mouth_table(); ramps = ramp_table()
    u = smooth_state(n, nv); mat = 1e-4 .* randn(10N)
    fa, fb, fc = word_buffer(N), word_buffer(N), word_buffer(N); pack_fields!(fa, fb, fc, u, n, nv)
    gz = word_buffer(A.map_words(n) + 2N); gh = word_buffer(N)
    pack_map!(gz, map, n); pack_gauge!(gz, gh, map, mouths, ramps, n; sigma = P.sigma, sigmain = P.sigmain, eta = P.eta, flags)
    mw = word_buffer(2N); pack_sources!(mw, mat, n)
    kref, href = cpu_rates(u, map, mat, mouths, ramps, n, nv, P, flags)
    ka, kb, kc = word_buffer(N), word_buffer(N), word_buffer(N)
    pack_fields!(ka, kb, kc, kref, n, nv); kc[8, :] .= href
    dir = mktempdir()
    hexword(col) = join(string(reinterpret(UInt64, col[c]), base = 16, pad = 16) for c in 8:-1:1)
    for (f, m) in ((:FA, fa), (:FB, fb), (:FC, fc), (:GZ, gz), (:GH, gh), (:MAT, mw), (:KA, ka), (:KB, kb), (:KC, kc))
        open(joinpath(dir, getproperty(A.DUMP_FILES, f)), "w") do io
            foreach(w -> println(io, hexword(m[:, w])), axes(m, 2))
        end
    end
    open(joinpath(dir, "params.txt"), "w") do io
        println(io, "n $n\nnv $nv\nflags $flags")
        for v in (P.sigma, P.sigmain, P.eta, P.chifloor); println(io, string(reinterpret(UInt64, v), base = 16, pad = 16)); end
    end
    @test A.read_word_hex(joinpath(dir, "fa.hex")) == fa
    eng = simulated_engine(; mouths, ramps)
    r = first_run_check(eng, dir)
    @test r.identical && r.n == n && r.flags == flags
    # one flipped bit in the expected words is reported
    kc[3, 17] = nextfloat(kc[3, 17])
    open(io -> foreach(w -> println(io, hexword(kc[:, w])), axes(kc, 2)), joinpath(dir, "kc.hex"), "w")
    r2 = first_run_check(simulated_engine(; mouths, ramps), dir)
    @test !r2.identical && r2.differing_lanes[:KC] == 1 && r2.first_differences[1][1:3] == (:KC, 16, 2)
end

# ── Hardware (opt in: V80_HARDWARE_TESTS=readonly) ──────────────────────────
# Read only: device info, registry properties, the AMC window on PF0 BAR0 and the queue list. Never BAR2, never a
# queue or qmax change.

if get(ENV, "V80_HARDWARE_TESTS", "") == "readonly"
    @testset "hardware, read only" begin
        cards = enumerate_cards()
        @test !isempty(cards)
        for c in cards
            @test length(c.functions) >= 1 && primary_function(c).address.func == 0
            @test c.management.present
            m = queues(c)
            @test list_queues(m) isa Vector{QdmaQueueStatus}
            close(c)
        end
        # no expected PDI: refused after reading only PF0 BAR0, before any queue is touched
        before = find_card(normalize_name("qdma08001")) do c
            (A.qdma(c).queue_count, length(list_queues(queues(c))))
        end
        withenv("V80_ENGINE_PDI" => nothing) do
            @test_throws EngineImageError open_transport()
        end
        after = find_card(normalize_name("qdma08001")) do c
            (A.qdma(c).queue_count, length(list_queues(queues(c))))
        end
        @test before == after
    end
end
