using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using Dock.Model.Core;
using Microsoft.Extensions.AI;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Timeline;

namespace Mograph;

/// <summary>The assistant: its dock tab, the tools it calls on the scene, and the shader editor documents.</summary>
public partial class MainWindow
{
    AgentChatPanel? _agentPanel;
    AgentTools? _agentTools;
    /// <summary>The folder of the project last opened or saved; new shaders and relative mesh paths go there.</summary>
    string? _projectDir;
    readonly Dictionary<string, (ViewDocument Doc, ShaderEditorView View)> _shaderEditors = new(StringComparer.Ordinal);

    AgentChatPanel CreateAgentPanel()
    {
        _agentTools = new AgentTools(this);
        return _agentPanel = new AgentChatPanel(_agentTools.All);
    }

    void SetupAgent()
    {
        InspectorView.EditRequested += OpenShaderEditor;
        Preview.ShaderBuilt += error => { foreach (var (_, v) in _shaderEditors.Values) v.ShowBuild(error); };
        // development aid: Mograph project.json --ask "message" --ask-log file
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--ask") is var ai and >= 0 && ai + 1 < Environment.GetCommandLineArgs().Length)
            Opened += async (_, _) =>
            {
                var a = Environment.GetCommandLineArgs();
                await Task.Delay(3000);
                var log = Array.IndexOf(a, "--ask-log") is var li and >= 0 && li + 1 < a.Length ? a[li + 1] : "ask.log";
                try
                {
                    File.WriteAllText(log, await (_agentPanel ?? CreateAgentPanel()).AskAsync(a[ai + 1]));
                    if (Array.IndexOf(a, "--ask-save") is var si and >= 0 && si + 1 < a.Length)
                    {
                        if (SaveRefusal() is { } refusal) Console.Error.WriteLine("[mograph] " + refusal);
                        else File.WriteAllText(a[si + 1], ProjectJson().ToJsonString());
                    }
                }
                catch (Exception e) { File.WriteAllText(log, "failed: " + e); }
                Close();
            };
        // development aid: MOGRAPH_MATH_TEST=formulas.txt renders each line (LaTeX) to formulas-N.png beside it, then quits
        if (Environment.GetEnvironmentVariable("MOGRAPH_MATH_TEST") is { Length: > 0 } mathTest && File.Exists(mathTest))
            Opened += (_, _) =>
            {
                var n = 0;
                foreach (var line in File.ReadAllLines(mathTest).Where(l => l.Trim().Length > 0))
                {
                    var display = line.StartsWith("D ");
                    var view = new MathView(display ? line[2..] : line, display);
                    Avalonia.Controls.Documents.TextElement.SetFontSize(view, 15);
                    Avalonia.Controls.Documents.TextElement.SetForeground(view, Avalonia.Media.Brushes.White);
                    var host = new Avalonia.Controls.Border { Background = Avalonia.Media.Brushes.Black, Padding = new Avalonia.Thickness(10, 10, 10, 30), Child = view };
                    host.Measure(Avalonia.Size.Infinity);
                    host.Arrange(new Avalonia.Rect(host.DesiredSize));
                    var px = new Avalonia.PixelSize((int)Math.Ceiling(host.DesiredSize.Width * 2), (int)Math.Ceiling(host.DesiredSize.Height * 2));
                    using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(px, new Avalonia.Vector(192, 192));
                    rtb.Render(host);
                    rtb.Save(Path.ChangeExtension(mathTest, null) + $"-{n++}.png");
                }
                Close();
            };
        // development aid: MOGRAPH_AGENT_DEMO=reply.md plays that file as an assistant reply (no model call)
        if (Environment.GetEnvironmentVariable("MOGRAPH_AGENT_DEMO") is { Length: > 0 } demo && File.Exists(demo))
            Opened += async (_, _) =>
            {
                await Task.Delay(2000);
                ShowAgentPanel();
                await _agentPanel!.PlayReplyAsync(File.ReadAllText(demo));
            };
        if (Environment.GetEnvironmentVariable("MOGRAPH_AGENT_SELFTEST") is { Length: > 0 } output)
            Opened += async (_, _) => await AgentSelfTest.RunAsync(this, _agentTools!, output);
    }

    void RememberProjectPath(string? path) { if (path is not null) _projectDir = Path.GetDirectoryName(Path.GetFullPath(path)); }

    // ── Shader editor ────────────────────────────────────────────────────────
    void OpenShaderEditor(CustomLayer layer)
    {
        if (_shaderEditors.TryGetValue(layer.Path, out var open) && open.Doc.Owner is not null)
        {
            if (open.Doc.Factory is { } f) { f.SetActiveDockable(open.Doc); if (open.Doc.Owner is IDock owner) f.SetFocusedDockable(owner, open.Doc); }
            return;
        }
        ShaderEditorView view;
        try { view = new ShaderEditorView(layer.Path); }
        catch (Exception ex) { SetStatus("Could not open the shader: " + ex.Message); return; }
        ShaderSupport.WriteHeaderBeside(layer.Path);
        view.Saved += v =>
        {
            foreach (var c in Preview.Layers.Items.OfType<CustomLayer>().Where(c => c.Path == v.Path)) ReloadShaderLayer(c);
            SetStatus($"Saved {Path.GetFileName(v.Path)}; the preview is recompiling.");
        };
        var doc = new ViewDocument { Id = "shader:" + layer.Path, Title = Path.GetFileName(layer.Path), View = view, CanClose = true, CanFloat = true };
        _shaderEditors[layer.Path] = (doc, view);
        _dockFactory.AddDockable(_documentDock, doc);
        _dockFactory.SetActiveDockable(doc);
        _dockFactory.SetFocusedDockable(_documentDock, doc);
    }

    /// <summary>Read a custom layer's file again and refresh everything that shows its parameters.</summary>
    void ReloadShaderLayer(CustomLayer c)
    {
        c.Load(c.Path);
        _anim.SyncLayer(c); CurvesChanged();
        if (InspectorView.Layer == c) { InspectorView.Layer = null; InspectorView.Layer = c; }
        if (_shaderEditors.TryGetValue(c.Path, out var e)) e.View.ReloadFromDisk();
    }

    void AddLayerOnTop(Layer l)
    {
        Preview.Layers.Add(l);
        _anim.SyncLayer(l);
        if (l is MeshLayer) ImportMeshAnimation(l);
        CurvesChanged();
        LayersView.SelectedLayer = l;
    }

    /// <summary>The 21 tools the assistant gets. Each runs its UI work on the UI thread and returns JSON or text.</summary>
    internal sealed class AgentTools
    {
        readonly MainWindow w;
        public IList<AITool> All { get; }
        public Dictionary<string, AIFunction> ByName { get; }

        static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = false, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public AgentTools(MainWindow window)
        {
            w = window;
            AIFunction F(Delegate d, string name, string description) => AIFunctionFactory.Create(d, name, description);
            var list = new List<AIFunction>
            {
                F(GetViewportPreview, "get_viewport_preview", "Render the current viewport (if the frame on screen is stale or still the low-resolution moving preview) and return it as an image, with the camera and time it shows. Use it to see the scene and to check changes."),
                F(GetCameraCoords, "get_camera_coords", "The camera's position (scene units), yaw/pitch/roll/field of view in degrees, the unit direction it points (forward, right, up vectors), the massive bodies (mass, spin, radius, horizons, whether each is a black hole, the camera's distance from each), where the camera is relative to them (outside, inside a horizon, beyond a ring, in which universe) and its elapsed proper time."),
                F(SetMeshMotion, "set_mesh_motion", "Set how a mesh layer moves: free (from its start position, start velocity and acceleration, through the gravitational field) or keyframed (along its keys; gravity does not move it)."),
                F(SolveSpacetimeTool, "solve_spacetime", "Solve Einstein's field equations for the whole film on the GPU (moving-puncture BSSN for black holes, relativistic fluid for other massive meshes); takes minutes. Afterwards every massive or free mesh moves as the solution says (inspiral, gravitational-wave losses, mergers) and final renders trace light through it. Returns the summary and events."),
                F(SetCoordinatePlane, "set_coordinate_plane", "Show or hide the viewport's coordinate plane (x/y/z axes and the grid on z = 0). It is never part of exported frames."),
                F(ListLayers, "list_layers", "All layers in the project, top of the stack first: name, kind (mesh, light, metal), visibility, and a short summary."),
                F(DescribeLayer, "describe_layer", "Describe one layer: its type (light, mesh or metal shader), its parameters (id, name, group, unit, range, current value, whether keyed) and type-specific details (materials and texture maps, joints, light settings, shader file and build state)."),
                F(ListLayerKeyframes, "list_layer_keyframes", "All keyframes of a layer (or of one of its properties): for each property its keys with index, time (seconds and timecode), value, the curve type from that key to the next (hold, linear, smooth, bezier, quadratic) and the Bézier handles (offsets in seconds and value units)."),
                F(UpdateLayerKeyframe, "update_layer_keyframe", "Change one keyframe of a layer property, picked by key_index (from list_layer_keyframes) or by time: its value, its time, the curve type to the next key, and/or its Bézier handles. in_* is the incoming handle (dt ≤ 0), out_* the outgoing (dt ≥ 0); offsets are in seconds and value units relative to the key."),
                F(CreateLayerKeyframe, "create_layer_keyframe", "Key a layer property with its current value, at the scrubber position or at a given time. Replaces a key already at that frame."),
                F(UpdateLayerProperty, "update_layer_property", "Set a layer property's current value. If the property has keyframes its curve takes over again when the time changes; change its keys to make the change stick."),
                F(GetScrubberPosition, "get_scrubber_position", "Where the timeline scrubber (playhead) is: seconds, timecode, frame, fps, the timeline duration and whether it is playing."),
                F(ListCues, "list_cues", "The scene's cues (the film's cut list and events): index, time, timecode, title, kind and event id, in time order."),
                F(CreateCue, "create_cue", "Add a cue at a timecode with a title; it appears on the timeline's cue track. kind is cut, event, hit or section (default event)."),
                F(MoveScrubber, "move_scrubber", "Move the timeline scrubber to a time (seconds or timecode). Animated properties follow."),
                F(HideLayer, "hide_layer", "Hide a layer so the render pipeline skips it."),
                F(UnhideLayer, "unhide_layer", "Show a hidden layer again."),
                F(ListMeshJoints, "list_mesh_joints", "The skeleton joints of a mesh layer: index, label, parent and the current pose offsets (rotation in degrees, translation in mesh units); the joint parameters are joint{index}.rx … tz. Also lists imported animation clips."),
                F(ReadShaderSource, "read_shader_source", "The source code of a custom Metal shader layer, with line numbers (1-based), its file path and the last build error."),
                F(UpdateShaderSource, "update_shader_source", "Replace lines start_line … end_line (1-based, inclusive) of a Metal shader layer's source with new text, save the file and recompile; returns the build result. To insert without replacing, use end_line = start_line − 1."),
                F(ReorderLayers, "reorder_layers", "Reorder the layer stack: the named layers, top first, go to the top in that order; layers left out keep their order below them."),
                F(CreateLightLayer, "create_light_layer", "Create a light layer at the top of the stack. type: point, spot, directional, area, environment, mesh_emissive or ambient. Give the parameters that apply to that type; the rest keep sensible defaults (lights are placed in front of the camera)."),
                F(CreateWormholeLayer, "create_wormhole_layer", "Create a wormhole layer at the top of the stack: two mouths joined by a throat, part of the engine's gravity. Positions default to in front of the camera (mouth A) and 12 M along +x (mouth B). Everything else (velocities a.vx…, rotations a.rx…, spins a.spin/b.spin, masses a.mass/b.mass, offset) is a layer parameter."),
                F(CreateMeshLayer, "create_mesh_layer", "Import a mesh file (USD/USDA/USDC/USDZ, glTF/GLB, OBJ, FBX, STL) as a layer at the top of the stack. The path may be absolute or relative to the project folder. Animations in glTF files are imported as keys."),
                F(CreateShaderLayer, "create_shader_layer", "Create a custom Metal shader layer from source: writes a new .metal file (in the project's shaders folder), adds the layer at the top of the stack and compiles it; returns the build result. parameters sets initial values of Params fields by field name (number, or array for vectors and colours)."),
            };
            All = [.. list];
            ByName = list.ToDictionary(f => f.Name);
        }

        // ── helpers ──────────────────────────────────────────────────────────
        sealed class ToolError(string message) : Exception(message);

        static string Json(object o) => JsonSerializer.Serialize(o, JsonOut);

        static async Task<string> Run(Func<string> f)
        {
            try { return await Dispatcher.UIThread.InvokeAsync(f); }
            catch (Exception ex) { return "Error: " + ex.Message; }
        }

        static async Task<string> RunAsync(Func<Task<string>> f)
        {
            try { return await Dispatcher.UIThread.InvokeAsync(f); }
            catch (Exception ex) { return "Error: " + ex.Message; }
        }

        LayerStack Stack => w.Preview.Layers;

        Layer FindLayer(string name)
        {
            var items = Stack.Items;
            var l = items.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?? items.FirstOrDefault(x => x.Id == name)
                    ?? items.FirstOrDefault(x => string.Equals(x.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
            return l ?? throw new ToolError(items.Count == 0 ? $"There is no layer named \"{name}\": the project has no layers."
                : $"There is no layer named \"{name}\". Layers: {string.Join(", ", items.Reverse().Select(x => $"\"{x.Name}\""))}.");
        }

        T FindLayer<T>(string name, string what) where T : Layer
        {
            if (FindLayer(name) is T t) return t;
            var all = string.Join(", ", Stack.Items.OfType<T>().Select(x => $"\"{x.Name}\""));
            throw new ToolError($"\"{name}\" is not a {what} layer. {what} layers: {(all.Length > 0 ? all : "none")}.");
        }

        static LayerParam FindParam(Layer l, string property)
        {
            var ps = l.Params().ToList();
            var p = ps.FirstOrDefault(x => string.Equals(x.Id, property, StringComparison.OrdinalIgnoreCase));
            if (p is not null) return p;
            var byName = ps.Where(x => string.Equals(x.Name, property, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals($"{x.Group} {x.Name}", property, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals($"{x.Group} · {x.Name}", property, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals($"{x.Group}/{x.Name}", property, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0];
            if (byName.Count > 1) throw new ToolError($"\"{property}\" matches several properties of {l.Name}; use an id: {string.Join(", ", byName.Select(x => $"{x.Id} ({x.Group} {x.Name})"))}.");
            throw new ToolError($"{l.Name} has no property \"{property}\". Properties (id: name): {string.Join(", ", ps.Take(60).Select(x => $"{x.Id}: {x.Name}"))}{(ps.Count > 60 ? $" … and {ps.Count - 60} more (see describe_layer)" : "")}.");
        }

        static double ParseTime(string text) =>
            Timecode.Parse(text.Trim().TrimEnd('s'), Fps) ?? throw new ToolError($"\"{text}\" is not a time: use seconds (12.5) or timecode (HH:MM:SS:FF, MM:SS:FF).");

        static string Kind(Layer l) => l switch { MeshLayer => "mesh", LightLayer => "light", CustomLayer => "metal", WormholeLayer => "wormhole", _ => "layer" };

        static object V3(Vector3 v) => new[] { Math.Round(v.X, 4), Math.Round(v.Y, 4), Math.Round(v.Z, 4) };
        static object V3(Vec3 v) => new[] { Math.Round(v.X, 4), Math.Round(v.Y, 4), Math.Round(v.Z, 4) };
        static double R(double v) => Math.Round(v, 5);

        static object KeyInfo(AnimationCurve c, int i)
        {
            var k = c.Keys[i]; var last = i == c.Keys.Count - 1;
            var prevBezier = i > 0 && c.Keys[i - 1].Interpolation == CurveInterpolation.Bezier;
            var outHandle = !last && k.Interpolation is CurveInterpolation.Bezier or CurveInterpolation.Quadratic;
            return new
            {
                index = i, time = R(k.Time), timecode = Timecode.Format(k.Time, Fps), frame = (int)Math.Round(k.Time * Fps), value = R(k.Value),
                curve_to_next = last ? null : k.Interpolation.ToString().ToLowerInvariant(),
                in_handle = prevBezier ? new { dt = R(k.In.Dt), dv = R(k.In.Dv) } : null,
                out_handle = outHandle ? new { dt = R(k.Out.Dt), dv = R(k.Out.Dv) } : null,
            };
        }

        void KeysEdited(string message)
        {
            w._anim.SortAll();
            w.ApplyKeys();
            w.Animation.Editor.InvalidateVisual();
            w.KeysChanged(message);
            w.InspectorView.SyncValues();
        }

        /// <summary>Do something that recompiles the shaders and wait for the preview's build result.</summary>
        async Task<(bool Finished, string? Error)> BuildAfter(Action change, TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(string? e) => tcs.TrySetResult(e);
            w.Preview.ShaderBuilt += Done;
            try
            {
                change();
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeout)) == tcs.Task;
                return (finished, finished ? tcs.Task.Result : null);
            }
            finally { w.Preview.ShaderBuilt -= Done; }
        }

        object BuildReport(CustomLayer c, (bool Finished, string? Error) b) => new
        {
            layer = c.Name, file = c.Path,
            build = !c.Visible ? "the layer is hidden, so it is not compiled into the preview; unhide it to build"
                : !b.Finished ? "still compiling (or nothing changed); call read_shader_source later for the error state"
                : b.Error is null ? "compiled" : "failed",
            error = c.Error ?? (b.Finished ? b.Error : null),
            entry_points = new { volume = c.HasVolume, screen = c.HasScreen },
            parameters = c.Fields.Select(f => new { name = f.Name, type = f.Type, label = f.Label, min = f.Min, max = f.Max, value = f.Values.Select(R).ToArray() }),
        };

        // ── 1. get_viewport_preview ──────────────────────────────────────────
        async Task<IList<AIContent>> GetViewportPreview()
        {
            try
            {
                return await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var (png, width, height, rendered) = await w.Preview.CaptureAsync();
                    var cam = w.Preview.Camera;
                    var caption = $"Viewport {width}×{height} at {Timecode.Format(w.Timeline.Time, Fps)}" +
                                  $" ({(rendered ? "rendered now" : "the frame already on screen")}); camera at ({cam.Position.X:0.##}, {cam.Position.Y:0.##}, {cam.Position.Z:0.##}) M, yaw {cam.Yaw:0.#}°, pitch {cam.Pitch:0.#}°, fov {cam.Fov:0.#}°; " +
                                  $"{Stack.Items.Count(l => l.Visible)} visible layers.";
                    return (IList<AIContent>)[new TextContent(caption), new DataContent(png, "image/png")];
                });
            }
            catch (Exception ex) { return [new TextContent("Error: " + ex.Message)]; }
        }

        // ── 2. get_camera_coords ─────────────────────────────────────────────
        Task<string> GetCameraCoords() => Run(() =>
        {
            var p = w.Preview; var cam = p.Camera;
            var (f, right, up) = KerrMath.Basis(cam);
            var st = p.Spacetime; var place = p.Place;
            var x = cam.Position.ToVector3();
            return Json(new
            {
                position = V3(cam.Position), yaw = R(cam.Yaw), pitch = R(cam.Pitch), roll = R(cam.Roll), fov = R(cam.Fov),
                forward = V3(f), right = V3(right), up = V3(up),
                gravity = st is null ? "built in (superposed Kerr–Schild field of the massive meshes)" : $"custom spacetime layer {st.Name}",
                bodies = p.Bodies.Select(b => new
                {
                    layer = Stack.Items.FirstOrDefault(l => l.Id == b.LayerId)?.Name, mass = R(b.M), spin = R(b.M > 0 ? b.A / b.M : 0), radius = R(b.R),
                    black_hole = b.IsHole, event_horizon = R(b.RPlus), cauchy_horizon = b.A > 0 ? R(b.RMinus) : (double?)null, isco = R(b.Isco),
                    camera_distance = R(System.Numerics.Vector3.Distance(x, b.Centre)),
                }),
                where = string.IsNullOrEmpty(place.Where) ? "outside every horizon" : place.Where.Trim(' ', '·'),
                universe = place.Universe, proper_time_s = R(place.ProperTime), faster_than_light_path = place.Superluminal,
                coordinate_plane = p.ShowGuides,
                navigation = p.Navigation.ToString().ToLowerInvariant(), orbit_pivot = V3(p.OrbitPivot),
                units = "Cartesian scene units, G = c = 1 (mass in scene units); z is up; angles in degrees",
            });
        });

        Task<string> SetMeshMotion([Description("Mesh layer name (case-insensitive)")] string layer_name, [Description("free or keyframed")] string motion) => Run(() =>
        {
            if (FindLayer(layer_name) is not MeshLayer m) throw new ArgumentException($"{layer_name} is not a mesh layer.");
            m.Motion = motion.Trim().ToLowerInvariant() switch
            {
                "free" or "free fall" => MeshMotion.Free,
                "keyframed" or "keyed" => MeshMotion.Keyframed,
                _ => throw new ArgumentException("motion must be free or keyframed."),
            };
            return Json(new { layer = m.Name, motion = m.Motion == MeshMotion.Free ? "free" : "keyframed" });
        });

        async Task<string> SolveSpacetimeTool([Description("draft, normal or high")] string quality = "draft", [Description("seconds of film to solve from the start (default: the current solve span setting)")] double? seconds = null)
        {
            if (seconds is { } sec) await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => w.SolveSpanBox.Value = (decimal)Math.Clamp(sec, 1, 3600));
            var q = Enum.TryParse<Mograph.Controls.Preview.Relativity.SolveQuality>(quality, true, out var v) ? v : Mograph.Controls.Preview.Relativity.SolveQuality.Draft;
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => w.SolveSpacetime(q));
        }

        Task<string> SetCoordinatePlane([Description("true to show the axes and grid, false to hide them")] bool visible) => Run(() =>
        {
            w.Preview.ShowGuides = visible;
            return Json(new { coordinate_plane = visible });
        });

        // ── 3. list_layers ───────────────────────────────────────────────────
        Task<string> ListLayers() => Run(() => Json(new
        {
            count = Stack.Items.Count,
            layers = Stack.Items.Reverse().Select((l, i) => new
            {
                position = i + 1, name = l.Name, kind = Kind(l), type = l.KindLabel, visible = l.Visible,
                summary = l switch
                {
                    MeshLayer m => $"{m.Asset.TriangleCount:N0} triangles, {m.Asset.Submeshes.Count} materials, {m.Asset.Joints.Count} joints, {Path.GetFileName(m.Asset.SourcePath)}",
                    LightLayer li => $"intensity {li.Intensity:0.##}" + (li.HasPosition ? $", at ({li.Position.X:0.#}, {li.Position.Y:0.#}, {li.Position.Z:0.#})" : ""),
                    CustomLayer c => Path.GetFileName(c.Path) + (c.Error is null ? "" : " (build error)"),
                    _ => "",
                },
                keyed_properties = l.Params().Count(p => w._anim.IsKeyed(l, p)),
            }),
            note = "position 1 is the top of the stack",
        }));

        // ── 4. describe_layer ────────────────────────────────────────────────
        Task<string> DescribeLayer([Description("Layer name (case-insensitive)")] string layer_name) => Run(() =>
        {
            var l = FindLayer(layer_name);
            var parameters = l.Params().Select(p => new
            {
                id = p.Id, name = p.Name, group = p.Group.Length > 0 ? p.Group : null, unit = p.Unit.Length > 0 ? p.Unit : null,
                min = R(p.Min), max = R(p.Max), value = R(p.Get()), keyed = w._anim.IsKeyed(l, p) ? true : (bool?)null,
            }).ToList();
            object? details = l switch
            {
                MeshLayer m => new
                {
                    file = m.Asset.SourcePath, format = m.Asset.Format, triangles = m.Asset.TriangleCount, skinned = m.Asset.IsSkinned,
                    joints = m.Asset.Joints.Count, has_uvs = m.Asset.Texcoords.Length > 0,
                    textures = m.Asset.Textures.Select((t, i) => new { index = i, name = t.Name, source = t.Source, size = $"{t.Width}×{t.Height}" }),
                    materials = m.Asset.Submeshes.Select((s, i) => new
                    {
                        index = i, name = s.Name, material = s.Material, triangles = s.TriangleCount,
                        color = V3(s.BaseColor), opacity = R(s.Opacity), layer_opacity = R(m.SubmeshOpacity[i]), roughness = R(s.Roughness), metalness = R(s.Metallic),
                        emission = V3(s.Emission), alpha_cutoff = s.AlphaCutoff >= 0 ? R(s.AlphaCutoff) : (double?)null,
                        maps = s.Maps().Select(x => new { slot = x.Slot, texture = x.Map.Texture < m.Asset.Textures.Count ? m.Asset.Textures[x.Map.Texture].Name : $"#{x.Map.Texture}", channel = x.Map.Channel == TexSlot.Rgb ? "rgb" : "rgba"[x.Map.Channel].ToString() }),
                    }),
                    clips = m.Asset.Clips.Select(c => new { name = c.Name, duration = R(c.Duration), channels = c.Channels.Count }),
                    notes = m.Asset.Notes,
                },
                LightLayer li => new
                {
                    light_type = li.Type.ToString(), shape = li.Type == LightType.Area ? li.Shape.ToString() : null, cast_shadows = li.CastShadows,
                    direction = li.HasDirection ? V3(li.Direction()) : null,
                    environment_image = li.EnvironmentPath, show_as_background = li.Type == LightType.Environment ? li.ShowAsBackground : (bool?)null,
                    target_mesh = li.TargetLayerId is { } t ? Stack.Find(t)?.Name ?? t : null, target_submesh = li.Type == LightType.MeshEmissive ? li.TargetSubmesh : (int?)null,
                },
                WormholeLayer wh => new
                {
                    motion = wh.Motion == WormholeMotion.Free ? "free fall" : "keyframed",
                    mass_a_now = R(wh.A.SimMass ?? wh.A.Mass), mass_b_now = R(wh.B.SimMass ?? wh.B.Mass), b_later_by_seconds_now = R(wh.SimOffset ?? wh.Offset),
                    horizon_mass = R(wh.Radius / Math.PI),
                },
                CustomLayer c => new
                {
                    file = c.Path, lines = c.Source.Split('\n').Length, volume = c.HasVolume, screen = c.HasScreen, error = c.Error,
                    params_struct = c.Fields.Select(f => new { name = f.Name, type = f.Type, label = f.Label, color = f.IsColor ? true : (bool?)null }),
                },
                _ => null,
            };
            return Json(new { name = l.Name, id = l.Id, kind = Kind(l), type = l.KindLabel, visible = l.Visible, parameters, details });
        });

        // ── 5. list_layer_keyframes ──────────────────────────────────────────
        Task<string> ListLayerKeyframes(
            [Description("Layer name")] string layer_name,
            [Description("Optional property id or name; all keyed properties when omitted")] string? property_name = null) => Run(() =>
        {
            var l = FindLayer(layer_name);
            var ps = property_name is null ? l.Params().ToList() : [FindParam(l, property_name)];
            var props = ps.Select(p => (p, prop: w._anim.Find(SceneAnimation.CurveId(l, p)))).Where(x => x.prop is { Curve.Keys.Count: > 0 })
                .Select(x => new { property = x.p.Id, name = x.p.Name, group = x.p.Group, unit = x.p.Unit, keys = x.prop!.Curve.Keys.Select((_, i) => KeyInfo(x.prop.Curve, i)).ToList() }).ToList();
            return Json(new { layer = l.Name, fps = Fps, properties = props, note = props.Count == 0 ? "no keyframes" : null });
        });

        // ── 6. update_layer_keyframe ─────────────────────────────────────────
        Task<string> UpdateLayerKeyframe(
            [Description("Layer name")] string layer_name,
            [Description("Property id or name")] string property_name,
            [Description("Index of the key (from list_layer_keyframes)")] int? key_index = null,
            [Description("Or the key's time (seconds or timecode), when key_index is omitted")] string? time = null,
            [Description("New value")] double? value = null,
            [Description("Move the key to this time (seconds or timecode)")] string? new_time = null,
            [Description("Curve from this key to the next: hold, linear, smooth, bezier or quadratic")] string? curve_type = null,
            [Description("Incoming Bézier handle: seconds before the key (≤ 0)")] double? in_dt = null,
            [Description("Incoming Bézier handle: value offset")] double? in_dv = null,
            [Description("Outgoing Bézier handle: seconds after the key (≥ 0)")] double? out_dt = null,
            [Description("Outgoing Bézier handle: value offset")] double? out_dv = null) => Run(() =>
        {
            var l = FindLayer(layer_name); var p = FindParam(l, property_name);
            var curve = w._anim.Find(SceneAnimation.CurveId(l, p))?.Curve;
            if (curve is null || curve.Keys.Count == 0) throw new ToolError($"{l.Name} · {p.Name} has no keyframes; use create_layer_keyframe first.");
            int i;
            if (key_index is { } ki) i = ki >= 0 && ki < curve.Keys.Count ? ki : throw new ToolError($"key_index {ki} is out of range: the curve has {curve.Keys.Count} keys (0–{curve.Keys.Count - 1}).");
            else if (time is not null)
            {
                var t = ParseTime(time);
                i = curve.Keys.FindIndex(k => Math.Abs(k.Time - t) <= 0.5 / Fps);
                if (i < 0) throw new ToolError($"No key at {Timecode.Format(t, Fps)}. Keys are at {string.Join(", ", curve.Keys.Select(k => Timecode.Format(k.Time, Fps)))}.");
            }
            else throw new ToolError("Give key_index or time to pick the key.");
            var key = curve.Keys[i];
            if (value is { } v) key.Value = v;
            if (curve_type is not null)
            {
                if (!Enum.TryParse<CurveInterpolation>(curve_type.Replace("cubic", "bezier", StringComparison.OrdinalIgnoreCase).Replace("bézier", "bezier", StringComparison.OrdinalIgnoreCase), true, out var interp))
                    throw new ToolError($"Unknown curve type \"{curve_type}\": use hold, linear, smooth, bezier or quadratic.");
                var wasBezier = key.Interpolation is CurveInterpolation.Bezier or CurveInterpolation.Quadratic;
                key.Interpolation = interp;
                // a new Bézier segment starts with handles that reproduce the smooth curve, a third of the way along
                if (interp is CurveInterpolation.Bezier or CurveInterpolation.Quadratic && !wasBezier && i + 1 < curve.Keys.Count && out_dt is null && out_dv is null)
                {
                    var next = curve.Keys[i + 1]; var h = next.Time - key.Time;
                    key.Out = new CurveHandle(h / 3, curve.SmoothSlope(i) * h / 3);
                    if (interp == CurveInterpolation.Bezier && in_dt is null) next.In = new CurveHandle(-h / 3, -curve.SmoothSlope(i + 1) * h / 3);
                }
            }
            if (in_dt is not null || in_dv is not null) key.In = new CurveHandle(Math.Min(0, in_dt ?? key.In.Dt), in_dv ?? key.In.Dv);
            if (out_dt is not null || out_dv is not null) key.Out = new CurveHandle(Math.Max(0, out_dt ?? key.Out.Dt), out_dv ?? key.Out.Dv);
            if (new_time is not null) key.Time = Timecode.SnapToFrame(Math.Max(0, ParseTime(new_time)), Fps);
            KeysEdited($"The assistant changed a key of {l.Name} · {p.Name}.");
            var at = curve.Keys.IndexOf(key);
            return Json(new { layer = l.Name, property = p.Id, key = KeyInfo(curve, at), keys = curve.Keys.Count });
        });

        // ── 7. create_layer_keyframe ─────────────────────────────────────────
        Task<string> CreateLayerKeyframe(
            [Description("Layer name")] string layer_name,
            [Description("Property id or name")] string property_name,
            [Description("Time (seconds or timecode); the scrubber position when omitted")] string? time = null) => Run(() =>
        {
            var l = FindLayer(layer_name); var p = FindParam(l, property_name);
            var id = SceneAnimation.CurveId(l, p);
            if (w._anim.Find(id) is not { } prop) { w._anim.SyncLayer(l); prop = w._anim[id]; w.CurvesChanged(); }
            var t = Timecode.SnapToFrame(time is null ? w.Timeline.Time : Math.Max(0, ParseTime(time)), Fps);
            var key = w._anim.Key(prop, t, p.Get());
            w.Animation.Editor.ActiveCurve = prop.Curve;
            w.CurvesChanged();
            KeysEdited($"The assistant keyed {prop.Curve.Name} at {Timecode.Format(t, Fps)}.");
            return Json(new { layer = l.Name, property = p.Id, key = KeyInfo(prop.Curve, prop.Curve.Keys.IndexOf(key)), keys = prop.Curve.Keys.Count });
        });

        // ── 8. update_layer_property ─────────────────────────────────────────
        Task<string> UpdateLayerProperty(
            [Description("Layer name")] string layer_name,
            [Description("Property id or name")] string property_name,
            [Description("The new value, in the property's unit")] double value) => Run(() =>
        {
            var l = FindLayer(layer_name); var p = FindParam(l, property_name);
            var before = p.Get();
            p.Set(value);
            w.InspectorView.SyncValues();
            var keyed = w._anim.IsKeyed(l, p);
            return Json(new
            {
                layer = l.Name, property = p.Id, name = p.Name, before = R(before), now = R(p.Get()),
                range = new[] { R(p.Min), R(p.Max) },
                note = keyed ? "This property has keyframes: its curve sets it again when the time changes. Update or create a key to keep the value." : null,
            });
        });

        // ── 9. get_scrubber_position ─────────────────────────────────────────
        Task<string> GetScrubberPosition() => Run(() =>
        {
            var t = w.Timeline.Time;
            return Json(new { seconds = R(t), timecode = Timecode.Format(t, Fps), frame = (int)Math.Round(t * Fps), fps = Fps, duration = R(w.Duration), playing = w.Timeline.IsPlaying });
        });

        // ── 10. list_cues ────────────────────────────────────────────────────
        Task<string> ListCues() => Run(() => Json(new
        {
            count = w._cues.Count,
            cues = w._cues.OrderBy(c => c.Time).Select((c, i) => new { index = i, time = R(c.Time), timecode = Timecode.Format(c.Time, Fps), title = c.Name, kind = c.Kind, @event = c.Event }),
        }));

        // ── 11. create_cue ───────────────────────────────────────────────────
        Task<string> CreateCue(
            [Description("Time (seconds or timecode)")] string timecode,
            [Description("The cue's title")] string title,
            [Description("cut, event, hit or section (default event)")] string? kind = null) => Run(() =>
        {
            var t = Timecode.SnapToFrame(Math.Clamp(ParseTime(timecode), 0, w.Duration), Fps);
            var k = (kind ?? "event").Trim().ToLowerInvariant();
            if (k is not ("cut" or "event" or "hit" or "section")) throw new ToolError($"Unknown cue kind \"{kind}\": use cut, event, hit or section.");
            var slug = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            var cue = new Cue(t, title, k, slug.Length > 0 ? slug : null);
            w._cues.Add(cue);
            w._cues = [.. w._cues.OrderBy(c => c.Time)];
            w.RebuildTimeline();
            w.SetStatus($"The assistant added the cue \"{title}\" at {Timecode.Format(t, Fps)}.");
            return Json(new { added = new { time = R(t), timecode = Timecode.Format(t, Fps), title, kind = k, @event = cue.Event }, cues = w._cues.Count });
        });

        // ── 12. move_scrubber ────────────────────────────────────────────────
        Task<string> MoveScrubber([Description("Time (seconds or timecode)")] string position) => Run(() =>
        {
            var t = ParseTime(position);
            w.Timeline.Seek(t);
            w.Timeline.RevealTime(w.Timeline.Time);
            return Json(new { seconds = R(w.Timeline.Time), timecode = Timecode.Format(w.Timeline.Time, Fps), frame = (int)Math.Round(w.Timeline.Time * Fps), clamped = Math.Abs(w.Timeline.Time - t) > 0.5 / Fps ? true : (bool?)null });
        });

        // ── 13/14. hide_layer, unhide_layer ──────────────────────────────────
        Task<string> HideLayer([Description("Layer name")] string layer_name) => SetVisible(layer_name, false);
        Task<string> UnhideLayer([Description("Layer name")] string layer_name) => SetVisible(layer_name, true);

        Task<string> SetVisible(string name, bool visible) => Run(() =>
        {
            var l = FindLayer(name);
            var was = l.Visible;
            l.Visible = visible;
            return Json(new { layer = l.Name, visible, changed = was != visible });
        });

        // ── 15. list_mesh_joints ─────────────────────────────────────────────
        Task<string> ListMeshJoints([Description("Mesh layer name")] string mesh_name) => Run(() =>
        {
            var m = FindLayer<MeshLayer>(mesh_name, "mesh");
            string[] c = ["rx", "ry", "rz", "tx", "ty", "tz"];
            return Json(new
            {
                mesh = m.Name, count = m.Asset.Joints.Count,
                joints = m.Asset.Joints.Select((j, i) => new
                {
                    index = i, label = m.JointLabel(i), name = j.Name, path = j.Path,
                    parent = j.Parent >= 0 ? m.JointLabel(j.Parent) : null,
                    pose = c.Select((k, n) => (k, v: m.JointPose[i * 6 + n])).Where(x => x.v != 0).ToDictionary(x => x.k, x => R(x.v)),
                    parameters = $"joint{i}.rx … joint{i}.tz",
                }),
                clips = m.Asset.Clips.Select(x => new { name = x.Name, duration = R(x.Duration) }),
                note = m.Asset.Joints.Count == 0 ? "this mesh has no skeleton" : null,
            });
        });

        // ── 16. read_shader_source ───────────────────────────────────────────
        Task<string> ReadShaderSource([Description("Metal shader layer name")] string layer_name) => Run(() =>
        {
            var c = FindLayer<CustomLayer>(layer_name, "metal shader");
            var src = File.Exists(c.Path) ? File.ReadAllText(c.Path) : c.Source;
            var lines = src.Split('\n');
            var sb = new StringBuilder();
            sb.Append($"// file: {c.Path}\n// {lines.Length} lines; build: {(c.Error is null ? "ok" : "error")}\n");
            if (c.Error is { } err) sb.Append("// error: ").Append(err.Replace("\n", "\n// ")).Append('\n');
            var width = lines.Length.ToString(CultureInfo.InvariantCulture).Length;
            for (var i = 0; i < lines.Length; i++) sb.Append((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width)).Append("| ").Append(lines[i].TrimEnd('\r')).Append('\n');
            return sb.ToString();
        });

        // ── 17. update_shader_source ─────────────────────────────────────────
        Task<string> UpdateShaderSource(
            [Description("Metal shader layer name")] string layer_name,
            [Description("First line to replace (1-based)")] int start_line,
            [Description("Last line to replace (1-based, inclusive); start_line − 1 inserts before start_line")] int end_line,
            [Description("The replacement text (any number of lines)")] string new_text) => RunAsync(async () =>
        {
            var c = FindLayer<CustomLayer>(layer_name, "metal shader");
            var lines = File.ReadAllText(c.Path).Split('\n').ToList();
            if (start_line < 1 || start_line > lines.Count + 1) throw new ToolError($"start_line {start_line} is outside the file (1–{lines.Count}).");
            if (end_line < start_line - 1 || end_line > lines.Count) throw new ToolError($"end_line {end_line} must be between {start_line - 1} and {lines.Count}.");
            var text = new_text.Replace("\r\n", "\n");
            if (text.EndsWith('\n')) text = text[..^1];
            lines.RemoveRange(start_line - 1, end_line - start_line + 1);
            lines.InsertRange(start_line - 1, text.Length == 0 && new_text.Length == 0 ? [] : text.Split('\n'));
            var updated = string.Join('\n', lines);
            await File.WriteAllTextAsync(c.Path, updated);
            var build = await BuildAfter(() => w.ReloadShaderLayer(c), TimeSpan.FromSeconds(30));
            var replaced = end_line - start_line + 1; var inserted = text.Length == 0 && new_text.Length == 0 ? 0 : text.Split('\n').Length;
            w.SetStatus($"The assistant edited {Path.GetFileName(c.Path)}.");
            return Json(new { edit = $"replaced {replaced} line(s) at {start_line} with {inserted} line(s); the file now has {lines.Count} lines", result = BuildReport(c, build) });
        });

        // ── 18. reorder_layers ───────────────────────────────────────────────
        Task<string> ReorderLayers([Description("Layer names, top of the stack first")] string[] layer_names) => Run(() =>
        {
            var named = layer_names.Select(FindLayer).ToList();
            if (named.Distinct().Count() != named.Count) throw new ToolError("A layer is named more than once.");
            // stack order is bottom → top: the rest keep their order, then the named ones bottom-most first
            var target = Stack.Items.Where(l => !named.Contains(l)).Concat(Enumerable.Reverse(named)).ToList();
            for (var i = 0; i < target.Count; i++)
            {
                var cur = Stack.Items.ToList().IndexOf(target[i]);
                if (cur != i) Stack.Move(target[i], i - cur);
            }
            return Json(new { order = Stack.Items.Reverse().Select(l => l.Name), note = "top first" });
        });

        // ── 19. create_light_layer ───────────────────────────────────────────
        Task<string> CreateLightLayer(
            [Description("Name for the new layer")] string layer_name,
            [Description("point, spot, directional, area, environment, mesh_emissive or ambient")] string light_type,
            [Description("Intensity (point/spot: ~50–400; directional/environment: ~1–10; area: ~5–50; ambient: 0–2)")] double? intensity = null,
            [Description("Colour red 0–1")] double? red = null, [Description("Colour green 0–1")] double? green = null, [Description("Colour blue 0–1")] double? blue = null,
            [Description("Position x in M (point, spot, area)")] double? x = null, [Description("Position y in M")] double? y = null, [Description("Position z in M")] double? z = null,
            [Description("Aim yaw in degrees (spot, directional, area)")] double? yaw = null, [Description("Aim pitch in degrees, −90 (down) … 90")] double? pitch = null,
            [Description("Range in M, 0 = unlimited (point, spot, area)")] double? range = null,
            [Description("Bulb radius (point, spot) or disk/sphere radius (area) in M")] double? radius = null,
            [Description("Spot cone angle in degrees (1–89)")] double? cone_angle = null, [Description("Spot edge softness 0–1")] double? cone_softness = null,
            [Description("Area shape: rectangle, disk or sphere")] string? area_shape = null,
            [Description("Area rectangle width in M")] double? width = null, [Description("Area rectangle height in M")] double? height = null,
            [Description("Cast shadows (default true)")] bool? cast_shadows = null,
            [Description("Environment: path to an HDR/EXR/PNG image (absolute or relative to the project)")] string? environment_image = null,
            [Description("Environment: rotation in degrees")] double? environment_rotation = null,
            [Description("Environment: show the image as the background")] bool? show_as_background = null,
            [Description("Mesh emissive: the mesh layer to make glow")] string? target_mesh = null,
            [Description("Mesh emissive: submesh index or name (default: the emissive submesh, or the whole mesh)")] string? target_submesh = null,
            [Description("Ambient: occlusion 0–1")] double? occlusion = null, [Description("Ambient: occlusion distance in M")] double? occlusion_distance = null) => Run(() =>
        {
            var key = light_type.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "");
            LightType type = key switch
            {
                "point" => LightType.Point, "spot" or "spotlight" => LightType.Spot, "directional" or "sun" => LightType.Directional, "area" => LightType.Area,
                "environment" or "env" or "hdri" => LightType.Environment, "meshemissive" or "mesh" or "emissive" => LightType.MeshEmissive, "ambient" => LightType.Ambient,
                _ => throw new ToolError($"Unknown light type \"{light_type}\": use point, spot, directional, area, environment, mesh_emissive or ambient."),
            };
            var l = new LightLayer(type) { Name = layer_name };
            if (area_shape is not null)
                l.Shape = Enum.TryParse<AreaShape>(area_shape, true, out var s) ? s : throw new ToolError($"Unknown area shape \"{area_shape}\": use rectangle, disk or sphere.");
            var place = w.PlacementPoint();
            if (l.HasPosition) l.SetPosition(place + new Vector3(0, 0, 3));
            if (type is LightType.Spot or LightType.Area) { l.Yaw = 0; l.Pitch = -89; }
            if (type == LightType.MeshEmissive)
            {
                var mesh = target_mesh is not null ? FindLayer<MeshLayer>(target_mesh, "mesh") : Stack.Items.OfType<MeshLayer>().LastOrDefault()
                           ?? throw new ToolError("A mesh emissive light needs a mesh layer; there is none yet.");
                l.TargetLayerId = mesh.Id;
                l.TargetSubmesh = target_submesh is null ? mesh.Asset.Submeshes.FindIndex(sm => sm.Emission != Vector3.Zero)
                    : int.TryParse(target_submesh, out var si) ? (si >= -1 && si < mesh.Asset.Submeshes.Count ? si : throw new ToolError($"{mesh.Name} has submeshes 0–{mesh.Asset.Submeshes.Count - 1}."))
                    : mesh.Asset.Submeshes.FindIndex(sm => sm.Name.Contains(target_submesh, StringComparison.OrdinalIgnoreCase) || sm.Material.Equals(target_submesh, StringComparison.OrdinalIgnoreCase)) is var fi and >= 0 ? fi
                    : throw new ToolError($"{mesh.Name} has no submesh \"{target_submesh}\": {string.Join(", ", mesh.Asset.Submeshes.Select((sm, i) => $"{i} {sm.Name}"))}.");
            }
            if (cast_shadows is { } cs) l.CastShadows = cs;
            if (environment_image is not null) l.EnvironmentPath = ResolvePath(environment_image);
            if (show_as_background is { } bg) l.ShowAsBackground = bg;
            var values = new Dictionary<string, double?>
            {
                ["intensity"] = intensity, ["r"] = red, ["g"] = green, ["b"] = blue, ["px"] = x, ["py"] = y, ["pz"] = z, ["yaw"] = yaw, ["pitch"] = pitch,
                ["range"] = range, ["radius"] = radius, ["cone"] = cone_angle, ["soft"] = cone_softness, ["width"] = width, ["height"] = height,
                ["rotation"] = environment_rotation, ["occlusion"] = occlusion, ["aoDistance"] = occlusion_distance,
            };
            var ignored = new List<string>();
            var ps = l.Params().ToDictionary(p => p.Id);
            foreach (var (id, v) in values)
            {
                if (v is not { } val) continue;
                if (ps.TryGetValue(id, out var p)) p.Set(val); else ignored.Add(id);
            }
            w.AddLayerOnTop(l);
            w.SetStatus($"The assistant added the light \"{l.Name}\".");
            return Json(new
            {
                created = l.Name, type = l.KindLabel, position = "top of the stack",
                parameters = l.Params().ToDictionary(p => p.Id, p => R(p.Get())),
                ignored = ignored.Count > 0 ? $"not used by a {type} light: {string.Join(", ", ignored)}" : null,
            });
        });

        // ── 19b. create_wormhole_layer ───────────────────────────────────────
        Task<string> CreateWormholeLayer(
            [Description("Name for the new layer")] string layer_name,
            [Description("Throat radius in M (0.1–20, default 1)")] double? radius = null,
            [Description("Throat length in M (0–50, default 0)")] double? length = null,
            [Description("Mouth A position x in M")] double? ax = null, [Description("Mouth A position y")] double? ay = null, [Description("Mouth A position z")] double? az = null,
            [Description("Mouth B position x in M")] double? bx = null, [Description("Mouth B position y")] double? by = null, [Description("Mouth B position z")] double? bz = null,
            [Description("Seconds by which mouth B's side is later than mouth A's (−60…60, default 0)")] double? time_offset = null,
            [Description("true: the mouths fall freely (default); false: they stay on their keys")] bool? free_fall = null) => Run(() =>
        {
            var l = WormholeLayer.Default(w.PlacementPoint());
            l.Name = layer_name;
            if (free_fall == false) l.Motion = WormholeMotion.Keyframed;
            var values = new Dictionary<string, double?>
            {
                ["radius"] = radius, ["length"] = length, ["offset"] = time_offset,
                ["a.tx"] = ax, ["a.ty"] = ay, ["a.tz"] = az, ["b.tx"] = bx, ["b.ty"] = by, ["b.tz"] = bz,
            };
            var ps = l.Params().ToDictionary(p => p.Id);
            foreach (var (id, v) in values) if (v is { } val) ps[id].Set(val);
            w.AddLayerOnTop(l);
            w.SetStatus($"The assistant added the wormhole \"{l.Name}\".");
            return Json(new { created = l.Name, type = l.KindLabel, position = "top of the stack", parameters = l.Params().ToDictionary(p => p.Id, p => R(p.Get())) });
        });

        string ResolvePath(string path)
        {
            var p = path.StartsWith('~') ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~', '/')) : path;
            if (!Path.IsPathRooted(p)) p = Path.Combine(w._projectDir ?? Environment.CurrentDirectory, p);
            p = Path.GetFullPath(p);
            return File.Exists(p) ? p : throw new ToolError($"No file at {p}" + (w._projectDir is null ? " (no project is open, so relative paths start from the app's working folder)." : "."));
        }

        // ── 20. create_mesh_layer ────────────────────────────────────────────
        Task<string> CreateMeshLayer(
            [Description("Mesh file path, absolute or relative to the project folder")] string mesh_file,
            [Description("Layer name (default: the file name)")] string? layer_name = null,
            [Description("Position x in M (default: in front of the camera)")] double? x = null, [Description("Position y in M")] double? y = null, [Description("Position z in M")] double? z = null,
            [Description("Rotation about x in degrees")] double? rotate_x = null, [Description("Rotation about y in degrees")] double? rotate_y = null, [Description("Rotation about z in degrees")] double? rotate_z = null,
            [Description("Uniform scale (the mesh is first fitted to 2 M across)")] double? scale = null,
            [Description("Emission multiplier")] double? emission = null,
            [Description("Layer opacity 0–1")] double? opacity = null) => RunAsync(async () =>
        {
            var path = ResolvePath(mesh_file);
            var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if (!MeshImporter.Extensions.Contains(ext)) throw new ToolError($"{ext.ToUpperInvariant()} files are not supported: use {string.Join(", ", MeshImporter.Extensions)}.");
            var asset = await Task.Run(() => MeshImporter.Import(path));
            var m = new MeshLayer(asset);
            if (layer_name is { Length: > 0 }) m.Name = layer_name;
            var place = w.PlacementPoint();
            m.SetTranslate(new Vector3((float)(x ?? place.X), (float)(y ?? place.Y), (float)(z ?? place.Z)));
            var ps = m.Params().ToDictionary(p => p.Id);
            if (rotate_x is { } rx) ps["rx"].Set(rx);
            if (rotate_y is { } ry) ps["ry"].Set(ry);
            if (rotate_z is { } rz) ps["rz"].Set(rz);
            if (scale is { } sc) ps["scale"].Set(sc);
            if (emission is { } em) ps["emission"].Set(em);
            if (opacity is { } op) ps["opacity"].Set(op);
            w.AddLayerOnTop(m);
            w.SetStatus($"The assistant imported {Path.GetFileName(path)}.");
            var keyed = m.Params().Count(p => w._anim.IsKeyed(m, p));
            return Json(new
            {
                created = m.Name, file = path, format = asset.Format, triangles = asset.TriangleCount, materials = asset.Submeshes.Count, textures = asset.Textures.Count,
                joints = asset.Joints.Count, clips = asset.Clips.Select(c => c.Name), keyed_properties = keyed > 0 ? keyed : (int?)null,
                position = V3(m.Translate), notes = asset.Notes,
            });
        });

        // ── 21. create_shader_layer ──────────────────────────────────────────
        Task<string> CreateShaderLayer(
            [Description("Name for the layer (also the file name)")] string layer_name,
            [Description("Metal source: a struct Params and float4 volume(VolumeIn in, constant Params& p) and/or float4 screen(ScreenIn in, constant Params& p)")] string source_code,
            [Description("Initial values of Params fields by name: a number, or an array for vectors and colours")] Dictionary<string, JsonElement>? parameters = null) => RunAsync(async () =>
        {
            var dir = w._projectDir is { } pd ? Path.Combine(pd, "shaders")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mograph", "shaders");
            Directory.CreateDirectory(dir);
            var stem = Regex.Replace(layer_name.Trim(), @"[^\w\-. ]+", "").Replace(' ', '-');
            if (stem.Length == 0) stem = "shader";
            var path = Path.Combine(dir, stem + ".metal");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{stem}-{n}.metal");
            await File.WriteAllTextAsync(path, ShaderSupport.WithInclude(source_code.Replace("\r\n", "\n")));
            ShaderSupport.WriteHeaderBeside(path);
            var c = new CustomLayer(path) { Name = layer_name };
            var unknown = new List<string>();
            foreach (var (name, val) in parameters ?? [])
            {
                var f = c.Fields.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (f is null) { unknown.Add(name); continue; }
                var nums = val.ValueKind == JsonValueKind.Array ? val.EnumerateArray().Select(e => e.GetDouble()).ToArray() : [val.GetDouble()];
                for (var i = 0; i < f.Components; i++) f.Values[i] = nums[Math.Min(i, nums.Length - 1)];
            }
            var build = await BuildAfter(() => w.AddLayerOnTop(c), TimeSpan.FromSeconds(30));
            w.SetStatus($"The assistant added the shader layer \"{c.Name}\".");
            return Json(new
            {
                created = c.Name, position = "top of the stack", result = BuildReport(c, build),
                unknown_parameters = unknown.Count > 0 ? $"no Params field named {string.Join(", ", unknown)}" : null,
            });
        });
    }
}
