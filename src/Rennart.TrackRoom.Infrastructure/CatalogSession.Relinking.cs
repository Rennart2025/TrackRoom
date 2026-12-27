using Dapper;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Infrastructure;

public enum RatingMergeChoice
{
    Available,
    Missing,
    Higher,
    Lower
}

public sealed record MergePair(Guid MissingTrackId, Guid AvailableTrackId);

public sealed partial class CatalogSession
{
    public Guid LocateFile(Guid missingTrackId, string newPath, RatingMergeChoice ratingChoice = RatingMergeChoice.Available)
    {
        var missing = GetTrack(missingTrackId) ?? throw new InvalidOperationException("The missing track was not found.");
        newPath = Path.GetFullPath(newPath);
        if (!File.Exists(newPath)) throw new FileNotFoundException(newPath);
        if (!string.Equals(Path.GetExtension(newPath), missing.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The replacement file must have the same audio format.");
        var root = FindRootForPath(newPath) ?? throw new InvalidOperationException("The file must be inside a connected catalog root.");
        var rootPath = Connection.ExecuteScalar<string>("SELECT full_path FROM roots WHERE id=@id", new { id = root.Id.ToString() }) ?? throw new InvalidOperationException("The catalog root was not found.");
        var relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(rootPath, newPath)) ?? string.Empty;
        var folder = EnsureFolderPath(root.Id, relativeDirectory);
        var fileName = Path.GetFileName(newPath);
        var existingId = Connection.ExecuteScalar<Guid?>("SELECT id FROM tracks WHERE folder_id=@folderId AND file_name=@fileName",
            new { folderId = folder.Id.ToString(), fileName });
        if (existingId.HasValue && existingId.Value != missingTrackId)
        {
            MergeRecords([new MergePair(missingTrackId, existingId.Value)], ratingChoice);
            return existingId.Value;
        }

        var old = CaptureSnapshot(missing);
        var info = new FileInfo(newPath);
        void Apply() => ApplyFileLocation(missingTrackId, folder.Id, fileName, info);
        void UndoLocation() => RestoreTrackLocation(missingTrackId, old.Track);
        Undo.Execute($"Locate File '{missing.FileName}'", Apply, UndoLocation);
        return missingTrackId;
    }

    private void ApplyFileLocation(Guid trackId, Guid folderId, string fileName, FileInfo info)
    {
        var duration = ReadDurationSafely(info.FullName);
        var bitrate = ReadBitrateSafely(info.FullName);
        Connection.Execute("""
            UPDATE tracks SET folder_id=@folderId,file_name=@fileName,size=@size,date_modified_ticks=@ticks,
                duration_seconds=@duration,bitrate_kbps=@bitrate,is_variable_bitrate=@variable,is_missing=0 WHERE id=@id
            """, new { folderId = folderId.ToString(), fileName, size = info.Length, ticks = info.LastWriteTimeUtc.Ticks,
                duration, bitrate = bitrate.Kbps, variable = bitrate.IsVariable ? 1 : 0, id = trackId.ToString() });
        RebuildSearchText(trackId);
        MarkDirty();
    }

    private void RestoreTrackLocation(Guid trackId, TrackRecord old)
    {
        Connection.Execute("""
            UPDATE tracks SET folder_id=@folderId,file_name=@fileName,size=@size,date_modified_ticks=@ticks,
                duration_seconds=@duration,bitrate_kbps=@bitrate,is_variable_bitrate=@variable,is_missing=@missing WHERE id=@id
            """, new
            {
                folderId = old.FolderId.ToString(), fileName = old.FileName, size = old.Size,
                ticks = old.DateModified.Ticks, duration = old.DurationSeconds,
                bitrate = old.BitrateKbps, variable = old.IsVariableBitrate ? 1 : 0,
                missing = old.IsMissing ? 1 : 0,
                id = trackId.ToString()
            });
        RebuildSearchText(trackId);
        MarkDirty();
    }

    public void LocateRoot(Guid rootFolderId, string newPath)
    {
        var folder = GetFolderRow(rootFolderId);
        if (folder.ParentId is not null) throw new InvalidOperationException("Use Locate Folder for a non-root folder.");
        newPath = Path.GetFullPath(newPath);
        if (!Directory.Exists(newPath)) throw new DirectoryNotFoundException(newPath);
        var duplicate = Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM roots WHERE full_path=@path AND id<>@id", new { path = newPath, id = folder.RootId.ToString() });
        if (duplicate > 0) throw new InvalidOperationException("Another catalog root already uses this path.");
        var oldPath = GetRootPathForFolder(rootFolderId);
        var oldName = Connection.ExecuteScalar<string>("SELECT name FROM roots WHERE id=@id", new { id = folder.RootId.ToString() });
        var newName = GetDirectoryName(newPath);
        void Apply()
        {
            Connection.Execute("UPDATE roots SET full_path=@path,name=@name WHERE id=@id", new { path = newPath, name = newName, id = folder.RootId.ToString() });
            Connection.Execute("UPDATE folders SET name=@name,is_missing=0 WHERE id=@folderId", new { name = newName, folderId = rootFolderId.ToString() });
            ValidateRootFiles(folder.RootId);
            MarkDirty();
        }
        void UndoLocation()
        {
            Connection.Execute("UPDATE roots SET full_path=@path,name=@name WHERE id=@id", new { path = oldPath, name = oldName, id = folder.RootId.ToString() });
            Connection.Execute("UPDATE folders SET name=@name WHERE id=@folderId", new { name = oldName, folderId = rootFolderId.ToString() });
            ValidateRootFiles(folder.RootId);
            MarkDirty();
        }
        Undo.Execute($"Locate Catalog Root '{oldName}'", Apply, UndoLocation);
    }

    public void LocateFolder(Guid folderId, string newPath, RatingMergeChoice ratingChoice = RatingMergeChoice.Available)
    {
        var selected = GetFolderRow(folderId);
        if (selected.ParentId is null)
        {
            LocateRoot(folderId, newPath);
            return;
        }
        if (!selected.IsMissing) throw new InvalidOperationException("The selected folder is not missing.");
        newPath = Path.GetFullPath(newPath);
        if (!Directory.Exists(newPath)) throw new DirectoryNotFoundException(newPath);
        var oldPath = GetFolderFullPath(folderId);
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            ValidateRootFiles(selected.RootId);
            MarkDirty();
            return;
        }
        if (IsParentOf(oldPath, newPath)) throw new InvalidOperationException("A folder cannot be relinked inside its own subtree.");

        var subtree = Connection.Query<FolderRow>("""
            WITH RECURSIVE tree(id) AS (
                SELECT id FROM folders WHERE id=@id
                UNION ALL SELECT f.id FROM folders f JOIN tree t ON f.parent_id=t.id
            )
            SELECT f.id AS Id,f.root_id AS RootId,f.parent_id AS ParentId,f.relative_path AS RelativePath,f.name AS Name,f.is_missing AS IsMissing,f.always_visible AS AlwaysVisible
            FROM folders f WHERE f.id IN (SELECT id FROM tree)
            """, new { id = folderId.ToString() }).OrderBy(x => x.RelativePath.Length).ToArray();
        var subtreeIds = subtree.Select(x => x.Id).ToHashSet();
        var targetRoot = FindRootForDirectory(newPath);
        var createsRoot = targetRoot is null;
        var newRootId = createsRoot ? NewGuid() : targetRoot!.Value.Id;
        var newRootPath = createsRoot ? newPath : targetRoot!.Value.Path;
        var newRelative = createsRoot ? string.Empty : Path.GetRelativePath(newRootPath, newPath);
        var newName = GetDirectoryName(newPath);

        Guid? newParentId = null;
        var createdParents = new List<FolderRow>();
        if (!createsRoot)
        {
            var parentRelative = Path.GetDirectoryName(newRelative) ?? string.Empty;
            var knownFolderIds = Connection.Query<Guid>("SELECT id FROM folders").ToHashSet();
            newParentId = EnsureFolderPath(newRootId, parentRelative).Id;
            if (subtreeIds.Contains(newParentId.Value)) throw new InvalidOperationException("A folder cannot be relinked inside its own subtree.");
            createdParents.AddRange(Connection.Query<Guid>("SELECT id FROM folders").Where(x => !knownFolderIds.Contains(x)).Select(GetFolderRow));
        }

        var destinations = subtree.ToDictionary(x => x.Id, row => row.Id == folderId
            ? newRelative
            : Path.Combine(newRelative, Path.GetRelativePath(selected.RelativePath, row.RelativePath)));
        var finalFolderIds = new Dictionary<Guid, Guid>();
        var collisions = new Dictionary<Guid, Guid>();
        foreach (var row in subtree)
        {
            var existing = Connection.ExecuteScalar<string?>("SELECT id FROM folders WHERE root_id=@rootId AND relative_path=@path",
                new { rootId = newRootId.ToString(), path = destinations[row.Id] });
            if (existing is not null && Guid.Parse(existing) != row.Id && !subtreeIds.Contains(Guid.Parse(existing)))
            {
                finalFolderIds[row.Id] = Guid.Parse(existing);
                collisions[row.Id] = Guid.Parse(existing);
            }
            else finalFolderIds[row.Id] = row.Id;
        }

        Guid? FinalParent(FolderRow row) => row.Id == folderId
            ? newParentId
            : row.ParentId.HasValue && finalFolderIds.TryGetValue(row.ParentId.Value, out var mapped) ? mapped : row.ParentId;

        var sourceTracks = CaptureFolderSubtree(folderId).Tracks;
        var moves = new List<FolderRelinkMove>();
        var merges = new List<MergeSnapshot>();
        foreach (var source in sourceTracks)
        {
            var destinationFolderId = finalFolderIds[source.Track.FolderId];
            var existingId = Connection.ExecuteScalar<Guid?>("SELECT id FROM tracks WHERE folder_id=@folderId AND file_name=@fileName",
                new { folderId = destinationFolderId.ToString(), fileName = source.Track.FileName });
            if (existingId.HasValue && existingId.Value != source.Track.Id)
                merges.Add(new MergeSnapshot(source, CaptureSnapshot(GetTrack(existingId.Value)!)));
            else moves.Add(new FolderRelinkMove(source, destinationFolderId));
        }

        void UpdateFinalFolder(FolderRow row, string relativePath)
        {
            Connection.Execute("""
                UPDATE folders SET root_id=@rootId,parent_id=@parentId,relative_path=@relativePath,name=@name
                WHERE id=@id
                """, new
                {
                    rootId = newRootId.ToString(), parentId = FinalParent(row)?.ToString(), relativePath,
                    name = row.Id == folderId ? newName : row.Name, id = row.Id.ToString()
                });
        }

        void RebuildAffectedSearchText()
        {
            foreach (var move in moves) RebuildSearchText(move.Source.Track.Id);
            foreach (var merge in merges) RebuildSearchText(merge.Available.Track.Id);
        }

        void Apply()
        {
            if (createsRoot && Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM roots WHERE id=@id", new { id = newRootId.ToString() }) == 0)
                Connection.Execute("INSERT INTO roots(id,name,full_path) VALUES(@id,@name,@path)",
                    new { id = newRootId.ToString(), name = newName, path = newPath });
            foreach (var parent in createdParents)
                if (Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM folders WHERE id=@id", new { id = parent.Id.ToString() }) == 0)
                    InsertFolder(parent.Id, parent.RootId, parent.ParentId, parent.RelativePath, parent.Name, parent.IsMissing, parent.AlwaysVisible);

            foreach (var row in subtree.Where(x => !collisions.ContainsKey(x.Id)))
                UpdateFinalFolder(row, $".trackroom-relink-{row.Id:N}");
            ValidateRootFiles(newRootId);

            foreach (var merge in merges) ApplyMerge(merge, ratingChoice);
            foreach (var move in moves)
                Connection.Execute("UPDATE tracks SET folder_id=@folderId WHERE id=@id",
                    new { folderId = move.DestinationFolderId.ToString(), id = move.Source.Track.Id.ToString() });

            foreach (var row in subtree.Where(x => collisions.ContainsKey(x.Id)).OrderByDescending(x => x.RelativePath.Length))
                Connection.Execute("DELETE FROM folders WHERE id=@id", new { id = row.Id.ToString() });
            foreach (var row in subtree.Where(x => !collisions.ContainsKey(x.Id))) UpdateFinalFolder(row, destinations[row.Id]);

            ValidateRootFiles(selected.RootId);
            if (newRootId != selected.RootId) ValidateRootFiles(newRootId);
            RebuildAffectedSearchText();
            MarkDirty();
        }

        void UndoLocation()
        {
            foreach (var row in subtree.Where(x => !collisions.ContainsKey(x.Id)))
                UpdateFinalFolder(row, $".trackroom-undo-{row.Id:N}");
            foreach (var row in subtree.Where(x => collisions.ContainsKey(x.Id)))
                if (Connection.ExecuteScalar<int>("SELECT COUNT(1) FROM folders WHERE id=@id", new { id = row.Id.ToString() }) == 0)
                    InsertFolder(row.Id, row.RootId, row.ParentId, row.RelativePath, row.Name, row.IsMissing, row.AlwaysVisible);

            foreach (var move in moves)
                Connection.Execute("UPDATE tracks SET folder_id=@folderId,is_missing=@missing WHERE id=@id",
                    new { folderId = move.Source.Track.FolderId.ToString(), missing = move.Source.Track.IsMissing ? 1 : 0, id = move.Source.Track.Id.ToString() });
            foreach (var merge in merges.AsEnumerable().Reverse()) UndoMerge(merge);

            foreach (var row in subtree.Where(x => !collisions.ContainsKey(x.Id)))
                Connection.Execute("""
                    UPDATE folders SET root_id=@rootId,parent_id=@parentId,relative_path=@relativePath,name=@name,is_missing=@missing
                    WHERE id=@id
                    """, new
                    {
                        rootId = row.RootId.ToString(), parentId = row.ParentId?.ToString(), relativePath = row.RelativePath,
                        name = row.Name, missing = row.IsMissing ? 1 : 0, id = row.Id.ToString()
                    });
            foreach (var parent in createdParents.OrderByDescending(x => x.RelativePath.Length))
                Connection.Execute("DELETE FROM folders WHERE id=@id", new { id = parent.Id.ToString() });
            if (createsRoot) Connection.Execute("DELETE FROM roots WHERE id=@id", new { id = newRootId.ToString() });

            ValidateRootFiles(selected.RootId);
            if (newRootId != selected.RootId && !createsRoot) ValidateRootFiles(newRootId);
            RebuildAffectedSearchText();
            MarkDirty();
        }

        Undo.Execute($"Find Missing Folder '{selected.Name}'", Apply, UndoLocation);
    }

    private sealed record FolderRelinkMove(TrackSnapshot Source, Guid DestinationFolderId);

    private (Guid Id, string Path)? FindRootForDirectory(string path)
    {
        foreach (var root in Connection.Query("SELECT id,full_path FROM roots"))
        {
            var rootPath = (string)root.full_path;
            if (string.Equals(rootPath, path, StringComparison.OrdinalIgnoreCase) || IsParentOf(rootPath, path))
                return (Guid.Parse((string)root.id), rootPath);
        }
        return null;
    }

    private void ValidateRootFiles(Guid rootId)
    {
        var rootPath = Connection.ExecuteScalar<string>("SELECT full_path FROM roots WHERE id=@rootId", new { rootId = rootId.ToString() }) ?? throw new InvalidOperationException("The catalog root was not found.");
        var folders = Connection.Query("SELECT id,relative_path FROM folders WHERE root_id=@rootId", new { rootId = rootId.ToString() });
        foreach (var folder in folders)
            Connection.Execute("UPDATE folders SET is_missing=@missing WHERE id=@id", new { missing = Directory.Exists(Path.Combine(rootPath, (string)folder.relative_path)) ? 0 : 1, id = (string)folder.id });
        var rows = Connection.Query("SELECT id FROM tracks WHERE folder_id IN (SELECT id FROM folders WHERE root_id=@rootId)", new { rootId = rootId.ToString() });
        foreach (var row in rows)
        {
            var id = Guid.Parse((string)row.id);
            var track = GetTrack(id)!;
            Connection.Execute("UPDATE tracks SET is_missing=@missing WHERE id=@id", new { missing = File.Exists(track.FullPath) ? 0 : 1, id = id.ToString() });
        }
    }

    public void MergeRecords(IReadOnlyCollection<MergePair> pairs, RatingMergeChoice ratingChoice)
    {
        var snapshots = pairs.Select(x => new MergeSnapshot(CaptureSnapshot(GetTrack(x.MissingTrackId)!), CaptureSnapshot(GetTrack(x.AvailableTrackId)!))).ToArray();
        if (snapshots.Length == 0) return;
        Undo.Execute($"Merge {snapshots.Length} Track Record(s)",
            () => { foreach (var pair in snapshots) ApplyMerge(pair, ratingChoice); },
            () => { foreach (var pair in snapshots.Reverse()) UndoMerge(pair); });
    }

    private void ApplyMerge(MergeSnapshot pair, RatingMergeChoice choice)
    {
        var missing = pair.Missing.Track;
        var available = pair.Available.Track;
        if (available.IsMissing) throw new InvalidOperationException("The destination record must point to an available file.");
        var rating = ChooseRating(missing.Rating, available.Rating, choice);
        Connection.Execute("UPDATE tracks SET rating=@rating,rejected=@rejected WHERE id=@id",
            new { rating, rejected = missing.Rejected || available.Rejected ? 1 : 0, id = available.Id.ToString() });
        SetKeywordsInternal(available.Id, missing.Keywords.Concat(available.Keywords).Distinct(StringComparer.OrdinalIgnoreCase));
        var availableCollections = pair.Available.Memberships.Select(x => x.CollectionId).ToHashSet();
        foreach (var membership in pair.Missing.Memberships.Where(x => !availableCollections.Contains(x.CollectionId)))
            Connection.Execute("INSERT INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                new { collectionId = membership.CollectionId.ToString(), trackId = available.Id.ToString(), position = membership.Position });
        DeleteTrackInternal(missing.Id);
    }

    private void UndoMerge(MergeSnapshot pair)
    {
        var availableId = pair.Available.Track.Id;
        Connection.Execute("DELETE FROM collection_tracks WHERE track_id=@id", new { id = availableId.ToString() });
        Connection.Execute("UPDATE tracks SET rating=@rating,rejected=@rejected WHERE id=@id",
            new { rating = pair.Available.Track.Rating, rejected = pair.Available.Track.Rejected ? 1 : 0, id = availableId.ToString() });
        SetKeywordsInternal(availableId, pair.Available.Track.Keywords);
        foreach (var membership in pair.Available.Memberships)
            Connection.Execute("INSERT INTO collection_tracks(collection_id,track_id,position) VALUES(@collectionId,@trackId,@position)",
                new { collectionId = membership.CollectionId.ToString(), trackId = availableId.ToString(), position = membership.Position });
        RestoreTrack(pair.Missing);
        MarkDirty();
    }

    private static int? ChooseRating(int? missing, int? available, RatingMergeChoice choice)
    {
        if (missing.HasValue && available.HasValue)
        {
            if (missing.Value == available.Value) return available;
            return choice switch
            {
                RatingMergeChoice.Missing => missing,
                RatingMergeChoice.Higher => Math.Max(missing.Value, available.Value),
                RatingMergeChoice.Lower => Math.Min(missing.Value, available.Value),
                _ => available
            };
        }
        return available ?? missing;
    }

    private (Guid Id, string Path)? FindRootForPath(string path)
    {
        foreach (var root in Connection.Query("SELECT id,full_path FROM roots"))
        {
            var rootPath = (string)root.full_path;
            if (IsParentOf(rootPath, path))
                return (Guid.Parse((string)root.id), rootPath);
        }
        return null;
    }

    private sealed record MergeSnapshot(TrackSnapshot Missing, TrackSnapshot Available);
}
