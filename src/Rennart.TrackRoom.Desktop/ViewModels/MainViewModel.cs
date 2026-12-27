using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Operations;
using Rennart.TrackRoom.Core.Services;
using Rennart.TrackRoom.Desktop.Services;
using Rennart.TrackRoom.Infrastructure;
using Rennart.TrackRoom.Platform.Windows;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private const int RowWaveformPeakCount = 160;
    private const int PlayerWaveformPeakCount = 800;
    private readonly IAudioPlayer _player;
    private readonly IAudioDecoder _decoder;
    private readonly ISystemFileOperations _systemFiles;
    private readonly DispatcherTimer _searchTimer;
    private readonly DispatcherTimer _playerTimer;
    private readonly HashSet<Guid> _collapsedNodes = [];
    private CatalogSession? _catalog;
    private WaveformService? _waveforms;
    private WaveformCache? _waveformCache;
    private CancellationTokenSource? _operationCancellation;
    private string _searchText = string.Empty;
    private QueryOption<RatingFilter> _selectedRatingFilter;
    private QueryOption<RejectedFilterKind> _selectedRejectedFilter;
    private QueryOption<RatingFilterKind> _selectedRatingComparison;
    private QueryOption<TrackSortKind> _selectedSort;
    private bool _isAscending = true;
    private string _statusText = "Create or open a catalog to begin.";
    private string _catalogTitle = "No catalog";
    private bool _isBusy;
    private bool _isIndeterminate;
    private double _operationProgress;
    private string _keywordsText = string.Empty;
    private bool _normalizeWaveforms;
    private TrackRecord? _playerTrack;
    private bool _isPlaybackActive;
    private WaveformData _playerWaveform = WaveformData.Empty;
    private double _playerPosition;
    private double _playerDuration;
    private double _volume = .8;
    private bool _hasCatalog;
    private bool _isSequentialPlayback;
    private bool _isRefreshingNavigation;

    public MainViewModel() : this(new CompositeMediaPlayer(new NAudioAudioPlayer(), new NAudioMidiPlayer()), new NAudioDecoder(), new WindowsSystemFileOperations(), new TagLibAudioTagReader()) { }

    public MainViewModel(IAudioPlayer player, IAudioDecoder decoder, ISystemFileOperations systemFiles, IAudioTagReader? tagReader = null)
    {
        _player = player;
        _decoder = decoder;
        _systemFiles = systemFiles;
        _tagReader = tagReader;
        Settings = AppSettings.Load();
        _normalizeWaveforms = Settings.NormalizeWaveforms;
        RatingFilters =
        [
            new("Rating: Any", RatingFilter.Any),
            new("Rating: Unrated", RatingFilter.Unrated),
            .. Enumerable.Range(1, 5).Select(x => new QueryOption<RatingFilter>($"At least {x}", new RatingFilter(RatingFilterKind.AtLeast, x))),
            .. Enumerable.Range(1, 5).Select(x => new QueryOption<RatingFilter>($"Exactly {x}", new RatingFilter(RatingFilterKind.Exactly, x))),
            .. Enumerable.Range(1, 5).Select(x => new QueryOption<RatingFilter>($"At most {x}", new RatingFilter(RatingFilterKind.AtMost, x)))
        ];
        RejectedFilters = [new("Flags: All", RejectedFilterKind.All), new("Not Rejected", RejectedFilterKind.NotRejected), new("Rejected Only", RejectedFilterKind.RejectedOnly)];
        RatingComparisons = [new("≤", RatingFilterKind.AtMost), new("≥", RatingFilterKind.AtLeast), new("=", RatingFilterKind.Exactly)];
        SortOptions = [new("File Name", TrackSortKind.FileName), new("Date Modified", TrackSortKind.DateModified), new("Manual Order", TrackSortKind.Manual)];
        _selectedRatingFilter = RatingFilters[0];
        _selectedRejectedFilter = RejectedFilters[0];
        _selectedRatingComparison = RatingComparisons[1];
        _selectedSort = SortOptions[0];

        UndoCommand = new RelayCommand(Undo, () => Catalog?.Undo.CanUndo == true && !IsBusy);
        RedoCommand = new RelayCommand(Redo, () => Catalog?.Undo.CanRedo == true && !IsBusy);
        PlayPauseCommand = new RelayCommand(TogglePlayPause);
        StopCommand = new RelayCommand(() => StopPlayback(false));
        SequentialPlaybackCommand = new RelayCommand(ToggleSequentialPlayback);
        CancelOperationCommand = new RelayCommand(() => _operationCancellation?.Cancel(), () => IsBusy);
        SetRatingCommand = new RelayCommand<string>(value => SetRating(string.IsNullOrEmpty(value) ? null : int.Parse(value)));
        SetInspectorRatingCommand = new RelayCommand<string>(SetInspectorRating);
        SetRejectedCommand = new RelayCommand<string>(SetRejected);
        ToggleRejectedCommand = new RelayCommand(ToggleRejected);
        RatingFilterCommand = new RelayCommand<string>(ToggleRatingFilter);
        FlagFilterCommand = new RelayCommand<string>(ToggleFlagFilter);
        ApplyKeywordsCommand = new RelayCommand(ApplyKeywords);
        MoveManualUpCommand = new RelayCommand(() => MoveManual(-1));
        MoveManualDownCommand = new RelayCommand(() => MoveManual(1));

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RefreshTracks(false); };
        _playerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _playerTimer.Tick += (_, _) => UpdatePlayerPosition();
        _playerTimer.Start();
        _availabilityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _availabilityTimer.Tick += async (_, _) => await ValidateAvailabilityInBackground();
        _availabilityDebounce.Tick += async (_, _) =>
        {
            _availabilityDebounce.Stop();
            if (Catalog is not null && !IsBusy) await RunAvailabilityValidation(Catalog);
        };
        _player.PlaybackStopped += (_, _) => Dispatcher.UIThread.Post(HandleNaturalPlaybackEnded);
        _player.PositionChanged += (_, _) => Dispatcher.UIThread.Post(UpdatePlayerPosition);
    }

    public AppSettings Settings { get; }
    public ObservableCollection<NavigationItemViewModel> FolderNodes { get; } = [];
    public ObservableCollection<NavigationItemViewModel> CollectionNodes { get; } = [];
    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];
    public IReadOnlyList<QueryOption<RatingFilter>> RatingFilters { get; }
    public IReadOnlyList<QueryOption<RejectedFilterKind>> RejectedFilters { get; }
    public IReadOnlyList<QueryOption<RatingFilterKind>> RatingComparisons { get; }
    public IReadOnlyList<QueryOption<TrackSortKind>> SortOptions { get; }
    public List<TrackRowViewModel> SelectedTracks { get; } = [];
    public List<NavigationItemViewModel> SelectedFolders { get; } = [];
    public List<NavigationItemViewModel> SelectedCollections { get; } = [];
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }
    public IRelayCommand PlayPauseCommand { get; }
    public IRelayCommand StopCommand { get; }
    public IRelayCommand SequentialPlaybackCommand { get; }
    public IRelayCommand CancelOperationCommand { get; }
    public IRelayCommand<string> SetRatingCommand { get; }
    public IRelayCommand<string> SetInspectorRatingCommand { get; }
    public IRelayCommand<string> SetRejectedCommand { get; }
    public IRelayCommand ToggleRejectedCommand { get; }
    public IRelayCommand<string> RatingFilterCommand { get; }
    public IRelayCommand<string> FlagFilterCommand { get; }
    public IRelayCommand ApplyKeywordsCommand { get; }
    public IRelayCommand MoveManualUpCommand { get; }
    public IRelayCommand MoveManualDownCommand { get; }

    public CatalogSession? Catalog { get => _catalog; private set { _catalog = value; HasCatalog = value is not null; } }
    public bool HasCatalog { get => _hasCatalog; private set => SetProperty(ref _hasCatalog, value); }
    public string CatalogTitle { get => _catalogTitle; private set => SetProperty(ref _catalogTitle, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) NotifyCommandStates(); } }
    public bool IsIndeterminate { get => _isIndeterminate; private set => SetProperty(ref _isIndeterminate, value); }
    public double OperationProgress { get => _operationProgress; private set => SetProperty(ref _operationProgress, value); }
    public string KeywordsText { get => _keywordsText; set => SetProperty(ref _keywordsText, value); }
    public TrackRecord? PlayerTrack
    {
        get => _playerTrack;
        private set
        {
            if (!SetProperty(ref _playerTrack, value)) return;
            OnPropertyChanged(nameof(PlayerTrackName));
            OnPropertyChanged(nameof(HasPlayerTrack));
            OnPropertyChanged(nameof(IsPlayerMidi));
            OnPropertyChanged(nameof(IsPlayerWaveformVisible));
            OnPropertyChanged(nameof(IsMidiPlayerMessageVisible));
            OnPropertyChanged(nameof(IsPlayerVolumeAvailable));
            UpdatePlayerRowStates();
        }
    }
    public string PlayerTrackName => PlayerTrack?.FileName ?? "No track playing";
    public bool HasPlayerTrack => PlayerTrack is not null;
    public bool IsPlayerMidi => PlayerTrack is not null && TrackMedia.IsMidiExtension(PlayerTrack.Extension);
    public bool IsPlayerWaveformVisible => PlayerTrack is not null && !IsPlayerMidi;
    public bool IsMidiPlayerMessageVisible => IsPlayerMidi;
    public bool IsPlayerVolumeAvailable => !IsPlayerMidi;
    public WaveformData PlayerWaveform { get => _playerWaveform; private set => SetProperty(ref _playerWaveform, value); }
    public double PlayerPosition { get => _playerPosition; set { if (SetProperty(ref _playerPosition, value)) { OnPropertyChanged(nameof(PlayerProgress)); OnPropertyChanged(nameof(PlayerTimeText)); } } }
    public double PlayerProgress => PlayerDuration > 0 ? Math.Clamp(PlayerPosition / PlayerDuration, 0, 1) : 0;
    public double PlayerDuration { get => _playerDuration; private set { if (SetProperty(ref _playerDuration, value)) { OnPropertyChanged(nameof(PlayerTimeText)); OnPropertyChanged(nameof(PlayerProgress)); } } }
    public double Volume { get => _volume; set { if (SetProperty(ref _volume, value)) _player.Volume = value; } }
    public string PlayerTimeText => $"{TimeSpan.FromSeconds(PlayerPosition):m\\:ss} / {TimeSpan.FromSeconds(PlayerDuration):m\\:ss}";
    public string PlayerButtonText => _player.IsPlaying ? "Pause" : "Play";
    public Geometry PlayerButtonIcon => SvgIconService.Current.Get(_player.IsPlaying ? "Pause" : "Play");
    public bool IsSequentialPlayback
    {
        get => _isSequentialPlayback;
        private set => SetProperty(ref _isSequentialPlayback, value);
    }
    public bool NormalizeWaveforms { get => _normalizeWaveforms; set { if (SetProperty(ref _normalizeWaveforms, value)) { Settings.NormalizeWaveforms = value; Settings.Save(); RefreshTracksPreservingSelection(); } } }
    public string ThemeName => Settings.Theme;
    public bool IsManualOrderAvailable => SelectedSort.Value == TrackSortKind.Manual
        && SelectedCollections.Count == 1 && SelectedCollections[0].Node.Kind == NavigationNodeKind.Collection
        && string.IsNullOrWhiteSpace(SearchText) && SelectedRatingFilter.Value.Kind == RatingFilterKind.Any
        && SelectedRejectedFilter.Value == RejectedFilterKind.All;

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) { OnPropertyChanged(nameof(IsManualOrderAvailable)); _searchTimer.Stop(); _searchTimer.Start(); } }
    }
    public QueryOption<RatingFilter> SelectedRatingFilter
    {
        get => _selectedRatingFilter;
        set
        {
            if (!SetProperty(ref _selectedRatingFilter, value)) return;
            OnPropertyChanged(nameof(IsManualOrderAvailable));
            NotifyFilterToggleStates();
            RefreshTracks(false);
        }
    }
    public QueryOption<RejectedFilterKind> SelectedRejectedFilter
    {
        get => _selectedRejectedFilter;
        set
        {
            if (!SetProperty(ref _selectedRejectedFilter, value)) return;
            OnPropertyChanged(nameof(IsManualOrderAvailable));
            NotifyFilterToggleStates();
            RefreshTracks(false);
        }
    }
    public QueryOption<RatingFilterKind> SelectedRatingComparison { get => _selectedRatingComparison; set => SetProperty(ref _selectedRatingComparison, value); }
    public bool IsUnratedFilterActive => SelectedRatingFilter.Value.Kind == RatingFilterKind.Unrated;
    public bool IsRating1FilterActive => IsRatingFilterActive(1);
    public bool IsRating2FilterActive => IsRatingFilterActive(2);
    public bool IsRating3FilterActive => IsRatingFilterActive(3);
    public bool IsRating4FilterActive => IsRatingFilterActive(4);
    public bool IsRating5FilterActive => IsRatingFilterActive(5);
    public Geometry Rating1FilterGlyph => RatingFilterGlyph(1);
    public Geometry Rating2FilterGlyph => RatingFilterGlyph(2);
    public Geometry Rating3FilterGlyph => RatingFilterGlyph(3);
    public Geometry Rating4FilterGlyph => RatingFilterGlyph(4);
    public Geometry Rating5FilterGlyph => RatingFilterGlyph(5);
    public bool IsNotRejectedFilterActive => SelectedRejectedFilter.Value == RejectedFilterKind.NotRejected;
    public bool IsRejectedOnlyFilterActive => SelectedRejectedFilter.Value == RejectedFilterKind.RejectedOnly;
    public QueryOption<TrackSortKind> SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (!SetProperty(ref _selectedSort, value)) return;
            OnPropertyChanged(nameof(IsManualOrderAvailable));
            RefreshTracks(false);
        }
    }
    public bool IsAscending { get => _isAscending; set { if (SetProperty(ref _isAscending, value)) RefreshTracks(false); } }

    private bool IsRatingFilterActive(int value)
    {
        var filter = SelectedRatingFilter.Value;
        return filter.Kind is not RatingFilterKind.Any and not RatingFilterKind.Unrated
            && value <= filter.Value;
    }

    private Geometry RatingFilterGlyph(int value) =>
        SvgIconService.Current.Get(IsRatingFilterActive(value) ? "StarFilled" : "StarOutline");

    private void ToggleRatingFilter(string? parameter)
    {
        if (parameter == "unrated")
        {
            SelectedRatingFilter = IsUnratedFilterActive ? RatingFilters[0] : RatingFilters[1];
            return;
        }
        if (!int.TryParse(parameter, out var value) || value is < 1 or > 5) return;
        var current = SelectedRatingFilter.Value;
        if (current.Kind is not RatingFilterKind.Any and not RatingFilterKind.Unrated
            && current.Value == value)
        {
            SelectedRatingFilter = RatingFilters[0];
            return;
        }
        var kind = SelectedRatingComparison.Value;
        var label = kind switch
        {
            RatingFilterKind.AtLeast => $"At least {value}",
            RatingFilterKind.AtMost => $"At most {value}",
            _ => $"Exactly {value}"
        };
        SelectedRatingFilter = new QueryOption<RatingFilter>(label, new RatingFilter(kind, value));
    }

    private void ToggleFlagFilter(string? parameter)
    {
        var requested = parameter == "rejected" ? RejectedFilterKind.RejectedOnly : RejectedFilterKind.NotRejected;
        SelectedRejectedFilter = SelectedRejectedFilter.Value == requested
            ? RejectedFilters[0]
            : RejectedFilters.First(x => x.Value == requested);
    }

    private void NotifyFilterToggleStates()
    {
        OnPropertyChanged(nameof(IsUnratedFilterActive));
        OnPropertyChanged(nameof(IsRating1FilterActive));
        OnPropertyChanged(nameof(IsRating2FilterActive));
        OnPropertyChanged(nameof(IsRating3FilterActive));
        OnPropertyChanged(nameof(IsRating4FilterActive));
        OnPropertyChanged(nameof(IsRating5FilterActive));
        OnPropertyChanged(nameof(Rating1FilterGlyph));
        OnPropertyChanged(nameof(Rating2FilterGlyph));
        OnPropertyChanged(nameof(Rating3FilterGlyph));
        OnPropertyChanged(nameof(Rating4FilterGlyph));
        OnPropertyChanged(nameof(Rating5FilterGlyph));
        OnPropertyChanged(nameof(IsNotRejectedFilterActive));
        OnPropertyChanged(nameof(IsRejectedOnlyFilterActive));
    }

    private int? InspectorRating
    {
        get
        {
            if (SelectedTracks.Count == 0) return null;
            var rating = SelectedTracks[0].Record.Rating;
            return SelectedTracks.All(x => x.Record.Rating == rating) ? rating : null;
        }
    }

    public bool IsInspectorRating1Active => IsInspectorRatingActive(1);
    public bool IsInspectorRating2Active => IsInspectorRatingActive(2);
    public bool IsInspectorRating3Active => IsInspectorRatingActive(3);
    public bool IsInspectorRating4Active => IsInspectorRatingActive(4);
    public bool IsInspectorRating5Active => IsInspectorRatingActive(5);
    public Geometry InspectorRating1Glyph => InspectorRatingGlyph(1);
    public Geometry InspectorRating2Glyph => InspectorRatingGlyph(2);
    public Geometry InspectorRating3Glyph => InspectorRatingGlyph(3);
    public Geometry InspectorRating4Glyph => InspectorRatingGlyph(4);
    public Geometry InspectorRating5Glyph => InspectorRatingGlyph(5);
    public bool IsInspectorNotRejectedActive => SelectedTracks.Count > 0 && SelectedTracks.All(x => !x.Rejected);
    public bool IsInspectorRejectedActive => SelectedTracks.Count > 0 && SelectedTracks.All(x => x.Rejected);

    private bool IsInspectorRatingActive(int value) => InspectorRating is { } rating && value <= rating;
    private Geometry InspectorRatingGlyph(int value) =>
        SvgIconService.Current.Get(IsInspectorRatingActive(value) ? "StarFilled" : "StarOutline");

    private void NotifyInspectorStates()
    {
        OnPropertyChanged(nameof(IsInspectorRating1Active));
        OnPropertyChanged(nameof(IsInspectorRating2Active));
        OnPropertyChanged(nameof(IsInspectorRating3Active));
        OnPropertyChanged(nameof(IsInspectorRating4Active));
        OnPropertyChanged(nameof(IsInspectorRating5Active));
        OnPropertyChanged(nameof(InspectorRating1Glyph));
        OnPropertyChanged(nameof(InspectorRating2Glyph));
        OnPropertyChanged(nameof(InspectorRating3Glyph));
        OnPropertyChanged(nameof(InspectorRating4Glyph));
        OnPropertyChanged(nameof(InspectorRating5Glyph));
        OnPropertyChanged(nameof(IsInspectorNotRejectedActive));
        OnPropertyChanged(nameof(IsInspectorRejectedActive));
    }

    public event Action? NavigationSelectionSyncRequested;
    public event Action<NavigationItemViewModel>? NavigationRevealRequested;
    public event Action<TrackRowViewModel>? TrackRevealRequested;
    public event Action? TrackSelectionSyncRequested;
    public event Action? TrackViewportCaptureRequested;
    public event Action? TrackViewportRestoreRequested;

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(Settings.LastCatalogPath) && File.Exists(Settings.LastCatalogPath))
        {
            try { await OpenCatalogAsync(Settings.LastCatalogPath); }
            catch (Exception ex) { StatusText = $"Could not reopen the last catalog: {ex.Message}"; }
        }
    }

    public async Task NewCatalogAsync(string path)
    {
        await CloseCatalogAsync(true);
        var catalog = CatalogSession.Create(path);
        AttachCatalog(catalog);
    }

    public async Task OpenCatalogAsync(string path)
    {
        await CloseCatalogAsync(true);
        var catalog = CatalogSession.Open(path);
        AttachCatalog(catalog);
        await RunOperationAsync("Validating catalog…", async (progress, token) =>
        {
            await Task.Run(() => catalog.ValidateCatalog(token), token);
            await Dispatcher.UIThread.InvokeAsync(() => { RefreshAll(); RestoreLastNavigation(); });
        });
    }

    private void AttachCatalog(CatalogSession catalog)
    {
        Catalog = catalog;
        Catalog.SystemFiles = _systemFiles;
        Catalog.AudioDecoder = _decoder;
        _waveformCache = new WaveformCache(catalog.CachePath);
        _waveforms = new WaveformService(_decoder, _waveformCache);
        CatalogTitle = catalog.CatalogName;
        Settings.LastCatalogPath = catalog.CatalogPath;
        Settings.Save();
        _collapsedNodes.Clear();
        RefreshAll();
        RestoreLastNavigation();
        ConfigureAvailabilityWatchers();
        _availabilityTimer.Start();
        StatusText = $"Catalog: {catalog.CatalogPath}";
    }

    public async Task CloseCatalogAsync(bool backup)
    {
        _searchTimer.Stop();
        _availabilityTimer.Stop();
        DisposeAvailabilityWatchers();
        if (_availabilityValidation is not null)
        {
            try { await _availabilityValidation; } catch { }
        }
        StopPlayback(true);
        if (_operationCancellation is not null)
        {
            _operationCancellation.Cancel();
            for (var attempt = 0; attempt < 100 && IsBusy; attempt++) await Task.Delay(50);
            if (IsBusy) throw new InvalidOperationException("The background operation has not stopped yet. Wait a moment and try closing again.");
        }
        Catalog?.Close(backup);
        Catalog = null;
        _waveforms = null;
        _waveformCache = null;
        Tracks.Clear(); FolderNodes.Clear(); CollectionNodes.Clear();
        SelectedTracks.Clear(); SelectedFolders.Clear(); SelectedCollections.Clear();
        NotifyInspectorStates();
        ClearMp3Text();
        CatalogTitle = "No catalog";
        StatusText = "Catalog closed.";
    }

    public void RenameCatalog(string newName)
    {
        EnsureCatalog();
        var oldPath = Catalog!.CatalogPath;
        Catalog.RenameCatalog(newName);
        if (Settings.LastNavigation.Remove(oldPath, out var navigation)) Settings.LastNavigation[Catalog.CatalogPath] = navigation;
        CatalogTitle = Catalog.CatalogName;
        Settings.LastCatalogPath = Catalog.CatalogPath;
        Settings.Save();
    }

    public void SetNavigationSelection(IEnumerable<NavigationItemViewModel> items, bool folders)
    {
        // Rebuilding an ItemsSource temporarily clears the ListBox selection.
        // Those intermediate UI notifications must not clear the track list or
        // start a nested refresh while the logical selection is being restored.
        if (_isRefreshingNavigation) return;
        if (folders)
        {
            SelectedFolders.Clear(); SelectedFolders.AddRange(items);
            SelectedCollections.Clear();
        }
        else
        {
            var selection = items.ToList();
            if (selection.LastOrDefault(x => x.Node.IsAuto) is { } auto) selection = [auto];
            SelectedCollections.Clear(); SelectedCollections.AddRange(selection);
            SelectedFolders.Clear();
        }
        NavigationSelectionSyncRequested?.Invoke();
        PersistLastNavigation(folders ? SelectedFolders.LastOrDefault() : SelectedCollections.LastOrDefault(), folders);
        OnPropertyChanged(nameof(IsManualOrderAvailable));
        RefreshTracks(false);
    }

    private void PersistLastNavigation(NavigationItemViewModel? item, bool folders)
    {
        if (Catalog is null || item is null || item.Node.IsAuto) return;
        Settings.LastNavigation[Catalog.CatalogPath] = new NavigationSettings { Id = item.Id, IsFolder = folders };
        Settings.Save();
    }

    private void RestoreLastNavigation()
    {
        if (Catalog is null) return;
        Settings.LastNavigation.TryGetValue(Catalog.CatalogPath, out var saved);
        var snapshot = Catalog.GetSnapshot();
        var visibleFolderIds = GetVisibleFolderNodes(snapshot).Select(x => x.Id).ToHashSet();
        var node = saved is null ? null : snapshot.Nodes.FirstOrDefault(x => x.Id == saved.Id && x.IsFolder == saved.IsFolder
            && !x.IsAuto && (!x.IsFolder || visibleFolderIds.Contains(x.Id)));
        if (node is not null)
        {
            var byId = snapshot.Nodes.ToDictionary(x => x.Id);
            var parent = node.ParentId;
            while (parent.HasValue && byId.TryGetValue(parent.Value, out var ancestor))
            {
                _collapsedNodes.Remove(ancestor.Id);
                parent = ancestor.ParentId;
            }
        }
        RefreshNavigation();
        var item = node?.IsFolder == true
            ? FolderNodes.FirstOrDefault(x => x.Id == node.Id)
            : node is null ? null : CollectionNodes.FirstOrDefault(x => x.Id == node.Id);
        item ??= FolderNodes.FirstOrDefault(x => x.Node.Kind == NavigationNodeKind.Root);
        if (item is null) return;
        SetNavigationSelection([item], item.Node.IsFolder);
        NavigationRevealRequested?.Invoke(item);
    }

    public void GoToTrackFolder(TrackRowViewModel row)
    {
        if (Catalog is null) return;
        var snapshot = Catalog.GetSnapshot();
        var node = snapshot.Nodes.FirstOrDefault(x => x.Id == row.Record.FolderId && x.IsFolder);
        if (node is null) return;
        var byId = snapshot.Nodes.ToDictionary(x => x.Id);
        var parent = node.ParentId;
        while (parent.HasValue && byId.TryGetValue(parent.Value, out var ancestor))
        {
            _collapsedNodes.Remove(ancestor.Id);
            parent = ancestor.ParentId;
        }
        RefreshNavigation();
        if (FolderNodes.FirstOrDefault(x => x.Id == node.Id) is not { } item) return;
        SetNavigationSelection([item], true);
        NavigationRevealRequested?.Invoke(item);
        if (Tracks.FirstOrDefault(x => x.Id == row.Id) is { } visible)
        {
            SetSelectedTracks([visible]);
            TrackRevealRequested?.Invoke(visible);
        }
    }

    public void ToggleExpanded(NavigationItemViewModel item)
    {
        item.IsExpanded = !item.IsExpanded;
        if (item.IsExpanded) _collapsedNodes.Remove(item.Id); else _collapsedNodes.Add(item.Id);
        RefreshNavigation();
    }

    public void RefreshAll()
    {
        if (Catalog is null) return;
        RefreshNavigation();
        RefreshTracks();
    }

    private void RefreshNavigationCounts()
    {
        if (Catalog is null) return;
        var counts = Catalog.GetSnapshot().Nodes.ToDictionary(x => x.Id, x => x.TrackCount);
        foreach (var item in FolderNodes.Concat(CollectionNodes))
            if (counts.TryGetValue(item.Id, out var count)) item.UpdateTrackCount(count);
    }

    private void RefreshNavigation()
    {
        if (Catalog is null) return;
        _isRefreshingNavigation = true;
        try
        {
            var snapshot = Catalog.GetSnapshot();
            var selectedFolders = SelectedFolders.Select(x => x.Id).ToHashSet();
            var selectedCollections = SelectedCollections.Select(x => x.Id).ToHashSet();
            SelectedFolders.Clear();
            SelectedCollections.Clear();
            BuildNavigation(FolderNodes, GetVisibleFolderNodes(snapshot), selectedFolders);
            BuildNavigation(CollectionNodes, snapshot.Nodes.Where(x => !x.IsFolder).ToArray(), selectedCollections);
            if (SelectedFolders.Count == 0 && SelectedCollections.Count == 0 && FolderNodes.FirstOrDefault(x => x.Node.Kind == NavigationNodeKind.Root) is { } firstRoot)
                SelectedFolders.Add(firstRoot);
            NavigationSelectionSyncRequested?.Invoke();
            OnPropertyChanged(nameof(IsManualOrderAvailable));
        }
        finally { _isRefreshingNavigation = false; }
    }

    private static IReadOnlyList<NavigationNode> GetVisibleFolderNodes(CatalogSnapshot snapshot)
    {
        var folders = snapshot.Nodes.Where(x => x.IsFolder).ToArray();
        var byId = folders.ToDictionary(x => x.Id);
        var visible = new HashSet<Guid>();
        foreach (var node in folders.Where(x => x.Kind == NavigationNodeKind.Root || x.TrackCount > 0 || x.AlwaysVisible))
        {
            visible.Add(node.Id);
            var parent = node.ParentId;
            while (parent.HasValue && byId.TryGetValue(parent.Value, out var ancestor))
            {
                visible.Add(ancestor.Id);
                parent = ancestor.ParentId;
            }
        }
        return folders.Where(x => visible.Contains(x.Id)).ToArray();
    }

    private void BuildNavigation(ObservableCollection<NavigationItemViewModel> target, IReadOnlyList<NavigationNode> nodes, HashSet<Guid> selected)
    {
        target.Clear();
        var lookup = nodes.ToLookup(x => x.ParentId);
        var roots = nodes.Where(x => x.Kind is NavigationNodeKind.Root or NavigationNodeKind.AutoRatingFive or NavigationNodeKind.AutoRejected or NavigationNodeKind.AutoPreviousImport || x.ParentId is null || nodes.All(n => n.Id != x.ParentId)).OrderBy(x => x.Kind == NavigationNodeKind.AutoPreviousImport ? -1 : x.IsAuto ? 1 : 0).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var root in roots) AddNode(root, 0);
        foreach (var item in target.Where(x => selected.Contains(x.Id)))
        {
            if (target == FolderNodes) { if (!SelectedFolders.Contains(item)) SelectedFolders.Add(item); }
            else if (!SelectedCollections.Contains(item)) SelectedCollections.Add(item);
        }
        void AddNode(NavigationNode node, int depth)
        {
            var children = lookup[node.Id].OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var item = new NavigationItemViewModel { Node = node, Depth = depth, HasChildren = children.Length > 0, IsExpanded = !_collapsedNodes.Contains(node.Id) };
            target.Add(item);
            if (item.IsExpanded) foreach (var child in children) AddNode(child, depth + 1);
        }
    }

    private TrackQuery BuildQuery()
    {
        var query = new TrackQuery
        {
            SearchText = SearchText,
            Rating = SelectedRatingFilter.Value,
            Rejected = SelectedRejectedFilter.Value,
            Sort = SelectedSort.Value == TrackSortKind.Manual && !IsManualOrderAvailable ? TrackSortKind.FileName : SelectedSort.Value,
            Direction = IsAscending ? SortDirectionKind.Ascending : SortDirectionKind.Descending
        };
        if (SelectedFolders.Count > 0) return query with { FolderIds = SelectedFolders.Select(x => x.Id).ToArray() };
        if (SelectedCollections.Count > 0)
        {
            var auto = SelectedCollections.SingleOrDefault(x => x.Node.IsAuto);
            if (auto is not null) return query with
            {
                AutoCollection = auto.Node.Kind switch
                {
                    NavigationNodeKind.AutoRatingFive => AutoCollectionKind.RatingFive,
                    NavigationNodeKind.AutoRejected => AutoCollectionKind.Rejected,
                    _ => AutoCollectionKind.PreviousImport
                }
            };
            return query with
            {
                CollectionIds = SelectedCollections.Select(x => x.Id).ToArray(),
                ManualCollectionId = IsManualOrderAvailable ? SelectedCollections[0].Id : null
            };
        }
        return query;
    }

    private async Task RunOperationAsync(string description, Func<IProgress<ScanProgress>, CancellationToken, Task> operation)
    {
        if (IsBusy) return;
        if (_availabilityValidation is not null)
        {
            try { await _availabilityValidation; } catch { }
        }
        IsBusy = true; IsIndeterminate = true; OperationProgress = 0; StatusText = description;
        _operationCancellation = new CancellationTokenSource();
        try
        {
            var progress = new Progress<ScanProgress>(value =>
            {
                StatusText = string.IsNullOrEmpty(value.CurrentPath) ? $"{description} {value.ProcessedFiles}/{value.TotalFiles}" : $"{description} {value.CurrentPath}";
                if (value.TotalFiles > 0) { IsIndeterminate = false; OperationProgress = Math.Clamp(value.ProcessedFiles * 100d / value.TotalFiles, 0, 100); }
            });
            await operation(progress, _operationCancellation.Token);
            StatusText = "Ready.";
        }
        catch (OperationCanceledException) { StatusText = "Operation cancelled."; }
        finally
        {
            _operationCancellation.Dispose(); _operationCancellation = null;
            IsBusy = false; OperationProgress = 0;
        }
    }

    private CatalogSession EnsureCatalog() => Catalog ?? throw new InvalidOperationException("Open a catalog first.");

    private void NotifyCommandStates()
    {
        UndoCommand.NotifyCanExecuteChanged(); RedoCommand.NotifyCanExecuteChanged(); CancelOperationCommand.NotifyCanExecuteChanged();
    }

    public void NotifyUndoRedo() => NotifyCommandStates();

    public void Dispose()
    {
        _playerTimer.Stop(); _searchTimer.Stop(); _availabilityTimer.Stop();
        DisposeAvailabilityWatchers();
        _operationCancellation?.Cancel();
        _mp3TextRequestVersion++;
        _player.Dispose();
        Catalog?.Dispose();
    }
}
