namespace Rennart.TrackRoom.Core.Models;

public enum AutoCollectionKind
{
    RatingFive,
    Rejected,
    PreviousImport
}

public static class TrackMedia
{
    public static bool IsMidiExtension(string extension) =>
        extension.Equals(".mid", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".midi", StringComparison.OrdinalIgnoreCase);

    public static bool IsSupportedExtension(string extension) =>
        extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
        || IsMidiExtension(extension);
}

public enum RatingFilterKind
{
    Any,
    AtLeast,
    Exactly,
    AtMost,
    Unrated
}

public enum RejectedFilterKind
{
    All,
    NotRejected,
    RejectedOnly
}

public enum TrackSortKind
{
    FileName,
    DateModified,
    Manual
}

public enum SortDirectionKind
{
    Ascending,
    Descending
}

public sealed record RatingFilter(RatingFilterKind Kind, int Value = 0)
{
    public static RatingFilter Any { get; } = new(RatingFilterKind.Any);
    public static RatingFilter Unrated { get; } = new(RatingFilterKind.Unrated);
}

public sealed record TrackQuery
{
    public IReadOnlyList<Guid> FolderIds { get; init; } = [];
    public IReadOnlyList<Guid> CollectionIds { get; init; } = [];
    public AutoCollectionKind? AutoCollection { get; init; }
    public string SearchText { get; init; } = string.Empty;
    public RatingFilter Rating { get; init; } = RatingFilter.Any;
    public RejectedFilterKind Rejected { get; init; } = RejectedFilterKind.All;
    public TrackSortKind Sort { get; init; } = TrackSortKind.FileName;
    public SortDirectionKind Direction { get; init; } = SortDirectionKind.Ascending;
    public Guid? ManualCollectionId { get; init; }
}

public sealed record TrackRecord
{
    public required Guid Id { get; init; }
    public required Guid FolderId { get; init; }
    public required string FileName { get; init; }
    public required string Extension { get; init; }
    public required string RootName { get; init; }
    public required string RootPath { get; init; }
    public required string FolderRelativePath { get; init; }
    public long Size { get; init; }
    public DateTimeOffset DateModified { get; init; }
    public double DurationSeconds { get; init; }
    public int? BitrateKbps { get; init; }
    public bool IsVariableBitrate { get; init; }
    public Guid? ImportBatchId { get; init; }
    public int? Rating { get; init; }
    public bool Rejected { get; init; }
    public bool IsMissing { get; init; }
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];

    public string DisplayPath => string.IsNullOrEmpty(FolderRelativePath)
        ? RootName
        : $"{RootName}: {FolderRelativePath}";

    public string FullPath => Path.Combine(RootPath, FolderRelativePath, FileName);
}

public sealed record TrackUserState(
    int? Rating,
    bool Rejected,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<CollectionMembership> Collections);

public sealed record CollectionMembership(Guid CollectionId, string CollectionName, long Position);

public sealed record KeywordRecord(Guid Id, string Name, int TrackCount);

public sealed record OperationIssue(string Path, string Message);

public sealed record OperationReport(int Succeeded, int Skipped, IReadOnlyList<OperationIssue> Issues)
{
    public static OperationReport Empty { get; } = new(0, 0, []);
}

public sealed record WaveformData(float[] Peaks, double DurationSeconds)
{
    public static WaveformData Empty { get; } = new([], 0);
}
