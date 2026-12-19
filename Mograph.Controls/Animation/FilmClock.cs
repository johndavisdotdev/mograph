using System.Text.Json.Nodes;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Animation;

/// <summary>The film's frame rate and length, and its <c>kerr-camera/1</c> camera keys: what the app and the console
/// app both time a project by.</summary>
public static class FilmClock
{
    public const int Fps = 30;
    public const double Duration = 182;

    /// <summary>A <c>kerr-camera/1</c> sheet's pose keys in time order, and its spin; null when the JSON is something else.</summary>
    public static (List<CameraKey> Keys, double? Spin)? ReadCamera(JsonNode root)
    {
        if ((string?)root["format"] != "kerr-camera/1" || root["keys"] is not JsonArray arr) return null;
        var keys = arr.OfType<JsonObject>().Select(k =>
        {
            var p = k["pos"]!.AsArray().Select(v => v!.GetValue<double>()).ToArray();
            return new CameraKey
            {
                Time = k["t"]?.GetValue<double>() ?? 0,
                Camera = new KerrCamera(new Vec3(p[0], p[1], p[2]), D(k, "yaw"), D(k, "pitch"), D(k, "roll"), k["fov"]?.GetValue<double>() ?? 50),
            };
        }).OrderBy(k => k.Time).ToList();
        return (keys, root["scene"]?["spin"]?.GetValue<double>());
        static double D(JsonObject o, string n) => o[n]?.GetValue<double>() ?? 0;
    }
}
