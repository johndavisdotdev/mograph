using System.Numerics;

namespace Mograph.Controls.Layers;

// An imported mesh, independent of the file format it came from. Matrices use System.Numerics' row-vector convention
// (v' = v · M, translation in the fourth row), the same as USD and as a glTF column-major array read row by row.

/// <summary>A part of the mesh with one material: a glTF primitive, an OBJ material group, a USD mesh or GeomSubset.</summary>
public sealed class SubMesh
{
    public string Name { get; set; } = "";
    public string Material { get; set; } = "";
    /// <summary>Where it came from inside the file: a node, prim path or nested file.</summary>
    public string Source { get; set; } = "";
    public Vector3 BaseColor { get; set; } = new(.8f, .8f, .8f);
    public float Opacity { get; set; } = 1;
    public Vector3 Emission { get; set; }
    public float Roughness { get; set; } = .5f;
    public float Metallic { get; set; }
    public int TriangleCount { get; set; }

    // Texture maps (index into MeshAsset.Textures and the channel read; Channel 4 = rgb). A map multiplies its factor
    // above; readers that treat a map as replacing the constant set the factor to 1.
    public TexSlot BaseColorMap { get; set; } = TexSlot.None;
    public TexSlot OpacityMap { get; set; } = TexSlot.None;
    public TexSlot RoughnessMap { get; set; } = TexSlot.None;
    public TexSlot MetallicMap { get; set; } = TexSlot.None;
    public TexSlot EmissionMap { get; set; } = TexSlot.None;
    /// <summary>The glTF material's extras, as flat text (tags such as emit:charge; the Keystone v2 contract).</summary>
    public Dictionary<string, string> Extras { get; } = [];

    /// <summary>Alpha-test threshold (glTF MASK, USD opacityThreshold); negative for blended opacity.</summary>
    public float AlphaCutoff { get; set; } = -1;

    public IEnumerable<(string Slot, TexSlot Map)> Maps()
    {
        if (BaseColorMap.IsSet) yield return ("color", BaseColorMap);
        if (OpacityMap.IsSet) yield return ("opacity", OpacityMap);
        if (RoughnessMap.IsSet) yield return ("roughness", RoughnessMap);
        if (MetallicMap.IsSet) yield return ("metalness", MetallicMap);
        if (EmissionMap.IsSet) yield return ("emission", EmissionMap);
    }
}

/// <summary>A texture reference: which image and which channel (0–3 = r, g, b, a; 4 = rgb; 5 = 1 − r).</summary>
public readonly record struct TexSlot(int Texture, int Channel)
{
    public const int Rgb = 4, InvertedRed = 5;
    public static readonly TexSlot None = new(-1, 0);
    public bool IsSet => Texture >= 0;
    /// <summary>Packed for the GPU: texture × 8 + channel, or −1.</summary>
    public int Packed => Texture < 0 ? -1 : Texture * 8 + Channel;
}

/// <summary>A decoded 8-bit RGBA image (straight alpha, rows top to bottom), as the file stored it (sRGB for colour).</summary>
public sealed class TextureImage
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public byte[] Rgba { get; set; } = [];
}

/// <summary>A skeleton joint. <see cref="Rest"/> is local to the parent joint; a root joint sits in <see cref="ParentBase"/>.</summary>
public sealed class Joint
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int Parent { get; set; } = -1;
    public Matrix4x4 Rest { get; set; } = Matrix4x4.Identity;
    public Matrix4x4 InverseBind { get; set; } = Matrix4x4.Identity;
    public Matrix4x4 ParentBase { get; set; } = Matrix4x4.Identity;
}

public sealed class MeshAsset
{
    public string Name { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Format { get; set; } = "";
    /// <summary>What the importer did: nested files read, conversions, things it skipped.</summary>
    public List<string> Notes { get; } = [];

    // vertices in the file's own space (skinned meshes: the bind space the inverse bind matrices expect)
    public Vector3[] Positions { get; set; } = [];
    public Vector3[] Normals { get; set; } = [];
    /// <summary>Texture coordinates per vertex, glTF convention (v down from the image's top row); empty when none.</summary>
    public Vector2[] Texcoords { get; set; } = [];
    public List<TextureImage> Textures { get; } = [];
    /// <summary>Keyframed animation clips read from the file (glTF animations), in file time.</summary>
    public List<AnimationClip> Clips { get; } = [];
    /// <summary>Four joint influences per vertex, or empty for a rigid mesh.</summary>
    public int[] JointIndices { get; set; } = [];
    public float[] JointWeights { get; set; } = [];
    public int[] Indices { get; set; } = [];
    /// <summary>The submesh of each triangle.</summary>
    public int[] TriangleSubmesh { get; set; } = [];
    public List<SubMesh> Submeshes { get; } = [];
    public List<Joint> Joints { get; } = [];

    /// <summary>File space to layer space: the up-axis change (to z up, the spin axis), recentring and a fit to 2 M across.</summary>
    public Matrix4x4 Root { get; set; } = Matrix4x4.Identity;

    public int TriangleCount => Indices.Length / 3;
    public bool IsSkinned => Joints.Count > 0 && JointIndices.Length == Positions.Length * 4;

    /// <summary>Joint world matrices for a pose (per-joint local offsets applied before the rest transform).</summary>
    public Matrix4x4[] Pose(Func<int, Matrix4x4>? offset = null)
    {
        var g = new Matrix4x4[Joints.Count];
        for (var i = 0; i < Joints.Count; i++)
        {
            var j = Joints[i];
            var local = (offset?.Invoke(i) ?? Matrix4x4.Identity) * j.Rest;
            g[i] = local * (j.Parent >= 0 ? g[j.Parent] : j.ParentBase);
        }
        return g;
    }

    /// <summary>Skin into file space: linear blend of joint world × inverse bind.</summary>
    public void Skin(Matrix4x4[] world, Vector3[] outPos, Vector3[] outNrm)
    {
        var m = new Matrix4x4[Joints.Count];
        for (var i = 0; i < m.Length; i++) m[i] = Joints[i].InverseBind * world[i];
        Parallel.For(0, (Positions.Length + 2047) / 2048, chunk =>
        {
            var end = Math.Min(Positions.Length, (chunk + 1) * 2048);
            for (var v = chunk * 2048; v < end; v++)
            {
                Vector3 p = default, n = default; float wsum = 0;
                for (var k = 0; k < 4; k++)
                {
                    var w = JointWeights[v * 4 + k]; if (w <= 0) continue;
                    var jm = m[JointIndices[v * 4 + k]];
                    p += Vector3.Transform(Positions[v], jm) * w; n += Vector3.TransformNormal(Normals[v], jm) * w; wsum += w;
                }
                if (wsum <= 0) { outPos[v] = Positions[v]; outNrm[v] = Normals[v]; continue; }
                outPos[v] = p / wsum; outNrm[v] = Vector3.Normalize(n);
            }
        });
    }

    /// <summary>Bounds of the rest pose in file space (skinned meshes posed at rest).</summary>
    public (Vector3 Min, Vector3 Max) RestBounds()
    {
        var pos = Positions;
        if (IsSkinned) { pos = new Vector3[Positions.Length]; Skin(Pose(), pos, new Vector3[Positions.Length]); }
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in pos) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return pos.Length == 0 ? (Vector3.Zero, Vector3.Zero) : (min, max);
    }

    /// <summary>Set <see cref="Root"/>: up axis to +z, the rest pose centred on the origin, and 2 M across its longest side.</summary>
    public void Normalize(bool yUp)
    {
        var up = yUp ? new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1) : Matrix4x4.Identity;
        var (min, max) = RestBounds();
        var size = max - min; var longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        var fit = longest > 0 ? 2 / longest : 1;
        Root = Matrix4x4.CreateTranslation(-(min + max) / 2) * up * Matrix4x4.CreateScale(fit);
        Notes.Add($"{(yUp ? "y-up converted to z-up, " : "")}scaled ×{fit:0.###} to 2 M across");
    }
}

/// <summary>Accumulates vertices and triangles per submesh, then packs a <see cref="MeshAsset"/>.</summary>
internal sealed class MeshBuilder
{
    readonly List<Vector3> _pos = [], _nrm = [];
    readonly List<Vector2> _uv = [];
    bool _hasUv;
    public List<TextureImage> Textures { get; } = [];
    readonly Dictionary<string, int> _texByKey = [];

    /// <summary>Add a texture once per key (its path or an id inside the file); null when it can't be decoded.</summary>
    public int Texture(string key, Func<TextureImage?> load, List<string> notes)
    {
        if (_texByKey.TryGetValue(key, out var i)) return i;
        TextureImage? img = null;
        try { img = load(); } catch (Exception e) { notes.Add($"texture {key}: {e.Message}"); }
        if (img is null) { _texByKey[key] = -1; return -1; }
        Textures.Add(img); return _texByKey[key] = Textures.Count - 1;
    }
    readonly List<int> _ji = [];
    readonly List<float> _jw = [];
    readonly List<(int A, int B, int C, int Sub)> _tris = [];
    public List<SubMesh> Submeshes { get; } = [];
    public List<Joint> Joints { get; } = [];
    public bool HasSkin { get; set; }

    public int Vertex(Vector3 p, Vector3 n, ReadOnlySpan<int> joints = default, ReadOnlySpan<float> weights = default) => Vertex(p, n, null, joints, weights);

    public int Vertex(Vector3 p, Vector3 n, Vector2? uv, ReadOnlySpan<int> joints = default, ReadOnlySpan<float> weights = default)
    {
        _pos.Add(p); _nrm.Add(n); _uv.Add(uv ?? default); if (uv is not null) _hasUv = true;
        Span<int> ji = stackalloc int[4]; Span<float> jw = stackalloc float[4];
        // keep the four strongest influences
        for (var i = 0; i < joints.Length && i < weights.Length; i++)
        {
            var w = weights[i]; if (w <= 0) continue;
            var slot = 0; for (var k = 1; k < 4; k++) if (jw[k] < jw[slot]) slot = k;
            if (w > jw[slot]) { jw[slot] = w; ji[slot] = joints[i]; }
        }
        for (var k = 0; k < 4; k++) { _ji.Add(ji[k]); _jw.Add(jw[k]); }
        return _pos.Count - 1;
    }

    public int VertexCount => _pos.Count;
    public Vector3 PositionOf(int v) => _pos[v];

    public int Submesh(SubMesh s) { Submeshes.Add(s); return Submeshes.Count - 1; }

    public void Triangle(int a, int b, int c, int sub)
    {
        if (a == b || b == c || a == c) return;
        _tris.Add((a, b, c, sub));
    }

    /// <summary>Fan-triangulate a polygon (convex or close to it, as exporters write them).</summary>
    public void Polygon(ReadOnlySpan<int> verts, int sub)
    {
        for (var i = 1; i + 1 < verts.Length; i++) Triangle(verts[0], verts[i], verts[i + 1], sub);
    }

    /// <summary>Fill missing normals (zero vectors) from the faces around each vertex.</summary>
    void FixNormals()
    {
        var acc = new Vector3[_pos.Count];
        foreach (var (a, b, c, _) in _tris)
        {
            var fn = Vector3.Cross(_pos[b] - _pos[a], _pos[c] - _pos[a]);
            acc[a] += fn; acc[b] += fn; acc[c] += fn;
        }
        for (var i = 0; i < _nrm.Count; i++)
        {
            if (_nrm[i].LengthSquared() > 1e-12f) _nrm[i] = Vector3.Normalize(_nrm[i]);
            else _nrm[i] = acc[i].LengthSquared() > 0 ? Vector3.Normalize(acc[i]) : Vector3.UnitZ;
        }
    }

    public MeshAsset Build(string name, string path, string format)
    {
        FixNormals();
        var asset = new MeshAsset { Name = name, SourcePath = path, Format = format };
        // drop submeshes no triangle uses, keeping order
        var used = new bool[Submeshes.Count];
        foreach (var t in _tris) used[t.Sub] = true;
        var remap = new int[Submeshes.Count];
        for (var i = 0; i < Submeshes.Count; i++) if (used[i]) { remap[i] = asset.Submeshes.Count; asset.Submeshes.Add(Submeshes[i]); } else remap[i] = -1;
        asset.Positions = [.. _pos]; asset.Normals = [.. _nrm];
        if (_hasUv) asset.Texcoords = [.. _uv];
        asset.Textures.AddRange(Textures);
        var idx = new int[_tris.Count * 3]; var sub = new int[_tris.Count];
        for (var i = 0; i < _tris.Count; i++)
        {
            var (a, b, c, s) = _tris[i];
            idx[i * 3] = a; idx[i * 3 + 1] = b; idx[i * 3 + 2] = c; sub[i] = remap[s];
            asset.Submeshes[remap[s]].TriangleCount++;
        }
        asset.Indices = idx; asset.TriangleSubmesh = sub;
        if (HasSkin && Joints.Count > 0) { asset.Joints.AddRange(Joints); asset.JointIndices = [.. _ji]; asset.JointWeights = [.. _jw]; }
        return asset;
    }
}

/// <summary>A keyframed clip from the file: per-joint TRS channels in seconds.</summary>
public sealed class AnimationClip
{
    public string Name { get; set; } = "";
    public double Duration => Channels.Count == 0 ? 0 : Channels.Max(c => c.Times.Length == 0 ? 0 : c.Times[^1]);
    public List<ClipChannel> Channels { get; } = [];
}

/// <summary>One animated node property. Values: 3 floats per key (translation, scale) or 4 (rotation, x y z w).</summary>
public sealed class ClipChannel
{
    public int Joint { get; set; }
    public string Path { get; set; } = "";
    public string Interpolation { get; set; } = "LINEAR";
    public float[] Times { get; set; } = [];
    public float[] Values { get; set; } = [];
    public int Width => Path == "rotation" ? 4 : 3;

    /// <summary>The value at time t (step, linear or slerp; cubic splines use their key values).</summary>
    public Vector4 Sample(float t)
    {
        int w = Width, stride = Interpolation == "CUBICSPLINE" ? 3 : 1, mid = Interpolation == "CUBICSPLINE" ? 1 : 0;
        Vector4 At(int k) { var o = (k * stride + mid) * w; return w == 4 ? new Vector4(Values[o], Values[o + 1], Values[o + 2], Values[o + 3]) : new Vector4(Values[o], Values[o + 1], Values[o + 2], 0); }
        if (Times.Length == 0) return default;
        if (t <= Times[0]) return At(0);
        if (t >= Times[^1]) return At(Times.Length - 1);
        var i = Array.BinarySearch(Times, t); if (i < 0) i = ~i - 1;
        if (Interpolation == "STEP") return At(i);
        var f = (t - Times[i]) / Math.Max(1e-9f, Times[i + 1] - Times[i]);
        if (w == 4)
        {
            var a = At(i); var b = At(i + 1);
            var q = Quaternion.Slerp(new Quaternion(a.X, a.Y, a.Z, a.W), new Quaternion(b.X, b.Y, b.Z, b.W), f);
            return new Vector4(q.X, q.Y, q.Z, q.W);
        }
        return Vector4.Lerp(At(i), At(i + 1), f);
    }
}
