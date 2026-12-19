using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;

namespace Mograph.Tests;

/// <summary>
/// The solver the outcome tests run on: the one written here, or with MOGRAPH_TEST_SOLVER=julia the Julia library
/// (the same scenes, the same checks, the same tolerances: the design's Level D).
/// </summary>
internal static class TestSolver
{
    public static bool Julia => string.Equals(Environment.GetEnvironmentVariable("MOGRAPH_TEST_SOLVER"), "julia", StringComparison.OrdinalIgnoreCase);

    public static ISolveRecord? Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions quality,
        IProgress<(double Fraction, string Note)>? progress, CancellationToken ct, IReadOnlyList<DynamicWormhole>? wormholes = null) =>
        Julia ? Saved(JuliaSolvedSpacetime.Solve(bodies, lightSpeed, filmSeconds, quality, progress, ct, wormholes))
              : SolvedSpacetime.Solve(bodies, lightSpeed, filmSeconds, quality, progress, ct, wormholes);

    /// <summary>With MOGRAPH_SAVE_SOLVE=FILE, a Julia solve is saved there too (the last one a run makes), to look at or
    /// render from again without solving.</summary>
    static JuliaSolvedSpacetime? Saved(JuliaSolvedSpacetime? s)
    {
        if (s is not null && Environment.GetEnvironmentVariable("MOGRAPH_SAVE_SOLVE") is { Length: > 0 } path) s.Save(path);
        return s;
    }
}
