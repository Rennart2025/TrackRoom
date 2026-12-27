using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Tests;

public sealed class UndoRedoTests
{
    [Fact]
    public void MixedRejectedSelection_RejectsAllFirst_AndUndoRedoRestoresState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TrackRoomTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var catalog = CatalogSession.Create(Path.Combine(directory, "test.rtrcat"));
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "a.wav"), [1]);
            File.WriteAllBytes(Path.Combine(directory, "b.mp3"), [2]);
            var root = catalog.AddRoot(directory);
            catalog.RescanFolders([root]);
            var tracks = catalog.QueryTracks(new TrackQuery { FolderIds = [root] });
            catalog.SetRejected([tracks[0].Id], true);
            catalog.ToggleRejected(tracks.Select(x => x.Id).ToArray());
            Assert.All(catalog.GetTracks(tracks.Select(x => x.Id)), x => Assert.True(x.Rejected));
            catalog.Undo.Undo();
            Assert.True(catalog.GetTrack(tracks[0].Id)!.Rejected);
            Assert.False(catalog.GetTrack(tracks[1].Id)!.Rejected);
            catalog.Undo.Redo();
            Assert.All(catalog.GetTracks(tracks.Select(x => x.Id)), x => Assert.True(x.Rejected));
            catalog.ToggleRejected(tracks.Select(x => x.Id).ToArray());
            Assert.All(catalog.GetTracks(tracks.Select(x => x.Id)), x => Assert.False(x.Rejected));
        }
        finally
        {
            catalog.Close(false);
            try { Directory.Delete(directory, true); } catch { }
        }
    }
}
