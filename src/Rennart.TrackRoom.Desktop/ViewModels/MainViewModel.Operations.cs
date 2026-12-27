using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public async Task AddRootAsync(string path)
    {
        var catalog = EnsureCatalog();
        Guid rootId = Guid.Empty;
        await RunOperationAsync("Adding folder to catalog…", async (progress, token) =>
        {
            await Task.Run(() =>
            {
                rootId = catalog.AddRoot(path);
                catalog.RescanFolders([rootId], progress, token);
            }, token);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                ConfigureAvailabilityWatchers();
                RefreshAll();
                var node = FolderNodes.FirstOrDefault(x => x.Id == rootId);
                if (node is not null) SetNavigationSelection([node], true);
            });
        });
    }

    public Task RescanSelectedAsync()
    {
        var ids = SelectedFolders.Select(x => x.Id).ToArray();
        return RescanAsync(ids);
    }

    public Task RescanRootAsync()
    {
        var catalog = EnsureCatalog();
        var rootIds = SelectedFolders.Select(x => catalog.GetRootIdForFolder(x.Id)).Where(x => x.HasValue).Select(x => x!.Value).ToHashSet();
        var ids = catalog.GetSnapshot().Nodes.Where(x => x.Kind == NavigationNodeKind.Root && catalog.GetRootIdForFolder(x.Id) is { } rootId && rootIds.Contains(rootId)).Select(x => x.Id).ToArray();
        return RescanAsync(ids);
    }

    public Task RescanAllRootsAsync()
    {
        var ids = EnsureCatalog().GetSnapshot().Nodes.Where(x => x.Kind == NavigationNodeKind.Root).Select(x => x.Id).ToArray();
        return RescanAsync(ids);
    }

    private async Task RescanAsync(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) { StatusText = "Select a folder to rescan."; return; }
        var catalog = EnsureCatalog();
        await RunOperationAsync("Scanning WAV and MP3 files…", async (progress, token) =>
        {
            await Task.Run(() => catalog.RescanFolders(ids, progress, token), token);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(RefreshAll);
        });
    }

    public Guid CreateFolder(string name)
    {
        var parent = SelectedFolders.LastOrDefault() ?? throw new InvalidOperationException("Select one parent folder.");
        var id = EnsureCatalog().CreateFolder(parent.Id, name);
        RefreshAll();
        return id;
    }

    public void RenameFolder(Guid id, string name)
    {
        EnsureCatalog().RenameFolder(id, name);
        RefreshAll();
    }

    public void LocateRoot(Guid rootId, string path)
    {
        EnsureCatalog().LocateRoot(rootId, path);
        ConfigureAvailabilityWatchers();
        RefreshAll();
    }

    public void LocateFolder(Guid folderId, string path, RatingMergeChoice ratingChoice)
    {
        EnsureCatalog().LocateFolder(folderId, path, ratingChoice);
        ConfigureAvailabilityWatchers();
        RefreshAll();
    }

    public string? GetExplorerTarget(TrackRowViewModel row)
    {
        var path = row.Record.FullPath;
        if (File.Exists(path)) return path;
        var parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    public void ShowTrackInExplorer(TrackRowViewModel row)
    {
        var target = GetExplorerTarget(row) ?? throw new InvalidOperationException("Neither the file nor an existing parent folder is available.");
        _systemFiles.ShowInFileManager(target);
    }

    public void ShowSelectedFolderInExplorer()
    {
        if (SelectedFolders.Count != 1)
            throw new InvalidOperationException("Select exactly one available folder.");
        var folder = SelectedFolders[0];
        if (folder.IsMissing || !Directory.Exists(folder.Node.FullPath))
            throw new InvalidOperationException("The selected folder is not available.");
        _systemFiles.ShowInFileManager(folder.Node.FullPath);
    }

    public void RemoveFoldersFromCatalog(IReadOnlyCollection<Guid> ids)
    {
        EnsureCatalog().RemoveFoldersFromCatalog(ids);
        RefreshAll();
    }

    public OperationReport DeleteFoldersToRecycleBin(IReadOnlyCollection<Guid> ids)
    {
        var catalog = EnsureCatalog();
        var affectedTracks = catalog.GetTracks(catalog.QueryTracks(new TrackQuery { FolderIds = ids.ToArray() }).Select(x => x.Id)).Select(x => x.Id).ToArray();
        StopBeforeFileOperation(affectedTracks);
        var report = catalog.DeleteFoldersToRecycleBin(ids);
        RefreshAll();
        return report;
    }

    public Guid CreateCollectionNode(string name, bool group)
    {
        var parent = SelectedCollections.Count == 1 && SelectedCollections[0].Node.Kind == NavigationNodeKind.CollectionGroup ? SelectedCollections[0].Id : (Guid?)null;
        var id = EnsureCatalog().CreateCollectionNode(name, parent, group);
        RefreshAll();
        return id;
    }

    public void RenameCollectionNode(Guid id, string name)
    {
        EnsureCatalog().RenameCollectionNode(id, name);
        RefreshAll();
    }

    public void DeleteCollectionNodes(IReadOnlyCollection<Guid> ids)
    {
        EnsureCatalog().DeleteCollectionNodes(ids);
        RefreshAll();
    }

    public void MoveCollectionNode(Guid id, Guid? parentGroupId)
    {
        EnsureCatalog().MoveCollectionNode(id, parentGroupId);
        RefreshAll();
    }

    public IReadOnlyList<NavigationNode> GetConcreteCollections() => EnsureCatalog().GetSnapshot().Nodes.Where(x => x.Kind == NavigationNodeKind.Collection).OrderBy(x => x.Name).ToArray();
    public IReadOnlyList<NavigationNode> GetDestinationFolders() => EnsureCatalog().GetSnapshot().Nodes.Where(x => x.IsFolder && !x.IsMissing).OrderBy(x => x.FullPath).ToArray();
    public IReadOnlyList<KeywordRecord> GetKeywords() => EnsureCatalog().GetKeywords().ToArray();

    public void RenameKeyword(Guid id, string name)
    {
        EnsureCatalog().RenameKeyword(id, name);
        RefreshTracksPreservingSelection();
    }

    public void DeleteKeyword(Guid id)
    {
        EnsureCatalog().DeleteKeyword(id);
        RefreshTracksPreservingSelection();
    }

    public string FormatReport(OperationReport report)
    {
        if (report.Issues.Count == 0) return $"Completed: {report.Succeeded}; skipped: {report.Skipped}.";
        return $"Completed: {report.Succeeded}; skipped: {report.Skipped}.\n\n" + string.Join("\n", report.Issues.Select(x => $"{x.Path}\n{x.Message}"));
    }
}
