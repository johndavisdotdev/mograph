# The C functions, called as the host calls them (pointers and codes), on a small solve: one hole and a test body.
using Test, MographSolverLib
const L = MographSolverLib

text(f) = (n = f(Ptr{UInt8}(C_NULL), Cint(0)); buf = zeros(UInt8, max(n, 0)); f(pointer(buf), Cint(length(buf))); String(buf))
const NOTES = String[]
note(fr::Cdouble, s::Cstring)::Cvoid = (push!(NOTES, unsafe_string(s)); nothing)
const THRUSTS = Ref(0)
function thrust(body::Cint, t::Cdouble, out::Ptr{Cdouble})::Cvoid
    THRUSTS[] += 1
    unsafe_store!(out, 0.0, 1); unsafe_store!(out, 0.2, 2); unsafe_store!(out, 0.0, 3)
    nothing
end

const STOP = Ref{Cint}(0)
stopper(fr::Cdouble, s::Cstring)::Cvoid = (L.mg_cancel(STOP[]); nothing)

@testset "the C functions" begin
    backend = Cint(get(ENV, "MOGRAPH_BACKEND", "metal") == "metal" ? 0 : 2)
    h = L.mg_new()
    @test h > 0
    bodies = Float64[1, 0, 0.5, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,           # a hole of mass 1 at rest
                     0, 0, 0.05, 0, 0, 1, 6, 0, 0, 0, 0.3, 0, 1, 0, 0, 0, 0]        # a test body with thrust
    options = Float64[64, 3, 3, 0, 64, -1, 40, 0.05, 0, 0, 0, NaN, 0, 0, 1, 3, 0, 0]
    worm = Float64[]
    run(hh, names, nb, opts) = L.mg_solve(hh, backend, Cint(nb), pointer(bodies), Cint(0), pointer(worm), Base.unsafe_convert(Cstring, names), 10.0, 0.1,
                                          pointer(opts), Cint(length(opts)), @cfunction(note, Cvoid, (Cdouble, Cstring)), @cfunction(thrust, Cvoid, (Cint, Cdouble, Ptr{Cdouble})))
    names = "h\nball"
    GC.@preserve bodies options worm names begin
        @test run(h, names, 2, options) == 0
    end
    @test !isempty(NOTES) && THRUSTS[] > 0
    info = zeros(16)
    @test L.mg_info(h, pointer(info), Cint(16)) == 0
    @test info[1] ≈ 1.0 atol = 0.05                    # 0.1 s of film at light speed 10
    @test info[2] == 0 && info[5] == 2 && info[6] == 0 && info[15] == 10 && info[16] == 1
    @test occursin("Solved 0.1 s of film", text((b, n) -> L.mg_text(h, Cint(0), b, n)))
    @test occursin("grid 64³", text((b, n) -> L.mg_text(h, Cint(1), b, n)))
    lapse = zeros(1)
    @test L.mg_probe_lapse(h, pointer(lapse), Cint(1)) == 1
    @test 0.5 < lapse[1] < 0.9
    smp = zeros(9)
    @test L.mg_body_sample(h, Cint(1), 1.0, pointer(smp)) == 0
    @test smp[1] ≈ 6 atol = 0.1
    @test smp[2] > 0.25                                # it set off at 0.3 c along y, pushed along y
    @test L.mg_body_sample(h, Cint(0), 1.0, pointer(smp)) == 0
    @test abs(smp[1]) < 1e-3
    @test smp[7] ≈ 1 atol = 0.1
    ser = zeros(400)
    @test 2 <= L.mg_series(h, Cint(0), pointer(ser), Cint(400)) <= 400
    @test ser[1] == 0 && ser[2] > 0
    @test L.mg_series(h, Cint(7), pointer(ser), Cint(400)) == -1
    # the bodies' records: a host that keeps them places a body as mg_body_sample does
    rt = zeros(4000); tr = zeros(40000)
    GC.@preserve rt tr smp begin
        nt = L.mg_series(h, Cint(2), pointer(rt), Cint(4000)); @test nt >= 2
        @test L.mg_series(h, Cint(101), pointer(tr), Cint(40000)) == 10nt
        @test issorted(rt[1:nt])
        k = nt ÷ 2; Tm = (rt[k] + rt[k+1]) / 2
        @test L.mg_body_sample(h, Cint(1), Tm, pointer(smp)) == 0
        a = tr[10(k-1)+1:10k]; c = tr[10k+1:10(k+1)]
        @test smp[1:6] ≈ (a[1:6] .+ c[1:6]) ./ 2
        @test L.mg_series(h, Cint(102), pointer(tr), Cint(40000)) == -1          # there is no third body
    end
    bi = zeros(17)
    @test L.mg_body_info(h, Cint(1), pointer(bi)) == 0
    @test bi[1] == 2 && bi[4] == 0
    @test L.mg_body_info(h, Cint(0), pointer(bi)) == 0
    @test bi[1] == 0
    hz = zeros(8)
    @test GC.@preserve(hz, L.mg_horizon(h, Cint(0), pointer(hz))) in (0, 1)
    out = zeros(Int64, 5); cam = [0.0, -30.0, 5.0]; si = Cint[0, 1]
    @test L.mg_light_data(h, 0.1, Cint(4), pointer(cam), pointer(si), pointer(out)) == 0
    hd = unsafe_wrap(Array, Ptr{Float32}(UInt(out[1])), out[2]); d = unsafe_wrap(Array, Ptr{Float16}(UInt(out[3])), out[4])
    @test hd[1] > 0 && 2 <= hd[2] <= 4 && hd[10] == 0
    @test length(d) == Int(hd[2]) * Int(hd[1])^3 * 40
    @test 0 < d[1] <= 1                                # the lapse at a corner
    g = out[5]
    @test L.mg_light_data(h, 0.1, Cint(4), pointer(cam), pointer(si), pointer(out)) == 0
    @test out[5] == g                                  # the same arrays for the same moment
    # failures come back as codes with a message, never as exceptions
    @test L.mg_body_sample(Cint(9999), Cint(0), 0.0, pointer(smp)) == -1
    @test occursin("no such solve", text(L.mg_last_error))
    short = options[1:3]
    GC.@preserve bodies short worm names begin
        @test run(h, names, 2, short) == -1
    end
    @test occursin("options", text(L.mg_last_error))
    # nothing to solve: a test body alone
    h2 = L.mg_new(); lone = bodies[18:34]
    GC.@preserve lone options worm begin
        @test L.mg_solve(h2, backend, Cint(1), pointer(lone), Cint(0), pointer(worm), Base.unsafe_convert(Cstring, "ball"), 10.0, 0.1, pointer(options), Cint(length(options)), C_NULL, C_NULL) == 1
    end
    # a hole with a solved disk, given by its edges (8 and 20 of its mass) as a painted one is
    hd = L.mg_new(); disk = Float64[1, 0, 0.5, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 8, 20, 1e-6]
    GC.@preserve disk options worm begin
        @test L.mg_solve(hd, backend, Cint(1), pointer(disk), Cint(0), pointer(worm), Base.unsafe_convert(Cstring, "h"), 10.0, 0.1, pointer(options), Cint(length(options)), C_NULL, C_NULL) == 0
    end
    @test occursin("solved accretion disk", text((b, n) -> L.mg_text(hd, Cint(1), b, n)))
    @test L.mg_release(hd) == 0
    # cancelling: the flag is read at the next checkpoint
    h3 = L.mg_new()
    STOP[] = h3
    GC.@preserve bodies options worm names begin
        @test L.mg_solve(h3, backend, Cint(2), pointer(bodies), Cint(0), pointer(worm), Base.unsafe_convert(Cstring, names), 10.0, 0.1, pointer(options), Cint(length(options)),
                         @cfunction(stopper, Cvoid, (Cdouble, Cstring)), C_NULL) == -2
    end
    # … or the host's own flag is
    h4 = L.mg_new(); flag = Cint[1]
    GC.@preserve bodies options worm names flag begin
        @test L.mg_watch(h4, pointer(flag)) == 0
        @test L.mg_solve(h4, backend, Cint(2), pointer(bodies), Cint(0), pointer(worm), Base.unsafe_convert(Cstring, names), 10.0, 0.1, pointer(options), Cint(length(options)), C_NULL, C_NULL) == -2
    end
    @test L.mg_release(h4) == 0
    @test L.mg_release(h) == 0 && L.mg_release(h2) == 0 && L.mg_release(h3) == 0
    @test L.mg_info(h, pointer(info), Cint(16)) == -1
    # a ray through a mouth
    hdr = Float32[1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, -6, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 6, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]
    x = [-5.7, 0.0, 0.0]; p = [1.0, 0.0, 0.0]
    @test L.mg_cross_light(pointer(x), pointer(p), pointer(hdr), Cint(length(hdr)), Cint(0)) == 0
    @test x[1] ≈ 6 - 1 / 0.3 atol = 1e-5
    @test L.mg_cross_light(pointer(x), pointer(p), pointer(hdr), Cint(length(hdr)), Cint(0)) == -1
end
