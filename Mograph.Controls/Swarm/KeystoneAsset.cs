using System.Numerics;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Swarm;

/// <summary>One rigid part of the craft: the triangles skinned (weight 1.0) to one joint, in bind pose, craft space
/// (metres, z = nose), with its own tree. TriMaterial indexes <see cref="KeystoneAsset.Materials"/>.</summary>
public sealed record KeystonePart(int Joint, string Name, Vector3[] Pos, Vector3[] Nrm, int[] Indices, int[] TriMaterial, Bvh Bvh);

/// <summary>A nozzle: on a joint's part, where its exhaust leaves (bind-pose craft space, metres) and the way it goes;
/// its radius (m), its drive (2: burn, 6–9: the asset's extra channels) and that channel's name.</summary>
public readonly record struct Socket(int Joint, Vector3 Local, Vector3 Axis, float Radius = .6f, int Drive = 2, string Channel = "burn", string Kind = "pod", string Name = "", string ChannelT = "");

/// <summary>What drives a material's own glow (Ruling 14): the six channels' effects, or (6–9) an extra channel of the
/// asset's own (Keystone v2: spin, flywheel, …).</summary>
public enum EmitDrive { None = 0, Charge = 1, Burn = 2, Heat = 3, BurnHeat = 4, ChargePulse = 5, Extra0 = 6, Extra1 = 7, Extra2 = 8, Extra3 = 9, Rcs = 10 }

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
    /// <summary>The craft's posed bind-space bounds (metres) and its longest extent (Ruling 11: the LOD span).</summary>
    public required (Vector3 Min, Vector3 Max) Bounds { get; init; }
    public required float SpanMetres { get; init; }
    public required float ShellMetres { get; init; }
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
        if (matNames.Count > 64) throw new InvalidDataException($"keystone.glb has {matNames.Count} materials; the engine takes up to 64");
        var materials = matNames.Select(n => MaterialOf(n, mesh.Submeshes.First(s => s.Material == n), channels.ExtraNames)).ToList();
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
        if (parts.Count == 0) throw new InvalidDataException("keystone.glb has no skinned parts");
        var bmin = new Vector3(float.MaxValue); var bmax = new Vector3(float.MinValue);
        foreach (var p in parts) foreach (var v in p.Pos) { bmin = Vector3.Min(bmin, v); bmax = Vector3.Max(bmax, v); }
        var ext = bmax - bmin;
        var span = MathF.Max(ext.X, MathF.Max(ext.Y, ext.Z));

        // nozzles: the channels file's sockets when it lists them (Keystone v2), else v1's joint names, the hot throat's centre; the axis from the part's middle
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
            return new Socket(j, throat + axis * MathF.Max(reach, 0), axis, .6f, 2, "burn", joint == "engine_gimbal" ? "main" : "pod", joint);
        }
        var nozzles = new List<Socket>();
        if (channels.Sockets.Count > 0)
        {
            foreach (var sp in channels.Sockets)
            {
                var j = mesh.Joints.FindIndex(x => x.Name == sp.Joint);
                if (j < 0) throw new InvalidDataException($"the channels' socket “{sp.Name}” names joint {sp.Joint}, which keystone.glb does not have");
                if (!Matrix4x4.Invert(mesh.Joints[j].InverseBind, out var jointToBind))
                    throw new InvalidDataException($"joint {sp.Joint}'s inverse bind cannot be inverted");
                // joint space (glTF axes) → bind space → craft space (the half turn)
                var local = Vector3.Transform(sp.Local, jointToBind * Flip);
                var axis = Vector3.TransformNormal(sp.Axis, jointToBind * Flip);
                var drive = 2;
                var ci = channels.ExtraNames.ToList().IndexOf(sp.Channel);
                if (sp.Channel is "charge") drive = 1; else if (sp.Channel is "burn") drive = 2; else if (sp.Channel is "pulse") drive = 5; else if (sp.Channel is "rcs") drive = 10; else if (ci >= 0) drive = 6 + ci;
                nozzles.Add(new Socket(j, local, axis.LengthSquared() > 0 ? Vector3.Normalize(axis) : -Vector3.UnitZ, (float)sp.RadiusM, drive, sp.Channel, sp.Kind, sp.Name, sp.ChannelT));
            }
        }
        else nozzles.AddRange(new[] { "engine_gimbal", "wrist_1", "wrist_2", "wrist_3", "wrist_4" }.Select(Nozzle));
        return new KeystoneAsset
        {
            Parts = parts, Materials = materials, Clips = [.. mesh.Clips.Select(c => c.Name)], Nozzles = nozzles, Channels = channels,
            JointNames = [.. mesh.Joints.Select(j => j.Name)], Bounds = (bmin, bmax), SpanMetres = span, ShellMetres = (float)channels.ShellMax,
            _mesh = mesh, _partOfJoint = partOf,
        };
    }

    /// <summary>Ruling 14: the glowing materials and what drives them; colours are the glb's emissive factors.</summary>
    static SwarmMaterial MaterialOf(string name, SubMesh s, IReadOnlyList<string> extras)
    {
        // a channel tag (Keystone v2): in the material's name (emit:heat) or its extras (emit = heat, or emit:heat = true)
        var tag = "";
        // v2 names its exports ks_<name>__emit-heat; v1's contract also allows emit:charge
        var marker = name.IndexOf("emit:", StringComparison.OrdinalIgnoreCase); var skip = 5;
        if (marker < 0) { marker = name.IndexOf("emit-", StringComparison.OrdinalIgnoreCase); skip = 5; }
        if (marker >= 0) tag = name[(marker + skip)..].TrimStart('_', '-', ' ').Split(' ', '_', '.', ',')[0].Trim().ToLowerInvariant();
        foreach (var (k, v) in s.Extras)
        {
            if (k.Equals("emit", StringComparison.OrdinalIgnoreCase) || k.Equals("channel", StringComparison.OrdinalIgnoreCase)) tag = v.Trim().ToLowerInvariant();
            if (k.StartsWith("emit:", StringComparison.OrdinalIgnoreCase) && v != "false") tag = k[5..].ToLowerInvariant();
        }
        var drive = tag switch
        {
            "charge" => EmitDrive.Charge, "burn" => EmitDrive.Burn, "heat" => EmitDrive.Heat, "pulse" => EmitDrive.ChargePulse, "rcs" => EmitDrive.Rcs,
            _ => extras.ToList().IndexOf(tag) is var i and >= 0 ? (EmitDrive)(6 + i) : EmitDrive.None,
        };
        if (drive == EmitDrive.None && tag == "")
            drive = name switch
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

    /// <summary>For tests and benchmarks: an asset of <paramref name="parts"/> rigid parts (one triangle set each, shared),
    /// <paramref name="materials"/> materials and v1's clips and channels; its parts are at identity pose.</summary>
    internal static KeystoneAsset Synthetic(int parts, int trisPerPart, int materials, int joints = 0)
    {
        var basis = Load(Path.Combine(KeystoneV1Dir, "keystone.glb"), Path.Combine(KeystoneV1Dir, "keystone_channels.json"));
        var pos = new Vector3[trisPerPart + 2]; var idx = new int[trisPerPart * 3]; var nrm = new Vector3[pos.Length];
        for (var i = 0; i < pos.Length; i++) { pos[i] = new Vector3(i % 17 * .1f, i / 17 % 13 * .1f, i / 221 % 11 * .1f); nrm[i] = Vector3.UnitZ; }
        for (var t = 0; t < trisPerPart; t++) { idx[t * 3] = t % pos.Length; idx[t * 3 + 1] = (t + 1) % pos.Length; idx[t * 3 + 2] = (t + 2) % pos.Length; }
        var bvh = Bvh.Build(pos, idx);
        var partOf = Enumerable.Repeat(-1, Math.Max(joints, parts + 4)).ToArray();
        var ps = new List<KeystonePart>();
        for (var j = 0; j < parts; j++) { partOf[j] = j; ps.Add(new KeystonePart(j, $"part{j}", pos, nrm, idx, new int[trisPerPart], bvh)); }
        var mats = Enumerable.Range(0, materials).Select(i => new SwarmMaterial($"m{i}", Vector3.One, 0, .5f, Vector3.Zero, EmitDrive.None)).ToList();
        var mesh = new MeshAsset { Name = "synthetic" };
        for (var j = 0; j < partOf.Length; j++) mesh.Joints.Add(new Joint { Name = j < parts ? $"joint{j}" : $"extra{j}", Rest = Matrix4x4.Identity });
        mesh.Clips.Add(new AnimationClip { Name = ClipSchedule.Brace });
        return new KeystoneAsset
        {
            Parts = ps, Materials = mats, Clips = [ClipSchedule.Brace], Channels = basis.Channels,
            Nozzles = [.. basis.Nozzles.Select(n => n with { Joint = Math.Min(n.Joint, parts - 1) })],
            JointNames = [.. mesh.Joints.Select(j => j.Name)], Bounds = (new Vector3(-1), new Vector3(1)), SpanMetres = 200, ShellMetres = 90,
            _mesh = mesh, _partOfJoint = partOf,
        };
    }
    internal static string KeystoneV1Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies", "Mograph", "gargantua", "assets", "keystone");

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
