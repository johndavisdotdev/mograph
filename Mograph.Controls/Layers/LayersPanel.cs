using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using T = Mograph.Controls.Timeline.TimelineTheme;

namespace Mograph.Controls.Layers;

/// <summary>
/// The layer list: add meshes, the seven kinds of light and custom Metal shaders; show, hide, reorder and delete them.
/// Top of the list is top of the stack.
/// </summary>
public class LayersPanel : DockPanel
{
    readonly ListBox _list = new() { Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
    readonly TextBlock _empty = new()
    {
        Text = "No layers yet.\nAdd a mesh, a light or a custom shader with + Add.", TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Foreground = new ImmutableSolidColorBrush(T.TextDim), FontSize = 12, Margin = new Thickness(16, 30), HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly TextBlock _status = new() { FontSize = 11, Foreground = new ImmutableSolidColorBrush(T.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 6) };
    LayerStack? _stack;
    bool _syncing;

    /// <summary>The layers to show and edit.</summary>
    public LayerStack? Stack
    {
        get => _stack;
        set { if (_stack is not null) _stack.Changed -= OnChanged; _stack = value; if (value is not null) value.Changed += OnChanged; Rebuild(); }
    }

    public Layer? SelectedLayer
    {
        get => (_list.SelectedItem as ListBoxItem)?.Tag as Layer;
        set { foreach (var item in _list.Items.OfType<ListBoxItem>()) if (item.Tag == value) { _list.SelectedItem = item; return; } _list.SelectedItem = null; }
    }

    public event Action<Layer?>? SelectionChanged;
    /// <summary>A layer was created by this panel (and already added to the stack).</summary>
    public event Action<Layer>? LayerAdded;
    public event Action<Layer>? LayerRemoved;
    /// <summary>Double-click on a layer: show its properties.</summary>
    public event Action<Layer>? OpenRequested;
    /// <summary>Where a new mesh or light goes: a point in front of the camera.</summary>
    public Func<Vector3>? PlacementPoint { get; set; }
    /// <summary>Where new shader files for the project go (built-in spacetimes are copied there).</summary>
    public Func<string>? ShadersFolder { get; set; }

    public LayersPanel()
    {
        Background = new ImmutableSolidColorBrush(T.Chrome);
        var add = new Button { Content = "+ Add", Padding = new Thickness(10, 3), FontSize = 12 };
        add.Flyout = BuildAddMenu();
        ToolTip.SetTip(add, "Add a mesh, a light or a custom shader layer");
        var up = Small("▲", "Move the layer up the stack", () => Move(1));
        var down = Small("▼", "Move the layer down the stack", () => Move(-1));
        var del = Small("Delete", "Remove the layer (its keys go with it)", Delete);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 6) };
        bar.Children.Add(add); bar.Children.Add(up); bar.Children.Add(down); bar.Children.Add(del);
        SetDock(bar, Dock.Top); Children.Add(bar);
        SetDock(_status, Dock.Bottom); Children.Add(_status);
        var host = new Panel(); host.Children.Add(_list); host.Children.Add(_empty);
        Children.Add(host);
        _list.SelectionChanged += (_, _) => { if (!_syncing) SelectionChanged?.Invoke(SelectedLayer); };
        _list.DoubleTapped += (_, _) => { if (SelectedLayer is { } l) OpenRequested?.Invoke(l); };
        _list.KeyDown += (_, e) => { if (e.Key is Key.Back or Key.Delete) { Delete(); e.Handled = true; } };
    }

    static Button Small(string text, string tip, Action act)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 3), FontSize = 12 };
        ToolTip.SetTip(b, tip); b.Click += (_, _) => act();
        return b;
    }

    MenuFlyout BuildAddMenu()
    {
        var menu = new MenuFlyout();
        MenuItem Item(string header, Action act) { var m = new MenuItem { Header = header }; m.Click += (_, _) => act(); return m; }
        menu.Items.Add(Item("Mesh from file…  (USD, USDA, USDC, USDZ, OBJ, FBX, STL, GLB)", async () => await AddMesh()));
        menu.Items.Add(new Separator());
        var lights = new MenuItem { Header = "Light" };
        lights.Items.Add(Item("Point (omni)", () => AddLight(LightType.Point)));
        lights.Items.Add(Item("Spot", () => AddLight(LightType.Spot)));
        lights.Items.Add(Item("Directional (distant)", () => AddLight(LightType.Directional)));
        lights.Items.Add(Item("Area · rectangle", () => AddLight(LightType.Area, AreaShape.Rectangle)));
        lights.Items.Add(Item("Area · disk", () => AddLight(LightType.Area, AreaShape.Disk)));
        lights.Items.Add(Item("Area · sphere", () => AddLight(LightType.Area, AreaShape.Sphere)));
        lights.Items.Add(Item("Environment / sky dome", () => AddLight(LightType.Environment)));
        lights.Items.Add(Item("Mesh (emissive)", () => AddLight(LightType.MeshEmissive)));
        lights.Items.Add(Item("Ambient / global illumination", () => AddLight(LightType.Ambient)));
        menu.Items.Add(lights);
        menu.Items.Add(new Separator());
        var gravity = new MenuItem { Header = "Gravity" };
        gravity.Items.Add(Item("Sphere (give it mass in the inspector)", () => AddSphere("Sphere", 1, 0, 0)));
        gravity.Items.Add(Item("Star (mass 1 M, radius 6 M)", () => AddSphere("Star", 6, 1, 0)));
        gravity.Items.Add(Item("Black hole (1 M collapsed inside its horizon, with a disk)", AddBlackHole));
        gravity.Items.Add(Item("Wormhole (two mouths joined by a throat)", AddWormhole));
        gravity.Items.Add(Item("Accretion disk around the selected body", AddDisk));
        gravity.Items.Add(Item("Star field", () => Commit(new StarFieldLayer { Name = "Stars" })));
        gravity.Items.Add(Item("Star surface on the selected mesh (red dwarf, lights the scene)", () => AddLook(new StarLayer { Name = "Red dwarf" })));
        gravity.Items.Add(Item("Planet surface and air on the selected mesh", () => AddLook(new PlanetLayer { Name = "Planet" })));
        gravity.Items.Add(new Separator());
        gravity.Items.Add(Item("Custom spacetime shader (Kerr template, for exotic metrics)…", AddSpacetimeShader));
        menu.Items.Add(gravity);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Custom shader from .metal file…", async () => await AddCustom(false)));
        menu.Items.Add(Item("New custom shader from template…", async () => await AddCustom(true)));
        return menu;
    }

    IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    async Task AddMesh()
    {
        if (Storage is not { } sp || _stack is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a mesh", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Meshes") { Patterns = MeshImporter.Extensions.Select(e => "*." + e).ToArray() }],
        });
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is not { } path) continue;
            SetStatus($"Importing {f.Name}…");
            try
            {
                var asset = await Task.Run(() => MeshImporter.Import(path));
                var layer = new MeshLayer(asset);
                layer.SetTranslate(PlacementPoint?.Invoke() ?? Vector3.Zero);
                Commit(layer);
                SetStatus($"{f.Name}: {asset.TriangleCount:N0} triangles, {asset.Submeshes.Count} submeshes{(asset.Joints.Count > 0 ? $", {asset.Joints.Count} joints" : "")}.");
            }
            catch (Exception ex) { SetStatus($"Could not import {f.Name}: {ex.Message}"); }
        }
    }

    public void AddLight(LightType type, AreaShape shape = AreaShape.Rectangle)
    {
        if (_stack is null) return;
        var l = new LightLayer(type) { Shape = shape };
        l.Name = l.KindLabel;
        var p = PlacementPoint?.Invoke() ?? Vector3.Zero;
        if (l.HasPosition) l.SetPosition(p + new Vector3(0, 0, 3));
        if (type is LightType.Spot or LightType.Area)
        {
            // aim at the placement point from above
            l.Yaw = 0; l.Pitch = -89;
        }
        if (type == LightType.MeshEmissive && (SelectedLayer as MeshLayer ?? _stack.Items.OfType<MeshLayer>().LastOrDefault()) is { } target)
        {
            // default to the parts the file already marks as emissive, else the whole mesh
            l.TargetLayerId = target.Id;
            l.TargetSubmesh = target.Asset.Submeshes.FindIndex(s => s.Emission != Vector3.Zero);
        }
        Commit(l);
        SetStatus(type == LightType.MeshEmissive && l.TargetLayerId is null ? "Add a mesh, then pick it in the inspector to make it glow." : $"Added a {l.KindLabel.ToLowerInvariant()}.");
    }

    async Task AddCustom(bool fromTemplate)
    {
        if (Storage is not { } sp || _stack is null) return;
        string? path;
        if (fromTemplate)
        {
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the new shader", SuggestedFileName = "nebula.metal", DefaultExtension = "metal",
                FileTypeChoices = [new FilePickerFileType("Metal shader") { Patterns = ["*.metal"] }],
            });
            path = file?.TryGetLocalPath();
            if (path is null) return;
            await File.WriteAllTextAsync(path, CustomShaderTemplate.Source);
        }
        else
        {
            var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add a custom shader layer", FileTypeFilter = [new FilePickerFileType("Metal shader") { Patterns = ["*.metal"] }],
            });
            path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (path is null) return;
        }
        try { Commit(new CustomLayer(path)); SetStatus($"Added {Path.GetFileName(path)}; it recompiles when the file is saved."); }
        catch (Exception ex) { SetStatus("Could not read that shader: " + ex.Message); }
    }

    void AddSphere(string name, double radius, double mass, double spin)
    {
        if (_stack is null) return;
        var m = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = name };
        foreach (var p in m.Params())
            switch (p.Id) { case "scale": p.Set(radius); break; case "mass": p.Set(mass); break; case "spin": p.Set(spin); break; }
        m.SetTranslate(PlacementPoint?.Invoke() ?? Vector3.Zero);
        Commit(m);
    }

    /// <summary>A black hole is just a mass inside its own horizon: a sphere of radius 0.5 with mass 1 (r₊ ≥ 1), spin 0.6,
    /// with an accretion disk and, if there is none yet, a star field.</summary>
    void AddBlackHole()
    {
        if (_stack is null) return;
        var m = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Black hole" };
        foreach (var p in m.Params())
            switch (p.Id) { case "scale": p.Set(.5); break; case "mass": p.Set(1); break; case "spin": p.Set(.6); break; }
        Commit(m);
        Commit(new AccretionDiskLayer { Name = "Accretion disk", TargetLayerId = m.Id });
        if (!_stack.Items.OfType<StarFieldLayer>().Any()) Commit(new StarFieldLayer { Name = "Stars" });
        SetStatus("Added a black hole: 1 M inside its horizon at the origin, spin 0.6, with a disk. Its horizon formed because the sphere is smaller than 2M.");
    }

    void AddWormhole()
    {
        if (_stack is null) return;
        var w = WormholeLayer.Default(PlacementPoint?.Invoke() ?? Vector3.Zero);
        Commit(w);
        if (!_stack.Items.OfType<StarFieldLayer>().Any()) Commit(new StarFieldLayer { Name = "Stars" });
        SelectedLayer = w;
        SetStatus("Added a wormhole: mouth A here, mouth B 12 M along +x, throat radius 1 M. Look or fly through either mouth; each has a spin and a mass, and falls freely.");
    }

    void AddLook(BodyLookLayer look)
    {
        if (_stack is null) return;
        if (SelectedLayer is not MeshLayer m) { SetStatus("Select the mesh (a sphere) to draw it on first."); return; }
        look.TargetLayerId = m.Id;
        Commit(look);
    }

    void AddDisk()
    {
        if (_stack is null) return;
        var body = SelectedLayer as MeshLayer is { Mass: > 0 } sm ? sm : _stack.Items.OfType<MeshLayer>().LastOrDefault(m => m.Mass > 0);
        if (body is null) { SetStatus("An accretion disk orbits a body: give a mesh some mass first (Gravity in its inspector)."); return; }
        Commit(new AccretionDiskLayer { Name = "Accretion disk", TargetLayerId = body.Id });
    }

    void AddSpacetimeShader()
    {
        if (_stack is null) return;
        var dir = ShadersFolder?.Invoke() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mograph", "shaders");
        try
        {
            var path = Mograph.Controls.Preview.BuiltInSpacetimes.WriteCopy(Mograph.Controls.Preview.BuiltInSpacetimes.KerrBlackHoleFile, dir);
            Commit(new CustomLayer(path) { Name = "Kerr spacetime (shader)" });
            SetStatus($"Added a custom spacetime shader: {path}. It replaces the engine's gravity while visible; edit its metric for wormholes and other exotic geometries.");
        }
        catch (Exception ex) { SetStatus("Could not add the spacetime shader: " + ex.Message); }
    }

    void Commit(Layer l)
    {
        _stack!.Add(l);
        LayerAdded?.Invoke(l);
        SelectedLayer = l;
    }

    void Move(int delta) { if (SelectedLayer is { } l) { _stack?.Move(l, delta); SelectedLayer = l; } }

    void Delete()
    {
        if (SelectedLayer is not { } l || _stack is null) return;
        _stack.Remove(l);
        LayerRemoved?.Invoke(l);
        SetStatus($"Removed {l.Name}.");
    }

    public void SetStatus(string text) => _status.Text = text;

    void OnChanged(Layer? l, LayerChange c) { if (c.HasFlag(LayerChange.Structure)) Rebuild(); }

    void Rebuild()
    {
        var keep = SelectedLayer;
        _syncing = true;
        _list.Items.Clear();
        foreach (var l in (_stack?.Items ?? []).Reverse()) _list.Items.Add(Row(l));
        _empty.IsVisible = _list.Items.Count == 0;
        _syncing = false;
        SelectedLayer = keep is not null && _stack?.Items.Contains(keep) == true ? keep : null;
    }

    ListBoxItem Row(Layer l)
    {
        var eye = new ToggleButton
        {
            Content = l.Visible ? "◉" : "○", IsChecked = l.Visible, Padding = new Thickness(4, 0), MinWidth = 24, Background = Brushes.Transparent, Focusable = false,
            Foreground = new ImmutableSolidColorBrush(l.Visible ? T.TextOnFill : T.TextDim),
        };
        ToolTip.SetTip(eye, "Show or hide the layer");
        eye.Click += (_, _) => l.Visible = eye.IsChecked == true;
        var glyph = new TextBlock { Text = l.Glyph, Width = 18, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = new ImmutableSolidColorBrush(T.Brand) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = l.Name, FontSize = 12, Foreground = new ImmutableSolidColorBrush(l.Visible ? T.TextOnFill : T.TextDim), TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = l switch
        {
            MeshLayer m => $"{l.KindLabel} · {m.Asset.TriangleCount:N0} tris{(m.Asset.Joints.Count > 0 ? $" · {m.Asset.Joints.Count} joints" : "")}",
            CustomLayer c when c.Error is not null => "⚠ " + c.KindLabel + " · build error",
            _ => l.KindLabel,
        };
        text.Children.Add(new TextBlock { Text = detail + (l.Opacity < 1 ? $" · {l.Opacity:0%}" : ""), FontSize = 10, Foreground = new ImmutableSolidColorBrush(T.TextDim) });
        var row = new DockPanel();
        DockPanel.SetDock(eye, Dock.Left); row.Children.Add(eye);
        DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);
        row.Children.Add(text);
        return new ListBoxItem { Content = row, Tag = l, Padding = new Thickness(4, 3) };
    }
}

/// <summary>The starting point for a new custom shader layer: a lensed glowing shell and a vignette.</summary>
public static class CustomShaderTemplate
{
    public const string Source = """
// A custom Mograph layer. It is compiled into the preview's ray tracer on macOS (Metal Shading Language).
//
// Params: each field becomes a keyable slider. Annotate with  // @param min=… max=… default=… color label="…"
// Supported types: float, float2, float3, float4, int, uint, bool, half…half4.
//
// float4 volume(VolumeIn in, constant Params& p)
//   Called at every step of every light ray as it is traced back from the camera, so whatever it draws is bent by the
//   hole like the disk is. in.x is the point (Kerr–Schild x, y, z in M), in.dir the way the ray runs (towards its
//   source), in.dl the step length, in.r the radius, in.time film seconds × disk rate, in.camera, in.uv (−1…1).
//   Return rgb = light emitted per M and a = absorption per M.
//
// float4 screen(ScreenIn in, constant Params& p)
//   Called once per pixel on the finished frame. in.uv is 0…1, in.px pixels, in.res the size, in.color the image
//   underneath. Return premultiplied rgba drawn over it.
//
// Helpers from the preview: fbm(float3), vnoise(float3), h13(float3), blackbody(kelvin).

struct Params {
    float radius;     // @param min=2 max=40 default=12 label="Shell radius"
    float thickness;  // @param min=0.1 max=8 default=1.5 label="Thickness"
    float density;    // @param min=0 max=1 default=0.04 label="Glow"
    float3 tint;      // @param color default=0.35,0.6,1 label="Tint"
    float vignette;   // @param min=0 max=1 default=0.3 label="Vignette"
};

float4 volume(VolumeIn in, constant Params& p) {
    float d = (in.r - p.radius) / p.thickness;
    float shell = exp(-d * d);
    float n = fbm(in.x * 0.35f + float3(0, 0, in.time * 0.02f));
    return float4(p.tint * shell * p.density * (0.4f + n), shell * p.density * 0.15f);
}

float4 screen(ScreenIn in, constant Params& p) {
    float2 c = in.uv - 0.5f;
    float v = smoothstep(0.35f, 0.85f, length(c * float2(in.res.x / in.res.y, 1.f)));
    return float4(0, 0, 0, v * p.vignette);
}
""";
}
