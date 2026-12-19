# What the library's build runs so that the code a solve needs is compiled into it: a hole with a test body, a lone
# wormhole for a moment, and the light data of each, through the C functions.
using MographSolverLib
const L = MographSolverLib
function warm(bodies, nb, worm, nw, names, seconds, options)
    h = L.mg_new(); out = zeros(Int64, 5); buf = zeros(UInt8, 4096); info = zeros(16); smp = zeros(17)
    # every buffer whose address goes to a call stays rooted until the last call has returned (a call may store
    # through the address after it has allocated, and a buffer not used again could be collected by then)
    GC.@preserve bodies worm names options out buf info smp begin
    flag = Cint[0]
    GC.@preserve flag begin
        L.mg_watch(h, pointer(flag))
        code = L.mg_solve(h, Cint(0), Cint(nb), pointer(bodies), Cint(nw), pointer(worm), Base.unsafe_convert(Cstring, names), 10.0, seconds, pointer(options), Cint(length(options)), C_NULL, C_NULL)
        code == 0 || (L.mg_last_error(pointer(buf), Cint(4096)); error("warm-up solve failed ($code): " * String(buf)))
        L.mg_info(h, pointer(info), Cint(16)); L.mg_light_data(h, seconds, Cint(4), Ptr{Cdouble}(C_NULL), Ptr{Cint}(C_NULL), pointer(out))
        for which in 0:3
            L.mg_text(h, Cint(which), pointer(buf), Cint(4096))
        end
        for b in 0:nb-1
            L.mg_body_sample(h, Cint(b), 0.5, pointer(smp)); L.mg_body_info(h, Cint(b), pointer(smp)); L.mg_horizon(h, Cint(b), pointer(smp))
        end
        L.mg_series(h, Cint(0), pointer(smp), Cint(1)); L.mg_series(h, Cint(1), pointer(smp), Cint(1)); L.mg_series(h, Cint(2), pointer(smp), Cint(1)); L.mg_series(h, Cint(100), pointer(smp), Cint(10)); L.mg_probe_lapse(h, pointer(smp), Cint(1))
        nw > 0 && (L.mg_throats(h, Cint(0), pointer(smp), Cint(1)); L.mg_wormhole_info(h, Cint(0), pointer(smp)); L.mg_mouths(h, 0.5, pointer(smp), Cint(1)))
        # saved, and read back into another handle
        path = tempname() * ".mgsolve"; key = "warm"
        GC.@preserve path key begin
            L.mg_save(h, Base.unsafe_convert(Cstring, path), Base.unsafe_convert(Cstring, key)) == 0 || error("warm-up save failed")
            h2 = L.mg_new()
            L.mg_load(h2, Base.unsafe_convert(Cstring, path), Base.unsafe_convert(Cstring, key)) == 0 || error("warm-up load failed")
            L.mg_light_data(h2, seconds, Cint(4), Ptr{Cdouble}(C_NULL), Ptr{Cint}(C_NULL), pointer(out))
            L.mg_release(h2)
        end
        rm(path; force = true)
    end
    end
    L.mg_release(h)
end
warm(Float64[1, 0, 0.5, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.05, 0, 0, 1, 6, 0, 0, 0, 0.3, 0, 0, 0, 0, 0, 0], 2, Float64[], 0, "h\nball", 0.1,
     Float64[64, 3, 3, 0, 64, -1, 40, 0.05, 0, 0, 0, NaN, 0, 0, 0])
# a lone moving hole with a solved disk (the rest-frame solve and the lab's slices rebuilt)
warm(Float64[1, 0, 0.5, 0, 0, 1, 0, 0, 0, 0.5, 0, 0, 0, 0, 8, 20, 1e-6], 1, Float64[], 0, "h", 0.1,
     Float64[64, 3, 3, 0, 64, -1, 40, 0.05, 0, 0, 0, NaN, 0, 0, 0])
warm(Float64[0.3, 0, 0.1, 0, 0, 1, -46, 0, 0, 0.3, 0, 0, 0, 0, 0, 0, 0], 1, vcat(Float64[2, -40, 0, 0, 40, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1], zeros(L.WORMHOLE_DOUBLES - 25)), 1, "h\nW", 0.01,
     Float64[96, 6, 7, 2, 32, -1, 40, 0.05, 0, 0, 0, NaN, 0, 0, 0])
