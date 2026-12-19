using System.Numerics;

namespace Mograph.Controls.Layers;

/// <summary>Turns an <see cref="AnimationClip"/> into joint pose keys: rx ry rz (degrees) and tx ty tz per joint, per key time.</summary>
public static class ClipImport
{
    /// <summary>Per joint parameter id ("joint3.rx"), the (time, value) keys and whether the source stepped.</summary>
    public static Dictionary<string, (List<(double T, double V)> Keys, bool Step)> Keys(MeshAsset asset, AnimationClip clip, int fps)
    {
        var result = new Dictionary<string, (List<(double, double)>, bool)>();
        foreach (var group in clip.Channels.Where(c => c.Joint >= 0 && c.Joint < asset.Joints.Count).GroupBy(c => c.Joint))
        {
            var j = group.Key; var joint = asset.Joints[j];
            Matrix4x4.Decompose(joint.Rest, out var rs, out var rr, out var rt);
            var tch = group.FirstOrDefault(c => c.Path == "translation");
            var rch = group.FirstOrDefault(c => c.Path == "rotation");
            var sch = group.FirstOrDefault(c => c.Path == "scale");
            var step = group.All(c => c.Interpolation == "STEP");
            // key times: the union of the channels' times, thinned to one per frame
            var times = group.SelectMany(c => c.Times).Select(t => Math.Round(t * fps) / fps).Distinct().Order().ToList();
            if (!Matrix4x4.Invert(joint.Rest, out var invRest)) continue;
            var comps = new List<(double, double)>[6];
            for (var c = 0; c < 6; c++) comps[c] = [];
            double[] prev = [0, 0, 0];
            foreach (var t in times)
            {
                var T = tch is null ? rt : Xyz(tch.Sample((float)t));
                var R = rch is null ? rr : Q(rch.Sample((float)t));
                var S = sch is null ? rs : Xyz(sch.Sample((float)t));
                var local = Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(R) * Matrix4x4.CreateTranslation(T);
                var off = local * invRest;                 // local = offset · rest
                var (ax, ay, az) = EulerXyz(off);
                double[] deg = [ax * 180 / Math.PI, ay * 180 / Math.PI, az * 180 / Math.PI];
                for (var c = 0; c < 3; c++) { deg[c] += 360 * Math.Round((prev[c] - deg[c]) / 360); prev[c] = deg[c]; comps[c].Add((t, deg[c])); }
                comps[3].Add((t, off.M41)); comps[4].Add((t, off.M42)); comps[5].Add((t, off.M43));
            }
            string[] names = ["rx", "ry", "rz", "tx", "ty", "tz"];
            for (var c = 0; c < 6; c++)
                if (comps[c].Any(k => Math.Abs(k.Item2) > 1e-6))
                    result[$"joint{j}.{names[c]}"] = (comps[c], step);
        }
        return result;
    }

    static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);
    static Quaternion Q(Vector4 v) => Quaternion.Normalize(new Quaternion(v.X, v.Y, v.Z, v.W));

    /// <summary>Angles (a, b, c) with M's rotation = RotX(a) · RotY(b) · RotZ(c), System.Numerics row-vector matrices.</summary>
    public static (double A, double B, double C) EulerXyz(Matrix4x4 m)
    {
        // normalise away scale
        var r0 = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13)); var r1 = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23)); var r2 = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        var b = Math.Asin(Math.Clamp(-r0.Z, -1, 1));
        if (Math.Abs(r0.Z) < 0.99999)
            return (Math.Atan2(r1.Z, r2.Z), b, Math.Atan2(r0.Y, r0.X));
        return (Math.Atan2(-r2.Y, r1.Y), b, 0);    // gimbal lock: put it all in x
    }
}
