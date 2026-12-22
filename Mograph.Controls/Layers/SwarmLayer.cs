namespace Mograph.Controls.Layers;

/// <summary>
/// The Keystone swarm (G15, RHI-2147): about 3,000 small craft in crews on both mouths of a wormhole. The layer draws
/// nothing by itself; it carries the swarm's parameters: the asset folder (keystone.glb and keystone_channels.json), the
/// wormhole it holds open, how many craft in how many crews, the placement's seed, and the hero's station (world, the
/// swarm camera's subject). The craft are placed by <see cref="Swarm.SwarmPlan"/>, scheduled by
/// <see cref="Swarm.ClipSchedule"/> and moved by <see cref="Swarm.SwarmTracks"/>.
/// </summary>
public sealed class SwarmLayer : Layer
{
    public override string KindLabel => "Swarm";
    public override string Glyph => "⁂";

    /// <summary>The asset folder: keystone.glb and keystone_channels.json.</summary>
    public string AssetDir { get; set; } = "";
    /// <summary>The wormhole layer whose mouths the crews sit on.</summary>
    public string? WormholeId { get; set; }

    int _count = 3000, _seed = 15, _crews = 460, _patchCrews;
    double _scale = 1, _patchKm = 12, _span = 14;
    /// <summary>Ruling 38: how much larger than life every craft is drawn (its mesh, plumes and shell; an art-directed
    /// exception to its 14 m, as the collapse is). The craft's motion does not depend on it: they are test bodies.</summary>
    public double CraftScale { get => _scale; set { _scale = Math.Max(1e-3, value); Touch(LayerChange.Structure); } }
    /// <summary>Ruling 2 (amended): crews of mouth B packed in a patch of this radius (km, proper) about the hero station;
    /// 0: none (every crew on the lattice).</summary>
    public int PatchCrews { get => _patchCrews; set { _patchCrews = Math.Max(0, value); Touch(LayerChange.Structure); } }
    public double PatchKm { get => _patchKm; set { _patchKm = Math.Max(.1, value); Touch(LayerChange.Structure); } }
    /// <summary>The craft's own longest extent (m), for the crew spacing (Ruling 2): 14 for Keystone v1, 211 for v2.</summary>
    public double CraftSpan { get => _span; set { _span = Math.Max(.01, value); Touch(LayerChange.Structure); } }
    /// <summary>The hero craft's close passes (Ruling 46). They are extra to the 3,000 dynamics craft, drawn only while a
    /// pass lasts; the layer's own trajectories, not the swarm's tracks.</summary>
    public List<Swarm.SwarmFlyby> Flybys { get; set; } = [];
    /// <summary>The wormhole-formation choreography (RHI-2169); null: the ordinary swarm layout and dynamics.</summary>
    public Swarm.FormationSpec? Formation { get; set; }
    public int Count { get => _count; set { _count = Math.Max(0, value); Touch(LayerChange.Structure); } }
    public int Seed { get => _seed; set { _seed = value; Touch(LayerChange.Structure); } }
    public int Crews { get => _crews; set { _crews = Math.Max(2, value); Touch(LayerChange.Structure); } }
    /// <summary>The hero's station (world units): mouth B's crew nearest it is moved onto it, and its hero is craft 0.</summary>
    public double HeroX { get; set; }
    public double HeroY { get; set; }
    public double HeroZ { get; set; }
    /// <summary>The film's beats the swarm keeps (film seconds): the trip's arrival (the brace begins), the collapse key
    /// (the escape burn), and the window in which the craft are free bodies (Ruling 8: enterA − 1 to flat + 2).</summary>
    public double Arrive { get; set; }
    public double Collapse { get; set; }
    public double FreeFrom { get; set; }
    public double FreeTo { get; set; }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        yield return P("count", "Craft", "Swarm", () => Count, v => Count = (int)Math.Round(v), 0, 10000, format: "0");
        yield return P("crews", "Crews", "Swarm", () => Crews, v => Crews = (int)Math.Round(v), 2, 2000, format: "0");
        yield return P("seed", "Seed", "Swarm", () => Seed, v => Seed = (int)Math.Round(v), 0, 1000000, format: "0");
        yield return P("hx", "Hero station x", "Swarm", () => HeroX, v => { HeroX = v; Touch(LayerChange.Structure); }, -1e6, 1e6, format: "0.000000");
        yield return P("hy", "Hero station y", "Swarm", () => HeroY, v => { HeroY = v; Touch(LayerChange.Structure); }, -1e6, 1e6, format: "0.000000");
        yield return P("hz", "Hero station z", "Swarm", () => HeroZ, v => { HeroZ = v; Touch(LayerChange.Structure); }, -1e6, 1e6, format: "0.000000");
        yield return P("arrive", "Brace from", "Swarm", () => Arrive, v => { Arrive = v; Touch(LayerChange.Structure); }, 0, 1e5, "s", format: "0.000000");
        yield return P("collapse", "Escape at", "Swarm", () => Collapse, v => { Collapse = v; Touch(LayerChange.Structure); }, 0, 1e5, "s", format: "0.000000");
        yield return P("free", "Free from", "Swarm", () => FreeFrom, v => { FreeFrom = v; Touch(LayerChange.Structure); }, 0, 1e5, "s", format: "0.000000");
        yield return P("freeTo", "Free to", "Swarm", () => FreeTo, v => { FreeTo = v; Touch(LayerChange.Structure); }, 0, 1e5, "s", format: "0.000000");
        yield return P("craftScale", "Craft scale", "Swarm", () => CraftScale, v => CraftScale = v, .001, 1000, "×", format: "0.###");
        yield return P("patchCrews", "Patch crews", "Swarm", () => PatchCrews, v => PatchCrews = (int)Math.Round(v), 0, 1000, format: "0");
        yield return P("patchKm", "Patch radius", "Swarm", () => PatchKm, v => PatchKm = v, .1, 10000, "km", format: "0.###");
        yield return P("craftSpan", "Craft span", "Swarm", () => CraftSpan, v => CraftSpan = v, .01, 10000, "m", format: "0.###");
    }
}
