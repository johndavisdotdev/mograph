using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>Ruling O2 (RHI-2166): the renderer's inputs at film times before 0. CPU only.</summary>
public class NegativeFilmTimeTests
{
    static string FilmV2([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));

    [Fact]
    public void History_BeforeZero_SpansSixHundredSeconds()
    {
        var root = JsonNode.Parse(File.ReadAllText(FilmV2()))!;
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        Assert.Empty(ProjectFile.Read(root, scene, anim).Problems);
        using var sim = new SceneSimulation(scene, anim);
        const double t = -100;
        scene.Time = t; anim.Apply(t, scene); sim.Apply(t);
        var d = new SceneCompiler().Compile(scene.Layers, scene.Camera, t, true, FrameRenderer.GravityFor(scene, false));
        Assert.True(d.HistK > 0, "no motion history before 0");
        var oldest = SceneCompiler.HistoryTime(d.HistK - 1, d.HistK, d.HistW, d.HistLead, t);
        Assert.InRange(t - oldest, 599.9, 600.1);
    }

    [Fact]
    public void CameraVelocity_BeforeZero_IsACentralDifference_AndUnchangedAtZero()
    {
        var scene = new HeadlessScene { LightSpeed = 10 };
        KerrCamera At(double t) => KerrCamera.Default with { Position = new Vec3(3 * t + t * t, 0, 0) };
        scene.CameraAt = At;
        var data = new SceneCompiler().Compile(scene.Layers, scene.Camera, 0, false, FrameRenderer.GravityFor(scene, false));
        scene.Time = -2; scene.Camera = At(-2);
        var u = FrameRenderer.Uniforms(scene, 8, 6, 10, data);
        Assert.Equal((3 + 2 * -2.0) / 10, u.U.X, 3);
        scene.Time = 0; scene.Camera = At(0);
        var e = 1.0 / 240;
        Assert.Equal((3 * e + e * e) / e / 10, FrameRenderer.Uniforms(scene, 8, 6, 10, data).U.X, 5);   // one-sided at 0, as before
    }

    /// <summary>A take's camera state before film time 0 samples the pose just before, not film time 0's.</summary>
    [Fact]
    public void TakeCameraState_BeforeZero_SamplesJustBefore()
    {
        var root = JsonNode.Parse(File.ReadAllText(FilmV2()))!;
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        Assert.Empty(ProjectFile.Read(root, scene, anim).Problems);
        using var sim = new SceneSimulation(scene, anim);
        const double t = -800, e = 1.0 / 240;
        var st = Takes.StateOf(anim, scene, "orbit", t);
        // (Assert.True: xunit's message for an unequal KerrCamera recurses without end)
        Assert.True(anim.CameraAt("orbit", t - e, scene.Camera) == st.Before, "Before is not the pose 1/240 s before");
    }
}
