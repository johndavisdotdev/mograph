using Avalonia.Platform.Storage;

namespace Mograph;

// Loading the soundtrack: from the "Load music…" picker or by dropping a file on the timeline.
public partial class MainWindow
{
    static FilePickerFileType AudioFileType => new("Audio")
    {
        Patterns = AudioDecoder.Patterns,
        AppleUniformTypeIdentifiers = ["public.audio"],
        MimeTypes = ["audio/*"],
    };

    AudioPlayer? _player;
    string? _musicPath;
    double _lastTimelineTime;

    void SetupAudioDrop()
    {
        Timeline.FilesDropped += OnTimelineFilesDropped;
        // the soundtrack follows the timeline: play/pause with it, jump when the playhead jumps (a scrub or a loop)
        Timeline.PropertyChanged += (_, e) =>
        {
            if (_player is null) return;
            if (e.Property == Mograph.Controls.Timeline.TimelineView.IsPlayingProperty)
            {
                if (Timeline.IsPlaying) _player.Play(Timeline.Time); else _player.Stop();
            }
            else if (e.Property == Mograph.Controls.Timeline.TimelineView.TimeProperty)
            {
                var t = Timeline.Time;
                if (Timeline.IsPlaying && Math.Abs(_player.Position - t) > 0.12) _player.Play(t);
                _lastTimelineTime = t;
            }
        };
        Closing += (_, _) => { _player?.Dispose(); _player = null; };
    }

    async void OnTimelineFilesDropped(IReadOnlyList<string> paths, string? trackId)
    {
        if (paths.Count == 0) return;
        var audio = paths.FirstOrDefault(AudioDecoder.IsSupported);
        if (audio is null)
        {
            var names = string.Join(", ", paths.Take(3).Select(Path.GetFileName));
            SetStatus($"Cannot use {names} as the soundtrack: drop an audio file ({AudioDecoder.ExtensionList}).");
            return;
        }
        await LoadMusicPath(audio);
    }

    /// <summary>The picked file, read from its local path or copied to a temporary one when the picker gives no path.</summary>
    async Task LoadMusicFile(IStorageFile file)
    {
        if (!AudioDecoder.IsSupported(file.Name))
        {
            SetStatus($"{file.Name} is not a supported audio file (use {AudioDecoder.ExtensionList}).");
            return;
        }
        if (file.TryGetLocalPath() is { } local) { await LoadMusicPath(local); return; }
        var temp = Path.Combine(Path.GetTempPath(), $"mograph-pick-{Guid.NewGuid():N}{Path.GetExtension(file.Name)}");
        try
        {
            await using (var src = await file.OpenReadAsync())
            await using (var dst = File.Create(temp)) await src.CopyToAsync(dst);
            await LoadMusicPath(temp, file.Name);
        }
        catch (Exception ex) { SetStatus("Could not read that audio: " + ex.Message); }
        finally { try { File.Delete(temp); } catch { } }
    }

    /// <summary>Decode a soundtrack and put it on the Music track. An unreadable file leaves the current music alone.</summary>
    async Task LoadMusicPath(string path, string? displayName = null)
    {
        var name = displayName ?? Path.GetFileName(path);
        if (!AudioDecoder.IsSupported(name))
        {
            SetStatus($"{name} is not a supported audio file (use {AudioDecoder.ExtensionList}).");
            return;
        }
        SetStatus($"Decoding {name}…");
        try
        {
            var decoded = await Task.Run(() => AudioDecoder.Decode(path));
            _music = (decoded.Peaks, decoded.Seconds, Path.GetFileNameWithoutExtension(name));
            _player?.Dispose();
            _player = AudioPlayer.TryCreate(decoded);
            _musicPath = displayName is null ? Path.GetFullPath(path) : null;   // a temporary copy is not worth remembering
            RebuildTimeline();
            if (Timeline.IsPlaying) _player?.Play(Timeline.Time);
            SetStatus($"Loaded {name} ({decoded.Seconds:0.0} s){(_player is null ? " — playback is not available for this file" : "")}.");
        }
        catch (Exception ex) { SetStatus("Could not read that audio: " + ex.Message); }
    }
}
