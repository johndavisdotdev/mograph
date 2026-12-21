using System.Numerics;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Swarm;

/// <summary>One rigid part of the craft: the triangles skinned (weight 1.0) to one joint, in bind pose, craft space
/// (metres, z = nose), with its own tree. TriMaterial indexes <see cref="KeystoneAsset.Materials"/>.</summary>
public sealed record KeystonePart(int Joint, string Name, Vector3[] Pos, Vector3[] Nrm, int[] Indices, int[] TriMaterial, Bvh Bvh);

/// <summary>A nozzle: on a joint's part, where its exhaust leaves (bind-pose craft space, metres) and the way it goes.</summary>
public readonly record struct Socket(int Joint, Vector3 Local, Vector3 Axis);

/// <summary>What drives a material's own glow (Ruling 14).</summary>
public enum EmitDrive { None = 0, Charge = 1, Burn = 2, Heat = 3, BurnHeat = 4, ChargePulse = 5 }

/// <summary>A craft material: the glb's flat PBR values, and which channel drives its emission.</summary>
public sealed record SwarmMaterial(string Name, Vector3 Base, float Metallic, float Roughness, Vector3 Emit, EmitDrive Drive);

/// <summary>
/// The Keystone craft (keystone.glb + keystone_channels.json, RHI-2146): 44 joints, 43 meshes each skinned 1.0 to one
/// joint (refused otherwise), 4 clips. Read raw: the reader's <see cref="MeshAsset.Root"/> (its recentring and fit to
/// 2 M) is not used; positions stay in metres. The glb is y-up with the craft's nose along −z (Blender's fore +y);
/// craft space is z = nose, x as the file's, y = −file y (a half turn about x).
/// </summary>
public sealed class KeystoneAsset
{
    /// <summary>File (glTF) space to craft space and back: a half turn about x (its own inverse).</summary>
    static readonly Matrix4x4 Flip = new(1, 0, 0, 0, 0, -1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1);

    public required IReadOnlyList<KeystonePart> Parts { get; init; }
    public required IReadOnlyList<SwarmMaterial> Materials { get; init; }
    public required IReadOnlyList<string> Clips { get; init; }
    /// <summary>The main engine first, then the four arm pods (wrist_1..4).</summary>
    public required IReadOnlyList<Socket> Nozzles { get; init; }
    public required KeystoneChannels Channels { get; init; }
    /// <summary>The joints' names, in the asset's (parent-first) order.</summary>
    public required IReadOnlyList<string> JointNames { get; init; }
    MeshAsset _mesh = null!;
    int[] _partOfJoint = [];

    public int PartOfJoint(int joint) => _partOfJoint[joint];

    public static KeystoneAsset Load(string glbPath, string channelsPath)
    {
        var mesh = GltfReader.Read(glbPath, "Keystone", "glb");
        if (!mesh.IsSkinned) throw new InvalidDataException("keystone.glb has no skin");
        var channels = KeystoneChannels.Load(channelsPath);

        // every triangle's three vertices on one joint at weight 1.0
        int JointOf(int v)
        {
            int best = -1; var sum = 0f;
            for (var k = 0; k < 4; k++) { var w = mesh.JointWeights[v * 4 + k]; if (w <= 0) continue; sum += w; if (w > .999f) best = mesh.JointIndices[v * 4 + k]; }
            if (best < 0 || sum > 1.001f) throw new InvalidDataException($"vertex {v} is not skinned 1.0 to one joint: the Keystone parts must be rigid");
            return best;
        }
        var matNames = mesh.Submeshes.Select(s => s.Material).Distinct().ToList();
        var materials = matNames.Select(n => MaterialOf(n, mesh.Submeshes.First(s => s.Material == n))).ToList();
        var byJoint = new SortedDictionary<int, List<int>>();
        for (var t = 0; t < mesh.TriangleCount; t++)
        {
            int a = JointOf(mesh.Indices[t * 3]), b = JointOf(mesh.Indices[t * 3 + 1]), c = JointOf(mesh.Indices[t * 3 + 2]);
            if (a != b || b != c) throw new InvalidDataException($"triangle {t} spans joints {a}, {b}, {c}: the Keystone parts must be rigid");
            (byJoint.TryGetValue(a, out var l) ? l : byJoint[a] = []).Add(t);
        }
        var parts = new List<KeystonePart>();
        var partOf = Enumerable.Repeat(-1, mesh.Joints.Count).ToArray();
        foreach (var (joint, tris) in byJoint)
        {
            var map = new Dictionary<int, int>(); var pos = new List<Vector3>(); var nrm = new List<Vector3>();
            var idx = new int[tris.Count * 3]; var tm = new int[tris.Count];
            for (var k = 0; k < tris.Count; k++)
            {
                var t = tris[k];
                for (var c = 0; c < 3; c++)
                {
                    var v = mesh.Indices[t * 3 + c];
                    if (!map.TryGetValue(v, out var nv))
                    {
                        nv = map[v] = pos.Count;
                        pos.Add(Vector3.Transform(mesh.Positions[v], Flip)); nrm.Add(Vector3.TransformNormal(mesh.Normals[v], Flip));
                    }
                    idx[k * 3 + c] = nv;
                }
                tm[k] = matNames.IndexOf(mesh.Submeshes[mesh.TriangleSubmesh[t]].Material);
            }
            var p = pos.ToArray();
            partOf[joint] = parts.Count;
            parts.Add(new KeystonePart(joint, mesh.Joints[joint].Name, p, [.. nrm], idx, tm, Bvh.Build(p, idx)));
        }
        if (parts.Count != 43) throw new InvalidDataException($"keystone.glb has {parts.Count} skinned parts, not 43");

        // nozzles: on the engine gimbal and the four wrists, the hot throat's centre; the axis from the part's middle
        // through it; the exit as far along the axis as the part reaches
        Socket Nozzle(string joint)
        {
            var j = mesh.Joints.FindIndex(x => x.Name == joint);
            if (j < 0 || partOf[j] < 0) throw new InvalidDataException($"keystone.glb has no part on joint {joint}");
            var part = parts[partOf[j]];
            var hot = matNames.IndexOf("ks_hot_throat");
            var throatV = new HashSet<int>();
            for (var t = 0; t < part.TriMaterial.Length; t++) if (part.TriMaterial[t] == hot) for (var c = 0; c < 3; c++) throatV.Add(part.Indices[t * 3 + c]);
            if (throatV.Count == 0) throw new InvalidDataException($"the {joint} part has no hot throat");
            var throat = throatV.Aggregate(Vector3.Zero, (s, v) => s + part.Pos[v]) / throatV.Count;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (var v in part.Pos) { lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
            var axis = Vector3.Normalize(throat - (lo + hi) / 2);
            var reach = part.Pos.Max(v => Vector3.Dot(v - throat, axis));
            return new Socket(j, throat + axis * MathF.Max(reach, 0), axis);
        }
        var nozzles = new[] { "engine_gimbal", "wrist_1", "wrist_2", "wrist_3", "wrist_4" }.Select(Nozzle).ToList();
        return new KeystoneAsset
        {
            Parts = parts, Materials = materials, Clips = [.. mesh.Clips.Select(c => c.Name)], Nozzles = nozzles, Channels = channels,
            JointNames = [.. mesh.Joints.Select(j => j.Name)], _mesh = mesh, _partOfJoint = partOf,
        };
    }

    /// <summary>Ruling 14: the glowing materials and what drives them; colours are the glb's emissive factors.</summary>
    static SwarmMaterial MaterialOf(string name, SubMesh s)
    {
        var drive = name switch
        {
            "ks_coil_glow" => EmitDrive.Charge,
            "ks_plate_rim" => EmitDrive.ChargePulse,
            "ks_hot_throat" => EmitDrive.Burn,
            "ks_niobium" => EmitDrive.BurnHeat,
            "ks_radiator" or "ks_petal_inner" => EmitDrive.Heat,
            _ => EmitDrive.None,
        };
        var emit = s.Emission;
        if (name == "ks_petal_inner") emit = new Vector3(.8f, .1f, 0);   // the blackbody of the radiators' temperature
        return new SwarmMaterial(name, s.BaseColor, s.Metallic, s.Roughness, drive == EmitDrive.None ? Vector3.Zero : emit, drive);
    }

    /// <summary>Per part, its bind-to-posed transform in craft space (row vectors: p_posed = p_bind · M) for a clip at a
    /// clip time (a looped clip wraps, one that does not holds its ends).</summary>
    public Matrix4x4[] PartPose(string clip, double clipTime)
    {
        var c = _mesh.Clips.FirstOrDefault(x => x.Name == clip) ?? throw new ArgumentException($"no clip “{clip}”", nameof(clip));
        var d = Channels.Duration(clip);
        var t = Channels.Loops(clip) ? ((clipTime % d) + d) % d : Math.Clamp(clipTime, 0, d);
        var locals = new Matrix4x4[_mesh.Joints.Count];
        for (var j = 0; j < locals.Length; j++) locals[j] = _mesh.Joints[j].Rest;
        foreach (var g in c.Channels.GroupBy(x => x.Joint))
        {
            Matrix4x4.Decompose(_mesh.Joints[g.Key].Rest, out var S, out var R, out var T);
            foreach (var ch in g)
            {
                var v = ch.Sample((float)t);
                if (ch.Path == "translation") T = new Vector3(v.X, v.Y, v.Z);
                else if (ch.Path == "rotation") R = Quaternion.Normalize(new Quaternion(v.X, v.Y, v.Z, v.W));
                else if (ch.Path == "scale") S = new Vector3(v.X, v.Y, v.Z);
            }
            locals[g.Key] = Compose(S, R, T);
        }
        return FromLocals(locals);
    }

    /// <summary>The pose of the rest joints (identity for a rig bound at rest).</summary>
    public Matrix4x4[] RestPose() => FromLocals([.. _mesh.Joints.Select(j => j.Rest)]);

    static Matrix4x4 Compose(Vector3 s, Quaternion r, Vector3 t) => Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);

    Matrix4x4[] FromLocals(Matrix4x4[] locals)
    {
        var world = new Matrix4x4[locals.Length];
        for (var j = 0; j < locals.Length; j++)
        {
            var jt = _mesh.Joints[j];
            world[j] = locals[j] * (jt.Parent >= 0 ? world[jt.Parent] : jt.ParentBase);
        }
        var o = new Matrix4x4[Parts.Count];
        for (var p = 0; p < o.Length; p++)
        {
            var j = Parts[p].Joint;
            o[p] = Flip * _mesh.Joints[j].InverseBind * world[j] * Flip;
        }
        return o;
    }
}
