using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using Mograph.Controls.Layers;

namespace Mograph;

/// <summary>
/// Runs every assistant tool once against the open project, as the model would call it, and writes the results to a
/// file. Started by MOGRAPH_AGENT_SELFTEST=&lt;output file&gt; (with a project path on the command line). Development aid.
/// </summary>
static class AgentSelfTest
{
    public static async Task RunAsync(MainWindow w, MainWindow.AgentTools tools, string output)
    {
        var log = new StringBuilder();
        // wait for the project on the command line to load
        for (var i = 0; i < 200 && w.Preview.Layers.Items.Count == 0; i++) await Task.Delay(100);
        await Task.Delay(1500);
        var stack = w.Preview.Layers.Items;
        string Name<T>() where T : Layer => stack.OfType<T>().FirstOrDefault()?.Name ?? "none";
        var mesh = Name<MeshLayer>(); var light = stack.OfType<LightLayer>().FirstOrDefault(l => l.Type == LightType.Point)?.Name ?? Name<LightLayer>(); var shader = Name<CustomLayer>();
        var meshPath = stack.OfType<MeshLayer>().FirstOrDefault()?.Asset.SourcePath ?? "";

        var calls = new List<(string Tool, Dictionary<string, object?> Args)>
        {
            ("get_camera_coords", new()),
            ("set_coordinate_plane", new() { ["visible"] = false }),
            ("describe_layer", new() { ["layer_name"] = "Moon" }),
            ("set_coordinate_plane", new() { ["visible"] = true }),
            ("list_layers", new()),
            ("describe_layer", new() { ["layer_name"] = mesh }),
            ("describe_layer", new() { ["layer_name"] = light }),
            ("describe_layer", new() { ["layer_name"] = "no such layer" }),
            ("get_scrubber_position", new()),
            ("move_scrubber", new() { ["position"] = "00:00:02:00" }),
            ("create_layer_keyframe", new() { ["layer_name"] = light, ["property_name"] = "intensity" }),
            ("update_layer_property", new() { ["layer_name"] = light, ["property_name"] = "Intensity", ["value"] = 150.0 }),
            ("create_layer_keyframe", new() { ["layer_name"] = light, ["property_name"] = "intensity", ["time"] = "4" }),
            ("update_layer_keyframe", new() { ["layer_name"] = light, ["property_name"] = "intensity", ["key_index"] = 0, ["curve_type"] = "bezier" }),
            ("update_layer_keyframe", new() { ["layer_name"] = light, ["property_name"] = "intensity", ["time"] = "00:00:04:00", ["value"] = 220.0, ["in_dt"] = -0.5, ["in_dv"] = 10.0 }),
            ("list_layer_keyframes", new() { ["layer_name"] = light }),
            ("list_cues", new()),
            ("create_cue", new() { ["timecode"] = "00:00:03:15", ["title"] = "Assistant test cue", ["kind"] = "hit" }),
            ("hide_layer", new() { ["layer_name"] = mesh }),
            ("unhide_layer", new() { ["layer_name"] = mesh }),
            ("list_mesh_joints", new() { ["mesh_name"] = mesh }),
            ("read_shader_source", new() { ["layer_name"] = shader }),
            ("update_shader_source", new() { ["layer_name"] = shader, ["start_line"] = 1, ["end_line"] = 0, ["new_text"] = "// edited by the assistant self-test" }),
            ("update_shader_source", new() { ["layer_name"] = shader, ["start_line"] = 1, ["end_line"] = 1, ["new_text"] = "this is not metal;" }),
            ("update_shader_source", new() { ["layer_name"] = shader, ["start_line"] = 1, ["end_line"] = 1, ["new_text"] = "" }),
            ("create_light_layer", new() { ["layer_name"] = "Assistant key light", ["light_type"] = "spot", ["intensity"] = 250.0, ["red"] = 1.0, ["green"] = 0.8, ["blue"] = 0.6, ["cone_angle"] = 30.0, ["width"] = 2.0 }),
            ("create_mesh_layer", new() { ["mesh_file"] = meshPath, ["layer_name"] = "Assistant mesh", ["x"] = 0.0, ["y"] = 8.0, ["z"] = 2.0 }),
            ("create_shader_layer", new() { ["layer_name"] = "Assistant glow", ["source_code"] = CustomShaderTemplate.Source, ["parameters"] = JsonSerializer.SerializeToElement(new { radius = 6.0, tint = new[] { 1.0, 0.4, 0.2 } }) }),
            ("reorder_layers", new() { ["layer_names"] = new[] { mesh, "Assistant key light" } }),
            ("list_layers", new()),
            ("get_viewport_preview", new()),
        };
        foreach (var (tool, args) in calls)
        {
            log.Append("### ").Append(tool).Append(' ').Append(JsonSerializer.Serialize(args)).Append('\n');
            try
            {
                var result = await tools.ByName[tool].InvokeAsync(new AIFunctionArguments(args));
                log.Append(Describe(result, output)).Append("\n\n");
            }
            catch (Exception ex) { log.Append("THREW ").Append(ex).Append("\n\n"); }
            await File.WriteAllTextAsync(output, log.ToString());
        }
        log.Append("### done\n");
        await File.WriteAllTextAsync(output, log.ToString());
    }

    static string Describe(object? result, string output)
    {
        switch (result)
        {
            case IEnumerable<AIContent> list:
                return string.Join("\n", list.Select(c => Describe(c, output)));
            case DataContent d:
                var png = Path.ChangeExtension(output, ".png");
                File.WriteAllBytes(png, d.Data.ToArray());
                return $"[{d.MediaType}, {d.Data.Length:N0} bytes → {png}]";
            case TextContent t: return t.Text;
            case JsonElement e when e.ValueKind == JsonValueKind.String: return Trim(e.GetString() ?? "");
            case null: return "(null)";
            default: return Trim(result.ToString() ?? "");
        }
        static string Trim(string s) => s.Length > 2500 ? s[..2500] + " …" : s;
    }
}
