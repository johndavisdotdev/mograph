using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>A craft at a film time: centre (world units), velocity (units per film second), and whether it has gone
/// (crossed the hole's horizon).</summary>
public readonly record struct CraftSample(D3 X, D3 V, bool Gone);

/// <summary>When the craft are free bodies: from TFree (enterA − 1 s) to TEnd (flat + 2 s); kinematic on their stations
/// before, ballistic (with their thrust) after.</summary>
public readonly record struct SwarmWindow(double TFree, double TEnd);

/// <summary>
/// The craft's worldlines (Ruling 8). Before TFree each craft holds its station. From TFree to TEnd every craft is a
/// massless free body in the scene's own superposed metric (the hole, the wormhole's mouths and flux masses, the
/// planet and the star), integrated by the scene's <see cref="Dynamics"/>: the run is the scene's simulation restarted at
/// TFree (its free bodies from their state there, its keyed mouths and throat on their keys) with the craft added, in
/// batches of 64 run in parallel. A craft that crosses the hole's horizon ends there (Swallowed). After TEnd the
/// craft that are left coast with their thrust. The run is cached on disk under a key of its inputs (Ruling 18).
/// </summary>
public sealed class SwarmTracks
{
    public const int Rate = Dynamics.Rate, Batch = 64;
    const int Magic = 0x4B535732;   // "KSW2"

    public double TFree { get; private init; }
    public double TEnd { get; private init; }
    readonly D3[] _station;
    readonly float[] _data;          // [craft][sample][6]: offset from the station, velocity
    readonly int[] _gone;            // first sample at which the craft has gone (int.MaxValue: never)
    byte[] _why = [];                // why it went: 1 across the hole's horizon, 2 its worldline ended in a pinching throat
    readonly int _n;                 // samples per craft
    readonly Func<int, double, D3>? _thrust;
    /// <summary>The craft that crossed the hole's horizon.</summary>
    public IReadOnlyList<int> Captured { get; private init; } = [];
    /// <summary>The craft whose worldlines ended in the throat as it pinched off (no state a body can have past it).</summary>
    public IReadOnlyList<int> EndedInThroat { get; private init; } = [];
    /// <summary>How long the run took (s), 0 when it was read from the cache; and whether it was.</summary>
    public double RunSeconds { get; private init; }
    public bool FromCache { get; private init; }
    /// <summary>The largest difference between the hole's path in the craft runs and in the scene's simulation (units).</summary>
    public double HoleDrift { get; private init; }
    public List<string> Events { get; } = [];

    SwarmTracks(D3[] station, float[] data, int[] gone, int n, Func<int, double, D3>? thrust)
    { _station = station; _data = data; _gone = gone; _n = n; _thrust = thrust; }

    public int Count => _station.Length;

    /// <summary>The film time a craft crossed the horizon, or null.</summary>
    public double? SwallowedAt(int craft) => _gone[craft] == int.MaxValue || _why.Length > 0 && _why[craft] != 1 ? null : TFree + (double)_gone[craft] / Rate;
    /// <summary>The film time a craft went (horizon or throat), or null.</summary>
    public double? GoneAt(int craft) => _gone[craft] == int.MaxValue ? null : TFree + (double)_gone[craft] / Rate;

    public CraftSample At(int craft, double t)
    {
        var st = _station[craft];
        if (t <= TFree) return new CraftSample(st, default, false);
        var f = (t - TFree) * Rate;
        if (f >= _n - 1)
        {
            var last = Sample(craft, _n - 1);
            if (_gone[craft] <= _n - 1) return last with { Gone = true };
            // after the window: ballistic, with the thrust it has then
            var dt = t - TEnd; var a = _thrust?.Invoke(craft, t) ?? default;
            return new CraftSample(last.X + last.V * dt + a * (.5 * dt * dt), last.V + a * dt, false);
        }
        var k = (int)Math.Floor(f); var s = f - k;
        if (k + 1 >= _gone[craft]) { var g = Sample(craft, Math.Min(k, _gone[craft])); return g with { Gone = k + 1 > _gone[craft] || s > 0 && k + 1 == _gone[craft] }; }
        var p = Sample(craft, k); var q = Sample(craft, k + 1); var h = 1.0 / Rate;
        double s2 = s * s, s3 = s2 * s;
        double h00 = 2 * s3 - 3 * s2 + 1, h10 = s3 - 2 * s2 + s, h01 = -2 * s3 + 3 * s2, h11 = s3 - s2;
        return new CraftSample(p.X * h00 + p.V * (h10 * h) + q.X * h01 + q.V * (h11 * h), p.V * (1 - s) + q.V * s, false);
    }

    CraftSample Sample(int craft, int k)
    {
        var o = ((long)craft * _n + k) * 6;
        return new CraftSample(_station[craft] + new D3(_data[o], _data[o + 1], _data[o + 2]), new D3(_data[o + 3], _data[o + 4], _data[o + 5]), false);
    }

    /// <summary>Tracks given by a function (position, velocity) sampled over [tFree, tEnd]: for tests and previews.</summary>
    internal static SwarmTracks FromFunction(IReadOnlyList<Craft> crafts, double tFree, double tEnd, Func<int, double, (D3 X, D3 V)> f, Func<int, double?>? swallowed = null)
    {
        var station = crafts.Select(c => c.Station).ToArray();
        var n = (int)Math.Ceiling((tEnd - tFree) * Rate) + 1;
        var data = new float[(long)crafts.Count * n * 6]; var gone = Enumerable.Repeat(int.MaxValue, crafts.Count).ToArray();
        for (var k = 0; k < crafts.Count; k++)
        {
            if (swallowed?.Invoke(k) is { } ts) gone[k] = Math.Clamp((int)Math.Ceiling((ts - tFree) * Rate), 0, n - 1);
            for (var s = 0; s < n; s++)
            {
                var (x, v) = f(k, tFree + (double)s / Rate); var o = ((long)k * n + s) * 6; var d = x - station[k];
                data[o] = (float)d.X; data[o + 1] = (float)d.Y; data[o + 2] = (float)d.Z; data[o + 3] = (float)v.X; data[o + 4] = (float)v.Y; data[o + 5] = (float)v.Z;
            }
        }
        return new SwarmTracks(station, data, gone, n, null) { TFree = tFree, TEnd = tFree + (double)(n - 1) / Rate, Captured = [.. Enumerable.Range(0, crafts.Count).Where(k => gone[k] != int.MaxValue)] };
    }

    /// <summary>The cache file for a run with these inputs (Ruling 18: sha256 of them, 16 hex).</summary>
    public static string CachePath(string cacheDir, string inputs) =>
        Path.Combine(cacheDir, "swarm-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(inputs)))[..16].ToLowerInvariant() + ".bin");

    /// <summary>
    /// Read the run from the cache, or run it and save it. <paramref name="inputs"/> names everything the run depends on
    /// (the project's bytes, the layer's parameters, the build); <paramref name="thrust"/> gives a craft's proper
    /// acceleration (units/s², world) at a film time.
    /// </summary>
    public static SwarmTracks LoadOrRun(SceneSimulation sim, IReadOnlyList<Craft> crafts, SwarmWindow win, Func<int, double, D3>? thrust,
        string? cacheDir, string inputs, IProgress<double>? progress = null, double craftRadiusMetres = 7)
    {
        var station = crafts.Select(c => c.Station).ToArray();
        var t0 = Math.Floor(win.TFree * Rate) / Rate;        // on the scene's sample grid
        var n = (int)Math.Ceiling((win.TEnd - t0) * Rate) + 1;
        var path = cacheDir is null ? null : CachePath(cacheDir, inputs + $"|{crafts.Count}|{t0:R}|{win.TEnd:R}|{n}");
        if (path is not null && File.Exists(path))
        {
            try { return Read(path, station, n, t0, thrust); }
            catch (Exception ex) { Console.Error.WriteLine($"[swarm] the cached run {path} could not be read ({ex.Message}); running again"); }
        }
        var sw = Stopwatch.StartNew();
        var (bodies, worms, main, _) = sim.SwarmInputs();
        if (main is null) throw new InvalidOperationException("the scene has no simulation to put the swarm in");
        var c = main.LightSpeed;
        // the scene's state at the release: free bodies from the simulation there, keyed ones on their keys (shifted)
        var massive = bodies.Select((b, i) =>
        {
            var at = b.At; var path0 = b.Path;
            if (!b.Free) return new DynamicBody { Id = b.Id, Name = b.Name, Free = false, Path = t => path0!(t + t0), At = t => at(t + t0) };
            var s = main.At(main.IndexOf(b.Id), t0);
            return new DynamicBody { Id = b.Id, Name = b.Name, Free = true, X0 = s.X, V0 = s.V, At = t => at(t + t0) };
        }).ToList();
        var ws = worms.Select((w, wi) =>
        {
            var given = w.OffsetOf(t0); var now = main.OffsetAt(wi, t0);
            DynamicMouth M(DynamicMouth m)
            {
                var mat = m.At; var mp = m.Path;
                if (m.Free)
                {
                    var s = main.At(main.IndexOf(w.Id + (ReferenceEquals(m, w.A) ? "/a" : "/b")), t0);
                    return new DynamicMouth { Free = true, X0 = s.X, V0 = s.V, At = t => mat(t + t0) };
                }
                return new DynamicMouth { Free = false, Path = t => mp!(t + t0), At = t => mat(t + t0) };
            }
            return new DynamicWormhole
            {
                Id = w.Id, Name = w.Name, B = w.BOf(t0), L = w.LOf(t0), Offset = now,
                BAt = t => w.BOf(t + t0), LAt = t => w.LOf(t + t0), OffsetGivenAt = t => w.OffsetOf(t + t0) + (now - given),
                Settle = w.Settle is { } q ? (q.From - t0, q.To - t0) : null, A = M(w.A), Bm = M(w.Bm),
            };
        }).ToList();

        // the scene's simulation run on to the window's end here, once: the batches below only read it (Dynamics extends
        // itself on a read past what it has, and is not safe to extend from several threads)
        foreach (var b in bodies) if (main.IndexOf(b.Id) is var bi0 and >= 0) main.At(bi0, t0 + (double)(n - 1) / Rate);
        var data = new float[(long)crafts.Count * n * 6];
        var gone = Enumerable.Repeat(int.MaxValue, crafts.Count).ToArray(); var why = new byte[crafts.Count];
        var batches = (crafts.Count + Batch - 1) / Batch; var done = 0; var drift = 0.0;
        var events = new List<string>();
        var holeIds = massive.Where(b => b.At(0).Radius <= 2 * b.At(0).Mass && b.At(0).Mass > 0).Select(b => b.Id).ToList();
        var only = Environment.GetEnvironmentVariable("MOGRAPH_SWARM_ONLY") is { Length: > 0 } ob ? int.Parse(ob) : -1;   // diagnosis: one batch
        Parallel.For(0, batches, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, bi =>
        {
            if (only >= 0 && bi != only) return;
            var lo = bi * Batch; var hi = Math.Min(crafts.Count, lo + Batch);
            var list = new List<DynamicBody>(massive);
            for (var k = lo; k < hi; k++)
            {
                var ci = k; var r = Math.Max(1e-12, craftRadiusMetres / 847_500);   // a craft's half-span, metres → units
                list.Add(new DynamicBody
                {
                    Id = $"craft{ci}", Name = $"craft {ci}", Free = true, X0 = station[ci], V0 = default, EndsAtHorizon = true,
                    At = thrust is null ? _ => new BodyState(0, 0, r, new D3(0, 0, 1), new D3(1, 0, 0), default)
                        : t => new BodyState(0, 0, r, new D3(0, 0, 1), new D3(1, 0, 0), thrust(ci, t + t0)),
                });
            }
            var dyn = new Dynamics(list, c, ws);
            var first = dyn.IndexOf($"craft{lo}");
            for (var s = 0; s < n; s++)
            {
                var tt = (double)s / Rate;
                for (var k = lo; k < hi; k++)
                {
                    var b = dyn.At(first + k - lo, tt);
                    var o = ((long)k * n + s) * 6; var d = b.X - station[k];
                    data[o] = (float)d.X; data[o + 1] = (float)d.Y; data[o + 2] = (float)d.Z;
                    data[o + 3] = (float)b.V.X; data[o + 4] = (float)b.V.Y; data[o + 5] = (float)b.V.Z;
                    // gone: across the horizon, or ended in a pinching throat (the run's times are from t0)
                    if (gone[k] == int.MaxValue && b.Swallowed) { gone[k] = s; why[k] = 1; }
                    else if (gone[k] == int.MaxValue && dyn.EndedAt(first + k - lo) is { } te && te <= tt + 1e-9) { gone[k] = s; why[k] = 2; }
                }
            }
            // the hole in this run against the scene's own simulation
            var dmax = 0.0;
            foreach (var id in holeIds)
                for (var s = 0; s < n; s += Rate / 8)
                    dmax = Math.Max(dmax, (dyn.At(dyn.IndexOf(id), (double)s / Rate).X - main.At(main.IndexOf(id), t0 + (double)s / Rate).X).Length);
            if (bi == only && Environment.GetEnvironmentVariable("MOGRAPH_SWARM_DIAG") is { Length: > 0 })
                { var ev = dyn.Events; var f0 = ev.FindIndex(e => e.Contains("NaN")); foreach (var e in ev.Skip(Math.Max(0, f0 - 12)).Take(16)) Console.Error.WriteLine("[swarm diag event] " + e); } Console.Error.WriteLine($"[swarm diag] stalled {dyn.Stalled}");
            if ((bi == 0 || bi == only) && Environment.GetEnvironmentVariable("MOGRAPH_SWARM_DIAG") is { Length: > 0 })
                foreach (var id in holeIds)
                    foreach (var tt in new[] { 0, .5, .8, .9, 1.0, 1.004, 1.01, 1.02, 1.05, 1.1, 1.2, 1.5, 2, 3, 4, 5, 6 })
                    {
                        var x1 = dyn.At(dyn.IndexOf(id), tt); var x0 = main.At(main.IndexOf(id), t0 + tt);
                        Console.Error.WriteLine($"[swarm diag] {id} t0+{tt:0.000}: run {x1.X} carry {x1.Carry is not null}; scene {x0.X} carry {x0.Carry is not null}; |Δ| {(x1.X - x0.X).Length:0.###}");
                    }
            lock (events)
            {
                drift = Math.Max(drift, dmax);
                events.Add($"batch {bi} (craft {lo}–{hi - 1}): the hole within {dmax:0.###} units of the scene's own path");
                if (dyn.Stalled) events.Add($"batch {bi} (craft {lo}–{hi - 1}) stalled: " + dyn.Events.LastOrDefault(e => e.Contains("stalled")));
                if (bi == 0) events.AddRange(dyn.Events.Where(e => !e.StartsWith("craft", StringComparison.Ordinal)));
                events.AddRange(dyn.Events.Where(e => e.StartsWith("craft", StringComparison.Ordinal)));
                progress?.Report((double)++done / batches);
            }
        });
        var tracks = new SwarmTracks(station, data, gone, n, thrust)
        {
            TFree = t0, TEnd = t0 + (double)(n - 1) / Rate, Captured = [.. Enumerable.Range(0, crafts.Count).Where(k => why[k] == 1)],
            EndedInThroat = [.. Enumerable.Range(0, crafts.Count).Where(k => why[k] == 2)], RunSeconds = sw.Elapsed.TotalSeconds, HoleDrift = drift, _why = why,
        };
        tracks.Events.AddRange(events);
        if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            using (var f = new BinaryWriter(File.Create(tmp)))
            {
                f.Write(Magic); f.Write(crafts.Count); f.Write(n); f.Write(t0); f.Write(drift);
                foreach (var g in gone) f.Write(g);
                f.Write(why);
                f.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
            }
            File.Move(tmp, path, true);
        }
        return tracks;
    }

    static SwarmTracks Read(string path, D3[] station, int n, double t0, Func<int, double, D3>? thrust)
    {
        using var f = new BinaryReader(File.OpenRead(path));
        if (f.ReadInt32() != Magic || f.ReadInt32() != station.Length || f.ReadInt32() != n || f.ReadDouble() != t0) throw new InvalidDataException("not this run");
        var drift = f.ReadDouble();
        var gone = new int[station.Length]; for (var i = 0; i < gone.Length; i++) gone[i] = f.ReadInt32();
        var why = f.ReadBytes(station.Length);
        var data = new float[(long)station.Length * n * 6];
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan());
        f.BaseStream.ReadExactly(bytes);
        return new SwarmTracks(station, data, gone, n, thrust)
        {
            TFree = t0, TEnd = t0 + (double)(n - 1) / Rate, Captured = [.. Enumerable.Range(0, station.Length).Where(k => why[k] == 1)],
            EndedInThroat = [.. Enumerable.Range(0, station.Length).Where(k => why[k] == 2)], FromCache = true, HoleDrift = drift, _why = why,
        };
    }
}
