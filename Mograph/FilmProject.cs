using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;
using Mograph.Controls.Timeline;

namespace Mograph;

/// <summary>A film cue: a cut, event, music hit or section, as in the <c>kerr-cues/1</c> sheet.</summary>
public sealed record Cue(double Time, string Name, string Kind, string? Event);

/// <summary>Builds the timeline for the black-hole film and reads and writes its JSON files.</summary>
public static class FilmProject
{
    public const int Fps = FilmClock.Fps;
    public const double Duration = FilmClock.Duration;

    // the film's current timing (film seconds, 182 s cut): the events the renderer schedules
    public static readonly Cue[] FilmCues =
    [
        new(0, "Open: cockpit, far approach", "cut", "open"), new(10, "Wide: ship a speck", "cut", "wide1"), new(17.5, "Cockpit", "cut", "cock2"),
        new(26, "Wide (long lens)", "cut", "wide2"), new(33, "Cockpit", "cut", "cock3"), new(40, "Wide: speck over the disk", "cut", "wide3"),
        new(45, "Cockpit", "cut", "cock4"), new(50, "Wide: close", "cut", "wide4"), new(53.5, "Cockpit: maneuver begins", "cut", "cock5"),
        new(55, "Engines ignite", "event", "ignite"), new(58.5, "Wide: skimming the shadow", "cut", "wide5"), new(60, "Into the storm (POV)", "cut", "storm"),
        new(74, "Storm fight ends", "event", "fightEnd"), new(83, "Horizon crossing", "event", "horizon"), new(85, "Outside universe speeds up", "event", "clock"),
        new(93, "Inner horizon: plunge ends", "section", "inner"), new(98, "White flash, hull cameras", "cut", "flash1"), new(100.3, "Chemical engines", "event", "engines"),
        new(110, "Spine camera", "cut", "spine"), new(126, "Look-back camera", "cut", "lookback"), new(142, "Chase: pusher plate opens", "cut", "plate"),
        new(144.8, "First nuclear charge", "hit", "charge1"), new(156, "Flank camera", "cut", "flank"), new(163.5, "Second flash", "hit", "flash2"),
        new(163.9, "Last charge", "event", "chargeN"), new(169.5, "Cockpit: new universe", "cut", "cockpitEnd"), new(182, "End", "section", "end"),
    ];

    public static Color KindColor(string kind) => kind switch
    {
        "cut" => Color.Parse("#4b8dcc"), "hit" => Color.Parse("#ff9f0a"), "section" => Color.Parse("#63ab8b"), _ => Color.Parse("#7a52ff"),
    };

    /// <param name="duration">The film's end: the open project's own, or the default film's.</param>
    public static TimelineData Build(IReadOnlyList<Cue> cues, float[]? music = null, double musicDuration = 0, string musicName = "Soundtrack", double duration = Duration)
    {
        var data = new TimelineData
        {
            Duration = duration, Fps = Fps,
            Tracks =
            [
                new TimelineTrack { Id = "shots", Name = "Shots", Kind = TimelineItemKind.Broll, Height = 60 },
                new TimelineTrack { Id = "events", Name = "Events", Kind = TimelineItemKind.Graphic, Height = 44 },
                new TimelineTrack { Id = "music", Name = "Music", Kind = TimelineItemKind.Music, Height = 64 },
            ],
            Topics =
            [
                new TimelineTopic { Id = "approach", Label = "Approach", Objective = "The scale of the hole and the disk." },
                new TimelineTopic { Id = "plunge", Label = "Plunge", Objective = "Crossing the outer horizon." },
                new TimelineTopic { Id = "inside", Label = "Inside", Objective = "Between the horizons, and out." },
            ],
            Beats =
            [
                new TimelineBeat { Id = "b1", Start = 0, Duration = 53.5, Label = "Far approach", TopicId = "approach" },
                new TimelineBeat { Id = "b2", Start = 53.5, Duration = 6.5, Label = "Maneuver", TopicId = "approach" },
                new TimelineBeat { Id = "b3", Start = 60, Duration = 23, Label = "Storm", TopicId = "plunge" },
                new TimelineBeat { Id = "b4", Start = 83, Duration = 10, Label = "Horizon", TopicId = "plunge" },
                new TimelineBeat { Id = "b5", Start = 93, Duration = 49, Label = "Interior", TopicId = "inside" },
                new TimelineBeat { Id = "b6", Start = 142, Duration = 27.5, Label = "Chase", TopicId = "inside" },
                new TimelineBeat { Id = "b7", Start = 169.5, Duration = 12.5, Label = "New universe", TopicId = "inside" },
            ],
        };
        // shots run from one cut to the next
        var cuts = cues.Where(c => c.Kind == "cut").OrderBy(c => c.Time).ToList();
        for (var i = 0; i < cuts.Count; i++)
        {
            var end = i + 1 < cuts.Count ? cuts[i + 1].Time : duration;
            if (end - cuts[i].Time < 1.0 / Fps) continue;
            data.Items.Add(new TimelineItem { Id = "shot-" + i, TrackId = "shots", Start = cuts[i].Time, Duration = end - cuts[i].Time, Label = cuts[i].Name, Kind = TimelineItemKind.Broll });
        }
        // events get a short clip so they can be seen, grabbed and nudged
        var ev = 0;
        foreach (var c in cues.Where(c => c.Kind is "event" or "hit").OrderBy(c => c.Time))
            data.Items.Add(new TimelineItem { Id = "event-" + ev++, TrackId = "events", Start = c.Time, Duration = 1.5, Label = c.Name, Kind = TimelineItemKind.Graphic });
        if (music is not null)
            data.Items.Add(new TimelineItem { Id = "music-0", TrackId = "music", Start = 0, Duration = Math.Min(musicDuration, duration), Label = musicName, Kind = TimelineItemKind.Music, Waveform = music });
        return data;
    }

    public static List<TimelineMarker> Markers(IEnumerable<Cue> cues) =>
        cues.Where(c => c.Kind != "cut").Select((c, i) => new TimelineMarker { Id = "cue-" + i, Time = c.Time, Label = c.Name, Color = KindColor(c.Kind) }).ToList();

    /// <summary>Reads a <c>kerr-cues/1</c> sheet, or null when the JSON is something else.</summary>
    public static List<Cue>? ReadCues(JsonNode root)
    {
        if (root["cues"] is not JsonArray arr) return null;
        return arr.OfType<JsonObject>().Select(c => new Cue(
            c["t"]?.GetValue<double>() ?? 0, (string?)c["name"] ?? (string?)c["event"] ?? "", (string?)c["kind"] ?? "event", (string?)c["event"])).ToList();
    }

    public static (List<CameraKey> Keys, double? Spin)? ReadCamera(JsonNode root) => FilmClock.ReadCamera(root);

    /// <summary>Peak amplitudes (0..1) from a PCM WAV file, at about 20 per second; 16/24/32-bit integer or 32-bit float.</summary>
    public static (float[] Peaks, double Seconds) ReadWavPeaks(Stream s)
    {
        using var br = new BinaryReader(s);
        if (new string(br.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a WAV file.");
        br.ReadInt32();
        if (new string(br.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAV file.");
        int channels = 0, rate = 0, bits = 0, format = 0;
        while (s.Position < s.Length - 8)
        {
            var id = new string(br.ReadChars(4)); var size = br.ReadInt32();
            if (id == "fmt ")
            {
                format = br.ReadInt16(); channels = br.ReadInt16(); rate = br.ReadInt32(); br.ReadInt32(); br.ReadInt16(); bits = br.ReadInt16();
                if (format == unchecked((short)0xFFFE) && size >= 26) { br.ReadInt16(); br.ReadInt16(); br.ReadInt32(); format = br.ReadInt16(); s.Seek(size - 26, SeekOrigin.Current); }
                else s.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                if (channels == 0) throw new InvalidDataException("The WAV has no format chunk before its data.");
                var bytesPer = bits / 8; var frames = size / (bytesPer * channels);
                var per = Math.Max(1, rate / 20); var peaks = new float[(frames + per - 1) / per];
                var buf = br.ReadBytes(size);
                for (var f = 0; f < frames; f++)
                {
                    float m = 0;
                    for (var c = 0; c < channels; c++)
                    {
                        var o = (f * channels + c) * bytesPer;
                        float v = (format, bits) switch
                        {
                            (3, 32) => BitConverter.ToSingle(buf, o),
                            (_, 16) => BitConverter.ToInt16(buf, o) / 32768f,
                            (_, 24) => ((buf[o] << 8 | buf[o + 1] << 16 | buf[o + 2] << 24) >> 8) / 8388608f,
                            (_, 32) => BitConverter.ToInt32(buf, o) / 2147483648f,
                            _ => throw new InvalidDataException($"Unsupported WAV encoding ({bits}-bit, format {format})."),
                        };
                        m = Math.Max(m, Math.Abs(v));
                    }
                    peaks[f / per] = Math.Max(peaks[f / per], m);
                }
                var max = Math.Max(1e-6f, peaks.Max());
                for (var i = 0; i < peaks.Length; i++) peaks[i] /= max;
                return (peaks, (double)frames / rate);
            }
            else s.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException("The WAV has no audio data.");
    }
}
