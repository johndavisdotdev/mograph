using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>
/// Everything the swarm needs for a scene, made once and shared by every take: the asset, the craft and their stations,
/// the clip schedule's beats, the craft's tracks (cached, Ruling 18), and the wormhole as the simulation has it.
/// </summary>
public sealed class SwarmRuntime
{
    /// <summary>Ruling 7: the escape burn's proper acceleration at full burn (m/s²), radially outward from the craft's mouth.</summary>
    public const double EscapeAccel = .01;
    public const double MetresPerUnit = 847_500;
    /// <summary>Bump when the craft's physics changes (Dynamics, SwarmTracks, SwarmPlan): the cache key holds it in place of
    /// the build's id, so a rebuild for rendering does not run 3,000 geodesics again (Ruling 22).</summary>
    public const int PhysicsVersion = 5;

    public required SwarmLayer Layer { get; init; }
    public required KeystoneAsset Asset { get; init; }
    public required IReadOnlyList<Craft> Crafts { get; init; }
    public required SwarmTimeline Timeline { get; init; }
    public required SwarmTracks Tracks { get; init; }
    /// <summary>The wormhole the crews sit on, at a film time, as the simulation has it (mouths, throat, flux masses).</summary>
    public required Func<double, WormholeState> WormAt { get; init; }
    /// <summary>The local tide at a craft's station (world, units/s², and its torque about the craft's centre in craft
    /// axes, m²/s²): the gravity's difference across the craft, plus the mouth's own acceleration. Ruling 40 uses it for
    /// the station-keeping trims.</summary>
    public Func<Craft, double, (D3 Accel, D3 Torque)>? TideAt { get; init; }

    /// <summary>The key of the craft run's inputs: the project with its cameras, camera curves and exposures left out (they
    /// do not move a craft), the swarm layer's parameters and the physics version.</summary>
    public static string InputsKey(JsonNode project, SwarmLayer l)
    {
        var p = project.DeepClone().AsObject();
        p.Remove("cameras"); p.Remove("camera"); p.Remove("saved"); p.Remove("timeline");
        if (p["scene"] is JsonObject sc) sc.Remove("exposure");   // (the meter's probe projects differ only in exposure)
        if (p["animation"]?["curves"] is JsonArray curves)
            for (var i = curves.Count - 1; i >= 0; i--)
                if ((string?)curves[i]?["id"] is { } id && (id.StartsWith("cam.", StringComparison.Ordinal) || id == "exposure" || id.StartsWith("exposure.", StringComparison.Ordinal))) curves.RemoveAt(i);
        var sb = new StringBuilder();
        sb.Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.ToJsonString())))).Append('|').Append(PhysicsVersion);
        // craftSpan = 14 is v1's own span: the crews and the craft radius are then what the layer had before that parameter
        // existed, so an older cache key stays valid for v1 (Keystone v2 sets 211 and keys anew)
        foreach (var q in l.Params()) { if (q.Id == "craftSpan" && Math.Abs(l.CraftSpan - 14) < 1e-9) continue; sb.Append('|').Append(q.Id).Append('=').Append(q.Get().ToString("R")); }
        return sb.ToString();
    }

    public static string DefaultCacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies", "Mograph", "gargantua", "cache");

    /// <summary>The swarm layer's wormhole as the simulation has it at film time t (keyed mouths on their keys).</summary>
    internal static Func<double, WormholeState> Worm(SceneSimulation sim, SwarmLayer l)
    {
        var (_, worms, main, _) = sim.SwarmInputs();
        var wi = worms.FindIndex(w => w.Id == l.WormholeId);
        if (wi < 0) throw new InvalidOperationException($"the swarm's wormhole “{l.WormholeId}” is not in the simulation");
        var w = worms[wi];
        return t =>
        {
            MouthState M(int side)
            {
                var m = w.Mouth(side); var f = m.At(t);
                D3 c, v = default;
                if (main is not null && main.IndexOf(w.Id + (side == 0 ? "/a" : "/b")) is var i and >= 0) { var s = main.At(i, t); c = s.X; v = s.V * (1 / main.LightSpeed); }
                else c = m.Path?.Invoke(t) ?? m.X0;
                var ez = f.Ez.Normalized; var ex = (f.Ex - ez * D3.Dot(f.Ex, ez)).Normalized;
                return new MouthState(c, ex, D3.Cross(ez, ex), ez, f.Spin, main?.At(main.IndexOf(w.Id + (side == 0 ? "/a" : "/b")), t).Mass ?? f.Mass, v);
            }
            return new WormholeState(w.Id, w.BOf(t), w.LOf(t), M(0), M(1), main?.OffsetAt(wi, t) ?? w.OffsetOf(t));
        };
    }

    public static SwarmRuntime Build(SceneSimulation sim, SwarmLayer l, string inputsKey, string? cacheDir, IProgress<double>? progress = null)
    {
        var asset = KeystoneAsset.Load(Path.Combine(l.AssetDir, "keystone.glb"), Path.Combine(l.AssetDir, "keystone_channels.json"));
        var wormAt = Worm(sim, l);
        var w0 = wormAt(l.FreeFrom);
        var crafts = SwarmPlan.Build(l, w0, new D3(l.HeroX, l.HeroY, l.HeroZ));
        var k = new SwarmTimeline(l.Arrive, l.Collapse);
        var ch = asset.Channels;
        // Ruling 7: from the collapse, the burn channel × 0.01 m/s², radially outward from the craft's own mouth
        var radial = crafts.Select(c => (c.Station - w0.Mouth(c.Mouth).C).Normalized * (EscapeAccel / MetresPerUnit)).ToArray();
        D3 Thrust(int i, double t) => t < k.Collapse ? default : radial[i] * ClipSchedule.At(crafts[i], t, k, ch).Ch.Burn;
        var tracks = SwarmTracks.LoadOrRun(sim, crafts, new SwarmWindow(l.FreeFrom, l.FreeTo), Thrust, cacheDir, inputsKey, progress, asset.SpanMetres * l.CraftScale / 2);
        var (bodies, worms, main, _) = sim.SwarmInputs();
        var src = new List<(DynamicBody B, double M)> ();
        foreach (var b in bodies) src.Add((b, 0));
        var wormList = worms;
        D3 Field(double t, D3 p)
        {
            var g = new D3();
            foreach (var (b, _) in src)
            {
                var x = b.Path is { } path ? path(t) : main is not null && main.IndexOf(b.Id) is var i and >= 0 ? main.At(i, t).X : b.X0;
                var M = b.At(t).Mass; if (M == 0) continue;
                var d = x - p; var r2 = D3.Dot(d, d) + 1e-12;
                g += d * (M / (r2 * Math.Sqrt(r2)));
            }
            foreach (var w in wormList)
                for (var sd = 0; sd < 2; sd++)
                {
                    var id = w.Id + (sd == 0 ? "/a" : "/b"); var m = w.Mouth(sd);
                    var x = main is not null && main.IndexOf(id) is var i and >= 0 ? main.At(i, t).X : m.Path?.Invoke(t) ?? m.X0;
                    var M = main is not null && main.IndexOf(id) is var j and >= 0 ? main.At(j, t).Mass : m.At(t).Mass;
                    if (M == 0) continue;
                    var d = x - p; var r2 = D3.Dot(d, d) + 1e-12;
                    g += d * (M / (r2 * Math.Sqrt(r2)));
                }
            return g;
        }
        (D3 Accel, D3 Torque) Tide(Craft cr, double t)
        {
            var w = wormAt(t); var mouth = w.Mouth(cr.Mouth);
            var psi = SwarmPlan.Psi(w, (cr.Station - mouth.C).Length);
            var mpu = MetresPerUnit / psi;
            var e1 = D3.Cross(cr.Up, cr.Nose).Normalized; var ax = new[] { cr.Nose, cr.Up, e1 };
            var lever = Math.Max(4, asset.SpanMetres / 2);
            D3 FieldC(D3 p) => Field(t, p) * mpu;
            var gHere = FieldC(cr.Station); var gMouth = FieldC(mouth.C);
            var dt = 1.0 / 240;
            var mouthAcc = (wormAt(t + dt).Mouth(cr.Mouth).C - wormAt(t).Mouth(cr.Mouth).C * 2 + wormAt(t - dt).Mouth(cr.Mouth).C) * (1 / (dt * dt));
            var ext = gHere - gMouth + mouthAcc * mpu;
            var tau = new D3();
            foreach (var e in ax)
            {
                var off = e * (lever / mpu);
                var d = (FieldC(cr.Station + off) - FieldC(cr.Station - off)) * .5;
                tau += D3.Cross(e * lever, d);
            }
            D3 Craft(D3 v) => new(D3.Dot(v, e1), D3.Dot(v, cr.Up), D3.Dot(v, cr.Nose));
            return (Craft(ext), Craft(tau));
        }
        return new SwarmRuntime { Layer = l, Asset = asset, Crafts = crafts, Timeline = k, Tracks = tracks, WormAt = wormAt, TideAt = Tide };
    }
}
