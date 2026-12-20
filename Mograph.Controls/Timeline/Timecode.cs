namespace Mograph.Controls.Timeline;

public static class Timecode
{
    /// <summary><c>HH:MM:SS:FF</c>. Converts to whole frames first so 1/30 rounding never drops a frame.</summary>
    public static string Format(double seconds, int fps)
    {
        var total = (long)Math.Round(Math.Max(0, seconds) * fps);
        var frames = total % fps;
        var whole = (total - frames) / fps;
        return $"{whole / 3600:00}:{whole % 3600 / 60:00}:{whole % 60:00}:{frames:00}";
    }

    /// <summary>Compact ruler label; sub-minute steps drop the hour.</summary>
    public static string FormatTick(double seconds, double step)
    {
        var whole = (long)Math.Floor(Math.Max(0, seconds));
        long h = whole / 3600, m = whole % 3600 / 60, s = whole % 60;
        if (step < 1) return $"{m:00}:{s:00}.{(int)(seconds % 1 * 10)}";
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    public static double SnapToFrame(double seconds, int fps) => Math.Round(seconds * fps) / fps;

    /// <summary>Parses <c>HH:MM:SS:FF</c>, <c>MM:SS:FF</c>, <c>MM:SS</c> or plain seconds.</summary>
    public static double? Parse(string text, int fps)
    {
        text = text.Trim();
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var plain)) return plain;
        var p = text.Split(':');
        var n = new double[p.Length];
        for (var i = 0; i < p.Length; i++) if (!double.TryParse(p[i], System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
        return p.Length switch
        {
            4 => n[0] * 3600 + n[1] * 60 + n[2] + n[3] / fps,
            3 => n[0] * 60 + n[1] + n[2] / fps,
            2 => n[0] * 60 + n[1],
            _ => null,
        };
    }
}
