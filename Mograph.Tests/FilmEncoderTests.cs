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
}
