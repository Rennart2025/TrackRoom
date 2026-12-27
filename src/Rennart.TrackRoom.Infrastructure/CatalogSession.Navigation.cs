using Dapper;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    public CatalogSnapshot GetSnapshot()
    {
        var nodes = new List<NavigationNode>();
        var trackCounts = Connection.Query("""
            WITH RECURSIVE folder_tree(id, ancestor_id) AS (
                SELECT id, id FROM folders
                UNION ALL
                SELECT f.id, ft.ancestor_id FROM folders f
                JOIN folder_tree ft ON f.parent_id=ft.id
            )
            SELECT ft.ancestor_id AS folder_id, COUNT(t.id) AS track_count
            FROM folder_tree ft LEFT JOIN tracks t ON t.folder_id=ft.id
            GROUP BY ft.ancestor_id
            """).ToDictionary(x => Guid.Parse((string)x.folder_id), x => (int)(long)x.track_count);
        int CountFor(Guid id) => trackCounts.TryGetValue(id, out var count) ? count : 0;
        var collectionCounts = Connection.Query("""
            WITH RECURSIVE collection_tree(id, ancestor_id) AS (
                SELECT id, id FROM collection_nodes
                UNION ALL
                SELECT c.id, ct.ancestor_id FROM collection_nodes c
                JOIN collection_tree ct ON c.parent_group_id=ct.id
            )
            SELECT ct.ancestor_id AS node_id, COUNT(DISTINCT links.track_id) AS track_count
            FROM collection_tree ct
            JOIN collection_nodes collections ON collections.id=ct.id AND collections.kind=1
            LEFT JOIN collection_tracks links ON links.collection_id=ct.id
            GROUP BY ct.ancestor_id
            """).ToDictionary(x => Guid.Parse((string)x.node_id), x => (int)(long)x.track_count);
        int CountCollectionFor(Guid id) => collectionCounts.TryGetValue(id, out var count) ? count : 0;
        var roots = Connection.Query("SELECT id, name, full_path FROM roots ORDER BY name COLLATE NOCASE").ToArray();
        foreach (var root in roots)
        {
            var rootFolder = Connection.QuerySingle("SELECT id, is_missing FROM folders WHERE root_id=@id AND parent_id IS NULL", new { id = (string)root.id });
            nodes.Add(new NavigationNode
            {
                Id = Guid.Parse((string)rootFolder.id),
                ParentId = null,
                Kind = NavigationNodeKind.Root,
                Name = (string)root.name,
                FullPath = (string)root.full_path,
                IsMissing = (long)rootFolder.is_missing != 0,
                AlwaysVisible = true,
                TrackCount = CountFor(Guid.Parse((string)rootFolder.id))
            });
        }

        var folders = Connection.Query("""
            SELECT f.id, f.parent_id, f.relative_path, f.name, f.is_missing, f.always_visible, r.full_path AS root_path
            FROM folders f JOIN roots r ON r.id=f.root_id
            WHERE f.parent_id IS NOT NULL
            ORDER BY f.name COLLATE NOCASE
            """);
        foreach (var folder in folders)
        {
            var relative = (string)folder.relative_path;
            nodes.Add(new NavigationNode
            {
                Id = Guid.Parse((string)folder.id),
                ParentId = folder.parent_id is null ? null : Guid.Parse((string)folder.parent_id),
                Kind = NavigationNodeKind.Folder,
                Name = (string)folder.name,
                FullPath = Path.Combine((string)folder.root_path, relative),
                IsMissing = (long)folder.is_missing != 0,
                AlwaysVisible = (long)folder.always_visible != 0,
                TrackCount = CountFor(Guid.Parse((string)folder.id))
            });
        }

        var collections = Connection.Query("SELECT id, parent_group_id, kind, name FROM collection_nodes ORDER BY name COLLATE NOCASE");
        foreach (var item in collections)
        {
            var kind = (long)item.kind == 0 ? NavigationNodeKind.CollectionGroup : NavigationNodeKind.Collection;
            nodes.Add(new NavigationNode
            {
                Id = Guid.Parse((string)item.id),
                ParentId = item.parent_group_id is null ? null : Guid.Parse((string)item.parent_group_id),
                Kind = kind,
                Name = (string)item.name,
                IsMissing = false,
                TrackCount = CountCollectionFor(Guid.Parse((string)item.id))
            });
        }

        nodes.Add(new NavigationNode
        {
            Id = AutoRatingFiveId, Kind = NavigationNodeKind.AutoRatingFive, Name = "Rating 5",
            TrackCount = Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM tracks WHERE rating=5")
        });
        nodes.Add(new NavigationNode
        {
            Id = AutoRejectedId, Kind = NavigationNodeKind.AutoRejected, Name = "Rejected",
            TrackCount = Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM tracks WHERE rejected=1")
        });
        nodes.Add(new NavigationNode
        {
            Id = AutoPreviousImportId, Kind = NavigationNodeKind.AutoPreviousImport, Name = "Previous Import",
            TrackCount = Connection.ExecuteScalar<int>("""
                SELECT COUNT(1) FROM tracks WHERE import_batch_id=(
                    SELECT id FROM import_batches ORDER BY created_utc_ticks DESC,rowid DESC LIMIT 1)
                """)
        });
        return new CatalogSnapshot(nodes);
    }

    public string GetFolderFullPath(Guid folderId)
    {
        var row = Connection.QuerySingle("""
            SELECT r.full_path, f.relative_path FROM folders f
            JOIN roots r ON r.id=f.root_id WHERE f.id=@id
            """, new { id = folderId.ToString() });
        var relative = (string)row.relative_path;
        return string.IsNullOrEmpty(relative)
            ? (string)row.full_path
            : Path.Combine((string)row.full_path, relative);
    }

    public Guid? GetRootIdForFolder(Guid folderId) => Connection.ExecuteScalar<Guid?>(
        "SELECT root_id FROM folders WHERE id=@id", new { id = folderId.ToString() });

    public bool IsDestinationInCatalog(Guid folderId) => Connection.ExecuteScalar<int>(
        "SELECT COUNT(1) FROM folders WHERE id=@id", new { id = folderId.ToString() }) == 1;
}
