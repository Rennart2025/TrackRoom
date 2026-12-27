using Dapper;
using Rennart.TrackRoom.Core.Search;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    public void SetRating(IReadOnlyCollection<Guid> trackIds, int? rating)
    {
        if (rating is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(rating));
        var ids = trackIds.Distinct().Select(x => x.ToString()).ToArray();
        if (ids.Length == 0) return;
        var old = Connection.Query<(string, int?)>("SELECT id,rating FROM tracks WHERE id IN @ids", new { ids })
            .ToDictionary(x => Guid.Parse(x.Item1), x => x.Item2);
        Undo.Execute($"Set Rating {(rating?.ToString() ?? "None")}",
            () => ApplyRatings(ids, rating),
            () => { foreach (var pair in old) ApplyRating(pair.Key, pair.Value); });
        MarkDirty();
    }

    private void ApplyRatings(string[] ids, int? rating)
    {
        Connection.Execute("UPDATE tracks SET rating=@rating WHERE id IN @ids", new { rating, ids });
        MarkDirty();
    }

    private void ApplyRating(Guid id, int? rating)
    {
        Connection.Execute("UPDATE tracks SET rating=@rating WHERE id=@id", new { rating, id = id.ToString() });
        MarkDirty();
    }

    public bool ToggleRejected(IReadOnlyCollection<Guid> trackIds)
    {
        var ids = trackIds.Distinct().Select(x => x.ToString()).ToArray();
        if (ids.Length == 0) return false;
        var old = Connection.Query<(string, long)>("SELECT id,rejected FROM tracks WHERE id IN @ids", new { ids })
            .ToDictionary(x => Guid.Parse(x.Item1), x => x.Item2 != 0);
        var target = old.Values.Any(x => !x);
        Undo.Execute(target ? "Reject Tracks" : "Clear Rejected",
            () => ApplyRejected(ids, target),
            () => { foreach (var pair in old) ApplyRejected(pair.Key, pair.Value); });
        return target;
    }

    public void SetRejected(IReadOnlyCollection<Guid> trackIds, bool rejected)
    {
        var ids = trackIds.Distinct().Select(x => x.ToString()).ToArray();
        if (ids.Length == 0) return;
        var old = Connection.Query<(string, long)>("SELECT id,rejected FROM tracks WHERE id IN @ids", new { ids })
            .ToDictionary(x => Guid.Parse(x.Item1), x => x.Item2 != 0);
        Undo.Execute(rejected ? "Reject Tracks" : "Clear Rejected",
            () => ApplyRejected(ids, rejected),
            () => { foreach (var pair in old) ApplyRejected(pair.Key, pair.Value); });
    }

    private void ApplyRejected(string[] ids, bool rejected)
    {
        Connection.Execute("UPDATE tracks SET rejected=@rejected WHERE id IN @ids", new { rejected = rejected ? 1 : 0, ids });
        MarkDirty();
    }

    private void ApplyRejected(Guid id, bool rejected)
    {
        Connection.Execute("UPDATE tracks SET rejected=@rejected WHERE id=@id", new { rejected = rejected ? 1 : 0, id = id.ToString() });
        MarkDirty();
    }

    public IReadOnlyList<Core.Models.KeywordRecord> GetKeywords() => Connection.Query<Core.Models.KeywordRecord>("""
        SELECT k.id, k.name, COUNT(tk.track_id) AS TrackCount FROM keywords k
        LEFT JOIN track_keywords tk ON tk.keyword_id=k.id
        GROUP BY k.id,k.name ORDER BY k.name COLLATE NOCASE
        """).ToArray();

    public void AddKeywords(IReadOnlyCollection<Guid> trackIds, string input)
    {
        var additions = ParseKeywords(input);
        if (additions.Count == 0) return;
        var ids = trackIds.Distinct().ToArray();
        var old = ids.ToDictionary(x => x, GetKeywordNames);
        var targets = ids.ToDictionary(x => x, x => old[x].Concat(additions).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        Undo.Execute("Add Keywords",
            () => { foreach (var pair in targets) SetKeywordsInternal(pair.Key, pair.Value); },
            () => { foreach (var pair in old) SetKeywordsInternal(pair.Key, pair.Value); });
    }

    public void ReplaceKeywords(IReadOnlyCollection<Guid> trackIds, string input)
    {
        var replacements = ParseKeywords(input);
        var ids = trackIds.Distinct().ToArray();
        var old = ids.ToDictionary(x => x, GetKeywordNames);
        Undo.Execute("Replace Keywords",
            () => { foreach (var id in ids) SetKeywordsInternal(id, replacements); },
            () => { foreach (var pair in old) SetKeywordsInternal(pair.Key, pair.Value); });
    }

    public void RemoveKeywordFromTracks(IReadOnlyCollection<Guid> trackIds, Guid keywordId)
    {
        var keyword = Connection.QuerySingleOrDefault("SELECT id,name FROM keywords WHERE id=@id", new { id = keywordId.ToString() });
        if (keyword is null) return;
        var ids = trackIds.Distinct().ToArray();
        var old = ids.ToDictionary(x => x, GetKeywordNames);
        Undo.Execute($"Remove Keyword '{(string)keyword.name}'",
            () => { foreach (var id in ids) SetKeywordsInternal(id, old[id].Where(x => !string.Equals(x, (string)keyword.name, StringComparison.OrdinalIgnoreCase)).ToArray()); },
            () => { foreach (var pair in old) SetKeywordsInternal(pair.Key, pair.Value); });
    }

    public void RenameKeyword(Guid keywordId, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("Keyword name cannot be empty.");
        var normalized = SearchNormalizer.Normalize(newName);
        var duplicate = Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM keywords WHERE normalized_name=@normalized AND id<>@id", new { normalized, id = keywordId.ToString() });
        if (duplicate > 0) throw new InvalidOperationException("A keyword with this name already exists.");
        var oldName = Connection.ExecuteScalar<string>("SELECT name FROM keywords WHERE id=@id", new { id = keywordId.ToString() }) ?? throw new InvalidOperationException("The keyword was not found.");
        var affected = Connection.Query<Guid>("SELECT track_id FROM track_keywords WHERE keyword_id=@id", new { id = keywordId.ToString() }).ToArray();
        Undo.Execute($"Rename Keyword '{oldName}'",
            () => RenameKeywordInternal(keywordId, newName, affected),
            () => RenameKeywordInternal(keywordId, oldName, affected));
    }

    private void RenameKeywordInternal(Guid keywordId, string name, Guid[] affected)
    {
        Connection.Execute("UPDATE keywords SET name=@name,normalized_name=@normalized WHERE id=@id",
            new { name, normalized = SearchNormalizer.Normalize(name), id = keywordId.ToString() });
        foreach (var track in affected) RebuildSearchText(track);
        MarkDirty();
    }

    public void DeleteKeyword(Guid keywordId)
    {
        var row = Connection.QuerySingleOrDefault("SELECT id,name,normalized_name FROM keywords WHERE id=@id", new { id = keywordId.ToString() });
        if (row is null) return;
        var name = (string)row.name;
        var normalized = (string)row.normalized_name;
        var trackIds = Connection.Query<Guid>("SELECT track_id FROM track_keywords WHERE keyword_id=@id", new { id = keywordId.ToString() }).ToArray();
        Undo.Execute($"Delete Keyword '{name}'",
            () => DeleteKeywordInternal(keywordId, trackIds),
            () =>
            {
                Connection.Execute("INSERT INTO keywords(id,name,normalized_name) VALUES(@id,@name,@normalized)", new { id = keywordId.ToString(), name, normalized });
                foreach (var trackId in trackIds)
                    Connection.Execute("INSERT OR IGNORE INTO track_keywords(track_id,keyword_id) VALUES(@trackId,@keywordId)", new { trackId = trackId.ToString(), keywordId = keywordId.ToString() });
                foreach (var trackId in trackIds) RebuildSearchText(trackId);
                MarkDirty();
            });
    }

    private void DeleteKeywordInternal(Guid keywordId, Guid[] affected)
    {
        Connection.Execute("DELETE FROM keywords WHERE id=@id", new { id = keywordId.ToString() });
        foreach (var trackId in affected) RebuildSearchText(trackId);
        MarkDirty();
    }

    public void RemoveTracksFromCatalog(IReadOnlyCollection<Guid> trackIds)
    {
        var snapshots = GetTracks(trackIds).Select(CaptureSnapshot).ToArray();
        if (snapshots.Length == 0) return;
        Undo.Execute($"Remove {snapshots.Length} Track(s) from Catalog",
            () => { foreach (var snapshot in snapshots) DeleteTrackInternal(snapshot.Track.Id); },
            () => { foreach (var snapshot in snapshots) RestoreTrack(snapshot); });
    }

    private void DeleteTrackInternal(Guid id)
    {
        Connection.Execute("DELETE FROM tracks WHERE id=@id", new { id = id.ToString() });
        MarkDirty();
    }

    private void RestoreTrack(TrackSnapshot snapshot)
    {
        var track = snapshot.Track;
        Connection.Execute("""
            INSERT INTO tracks(id,folder_id,file_name,extension,size,date_modified_ticks,duration_seconds,bitrate_kbps,is_variable_bitrate,import_batch_id,rating,rejected,is_missing,search_text)
            VALUES(@id,@folderId,@name,@extension,@size,@ticks,@duration,@bitrate,@variable,@importBatchId,@rating,@rejected,@missing,'')
            """, new
            {
                id = track.Id.ToString(), folderId = track.FolderId.ToString(), name = track.FileName,
                extension = track.Extension, size = track.Size, ticks = track.DateModified.Ticks,
                duration = track.DurationSeconds, bitrate = track.BitrateKbps,
                variable = track.IsVariableBitrate ? 1 : 0,
                importBatchId = track.ImportBatchId?.ToString(),
                rating = track.Rating, rejected = track.Rejected ? 1 : 0,
                missing = track.IsMissing ? 1 : 0
            });
        SetKeywordsInternal(track.Id, track.Keywords);
        foreach (var membership in snapshot.Memberships)
            Connection.Execute("INSERT INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                new { collectionId = membership.CollectionId.ToString(), trackId = track.Id.ToString(), position = membership.Position });
        RebuildSearchText(track.Id);
        MarkDirty();
    }

    private IReadOnlyList<string> GetKeywordNames(Guid trackId) => Connection.Query<string>("""
        SELECT k.name FROM track_keywords tk JOIN keywords k ON k.id=tk.keyword_id
        WHERE tk.track_id=@id ORDER BY k.name COLLATE NOCASE
        """, new { id = trackId.ToString() }).ToArray();

    private void SetKeywordsInternal(Guid trackId, IEnumerable<string> keywordNames)
    {
        var desired = keywordNames.Select(x => x.Trim()).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Connection.Execute("DELETE FROM track_keywords WHERE track_id=@trackId", new { trackId = trackId.ToString() });
        foreach (var name in desired)
        {
            var normalized = SearchNormalizer.Normalize(name);
            var keywordId = Connection.ExecuteScalar<Guid?>("SELECT id FROM keywords WHERE normalized_name=@normalized", new { normalized });
            if (!keywordId.HasValue)
            {
                keywordId = NewGuid();
                Connection.Execute("INSERT INTO keywords(id,name,normalized_name) VALUES(@id,@name,@normalized)", new { id = keywordId.Value.ToString(), name, normalized });
            }
            Connection.Execute("INSERT INTO track_keywords(track_id,keyword_id) VALUES(@trackId,@keywordId)", new { trackId = trackId.ToString(), keywordId = keywordId.Value.ToString() });
        }
        RebuildSearchText(trackId);
        MarkDirty();
    }

    private static IReadOnlyList<string> ParseKeywords(string input) => input
        .Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private sealed record TrackSnapshot(Core.Models.TrackRecord Track, IReadOnlyList<Core.Models.CollectionMembership> Memberships)
    {
        public static TrackSnapshot Capture(Core.Models.TrackRecord track, CatalogSession? session = null)
            => new(track, []);
    }

    private TrackSnapshot CaptureSnapshot(Core.Models.TrackRecord track)
    {
        var memberships = Connection.Query<Core.Models.CollectionMembership>("""
            SELECT ct.collection_id AS CollectionId,c.name AS CollectionName,ct.position AS Position
            FROM collection_tracks ct JOIN collection_nodes c ON c.id=ct.collection_id WHERE ct.track_id=@id
            """, new { id = track.Id.ToString() }).ToArray();
        return new TrackSnapshot(track, memberships);
    }
}
