using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;

namespace Mograph.Tests;

/// <summary>The chlorine world type: its physics (a C# twin of julia/MographLook/src/Halogen.jl), the tables Julia writes,
/// the world block the planet look packs, and the buffers that carry it to the kernel.</summary>
public class HalogenWorldTests
{
    static readonly KerrCamera Cam = new(new Vec3(0, -50, 0), 90, 0, 0, 50);

    static void Near(double expected, double actual) => Assert.True(Math.Abs(actual - expected) <= 1e-6 * Math.Abs(expected), $"expected {expected:R}, got {actual:R}");

    // The reference numbers are Julia's (julia --project=julia/MographLook, `using MographLook; const M = MographLook`):
    //   w1 = M.HalogenWorld()
    //   w2 = M.HalogenWorld(radius_km=3390.0, g=9.81, o2_bar=.21, datum_K=230.0, lapse_K_km=4.0, trop_km=15.0, humidity=.3)
    //   for z in (0.0, 12.0, 25.0): T = M.temperature(w, z); M.cl2_density(w, z); M.cl2_scale_height_km(w, z);
    //                               M.air_scale_height_km(w, T); M.rayleigh_coefficient(w, z) → (o2, cl2)
    //   M.frost_line_km(w1) = 9.27666…, M.frost_line_km(w2) = 14.4575
    //   for T in (150, 172.17, 190, 250): M.cl2_psat(T); M.cl2_sigma(330.0, T); M.cl2_sigma(406.5, T)
    //   M.cl2_density(w1, 0) * 3390e5 / 1e20 = 7464581.14…e-20 (n₀); M.rayleigh_550(M.halogen_air(w1)) = 46.53000488…
    static readonly HalogenWorld W1 = new();
    static readonly HalogenWorld W2 = new(3390, 9.81, .21, 230, 4, 15, .3, 25, 9, .3, 12, 1);

    [Fact]
    public void HalogenAir_MatchesJulia()
    {
        // (z, T, n, Cl₂ scale height, air scale height at T, O₂ Rayleigh, Cl₂ Rayleigh)
        (double Z, double T, double N, double H, double Air, double O2, double Cl2)[] w1 =
        [
            (0, 200, 2.2019413399373448e+18, 5.4527926723423628, 14.007719520587525, 0.013725665157166491, 0.0088670950135915014),
            (12, 164, 1.0917417878708338e+17, 2.6662839134452261, 11.48633000688177, 0.005827551652760085, 0.00043963833131151431),
            (25, 140, 1925194299303323, 9.8054036644112674, 9.8054036644112674, 0.0023037477510640786, 7.7526501101219278e-06),
        ];
        (double Z, double T, double N, double H, double Air, double O2, double Cl2)[] w2 =
        [
            (0, 230, 6.2719724881175491e+18, 5.6744304434145736, 6.0921442746775405, 0.0031330322641358291, 0.025256883535486316),
            (12, 182, 3.8607938019577645e+17, 3.2728590471579078, 4.8207402521361402, 0.00043703215935082015, 0.0015547201394029316),
            (25, 170, 14648207738700062, 4.502889246500791, 4.502889246500791, 5.1733790756095458e-05, 5.8987515898845721e-05),
        ];
        foreach (var (w, rows) in new[] { (W1, w1), (W2, w2) })
            foreach (var r in rows)
            {
                var T = HalogenAir.TemperatureK(w, r.Z);
                Near(r.T, T);
                Near(r.N, HalogenAir.Cl2Density(w, r.Z));
                Near(r.H, HalogenAir.Cl2ScaleHeightKm(w, r.Z));
                Near(r.Air, HalogenAir.AirScaleHeightKm(w, T));
                var (o2, cl2) = HalogenAir.RayleighCoefficient(w, r.Z);
                Near(r.O2, o2); Near(r.Cl2, cl2);
            }
        Near(9.2766666666666708, HalogenAir.FrostLineKm(W1));
        Near(14.457500000000003, HalogenAir.FrostLineKm(W2));
        (double T, double P, double S330, double S406)[] sat =
        [
            (150, 66.446714895502993, 2.6878089245876927e-19, 1.3088470217399499e-20),
            (172.17, 1371.5859083377075, 2.6878089245876927e-19, 1.3088470217399499e-20),
            (190, 6034.1875434791909, 2.6878089245876927e-19, 1.3088470217399499e-20),
            (250, 160547.22301424135, 2.6249102674837506e-19, 1.3612142272588517e-20),
        ];
        foreach (var s in sat)
        {
            Near(s.P, HalogenAir.Cl2Psat(s.T));
            Near(s.S330, HalogenAir.Cl2Sigma(330, s.T)); Near(s.S406, HalogenAir.Cl2Sigma(406.5, s.T));
        }
    }

    [Fact]
    public void HalogenAir_Rulings_LapseBelowDatum_FrostLineInfinite_ContinuousSaturation()
    {
        Assert.Equal(227, HalogenAir.TemperatureK(W1, -9), 9);                                 // the lapse continues below the datum
        Assert.Equal(double.PositiveInfinity, HalogenAir.FrostLineKm(W1 with { DatumK = 300 })); // the tropopause (240 K) stays above 172.17 K
        var below = HalogenAir.Cl2Psat(172.17 - 1e-9); var above = HalogenAir.Cl2Psat(172.17);
        Assert.True(Math.Abs(below - above) < 1e-6 * above);                                    // the solid branch starts from the liquid fit
    }

    // ── the tables ──
    static double[][] FileRows()
    {
        using var s = typeof(HalogenTables).Assembly.GetManifestResourceStream("Mograph.Controls.halogen-tables.txt")!;
        using var r = new StreamReader(s);
        var rows = new List<double[]>();
        while (r.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#') rows.Add(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray());
        return [.. rows];
    }

    static (float[] K, float[] W, float[] R)[] Sets(double teff) => [HalogenTables.RgbFlat(teff), HalogenTables.XyzFlat(teff), HalogenTables.XyzRayleigh(teff)];

    [Fact]
    public void HalogenTables_ReadTheRow()
    {
        var rows = FileRows();
        Assert.Equal(8, HalogenTables.Kn);
        Assert.All(rows, r => Assert.Equal(217, r.Length));
        var a = rows.Single(r => r[0] == 3100); var b = rows.Single(r => r[0] == 3200);
        var at = Sets(3100); var mid = Sets(3150); var kn3 = 3 * HalogenTables.Kn;
        for (var s = 0; s < 3; s++)
        {
            var parts = new[] { at[s].K, at[s].W, at[s].R }; var mids = new[] { mid[s].K, mid[s].W, mid[s].R };
            for (var p = 0; p < 3; p++)
            {
                Assert.Equal(kn3, parts[p].Length);
                for (var i = 0; i < kn3; i++)
                {
                    var col = 1 + (s * 3 + p) * kn3 + i;
                    Assert.Equal((float)a[col], parts[p][i]);
                    Assert.Equal((float)((a[col] + b[col]) / 2), mids[p][i], Math.Abs((float)a[col] + (float)b[col]) * 1e-6);
                }
            }
        }
    }

    [Fact]
    public void HalogenTables_ReaderValidatesTheFile()
    {
        var good = "# mograph-halogen-tables/1 K=1\n# columns: x\n" + string.Join(' ', Enumerable.Range(0, 28).Select(i => i == 0 ? "3000" : "1")) + "\n";
        Assert.Equal(1, HalogenTables.Parse(new StringReader(good)).K);
        var bad = Assert.Throws<InvalidDataException>(() => HalogenTables.Parse(new StringReader("# mograph-look-tables/1\n1 2 3\n")));
        Assert.Contains("mograph-halogen-tables/1", bad.Message);
        var short_ = Assert.Throws<InvalidDataException>(() => HalogenTables.Parse(new StringReader("# mograph-halogen-tables/1 K=1\n3000 1 2 3\n")));
        Assert.Contains("28", short_.Message);
    }

    // ── the planet's world block ──
    static (LayerStack Stack, PlanetLayer P, StarLayer S) Scene(double world, double radiusKm = 3390)
    {
        var stack = new LayerStack();
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star", Mass = .5 };
        star.Params().First(p => p.Id == "scale").Set(20);
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet", Mass = .001, Motion = MeshMotion.Free };
        planet.Params().First(p => p.Id == "scale").Set(4); planet.SetTranslate(new Vector3(300, 0, 0));
        stack.Add(star); stack.Add(planet);
        var s = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id }; var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        p.Params().First(q => q.Id == "world").Set(world); p.Params().First(q => q.Id == "radiusKm").Set(radiusKm);
        stack.Add(s); stack.Add(p);
        return (stack, p, s);
    }

    [Fact]
    public void HalogenPlanet_PacksItsWorld()
    {
        var (stack, p, s) = Scene(1);
        var d = new SceneCompiler().Compile(stack, Cam, 0, false);
        Assert.Equal(2, d.Worlds.Length);                                        // the world, then a zero end entry
        Assert.Equal(0, d.Looks.Single(l => l.Info.Y == BodyLook.Planet).Info.W);
        var w = d.Worlds[0];
        Assert.Equal(new Vector4(3390, 3.71f, .8f, 200), w.GetPhys(0));
        Assert.Equal(new Vector4(3, 20, .5f, 0), w.GetPhys(1) with { W = 0 });
        Assert.Equal(9.2766666f, w.GetPhys(1).W, 4);                             // the frost line
        Assert.Equal(p.ReliefKm, w.GetPhys(2).X, 4); Assert.Equal(9, w.GetPhys(2).Y, 4);
        Assert.Equal(.3f, w.GetPhys(2).Z, 5); Assert.Equal(12, w.GetPhys(2).W, 4);
        Assert.Equal((float)p.Seed, w.GetPhys(3).X); Assert.Equal(8, w.GetPhys(3).Y);
        var hw = HalogenPack.WorldOf(p);
        Assert.Equal((float)HalogenAir.AirScaleHeightKm(hw, 200), w.GetPhys(3).Z, 4);
        Assert.Equal((float)(HalogenAir.Cl2Density(hw, 0) * 3390e5 / 1e20), w.GetPhys(3).W, w.GetPhys(3).W * 1e-5);
        Assert.Equal((float)HalogenAir.Cl2Rayleigh550, w.GetPhys(4).X, w.GetPhys(4).X * 1e-5);
        Assert.Equal((float)HalogenAir.O2RayleighBeta(hw), w.GetPhys(4).Y, w.GetPhys(4).Y * 1e-5);
        // the erosion filter's switch (Ruling BO): on by default, and the layer's own parameter turns it off in the world
        // the twin reads and in the block the shader reads alike
        Assert.Equal(1, hw.Erosion); Assert.Equal(1, w.GetPhys(4).Z);
        p.Params().First(q => q.Id == "erosion").Set(0);
        Assert.Equal(0, HalogenPack.WorldOf(p).Erosion);
        Assert.Equal(0, new SceneCompiler().Compile(stack, Cam, 0, false).Worlds[0].GetPhys(4).Z);
        p.Params().First(q => q.Id == "erosion").Set(1);
        // the tables at the star's Teff, rgb-flat, xyz-flat, xyz-rayleigh, each k, w, r
        var want = Sets(s.Temperature).SelectMany(t => t.K.Concat(t.W).Concat(t.R)).ToArray();
        Assert.Equal(216, want.Length);
        for (var i = 0; i < want.Length; i++) Assert.Equal(want[i], w.GetKt(i / 4)[i % 4]);
        // unanchored until the geometry fills it in: anchor.w is NaN, camRel and the octaves zero
        Assert.True(float.IsNaN(w.Anchor.W)); Assert.Equal(Vector3.Zero, new Vector3(w.Anchor.X, w.Anchor.Y, w.Anchor.Z));
        Assert.Equal(Vector4.Zero, w.CamRel);
        Assert.All(Enumerable.Range(0, 24 * 8), i => Assert.Equal(0, w.GetOct(i)));
        // the air is the world's, not the layer's density and scale height
        var pl = d.Looks.Single(l => l.Info.Y == BodyLook.Planet);
        Assert.Equal(1 + 100 / 3390f, pl.A.Z, 5);
        Assert.Equal((float)(HalogenAir.AirScaleHeightKm(hw, 200) / 3390), pl.B.W, 6);
        // an earth-like planet has no world
        var (stack0, _, _) = Scene(0);
        var d0 = new SceneCompiler().Compile(stack0, Cam, 0, false);
        Assert.Equal(-1, d0.Looks.Single(l => l.Info.Y == BodyLook.Planet).Info.W);
        Assert.Single(d0.Worlds);
        Assert.Equal(8f / 3390f, d0.Looks.Single(l => l.Info.Y == BodyLook.Planet).B.W, 6);   // its own 8 km scale height
    }

    static byte[] Bytes<T>(T[] a) where T : unmanaged => MemoryMarshal.AsBytes<T>(a).ToArray();

    [Fact]
    public void OldScene_HasNoWorlds_AndBakesRoundTrip()
    {
        var empty = new SceneCompiler().Compile(new LayerStack(), Cam, 0, false);
        Assert.Equal(new byte[Marshal.SizeOf<GpuWorld>()], Bytes(empty.Worlds));
        Assert.Single(empty.Worlds); Assert.Equal([0f], empty.Lakes); Assert.Equal(0, empty.LakesVersion);

        var (stack, _, _) = Scene(1);
        var scene = new HeadlessScene { Camera = Cam, Time = 0, ShowGuides = false };
        foreach (var l in stack.Items.ToList()) scene.Layers.Add(l);
        var dir = Path.Combine(Path.GetTempPath(), $"mograph-bake-{Guid.NewGuid():N}");
        try
        {
            var w = new SceneBakeWriter(dir);
            w.Add(0, 0, scene, 64, 36); w.Finish(24, 64, 36, "camera.json");
            var d = new SceneCompiler().Compile(scene.Layers, Cam, 0, true, FrameRenderer.GravityFor(scene, false));
            var frame = SceneBakeFile.Read(Path.Combine(dir, "frame_00000.bin"));
            Assert.Equal(Bytes(d.Worlds), frame["worlds"].Bytes);
            Assert.Equal(Marshal.SizeOf<GpuWorld>(), frame["worlds"].ElementSize);
            var lakesFile = Directory.GetFiles(dir, "lakes_*.bin").Single();
            Assert.Equal(Bytes(d.Lakes), SceneBakeFile.Read(lakesFile)["lakes"].Bytes);
            Assert.Contains("\"lakes\"", File.ReadAllText(Path.Combine(dir, "scene.json")));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Params_RoundTrip()
    {
        var p = new PlanetLayer();
        (string Id, double Min, double Max, double Default)[] spec =
        [
            ("world", 0, 1, 0), ("gravity", .5, 30, 3.71), ("o2Bar", 0, 10, .8), ("datumK", 100, 320, 200), ("lapse", 0, 10, 3),
            ("tropopauseKm", 1, 60, 20), ("humidity", 0, 1, .5), ("riftKm", 0, 15, 9), ("stormCover", 0, 1, .3), ("stormTopKm", 1, 30, 12),
            ("erosion", 0, 1, 1),
        ];
        foreach (var (id, min, max, def) in spec)
        {
            var q = p.Params().Single(x => x.Id == id);
            Assert.Equal(min, q.Min); Assert.Equal(max, q.Max); Assert.Equal(def, q.Get(), 9);
            var v = min + .37 * (max - min); q.Set(v); Assert.Equal(v, q.Get(), 6);
            q.Set(max * 2 + 1); Assert.Equal(max, q.Get(), 9);
        }
        Assert.Equal("0", p.Params().Single(x => x.Id == "world").Format);
        Assert.Equal("0", p.Params().Single(x => x.Id == "erosion").Format);
    }

    [Fact]
    public void WorldStruct_MatchesTheKernel_Byte_ForByte()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var res = typeof(MetalKerrRenderer).Assembly.GetManifestResourceStream("Mograph.Controls.Kerr.metal")!;
        var src = new StreamReader(res).ReadToEnd();
        var m = Regex.Match(src, @"struct Octave \{[^}]*\};[^{]*struct World \{[^}]*\};");
        Assert.True(m.Success, "Octave and World are not in Kerr.metal");
        var kernel = m.Value + """

            kernel void sizes(constant int& n [[buffer(0)]], device uint* out [[buffer(1)]], uint i [[thread_position_in_grid]]) {
                out[0] = sizeof(World); out[1] = sizeof(Octave);
                out[2] = __builtin_offsetof(World, kt); out[3] = __builtin_offsetof(World, anchor); out[4] = __builtin_offsetof(World, camRel);
                out[5] = __builtin_offsetof(World, lake); out[6] = __builtin_offsetof(World, oct);
            }
            """;
        using var mc = MetalCompute.FromSource("#include <metal_stdlib>\nusing namespace metal;\n" + kernel);
        var buf = mc.Buffer(64); var b = mc.Begin(); b.Run("sizes", 1, 0, buf); b.Commit();
        unsafe
        {
            var o = MetalCompute.Ptr<uint>(buf);
            Assert.Equal((uint)Marshal.SizeOf<GpuWorld>(), o[0]);
            Assert.Equal((uint)Marshal.SizeOf<GpuOctave>(), o[1]);
            Assert.Equal((uint)Marshal.OffsetOf<GpuWorld>(nameof(GpuWorld.Kt)), o[2]);
            Assert.Equal((uint)Marshal.OffsetOf<GpuWorld>(nameof(GpuWorld.Anchor)), o[3]);
            Assert.Equal((uint)Marshal.OffsetOf<GpuWorld>(nameof(GpuWorld.CamRel)), o[4]);
            Assert.Equal((uint)Marshal.OffsetOf<GpuWorld>(nameof(GpuWorld.Lake)), o[5]);
            Assert.Equal((uint)Marshal.OffsetOf<GpuWorld>(nameof(GpuWorld.Oct)), o[6]);
        }
    }
}

/// <summary>The kernel with Halogen.metal spliced in, and the new buffers bound, builds on this machine's GPU.</summary>
public class HalogenShaderTests
{
    [Fact]
    public void Kernel_WithHalogen_Compiles()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new MetalKerrRenderer();
        Assert.NotEqual(0, r.Device);
    }
}
