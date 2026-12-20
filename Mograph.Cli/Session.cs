using System.Text.Json;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;

namespace Mograph.Cli;

/// <summary>A project file opened into a scene with no window: its layers, animation and how the read went.</summary>
sealed class Session
{
    public required string Path { get; init; }
    public required HeadlessScene Scene { get; init; }
    public required SceneAnimation Anim { get; init; }
    public required ProjectLoad Load { get; init; }
    /// <summary>Layers and cameras the file holds that did not load, or lost their attach (an unknown kind, a missing mesh or
    /// shader, a bad camera, an attach to a missing layer): writing the project back would lose them.</summary>
    public required int Lost { get; init; }

    public static Session Open(string path)
    {
        if (!File.Exists(path)) throw new CliException($"the project file {path} was not found");
        JsonNode root;
        try { root = JsonNode.Parse(File.ReadAllText(path)) ?? throw new CliException($"{path} is empty"); }
        catch (JsonException e) { throw new CliException($"{path} is not valid JSON: {e.Message}"); }
        if (root is not JsonObject || !ProjectFile.IsProject(root))
            throw new CliException($"{path} is not a Mograph project (its format is “{(root as JsonObject)?["format"]}”, not {ProjectFile.Format})");
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var load = ProjectFile.Read(root, scene, anim);
        var inFile = (root["layers"] as JsonArray)?.Count ?? 0;   // after a /1 file's built-in black hole became layers
        var cameras = (root["cameras"] as JsonObject)?.Count(c => !anim.CameraIds.Contains(c.Key) || anim.AttachedTo(c.Key) != ((string?)c.Value?["attach"] is { Length: > 0 } a ? a : null)) ?? 0;
        return new Session { Path = path, Scene = scene, Anim = anim, Load = load, Lost = Math.Max(0, inFile - scene.Layers.Items.Count) + cameras };
    }

    /// <summary>Rendering and solving take the project only as it is meant: anything that did not load stops them.</summary>
    public void RequireClean(string doing)
    {
        if (Load.Problems.Count == 0) return;
        throw new CliException($"{Path} did not load cleanly, so nothing was {doing}:\n  - " + string.Join("\n  - ", Load.Problems));
    }

    /// <summary>Write the project back (or to <paramref name="output"/>), refusing when that would drop layers.</summary>
    public void Save(string? output)
    {
        if (Lost > 0)
            throw new CliException($"{Path} has {Lost} layer(s) or camera(s) this version could not load, so it was not changed (writing it back would lose them):\n  - "
                + string.Join("\n  - ", Load.Problems));
        var json = ProjectFile.Write(Scene, Anim, Load.MusicPath, FilmClock.Fps, Load.End ?? FilmClock.Duration).ToJsonString();
        var target = output ?? Path;
        var tmp = target + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, target, overwrite: true);
    }

    // ── Finding things by what a person types ────────────────────────────────
    /// <summary>A layer by its id, or else by its name (any case).</summary>
    public Layer FindLayer(string text)
    {
        var items = Scene.Layers.Items;
        if (items.FirstOrDefault(l => l.Id == text) is { } byId) return byId;
        var named = items.Where(l => string.Equals(l.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count switch
        {
            1 => named[0],
            0 => throw new CliException($"the project has no layer “{text}”; its layers are: " + (items.Count == 0 ? "none" : string.Join(", ", items.Select(l => $"{l.Name} ({l.Id})")))),
            _ => throw new CliException($"“{text}” names {named.Count} layers ({string.Join(", ", named.Select(l => l.Id))}); give the id instead"),
        };
    }

    /// <summary>A layer's parameter by its id (mass, b.tx), or else by its label (any case).</summary>
    public static LayerParam FindParam(Layer layer, string text)
    {
        var ps = layer.Params().ToList();
        return ps.FirstOrDefault(p => p.Id == text) ?? ps.FirstOrDefault(p => string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase))
            ?? throw new CliException($"the layer “{layer.Name}” has no parameter “{text}”; its parameters are: {string.Join(", ", ps.Select(p => p.Id))}");
    }

    public static string KindOf(Layer l) => l switch
    {
        MeshLayer => "mesh", LightLayer => "light", CustomLayer => "custom", AccretionDiskLayer => "disk", StarFieldLayer => "stars",
        WormholeLayer => "wormhole", StarLayer => "star", PlanetLayer => "planet", _ => l.GetType().Name,
    };
}
