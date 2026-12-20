using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Mograph.Controls.Preview.Relativity;

/// <summary>
/// The Julia solver's C library (julia/MographSolverLib, built by julia/build.jl), loaded once into this process.
/// Every function returns a code; a negative one means it failed, and the message is fetched and thrown here.
///
/// Julia is entered from one thread only, made here for it (<see cref="On{T}"/> runs a function there and waits).
/// Julia's collector stops its threads through a fault on a protected page, which its own handler must take: so its
/// signal handlers stay on, and on a thread Julia knows that handler takes every fault, a managed null reference
/// included, and ends the process. Hence: nothing but the calls below runs on Julia's thread, and what Julia calls
/// back (progress, thrust) is handed to a pool thread and waited for. (With Julia's handlers off, as first tried, the
/// first collection with several threads kills the process instead.)
/// </summary>
internal static unsafe class JuliaSolver
{
    /// <summary>Where the library is: MOGRAPH_JULIA_LIB, or julia/build/mographsolver/lib beside or above the app, or
    /// (a debug build) in the source tree it was built from.</summary>
    public static string? LibraryPath()
    {
        if (Environment.GetEnvironmentVariable("MOGRAPH_JULIA_LIB") is { Length: > 0 } given) return File.Exists(given) ? given : null;
        static string In(string dir) => Path.Combine(dir, "julia", "build", "mographsolver", "lib", "libmographsolver.dylib");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(In(dir.FullName))) return In(dir.FullName);
        var source = typeof(JuliaSolver).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "MographSourceRoot")?.Value;
        return source is { Length: > 0 } && File.Exists(In(source)) ? In(source) : null;
    }
    public static bool Available => LibraryPath() is not null;
    static readonly bool Timing = Environment.GetEnvironmentVariable("MOGRAPH_LIGHT_TIMING") == "1";

    static readonly object Gate = new();
    static System.Collections.Concurrent.BlockingCollection<Action>? _work;
    static Thread? _thread;
    static delegate* unmanaged[Cdecl]<byte*, int, int> LastError;
    static delegate* unmanaged[Cdecl]<int> New;
    static delegate* unmanaged[Cdecl]<int, int> ReleaseFn;
    static delegate* unmanaged[Cdecl]<int, int*, int> WatchFn;
    static delegate* unmanaged[Cdecl]<int, int, int, double*, int, double*, byte*, double, double, double*, int, void*, void*, int> SolveFn;
    static delegate* unmanaged[Cdecl]<int, double*, int, int> InfoFn, ProbeLapseFn;
    static delegate* unmanaged[Cdecl]<int, int, byte*, int, int> TextFn;
    static delegate* unmanaged[Cdecl]<int, int, double, double*, int> BodySampleFn;
    static delegate* unmanaged[Cdecl]<int, int, double*, int> BodyInfoFn, HorizonFn, WormholeInfoFn;
    static delegate* unmanaged[Cdecl]<int, int, double*, int, int> ThroatsFn, SeriesFn;
    static delegate* unmanaged[Cdecl]<int, double, double*, int, int> MouthsFn;
    static delegate* unmanaged[Cdecl]<int, double, int, double*, int*, long*, int> LightDataFn;
    static delegate* unmanaged[Cdecl]<double*, double*, float*, int, int, int> CrossLightFn;
    static delegate* unmanaged[Cdecl]<int, byte*, byte*, int> SaveFn, LoadFn;

    /// <summary>Start Julia's thread, load the library and start Julia on it (once). Throws if the library has not been built.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_thread is not null) return;
            var path = LibraryPath() ?? throw new InvalidOperationException("The Julia solver's library was not found. Build it with: julia -t 8 --project=julia/env-build julia/build.jl (or set MOGRAPH_JULIA_LIB to libmographsolver.dylib).");
            var work = new System.Collections.Concurrent.BlockingCollection<Action>();
            var thread = new Thread(() => { foreach (var a in work.GetConsumingEnumerable()) a(); }, 64 << 20) { IsBackground = true, Name = "Julia" };
            thread.Start();
            _work = work; _thread = thread;
            On(() =>
            {
                var lib = NativeLibrary.Load(path);
                nint F(string name) => NativeLibrary.GetExport(lib, name);
                string[] opts = ["mograph", $"--threads={Math.Clamp(Environment.ProcessorCount, 2, 8)}"];
                var argv = (byte**)NativeMemory.Alloc((nuint)(opts.Length + 1), (nuint)sizeof(nint));
                for (var i = 0; i < opts.Length; i++) argv[i] = (byte*)Marshal.StringToCoTaskMemUTF8(opts[i]);
                argv[opts.Length] = null;
                ((delegate* unmanaged[Cdecl]<int, byte**, void>)F("init_julia"))(opts.Length, argv);
                LastError = (delegate* unmanaged[Cdecl]<byte*, int, int>)F("mg_last_error");
                New = (delegate* unmanaged[Cdecl]<int>)F("mg_new");
                WatchFn = (delegate* unmanaged[Cdecl]<int, int*, int>)F("mg_watch");
                ReleaseFn = (delegate* unmanaged[Cdecl]<int, int>)F("mg_release");
                SolveFn = (delegate* unmanaged[Cdecl]<int, int, int, double*, int, double*, byte*, double, double, double*, int, void*, void*, int>)F("mg_solve");
                InfoFn = (delegate* unmanaged[Cdecl]<int, double*, int, int>)F("mg_info");
                ProbeLapseFn = (delegate* unmanaged[Cdecl]<int, double*, int, int>)F("mg_probe_lapse");
                TextFn = (delegate* unmanaged[Cdecl]<int, int, byte*, int, int>)F("mg_text");
                BodySampleFn = (delegate* unmanaged[Cdecl]<int, int, double, double*, int>)F("mg_body_sample");
                BodyInfoFn = (delegate* unmanaged[Cdecl]<int, int, double*, int>)F("mg_body_info");
                HorizonFn = (delegate* unmanaged[Cdecl]<int, int, double*, int>)F("mg_horizon");
                WormholeInfoFn = (delegate* unmanaged[Cdecl]<int, int, double*, int>)F("mg_wormhole_info");
                ThroatsFn = (delegate* unmanaged[Cdecl]<int, int, double*, int, int>)F("mg_throats");
                SeriesFn = (delegate* unmanaged[Cdecl]<int, int, double*, int, int>)F("mg_series");
                MouthsFn = (delegate* unmanaged[Cdecl]<int, double, double*, int, int>)F("mg_mouths");
                LightDataFn = (delegate* unmanaged[Cdecl]<int, double, int, double*, int*, long*, int>)F("mg_light_data");
                CrossLightFn = (delegate* unmanaged[Cdecl]<double*, double*, float*, int, int, int>)F("mg_cross_light");
                SaveFn = (delegate* unmanaged[Cdecl]<int, byte*, byte*, int>)F("mg_save");
                LoadFn = (delegate* unmanaged[Cdecl]<int, byte*, byte*, int>)F("mg_load");
                return 0;
            });
        }
    }

    /// <summary>Run f on Julia's thread and wait for it; what it throws is thrown here.</summary>
    static T On<T>(Func<T> f)
    {
        if (Thread.CurrentThread == _thread) return f();
        using var done = new ManualResetEventSlim();
        T result = default!; System.Runtime.ExceptionServices.ExceptionDispatchInfo? failed = null;
        _work!.Add(() =>
        {
            try { result = f(); } catch (Exception e) { failed = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); }
            done.Set();
        });
        done.Wait();
        failed?.Throw();
        return result;
    }

    // on Julia's thread only
    static string ErrorText()
    {
        var n = LastError(null, 0); if (n <= 0) return "the Julia solver failed without a message";
        var buf = new byte[n]; fixed (byte* p = buf) LastError(p, n);
        return Encoding.UTF8.GetString(buf);
    }
    static int Check(int code) => code < 0 ? throw new InvalidOperationException(ErrorText()) : code;

    /// <summary>Up to `size` doubles a function of (handle, index) fills; its code is returned with them.</summary>
    static (int Code, double[] Values) Doubles(int size, Func<nint, int> call) => On(() =>
    {
        var a = new double[Math.Max(size, 1)];
        fixed (double* p = a) { var code = Check(call((nint)p)); return (code, a); }
    });

    public static int NewSolve() => On(() => New());
    /// <summary>Forget a solve, when Julia's thread next has a moment (a finalizer must not wait for a solve to end).</summary>
    public static void Release(int handle) => _work!.Add(() => ReleaseFn(handle));

    /// <summary>The library's mg_solve: 0 solved, 1 nothing to solve, −2 cancelled; a failure is thrown with its message.</summary>
    /// <summary>`stop`: an int in native memory the caller sets to stop the solve (another thread cannot enter Julia to say so).</summary>
    public static int Solve(int handle, int backend, int nb, double[] bodies, int nw, double[] wormholes, byte[] names, double c, double filmSeconds, double[] options, void* progress, void* thrust, int* stop) => On(() =>
    {
        Check(WatchFn(handle, stop));
        // an empty array pins to null, which is what the library is given for "none"
        fixed (double* pb = bodies, pw = wormholes, po = options) fixed (byte* pn = names)
        {
            var code = SolveFn(handle, backend, nb, pb, nw, pw, pn, c, filmSeconds, po, options.Length, progress, thrust);
            WatchFn(handle, null);
            return code == -1 ? throw new InvalidOperationException(ErrorText()) : code;
        }
    });

    /// <summary>The library's mg_save: the finished solve to `path`, for the scene `key` names.</summary>
    public static void Save(int handle, string path, string key) => On(() =>
    {
        fixed (byte* pp = Encoding.UTF8.GetBytes(path + "\0"), pk = Encoding.UTF8.GetBytes(key + "\0")) return Check(SaveFn(handle, pp, pk));
    });
    /// <summary>The library's mg_load: a saved solve into the new solve `handle`; throws (with the library's reason) if it was saved for another scene.</summary>
    public static void Load(int handle, string path, string key) => On(() =>
    {
        fixed (byte* pp = Encoding.UTF8.GetBytes(path + "\0"), pk = Encoding.UTF8.GetBytes(key + "\0")) return Check(LoadFn(handle, pp, pk));
    });

    public static double[] Info(int handle) => Doubles(16, p => InfoFn(handle, (double*)p, 16)).Values;
    public static double[] ProbeLapse(int handle, int n) => Doubles(n, p => ProbeLapseFn(handle, (double*)p, n)).Values[..n];
    public static double[] BodySample(int handle, int body, double T) => Doubles(9, p => BodySampleFn(handle, body, T, (double*)p)).Values;
    public static double[] BodyInfo(int handle, int body) => Doubles(17, p => BodyInfoFn(handle, body, (double*)p)).Values;
    public static double[]? Horizon(int handle, int body) => Doubles(8, p => HorizonFn(handle, body, (double*)p)) is (1, var v) ? v : null;
    public static double[] WormholeInfo(int handle, int wormhole) => Doubles(4, p => WormholeInfoFn(handle, wormhole, (double*)p)).Values;
    public static double[] Throats(int handle, int wormhole)
    {
        var n = Doubles(1, p => ThroatsFn(handle, wormhole, (double*)p, 0)).Code;
        return Doubles(11 * n, p => ThroatsFn(handle, wormhole, (double*)p, n)).Values[..(11 * n)];
    }
    /// <summary>The library's mg_mouths: 18 doubles a mouth (centre, axes, velocity, turning) at solver time T.</summary>
    public static double[] Mouths(int handle, double T)
    {
        var n = Doubles(1, p => MouthsFn(handle, T, (double*)p, 0)).Code;
        return Doubles(18 * n, p => MouthsFn(handle, T, (double*)p, 18 * n)).Values[..(18 * n)];
    }
    public static double[] Series(int handle, int which)
    {
        var n = Doubles(1, p => SeriesFn(handle, which, (double*)p, 0)).Code;
        return Doubles(n, p => SeriesFn(handle, which, (double*)p, n)).Values[..n];
    }

    public static string[] Lines(int handle, int which) => On(() =>
    {
        var n = Check(TextFn(handle, which, null, 0)); if (n == 0) return Array.Empty<string>();
        var buf = new byte[n]; fixed (byte* p = buf) Check(TextFn(handle, which, p, n));
        return Encoding.UTF8.GetString(buf).Split('\n');
    });

    /// <summary>The library's mg_light_data, copied out: null if `generation` is still the one the caller holds.</summary>
    public static (long Generation, float[] Header, Half[] Data)? LightData(int handle, double t, int maxSlices, D3? camera, int[]? scene, long generation) => On(() =>
    {
        var cam = stackalloc double[3]; if (camera is { } cm) { cam[0] = cm.X; cam[1] = cm.Y; cam[2] = cm.Z; }
        var o = stackalloc long[5];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        fixed (int* ps = scene) Check(LightDataFn(handle, t, maxSlices, camera is null ? null : cam, ps, o));
        var julia = sw.Elapsed.TotalSeconds;
        if (o[4] == generation) return ((long, float[], Half[])?)null;
        var header = new float[o[1]]; var data = new Half[o[3]];
        var alloc = sw.Elapsed.TotalSeconds;
        new ReadOnlySpan<float>((void*)o[0], header.Length).CopyTo(header);
        fixed (Half* pd = data) Buffer.MemoryCopy((void*)o[2], pd, 2L * data.LongLength, 2L * data.LongLength);
        if (Timing) Console.Error.WriteLine($"[light] Julia {julia:0.00} s, allocate {alloc - julia:0.00} s, copy {sw.Elapsed.TotalSeconds - alloc:0.00} s");
        return (o[4], header, data);
    });

    /// <summary>
    /// A ray inside a mouth's join sphere carried to the other mouth, by the library (the same rule as
    /// <see cref="SolvedSpacetime.CrossLight"/>). Returns the mouth it left by, or −1.
    /// </summary>
    public static int Cross(ref D3 x, ref D3 p, float[] header, int slice = 0)
    {
        Start();
        double[] xs = [x.X, x.Y, x.Z], ps = [p.X, p.Y, p.Z];
        var m = On(() =>
        {
            fixed (double* px = xs, pp = ps) fixed (float* h = header)
            {
                var code = CrossLightFn(px, pp, h, header.Length, slice);
                return code < -1 ? throw new InvalidOperationException(ErrorText()) : code;
            }
        });
        x = new D3(xs[0], xs[1], xs[2]); p = new D3(ps[0], ps[1], ps[2]);
        return m;
    }
}

/// <summary>Which device and precision the Julia solver runs on.</summary>
public enum JuliaBackend { MetalSingle = 0, CpuDouble = 1, CpuSingle = 2 }

/// <summary>
/// A spacetime solved by the Julia library. The record stays on the Julia side (released with this object); what the
/// app asks for is fetched through the library: bodies' places, the light data, the notes. As with the solver written
/// here, a test body that crosses a hole's horizon is handed to the engine tier's exact Kerr motion from then on.
/// </summary>
public sealed unsafe class JuliaSolvedSpacetime : ISolveRecord, IDisposable
{
    int _handle;
    readonly string[] _ids;
    readonly (Dynamics Dyn, double T0, int Hole)?[] _inside;
    readonly object _lightLock = new();
    (long Generation, float[] Header, Half[] Data)? _light;

    public double LightSpeed { get; }
    public List<string> Events { get; } = [];
    public bool Stalled => false;
    public string Summary { get; }
    public IReadOnlyList<string> Notes { get; }
    public bool Crashed { get; }
    public double EndT { get; }
    public int Wormholes { get; }
    public double HamStart { get; }
    public double HamEnd { get; }
    public int GridCount { get; }
    public int Levels { get; }
    public double FinestSpacing { get; }
    public int Rejoins { get; }
    public int Regrids { get; }
    public double GpuSeconds { get; }
    public List<int> HoleLevels { get; }
    /// <summary>The stored slices' times (solver time).</summary>
    public List<double> SnapT { get; }
    public double TotalMass { get; }
    public double[] ProbeLapse { get; }
    public List<string> BoxHistory { get; }
    public IReadOnlyList<Horizon?> Horizons { get; }
    public List<SolvedSpacetime.ThroatSample>[] Throats { get; }
    /// <summary>Per wormhole: the coordinate time at which it could no longer be crossed; −1 if it stayed open.</summary>
    public double[] ClosedAt { get; }
    /// <summary>Per wormhole: −1 its throat became trapped (collapse), +1 it began to inflate, 0 neither yet.</summary>
    public int[] Fates { get; }

    // one Julia solve at a time: the callbacks below are plain functions, and find the solve under way here
    static readonly object SolveGate = new();
    static IProgress<(double, string)>? _progress;
    static IReadOnlyList<SolvedSpacetime.B>? _bodies;

    // Julia calls these on its own threads, where a fault in managed code would be taken by Julia's handler: each
    // hands what it has to do to a pool thread and waits (the thrust is a scene's own function; a reporter is anyone's).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnProgress(double fraction, byte* note)
    {
        var progress = _progress; if (progress is null) return;
        var text = Marshal.PtrToStringUTF8((nint)note) ?? "";
        Task.Run(() => { try { progress.Report((fraction, text)); } catch { /* a reporter that throws does not stop the solve */ } }).Wait();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnThrust(int body, double filmTime, double* out3)
    {
        var bodies = _bodies; D3 a = default;
        if (bodies is not null && (uint)body < (uint)bodies.Count)
        {
            var at = bodies[body].Src.At;
            a = Task.Run(() => { try { return at(filmTime).Thrust; } catch { return default; } }).Result;
        }
        out3[0] = a.X; out3[1] = a.Y; out3[2] = a.Z;
    }

    public static JuliaSolvedSpacetime? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveQuality quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null) =>
        Solve(bodies, lightSpeed, filmSeconds, SolveOptions.For(quality), progress, ct, wormholes);

    /// <summary>What the library is asked to solve, worked out from a scene, and the key that names it (a hash of all of it).</summary>
    sealed record Inputs(List<SolvedSpacetime.B> List, double C, List<string> Said, double[] Bodies, int Worms, double[] Wormholes, byte[] Names, double FilmSeconds, double[] Options, string Key);

    static Inputs? Prepare(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions quality, IReadOnlyList<DynamicWormhole>? wormholes)
    {
        if (SolvedSpacetime.Prepare(bodies, lightSpeed, filmSeconds, wormholes, julia: true) is not var (c, list, cuts, worms, said)) return null;
        const int BD = 17;                                // the library's BODY_DOUBLES
        var bd = new double[BD * list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            var b = list[i]; var o = BD * i;
            // a test body's thrust is asked for through the callback only if it ever has any (sampled over the film)
            var thrust = false;
            // (a star may yet become one: the library moves a star it cannot hold as fluid as a test body, thrust and all)
            if (b.Kind != SolvedSpacetime.Kind.Hole) for (var k = 0; k <= 100 && !thrust; k++) thrust = b.Src.At(filmSeconds * k / 100).Thrust.Length > 0;
            var disk = b.Kind == SolvedSpacetime.Kind.Hole ? b.Src.Disk : null;
            double[] v = [b.M, b.Spin, b.R, b.Ez.X, b.Ez.Y, b.Ez.Z, b.X.X, b.X.Y, b.X.Z, b.V.X, b.V.Y, b.V.Z, thrust ? 1 : 0, 0,
                          disk?.Inner ?? 0, disk?.Outer ?? 0, disk?.Density ?? 0];
            v.CopyTo(bd, o);
        }
        const int WD = 25 + SolvedSpacetime.WH.Given;     // the library's WORMHOLE_DOUBLES
        var wd = new double[WD * worms.Count];
        for (var i = 0; i < worms.Count; i++)
        {
            MouthCut a = cuts[2 * i], b = cuts[2 * i + 1];
            double[] v = [worms[i].B, a.C.X, a.C.Y, a.C.Z, b.C.X, b.C.Y, b.C.Z,
                a.Ex.X, a.Ex.Y, a.Ex.Z, a.Ey.X, a.Ey.Y, a.Ey.Z, a.Ez.X, a.Ez.Y, a.Ez.Z,
                b.Ex.X, b.Ex.Y, b.Ex.Z, b.Ey.X, b.Ey.Y, b.Ey.Z, b.Ez.X, b.Ez.Y, b.Ez.Z];
            v.CopyTo(wd, WD * i);
            worms[i].Stage3.CopyTo(wd, WD * i + 25);
        }
        // names go over one per line, so a line break in a name becomes a space
        static string OneLine(string s) => s.Replace('\n', ' ').Replace('\r', ' ');
        var names = Encoding.UTF8.GetBytes(string.Join("\n", list.Select(b => OneLine(b.Src.Name)).Concat(worms.Select(w => OneLine(w.Src.Name)))) + "\0");
        var probes = quality.Probes ?? [];
        var opt = new List<double>
        {
            quality.N, quality.HolePoints, quality.StarPoints, quality.Levels, quality.BoxN, quality.RelaxData is { } r ? (r ? 1 : 0) : -1, quality.MaxTravel, .05, 0, 0,
            SolvedSpacetime.Debug ? 1 : 0, quality.SeverAt ?? double.NaN, Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOSEVER") == "1" ? 1 : 0,
            int.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_SOLVE_NOCUTAIDS"), out var aids) ? aids : 0, probes.Count,
        };
        foreach (var p in probes) { opt.Add(p.X); opt.Add(p.Y); opt.Add(p.Z); }
        opt.Add(quality.Subcycle ?? Environment.GetEnvironmentVariable("MOGRAPH_SUBCYCLE") != "0" ? 1 : 0); opt.Add(int.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_SUBCYCLE_LEVELS"), out var sl) ? sl : quality.SubcycleLevels);
        var options = opt.ToArray();
        // the key: everything the library is given (bar the debug switch, which changes what is printed, not what is solved)
        var keyed = (double[])options.Clone(); keyed[10] = 0;
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        // (the bodies as 14 doubles each, as before disks came, when none has a disk: a solve saved then is found again)
        var keyedBodies = list.Any(b => b.Kind == SolvedSpacetime.Kind.Hole && b.Src.Disk is not null) ? bd
            : Enumerable.Range(0, list.Count).SelectMany(i => bd.Skip(BD * i).Take(14)).ToArray();
        foreach (var part in new[] { [c, filmSeconds, list.Count, worms.Count], keyedBodies, wd, keyed })
            sha.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(part.AsSpan()));
        sha.AppendData(names);
        var key = "scene " + Convert.ToHexString(sha.GetHashAndReset());
        return new Inputs(list, c, said, bd, worms.Count, wd, names, filmSeconds, options, key);
    }

    internal static JuliaSolvedSpacetime? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null, JuliaBackend backend = JuliaBackend.MetalSingle)
    {
        if (Prepare(bodies, lightSpeed, filmSeconds, quality, wormholes) is not { } q) return null;
        JuliaSolver.Start();
        lock (SolveGate)
        {
            var handle = JuliaSolver.NewSolve();
            var flag = (int*)NativeMemory.AllocZeroed(sizeof(int));
            _progress = progress; _bodies = q.List;
            int code;
            try
            {
                using var stop = ct.Register(() => Volatile.Write(ref *flag, 1));
                code = JuliaSolver.Solve(handle, (int)backend, q.List.Count, q.Bodies, q.Worms, q.Wormholes, q.Names, q.C, filmSeconds, q.Options,
                    (delegate* unmanaged[Cdecl]<double, byte*, void>)&OnProgress, (delegate* unmanaged[Cdecl]<int, double, double*, void>)&OnThrust, flag);
            }
            catch { JuliaSolver.Release(handle); throw; }
            finally { _progress = null; _bodies = null; NativeMemory.Free(flag); }
            if (code == 0) return new JuliaSolvedSpacetime(handle, q.List, q.C, q.Said) { _key = q.Key };
            JuliaSolver.Release(handle);
            if (code == -2) throw new OperationCanceledException(ct);
            return null;
        }
    }

    /// <summary>
    /// A solve saved by <see cref="Save"/>, for this scene: the same bodies, wormholes, light speed, film span and solve
    /// options (whatever differs, the file is refused: InvalidOperationException, saying so). Null if the scene has
    /// nothing to solve.
    /// </summary>
    public static JuliaSolvedSpacetime? Load(string path, IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions quality,
        IReadOnlyList<DynamicWormhole>? wormholes = null)
    {
        if (Prepare(bodies, lightSpeed, filmSeconds, quality, wormholes) is not { } q) return null;
        if (!File.Exists(path)) throw new FileNotFoundException("No saved solve at " + path, path);
        JuliaSolver.Start();
        var handle = JuliaSolver.NewSolve();
        try { JuliaSolver.Load(handle, Path.GetFullPath(path), q.Key); }
        catch { JuliaSolver.Release(handle); throw; }
        return new JuliaSolvedSpacetime(handle, q.List, q.C, q.Said) { _key = q.Key };
    }

    /// <summary>Save this solve to `path`, to render from again with <see cref="Load"/> without solving.</summary>
    public void Save(string path)
    {
        lock (_lightLock)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            JuliaSolver.Save(_handle, Path.GetFullPath(path), _key);
        }
    }
    string _key = "";

    JuliaSolvedSpacetime(int handle, List<SolvedSpacetime.B> list, double c, List<string> said)
    {
        _handle = handle; LightSpeed = c;
        _ids = [.. list.Select(b => b.Src.Id)];
        var info = JuliaSolver.Info(handle);
        EndT = info[0]; Crashed = info[1] != 0; HamStart = info[2]; HamEnd = info[3]; Wormholes = (int)info[5]; GridCount = (int)info[6]; Levels = (int)info[7];
        FinestSpacing = info[8]; TotalMass = info[9]; Regrids = (int)info[10]; Rejoins = (int)info[11]; GpuSeconds = info[12];
        // the bodies' records are kept here: where a body is gets asked at every preview frame, on the UI thread, and may
        // not wait behind a solve that has Julia's one thread
        _recordT = JuliaSolver.Series(handle, 2); _records = [.. Enumerable.Range(0, list.Count).Select(i => JuliaSolver.Series(handle, 100 + i))];
        SnapT = [.. JuliaSolver.Series(handle, 0)]; HoleLevels = [.. JuliaSolver.Series(handle, 1).Select(v => (int)v)];
        Summary = string.Join("\n", JuliaSolver.Lines(handle, 0));
        Notes = [.. said, .. JuliaSolver.Lines(handle, 1)];
        Events.AddRange(JuliaSolver.Lines(handle, 2));
        BoxHistory = [.. JuliaSolver.Lines(handle, 3)];
        ProbeLapse = JuliaSolver.ProbeLapse(handle, (int)info[15]);
        // bodies that crossed a horizon: the engine tier's exact Kerr motion from there, as the solver here does it
        _inside = new (Dynamics, double, int)?[list.Count];
        var hz = new Horizon?[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            var bi = JuliaSolver.BodyInfo(handle, i);
            if (bi[3] != 0)
            {
                var ez = new D3(bi[14], bi[15], bi[16]); var ex = Math.Abs(ez.Z) < .9 ? D3.Cross(new D3(0, 0, 1), ez).Normalized : D3.Cross(new D3(1, 0, 0), ez).Normalized;
                var st = new BodyState(bi[12], bi[13], 0, ez, ex, default);
                var holeIndex = (int)bi[5]; var src = list[i].Src;
                var hole = new DynamicBody { Id = "__hole", Name = list[holeIndex].Src.Name, Free = false, Path = _ => default, At = _ => st };
                var body = new DynamicBody { Id = src.Id, Name = src.Name, Free = true, X0 = new D3(bi[6], bi[7], bi[8]), V0 = new D3(bi[9], bi[10], bi[11]), At = _ => new BodyState(0, 0, .01, new D3(0, 0, 1), new D3(1, 0, 0), default) };
                _inside[i] = (new Dynamics([hole, body], LightSpeed), bi[4], holeIndex);
            }
            if (JuliaSolver.Horizon(handle, i) is { } h) hz[i] = new Horizon(new D3(h[0], h[1], h[2]), h[3], h[4], h[5], h[6], h[7]);
        }
        Horizons = hz;
        Throats = new List<SolvedSpacetime.ThroatSample>[Wormholes]; ClosedAt = new double[Wormholes]; Fates = new int[Wormholes];
        for (var w = 0; w < Wormholes; w++)
        {
            var buf = JuliaSolver.Throats(handle, w);
            Throats[w] = [.. Enumerable.Range(0, buf.Length / 11).Select(k => { var q = buf.AsSpan(11 * k, 11); return new SolvedSpacetime.ThroatSample(q[0], q[1], q[2], new D3(q[3], q[4], q[5]), new D3(q[6], q[7], q[8]), q[9], q[10]); })];
            var wi = JuliaSolver.WormholeInfo(handle, w);
            ClosedAt[w] = wi[0]; Fates[w] = (int)wi[2];
        }
    }

    public int IndexOf(string id) => Array.IndexOf(_ids, id);

    public BodySample At(int body, double t)
    {
        var T = t * LightSpeed;
        if (_inside[body] is { } e && T >= e.T0)
        {
            var s = e.Dyn.At(1, (T - e.T0) / LightSpeed);
            return s with { X = s.X + Sample(e.Hole, T).X, Swallowed = true };
        }
        return Sample(body, T);
    }

    readonly double[] _recordT; readonly double[][] _records;   // per body, 10 doubles a record: x, v, mass, proper time, swallowed, crossings

    /// <summary>A body at solver time T from its records, as the library's mg_body_sample works it out (MographSolver's
    /// sampleat): a straight line between two records, the nearer one where it went through a wormhole between them.</summary>
    /// <summary>The mouths as the solve had them at film time t (A then B, wormhole by wormhole): their centres, axes,
    /// velocities (fractions of c) and turning (radians per solver unit); spin and mass are the scene's.</summary>
    public IReadOnlyList<MouthState>? MouthsAt(double t)
    {
        if (Wormholes == 0) return null;
        double[] v; lock (_lightLock) { if (_handle == 0) return null; v = JuliaSolver.Mouths(_handle, t * LightSpeed); }
        var o = new MouthState[v.Length / 18];
        for (var i = 0; i < o.Length; i++)
        {
            D3 P(int k) => new(v[18 * i + k], v[18 * i + k + 1], v[18 * i + k + 2]);
            o[i] = new MouthState(P(0), P(3), P(6), P(9), 0, 0, P(12)) { Turn = P(15) };
        }
        return o;
    }

    BodySample Sample(int body, double T)
    {
        var t = _recordT; var r = _records[body];
        BodySample Rec(int k) => new(new D3(r[10 * k], r[10 * k + 1], r[10 * k + 2]), new D3(r[10 * k + 3], r[10 * k + 4], r[10 * k + 5]), r[10 * k + 6], r[10 * k + 7], r[10 * k + 8] != 0);
        if (t.Length == 0) return new BodySample(default, default, 0, 0, false);
        if (T <= t[0]) return Rec(0);
        if (T >= t[^1])
        {
            var l = Rec(t.Length - 1);
            return l.Swallowed ? l : l with { X = l.X + l.V * ((T - t[^1]) / LightSpeed) };   // v is per film second
        }
        var hi = Array.BinarySearch(t, T); var lo = hi >= 0 ? hi : ~hi - 1;
        while (lo + 1 < t.Length - 1 && t[lo + 1] <= T) lo++;                                    // the last record at or before T
        hi = lo + 1;
        var f = (T - t[lo]) / (t[hi] - t[lo]); BodySample a = Rec(lo), c = Rec(hi);
        if (r[10 * lo + 9] != r[10 * hi + 9]) return f < .5 ? a : c;
        return new BodySample(a.X + (c.X - a.X) * f, a.V + (c.V - a.V) * f, f < .5 ? a.Mass : c.Mass, a.ProperTime + (c.ProperTime - a.ProperTime) * f, f < .5 ? a.Swallowed : c.Swallowed);
    }

    /// <summary>The slices a render at film time t needs (see <see cref="SolvedSpacetime.LightData"/>: the same
    /// format, made by the library). The same arrays come back while the same slices are needed.</summary>
    public (float[] Header, Half[] Data) LightData(double t, int maxSlices = 96, D3? camera = null, IReadOnlyList<string>? bodyIds = null)
    {
        lock (_lightLock)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            int[]? scene = null;
            if (bodyIds is not null && _ids.Length > 0) { var ids = bodyIds.ToList(); scene = [.. _ids.Select(id => ids.IndexOf(id))]; }
            if (JuliaSolver.LightData(_handle, t, maxSlices, camera, scene, _light?.Generation ?? -1) is { } fresh) _light = fresh;
            return (_light!.Value.Header, _light.Value.Data);
        }
    }

    public void Dispose()
    {
        lock (_lightLock) { if (_handle != 0) JuliaSolver.Release(_handle); _handle = 0; }
        GC.SuppressFinalize(this);
    }
    ~JuliaSolvedSpacetime() { if (_handle != 0) JuliaSolver.Release(_handle); }
}
