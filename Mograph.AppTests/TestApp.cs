using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Mograph.AppTests.TestApp))]

namespace Mograph.AppTests;

/// <summary>The app's own Application (styles, themes, fonts) on the headless platform: windows are created and laid
/// out in memory and never shown.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Mograph.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();
}
