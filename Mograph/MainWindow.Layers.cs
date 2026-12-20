using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Platform.Storage;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Mograph.Controls.Timeline;

namespace Mograph;

/// <summary>Layers: the panels, their keys on the shared curves, and the project file that saves them.</summary>
public partial class MainWindow
{
    void SetupLayers()
    {
        var stack = Preview.Layers;
        LayersView.Stack = stack; InspectorView.Stack = stack;
        LayersView.PlacementPoint = PlacementPoint;
        LayersView.ShadersFolder = ShadersFolder;
        LayersView.SelectionChanged += l => InspectorView.Layer = l;
        LayersView.OpenRequested += _ => ShowInspector();
        LayersView.LayerAdded += l => { _anim.SyncLayer(l); ImportMeshAnimation(l); CurvesChanged(); };
        LayersView.LayerRemoved += l => { _anim.RemoveLayer(l); CurvesChanged(); KeysChanged(null); };
        InspectorView.IsKeyed = _anim.IsKeyed;
        InspectorView.ParamsChanged += l => { _anim.SyncLayer(l); CurvesChanged(); InspectorView.SyncValues(); };
        InspectorView.KeyRequested += (l, p) =>
        {
            if (_anim.Find(SceneAnimation.CurveId(l, p)) is not { } prop) { _anim.SyncLayer(l); prop = _anim[SceneAnimation.CurveId(l, p)]; CurvesChanged(); }
            var t = Timecode.SnapToFrame(Timeline.Time, Fps);
            _anim.Key(prop, t, p.Get());
            Animation.Editor.ActiveCurve = prop.Curve;
            CurvesChanged();
            KeysChanged($"Keyed {prop.Curve.Name} at {Timecode.Format(t, Fps)}.");
        };
        Preview.ShaderBuilt += error =>
        {
            InspectorView.ShaderBuilt();
            LayersView.SetStatus(error is null ? "Custom shaders compiled." : "A custom shader did not compile; the last good build keeps rendering. Details are in the Inspector.");
        };
    }

    /// <summary>Key a newly added mesh layer's joints from the file's first animation clip, from the start of the timeline.</summary>
    internal void ImportMeshAnimation(Layer l)
    {
        if (l is not MeshLayer { Asset.Clips.Count: > 0 } m) return;
        var clip = m.Asset.Clips[0];
        var n = _anim.ImportClip(m, clip, 0, Fps);
        if (n == 0) return;
        KeysChanged($"Imported the animation “{clip.Name}” ({clip.Duration:0.##} s) into {n} joint curves of {m.Name}." +
            (m.Asset.Clips.Count > 1 ? $" The file has {m.Asset.Clips.Count - 1} more clip(s); only the first is keyed." : ""));
    }

    /// <summary>The curve list changed (a layer came or went, or its parameters changed): hand it to the editor again.</summary>
    void CurvesChanged() => Animation.Editor.Curves = _anim.Curves;

    /// <summary>A point in front of the camera, close enough that a 2 M object reads clearly.</summary>
    Vector3 PlacementPoint()
    {
        var cam = Preview.Camera; var (f, _, _) = KerrMath.Basis(cam);
        var d = Math.Clamp(cam.Position.Length * 0.25, 3, 12);
        var p = cam.Position + f * d;
        return new Vector3((float)p.X, (float)p.Y, (float)p.Z);
    }

    // ── Project files ────────────────────────────────────────────────────────
    async Task SaveProject()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project", SuggestedFileName = "kerr-scene.mograph.json", DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("Mograph project") { Patterns = ["*.json"] }],
        });
        if (file is null) return;
        if (SaveRefusal() is { } refusal) { SetStatus(refusal.Replace("\n  - ", " · ")); return; }
        var root = ProjectJson();
        RememberProjectPath(file.TryGetLocalPath());
        await using var s = await file.OpenWriteAsync();
        await JsonSerializer.SerializeAsync(s, root);
        SetStatus($"Saved {Preview.Layers.Items.Count} layers and {_anim.Curves.Count(c => c.Keys.Count > 0)} curves to {file.Name}. Meshes, maps and shaders are referenced by path.");
    }

    /// <summary>The open project's own end (its animation's duration), or the default film's when it has none.</summary>
    internal double Duration => _projectEnd ?? FilmProject.Duration;
    double? _projectEnd;
    string? _saveRefusal;

    /// <summary>Why the open project must not be saved, or null when it may: it held layers or cameras that did not load,
    /// which a save would drop (Ruling CE, as the command line refuses).</summary>
    internal string? SaveRefusal() => _saveRefusal;

    internal JsonObject ProjectJson() => ProjectFile.Write(Preview, _anim, _musicPath, Fps, Duration);

    /// <summary>Rebuild the layers and curves from the project, then the UI follow-ups: music, the curve editor.</summary>
    async Task<string> ReadProject(JsonNode root)
    {
        var load = await ProjectFile.ReadAsync(root, Preview, _anim);
        _projectEnd = load.End;
        _saveRefusal = ProjectFile.SaveRefusal("The project", ProjectFile.Lost(root, Preview, _anim), load);
        RebuildTimeline();
        if (load.MusicPath is { } music && File.Exists(music) && !Environment.GetCommandLineArgs().Contains("--capture"))
            _ = LoadMusicPath(music);
        CurvesChanged();
        if (load.Problems.Count > 0) Console.Error.WriteLine("[mograph] " + load.Summary);
        return load.Summary;
    }

    static bool IsProject(JsonNode root) => ProjectFile.IsProject(root);

    /// <summary>Where the project's shader files go: a shaders folder beside the project, or the app's own.</summary>
    internal string ShadersFolder() => _projectDir is { } pd ? Path.Combine(pd, "shaders")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mograph", "shaders");
}
