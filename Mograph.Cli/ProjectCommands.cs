using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Project;
using Mograph.Controls.Timeline;

namespace Mograph.Cli;

/// <summary><c>project …</c>: show a project, and edit it through the same reader and writer as the app.</summary>
static class ProjectCommands
{
    public static int Run(IReadOnlyList<string> words)
    {
        if (words.Count == 0) throw new UsageException("`mograph project` needs a command: show, set, add-layer, remove-layer, hide, show, key, camera or fly");
        var rest = words.Skip(1).ToList();
        return words[0] switch
        {
            "show" => Show(rest),
            "set" => Set(rest),
            "add-layer" => AddLayer(rest),
            "remove-layer" => Edit("project remove-layer", rest, (s, l) => { s.Scene.Layers.Remove(l); s.Anim.RemoveLayer(l); return $"removed “{l.Name}” ({l.Id})"; }),
            "hide" => Edit("project hide", rest, (_, l) => { l.Visible = false; return $"hid “{l.Name}” ({l.Id})"; }),
            "key" => Key(rest),
            "camera" => Camera(rest),
            "fly" => Fly(rest),
            var other => throw new UsageException($"`mograph project` has no command “{other}”; it has show, set, add-layer, remove-layer, hide, key, camera and fly"),
        };
    }

    /// <summary>A one-layer edit: PROJECT LAYER [--out FILE].</summary>
    static int Edit(string command, List<string> words, Func<Session, Layer, string> edit)
    {
        var a = Args.Parse(command, words, ["--out"]);
        var path = a.Positional(0, "the project file"); var name = a.Positional(1, "a layer (its name or id)"); a.NoMorePositionals(2);
        var s = Session.Open(path);
        var said = edit(s, s.FindLayer(name));
        s.Save(a.Get("--out"));
        Console.WriteLine(said);
        return 0;
    }

    // `project show P` shows the project; `project show P LAYER` makes a hidden layer visible
    static int Show(List<string> words)
    {
        var a = Args.Parse("project show", words, ["--out"], ["--json"]);
        if (a.PositionalCount >= 2) return Edit("project show", words, (_, l) => { l.Visible = true; return $"showed “{l.Name}” ({l.Id})"; });
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var s = Session.Open(path);
        var written = ProjectFile.Write(s.Scene, s.Anim, s.Load.MusicPath, FilmClock.Fps, FilmClock.Duration);
        var curves = s.Anim.Curves.Where(c => c.Keys.Count > 0).ToList();
        if (a.Has("--json"))
        {
            var o = new JsonObject
            {
                ["file"] = Path.GetFullPath(path), ["format"] = ProjectFile.Format, ["summary"] = s.Load.Summary, ["music"] = s.Load.MusicPath,
                ["camera"] = written["camera"]!.DeepClone(), ["scene"] = written["scene"]!.DeepClone(), ["layers"] = written["layers"]!.DeepClone(),
                ["curves"] = new JsonArray(curves.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id, ["name"] = c.Name,
                    ["keys"] = new JsonArray(c.Keys.Select(k => (JsonNode)new JsonObject { ["t"] = Math.Round(k.Time, 6), ["v"] = Math.Round(k.Value, 6), ["interp"] = k.Interpolation.ToString().ToLowerInvariant() }).ToArray()),
                }).ToArray()),
                ["problems"] = new JsonArray(s.Load.Problems.Select(p => (JsonNode)p).ToArray()),
            };
            Console.WriteLine(o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        var cam = s.Scene.Camera;
        string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        Console.WriteLine($"{path}: {s.Load.Summary}");
        if (s.Load.MusicPath is { } m) Console.WriteLine($"music   {m}");
        Console.WriteLine($"camera  pos ({N(cam.Position.X)}, {N(cam.Position.Y)}, {N(cam.Position.Z)})  yaw {N(cam.Yaw)}  pitch {N(cam.Pitch)}  roll {N(cam.Roll)}  fov {N(cam.Fov)}");
        Console.WriteLine($"scene   exposure {N(s.Scene.Exposure)}  grade {(s.Scene.Grade ? "on" : "off")}  grid {(s.Scene.ShowGuides ? "on" : "off")}  light speed {N(s.Scene.LightSpeed)} units/s");
        Console.WriteLine("layers");
        foreach (var l in s.Scene.Layers.Items)
        {
            var detail = l switch
            {
                MeshLayer ml => $"{ml.Asset.SourcePath}, {(ml.Motion == MeshMotion.Free ? "free" : "keyframed")}",
                WormholeLayer wl => wl.Motion == WormholeMotion.Free ? "free" : "keyframed",
                LightLayer li => li.Type == LightType.Environment && li.EnvironmentPath is { } env ? $"{li.Type}, {env}" : li.Type.ToString(),
                CustomLayer cl => cl.Path,
                AccretionDiskLayer d => d.TargetLayerId is { } tid ? "around " + tid : "",
                StarLayer st => st.TargetLayerId is { } tid ? "on " + tid : "",
                PlanetLayer pl => pl.TargetLayerId is { } tid ? "on " + tid : "",
                _ => "",
            };
            Console.WriteLine($"  {l.Id,-10} {l.Name,-20} {Session.KindOf(l)}{(detail.Length > 0 ? $" ({detail})" : "")}{(l.Visible ? "" : "  [hidden]")}");
            var ps = l.Params().Select(p => $"{p.Id} {N(p.Get())}{(s.Anim.IsKeyed(l, p) ? "*" : "")}").ToList();
            for (var i = 0; i < ps.Count; i += 8) Console.WriteLine("      " + string.Join("  ", ps.Skip(i).Take(8)));
        }
        if (curves.Count > 0)
        {
            Console.WriteLine("animation  (* above: keyed)");
            foreach (var c in curves) Console.WriteLine($"  {c.Id,-28} {c.Keys.Count} key{(c.Keys.Count == 1 ? "" : "s")}, {N(c.Keys[0].Time)}–{N(c.Keys[^1].Time)} s");
        }
        if (s.Load.Problems.Count > 0)
        {
            Console.WriteLine("problems");
            foreach (var p in s.Load.Problems) Console.WriteLine("  " + p);
        }
        return 0;
    }

    static int Set(List<string> words)
    {
        var a = Args.Parse("project set", words, ["--out"]);
        var path = a.Positional(0, "the project file"); var name = a.Positional(1, "a layer (its name or id)");
        var pid = a.Positional(2, "a parameter"); var text = a.Positional(3, "a value"); a.NoMorePositionals(4);
        var value = Args.Number(text, "the value");
        var s = Session.Open(path);
        var layer = s.FindLayer(name);
        var p = Session.FindParam(layer, pid);
        p.Set(value);
        if (s.Anim.IsKeyed(layer, p)) Console.Error.WriteLine($"mograph: note: “{layer.Name}” {p.Id} is keyed, so its keys decide its value over the film");
        s.Save(a.Get("--out"));
        Console.WriteLine($"“{layer.Name}” {p.Id} = {p.Get().ToString("0.######", CultureInfo.InvariantCulture)}");
        return 0;
    }

    static readonly string[] Kinds = ["mesh", "light", "custom", "disk", "stars", "wormhole", "star", "planet"];

    static int AddLayer(List<string> words)
    {
        var a = Args.Parse("project add-layer", words, ["--name", "--param", "--path", "--target", "--type", "--out"]);
        var path = a.Positional(0, "the project file"); var kind = a.Positional(1, $"a kind of layer ({string.Join(", ", Kinds)})"); a.NoMorePositionals(2);
        if (!Kinds.Contains(kind)) throw new UsageException($"there is no layer kind “{kind}”; the kinds are: {string.Join(", ", Kinds)}");
        var values = a.All("--param").Select(kv =>
        {
            var eq = kv.IndexOf('=');
            if (eq <= 0) throw new UsageException($"--param “{kv}” is not NAME=VALUE");
            return (Name: kv[..eq], Value: Args.Number(kv[(eq + 1)..], $"--param {kv[..eq]}"));
        }).ToList();
        var lightType = a.Get("--type") is { } lt ? Args.Choice<LightType>(lt, "--type") : LightType.Point;
        var s = Session.Open(path);
        string? Target() => a.Get("--target") is { } t ? s.FindLayer(t).Id : null;
        string File(string what) => a.Get("--path") ?? throw new UsageException($"a {kind} layer needs --path {what}");
        Layer layer;
        try
        {
            layer = kind switch
            {
                "mesh" => new MeshLayer(MeshImporter.Import(a.Get("--path") ?? "primitive:sphere")),
                "light" => new LightLayer(lightType),
                "custom" => new CustomLayer(Path.GetFullPath(File("FILE.metal"))),
                "disk" => new AccretionDiskLayer { TargetLayerId = Target() },
                "stars" => new StarFieldLayer(),
                "wormhole" => new WormholeLayer(),
                "star" => new StarLayer { TargetLayerId = Target() },
                _ => new PlanetLayer { TargetLayerId = Target() },
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new CliException($"the {kind} layer could not be made from {a.Get("--path")}: {e.Message}");
        }
        if (layer is LightLayer { Type: LightType.Environment } env) env.EnvironmentPath = a.Get("--path") is { } map ? Path.GetFullPath(map) : null;
        layer.Name = a.Get("--name") ?? (layer.Name == "Layer" ? layer.KindLabel : layer.Name);
        foreach (var (pid, v) in values) Session.FindParam(layer, pid).Set(v);
        s.Scene.Layers.Add(layer);
        s.Anim.SyncLayer(layer);
        s.Save(a.Get("--out"));
        Console.WriteLine($"added {kind} “{layer.Name}” ({layer.Id})");
        return 0;
    }

    static int Key(List<string> words)
    {
        var a = Args.Parse("project key", words, ["--at", "--value", "--out"]);
        var path = a.Positional(0, "the project file"); var name = a.Positional(1, "a layer (its name or id), camera or scene");
        var pid = a.Positional(2, "a parameter"); a.NoMorePositionals(3);
        var t = Timecode.SnapToFrame(Args.Time(a.Require("--at", "SECONDS"), "--at"), FilmClock.Fps);
        var value = Args.Number(a.Require("--value", "NUMBER"), "--value");
        var s = Session.Open(path);
        AnimatedProperty prop;
        string label;
        if (name.Equals("camera", StringComparison.OrdinalIgnoreCase) && s.Scene.Layers.Items.All(l => !l.Name.Equals("camera", StringComparison.OrdinalIgnoreCase)))
        {
            string[] parts = ["x", "y", "z", "yaw", "pitch", "roll", "fov"];
            if (!parts.Contains(pid)) throw new CliException($"the camera has no “{pid}”; key one of: {string.Join(", ", parts)}");
            prop = s.Anim[$"cam.{pid}"]; label = "camera " + pid;
        }
        else if (name.Equals("scene", StringComparison.OrdinalIgnoreCase) && s.Scene.Layers.Items.All(l => !l.Name.Equals("scene", StringComparison.OrdinalIgnoreCase)))
        {
            if (pid != "exposure") throw new CliException($"the scene has no keyable “{pid}”; key exposure");
            prop = s.Anim["exposure"]; label = "exposure";
        }
        else
        {
            var layer = s.FindLayer(name);
            var p = Session.FindParam(layer, pid);
            var id = SceneAnimation.CurveId(layer, p);
            if (s.Anim.Find(id) is null) s.Anim.SyncLayer(layer);
            prop = s.Anim[id]; label = $"“{layer.Name}” {p.Id}";
        }
        s.Anim.Key(prop, t, value);
        s.Save(a.Get("--out"));
        Console.WriteLine($"keyed {label} = {value.ToString("0.######", CultureInfo.InvariantCulture)} at {t.ToString("0.###", CultureInfo.InvariantCulture)} s ({Timecode.Format(t, FilmClock.Fps)})");
        return 0;
    }

    static int Camera(List<string> words)
    {
        var a = Args.Parse("project camera", words, ["--pos", "--yaw", "--pitch", "--roll", "--fov", "--out"]);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        if (new[] { "--pos", "--yaw", "--pitch", "--roll", "--fov" }.All(o => a.Get(o) is null))
            throw new UsageException("`mograph project camera` needs at least one of --pos X,Y,Z, --yaw, --pitch, --roll, --fov");
        var s = Session.Open(path);
        var c = s.Scene.Camera;
        var pos = c.Position;
        if (a.Get("--pos") is { } ptext)
        {
            var p = ptext.Split(',');
            if (p.Length != 3) throw new UsageException($"--pos “{ptext}” is not X,Y,Z");
            pos = new Vec3(Args.Number(p[0], "--pos x"), Args.Number(p[1], "--pos y"), Args.Number(p[2], "--pos z"));
        }
        double V(string o, double now) => a.Get(o) is { } v ? Args.Number(v, o) : now;
        var pitch = V("--pitch", c.Pitch); var fov = V("--fov", c.Fov);
        if (pitch is < -89.5 or > 89.5) throw new UsageException($"--pitch {pitch} is out of range: -89.5 to 89.5 degrees");
        if (fov is < 10 or > 110) throw new UsageException($"--fov {fov} is out of range: 10 to 110 degrees");
        s.Scene.Camera = new KerrCamera(pos, V("--yaw", c.Yaw), pitch, V("--roll", c.Roll), fov);
        if (s.Anim.HasCameraKeys) Console.Error.WriteLine("mograph: note: the camera is keyed, so its keys decide where it is over the film");
        s.Save(a.Get("--out"));
        var n = s.Scene.Camera;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"camera pos ({n.Position.X}, {n.Position.Y}, {n.Position.Z}) yaw {n.Yaw} pitch {n.Pitch} roll {n.Roll} fov {n.Fov}"));
        return 0;
    }
    /// <summary>
    /// <c>project fly P PLANET --via LAT,LON --via LAT,LON … --cruise KM --clearance KM --seconds S</c>: plan a low pass over
    /// a halogen planet with <see cref="HalogenFlight.Plan"/> — the planner reads the planet's own world (its layer's
    /// parameters) — and key it into the camera from <c>--start</c> (default 0) as one shot
    /// (<see cref="FlightPath.KeyCamera"/>: keys inside the shot's span are replaced, its last key holds). The still
    /// camera becomes the flight's first pose. PLANET is the planet look layer, which must be a halogen world on a mesh.
    /// </summary>
    static int Fly(List<string> words)
    {
        var a = Args.Parse("project fly", words, ["--via", "--cruise", "--clearance", "--seconds", "--start", "--fov", "--hz", "--out"]);
        var path = a.Positional(0, "the project file"); var name = a.Positional(1, "the halogen planet's look layer (its name or id)"); a.NoMorePositionals(2);
        var route = a.All("--via").Select(v =>
        {
            var p = v.Split(',');
            if (p.Length != 2) throw new UsageException($"--via “{v}” is not LAT,LON (degrees)");
            return (Args.Number(p[0], "--via latitude"), Args.Number(p[1], "--via longitude"));
        }).ToList();
        if (route.Count < 2) throw new UsageException("`mograph project fly` needs two waypoints or more: --via LAT,LON --via LAT,LON");
        var cruise = Args.Number(a.Require("--cruise", "KM (the height over the datum to fly at)"), "--cruise");
        var clearance = Args.Number(a.Require("--clearance", "KM (the least height over the ground)"), "--clearance");
        var seconds = Args.Number(a.Require("--seconds", "S (the flight's length)"), "--seconds");
        var start = a.Get("--start") is { } st ? Args.Time(st, "--start") : 0;
        var fov = a.Get("--fov") is { } fv ? Args.Number(fv, "--fov") : 50;
        var hz = a.Get("--hz") is { } h ? Args.Number(h, "--hz") : 10;
        if (!(seconds > 0)) throw new UsageException($"--seconds {seconds} is not a length: give a number of seconds over 0");
        if (start + seconds > FilmClock.Duration)
            throw new UsageException($"the flight would end at {start + seconds:0.###} s, after the end of the film ({FilmClock.Duration} s)");
        if (!(hz is >= 1 and <= 60)) throw new UsageException($"--hz {hz} is out of range: 1 to 60 keys a second");
        if (fov is < 10 or > 110) throw new UsageException($"--fov {fov} is out of range: 10 to 110 degrees");
        if (!(clearance >= 0)) throw new UsageException($"--clearance {clearance} is out of range: 0 km or more");

        var s = Session.Open(path);
        var layer = s.FindLayer(name);
        if (layer is not PlanetLayer look) throw new CliException($"“{layer.Name}” is a {Session.KindOf(layer)} layer; fly over a planet look layer");
        if (!look.IsHalogen) throw new CliException($"“{look.Name}” is an earth-like world (world {look.World:0.##}); the flight planner reads the halogen terrain only (world 1)");
        var planet = s.Scene.Layers.Items.OfType<MeshLayer>().FirstOrDefault(m => m.Id == look.TargetLayerId)
            ?? throw new CliException($"“{look.Name}” is not on a mesh, so there is no planet to fly over");

        var plan = HalogenFlight.Plan(HalogenPack.WorldOf(look), route, cruise, clearance, seconds, hz);
        plan.KeyCamera(s.Anim, planet, fov, start);
        s.Scene.Camera = s.Anim.CameraAt(start, s.Scene.Camera);
        s.Save(a.Get("--out"));

        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var x in plan.Samples) { var alt = (x.Position.Length - 1) * look.RadiusKm; lo = Math.Min(lo, alt); hi = Math.Max(hi, alt); }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"keyed a {seconds:0.###} s flight over “{look.Name}” from {start:0.###} s: {plan.SpeedMs:0.0} m/s, {lo:0.000}–{hi:0.000} km over the datum, {plan.Samples.Count} keys a curve"));
        return 0;
    }
}
