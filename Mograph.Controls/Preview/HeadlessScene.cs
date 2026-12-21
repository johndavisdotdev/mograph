using System.Numerics;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview;

/// <summary>A scene with no window: the state <see cref="KerrPreview"/> keeps, as plain properties with its defaults.</summary>
public sealed class HeadlessScene : IRenderScene
{
    public KerrCamera Camera { get; set; } = KerrCamera.Default;
    public double Time { get; set; }
    public double Exposure { get; set; }
    public bool Grade { get; set; } = true;
    public bool ShowGuides { get; set; } = true;
    public bool FloatingOrigin { get; set; }
    public Swarm.SwarmRuntime? Swarm { get; set; }
    double _lightSpeed = RenderScene.DefaultLightSpeed;
    public double LightSpeed { get => _lightSpeed; set => _lightSpeed = RenderScene.ClampLightSpeed(value); }
    public bool RenderNumerical { get; set; }
    public int FieldResolution { get; set; } = 96;
    public LayerStack Layers { get; } = new();
    public CustomLayer? Spacetime => RenderScene.SpacetimeOf(Layers);
    public double Spin => RenderScene.SpinOf(Spacetime);

    public CameraPlace Place { get; set; } = CameraPlace.Outside;
    public IReadOnlyList<GravityBody> Bodies { get; set; } = [];

    public Func<double, KerrCamera>? CameraAt { get; set; }
    public Func<MeshLayer, double, Matrix4x4>? TransformAt { get; set; }
    public Func<MeshLayer, double, double, bool>? JumpedBetween { get; set; }
    public Func<double, IReadOnlyList<WormholeState>, IReadOnlyList<WormholeState>>? WormholesThen { get; set; }
    public Func<int, double, Crossing?>? CameraRides { get; set; }
    public Func<IDisposable>? HoldMotion { get; set; }
    public Func<double, (float[] Header, Half[] Data)?>? SolvedLight { get; set; }
    public Action<double>? Prepare { get; set; }
    public bool SolvedHoldsWormholes { get; set; }
    public D3 LightCamera { get; set; }
    public IReadOnlyList<string> LightBodyIds { get; set; } = [];
    public string MotionNote { get; set; } = "";
}
