using Dapper;
using Microsoft.Data.Sqlite;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Operations;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession : IDisposable
{
    private const int SchemaVersion = 3;
    private bool _dirty;
    private bool _disposed;
    private FileStream _catalogLock;

    private CatalogSession(SqliteConnection connection, string catalogPath, FileStream catalogLock)
    {
        Connection = connection;
        CatalogPath = catalogPath;
        _catalogLock = catalogLock;
        Undo = new UndoService();
    }

    internal SqliteConnection Connection { get; private set; }
    public string CatalogPath { get; private set; }
    public string CatalogName => Path.GetFileNameWithoutExtension(CatalogPath);
    public string CachePath => Path.ChangeExtension(CatalogPath, ".rtrcache");
    public string BackupPath => Path.ChangeExtension(CatalogPath, ".backups");
    public UndoService Undo { get; }
    public ISystemFileOperations? SystemFiles { get; set; }
    public IAudioDecoder? AudioDecoder { get; set; }

    public static CatalogSession Create(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
            throw new IOException("A catalog already exists at the selected location.");
        var catalogLock = AcquireLock(path);
        CatalogSession? session = null;
        try
        {
            session = new CatalogSession(OpenConnection(path), path, catalogLock);
            session.InitializeSchema();
        }
        catch
        {
            session?.Connection.Dispose();
            ReleaseLock(catalogLock, path);
            throw;
        }
        Directory.CreateDirectory(session.CachePath);
        Directory.CreateDirectory(session.BackupPath);
        return session;
    }

    public static CatalogSession Open(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("The catalog file was not found.", path);
        var catalogLock = AcquireLock(path);
        CatalogSession session;
        try { session = new CatalogSession(OpenConnection(path), path, catalogLock); }
        catch { ReleaseLock(catalogLock, path); throw; }
        int version;
        try { version = session.Connection.ExecuteScalar<int>("PRAGMA user_version"); }
        catch { session.Close(false); throw; }
        if (version <= 0)
        {
            session.Dispose();
            throw new InvalidDataException("The selected file is not a valid TrackRoom catalog.");
        }
        if (version > SchemaVersion)
        {
            session.Dispose();
            throw new InvalidDataException("This catalog was created by a newer version of TrackRoom.");
        }
        try
        {
            if (version < SchemaVersion) session.MigrateSchema(version);
        }
        catch
        {
            session.Close(false);
            throw;
        }
        Directory.CreateDirectory(session.CachePath);
        Directory.CreateDirectory(session.BackupPath);
        return session;
    }

    private static SqliteConnection OpenConnection(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");
        connection.Open();
        connection.Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA journal_mode=DELETE;");
        return connection;
    }

    private static FileStream AcquireLock(string catalogPath)
    {
        var lockPath = catalogPath + ".lock";
        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            stream.SetLength(0);
            using var writer = new StreamWriter(stream, leaveOpen: true);
            writer.Write(Environment.ProcessId);
            writer.Flush();
            return stream;
        }
        catch (IOException ex)
        {
            throw new IOException("This catalog is already open in another TrackRoom instance.", ex);
        }
    }

    private static void ReleaseLock(FileStream stream, string catalogPath)
    {
        stream.Dispose();
        try { File.Delete(catalogPath + ".lock"); } catch { }
    }

    private void InitializeSchema()
    {
        Connection.Execute("""
            CREATE TABLE roots(
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                full_path TEXT NOT NULL COLLATE NOCASE UNIQUE
            );
            CREATE TABLE folders(
                id TEXT PRIMARY KEY,
                root_id TEXT NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
                parent_id TEXT REFERENCES folders(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL COLLATE NOCASE,
                name TEXT NOT NULL,
                is_missing INTEGER NOT NULL DEFAULT 0,
                always_visible INTEGER NOT NULL DEFAULT 0,
                UNIQUE(root_id, relative_path)
            );
            CREATE TABLE import_batches(
                id TEXT PRIMARY KEY,
                created_utc_ticks INTEGER NOT NULL
            );
            CREATE TABLE tracks(
                id TEXT PRIMARY KEY,
                folder_id TEXT NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
                file_name TEXT NOT NULL COLLATE NOCASE,
                extension TEXT NOT NULL,
                size INTEGER NOT NULL DEFAULT 0,
                date_modified_ticks INTEGER NOT NULL DEFAULT 0,
                duration_seconds REAL NOT NULL DEFAULT 0,
                bitrate_kbps INTEGER NULL,
                is_variable_bitrate INTEGER NOT NULL DEFAULT 0,
                import_batch_id TEXT NULL REFERENCES import_batches(id),
                rating INTEGER NULL,
                rejected INTEGER NOT NULL DEFAULT 0,
                is_missing INTEGER NOT NULL DEFAULT 0,
                search_text TEXT NOT NULL DEFAULT '',
                UNIQUE(folder_id, file_name)
            );
            CREATE TABLE keywords(
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                normalized_name TEXT NOT NULL UNIQUE
            );
            CREATE TABLE track_keywords(
                track_id TEXT NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                keyword_id TEXT NOT NULL REFERENCES keywords(id) ON DELETE CASCADE,
                PRIMARY KEY(track_id, keyword_id)
            );
            CREATE TABLE collection_nodes(
                id TEXT PRIMARY KEY,
                parent_group_id TEXT REFERENCES collection_nodes(id) ON DELETE CASCADE,
                kind INTEGER NOT NULL,
                name TEXT NOT NULL
            );
            CREATE TABLE collection_tracks(
                collection_id TEXT NOT NULL REFERENCES collection_nodes(id) ON DELETE CASCADE,
                track_id TEXT NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                PRIMARY KEY(collection_id, track_id)
            );
            CREATE INDEX ix_folders_parent ON folders(parent_id);
            CREATE INDEX ix_tracks_folder ON tracks(folder_id);
            CREATE INDEX ix_tracks_rating ON tracks(rating);
            CREATE INDEX ix_tracks_rejected ON tracks(rejected);
            CREATE INDEX ix_collection_tracks_track ON collection_tracks(track_id);
            CREATE INDEX ix_collection_nodes_parent ON collection_nodes(parent_group_id);
            CREATE INDEX ix_tracks_import_batch ON tracks(import_batch_id);
            PRAGMA user_version=3;
            """);
        _dirty = false;
    }

    private void MigrateSchema(int version)
    {
        using var transaction = Connection.BeginTransaction();
        if (version < 2)
        {
            Connection.Execute("ALTER TABLE folders ADD COLUMN always_visible INTEGER NOT NULL DEFAULT 0", transaction: transaction);
            Connection.Execute("ALTER TABLE tracks ADD COLUMN bitrate_kbps INTEGER NULL", transaction: transaction);
            Connection.Execute("ALTER TABLE tracks ADD COLUMN is_variable_bitrate INTEGER NOT NULL DEFAULT 0", transaction: transaction);
        }
        if (version < 3)
        {
            Connection.Execute("""
                CREATE TABLE import_batches(
                    id TEXT PRIMARY KEY,
                    created_utc_ticks INTEGER NOT NULL
                )
                """, transaction: transaction);
            Connection.Execute("ALTER TABLE tracks ADD COLUMN import_batch_id TEXT NULL REFERENCES import_batches(id)", transaction: transaction);
            Connection.Execute("CREATE INDEX ix_tracks_import_batch ON tracks(import_batch_id)", transaction: transaction);
        }
        Connection.Execute("PRAGMA user_version=3", transaction: transaction);
        transaction.Commit();
        _dirty = true;
    }

    public string CreateBackup()
    {
        Directory.CreateDirectory(BackupPath);
        var fileName = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.rtrcat";
        var destination = Path.Combine(BackupPath, fileName);
        using (var target = OpenConnection(destination))
            Connection.BackupDatabase(target);
        var backups = new DirectoryInfo(BackupPath).GetFiles("*.rtrcat")
            .OrderByDescending(x => x.LastWriteTimeUtc).ToArray();
        foreach (var old in backups.Skip(10))
            old.Delete();
        return destination;
    }

    public void RenameCatalog(string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a valid catalog name.", nameof(newName));
        var directory = Path.GetDirectoryName(CatalogPath)!;
        var newPath = Path.Combine(directory, newName.Trim() + ".rtrcat");
        if (string.Equals(newPath, CatalogPath, StringComparison.OrdinalIgnoreCase))
            return;
        if (File.Exists(newPath))
            throw new IOException("A catalog with this name already exists.");

        var oldPath = CatalogPath;
        var oldCache = CachePath;
        var oldBackups = BackupPath;
        var newCache = Path.ChangeExtension(newPath, ".rtrcache");
        var newBackups = Path.ChangeExtension(newPath, ".backups");
        if (Directory.Exists(newCache) || Directory.Exists(newBackups))
            throw new IOException("A sidecar directory with the new catalog name already exists.");
        Connection.Dispose();
        ReleaseLock(_catalogLock, oldPath);
        try { File.Move(oldPath, newPath); }
        catch
        {
            Connection = OpenConnection(oldPath);
            _catalogLock = AcquireLock(oldPath);
            throw;
        }
        if (Directory.Exists(oldCache)) Directory.Move(oldCache, newCache);
        if (Directory.Exists(oldBackups)) Directory.Move(oldBackups, newBackups);
        CatalogPath = newPath;
        Connection = OpenConnection(newPath);
        _catalogLock = AcquireLock(newPath);
        Undo.Clear();
    }

    public void Close(bool createBackup = true)
    {
        if (_disposed) return;
        if (createBackup && _dirty)
            CreateBackup();
        _disposed = true;
        Connection.Dispose();
        ReleaseLock(_catalogLock, CatalogPath);
        Undo.Clear();
    }

    public void Dispose() => Close();

    private void MarkDirty() => _dirty = true;

    private static Guid NewGuid() => Guid.NewGuid();
    internal static readonly Guid AutoRatingFiveId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa5");
    internal static readonly Guid AutoRejectedId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaae");
    internal static readonly Guid AutoPreviousImportId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa9");
}
