using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Mograph.Tests;

namespace Mograph.AppTests;

/// <summary>
/// Final review I-2: the app keeps a project's own end and every camera it holds. Saving from the app writes the end the
/// file had (not the default film's 182 s), and a project with a camera that did not load is not written back at all, as
/// the command line refuses it (Ruling CE).
/// </summary>
public class ProjectSaveTests
{
    /// <summary>The golden "wormhole" project, 333.99 s long, with cameras near and far (near keyed) and any extra cameras.</summary>
    static JsonNode Project(params (string Id, JsonObject Camera)[] extra)
    {
        var root = JsonNode.Parse(File.ReadAllText(Golden.Project("wormhole")))!;
        static JsonObject Cam(double x, string? attach = null)
        {
            var o = new JsonObject { ["pos"] = new JsonArray(x, -2.2, 1.1), ["yaw"] = 18.4349, ["pitch"] = -8.9849, ["roll"] = 0, ["fov"] = 50 };
            if (attach is not null) o["attach"] = attach;
            return o;
        }
        var cameras = new JsonObject { ["near"] = Cam(-6.6), ["far"] = Cam(-10) };
        foreach (var (id, c) in extra) cameras[id] = c;
        root["cameras"] = cameras;
        root["animation"]!["duration"] = 333.99;
        root["animation"]!["curves"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "cam.near.x",
            ["keys"] = new JsonArray(new JsonObject { ["t"] = 0, ["v"] = -6.6, ["interp"] = "linear" }, new JsonObject { ["t"] = 300, ["v"] = -6.1, ["interp"] = "linear" }),
        });
        return root;
    }

    static async Task<MainWindow> Open(JsonNode root)
    {
        var window = new MainWindow();
        window.Show();
        await using var s = new MemoryStream(Encoding.UTF8.GetBytes(root.ToJsonString()));
        await window.OpenStream(s, "long.json");
        return window;
    }

    [AvaloniaFact]
    public async Task Saving_KeepsTheProjectsEnd_AndEveryCamera()
    {
        var window = await Open(Project());
        try
        {
            Assert.Null(window.SaveRefusal());
            var saved = window.ProjectJson();

            Assert.Equal(333.99, (double)saved["animation"]!["duration"]!);
            Assert.Equal(["near", "far"], saved["cameras"]!.AsObject().Select(kv => kv.Key));
            Assert.Equal(333.99, window.Duration);
            Assert.Equal(333.99, window.Timeline.Data!.Duration);
            // and it reads back the same
            var again = await Open(saved);
            try { Assert.True(JsonNode.DeepEquals(saved, again.ProjectJson()), "the saved project does not round-trip"); }
            finally { again.Close(); }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Saving_AProjectWithACameraThatDidNotLoad_IsRefused()
    {
        var dangling = new JsonObject { ["pos"] = new JsonArray(0, 0, 5), ["yaw"] = 0, ["pitch"] = 0, ["roll"] = 0, ["fov"] = 50, ["attach"] = "no-such-layer" };
        var broken = new JsonObject { ["yaw"] = 0 };
        var window = await Open(Project(("riding", dangling), ("broken", broken)));
        try
        {
            var refusal = window.SaveRefusal();

            Assert.NotNull(refusal);
            Assert.Contains("2 layer(s) or camera(s)", refusal);
            Assert.Contains("camera “riding” is attached to “no-such-layer”", refusal);
            Assert.Contains("camera “broken”", refusal);
        }
        finally { window.Close(); }
    }
}
