using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace Mograph;

/// <summary>A dock tab that shows an existing control.</summary>
public sealed class ViewTool : Tool { public required Control View { get; init; } }
/// <summary>The dock's document: the viewport.</summary>
public sealed class ViewDocument : Document { public required Control View { get; init; } }

public partial class MainWindow
{
    ToolDock _rightDock = null!;
    ViewTool _layersTool = null!, _inspectorTool = null!, _sceneTool = null!, _assistantTool = null!;
    Factory _dockFactory = null!;
    DocumentDock _documentDock = null!;

    /// <summary>
    /// The window's layout: the viewport fills the middle; on the right, Layers (with the Assistant) sits above the
    /// Inspector (with the camera and render settings, Scene), so a layer list and its inspector are open together.
    /// Every panel can be dragged, re-tabbed or floated.
    /// </summary>
    void BuildDock()
    {
        var parts = new Control[] { Viewport, ScenePanel, LayersView, InspectorView };
        foreach (var c in parts) Parts.Children.Remove(c);

        var factory = _dockFactory = new Factory();
        var viewport = new ViewDocument { Id = "Viewport", Title = "Viewport", View = Viewport, CanClose = false, CanFloat = false, CanPin = false };
        _layersTool = new ViewTool { Id = "Layers", Title = "Layers", View = LayersView, CanClose = false };
        _inspectorTool = new ViewTool { Id = "Inspector", Title = "Inspector", View = InspectorView, CanClose = false };
        _sceneTool = new ViewTool { Id = "Scene", Title = "Scene", View = ScenePanel, CanClose = false };
        _assistantTool = new ViewTool { Id = "Assistant", Title = "Assistant", View = CreateAgentPanel(), CanClose = false };

        var documents = _documentDock = new DocumentDock
        {
            Id = "Documents", IsCollapsable = false, CanCreateDocument = false, Proportion = double.NaN,
            VisibleDockables = factory.CreateList<IDockable>(viewport), ActiveDockable = viewport,
        };
        _rightDock = new ToolDock
        {
            Id = "LayersDock", Alignment = Alignment.Right, Proportion = 0.45,
            VisibleDockables = factory.CreateList<IDockable>(_layersTool, _assistantTool), ActiveDockable = _layersTool,
        };
        var sceneDock = new ToolDock
        {
            Id = "SceneDock", Alignment = Alignment.Right, Proportion = 0.55,
            VisibleDockables = factory.CreateList<IDockable>(_inspectorTool, _sceneTool), ActiveDockable = _inspectorTool,
        };
        var right = new ProportionalDock
        {
            Id = "Right", Orientation = Orientation.Vertical, Proportion = 0.24,
            VisibleDockables = factory.CreateList<IDockable>(_rightDock, new ProportionalDockSplitter(), sceneDock),
        };
        var main = new ProportionalDock
        {
            Id = "Main", Orientation = Orientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(documents, new ProportionalDockSplitter(), right),
        };
        var root = factory.CreateRootDock();
        root.VisibleDockables = factory.CreateList<IDockable>(main);
        root.DefaultDockable = main; root.ActiveDockable = main;
        factory.InitLayout(root);

        var dock = new DockControl { Factory = factory, Layout = root, InitializeFactory = true, InitializeLayout = false };
        // the dock's models carry the controls themselves; a control has one parent, so release it before re-hosting
        dock.DataTemplates.Add(new FuncDataTemplate<ViewTool>((t, _) => Rehost(t.View), supportsRecycling: false));
        dock.DataTemplates.Add(new FuncDataTemplate<ViewDocument>((d, _) => Rehost(d.View), supportsRecycling: false));
        DockHost.Content = dock;
    }

    static Control Rehost(Control view)
    {
        switch (view.Parent)
        {
            case ContentPresenter cp: cp.Content = null; break;
            case ContentControl cc: cc.Content = null; break;
            case Panel p: p.Children.Remove(view); break;
        }
        return view;
    }

    /// <summary>Bring the Inspector tab to the front of its dock.</summary>
    void ShowInspector() => ShowTool(_inspectorTool);
    void ShowLayers() => ShowTool(_layersTool);
    void ShowAgentPanel() => ShowTool(_assistantTool);

    static void ShowTool(ViewTool tool)
    {
        if (tool.Owner is IDock owner && tool.Factory is { } f) { f.SetActiveDockable(tool); f.SetFocusedDockable(owner, tool); }
    }
}
