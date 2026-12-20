namespace Mograph;

/// <summary>
/// Reads settings from a .env file (KEY=VALUE lines; # comments, optional "export ", optional quotes). A real
/// environment variable always wins. The file is looked for in the current directory, then in the app's folder and
/// each folder above it (so Mograph/.env is found when running from bin/…). Values are never logged.
/// </summary>
internal static class DotEnv
{
    static Dictionary<string, string>? _values;
    public static string? FoundAt { get; private set; }

    public static string? Get(string name)
    {
        if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } v) return v;
        _values ??= Load();
        return _values.TryGetValue(name, out var f) && f.Length > 0 ? f : null;
    }

    static Dictionary<string, string> Load()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var dirs = new List<string> { Environment.CurrentDirectory };
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) dirs.Add(d.FullName);
        var file = dirs.Select(d => Path.Combine(d, ".env")).FirstOrDefault(File.Exists);
        if (file is null) return result;
        FoundAt = file;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
            var eq = line.IndexOf('='); if (eq <= 0) continue;
            var key = line[..eq].Trim(); var val = line[(eq + 1)..].Trim();
            if (val.Length >= 2 && (val[0] == '"' && val[^1] == '"' || val[0] == '\'' && val[^1] == '\'')) val = val[1..^1];
            else if (val.IndexOf(" #", StringComparison.Ordinal) is var c and >= 0) val = val[..c].TrimEnd();
            result[key] = val;
        }
        return result;
    }
}
