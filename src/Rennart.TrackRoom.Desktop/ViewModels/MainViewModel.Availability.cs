using Avalonia.Threading;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private readonly DispatcherTimer _availabilityTimer;
    private readonly DispatcherTimer _availabilityDebounce = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly List<FileSystemWatcher> _availabilityWatchers = [];
    private bool _availabilityRunning;
    private bool _availabilityWatcherFaulted;
    private Task? _availabilityValidation;

    private void ConfigureAvailabilityWatchers()
    {
        DisposeAvailabilityWatchers();
        _availabilityWatcherFaulted = false;
        if (Catalog is null) return;
        foreach (var root in Catalog.GetSnapshot().Nodes.Where(x => x.Kind == NavigationNodeKind.Root))
        {
            if (!Directory.Exists(root.FullPath)) continue;
            try
            {
                var watcher = new FileSystemWatcher(root.FullPath)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler changed = (_, _) => RequestAvailabilityValidation();
                RenamedEventHandler renamed = (_, _) => RequestAvailabilityValidation();
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Changed += changed;
                watcher.Renamed += renamed;
                watcher.Error += (_, _) =>
                {
                    _availabilityWatcherFaulted = true;
                    RequestAvailabilityValidation();
                };
                _availabilityWatchers.Add(watcher);
            }
            catch { _availabilityWatcherFaulted = true; }
        }
    }

    private void RequestAvailabilityValidation()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Catalog is null) return;
            _availabilityDebounce.Stop();
            _availabilityDebounce.Start();
        });
    }

    private async Task ValidateAvailabilityInBackground()
    {
        var catalog = Catalog;
        if (catalog is null || IsBusy || _availabilityRunning) return;
        if (!_availabilityWatcherFaulted && !NeedsAvailabilityFallback(catalog)) return;
        await RunAvailabilityValidation(catalog);
    }

    private bool NeedsAvailabilityFallback(CatalogSession catalog)
    {
        var roots = catalog.GetSnapshot().Nodes.Where(x => x.Kind == NavigationNodeKind.Root).ToArray();
        return roots.Any(x => x.IsMissing || !Directory.Exists(x.FullPath)) || _availabilityWatchers.Count != roots.Length;
    }

    private async Task RunAvailabilityValidation(CatalogSession catalog)
    {
        if (_availabilityRunning || !ReferenceEquals(catalog, Catalog)) return;
        _availabilityRunning = true;
        _availabilityValidation = Task.Run(() => catalog.ValidateCatalog());
        try
        {
            await _availabilityValidation;
            if (!ReferenceEquals(catalog, Catalog)) return;
            var snapshot = catalog.GetSnapshot();
            if (_availabilityWatchers.Count != snapshot.Nodes.Count(x => x.Kind == NavigationNodeKind.Root)) ConfigureAvailabilityWatchers();
            var records = catalog.GetTracks(catalog.QueryTracks(new TrackQuery()).Select(x => x.Id)).ToDictionary(x => x.Id);
            var changed = FolderNodes.Any(x => snapshot.Nodes.FirstOrDefault(n => n.Id == x.Id)?.IsMissing is { } missing && missing != x.IsMissing)
                || Tracks.Any(x => records.TryGetValue(x.Id, out var record) && record.IsMissing != x.IsMissing);
            if (!changed) return;
            foreach (var item in FolderNodes)
            {
                if (snapshot.Nodes.FirstOrDefault(x => x.Id == item.Id) is { } node) item.UpdateAvailability(node.IsMissing);
            }
            foreach (var row in Tracks)
            {
                if (records.TryGetValue(row.Id, out var record)) row.Record = row.Record with { IsMissing = record.IsMissing };
            }
            StatusText = "File availability updated.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Availability check: {ex.Message}";
        }
        finally
        {
            _availabilityRunning = false;
            _availabilityValidation = null;
            _availabilityWatcherFaulted = false;
        }
    }

    private void DisposeAvailabilityWatchers()
    {
        _availabilityDebounce.Stop();
        foreach (var watcher in _availabilityWatchers)
        {
            try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { }
        }
        _availabilityWatchers.Clear();
    }
}
