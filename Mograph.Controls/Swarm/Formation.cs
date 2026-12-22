using System.Text.Json.Nodes;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>The wormhole's formation (RHI-2169): the craft fly into a toroidal confinement array, hold and shape the
/// exotic matter, switch the field off together at <see cref="Release"/>, scatter outward, and take their edge support
/// stations as the mouth opens. Times are the formation take's own; the main film's timeline is unchanged.</summary>
public sealed class FormationSpec
{
    public double Arrive { get; init; } = 8;
    public double Settle { get; init; } = 16;
    public double Release { get; init; } = 22;
    public double Open { get; init; } = 26;
    public double Edge { get; init; } = 30;
    public double End { get; init; } = 36;
    /// <summary>Five nested tori: major radii (throat radii) and the ring tube's minor radius.</summary>
    public double Major0 { get; init; } = .25;
    public double MajorStep { get; init; } = .05;
    public double Minor { get; init; } = .05;
    public double Scatter { get; init; } = .15;
    public int Rings { get; init; } = 20;
    public int PerRing { get; init; } = 150;

    public JsonObject ToJson() => new()
    {
        ["arrive"] = Arrive, ["settle"] = Settle, ["release"] = Release, ["open"] = Open, ["edge"] = Edge, ["end"] = End,
        ["major0"] = Major0, ["majorStep"] = MajorStep, ["minor"] = Minor, ["scatter"] = Scatter, ["rings"] = Rings, ["perRing"] = PerRing,
    };

    public static FormationSpec FromJson(JsonNode n)
    {
        double D(string k, double d) => (double?)n[k] ?? d;
        return new FormationSpec
        {
            Arrive = D("arrive", 8), Settle = D("settle", 16), Release = D("release", 22), Open = D("open", 26), Edge = D("edge", 30), End = D("end", 36),
            Major0 = D("major0", .25), MajorStep = D("majorStep", .05), Minor = D("minor", .05), Scatter = D("scatter", .15),
            Rings = (int)D("rings", 20), PerRing = (int)D("perRing", 150),
        };
    }
}

/// <summary>
/// The formation's craft: a Dyson-like set of five nested toroidal rings of 150 craft each (20 rings, 3,000 craft) about
/// each mouth's centre, its axis along the mouth's spin axis. Before release they hold and shape the exotic matter; at
/// the release they fire outward to the same support stations the main film's layout uses (Ruling 48). The same process
/// runs at both mouths from the same clock.
/// </summary>
public sealed class FormationLayout
{
    public required FormationSpec Spec { get; init; }
    public required IReadOnlyList<Craft> Crafts { get; init; }         // at their torus stations
    public required IReadOnlyList<Craft> Edge { get; init; }           // the main film's support layout
    public required D3[] Torus { get; init; }                          // the confinement array
    public required D3[] Start { get; init; }                          // where the arrival begins
    public required D3[] Axis { get; init; }                           // the mouth's axis for each craft
    public required D3[] Centre { get; init; }                         // the mouth's centre for each craft
    public required D3[] Arc { get; init; }                            // the outward scatter's peak displacement

    public static FormationLayout Build(SwarmLayer l, WormholeState w, FormationSpec s)
    {
        if (l.Count != s.Rings * s.PerRing) throw new InvalidOperationException($"the formation has {s.Rings} × {s.PerRing} stations, not {l.Count} craft");
        var edge = SwarmPlan.Build(l, w, new D3(l.HeroX, l.HeroY, l.HeroZ));
        var torus = new D3[l.Count]; var start = new D3[l.Count]; var axis = new D3[l.Count]; var centre = new D3[l.Count]; var arc = new D3[l.Count]; var crafts = new Craft[l.Count];
        var minor = w.B * s.Minor;
        // each mouth gets half the rings, ordered by the support stations' azimuth so a ring is above its own edge
        // stations: the scatter opens outward, never through the mouth's centre (Ruling 48)
        for (var mouthIndex = 0; mouthIndex < 2; mouthIndex++)
        {
            var m = w.Mouth(mouthIndex);
            var order = Enumerable.Range(0, l.Count).Where(i => edge[i].Mouth == mouthIndex)
                .OrderBy(i => Math.Atan2(D3.Dot(edge[i].Station - m.C, m.Ey), D3.Dot(edge[i].Station - m.C, m.Ex))).ToList();
            if (order.Count != s.Rings / 2 * s.PerRing) throw new InvalidOperationException($"mouth {mouthIndex} has {order.Count} support stations, not {s.Rings / 2 * s.PerRing}");
            for (var rank = 0; rank < order.Count; rank++)
            {
                var i = order[rank]; var c = edge[i];
                var ringLocal = rank % (s.Rings / 2); var slot = rank / (s.Rings / 2);
                var nested = ringLocal / 2; var meridian = ringLocal % 2;
                var major = w.B * (s.Major0 + s.MajorStep * nested);
                var u = Math.Atan2(D3.Dot(c.Station - m.C, m.Ey), D3.Dot(c.Station - m.C, m.Ex));
                var v = Math.PI / 2 * meridian;
                var radial = (m.Ex * Math.Cos(u) + m.Ey * Math.Sin(u)).Normalized;
                torus[i] = m.C + radial * (major + minor * Math.Cos(v)) + m.Ez * (minor * Math.Sin(v));
                start[i] = torus[i] + radial * (w.B * 1.5) + m.Ez * (w.B * .4 * ((i % 3) - 1));
                axis[i] = m.Ez; centre[i] = m.C;
                crafts[i] = c with { Station = torus[i] };
            }
        }
        for (var i = 0; i < l.Count; i++)
        {
            var m = w.Mouth(edge[i].Mouth);
            var d = torus[i] - m.C; var radial = d - m.Ez * D3.Dot(d, m.Ez);
            arc[i] = radial.Normalized * (w.B * s.Scatter);
        }
        return new FormationLayout { Spec = s, Crafts = crafts, Edge = edge, Torus = torus, Start = start, Axis = axis, Centre = centre, Arc = arc };
    }

    static double Smooth(double u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    public D3 Position(int i, double t)
    {
        var s = Spec; var torus = Torus[i]; var final = Edge[i].Station;
        if (t < s.Arrive) return Lerp(Start[i], torus, Smooth(t / s.Arrive));
        if (t < s.Release) return torus;   // the bottle holds
        var u = Smooth((t - s.Release) / (s.Edge - s.Release));
        return Lerp(torus, final, u) + Arc[i] * Math.Sin(Math.PI * u);
    }

    static D3 Lerp(D3 a, D3 b, double u) => a + (b - a) * u;

    /// <summary>The craft at a film time: position, attitude and clip. The velocity comes from the path itself (a
    /// controlled, powered trajectory); the clip is a full-burn arrival, a charge while the bottle holds, a full-burn
    /// scatter at the release, and the brace once the craft is on its edge station.</summary>
    public CraftPose At(int i, double t, KeystoneChannels ch)
    {
        var s = Spec; var c = Crafts[i];
        D3 At(double tt) => Position(i, tt);
        var x = At(t); var h = 1.0 / 240;
        var v = (At(t + h) - At(t - h)) * (1 / (2 * h));
        D3 velDir = v.Length > 1e-12 ? v.Normalized : c.Nose;
        var axis = Axis[i];
        // up: the mouth axis, kept perpendicular to the nose
        var up = (axis - velDir * D3.Dot(axis, velDir));
        if (up.Length < 1e-9) up = D3.Cross(velDir, new D3(0, 0, 1));
        up = up.Normalized;
        string clip; double ct; D3 nose, upOut;
        if (t < s.Arrive) { clip = ClipSchedule.Escape; ct = .5 + t; nose = velDir; upOut = up; }
        else if (t < s.Settle) { clip = ClipSchedule.Brace; ct = 2 + (t - s.Arrive) / Math.Max(s.Settle - s.Arrive, 1e-6) * 2; nose = (Centre[i] - x).Normalized; upOut = up; }
        else if (t < s.Release) { clip = ClipSchedule.Brace; ct = 4.45; nose = (Centre[i] - x).Normalized; upOut = up; }
        else if (t < s.Edge) { clip = ClipSchedule.Escape; ct = .5 + (t - s.Release); nose = velDir; upOut = up; }
        else
        {
            // onto the edge stations already in the brace (2.2 s into the clip), not back at ignition: no plume pop
            var st = ClipSchedule.At(Edge[i], t, new SwarmTimeline(s.Edge - 2.2, s.End + 1000), ch);
            clip = st.Clip; ct = st.ClipTime; nose = Edge[i].Nose; upOut = Edge[i].Up;
        }
        return new CraftPose(new CraftSample(x, v, false), nose, upOut, new ClipState(clip, ct, ch.At(clip, ct)), false, t);
    }
}
