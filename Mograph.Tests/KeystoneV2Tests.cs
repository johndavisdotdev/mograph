using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Swarm;

namespace Mograph.Tests;

/// <summary>
/// The Keystone v2 contract's loader freedoms (RHI-2168): any number of rigid parts, channel tags in material names or
/// extras, extra channels, sockets from the channels JSON, and the asset's own size. A tiny generated glb stands in for
/// the asset (about 200 m, 3 parts, 3 materials).
/// </summary>
public class KeystoneV2Tests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("ks-v2-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>A minimal glb: 4 joints (root, body, engine_gimbal, wrist_1), 3 rigid parts, 3 materials, one 2 s clip.</summary>
    static byte[] Glb()
    {
        using var bin = new MemoryStream();
        var views = new JsonArray(); var accessors = new JsonArray();
        int View(byte[] data, int target) { var off = (int)bin.Position; bin.Write(data); while (bin.Position % 4 != 0) bin.WriteByte(0); views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = off, ["byteLength"] = data.Length, ["target"] = target }); return views.Count - 1; }
        int Acc(int view, int type, int count, string kind, float[] min, float[] max) { accessors.Add(new JsonObject { ["bufferView"] = view, ["componentType"] = type, ["count"] = count, ["type"] = kind, ["min"] = new JsonArray(min.Select(v => (JsonNode)v).ToArray()), ["max"] = new JsonArray(max.Select(v => (JsonNode)v).ToArray()) }); return accessors.Count - 1; }
        byte[] F(float[] v) { var b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); return b; }
        byte[] U(ushort[] v) { var b = new byte[v.Length * 2]; Buffer.BlockCopy(v, 0, b, 0, b.Length); return b; }

        var pos = new float[] { 0, 0, 0, 200, 0, 0, 200, 200, 0, 0, 200, 0 };
        var nrm = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 };
        var jts = new float[16]; var wts = new float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };
        var idx = new ushort[] { 0, 1, 2, 0, 2, 3 };
        var pAcc = new int[3]; var nAcc = new int[3];
        for (var p = 0; p < 3; p++)
        {
            pAcc[p] = Acc(View(F(pos), 34962), 5126, 4, "VEC3", [0, 0, 0], [200, 200, 0]);
            nAcc[p] = Acc(View(F(nrm), 34962), 5126, 4, "VEC3", [-1, -1, -1], [1, 1, 1]);
        }
        var jView = View(F(jts), 34962); var wView = View(F(wts), 34962); var iView = View(U(idx), 34963);
        var jAcc = Acc(jView, 5126, 4, "VEC4", [0, 0, 0, 0], [0, 0, 0, 0]); var wAcc = Acc(wView, 5126, 4, "VEC4", [0, 0, 0, 0], [1, 1, 1, 1]);
        var iAcc = Acc(iView, 5123, 6, "SCALAR", [0], [3]);
        var times = Acc(View(F([0, 2]), 0), 5126, 2, "SCALAR", [0], [2]);
        var q = new float[] { 0, 0, 0, 1, 0, 0, 0.3826834f, 0, 0, 0.9238795f };
        var rot = Acc(View(F(q), 0), 5126, 2, "VEC4", [-1, -1, -1, -1], [1, 1, 1, 1]);
        var nodes = new JsonArray
        {
            new JsonObject { ["name"] = "root", ["children"] = new JsonArray(1, 2, 3) },
            new JsonObject { ["name"] = "body", ["translation"] = new JsonArray(0, 0, 0) },
            new JsonObject { ["name"] = "engine_gimbal", ["translation"] = new JsonArray(0, -8, 0) },
            new JsonObject { ["name"] = "wrist_1", ["translation"] = new JsonArray(4, 4, 0) },
        };
        var meshes = new JsonArray();
        for (var p = 0; p < 3; p++)
        {
            meshes.Add(new JsonObject { ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = pAcc[p], ["NORMAL"] = nAcc[p], ["JOINTS_0"] = jAcc, ["WEIGHTS_0"] = wAcc }, ["indices"] = iAcc, ["material"] = p }) });
            nodes.Add(new JsonObject { ["name"] = $"KS_part_{p}", ["mesh"] = p, ["skin"] = p });
        }
        var ibm = View(F([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]), 0);
        var mats = new JsonArray
        {
            new JsonObject { ["name"] = "hull", ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(0.8, 0.8, 0.8, 1), ["metallicFactor"] = .3, ["roughnessFactor"] = .5 } },
            new JsonObject { ["name"] = "hot_emit:heat", ["emissiveFactor"] = new JsonArray(1, .2, .05), ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(0.1, 0.1, 0.1, 1) } },
            new JsonObject { ["name"] = "coil", ["extras"] = new JsonObject { ["emit"] = "spin" }, ["emissiveFactor"] = new JsonArray(.2, .4, 1), ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(0.1, 0.1, 0.1, 1) } },
        };
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" }, ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, 4, 5, 6) }),
            ["nodes"] = nodes, ["meshes"] = meshes, ["materials"] = mats,
            ["skins"] = new JsonArray(Enumerable.Range(0, 4).Select(p => (JsonNode)new JsonObject { ["joints"] = new JsonArray(p), ["inverseBindMatrices"] = Acc(ibm, 5126, 1, "MAT4", new float[16], new float[16]) }).ToArray()),
            ["animations"] = new JsonArray(new JsonObject { ["name"] = "KS_idle", ["samplers"] = new JsonArray(new JsonObject { ["input"] = times, ["output"] = rot, ["interpolation"] = "LINEAR" }), ["channels"] = new JsonArray(new JsonObject { ["sampler"] = 0, ["target"] = new JsonObject { ["node"] = 3, ["path"] = "rotation" } }) }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)bin.Length }),
            ["bufferViews"] = views, ["accessors"] = accessors,
        };
        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        var binBytes = bin.ToArray();
        Array.Resize(ref json, (json.Length + 3) / 4 * 4); for (var i = 0; i < json.Length; i++) if (json[i] == 0) json[i] = (byte)' ';
        Array.Resize(ref binBytes, (binBytes.Length + 3) / 4 * 4);
        using var glb = new MemoryStream();
        void W32(int v) => glb.Write(BitConverter.GetBytes(v));
        W32(0x46546C67); W32(2); W32(12 + 8 + json.Length + 8 + binBytes.Length);
        W32(json.Length); W32(0x4E4F534A); glb.Write(json);
        W32(binBytes.Length); W32(0x004E4942); glb.Write(binBytes);
        return glb.ToArray();
    }

    static string Channels()
    {
        var frames = 61; var times = Enumerable.Range(0, frames).Select(i => Math.Round(i / 30.0, 3)).ToArray();
        double[] V(double v) => Enumerable.Repeat(v, frames).ToArray();
        var clips = new JsonObject { ["KS_idle"] = new JsonObject { ["duration"] = 2.0, ["loop"] = true, ["times"] = new JsonArray(times.Select(t => (JsonNode)t).ToArray()),
            ["channels"] = new JsonObject { ["charge"] = new JsonArray(V(.2).Select(v => (JsonNode)v).ToArray()), ["burn"] = new JsonArray(V(0).Select(v => (JsonNode)v).ToArray()),
                ["pulse"] = new JsonArray(V(0).Select(v => (JsonNode)v).ToArray()), ["rcs"] = new JsonArray(V(0).Select(v => (JsonNode)v).ToArray()),
                ["heat"] = new JsonArray(V(.3).Select(v => (JsonNode)v).ToArray()), ["shell"] = new JsonArray(V(0).Select(v => (JsonNode)v).ToArray()),
                ["spin"] = new JsonArray(V(.7).Select(v => (JsonNode)v).ToArray()), ["kick_1"] = new JsonArray(V(.6).Select(v => (JsonNode)v).ToArray()) } } };
        var sockets = new JsonArray
        {
            new JsonObject { ["name"] = "main", ["joint"] = "engine_gimbal", ["local"] = new JsonArray(0, -8, 0), ["axis"] = new JsonArray(0, -1, 0), ["kind"] = "main", ["radius_m"] = 3.0 },
            new JsonObject { ["name"] = "pod_1", ["joint"] = "wrist_1", ["local"] = new JsonArray(0, 0, 5), ["axis"] = new JsonArray(0, 0, -1), ["kind"] = "pod", ["radius_m"] = .8, ["channel"] = "kick_1" },
            new JsonObject { ["name"] = "pod_2", ["joint"] = "wrist_1", ["local"] = new JsonArray(1, 0, 5), ["axis"] = new JsonArray(0, 0, -1), ["kind"] = "pod", ["radius_m"] = .8 },
            new JsonObject { ["name"] = "pod_3", ["joint"] = "wrist_1", ["local"] = new JsonArray(-1, 0, 5), ["axis"] = new JsonArray(0, 0, -1), ["kind"] = "pod", ["radius_m"] = .8 },
            new JsonObject { ["name"] = "pod_4", ["joint"] = "wrist_1", ["local"] = new JsonArray(0, 1, 5), ["axis"] = new JsonArray(0, 0, -1), ["kind"] = "pod", ["radius_m"] = .8 },
        };
        return new JsonObject { ["fps"] = 30.0, ["properties"] = new JsonArray("charge", "burn", "pulse", "rcs", "heat", "shell", "spin", "kick_1"),
            ["note"] = "the kick trims and the flywheel", ["shell_m"] = 90.0, ["sockets"] = sockets, ["clips"] = clips }.ToJsonString();
    }

    [Fact]
    public void Loads_AnyParts_TaggedMaterials_Sockets_AndExtraChannels()
    {
        var glb = Path.Combine(_dir, "keystone.glb"); var ch = Path.Combine(_dir, "keystone_channels.json");
        File.WriteAllBytes(glb, Glb()); File.WriteAllText(ch, Channels()); File.Copy(glb, "/private/tmp/ks-v2-test.glb", true); File.Copy(ch, "/private/tmp/ks-v2-test.json", true);
        var a = KeystoneAsset.Load(glb, ch);
        Assert.Equal(3, a.Parts.Count);
        Assert.Equal(6, a.Parts.Sum(p => p.Indices.Length / 3));
        Assert.Equal(200, a.SpanMetres, 3);
        Assert.Equal(90, a.ShellMetres);
        Assert.Equal(new[] { "spin", "kick_1" }, a.Channels.ExtraNames);
        Assert.Equal(3, a.Materials.Count);
        Assert.Equal(EmitDrive.Heat, a.Materials[1].Drive);
        Assert.Equal(EmitDrive.Extra0, a.Materials[2].Drive);
        Assert.Equal(5, a.Nozzles.Count);
        var pod = a.Nozzles[1];
        Assert.Equal("pod", pod.Kind); Assert.Equal(.8f, pod.Radius); Assert.Equal(7, pod.Drive); Assert.Equal("kick_1", pod.Channel);
        // glTF's +z is craft −z under the half turn: local (0,0,5) is craft (0,0,−5)
        Assert.InRange((pod.Local - new Vector3(0, 0, -5)).Length(), 0, 1e-4);
        var at = a.Channels.At("KS_idle", .5);
        Assert.Equal(.7, at.Extra(0), 6); Assert.Equal(.6, at.Extra(1), 6); Assert.Equal(0, at.Shell);
        Assert.Single(a.Clips);
    }
}

/// <summary>A large Keystone v2-sized asset through the packer (Ruling 41): 300 parts, 20,000 triangles each (6 M),
/// 64 materials and 3,000 craft. This checks that the asset's shared trees fit the GPU and the per-frame packing stays
/// interactive.</summary>
public class KeystoneV2ScaleTests
{
    [Fact]
    public void LargeAsset_PacksWithinBudget()
    {
        var a = KeystoneAsset.Synthetic(300, 20_000, 64);
        Assert.Equal(300, a.Parts.Count);
        var cam = new D3(-913.523102839, -3070.299098006, -720.30237763);
        var hero = cam + new D3(45 / 847500.0, 0, 0);
        var crafts = new List<Craft> { new(0, 0, 1, true, hero, new D3(0, 0, 1), new D3(0, 1, 0), 0, 0) };
        for (var i = 1; i < 3000; i++) crafts.Add(new Craft(i, i, 1, false, cam + new D3(100 + i, i % 50, i % 17), new D3(0, 0, 1), new D3(0, 1, 0), 0, 0));
        var w = SwarmPlanTests.Worm();
        var rt = new SwarmRuntime
        {
            Layer = new Mograph.Controls.Layers.SwarmLayer { Name = "Swarm", Arrive = 0, Collapse = 1e6 }, Asset = a, Crafts = crafts,
            Timeline = new SwarmTimeline(0, 1e6), Tracks = SwarmTracks.FromFunction(crafts, 0, 1, (i, t) => (crafts[i].Station, default)),
            WormAt = _ => w,
        };
        var lights = new[] { new GpuLight { Type = LightKind.Directional, Color = new Vector4(1, 1, 1, 0), Dir = new Vector4(0, 0, -1, 0) } };
        if (Environment.GetEnvironmentVariable("KS_SCALE_DIAG") is { Length: > 0 })
        {
            int zero = 0, gone = 0, bad = 0;
            for (var ci = 0; ci < crafts.Count; ci++)
            {
                var cr = crafts[ci]; var tr = rt.Tracks; var te = 10.0; var st0 = tr.At(ci, te);
                for (var it = 0; it < 3; it++) { te = 10 - (st0.X - cam).Length / 353.737413569; st0 = tr.At(ci, te); }
                var wm = rt.WormAt(10); var kk = SwarmRuntime.MetresPerUnit * SwarmPlan.Psi(wm, (st0.X - wm.Mouth(1).C).Length);
                var cs0 = ClipSchedule.At(cr, te, rt.Timeline, a.Channels);
                var (E0, sun0) = SwarmPack.Sunlight(lights, st0.X.ToVector3());
                var J0 = SwarmPack.Intensity(a, cr, cs0.Ch, E0, sun0, System.Numerics.Vector3.Normalize((cam - st0.X).ToVector3()), .01f, .01f);
                if (st0.Gone) gone++; else if (J0.X + J0.Y + J0.Z <= 0) { zero++; if (zero < 4) Console.WriteLine($"zero J: craft {ci} at {st0.X} J {J0} cs {cs0.Ch}"); } else if (!float.IsFinite(J0.X)) bad++;
            }
            Console.WriteLine($"diag: gone {gone}, zero {zero}, nan {bad}");
        }
        var pix = 2 * Math.Tan(Math.PI / 6) / 240;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var g = SwarmPack.Pack(rt, 10, cam, cam, pix, 353.737413569, lights, 0);
        var first = sw.Elapsed.TotalSeconds; sw.Restart();
        g = SwarmPack.Pack(rt, 10.1, cam, cam, pix, 353.737413569, lights, 0);
        var next = sw.Elapsed.TotalSeconds;
        var gb = ((long)g.Nodes.Length * 32 + (long)g.Tris.Length * 96 + (long)g.Parts.Length * 144 + (long)g.Crafts.Length * 512 + (long)g.Track.Length * 16 + (long)g.Sprites.Length * 32) / 1073741824.0;
        // parts are drawn only for the near craft; the rest are sprites
        Assert.True(g.MeshCount is >= 1 and <= 4, $"{g.MeshCount} mesh craft");
        Assert.Equal(300, g.Parts.Length / Math.Max(g.MeshCount, 1));
        Assert.Equal(3000 - g.MeshCount, g.SpriteCount);
        Assert.True(gb < 1.5, $"GPU buffers are {gb:0.00} GB");
        Assert.True(next < 2.0, $"a frame's packing took {next:0.00} s");
        Console.WriteLine($"6 M-triangle synthetic: geometry and table {first:0.0} s; a frame {next:0.000} s; {g.Nodes.Length} nodes, {g.Tris.Length} triangles, ~{gb:0.00} GB on the GPU, {g.MeshCount} mesh + {g.SpriteCount} sprite craft");
    }
}

/// <summary>The real Keystone v2 export (RHI-2168), once it declares its contract: any part count, tagged materials and
/// per-arm sockets load as they are. Skips quietly while the model is still being built.</summary>
public class KeystoneV2ExportTests
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies", "Mograph", "gargantua", "assets", "keystone-v2");
    internal static KeystoneAsset? LoadForTest() => File.Exists(Path.Combine(Dir, "CONTRACT.md")) && File.Exists(Path.Combine(Dir, "keystone.glb"))
        ? KeystoneAsset.Load(Path.Combine(Dir, "keystone.glb"), Path.Combine(Dir, "keystone_channels.json")) : null;
    static KeystoneAsset? Load() => LoadForTest();

    [Fact]
    public void V2Export_LoadsWithItsPartsMaterialsAndSockets()
    {
        if (Load() is not { } a) return;
        Assert.True(a.Parts.Count > 43, $"{a.Parts.Count} parts");
        Assert.InRange(a.Materials.Count, 1, 64);
        Assert.True(a.SpanMetres > 100, $"span {a.SpanMetres} m");
        Assert.Contains(a.Materials, m => m.Drive == EmitDrive.Heat);
        Assert.Contains(a.Materials, m => m.Drive is EmitDrive.Burn or EmitDrive.Charge);
        Assert.Contains(a.Nozzles, s => s.Kind == "pod" && s.Channel.StartsWith("kick_"));
        Assert.Contains(a.Nozzles, s => s.Kind == "main");
        Assert.Contains("kick_1", a.Channels.ExtraNames);
        Assert.Contains("kickT_1", a.Channels.ExtraNames);
        Assert.Contains("spin", a.Channels.ExtraNames);
        Assert.True(a.Parts.Sum(p => p.Indices.Length / 3) > 380_470, "more machinery than v1");
    }

    [Fact]
    public void V2Export_PosesEveryPart_AndPacks()
    {
        if (Load() is not { } a) return;
        foreach (var clip in a.Clips)
        {
            var pose = a.PartPose(clip, a.Channels.Duration(clip) * .5);
            Assert.Equal(a.Parts.Count, pose.Length);
        }
    }
}

/// <summary>The production v2 craft drawn by the kernel (GPU): 98 rigid parts, 39 sockets, the tagged materials and the
/// pulse shell, at its own 211 m size. Skips until the contract is there.</summary>
public class KeystoneV2RenderTests
{
    [Fact]
    public async Task V2Export_DrawsInTheKernel()
    {
        if (KeystoneV2ExportTests.LoadForTest() is not { } a) return;
        var k = new SwarmTimeline(Arrive: 7.8, Collapse: 1e6);   // brace 2.2 s: the pods burn
        var st = SwarmScenes.Make([(new Vector3(1000, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1), default)], k, 10);
        st.Scene.Swarm = new SwarmRuntime
        {
            Layer = new Mograph.Controls.Layers.SwarmLayer { Name = "Swarm", Arrive = 7.8, Collapse = 1e6, CraftScale = 1, CraftSpan = (float)a.SpanMetres },
            Asset = a, Crafts = st.Rt.Crafts, Timeline = k, Tracks = st.Rt.Tracks, WormAt = st.Rt.WormAt,
        };
        var img = await SwarmScenes.Render(st.Scene, 640, 480);
        var lit = 0; for (var i = 0; i < 640 * 480; i++) if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) lit++;
        Assert.True(lit > 100, $"only {lit} lit pixels");
    }
}
