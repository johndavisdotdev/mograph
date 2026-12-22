using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace Mograph.Controls.Layers;

/// <summary>
/// glTF 2.0, binary (.glb) or JSON (.gltf with external or data-URI buffers): every mesh node in the default scene with
/// its node transform baked, each primitive as a submesh with its PBR material, and skins as one merged skeleton.
/// </summary>
internal static class GltfReader
{
    public static MeshAsset Read(string path, string name, string format, string? textureDir = null)
    {
        var bytes = File.ReadAllBytes(path);
        JsonNode root; byte[]? glbBin = null;
        if (bytes.Length >= 12 && BitConverter.ToUInt32(bytes, 0) == 0x46546C67)
        {
            int o = 12; string? json = null;
            while (o + 8 <= bytes.Length)
            {
                var len = BitConverter.ToInt32(bytes, o); var type = BitConverter.ToUInt32(bytes, o + 4);
                if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(bytes, o + 8, len);
                else if (type == 0x004E4942) glbBin = bytes.AsSpan(o + 8, len).ToArray();
                o += 8 + len;
            }
            root = JsonNode.Parse(json ?? throw new InvalidDataException("The GLB has no JSON chunk."))!;
        }
        else root = JsonNode.Parse(bytes)!;

        var dir = Path.GetDirectoryName(path) ?? "";
        var notes = new List<string>();
        var buffers = (root["buffers"] as JsonArray ?? []).Select((bn, i) =>
        {
            var uri = (string?)bn?["uri"];
            if (uri is null) return glbBin ?? [];
            if (uri.StartsWith("data:", StringComparison.Ordinal)) return Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
            var file = Path.Combine(dir, Uri.UnescapeDataString(uri));
            notes.Add($"buffer {Path.GetFileName(file)}");
            return File.ReadAllBytes(file);
        }).ToArray();

        var views = root["bufferViews"] as JsonArray ?? [];
        var accessors = root["accessors"] as JsonArray ?? [];
        var nodes = root["nodes"] as JsonArray ?? [];
        var meshes = root["meshes"] as JsonArray ?? [];
        var mats = root["materials"] as JsonArray ?? [];
        var skins = root["skins"] as JsonArray ?? [];
        var images = root["images"] as JsonArray ?? [];
        var textures = root["textures"] as JsonArray ?? [];

        float[] Read(int index, out int comps)
        {
            var acc = accessors[index]!;
            var count = (int)acc["count"]!;
            comps = (string)acc["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, "MAT3" => 9, _ => 1 };
            var ct = (int)acc["componentType"]!; var normalized = (bool?)acc["normalized"] ?? false;
            var size = ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
            var result = new float[count * comps];
            if (acc["bufferView"] is null) return result;   // all zeros (sparse accessors are not applied)
            var view = views[(int)acc["bufferView"]!]!;
            var buf = buffers[(int)view["buffer"]!];
            var start = ((int?)view["byteOffset"] ?? 0) + ((int?)acc["byteOffset"] ?? 0);
            var stride = (int?)view["byteStride"] ?? size * comps;
            for (var i = 0; i < count; i++)
                for (var c = 0; c < comps; c++)
                {
                    var o = start + i * stride + c * size;
                    if (o + size > buf.Length) throw new InvalidDataException($"accessor {index} reads past its buffer ({o + size} of {buf.Length} bytes): the file is damaged or an accessor is too large");
                    result[i * comps + c] = ct switch
                    {
                        5126 => BitConverter.ToSingle(buf, o),
                        5121 => normalized ? buf[o] / 255f : buf[o],
                        5120 => normalized ? Math.Max((sbyte)buf[o] / 127f, -1) : (sbyte)buf[o],
                        5123 => normalized ? BitConverter.ToUInt16(buf, o) / 65535f : BitConverter.ToUInt16(buf, o),
                        5122 => normalized ? Math.Max(BitConverter.ToInt16(buf, o) / 32767f, -1) : BitConverter.ToInt16(buf, o),
                        5125 => BitConverter.ToUInt32(buf, o),
                        _ => 0,
                    };
                }
            return result;
        }

        var b = new MeshBuilder();

        // textures: glTF texture index → asset texture index (images by URI, data URI or buffer view)
        int Tex(JsonNode? info)
        {
            if (info?["index"] is not { } ti || (int)ti >= textures.Count) return -1;
            if (((int?)info["texCoord"] ?? 0) != 0) notes.Add("a texture uses a second UV set; it is read with the first");
            var tex = textures[(int)ti]!;
            var src = (int?)tex["source"] ?? (int?)tex["extensions"]?["EXT_texture_webp"]?["source"] ?? (int?)tex["extensions"]?["KHR_texture_basisu"]?["source"];
            if (src is not { } si || si >= images.Count) return -1;
            var im = images[si]!;
            return b.Texture($"image{si}", () =>
            {
                var uri = (string?)im["uri"]; var label = (string?)im["name"] ?? uri ?? $"image {si}";
                if (uri is null && im["bufferView"] is { } bv)
                {
                    var view = views[(int)bv]!; var buf = buffers[(int)view["buffer"]!];
                    var bytes = buf.AsSpan((int?)view["byteOffset"] ?? 0, (int)view["byteLength"]!).ToArray();
                    return TextureDecoder.FromBytes(bytes, label, $"{Path.GetFileName(path)} (embedded)");
                }
                if (uri is null) return null;
                if (uri.StartsWith("data:", StringComparison.Ordinal)) return TextureDecoder.FromBytes(Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]), label, "data URI");
                var rel = Uri.UnescapeDataString(uri);
                var file = new[] { dir, textureDir }.Where(d => d is not null).Select(d => Path.Combine(d!, rel)).FirstOrDefault(File.Exists)
                    ?? (textureDir is not null ? Directory.EnumerateFiles(textureDir, Path.GetFileName(rel), SearchOption.AllDirectories).FirstOrDefault() : null);
                if (file is null) { notes.Add($"texture {rel} was not found"); return null; }
                return TextureDecoder.FromFile(file);
            }, notes);
        }

        // node hierarchy and transforms
        var parent = Enumerable.Repeat(-1, nodes.Count).ToArray();
        for (var i = 0; i < nodes.Count; i++)
            foreach (var c in nodes[i]?["children"] as JsonArray ?? []) parent[(int)c!] = i;
        Matrix4x4 Local(int i)
        {
            var n = nodes[i]!;
            if (n["matrix"] is JsonArray m) { var f = m.Select(v => (float)v!).ToArray(); return new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]); }
            var t = n["translation"] is JsonArray ta ? new Vector3((float)ta[0]!, (float)ta[1]!, (float)ta[2]!) : Vector3.Zero;
            var r = n["rotation"] is JsonArray ra ? new Quaternion((float)ra[0]!, (float)ra[1]!, (float)ra[2]!, (float)ra[3]!) : Quaternion.Identity;
            var s = n["scale"] is JsonArray sa ? new Vector3((float)sa[0]!, (float)sa[1]!, (float)sa[2]!) : Vector3.One;
            return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
        }
        var global = new Matrix4x4?[nodes.Count];
        Matrix4x4 Global(int i) => global[i] ??= Local(i) * (parent[i] >= 0 ? Global(parent[i]) : Matrix4x4.Identity);
        string NodeName(int i) => (string?)nodes[i]?["name"] ?? $"node {i}";

        // nodes of the default scene (or all roots)
        var sceneIndex = (int?)root["scene"] ?? 0;
        var rootsArr = (root["scenes"] as JsonArray)?.ElementAtOrDefault(sceneIndex)?["nodes"] as JsonArray;
        var roots = rootsArr?.Select(v => (int)v!).ToList() ?? Enumerable.Range(0, nodes.Count).Where(i => parent[i] < 0).ToList();
        var inScene = new bool[nodes.Count];
        void Mark(int i) { inScene[i] = true; foreach (var c in nodes[i]?["children"] as JsonArray ?? []) Mark((int)c!); }
        roots.ForEach(Mark);

        // skins → one skeleton: joint node → joint index
        var jointOf = new Dictionary<int, int>();
        var skinJoints = new List<int[]>();
        foreach (var skin in skins)
        {
            var js = (skin!["joints"] as JsonArray ?? []).Select(v => (int)v!).ToArray();
            var ibm = skin["inverseBindMatrices"] is { } ibmIndex ? Read((int)ibmIndex, out _) : null;
            var map = new int[js.Length];
            for (var k = 0; k < js.Length; k++)
            {
                if (!jointOf.TryGetValue(js[k], out var ji))
                {
                    ji = b.Joints.Count; jointOf[js[k]] = ji;
                    var m = ibm is null ? Matrix4x4.Identity : new Matrix4x4(ibm[k * 16], ibm[k * 16 + 1], ibm[k * 16 + 2], ibm[k * 16 + 3], ibm[k * 16 + 4], ibm[k * 16 + 5], ibm[k * 16 + 6], ibm[k * 16 + 7],
                        ibm[k * 16 + 8], ibm[k * 16 + 9], ibm[k * 16 + 10], ibm[k * 16 + 11], ibm[k * 16 + 12], ibm[k * 16 + 13], ibm[k * 16 + 14], ibm[k * 16 + 15]);
                    b.Joints.Add(new Joint { Name = NodeName(js[k]), InverseBind = m, Rest = Local(js[k]) });
                }
                map[k] = ji;
            }
            skinJoints.Add(map);
        }
        foreach (var (node, ji) in jointOf)
        {
            var j = b.Joints[ji];
            var p = parent[node];
            if (p >= 0 && jointOf.TryGetValue(p, out var pj)) j.Parent = pj;
            else j.ParentBase = p >= 0 ? Global(p) : Matrix4x4.Identity;
            var jpath = NodeName(node); for (var q = p; q >= 0 && jointOf.ContainsKey(q); q = parent[q]) jpath = NodeName(q) + "/" + jpath;
            j.Path = jpath;
        }
        var jointNode = jointOf.ToDictionary(kv => kv.Key, kv => b.Joints[kv.Value]);
        // parents must come before children for posing
        SortJoints(b.Joints, skinJoints);

        var matSub = new Dictionary<(int Mesh, int Prim), int>();
        var meshNodes = 0;
        for (var ni = 0; ni < nodes.Count; ni++)
        {
            var node = nodes[ni]!;
            if (!inScene[ni] || node["mesh"] is null) continue;
            meshNodes++;
            var mesh = meshes[(int)node["mesh"]!]!;
            var skinIndex = (int?)node["skin"];
            var world = Global(ni);
            var prims = mesh["primitives"] as JsonArray ?? [];
            for (var pi = 0; pi < prims.Count; pi++)
            {
                var prim = prims[pi]!;
                var mode = (int?)prim["mode"] ?? 4;
                if (mode is not (4 or 5 or 6)) continue;     // points and lines have no surface
                var attrs = prim["attributes"]!;
                if (attrs["POSITION"] is null) continue;
                var pos = Read((int)attrs["POSITION"]!, out _);
                var nrm = attrs["NORMAL"] is { } na ? Read((int)na, out _) : null;
                var joints = skinIndex is not null && attrs["JOINTS_0"] is { } ja ? Read((int)ja, out _) : null;
                var weights = skinIndex is not null && attrs["WEIGHTS_0"] is { } wa ? Read((int)wa, out _) : null;
                var uvs = attrs["TEXCOORD_0"] is { } ua ? Read((int)ua, out _) : null;
                var map = skinIndex is { } si && si < skinJoints.Count ? skinJoints[si] : null;
                var skinned = joints is not null && weights is not null && map is not null;

                var mi = (int?)prim["material"];
                var sub = b.Submesh(Material(mi is { } m ? mats[m] : null, $"{(string?)mesh["name"] ?? NodeName(ni)}{(prims.Count > 1 ? $" · {pi}" : "")}", NodeName(ni), Tex));
                var count = pos.Length / 3;
                var baseV = b.VertexCount;
                Span<int> jj = stackalloc int[4]; Span<float> ww = stackalloc float[4];
                for (var v = 0; v < count; v++)
                {
                    var p = new Vector3(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]);
                    var n = nrm is null ? default : new Vector3(nrm[v * 3], nrm[v * 3 + 1], nrm[v * 3 + 2]);
                    Vector2? uv = uvs is null ? null : new Vector2(uvs[v * 2], uvs[v * 2 + 1]);
                    if (skinned)
                    {
                        for (var k = 0; k < 4; k++) { jj[k] = map![(int)joints![v * 4 + k]]; ww[k] = weights![v * 4 + k]; }
                        b.Vertex(p, n, uv, jj, ww);
                    }
                    else
                    {
                        // rigid meshes are baked into the scene's space; skinned ones stay in bind space
                        b.Vertex(Vector3.Transform(p, world), nrm is null ? default : Vector3.TransformNormal(n, world), uv);
                    }
                }
                if (skinned) b.HasSkin = true;
                var idx = prim["indices"] is { } ia ? Read((int)ia, out _).Select(f => (int)f).ToArray() : Enumerable.Range(0, count).ToArray();
                var flip = !skinned && world.GetDeterminant() < 0;
                if (mode == 4)
                    for (var t = 0; t + 2 < idx.Length; t += 3) Tri(idx[t], idx[t + 1], idx[t + 2]);
                else if (mode == 5)
                    for (var t = 0; t + 2 < idx.Length; t++) { if ((t & 1) == 0) Tri(idx[t], idx[t + 1], idx[t + 2]); else Tri(idx[t + 1], idx[t], idx[t + 2]); }
                else
                    for (var t = 1; t + 1 < idx.Length; t++) Tri(idx[0], idx[t], idx[t + 1]);
                void Tri(int a, int c1, int c2) { if (flip) (c1, c2) = (c2, c1); b.Triangle(baseV + a, baseV + c1, baseV + c2, sub); }
            }
        }
        // rigid meshes alongside a skeleton: give their vertices no influences (they stay put); skinned need all four slots
        var asset = b.Build(name, path, format);
        asset.Notes.AddRange(notes);
        asset.Notes.Add($"{meshNodes} mesh nodes, {asset.Submeshes.Count} submeshes{(asset.Joints.Count > 0 ? $", {asset.Joints.Count} joints in {skins.Count} skin(s)" : "")}");
        // animations: channels on joint nodes become clips (other nodes are baked into the mesh, so theirs are skipped)
        var skippedChannels = 0;
        foreach (var an in root["animations"] as JsonArray ?? [])
        {
            var clip = new AnimationClip { Name = (string?)an!["name"] ?? $"animation {asset.Clips.Count + 1}" };
            var samplers = an["samplers"] as JsonArray ?? [];
            foreach (var ch in an["channels"] as JsonArray ?? [])
            {
                var tnode = (int?)ch!["target"]?["node"]; var tpath = (string?)ch["target"]?["path"];
                if (tnode is not { } tn || tpath is not ("translation" or "rotation" or "scale") || !jointNode.TryGetValue(tn, out var jObj)) { skippedChannels++; continue; }
                var smp = samplers[(int)ch["sampler"]!]!;
                clip.Channels.Add(new ClipChannel
                {
                    Joint = asset.Joints.IndexOf(jObj),
                    Path = tpath, Interpolation = (string?)smp["interpolation"] ?? "LINEAR",
                    Times = Read((int)smp["input"]!, out _), Values = Read((int)smp["output"]!, out _),
                });
            }
            clip.Channels.RemoveAll(c => c.Joint < 0);
            if (clip.Channels.Count > 0) asset.Clips.Add(clip);
        }
        if (asset.Clips.Count > 0) asset.Notes.Add($"{asset.Clips.Count} animation clip(s): {string.Join(", ", asset.Clips.Select(c => $"{c.Name} ({c.Duration:0.##} s)"))}");
        if (skippedChannels > 0) asset.Notes.Add($"{skippedChannels} animation channel(s) on non-joint nodes or morph weights not imported");
        if (asset.Textures.Count > 0) asset.Notes.Add($"{asset.Textures.Count} texture(s): {string.Join(", ", asset.Textures.Select(t => $"{t.Name} {t.Width}×{t.Height}"))}");
        if (root["extensionsRequired"] is JsonArray req && req.Count > 0) asset.Notes.Add("required extensions not handled: " + string.Join(", ", req.Select(r => (string?)r)));
        asset.Normalize(yUp: true);
        return asset;
    }

    static SubMesh Material(JsonNode? m, string name, string source, Func<JsonNode?, int> tex)
    {
        var s = new SubMesh { Name = name, Source = source, Material = (string?)m?["name"] ?? "" };
        if (m is null) return s;
        var pbr = m["pbrMetallicRoughness"];
        var mode = (string?)m["alphaMode"] ?? "OPAQUE";
        s.BaseColor = Vector3.One;   // the glTF default factor
        if (pbr?["baseColorFactor"] is JsonArray c)
        {
            s.BaseColor = new Vector3((float)c[0]!, (float)c[1]!, (float)c[2]!);
            // OPAQUE ignores alpha (the spec); BLEND and MASK keep it
            if (mode != "OPAQUE") s.Opacity = (float)c[3]!;
        }
        if (mode == "MASK") s.AlphaCutoff = (float?)m["alphaCutoff"] ?? .5f;
        if (tex(pbr?["baseColorTexture"]) is var bt and >= 0)
        {
            s.BaseColorMap = new TexSlot(bt, TexSlot.Rgb);
            if (mode != "OPAQUE") s.OpacityMap = new TexSlot(bt, 3);
        }
        if (tex(pbr?["metallicRoughnessTexture"]) is var mr and >= 0) { s.RoughnessMap = new TexSlot(mr, 1); s.MetallicMap = new TexSlot(mr, 2); }
        if (tex(m["emissiveTexture"]) is var et and >= 0) s.EmissionMap = new TexSlot(et, TexSlot.Rgb);
        if (m["extras"] is JsonObject ex)
            foreach (var (k, v) in ex)
                if (v is JsonValue jv) s.Extras[k] = jv.TryGetValue<string>(out var sv) ? sv : jv.ToJsonString();
        s.Metallic = (float?)pbr?["metallicFactor"] ?? 1;
        s.Roughness = (float?)pbr?["roughnessFactor"] ?? 1;
        if (m["emissiveFactor"] is JsonArray e)
        {
            var strength = (float?)m["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"] ?? 1;
            s.Emission = new Vector3((float)e[0]!, (float)e[1]!, (float)e[2]!) * strength;
        }
        if (m["extensions"]?["KHR_materials_transmission"]?["transmissionFactor"] is { } tr) s.Opacity = Math.Min(s.Opacity, 1 - (float)tr * .8f);
        return s;
    }

    /// <summary>Reorder joints so every parent precedes its children, remapping skins and parent links.</summary>
    internal static void SortJoints(List<Joint> joints, List<int[]> maps)
    {
        var order = new List<int>(); var seen = new bool[joints.Count];
        void Visit(int i) { if (seen[i]) return; if (joints[i].Parent >= 0) Visit(joints[i].Parent); seen[i] = true; order.Add(i); }
        for (var i = 0; i < joints.Count; i++) Visit(i);
        var newIndex = new int[joints.Count];
        for (var k = 0; k < order.Count; k++) newIndex[order[k]] = k;
        var sorted = order.Select(i => joints[i]).ToList();
        foreach (var j in sorted) if (j.Parent >= 0) j.Parent = newIndex[j.Parent];
        joints.Clear(); joints.AddRange(sorted);
        foreach (var m in maps) for (var k = 0; k < m.Length; k++) m[k] = newIndex[m[k]];
    }
}
