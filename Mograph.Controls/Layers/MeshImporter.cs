using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Mograph.Controls.Layers;

/// <summary>
/// Reads mesh files into a <see cref="MeshAsset"/>. OBJ, STL and glTF/GLB are parsed here. USD, USDA, USDC and USDZ go
/// through macOS's own <c>usdcat --flatten</c>, which composes references, payloads and nested USDZ packages into one
/// text layer that <see cref="UsdaReader"/> parses. FBX is converted to GLB with the Assimp command-line tool, or with
/// Blender when Assimp is not installed.
/// </summary>
public static class MeshImporter
{
    public static readonly string[] Extensions = ["usd", "usda", "usdc", "usdz", "obj", "fbx", "stl", "glb", "gltf"];

    public static MeshAsset Import(string path)
    {
        if (path.StartsWith("primitive:", StringComparison.Ordinal)) return Primitive(path);
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(path);
        return ext switch
        {
            "obj" => Obj(path, name),
            "stl" => Stl(path, name),
            "glb" or "gltf" => GltfReader.Read(path, name, ext.ToUpperInvariant()),
            "usd" or "usda" or "usdc" or "usdz" => Usd(path, name, ext),
            "fbx" => Fbx(path, name),
            _ => throw new NotSupportedException($"{ext.ToUpperInvariant()} files are not supported. Use one of: {string.Join(", ", Extensions)}."),
        };
    }

    // ── USD family ───────────────────────────────────────────────────────────
    static MeshAsset Usd(string path, string name, string ext)
    {
        var usdcat = new[] { "/usr/bin/usdcat", "/opt/homebrew/bin/usdcat", "/usr/local/bin/usdcat" }.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("usdcat was not found; it ships with macOS (in /usr/bin) and is needed to read USD files.");
        var dir = Directory.CreateTempSubdirectory("mograph-usd-");
        try
        {
            var flat = Path.Combine(dir.FullName, "flat.usda");
            Run(usdcat, ["--flatten", path, "-o", flat], "usdcat");
            // textures inside a package are read from an extracted copy
            string? pkg = null;
            if (ext == "usdz") { pkg = Path.Combine(dir.FullName, "pkg"); System.IO.Compression.ZipFile.ExtractToDirectory(path, pkg); }
            var srcDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            string? Resolve(string asset)
            {
                var a = asset;
                var lb = a.IndexOf('['); if (lb >= 0 && a.EndsWith(']')) a = a[(lb + 1)..^1];   // pkg.usdz[inner/path]
                if (a.StartsWith("./", StringComparison.Ordinal)) a = a[2..];
                if (Path.IsPathRooted(a)) return File.Exists(a) ? a : null;
                foreach (var d in new[] { pkg, srcDir })
                    if (d is not null && Path.Combine(d, a) is var f && File.Exists(f)) return f;
                return pkg is not null ? Directory.EnumerateFiles(pkg, Path.GetFileName(a), SearchOption.AllDirectories).FirstOrDefault() : null;
            }
            var asset = UsdaReader.Read(File.ReadAllText(flat), path, name, ext.ToUpperInvariant(), Resolve);
            if (ext == "usdz") asset.Notes.Insert(0, "USDZ package composed with usdcat (nested packages and references included)");
            return asset;
        }
        finally { try { dir.Delete(true); } catch { } }
    }

    // ── FBX ─────────────────────────────────────────────────────────────────
    static MeshAsset Fbx(string path, string name)
    {
        var dir = Directory.CreateTempSubdirectory("mograph-fbx-");
        try
        {
            var glb = Path.Combine(dir.FullName, "converted.glb");
            string tool;
            if (new[] { "/opt/homebrew/bin/assimp", "/usr/local/bin/assimp" }.FirstOrDefault(File.Exists) is { } assimp)
            {
                Run(assimp, ["export", path, glb, "-f", "glb2"], "assimp");
                tool = "Assimp";
            }
            else if (new[] { "/Applications/Blender.app/Contents/MacOS/Blender" }.FirstOrDefault(File.Exists) is { } blender)
            {
                var script = Path.Combine(dir.FullName, "convert.py");
                File.WriteAllText(script,
                    "import bpy, sys\nargs = sys.argv[sys.argv.index('--') + 1:]\nbpy.ops.wm.read_factory_settings(use_empty=True)\n" +
                    "bpy.ops.import_scene.fbx(filepath=args[0])\nbpy.ops.export_scene.gltf(filepath=args[1], export_format='GLB')\n");
                Run(blender, ["--background", "--factory-startup", "--disable-autoexec", "--python", script, "--", path, glb], "Blender");
                tool = "Blender";
            }
            else throw new InvalidOperationException("Reading FBX needs Assimp (brew install assimp) or Blender in /Applications.");
            if (!File.Exists(glb)) throw new InvalidOperationException($"{tool} did not produce a GLB from the FBX file.");
            var asset = GltfReader.Read(glb, name, "FBX", Path.GetDirectoryName(path));
            asset.SourcePath = path;
            if (tool == "Assimp") PatchFbxOpacity(asset, path, dir.FullName);
            asset.Notes.Insert(0, $"FBX converted to glTF with {tool}");
            return asset;
        }
        finally { try { dir.Delete(true); } catch { } }
    }

    /// <summary>
    /// Assimp's glTF writer drops FBX opacity (it writes alpha 1 with BLEND); its JSON dump keeps $mat.opacity, so
    /// patch materials by name from that.
    /// </summary>
    static void PatchFbxOpacity(MeshAsset asset, string path, string tmp)
    {
        try
        {
            var json = Path.Combine(tmp, "materials.json");
            Run(new[] { "/opt/homebrew/bin/assimp", "/usr/local/bin/assimp" }.First(File.Exists), ["export", path, json, "-f", "assjson"], "assimp");
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json));
            var patched = 0;
            foreach (var m in root?["materials"] as System.Text.Json.Nodes.JsonArray ?? [])
            {
                var props = (m?["properties"] as System.Text.Json.Nodes.JsonArray ?? []).Where(p => p is not null).ToList();
                var mname = (string?)props.FirstOrDefault(p => (string?)p!["key"] == "?mat.name")?["value"];
                var op = props.FirstOrDefault(p => (string?)p!["key"] == "$mat.opacity")?["value"];
                if (mname is null || op is null) continue;
                var opacity = op is System.Text.Json.Nodes.JsonArray a ? (float)a[0]! : (float)op;
                if (opacity >= .999f) continue;
                foreach (var sm in asset.Submeshes.Where(x => x.Material == mname && x.Opacity >= .999f)) { sm.Opacity = opacity; patched++; }
            }
            if (patched > 0) asset.Notes.Add($"opacity of {patched} submesh(es) restored from the FBX (the glTF conversion drops it)");
        }
        catch (Exception e) { asset.Notes.Add("FBX opacity not checked: " + e.Message); }
    }

    static void Run(string exe, string[] args, string label)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {label}.");
        var err = p.StandardError.ReadToEndAsync(); var outp = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(180_000)) { p.Kill(true); throw new TimeoutException($"{label} took longer than three minutes."); }
        if (p.ExitCode != 0)
        {
            var msg = (err.Result + "\n" + outp.Result).Trim();
            throw new InvalidOperationException($"{label} failed: " + (msg.Length > 400 ? msg[..400] + "…" : msg));
        }
    }

    // ── OBJ ─────────────────────────────────────────────────────────────────
    static MeshAsset Obj(string path, string name)
    {
        var b = new MeshBuilder();
        var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var tc = new List<Vector2>();
        var materials = new Dictionary<string, SubMesh>();
        var maps = new Dictionary<string, Dictionary<string, string>>();   // material → map keyword → file
        var subs = new Dictionary<(string Group, string Mtl), int>();
        var verts = new Dictionary<(int, int, int), int>();
        string group = name, mtl = "";
        int current = -1;
        var poly = new List<int>();
        var notes = new List<string>();
        static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        int Sub()
        {
            if (current >= 0) return current;
            if (!subs.TryGetValue((group, mtl), out var s))
            {
                var m = materials.TryGetValue(mtl, out var known) ? known : null;
                var sm = new SubMesh
                {
                    Name = mtl.Length > 0 ? $"{group} · {mtl}" : group, Material = mtl, Source = group,
                    BaseColor = m?.BaseColor ?? new(.8f, .8f, .8f), Opacity = m?.Opacity ?? 1, Emission = m?.Emission ?? default,
                    Roughness = m?.Roughness ?? .5f, Metallic = m?.Metallic ?? 0,
                };
                // a map replaces its constant (what exporters mean by it in practice)
                if (maps.TryGetValue(mtl, out var mm))
                {
                    int T(string key) => mm.TryGetValue(key, out var f) ? b.Texture(f, () => File.Exists(f) ? TextureDecoder.FromFile(f) : throw new FileNotFoundException("not found"), notes) : -1;
                    if (T("map_Kd") is var kd and >= 0) { sm.BaseColorMap = new TexSlot(kd, TexSlot.Rgb); sm.BaseColor = Vector3.One; }
                    if (T("map_d") is var dm and >= 0) { sm.OpacityMap = new TexSlot(dm, b.Textures[dm].Rgba.Where((_, i) => (i & 3) == 3).Any(a => a < 255) ? 3 : 0); sm.Opacity = 1; }
                    if (T("map_Pr") is var pr and >= 0) { sm.RoughnessMap = new TexSlot(pr, 0); sm.Roughness = 1; }
                    else if (T("map_Ns") is var ns and >= 0) { sm.RoughnessMap = new TexSlot(ns, 0); sm.Roughness = 1; }   // Blender writes its roughness texture as map_Ns
                    var pm = T("map_Pm"); if (pm < 0) pm = T("map_refl");
                    if (pm >= 0) { sm.MetallicMap = new TexSlot(pm, 0); sm.Metallic = 1; }
                    if (T("map_Ke") is var ke and >= 0) { sm.EmissionMap = new TexSlot(ke, TexSlot.Rgb); if (sm.Emission == default) sm.Emission = Vector3.One; }
                }
                s = b.Submesh(sm);
                subs[(group, mtl)] = s;
            }
            return current = s;
        }

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v": pos.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "vn": nrm.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "vt": tc.Add(new Vector2(F(parts[1]), parts.Length > 2 ? 1 - F(parts[2]) : 0)); break;   // to v-down
                case "o" or "g": group = parts.Length > 1 ? string.Join(' ', parts[1..]) : name; current = -1; break;
                case "usemtl": mtl = parts.Length > 1 ? parts[1] : ""; current = -1; break;
                case "mtllib":
                    var lib = Path.Combine(Path.GetDirectoryName(path) ?? "", line[6..].Trim());
                    if (File.Exists(lib)) { ReadMtl(lib, materials, maps); notes.Add($"materials from {Path.GetFileName(lib)}"); }
                    else notes.Add($"material library {Path.GetFileName(lib)} not found");
                    break;
                case "f":
                    poly.Clear();
                    for (var i = 1; i < parts.Length; i++)
                    {
                        var ix = parts[i].Split('/');
                        var vi = int.Parse(ix[0], CultureInfo.InvariantCulture); vi = vi < 0 ? pos.Count + vi : vi - 1;
                        var ni = ix.Length > 2 && ix[2].Length > 0 ? int.Parse(ix[2], CultureInfo.InvariantCulture) : 0; ni = ni < 0 ? nrm.Count + ni : ni - 1;
                        var ti = ix.Length > 1 && ix[1].Length > 0 ? int.Parse(ix[1], CultureInfo.InvariantCulture) : 0; ti = ti < 0 ? tc.Count + ti : ti - 1;
                        if (!verts.TryGetValue((vi, ni, ti), out var v))
                            verts[(vi, ni, ti)] = v = b.Vertex(pos[vi], ni >= 0 && ni < nrm.Count ? nrm[ni] : default, ti >= 0 && ti < tc.Count ? tc[ti] : null);
                        poly.Add(v);
                    }
                    b.Polygon(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(poly), Sub());
                    break;
            }
        }
        var asset = b.Build(name, path, "OBJ");
        asset.Notes.AddRange(notes);
        asset.Normalize(yUp: true);
        return asset;
    }

    static void ReadMtl(string path, Dictionary<string, SubMesh> into, Dictionary<string, Dictionary<string, string>> maps)
    {
        SubMesh? m = null; var hasPr = false;
        var dir = Path.GetDirectoryName(path) ?? "";
        static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        foreach (var raw in File.ReadLines(path))
        {
            var p = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            switch (p[0])
            {
                case "newmtl": m = new SubMesh { Material = p.Length > 1 ? p[1] : "" }; into[m.Material] = m; hasPr = false; break;
                case "Ns" when m is not null && p.Length >= 2 && !hasPr: m.Roughness = Math.Clamp(1 - MathF.Sqrt(F(p[1]) / 1000), 0, 1); break;
                case "map_Kd" or "map_d" or "map_Pr" or "map_Pm" or "map_Ke" or "map_Ns" or "map_refl" when m is not null && p.Length >= 2:
                {
                    // options come first (-bm 1, -s 1 1 1, ...); the file name is what follows the last option
                    var i = 1;
                    while (i < p.Length && p[i].StartsWith('-')) i += p[i] switch { "-s" or "-o" or "-t" => 4, "-mm" => 3, _ => 2 };
                    if (i >= p.Length) break;
                    var file = string.Join(' ', p[i..]).Replace('\\', '/');
                    (maps.TryGetValue(m.Material, out var d) ? d : maps[m.Material] = [])[p[0]] = Path.IsPathRooted(file) ? file : Path.Combine(dir, file);
                    break;
                }
                case "Kd" when m is not null && p.Length >= 4: m.BaseColor = new Vector3(F(p[1]), F(p[2]), F(p[3])); break;
                case "Ke" when m is not null && p.Length >= 4: m.Emission = new Vector3(F(p[1]), F(p[2]), F(p[3])); break;
                case "d" when m is not null && p.Length >= 2: m.Opacity = F(p[1]); break;
                case "Tr" when m is not null && p.Length >= 2: m.Opacity = 1 - F(p[1]); break;
                case "Pr" when m is not null && p.Length >= 2: m.Roughness = F(p[1]); hasPr = true; break;
                case "Pm" when m is not null && p.Length >= 2: m.Metallic = F(p[1]); break;
            }
        }
    }

    // ── STL ─────────────────────────────────────────────────────────────────
    /// <summary>Built-in solids, saved in projects as "primitive:sphere": a unit-radius UV sphere, z up.</summary>
    public static MeshAsset Primitive(string path)
    {
        var kind = path["primitive:".Length..];
        if (kind != "sphere") throw new NotSupportedException($"There is no built-in {kind}.");
        var b = new MeshBuilder();
        var notes = new List<string>();
        var tex = b.Texture("primitive:rock", () => RockTexture(1024, 512), notes);
        var sub = b.Submesh(new SubMesh
        {
            Name = "Sphere", Source = "built-in", BaseColor = Vector3.One, Roughness = .85f,
            BaseColorMap = new TexSlot(tex, TexSlot.Rgb),
        });
        const int nu = 96, nv = 48;
        Vector3 Pt(int i, int j) { var th = MathF.PI * j / nv; var ph = 2 * MathF.PI * i / nu; return new(MathF.Sin(th) * MathF.Cos(ph), MathF.Sin(th) * MathF.Sin(ph), MathF.Cos(th)); }
        Vector2 Uv(int i, int j) => new((float)i / nu, (float)j / nv);
        int V(int i, int j) { var p = Pt(i, j); return b.Vertex(p, p, Uv(i, j)); }
        for (var j = 0; j < nv; j++)
            for (var i = 0; i < nu; i++)
            {
                if (j > 0) b.Triangle(V(i, j), V(i, j + 1), V(i + 1, j), sub);
                if (j < nv - 1) b.Triangle(V(i + 1, j), V(i, j + 1), V(i + 1, j + 1), sub);
            }
        var asset = b.Build("Sphere", path, "Built-in");
        asset.Notes.Add("Built-in sphere with a generated rock texture (seamless: noise sampled on the sphere itself)");
        return asset;
    }

    static TextureImage? _rock;

    /// <summary>An equirectangular rocky surface: 3D value-noise highlands and maria, craters, bright overall (albedo ≈ 0.6–0.9).</summary>
    static TextureImage RockTexture(int w, int h)
    {
        if (_rock is not null) return _rock;
        static float Hash(int x, int y, int z) { unchecked { var n = x * 374761393 + y * 668265263 + z * 2147483647; n = (n ^ (n >> 13)) * 1274126177; return ((n ^ (n >> 16)) & 0xffffff) / (float)0xffffff; } }
        static float Noise(Vector3 p)
        {
            int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
            float fx = p.X - x, fy = p.Y - y, fz = p.Z - z;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            float L(float a, float b, float t) => a + (b - a) * t;
            return L(L(L(Hash(x, y, z), Hash(x + 1, y, z), fx), L(Hash(x, y + 1, z), Hash(x + 1, y + 1, z), fx), fy),
                     L(L(Hash(x, y, z + 1), Hash(x + 1, y, z + 1), fx), L(Hash(x, y + 1, z + 1), Hash(x + 1, y + 1, z + 1), fx), fy), fz);
        }
        static float Fbm(Vector3 p, int oct) { float s = 0, a = .5f; for (var i = 0; i < oct; i++) { s += a * Noise(p); p *= 2.03f; a *= .5f; } return s; }
        // crater centres on the sphere
        var rng = new Random(7);
        var craters = Enumerable.Range(0, 70).Select(_ =>
        {
            var d = Vector3.Normalize(new Vector3((float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1)));
            return (d, r: (float)(.03 + .12 * Math.Pow(rng.NextDouble(), 3)));
        }).ToArray();
        var px = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            var th = MathF.PI * (y + .5f) / h;
            for (var x = 0; x < w; x++)
            {
                var ph = 2 * MathF.PI * (x + .5f) / w;
                var d = new Vector3(MathF.Sin(th) * MathF.Cos(ph), MathF.Sin(th) * MathF.Sin(ph), MathF.Cos(th));
                var mare = Fbm(d * 1.6f + new Vector3(3.1f, 1.7f, 5.3f), 4);
                var detail = Fbm(d * 14f, 4);
                var v = .78f - .32f * MathF.Max(0, (mare - .5f) * 3.2f) + .22f * (detail - .5f);
                foreach (var (c, r) in craters)
                {
                    var a = MathF.Acos(Math.Clamp(Vector3.Dot(d, c), -1, 1)) / r;
                    if (a < 1) v -= .12f * (1 - a * a);                            // floor
                    else if (a < 1.35f) v += .16f * (1 - MathF.Abs(a - 1.12f) / .23f); // bright rim
                }
                v = Math.Clamp(v, .25f, .95f);
                var o = (y * w + x) * 4;
                // sRGB-encoded (the renderer decodes colour maps), a faint warm tint
                px[o] = (byte)(255 * MathF.Pow(v * 1.00f, 1 / 2.2f)); px[o + 1] = (byte)(255 * MathF.Pow(v * .97f, 1 / 2.2f));
                px[o + 2] = (byte)(255 * MathF.Pow(v * .92f, 1 / 2.2f)); px[o + 3] = 255;
            }
        });
        return _rock = new TextureImage { Name = "rock", Source = "generated", Width = w, Height = h, Rgba = px };
    }

    static MeshAsset Stl(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        var b = new MeshBuilder();
        var sub = b.Submesh(new SubMesh { Name = name, Source = name });
        var binary = bytes.Length >= 84 && 84 + 50L * BitConverter.ToUInt32(bytes, 80) == bytes.Length;
        if (binary)
        {
            var n = BitConverter.ToUInt32(bytes, 80);
            for (var i = 0; i < n; i++)
            {
                var o = 84 + i * 50;
                Vector3 R(int k) => new(BitConverter.ToSingle(bytes, o + k), BitConverter.ToSingle(bytes, o + k + 4), BitConverter.ToSingle(bytes, o + k + 8));
                var fn = R(0); var v0 = R(12); var v1 = R(24); var v2 = R(36);
                if (fn.LengthSquared() < 1e-12f) fn = Vector3.Cross(v1 - v0, v2 - v0);
                b.Triangle(b.Vertex(v0, fn), b.Vertex(v1, fn), b.Vertex(v2, fn), sub);
            }
        }
        else
        {
            var text = Encoding.ASCII.GetString(bytes);
            var corners = new List<Vector3>(3); Vector3 fn = default;
            foreach (var raw in text.Split('\n'))
            {
                var p = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0) continue;
                static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (p[0] == "facet" && p.Length >= 5) { fn = new Vector3(F(p[2]), F(p[3]), F(p[4])); corners.Clear(); }
                else if (p[0] == "vertex" && p.Length >= 4) corners.Add(new Vector3(F(p[1]), F(p[2]), F(p[3])));
                else if (p[0] == "endfacet" && corners.Count >= 3)
                {
                    if (fn.LengthSquared() < 1e-12f) fn = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]);
                    b.Triangle(b.Vertex(corners[0], fn), b.Vertex(corners[1], fn), b.Vertex(corners[2], fn), sub);
                }
            }
        }
        var asset = b.Build(name, path, "STL");
        asset.Notes.Add(binary ? "binary STL" : "ASCII STL");
        asset.Normalize(yUp: false);  // STL has no up axis; CAD and printing tools write z up
        return asset;
    }
}
