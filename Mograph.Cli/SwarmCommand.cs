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

    /// <summary>Thresholds for a craft that reads on screen (the --visible count): its drawn span at least this many
    /// pixels, or its sprite's peak (pre-tone-curve, at the frame's exposure) at least this bright.</summary>
    public const double VisibleSpanPx = 3, VisiblePeak = .05;

    /// <summary>Per frame of the camera's take (take time n/fps through its time map): how many craft are in frame, how
    /// many read (span ≥ 3 px, or a sprite peak ≥ 0.05 before the tone curve at the frame's exposure), and how many of
    /// those are bursting (burn or pulse over 5 %).</summary>
    static void Visible(Session s, SceneSimulation sim, SwarmRuntime rt, string camera, string outFile, Args a)
    {
        var fps = Args.Integer(a.Get("--fps") ?? "30", "--fps", 1, 240);
        var (w, h) = Args.Size(a.Get("--size") ?? "640x480", "--size");
        var tm = s.Anim.TimeMapOf(camera);
        var from = a.Get("--from") is { } f ? Args.Time(f, "--from", false) : rt.Layer.Arrive;
        var to = a.Get("--to") is { } tt ? Args.Time(tt, "--to", false) : tm.TakeAt(rt.Layer.FreeTo + 40);
        var c = s.Scene.LightSpeed; var tr = rt.Tracks; var ch = rt.Asset.Channels;
        // the scene's light at the swarm (the star's sphere light), from one compile in the calm (the star hardly moves)
        s.Anim.ActiveCamera = camera; sim.Apply(rt.Layer.Arrive + 10);
        var data = new SceneCompiler().Compile(s.Scene.Layers, s.Anim.CameraAt(camera, rt.Layer.Arrive + 10, s.Scene.Camera), rt.Layer.Arrive + 10, true, FrameRenderer.GravityFor(s.Scene, false));
        var lights = data.Lights;
        var (Eh, _) = SwarmPack.Sunlight(lights, rt.Crafts[0].Station.ToVector3());
        var paintL = MathF.Max(.7f * (Eh.X * .2126f + Eh.Y * .7152f + Eh.Z * .0722f) / MathF.PI, 1e-12f);
        var plumeJ0 = (float)(SwarmPack.PlumeContrast * paintL / (.5 * SwarmPack.PlumeRadius * Math.Sqrt(Math.PI / 2)));
        var frames = new JsonArray();
        for (var n = (int)Math.Ceiling(from * fps - 1e-9); n / (double)fps <= to; n++)
        {
            var t = tm.FilmAt(n / (double)fps);
            var cam = s.Anim.CameraAt(camera, t, s.Scene.Camera); var o = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z);
            var expo = s.Anim.ExposureAt(camera, t, s.Scene.Exposure);
            var pix = 2 * Math.Tan(cam.Fov * Math.PI / 360) / h; var sig = SwarmPack.SigmaPixels * pix;
            var wm = rt.WormAt(t);
            int inFrame = 0, read = 0, bursting = 0;
            var all = rt.RenderCrafts; var counts = new int[all.Count];
            System.Threading.Tasks.Parallel.For(0, all.Count, i =>
            {
                var cr = all[i];
                var pose = rt.PoseAt(cr, t, o, c);
                if (pose is not { } pv) return;   // an extra flyby craft off its pass
                var st = pv.Sample; var te = pv.Time;
                if (st.Gone) return;
                var (f0, r0, u0) = KerrMath.Basis(cam); var d = st.X - o;
                var z = d.X * f0.X + d.Y * f0.Y + d.Z * f0.Z; if (z <= 0) return;
                var tanY = Math.Tan(cam.Fov * Math.PI / 360);
                var px = (d.X * r0.X + d.Y * r0.Y + d.Z * r0.Z) / z / (tanY * w / h); var py = (d.X * u0.X + d.Y * u0.Y + d.Z * u0.Z) / z / tanY;
                if (Math.Abs(px) > 1 || Math.Abs(py) > 1) return;
                var D = d.Length; var k2 = SwarmRuntime.MetresPerUnit * SwarmPlan.Psi(wm, (st.X - wm.Mouth(cr.Mouth).C).Length) / rt.Layer.CraftScale;
                var cs = pv.Clip;
                var span = rt.Asset.SpanMetres / (D * k2) / pix;
                var (E, sun) = SwarmPack.Sunlight(lights, st.X.ToVector3());
                var crp = cr with { Nose = pv.Nose, Up = pv.Up };
                var J = SwarmPack.Intensity(rt.Asset, crp, cs.Ch, E, sun, Vector3Of((o - st.X).Normalized), plumeJ0, paintL);
                var Dm = D * k2; var peak = (.2126 * J.X + .7152 * J.Y + .0722 * J.Z) / (Dm * Dm) / (2 * Math.PI * sig * sig) * Math.Pow(2, expo) * .9;
                var reads = span >= VisibleSpanPx || peak >= VisiblePeak;
                counts[i] = 1 + (reads ? 2 : 0) + (reads && (cs.Ch.Burn > .05 || cs.Ch.Pulse > .05) ? 4 : 0);
            });
            foreach (var v in counts) { if ((v & 1) != 0) inFrame++; if ((v & 2) != 0) read++; if ((v & 4) != 0) bursting++; }
            frames.Add(new JsonArray(n, Math.Round(n / (double)fps, 6), Math.Round(t, 6), inFrame, read, bursting));
        }
        var root = new JsonObject { ["format"] = "mograph-swarm-visible/1", ["camera"] = camera, ["fps"] = fps, ["size"] = $"{w}x{h}",
            ["spanPx"] = VisibleSpanPx, ["peak"] = VisiblePeak, ["columns"] = new JsonArray("frame", "take", "film", "inFrame", "read", "bursting"), ["frames"] = frames };
        File.WriteAllText(outFile, root.ToJsonString());
        Console.Error.WriteLine($"[swarm] visibility of {frames.Count} frames → {outFile}");
    }

    static System.Numerics.Vector3 Vector3Of(D3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    public static int Swarm(IReadOnlyList<string> words)
    {
        var a = Args.Parse("swarm", words, ["--summary", "--cache", "--camera", "--visible", "--fps", "--size", "--from", "--to"]);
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
        if (a.Get("--visible") is { } visOut) Visible(s, sim, rt, camera, visOut, a);
        Console.WriteLine($"{rt.Crafts.Count} craft: {root["escaped"]} escaped, {root["captured"]} captured, {root["stranded"]} stranded, {ended.Count} ended in the pinching throat; run {tr.RunSeconds:0.0} s{(tr.FromCache ? " (cached)" : "")}, {sw.Elapsed.TotalSeconds:0.0} s in all; hole drift {tr.HoleDrift:0.###e0} units → {outFile}");
        return 0;
    }
}
