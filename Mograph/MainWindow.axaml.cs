using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.LogicalTree;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;
using Mograph.Controls.Timeline;

namespace Mograph;

public partial class MainWindow : Window
{
    List<Cue> _cues = [.. FilmProject.FilmCues];
    readonly SceneAnimation _anim = new();
    readonly Dictionary<string, List<CurveKey>> _markerKeys = [];
    (float[] Peaks, double Seconds, string Name)? _music;
    bool _syncing, _applying;
    const int Fps = FilmProject.Fps;

    public MainWindow()
    {
        InitializeComponent();
        BuildDock();
        SetupLayers();
        SetupAgent();
        RebuildTimeline();
        // an empty project: flat space, the ground grid, looking at the origin
        Preview.Camera = KerrMath.LookAt(new KerrCamera(new Vec3(18, -24, 12), 0, 0, 0, 50));

        PresetBox.ItemsSource = KerrMath.PresetNames;
        PresetBox.SelectionChanged += (_, _) =>
        {
            if (PresetBox.SelectedItem is not string name) return;
            Preview.OrbitPivot = default;
            Preview.Camera = KerrMath.Preset(name, Preview.Spin);
            MarkEdited();
            PresetBox.SelectedItem = null;
            Preview.Focus();
        };
        QualityBox.ItemsSource = Enum.GetValues<PreviewQuality>();
        QualityBox.SelectedItem = PreviewQuality.Balanced;
        QualityBox.SelectionChanged += (_, _) => { if (QualityBox.SelectedItem is PreviewQuality q) Preview.Quality = q; };

        OrbitButton.Click += (_, _) => { Preview.Navigation = CameraNavigation.Orbit; Preview.Camera = KerrMath.LookAt(Preview.Camera, Preview.OrbitPivot); Preview.Focus(); };
        FlyButton.Click += (_, _) => { Preview.Navigation = CameraNavigation.Fly; Preview.Focus(); };
        FovSlider.ValueChanged += (_, e) => { if (!_syncing) { Preview.Camera = Preview.Camera with { Fov = e.NewValue }; MarkEdited(); } };
        RollSlider.ValueChanged += (_, e) => { if (!_syncing) { Preview.Camera = Preview.Camera with { Roll = e.NewValue }; MarkEdited(); } };

        Preview.PropertyChanged += (_, e) =>
        {
            if (e.Property == KerrPreview.CameraProperty) SyncCameraUi();
            else if (e.Property == KerrPreview.NavigationProperty) SyncNavigation();
        };
        Preview.CameraEdited += _ => MarkEdited();

        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.Property == TimelineView.TimeProperty) { Preview.Time = Timeline.Time; ApplyKeys(); }
            else if (e.Property == TimelineView.IsPlayingProperty && Timeline.IsPlaying) { EditedBadge.IsVisible = false; ApplyKeys(); }
            else if (e.Property == TimelineView.SelectedKeyIdProperty) SyncKeyList();
        };
        // dragging a ruler diamond moves every property's key at that time
        Timeline.KeyMarkerMoved += (id, time, committed) =>
        {
            if (!_markerKeys.TryGetValue(id, out var keys)) return;
            foreach (var k in keys) k.Time = time;
            _anim.SortAll(); ApplyKeys(); Animation.Editor.InvalidateVisual();
            if (!committed) return;
            _anim.MergeCoincident(Fps, keys.ToHashSet());
            KeysChanged($"Moved the keys to {Timecode.Format(time, Fps)}.");
            Timeline.SelectedKeyId = MarkerId((int)Math.Round(time * Fps));
        };
        FollowBox.IsCheckedChanged += (_, _) => ApplyKeys();

        Animation.Editor.TimeSource = Timeline;
        Animation.Editor.Curves = _anim.Curves;
        Animation.Editor.Changed += committed => { ApplyKeys(); KeysChanged(null); };

        AddKeyButton.Click += (_, _) => AddKey();
        DeleteKeyButton.Click += (_, _) => DeleteKey();
        PrevKeyButton.Click += (_, _) => JumpKey(-1);
        NextKeyButton.Click += (_, _) => JumpKey(1);
        KeyList.SelectionChanged += (_, _) =>
        {
            if (_syncing || KeyList.SelectedIndex < 0) return;
            var frame = _anim.KeysByFrame(Fps).Keys.ElementAt(KeyList.SelectedIndex);
            Timeline.SelectedKeyId = MarkerId(frame); Timeline.Seek((double)frame / Fps); Timeline.RevealTime((double)frame / Fps);
        };
        foreach (var b in this.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("key")))
            b.Click += (_, _) => KeyProperty((string)b.Tag!);

        OpenButton.Click += async (_, _) => await OpenJson();
        SaveProjectButton.Click += async (_, _) => await SaveProject();
        MusicButton.Click += async (_, _) => await LoadMusic();
        SetupAudioDrop();
        SetupGravity();
        SetupDynamics();
        ExportButton.Click += async (_, _) => await ExportAnimation();

        // window-level shortcuts the controls leave alone; tunnel so a focused slider cannot swallow Space
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        SyncCameraUi(); SyncNavigation(); KeysChanged(null);
        // a project or animation named on the command line opens at startup
        if (Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) is { } startup)
            Opened += async (_, _) => await OpenPath(startup);
        BakeFromCommandLine();
        CaptureFromCommandLine();
        RenderFilmFromCommandLine();
        SetStatus("Drag in the preview to orbit · F toggles fly mode · scrub the timeline and press K to key the camera.");
    }

    // ── Timeline ─────────────────────────────────────────────────────────────
    void RebuildTimeline()
    {
        Timeline.Data = FilmProject.Build(_cues, _music?.Peaks, _music?.Seconds ?? 0, _music?.Name ?? "Soundtrack");
        Timeline.Markers = FilmProject.Markers(_cues);
        Timeline.DataChanged();
    }

    // ── Keys ─────────────────────────────────────────────────────────────────
    static string MarkerId(int frame) => "f" + frame;

    void ApplyKeys()
    {
        if (_applying || FollowBox.IsChecked != true || !_anim.HasKeys) return;
        _applying = true;
        try { _anim.Apply(Timeline.Time, Preview); }
        finally { _applying = false; }
        EditedBadge.IsVisible = false;
    }

    void MarkEdited() { if (_anim.HasCameraKeys && !Timeline.IsPlaying) EditedBadge.IsVisible = true; }

    void AddKey()
    {
        var t = Timecode.SnapToFrame(Timeline.Time, Fps);
        var existed = _anim.KeysByFrame(Fps).ContainsKey((int)Math.Round(t * Fps));
        _anim.KeyCamera(t, Preview);
        EditedBadge.IsVisible = false;
        KeysChanged((existed ? "Updated the camera keys at " : "Keyed the camera at ") + Timecode.Format(t, Fps) + ".");
        Timeline.SelectedKeyId = MarkerId((int)Math.Round(t * Fps));
    }

    void KeyProperty(string id)
    {
        var prop = _anim[id];
        var t = Timecode.SnapToFrame(Timeline.Time, Fps);
        _anim.Key(prop, t, prop.Get(Preview));
        Animation.Editor.ActiveCurve = prop.Curve;
        KeysChanged($"Keyed {prop.Curve.Name.ToLowerInvariant()} at {Timecode.Format(t, Fps)}.");
    }

    void DeleteKey()
    {
        if (Timeline.SelectedKeyId is not { } id || !_markerKeys.TryGetValue(id, out var keys)) return;
        foreach (var c in _anim.Curves) c.Keys.RemoveAll(keys.Contains);
        Timeline.SelectedKeyId = null;
        KeysChanged($"Deleted {keys.Count} keys."); ApplyKeys();
    }

    void JumpKey(int dir)
    {
        var now = (int)Math.Round(Timeline.Time * Fps);
        var frames = _anim.KeysByFrame(Fps).Keys;
        int? next = dir < 0 ? frames.Where(f => f < now).Cast<int?>().LastOrDefault() : frames.Where(f => f > now).Cast<int?>().FirstOrDefault();
        if (next is not { } f) return;
        Timeline.SelectedKeyId = MarkerId(f); Timeline.Seek((double)f / Fps); Timeline.RevealTime((double)f / Fps);
    }

    /// <summary>Rebuild the ruler diamonds (one per keyed frame, across all properties), the key list and the panel header.</summary>
    void KeysChanged(string? message)
    {
        _markerKeys.Clear();
        foreach (var (frame, keys) in _anim.KeysByFrame(Fps)) _markerKeys[MarkerId(frame)] = keys;
        Timeline.KeyMarkers = [.. _markerKeys.Select(kv => new TimelineKeyMarker { Id = kv.Key, Time = kv.Value[0].Time })];
        Timeline.InvalidateVisual();
        Animation.Sync();
        SyncKeyList();
        if (message is not null) SetStatus(message);
    }

    void SyncKeyList()
    {
        _syncing = true;
        var byFrame = _anim.KeysByFrame(Fps);
        var cameraCount = _anim.Properties.Count(p => p.Set is null);
        KeyList.ItemsSource = byFrame.Select(kv =>
        {
            var props = _anim.Properties.Where(p => p.Curve.Keys.Any(kv.Value.Contains)).ToList();
            var cam = props.Count(p => p.Set is null);
            var names = new List<string>();
            if (cam == cameraCount) names.Add("camera"); else if (cam > 0) names.AddRange(props.Where(p => p.Set is null).Select(p => p.Curve.Name.ToLowerInvariant()));
            names.AddRange(props.Where(p => p.Set is not null).Select(p => p.Curve.Name.ToLowerInvariant()));
            return $"{Timecode.Format((double)kv.Key / Fps, Fps)}  {string.Join(", ", names)}";
        }).ToList();
        KeyList.SelectedIndex = byFrame.Keys.ToList().IndexOf(Timeline.SelectedKeyId is { } id && id.StartsWith('f') && int.TryParse(id[1..], out var f) ? f : int.MinValue);
        _syncing = false;
    }

    void SyncCameraUi()
    {
        _syncing = true;
        FovSlider.Value = Preview.Camera.Fov; FovText.Text = $"{Preview.Camera.Fov:0}°";
        RollSlider.Value = Preview.Camera.Roll; RollText.Text = $"{Preview.Camera.Roll:0}°";
        _syncing = false;
    }

    void SyncNavigation()
    {
        var fly = Preview.Navigation == CameraNavigation.Fly;
        OrbitButton.IsChecked = !fly; FlyButton.IsChecked = fly;
        HelpText.Text = fly
            ? "Fly: drag to look · right-drag or two fingers to pan · W A S D Q E move · pinch or wheel FOV · F orbit · K key"
            : "Orbit: drag · right-drag or two fingers to pan · pinch or wheel to dolly · double-click recentres · F fly · K key";
    }

    void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        var none = e.KeyModifiers == KeyModifiers.None;
        switch (e.Key)
        {
            case Key.Space when none: Timeline.Toggle(); break;
            case Key.K when none: AddKey(); break;
            case Key.G when none: Preview.ShowGuides = !Preview.ShowGuides; break;
            case Key.OemOpenBrackets when none: JumpKey(-1); break;
            case Key.OemCloseBrackets when none: JumpKey(1); break;
            case Key.Back or Key.Delete when none && Timeline.SelectedKeyId is not null && e.Source is not CurveEditor: DeleteKey(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ── Files ────────────────────────────────────────────────────────────────
    async Task OpenJson()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a project, cue sheet or animation", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0) return;
        RememberProjectPath(files[0].TryGetLocalPath());
        await using var s = await files[0].OpenReadAsync();
        await OpenStream(s, files[0].Name);
    }

    async Task OpenPath(string path) { RememberProjectPath(path); await using var s = File.OpenRead(path); await OpenStream(s, Path.GetFileName(path)); }

    internal async Task OpenStream(Stream s, string name)
    {
        try
        {
            var root = await JsonNode.ParseAsync(s) ?? throw new InvalidDataException();
            if (IsProject(root))
            {
                var loaded = await ReadProject(root);
                KeysChanged($"Opened {loaded} from {name}."); ApplyKeys(); Animation.Editor.FitValues();
                LayersView.SelectedLayer = null; ShowLayers();
            }
            else if (_anim.Read(root, Preview, out var summary))
            {
                KeysChanged($"Imported {summary} from {name}."); ApplyKeys(); Animation.Editor.FitValues();
            }
            else if (FilmProject.ReadCues(root) is { } cues)
            {
                _cues = cues; RebuildTimeline();
                SetStatus($"Showing {cues.Count} cues from {name}.");
            }
            else SetStatus("That file is neither a kerr-cues/1 sheet nor kerr-camera animation.");
        }
        catch (Exception ex) { SetStatus("Could not read that file: " + ex.Message); }
    }

    async Task LoadMusic()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load the soundtrack", AllowMultiple = false,
            FileTypeFilter = [AudioFileType],
        });
        if (files.Count == 0) return;
        await LoadMusicFile(files[0]);
    }

    async Task ExportAnimation()
    {
        if (!_anim.HasKeys) { SetStatus("There are no keys to export yet."); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export animation", SuggestedFileName = "camera-keys.json", DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (file is null) return;
        var json = _anim.Write(Preview, Fps, FilmProject.Duration); // reads the preview, so on the UI thread
        await using var s = await file.OpenWriteAsync();
        await using var w = new StreamWriter(s);
        await w.WriteAsync(json);
        // the layer scene for the offline renderer, beside the keys
        var bakeNote = "";
        if (Preview.Layers.Items.Count > 0 && file.TryGetLocalPath() is { } local)
        {
            var dir = Path.Combine(Path.GetDirectoryName(local)!, Path.GetFileNameWithoutExtension(local) + ".scene");
            var n = BakeOffline(dir);
            bakeNote = $" The layer scene ({n} frames) for kerr --mograph is in {Path.GetFileName(dir)}.";
        }
        SetStatus($"Exported {_anim.Curves.Count(c => c.Keys.Count > 0)} curves and {Math.Round(FilmProject.Duration * Fps) + 1} baked frames to {file.Name}.{bakeNote}");
    }

    void SetStatus(string text) => StatusText.Text = text;
}
