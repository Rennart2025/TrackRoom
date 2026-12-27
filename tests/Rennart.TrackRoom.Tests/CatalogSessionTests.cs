using Microsoft.Data.Sqlite;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Services;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Tests;

public sealed class CatalogSessionTests
{
    [Fact]
    public void Scan_Search_Filters_And_Keywords_WorkTogether()
    {
        using var fixture = new CatalogFixture();
        var file = fixture.CreateAudio("Output/2026-12-04/StableAudio3_relax/Rennart Music_relax_2026-12-04_08-49-18-q35_00002.mp3");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Output"));
        fixture.Catalog.RescanFolders([root]);

        var track = Assert.Single(fixture.Catalog.QueryTracks(Query(root)));
        Assert.Equal(file, track.FullPath);
        Assert.Single(fixture.Catalog.QueryTracks(Query(root, "stableaudio3 relax q35")));
        Assert.Single(fixture.Catalog.QueryTracks(Query(root, "q35 00002")));
        Assert.Single(fixture.Catalog.QueryTracks(Query(root, "2026 12 04")));

        fixture.Catalog.SetRating([track.Id], 4);
        fixture.Catalog.ToggleRejected([track.Id]);
        fixture.Catalog.AddKeywords([track.Id], "action, dark action");
        track = fixture.Catalog.GetTrack(track.Id)!;
        Assert.Equal(4, track.Rating);
        Assert.True(track.Rejected);
        Assert.Equal(["action", "dark action"], track.Keywords);
        Assert.Single(fixture.Catalog.QueryTracks(Query(root, "action") with { Rating = new RatingFilter(RatingFilterKind.AtLeast, 3), Rejected = RejectedFilterKind.RejectedOnly }));
        Assert.Empty(fixture.Catalog.QueryTracks(Query(root) with { Rating = new RatingFilter(RatingFilterKind.Exactly, 5) }));
    }

    [Fact]
    public void CollectionGroup_Recurses_And_Undo_RestoresMembership()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        fixture.CreateAudio("Music/b.mp3");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var tracks = fixture.Catalog.QueryTracks(Query(root));
        var group = fixture.Catalog.CreateCollectionNode("Projects", null, true);
        var collection = fixture.Catalog.CreateCollectionNode("Film A", group, false);
        fixture.Catalog.AddTracksToCollection(collection, tracks.Select(x => x.Id).Reverse().ToArray());
        var result = fixture.Catalog.QueryTracks(new TrackQuery { CollectionIds = [group], ManualCollectionId = collection, Sort = TrackSortKind.Manual });
        Assert.Equal(tracks.Reverse().Select(x => x.Id), result.Select(x => x.Id));

        fixture.Catalog.RemoveTracksFromCollection(collection, [tracks.First().Id]);
        Assert.Single(fixture.Catalog.QueryTracks(new TrackQuery { CollectionIds = [group] }));
        fixture.Catalog.Undo.Undo();
        Assert.Equal(2, fixture.Catalog.QueryTracks(new TrackQuery { CollectionIds = [group] }).Count);
    }

    [Fact]
    public void RemoveTrack_UndoRestoresRatingKeywordsAndCollectionPosition()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var track = fixture.Catalog.QueryTracks(Query(root)).Single();
        var collection = fixture.Catalog.CreateCollectionNode("Favorites", null, false);
        fixture.Catalog.AddTracksToCollection(collection, [track.Id]);
        fixture.Catalog.SetRating([track.Id], 5);
        fixture.Catalog.AddKeywords([track.Id], "action");

        fixture.Catalog.RemoveTracksFromCatalog([track.Id]);
        Assert.Null(fixture.Catalog.GetTrack(track.Id));
        fixture.Catalog.Undo.Undo();
        var restored = fixture.Catalog.GetTrack(track.Id)!;
        Assert.Equal(5, restored.Rating);
        Assert.Equal(["action"], restored.Keywords);
        Assert.Equal(["Favorites"], restored.Collections);
    }

    [Fact]
    public void MoveTrack_UndoRestoresPhysicalFileAndCatalogPath()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var destination = fixture.Catalog.CreateFolder(root, "Sorted");
        var track = fixture.Catalog.QueryTracks(Query(root)).Single();
        var oldPath = track.FullPath;

        var report = fixture.Catalog.MoveOrCopyTracks([track.Id], destination, false);
        Assert.Equal(1, report.Succeeded);
        Assert.False(File.Exists(oldPath));
        Assert.Equal(destination, fixture.Catalog.GetTrack(track.Id)!.FolderId);
        fixture.Catalog.Undo.Undo();
        Assert.True(File.Exists(oldPath));
        Assert.Equal(root, fixture.Catalog.GetTrack(track.Id)!.FolderId);
    }

    [Fact]
    public void RelinkCollision_MergesMetadata_AndUndoRestoresBothRecords()
    {
        using var fixture = new CatalogFixture();
        var original = fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var oldTrack = fixture.Catalog.QueryTracks(Query(root)).Single();
        fixture.Catalog.SetRating([oldTrack.Id], 5);
        fixture.Catalog.AddKeywords([oldTrack.Id], "action");
        var moved = Path.Combine(fixture.Directory, "Music", "b.wav");
        File.Move(original, moved);
        fixture.Catalog.RescanFolders([root]);
        var available = fixture.Catalog.GetTracks(fixture.Catalog.QueryTracks(Query(root)).Select(x => x.Id)).Single(x => !x.IsMissing);
        fixture.Catalog.SetRating([available.Id], 2);
        fixture.Catalog.AddKeywords([available.Id], "calm");

        var result = fixture.Catalog.LocateFile(oldTrack.Id, moved, RatingMergeChoice.Higher);
        var merged = fixture.Catalog.GetTrack(result)!;
        Assert.Equal(available.Id, result);
        Assert.Equal(5, merged.Rating);
        Assert.Equal(["action", "calm"], merged.Keywords);
        Assert.Null(fixture.Catalog.GetTrack(oldTrack.Id));
        fixture.Catalog.Undo.Undo();
        Assert.NotNull(fixture.Catalog.GetTrack(oldTrack.Id));
        Assert.Equal(2, fixture.Catalog.GetTrack(available.Id)!.Rating);
    }

    [Fact]
    public void FolderDeleteSafety_RejectsUnknownFiles()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        File.WriteAllText(Path.Combine(fixture.Directory, "Music", "notes.txt"), "keep");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        Assert.False(fixture.Catalog.CanDeleteFolderPhysically(root, out var reason));
        Assert.Contains("not included", reason);
    }

    [Fact]
    public void FolderDeleteSafety_RejectsExpectedFileMissingBeforeRescan()
    {
        using var fixture = new CatalogFixture();
        var audio = fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        File.Delete(audio);

        Assert.False(fixture.Catalog.GetTrack(fixture.Catalog.QueryTracks(Query(root)).Single().Id)!.IsMissing);
        Assert.False(fixture.Catalog.CanDeleteFolderPhysically(root, out var reason));
        Assert.Contains("does not match", reason);
    }

    [Fact]
    public void SameCatalog_CannotBeOpenedTwice()
    {
        using var fixture = new CatalogFixture();
        Assert.Throws<IOException>(() => CatalogSession.Open(fixture.Catalog.CatalogPath));
    }

    [Fact]
    public void ValidateCatalog_RestoresMissingFlags_WhenRootReturns()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var moved = Path.Combine(fixture.Directory, "Disconnected");
        System.IO.Directory.Move(Path.Combine(fixture.Directory, "Music"), moved);
        fixture.Catalog.ValidateCatalog();
        Assert.True(fixture.Catalog.QueryTracks(Query(root)).Single().IsMissing);
        Assert.True(fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Kind == NavigationNodeKind.Root).IsMissing);
        System.IO.Directory.Move(moved, Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.ValidateCatalog();
        Assert.False(fixture.Catalog.QueryTracks(Query(root)).Single().IsMissing);
        Assert.False(fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Kind == NavigationNodeKind.Root).IsMissing);
    }

    [Fact]
    public void RootPromotion_PreservesTrackIdentityAndMetadata()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Output/2026/relax/a.wav");
        var child = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Output", "2026"));
        fixture.Catalog.RescanFolders([child]);
        var id = fixture.Catalog.QueryTracks(Query(child)).Single().Id;
        fixture.Catalog.SetRating([id], 5);
        var parent = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Output"));
        var track = fixture.Catalog.QueryTracks(Query(parent)).Single();
        Assert.Equal(id, track.Id);
        Assert.Equal(5, track.Rating);
        Assert.Contains("2026", track.DisplayPath);
    }

    [Fact]
    public void Copy_UndoSendsNewCopyToRecycleBin_AndLeavesSource()
    {
        using var fixture = new CatalogFixture();
        var source = fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var destination = fixture.Catalog.CreateFolder(root, "Copies");
        var id = fixture.Catalog.QueryTracks(Query(root)).Single().Id;
        fixture.Catalog.SetRating([id], 4);
        Assert.Equal(1, fixture.Catalog.MoveOrCopyTracks([id], destination, true).Succeeded);
        var copy = fixture.Catalog.QueryTracks(Query(destination)).Single();
        Assert.Null(copy.Rating);
        fixture.Catalog.Undo.Undo();
        Assert.True(File.Exists(source));
        Assert.Null(fixture.Catalog.GetTrack(copy.Id));
        Assert.Contains(fixture.SystemFiles.Recycled, x => x.EndsWith("a.wav", StringComparison.OrdinalIgnoreCase) && x.Contains("Copies"));
    }

    [Fact]
    public void FolderCounts_AreRecursive_IncludeMissing_AndIgnoreFilters()
    {
        using var fixture = new CatalogFixture();
        var first = fixture.CreateAudio("Music/Album/a.wav");
        var second = fixture.CreateAudio("Music/Album/Live/b.mp3");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        File.Delete(second);
        fixture.Catalog.ValidateCatalog();

        var nodes = fixture.Catalog.GetSnapshot().Nodes;
        Assert.Equal(2, nodes.Single(x => x.Id == root).TrackCount);
        Assert.Equal(2, nodes.Single(x => x.Name == "Album").TrackCount);
        Assert.Single(nodes, x => x.Name == "Live");
        Assert.Equal(1, nodes.Single(x => x.Name == "Live").TrackCount);
        Assert.True(fixture.Catalog.QueryTracks(Query(root)).Single(x => x.FileName == "b.mp3").IsMissing);
        Assert.Empty(fixture.Catalog.QueryTracks(Query(root) with { Rating = new RatingFilter(RatingFilterKind.Exactly, 5), SearchText = "no-match" }));
        Assert.Equal(2, fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == root).TrackCount);
        Assert.True(File.Exists(first));
    }

    [Fact]
    public void LocateFolder_OutsideRoot_RecoversPartially_AndUndoRestoresStructure()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/Album/a.wav");
        var second = fixture.CreateAudio("Music/Album/b.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var album = fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Name == "Album");
        var originalIds = fixture.Catalog.QueryTracks(Query(root)).Select(x => x.Id).ToArray();
        var recovered = Path.Combine(fixture.Directory, "Recovered");
        System.IO.Directory.Move(Path.Combine(fixture.Directory, "Music", "Album"), recovered);
        File.Delete(Path.Combine(recovered, "b.wav"));
        fixture.Catalog.ValidateCatalog();

        fixture.Catalog.LocateFolder(album.Id, recovered);
        var recoveredTracks = fixture.Catalog.GetTracks(originalIds);
        Assert.False(recoveredTracks.Single(x => x.FileName == "a.wav").IsMissing);
        Assert.True(recoveredTracks.Single(x => x.FileName == "b.wav").IsMissing);
        var newRoot = fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == album.Id);
        Assert.Equal(NavigationNodeKind.Root, newRoot.Kind);
        Assert.Null(newRoot.ParentId);
        Assert.Equal(recovered, newRoot.FullPath);

        fixture.Catalog.Undo.Undo();
        var restored = fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == album.Id);
        Assert.Equal(NavigationNodeKind.Folder, restored.Kind);
        Assert.Equal(root, restored.ParentId);
        Assert.Equal(2, fixture.Catalog.GetTracks(originalIds).Count);
        Assert.False(System.IO.Directory.Exists(Path.Combine(fixture.Directory, "Music", "Album")));
    }

    [Fact]
    public void LocateFolder_Collision_MergesBatchMetadata_WithSingleUndo()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/Album/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var album = fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Name == "Album");
        var missingTrack = fixture.Catalog.QueryTracks(Query(root)).Single();
        fixture.Catalog.SetRating([missingTrack.Id], 5);
        fixture.Catalog.AddKeywords([missingTrack.Id], "old");
        var recoveredRootPath = Path.Combine(fixture.Directory, "Recovered");
        System.IO.Directory.Move(Path.Combine(fixture.Directory, "Music", "Album"), Path.Combine(fixture.Directory, "Album"));
        System.IO.Directory.CreateDirectory(recoveredRootPath);
        System.IO.Directory.Move(Path.Combine(fixture.Directory, "Album"), Path.Combine(recoveredRootPath, "Album"));
        fixture.Catalog.ValidateCatalog();
        var recoveredRoot = fixture.Catalog.AddRoot(recoveredRootPath);
        fixture.Catalog.RescanFolders([recoveredRoot]);
        var available = fixture.Catalog.QueryTracks(Query(recoveredRoot)).Single();
        fixture.Catalog.SetRating([available.Id], 2);
        fixture.Catalog.AddKeywords([available.Id], "new");

        fixture.Catalog.LocateFolder(album.Id, Path.Combine(recoveredRootPath, "Album"), RatingMergeChoice.Higher);
        Assert.Null(fixture.Catalog.GetTrack(missingTrack.Id));
        var merged = fixture.Catalog.GetTrack(available.Id)!;
        Assert.Equal(5, merged.Rating);
        Assert.Equal(["new", "old"], merged.Keywords.OrderBy(x => x).ToArray());
        Assert.Equal(2, fixture.Catalog.GetSnapshot().Nodes.Count(x => x.IsFolder && x.TrackCount > 0));

        fixture.Catalog.Undo.Undo();
        Assert.NotNull(fixture.Catalog.GetTrack(missingTrack.Id));
        Assert.Equal(2, fixture.Catalog.GetTrack(available.Id)!.Rating);
        Assert.Equal(["new"], fixture.Catalog.GetTrack(available.Id)!.Keywords);
        Assert.True(fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == album.Id).IsMissing);
        fixture.Catalog.Undo.Redo();
        Assert.Null(fixture.Catalog.GetTrack(missingTrack.Id));
        Assert.Equal(5, fixture.Catalog.GetTrack(available.Id)!.Rating);
    }

    [Fact]
    public void CreatedEmptyFolders_StayVisibleAfterRescan_AndCatalogRemovalLeavesDiskUntouched()
    {
        using var fixture = new CatalogFixture();
        System.IO.Directory.CreateDirectory(Path.Combine(fixture.Directory, "Music"));
        System.IO.Directory.CreateDirectory(Path.Combine(fixture.Directory, "Music", "ExternalEmpty"));
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        var empty = fixture.Catalog.CreateFolder(root, "CreatedEmpty");
        var nested = fixture.Catalog.CreateFolder(empty, "NestedEmpty");
        fixture.Catalog.RescanFolders([root]);

        var nodes = fixture.Catalog.GetSnapshot().Nodes;
        Assert.True(nodes.Single(x => x.Id == empty).AlwaysVisible);
        Assert.True(nodes.Single(x => x.Id == nested).AlwaysVisible);
        Assert.False(nodes.Single(x => x.Name == "ExternalEmpty").AlwaysVisible);
        Assert.Equal(0, nodes.Single(x => x.Id == nested).TrackCount);

        var audio = fixture.CreateAudio("Music/CreatedEmpty/NestedEmpty/temporary.mp3");
        fixture.Catalog.RescanFolders([root]);
        Assert.Equal(1, fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == nested).TrackCount);
        File.Delete(audio);
        fixture.Catalog.RescanFolders([root]);
        var missingId = fixture.Catalog.QueryTracks(Query(nested)).Single().Id;
        fixture.Catalog.RemoveTracksFromCatalog([missingId]);
        var emptied = fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == nested);
        Assert.True(emptied.AlwaysVisible);
        Assert.Equal(0, emptied.TrackCount);

        fixture.Catalog.RemoveFoldersFromCatalog([empty]);
        Assert.DoesNotContain(fixture.Catalog.GetSnapshot().Nodes, x => x.Id == empty || x.Id == nested);
        Assert.True(System.IO.Directory.Exists(Path.Combine(fixture.Directory, "Music", "CreatedEmpty", "NestedEmpty")));
        fixture.Catalog.Undo.Undo();
        Assert.True(fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == nested).AlwaysVisible);
    }

    [Fact]
    public void Bitrate_IsPreservedByFileOperationsAndMissingState_AndRelinkUndoRestoresIt()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/trackvbr.mp3");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var track = fixture.Catalog.QueryTracks(Query(root)).Single();
        Assert.Equal(128, track.BitrateKbps);
        Assert.True(track.IsVariableBitrate);

        fixture.Catalog.RenameTrack(track.Id, "renamedvbr");
        var destination = fixture.Catalog.CreateFolder(root, "Sorted");
        Assert.Equal(1, fixture.Catalog.MoveOrCopyTracks([track.Id], destination, false).Succeeded);
        var moved = fixture.Catalog.GetTrack(track.Id)!;
        Assert.Equal(128, moved.BitrateKbps);
        Assert.True(moved.IsVariableBitrate);
        Assert.Equal(1, fixture.Catalog.MoveOrCopyTracks([track.Id], root, true).Succeeded);
        var copy = fixture.Catalog.QueryTracks(Query(root)).Single(x => x.Id != track.Id);
        Assert.Equal(128, copy.BitrateKbps);
        Assert.True(copy.IsVariableBitrate);

        File.Delete(moved.FullPath);
        fixture.Catalog.ValidateCatalog();
        var missing = fixture.Catalog.GetTrack(track.Id)!;
        Assert.True(missing.IsMissing);
        Assert.Equal(128, missing.BitrateKbps);
        var replacement = fixture.CreateAudio("Music/recoveredvbr.mp3");
        fixture.Catalog.LocateFile(track.Id, replacement);
        Assert.Equal(128, fixture.Catalog.GetTrack(track.Id)!.BitrateKbps);
        fixture.Catalog.Undo.Undo();
        var restored = fixture.Catalog.GetTrack(track.Id)!;
        Assert.True(restored.IsMissing);
        Assert.Equal(128, restored.BitrateKbps);
        Assert.True(restored.IsVariableBitrate);
    }

    [Fact]
    public void VersionOneCatalog_MigratesWithoutScanning_AndExplicitRescanReadsBitrate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TrackRoomTests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        var catalogPath = Path.Combine(directory, "old.rtrcat");
        Guid root;
        Guid trackId;
        try
        {
            var initial = CatalogSession.Create(catalogPath);
            initial.AudioDecoder = new FakeDecoder();
            initial.SystemFiles = new FakeSystemOperations();
            var audioDirectory = Path.Combine(directory, "Music");
            System.IO.Directory.CreateDirectory(audioDirectory);
            File.WriteAllBytes(Path.Combine(audioDirectory, "a.mp3"), [1, 2, 3, 4]);
            root = initial.AddRoot(audioDirectory);
            initial.RescanFolders([root]);
            trackId = initial.QueryTracks(Query(root)).Single().Id;
            initial.Close(false);

            using (var connection = new SqliteConnection($"Data Source={catalogPath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP INDEX ix_tracks_import_batch;
                    ALTER TABLE tracks DROP COLUMN import_batch_id;
                    DROP TABLE import_batches;
                    ALTER TABLE folders DROP COLUMN always_visible;
                    ALTER TABLE tracks DROP COLUMN bitrate_kbps;
                    ALTER TABLE tracks DROP COLUMN is_variable_bitrate;
                    PRAGMA user_version=1;
                    """;
                command.ExecuteNonQuery();
            }

            using var migrated = CatalogSession.Open(catalogPath);
            migrated.AudioDecoder = new FakeDecoder();
            migrated.SystemFiles = new FakeSystemOperations();
            Assert.Null(migrated.GetTrack(trackId)!.BitrateKbps);
            using (var connection = new SqliteConnection($"Data Source={catalogPath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version";
                Assert.Equal(3L, (long)command.ExecuteScalar()!);
            }
            migrated.RescanFolders([root]);
            Assert.Equal(128, migrated.GetTrack(trackId)!.BitrateKbps);
            migrated.Close(false);
        }
        finally
        {
            try { System.IO.Directory.Delete(directory, true); } catch { }
        }
    }

    [Fact]
    public void PreviousImport_KeepsLastNonemptyBatch_AndSurvivesUndoAndReopen()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var first = fixture.Catalog.QueryTracks(Query(root)).Single();
        var previousQuery = new TrackQuery { AutoCollection = AutoCollectionKind.PreviousImport };
        Assert.Equal(first.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);
        Assert.Equal(1, fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Kind == NavigationNodeKind.AutoPreviousImport).TrackCount);

        fixture.Catalog.RescanFolders([root]);
        Assert.Equal(first.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);
        var copies = fixture.Catalog.CreateFolder(root, "Copies");
        Assert.Equal(1, fixture.Catalog.MoveOrCopyTracks([first.Id], copies, true).Succeeded);
        Assert.Equal(first.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);

        fixture.CreateAudio("Music/b.mid");
        fixture.Catalog.RescanFolders([root]);
        var second = fixture.Catalog.QueryTracks(Query(root)).Single(x => x.FileName == "b.mid");
        Assert.Equal(second.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);
        Assert.Null(second.BitrateKbps);
        fixture.Catalog.RemoveTracksFromCatalog([second.Id]);
        Assert.Empty(fixture.Catalog.QueryTracks(previousQuery));
        fixture.Catalog.Undo.Undo();
        Assert.Equal(second.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);

        fixture.Reopen();
        Assert.Equal(second.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);
        fixture.Catalog.RescanFolders([root]);
        Assert.Equal(second.Id, Assert.Single(fixture.Catalog.QueryTracks(previousQuery)).Id);
    }

    [Fact]
    public void CollectionAndAutoCounts_AreRecursiveDistinctAndIndependentOfFilters()
    {
        using var fixture = new CatalogFixture();
        fixture.CreateAudio("Music/a.wav");
        fixture.CreateAudio("Music/b.mp3");
        var root = fixture.Catalog.AddRoot(Path.Combine(fixture.Directory, "Music"));
        fixture.Catalog.RescanFolders([root]);
        var tracks = fixture.Catalog.QueryTracks(Query(root));
        var group = fixture.Catalog.CreateCollectionNode("Group", null, true);
        var first = fixture.Catalog.CreateCollectionNode("First", group, false);
        var second = fixture.Catalog.CreateCollectionNode("Second", group, false);
        fixture.Catalog.AddTracksToCollection(first, tracks.Select(x => x.Id).ToArray());
        fixture.Catalog.AddTracksToCollection(second, [tracks[0].Id]);
        fixture.Catalog.SetRating([tracks[0].Id], 5);
        fixture.Catalog.SetRejected([tracks[1].Id], true);

        var nodes = fixture.Catalog.GetSnapshot().Nodes;
        Assert.Equal(2, nodes.Single(x => x.Id == first).TrackCount);
        Assert.Equal(1, nodes.Single(x => x.Id == second).TrackCount);
        Assert.Equal(2, nodes.Single(x => x.Id == group).TrackCount);
        Assert.Equal(1, nodes.Single(x => x.Kind == NavigationNodeKind.AutoRatingFive).TrackCount);
        Assert.Equal(1, nodes.Single(x => x.Kind == NavigationNodeKind.AutoRejected).TrackCount);
        Assert.Equal(2, nodes.Single(x => x.Kind == NavigationNodeKind.AutoPreviousImport).TrackCount);
        Assert.Empty(fixture.Catalog.QueryTracks(Query(root) with { SearchText = "no-match" }));
        Assert.Equal(2, fixture.Catalog.GetSnapshot().Nodes.Single(x => x.Id == group).TrackCount);
    }

    private static TrackQuery Query(Guid root, string search = "") => new() { FolderIds = [root], SearchText = search };

    private sealed class CatalogFixture : IDisposable
    {
        public CatalogFixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "TrackRoomTests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            Catalog = CatalogSession.Create(Path.Combine(Directory, "test.rtrcat"));
            Catalog.AudioDecoder = new FakeDecoder();
            Catalog.SystemFiles = SystemFiles;
        }
        public string Directory { get; }
        public CatalogSession Catalog { get; private set; }
        public FakeSystemOperations SystemFiles { get; } = new();
        public void Reopen()
        {
            var path = Catalog.CatalogPath;
            Catalog.Close(false);
            Catalog = CatalogSession.Open(path);
            Catalog.AudioDecoder = new FakeDecoder();
            Catalog.SystemFiles = SystemFiles;
        }
        public string CreateAudio(string relative)
        {
            var path = Path.Combine(Directory, relative.Replace('/', Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            return path;
        }
        public void Dispose()
        {
            Catalog.Close(false);
            try { System.IO.Directory.Delete(Directory, true); } catch { }
        }
    }

    private sealed class FakeSystemOperations : ISystemFileOperations
    {
        public List<string> Recycled { get; } = [];
        public void MoveToRecycleBin(string path, bool isDirectory)
        {
            Recycled.Add(path);
            if (isDirectory && System.IO.Directory.Exists(path)) System.IO.Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
        public void ShowInFileManager(string path) { }
    }

    private sealed class FakeDecoder : IAudioDecoder
    {
        public WaveformData DecodePeaks(string path, int peakCount, CancellationToken cancellationToken = default)
            => new(Enumerable.Repeat(0.5f, peakCount).ToArray(), 120);
        public double ReadDurationSeconds(string path) => 120;
        public AudioBitrateInfo ReadBitrate(string path) => TrackMedia.IsMidiExtension(Path.GetExtension(path))
            ? new AudioBitrateInfo(null, false)
            : new AudioBitrateInfo(128, path.Contains("vbr", StringComparison.OrdinalIgnoreCase));
    }
}
