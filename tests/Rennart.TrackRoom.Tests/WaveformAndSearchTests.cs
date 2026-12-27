using Rennart.TrackRoom.Core.Search;
using Rennart.TrackRoom.Infrastructure;

namespace Rennart.TrackRoom.Tests;

public sealed class WaveformAndSearchTests
{
    [Fact]
    public void Search_NormalizesSeparators_CaseAndPhrases()
    {
        var text = SearchNormalizer.BuildSearchText("2026-12-04/StableAudio3_relax", "Rennart Music_relax-q35_00002.mp3", ["Dark Action"]);
        var tokens = SearchNormalizer.GetQueryTokens("STABLEAUDIO3_RELAX 00002");
        Assert.All(tokens, token => Assert.Contains(token, text));
        Assert.Equal(new[] { "stableaudio3_relax", "stableaudio3", "relax", "00002" }.Order(), tokens.Order());
        Assert.Equal("dark-action", SearchNormalizer.Normalize("DARK-ACTION"));
    }

    [Fact]
    public void WaveformCache_ValidatesFileIdentityAndResolution()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TrackRoomTests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new WaveformCache(directory);
            var id = Guid.NewGuid();
            var data = new Core.Models.WaveformData([0f, .5f, 1f], 120);
            cache.Write(id, 123, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), data);
            Assert.True(cache.TryRead(id, 123, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 3, out var read));
            Assert.Equal(data.Peaks, read.Peaks);
            Assert.False(cache.TryRead(id, 124, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 3, out _));
            Assert.False(cache.TryRead(id, 123, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 4, out _));
            cache.Remove(id);
            Assert.False(cache.TryRead(id, 123, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 3, out _));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }
}
