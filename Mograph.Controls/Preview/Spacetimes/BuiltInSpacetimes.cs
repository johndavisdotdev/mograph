using System.Reflection;

namespace Mograph.Controls.Preview;

/// <summary>
/// Spacetime layers that ship with Mograph. They are ordinary custom shader layers: adding one writes a copy of its
/// .metal file into the project's shaders folder, which then belongs to the project and can be edited like any other.
/// </summary>
public static class BuiltInSpacetimes
{
    public const string KerrBlackHoleFile = "kerr-black-hole.metal";

    public static string Source(string file)
    {
        using var s = typeof(BuiltInSpacetimes).Assembly.GetManifestResourceStream("Mograph.Controls.Spacetimes." + file)
            ?? throw new FileNotFoundException("No built-in spacetime named " + file);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Write a copy into <paramref name="dir"/> (a new name if one is taken) and return its path.</summary>
    public static string WriteCopy(string file, string dir, string? stem = null)
    {
        Directory.CreateDirectory(dir);
        stem ??= Path.GetFileNameWithoutExtension(file);
        var path = Path.Combine(dir, stem + ".metal");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{stem}-{n}.metal");
        File.WriteAllText(path, Source(file));
        return path;
    }
}
