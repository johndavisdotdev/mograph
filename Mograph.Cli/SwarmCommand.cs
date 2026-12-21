using System.Diagnostics;
using System.Text.Json.Nodes;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Swarm;

namespace Mograph.Cli;

/// <summary>
/// <c>swarm</c>: run (or read from the cache) the Keystone craft's worldlines for a project's swarm layer and write a
/// summary: how many escaped, were captured by the hole or were stranded on mouth A, and for each capture when the
/// craft crossed the horizon and when that is seen from the swarm camera. CPU only.
/// </summary>
static class SwarmCommand
{
    public const string Format = "mograph-swarm/1";

    public static int Swarm(IReadOnlyList<string> words)
    {
        var a = Args.Parse("swarm", words, ["--summary", "--cache", "--camera"]);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var outFile = a.Require("--summary", "FILE.json");
        var cache = a.Get("--cache") ?? SwarmRuntime.DefaultCacheDir;
        var camera = a.Get("--camera") ?? "swarm";
        var s = Session.Open(path);
        s.RequireClean("run");
        var layer = s.Scene.Layers.Items.OfType<SwarmLayer>().FirstOrDefault() ?? throw new CliException($"{path} has no swarm layer");
        using var sim = new SceneSimulation(s.Scene, s.Anim);
        var sw = Stopwatch.StartNew();
        var key = SwarmRuntime.InputsKey(JsonNode.Parse(File.ReadAllText(path))!, layer);
        var last = -1;
        var rt = SwarmRuntime.Build(sim, layer, key, cache, new Progress<double>(f => { var p = (int)(f * 20); if (p != last) { last = p; Console.Error.Write($"\r[swarm] {f:P0}"); } }));
        Console.Error.WriteLine();
        var tr = rt.Tracks; var c = s.Scene.LightSpeed;
        if (!s.Anim.CameraIds.Contains(camera)) throw new CliException($"the project has no camera “{camera}”");
        D3 Cam(double t) { var p = s.Anim.CameraAt(camera, t, s.Scene.Camera).Position; return new D3(p.X, p.Y, p.Z); }
        var caps = new JsonArray();
        double Throat(double t) => rt.WormAt(t).B;
        foreach (var i in tr.Captured)
        {
            var ts = tr.SwallowedAt(i)!.Value; var x = tr.At(i, ts - 1e-9).X;
            var w = rt.WormAt(ts);
            // which side it went in on: nearer mouth A's centre or B's (a craft can be drawn through the throat first)
            var side = (x - w.A.C).Length < (x - w.Bm.C).Length ? 0 : 1;
            // the last light from the horizon crossing reaches the camera at t_a = t_s + (path)/c: straight on B's side; from
            // A's side through the open throat (to A's mouth, then out of B's to the camera), if it is still open then
            double ta;
            if (side == 1) { ta = ts; for (var k = 0; k < 8; k++) ta = ts + (x - Cam(ta)).Length / c; }
            else
            {
                var through = Math.Max((x - w.A.C).Length - w.Rho0, 0) + Math.Max((Cam(ts) - w.Bm.C).Length - w.Rho0, 0);
                ta = ts + through / c;
                if (Throat(ta) < .5 * w.B) ta = double.NaN;   // closed by then: not seen from B's side
            }
            caps.Add(new JsonObject { ["id"] = i, ["mouth"] = rt.Crafts[i].Mouth, ["side"] = side, ["crew"] = rt.Crafts[i].Crew, ["swallowed"] = ts,
                ["apparent"] = double.IsNaN(ta) ? null : ta, ["distance"] = (x - Cam(ts)).Length });
        }
        var captured = tr.Captured.ToHashSet(); var ended = tr.EndedInThroat.ToHashSet();
        var root = new JsonObject
        {
            ["format"] = Format, ["craft"] = rt.Crafts.Count, ["camera"] = camera,
            ["escaped"] = rt.Crafts.Count(x => x.Mouth == 1 && !captured.Contains(x.Id) && !ended.Contains(x.Id)),
            ["stranded"] = rt.Crafts.Count(x => x.Mouth == 0 && !captured.Contains(x.Id) && !ended.Contains(x.Id)),
            ["endedInThroat"] = ended.Count,
            ["captured"] = captured.Count,
            ["capturedByMouth"] = new JsonArray(rt.Crafts.Count(x => x.Mouth == 0 && captured.Contains(x.Id)), rt.Crafts.Count(x => x.Mouth == 1 && captured.Contains(x.Id))),
            ["tFree"] = tr.TFree, ["tEnd"] = tr.TEnd, ["runSeconds"] = tr.RunSeconds, ["fromCache"] = tr.FromCache, ["holeDrift"] = tr.HoleDrift,
            ["captures"] = caps,
            ["events"] = new JsonArray([.. tr.Events.Where(e => !e.StartsWith("craft", StringComparison.Ordinal)).Take(60).Select(e => (JsonNode?)e)]),
            ["stalls"] = tr.Events.Count(e => e.StartsWith("batch", StringComparison.Ordinal) && e.Contains("stalled")),
            ["batches"] = new JsonArray([.. tr.Events.Where(e => e.StartsWith("batch", StringComparison.Ordinal)).Select(e => (JsonNode?)e)]),
        };
        var dir = Path.GetDirectoryName(Path.GetFullPath(outFile)); if (dir is not null) Directory.CreateDirectory(dir);
        File.WriteAllText(outFile + ".tmp", root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.Move(outFile + ".tmp", outFile, true);
        Console.WriteLine($"{rt.Crafts.Count} craft: {root["escaped"]} escaped, {root["captured"]} captured, {root["stranded"]} stranded, {ended.Count} ended in the pinching throat; run {tr.RunSeconds:0.0} s{(tr.FromCache ? " (cached)" : "")}, {sw.Elapsed.TotalSeconds:0.0} s in all; hole drift {tr.HoleDrift:0.###e0} units → {outFile}");
        return 0;
    }
}
