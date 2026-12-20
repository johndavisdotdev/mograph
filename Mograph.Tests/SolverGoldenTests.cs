using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>What the field-equation solver gives on small grids, pinned: these exist to detect change while the solver
/// is rebuilt around refinement boxes. The expected values were captured from the solver before that work began.</summary>
public class SolverGoldenTests(ITestOutputHelper output)
{
    internal static DynamicBody Hole(string id, D3 x, D3 v, double mass, bool free = false) => new()
    {
        Id = id, Name = id, Free = free, X0 = x, V0 = v, Path = free ? null : t => x + v * t,
        At = _ => new BodyState(mass, 0, .5 * mass, new D3(0, 0, 1), new D3(1, 0, 0), default),
    };

    internal static DynamicBody Star(string id, D3 x, D3 v, double mass, double radius) => new()
    {
        Id = id, Name = id, Free = true, X0 = x, V0 = v,
        At = _ => new BodyState(mass, 0, radius, new D3(0, 0, 1), new D3(1, 0, 0), default),
    };

    [Fact]
    public void OneHole_SmallGrid_IsAsBefore()
    {
        var s = TestSolver.Solve([Hole("h", default, default, 1)], 10, .4, new SolveOptions(64, 3, 3), null, default)!;
        output.WriteLine($"{s.HamStart:R} {s.HamEnd:R} {s.EndT:R} {s.At(0, .4).X}");
        Assert.False(s.Crashed);
        // The pins detect any change in the solver written here (1e-5). The Julia solver rounds differently, and the
        // constraint is what is left of terms that cancel: it is held to 1e-4 (measured: 2.8e-5 and 2.4e-5 away).
        var pin = TestSolver.Julia ? 1e-4 : 1e-5;
        Assert.Equal(GoldenOne.HamStart, s.HamStart, GoldenOne.HamStart * pin);
        Assert.Equal(GoldenOne.HamEnd, s.HamEnd, GoldenOne.HamEnd * pin);
        Assert.Equal(GoldenOne.EndT, s.EndT, 1e-9);
        Assert.True((s.At(0, .4).X - GoldenOne.X).Length < 1e-6, $"{s.At(0, .4).X}");
    }

    [Fact]
    public void TwoHoles_SmallGrid_IsAsBefore()
    {
        var s = TestSolver.Solve([Hole("a", new D3(3, 0, 0), new D3(0, .9, 0), 1, true), Hole("b", new D3(-3, 0, 0), new D3(0, -1.8, 0), .5, true)],
            10, .4, new SolveOptions(64, 3, 3), null, default)!;
        output.WriteLine($"{s.HamStart:R} {s.HamEnd:R} {s.At(0, .4).X.X:R} {s.At(0, .4).X.Y:R} {s.At(1, .4).X.X:R} {s.At(1, .4).X.Y:R}");
        Assert.False(s.Crashed);
        Assert.Equal(GoldenTwo.HamEnd, s.HamEnd, GoldenTwo.HamEnd * 1e-5);
        Assert.True((s.At(0, .4).X - GoldenTwo.A).Length < 5e-6, $"{s.At(0, .4).X}");
        Assert.True((s.At(1, .4).X - GoldenTwo.B).Length < 5e-6, $"{s.At(1, .4).X}");
    }

    internal static class GoldenOne
    {
        public const double HamStart = 0.0005907141606451386, HamEnd = 0.0019313191182347472, EndT = 3.9999999999999996;
        public static readonly D3 X = new(-9.27276939313324E-09, -2.1480777230052283E-09, -4.274834115164382E-09);
    }
    static class GoldenTwo
    {
        public const double HamEnd = 0.004159051360642363;
        public static readonly D3 A = new(2.977285177880785, 0.07278788574793237, 0), B = new(-2.990052286463326, -0.09203835933705967, 0);
    }
}
