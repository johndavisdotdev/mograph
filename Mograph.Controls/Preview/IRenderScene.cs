using System.Numerics;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview;

/// <summary>
/// The scene state a frame is made from, and that the animation and the simulation write: the camera, film time,
/// render settings, layers, and the callbacks that give motion over time. The on-screen preview
/// (<see cref="KerrPreview"/>) and a scene with no window (<see cref="HeadlessScene"/>) both carry it, so the app and the
/// console app render, animate and simulate through the same code.
/// </summary>
public interface IRenderScene
{
    KerrCamera Camera { get; set; }
    /// <summary>Film time in seconds.</summary>
    double Time { get; set; }
    /// <summary>Stops of exposure.</summary>
    double Exposure { get; set; }
    bool Grade { get; set; }
    /// <summary>Draw the editor's ground grid.</summary>
    bool ShowGuides { get; set; }
    /// <summary>The camera has a floating origin (Ruling 10): every position the GPU reads is made relative to it, in
    /// double. Set from the active camera by <see cref="Animation.SceneAnimation.Apply"/>.</summary>
    bool FloatingOrigin { get; set; }
    /// <summary>The Keystone swarm to draw (RHI-2147), made once for the scene by its runner; null: none.</summary>
    Swarm.SwarmRuntime? Swarm { get; set; }
    /// <summary>Scene units per film second; always finite, clamped to [0.5, 1e6] when set (see <see cref="RenderScene.ClampLightSpeed"/>).</summary>
    double LightSpeed { get; set; }
    /// <summary>Final renders solve the field equations numerically instead of superposing the bodies.</summary>
    bool RenderNumerical { get; set; }
    /// <summary>Field grid nodes per side for the numerical solve.</summary>
    int FieldResolution { get; set; }
    LayerStack Layers { get; }
    /// <summary>The visible spacetime layer that bends the rays, or null.</summary>
    CustomLayer? Spacetime { get; }
    /// <summary>The spacetime's spin a/M (0 without one).</summary>
    double Spin { get; }

    /// <summary>Where the camera is in the extended spacetime, from its path so far (set by every compile).</summary>
    CameraPlace Place { get; set; }
    /// <summary>The massive bodies as last compiled.</summary>
    IReadOnlyList<GravityBody> Bodies { get; set; }

    /// <summary>The camera at another film time (its animation), for its velocity and worldline; null when it is not animated.</summary>
    Func<double, KerrCamera>? CameraAt { get; set; }
    /// <summary>A mesh's object-to-world at another film time, for what each ray sees of it.</summary>
    Func<MeshLayer, double, Matrix4x4>? TransformAt { get; set; }
    /// <summary>Whether a mesh went through a wormhole between two film times.</summary>
    Func<MeshLayer, double, double, bool>? JumpedBetween { get; set; }
    /// <summary>When the camera rides a body: that body's n-th wormhole crossing, given the film time the camera's path
    /// made its own n-th (see <see cref="Gravity.Track"/>); null when it rides nothing.</summary>
    Func<int, double, Crossing?>? CameraRides { get; set; }
    /// <summary>Hold the motion's inputs as they are for a while (the simulation then skips checking them for a change at
    /// every call): a frame holds them while it walks the camera's path, thousands of calls during which nothing is
    /// edited. Dispose the result to let go. Null when nothing simulates the scene.</summary>
    Func<IDisposable>? HoldMotion { get; set; }
    /// <summary>The wormholes as they were at an earlier film time; null: as they are now.</summary>
    Func<double, IReadOnlyList<WormholeState>, IReadOnlyList<WormholeState>>? WormholesThen { get; set; }
    /// <summary>The solved spacetime's light data at a film time, when a solve is current.</summary>
    Func<double, (float[] Header, Half[] Data)?>? SolvedLight { get; set; }
    /// <summary>Called before each frame is compiled, with its film time (the simulation places the free meshes).</summary>
    Action<double>? Prepare { get; set; }
    /// <summary>The solved spacetime holds the scene's wormholes (so final renders may use its light paths with them).</summary>
    bool SolvedHoldsWormholes { get; set; }
    /// <summary>Where the camera was when the solved light was last asked for.</summary>
    D3 LightCamera { get; set; }
    /// <summary>The compiled scene's bodies, in the order the kernel indexes them.</summary>
    IReadOnlyList<string> LightBodyIds { get; set; }
    /// <summary>A line about the free-fall simulation for a status bar.</summary>
    string MotionNote { get; set; }
}

/// <summary>What every <see cref="IRenderScene"/> works out the same way.</summary>
public static class RenderScene
{
    public const double DefaultLightSpeed = 10;

    /// <summary>Light speed as the scene keeps it: at least 0.5, at most 1e6, and 10 for anything not finite.</summary>
    public static double ClampLightSpeed(double v) => double.IsFinite(v) ? Math.Clamp(v, .5, 1e6) : DefaultLightSpeed;

    /// <summary>The visible spacetime layer that bends the rays, or null for the flat scene.</summary>
    public static CustomLayer? SpacetimeOf(LayerStack layers) => layers.Items.OfType<CustomLayer>().FirstOrDefault(c => c.Visible && c.HasSpacetime);

    /// <summary>A spacetime's spin parameter a/M (0 without one), kept off the extreme.</summary>
    public static double SpinOf(CustomLayer? spacetime) => Math.Clamp(spacetime?.Fields.FirstOrDefault(f => f.Name == "spin")?.Values[0] ?? 0, 0, .998);
}
