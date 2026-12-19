using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>Writes this solver's fields for the Julia port's comparison with it (julia/MographSolver/test/against_csharp.jl).
/// Does nothing unless MOGRAPH_DUMP_DIR names a directory; each scene goes to a directory of its own there, with what
/// the solve went on to measure in outcome.txt.</summary>
public class SolverDumpTests(ITestOutputHelper output)
{
    static readonly string? Root = Environment.GetEnvironmentVariable("MOGRAPH_DUMP_DIR");

    static readonly D3 LightCamera = new(0, -30, 5);

    void Dump(string name, DynamicBody[] bodies, double seconds, SolveOptions options, DynamicWormhole[]? wormholes = null)
    {
        if (string.IsNullOrEmpty(Root)) return;
        var dir = Path.Combine(Root, name);
        SolverDump.Dir = dir;
        try
        {
            var s = SolvedSpacetime.Solve(bodies, 10, seconds, options, null, default, wormholes)!;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var lines = new List<string> { $"crashed {s.Crashed}", string.Create(inv, $"hamstart {s.HamStart:R}"), string.Create(inv, $"hamend {s.HamEnd:R}"), string.Create(inv, $"endt {s.EndT:R}") };
            for (var b = 0; b < bodies.Length; b++)
                foreach (var f in new[] { .25, .5, .75, 1 })
                { var x = s.At(b, f * seconds).X; lines.Add(string.Create(inv, $"track {b} {f * seconds:R} {x.X:R} {x.Y:R} {x.Z:R}")); }
            for (var b = 0; b < s.Horizons.Count; b++) if (s.Horizons[b] is { } h) lines.Add(string.Create(inv, $"horizon {b} {h.Mass:R} {h.Spin:R} {h.MeanRadius:R}"));
            for (var w = 0; w < s.Throats.Length; w++)
                foreach (var q in s.Throats[w]) lines.Add(string.Create(inv, $"throat {w} {q.T:R} {q.Radius:R} {q.Lapse:R} {q.ExpansionOut:R} {q.ExpansionIn:R}"));
            lines.AddRange(s.Events.Select(e => "event " + e));
            lines.AddRange(s.Notes.Select(n => "note " + n));
            File.WriteAllLines(Path.Combine(dir, "outcome.txt"), lines);
            // the last slice as it was stored (level 0, then its boxes): the light data's blocks are worked out from these
            using (var f = File.Create(Path.Combine(dir, "snap_last.bin")))
                foreach (var block in new[] { s.Snaps[^1] }.Concat(s.BoxSnaps[^1].Select(b => b.Data))) f.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(block.AsSpan()));
            // the light data a render at the end reads (a few slices, to keep the file small), as seen from LightCamera
            var (lh, ld) = s.LightData(seconds, 6, LightCamera, bodies.Select(b => b.Id).ToList());
            File.WriteAllBytes(Path.Combine(dir, "light_header.bin"), System.Runtime.InteropServices.MemoryMarshal.AsBytes(lh.AsSpan()).ToArray());
            using (var f = File.Create(Path.Combine(dir, "light_data.bin")))
                for (long o = 0; o < ld.LongLength;) { var c = (int)Math.Min(ld.LongLength - o, 1 << 24); f.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ld.AsSpan((int)o, c))); o += c; }
            output.WriteLine(string.Join("\n", lines));
        }
        finally { SolverDump.Dir = null; }
    }

    /// <summary>A hole at rest under two levels of boxes (RefinedSolveTests' scene), for 5 M.</summary>
    [Fact] public void HoleAtRest() => Dump("rest", [SolverGoldenTests.Hole("h", default, default, 1)], .5, new SolveOptions(96, 6, 6, Levels: 2, BoxN: 32));

    /// <summary>Two unequal holes in orbit (SolverGoldenTests' scene, refined), for 5 M.</summary>
    [Fact] public void Orbit() => Dump("orbit", [SolverGoldenTests.Hole("a", new D3(3, 0, 0), new D3(0, .9, 0), 1, true), SolverGoldenTests.Hole("b", new D3(-3, 0, 0), new D3(0, -1.8, 0), .5, true)], .5, new SolveOptions(96, 6, 6, Levels: 2, BoxN: 32));

    /// <summary>A hole and a star far apart, each under its own boxes (RefinedSolveTests' scene): the fluid.</summary>
    [Fact] public void HoleAndStar() => Dump("star", [SolverGoldenTests.Hole("h", default, default, 1, true), SolverGoldenTests.Star("s", new D3(60, 0, 0), default, .2, 3)], .5, new SolveOptions(96, 6, 6, Levels: 3, BoxN: 32));

    /// <summary>A moving, spinning-free hole pair needs no more; a star in motion past a hole: the momentum constraint's solve.</summary>
    [Fact] public void MovingStar() => Dump("movingstar", [SolverGoldenTests.Hole("h", default, default, 1, true), SolverGoldenTests.Star("s", new D3(14, 0, 0), new D3(0, 2, 0), .2, 3)], .3, new SolveOptions(96, 6, 6, Levels: 2, BoxN: 32));

    static DynamicWormhole W => WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2);
    static SolveOptions Draft => new(96, 6, 7, 2, 32);

    /// <summary>A lone wormhole at rest (WormholeEvolutionTests' Ellis scene), for 3 units of time: the phantom field, the joins.</summary>
    [Fact] public void Ellis() => Dump("ellis", [], .3, Draft, [W]);

    /// <summary>A hole moving toward a mouth, 6 from it (WormholeEvolutionTests): starting data with a hole's images through the mouths.</summary>
    [Fact] public void HoleNearAWormhole() => Dump("holeworm", [SolverGoldenTests.Hole("h", new D3(-46, 0, 0), new D3(3, 0, 0), .3, true)], .1, Draft, [W]);

    /// <summary>The join cut by hand at t = 1 (WormholeEvolutionTests): each mouth goes on as a black hole.</summary>
    [Fact] public void CutJoin() => Dump("cut", [], .4, Draft with { SeverAt = 1 }, [W]);

    /// <summary>A body without mass through the wormhole (WormholeEvolutionTests' scene).</summary>
    [Fact] public void BallThrough() => Dump("ball", [new DynamicBody { Id = "ball", Name = "ball", Free = true, X0 = new D3(-43, .3, .15), V0 = new D3(5, 0, 0), At = _ => new BodyState(0, 0, .05, new D3(0, 0, 1), new D3(1, 0, 0), default) }], 1.2, Draft, [W]);

    /// <summary>One grid, no boxes (SolverGoldenTests' first scene).</summary>
    [Fact] public void OneGrid() => Dump("onegrid", [SolverGoldenTests.Hole("h", default, default, 1)], .4, new SolveOptions(64, 3, 3));
}
