using Mograph.Controls.Layers;

namespace Mograph;

/// <summary>
/// What a custom layer's .metal file needs to compile on its own, for the editor's language server (metal-lsp runs
/// <c>xcrun metal</c> on the file). The preview splices the file into its ray tracer, where these declarations already
/// exist; there the include is skipped because the compiler cannot find the header (<c>__has_include</c> is false).
/// </summary>
public static class ShaderSupport
{
    public const string HeaderName = "mograph_layers.h";

    public const string IncludeLines = """
#if __has_include("mograph_layers.h")
#include "mograph_layers.h" // for the editor's language server only; the preview skips it
#endif

""";

    /// <summary>The declarations the preview gives custom layers, copied from Kerr.metal.</summary>
    public const string Header = """
// Declarations Mograph gives custom shader layers, so a layer's .metal file compiles on its own in an editor.
// The preview compiles the layer inside its own ray tracer, which defines all of these; it never reads this file.
#pragma once
#include <metal_stdlib>
using namespace metal;

/// What a custom layer's volume(...) sees at each step of a ray traced back from the camera.
/// x: the point (x, y, z); dir: the way the ray runs (towards its source); dl: the step length;
/// r: the distance from the origin; time: film seconds × disk rate; camera: the camera position; uv: the pixel (−1…1).
struct VolumeIn { float3 x; float3 dir; float dl; float r; float time; float3 camera; float2 uv; };
/// What a custom layer's screen(...) sees: normalised and pixel coordinates, resolution, time, and the image under it.
struct ScreenIn { float2 uv; float2 px; float2 res; float time; float4 color; };
/// A light ray traced back from the camera, as a spacetime layer's trace(...) moves it. x: position; p: covariant
/// spatial momentum, scaled so p_T = −1; T: coordinate time; E: the photon's energy for the camera; sheet: > 0 in our
/// universe; n: steps taken; open: 1 if a ray still going at the step limit may show the background; aux: the
/// spacetime's own; time: film seconds; camera: where the ray started.
struct Ray { float3 x; float3 p; float T; float E; float sheet; int n; float open; float4 aux; float time; float3 camera; };

static float h13(float3 p) { p = fract(p * .1031f); p += dot(p, p.zyx + 31.32f); return fract((p.x + p.y) * p.z); }
static float3 h33(float3 p) { p = fract(p * float3(.1031f, .1030f, .0973f)); p += dot(p, p.yxz + 33.33f); return fract((p.xxy + p.yxx) * p.zyx); }
static float vnoise(float3 p) {
    float3 i = floor(p), f = fract(p); f = f * f * (3.f - 2.f * f);
    return mix(mix(mix(h13(i), h13(i + float3(1, 0, 0)), f.x), mix(h13(i + float3(0, 1, 0)), h13(i + float3(1, 1, 0)), f.x), f.y),
               mix(mix(h13(i + float3(0, 0, 1)), h13(i + float3(1, 0, 1)), f.x), mix(h13(i + float3(0, 1, 1)), h13(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
static float fbm(float3 p) { return .5f * vnoise(p) + .3f * vnoise(p * 2.07f) + .2f * vnoise(p * 4.13f); }

// Blackbody colour (Helland's fit), squared to approximate linear light.
static float3 blackbody(float T) {
    T = clamp(T, 1000.f, 40000.f) / 100.f;
    float3 c;
    c.r = T <= 66.f ? 1.f : clamp(1.292936f * pow(T - 60.f, -.1332047f), 0.f, 1.f);
    c.g = T <= 66.f ? clamp(.3900816f * log(T) - .6318414f, 0.f, 1.f) : clamp(1.1298909f * pow(T - 60.f, -.0755148f), 0.f, 1.f);
    c.b = T >= 66.f ? 1.f : (T <= 19.f ? 0.f : clamp(.5432068f * log(T - 10.f) - 1.1962541f, 0.f, 1.f));
    return c * c;
}

""";

    public static bool HasInclude(string source) => source.Contains(HeaderName, StringComparison.Ordinal);

    /// <summary>The source with the guarded include at the top, after any leading comment block.</summary>
    public static string WithInclude(string source)
    {
        if (HasInclude(source)) return source;
        var lines = source.Split('\n').ToList();
        var at = 0;
        while (at < lines.Count && (lines[at].TrimStart().StartsWith("//", StringComparison.Ordinal) || lines[at].Trim().Length == 0)) at++;
        // keep the header comment, then a blank line, then the include
        while (at > 0 && lines[at - 1].Trim().Length == 0) at--;
        var head = string.Join('\n', lines.Take(at));
        var rest = string.Join('\n', lines.Skip(at)).TrimStart('\n');
        return (head.Length > 0 ? head + "\n\n" : "") + IncludeLines + rest;
    }

    /// <summary>Write the header next to a shader so other editors find it too (only when missing or stale).</summary>
    public static void WriteHeaderBeside(string shaderPath)
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shaderPath))!, HeaderName);
            if (!File.Exists(path) || File.ReadAllText(path) != Header) File.WriteAllText(path, Header);
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The template for new shaders, with the include in place.</summary>
    public static string Template => WithInclude(CustomShaderTemplate.Source);
}
