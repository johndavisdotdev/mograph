using Mograph.Controls.Preview;

namespace Mograph.Tests;

public class FilmEncoderTests
{
    [Fact]
    public void FfmpegArguments_AreWhatTheFilmNeeds()
    {
        Assert.Equal("-y -loglevel error -f rawvideo -pix_fmt bgra -s 1920x1080 -r 30 -i - -c:v libx264 -pix_fmt yuv420p -crf 16 -movflags +faststart \"out.mp4\"",
            FilmEncoder.FfmpegArguments(1920, 1080, 1920, 1080, 30, "out.mp4"));
        // frames of another shape are scaled to cover the film and cropped, never stretched
        Assert.Contains("-s 2400x1500 ", FilmEncoder.FfmpegArguments(2400, 1500, 1920, 1080, 30, "out.mp4"));
        Assert.Contains("-vf \"scale=1920:1080:force_original_aspect_ratio=increase:flags=lanczos,crop=1920:1080\"", FilmEncoder.FfmpegArguments(2400, 1500, 1920, 1080, 30, "out.mp4"));
    }

    [Fact]
    public void ProRes_IsAppleProRes422HQ_Ten_Bit()
    {
        Assert.Equal("-y -loglevel error -f rawvideo -pix_fmt bgra -s 8192x5728 -r 60 -i - -c:v prores_ks -profile:v 3 -vendor apl0 -pix_fmt yuv422p10le \"out.mov\"",
            FilmEncoder.FfmpegArguments(8192, 5728, 8192, 5728, 60, "out.mov", FilmCodec.ProRes));
        Assert.Equal(FilmEncoder.FfmpegArguments(1920, 1080, 1920, 1080, 30, "out.mp4"), FilmEncoder.FfmpegArguments(1920, 1080, 1920, 1080, 30, "out.mp4", FilmCodec.H264));
        Assert.Equal(FilmCodec.ProRes, FilmEncoder.ParseCodec("prores"));
        Assert.Equal(FilmCodec.H264, FilmEncoder.ParseCodec(null));
        Assert.Throws<ArgumentException>(() => FilmEncoder.ParseCodec("av1"));
    }

    [Fact]
    public void AMissingFfmpeg_IsSaid()
    {
        var e = Assert.Throws<FileNotFoundException>(() => FilmEncoder.FindFfmpeg("/nowhere/ffmpeg"));
        Assert.Contains("ffmpeg", e.Message);
    }

    [Fact]
    public void Frames_BecomeAFilm()
    {
        string ffmpeg;
        try { ffmpeg = FilmEncoder.FindFfmpeg(); } catch (FileNotFoundException) { return; }   // nothing to encode with on this machine
        var path = Path.Combine(Path.GetTempPath(), $"mograph-film-{Guid.NewGuid():N}.mp4");
        try
        {
            using (var film = new FilmEncoder(64, 40, 32, 18, 30, path, ffmpeg))
            {
                var frame = new byte[64 * 40 * 4];
                for (var f = 0; f < 15; f++) { for (var k = 0; k < frame.Length; k += 4) { frame[k] = (byte)(f * 16); frame[k + 1] = (byte)(k / 4 % 64 * 4); frame[k + 3] = 255; } film.Write(frame); }
                Assert.Throws<ArgumentException>(() => film.Write(new byte[12]));
                Assert.Equal("", film.Finish());
                Assert.Equal(15, film.Frames);
            }
            Assert.True(new FileInfo(path).Length > 500, "the film should have been written");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SequenceArguments_AreATakeWithItsTimecode()
    {
        Assert.Equal("-y -loglevel error -framerate 15 -start_number 30 -i \"f/%06d.png\" -frames:v 3 -timecode 00:00:02:00 -c:v prores_ks -profile:v 3 -vendor apl0 -pix_fmt yuv422p10le \"o.mov\"",
            FilmEncoder.SequenceArguments("f/%06d.png", 30, 3, 15, "00:00:02:00", "o.mov", FilmCodec.ProRes));
        var h264 = FilmEncoder.SequenceArguments("f/%06d.png", 30, 3, 15, "00:00:02:00", "o.mp4", FilmCodec.H264);
        Assert.EndsWith("-timecode 00:00:02:00 -c:v libx264 -pix_fmt yuv420p -crf 16 -movflags +faststart \"o.mp4\"", h264);
    }

    [Fact]
    public void Encoder_WritesChapterAndComment()
    {
        string ffmpeg;
        try { ffmpeg = FilmEncoder.FindFfmpeg(); } catch (FileNotFoundException) { return; }
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe");
        if (!File.Exists(ffprobe)) return;
        var dir = Directory.CreateTempSubdirectory("mograph-chap-").FullName;
        try
        {
            for (var n = 0; n < 20; n++)
                File.WriteAllBytes(Path.Combine(dir, $"{n:D6}.png"), Mograph.Controls.Imaging.PngWriter.Encode(Enumerable.Repeat((byte)128, 32 * 24 * 4).ToArray(), 32, 24));
            var tm = Mograph.Controls.Project.TimeMap.From([new Mograph.Controls.Project.TimeScaleSegment(.5, .6, .25, .02)]);
            foreach (var (ext, codec) in new[] { ("mov", FilmCodec.ProRes), ("mp4", FilmCodec.H264) })
            {
                var o = Path.Combine(dir, "t." + ext);
                FilmEncoder.EncodeSequence(Path.Combine(dir, "%06d.png"), 0, 20, 10, "00:00:00:00", o, codec, ffmpeg, tm.Chapters(0), "the swarm take");
                var psi = new System.Diagnostics.ProcessStartInfo(ffprobe, $"-v error -show_chapters -show_entries format_tags \"{o}\"") { RedirectStandardOutput = true };
                using var p = System.Diagnostics.Process.Start(psi)!; var said = p.StandardOutput.ReadToEnd(); p.WaitForExit();
                Assert.Contains("slow motion ×4", said);
                Assert.Contains("the swarm take", said);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Sequence_BecomesATakeWithATimecodeTrack()
    {
        string ffmpeg;
        try { ffmpeg = FilmEncoder.FindFfmpeg(); } catch (FileNotFoundException) { return; }
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe");
        if (!File.Exists(ffprobe)) return;
        var dir = Directory.CreateTempSubdirectory("mograph-seq-").FullName;
        try
        {
            for (var n = 30; n < 33; n++)
            {
                var frame = new byte[64 * 48 * 4];
                for (var k = 0; k < frame.Length; k += 4) { frame[k] = (byte)(n * 5); frame[k + 1] = (byte)(k / 4 % 64 * 4); frame[k + 3] = 255; }
                File.WriteAllBytes(Path.Combine(dir, $"{n:D6}.png"), Mograph.Controls.Imaging.PngWriter.Encode(frame, 64, 48));
            }
            var pattern = Path.Combine(dir, "%06d.png");
            foreach (var (name, codec) in new[] { ("take.mov", FilmCodec.ProRes), ("take.mp4", FilmCodec.H264) })
            {
                var output = Path.Combine(dir, name);
                FilmEncoder.EncodeSequence(pattern, 30, 3, 15, "00:00:02:00", output, codec, ffmpeg);
                Assert.True(File.Exists(output));
                Assert.False(File.Exists(Path.Combine(dir, "take.partial" + Path.GetExtension(name))));
                Assert.Equal("3", Probe(ffprobe, "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", output).Split('\n')[0].Trim());
                var tags = Probe(ffprobe, "-show_entries", "stream_tags=timecode:format_tags=timecode", "-of", "default=nw=1", output).Split('\n').Select(l => l.Trim()).ToList();
                Assert.Equal(2, tags.Count(l => l.EndsWith("timecode=00:00:02:00", StringComparison.Ordinal)));   // the stream's and the file's
            }
            // a sequence ffmpeg cannot read is an IOException with its words, and no film
            var bad = Path.Combine(dir, "bad.mov");
            var e = Assert.Throws<IOException>(() => FilmEncoder.EncodeSequence(Path.Combine(dir, "nothing-%06d.png"), 0, 3, 15, "00:00:00:00", bad, FilmCodec.ProRes, ffmpeg));
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
            Assert.False(File.Exists(bad));
        }
        finally { Directory.Delete(dir, true); }
    }

    static string Probe(string ffprobe, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var said = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        return said;
    }
}
