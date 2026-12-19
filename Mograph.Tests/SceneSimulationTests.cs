using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>Free fall, keyed motion and the solve bookkeeping run on a scene with no window.</summary>
public class SceneSimulationTests
{
    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim) Open(string golden)
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var load = ProjectFile.Read(JsonNode.Parse(File.ReadAllText(Golden.Project(golden)))!, scene, anim);
        Assert.Empty(load.Problems);
        return (scene, anim, new SceneSimulation(scene, anim));
    }

    static List<MeshLayer> Meshes(IRenderScene s) => s.Layers.Items.OfType<MeshLayer>().ToList();

    [Fact]
    public void Falling_TheTwoSpheresMoveTowardEachOther()
    {
        var (scene, _, _) = Open("falling");
        var (left, right) = (Meshes(scene)[0], Meshes(scene)[1]);

        scene.Prepare!(0);   // the simulation placed itself in the scene's Prepare
        var (l0, r0) = (left.SimTranslate!.Value, right.SimTranslate!.Value);
        scene.Prepare(3);
        var (l3, r3) = (left.SimTranslate!.Value, right.SimTranslate!.Value);

        Assert.Equal(-5, l0.X, 4); Assert.Equal(5, r0.X, 4);
        Assert.True(r3.X - l3.X < r0.X - l0.X - 1e-3, $"apart {r0.X - l0.X} at 0 s, {r3.X - l3.X} at 3 s");
        // and they coast on their starting velocities, ±0.6 units/s along y
        Assert.InRange(l3.Y, 1.5, 2.1); Assert.InRange(r3.Y, -2.1, -1.5);
        Assert.Equal("2 in free fall", scene.MotionNote);
    }

    [Fact]
    public void LoneRestingMass_StaysPut()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var ball = new MeshLayer(MeshImporter.Import("primitive:sphere")) { Id = "ball0001", Name = "Ball", Motion = MeshMotion.Free };
        foreach (var (id, v) in new[] { ("tx", 2.0), ("ty", 3.0), ("tz", 4.0), ("mass", 1.0) }) ball.Params().First(p => p.Id == id).Set(v);
        scene.Layers.Add(ball); anim.SyncLayer(ball);
        var sim = new SceneSimulation(scene, anim);

        sim.Apply(0); var p0 = ball.SimTranslate!.Value;
        sim.Apply(5); var p5 = ball.SimTranslate!.Value;

        Assert.Equal(2, p0.X, 4); Assert.Equal(3, p0.Y, 4); Assert.Equal(4, p0.Z, 4);
        Assert.True((p5 - p0).Length() < 1e-6, $"moved {(p5 - p0).Length()}");
    }

    [Fact]
    public async Task EditingAMass_MakesTheSolveOutOfDate()
    {
        var (scene, _, sim) = Open("falling");
        sim.RunSolver = job => new StandInSolve(job.Bodies);

        var result = await sim.SolveAsync(SolveQuality.Draft, null, CancellationToken.None);
        sim.Apply(0);

        Assert.True(result.Ok, result.Message);
        Assert.True(sim.SolvedCurrent);
        Assert.Equal("solved spacetime", scene.MotionNote);
        Assert.NotNull(scene.SolvedLight);

        Meshes(scene)[0].Params().First(p => p.Id == "mass").Set(.3);
        sim.Apply(0);

        Assert.False(sim.SolvedCurrent);
        Assert.Equal("2 in free fall", scene.MotionNote);
    }

    [Fact]
    public async Task MissingSolverLibrary_FailsTheSolveWithAReason()
    {
        var (_, _, sim) = Open("falling");
        sim.Kind = SolverKind.Julia;
        sim.JuliaLibrary = () => null;

        var result = await sim.SolveAsync(SolveQuality.Draft, null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Null(result.Solved);
        Assert.Contains("library", result.Message);
        Assert.Contains("julia/build.jl", result.Message);
        Assert.Contains("MOGRAPH_JULIA_LIB", result.Message);
        Assert.False(sim.SolvedCurrent);
    }

    [Fact]
    public async Task NoMassAndNoWormhole_IsNothingToSolve()
    {
        var scene = new HeadlessScene(); scene.Layers.Add(new StarFieldLayer { Id = "star0001", Name = "Stars" });
        var sim = new SceneSimulation(scene, new SceneAnimation());

        var result = await sim.SolveAsync(SolveQuality.Draft, null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("Nothing to solve", result.Message);
    }

    [Fact]
    public void Wiring_GivesTheSceneACameraPathAndClampsTheSpan()
    {
        var scene = new HeadlessScene { Camera = new KerrCamera(new Vec3(1, 2, 3), 10, 0, 0, 50) };
        var sim = new SceneSimulation(scene, new SceneAnimation());

        Assert.Equal(scene.Camera, scene.CameraAt!(7));   // never null: unkeyed, the camera stays where it is
        Assert.NotNull(scene.TransformAt); Assert.NotNull(scene.JumpedBetween); Assert.NotNull(scene.SolvedLight);
        sim.SolveSpan = .2; Assert.Equal(1, sim.SolveSpan);
        sim.SolveSpan = 1e6; Assert.Equal(FilmClock.Duration, sim.SolveSpan);
    }

    /// <summary>A finished solve that holds every body where it started, so the bookkeeping can be tested without
    /// running the field equations.</summary>
    sealed class StandInSolve(IReadOnlyList<DynamicBody> bodies) : ISolvedSpacetime
    {
        public int IndexOf(string id) => bodies.ToList().FindIndex(b => b.Id == id);
        public BodySample At(int body, double t) => new(bodies[body].X0, default, 1, t, false);
        public List<string> Events { get; } = [];
        public bool Stalled => false;
        public double LightSpeed => 10;
        public string Summary => "stand-in";
        public IReadOnlyList<string> Notes => [];
        public bool Crashed => false;
        public double EndT => 0;
        public int Wormholes => 0;
        public (float[] Header, Half[] Data) LightData(double t, int maxSlices = 96, D3? camera = null, IReadOnlyList<string>? bodyIds = null) => throw new NotSupportedException();
    }
}
