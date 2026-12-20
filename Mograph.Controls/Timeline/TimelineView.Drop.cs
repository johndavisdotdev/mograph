using Avalonia;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Mograph.Controls.Timeline;

// Files dragged in from Finder: the control accepts any local file and reports the track under the drop;
// the host decides what it can use (the soundtrack loader takes audio files).
public partial class TimelineView
{
    /// <summary>Local files were dropped on the timeline: their paths, and the id of the track the drop landed on
    /// (null over the ruler, the bands or empty space below the last track).</summary>
    public event Action<IReadOnlyList<string>, string?>? FilesDropped;

    void SetupFileDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
    }

    void OnFileDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnFileDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File) || e.DataTransfer.TryGetFiles() is not { } items) return;
        var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0) return;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
        FilesDropped?.Invoke(paths, TrackIdAt(e.GetPosition(this)));
    }

    /// <summary>The track whose lane (or header) is under <paramref name="p"/>, in control coordinates.</summary>
    string? TrackIdAt(Point p) => p.Y < LanesTop ? null : _layout.LaneAtY(p.Y - LanesTop + _scrollTop)?.Track.Id;
}
