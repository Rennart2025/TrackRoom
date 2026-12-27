using Rennart.TrackRoom.Platform.Windows;

namespace Rennart.TrackRoom.Tests;

public sealed class MediaMetadataTests
{
    [Fact]
    public void Mp3TextReader_ReadsUnicodeAndMultilineComments_WithoutEditingFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "tagged.mp3");
        var before = File.ReadAllBytes(path);
        var text = new TagLibAudioTagReader().ReadMp3Text(path);

        Assert.Equal("Generated Test", text.Title);
        Assert.Equal("Test Artist", text.Artist);
        Assert.Equal("Test Album", text.Album);
        Assert.Equal("Ambient", text.Genre);
        Assert.Contains("First prompt line", text.Comments);
        Assert.Contains("Second line: русский текст", text.Comments);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void MidiDuration_UsesTempoMapAndLeavesBitrateEmpty()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "timing.mid");
        var decoder = new NAudioDecoder();
        var duration = decoder.ReadDurationSeconds(path);
        var bitrate = decoder.ReadBitrate(path);

        Assert.Equal(1.75, duration, 3);
        Assert.Null(bitrate.Kbps);
        Assert.False(bitrate.IsVariable);
        Assert.Empty(decoder.DecodePeaks(path, 160).Peaks);
    }
}
