using System.Numerics;
using Mograph.Controls.Imaging;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

/// <summary>An environment light's PNG or JPEG decodes with no UI framework running (this test process starts no
/// Avalonia platform), so a headless render shows the picture, not the fallback sky gradient.</summary>
public class EnvironmentMapTests
{
    static float Lin(byte b) { var c = b / 255f; return c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f); }

    [Fact]
    public void PngEnvironment_DecodesWithoutAvalonia()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mograph-env-{Guid.NewGuid():N}.png");
        // two pixels, BGRA: an orange one and a blue one
        byte[] bgra = [20, 140, 230, 255, 200, 90, 10, 255];
        File.WriteAllBytes(path, PngWriter.Encode(bgra, 2, 1));
        try
        {
            var stack = new LayerStack();
            stack.Add(new LightLayer(LightType.Environment) { EnvironmentPath = path });
            var scene = new SceneCompiler().Compile(stack, new KerrCamera(new Vec3(0, -10, 0), 90, 0, 0, 50), 0, false);
            Assert.Equal(2, scene.Env.Length);   // the gradient is 256 × 128
            for (var i = 0; i < 2; i++)
            {
                var want = new Vector3(Lin(bgra[i * 4 + 2]), Lin(bgra[i * 4 + 1]), Lin(bgra[i * 4]));
                Assert.True(Vector3.Distance(want, new Vector3(scene.Env[i].X, scene.Env[i].Y, scene.Env[i].Z)) < 1e-5f,
                    $"texel {i}: {scene.Env[i]} is not {want}");
            }
        }
        finally { File.Delete(path); }
    }
}
