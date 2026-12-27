using Avalonia.Threading;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public void RefreshTracks(bool preserveViewport = true)
    {
        if (preserveViewport) TrackViewportCaptureRequested?.Invoke();
        if (Catalog is null) { Tracks.Clear(); return; }
        RefreshNavigationCounts();
        var selectedIds = SelectedTracks.Select(x => x.Id).ToHashSet();
        var records = (SelectedFolders.Count == 0 && SelectedCollections.Count == 0)
            ? []
            : Catalog.QueryTracks(BuildQuery());
        var existingRows = Tracks.ToDictionary(x => x.Id);
        var nextRows = records.Select(record =>
        {
            if (existingRows.TryGetValue(record.Id, out var row) && row.NormalizeWaveforms == NormalizeWaveforms)
            {
                row.Record = record;
                return row;
            }
            return new TrackRowViewModel(record, NormalizeWaveforms);
        }).ToArray();

        // Reconcile without a collection Reset. DataGrid keeps realized rows,
        // virtualized state, the current cell and the logical viewport intact.
        for (var i = 0; i < nextRows.Length; i++)
        {
            var wanted = nextRows[i];
            if (i >= Tracks.Count) { Tracks.Add(wanted); continue; }
            if (ReferenceEquals(Tracks[i], wanted)) continue;
            var currentIndex = Tracks.IndexOf(wanted);
            if (currentIndex > i) Tracks.Move(currentIndex, i);
            else Tracks.Insert(i, wanted);
        }
        for (var i = Tracks.Count - 1; i >= nextRows.Length; i--) Tracks.RemoveAt(i);
        UpdatePlayerRowStates();
        SelectedTracks.Clear();
        foreach (var row in Tracks.Where(x => selectedIds.Contains(x.Id))) SelectedTracks.Add(row);
        StatusText = $"{Tracks.Count} track(s) in the current view.";
        NotifyInspectorStates();
        NotifyCommandStates();
        TrackSelectionSyncRequested?.Invoke();
        if (preserveViewport) TrackViewportRestoreRequested?.Invoke();
    }

    public void SetSelectedTracks(IEnumerable<TrackRowViewModel> selected)
    {
        SelectedTracks.Clear();
        SelectedTracks.AddRange(selected.Distinct());
        KeywordsText = SelectedTracks.Count == 1 ? SelectedTracks[0].KeywordsText : string.Empty;
        NotifyInspectorStates();
        LoadMp3TextForSelection();
    }

    public async Task LoadVisibleWaveformAsync(TrackRowViewModel row)
    {
        if (_waveforms is null || row.IsMidi || row.Waveform.Peaks.Length > 0) return;
        await LoadWaveformAsync(row, 320);
    }

    private async Task LoadWaveformAsync(TrackRowViewModel row, int peaks)
    {
        if (Catalog is null || _waveforms is null) return;
        var version = ++row.WaveformVersion;
        var record = row.Record;
        try
        {
            WaveformData data;
            if (record.IsMissing)
            {
                data = _waveformCache!.TryRead(record.Id, record.Size, record.DateModified, peaks, out var cached) ? cached : WaveformData.Empty;
            }
            else data = await _waveforms.GetOrRenderAsync(record, peaks, CancellationToken.None);
            if (row.WaveformVersion == version && Tracks.Contains(row)) row.Waveform = data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            StatusText = $"Waveform: {ex.Message}";
        }
    }

    private void SetRating(int? rating)
    {
        if (SelectedTracks.Count == 0) return;
        EnsureCatalog().SetRating(SelectedTracks.Select(x => x.Id).ToArray(), rating);
        RefreshTracksPreservingSelection();
    }

    private void SetInspectorRating(string? parameter)
    {
        if (!int.TryParse(parameter, out var rating) || rating is < 1 or > 5) return;
        SetRating(InspectorRating == rating ? null : rating);
    }

    private void SetRejected(string? parameter)
    {
        if (SelectedTracks.Count == 0 || !bool.TryParse(parameter, out var rejected)) return;
        EnsureCatalog().SetRejected(SelectedTracks.Select(x => x.Id).ToArray(), rejected);
        RefreshTracksPreservingSelection();
    }

    private void ToggleRejected()
    {
        if (SelectedTracks.Count == 0) return;
        EnsureCatalog().ToggleRejected(SelectedTracks.Select(x => x.Id).ToArray());
        RefreshTracksPreservingSelection();
    }

    private void ApplyKeywords()
    {
        if (SelectedTracks.Count == 0) return;
        EnsureCatalog().ReplaceKeywords(SelectedTracks.Select(x => x.Id).ToArray(), KeywordsText);
        RefreshTracksPreservingSelection();
    }

    public void RefreshTracksPreservingSelection()
    {
        var ids = SelectedTracks.Select(x => x.Id).ToHashSet();
        RefreshTracks();
        SetSelectedTracks(Tracks.Where(x => ids.Contains(x.Id)));
        NotifyUndoRedo();
    }

    public void RemoveTracksFromCatalog()
    {
        if (SelectedTracks.Count == 0) return;
        EnsureCatalog().RemoveTracksFromCatalog(SelectedTracks.Select(x => x.Id).ToArray());
        RefreshTracksPreservingSelection();
    }

    public OperationReport DeleteSelectedTracksToRecycleBin()
    {
        var ids = SelectedTracks.Select(x => x.Id).ToArray();
        StopBeforeFileOperation(ids);
        var report = EnsureCatalog().DeleteTracksToRecycleBin(ids);
        foreach (var id in ids) _waveformCache?.Remove(id);
        RefreshAll();
        return report;
    }

    public void RemoveSelectedFromCollection(Guid collectionId)
    {
        EnsureCatalog().RemoveTracksFromCollection(collectionId, SelectedTracks.Select(x => x.Id).ToArray());
        RefreshTracksPreservingSelection();
    }

    public void AddSelectedToCollection(Guid collectionId) =>
        AddTracksToCollection(collectionId, SelectedTracks.Select(x => x.Id).ToArray());

    public void AddTracksToCollection(Guid collectionId, IReadOnlyCollection<Guid> trackIds)
    {
        if (trackIds.Count == 0) return;
        EnsureCatalog().AddTracksToCollection(collectionId, trackIds);
        RefreshTracksPreservingSelection();
    }

    public void RenameSelectedTrack(string baseName)
    {
        if (SelectedTracks.Count != 1) return;
        var id = SelectedTracks[0].Id;
        StopBeforeFileOperation([id]);
        EnsureCatalog().RenameTrack(id, baseName);
        RefreshTracksPreservingSelection();
    }

    public OperationReport MoveOrCopySelectedTracks(Guid destinationFolderId, bool copy) =>
        MoveOrCopyTracks(SelectedTracks.Select(x => x.Id).ToArray(), destinationFolderId, copy);

    public OperationReport MoveOrCopyTracks(IReadOnlyCollection<Guid> trackIds, Guid destinationFolderId, bool copy)
    {
        StopBeforeFileOperation(trackIds);
        var report = EnsureCatalog().MoveOrCopyTracks(trackIds, destinationFolderId, copy);
        RefreshAll();
        return report;
    }

    public Guid LocateSelectedFile(string newPath, RatingMergeChoice choice)
    {
        if (SelectedTracks.Count != 1) throw new InvalidOperationException("Select one missing track.");
        var id = EnsureCatalog().LocateFile(SelectedTracks[0].Id, newPath, choice);
        RefreshAll();
        return id;
    }

    public void ReorderTracksByDrag(IReadOnlyCollection<Guid> draggedTrackIds, int insertionIndex)
    {
        if (!IsManualOrderAvailable || draggedTrackIds.Count == 0) return;
        var dragged = draggedTrackIds.ToHashSet();
        var ordered = Tracks.Select(x => x.Id).ToList();
        if (ordered.Count < 2 || !dragged.IsSubsetOf(ordered)) return;

        insertionIndex = Math.Clamp(insertionIndex, 0, ordered.Count);
        var moving = ordered.Where(dragged.Contains).ToArray();
        var removedBeforeTarget = ordered.Take(insertionIndex).Count(dragged.Contains);
        var remaining = ordered.Where(x => !dragged.Contains(x)).ToList();
        var target = Math.Clamp(insertionIndex - removedBeforeTarget, 0, remaining.Count);
        var next = new List<Guid>(ordered.Count);
        next.AddRange(remaining.Take(target));
        next.AddRange(moving);
        next.AddRange(remaining.Skip(target));
        if (next.SequenceEqual(ordered)) return;

        EnsureCatalog().SetManualOrder(SelectedCollections[0].Id, next);
        RefreshTracksPreservingSelection();
    }

    private void MoveManual(int direction)
    {
        if (!IsManualOrderAvailable || SelectedTracks.Count == 0) return;
        var collectionId = SelectedCollections[0].Id;
        var ordered = Tracks.Select(x => x.Id).ToList();
        var selected = SelectedTracks.Select(x => x.Id).ToHashSet();
        if (direction < 0)
        {
            for (var i = 1; i < ordered.Count; i++)
                if (selected.Contains(ordered[i]) && !selected.Contains(ordered[i - 1])) (ordered[i - 1], ordered[i]) = (ordered[i], ordered[i - 1]);
        }
        else
        {
            for (var i = ordered.Count - 2; i >= 0; i--)
                if (selected.Contains(ordered[i]) && !selected.Contains(ordered[i + 1])) (ordered[i + 1], ordered[i]) = (ordered[i], ordered[i + 1]);
        }
        EnsureCatalog().SetManualOrder(collectionId, ordered);
        RefreshTracksPreservingSelection();
    }

    private void Undo()
    {
        if (Catalog?.Undo.CanUndo != true) return;
        StopPlayback(true);
        Catalog.Undo.Undo();
        RefreshAll();
    }

    private void Redo()
    {
        if (Catalog?.Undo.CanRedo != true) return;
        StopPlayback(true);
        Catalog.Undo.Redo();
        RefreshAll();
    }
}
