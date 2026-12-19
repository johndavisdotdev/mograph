using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using T = Mograph.Controls.Timeline.TimelineTheme;

namespace Mograph.Controls.Layers;

/// <summary>
/// The selected layer's properties. Every number has a slider, a typed field and a key button (◆ keyed, ◇ not) that
/// keys it at the playhead through the same curves as the camera. Joints are edited one at a time from a picker.
/// </summary>
public class LayerInspector : ScrollViewer
{
    readonly StackPanel _root = new() { Margin = new Thickness(12, 6, 12, 14), Spacing = 2 };
    readonly List<(LayerParam P, Slider S, TextBox Box, Button Key)> _rows = [];
    Layer? _layer;
    LayerStack? _stack;
    bool _syncing;
    int _joint;
    FileSystemWatcher? _watcher;

    // Avalonia finds control themes by exact type: without this the inspector gets no ScrollViewer template, so its
    // content is laid out at full height and never scrolls
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public LayerInspector()
    {
        Content = _root; Background = new ImmutableSolidColorBrush(T.Chrome);
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        Rebuild();
    }

    public LayerStack? Stack
    {
        get => _stack;
        set { if (_stack is not null) _stack.Changed -= OnChanged; _stack = value; if (value is not null) value.Changed += OnChanged; }
    }

    public Layer? Layer { get => _layer; set { if (_layer == value) return; _layer = value; _joint = 0; Rebuild(); Watch(); } }

    /// <summary>Key the parameter at the playhead.</summary>
    public event Action<Layer, LayerParam>? KeyRequested;
    /// <summary>A custom shader's parameters changed (reload): the animation needs new curves.</summary>
    public event Action<Layer>? ParamsChanged;
    /// <summary>"Open in editor" on a custom layer; without a handler the file opens in the system's text editor.</summary>
    public event Action<CustomLayer>? EditRequested;
    public Func<Layer, LayerParam, bool>? IsKeyed { get; set; }

    void OnChanged(Layer? l, LayerChange c)
    {
        if (_layer is null) return;
        if (_stack is not null && !_stack.Items.Contains(_layer)) { Layer = null; return; }
        if (l != _layer) { if (c.HasFlag(LayerChange.Structure) && _layer is LightLayer { Type: LightType.MeshEmissive } or AccretionDiskLayer or BodyLookLayer) Rebuild(); return; }
        if (c.HasFlag(LayerChange.Structure) || c.HasFlag(LayerChange.Shader)) Rebuild(); else SyncValues();
    }

    /// <summary>Refresh values and key markers (after scrubbing applied the curves, or keys changed).</summary>
    public void SyncValues()
    {
        _syncing = true;
        foreach (var (p, s, box, key) in _rows)
        {
            var v = p.Get();
            s.Value = Math.Clamp(v, s.Minimum, s.Maximum);
            if (!box.IsFocused) box.Text = Format(p, v);
            var keyed = _layer is not null && IsKeyed?.Invoke(_layer, p) == true;
            key.Content = keyed ? "◆" : "◇";
        }
        _syncing = false;
    }

    static string Format(LayerParam p, double v) => p.Format == "0%" ? (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : v.ToString(p.Format, CultureInfo.InvariantCulture) + (p.Unit is "" or "×" ? "" : " " + p.Unit);

    static TextBlock Head(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new ImmutableSolidColorBrush(T.TextOnFill), Margin = new Thickness(0, 12, 0, 4) };
    static TextBlock Dim(string text) => new() { Text = text, FontSize = 11, Foreground = new ImmutableSolidColorBrush(T.TextDim), TextWrapping = TextWrapping.Wrap };

    void Rebuild()
    {
        _root.Children.Clear(); _rows.Clear();
        var l = _layer;
        if (l is null) { _root.Children.Add(Dim("Select a layer in the Layers tab to edit it here.")); return; }

        var name = new TextBox { Text = l.Name, FontSize = 13 };
        name.LostFocus += (_, _) => { if (name.Text is { Length: > 0 } t && t != l.Name) { l.Name = t; ParamsChanged?.Invoke(l); } };
        name.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Focus(); };
        _root.Children.Add(name);
        var kind = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var visible = new CheckBox { Content = "Visible", IsChecked = l.Visible };
        visible.IsCheckedChanged += (_, _) => l.Visible = visible.IsChecked == true;
        DockPanel.SetDock(visible, Dock.Right); kind.Children.Add(visible);
        kind.Children.Add(new TextBlock { Text = l.Glyph + "  " + l.KindLabel, VerticalAlignment = VerticalAlignment.Center, Foreground = new ImmutableSolidColorBrush(T.Brand), FontSize = 12 });
        _root.Children.Add(kind);

        switch (l)
        {
            case MeshLayer m: MeshExtras(m); break;
            case LightLayer li: LightExtras(li); break;
            case CustomLayer c: CustomExtras(c); break;
            case AccretionDiskLayer d: DiskExtras(d); break;
            case BodyLookLayer b: LookExtras(b); break;
            case WormholeLayer wh: WormholeExtras(wh); break;
        }

        var ps = l.Params().ToList();
        string? group = null;
        foreach (var p in ps)
        {
            if (p.Group.StartsWith("Joint ", StringComparison.Ordinal)) continue;
            if (p.Group != group) { group = p.Group; _root.Children.Add(Head(group)); }
            AddRow(p);
        }
        if (l is MeshLayer mesh && mesh.Asset.Joints.Count > 0) JointSection(mesh, ps);
        SyncValues();
    }

    void AddRow(LayerParam p)
    {
        var l = _layer!;
        var label = new TextBlock { Text = p.Name, FontSize = 11, Foreground = new ImmutableSolidColorBrush(T.TextDim), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var box = new TextBox { FontSize = 11, MinHeight = 22, Padding = new Thickness(4, 1), Width = 78, HorizontalContentAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Menlo, Consolas, monospace") };
        var key = new Button { Content = "◇", Padding = new Thickness(5, 0), Margin = new Thickness(4, 0, 0, 0), FontSize = 10, MinHeight = 18, Background = Brushes.Transparent, Foreground = new ImmutableSolidColorBrush(T.Brand), Focusable = false };
        ToolTip.SetTip(key, $"Key {p.Name.ToLowerInvariant()} at the playhead");
        // Value is given with the range so the slider never clamps its default 0 up to Minimum and writes that into the layer
        var slider = new Slider { Minimum = p.Min, Maximum = p.Max, Value = Math.Clamp(p.Get(), p.Min, p.Max), Margin = new Thickness(0, -10, 0, -6) };
        slider.ValueChanged += (_, e) => { if (!_syncing) { p.Set(e.NewValue); _syncing = true; box.Text = Format(p, p.Get()); _syncing = false; } };
        void Commit()
        {
            var t = (box.Text ?? "").Trim();
            if (p.Unit.Length > 1 && t.EndsWith(p.Unit, StringComparison.Ordinal)) t = t[..^p.Unit.Length];
            t = t.TrimEnd('%', '°', 'M', '×', ' ');
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) p.Set(p.Format == "0%" ? v / 100 : v);
            SyncValues();
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { Commit(); e.Handled = true; } };
        key.Click += (_, _) => { KeyRequested?.Invoke(l, p); SyncValues(); };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 4, 0, 0) };
        top.Children.Add(label);
        Grid.SetColumn(box, 1); top.Children.Add(box);
        Grid.SetColumn(key, 2); top.Children.Add(key);
        _root.Children.Add(top); _root.Children.Add(slider);
        _rows.Add((p, slider, box, key));
    }

    void JointSection(MeshLayer m, List<LayerParam> ps)
    {
        _root.Children.Add(Head("Skeleton"));
        var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = Enumerable.Range(0, m.Asset.Joints.Count).Select(j => (j == _joint ? "" : "") + Indent(m, j) + m.JointLabel(j).Split('/')[^1]).ToList(), SelectedIndex = _joint };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedIndex >= 0 && pick.SelectedIndex != _joint) { _joint = pick.SelectedIndex; Rebuild(); } };
        _root.Children.Add(pick);
        _root.Children.Add(Dim(m.JointLabel(_joint)));
        foreach (var p in ps.Where(p => p.Id.StartsWith($"joint{_joint}.", StringComparison.Ordinal))) AddRow(p);
        var reset = new Button { Content = "Reset pose", Padding = new Thickness(8, 3), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        ToolTip.SetTip(reset, "Every joint back to its rest pose (keys are kept)");
        reset.Click += (_, _) => { foreach (var p in ps.Where(p => p.Id.StartsWith("joint", StringComparison.Ordinal))) p.Set(0); SyncValues(); };
        _root.Children.Add(reset);
        static string Indent(MeshLayer m, int j) { var d = 0; for (var p = m.Asset.Joints[j].Parent; p >= 0; p = m.Asset.Joints[p].Parent) d++; return new string(' ', d * 3); }
    }

    void MeshExtras(MeshLayer m)
    {
        var motion = new ComboBox
        {
            ItemsSource = new[] { "Keyframed (gravity does not move it)", "Free fall from initial conditions" },
            SelectedIndex = m.Motion == MeshMotion.Free ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 2),
        };
        ToolTip.SetTip(motion, "Free fall: the start position, start velocity and acceleration (thrust, may be keyed) are set here, and the path after film time 0 is a solution of the field equations through every massive mesh's gravity.");
        motion.SelectionChanged += (_, _) => m.Motion = motion.SelectedIndex == 1 ? MeshMotion.Free : MeshMotion.Keyframed;
        _root.Children.Add(motion);
        var a = m.Asset;
        _root.Children.Add(Dim($"{Path.GetFileName(a.SourcePath)} · {a.Positions.Length:N0} vertices · {a.TriangleCount:N0} triangles · {a.Submeshes.Count} submeshes{(a.Joints.Count > 0 ? $" · {a.Joints.Count} joints" : "")}"));
        if (a.Notes.Count > 0) _root.Children.Add(Dim(string.Join("\n", a.Notes.Select(n => "· " + n))));
        // materials: factors and the maps that multiply them
        _root.Children.Add(Dim(string.Join("\n", a.Submeshes.Select(sm =>
        {
            static string C(System.Numerics.Vector3 v) => $"{v.X:0.##} {v.Y:0.##} {v.Z:0.##}";
            var maps = sm.Maps().Select(m => $"{m.Slot} ← {a.Textures[m.Map.Texture].Name}{(m.Map.Channel switch { 0 => ".r", 1 => ".g", 2 => ".b", 3 => ".a", _ => "" })}").ToList();
            return $"{sm.Name}: colour {C(sm.BaseColor)} · opacity {sm.Opacity:0.##}{(sm.AlphaCutoff >= 0 ? $" (cutoff {sm.AlphaCutoff:0.##})" : "")} · roughness {sm.Roughness:0.##} · metalness {sm.Metallic:0.##}" +
                (sm.Emission != default ? $" · emission {C(sm.Emission)}" : "") + (maps.Count > 0 ? "\n    maps: " + string.Join(", ", maps) : "");
        }))));
    }

    void WormholeExtras(WormholeLayer w)
    {
        var motion = new ComboBox
        {
            ItemsSource = new[] { "Mouths fall freely from initial conditions", "Keyframed (gravity does not move the mouths)" },
            SelectedIndex = w.Motion == WormholeMotion.Free ? 0 : 1, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 2),
        };
        ToolTip.SetTip(motion, "Free fall: each mouth's start position and start velocity are set here, and after film time 0 it moves through the field of every mass and of the other mouths. Keyframed: the mouths sit where their position keys put them.");
        motion.SelectionChanged += (_, _) => w.Motion = motion.SelectedIndex == 0 ? WormholeMotion.Free : WormholeMotion.Keyframed;
        _root.Children.Add(motion);
        var horizon = w.Radius / Math.PI;
        string M(string name, WormholeMouth m) => $"{name}: mass {(m.SimMass ?? m.Mass):0.###} M{((m.SimMass ?? m.Mass) >= horizon ? " — inside its own horizon: this mouth is a black hole" : "")}";
        _root.Children.Add(Dim($"Now · {M("A", w.A)} · {M("B", w.B)} · B is later by {(w.SimOffset ?? w.Offset):0.###} s\n" +
            $"A mouth becomes a black hole when its mass reaches radius/π = {horizon:0.###} M. Mass that passes through adds to the mouth it entered and is taken from the one it left. " +
            "The throat is held open by negative energy that is not simulated: it does not collapse here."));
    }

    void LookExtras(BodyLookLayer b)
    {
        _root.Children.Add(Dim(b is StarLayer
            ? "Draws a mesh as a star: colour and brightness from its temperature, limb darkening, granulation, spots, chromosphere and corona. It lights the scene from wherever the mesh is."
            : "Draws a mesh as a rocky planet with oceans, clouds and an atmosphere lit by the scene's star surface. The mesh keeps its mass and motion."));
        var meshes = _stack?.Items.OfType<MeshLayer>().ToList() ?? [];
        var target = new ComboBox
        {
            ItemsSource = meshes.Select(m => m.Name).ToList(), SelectedIndex = meshes.FindIndex(m => m.Id == b.TargetLayerId),
            PlaceholderText = meshes.Count == 0 ? "Add a mesh (a sphere) first" : "The mesh it is drawn on", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0),
        };
        ToolTip.SetTip(target, "The look is the sphere about this mesh's origin that holds the mesh; it follows the mesh's keys or simulated motion");
        target.SelectionChanged += (_, _) => { if (target.SelectedIndex >= 0 && b.TargetLayerId != meshes[target.SelectedIndex].Id) b.TargetLayerId = meshes[target.SelectedIndex].Id; };
        _root.Children.Add(target);
    }

    void DiskExtras(AccretionDiskLayer d)
    {
        var bodies = _stack?.Items.OfType<MeshLayer>().Where(m => m.Mass > 0).ToList() ?? [];
        var target = new ComboBox
        {
            ItemsSource = bodies.Select(m => m.Name).ToList(), SelectedIndex = bodies.FindIndex(m => m.Id == d.TargetLayerId),
            PlaceholderText = bodies.Count == 0 ? "Give a mesh some mass first" : "The body it orbits", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0),
        };
        ToolTip.SetTip(target, "The disk lies in this mesh's own x–y plane; radii are multiples of its mass");
        target.SelectionChanged += (_, _) => { if (target.SelectedIndex >= 0 && d.TargetLayerId != bodies[target.SelectedIndex].Id) d.TargetLayerId = bodies[target.SelectedIndex].Id; };
        _root.Children.Add(target);
    }

    void LightExtras(LightLayer l)
    {
        var hint = l.Type switch
        {
            LightType.Point => "Light from one point in every direction, falling off with the square of distance.",
            LightType.Spot => "A cone of light from a point; the edge softness blends the cone's rim.",
            LightType.Directional => "Parallel light from one direction, like the Sun. Position does not matter.",
            LightType.Area => "Light from a shape, sampled for soft shadows. Rectangles and disks light the side they face.",
            LightType.Environment => "Light from all around, from an HDRI or a sky gradient. Shown behind the scene, lensed by the hole, when Background is on.",
            LightType.MeshEmissive => "Makes a mesh layer glow and light the scene from its surface.",
            _ => "A uniform fill so shadowed sides stay readable; occlusion darkens it in creases.",
        };
        _root.Children.Add(Dim(hint));
        if (l.Type is not (LightType.Environment or LightType.Ambient))
        {
            var sh = new CheckBox { Content = "Cast shadows", IsChecked = l.CastShadows, Margin = new Thickness(0, 6, 0, 0) };
            sh.IsCheckedChanged += (_, _) => l.CastShadows = sh.IsChecked == true;
            _root.Children.Add(sh);
        }
        if (l.Type == LightType.Area)
        {
            var shape = new ComboBox { ItemsSource = Enum.GetValues<AreaShape>(), SelectedItem = l.Shape, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
            shape.SelectionChanged += (_, _) => { if (shape.SelectedItem is AreaShape s && s != l.Shape) { l.Shape = s; ParamsChanged?.Invoke(l); } };
            _root.Children.Add(shape);
        }
        if (l.Type == LightType.Environment)
        {
            _root.Children.Add(Dim(l.EnvironmentPath is { } p ? "Map: " + Path.GetFileName(p) : "Map: sky gradient (tinted by the colour)"));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
            var choose = new Button { Content = "Choose image…", Padding = new Thickness(8, 3), FontSize = 12 };
            ToolTip.SetTip(choose, "An equirectangular .hdr, .png or .jpg");
            choose.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
                var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Environment map", FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.hdr", "*.png", "*.jpg", "*.jpeg"] }] });
                if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) { l.EnvironmentPath = path; Rebuild(); }
            };
            var clear = new Button { Content = "Use gradient", Padding = new Thickness(8, 3), FontSize = 12 };
            clear.Click += (_, _) => { l.EnvironmentPath = null; Rebuild(); };
            row.Children.Add(choose); row.Children.Add(clear);
            _root.Children.Add(row);
            var bg = new CheckBox { Content = "Background (replaces the stars)", IsChecked = l.ShowAsBackground };
            bg.IsCheckedChanged += (_, _) => l.ShowAsBackground = bg.IsChecked == true;
            _root.Children.Add(bg);
        }
        if (l.Type == LightType.MeshEmissive)
        {
            var meshes = _stack?.Items.OfType<MeshLayer>().ToList() ?? [];
            var target = new ComboBox
            {
                ItemsSource = meshes.Select(m => m.Name).ToList(), SelectedIndex = meshes.FindIndex(m => m.Id == l.TargetLayerId),
                PlaceholderText = meshes.Count == 0 ? "Add a mesh layer first" : "Pick the mesh that glows", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0),
            };
            target.SelectionChanged += (_, _) => { if (target.SelectedIndex >= 0 && l.TargetLayerId != meshes[target.SelectedIndex].Id) { l.TargetLayerId = meshes[target.SelectedIndex].Id; l.TargetSubmesh = -1; Rebuild(); } };
            _root.Children.Add(target);
            if (meshes.FirstOrDefault(m => m.Id == l.TargetLayerId) is { } tm)
            {
                var subs = new List<string> { "Whole mesh" };
                subs.AddRange(tm.Asset.Submeshes.Select(s => s.Name + (s.Emission != System.Numerics.Vector3.Zero ? "  (emissive)" : "")));
                var part = new ComboBox { ItemsSource = subs, SelectedIndex = l.TargetSubmesh + 1, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0) };
                ToolTip.SetTip(part, "Which part of the mesh glows");
                part.SelectionChanged += (_, _) => { if (part.SelectedIndex >= 0) l.TargetSubmesh = part.SelectedIndex - 1; };
                _root.Children.Add(part);
            }
        }
    }

    void CustomExtras(CustomLayer c)
    {
        _root.Children.Add(Dim(c.Path));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        var reload = new Button { Content = "Reload", Padding = new Thickness(8, 3), FontSize = 12 };
        ToolTip.SetTip(reload, "Read the file again (also happens on its own when the file is saved)");
        reload.Click += (_, _) => Reload(c);
        var open = new Button { Content = "Open in editor", Padding = new Thickness(8, 3), FontSize = 12 };
        open.Click += (_, _) =>
        {
            if (EditRequested is { } edit) { edit(c); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", ["-t", c.Path]) { UseShellExecute = false }); } catch { }
        };
        row.Children.Add(reload); row.Children.Add(open);
        _root.Children.Add(row);
        _root.Children.Add(Dim((c.HasVolume ? "volume(): drawn along the bent rays. " : "") + (c.HasScreen ? "screen(): drawn over the frame." : "")));
        if (c.Error is { } err)
            _root.Children.Add(new SelectableTextBlock { Text = err, FontSize = 11, Foreground = new ImmutableSolidColorBrush(Color.Parse("#ff7a6e")), TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Menlo, Consolas, monospace"), Margin = new Thickness(0, 6, 0, 0) });
        if (c.Fields.Count == 0) _root.Children.Add(Dim("No struct Params found: add one to get keyable sliders."));
    }

    void Reload(CustomLayer c)
    {
        try { c.Load(c.Path); ParamsChanged?.Invoke(c); }
        catch (Exception ex) { c.Error = ex.Message; Rebuild(); }
    }

    /// <summary>Recompile a custom layer whenever its file is saved.</summary>
    void Watch()
    {
        _watcher?.Dispose(); _watcher = null;
        if (_layer is not CustomLayer c || !File.Exists(c.Path)) return;
        var stamp = File.GetLastWriteTimeUtc(c.Path);
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(c.Path)!, Path.GetFileName(c.Path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, EnableRaisingEvents = true };
        void Changed() => Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(120);   // editors write in steps
            var now = File.Exists(c.Path) ? File.GetLastWriteTimeUtc(c.Path) : stamp;
            if (now == stamp || _layer != c) return;
            stamp = now; Reload(c);
        });
        _watcher.Changed += (_, _) => Changed(); _watcher.Renamed += (_, _) => Changed(); _watcher.Created += (_, _) => Changed();
    }

    /// <summary>Show the compiler's verdict for the selected custom layer.</summary>
    public void ShaderBuilt() { if (_layer is CustomLayer) Rebuild(); }
}
