using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Desktop.Services;

namespace Rennart.TrackRoom.Desktop.ViewModels;

public sealed class TrackRowViewModel(TrackRecord record, bool normalizeWaveforms = false) : ObservableObject
{
    private WaveformData _waveform = WaveformData.Empty;
    private TrackRecord _record = record;
    private bool _isPlayerCurrent;

    public TrackRecord Record
    {
        get => _record;
        set
        {
            if (!SetProperty(ref _record, value)) return;
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(HasRating));
            OnPropertyChanged(nameof(HasRating1));
            OnPropertyChanged(nameof(HasRating2));
            OnPropertyChanged(nameof(HasRating3));
            OnPropertyChanged(nameof(HasRating4));
            OnPropertyChanged(nameof(HasRating5));
            OnPropertyChanged(nameof(RatingStar1));
            OnPropertyChanged(nameof(RatingStar2));
            OnPropertyChanged(nameof(RatingStar3));
            OnPropertyChanged(nameof(RatingStar4));
            OnPropertyChanged(nameof(RatingStar5));
            OnPropertyChanged(nameof(KeywordsText));
            OnPropertyChanged(nameof(CollectionsText));
            OnPropertyChanged(nameof(DisplayPath));
            OnPropertyChanged(nameof(ModifiedText));
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(BitrateText));
            OnPropertyChanged(nameof(IsMissing));
            OnPropertyChanged(nameof(IsMidi));
            OnPropertyChanged(nameof(HasWaveform));
            OnPropertyChanged(nameof(Rejected));
            OnPropertyChanged(nameof(RejectedGlyph));
        }
    }

    public Guid Id => Record.Id;
    public string FileName => Record.FileName;
    public string RatingText => Record.Rating?.ToString() ?? "—";
    public bool HasRating => Record.Rating.HasValue;
    public bool HasRating1 => Record.Rating >= 1;
    public bool HasRating2 => Record.Rating >= 2;
    public bool HasRating3 => Record.Rating >= 3;
    public bool HasRating4 => Record.Rating >= 4;
    public bool HasRating5 => Record.Rating >= 5;
    public Geometry RatingStar1 => GetRatingStar(1);
    public Geometry RatingStar2 => GetRatingStar(2);
    public Geometry RatingStar3 => GetRatingStar(3);
    public Geometry RatingStar4 => GetRatingStar(4);
    public Geometry RatingStar5 => GetRatingStar(5);
    public bool Rejected => Record.Rejected;
    public Geometry RejectedGlyph => SvgIconService.Current.Get(Rejected ? "FlagFilled" : "FlagOutline");
    public string KeywordsText => string.Join(", ", Record.Keywords);
    public string CollectionsText => string.Join(", ", Record.Collections);
    public string DisplayPath => Record.DisplayPath;
    public string ModifiedText => Record.DateModified.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
    public string DurationText => TimeSpan.FromSeconds(Record.DurationSeconds).ToString(Record.DurationSeconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    public string SizeText => Record.Size >= 1024 * 1024 ? $"{Record.Size / 1024d / 1024d:F1} MB" : $"{Record.Size / 1024d:F0} KB";
    public string BitrateText => Record.BitrateKbps is { } kbps
        ? $"{(Record.IsVariableBitrate ? "~" : string.Empty)}{kbps} kbps"
        : string.Empty;
    public bool IsMissing => Record.IsMissing;
    public bool IsMidi => TrackMedia.IsMidiExtension(Record.Extension);
    public bool HasWaveform => !IsMidi;
    public int RowHeight => 42;
    public bool IsPlayerCurrent { get => _isPlayerCurrent; internal set => SetProperty(ref _isPlayerCurrent, value); }
    public bool NormalizeWaveforms { get; } = normalizeWaveforms;
    internal int WaveformVersion { get; set; }

    private Geometry GetRatingStar(int value) =>
        SvgIconService.Current.Get(Record.Rating >= value ? "StarFilled" : "StarOutline");

    public WaveformData Waveform
    {
        get => _waveform;
        set => SetProperty(ref _waveform, value);
    }
}

public sealed class NavigationItemViewModel : ObservableObject
{
    private bool _isExpanded = true;
    public NavigationNode Node { get; internal set; } = null!;
    public int Depth { get; init; }
    public bool HasChildren { get; init; }
    public Guid Id => Node.Id;
    public string Name => Node.Name;
    public string DisplayName => Node.Name;
    public string TrackCountText => Node.TrackCount.ToString();
    public bool IsMissing => Node.IsMissing;
    public bool IsRatingFive => Node.Kind == NavigationNodeKind.AutoRatingFive;
    public bool IsAutoRejected => Node.Kind == NavigationNodeKind.AutoRejected;
    public Geometry Icon => Node.Kind switch
    {
        NavigationNodeKind.Root => SvgIconService.Current.Get(Node.IsMissing ? "FolderOff" : "FolderData"),
        NavigationNodeKind.Folder => SvgIconService.Current.Get(Node.IsMissing
            ? "FolderOff"
            : HasChildren && IsExpanded ? "FolderOpen" : "Folder"),
        NavigationNodeKind.CollectionGroup => SvgIconService.Current.Get("LibraryMusic"),
        NavigationNodeKind.Collection => SvgIconService.Current.Get("MusicNote"),
        NavigationNodeKind.AutoRatingFive => SvgIconService.Current.Get("StarFilled"),
        NavigationNodeKind.AutoRejected => SvgIconService.Current.Get("FlagFilled"),
        NavigationNodeKind.AutoPreviousImport => SvgIconService.Current.Get("FolderEyeFilled"),
        _ => SvgIconService.Current.Get("MusicNote")
    };
    public string Expander => HasChildren ? (IsExpanded ? "▼" : "▶") : string.Empty;
    public Thickness Indent => new(Depth * 16, 0, 0, 0);
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            OnPropertyChanged(nameof(Expander));
            OnPropertyChanged(nameof(Icon));
        }
    }

    public void UpdateTrackCount(int trackCount)
    {
        if (Node.TrackCount == trackCount) return;
        Node = Node with { TrackCount = trackCount };
        OnPropertyChanged(nameof(TrackCountText));
    }

    public void UpdateAvailability(bool isMissing)
    {
        if (Node.IsMissing == isMissing) return;
        Node = Node with { IsMissing = isMissing };
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(Icon));
    }
}

public sealed record QueryOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
