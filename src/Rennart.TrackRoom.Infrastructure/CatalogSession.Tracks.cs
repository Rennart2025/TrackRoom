using System.Text;
using Dapper;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Search;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    private const string TrackColumns = """
        t.id, t.folder_id, t.file_name, t.extension, t.size, t.date_modified_ticks,
        t.duration_seconds, t.bitrate_kbps, t.is_variable_bitrate, t.import_batch_id,
        t.rating, t.rejected, t.is_missing, t.search_text,
        r.name AS root_name, r.full_path AS root_path, f.relative_path
        """;

    public IReadOnlyList<TrackRecord> QueryTracks(TrackQuery query)
    {
        var sql = new StringBuilder();
        var parameters = new DynamicParameters();
        var hasFolderScope = query.FolderIds.Count > 0;
        var hasCollectionScope = query.CollectionIds.Count > 0;

        if (hasFolderScope)
        {
            sql.AppendLine("""
                WITH RECURSIVE scope_folders(id) AS (
                    SELECT id FROM folders WHERE id IN @folderIds
                    UNION
                    SELECT f.id FROM folders f JOIN scope_folders sf ON f.parent_id=sf.id
                )
                """);
            parameters.Add("folderIds", query.FolderIds.Select(x => x.ToString()).ToArray());
        }
        else if (hasCollectionScope)
        {
            sql.AppendLine("""
                WITH RECURSIVE node_scope(id, kind) AS (
                    SELECT id, kind FROM collection_nodes WHERE id IN @collectionIds
                    UNION ALL
                    SELECT c.id, c.kind FROM collection_nodes c JOIN node_scope s ON c.parent_group_id=s.id
                ), collection_scope(id) AS (
                    SELECT id FROM node_scope WHERE kind=1
                ), scope_tracks(track_id) AS (
                    SELECT DISTINCT track_id FROM collection_tracks WHERE collection_id IN (SELECT id FROM collection_scope)
                )
                """);
            parameters.Add("collectionIds", query.CollectionIds.Select(x => x.ToString()).ToArray());
        }
        else
        {
            sql.AppendLine("WITH RECURSIVE empty_scope(id) AS (SELECT NULL WHERE 0)");
        }

        sql.AppendLine($"SELECT {TrackColumns}");
        if (query.Sort == TrackSortKind.Manual && query.ManualCollectionId.HasValue)
        {
            sql.AppendLine(", manual_ct.position AS manual_position");
            parameters.Add("manualCollectionId", query.ManualCollectionId.Value.ToString());
        }
        sql.AppendLine("FROM tracks t");
        sql.AppendLine("JOIN folders f ON f.id=t.folder_id JOIN roots r ON r.id=f.root_id");
        if (hasFolderScope)
            sql.AppendLine("JOIN scope_folders sf ON sf.id=t.folder_id");
        else if (hasCollectionScope)
            sql.AppendLine("JOIN scope_tracks st ON st.track_id=t.id");
        if (query.Sort == TrackSortKind.Manual && query.ManualCollectionId.HasValue)
            sql.AppendLine("JOIN collection_tracks manual_ct ON manual_ct.track_id=t.id AND manual_ct.collection_id=@manualCollectionId");

        var where = new List<string>();
        if (query.AutoCollection == AutoCollectionKind.RatingFive)
            where.Add("t.rating=5");
        if (query.AutoCollection == AutoCollectionKind.Rejected)
            where.Add("t.rejected=1");
        if (query.AutoCollection == AutoCollectionKind.PreviousImport)
            where.Add("t.import_batch_id=(SELECT id FROM import_batches ORDER BY created_utc_ticks DESC,rowid DESC LIMIT 1)");

        var tokens = SearchNormalizer.GetQueryTokens(query.SearchText);
        for (var i = 0; i < tokens.Count; i++)
        {
            var name = $"search{i}";
            where.Add($"t.search_text LIKE @{name} ESCAPE '\\'");
            parameters.Add(name, "%" + SearchNormalizer.EscapeLike(tokens[i]) + "%");
        }

        switch (query.Rating.Kind)
        {
            case RatingFilterKind.AtLeast:
                where.Add("t.rating>=@ratingValue");
                parameters.Add("ratingValue", query.Rating.Value);
                break;
            case RatingFilterKind.Exactly:
                where.Add("t.rating=@ratingValue");
                parameters.Add("ratingValue", query.Rating.Value);
                break;
            case RatingFilterKind.AtMost:
                where.Add("t.rating<=@ratingValue");
                parameters.Add("ratingValue", query.Rating.Value);
                break;
            case RatingFilterKind.Unrated:
                where.Add("t.rating IS NULL");
                break;
        }

        if (query.Rejected == RejectedFilterKind.NotRejected)
            where.Add("t.rejected=0");
        else if (query.Rejected == RejectedFilterKind.RejectedOnly)
            where.Add("t.rejected=1");

        if (where.Count > 0)
            sql.AppendLine("WHERE " + string.Join(" AND ", where));

        var direction = query.Direction == SortDirectionKind.Descending ? "DESC" : "ASC";
        sql.AppendLine(query.Sort switch
        {
            TrackSortKind.DateModified => $"ORDER BY t.date_modified_ticks {direction}, t.file_name COLLATE NOCASE ASC",
            TrackSortKind.Manual when query.ManualCollectionId.HasValue => "ORDER BY manual_ct.position ASC",
            _ => $"ORDER BY t.file_name COLLATE NOCASE {direction}, f.relative_path COLLATE NOCASE ASC"
        });

        var rows = Connection.Query(sql.ToString(), parameters).ToArray();
        var tracks = rows.Select(MapTrack).ToList();
        AttachMetadata(tracks);
        return tracks;
    }

    public TrackRecord? GetTrack(Guid id)
    {
        var row = Connection.QuerySingleOrDefault($"""
            SELECT {TrackColumns} FROM tracks t
            JOIN folders f ON f.id=t.folder_id JOIN roots r ON r.id=f.root_id
            WHERE t.id=@id
            """, new { id = id.ToString() });
        if (row is null) return null;
        var track = MapTrack(row);
        var list = new List<TrackRecord> { track };
        AttachMetadata(list);
        return list[0];
    }

    public IReadOnlyList<TrackRecord> GetTracks(IEnumerable<Guid> ids)
    {
        var idArray = ids.Distinct().Select(x => x.ToString()).ToArray();
        if (idArray.Length == 0) return [];
        var rows = Connection.Query($"""
            SELECT {TrackColumns} FROM tracks t
            JOIN folders f ON f.id=t.folder_id JOIN roots r ON r.id=f.root_id
            WHERE t.id IN @ids
            """, new { ids = idArray }).ToArray();
        var tracks = rows.Select(MapTrack).ToList();
        AttachMetadata(tracks);
        return tracks;
    }

    private static TrackRecord MapTrack(dynamic row) => new()
    {
        Id = Guid.Parse((string)row.id),
        FolderId = Guid.Parse((string)row.folder_id),
        FileName = (string)row.file_name,
        Extension = (string)row.extension,
        RootName = (string)row.root_name,
        RootPath = (string)row.root_path,
        FolderRelativePath = (string)row.relative_path,
        Size = (long)row.size,
        DateModified = new DateTimeOffset((long)row.date_modified_ticks, TimeSpan.Zero),
        DurationSeconds = (double)row.duration_seconds,
        BitrateKbps = row.bitrate_kbps is null ? null : (int?)(long)row.bitrate_kbps,
        IsVariableBitrate = (long)row.is_variable_bitrate != 0,
        ImportBatchId = row.import_batch_id is null ? null : Guid.Parse((string)row.import_batch_id),
        Rating = row.rating is null ? null : (int?)(long)row.rating,
        Rejected = (long)row.rejected != 0,
        IsMissing = (long)row.is_missing != 0
    };

    private void AttachMetadata(List<TrackRecord> tracks)
    {
        if (tracks.Count == 0) return;
        var ids = tracks.Select(x => x.Id.ToString()).ToArray();
        var keywordRows = Connection.Query("""
            SELECT tk.track_id, k.name FROM track_keywords tk
            JOIN keywords k ON k.id=tk.keyword_id
            WHERE tk.track_id IN @ids ORDER BY k.name COLLATE NOCASE
            """, new { ids });
        var keywordLookup = keywordRows.GroupBy(x => Guid.Parse((string)x.track_id))
            .ToDictionary(g => g.Key, g => g.Select(x => (string)x.name).ToArray());
        var collectionRows = Connection.Query("""
            SELECT ct.track_id, c.name FROM collection_tracks ct
            JOIN collection_nodes c ON c.id=ct.collection_id
            WHERE ct.track_id IN @ids ORDER BY c.name COLLATE NOCASE
            """, new { ids });
        var collectionLookup = collectionRows.GroupBy(x => Guid.Parse((string)x.track_id))
            .ToDictionary(g => g.Key, g => g.Select(x => (string)x.name).ToArray());

        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            tracks[i] = track with
            {
                Keywords = keywordLookup.TryGetValue(track.Id, out var keywords) ? keywords : [],
                Collections = collectionLookup.TryGetValue(track.Id, out var collections) ? collections : []
            };
        }
    }

    private void RebuildSearchText(Guid trackId)
    {
        var row = Connection.QuerySingle("""
            SELECT f.relative_path, t.file_name FROM tracks t
            JOIN folders f ON f.id=t.folder_id WHERE t.id=@id
            """, new { id = trackId.ToString() });
        var keywords = Connection.Query<string>("""
            SELECT k.name FROM track_keywords tk JOIN keywords k ON k.id=tk.keyword_id
            WHERE tk.track_id=@id
            """, new { id = trackId.ToString() });
        var text = SearchNormalizer.BuildSearchText((string)row.relative_path, (string)row.file_name, keywords);
        Connection.Execute("UPDATE tracks SET search_text=@text WHERE id=@id", new { text, id = trackId.ToString() });
    }
}
