using Avalonia.Threading;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private bool _naturalEnded;
    private bool _isSeeking;

    public void PlayTrack(TrackRowViewModel row)
    {
        // Starting another row must not silently disable sequential playback.
        PlayTrackCore(row);
    }

    private bool PlayTrackCore(TrackRowViewModel row)
    {
        if (row.IsMissing)
        {
            StatusText = "A missing file cannot be played. Use Locate File first.";
            return false;
        }
        try
        {
            _naturalEnded = false;
            _isSeeking = false;
            _player.Play(row.Record.FullPath);
            PlayerTrack = row.Record;
            PlayerDuration = Math.Max(_player.Duration.TotalSeconds, row.Record.DurationSeconds);
            PlayerPosition = 0;
            PlayerWaveform = WaveformData.Empty;
            if (!TrackMedia.IsMidiExtension(row.Record.Extension)) _ = LoadPlayerWaveformAsync(row.Record);
            NotifyPlayerButtonState();
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Playback failed: {ex.Message}";
            NotifyPlayerButtonState();
            return false;
        }
    }

    public void PlaySelected()
    {
        if (SelectedTracks.LastOrDefault() is { } row) PlayTrack(row);
    }

    private void TogglePlayPause()
    {
        // Pause and resume deliberately leave the sequential-mode flag untouched.
        if (_player.IsPlaying) _player.Pause();
        else if (_player.IsPaused) _player.Resume();
        else if (_naturalEnded && PlayerTrack is not null) PlayTrack(new TrackRowViewModel(PlayerTrack));
        else if (_player.CurrentPath is not null && PlayerTrack is not null) PlayTrack(new TrackRowViewModel(PlayerTrack));
        else PlaySelected();
        NotifyPlayerButtonState();
    }

    private void ToggleSequentialPlayback()
    {
        if (IsSequentialPlayback)
        {
            IsSequentialPlayback = false;
            StatusText = "Sequential playback disabled; the current track remains in single-track mode.";
            return;
        }

        IsSequentialPlayback = true;
        if (_player.IsPlaying || _player.IsPaused)
        {
            StatusText = "Sequential playback enabled; the current track will finish before the next list item.";
            return;
        }

        var first = Tracks.FirstOrDefault(x => !x.IsMissing);
        if (first is null || !PlayTrackCore(first))
        {
            IsSequentialPlayback = false;
            StatusText = "No playable tracks are available in the current list.";
        }
        else StatusText = "Sequential playback started for the current list.";
    }

    private void HandleNaturalPlaybackEnded()
    {
        _naturalEnded = true;
        PlayerPosition = 0;
        if (IsSequentialPlayback) PlayNextSequential();
        NotifyPlayerButtonState();
    }

    private void PlayNextSequential()
    {
        var currentId = PlayerTrack?.Id;
        var currentIndex = -1;
        if (currentId.HasValue)
        {
            for (var index = 0; index < Tracks.Count; index++)
            {
                if (Tracks[index].Id != currentId.Value) continue;
                currentIndex = index;
                break;
            }
        }
        var candidates = currentIndex >= 0 ? Tracks.Skip(currentIndex + 1) : Tracks;
        foreach (var row in candidates.Where(x => !x.IsMissing))
        {
            if (PlayTrackCore(row))
            {
                StatusText = $"Sequential playback: {row.FileName}";
                return;
            }
        }
        IsSequentialPlayback = false;
        StatusText = "Sequential playback finished.";
    }

    private void NotifyPlayerButtonState()
    {
        _isPlaybackActive = _player.IsPlaying || _player.IsPaused;
        OnPropertyChanged(nameof(PlayerButtonText));
        OnPropertyChanged(nameof(PlayerButtonIcon));
        UpdatePlayerRowStates();
    }

    private void UpdatePlayerRowStates()
    {
        var currentId = _isPlaybackActive ? PlayerTrack?.Id : null;
        foreach (var row in Tracks) row.IsPlayerCurrent = currentId.HasValue && row.Id == currentId.Value;
    }

    public void BeginPlayerSeek() => _isSeeking = PlayerTrack is not null && !IsPlayerMidi;

    public void PreviewPlayerSeek(double ratio)
    {
        if (PlayerTrack is null || IsPlayerMidi) return;
        _isSeeking = true;
        PlayerPosition = Math.Clamp(ratio, 0, 1) * PlayerDuration;
    }

    public void CancelPlayerSeek()
    {
        _isSeeking = false;
        UpdatePlayerPosition();
    }

    public void Seek(double ratio)
    {
        if (PlayerTrack is null || IsPlayerMidi) return;
        _naturalEnded = false;
        _isSeeking = false;
        var duration = _player.Duration.TotalSeconds > 0 ? _player.Duration.TotalSeconds : PlayerDuration;
        _player.Seek(TimeSpan.FromSeconds(Math.Clamp(ratio, 0, 1) * duration));
        UpdatePlayerPosition();
    }

    public void SetPlayerPosition(double seconds)
    {
        if (PlayerTrack is null || IsPlayerMidi) return;
        _naturalEnded = false;
        _player.Seek(TimeSpan.FromSeconds(seconds));
        UpdatePlayerPosition();
    }

    private void UpdatePlayerPosition()
    {
        if (_naturalEnded || _isSeeking) return;
        PlayerPosition = _player.Position.TotalSeconds;
        if (_player.Duration.TotalSeconds > 0) PlayerDuration = _player.Duration.TotalSeconds;
        OnPropertyChanged(nameof(PlayerTimeText));
    }

    private void StopPlayback(bool clearPanel)
    {
        IsSequentialPlayback = false;
        _player.Stop();
        _naturalEnded = false;
        _isSeeking = false;
        PlayerPosition = 0;
        if (clearPanel)
        {
            PlayerTrack = null;
            PlayerWaveform = WaveformData.Empty;
            PlayerDuration = 0;
        }
        NotifyPlayerButtonState();
    }

    private void StopBeforeFileOperation(IEnumerable<Guid> trackIds)
    {
        if (PlayerTrack is not null && trackIds.Contains(PlayerTrack.Id)) StopPlayback(true);
    }

    private async Task LoadPlayerWaveformAsync(TrackRecord track)
    {
        if (_waveforms is null) return;
        try
        {
            var data = await _waveforms.GetOrRenderAsync(track, PlayerWaveformPeakCount, CancellationToken.None);
            if (PlayerTrack?.Id == track.Id) PlayerWaveform = data;
        }
        catch (Exception ex) { StatusText = $"Player waveform: {ex.Message}"; }
    }

    public async Task RenderWaveformsAsync(string scope)
    {
        if (Catalog is null || _waveforms is null) return;
        IReadOnlyList<TrackRecord> records = scope switch
        {
            "Selected" => SelectedTracks.Select(x => x.Record).Where(x => !x.IsMissing && !TrackMedia.IsMidiExtension(x.Extension)).ToArray(),
            "View" => Tracks.Select(x => x.Record).Where(x => !x.IsMissing && !TrackMedia.IsMidiExtension(x.Extension)).ToArray(),
            _ => Catalog.QueryTracks(new TrackQuery()).Where(x => !x.IsMissing && !TrackMedia.IsMidiExtension(x.Extension)).ToArray()
        };
        var processed = 0;
        await RunOperationAsync($"Rendering {records.Count} waveform(s)…", async (_, token) =>
        {
            foreach (var track in records)
            {
                token.ThrowIfCancellationRequested();
                await _waveforms.GetOrRenderAsync(track, RowWaveformPeakCount, token);
                processed++;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    StatusText = $"Rendered {processed}/{records.Count}: {track.FileName}";
                    IsIndeterminate = false;
                    OperationProgress = records.Count == 0 ? 100 : processed * 100d / records.Count;
                    var row = Tracks.FirstOrDefault(x => x.Id == track.Id);
                    if (row is not null) row.Waveform = WaveformData.Empty;
                });
            }
        });
    }
}
