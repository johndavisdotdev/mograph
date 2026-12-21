using System.Globalization;
using Mograph.Controls.Animation;
using Mograph.Controls.Timeline;

namespace Mograph.Cli;

/// <summary>The command line could not be understood: exit code 2.</summary>
sealed class UsageException(string message) : Exception(message);

/// <summary>The command was understood but could not be done: exit code 1.</summary>
sealed class CliException(string message) : Exception(message);

/// <summary>
/// A command's arguments: positional words, options with a value (<c>--at 2</c> or <c>--at=2</c>, repeatable) and
/// flags (<c>--no-grid</c>). Only the options the command declares are accepted; anything else is a usage error.
/// A word is an option only when it starts with <c>--</c>, so negative numbers pass as values and positionals.
/// </summary>
sealed class Args
{
    readonly List<string> _positional = [];
    readonly Dictionary<string, List<string>> _values = [];
    readonly HashSet<string> _flags = [];
    readonly string _command;

    Args(string command) => _command = command;

    public static Args Parse(string command, IReadOnlyList<string> words, IEnumerable<string> valued, IEnumerable<string>? flags = null)
    {
        var a = new Args(command);
        var takesValue = valued.ToHashSet(); var isFlag = (flags ?? []).ToHashSet();
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (!w.StartsWith("--", StringComparison.Ordinal) || w == "--") { a._positional.Add(w); continue; }
            var eq = w.IndexOf('=');
            var name = eq > 0 ? w[..eq] : w;
            if (isFlag.Contains(name))
            {
                if (eq > 0) throw new UsageException($"{name} takes no value (in `mograph {command}`)");
                a._flags.Add(name);
            }
            else if (takesValue.Contains(name))
            {
                string value;
                if (eq > 0) value = w[(eq + 1)..];
                else if (i + 1 < words.Count) value = words[++i];
                else throw new UsageException($"{name} needs a value (in `mograph {command}`)");
                if (!a._values.TryGetValue(name, out var list)) a._values[name] = list = [];
                list.Add(value);
            }
            else throw new UsageException($"`mograph {command}` has no option {name}");
        }
        return a;
    }

    public int PositionalCount => _positional.Count;
    public bool Has(string flag) => _flags.Contains(flag);
    public string? Get(string name) => _values.TryGetValue(name, out var l) ? l[^1] : null;
    public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var l) ? l : [];

    public string Positional(int i, string what) =>
        i < _positional.Count ? _positional[i] : throw new UsageException($"`mograph {_command}` needs {what}");

    public void NoMorePositionals(int n)
    {
        if (_positional.Count > n) throw new UsageException($"`mograph {_command}` does not take “{_positional[n]}”");
    }

    public string Require(string name, string what) => Get(name) ?? throw new UsageException($"`mograph {_command}` needs {name} {what}");

    // ── Values ───────────────────────────────────────────────────────────────
    public static double Number(string text, string what)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) return v;
        throw new UsageException($"{what} “{text}” is not a number");
    }

    public static int Integer(string text, string what, int min, int max)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) throw new UsageException($"{what} “{text}” is not a whole number");
        if (v < min || v > max) throw new UsageException($"{what} {text} is out of range: it must be {min} to {max}");
        return v;
    }

    /// <summary>A film time: seconds (2.5) or a timecode (HH:MM:SS:FF, MM:SS:FF, MM:SS), inside the film. With
    /// <paramref name="withinDefaultLength"/> false the end is not checked here (a project's film may be longer than the default).
    /// With <paramref name="beforeZero"/> a time before film time 0 is taken (Ruling O2: a time-lapse take starts there).</summary>
    public static double Time(string text, string what, bool withinDefaultLength = true, bool beforeZero = false)
    {
        var minus = beforeZero && text.StartsWith('-');
        if (Timecode.Parse(minus ? text[1..] : text, FilmClock.Fps) is not { } t || !double.IsFinite(t))
            throw new UsageException($"{what} “{text}” is not a time: give seconds (2.5) or a timecode (00:00:02:15)");
        if (minus) t = -t;
        if (t < 0 && !beforeZero) throw new UsageException($"{what} {text} is before the start of the film");
        if (withinDefaultLength && t > FilmClock.Duration) throw new UsageException($"{what} {text} is after the end of the film ({FilmClock.Duration} s)");
        return t;
    }

    /// <summary>WIDTHxHEIGHT in pixels, each 2 to 16384.</summary>
    public static (int W, int H) Size(string text, string what)
    {
        var p = text.Split('x', '×', 'X');
        if (p.Length != 2 || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w) || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h))
            throw new UsageException($"{what} “{text}” is not a size: give WIDTHxHEIGHT, for example 1920x1080");
        if (w < 2 || h < 2 || w > 16384 || h > 16384) throw new UsageException($"{what} {text} is out of range: each side is 2 to 16384 pixels");
        return (w, h);
    }

    public static T Choice<T>(string text, string what) where T : struct, Enum =>
        Enum.TryParse<T>(text, true, out var v) && Enum.IsDefined(v) && !int.TryParse(text, out _) ? v
            : throw new UsageException($"{what} “{text}” is not one of: {string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()))}");
}
