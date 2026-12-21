using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mograph.Controls.Project;

/// <summary>One slow (or fast) stretch of a camera's take, in film seconds: inside [From, To] film time advances at
/// Speed per take second, eased from 1 to Speed over Ease film seconds at each end (smoothstep).</summary>
public readonly record struct TimeScaleSegment(double From, double To, double Speed, double Ease);

/// <summary>
/// A camera's time-scale (Ruling 16): take time against film time. dTake/dFilm = 1/speed(film), integrated exactly
/// (Gauss–Legendre on the ramps, which are smooth), so frame n of a take, at take time n/fps, shows film time
/// <see cref="FilmAt"/>(n/fps). Identity without segments.
/// </summary>
public sealed class TimeMap
{
    readonly TimeScaleSegment[] _s;
    TimeMap(TimeScaleSegment[] s) { _s = s; }

    public static readonly TimeMap Identity = new([]);
    public bool IsIdentity => _s.Length == 0;
    public IReadOnlyList<TimeScaleSegment> Segments => _s;

    public static TimeMap From(IReadOnlyList<TimeScaleSegment> segments)
    {
        var s = segments.OrderBy(x => x.From).ToArray();
        for (var i = 0; i < s.Length; i++)
        {
            var g = s[i];
            if (!(g.To > g.From) || !(g.Speed > 0) || g.Ease < 0 || 2 * g.Ease > g.To - g.From)
                throw new ArgumentException($"a time-scale segment needs From < To, a speed above 0 and eases that fit in it (got {g})");
            if (i > 0 && g.From < s[i - 1].To) throw new ArgumentException("time-scale segments must not overlap");
        }
        return s.Length == 0 ? Identity : new TimeMap(s);
    }

    static double Smooth(double u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    /// <summary>Film seconds per take second at film time f.</summary>
    public double SpeedAt(double f)
    {
        foreach (var g in _s)
        {
            if (f <= g.From || f >= g.To) continue;
            if (g.Ease > 0 && f < g.From + g.Ease) return 1 + (g.Speed - 1) * Smooth((f - g.From) / g.Ease);
            if (g.Ease > 0 && f > g.To - g.Ease) return g.Speed + (1 - g.Speed) * Smooth((f - (g.To - g.Ease)) / g.Ease);
            return g.Speed;
        }
        return 1;
    }

    static readonly double[] GX = [-.9602898564975363, -.7966664774136267, -.5255324099163290, -.1834346424956498, .1834346424956498, .5255324099163290, .7966664774136267, .9602898564975363];
    static readonly double[] GW = [.1012285362903763, .2223810344533745, .3137066458778873, .3626837833783620, .3626837833783620, .3137066458778873, .2223810344533745, .1012285362903763];

    /// <summary>∫ 1/speed over [a, b] within one smooth piece, by 64 panels of 8-point Gauss–Legendre.</summary>
    double Piece(double a, double b)
    {
        if (b <= a) return 0;
        const int panels = 64; double h = (b - a) / panels, sum = 0;
        for (var p = 0; p < panels; p++)
        {
            double m = a + (p + .5) * h, r = h / 2;
            for (var k = 0; k < 8; k++) sum += GW[k] * r / SpeedAt(m + GX[k] * r);
        }
        return sum;
    }

    /// <summary>Take seconds at film time f.</summary>
    public double TakeAt(double f)
    {
        double take = 0, at = 0;
        foreach (var g in _s)
        {
            if (f <= g.From) break;
            take += g.From - at; at = g.From;
            // the ramps are smooth pieces; the middle is constant
            double e1 = g.From + g.Ease, e2 = g.To - g.Ease, x = Math.Min(f, g.To);
            take += Piece(g.From, Math.Min(x, e1));
            if (x > e1) take += (Math.Min(x, e2) - e1) / g.Speed;
            if (x > e2) take += Piece(e2, x);
            at = x;
            if (f < g.To) return take;
        }
        return take + (f - at);
    }

    /// <summary>Film seconds at take time T (the inverse of <see cref="TakeAt"/>, to 1e-12).</summary>
    public double FilmAt(double take)
    {
        if (_s.Length == 0 || take <= _s[0].From) return take;
        // bracket, then Newton steps safeguarded by bisection (TakeAt is increasing, its slope 1/speed)
        double lo = _s[0].From, hi = Math.Max(take, _s[0].From);
        while (TakeAt(hi) < take) hi = lo + 2 * (hi - lo) + 1;
        var f = (lo + hi) / 2;
        for (var it = 0; it < 200; it++)
        {
            var d = TakeAt(f) - take;
            if (Math.Abs(d) < 1e-13) break;
            if (d > 0) hi = f; else lo = f;
            var n = f - d * SpeedAt(f);
            f = n > lo && n < hi ? n : (lo + hi) / 2;
            if (hi - lo < 1e-14) break;
        }
        return f;
    }

    /// <summary>The take's length for a film that ends at <paramref name="filmEnd"/>.</summary>
    public double TakeLength(double filmEnd) => TakeAt(filmEnd);

    /// <summary>The segments as chapters of a film that starts at take time <paramref name="takeStart"/>: start and end (take
    /// seconds from the film's start) and a title, "slow motion ×40 (film 95.000–96.000 s)".</summary>
    public IReadOnlyList<(double Start, double End, string Title)> Chapters(double takeStart) =>
        [.. _s.Select(g => (TakeAt(g.From) - takeStart, TakeAt(g.To) - takeStart,
            string.Create(CultureInfo.InvariantCulture, $"{(g.Speed < 1 ? "slow motion" : "fast motion")} ×{(g.Speed < 1 ? 1 / g.Speed : g.Speed):0.##} (film {g.From:0.000}–{g.To:0.000} s)")))];

    /// <summary>Write <c>&lt;camera&gt;.timemap.json</c>: for frames first..first+count−1, take seconds and film seconds.</summary>
    public void WriteSidecar(string path, int fps, int first, int count)
    {
        var frames = new JsonArray();
        for (var n = first; n < first + count; n++) { var t = n / (double)fps; frames.Add(new JsonArray(t, FilmAt(t))); }
        var root = new JsonObject
        {
            ["format"] = "mograph-timemap/1", ["fps"] = fps,
            ["segments"] = new JsonArray([.. _s.Select(g => (JsonNode?)new JsonObject { ["from"] = g.From, ["to"] = g.To, ["speed"] = g.Speed, ["ease"] = g.Ease })]),
            ["frames"] = frames,
        };
        File.WriteAllText(path + ".tmp", root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>The project's <c>"timescale"</c> array (film seconds).</summary>
    public static TimeMap Read(JsonNode? node) =>
        node is JsonArray a ? From([.. a.Select(x => new TimeScaleSegment((double)x!["from"]!, (double)x["to"]!, (double)x["speed"]!, (double?)x["ease"] ?? 0))]) : Identity;

    public JsonArray Write() => new([.. _s.Select(g => (JsonNode?)new JsonObject { ["from"] = g.From, ["to"] = g.To, ["speed"] = g.Speed, ["ease"] = g.Ease })]);
}

/// <summary>A take's frames under its camera's time map: how many, and the film time of each.</summary>
public static class TakeFrames
{
    /// <summary>Frames in a take of a film that ends at <paramref name="filmEnd"/>: ceil(take length × fps).</summary>
    public static int Count(TimeMap m, double filmEnd, int fps) => (int)Math.Ceiling(m.TakeLength(filmEnd) * fps - 1e-9);
    /// <summary>Frame n's film time: take time n/fps through the map.</summary>
    public static double FilmTime(TimeMap m, int n, int fps) => m.FilmAt(n / (double)fps);
}
