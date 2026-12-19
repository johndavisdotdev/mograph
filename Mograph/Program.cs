using Avalonia;
using System;

namespace Mograph;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        // the desktop lifetime ends with its own code (0 on a window's close): a command-line run's failure is kept here
        return code != 0 ? code : CommandLineExitCode;
    }

    /// <summary>What a command-line run (a film render) ends with: 0 done, 1 failed.</summary>
    internal static int CommandLineExitCode;

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // The Kerr preview hands Metal-rendered IOSurfaces to the compositor, so prefer the Metal backend on macOS.
            .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software] })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
