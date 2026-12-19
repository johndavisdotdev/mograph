using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Controls.Preview;

/// <summary>
/// Writes the layer scene, frame by frame, as the exact buffers the preview kernel (Kerr.metal) reads, so the offline
/// renderer (kerr-dngr, Metal and CUDA) shades meshes, lights and custom layers the same way. Layout of a bake folder:
/// <code>
///   scene.json            format "mograph-scene/1": per frame the files it uses and its time
///   geom_N.bin            nodes, tris, trin, tuv            (written when the geometry changes: new mesh, new pose)
///   tex_N.bin             textab, texels                    (when the mesh set changes)
///   env_N.bin             env, envS                         (when the environment light changes)
///   lakes_N.bin           lakes                             (when the halogen planets' lake maps change)
///   frame_FFFFF.bin       scene, inst, mats, lights, cparams, chdr, uniforms, worlds
///   custom_N.metal        the generated custom-layer code spliced at // @@CUSTOM_LAYERS@@ (when it changes)
/// </code>
/// Each .bin is "MGSB", uint32 version 1, uint32 section count, then per section: 16-byte ASCII name, uint32 element
/// size, uint32 element count, uint64 byte length, bytes. Structs are those in SceneCompiler.cs / Kerr.metal.
/// </summary>
public sealed class SceneBakeWriter
{
    readonly string _dir;
    readonly SceneCompiler _compiler = new();
    int _geom = -1, _tex = -1, _env = -1, _lakes = -1;
    string _customKey = ""; int _customN = -1;
    string _geomFile = "", _texFile = "", _envFile = "", _lakesFile = "", _customFile = "";
    readonly JsonArray _frames = [];

    public SceneBakeWriter(string dir) { _dir = dir; Directory.CreateDirectory(dir); }

    public int Frames => _frames.Count;

    /// <summary>Compile and write one frame of the stack as it is now (call after the animation was applied for that time).</summary>
    public void Add(int frame, double time, IRenderScene preview, int width, int height)
    {
        var d = _compiler.Compile(preview.Layers, preview.Camera, time, highQuality: true, FrameRenderer.GravityFor(preview, preview.RenderNumerical));
        if (d.GeometryVersion != _geom)
        {
            _geom = d.GeometryVersion; _geomFile = $"geom_{_geom}.bin";
            Write(_geomFile, ("nodes", d.Nodes), ("tris", d.Tris), ("trin", d.TriNormals), ("tuv", d.TriUVs));
        }
        if (d.TextureVersion != _tex)
        {
            _tex = d.TextureVersion; _texFile = $"tex_{_tex}.bin";
            Write(_texFile, ("textab", d.Textures), ("texels", d.Texels));
        }
        if (d.EnvVersion != _env)
        {
            _env = d.EnvVersion; _envFile = $"env_{_env}.bin";
            Write(_envFile, ("env", d.Env), ("envS", d.EnvSmall));
        }
        if (d.LakesVersion != _lakes || _lakesFile.Length == 0)
        {
            _lakes = d.LakesVersion; _lakesFile = $"lakes_{_lakes}.bin";
            Write(_lakesFile, ("lakes", d.Lakes.Length > 0 ? d.Lakes : [0f]));
        }
        if (d.CustomKey != _customKey)
        {
            _customKey = d.CustomKey; _customN++; _customFile = $"custom_{_customN}.metal";
            File.WriteAllText(Path.Combine(_dir, _customFile), d.CustomSource);
        }
        var u = new[] { FrameRenderer.Uniforms(preview, width, height, 800, d, guides: false) };
        var file = $"frame_{frame:00000}.bin";
        Write(file, ("scene", new[] { d.U }), ("inst", d.Instances.Length > 0 ? d.Instances : [default]), ("mats", d.Materials.Length > 0 ? d.Materials : [default]),
            ("lights", d.Lights.Length > 0 ? d.Lights : [default]), ("cparams", d.CustomParams.Length > 0 ? d.CustomParams : new byte[16]),
            ("chdr", d.CustomHeaders.Length > 0 ? d.CustomHeaders : [default]), ("uniforms", u),
            ("worlds", d.Worlds.Length > 0 ? d.Worlds : [default]));
        _frames.Add(new JsonObject
        {
            ["frame"] = frame, ["time"] = time, ["file"] = file, ["geometry"] = _geomFile, ["textures"] = _texFile, ["environment"] = _envFile, ["lakes"] = _lakesFile,
            ["custom"] = _customFile, ["instances"] = d.U.NInst, ["lights"] = d.U.NLights,
            ["layers"] = new JsonArray([.. preview.Layers.Items.Where(l => l.Visible).Select(l => (JsonNode)l.Name)]),
        });
    }

    /// <summary>Write scene.json. <paramref name="camera"/> is the kerr-camera/2 export the frames go with.</summary>
    public void Finish(int fps, int width, int height, string cameraFile)
    {
        var root = new JsonObject
        {
            ["format"] = "mograph-scene/1", ["fps"] = fps, ["width"] = width, ["height"] = height, ["camera"] = cameraFile,
            ["structs"] = new JsonObject
            {
                ["node"] = Marshal.SizeOf<GpuNode>(), ["tri"] = Marshal.SizeOf<GpuTri>(), ["trin"] = Marshal.SizeOf<GpuTriN>(), ["tuv"] = Marshal.SizeOf<GpuTriUV>(),
                ["inst"] = Marshal.SizeOf<GpuInst>(), ["mat"] = Marshal.SizeOf<GpuMat>(), ["light"] = Marshal.SizeOf<GpuLight>(), ["scene"] = Marshal.SizeOf<SceneUniforms>(),
                ["tex"] = Marshal.SizeOf<GpuTex>(), ["chdr"] = Marshal.SizeOf<GpuCustomHdr>(), ["uniforms"] = Marshal.SizeOf<KerrUniforms>(), ["world"] = Marshal.SizeOf<GpuWorld>(),
            },
            ["frames"] = _frames,
        };
        File.WriteAllText(Path.Combine(_dir, "scene.json"), root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    void Write(string name, params (string Name, Array Data)[] sections)
    {
        using var fs = File.Create(Path.Combine(_dir, name));
        using var w = new BinaryWriter(fs);
        w.Write(Encoding.ASCII.GetBytes("MGSB")); w.Write(1u); w.Write((uint)sections.Length);
        foreach (var (sn, data) in sections)
        {
            var nameBytes = new byte[16]; Encoding.ASCII.GetBytes(sn).CopyTo(nameBytes, 0); w.Write(nameBytes);
            var elem = data.Length == 0 ? 0 : Marshal.SizeOf(data.GetType().GetElementType()!);
            var bytes = AsBytes(data);
            w.Write((uint)elem); w.Write((uint)data.Length); w.Write((ulong)bytes.Length); w.Write(bytes);
        }
    }

    static byte[] AsBytes(Array a)
    {
        var size = a.Length == 0 ? 0 : Marshal.SizeOf(a.GetType().GetElementType()!) * a.Length;
        var bytes = new byte[size];
        var h = GCHandle.Alloc(a, GCHandleType.Pinned);
        try { Marshal.Copy(h.AddrOfPinnedObject(), bytes, 0, size); } finally { h.Free(); }
        return bytes;
    }
}

/// <summary>Reads one .bin of a bake (see <see cref="SceneBakeWriter"/>): the sections by name. A file from a bake made before
/// a section existed simply lacks it (use <c>TryGetValue</c>: no worlds means no halogen planets).</summary>
public static class SceneBakeFile
{
    public static Dictionary<string, (int ElementSize, int Count, byte[] Bytes)> Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "MGSB") throw new InvalidDataException($"{path} is not a bake file");
        var version = r.ReadUInt32(); if (version != 1) throw new InvalidDataException($"{path}: bake file version {version}, expected 1");
        var n = r.ReadUInt32(); var sections = new Dictionary<string, (int, int, byte[])>();
        for (var i = 0; i < n; i++)
        {
            var name = Encoding.ASCII.GetString(r.ReadBytes(16)).TrimEnd('\0');
            var elem = (int)r.ReadUInt32(); var count = (int)r.ReadUInt32(); var len = (long)r.ReadUInt64();
            sections[name] = (elem, count, r.ReadBytes((int)len));
        }
        return sections;
    }
}
