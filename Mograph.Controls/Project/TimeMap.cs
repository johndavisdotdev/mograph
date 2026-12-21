using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mograph.Controls.Project;

/// <summary>One slow (or fast) stretch of a camera's take, in film seconds: inside [From, To] film time advances at
/// Speed per take second, eased from 1 to Speed over Ease film seconds at each end (smoothstep).</summary>
/// <remarks>Ruling O8 (RHI-2166), additive: Speed may be above 1 (a time-lapse); EaseIn and EaseOut set each end's ease
/// apart (default Ease); Log eases ln(speed) by a smootherstep (C²) instead of the speed by a smoothstep; TakeEase measures
/// the eases in take seconds instead of film seconds (a time-lapse's ease looks even in the take only so).</remarks>
public readonly record struct TimeScaleSegment(double From, double To, double Speed, double Ease,
    double? EaseIn = null, double? EaseOut = null, bool Log = false, bool TakeEase = false)
{
    /// <summary>The ease at From (film seconds, or take seconds with <see cref="TakeEase"/>).</summary>
    public double In => EaseIn ?? Ease;
    /// <summary>The ease at To.</summary>
    public double Out => EaseOut ?? Ease;
    /// <summary>The plain segment of Ruling 16: one smoothstep ease in film seconds at both ends.</summary>
    public bool Plain => EaseIn is null && EaseOut is null && !Log && !TakeEase;
}

/// <summary>
/// A camera's time-scale (Ruling 16): take time against film time. dTake/dFilm = 1/speed(film), integrated exactly
/// (Gauss–Legendre on the ramps, which are smooth), so frame n of a take, at take time n/fps, shows film time
/// <see cref="FilmAt"/>(n/fps). Identity without segments.
/// </summary>
public sealed class TimeMap
{
    readonly TimeScaleSegment[] _s;
    readonly double _start;
    readonly double[] _lin, _lout;                       // each segment's ramps' lengths in film seconds
    TimeMap(TimeScaleSegment[] s, double start)
    {
        _s = s; _start = start;
        _lin = [.. s.Select(g => g.TakeEase ? RampFilm(g, g.In, g.In, true) : g.In)];
        _lout = [.. s.Select(g => g.TakeEase ? RampFilm(g, g.Out, g.Out, false) : g.Out)];
    }

    public static readonly TimeMap Identity = new([], 0);
    public bool IsIdentity => _s.Length == 0 && _start == 0;
    public IReadOnlyList<TimeScaleSegment> Segments => _s;
    /// <summary>The film time of take time 0 (Ruling O8: a time-lapse take may start before film time 0); 0 by default.</summary>
    public double Start => _start;

    public static TimeMap From(IReadOnlyList<TimeScaleSegment> segments, double start = 0)
    {
        var s = segments.OrderBy(x => x.From).ToArray();
        for (var i = 0; i < s.Length; i++)
        {
            var g = s[i];
            if (!(g.To > g.From) || !(g.Speed > 0) || g.Ease < 0 || g.In < 0 || g.Out < 0)
                throw new ArgumentException($"a time-scale segment needs From < To, a speed above 0 and eases that fit in it (got {g})");
            if (i > 0 && g.From < s[i - 1].To) throw new ArgumentException("time-scale segments must not overlap");
        }
        if (s.Length > 0 && start > s[0].From) throw new ArgumentException($"a take cannot start ({start}) inside or after its first time-scale segment ({s[0].From})");
        if (s.Length == 0 && start == 0) return Identity;
        var m = new TimeMap(s, start);
        for (var i = 0; i < s.Length; i++)
            if (m._lin[i] + m._lout[i] > s[i].To - s[i].From + 1e-12)
                throw new ArgumentException($"a time-scale segment needs From < To, a speed above 0 and eases that fit in it (got {s[i]})");
        return m;
    }

    static double Smooth(double u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }
    static double Smoother(double u) { u = Math.Clamp(u, 0, 1); return u * u * u * (u * (6 * u - 15) + 10); }

    /// <summary>A ramp's speed at progress x from the speed-1 end (0) to the segment's speed (1).</summary>
    static double Ramp(TimeScaleSegment g, double x) =>
        g.Log ? Math.Exp(Math.Log(g.Speed) * Smoother(x)) : 1 + (g.Speed - 1) * Smooth(x);

    /// <summary>A take-second ramp (length e take seconds): film seconds over its first v take seconds, from its start
    /// (the in-ramp starts at speed 1, the out-ramp at the segment's speed).</summary>
    static double RampFilm(TimeScaleSegment g, double e, double v, bool inRamp)
    {
        if (e <= 0 || v <= 0) return 0;
        const int panels = 64; double h = v / panels, sum = 0;
        for (var p = 0; p < panels; p++)
        {
            double m = (p + .5) * h, r = h / 2;
            for (var k = 0; k < 8; k++) { var w = (m + GX[k] * r) / e; sum += GW[k] * r * Ramp(g, inRamp ? w : 1 - w); }
        }
        return sum;
    }

    /// <summary>The take seconds a take-second ramp spends on its first d film seconds (RampFilm inverted).</summary>
    static double RampTake(TimeScaleSegment g, double e, double d, bool inRamp)
    {
        if (d <= 0) return 0;
        double lo = 0, hi = e, v = e * .5;
        for (var it = 0; it < 200; it++)
        {
            var r = RampFilm(g, e, v, inRamp) - d;
            if (Math.Abs(r) < 1e-13) break;
            if (r > 0) hi = v; else lo = v;
            var n = v - r / Ramp(g, inRamp ? v / e : 1 - v / e);
            v = n > lo && n < hi ? n : (lo + hi) / 2;
            if (hi - lo < 1e-15) break;
        }
        return v;
    }

    /// <summary>Film seconds per take second at film time f.</summary>
    public double SpeedAt(double f)
    {
        for (var i = 0; i < _s.Length; i++)
        {
            var g = _s[i];
            if (f <= g.From || f >= g.To) continue;
            if (g.Plain)
            {
                if (g.Ease > 0 && f < g.From + g.Ease) return 1 + (g.Speed - 1) * Smooth((f - g.From) / g.Ease);
                if (g.Ease > 0 && f > g.To - g.Ease) return g.Speed + (1 - g.Speed) * Smooth((f - (g.To - g.Ease)) / g.Ease);
                return g.Speed;
            }
            if (_lin[i] > 0 && f < g.From + _lin[i])
                return g.TakeEase ? Ramp(g, RampTake(g, g.In, f - g.From, true) / g.In) : Ramp(g, (f - g.From) / g.In);
            if (_lout[i] > 0 && f > g.To - _lout[i])
                return g.TakeEase ? Ramp(g, 1 - RampTake(g, g.Out, f - (g.To - _lout[i]), false) / g.Out) : Ramp(g, (g.To - f) / g.Out);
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
        double take = 0, at = _start;
        for (var i = 0; i < _s.Length; i++)
        {
            var g = _s[i];
            if (f <= g.From) break;
            take += g.From - at; at = g.From;
            // the ramps are smooth pieces; the middle is constant
            double e1 = g.From + _lin[i], e2 = g.To - _lout[i], x = Math.Min(f, g.To);
            take += g.TakeEase ? RampTake(g, g.In, Math.Min(x, e1) - g.From, true) : Piece(g.From, Math.Min(x, e1));
            if (x > e1) take += (Math.Min(x, e2) - e1) / g.Speed;
            if (x > e2) take += g.TakeEase ? RampTake(g, g.Out, x - e2, false) : Piece(e2, x);
            at = x;
            if (f < g.To) return take;
        }
        return take + (f - at);
    }

    /// <summary>Film seconds at take time T (the inverse of <see cref="TakeAt"/>, to 1e-12).</summary>
    public double FilmAt(double take)
    {
        if (_s.Length == 0) return _start + take;
        if (take <= _s[0].From - _start) return _start + take;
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
            ["segments"] = Write(),
            ["frames"] = frames,
        };
        File.WriteAllText(path + ".tmp", root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>The project's <c>"timescale"</c> array (film seconds).</summary>
    /// <remarks>Ruling O8's fields are optional: "easeIn", "easeOut", "shape": "log", "easeUnit": "take", and "start" (the
    /// take's film start) on the first segment.</remarks>
    public static TimeMap Read(JsonNode? node) =>
        node is JsonArray a ? From([.. a.Select(x => new TimeScaleSegment((double)x!["from"]!, (double)x["to"]!, (double)x["speed"]!, (double?)x["ease"] ?? 0,
                (double?)x["easeIn"], (double?)x["easeOut"], (string?)x["shape"] == "log", (string?)x["easeUnit"] == "take"))],
            a.Count > 0 && a[0]?["start"] is { } st ? (double)st : 0) : Identity;

    public JsonArray Write() => new([.. _s.Select((g, i) =>
    {
        var o = new JsonObject { ["from"] = g.From, ["to"] = g.To, ["speed"] = g.Speed, ["ease"] = g.Ease };
        if (g.EaseIn is { } ei) o["easeIn"] = ei;
        if (g.EaseOut is { } eo) o["easeOut"] = eo;
        if (g.Log) o["shape"] = "log";
        if (g.TakeEase) o["easeUnit"] = "take";
        if (i == 0 && _start != 0) o["start"] = _start;
        return (JsonNode?)o;
    })]);
}

/// <summary>A take's frames under its camera's time map: how many, and the film time of each.</summary>
public static class TakeFrames
{
    /// <summary>Frames in a take of a film that ends at <paramref name="filmEnd"/>: ceil(take length × fps).</summary>
    public static int Count(TimeMap m, double filmEnd, int fps) => (int)Math.Ceiling(m.TakeLength(filmEnd) * fps - 1e-9);
    /// <summary>Frame n's film time: take time n/fps through the map.</summary>
    public static double FilmTime(TimeMap m, int n, int fps) => m.FilmAt(n / (double)fps);
}
