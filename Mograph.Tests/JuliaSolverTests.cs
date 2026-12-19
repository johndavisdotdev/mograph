using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The Julia solver through its C library, as the app calls it, against the solver written here on the same scenes.
/// (The comparison of the two solvers field by field is the Julia package's own test suite, which reads what
/// SolverDumpTests writes; these check the interface between the two processes' halves.) They pass without running
/// when the library has not been built (julia/build.jl).
/// </summary>
public class JuliaSolverTests(ITestOutputHelper output)
{
    static bool Missing => !JuliaSolver.Available;
    static DynamicBody Ball(D3 x, D3 v, Func<double, D3>? thrust = null) => new()
    {
        Id = "ball", Name = "ball", Free = true, X0 = x, V0 = v,
        At = t => new BodyState(0, 0, .05, new D3(0, 0, 1), new D3(1, 0, 0), thrust?.Invoke(t) ?? default),
    };

    [Fact]
    public void TheLibrary_IsFound_FromADebugBuildOutsideTheRepository()
    {
        // the contract builds into the scratchpad, where nothing beside or above the app holds julia/build: a debug
        // build still finds the repository's library (else every test here passes without running)
        if (Environment.GetEnvironmentVariable("MOGRAPH_JULIA_LIB") is { Length: > 0 }) return;   // given: that wins
        var lib = Path.Combine(RepoRoot(), "julia", "build", "mographsolver", "lib", "libmographsolver.dylib");
        Assert.True(File.Exists(lib), "the library is not built: julia -t 8 --project=julia/env-build julia/build.jl");
        Assert.Equal(Path.GetFullPath(lib), JuliaSolver.LibraryPath() is { } p ? Path.GetFullPath(p) : null);
    }
    static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    [Fact]
    public void ASavedSolve_LoadsForTheSameScene_AndRendersTheSame()
    {
        // solved once, saved, loaded into a new object: what a render reads is the same; another scene or other
        // options refuse the file
        if (Missing) return;
        DynamicBody[] bodies = [SolverGoldenTests.Hole("h", default, default, 1), Ball(new D3(6, 0, 0), new D3(0, 3, 0))];
        var q = new SolveOptions(64, 3, 3);
        var path = Path.Combine(Path.GetTempPath(), $"mograph-{Guid.NewGuid():N}.mgsolve");
        try
        {
            using var solved = JuliaSolvedSpacetime.Solve(bodies, 10, .2, q, null, default)!;
            solved.Save(path);
            Assert.True(new FileInfo(path).Length > 0);
            using var loaded = JuliaSolvedSpacetime.Load(path, bodies, 10, .2, q)!;
            Assert.Equal(solved.Summary, loaded.Summary);
            Assert.Equal(solved.Events, loaded.Events);
            Assert.Equal(solved.Notes, loaded.Notes);
            Assert.Equal(solved.EndT, loaded.EndT);
            Assert.Equal(solved.SnapT, loaded.SnapT);
            foreach (var t in new[] { 0, .05, .13, .2, .5 })
                for (var b = 0; b < 2; b++) Assert.Equal(solved.At(b, t), loaded.At(b, t));
            var (h0, d0) = solved.LightData(.1, 8); var (h1, d1) = loaded.LightData(.1, 8);
            Assert.Equal(h0, h1); Assert.True(d0.AsSpan().SequenceEqual(d1), "the light data differ");
            // another light speed, another body, other options: refused
            Assert.Throws<InvalidOperationException>(() => JuliaSolvedSpacetime.Load(path, bodies, 12, .2, q));
            Assert.Throws<InvalidOperationException>(() => JuliaSolvedSpacetime.Load(path, [bodies[0], Ball(new D3(7, 0, 0), new D3(0, 3, 0))], 10, .2, q));
            var e = Assert.Throws<InvalidOperationException>(() => JuliaSolvedSpacetime.Load(path, bodies, 10, .2, q with { N = 72 }));
            output.WriteLine("refused: " + e.Message);
            Assert.Contains("another scene", e.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AStarTooSmallToBeFluid_KeepsItsThrust()
    {
        // a small massive body (a ship) with thrust: the grid cannot hold it as fluid, it moves as a test body, and its
        // thrust still acts, as in the solver here
        if (Missing) return;
        var ship = new DynamicBody
        {
            Id = "ship", Name = "ship", Free = true, X0 = new D3(6, 0, 0), V0 = new D3(0, 3, 0),
            At = _ => new BodyState(1e-3, 0, .05, new D3(0, 0, 1), new D3(1, 0, 0), new D3(0, 20, 0)),
        };
        DynamicBody[] bodies = [SolverGoldenTests.Hole("h", default, default, 1), ship];
        var q = new SolveOptions(64, 3, 3);
        using var j = JuliaSolvedSpacetime.Solve(bodies, 10, .4, q, null, default)!;
        var s = SolvedSpacetime.Solve(bodies, 10, .4, q, null, default)!;
        output.WriteLine($"notes here: {string.Join(" | ", s.Notes)}\nship at 0.4: here {s.At(1, .4).X} v {s.At(1, .4).V}, Julia {j.At(1, .4).X} v {j.At(1, .4).V}");
        Assert.Contains(s.Notes, n => n.Contains("test body"));
        Assert.True((s.At(1, .4).X - j.At(1, .4).X).Length < 5e-3, $"the ship at 0.4: {s.At(1, .4).X} here, {j.At(1, .4).X} in Julia");
    }

    [Fact]
    public async Task ABodyOfAnEarlierResult_IsThereWhileAnotherSolveRuns()
    {
        // the app asks a current result where its bodies are at every preview frame, on the UI thread: that may not wait
        // for a solve that is running
        if (Missing) return;
        DynamicBody[] bodies = [SolverGoldenTests.Hole("h", default, default, 1), Ball(new D3(6, 0, 0), new D3(0, 3, 0))];
        var q = new SolveOptions(64, 3, 3);
        using var first = JuliaSolvedSpacetime.Solve(bodies, 10, .2, q, null, default)!;
        var before = first.At(1, .1);
        using var cts = new CancellationTokenSource(); var started = new TaskCompletionSource();
        var second = Task.Run(() => { try { JuliaSolvedSpacetime.Solve(bodies, 10, 20, q, new Progress<(double, string)>(_ => started.TrySetResult()), cts.Token)?.Dispose(); } catch (OperationCanceledException) { } });
        await Task.WhenAny(started.Task, Task.Delay(60000));
        var ask = Task.Run(() => first.At(1, .1));
        var came = await Task.WhenAny(ask, Task.Delay(3000)) == ask;
        cts.Cancel(); await second;
        Assert.True(came, "the earlier result's body was not there within 3 s of asking while another solve ran");
        Assert.Equal(before, await ask);
        // and after the result is let go (the app lets the old one go when a new one arrives, while a frame may still be in the making)
        first.Dispose();
        Assert.Equal(before, first.At(1, .1));
    }

    [Fact]
    public void AHoleAndATestBody_AreSolvedAsHere()
    {
        if (Missing) return;
        DynamicBody[] bodies = [SolverGoldenTests.Hole("h", default, default, 1), Ball(new D3(6, 0, 0), new D3(0, 3, 0), _ => new D3(0, 20, 0))];
        var q = new SolveOptions(64, 3, 3) { Probes = [new D3(3, 0, 0)] };
        var notes = new List<string>();
        using var j = JuliaSolvedSpacetime.Solve(bodies, 10, .4, q, new Progress<(double, string)>(p => { lock (notes) notes.Add(p.Item2); }), default)!;
        var s = SolvedSpacetime.Solve(bodies, 10, .4, q, null, default)!;
        output.WriteLine($"Julia: {j.Summary}\n  {string.Join("\n  ", j.Notes)}\nHere: {s.Summary}\n  {string.Join("\n  ", s.Notes)}");
        Assert.False(j.Crashed);
        Assert.Equal(s.EndT, j.EndT, 1e-9);
        Assert.Equal(s.HamStart, j.HamStart, .1 * s.HamStart);
        Assert.Equal(s.HamEnd, j.HamEnd, .1 * s.HamEnd);
        Assert.Equal(s.ProbeLapse[0], j.ProbeLapse[0], 1e-3);
        Assert.Equal(1, j.IndexOf("ball"));
        Assert.Equal(-1, j.IndexOf("nobody"));
        foreach (var t in new[] { 0, .1, .2, .3, .4, .6 })
        {
            BodySample a = s.At(1, t), b = j.At(1, t);
            output.WriteLine($"ball at {t}: here {a.X}, Julia {b.X}, apart {(a.X - b.X).Length:0.0e0}");
            Assert.True((a.X - b.X).Length < 5e-3 * Math.Max((a.X - new D3(6, 0, 0)).Length, .1), $"the ball at {t}: {a.X} here, {b.X} in Julia");
            Assert.Equal(a.ProperTime, b.ProperTime, 1e-3);
            Assert.True((s.At(0, t).X - j.At(0, t).X).Length < 1e-5);
        }
        // the thrust was asked for through the callback: without it the ball would be slower along y
        Assert.True(j.At(1, .4).V.Y > 3.5, $"the ball's speed along y: {j.At(1, .4).V.Y}");
        Assert.Equal(s.Notes.Where(n => !n.Contains("time by part")), j.Notes.Where(n => !n.Contains("time by part")));
        Assert.Equal(s.Events, j.Events);
        // light data in the same format, the same arrays while the same slices are needed
        var (hs, ds) = s.LightData(.4, 6, new D3(0, -30, 5), ["h", "ball"]); var (hj, dj) = j.LightData(.4, 6, new D3(0, -30, 5), ["h", "ball"]);
        Assert.Equal(hs.Length, hj.Length); Assert.Equal(ds.Length, dj.Length);
        for (var i = 0; i < 10; i++) Assert.Equal(hs[i], hj[i]);
        var f = new float[SolvedSpacetime.LightFields]; var g = new float[SolvedSpacetime.LightFields];
        foreach (var x in new[] { new D3(3, 0, 0), new D3(0, 5, 1), new D3(-8, 2, -3) })
        {
            Assert.Equal(SolvedSpacetime.SampleLight(x, s.EndT, hs, ds, f), SolvedSpacetime.SampleLight(x, j.EndT, hj, dj, g));
            Assert.Equal(f[0], g[0], 2e-3 * f[0]);
        }
        Assert.Same(dj, j.LightData(.4, 6, new D3(0, -30, 5), ["h", "ball"]).Data);
    }

    [Fact]
    public void WhatCannotBeSolved_IsSaidTheSameWay()
    {
        if (Missing) return;
        // refused before either solver starts
        var w = WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2);
        var near = Assert.Throws<InvalidOperationException>(() => JuliaSolvedSpacetime.Solve([SolverGoldenTests.Hole("h", new D3(-41, 0, 0), default, .3)], 10, .1, SolveOptions.For(SolveQuality.Draft), null, default, [w]));
        Assert.Contains("starts inside or against a wormhole mouth", near.Message);
        // nothing with mass: nothing to solve
        Assert.Null(JuliaSolvedSpacetime.Solve([Ball(default, default)], 10, .1, new SolveOptions(64, 3, 3), null, default));
        // refused by the library: its message comes back as the exception's
        var bad = Assert.Throws<InvalidOperationException>(() => JuliaSolvedSpacetime.Solve([SolverGoldenTests.Hole("h", default, default, 1)], 10, .1, new SolveOptions(64, 3, 3), null, default, null, (JuliaBackend)7));
        Assert.Contains("no such backend", bad.Message);
        // a managed exception after Julia has started is still an exception (Julia's signal handlers are off)
        string? none = null;
        Assert.Throws<NullReferenceException>(() => none!.Length);
    }

    [Fact]
    public void ASolve_CanBeCancelled()
    {
        if (Missing) return;
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());
        Assert.Throws<OperationCanceledException>(() => JuliaSolvedSpacetime.Solve([SolverGoldenTests.Hole("h", default, default, 1)], 10, 5, new SolveOptions(64, 3, 3), progress, cts.Token));
    }
    sealed class SyncProgress(Action<(double, string)> f) : IProgress<(double, string)> { public void Report((double, string) v) => f(v); }

    [Fact]
    public void ARayThroughAMouth_IsCarriedAsHere()
    {
        if (Missing) return;
        // a header with nothing but two mouths, the second's frame turned
        float[] h = [1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0,
            -6, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0,
            6, .5f, 0, 1, 0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0];
        foreach (var (o, p0) in new[] { (new D3(.3, .2, -.1), new D3(.4, -.7, .2)), (new D3(-.5, .1, .6), new D3(-1, .2, .3)), (new D3(2, 0, 0), new D3(1, 0, 0)) })
        {
            D3 xa = new D3(-6, 0, 0) + o, pa = p0, xb = xa, pb = p0;
            Assert.Equal(SolvedSpacetime.CrossLight(ref xa, ref pa, h), JuliaSolver.Cross(ref xb, ref pb, h));
            Assert.True((xa - xb).Length < 1e-12 && (pa - pb).Length < 1e-12, $"{xa} {xb} {pa} {pb}");
        }
    }

    [Fact]
    public void AMouthsSpinMassMotionAndOffset_ReachTheJuliaSolver()
    {
        if (Missing) return;
        // stage 3 inputs pass the scene's checks for the Julia solver and arrive in the library: spin, mass, a time
        // offset, motion and turning are solved, each saying so in the notes
        // (an offset of half a second: light goes 5 in it, and the starting slice turns over 4 × that, which 80 holds)
        var w = WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2, offset: .5, mass: .2, spin: .3);
        using (var s = JuliaSolvedSpacetime.Solve([], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default, [w])!)
        {
            output.WriteLine(string.Join("\n", s.Notes));
            Assert.Contains(s.Notes, n => n.Contains("spinning mouths") || n.Contains("winding pair"));
            Assert.Contains(s.Notes, n => n.Contains("mass follows"));
            Assert.Contains(s.Notes, n => n.Contains("film seconds later"));
        }
        var moving = new DynamicWormhole
        {
            Id = "M", Name = "M", B = 2,
            A = new DynamicMouth { Free = true, X0 = new D3(-40, 0, 0), V0 = new D3(3, 0, 0), At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0) },
            // a mouth whose frame turns about z at 0.1 rad per film second
            Bm = new DynamicMouth { Free = true, X0 = new D3(40, 0, 0), At = t => new MouthFrame(new D3(Math.Cos(.1 * t), Math.Sin(.1 * t), 0), new D3(-Math.Sin(.1 * t), Math.Cos(.1 * t), 0), new D3(0, 0, 1), 0, 0) },
        };
        using (var m = JuliaSolvedSpacetime.Solve([], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default, [moving])!)
            Assert.Contains(m.Notes, n => n.Contains("mouth A starting at 0.3 c") && n.Contains("mouth B turning at 0.01 rad"));
    }

    [Fact]
    public void ASolvedDisk_Renders()
    {
        // a hole at 0.5 c with a disk the Julia solver solves as gas (edges 8 and 20 of its mass): the solve says so (it
        // is done in the hole's rest frame), the light data carry the gas (header [10]: 5 halves a node after the 40),
        // and the gas is where the disk is: densest about its pressure maximum, across the motion from where the hole
        // is at film end, and none far out
        if (Missing) return;
        var hole = new DynamicBody
        {
            Id = "h", Name = "h", Free = true, X0 = default, V0 = new D3(5, 0, 0),         // 0.5 c at light speed 10
            At = _ => new BodyState(1, 0, .5, new D3(0, 0, 1), new D3(1, 0, 0), default),
            Disk = new SolvedDisk(8, 20, 1e-6),
        };
        using var s = JuliaSolvedSpacetime.Solve([hole], 10, .3, SolveOptions.For(SolveQuality.Draft), null, default)!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}");
        Assert.Contains(s.Notes, n => n.Contains("solved accretion disk"));
        Assert.Contains(s.Notes, n => n.Contains("rest frame"));
        var (h, d) = s.LightData(.3);
        Assert.Equal(SolvedSpacetime.LightGas, (int)h[10]);
        var f = new float[SolvedSpacetime.LightFields + SolvedSpacetime.LightGas];
        var here = new D3(1.5, 0, 0);                                                      // the hole at film end
        double best = 0, at = 0;
        for (var r = 4.0; r <= 20; r += .5)
        {
            Assert.NotEqual(-2, SolvedSpacetime.SampleLight(here + new D3(0, r, 0), 3, h, d, f));
            if (f[SolvedSpacetime.LightFields] > best) { best = f[SolvedSpacetime.LightFields]; at = r; }
        }
        output.WriteLine($"densest gas across the motion: {best:0.000} at {at} from the hole");
        Assert.InRange(best, .5, 1.5);
        Assert.InRange(at, 8, 15);
        SolvedSpacetime.SampleLight(here + new D3(0, 40, 0), 3, h, d, f);
        Assert.True(f[SolvedSpacetime.LightFields] < .01, $"gas far out: {f[SolvedSpacetime.LightFields]}");
    }

    [Fact]
    public void AnOffsetWormhole_ShowsTheEarlierSide()
    {
        if (Missing) return;
        // mouth B's side is half a film second later than A's: at film time 1 a camera beside B, looking in, sees A's
        // side as it was at film time 0.5, so the latest slices its light needs are half a second (5 units) earlier
        // than those for a camera beside A
        var w = WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2, offset: .5);
        using var s = JuliaSolvedSpacetime.Solve([], 10, 1.2, SolveOptions.For(SolveQuality.Draft), null, default, [w])!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}");
        Assert.Contains(s.Notes, n => n.Contains("film seconds later"));
        static float Latest(float[] h) => h[SolvedSpacetime.LightHead + (int)h[1] - 1];
        var nearA = Latest(s.LightData(1, camera: new D3(-43, 0, 0)).Header);
        var nearB = Latest(s.LightData(1, camera: new D3(43, 0, 0)).Header);
        output.WriteLine($"latest slice: beside A {nearA}, beside B {nearB}");
        Assert.InRange(nearA - nearB, 4, 6);
        // and mouth B's entry carries the ramp the renderer converts film time with
        var h = s.LightData(1, camera: new D3(43, 0, 0)).Header;
        int ns = (int)h[0], nsl = (int)h[1], tn = (int)h[2], g = (int)h[8];
        var mo = SolvedSpacetime.LightHead + nsl + ns + tn + nsl * (2 + 8 * g);
        Assert.Equal(0f, h[mo + 15]);
        Assert.Equal(5f, h[mo + 16 + 15], 3);
    }

    [Fact]
    public void RaysThroughAMovingMouth_MatchTheEngineTier()
    {
        if (Missing) return;
        // mouth A moves at 0.05 c along y and turns at 0.05 rad per unit of time about z (light at 10 units per film
        // second). A camera 10 from where A is then, at film time 1.2 (solver time 12): its rays cross the mouth at about
        // solver time 2, and the engine tier is given mouth A as the solve has it at the slice there (it moves 0.02 while
        // the rays cross)
        static MouthFrame Turned(double t) => new(new D3(Math.Cos(.5 * t), Math.Sin(.5 * t), 0), new D3(-Math.Sin(.5 * t), Math.Cos(.5 * t), 0), new D3(0, 0, 1), 0, 0);
        var w = new DynamicWormhole
        {
            Id = "W", Name = "W", B = 2,
            A = new DynamicMouth { Free = true, X0 = new D3(-40, 0, 0), V0 = new D3(0, .5, 0), At = Turned },
            Bm = new DynamicMouth { Free = true, X0 = new D3(40, 0, 0), At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0) },
        };
        using var s = JuliaSolvedSpacetime.Solve([], 10, 1.2, SolveOptions.For(SolveQuality.Draft), null, default, [w])!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}");
        Assert.False(s.Crashed);
        var (h, d) = s.LightData(1.2, camera: new D3(-50, .1, 0));
        var (mat, st) = SolvedSpacetime.SliceMouths(h, SolvedSpacetime.SliceAt(h, 2));
        Assert.Equal(13, st);                                  // the mouths moved: the header gives them per slice
        MouthState M(int e) => new(new D3(h[e], h[e + 1], h[e + 2]), new D3(h[e + 4], h[e + 5], h[e + 6]), new D3(h[e + 7], h[e + 8], h[e + 9]), new D3(h[e + 10], h[e + 11], h[e + 12]), 0, 0, default);
        // with their velocities and turning, and the time they were there (on the camera's clock): the engine tier
        // follows a ray in a moving mouth's rest frame and turns the mouths' frames with the ray's time
        var (mv, _) = SolvedSpacetime.SliceMotion(h, SolvedSpacetime.SliceAt(h, 2));
        MouthState Moving(MouthState m, int e) => m with { V = new D3(h[e], h[e + 1], h[e + 2]), Turn = new D3(h[e + 3], h[e + 4], h[e + 5]) };
        var A = Moving(M(mat), mv); var B = Moving(M(mat + st), mv + 6);
        var epoch = h[SolvedSpacetime.LightHead + SolvedSpacetime.SliceAt(h, 2) - 1] - 12;
        Assert.Equal(.05, A.V.Y, 2); Assert.Equal(.05, A.Turn.Z, 3);
        output.WriteLine($"mouth A at solver time 2: {A.C}, x axis {A.Ex}");
        Assert.InRange(A.C.Y, .05, .15);                       // 0.05 c for 2 units of time
        Assert.InRange(Math.Atan2(A.Ex.Y, A.Ex.X), .07, .13);  // turned 0.05 rad per unit for 2
        var ws = new WormholeState[] { new("W", 2, 0, A, B, 0) };
        GravityBody[] none = [];
        var cam = A.C + new D3(-10, .4, .2); D3 fwd = (A.C - cam).Normalized, right = D3.Cross(fwd, new D3(0, 0, 1)).Normalized, up = D3.Cross(right, fwd);
        (h, d) = s.LightData(1.2, camera: cam);
        var (centre, escape) = Wormholes.EscapeSphere(ws, none, cam);
        var errs = new List<double>(); int through = 0, differ = 0, stopped = 0;
        for (var jy = 0; jy < 7; jy++) for (var ix = 0; ix < 12; ix++)
        {
            double sx = (ix + .5 - 6) / 6 * .2, sy = (jy + .5 - 3.5) / 3.5 * .12;
            var p = Wormholes.CameraRay(ws, none, cam, fwd, up, right, sx, sy);
            var r = Wormholes.Trace(ws, none, cam, p, 60000, escape, centre, new List<(D3, D3, int)>(), backward: true, epoch: epoch);
            var t = SolvedSpacetime.TraceLight(cam, p, 12, h, d, centre, escape);
            if (!r.Escaped || !t.Escaped) { stopped++; continue; }
            if (r.Crossings != t.Crossings) { differ++; continue; }
            if (t.Crossings > 0) through++;
            errs.Add(Math.Acos(Math.Clamp(D3.Dot((r.P * -1).Normalized, (t.P * -1).Normalized), -1, 1)) * 180 / Math.PI);
        }
        errs.Sort();
        output.WriteLine($"{errs.Count} rays ({through} through), {differ} grazing, {stopped} stopped; median {errs[errs.Count / 2]:0.000}°, worst {errs[^1]:0.000}°");
        Assert.True(through >= 15, $"rays should go through the wormhole: {through} did");
        // (measured at draft: median 1.22°, 90% 3.4°; without the turning 1.70° / 22.9°, without the velocity 3.53° / 8.3°;
        // shifting the engine's clock by ±0.5 makes it no better than 1.05°: what is left is the draft solve's moving
        // throat — the same rays through a still mouth agree to 0.37°)
        Assert.True(errs[errs.Count / 2] < 1.5, "median direction error under 1.5°");
        Assert.True(errs[errs.Count * 9 / 10] < 4, "90% of rays within 4°");
    }

    [Fact]
    public void TheCamerasPath_MeetsTheMouthsWhereTheSolveHasThem()
    {
        if (Missing) return;
        // mouth A moves at 0.3 c along y (light at 10 units per film second): by film time 0.5 it is 1.5 along. A camera
        // keyed to fly along x at y = 1.5 meets it there and goes through; against the mouths as the layers place them
        // (A still at y = 0, 1.5 away, outside its unit mid-throat sphere) it would fly past. (Solved for 0.8 s, 8 units
        // of time: a draft Ellis throat lives about 11.)
        var w = new DynamicWormhole
        {
            Id = "W", Name = "W", B = 2,
            A = new DynamicMouth { Free = true, X0 = new D3(-40, 0, 0), V0 = new D3(0, 3, 0), At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0) },
            Bm = new DynamicMouth { Free = true, X0 = new D3(40, 0, 0), At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0) },
        };
        using var s = JuliaSolvedSpacetime.Solve([], 10, .8, SolveOptions.For(SolveQuality.Draft), null, default, [w])!;
        Assert.False(s.Crashed);
        var ms = s.MouthsAt(.5)!;
        Assert.Equal(2, ms.Count);
        output.WriteLine($"mouth A at film time 0.5: {ms[0].C}, velocity {ms[0].V}");
        Assert.InRange(ms[0].C.Y, 1.3, 1.7); Assert.Equal(.3, ms[0].V.Y, 1); Assert.Equal(40, ms[1].C.X, 1);
        MouthState Still(D3 c) => new(c, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0, default);
        WormholeState[] now = [new("W", 2, 0, Still(new D3(-40, 0, 0)), Still(new D3(40, 0, 0)), 0)];
        System.Numerics.Vector3 Path(double t) => new((float)(-46 + 12 * t), 1.5f, 0);
        var past = Gravity.Track([], Path, .7, 10, true, now);
        var through = Gravity.Track([], Path, .7, 10, true, now, t => SolvedSpacetime.WithMouths(now, s.MouthsAt(t)));
        Assert.True(past.Carry.IsIdentity);
        Assert.False(through.Carry.IsIdentity);
    }

    [Fact]
    public void ASpinKeyedLater_IsSaidNotToBeFollowed_ByTheJuliaSolver()
    {
        DynamicMouth M(D3 x) => new() { Free = true, X0 = x, At = t => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), t > 1 ? .3 : .1, 0) };
        var w = new DynamicWormhole { Id = "W", Name = "W", B = 2, A = M(new D3(-40, 0, 0)), Bm = M(new D3(40, 0, 0)) };
        var (_, _, _, worms, said) = SolvedSpacetime.Prepare([], 10, 2, [w], julia: true)!.Value;
        Assert.Contains(said, n => n.Contains("mouth A's spin keyed after film time 0 is not followed"));
        Assert.Equal(.1, worms[0].Stage3[3]);              // the spin at film time 0 is what is solved
    }

    [Fact]
    public void TheCSharpSolver_RefusesASpinningMouth_NamingJulia()
    {
        var w = WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2, spin: .3);
        var e = Assert.Throws<InvalidOperationException>(() => SolvedSpacetime.Prepare([], 10, .05, [w]));
        Assert.Contains("a spinning mouth", e.Message);
        Assert.Contains("Julia solver", e.Message);
    }

    [Fact]
    public void RaysThroughEllis_MatchTheEngineTier()
    {
        if (Missing) return;
        using var s = JuliaSolvedSpacetime.Solve([], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default, [WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)])!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}");
        Assert.Equal(1, s.Wormholes);
        Assert.Equal(2, s.Throats[0][0].Radius, .02);
        LightThroughTests.RaysThroughEllis(s, output);
    }
}
