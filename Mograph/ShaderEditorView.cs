using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gpui.Avalonia.Editor;
using Gpui.Avalonia.Editor.LanguageServer;

namespace Mograph;

/// <summary>
/// A custom layer's .metal file in the GPUI code editor, with metal-lsp (copied next to the app) for diagnostics,
/// completion and hover. ⌘S saves; the layer reloads and the preview recompiles.
/// </summary>
public sealed class ShaderEditorView : DockPanel
{
    readonly CodeEditor _editor;
    readonly TextBlock _status = new() { Foreground = new SolidColorBrush(Color.Parse("#9a9aa1")), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _title = new() { Foreground = new SolidColorBrush(Color.Parse("#f2f2f4")), FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    string _saved;
    string _lsp = "";

    public string Path { get; }
    /// <summary>Raised after the file is written.</summary>
    public event Action<ShaderEditorView>? Saved;
    public bool IsDirty => _editor.Text != _saved;

    public ShaderEditorView(string path)
    {
        Path = path;
        _saved = File.ReadAllText(path);
        var text = ShaderSupport.WithInclude(_saved);
        var lsp = LanguageServerPath();
        LanguageServerLanguageService? service = null;
        if (lsp is not null)
        {
            // the language server sees the text as a file in its own workspace folder, with the header beside it
            service = new LanguageServerLanguageService(new ProcessLanguageServerLauncher(new LanguageServerCommand(lsp)), System.IO.Path.GetFileName(path))
            {
                WorkspaceFiles = new Dictionary<string, string> { [ShaderSupport.HeaderName] = ShaderSupport.Header },
            };
            service.StatusChanged += (_, e) =>
            {
                _lsp = e.Status switch
                {
                    LanguageServerStatus.Starting => "metal-lsp starting…",
                    LanguageServerStatus.Ready => "metal-lsp ready",
                    LanguageServerStatus.Failed => "metal-lsp failed" + (e.Detail is { } d ? ": " + d : ""),
                    _ => "metal-lsp stopped",
                };
                UpdateStatus();
            };
        }
        else _lsp = "metal-lsp not found next to the app: no diagnostics";

        _editor = new CodeEditor { Language = "metal", Text = text, ShowLineNumbers = true, LanguageService = service };
        _editor.PropertyChanged += (_, e) => { if (e.Property == CodeEditor.TextProperty) UpdateStatus(); };

        var save = new Button { Content = "Save", Padding = new Thickness(10, 3), FontSize = 12 };
        save.Click += (_, _) => Save();
        ToolTip.SetTip(save, "Save (⌘S): the layer reloads and the preview recompiles");
        var revert = new Button { Content = "Revert", Padding = new Thickness(10, 3), FontSize = 12 };
        revert.Click += (_, _) => ReloadFromDisk(force: true);
        var bar = new DockPanel { Margin = new Thickness(10, 6), LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(revert); buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right); DockPanel.SetDock(_title, Avalonia.Controls.Dock.Left);
        _title.Margin = new Thickness(0, 0, 12, 0);
        bar.Children.Add(buttons); bar.Children.Add(_title); bar.Children.Add(_status);
        var top = new Border { Background = new SolidColorBrush(Color.Parse("#19191a")), Child = bar };
        SetDock(top, Avalonia.Controls.Dock.Top);
        Children.Add(top);
        Children.Add(_editor);
        Background = new SolidColorBrush(Color.Parse("#121213"));

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.S && (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control))) { Save(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        _status.Text = text != _saved ? "Added the include the language server needs (the preview ignores it); save to keep it." : "";
        UpdateStatus();
    }

    public string? Message { get; private set; }

    void UpdateStatus()
    {
        _title.Text = System.IO.Path.GetFileName(Path) + (IsDirty ? " •" : "");
        _status.Text = string.Join("  ·  ", new[] { Message, _lsp, _editor.IsNativeEditorAvailable ? null : _editor.UnavailableReason }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(Path, _editor.Text);
            _saved = _editor.Text;
            ShaderSupport.WriteHeaderBeside(Path);
            Message = $"Saved {DateTime.Now:HH:mm:ss}";
            Saved?.Invoke(this);
        }
        catch (Exception ex) { Message = "Could not save: " + ex.Message; }
        UpdateStatus();
    }

    /// <summary>Show the file as it is on disk (after someone else changed it); unsaved edits are kept unless forced.</summary>
    public void ReloadFromDisk(bool force = false)
    {
        if (IsDirty && !force) { Message = "The file changed on disk; Revert to load it."; UpdateStatus(); return; }
        _saved = File.ReadAllText(Path);
        _editor.Text = _saved;
        Message = "Reloaded from disk";
        UpdateStatus();
    }

    /// <summary>A build error from the preview, shown in the bar.</summary>
    public void ShowBuild(string? error)
    {
        Message = error is null ? "Compiled in the preview" : "Preview build failed: " + error.Split('\n').FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))?.Trim();
        UpdateStatus();
    }

    static string? LanguageServerPath()
    {
        var p = System.IO.Path.Combine(AppContext.BaseDirectory, "metal-lsp");
        return File.Exists(p) ? p : new LanguageServerCommand("metal-lsp").Resolve();
    }
}
