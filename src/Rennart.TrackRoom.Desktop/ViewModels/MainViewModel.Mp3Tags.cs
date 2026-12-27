using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private readonly IAudioTagReader? _tagReader;
    private readonly Dictionary<Guid, CachedMp3Text> _mp3TextCache = [];
    private Mp3TextMetadata _mp3Text = Mp3TextMetadata.Empty;
    private string _mp3InspectorStatus = "Select one available MP3 to view text fields.";
    private int _mp3TextRequestVersion;

    public string Mp3Title => Mp3Text.Title;
    public string Mp3Artist => Mp3Text.Artist;
    public string Mp3Album => Mp3Text.Album;
    public string Mp3Genre => Mp3Text.Genre;
    public string Mp3Comments => Mp3Text.Comments;
    public string Mp3InspectorStatus { get => _mp3InspectorStatus; private set => SetProperty(ref _mp3InspectorStatus, value); }

    private Mp3TextMetadata Mp3Text
    {
        get => _mp3Text;
        set
        {
            if (!SetProperty(ref _mp3Text, value)) return;
            OnPropertyChanged(nameof(Mp3Title));
            OnPropertyChanged(nameof(Mp3Artist));
            OnPropertyChanged(nameof(Mp3Album));
            OnPropertyChanged(nameof(Mp3Genre));
            OnPropertyChanged(nameof(Mp3Comments));
        }
    }

    private void LoadMp3TextForSelection()
    {
        var version = ++_mp3TextRequestVersion;
        Mp3Text = Mp3TextMetadata.Empty;
        if (SelectedTracks.Count != 1 || SelectedTracks[0].IsMissing
            || !SelectedTracks[0].Record.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            || _tagReader is null)
        {
            Mp3InspectorStatus = "Select one available MP3 to view text fields.";
            return;
        }

        var track = SelectedTracks[0].Record;
        if (_mp3TextCache.TryGetValue(track.Id, out var cached)
            && cached.Path == track.FullPath && cached.Size == track.Size && cached.Ticks == track.DateModified.Ticks)
        {
            Mp3Text = cached.Text;
            Mp3InspectorStatus = string.Empty;
            return;
        }

        Mp3InspectorStatus = "Reading MP3 text…";
        _ = LoadMp3TextAsync(track, version);
    }

    private async Task LoadMp3TextAsync(Core.Models.TrackRecord track, int version)
    {
        try
        {
            var text = await Task.Run(() => _tagReader!.ReadMp3Text(track.FullPath)).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != _mp3TextRequestVersion || SelectedTracks.Count != 1 || SelectedTracks[0].Id != track.Id) return;
                if (_mp3TextCache.Count >= 32) _mp3TextCache.Clear();
                _mp3TextCache[track.Id] = new CachedMp3Text(track.FullPath, track.Size, track.DateModified.Ticks, text);
                Mp3Text = text;
                Mp3InspectorStatus = string.Empty;
            });
        }
        catch (Exception ex)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != _mp3TextRequestVersion) return;
                Mp3Text = Mp3TextMetadata.Empty;
                Mp3InspectorStatus = "MP3 text could not be read: " + ex.Message;
            });
        }
    }

    private void ClearMp3Text()
    {
        _mp3TextRequestVersion++;
        _mp3TextCache.Clear();
        Mp3Text = Mp3TextMetadata.Empty;
        Mp3InspectorStatus = "Select one available MP3 to view text fields.";
    }

    private sealed record CachedMp3Text(string Path, long Size, long Ticks, Mp3TextMetadata Text);
}
