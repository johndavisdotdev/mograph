using System.Globalization;
using System.Numerics;

namespace Mograph.Controls.Layers;

/// <summary>
/// Parses a flattened USDA layer (as <c>usdcat --flatten</c> writes it) into a <see cref="MeshAsset"/>: every visible Mesh
/// with its xformOp stack, GeomSubsets bound to materials as submeshes, UsdPreviewSurface colours, display colour and
/// opacity, and UsdSkel skeletons with their joint influences.
/// </summary>
internal static class UsdaReader
{
    // ── Syntax tree ──────────────────────────────────────────────────────────
    sealed class Prim
    {
        public string Type = "", Name = "", Path = "";
        public Prim? Parent;
        public readonly Dictionary<string, Prop> Props = [];
        public readonly List<Prim> Children = [];
        public readonly Dictionary<string, object?> Meta = [];
    }

    sealed class Prop
    {
        public string Type = "";
        public object? Value;
        public readonly Dictionary<string, object?> Meta = [];
        public List<string> Targets = [];
    }

    sealed record PathRef(string Path);

    // ── Tokenizer ────────────────────────────────────────────────────────────
    enum K { Ident, Number, String, Asset, Path, Punct, End }

    sealed class Lexer(string s)
    {
        int _i;
        public K Kind; public string Text = ""; public double Num;
        public int Line => s.AsSpan(0, Math.Min(_i, s.Length)).Count('\n') + 1;

        public void Next()
        {
            while (_i < s.Length)
            {
                var c = s[_i];
                if (char.IsWhiteSpace(c)) { _i++; continue; }
                if (c == '#') { while (_i < s.Length && s[_i] != '\n') _i++; continue; }
                break;
            }
            if (_i >= s.Length) { Kind = K.End; Text = ""; return; }
            var ch = s[_i];
            if (ch == '"' || ch == '\'')
            {
                if (_i + 2 < s.Length && s[_i + 1] == ch && s[_i + 2] == ch)
                {
                    var end = s.IndexOf(new string(ch, 3), _i + 3, StringComparison.Ordinal);
                    if (end < 0) end = s.Length;
                    Text = s[(_i + 3)..end]; _i = Math.Min(s.Length, end + 3); Kind = K.String; return;
                }
                var sb = new System.Text.StringBuilder(); _i++;
                while (_i < s.Length && s[_i] != ch) { if (s[_i] == '\\' && _i + 1 < s.Length) { _i++; sb.Append(s[_i] switch { 'n' => '\n', 't' => '\t', _ => s[_i] }); } else sb.Append(s[_i]); _i++; }
                _i++; Text = sb.ToString(); Kind = K.String; return;
            }
            if (ch == '@')
            {
                var triple = s.AsSpan(_i).StartsWith("@@@");
                var start = _i + (triple ? 3 : 1);
                var end = s.IndexOf(triple ? "@@@" : "@", start, StringComparison.Ordinal);
                if (end < 0) end = s.Length;
                Text = s[start..end]; _i = Math.Min(s.Length, end + (triple ? 3 : 1)); Kind = K.Asset; return;
            }
            if (ch == '<')
            {
                var end = s.IndexOf('>', _i + 1); if (end < 0) end = s.Length;
                Text = s[(_i + 1)..end]; _i = Math.Min(s.Length, end + 1); Kind = K.Path; return;
            }
            if (char.IsDigit(ch) || ((ch == '-' || ch == '+' || ch == '.') && _i + 1 < s.Length && (char.IsDigit(s[_i + 1]) || s[_i + 1] == '.')))
            {
                var start = _i; _i++;
                while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] is '.' or 'e' or 'E' || ((s[_i] is '-' or '+') && s[_i - 1] is 'e' or 'E'))) _i++;
                Text = s[start.._i]; Num = double.Parse(Text, NumberStyles.Float, CultureInfo.InvariantCulture); Kind = K.Number; return;
            }
            if (char.IsLetter(ch) || ch == '_' || ch == '!')
            {
                var start = _i;
                while (_i < s.Length && (char.IsLetterOrDigit(s[_i]) || s[_i] is '_' or ':' or '.' or '!')) _i++;
                Text = s[start.._i]; Kind = K.Ident;
                if (Text is "inf" or "-inf" or "nan") { Kind = K.Number; Num = Text == "nan" ? double.NaN : double.PositiveInfinity; }
                return;
            }
            if (ch == '-' && _i + 3 < s.Length && s.AsSpan(_i + 1, 3).SequenceEqual("inf")) { _i += 4; Kind = K.Number; Num = double.NegativeInfinity; Text = "-inf"; return; }
            Text = ch.ToString(); Kind = K.Punct; _i++;
        }

        public bool Is(string punct) => Kind == K.Punct && Text == punct;
        public void Expect(string punct) { if (!Is(punct)) throw new InvalidDataException($"USDA line {Line}: expected '{punct}' but found '{Text}'."); Next(); }
    }

    // ── Parser ───────────────────────────────────────────────────────────────
    static readonly HashSet<string> Specifiers = ["def", "over", "class"];
    static readonly HashSet<string> Qualifiers = ["custom", "uniform", "varying", "config", "prepend", "append", "add", "delete", "reorder"];

    static (Dictionary<string, object?> Meta, List<Prim> Roots) Parse(string text)
    {
        var lx = new Lexer(text); lx.Next();
        var meta = new Dictionary<string, object?>();
        if (lx.Is("(")) ParseMeta(lx, meta);
        var roots = new List<Prim>();
        while (lx.Kind != K.End)
        {
            if (lx.Kind == K.Ident && Specifiers.Contains(lx.Text)) roots.Add(ParsePrim(lx, null));
            else lx.Next();
        }
        return (meta, roots);
    }

    static Prim ParsePrim(Lexer lx, Prim? parent)
    {
        var p = new Prim { Parent = parent };
        lx.Next();                                  // specifier
        if (lx.Kind == K.Ident) { p.Type = lx.Text; lx.Next(); }
        if (lx.Kind == K.String) { p.Name = lx.Text; lx.Next(); }
        p.Path = (parent?.Path ?? "") + "/" + p.Name;
        if (lx.Is("(")) ParseMeta(lx, p.Meta);
        lx.Expect("{");
        ParseBody(lx, p);
        lx.Expect("}");
        return p;
    }

    static void ParseBody(Lexer lx, Prim p)
    {
        while (!lx.Is("}") && lx.Kind != K.End)
        {
            if (lx.Kind == K.Ident && Specifiers.Contains(lx.Text)) { p.Children.Add(ParsePrim(lx, p)); continue; }
            if (lx.Kind == K.Ident && lx.Text == "variantSet")
            {
                // a variant set the flattener left in place: read the variants' bodies into the prim (first one wins)
                lx.Next(); if (lx.Kind == K.String) lx.Next(); lx.Expect("="); lx.Expect("{");
                var first = true;
                while (!lx.Is("}") && lx.Kind != K.End)
                {
                    if (lx.Kind == K.String) lx.Next();
                    if (lx.Is("(")) ParseMeta(lx, []);
                    lx.Expect("{");
                    if (first) ParseBody(lx, p); else ParseBody(lx, new Prim { Parent = p, Path = p.Path });
                    lx.Expect("}"); first = false;
                }
                lx.Expect("}"); continue;
            }
            if (lx.Kind != K.Ident) { lx.Next(); continue; }
            ParseProperty(lx, p);
        }
    }

    static void ParseProperty(Lexer lx, Prim p)
    {
        var listOp = false;
        while (lx.Kind == K.Ident && Qualifiers.Contains(lx.Text)) { if (lx.Text is "reorder" or "prepend" or "append" or "add" or "delete") listOp = true; lx.Next(); }
        if (lx.Kind != K.Ident) { lx.Next(); return; }
        var prop = new Prop();
        string name;
        if (lx.Text == "rel")
        {
            lx.Next(); name = lx.Text; lx.Next(); prop.Type = "rel";
            if (lx.Is("="))
            {
                lx.Next();
                var v = ParseValue(lx);
                if (v is PathRef pr) prop.Targets = [pr.Path];
                else if (v is List<object?> list) prop.Targets = list.OfType<PathRef>().Select(x => x.Path).ToList();
            }
        }
        else
        {
            prop.Type = lx.Text; lx.Next();
            if (lx.Is("[")) { lx.Next(); lx.Expect("]"); prop.Type += "[]"; }
            if (lx.Kind is K.Ident or K.String) { name = lx.Text; lx.Next(); }
            else { name = prop.Type; prop.Type = ""; }     // e.g. "reorder nameChildren = …"
            if (lx.Is("=")) { lx.Next(); prop.Value = ParseValue(lx); }
        }
        if (lx.Is("(")) ParseMeta(lx, prop.Meta);
        if (listOp) return;
        if (name.EndsWith(".timeSamples", StringComparison.Ordinal))
        {
            name = name[..^".timeSamples".Length];
            // animated attribute: use its earliest sample unless a default value is also authored
            if (prop.Value is SortedDictionary<double, object?> samples && samples.Count > 0 && !p.Props.ContainsKey(name)) prop.Value = samples.First().Value;
            else return;
        }
        else if (name.EndsWith(".connect", StringComparison.Ordinal))
        {
            if (prop.Value is PathRef c) prop.Targets = [c.Path];
            name = name[..^".connect".Length] + ":connect";
        }
        p.Props[name] = prop;
    }

    static void ParseMeta(Lexer lx, Dictionary<string, object?> into)
    {
        lx.Expect("(");
        while (!lx.Is(")") && lx.Kind != K.End)
        {
            if (lx.Kind == K.String) { into["doc"] = lx.Text; lx.Next(); continue; }
            if (lx.Kind != K.Ident) { lx.Next(); continue; }
            while (lx.Kind == K.Ident && Qualifiers.Contains(lx.Text)) lx.Next();
            var key = lx.Text; lx.Next();
            if (lx.Is("=")) { lx.Next(); into[key] = ParseValue(lx); }
            if (lx.Is(";") || lx.Is(",")) lx.Next();
        }
        lx.Expect(")");
    }

    static object? ParseValue(Lexer lx)
    {
        switch (lx.Kind)
        {
            case K.Number: { var v = lx.Num; lx.Next(); return v; }
            case K.String: { var v = lx.Text; lx.Next(); return v; }
            case K.Asset: { var v = "@" + lx.Text; lx.Next(); return v; }
            case K.Path: { var v = new PathRef(lx.Text); lx.Next(); return v; }
            case K.Ident:
            {
                var t = lx.Text; lx.Next();
                return t switch { "true" => 1.0, "false" => 0.0, "None" => null, _ => t };
            }
        }
        if (lx.Is("("))
        {
            lx.Next();
            var items = new List<object?>(); var numeric = true;
            while (!lx.Is(")") && lx.Kind != K.End) { var v = ParseValue(lx); numeric &= v is double; items.Add(v); if (lx.Is(",")) lx.Next(); }
            lx.Expect(")");
            return numeric ? items.Select(x => (double)x!).ToArray() : items.ToArray();
        }
        if (lx.Is("["))
        {
            lx.Next();
            var list = new List<object?>();
            while (!lx.Is("]") && lx.Kind != K.End) { list.Add(ParseValue(lx)); if (lx.Is(",")) lx.Next(); }
            lx.Expect("]");
            return list;
        }
        if (lx.Is("{"))
        {
            lx.Next();
            if (lx.Kind == K.Number)
            {
                var samples = new SortedDictionary<double, object?>();
                while (!lx.Is("}") && lx.Kind != K.End)
                {
                    var t = lx.Num; lx.Next(); lx.Expect(":");
                    samples[t] = ParseValue(lx);
                    if (lx.Is(",")) lx.Next();
                }
                lx.Expect("}");
                return samples;
            }
            var dict = new Dictionary<string, object?>();
            while (!lx.Is("}") && lx.Kind != K.End)
            {
                if (lx.Kind is not (K.Ident or K.String)) { lx.Next(); continue; }
                lx.Next();                                          // value type
                if (lx.Is("[")) { lx.Next(); lx.Expect("]"); }
                var key = lx.Text; lx.Next();
                if (lx.Is("=")) { lx.Next(); dict[key] = ParseValue(lx); }
                if (lx.Is(",") || lx.Is(";")) lx.Next();
            }
            lx.Expect("}");
            return dict;
        }
        lx.Next();
        return null;
    }

    // ── Value helpers ────────────────────────────────────────────────────────
    static double[]? Nums(object? v) => v switch
    {
        double[] a => a,
        List<object?> l when l.All(x => x is double) => l.Select(x => (double)x!).ToArray(),
        double d => [d],
        _ => null,
    };

    static Vector3[]? Vecs(object? v) => v is List<object?> l ? l.Select(x => x is double[] a && a.Length >= 3 ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : default).ToArray() : null;

    static int[]? Ints(object? v) => Nums(v)?.Select(d => (int)d).ToArray();

    static Matrix4x4? Mat(object? v)
    {
        if (v is not object[] rows || rows.Length != 4 || rows.Any(r => r is not double[] { Length: 4 })) return null;
        var r = rows.Cast<double[]>().ToArray();
        return new Matrix4x4((float)r[0][0], (float)r[0][1], (float)r[0][2], (float)r[0][3], (float)r[1][0], (float)r[1][1], (float)r[1][2], (float)r[1][3],
            (float)r[2][0], (float)r[2][1], (float)r[2][2], (float)r[2][3], (float)r[3][0], (float)r[3][1], (float)r[3][2], (float)r[3][3]);
    }

    static Matrix4x4[]? Mats(object? v) => v is List<object?> l ? l.Select(x => Mat(x) ?? Matrix4x4.Identity).ToArray() : null;

    static string? Str(Prim p, string name) => p.Props.TryGetValue(name, out var pr) ? pr.Value as string : null;

    // ── Transforms ───────────────────────────────────────────────────────────
    const float D2R = MathF.PI / 180;

    static Matrix4x4 LocalTransform(Prim p, out bool reset)
    {
        reset = false;
        if (!p.Props.TryGetValue("xformOpOrder", out var order) || order.Value is not List<object?> ops) return Matrix4x4.Identity;
        var m = Matrix4x4.Identity;
        foreach (var o in ops.OfType<string>())
        {
            if (o == "!resetXformStack!") { reset = true; m = Matrix4x4.Identity; continue; }
            var invert = o.StartsWith("!invert!", StringComparison.Ordinal);
            var name = invert ? o[8..] : o;
            if (!p.Props.TryGetValue(name, out var op)) continue;
            var kind = name.Split(':')[1];
            var a = Nums(op.Value);
            Matrix4x4 t;
            if (kind == "transform") t = Mat(op.Value) ?? Matrix4x4.Identity;
            else if (a is null) continue;
            else t = kind switch
            {
                "translate" => Matrix4x4.CreateTranslation((float)a[0], (float)a[1], (float)a[2]),
                "scale" => a.Length >= 3 ? Matrix4x4.CreateScale((float)a[0], (float)a[1], (float)a[2]) : Matrix4x4.CreateScale((float)a[0]),
                "rotateX" => Matrix4x4.CreateRotationX((float)a[0] * D2R),
                "rotateY" => Matrix4x4.CreateRotationY((float)a[0] * D2R),
                "rotateZ" => Matrix4x4.CreateRotationZ((float)a[0] * D2R),
                "orient" => Matrix4x4.CreateFromQuaternion(new Quaternion((float)a[1], (float)a[2], (float)a[3], (float)a[0])),
                _ when kind.StartsWith("rotate", StringComparison.Ordinal) && kind.Length == 9 => Euler(kind[6..], a),
                _ => Matrix4x4.Identity,
            };
            if (invert && Matrix4x4.Invert(t, out var inv)) t = inv;
            // the first op in the order is the outermost: points go through the last one first
            m = t * m;
        }
        return m;
    }

    /// <summary>rotateXYZ etc.: the first named axis turns first.</summary>
    static Matrix4x4 Euler(string axes, double[] a)
    {
        var m = Matrix4x4.Identity;
        foreach (var ax in axes)
        {
            var i = ax - 'X';
            var r = ax switch { 'X' => Matrix4x4.CreateRotationX((float)a[i] * D2R), 'Y' => Matrix4x4.CreateRotationY((float)a[i] * D2R), _ => Matrix4x4.CreateRotationZ((float)a[i] * D2R) };
            m *= r;
        }
        return m;
    }

    // ── Scene → asset ────────────────────────────────────────────────────────
    public static MeshAsset Read(string text, string path, string name, string format, Func<string, string?>? resolveAsset = null)
    {
        var (meta, roots) = Parse(text);
        var byPath = new Dictionary<string, Prim>();
        var world = new Dictionary<Prim, Matrix4x4>();
        void Index(Prim p, Matrix4x4 parentWorld)
        {
            byPath[p.Path] = p;
            var local = LocalTransform(p, out var reset);
            var w = local * (reset ? Matrix4x4.Identity : parentWorld);
            world[p] = w;
            foreach (var c in p.Children) Index(c, w);
        }
        foreach (var r in roots) Index(r, Matrix4x4.Identity);

        var b = new MeshBuilder();
        var notes = new List<string>();
        var skeletons = new Dictionary<string, (int Offset, string[] Tokens)>();

        (int Offset, string[] Tokens)? Skeleton(string skelPath)
        {
            if (skeletons.TryGetValue(skelPath, out var known)) return known;
            if (!byPath.TryGetValue(skelPath, out var sk) || sk.Type != "Skeleton") return null;
            var tokens = (sk.Props.GetValueOrDefault("joints")?.Value as List<object?>)?.OfType<string>().ToArray() ?? [];
            var bind = Mats(sk.Props.GetValueOrDefault("bindTransforms")?.Value) ?? [];
            var rest = Mats(sk.Props.GetValueOrDefault("restTransforms")?.Value);
            var offset = b.Joints.Count;
            var skelWorld = world[sk];
            var indexOf = new Dictionary<string, int>();
            for (var i = 0; i < tokens.Length; i++)
            {
                var bindI = i < bind.Length ? bind[i] : Matrix4x4.Identity;
                Matrix4x4.Invert(bindI, out var inv);
                var slash = tokens[i].LastIndexOf('/');
                var parentToken = slash > 0 ? tokens[i][..slash] : null;
                var parent = parentToken is not null && indexOf.TryGetValue(parentToken, out var pi) ? pi : -1;
                // without rest transforms, derive the locals from the bind pose
                Matrix4x4 local;
                if (rest is not null && i < rest.Length) local = rest[i];
                else if (parent >= 0) { Matrix4x4.Invert(parent - offset < bind.Length ? bind[parent - offset] : Matrix4x4.Identity, out var pinv); local = bindI * pinv; }
                else local = bindI;
                b.Joints.Add(new Joint
                {
                    Name = tokens[i][(slash + 1)..], Path = sk.Path + ":" + tokens[i], Rest = local, InverseBind = inv,
                    Parent = parent, ParentBase = skelWorld,
                });
                indexOf[tokens[i]] = b.Joints.Count - 1;
            }
            notes.Add($"skeleton {sk.Path} ({tokens.Length} joints)");
            return skeletons[skelPath] = (offset, tokens);
        }

        SubMesh MaterialFor(Prim prim, string subName, Prim mesh)
        {
            var s = new SubMesh { Name = subName, Source = prim.Path };
            // display colour and opacity as the fallback
            if (Vecs(mesh.Props.GetValueOrDefault("primvars:displayColor")?.Value) is { Length: > 0 } dc) s.BaseColor = dc[0];
            if (Nums(mesh.Props.GetValueOrDefault("primvars:displayOpacity")?.Value) is { Length: > 0 } dop) s.Opacity = (float)dop[0];
            var target = prim.Props.GetValueOrDefault("material:binding")?.Targets.FirstOrDefault();
            for (var up = prim.Parent; target is null && up is not null; up = up.Parent)   // bindings inherit down the hierarchy
                target = up.Props.GetValueOrDefault("material:binding")?.Targets.FirstOrDefault();
            if (target is null || !byPath.TryGetValue(target, out var mat)) return s;
            s.Material = mat.Name;
            var shader = Descendants(mat).FirstOrDefault(x => x.Type == "Shader" && Str(x, "info:id") == "UsdPreviewSurface");
            if (shader is null) return s;
            if (Nums(shader.Props.GetValueOrDefault("inputs:diffuseColor")?.Value) is { Length: >= 3 } c) s.BaseColor = new Vector3((float)c[0], (float)c[1], (float)c[2]);
            if (Nums(shader.Props.GetValueOrDefault("inputs:emissiveColor")?.Value) is { Length: >= 3 } e) s.Emission = new Vector3((float)e[0], (float)e[1], (float)e[2]);
            if (Nums(shader.Props.GetValueOrDefault("inputs:opacity")?.Value) is { Length: >= 1 } o) s.Opacity = (float)o[0];
            if (Nums(shader.Props.GetValueOrDefault("inputs:roughness")?.Value) is { Length: >= 1 } r) s.Roughness = (float)r[0];
            if (Nums(shader.Props.GetValueOrDefault("inputs:metallic")?.Value) is { Length: >= 1 } m) s.Metallic = (float)m[0];
            if (Nums(shader.Props.GetValueOrDefault("inputs:opacityThreshold")?.Value) is { Length: >= 1 } th && th[0] > 0) s.AlphaCutoff = (float)th[0];
            // UsdUVTexture inputs replace the constant (scale and bias are left at their defaults)
            if (Conn(shader, "diffuseColor") is { IsSet: true } dt) { s.BaseColorMap = dt; s.BaseColor = Vector3.One; }
            if (Conn(shader, "opacity") is { IsSet: true } ot) { s.OpacityMap = ot; s.Opacity = 1; }
            if (Conn(shader, "roughness") is { IsSet: true } rt) { s.RoughnessMap = rt; s.Roughness = 1; }
            if (Conn(shader, "metallic") is { IsSet: true } mt) { s.MetallicMap = mt; s.Metallic = 1; }
            if (Conn(shader, "emissiveColor") is { IsSet: true } et) { s.EmissionMap = et; if (s.Emission == default) s.Emission = Vector3.One; }
            return s;
        }

        TexSlot Conn(Prim shader, string input)
        {
            var t = shader.Props.GetValueOrDefault($"inputs:{input}:connect")?.Targets.FirstOrDefault();
            if (t is null) return TexSlot.None;
            var cut = t.LastIndexOf(".outputs:", StringComparison.Ordinal);
            if (cut < 0 || !byPath.TryGetValue(t[..cut], out var tex) || Str(tex, "info:id") != "UsdUVTexture") return TexSlot.None;
            var file = Str(tex, "inputs:file");
            if (file is null || !file.StartsWith('@')) return TexSlot.None;
            var asset = file[1..];
            var idx = b.Texture(asset, () => (resolveAsset?.Invoke(asset) ?? (File.Exists(asset) ? asset : null)) is { } f
                ? TextureDecoder.FromFile(f) : throw new FileNotFoundException("not found"), notes);
            if (idx < 0) return TexSlot.None;
            return new TexSlot(idx, t[(cut + 9)..] switch { "r" => 0, "g" => 1, "b" => 2, "a" => 3, _ => TexSlot.Rgb });
        }

        var meshCount = 0; var skipped = 0;
        foreach (var mesh in roots.SelectMany(Descendants).Where(x => x.Type == "Mesh"))
        {
            if (Hidden(mesh)) { skipped++; continue; }
            var pts = Vecs(mesh.Props.GetValueOrDefault("points")?.Value);
            var counts = Ints(mesh.Props.GetValueOrDefault("faceVertexCounts")?.Value);
            var fvi = Ints(mesh.Props.GetValueOrDefault("faceVertexIndices")?.Value);
            if (pts is null || counts is null || fvi is null || pts.Length == 0) continue;
            meshCount++;

            // normals: primvars:normals wins over normals; either may be indexed
            var nProp = mesh.Props.GetValueOrDefault("primvars:normals") ?? mesh.Props.GetValueOrDefault("normals");
            var normals = Vecs(nProp?.Value);
            var nIdx = mesh.Props.ContainsKey("primvars:normals") ? Ints(mesh.Props.GetValueOrDefault("primvars:normals:indices")?.Value) : null;
            var nInterp = nProp?.Meta.GetValueOrDefault("interpolation") as string ?? (normals is not null && normals.Length == pts.Length ? "vertex" : "faceVarying");
            Vector3 NormalAt(int index) { if (normals is null) return default; if (nIdx is not null) index = index < nIdx.Length ? nIdx[index] : 0; return index >= 0 && index < normals.Length ? normals[index] : default; }

            // texture coordinates: primvars:st, else the first texCoord2f primvar
            var stProp = mesh.Props.GetValueOrDefault("primvars:st")
                ?? mesh.Props.Where(kv => kv.Key.StartsWith("primvars:", StringComparison.Ordinal) && !kv.Key.EndsWith(":indices", StringComparison.Ordinal) && kv.Value.Type.StartsWith("texCoord2", StringComparison.Ordinal)).Select(kv => kv.Value).FirstOrDefault();
            var stName = stProp is null ? null : mesh.Props.First(kv => kv.Value == stProp).Key;
            var stNums = stProp?.Value is List<object?> stl && stl.All(x => x is double[]) ? stl.SelectMany(x => ((double[])x!).Take(2)).ToArray() : Nums(stProp?.Value);
            var stIdx = stName is null ? null : Ints(mesh.Props.GetValueOrDefault(stName + ":indices")?.Value);
            var stInterp = stProp?.Meta.GetValueOrDefault("interpolation") as string ?? (stNums is not null && stNums.Length / 2 == pts.Length ? "vertex" : "faceVarying");
            Vector2? UvAt(int index)
            {
                if (stNums is null) return null;
                if (stIdx is not null) index = index < stIdx.Length ? stIdx[index] : 0;
                return index >= 0 && index * 2 + 1 < stNums.Length ? new Vector2((float)stNums[index * 2], 1 - (float)stNums[index * 2 + 1]) : Vector2.Zero;   // to v-down
            }

            // skinning
            int[]? jIdx = null; float[]? jW = null; var elem = 0; var constantSkin = false; int[]? jointMap = null; Matrix4x4 geomBind = Matrix4x4.Identity;
            string? skelPath = mesh.Props.GetValueOrDefault("skel:skeleton")?.Targets.FirstOrDefault();
            for (var up = mesh.Parent; skelPath is null && up is not null; up = up.Parent) skelPath = up.Props.GetValueOrDefault("skel:skeleton")?.Targets.FirstOrDefault();
            if (skelPath is not null && mesh.Props.TryGetValue("primvars:skel:jointIndices", out var ji) && Skeleton(skelPath) is { } skel)
            {
                jIdx = Ints(ji.Value); jW = Nums(mesh.Props.GetValueOrDefault("primvars:skel:jointWeights")?.Value)?.Select(d => (float)d).ToArray();
                elem = ji.Meta.GetValueOrDefault("elementSize") is double es ? (int)es : 1;
                constantSkin = ji.Meta.GetValueOrDefault("interpolation") as string == "constant";
                geomBind = Mat(mesh.Props.GetValueOrDefault("primvars:skel:geomBindTransform")?.Value) ?? Matrix4x4.Identity;
                var tokens = skel.Tokens;
                var local = (mesh.Props.GetValueOrDefault("skel:joints")?.Value as List<object?>)?.OfType<string>().ToArray();
                jointMap = (local ?? tokens).Select(t => { var i = Array.IndexOf(tokens, t); return i < 0 ? skel.Offset : skel.Offset + i; }).ToArray();
                if (jW is null || jIdx is null) { jIdx = null; jointMap = null; }
                else b.HasSkin = true;
            }
            var skinned = jointMap is not null;
            var w = world[mesh];
            var flip = Str(mesh, "orientation") == "leftHanded";
            if (!skinned && w.GetDeterminant() < 0) flip = !flip;

            // per-face submesh: GeomSubsets in the materialBind family, the rest on the mesh's own material
            var faceSub = new int[counts.Length];
            var own = -1;
            var subsets = mesh.Children.Where(c => c.Type == "GeomSubset" && (Str(c, "familyName") ?? "materialBind") == "materialBind" && (Str(c, "elementType") ?? "face") == "face").ToList();
            for (var f = 0; f < faceSub.Length; f++) faceSub[f] = -1;
            foreach (var gs in subsets)
            {
                var sub = b.Submesh(MaterialFor(gs, $"{mesh.Name} · {gs.Name}", mesh));
                foreach (var f in Ints(gs.Props.GetValueOrDefault("indices")?.Value) ?? []) if (f >= 0 && f < faceSub.Length) faceSub[f] = sub;
            }
            if (faceSub.Any(s => s < 0)) own = b.Submesh(MaterialFor(mesh, mesh.Name, mesh));

            // vertices: one per point, or per face corner when normals vary per face
            var perCorner = nInterp is "faceVarying" or "uniform" || (stNums is not null && stInterp is "faceVarying" or "uniform");
            var pointVertex = new int[pts.Length]; Array.Fill(pointVertex, -1);
            var jj = new int[Math.Max(1, elem)]; var ww = new float[Math.Max(1, elem)];
            int MakeVertex(int pi, Vector3 n, Vector2? uv)
            {
                var p = pts[pi];
                if (skinned)
                {
                    p = Vector3.Transform(p, geomBind); n = Vector3.TransformNormal(n, geomBind);
                    var o = constantSkin ? 0 : pi * elem;
                    for (var k = 0; k < elem; k++)
                    {
                        var li = o + k < jIdx!.Length ? jIdx[o + k] : 0;
                        jj[k] = jointMap![Math.Clamp(li, 0, jointMap.Length - 1)]; ww[k] = o + k < jW!.Length ? jW[o + k] : 0;
                    }
                    return b.Vertex(p, n, uv, jj.AsSpan(0, elem), ww.AsSpan(0, elem));
                }
                return b.Vertex(Vector3.Transform(p, w), Vector3.TransformNormal(n, w), uv);
            }
            var corner = 0; var poly = new List<int>();
            for (var f = 0; f < counts.Length; f++)
            {
                poly.Clear();
                for (var c = 0; c < counts[f]; c++, corner++)
                {
                    if (corner >= fvi.Length) break;
                    var pi = fvi[corner]; if (pi < 0 || pi >= pts.Length) continue;
                    var uv = stInterp switch { "vertex" or "varying" => UvAt(pi), "uniform" => UvAt(f), "constant" => UvAt(0), _ => UvAt(corner) };
                    var nn = nInterp switch { "uniform" => NormalAt(f), "constant" => NormalAt(0), "faceVarying" => NormalAt(corner), _ => NormalAt(pi) };
                    if (perCorner) poly.Add(MakeVertex(pi, nn, uv));
                    else poly.Add(pointVertex[pi] >= 0 ? pointVertex[pi] : pointVertex[pi] = MakeVertex(pi, nn, uv));
                }
                if (flip) poly.Reverse();
                b.Polygon(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(poly), faceSub[f] >= 0 ? faceSub[f] : own);
            }
        }

        var asset = b.Build(name, path, format);
        asset.Notes.Add($"{meshCount} meshes{(skipped > 0 ? $" ({skipped} invisible, guide or proxy skipped)" : "")}, {asset.Submeshes.Count} submeshes");
        asset.Notes.AddRange(notes);
        if (asset.Textures.Count > 0) asset.Notes.Add($"{asset.Textures.Count} texture(s): {string.Join(", ", asset.Textures.Select(t => $"{t.Name} {t.Width}×{t.Height}"))}");
        asset.Normalize(yUp: (meta.GetValueOrDefault("upAxis") as string ?? "Y") == "Y");
        return asset;
    }

    static bool Hidden(Prim p)
    {
        for (var q = p; q is not null; q = q.Parent)
        {
            if (Str(q, "visibility") == "invisible" || Str(q, "purpose") is "guide" or "proxy") return true;
            if (q.Meta.GetValueOrDefault("active") is 0.0) return true;
        }
        return false;
    }

    static IEnumerable<Prim> Descendants(Prim p) { yield return p; foreach (var c in p.Children) foreach (var d in Descendants(c)) yield return d; }
}
