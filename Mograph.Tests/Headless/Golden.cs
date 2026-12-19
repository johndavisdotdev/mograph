using System.Runtime.CompilerServices;

namespace Mograph.Tests;

/// <summary>The golden projects and the app's captures of them (Mograph.Tests/Headless/golden), found from this
/// source file so a build into any output folder still reads them.</summary>
static class Golden
{
    public static readonly string[] Names = ["hole-disk", "wormhole", "falling"];

    /// <summary>The film time each golden frame was captured at.</summary>
    public static double At(string name) => name switch { "hole-disk" => 2, "wormhole" => 1, "falling" => 3, _ => throw new ArgumentException(name) };

    public static string Dir => Path.Combine(Path.GetDirectoryName(Here())!, "golden");
    public static string Project(string name) => Path.Combine(Dir, name + ".json");
    public static string Frame(string name) => Path.Combine(Dir, name + ".png");

    static string Here([CallerFilePath] string path = "") => path;
}
