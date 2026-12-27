using Dapper;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    public OperationReport MoveOrCopyTracks(IReadOnlyCollection<Guid> trackIds, Guid destinationFolderId, bool copy)
    {
        if (!IsDestinationInCatalog(destinationFolderId)) throw new InvalidOperationException("The destination folder is not in the catalog.");
        var sources = GetTracks(trackIds).Where(x => !x.IsMissing).ToArray();
        var moveMappings = new List<MoveMapping>();
        var copyMappings = new List<CopyMapping>();
        var issues = new List<OperationIssue>();
        var succeeded = 0;

        void Apply()
        {
            issues.Clear(); succeeded = 0; moveMappings.Clear(); copyMappings.Clear();
            foreach (var source in sources)
            {
                if (!copy && source.FolderId == destinationFolderId)
                {
                    succeeded++;
                    continue;
                }
                var destinationDirectory = GetFolderFullPath(destinationFolderId);
                var destinationPath = Path.Combine(destinationDirectory, source.FileName);
                try
                {
                    if (!File.Exists(source.FullPath)) throw new FileNotFoundException("The source file is missing.", source.FullPath);
                    if (File.Exists(destinationPath)) throw new IOException("A file with the same name already exists.");
                    Directory.CreateDirectory(destinationDirectory);
                    if (copy)
                    {
                        File.Copy(source.FullPath, destinationPath);
                        var newId = NewGuid();
                        var newTrack = InsertTrackCopy(source, destinationFolderId, newId);
                        copyMappings.Add(new CopyMapping(source.Id, newTrack));
                    }
                    else
                    {
                        File.Move(source.FullPath, destinationPath);
                        UpdateTrackLocation(source.Id, destinationFolderId, source.FileName);
                        moveMappings.Add(new MoveMapping(source.Id, source.FolderId, destinationFolderId, source.FileName));
                    }
                    succeeded++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    issues.Add(new OperationIssue(source.FullPath, ex.Message));
                }
            }
            MarkDirty();
        }

        void UndoOperation()
        {
            if (copy)
            {
                foreach (var mapping in copyMappings)
                {
                    var path = mapping.NewTrack.FullPath;
                    if (File.Exists(path)) RequireSystemFiles().MoveToRecycleBin(path, false);
                    DeleteTrackInternal(mapping.NewTrack.Id);
                }
            }
            else
            {
                foreach (var mapping in moveMappings.AsEnumerable().Reverse())
                {
                    var newPath = Path.Combine(GetFolderFullPath(mapping.NewFolderId), mapping.FileName);
                    var oldPath = Path.Combine(GetFolderFullPath(mapping.OldFolderId), mapping.FileName);
                    if (File.Exists(newPath) && !File.Exists(oldPath)) File.Move(newPath, oldPath);
                    UpdateTrackLocation(mapping.TrackId, mapping.OldFolderId, mapping.FileName);
                }
            }
        }

        Undo.Execute(copy ? $"Copy {sources.Length} Track(s)" : $"Move {sources.Length} Track(s)", Apply, UndoOperation);
        return new OperationReport(succeeded, issues.Count, issues.ToArray());
    }

    private TrackRecord InsertTrackCopy(TrackRecord source, Guid destinationFolderId, Guid newId)
    {
        var copy = source with
        {
            Id = newId,
            FolderId = destinationFolderId,
            Rating = null,
            Rejected = false,
            IsMissing = false,
            ImportBatchId = null,
            Keywords = [],
            Collections = []
        };
        RestoreTrack(new TrackSnapshot(copy, []));
        return GetTrack(newId)!;
    }

    private void UpdateTrackLocation(Guid trackId, Guid folderId, string fileName)
    {
        Connection.Execute("UPDATE tracks SET folder_id=@folderId,file_name=@fileName,is_missing=0 WHERE id=@id",
            new { folderId = folderId.ToString(), fileName, id = trackId.ToString() });
        RebuildSearchText(trackId);
        MarkDirty();
    }

    public void RenameTrack(Guid trackId, string baseName)
    {
        baseName = ValidateBaseName(baseName);
        var track = GetTrack(trackId) ?? throw new InvalidOperationException("The track was not found.");
        if (track.IsMissing) throw new InvalidOperationException("A missing file cannot be renamed.");
        var newName = baseName + track.Extension;
        if (string.Equals(track.FileName, newName, StringComparison.OrdinalIgnoreCase)) return;
        var oldPath = track.FullPath;
        var newPath = Path.Combine(Path.GetDirectoryName(oldPath)!, newName);
        void Apply()
        {
            if (!File.Exists(oldPath)) throw new FileNotFoundException(oldPath);
            if (File.Exists(newPath)) throw new IOException("A file with this name already exists.");
            File.Move(oldPath, newPath);
            Connection.Execute("UPDATE tracks SET file_name=@name WHERE id=@id", new { name = newName, id = trackId.ToString() });
            RebuildSearchText(trackId);
            MarkDirty();
        }
        void UndoRename()
        {
            if (File.Exists(newPath) && !File.Exists(oldPath)) File.Move(newPath, oldPath);
            Connection.Execute("UPDATE tracks SET file_name=@name WHERE id=@id", new { name = track.FileName, id = trackId.ToString() });
            RebuildSearchText(trackId);
        }
        Undo.Execute($"Rename Track to '{newName}'", Apply, UndoRename);
    }

    public OperationReport DeleteTracksToRecycleBin(IReadOnlyCollection<Guid> trackIds)
    {
        var issues = new List<OperationIssue>();
        var succeeded = 0;
        foreach (var track in GetTracks(trackIds))
        {
            if (track.IsMissing) { issues.Add(new(track.FullPath, "The file is missing.")); continue; }
            try
            {
                RequireSystemFiles().MoveToRecycleBin(track.FullPath, false);
                DeleteTrackInternal(track.Id);
                succeeded++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                issues.Add(new(track.FullPath, ex.Message));
            }
        }
        return new OperationReport(succeeded, issues.Count, issues);
    }

    public Guid CreateFolder(Guid parentFolderId, string name)
    {
        name = ValidateBaseName(name);
        var parentPath = GetFolderFullPath(parentFolderId);
        var path = Path.Combine(parentPath, name);
        var rootId = GetRootIdForFolder(parentFolderId) ?? throw new InvalidOperationException("Root not found.");
        var relative = Path.GetRelativePath(GetRootPathForFolder(parentFolderId), path);
        var id = NewGuid();
        void Apply()
        {
            if (Directory.Exists(path)) throw new IOException("A folder with this name already exists.");
            Directory.CreateDirectory(path);
            InsertFolder(id, rootId, parentFolderId, relative, name, alwaysVisible: true);
            MarkDirty();
        }
        void UndoCreate()
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            Connection.Execute("DELETE FROM folders WHERE id=@id", new { id = id.ToString() });
            MarkDirty();
        }
        Undo.Execute($"Create Folder '{name}'", Apply, UndoCreate);
        return id;
    }

    public void RenameFolder(Guid folderId, string newName)
    {
        newName = ValidateBaseName(newName);
        var row = GetFolderRow(folderId);
        var oldPath = GetFolderFullPath(folderId);
        var newPath = Path.Combine(Path.GetDirectoryName(oldPath.TrimEnd(Path.DirectorySeparatorChar))!, newName);
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        var oldRootPath = GetRootPathForFolder(folderId);
        var isRoot = row.ParentId is null;
        var oldRelative = row.RelativePath;
        var newRelative = isRoot ? string.Empty : Path.Combine(Path.GetDirectoryName(oldRelative) ?? string.Empty, newName);
        void Apply()
        {
            if (Directory.Exists(newPath)) throw new IOException("A folder with this name already exists.");
            Directory.Move(oldPath, newPath);
            if (isRoot)
                Connection.Execute("UPDATE roots SET full_path=@newPath,name=@newName WHERE id=@rootId", new { newPath, newName, rootId = row.RootId.ToString() });
            Connection.Execute("UPDATE folders SET name=@newName WHERE id=@id", new { newName, id = folderId.ToString() });
            if (!isRoot) UpdateFolderRelativePaths(row.RootId, folderId, oldRelative, newRelative);
            MarkDirty();
        }
        void UndoRename()
        {
            if (Directory.Exists(newPath) && !Directory.Exists(oldPath)) Directory.Move(newPath, oldPath);
            if (isRoot)
                Connection.Execute("UPDATE roots SET full_path=@oldPath,name=@oldName WHERE id=@rootId", new { oldPath, oldName = row.Name, rootId = row.RootId.ToString() });
            Connection.Execute("UPDATE folders SET name=@oldName WHERE id=@id", new { oldName = row.Name, id = folderId.ToString() });
            if (!isRoot) UpdateFolderRelativePaths(row.RootId, folderId, newRelative, oldRelative);
            MarkDirty();
        }
        Undo.Execute($"Rename Folder to '{newName}'", Apply, UndoRename);
    }

    private void UpdateFolderRelativePaths(Guid rootId, Guid folderId, string oldPrefix, string newPrefix)
    {
        var rows = Connection.Query<(string, string)>("SELECT id,relative_path FROM folders WHERE root_id=@rootId", new { rootId = rootId.ToString() }).ToArray();
        foreach (var (idText, relative) in rows)
        {
            if (!string.Equals(relative, oldPrefix, StringComparison.OrdinalIgnoreCase) &&
                !relative.StartsWith(oldPrefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            var updated = newPrefix + relative[oldPrefix.Length..];
            Connection.Execute("UPDATE folders SET relative_path=@updated WHERE id=@id", new { updated, id = idText });
        }
        var tracks = Connection.Query<Guid>("SELECT id FROM tracks WHERE folder_id IN (SELECT id FROM folders WHERE root_id=@rootId)", new { rootId = rootId.ToString() });
        foreach (var trackId in tracks) RebuildSearchText(trackId);
    }

    public OperationReport DeleteFoldersToRecycleBin(IReadOnlyCollection<Guid> folderIds)
    {
        var issues = new List<OperationIssue>();
        var succeeded = 0;
        foreach (var folderId in GetEffectiveFolderRoots(folderIds))
        {
            var path = GetFolderFullPath(folderId);
            if (!CanDeleteFolderPhysically(folderId, out var reason))
            {
                issues.Add(new(path, reason));
                continue;
            }
            try
            {
                RequireSystemFiles().MoveToRecycleBin(path, true);
                DeleteFolderInternal(folderId);
                succeeded++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                issues.Add(new(path, ex.Message));
            }
        }
        return new OperationReport(succeeded, issues.Count, issues);
    }

    public bool CanDeleteFolderPhysically(Guid folderId, out string reason)
    {
        reason = string.Empty;
        var path = GetFolderFullPath(folderId);
        if (!Directory.Exists(path)) { reason = "The folder is not available."; return false; }
        try
        {
            var relativeRoot = Path.GetDirectoryName(path) is null ? path : path;
            var physicalEntries = Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
                .Select(x => Path.GetRelativePath(relativeRoot, x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var subtreeFolderIds = Connection.Query<Guid>("""
                WITH RECURSIVE tree(id) AS (SELECT id FROM folders WHERE id=@id
                UNION ALL SELECT f.id FROM folders f JOIN tree t ON f.parent_id=t.id)
                SELECT id FROM tree
                """, new { id = folderId.ToString() }).ToArray();
            var expectedDirectories = subtreeFolderIds.Where(x => x != folderId)
                .Select(x => Path.GetRelativePath(path, GetFolderFullPath(x)));
            var trackIds = Connection.Query<Guid>("SELECT id FROM tracks WHERE folder_id IN @ids",
                new { ids = subtreeFolderIds.Select(x => x.ToString()).ToArray() }).ToArray();
            var expectedFiles = GetTracks(trackIds).Select(x => Path.GetRelativePath(path, x.FullPath));
            var expected = expectedFiles.Concat(expectedDirectories).Select(NormalizeRelative).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var physical = physicalEntries.Select(NormalizeRelative).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (physical.Any(x => !expected.Contains(x)))
            {
                reason = "This folder contains items that are not included in the catalog.";
                return false;
            }
            if (expected.Any(x => !physical.Contains(x)))
            {
                reason = "The filesystem does not match the catalog. Run Rescan before deleting this folder.";
                return false;
            }
            var missing = Connection.ExecuteScalar<int>("""
                WITH RECURSIVE tree(id) AS (SELECT id FROM folders WHERE id=@id UNION ALL SELECT f.id FROM folders f JOIN tree t ON f.parent_id=t.id)
                SELECT COUNT(1) FROM tracks WHERE is_missing=1 AND folder_id IN (SELECT id FROM tree)
                """, new { id = folderId.ToString() });
            if (missing > 0) { reason = "The folder contains missing or outdated catalog entries. Run Rescan first."; return false; }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = ex.Message;
            return false;
        }
    }

    public void RemoveFoldersFromCatalog(IReadOnlyCollection<Guid> folderIds)
    {
        var snapshots = GetEffectiveFolderRoots(folderIds).Select(CaptureFolderSubtree).ToArray();
        if (snapshots.Length == 0) return;
        Undo.Execute($"Remove {snapshots.Length} Folder(s) from Catalog",
            () => { foreach (var snapshot in snapshots) DeleteFolderInternal(snapshot.Folders[0].Id); },
            () => { foreach (var snapshot in snapshots) RestoreFolderSubtree(snapshot); });
    }

    private void DeleteFolderInternal(Guid folderId)
    {
        var folder = GetFolderRow(folderId);
        if (folder.ParentId is null)
            Connection.Execute("DELETE FROM roots WHERE id=@id", new { id = folder.RootId.ToString() });
        else
            Connection.Execute("DELETE FROM folders WHERE id=@id", new { id = folderId.ToString() });
        MarkDirty();
    }

    private IReadOnlyList<Guid> GetEffectiveFolderRoots(IEnumerable<Guid> ids)
    {
        var selected = ids.Distinct().ToHashSet();
        return selected.Where(id =>
        {
            var parent = GetFolderRow(id).ParentId;
            while (parent.HasValue)
            {
                if (selected.Contains(parent.Value)) return false;
                parent = GetFolderRow(parent.Value).ParentId;
            }
            return true;
        }).ToArray();
    }

    private FolderSubtreeSnapshot CaptureFolderSubtree(Guid folderId)
    {
        var root = GetFolderRow(folderId);
        var folders = Connection.Query<FolderRow>("""
            WITH RECURSIVE tree(id,root_id,parent_id,relative_path,name,is_missing,always_visible) AS (
                SELECT id,root_id,parent_id,relative_path,name,is_missing,always_visible FROM folders WHERE id=@id
                UNION ALL SELECT f.id,f.root_id,f.parent_id,f.relative_path,f.name,f.is_missing,f.always_visible FROM folders f JOIN tree t ON f.parent_id=t.id
            ) SELECT id AS Id,root_id AS RootId,parent_id AS ParentId,relative_path AS RelativePath,name AS Name,is_missing AS IsMissing,always_visible AS AlwaysVisible FROM tree
            """, new { id = folderId.ToString() }).ToList();
        var tracks = Connection.Query<Guid>("SELECT id FROM tracks WHERE folder_id IN @ids", new { ids = folders.Select(x => x.Id.ToString()).ToArray() }).ToArray();
        var trackSnapshots = GetTracks(tracks).Select(CaptureSnapshot).ToArray();
        var rootRecord = root.ParentId is null ? Connection.QuerySingle<RootRow>("SELECT id AS Id,name AS Name,full_path AS FullPath FROM roots WHERE id=@id", new { id = root.RootId.ToString() }) : null;
        return new FolderSubtreeSnapshot(rootRecord, folders, trackSnapshots);
    }

    private void RestoreFolderSubtree(FolderSubtreeSnapshot snapshot)
    {
        if (snapshot.Root is not null)
            Connection.Execute("INSERT INTO roots(id,name,full_path) VALUES(@id,@name,@path)", new { id = snapshot.Root.Id.ToString(), name = snapshot.Root.Name, path = snapshot.Root.FullPath });
        foreach (var folder in snapshot.Folders)
            InsertFolder(folder.Id, folder.RootId, folder.ParentId, folder.RelativePath, folder.Name, folder.IsMissing, folder.AlwaysVisible);
        foreach (var track in snapshot.Tracks) RestoreTrack(track);
        MarkDirty();
    }

    private FolderRow GetFolderRow(Guid id) => Connection.QuerySingle<FolderRow>(
        "SELECT id AS Id,root_id AS RootId,parent_id AS ParentId,relative_path AS RelativePath,name AS Name,is_missing AS IsMissing,always_visible AS AlwaysVisible FROM folders WHERE id=@id", new { id = id.ToString() });

    private void InsertFolder(Guid id, Guid rootId, Guid? parentId, string relativePath, string name, bool isMissing = false, bool alwaysVisible = false)
    {
        Connection.Execute("INSERT INTO folders(id,root_id,parent_id,relative_path,name,is_missing,always_visible) VALUES(@id,@rootId,@parent,@relative,@name,@missing,@alwaysVisible)",
            new { id = id.ToString(), rootId = rootId.ToString(), parent = parentId?.ToString(), relative = relativePath, name,
                missing = isMissing ? 1 : 0, alwaysVisible = alwaysVisible ? 1 : 0 });
    }

    private static string ValidateBaseName(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new ArgumentException("Enter a valid name without a file extension.");
        return name;
    }

    private static string NormalizeRelative(string path) => path.Replace('/', '\\').TrimStart('\\');

    private Core.Services.ISystemFileOperations RequireSystemFiles() => SystemFiles ?? throw new InvalidOperationException("Windows file operations are not available.");

    private sealed record MoveMapping(Guid TrackId, Guid OldFolderId, Guid NewFolderId, string FileName);
    private sealed record CopyMapping(Guid SourceTrackId, TrackRecord NewTrack);
    private sealed record RootRow(Guid Id, string Name, string FullPath);
    private sealed record FolderRow(Guid Id, Guid RootId, Guid? ParentId, string RelativePath, string Name, bool IsMissing, bool AlwaysVisible);
    private sealed record FolderSubtreeSnapshot(RootRow? Root, IReadOnlyList<FolderRow> Folders, IReadOnlyList<TrackSnapshot> Tracks);
}
