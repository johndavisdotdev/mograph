"""
The solver as a C library: plain functions over handles, called from .NET by P/Invoke (see
docs/superpowers/specs/2026-12-13-julia-solver-design.md). No Julia object and no Julia exception crosses: every
function returns a code (negative: failed, and `mg_last_error` gives the message). A host with a runtime of its own
(.NET) must enter Julia from one thread only and leave Julia's signal handlers on: the collector needs them to stop
Julia's threads, and on a thread Julia knows they take every fault, the host's own included. Hence `mg_watch`: a
second thread stops a solve by setting memory, not by calling in.

Lengths, times and velocities are in the scene's units unless a name says otherwise; "T" is solver time (film time ×
light speed). Bodies and wormholes are numbered from 0 here, as the host numbers them.
"""
module MographSolverLib

using MographSolver, KernelAbstractions, Metal
const MS = MographSolver

struct Cancelled <: Exception end

mutable struct Job
    solved::Union{Nothing,MS.Solved}
    cancel::Threads.Atomic{Bool}
    watch::Ptr{Cint}                 # the host's own stop flag (null: none), read as the solve goes
    header::Vector{Float32}; data::Vector{Float16}; generation::Int      # the light data last handed out (kept alive here)
end
const JOBS = Dict{Cint,Job}()
const LOCK = ReentrantLock()
const NEXT = Ref{Cint}(0)
const LASTERROR = Ref{String}("")

const OK = Cint(0)
const NOTHING_TO_SOLVE = Cint(1)
const FAILED = Cint(-1)
const CANCELLED = Cint(-2)

job(h) = lock(() -> get(JOBS, h, nothing), LOCK)
function solved(h)
    j = job(h); j === nothing && error("no such solve: $h")
    j.solved === nothing && error("solve $h has no result")
    j.solved::MS.Solved
end
message(e) = e isa ErrorException ? e.msg : sprint(showerror, e)
# Run f; an exception becomes a code and a message.
function guarded(f)
    try
        return f()
    catch e
        e isa Cancelled && return CANCELLED
        e isa TaskFailedException && e.task.exception isa Cancelled && return CANCELLED
        LASTERROR[] = message(e isa TaskFailedException ? e.task.exception : e)
        return FAILED
    end
end
function put(buf::Ptr{UInt8}, cap, s::AbstractString)
    b = codeunits(s); n = min(length(b), max(Int(cap), 0))
    n > 0 && unsafe_copyto!(buf, pointer(b), n)
    Cint(length(b))
end
doubles(p::Ptr{Cdouble}, n) = unsafe_wrap(Array, p, Int(n))
v3(a, i) = (a[i], a[i+1], a[i+2])
function putdoubles(out::Ptr{Cdouble}, vals)
    for (i, v) in enumerate(vals)
        unsafe_store!(out, Float64(v), i)
    end
end

"The message of the last call that failed (UTF-8, not terminated): copies up to `cap` bytes, returns the length."
Base.@ccallable function mg_last_error(buf::Ptr{UInt8}, cap::Cint)::Cint
    put(buf, cap, LASTERROR[])
end

"""
Save a finished solve to `path` (UTF-8), for the scene `key` (UTF-8) names: whatever the host makes of the scene and
the options, so that the file is only ever loaded for the same. Returns 0, or −1.
"""
Base.@ccallable function mg_save(h::Cint, path::Cstring, key::Cstring)::Cint
    guarded() do
        MS.savesolved(unsafe_string(path), solved(h), unsafe_string(key))
        OK
    end
end

"""
Load into the (new) solve `h` a solve saved by `mg_save` for the same `key`: then it is asked as if it had been solved
here. Returns 0, or −1 (not a saved solve, saved by another layout, or for another scene: the message says which).
"""
Base.@ccallable function mg_load(h::Cint, path::Cstring, key::Cstring)::Cint
    guarded() do
        j = job(h); j === nothing && error("no such solve: $h")
        j.solved = MS.loadsolved(unsafe_string(path), unsafe_string(key)); j.header = Float32[]; j.data = Float16[]
        OK
    end
end

"How many threads Julia runs."
Base.@ccallable function mg_threads()::Cint
    Cint(Threads.nthreads())
end

"A new solve's handle (positive)."
Base.@ccallable function mg_new()::Cint
    lock(LOCK) do
        NEXT[] += 1
        JOBS[NEXT[]] = Job(nothing, Threads.Atomic{Bool}(false), Ptr{Cint}(C_NULL), Float32[], Float16[], 0)
        NEXT[]
    end
end

"Ask a running solve to stop (from any thread): `mg_solve` then returns −2."
Base.@ccallable function mg_cancel(h::Cint)::Cint
    j = job(h); j === nothing && return FAILED
    j.cancel[] = true
    OK
end

"""
Give a solve a flag of the host's to watch (an int the host keeps alive until the solve returns, or null to stop
watching): the solve stops, as for `mg_cancel`, once it is not zero. For hosts that must not enter Julia from a second
thread: they set their own memory instead.
"""
Base.@ccallable function mg_watch(h::Cint, flag::Ptr{Cint})::Cint
    j = job(h); j === nothing && return FAILED
    j.watch = flag
    OK
end

"Forget a solve and everything it holds (pointers from `mg_light_data` die with it)."
Base.@ccallable function mg_release(h::Cint)::Cint
    lock(() -> delete!(JOBS, h), LOCK)
    OK
end

# mass, spin, radius, ez (3), x (3), v in units of c (3), has thrust, unused, then a hole's solved accretion disk: its
# inner and outer edges on the equator and its peak rest-mass density (edges in the hole's mass; 0: no disk)
const BODY_DOUBLES = 17
const WORMHOLE_DOUBLES = MS.WORMHOLE_DOUBLES      # see MographSolver.WORMHOLE_DOUBLES

"""
Solve (blocks until done; call it from a background thread). `backend`: 0 Metal single, 1 CPU double, 2 CPU single.
`bodies`: nb × $BODY_DOUBLES doubles; `wormholes`: nw × $WORMHOLE_DOUBLES; `names`: the bodies' names then the
wormholes', one per line. `options`: n, hole points, star points, levels, box n, relax data (−1 default, 0, 1), max
travel, sigma, frozen shift, no lapse dissipation, debug, sever at (NaN: not), no sever, cut aids off, probes (count,
then 3 each). `progress`: void(double fraction, const char* note), or null. `thrust`: void(int body, double filmTime,
double* out3), called for bodies that have thrust, or null.
Returns 0 solved, 1 nothing to solve, −1 failed, −2 cancelled.
"""
Base.@ccallable function mg_solve(h::Cint, backend::Cint, nb::Cint, bodies::Ptr{Cdouble}, nw::Cint, wormholes::Ptr{Cdouble}, names::Cstring,
                                  lightspeed::Cdouble, filmseconds::Cdouble, options::Ptr{Cdouble}, noptions::Cint, progress::Ptr{Cvoid}, thrust::Ptr{Cvoid})::Cint
    guarded() do
        j = job(h); j === nothing && error("no such solve: $h")
        nm = split(unsafe_string(names), '\n')
        length(nm) >= nb + nw || error("$(nb + nw) names expected, $(length(nm)) given")
        bd = doubles(bodies, nb * BODY_DOUBLES); wd = doubles(wormholes, nw * WORMHOLE_DOUBLES); o = doubles(options, noptions)
        noptions >= 15 || error("15 options expected at least, $noptions given")
        bs = MS.Body[]
        for i in 1:nb
            a = (i - 1) * BODY_DOUBLES
            th = bd[a+13] != 0 && thrust != C_NULL ? let i = i
                t -> begin
                    out = Ref{NTuple{3,Cdouble}}((0.0, 0.0, 0.0))
                    ccall(thrust, Cvoid, (Cint, Cdouble, Ptr{NTuple{3,Cdouble}}), Cint(i - 1), Float64(t), out)
                    out[]
                end
            end : nothing
            # a disk is given by its edges, as a painted one is: the Fishbone–Moncrief torus whose outer edge is there
            tor = bd[a+15] > 0 ? (bd[a+15], MS.fmrmaxfor(bd[a+15], bd[a+16]), bd[a+17]) : nothing
            push!(bs, MS.Body(nm[i], bd[a+1], bd[a+2], bd[a+3], v3(bd, a + 4), v3(bd, a + 7), v3(bd, a + 10); thrust = th, torus = tor))
        end
        ws = MS.Wormhole[]
        for i in 1:nw
            a = (i - 1) * WORMHOLE_DOUBLES
            push!(ws, MS.wormholefromdoubles(nm[nb+i], view(wd, a+1:a+WORMHOLE_DOUBLES)))
        end
        np = Int(o[15]); noptions >= 15 + 3np || error("$np probes said, $(noptions - 15) numbers given for them")
        q = MS.SolveOptions(n = Int(o[1]), holepoints = o[2], starpoints = o[3], levels = Int(o[4]), boxn = Int(o[5]),
                            relaxdata = o[6] < 0 ? nothing : o[6] != 0, maxtravel = o[7], sigma = o[8], frozenshift = o[9] != 0,
                            nolapsedissipation = o[10] != 0, debug = o[11] != 0, severat = isnan(o[12]) ? nothing : o[12], nosever = o[13] != 0,
                            cutaidsoff = Int(o[14]), probes = [v3(o, 16 + 3k) for k in 0:np-1],
                            # after the probes, if given: subcycle (0/1), then how many levels at their own time step
                            subcycle = noptions > 15 + 3np && o[16+3np] != 0,
                            subcyclelevels = noptions > 16 + 3np ? Int(o[17+3np]) : 5,
                            # for diagnosis: the dissipation inside a closed mouth
                            sigmainside = tryparse(Float64, get(ENV, "MOGRAPH_SIGMA_INSIDE", "")),
                            precollapse = get(ENV, "MOGRAPH_PRECOLLAPSE", "1") != "0")
        be, T = backend == 0 ? (MetalBackend(), Float32) : backend == 1 ? (KernelAbstractions.CPU(), Float64) : backend == 2 ? (KernelAbstractions.CPU(), Float32) : error("no such backend: $backend")
        report = progress == C_NULL ? nothing : (fr, note) -> ccall(progress, Cvoid, (Cdouble, Cstring), Float64(fr), String(note))
        j.cancel[] = false
        ct = () -> (j.cancel[] || (j.watch != C_NULL && unsafe_load(j.watch) != 0)) ? throw(Cancelled()) : nothing
        s = MS.solve(be, T, bs, lightspeed, filmseconds, q; wormholes = ws, progress = report, ct)
        j.solved = s; j.header = Float32[]; j.data = Float16[]
        s === nothing ? NOTHING_TO_SOLVE : OK
    end
end

"""
The result in numbers, up to `cap` of: end T, crashed, constraint at the start, at the end, bodies, wormholes, grids,
levels, finest spacing, total mass, regrids, rejoins, device seconds, slices kept, light speed, probes.
"""
Base.@ccallable function mg_info(h::Cint, out::Ptr{Cdouble}, cap::Cint)::Cint
    guarded() do
        s = solved(h)
        vals = (s.endt, s.crashed, s.hamstart, s.hamend, length(s.bodies), length(s.wormholes), s.gridcount, s.levels, s.finestspacing,
                s.totalmass, s.regrids, s.rejoins, s.deviceseconds, length(s.snapt), s.lightspeed, length(s.probelapse))
        putdoubles(out, vals[1:min(Int(cap), length(vals))])
        OK
    end
end

"Text (UTF-8, not terminated), lines joined by newlines. `which`: 0 summary, 1 notes, 2 events, 3 box history. Returns the length, or −1."
Base.@ccallable function mg_text(h::Cint, which::Cint, buf::Ptr{UInt8}, cap::Cint)::Cint
    guarded() do
        s = solved(h)
        put(buf, cap, which == 0 ? s.summary : join(which == 1 ? s.notes : which == 2 ? s.events : s.boxhistory, '\n'))
    end
end

"A body at solver time T: x (3), v per film second (3), mass, time on its own clock (film seconds), swallowed."
Base.@ccallable function mg_body_sample(h::Cint, body::Cint, T::Cdouble, out::Ptr{Cdouble})::Cint
    guarded() do
        b = MS.sampleat(solved(h), body + 1, T)
        putdoubles(out, (b.x..., b.v..., b.mass, b.propertime, b.swallowed))
        OK
    end
end

"""
What became of a body (17 doubles): kind (0 hole, 1 star, 2 test), fell into a closed mouth, at T; then, if it
crossed a hole's horizon: 1, at T, the hole, where it starts relative to the hole (3), its velocity per film second
relative to the hole (3), the hole's mass, spin, axis (3).
"""
Base.@ccallable function mg_body_info(h::Cint, body::Cint, out::Ptr{Cdouble})::Cint
    guarded() do
        b = solved(h).bodies[body+1]; e = b.inside
        putdoubles(out, (Int(b.kind), b.fellin, b.fellat))
        putdoubles(out + 3 * sizeof(Cdouble), e === nothing ? ntuple(_ -> 0.0, 14) : (1, e.t, e.hole - 1, e.x0..., e.v0..., e.mass, e.spin, e.ez...))
        OK
    end
end

"A body's apparent horizon as last found: centre (3), area, mass, spin, mean radius, polar to equatorial. Returns 1 if there is one, 0 if not."
Base.@ccallable function mg_horizon(h::Cint, body::Cint, out::Ptr{Cdouble})::Cint
    guarded() do
        s = solved(h); z = body + 1 <= length(s.horizons) ? s.horizons[body+1] : nothing
        z === nothing && return Cint(0)
        putdoubles(out, (z.centre..., z.area, z.mass, z.spin, z.meanradius, z.polartoequator))
        Cint(1)
    end
end

"The lapse at the probes asked for, at the end. Returns how many there are."
Base.@ccallable function mg_probe_lapse(h::Cint, out::Ptr{Cdouble}, cap::Cint)::Cint
    guarded() do
        p = solved(h).probelapse
        putdoubles(out, p[1:min(Int(cap), length(p))])
        Cint(length(p))
    end
end

"""
The mouths as the solve had them at solver time T (`MS.mouthswhen`): 18 doubles a mouth, in the solve's order (A then
B, wormhole by wormhole) — centre, x, y and z axes, velocity (a fraction of c), turning (radians per solver unit) —
as many as fit in `cap` doubles. Returns how many mouths there are (0: no wormholes).
"""
Base.@ccallable function mg_mouths(h::Cint, T::Cdouble, out::Ptr{Cdouble}, cap::Cint)::Cint
    guarded() do
        ms = MS.mouthswhen(solved(h), Float64(T))
        vals = Float64[]
        for m in ms; append!(vals, (m.c..., m.ex..., m.ey..., m.ez..., m.v..., m.omega...)); end
        putdoubles(out, vals[1:min(Int(cap), length(vals))])
        Cint(length(ms))
    end
end

"""
A series through the solve, up to `cap` doubles. `which`: 0 the stored slices' times T, 1 at every sync, the coarsest
level any unmerged hole was resolved on, 2 the times T of the bodies' records, 100 + body that body's records (10
doubles each: x (3), v per film second (3), mass, proper time, swallowed, times through a wormhole so far). Returns how
many doubles there are. With the records a host places a body itself (as `mg_body_sample` does) without calling in.
"""
Base.@ccallable function mg_series(h::Cint, which::Cint, out::Ptr{Cdouble}, cap::Cint)::Cint
    guarded() do
        s = solved(h)
        a = which == 0 ? s.snapt : which == 1 ? s.holelevels : which == 2 ? s.t :
            100 <= which < 100 + length(s.bodies) ? track(s, which - 99) : error("no such series: $which")
        putdoubles(out, a[1:min(Int(cap), length(a))])
        Cint(length(a))
    end
end

function track(s, body)
    a = Float64[]
    for (row, c) in zip(s.s, s.c)
        b = row[body]; append!(a, (b.x..., b.v..., b.mass, b.propertime, b.swallowed, c[body]))
    end
    a
end

const THROAT_DOUBLES = 11
"A wormhole's throat through the solve, up to `cap` samples of 11 doubles: T, radius, lapse, mouth A's centre (3), B's (3), expansion out, in (NaN: not measured). Returns how many there are."
Base.@ccallable function mg_throats(h::Cint, wormhole::Cint, out::Ptr{Cdouble}, cap::Cint)::Cint
    guarded() do
        th = solved(h).throats[wormhole+1]
        for (i, q) in enumerate(th)
            i > cap && break
            putdoubles(out + (i - 1) * THROAT_DOUBLES * sizeof(Cdouble), (q.t, q.radius, q.lapse, q.centrea..., q.centreb..., q.expansionout, q.expansionin))
        end
        Cint(length(th))
    end
end

"A wormhole's outcome: closed at T (−1: not), join cut at T (−1: not), fate (−1 collapsed, +1 inflating, 0 neither), rejoins."
Base.@ccallable function mg_wormhole_info(h::Cint, wormhole::Cint, out::Ptr{Cdouble})::Cint
    guarded() do
        s = solved(h); w = s.wormholes[wormhole+1]
        putdoubles(out, (w.closedt, w.severedt, w.fate, s.rejoins))
        OK
    end
end

"""
The light data a render at film time t reads. `camera`: 3 doubles or null. `sceneindex`: per body, its index in the
scene (−1: not drawn), or null. `out` (5 × Int64): the header's address and length in floats, the data's address and
length in halves, and a number that changes when the arrays do (while it is the same, the host's copy is still good).
The addresses stay good until the next call for this solve, or its release.
"""
Base.@ccallable function mg_light_data(h::Cint, t::Cdouble, maxslices::Cint, camera::Ptr{Cdouble}, sceneindex::Ptr{Cint}, out::Ptr{Int64})::Cint
    guarded() do
        j = job(h); s = solved(h)
        cam = camera == C_NULL ? nothing : v3(doubles(camera, 3), 1)
        si = sceneindex == C_NULL ? nothing : Int.(unsafe_wrap(Array, sceneindex, length(s.bodies)))
        hd, d = MS.lightdata(s, t; maxslices = Int(maxslices), camera = cam, sceneindex = si)
        d === j.data || (j.generation += 1)
        j.header = hd; j.data = d
        for (i, v) in enumerate((Int64(UInt(pointer(hd))), Int64(length(hd)), Int64(UInt(pointer(d))), Int64(length(d)), Int64(j.generation)))
            unsafe_store!(out, v, i)
        end
        OK
    end
end

"A ray inside a mouth's join sphere carried to the other mouth: x and p (3 doubles each) are replaced. Returns the mouth it left by, −1 if it is in none, −3 on failure."
Base.@ccallable function mg_cross_light(x::Ptr{Cdouble}, p::Ptr{Cdouble}, header::Ptr{Cfloat}, n::Cint, slice::Cint)::Cint
    try
        y, q, m = MS.crosslight(v3(doubles(x, 3), 1), v3(doubles(p, 3), 1), unsafe_wrap(Array, header, Int(n)), Int(slice))
        putdoubles(x, y); putdoubles(p, q)
        return Cint(m)
    catch e
        LASTERROR[] = message(e)
        return Cint(-3)
    end
end

end
