using Mograph.Controls.Animation;
using Mograph.Controls.Imaging;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>The files and the clock of per-camera takes (no GPU): where frames live, when one is whole, which frame is which time,
/// and when two cameras see the same thing.</summary>
public class TakesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mograph-takes-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void FramePath_IsSixDigitsUnderTheCamera() =>
        Assert.Equal(Path.Combine("out", "orbit", "frames", "000042.png"), Takes.FramePath("out", "orbit", 42));

    [Fact]
    public void IsComplete_OnlyWhenTheFileEndsWithIEND()
    {
        var bytes = PngWriter.Encode(new byte[16 * 8 * 4], 16, 8);
        var whole = Path.Combine(_dir, "whole.png"); File.WriteAllBytes(whole, bytes);
        var short1 = Path.Combine(_dir, "short1.png"); File.WriteAllBytes(short1, bytes[..^1]);
        var half = Path.Combine(_dir, "half.png"); File.WriteAllBytes(half, bytes[..(bytes.Length / 2)]);
        var tiny = Path.Combine(_dir, "tiny.png"); File.WriteAllBytes(tiny, [1, 2, 3]);

        Assert.True(Takes.IsComplete(whole));
        Assert.False(Takes.IsComplete(short1));
        Assert.False(Takes.IsComplete(half));
        Assert.False(Takes.IsComplete(tiny));
        Assert.False(Takes.IsComplete(Path.Combine(_dir, "missing.png")));
    }

    [Fact]
    public void FrameRange_IsOnTheFilmClock()
    {
        Assert.Equal((30, 33), Takes.FrameRange(2.0, 2.2, 15));
        Assert.Equal((0, 1925), Takes.FrameRange(0, 128.3, 15));
        Assert.Equal((1, 3), Takes.FrameRange(0.1, 0.3, 10));
    }

    [Fact]
    public void SharedThrough_StopsAtTheFirstDifference()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var rest = new KerrCamera(new Vec3(1, 2, 3), 10, -5, 2, 40);
        foreach (var id in new[] { "a", "b", "c" }) anim.AddCamera(id, rest);
        foreach (var id in new[] { "a", "b" })
            foreach (var (t, x) in new[] { (0.0, 0.0), (0.5, 1.0), (1.0, 2.0) }) anim[$"cam.{id}.x"].Curve.SetKey(t, x, CurveInterpolation.Linear);
        anim["cam.a.x"].Curve.SetKey(1.5, 3, CurveInterpolation.Linear);
        anim["cam.b.x"].Curve.SetKey(1.5, 9, CurveInterpolation.Linear);
        anim["cam.c.x"].Curve.SetKey(0, 5, CurveInterpolation.Linear);   // c differs from the very first frame

        Assert.Equal(29, Takes.SharedThrough(anim, scene, "a", "b", 30, 60));
        Assert.Equal(-1, Takes.SharedThrough(anim, scene, "a", "c", 30, 60));
        Assert.Equal(59, Takes.SharedThrough(anim, scene, "a", "a", 30, 60));
        // the end cuts it: frames before 20 are shared
        Assert.Equal(19, Takes.SharedThrough(anim, scene, "a", "b", 30, 20));
        var s = Takes.StateOf(anim, scene, "a", 1.0);
        Assert.Equal(anim.CameraAt("a", 1.0 - 1.0 / 240, scene.Camera), s.Before);
        Assert.Equal(anim.CameraAt("a", 1.0, scene.Camera), s.At);
        Assert.Equal(anim.CameraAt("a", 1.0 + 1.0 / 240, scene.Camera), s.After);
    }

    [Fact]
    public void Takes_FrameCount_UsesTakeLength()
    {
        var anim = new SceneAnimation(); var rest = new KerrCamera(new Vec3(1, 2, 3), 10, -5, 2, 40);
        anim.AddCamera("a", rest); anim.AddCamera("slow", rest);
        anim.SetTimeMap("slow", TimeMap.From([new TimeScaleSegment(2, 3, .25, .1)]));
        var tm = anim.TimeMapOf("slow");
        Assert.Equal(TakeFrames.Count(anim.TimeMapOf("a"), 10, 30), 300);
        Assert.Equal((int)Math.Ceiling(tm.TakeLength(10) * 30 - 1e-9), TakeFrames.Count(tm, 10, 30));
        Assert.True(TakeFrames.Count(tm, 10, 30) > 360);
        Assert.Equal(tm.FilmAt(100 / 30.0), TakeFrames.FilmTime(tm, 100, 30));
    }

    [Fact]
    public void Takes_StopSharing_AtSegmentStart()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var rest = new KerrCamera(new Vec3(1, 2, 3), 10, -5, 2, 40);
        anim.AddCamera("a", rest); anim.AddCamera("b", rest);
        foreach (var id in new[] { "a", "b" }) foreach (var (t, x) in new[] { (0.0, 0.0), (4.0, 2.0) }) anim[$"cam.{id}.x"].Curve.SetKey(t, x, CurveInterpolation.Linear);
        anim.SetTimeMap("b", TimeMap.From([new TimeScaleSegment(2, 3, .25, .1)]));
        // frame 60 is film time 2.0 for both; frame 61 is 2.0333 for a and less for b
        Assert.Equal(60, Takes.SharedThrough(anim, scene, "a", "b", 30, 120));
    }

    [Fact]
    public void SharedThrough_SeesAnExposureDifference()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var rest = new KerrCamera(new Vec3(1, 2, 3), 10, -5, 2, 40);
        anim.AddCamera("a", rest); anim.AddCamera("b", rest);
        foreach (var (t, ev) in new[] { (0.0, 0.0), (0.5, 0.0), (1.0, 2.0) }) anim["exposure.b"].Curve.SetKey(t, ev, CurveInterpolation.Linear);

        Assert.Equal(15, Takes.SharedThrough(anim, scene, "a", "b", 30, 60));   // exposure.b leaves 0 EV after 0.5 s: frame 15 (0.5 s) still agrees, 16 does not
    }

    [Fact]
    public void Fingerprint_ChangesWithTheProjectAndTheOptions_Only()
    {
        byte[] p = [1, 2, 3], q = [1, 2, 4];
        var f = TakeFingerprint.Of(p, "size=64x48");
        Assert.Equal(f, TakeFingerprint.Of([1, 2, 3], "size=64x48"));
        Assert.NotEqual(f, TakeFingerprint.Of(q, "size=64x48"));
        Assert.NotEqual(f, TakeFingerprint.Of(p, "size=32x24"));
    }

    [Fact]
    public void Record_RoundTripsUnderItsFingerprint_AndIsEmptyUnderAnother()
    {
        var r = TakeRecord.Read(_dir, "cam", "f1");
        foreach (var n in new[] { 3, 4, 5, 9 }) r.Add(n);
        r.Write(_dir, "cam");

        var same = TakeRecord.Read(_dir, "cam", "f1"); var other = TakeRecord.Read(_dir, "cam", "f2");

        Assert.Equal([3, 4, 5, 9], Enumerable.Range(0, 12).Where(same.Has));
        Assert.DoesNotContain(Enumerable.Range(0, 12), other.Has);
        File.WriteAllText(TakeRecord.PathIn(_dir, "cam"), "{ cut short");
        Assert.DoesNotContain(Enumerable.Range(0, 12), TakeRecord.Read(_dir, "cam", "f1").Has);
    }

    [Fact]
    public void Manifest_RoundTrips()
    {
        var dir = Path.Combine(_dir, "nested", "out");
        Assert.Null(TakesManifest.Read(dir));
        var m = new TakesManifest(15, 640, 480, 3);
        m.Write(dir);
        Assert.Equal(m, TakesManifest.Read(dir));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "takes.json")))!;
        Assert.Equal("mograph-takes/1", (string?)json["format"]);
    }
}
