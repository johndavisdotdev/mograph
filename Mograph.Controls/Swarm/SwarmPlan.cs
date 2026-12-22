using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>One craft: its crew, mouth (0 = A, 1 = B), whether it leads the crew, its station (world, on the mouth's side
/// of mid-throat), its attitude (nose radially outward, engines towards the throat; up ⟂ nose) and its clip phases.</summary>
public sealed record Craft(int Id, int Crew, int Mouth, bool Hero, D3 Station, D3 Nose, D3 Up, double PhaseIdle, double PhaseBrace, bool Patch = false);

/// <summary>
/// Where the swarm's craft sit (Rulings 2–5). The crews' centres are a Fibonacci lattice on each mouth's mid-throat
/// sphere (half the crews each), jittered by ±15 % of the spacing; each crew is a hero and 4–8 wingmen, trimmed so the
/// total is the layer's count. Wingmen are 0.2–5 km (proper, log-uniform) from their hero; every craft is 0.3–5 km
/// (proper) above mid-throat. Outside a mouth space is conformally flat (ψ = 1 + b²/4ρ²), so a proper length is ψ × the
/// coordinate one. Mouth B's crew nearest the hero station is moved onto it, and its hero is craft 0.
/// </summary>
public static class SwarmPlan
{
    public const double UnitKm = 847.5;
    public const double MinHeightKm = .3, MaxHeightKm = 5, MinWingKm = .2, MaxWingKm = 5, Jitter = .15, MaxTiltDeg = 5;
    public const int MinWing = 4, MaxWing = 8;
    /// <summary>Ruling 2 (amended): a patch crew's wingmen are 0.5–2 km (proper, log-uniform) from their hero.</summary>
    public const double PatchMinWingKm = .5, PatchMaxWingKm = 2;
    /// <summary>No two craft closer than this many drawn half-spans (7 m × the craft scale) apart, proper (Ruling 38).</summary>
    public const double MinSeparationSpans = 3;

    /// <summary>The coordinate radius from a mouth's centre at proper height h above mid-throat (throat length 0:
    /// mid-throat is the mouth's surface, s = ρ − b²/4ρ).</summary>
    public static double RhoAtHeight(WormholeState w, double h)
    {
        if (w.L > 0) throw new ArgumentException("the swarm is placed on a wormhole whose throat has no length yet (Ruling 3)");
        return (h + Math.Sqrt(h * h + w.B * w.B)) / 2;
    }

    /// <summary>The conformal factor ψ at coordinate radius ρ outside a mouth: proper lengths are ψ × coordinate ones.</summary>
    public static double Psi(WormholeState w, double rho) => Wormholes.Chart(w, Math.Max(rho, w.Rho0), false).A;

    public static IReadOnlyList<Craft> Build(SwarmLayer l, WormholeState w, D3 heroStation)
    {
        var rnd = new Random(l.Seed);
        var perMouth = new[] { l.Crews / 2, l.Crews - l.Crews / 2 };
        double U(double a, double b) => a + (b - a) * rnd.NextDouble();
        double LogU(double a, double b) => Math.Exp(U(Math.Log(a), Math.Log(b)));
        static (D3 E1, D3 E2) Tangents(D3 n)
        {
            var a = Math.Abs(n.Z) < .9 ? new D3(0, 0, 1) : new D3(1, 0, 0);
            var e1 = D3.Cross(n, a).Normalized; return (e1, D3.Cross(n, e1));
        }

        // crew centres: directions from each mouth's centre
        var centres = new List<(int Mouth, D3 Dir)>();
        var patch = Math.Min(l.PatchCrews, perMouth[1] - 1);
        for (var m = 0; m < 2; m++)
        {
            // with a patch, mouth B's lattice has the rest of its crews (and one more, which the patch replaces)
            var n = m == 1 && patch > 0 ? perMouth[m] - patch + 1 : perMouth[m]; var spacing = Math.Sqrt(4 * Math.PI / n);   // radians between neighbours
            var golden = Math.PI * (3 - Math.Sqrt(5));
            var mouth = w.Mouth(m);
            for (var k = 0; k < n; k++)
            {
                var z = 1 - 2 * (k + .5) / n; var r = Math.Sqrt(1 - z * z); var ph = golden * k;
                // in the mouth's own axes (z = the spin axis)
                var d = mouth.Ex * (r * Math.Cos(ph)) + mouth.Ey * (r * Math.Sin(ph)) + mouth.Ez * z;
                var (e1, e2) = Tangents(d);
                var a = U(0, 2 * Math.PI); var j = Jitter * spacing * Math.Sqrt(rnd.NextDouble());
                centres.Add((m, (d + (e1 * Math.Cos(a) + e2 * Math.Sin(a)) * j).Normalized));
            }
        }
        // the hero crew: mouth B's nearest the station, moved onto it, and first
        var hs = (heroStation - w.Bm.C).Normalized;
        var hi = Enumerable.Range(0, centres.Count).Where(i => centres[i].Mouth == 1).MaxBy(i => D3.Dot(centres[i].Dir, hs));
        centres[hi] = (1, hs);
        var order = new List<int> { hi };
        var heroH = (heroStation - w.Bm.C).Length;   // the hero station's own radius
        var inPatch = new HashSet<int> { hi };
        if (patch > 0)
        {
            // the patch: patch − 1 more crews in a sunflower disk of PatchKm (proper) about the station, each jittered by
            // ±15 % of their spacing; they follow the hero in the order
            var (t1, t2) = Tangents(hs); var psiH = Psi(w, heroH);
            var spacing = l.PatchKm * Math.Sqrt(Math.PI / patch);
            for (var k = 1; k < patch; k++)
            {
                var r = l.PatchKm * Math.Sqrt((k + .5) / patch); var ph = Math.PI * (3 - Math.Sqrt(5)) * k;
                var a = U(0, 2 * Math.PI); var j = Jitter * spacing * Math.Sqrt(rnd.NextDouble());
                var x = r * Math.Cos(ph) + j * Math.Cos(a); var y = r * Math.Sin(ph) + j * Math.Sin(a);
                var dir = (hs * heroH + (t1 * x + t2 * y) * (1 / UnitKm / psiH)).Normalized;
                inPatch.Add(centres.Count); order.Add(centres.Count); centres.Add((1, dir));
            }
        }
        order.AddRange(Enumerable.Range(0, centres.Count).Where(i => !inPatch.Contains(i)));

        // crew sizes: 4–8 wingmen each, then trimmed (or grown) at random to the count
        var wings = order.Select(_ => rnd.Next(MinWing, MaxWing + 1)).ToArray();
        var total = wings.Sum() + wings.Length;
        while (total > l.Count) { var k = rnd.Next(wings.Length); if (wings[k] > MinWing) { wings[k]--; total--; } else if (wings.All(x => x == MinWing)) break; }
        while (total < l.Count) { var k = rnd.Next(wings.Length); if (wings[k] < MaxWing) { wings[k]++; total++; } else if (wings.All(x => x == MaxWing)) break; }

        var crafts = new List<Craft>(l.Count);
        var minSep = MinSeparationSpans * l.CraftSpan / 2 * l.CraftScale / 1000;   // km, proper: three drawn half-spans
        var near = new List<D3>();                                    // the patch's craft so far (and the crew's), for the separation
        for (var ci = 0; ci < order.Count; ci++)
        {
            var (m, dir) = centres[order[ci]]; var mouth = w.Mouth(m);
            var isPatch = inPatch.Contains(order[ci]) && patch > 0;
            if (!isPatch) near.Clear();
            var hKm = ci == 0 ? Wormholes.Chart(w, heroH, false).s * UnitKm : U(MinHeightKm, MaxHeightKm);
            var rho = ci == 0 ? heroH : RhoAtHeight(w, hKm / UnitKm);
            var heroPos = mouth.C + dir * rho;
            var phaseBrace = U(0, 6);
            var psi = Psi(w, rho);
            bool Clear(D3 p) => near.TrueForAll(q => (q - p).Length * psi * UnitKm >= minSep);
            // a patch crew's hero sits clear of the patch's craft so far (its height drawn again if need be)
            for (var tries = 0; ci > 0 && !Clear(heroPos) && tries < 50; tries++)
            { hKm = U(MinHeightKm, MaxHeightKm); rho = RhoAtHeight(w, hKm / UnitKm); heroPos = mouth.C + dir * rho; }
            crafts.Add(Make(crafts.Count, ci, m, true, heroPos, mouth.C, phaseBrace, isPatch)); near.Add(heroPos);
            for (var k = 0; k < wings[ci]; k++)
            {
                D3 pos = default;
                for (var tries = 0; tries < 50; tries++)
                {
                    // a distance d (proper, log-uniform), a height within reach of it, the rest across the sphere
                    var d = isPatch ? LogU(PatchMinWingKm, PatchMaxWingKm) : LogU(MinWingKm, MaxWingKm);
                    var h = U(Math.Max(MinHeightKm, hKm - d * .999), Math.Min(MaxHeightKm, hKm + d * .999));
                    var across = Math.Sqrt(Math.Max(d * d - (h - hKm) * (h - hKm), 0));
                    var (e1, e2) = Tangents(dir); var a = U(0, 2 * Math.PI);
                    var rw = RhoAtHeight(w, h / UnitKm);
                    // across the sphere: proper km → coordinate units (ψ at the crew)
                    var side = (e1 * Math.Cos(a) + e2 * Math.Sin(a)) * (across / UnitKm / psi);
                    pos = mouth.C + (dir * rho + side).Normalized * rw;
                    if (Clear(pos)) break;
                }
                crafts.Add(Make(crafts.Count, ci, m, false, pos, mouth.C, phaseBrace + U(-.15, .15), isPatch)); near.Add(pos);
            }
        }
        return crafts;

        Craft Make(int id, int crew, int mouth, bool hero, D3 pos, D3 c, double phaseBrace, bool inP = false)
        {
            // nose radially outward, tilted ≤ 5° in a random direction; a random roll
            var radial = (pos - c).Normalized; var (e1, e2) = Tangents(radial);
            var ta = U(0, 2 * Math.PI); var tilt = MaxTiltDeg * Math.PI / 180 * Math.Sqrt(rnd.NextDouble());
            var nose = (radial * Math.Cos(tilt) + (e1 * Math.Cos(ta) + e2 * Math.Sin(ta)) * Math.Sin(tilt)).Normalized;
            var (u1, u2) = Tangents(nose); var roll = U(0, 2 * Math.PI);
            var up = (u1 * Math.Cos(roll) + u2 * Math.Sin(roll)).Normalized;
            return new Craft(id, crew, mouth, hero, pos, nose, up, U(0, 4), phaseBrace, inP);
        }
    }
}
