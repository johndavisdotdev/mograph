using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Mograph.Controls.Preview;

namespace Mograph;

// The engine's clocks need the animation: the camera's path (its velocity, its proper time, and which horizons and
// rings it has crossed) and every mesh's past positions (what each ray sees of it is where it was when the light left).
public partial class MainWindow
{
    void SetupGravity()
    {
        // the camera's path (CameraAt) and the meshes' past positions (TransformAt) are wired by SceneSimulation
        void Speed() => LightSpeedText.Text = $"{Preview.LightSpeed:0.#} units/s";
        Speed();
        Preview.PropertyChanged += (_, e) => { if (e.Property == KerrPreview.LightSpeedProperty) Speed(); };
        RenderFrameButton.Click += async (_, _) => await RenderFrame();
    }

    async Task RenderFrame(string? path = null)
    {
        if (path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the rendered frame", SuggestedFileName = $"frame_{(int)Math.Round(Timeline.Time * Fps):00000}.png", DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
            });
            path = file?.TryGetLocalPath();
            if (path is null) return;
        }
        RenderFrameButton.IsEnabled = false;
        try
        {
            var (png, w, h, _) = await Preview.RenderFinalAsync();
            await File.WriteAllBytesAsync(path, png);
            Console.Error.WriteLine($"[mograph] rendered {w}×{h} to {path}");
        }
        catch (Exception ex) { Console.Error.WriteLine("[mograph] render failed: " + ex.Message); }
        finally { RenderFrameButton.IsEnabled = true; }
    }
}
