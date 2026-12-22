using System.Numerics;
using System.Text.Json.Nodes;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

/// <summary>One key of a flyby: film time, world position and attitude (double), and where its clip is then.</summary>
public readonly record struct FlybyKey(double T, D3 X, D3 Nose, D3 Up, double ClipTime);

/// <summary>A flyby craft at a film time: world position, velocity (units/s), nose and up, and its clip time.</summary>
public readonly record struct FlybySample(D3 X, D3 V, D3 Nose, D3 Up, double ClipTime);

/// <summary>
/// A hero craft's powered pass (Ruling 46): a small number of high-fidelity Keystone v2 craft fly past the swarm camera
/// on their way to the wormhole before the black-hole passage. The keys are the craft's world path (made by
/// <c>make_v2.py</c> from the camera's own path, so clearance is built in); the craft is a full rigid mesh while the
/// pass lasts, never a sprite. Outside the keys it is not drawn.
/// </summary>
public sealed class SwarmFlyby
{
    public required int Craft { get; init; }              // 3000 + index: beyond the 3,000 dynamics craft
    public required string Clip { get; init; }            // normally KS_escape_burn (full burn)
    public required IReadOnlyList<FlybyKey> Keys { get; init; }

    public bool Active(double t) => Keys.Count > 0 && t >= Keys[0].T && t <= Keys[^1].T;

    public FlybySample? At(double t)
    {
        if (!Active(t)) return null;
        var k = 0;
        while (k + 1 < Keys.Count && Keys[k + 1].T < t) k++;
        if (k + 1 >= Keys.Count) k = Keys.Count - 2;
        var a = Keys[k]; var b = Keys[k + 1]; var h = b.T - a.T; var u = h > 0 ? Math.Clamp((t - a.T) / h, 0, 1) : 0;
        D3 Tangent(int i) => i <= 0 ? (Keys[1].X - Keys[0].X) * (1 / (Keys[1].T - Keys[0].T))
            : i >= Keys.Count - 1 ? (Keys[^1].X - Keys[^2].X) * (1 / (Keys[^1].T - Keys[^2].T))
            : (Keys[i + 1].X - Keys[i - 1].X) * (1 / (Keys[i + 1].T - Keys[i - 1].T));
        var m0 = Tangent(k); var m1 = Tangent(k + 1);
        double u2 = u * u, u3 = u2 * u;
        var x = a.X * (2 * u3 - 3 * u2 + 1) + m0 * (h * (u3 - 2 * u2 + u)) + b.X * (-2 * u3 + 3 * u2) + m1 * (h * (u3 - u2));
        var v = a.X * ((6 * u2 - 6 * u) / h) + m0 * (3 * u2 - 4 * u + 1) + b.X * ((-6 * u2 + 6 * u) / h) + m1 * (3 * u2 - 2 * u);
        D3 Slerp(D3 p, D3 q)
        {
            p = p.Normalized; q = q.Normalized; var d = Math.Clamp(D3.Dot(p, q), -1, 1); var om = Math.Acos(d);
            if (om < 1e-6) return (p * (1 - u) + q * u).Normalized;
            return (p * (Math.Sin((1 - u) * om) / Math.Sin(om)) + q * (Math.Sin(u * om) / Math.Sin(om))).Normalized;
        }
        return new FlybySample(x, v, Slerp(a.Nose, b.Nose), Slerp(a.Up, b.Up), a.ClipTime + (b.ClipTime - a.ClipTime) * u);
    }

    public JsonObject ToJson()
    {
        var keys = new JsonArray();
        foreach (var k in Keys)
            keys.Add(new JsonObject
            {
                ["t"] = k.T, ["x"] = new JsonArray(k.X.X, k.X.Y, k.X.Z), ["nose"] = new JsonArray(k.Nose.X, k.Nose.Y, k.Nose.Z),
                ["up"] = new JsonArray(k.Up.X, k.Up.Y, k.Up.Z), ["clip"] = k.ClipTime,
            });
        return new JsonObject { ["craft"] = Craft, ["clip"] = Clip, ["keys"] = keys };
    }

    public static SwarmFlyby FromJson(JsonNode n)
    {
        static double D(JsonNode? v) => (double?)v ?? 0;
        static D3 V(JsonNode? v) => v is JsonArray a ? new D3(D(a[0]), D(a[1]), D(a[2])) : default;
        var keys = new List<FlybyKey>();
        foreach (var k in n["keys"]!.AsArray()) keys.Add(new FlybyKey(D(k!["t"]), V(k["x"]), V(k["nose"]), V(k["up"]), D(k["clip"])));
        return new SwarmFlyby { Craft = (int)D(n["craft"]), Clip = (string?)n["clip"] ?? ClipSchedule.Escape, Keys = keys };
    }
}
