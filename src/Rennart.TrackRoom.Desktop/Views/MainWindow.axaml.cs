using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Desktop.Controls;
using Rennart.TrackRoom.Desktop.Services;
using Rennart.TrackRoom.Desktop.ViewModels;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Desktop.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;
    private DialogService? _dialogs;
    private readonly UserFontService _fonts = new();
    private bool _syncingSelection;
    private bool _allowClose;
    private Point _dragStart;
    private bool _dragPrepared;
    private PointerPressedEventArgs? _dragPressedArgs;
    private readonly Dictionary<DataGridRow, TrackRowViewModel> _visibleTrackRows = [];
    private int _manualInsertionIndex;
    private Guid? _viewportTrackId;
    private int _viewportTrackIndex;
    private double _viewportRowY;
    private int _viewportRestoreVersion;
    private ListBoxItem? _navigationDropTarget;
    private static readonly DataFormat<Guid[]> TrackDragFormat = DataFormat.CreateInProcessFormat<Guid[]>("Rennart.TrackRoom.TrackIds");

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        PlayerWaveform.SeekStarted += () => _viewModel?.BeginPlayerSeek();
        PlayerWaveform.SeekPreviewRequested += ratio => _viewModel?.PreviewPlayerSeek(ratio);
        PlayerWaveform.SeekRequested += ratio => _viewModel?.Seek(ratio);
        PlayerWaveform.SeekCancelled += () => _viewModel?.CancelPlayerSeek();
        AddHandler(KeyDownEvent, MainWindow_KeyDown, RoutingStrategies.Tunnel);
    }

    private MainViewModel VM => _viewModel ?? throw new InvalidOperationException("ViewModel is not ready.");
    private DialogService Dialogs => _dialogs ??= new DialogService(this);

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.NavigationSelectionSyncRequested -= SyncNavigationSelection;
            _viewModel.NavigationRevealRequested -= RevealNavigation;
            _viewModel.TrackRevealRequested -= RevealTrack;
            _viewModel.TrackSelectionSyncRequested -= SyncTrackSelection;
            _viewModel.TrackViewportCaptureRequested -= CaptureTrackViewport;
            _viewModel.TrackViewportRestoreRequested -= RestoreTrackViewport;
        }
        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.NavigationSelectionSyncRequested += SyncNavigationSelection;
            _viewModel.NavigationRevealRequested += RevealNavigation;
            _viewModel.TrackRevealRequested += RevealTrack;
            _viewModel.TrackSelectionSyncRequested += SyncTrackSelection;
            _viewModel.TrackViewportCaptureRequested += CaptureTrackViewport;
            _viewModel.TrackViewportRestoreRequested += RestoreTrackViewport;
        }
    }

    private async void MainWindow_Loaded(object? sender, RoutedEventArgs e)
    {
        ApplySettings();
        try { await VM.InitializeAsync(); }
        catch (Exception ex) { await Dialogs.Message("Startup", ex.Message); }
    }

    private async void NewCatalog_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var path = await Dialogs.PickNewCatalog();
        if (path is null) return;
        if (!path.EndsWith(".rtrcat", StringComparison.OrdinalIgnoreCase)) path += ".rtrcat";
        await VM.NewCatalogAsync(path);
    });

    private async void OpenCatalog_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var path = await Dialogs.PickCatalog();
        if (path is not null) await VM.OpenCatalogAsync(path);
    });

    private async void RenameCatalog_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (!VM.HasCatalog) return;
        var name = await Dialogs.Prompt("Rename Catalog", "The .rtrcat, .rtrcache and .backups sidecars are renamed together. Music files are not touched.", VM.Catalog!.CatalogName);
        if (!string.IsNullOrWhiteSpace(name)) VM.RenameCatalog(name);
    });

    private async void CloseCatalog_Click(object? sender, RoutedEventArgs e) => await CloseCatalogWithBackup();

    private async Task CloseCatalogWithBackup()
    {
        if (!VM.HasCatalog) return;
        try { await VM.CloseCatalogAsync(true); }
        catch (Exception ex)
        {
            if (await Dialogs.Confirm("Backup Failed", $"{ex.Message}\n\nClose anyway without creating a backup?", "Close Anyway"))
                await VM.CloseCatalogAsync(false);
        }
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private async void AddRoot_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (!VM.HasCatalog) { await Dialogs.Message("No Catalog", "Create or open a catalog first."); return; }
        var path = await Dialogs.PickFolder("Add Folder to Catalog");
        if (path is not null) await VM.AddRootAsync(path);
    });

    private async void RescanSelected_Click(object? sender, RoutedEventArgs e) => await Guard(VM.RescanSelectedAsync);
    private async void RescanRoot_Click(object? sender, RoutedEventArgs e) => await Guard(VM.RescanRootAsync);
    private async void RescanAll_Click(object? sender, RoutedEventArgs e) => await Guard(VM.RescanAllRootsAsync);

    private async void NewFolder_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedFolders.Count != 1) { await Dialogs.Message("New Folder", "Select exactly one parent folder in Folders."); return; }
        var name = await Dialogs.Prompt("New Folder", "Folder name:");
        if (!string.IsNullOrWhiteSpace(name)) VM.CreateFolder(name);
    });

    private async void NewCollection_Click(object? sender, RoutedEventArgs e) => await CreateCollection(false);
    private async void NewGroup_Click(object? sender, RoutedEventArgs e) => await CreateCollection(true);

    private async Task CreateCollection(bool group)
    {
        if (!VM.HasCatalog) return;
        var name = await Dialogs.Prompt(group ? "New Collection Group" : "New Collection", group ? "A group contains collections and other groups, never tracks." : "Collection name:");
        if (!string.IsNullOrWhiteSpace(name)) VM.CreateCollectionNode(name, group);
    }

    private async void RenameFolder_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedFolders.Count != 1) { await Dialogs.Message("Rename Folder", "Select exactly one folder."); return; }
        var folder = VM.SelectedFolders[0];
        var name = await Dialogs.Prompt("Rename Folder", "The physical folder is renamed. Track identities and user metadata are preserved.", folder.Name);
        if (!string.IsNullOrWhiteSpace(name)) VM.RenameFolder(folder.Id, name);
    });

    private async void LocateRoot_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedFolders.Count != 1) { await Dialogs.Message("Find Missing Folder", "Select exactly one missing folder."); return; }
        var folder = VM.SelectedFolders[0];
        if (!folder.IsMissing) { await Dialogs.Message("Find Missing Folder", "The selected folder is not missing."); return; }
        var path = await Dialogs.PickFolder("Find Missing Folder — expected relative paths are preserved");
        if (path is null || !await Dialogs.Confirm("Find Missing Folder", $"Reconnect '{folder.Name}' to:\n{path}?\n\nNo files or folders are physically moved, renamed or overwritten. Partial recovery is allowed.", "Locate")) return;
        if (folder.Node.Kind == NavigationNodeKind.Root)
        {
            VM.LocateRoot(folder.Id, path);
            return;
        }
        var rating = await Dialogs.Select("Folder Collision Merge", "If a destination file already has a catalog record, the available record survives; keywords and collections are unioned and Rejected uses OR. Choose one rating policy for the entire batch.",
        [
            new DialogChoice<RatingMergeChoice>("Keep available rating", RatingMergeChoice.Available),
            new DialogChoice<RatingMergeChoice>("Keep recovered folder rating", RatingMergeChoice.Missing),
            new DialogChoice<RatingMergeChoice>("Keep higher rating (Unrated is not zero)", RatingMergeChoice.Higher),
            new DialogChoice<RatingMergeChoice>("Keep lower rating (Unrated is not zero)", RatingMergeChoice.Lower)
        ]);
        if (rating is not null) VM.LocateFolder(folder.Id, path, rating.Value);
    });

    private async void RemoveFolders_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var ids = VM.SelectedFolders.Select(x => x.Id).ToArray();
        if (ids.Length > 0 && await Dialogs.Confirm("Remove Folders from Catalog", $"Remove {ids.Length} folder record(s)? No physical data is touched.", "Remove")) VM.RemoveFoldersFromCatalog(ids);
    });

    private async void DeleteFolders_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var ids = VM.SelectedFolders.Select(x => x.Id).ToArray();
        if (ids.Length == 0 || !await Dialogs.Confirm("Move Folders to Recycle Bin", "Each folder is rechecked independently. Any uncatalogued item or discrepancy blocks that folder. Safe folders proceed; unsafe folders are skipped and reported.", "Move to Recycle Bin")) return;
        var report = VM.DeleteFoldersToRecycleBin(ids);
        await Dialogs.Message("Folder Delete Report", VM.FormatReport(report));
    });

    private async void RenameCollection_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedCollections.Count != 1 || VM.SelectedCollections[0].Node.IsAuto) { await Dialogs.Message("Rename Collection", "Select exactly one editable collection or group."); return; }
        var node = VM.SelectedCollections[0];
        var name = await Dialogs.Prompt("Rename Collection / Group", "Name:", node.Name);
        if (!string.IsNullOrWhiteSpace(name)) VM.RenameCollectionNode(node.Id, name);
    });

    private async void DeleteCollections_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedCollections.Count == 0 || VM.SelectedCollections.Any(x => x.Node.IsAuto)) return;
        if (await Dialogs.Confirm("Delete Collections / Groups", "Delete the selected structure? Group subtrees are deleted. Audio files and catalog track records remain.", "Delete")) VM.DeleteCollectionNodes(VM.SelectedCollections.Select(x => x.Id).ToArray());
    });

    private void FolderList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || !e.GetCurrentPoint(FolderList).Properties.IsRightButtonPressed) return;
        if ((e.Source as Visual)?.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext
            is not NavigationItemViewModel item) return;
        FolderList.SelectedItems?.Clear();
        FolderList.SelectedItems?.Add(item);
        VM.SetNavigationSelection([item], true);
    }

    private void FolderContextMenu_Opened(object? sender, EventArgs e)
    {
        if (_viewModel is null) return;
        var folder = VM.SelectedFolders.Count == 1 ? VM.SelectedFolders[0] : null;
        var available = folder is not null && !folder.IsMissing && Directory.Exists(folder.Node.FullPath);
        OpenFolderInExplorerItem.IsVisible = available;
        OpenFolderInExplorerItem.IsEnabled = available;
        LocateMissingFolderItem.IsVisible = folder?.IsMissing == true;
        LocateMissingFolderItem.IsEnabled = folder?.IsMissing == true;
    }

    private void OpenFolderInExplorer_Click(object? sender, RoutedEventArgs e) =>
        GuardSync(VM.ShowSelectedFolderInExplorer);

    private void FolderList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _viewModel is null) return;
        VM.SetNavigationSelection(FolderList.SelectedItems?.OfType<NavigationItemViewModel>() ?? [], true);
    }

    private void CollectionList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _viewModel is null) return;
        VM.SetNavigationSelection(CollectionList.SelectedItems?.OfType<NavigationItemViewModel>() ?? [], false);
    }

    private void SyncNavigationSelection()
    {
        _syncingSelection = true;
        try
        {
            FolderList.SelectedItems?.Clear();
            foreach (var item in VM.SelectedFolders) FolderList.SelectedItems?.Add(item);
            CollectionList.SelectedItems?.Clear();
            foreach (var item in VM.SelectedCollections) CollectionList.SelectedItems?.Add(item);
        }
        finally { _syncingSelection = false; }
    }

    private void RevealNavigation(NavigationItemViewModel item)
    {
        SyncNavigationSelection();
        if (item.Node.IsFolder)
        {
            NavigationTabs.SelectedIndex = 0;
            FolderList.ScrollIntoView(item);
            FolderList.Focus();
        }
        else
        {
            NavigationTabs.SelectedIndex = 1;
            CollectionList.ScrollIntoView(item);
            CollectionList.Focus();
        }
    }

    private void RevealTrack(TrackRowViewModel row)
    {
        _syncingSelection = true;
        try
        {
            TrackGrid.SelectedItems?.Clear();
            TrackGrid.SelectedItems?.Add(row);
        }
        finally { _syncingSelection = false; }
        TrackGrid.ScrollIntoView(row, TrackGrid.Columns.FirstOrDefault(x => x.IsVisible));
    }

    private void SyncTrackSelection()
    {
        if (TrackGrid.SelectedItems is null) return;
        var desired = VM.SelectedTracks.ToHashSet();
        var current = TrackGrid.SelectedItems.OfType<TrackRowViewModel>().ToHashSet();
        if (current.SetEquals(desired)) return;
        _syncingSelection = true;
        try
        {
            foreach (var row in current.Where(x => !desired.Contains(x)).ToArray()) TrackGrid.SelectedItems.Remove(row);
            foreach (var row in desired.Where(x => !current.Contains(x))) TrackGrid.SelectedItems.Add(row);
        }
        finally { _syncingSelection = false; }
    }

    private void CaptureTrackViewport()
    {
        _viewportTrackId = null;
        _viewportTrackIndex = 0;
        _viewportRowY = 0;
        if (_viewModel is null) return;
        var candidates = new List<(int Index, double Top, TrackRowViewModel Row)>();
        foreach (var pair in _visibleTrackRows)
        {
            var index = VM.Tracks.IndexOf(pair.Value);
            if (index < 0
                || pair.Key.TranslatePoint(new Point(0, 0), TrackGrid) is not { } top
                || pair.Key.TranslatePoint(new Point(0, pair.Key.Bounds.Height), TrackGrid) is not { } bottom)
                continue;
            if (bottom.Y <= 0 || top.Y >= TrackGrid.Bounds.Height) continue;
            candidates.Add((index, top.Y, pair.Value));
        }
        if (candidates.Count == 0) return;
        var anchor = candidates.OrderBy(x => x.Index).First();
        _viewportTrackId = anchor.Row.Id;
        _viewportTrackIndex = anchor.Index;
        _viewportRowY = anchor.Top;
    }

    private void RestoreTrackViewport()
    {
        if (_viewportTrackId is null || _viewModel is null || VM.Tracks.Count == 0) return;
        var version = ++_viewportRestoreVersion;
        var existing = VM.Tracks.FirstOrDefault(x => x.Id == _viewportTrackId.Value);
        var index = existing is null ? Math.Min(_viewportTrackIndex, VM.Tracks.Count - 1) : VM.Tracks.IndexOf(existing);
        index = Math.Clamp(index, 0, VM.Tracks.Count - 1);
        var target = VM.Tracks[index];
        var realized = _visibleTrackRows.FirstOrDefault(x => ReferenceEquals(x.Value, target));
        if (realized.Key is not null
            && realized.Key.TranslatePoint(new Point(0, 0), TrackGrid) is { } currentTop
            && Math.Abs(currentTop.Y - _viewportRowY) < 0.5) return;
        TrackGrid.ScrollIntoView(target, TrackGrid.Columns.FirstOrDefault(x => x.IsVisible));
        TrackGrid.UpdateLayout();
        AdjustTrackViewport(version, target, _viewportRowY);
    }

    private void AdjustTrackViewport(int version, TrackRowViewModel target, double oldY)
    {
        if (version != _viewportRestoreVersion) return;
        var pair = _visibleTrackRows.FirstOrDefault(x => ReferenceEquals(x.Value, target));
        if (pair.Key is null || pair.Key.TranslatePoint(new Point(0, 0), TrackGrid) is not { } top) return;
        var delta = top.Y - oldY;
        if (Math.Abs(delta) < 0.5) return;
        var scroll = TrackGrid.GetVisualDescendants().OfType<ScrollBar>()
            .FirstOrDefault(x => x.Orientation == Orientation.Vertical);
        if (scroll is null) return;
        scroll.Value = Math.Clamp(scroll.Value + delta, scroll.Minimum, scroll.Maximum);
    }

    private void NavExpander_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is NavigationItemViewModel item) VM.ToggleExpanded(item);
    }

    private void TrackGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && _viewModel is not null) VM.SetSelectedTracks(TrackGrid.SelectedItems?.OfType<TrackRowViewModel>() ?? []);
    }

    private async void TrackGrid_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is not TrackRowViewModel row || _viewModel is null) return;
        if (_visibleTrackRows.Remove(e.Row, out var previous)) previous.PropertyChanged -= TrackRow_PropertyChanged;
        _visibleTrackRows[e.Row] = row;
        row.PropertyChanged += TrackRow_PropertyChanged;
        UpdatePlayerRowClass(e.Row, row);
        try { await VM.LoadVisibleWaveformAsync(row); }
        catch { }
    }

    private void TrackGrid_UnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (!_visibleTrackRows.Remove(e.Row, out var row)) return;
        row.PropertyChanged -= TrackRow_PropertyChanged;
        e.Row.Classes.Remove("playing");
    }

    private void TrackRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TrackRowViewModel.IsPlayerCurrent) || sender is not TrackRowViewModel row) return;
        foreach (var pair in _visibleTrackRows)
        {
            if (!ReferenceEquals(pair.Value, row)) continue;
            UpdatePlayerRowClass(pair.Key, row);
            break;
        }
    }

    private static void UpdatePlayerRowClass(DataGridRow gridRow, TrackRowViewModel row)
        => gridRow.Classes.Set("playing", row.IsPlayerCurrent);

    private void TrackGrid_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FindTrackRow(e.Source)?.DataContext is TrackRowViewModel row) VM.PlayTrack(row);
    }

    private static DataGridRow? FindTrackRow(object? source)
        => source as DataGridRow ?? (source as Visual)?.GetVisualAncestors().OfType<DataGridRow>().FirstOrDefault();

    private void GoToFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (VM.SelectedTracks.LastOrDefault() is { } row) VM.GoToTrackFolder(row);
    }

    private void ShowInExplorer_Click(object? sender, RoutedEventArgs e) => GuardSync(() =>
    {
        if (VM.SelectedTracks.LastOrDefault() is not { } row) return;
        VM.ShowTrackInExplorer(row);
    });

    private void Play_Click(object? sender, RoutedEventArgs e) => VM.PlaySelected();
    private void Reject_Click(object? sender, RoutedEventArgs e) { if (VM.ToggleRejectedCommand.CanExecute(null)) VM.ToggleRejectedCommand.Execute(null); }

    private async void RenameTrack_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedTracks.Count != 1) { await Dialogs.Message("Rename Track", "Select exactly one track."); return; }
        var track = VM.SelectedTracks[0];
        if (track.IsMissing) { await Dialogs.Message("Rename Track", "A missing file cannot be renamed."); return; }
        var name = await Dialogs.Prompt("Rename Track", "Edit the base name only. The audio extension is preserved.", Path.GetFileNameWithoutExtension(track.FileName));
        if (!string.IsNullOrWhiteSpace(name)) VM.RenameSelectedTrack(name);
    });

    private async void MoveTrack_Click(object? sender, RoutedEventArgs e) => await MoveOrCopyTracks(false);
    private async void CopyTrack_Click(object? sender, RoutedEventArgs e) => await MoveOrCopyTracks(true);

    private async Task MoveOrCopyTracks(bool copy)
    {
        if (VM.SelectedTracks.Count == 0) return;
        var choices = VM.GetDestinationFolders().Select(x => new DialogChoice<Guid>(x.FullPath, x.Id)).ToArray();
        var choice = await Dialogs.Select(copy ? "Copy Tracks" : "Move Tracks", "Choose a destination already connected to this catalog. Existing files are never overwritten; conflicts are skipped.", choices);
        if (choice is null) return;
        if (!await Dialogs.Confirm(copy ? "Confirm Copy" : "Confirm Move", $"{(copy ? "Copy" : "Move")} {VM.SelectedTracks.Count} track(s) to:\n{choice.Label}?", copy ? "Copy" : "Move")) return;
        var report = VM.MoveOrCopySelectedTracks(choice.Value, copy);
        await Dialogs.Message(copy ? "Copy Report" : "Move Report", VM.FormatReport(report));
    }

    private async void AddToCollection_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedTracks.Count == 0) return;
        var choices = VM.GetConcreteCollections().Select(x => new DialogChoice<Guid>(x.Name, x.Id)).ToArray();
        var choice = await Dialogs.Select("Add to Collection", "Choose one concrete collection.", choices);
        if (choice is not null) VM.AddSelectedToCollection(choice.Value);
    });

    private async void RemoveFromCollection_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var collections = VM.SelectedCollections.Where(x => x.Node.Kind == NavigationNodeKind.Collection).ToArray();
        if (collections.Length == 0) { await Dialogs.Message("Remove from Collection", "Select one or more concrete collection views first."); return; }
        var choice = await Dialogs.Select("Remove from Collection", "Choose one collection explicitly. Tracks are not removed from any other collection or from the catalog.", collections.Select(x => new DialogChoice<Guid>(x.Name, x.Id)).ToArray());
        if (choice is null || !await Dialogs.Confirm("Remove from Collection", $"Remove {VM.SelectedTracks.Count} track(s) from '{choice.Label}'? Files and catalog records remain.", "Remove")) return;
        VM.RemoveSelectedFromCollection(choice.Value);
    });

    private async void LocateFile_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedTracks.Count != 1) { await Dialogs.Message("Locate File", "Select exactly one missing track."); return; }
        var track = VM.SelectedTracks[0].Record;
        if (!track.IsMissing) { await Dialogs.Message("Locate File", "The selected track is not missing."); return; }
        var path = await Dialogs.PickAudioFile("Locate File — the extension must remain " + track.Extension, track.Extension);
        if (path is null) return;
        var info = new FileInfo(path);
        if (info.Length != track.Size || info.LastWriteTimeUtc != track.DateModified.UtcDateTime)
        {
            if (!await Dialogs.Confirm("File Properties Changed", "The replacement has a different size or modification date. Its waveform cache will be invalidated after relinking. Continue?", "Relink")) return;
        }
        var collision = VM.Catalog!.QueryTracks(new TrackQuery()).FirstOrDefault(x => !x.IsMissing && string.Equals(x.FullPath, path, StringComparison.OrdinalIgnoreCase) && x.Id != track.Id);
        var ratingChoice = RatingMergeChoice.Available;
        if (collision is not null)
        {
            var choice = await Dialogs.Select("Merge Duplicate Records", "This path belongs to an available record. The available record survives; keywords and collections are unioned and Rejected uses OR. Choose the rating policy.",
            [
                new DialogChoice<RatingMergeChoice>("Keep available rating", RatingMergeChoice.Available),
                new DialogChoice<RatingMergeChoice>("Keep missing record rating", RatingMergeChoice.Missing),
                new DialogChoice<RatingMergeChoice>("Keep higher rating (Unrated is not zero)", RatingMergeChoice.Higher),
                new DialogChoice<RatingMergeChoice>("Keep lower rating (Unrated is not zero)", RatingMergeChoice.Lower)
            ]);
            if (choice is null) return;
            ratingChoice = choice.Value;
        }
        VM.LocateSelectedFile(path, ratingChoice);
    });

    private async void RemoveTracks_Click(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        if (VM.SelectedTracks.Count == 0) return;
        if (!await Dialogs.Confirm("Remove from Catalog", $"Remove {VM.SelectedTracks.Count} track record(s) from the catalog? Audio files remain untouched. A later rescan creates fresh records.", "Remove")) return;
        VM.RemoveTracksFromCatalog();
    });

    private async void DeleteTracks_Click(object? sender, RoutedEventArgs e) => await DeleteTracksConfirmed();

    private async Task DeleteTracksConfirmed()
    {
        if (VM.SelectedTracks.Count == 0) return;
        if (!await Dialogs.Confirm("Move to Recycle Bin", $"Move {VM.SelectedTracks.Count} audio file(s) to the Windows Recycle Bin and remove their catalog records, keyword links and collection links? This is not restored by TrackRoom Undo.", "Move to Recycle Bin")) return;
        var report = VM.DeleteSelectedTracksToRecycleBin();
        if (report.Skipped > 0) await Dialogs.Message("Delete Report", VM.FormatReport(report));
    }

    private async void DeleteContext_Click(object? sender, RoutedEventArgs e) => await DeleteContext();

    private async Task DeleteContext()
    {
        if (TrackGrid.IsKeyboardFocusWithin || (VM.SelectedTracks.Count > 0 && VM.SelectedFolders.Count == 0 && VM.SelectedCollections.Count > 0))
        {
            if (VM.SelectedTracks.Count == 0) return;
            var choices = new List<DialogChoice<string>>
            {
                new("Remove from Catalog — audio files remain", "catalog"),
                new("Move to Recycle Bin — removes files and records", "recycle")
            };
            if (VM.SelectedCollections.Any(x => x.Node.Kind == NavigationNodeKind.Collection)) choices.Insert(0, new("Remove from Collection… — choose one collection", "collection"));
            var choice = await Dialogs.Select("Delete Tracks", "Choose the exact scope. Every option leaves unrelated files untouched.", choices);
            if (choice is null) return;
            if (choice.Value == "catalog") RemoveTracks_Click(this, new RoutedEventArgs());
            else if (choice.Value == "recycle") await DeleteTracksConfirmed();
            else RemoveFromCollection_Click(this, new RoutedEventArgs());
            return;
        }
        if (FolderList.IsKeyboardFocusWithin || (VM.SelectedFolders.Count > 0 && VM.SelectedTracks.Count == 0))
        {
            var choice = await Dialogs.Select("Delete Folders", "Catalog removal leaves all physical data untouched. Physical deletion rechecks the real filesystem and is blocked by any uncatalogued object or discrepancy.",
            [
                new DialogChoice<string>("Remove selected folders from Catalog only", "catalog"),
                new DialogChoice<string>("Move safe folders to Recycle Bin; skip unsafe folders", "recycle")
            ]);
            if (choice is null) return;
            var ids = VM.SelectedFolders.Select(x => x.Id).ToArray();
            if (choice.Value == "catalog")
            {
                if (await Dialogs.Confirm("Remove Folders from Catalog", $"Remove {ids.Length} folder record(s)? No files or folders are deleted.", "Remove")) VM.RemoveFoldersFromCatalog(ids);
            }
            else if (await Dialogs.Confirm("Move Folders to Recycle Bin", "Each folder is checked independently. Safe folders proceed; unsafe folders are skipped and reported. Continue?", "Move to Recycle Bin"))
            {
                var report = VM.DeleteFoldersToRecycleBin(ids);
                await Dialogs.Message("Folder Delete Report", VM.FormatReport(report));
            }
            return;
        }
        if (VM.SelectedCollections.Count > 0)
        {
            if (VM.SelectedCollections.Any(x => x.Node.IsAuto)) { await Dialogs.Message("Delete Collections", "Auto Collections are system views and cannot be deleted."); return; }
            if (await Dialogs.Confirm("Delete Collections / Groups", $"Delete {VM.SelectedCollections.Count} selected collection node(s)? Group subtrees are deleted. Audio files and catalog track records remain.", "Delete")) VM.DeleteCollectionNodes(VM.SelectedCollections.Select(x => x.Id).ToArray());
        }
    }

    private async void ManageKeywords_Click(object? sender, RoutedEventArgs e)
    {
        if (!VM.HasCatalog) return;
        await new KeywordManagerWindow(VM).ShowDialog(this);
    }

    private async void RenderSelected_Click(object? sender, RoutedEventArgs e) => await Guard(() => VM.RenderWaveformsAsync("Selected"));
    private async void RenderView_Click(object? sender, RoutedEventArgs e) => await Guard(() => VM.RenderWaveformsAsync("View"));
    private async void RenderAll_Click(object? sender, RoutedEventArgs e) => await Guard(() => VM.RenderWaveformsAsync("All"));

    private async void ConfigureColumns_Click(object? sender, RoutedEventArgs e)
    {
        await new ColumnManagerWindow(TrackGrid).ShowDialog(this);
        SaveSettings();
    }

    private async void FontSettings_Click(object? sender, RoutedEventArgs e)
    {
        await new FontSettingsWindow(_fonts, VM.Settings).ShowDialog(this);
    }

    private void ToggleTheme_Click(object? sender, RoutedEventArgs e)
    {
        var light = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
        if (Application.Current is not null) Application.Current.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        VM.Settings.Theme = light ? "Light" : "Dark";
        VM.Settings.Save();
        if (sender is MenuItem menu) menu.Header = light ? "Use Dark Theme" : "Use Light Theme";
    }

    private async void About_Click(object? sender, RoutedEventArgs e)
        => await Dialogs.Message("About Rennart TrackRoom", "Rennart TrackRoom\nVersion 1.06\n\nLocal WAV/MP3/MIDI catalog for generated audio. Independent SQLite catalogs, ratings, Rejected flags, keywords, collections, Previous Import, safe physical file operations, waveform previews and NAudio playback. No cloud service and no audio-tag editing.");

    private async void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;
        var editingText = FocusManager?.GetFocusedElement() is TextBox;
        if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !editingText)
        {
            TrackGrid.SelectedItems?.Clear();
            foreach (var row in TrackGrid.ItemsSource?.Cast<TrackRowViewModel>() ?? []) TrackGrid.SelectedItems?.Add(row);
            e.Handled = true;
        }
        else if (!editingText && e.Key == Key.Space) { VM.PlayPauseCommand.Execute(null); e.Handled = true; }
        else if (!editingText && e.Key == Key.X) { VM.ToggleRejectedCommand.Execute(null); e.Handled = true; }
        else if (!editingText && e.Key is >= Key.D0 and <= Key.D5)
        {
            VM.SetRatingCommand.Execute(e.Key == Key.D0 ? string.Empty : ((int)(e.Key - Key.D0)).ToString());
            e.Handled = true;
        }
        else if (!editingText && e.Key is >= Key.NumPad0 and <= Key.NumPad5)
        {
            VM.SetRatingCommand.Execute(e.Key == Key.NumPad0 ? string.Empty : ((int)(e.Key - Key.NumPad0)).ToString());
            e.Handled = true;
        }
        else if (!editingText && e.Key == Key.Delete) { await DeleteContext(); e.Handled = true; }
        else if (!editingText && e.Key == Key.F2)
        {
            if (FolderList.IsKeyboardFocusWithin) RenameFolder_Click(this, new RoutedEventArgs());
            else if (CollectionList.IsKeyboardFocusWithin) RenameCollection_Click(this, new RoutedEventArgs());
            else RenameTrack_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void TrackGrid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetTrackDrag();
        var row = FindTrackRow(e.Source);
        var properties = e.GetCurrentPoint(TrackGrid).Properties;
        if (row?.DataContext is TrackRowViewModel track && properties.IsRightButtonPressed)
        {
            TrackGrid.SelectedItems?.Clear();
            TrackGrid.SelectedItems?.Add(track);
            VM.SetSelectedTracks([track]);
            return;
        }
        if (row?.DataContext is not TrackRowViewModel pressedTrack || !properties.IsLeftButtonPressed) return;
        if (TrackGrid.SelectedItems?.Contains(pressedTrack) != true)
        {
            TrackGrid.SelectedItems?.Clear();
            TrackGrid.SelectedItems?.Add(pressedTrack);
            VM.SetSelectedTracks([pressedTrack]);
        }
        _dragStart = e.GetPosition(TrackGrid);
        _dragPrepared = VM.SelectedTracks.Count > 0;
        _dragPressedArgs = e;
    }

    private async void TrackGrid_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragPrepared) return;
        if (!e.GetCurrentPoint(TrackGrid).Properties.IsLeftButtonPressed) { ResetTrackDrag(); return; }
        var point = e.GetPosition(TrackGrid);
        if (Math.Abs(point.X - _dragStart.X) + Math.Abs(point.Y - _dragStart.Y) < 8) return;
        var pressed = _dragPressedArgs;
        ResetTrackDrag();
        if (pressed is null) return;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(TrackDragFormat, VM.SelectedTracks.Select(x => x.Id).ToArray()));
        try { await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move | DragDropEffects.Copy); }
        finally { ResetTrackDrag(); }
    }

    private void TrackGrid_DragOver(object? sender, DragEventArgs e)
    {
        if (_viewModel is null || !VM.IsManualOrderAvailable || !e.DataTransfer.Contains(TrackDragFormat))
        {
            e.DragEffects = DragDropEffects.None;
            HideManualDropIndicator();
            return;
        }
        var point = e.GetPosition(TrackGridHost);
        if (!TryGetManualInsertion(point.Y, out _manualInsertionIndex, out var indicatorY))
        {
            e.DragEffects = DragDropEffects.None;
            HideManualDropIndicator();
            return;
        }
        e.DragEffects = DragDropEffects.Move;
        ManualDropIndicator.Margin = new Thickness(0, Math.Max(0, indicatorY - 1), 0, 0);
        ManualDropIndicator.IsVisible = true;
        e.Handled = true;
    }

    private void TrackGrid_Drop(object? sender, DragEventArgs e)
    {
        if (_viewModel is not null && VM.IsManualOrderAvailable && e.DataTransfer.Contains(TrackDragFormat)
            && TryGetManualInsertion(e.GetPosition(TrackGridHost).Y, out var insertionIndex, out _))
        {
            VM.ReorderTracksByDrag(GetDraggedTrackIds(e), insertionIndex);
            e.Handled = true;
        }
        HideManualDropIndicator();
    }

    private void TrackGrid_DragLeave(object? sender, DragEventArgs e) => HideManualDropIndicator();

    private bool TryGetManualInsertion(double y, out int insertionIndex, out double indicatorY)
    {
        insertionIndex = 0;
        indicatorY = 0;
        var boundaries = new List<(double Y, int Index)>();
        foreach (var pair in _visibleTrackRows)
        {
            if (pair.Key.TranslatePoint(new Point(0, 0), TrackGridHost) is not { } top
                || pair.Key.TranslatePoint(new Point(0, pair.Key.Bounds.Height), TrackGridHost) is not { } bottom)
                continue;
            var index = VM.Tracks.IndexOf(pair.Value);
            if (index < 0) continue;
            boundaries.Add((top.Y, index));
            boundaries.Add((bottom.Y, index + 1));
        }
        if (boundaries.Count == 0) return VM.Tracks.Count == 0;
        var closest = boundaries.MinBy(x => Math.Abs(x.Y - y));
        insertionIndex = Math.Clamp(closest.Index, 0, VM.Tracks.Count);
        indicatorY = closest.Y;
        return true;
    }

    private void HideManualDropIndicator() => ManualDropIndicator.IsVisible = false;

    private void TrackGrid_PointerReleased(object? sender, PointerReleasedEventArgs e) => ResetTrackDrag();

    private void ResetTrackDrag()
    {
        _dragPrepared = false;
        _dragPressedArgs = null;
        _dragStart = default;
        HideManualDropIndicator();
        ClearNavigationDropTarget();
    }

    private void Navigation_DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        ClearNavigationDropTarget();
        if (_viewModel is null || sender is not ListBox list || !e.DataTransfer.Contains(TrackDragFormat)
            || GetDraggedTrackIds(e).Length == 0) return;
        var container = FindNavigationContainer(list, e);
        if (container?.DataContext is not NavigationItemViewModel item) return;
        var isCollection = item.Node.IsCollection;
        var isFolder = item.Node.IsFolder && !item.IsMissing;
        if (!isCollection && !isFolder) return;
        var copy = isFolder && e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.DragEffects = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        _navigationDropTarget = container;
        _navigationDropTarget.Classes.Add("drop-target");
        e.Handled = true;
    }

    private void Navigation_DragLeave(object? sender, DragEventArgs e) => ClearNavigationDropTarget();

    private async void Navigation_Drop(object? sender, DragEventArgs e)
    {
        try
        {
            if (_viewModel is null || sender is not ListBox list || !e.DataTransfer.Contains(TrackDragFormat)) return;
            var item = FindNavigationContainer(list, e)?.DataContext as NavigationItemViewModel;
            var trackIds = GetDraggedTrackIds(e);
            if (item is null || trackIds.Length == 0) return;
            e.Handled = true;
            if (item.Node.IsCollection) { VM.AddTracksToCollection(item.Id, trackIds); return; }
            if (!item.Node.IsFolder || item.IsMissing) return;
            var records = VM.Catalog!.GetTracks(trackIds);
            if (records.All(x => x.IsMissing))
            {
                VM.StatusText = "Missing files cannot be moved or copied.";
                return;
            }
            var copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (!copy && records.All(x => x.FolderId == item.Id))
            {
                VM.StatusText = "The selected tracks are already in this folder.";
                return;
            }
            if (!await Dialogs.Confirm(copy ? "Confirm Copy" : "Confirm Move", $"{(copy ? "Copy" : "Move")} {trackIds.Length} track(s) to {item.Node.FullPath}?", copy ? "Copy" : "Move")) return;
            var report = VM.MoveOrCopyTracks(trackIds, item.Id, copy);
            if (report.Skipped > 0) await Dialogs.Message("Operation Report", VM.FormatReport(report));
        }
        finally
        {
            ClearNavigationDropTarget();
        }
    }

    private static Guid[] GetDraggedTrackIds(DragEventArgs e) =>
        e.DataTransfer.TryGetValue(TrackDragFormat) ?? [];

    private static ListBoxItem? FindNavigationContainer(ListBox list, DragEventArgs e)
    {
        var direct = e.Source as ListBoxItem
            ?? (e.Source as Visual)?.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (direct is not null) return direct;
        var point = e.GetPosition(list);
        return list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(container =>
            container.TranslatePoint(new Point(0, 0), list) is { } topLeft
            && container.TranslatePoint(new Point(container.Bounds.Width, container.Bounds.Height), list) is { } bottomRight
            && point.X >= topLeft.X && point.X <= bottomRight.X
            && point.Y >= topLeft.Y && point.Y <= bottomRight.Y);
    }

    private void ClearNavigationDropTarget()
    {
        _navigationDropTarget?.Classes.Remove("drop-target");
        _navigationDropTarget = null;
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { VM.StatusText = ex.Message; await Dialogs.Message("Rennart TrackRoom", ex.Message); }
    }

    private async void GuardSync(Action action)
    {
        try { action(); }
        catch (Exception ex) { VM.StatusText = ex.Message; await Dialogs.Message("Rennart TrackRoom", ex.Message); }
    }

    private async void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || _viewModel is null) return;
        e.Cancel = true;
        if (VM.IsBusy && !await Dialogs.Confirm("Operation in Progress", "Interrupt the current operation and close? Completed file operations are not rolled back.", "Interrupt and Close")) return;
        SaveSettings();
        try { await VM.CloseCatalogAsync(true); }
        catch (Exception ex)
        {
            if (!await Dialogs.Confirm("Backup Failed", $"{ex.Message}\n\nClose anyway without a backup?", "Close Anyway")) return;
            await VM.CloseCatalogAsync(false);
        }
        _allowClose = true;
        Close();
    }

    private void ApplySettings()
    {
        if (Application.Current is not null) Application.Current.RequestedThemeVariant = VM.Settings.Theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        _fonts.LoadFontChoices();
        _fonts.Apply(VM.Settings.FontFamily, VM.Settings.FontSize);
        ContentGrid.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(VM.Settings.NavigationWidth, 190, 600));
        ContentGrid.ColumnDefinitions[4].Width = new GridLength(Math.Clamp(VM.Settings.InspectorWidth, 210, 520));
        PlayerPanel.Height = Math.Clamp(VM.Settings.PlayerHeight, 110, 300);
        foreach (var column in TrackGrid.Columns)
        {
            if (column.Header is not string name) continue;
            // v1.03 had separate Rejected and textual Status columns. The old
            // Rejected settings now belong to the icon-only Status column.
            var settingsName = name == "Status" && VM.Settings.Columns.ContainsKey("Rejected") ? "Rejected" : name;
            if (!VM.Settings.Columns.TryGetValue(settingsName, out var saved)) continue;
            column.DisplayIndex = Math.Clamp(saved.DisplayIndex, 0, TrackGrid.Columns.Count - 1);
            column.Width = new DataGridLength(saved.Width);
            column.IsVisible = saved.IsVisible;
        }
    }

    private void SaveSettings()
    {
        VM.Settings.NavigationWidth = ContentGrid.ColumnDefinitions[0].ActualWidth;
        VM.Settings.InspectorWidth = ContentGrid.ColumnDefinitions[4].ActualWidth;
        VM.Settings.PlayerHeight = PlayerPanel.Bounds.Height;
        VM.Settings.Columns.Clear();
        foreach (var column in TrackGrid.Columns)
        {
            if (column.Header is not string name) continue;
            VM.Settings.Columns[name] = new ColumnSettings { DisplayIndex = column.DisplayIndex, Width = Math.Max(40, column.ActualWidth), IsVisible = column.IsVisible };
        }
        VM.Settings.Save();
    }
}
