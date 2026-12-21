using System.Globalization;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;

namespace Mograph.Cli;

/// <summary>
/// <c>paths</c>: where the simulation takes some layers' bodies, sampled on the film clock, written as JSON for scripts
/// (a generator aims and times a film by them). Needs no Metal: it runs the same motion a render does, without drawing.
/// </summary>
static class PathsCommand
{
    public const string Format = "mograph-paths/1";

    public static int Paths(IReadOnlyList<string> words)
    {
        var a = Args.Parse("paths", words, ["--layers", "--out", "--fps", "--from", "--to"]);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var list = a.Require("--layers", "ID,ID");
        var outFile = a.Require("--out", "FILE.json");
        var ids = list.Split(',', StringSplitOptions.TrimEntries);
        if (ids.Any(string.IsNullOrEmpty)) throw new UsageException($"--layers “{list}” has an empty layer id");
        if (ids.GroupBy(i => i).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new UsageException($"--layers names “{twice.Key}” more than once");
        var fps = Args.Integer(a.Get("--fps") ?? "30", "--fps", 1, 10000);
        // --from may be before film time 0: the bodies' past is the backwards run (Ruling O1)
        var from = a.Get("--from") is { } fromText ? Args.Time(fromText, "--from", withinDefaultLength: false, beforeZero: true) : 0;
        double? toGiven = a.Get("--to") is { } toText ? Args.Time(toText, "--to", withinDefaultLength: false, beforeZero: true) : null;
        if (toGiven <= from) throw new UsageException(from == 0 ? "--to must be after the start of the film" : "--to must be after --from");

        var s = Session.Open(path);
        s.RequireClean("traced");
        var to = toGiven ?? s.Load.End ?? FilmClock.Duration;
        using var sim = new SceneSimulation(s.Scene, s.Anim);
        var simulated = s.Scene.Layers.Items.Where(l => sim.BodyAt(l.Id, 0) is not null).Select(l => l.Id).ToList();
        if (ids.FirstOrDefault(i => !simulated.Contains(i)) is { } missing)
            throw new CliException($"the layer “{missing}” is not simulated; the simulated layers are: {(simulated.Count == 0 ? "none" : string.Join(", ", simulated))}");

        var first = (int)Math.Ceiling(from * fps - 1e-9);
        var n = (int)Math.Floor(to * fps + 1e-9) + 1 - first;
        var layers = new JsonObject();
        foreach (var id in ids)
        {
            JsonArray ts = [], xs = [], vs = [];
            double? crossed = null;
            for (var k = 0; k < n; k++)
            {
                var t = (first + k) / (double)fps;
                var f = sim.BodyAt(id, t)!.Value;
                var x = f.Carry?.Point(f.X) ?? f.X; var v = f.Carry?.Vector(f.V) ?? f.V;
                ts.Add(t); xs.Add(new JsonArray(x.X, x.Y, x.Z)); vs.Add(new JsonArray(v.X, v.Y, v.Z));
                if (crossed is null && f.Through is { } c) crossed = c.Time;
            }
            layers[id] = new JsonObject { ["t"] = ts, ["x"] = xs, ["v"] = vs, ["crossed"] = crossed };
        }
        sim.Apply(to);   // the simulation's events (crossings, horizons) go to stderr as [motion] lines, as in the app
        var root = new JsonObject { ["format"] = Format, ["fps"] = fps, ["layers"] = layers };
        var dir = Path.GetDirectoryName(Path.GetFullPath(outFile));
        if (dir is not null) Directory.CreateDirectory(dir);
        var tmp = outFile + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString());
        File.Move(tmp, outFile, overwrite: true);
        Console.WriteLine($"{n} samples of {string.Join(", ", ids)} at {fps.ToString(CultureInfo.InvariantCulture)} fps to {to:0.###} s → {outFile}");
        return 0;
    }
}
