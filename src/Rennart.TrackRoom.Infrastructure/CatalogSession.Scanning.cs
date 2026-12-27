using Dapper;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Search;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Infrastructure;

public sealed record ScanProgress(string CurrentPath, int ProcessedFiles, int TotalFiles);

public sealed partial class CatalogSession
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".mid", ".midi" };

    public Guid AddRoot(string path)
    {
        path = Path.GetFullPath(path);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException(path);

        var roots = Connection.Query("SELECT id, full_path FROM roots").Select(x => new
        {
            Id = Guid.Parse((string)x.id),
            Path = (string)x.full_path
        }).ToList();

        var containing = roots.FirstOrDefault(x => IsParentOf(x.Path, path));
        if (containing is not null)
        {
            var relative = Path.GetRelativePath(containing.Path, path);
            return EnsureFolderPath(containing.Id, relative).Id;
        }

        var exact = roots.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return Connection.ExecuteScalar<Guid>("SELECT id FROM folders WHERE root_id=@id AND parent_id IS NULL", new { id = exact.Id.ToString() });

        var nested = roots.Where(x => IsParentOf(path, x.Path)).ToList();
        if (nested.Count > 1)
            throw new InvalidOperationException("The selected folder contains multiple catalog roots. Promote one root at a time.");
        if (nested.Count == 1)
            return PromoteRoot(nested[0].Id, nested[0].Path, path);

        var rootId = NewGuid();
        var folderId = NewGuid();
        var name = GetDirectoryName(path);
        using var transaction = Connection.BeginTransaction();
        Connection.Execute("INSERT INTO roots(id,name,full_path) VALUES(@id,@name,@path)", new { id = rootId.ToString(), name, path }, transaction);
        Connection.Execute("INSERT INTO folders(id,root_id,parent_id,relative_path,name,is_missing) VALUES(@id,@rootId,NULL,'',@name,0)",
            new { id = folderId.ToString(), rootId = rootId.ToString(), name }, transaction);
        transaction.Commit();
        MarkDirty();
        return folderId;
    }

    private Guid PromoteRoot(Guid rootId, string oldPath, string newPath)
    {
        var oldRoot = Connection.QuerySingle("SELECT id, relative_path FROM folders WHERE root_id=@id AND parent_id IS NULL", new { id = rootId.ToString() });
        var oldRootFolderId = Guid.Parse((string)oldRoot.id);
        var prefix = Path.GetRelativePath(newPath, oldPath);
        var newRootFolderId = NewGuid();
        var name = GetDirectoryName(newPath);
        using var transaction = Connection.BeginTransaction();
        Connection.Execute("UPDATE roots SET full_path=@newPath,name=@name WHERE id=@rootId", new { newPath, name, rootId = rootId.ToString() }, transaction);
        Connection.Execute("UPDATE folders SET relative_path=@prefix,name=@name,is_missing=0 WHERE id=@id",
            new { prefix, name = GetDirectoryName(oldPath), id = oldRootFolderId.ToString() }, transaction);
        Connection.Execute("""
            UPDATE folders SET relative_path=@prefix || @separator || relative_path
            WHERE root_id=@rootId AND id<>@oldRootId
            """, new { prefix, separator = Path.DirectorySeparatorChar.ToString(), rootId = rootId.ToString(), oldRootId = oldRootFolderId.ToString() }, transaction);
        Connection.Execute("INSERT INTO folders(id,root_id,parent_id,relative_path,name,is_missing) VALUES(@id,@rootId,NULL,'',@name,0)",
            new { id = newRootFolderId.ToString(), rootId = rootId.ToString(), name }, transaction);
        Connection.Execute("UPDATE folders SET parent_id=@newParent WHERE id=@oldRoot", new { newParent = newRootFolderId.ToString(), oldRoot = oldRootFolderId.ToString() }, transaction);
        transaction.Commit();
        foreach (var track in Connection.Query<Guid>("SELECT id FROM tracks WHERE folder_id IN (SELECT id FROM folders WHERE root_id=@rootId)", new { rootId = rootId.ToString() }))
            RebuildSearchText(track);
        MarkDirty();
        return newRootFolderId;
    }

    public OperationReport RescanFolders(IReadOnlyCollection<Guid> folderIds, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var issues = new List<OperationIssue>();
        var processed = 0;
        var total = 0;
        Guid? importBatchId = null;
        foreach (var folderId in folderIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rootPath = GetFolderFullPath(folderId);
            if (!Directory.Exists(rootPath))
            {
                MarkFolderTreeMissing(folderId, true);
                issues.Add(new OperationIssue(rootPath, "The folder is not available."));
                continue;
            }
            var visitedFolders = new HashSet<Guid>();
            ScanFolderRecursive(folderId, visitedFolders, ref processed, ref total, ref importBatchId, progress, issues, cancellationToken);
            MarkUnvisitedFoldersMissing(folderId, visitedFolders);
        }
        MarkDirty();
        return new OperationReport(processed, issues.Count, issues);
    }

    public OperationReport ValidateCatalog(CancellationToken cancellationToken = default)
    {
        var issues = new List<OperationIssue>();
        var roots = Connection.Query("SELECT id, full_path FROM roots").ToArray();
        var availableRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var available = Directory.Exists((string)root.full_path);
            if (available) availableRoots.Add((string)root.id);
            else
            {
                Connection.Execute("UPDATE folders SET is_missing=1 WHERE root_id=@id", new { id = (string)root.id });
                Connection.Execute("UPDATE tracks SET is_missing=1 WHERE folder_id IN (SELECT id FROM folders WHERE root_id=@id)", new { id = (string)root.id });
                issues.Add(new OperationIssue((string)root.full_path, "The catalog root is not available."));
            }
        }

        var folders = Connection.Query("SELECT folders.id, root_id, full_path, relative_path FROM folders JOIN roots ON roots.id=folders.root_id").ToArray();
        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exists = availableRoots.Contains((string)folder.root_id) && Directory.Exists(Path.Combine((string)folder.full_path, (string)folder.relative_path));
            Connection.Execute("UPDATE folders SET is_missing=@missing WHERE id=@id", new { missing = exists ? 0 : 1, id = (string)folder.id });
        }

        var tracks = Connection.Query("SELECT t.id, r.full_path, f.relative_path, t.file_name FROM tracks t JOIN folders f ON f.id=t.folder_id JOIN roots r ON r.id=f.root_id").ToArray();
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rootId = Connection.ExecuteScalar<string>("SELECT root_id FROM folders WHERE id=(SELECT folder_id FROM tracks WHERE id=@id)", new { id = (string)track.id }) ?? throw new InvalidOperationException("The track root was not found.");
            var exists = availableRoots.Contains(rootId) && File.Exists(Path.Combine((string)track.full_path, (string)track.relative_path, (string)track.file_name));
            Connection.Execute("UPDATE tracks SET is_missing=@missing WHERE id=@id", new { missing = exists ? 0 : 1, id = (string)track.id });
        }
        MarkDirty();
        return new OperationReport(tracks.Length, issues.Count, issues);
    }

    private void ScanFolderRecursive(Guid folderId, HashSet<Guid> visited, ref int processed, ref int total,
        ref Guid? importBatchId, IProgress<ScanProgress>? progress, List<OperationIssue> issues, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        visited.Add(folderId);
        var path = GetFolderFullPath(folderId);
        Connection.Execute("UPDATE folders SET is_missing=0 WHERE id=@id", new { id = folderId.ToString() });
        string[] files;
        string[] directories;
        try
        {
            files = Directory.EnumerateFiles(path).Where(x => AudioExtensions.Contains(Path.GetExtension(x))).ToArray();
            directories = Directory.EnumerateDirectories(path).Where(x => !IsReparsePoint(x)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new OperationIssue(path, ex.Message));
            return;
        }

        total += files.Length;
        var known = Connection.Query("SELECT id,file_name,size,date_modified_ticks,bitrate_kbps,is_variable_bitrate FROM tracks WHERE folder_id=@id", new { id = folderId.ToString() }).ToArray();
        var knownByName = known.ToDictionary(x => (string)x.file_name, StringComparer.OrdinalIgnoreCase);
        var diskNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            diskNames.Add(info.Name);
            try
            {
                if (knownByName.TryGetValue(info.Name, out var existing))
                {
                    var id = Guid.Parse((string)existing.id);
                    var changed = (long)existing.size != info.Length || (long)existing.date_modified_ticks != info.LastWriteTimeUtc.Ticks;
                    var duration = changed ? ReadDurationSafely(file) : Connection.ExecuteScalar<double>("SELECT duration_seconds FROM tracks WHERE id=@id", new { id = id.ToString() });
                    var readBitrate = changed || existing.bitrate_kbps is null;
                    var bitrate = readBitrate
                        ? ReadBitrateSafely(file)
                        : new AudioBitrateInfo((int?)(long)existing.bitrate_kbps, (long)existing.is_variable_bitrate != 0);
                    Connection.Execute("""
                        UPDATE tracks SET size=@size,date_modified_ticks=@ticks,duration_seconds=@duration,
                            bitrate_kbps=@bitrate,is_variable_bitrate=@variable,is_missing=0 WHERE id=@id
                        """, new { size = info.Length, ticks = info.LastWriteTimeUtc.Ticks, duration,
                            bitrate = bitrate.Kbps, variable = bitrate.IsVariable ? 1 : 0, id = id.ToString() });
                    if (changed) RebuildSearchText(id);
                }
                else
                {
                    var id = NewGuid();
                    importBatchId ??= CreateImportBatch();
                    var root = Connection.QuerySingle("SELECT f.relative_path FROM folders f WHERE f.id=@folderId", new { folderId = folderId.ToString() });
                    var search = SearchNormalizer.BuildSearchText((string)root.relative_path, info.Name);
                    var bitrate = ReadBitrateSafely(file);
                    Connection.Execute("""
                        INSERT INTO tracks(id,folder_id,file_name,extension,size,date_modified_ticks,duration_seconds,bitrate_kbps,is_variable_bitrate,import_batch_id,rating,rejected,is_missing,search_text)
                        VALUES(@id,@folderId,@name,@extension,@size,@ticks,@duration,@bitrate,@variable,@importBatchId,NULL,0,0,@search)
                        """, new
                        {
                            id = id.ToString(), folderId = folderId.ToString(), name = info.Name,
                            extension = info.Extension, size = info.Length, ticks = info.LastWriteTimeUtc.Ticks,
                            duration = ReadDurationSafely(file), bitrate = bitrate.Kbps,
                            variable = bitrate.IsVariable ? 1 : 0,
                            importBatchId = importBatchId.Value.ToString(), search
                        });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new OperationIssue(file, ex.Message));
            }
            processed++;
            progress?.Report(new ScanProgress(file, processed, total));
        }

        foreach (var missing in knownByName.Where(x => !diskNames.Contains(x.Key)))
            Connection.Execute("UPDATE tracks SET is_missing=1 WHERE id=@id", new { id = (string)missing.Value.id });

        foreach (var directory in directories)
        {
            var relative = Path.GetRelativePath(GetRootPathForFolder(folderId), directory);
            var child = EnsureFolderPath(GetRootIdForFolder(folderId)!.Value, relative);
            ScanFolderRecursive(child.Id, visited, ref processed, ref total, ref importBatchId, progress, issues, cancellationToken);
        }
    }

    private Guid CreateImportBatch()
    {
        var id = NewGuid();
        Connection.Execute("INSERT INTO import_batches(id,created_utc_ticks) VALUES(@id,@ticks)",
            new { id = id.ToString(), ticks = DateTime.UtcNow.Ticks });
        return id;
    }

    private double ReadDurationSafely(string path)
    {
        if (AudioDecoder is null) return 0;
        try { return AudioDecoder.ReadDurationSeconds(path); }
        catch { return 0; }
    }

    private AudioBitrateInfo ReadBitrateSafely(string path)
    {
        if (AudioDecoder is null) return new AudioBitrateInfo(null, false);
        try { return AudioDecoder.ReadBitrate(path); }
        catch { return new AudioBitrateInfo(null, false); }
    }

    private (Guid Id, string RootId) EnsureFolderPath(Guid rootId, string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || relativePath == ".")
            return (Connection.ExecuteScalar<Guid>("SELECT id FROM folders WHERE root_id=@rootId AND parent_id IS NULL", new { rootId = rootId.ToString() }), rootId.ToString());
        var existing = Connection.QuerySingleOrDefault("SELECT id FROM folders WHERE root_id=@rootId AND relative_path=@path", new { rootId = rootId.ToString(), path = relativePath });
        if (existing is not null) return (Guid.Parse((string)existing.id), rootId.ToString());

        var parentRelative = Path.GetDirectoryName(relativePath)?.Replace(Path.DirectorySeparatorChar, Path.DirectorySeparatorChar) ?? string.Empty;
        var parent = EnsureFolderPath(rootId, parentRelative);
        var id = NewGuid();
        var name = Path.GetFileName(relativePath);
        Connection.Execute("INSERT INTO folders(id,root_id,parent_id,relative_path,name,is_missing) VALUES(@id,@rootId,@parent,@path,@name,0)",
            new { id = id.ToString(), rootId = rootId.ToString(), parent = parent.Id.ToString(), path = relativePath, name });
        return (id, rootId.ToString());
    }

    private string GetRootPathForFolder(Guid folderId) => Connection.ExecuteScalar<string>("""
        SELECT r.full_path FROM roots r JOIN folders f ON f.root_id=r.id WHERE f.id=@id
        """, new { id = folderId.ToString() }) ?? throw new InvalidOperationException("The folder root was not found.");

    private void MarkFolderTreeMissing(Guid folderId, bool missing) => Connection.Execute("""
        WITH RECURSIVE tree(id) AS (SELECT id FROM folders WHERE id=@id UNION ALL SELECT f.id FROM folders f JOIN tree t ON f.parent_id=t.id)
        UPDATE folders SET is_missing=@missing WHERE id IN (SELECT id FROM tree)
        """, new { id = folderId.ToString(), missing = missing ? 1 : 0 });

    private void MarkUnvisitedFoldersMissing(Guid selectedFolderId, HashSet<Guid> visited)
    {
        var descendants = Connection.Query<Guid>("""
            WITH RECURSIVE tree(id) AS (SELECT id FROM folders WHERE id=@id UNION ALL SELECT f.id FROM folders f JOIN tree t ON f.parent_id=t.id)
            SELECT id FROM tree
            """, new { id = selectedFolderId.ToString() }).ToArray();
        foreach (var missingFolder in descendants.Where(x => !visited.Contains(x)))
        {
            Connection.Execute("UPDATE folders SET is_missing=1 WHERE id=@id", new { id = missingFolder.ToString() });
            Connection.Execute("UPDATE tracks SET is_missing=1 WHERE folder_id=@id", new { id = missingFolder.ToString() });
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static string GetDirectoryName(string path)
    {
        var name = new DirectoryInfo(path).Name;
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static bool IsParentOf(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return relative != "." && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar) && !Path.IsPathRooted(relative);
    }
}
