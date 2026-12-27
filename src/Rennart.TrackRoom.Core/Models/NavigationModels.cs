namespace Rennart.TrackRoom.Core.Models;

public enum NavigationNodeKind
{
    Root,
    Folder,
    CollectionGroup,
    Collection,
    AutoRatingFive,
    AutoRejected,
    AutoPreviousImport
}

public sealed record NavigationNode
{
    public required Guid Id { get; init; }
    public Guid? ParentId { get; init; }
    public required NavigationNodeKind Kind { get; init; }
    public required string Name { get; init; }
    public string FullPath { get; init; } = string.Empty;
    public bool IsMissing { get; init; }
    public bool AlwaysVisible { get; init; }
    public int TrackCount { get; init; }

    public bool IsFolder => Kind is NavigationNodeKind.Root or NavigationNodeKind.Folder;
    public bool IsCollectionGroup => Kind == NavigationNodeKind.CollectionGroup;
    public bool IsCollection => Kind == NavigationNodeKind.Collection;
    public bool IsAuto => Kind is NavigationNodeKind.AutoRatingFive or NavigationNodeKind.AutoRejected or NavigationNodeKind.AutoPreviousImport;
    public bool CanContainTracks => Kind is NavigationNodeKind.Collection;
}

public sealed record CatalogSnapshot(IReadOnlyList<NavigationNode> Nodes)
{
    public static CatalogSnapshot Empty { get; } = new([]);
}

public sealed record CollectionNodeInfo(Guid Id, Guid? ParentGroupId, bool IsGroup, string Name);
