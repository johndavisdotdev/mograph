using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Project;

/// <summary>What reading a project did: a line for a status bar, what could not load, and the music it names.</summary>
/// <param name="Problems">Layers that could not load or were skipped, and missing files; empty when all went well.</param>
/// <param name="MusicPath">The soundtrack the project names, if any (loading it is the app's business).</param>
/// <param name="End">The film's end in seconds (<c>animation.duration</c>), or null when the file has none.</param>
public sealed record ProjectLoad(string Summary, IReadOnlyList<string> Problems, string? MusicPath, double? End = null);

/// <summary>
/// The <c>mograph-project/2</c> file: the camera, scene settings, layers (meshes, maps and shaders by path) and the
/// animation curves. The app and the console app read and write projects only through here.
/// </summary>
public static class ProjectFile
{
    public const string Format = "mograph-project/2";   // /1 had a built-in black hole (scene.spin …)

    /// <summary>How many layers and cameras <paramref name="root"/> holds that did not load into the scene, or lost their
    /// attach (an unknown kind, a missing mesh or shader, a bad camera, an attach to a missing layer): writing the project
    /// back from the scene would lose them (Ruling CE).</summary>
    public static int Lost(JsonNode root, IRenderScene scene, SceneAnimation anim)
    {
        var inFile = (root["layers"] as JsonArray)?.Count ?? 0;   // after a /1 file's built-in black hole became layers
        var cameras = (root["cameras"] as JsonObject)?.Count(c => !anim.CameraIds.Contains(c.Key)
            || anim.AttachedTo(c.Key) != ((string?)c.Value?["attach"] is { Length: > 0 } a ? a : null)) ?? 0;
        return Math.Max(0, inFile - scene.Layers.Items.Count) + cameras;
    }

    /// <summary>Why the project read into the scene must not be written back, or null when it may (Ruling CE).</summary>
    public static string? SaveRefusal(string name, int lost, ProjectLoad load) => lost <= 0 ? null
        : $"{name} has {lost} layer(s) or camera(s) this version could not load, so it was not changed (writing it back would lose them):\n  - "
          + string.Join("\n  - ", load.Problems);

    public static bool IsProject(JsonNode root) => (string?)root["format"] is Format or "mograph-project/1";

    /// <summary>The project as it is now. Paths are written as they are held, so a project refers to its files.</summary>
    public static JsonObject Write(IRenderScene scene, SceneAnimation anim, string? musicPath, int fps, double duration)
    {
        var project = new JsonObject
        {
            ["format"] = Format,
            ["saved"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            ["music"] = musicPath,
            ["camera"] = new JsonObject
            {
                ["pos"] = new JsonArray(scene.Camera.Position.X, scene.Camera.Position.Y, scene.Camera.Position.Z),
                ["yaw"] = scene.Camera.Yaw, ["pitch"] = scene.Camera.Pitch, ["roll"] = scene.Camera.Roll, ["fov"] = scene.Camera.Fov,
            },
            ["scene"] = new JsonObject
            {
                ["exposure"] = scene.Exposure, ["grade"] = scene.Grade, ["grid"] = scene.ShowGuides, ["lightSpeed"] = scene.LightSpeed,
            },
            ["layers"] = new JsonArray(scene.Layers.Items.Select(WriteLayer).ToArray<JsonNode?>()),
            ["animation"] = JsonNode.Parse(anim.Write(scene, fps, duration)),
        };
        // the floating origin (Ruling 10) is written only where a camera has it
        if (anim.FloatingOrigin(SceneAnimation.MainCamera)) project["camera"]!["origin"] = "camera";
        // named cameras go between the layers and the animation; a project with only the main camera has no such key
        if (anim.CameraIds[0] != SceneAnimation.MainCamera)
        {
            var cameras = new JsonObject();
            foreach (var id in anim.CameraIds)
            {
                var c = anim.RestOf(id);
                var o = new JsonObject
                {
                    ["pos"] = new JsonArray(c.Position.X, c.Position.Y, c.Position.Z),
                    ["yaw"] = c.Yaw, ["pitch"] = c.Pitch, ["roll"] = c.Roll, ["fov"] = c.Fov,
                };
                if (anim.AttachedTo(id) is { } layer) o["attach"] = layer;
                if (anim.FloatingOrigin(id)) o["origin"] = "camera";
                if (!anim.TimeMapOf(id).IsIdentity) o["timescale"] = anim.TimeMapOf(id).Write();
                cameras[id] = o;
            }
            project.Insert(project.IndexOf("animation"), "cameras", cameras);
        }
        return project;
    }

    static JsonObject WriteLayer(Layer l)
    {
        var o = new JsonObject { ["id"] = l.Id, ["name"] = l.Name, ["visible"] = l.Visible };
        switch (l)
        {
            case MeshLayer m: o["kind"] = "mesh"; o["path"] = m.Asset.SourcePath; o["motion"] = m.Motion == MeshMotion.Free ? "free" : "keyframed"; break;
            case LightLayer li:
                o["kind"] = "light"; o["type"] = li.Type.ToString(); o["shape"] = li.Shape.ToString(); o["shadows"] = li.CastShadows;
                o["env"] = li.EnvironmentPath; o["background"] = li.ShowAsBackground; o["target"] = li.TargetLayerId; o["targetSubmesh"] = li.TargetSubmesh;
                o["ground"] = new JsonArray(li.GroundColor.X, li.GroundColor.Y, li.GroundColor.Z);
                break;
            case CustomLayer c: o["kind"] = "custom"; o["path"] = c.Path; break;
            case AccretionDiskLayer d: o["kind"] = "disk"; o["target"] = d.TargetLayerId; break;
            case StarFieldLayer: o["kind"] = "stars"; break;
            case WormholeLayer wh: o["kind"] = "wormhole"; o["motion"] = wh.Motion == WormholeMotion.Free ? "free" : "keyframed"; break;
            case StarLayer st: o["kind"] = "star"; o["target"] = st.TargetLayerId; break;
            case PlanetLayer pl: o["kind"] = "planet"; o["target"] = pl.TargetLayerId; break;
            case SwarmLayer sw:
                o["kind"] = "swarm"; o["path"] = sw.AssetDir; o["target"] = sw.WormholeId;
                if (sw.Flybys.Count > 0) o["flybys"] = new JsonArray(sw.Flybys.Select(f => (JsonNode)f.ToJson()).ToArray());
                if (sw.Formation is { } formation) o["formation"] = formation.ToJson();
                break;
        }
        var values = new JsonObject();
        foreach (var p in l.Params()) values[p.Id] = Math.Round(p.Get(), 6);
        o["params"] = values;
        return o;
    }

    /// <summary>Read a project into the scene, meshes imported on the calling thread (for a scene with no window).</summary>
    public static ProjectLoad Read(JsonNode root, IRenderScene scene, SceneAnimation anim) =>
        ReadCoreAsync(root, scene, anim, path => new ValueTask<MeshAsset>(MeshImporter.Import(path))).AsTask().GetAwaiter().GetResult();

    /// <summary>Read a project into the scene, meshes imported on the thread pool; the scene is written on the caller's
    /// context (the UI thread for the preview).</summary>
    public static Task<ProjectLoad> ReadAsync(JsonNode root, IRenderScene scene, SceneAnimation anim) =>
        ReadCoreAsync(root, scene, anim, path => new ValueTask<MeshAsset>(Task.Run(() => MeshImporter.Import(path)))).AsTask();

    /// <summary>Rebuild the layers, then read the animation so their curves find their properties.</summary>
    static async ValueTask<ProjectLoad> ReadCoreAsync(JsonNode root, IRenderScene scene, SceneAnimation anim, Func<string, ValueTask<MeshAsset>> import)
    {
        scene.Layers.Clear();
        anim.ClearLayers();
        anim.ClearCameras();
        var music = (string?)root["music"] is { Length: > 0 } m ? m : null;
        if (root["camera"] is JsonObject cam && cam["pos"] is JsonArray pos)
            scene.Camera = new KerrCamera(new Vec3((double)pos[0]!, (double)pos[1]!, (double)pos[2]!), (double)cam["yaw"]!, (double)cam["pitch"]!, (double)cam["roll"]!, (double)cam["fov"]!);
        var problems = new List<string>();
        if (root["camera"] is JsonObject mainCam && Origin(mainCam, "main camera", problems)) anim.SetFloatingOrigin(SceneAnimation.MainCamera, true);
        if (root["scene"] is JsonObject sc)
        {
            scene.Exposure = (double?)sc["exposure"] ?? 0; scene.Grade = (bool?)sc["grade"] ?? false;
            scene.ShowGuides = (bool?)sc["grid"] ?? true;
            scene.LightSpeed = (double?)sc["lightSpeed"] ?? 10;
            if (sc["spin"] is not null)
                try { MigrateBuiltInBlackHole(root, sc); }
                catch (Exception ex) { problems.Add("the built-in black hole could not be turned into a layer: " + ex.Message); }
        }
        foreach (var o in (root["layers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            try
            {
                var id = (string)o["id"]!;
                Layer layer;
                switch ((string?)o["kind"])
                {
                    case "mesh":
                        var path = (string)o["path"]!;
                        // projects from before free fall existed keep their meshes on their keys
                        layer = new MeshLayer(await import(path)) { Id = id, Motion = (string?)o["motion"] == "free" ? MeshMotion.Free : MeshMotion.Keyframed };
                        break;
                    case "light":
                        var li = new LightLayer(Enum.Parse<LightType>((string)o["type"]!)) { Id = id };
                        li.Shape = Enum.Parse<AreaShape>((string)o["shape"]!); li.CastShadows = (bool)o["shadows"]!;
                        li.EnvironmentPath = (string?)o["env"]; li.ShowAsBackground = (bool)o["background"]!; li.TargetLayerId = (string?)o["target"]; li.TargetSubmesh = (int?)o["targetSubmesh"] ?? -1;
                        if (o["ground"] is JsonArray g) li.GroundColor = new Vector3((float)g[0]!, (float)g[1]!, (float)g[2]!);
                        if (li.Type == LightType.Environment && li.EnvironmentPath is { Length: > 0 } env && !File.Exists(env))
                            problems.Add($"{(string?)o["name"]}: the environment map {env} was not found; the sky gradient is used instead");
                        layer = li;
                        break;
                    case "custom":
                        layer = new CustomLayer((string)o["path"]!) { Id = id };
                        break;
                    case "disk":
                        layer = new AccretionDiskLayer { Id = id, TargetLayerId = (string?)o["target"] };
                        break;
                    case "stars":
                        layer = new StarFieldLayer { Id = id };
                        break;
                    case "wormhole":
                        layer = new WormholeLayer { Id = id, Motion = (string?)o["motion"] == "keyframed" ? WormholeMotion.Keyframed : WormholeMotion.Free };
                        break;
                    case "star":
                        layer = new StarLayer { Id = id, TargetLayerId = (string?)o["target"] };
                        break;
                    case "planet":
                        layer = new PlanetLayer { Id = id, TargetLayerId = (string?)o["target"] };
                        break;
                    case "swarm":
                        var swl = new SwarmLayer { Id = id, AssetDir = (string?)o["path"] ?? "", WormholeId = (string?)o["target"] };
                        if (o["flybys"] is JsonArray flybys) swl.Flybys = [.. flybys.Where(f => f is not null).Select(Swarm.SwarmFlyby.FromJson!)];
                        if (o["formation"] is { } formation) swl.Formation = Swarm.FormationSpec.FromJson(formation);
                        layer = swl;
                        break;
                    case var kind:
                        problems.Add($"{(string?)o["name"]}: the layer kind \"{kind}\" is not known to this version, so the layer was skipped");
                        continue;
                }
                layer.Name = (string)o["name"]!; layer.Visible = (bool)o["visible"]!;
                if (o["params"] is JsonObject values)
                    foreach (var p in layer.Params()) if (values[p.Id] is JsonValue v) p.Set((double)v);
                scene.Layers.Add(layer);
                anim.SyncLayer(layer);
            }
            catch (Exception ex) { problems.Add($"{(string?)o["name"]}: {ex.Message}"); }
        }
        // cameras after the layers (an attach names one) and before the animation (its curves name the cameras)
        if (root["cameras"] is JsonObject cameras)
            foreach (var (id, node) in cameras)
                try
                {
                    var c = node as JsonObject ?? throw new FormatException("not an object");
                    var p = c["pos"] as JsonArray ?? throw new FormatException("no pos");
                    var rest = new KerrCamera(new Vec3((double)p[0]!, (double)p[1]!, (double)p[2]!), (double)c["yaw"]!, (double)c["pitch"]!, (double)c["roll"]!, (double)c["fov"]!);
                    var attach = (string?)c["attach"] is { Length: > 0 } l ? l : null;
                    if (attach is not null && scene.Layers.Items.All(x => x.Id != attach))
                    {
                        problems.Add($"camera “{id}” is attached to “{attach}”, which the project has no layer for");
                        attach = null;
                    }
                    anim.AddCamera(id, rest, attach, Origin(c, $"camera “{id}”", problems));
                    if (c["timescale"] is { } ts)
                        try { anim.SetTimeMap(id, TimeMap.Read(ts)); }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NullReferenceException or FormatException)
                        { problems.Add($"camera “{id}”: its timescale could not be read ({ex.Message}); it runs at film speed"); }
                }
                catch (Exception ex) { problems.Add($"camera “{id}”: {ex.Message}"); }
        var summary = $"{scene.Layers.Items.Count} layers";
        if (root["animation"] is JsonNode a && anim.Read(a, scene, out var s)) summary += " and " + s;
        if (problems.Count > 0) summary += $" ({problems.Count} could not load: {string.Join("; ", problems)})";
        return new ProjectLoad(summary, problems, music, (double?)root["animation"]?["duration"]);
    }

    /// <summary>A camera object's <c>"origin"</c>: <c>"camera"</c> is the floating origin (Ruling 10), absent or
    /// <c>"world"</c> is none; anything else is a problem, read as none.</summary>
    static bool Origin(JsonObject camera, string what, List<string> problems)
    {
        if (camera["origin"] is not { } node) return false;
        var v = node.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string?)node : null;
        if (v is "camera") return true;
        if (v is not "world") problems.Add($"{what}: origin “{node.ToJsonString()}” is not \"camera\" or \"world\"; the world's origin is used");
        return false;
    }

    /// <summary>
    /// mograph-project/1 files had the black hole built into the renderer, set in "scene". Gravity is part of the engine
    /// now: the hole becomes what it physically is, a mass of 1 M squeezed inside its own horizon (a sphere of radius
    /// 0.5), with the old spin, an accretion disk layer around it and a star field. The old scene curves (spin, disk
    /// radius, temperature, rotation) move onto those layers' parameters.
    /// </summary>
    static void MigrateBuiltInBlackHole(JsonNode root, JsonObject sc)
    {
        var hole = Guid.NewGuid().ToString("N")[..8]; var disk = Guid.NewGuid().ToString("N")[..8];
        if (root["layers"] is not JsonArray layers) root["layers"] = layers = [];
        layers.Add(new JsonObject
        {
            ["id"] = hole, ["kind"] = "mesh", ["path"] = "primitive:sphere", ["name"] = "Black hole", ["visible"] = true,
            ["params"] = new JsonObject { ["scale"] = .5, ["mass"] = 1.0, ["spin"] = (double?)sc["spin"] ?? .6 },
        });
        layers.Add(new JsonObject
        {
            ["id"] = disk, ["kind"] = "disk", ["target"] = hole, ["name"] = "Accretion disk", ["visible"] = true,
            ["params"] = new JsonObject
            {
                ["opacity"] = (bool?)sc["showDisk"] ?? true ? 1.0 : 0.0, ["outer"] = (double?)sc["diskOuter"] ?? 24,
                ["temperature"] = (double?)sc["temperature"] ?? 6500, ["rate"] = (double?)sc["diskRate"] ?? 4,
                ["doppler"] = (bool?)sc["doppler"] ?? true ? 1.0 : 0.0,
            },
        });
        layers.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString("N")[..8], ["kind"] = "stars", ["name"] = "Stars", ["visible"] = true });
        foreach (var c in (root["animation"]?["curves"] as JsonArray ?? []).OfType<JsonObject>())
            c["id"] = (string?)c["id"] switch
            {
                "spin" => $"layer.{hole}.spin", "diskOuter" => $"layer.{disk}.outer",
                "temperature" => $"layer.{disk}.temperature", "diskRate" => $"layer.{disk}.rate", var other => other,
            };
    }
}
