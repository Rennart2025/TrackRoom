using Dapper;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    public Guid CreateCollectionNode(string name, Guid? parentGroupId, bool isGroup)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Name cannot be empty.", nameof(name));
        if (parentGroupId.HasValue) EnsureCollectionGroup(parentGroupId.Value);
        var id = NewGuid();
        Undo.Execute(isGroup ? "Create Collection Group" : "Create Collection",
            () => InsertCollectionNode(id, name, parentGroupId, isGroup),
            () => DeleteCollectionNodeInternal(id));
        return id;
    }

    private void InsertCollectionNode(Guid id, string name, Guid? parentGroupId, bool isGroup)
    {
        Connection.Execute("INSERT INTO collection_nodes(id,parent_group_id,kind,name) VALUES(@id,@parent,@kind,@name)",
            new { id = id.ToString(), parent = parentGroupId?.ToString(), kind = isGroup ? 0 : 1, name });
        MarkDirty();
    }

    public void RenameCollectionNode(Guid id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Name cannot be empty.", nameof(name));
        var old = Connection.ExecuteScalar<string>("SELECT name FROM collection_nodes WHERE id=@id", new { id = id.ToString() }) ?? throw new InvalidOperationException("The collection node was not found.");
        Undo.Execute($"Rename Collection to '{name}'",
            () => RenameCollectionInternal(id, name),
            () => RenameCollectionInternal(id, old));
    }

    private void RenameCollectionInternal(Guid id, string name)
    {
        Connection.Execute("UPDATE collection_nodes SET name=@name WHERE id=@id", new { id = id.ToString(), name });
        MarkDirty();
    }

    public void MoveCollectionNode(Guid id, Guid? newParentGroupId)
    {
        if (newParentGroupId == id) throw new InvalidOperationException("A group cannot be moved into itself.");
        if (newParentGroupId.HasValue)
        {
            EnsureCollectionGroup(newParentGroupId.Value);
            var descendants = GetCollectionSubtree(id).Select(x => x.Id).ToHashSet();
            if (descendants.Contains(newParentGroupId.Value))
                throw new InvalidOperationException("A group cannot be moved into its own descendant.");
        }
        var oldParent = Connection.ExecuteScalar<Guid?>("SELECT parent_group_id FROM collection_nodes WHERE id=@id", new { id = id.ToString() });
        Undo.Execute("Move Collection",
            () => SetCollectionParent(id, newParentGroupId),
            () => SetCollectionParent(id, oldParent));
    }

    private void SetCollectionParent(Guid id, Guid? parent)
    {
        Connection.Execute("UPDATE collection_nodes SET parent_group_id=@parent WHERE id=@id", new { id = id.ToString(), parent = parent?.ToString() });
        MarkDirty();
    }

    public void DeleteCollectionNodes(IReadOnlyCollection<Guid> ids)
    {
        var effective = GetEffectiveCollectionRoots(ids);
        var snapshots = effective.Select(CaptureCollectionSubtree).ToArray();
        if (snapshots.Length == 0) return;
        Undo.Execute($"Delete {snapshots.Length} Collection Item(s)",
            () => { foreach (var snapshot in snapshots) DeleteCollectionNodeInternal(snapshot.Nodes[0].Id); },
            () => { foreach (var snapshot in snapshots) RestoreCollectionSubtree(snapshot); });
    }

    private CollectionSubtreeSnapshot CaptureCollectionSubtree(Guid id)
    {
        var nodes = GetCollectionSubtree(id);
        var nodeIds = nodes.Select(x => x.Id.ToString()).ToArray();
        var links = Connection.Query<CollectionLinkSnapshot>("""
            SELECT collection_id AS CollectionId,track_id AS TrackId,position AS Position
            FROM collection_tracks WHERE collection_id IN @ids
            """, new { ids = nodeIds }).ToArray();
        return new CollectionSubtreeSnapshot(nodes, links);
    }

    private void RestoreCollectionSubtree(CollectionSubtreeSnapshot snapshot)
    {
        foreach (var node in snapshot.Nodes)
            InsertCollectionNode(node.Id, node.Name, node.ParentGroupId, node.IsGroup);
        foreach (var link in snapshot.Links)
            Connection.Execute("INSERT INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                new { collectionId = link.CollectionId.ToString(), trackId = link.TrackId.ToString(), position = link.Position });
        MarkDirty();
    }

    private void DeleteCollectionNodeInternal(Guid id)
    {
        Connection.Execute("DELETE FROM collection_nodes WHERE id=@id", new { id = id.ToString() });
        MarkDirty();
    }

    private IReadOnlyList<CollectionNodeInfo> GetCollectionSubtree(Guid id) => Connection.Query<CollectionNodeInfo>("""
        WITH RECURSIVE tree(id,parent_group_id,kind,name) AS (
            SELECT id,parent_group_id,kind,name FROM collection_nodes WHERE id=@id
            UNION ALL SELECT c.id,c.parent_group_id,c.kind,c.name FROM collection_nodes c JOIN tree t ON c.parent_group_id=t.id
        ) SELECT id AS Id,parent_group_id AS ParentGroupId,kind AS IsGroup,name AS Name FROM tree
        """, new { id = id.ToString() }).ToArray();

    private IReadOnlyList<Guid> GetEffectiveCollectionRoots(IEnumerable<Guid> ids)
    {
        var selected = ids.Distinct().ToHashSet();
        return selected.Where(id =>
        {
            var current = Connection.ExecuteScalar<Guid?>("SELECT parent_group_id FROM collection_nodes WHERE id=@id", new { id = id.ToString() });
            while (current.HasValue)
            {
                if (selected.Contains(current.Value)) return false;
                current = Connection.ExecuteScalar<Guid?>("SELECT parent_group_id FROM collection_nodes WHERE id=@id", new { id = current.Value.ToString() });
            }
            return true;
        }).ToArray();
    }

    private void EnsureCollectionGroup(Guid id)
    {
        var kind = Connection.ExecuteScalar<int?>("SELECT kind FROM collection_nodes WHERE id=@id", new { id = id.ToString() });
        if (kind != 0) throw new InvalidOperationException("The parent must be a collection group.");
    }

    public void AddTracksToCollection(Guid collectionId, IReadOnlyCollection<Guid> trackIds)
    {
        EnsureCollection(collectionId);
        var ids = trackIds.Distinct().ToArray();
        var existing = Connection.Query<Guid>("SELECT track_id FROM collection_tracks WHERE collection_id=@id AND track_id IN @ids",
            new { id = collectionId.ToString(), ids = ids.Select(x => x.ToString()).ToArray() }).ToHashSet();
        var additions = ids.Where(x => !existing.Contains(x)).ToArray();
        if (additions.Length == 0) return;
        Undo.Execute($"Add {additions.Length} Track(s) to Collection",
            () => AddTracksInternal(collectionId, additions),
            () => RemoveTracksInternal(collectionId, additions));
    }

    private void AddTracksInternal(Guid collectionId, Guid[] trackIds)
    {
        var position = Connection.ExecuteScalar<long>("SELECT COALESCE(MAX(position),0) FROM collection_tracks WHERE collection_id=@id", new { id = collectionId.ToString() });
        foreach (var id in trackIds)
        {
            position += 10;
            Connection.Execute("INSERT OR IGNORE INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                new { collectionId = collectionId.ToString(), trackId = id.ToString(), position });
        }
        MarkDirty();
    }

    public void RemoveTracksFromCollection(Guid collectionId, IReadOnlyCollection<Guid> trackIds)
    {
        EnsureCollection(collectionId);
        var ids = trackIds.Distinct().ToArray();
        var old = Connection.Query<(string, long)>("SELECT track_id,position FROM collection_tracks WHERE collection_id=@collectionId AND track_id IN @ids",
            new { collectionId = collectionId.ToString(), ids = ids.Select(x => x.ToString()).ToArray() })
            .ToDictionary(x => Guid.Parse(x.Item1), x => x.Item2);
        if (old.Count == 0) return;
        Undo.Execute($"Remove {old.Count} Track(s) from Collection",
            () => RemoveTracksInternal(collectionId, old.Keys.ToArray()),
            () =>
            {
                foreach (var pair in old)
                    Connection.Execute("INSERT INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                        new { collectionId = collectionId.ToString(), trackId = pair.Key.ToString(), position = pair.Value });
                MarkDirty();
            });
    }

    private void RemoveTracksInternal(Guid collectionId, Guid[] trackIds)
    {
        Connection.Execute("DELETE FROM collection_tracks WHERE collection_id=@collectionId AND track_id IN @ids",
            new { collectionId = collectionId.ToString(), ids = trackIds.Select(x => x.ToString()).ToArray() });
        MarkDirty();
    }

    public void SetManualOrder(Guid collectionId, IReadOnlyList<Guid> orderedTrackIds)
    {
        EnsureCollection(collectionId);
        var old = GetCollectionOrder(collectionId);
        if (!old.ToHashSet().SetEquals(orderedTrackIds) || old.Count != orderedTrackIds.Count)
            throw new InvalidOperationException("Manual ordering requires all tracks in the collection.");
        var next = orderedTrackIds.ToArray();
        Undo.Execute("Change Manual Track Order",
            () => ApplyCollectionOrder(collectionId, next),
            () => ApplyCollectionOrder(collectionId, old));
    }

    public IReadOnlyList<Guid> GetCollectionOrder(Guid collectionId) => Connection.Query<Guid>(
        "SELECT track_id FROM collection_tracks WHERE collection_id=@id ORDER BY position", new { id = collectionId.ToString() }).ToArray();

    private void ApplyCollectionOrder(Guid collectionId, IReadOnlyList<Guid> ordered)
    {
        using var transaction = Connection.BeginTransaction();
        for (var i = 0; i < ordered.Count; i++)
            Connection.Execute("UPDATE collection_tracks SET position=@position WHERE collection_id=@collectionId AND track_id=@trackId",
                new { position = (i + 1) * 10, collectionId = collectionId.ToString(), trackId = ordered[i].ToString() }, transaction);
        transaction.Commit();
        MarkDirty();
    }

    private void EnsureCollection(Guid id)
    {
        var kind = Connection.ExecuteScalar<int?>("SELECT kind FROM collection_nodes WHERE id=@id", new { id = id.ToString() });
        if (kind != 1) throw new InvalidOperationException("The target must be a collection.");
    }

    private sealed record CollectionSubtreeSnapshot(IReadOnlyList<CollectionNodeInfo> Nodes, IReadOnlyList<CollectionLinkSnapshot> Links);
    private sealed record CollectionLinkSnapshot(Guid CollectionId, Guid TrackId, long Position);
}
