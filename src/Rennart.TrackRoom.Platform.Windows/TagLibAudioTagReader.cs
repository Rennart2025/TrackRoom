using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Platform.Windows;

/// <summary>
/// Reads MP3 text frames without ever calling TagLib's save APIs.
/// </summary>
public sealed class TagLibAudioTagReader : IAudioTagReader
{
    public Mp3TextMetadata ReadMp3Text(string path)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        var comments = new List<string>();
        if (file.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3v2)
        {
            comments.AddRange(id3v2.GetFrames<TagLib.Id3v2.CommentsFrame>()
                .Select(x => x.Text)
                .Where(x => !string.IsNullOrEmpty(x)));
        }
        if (comments.Count == 0 && !string.IsNullOrEmpty(tag.Comment)) comments.Add(tag.Comment);

        return new Mp3TextMetadata(
            tag.Title ?? string.Empty,
            string.Join("; ", tag.Performers),
            tag.Album ?? string.Empty,
            string.Join("; ", tag.Genres),
            string.Join(Environment.NewLine + Environment.NewLine, comments));
    }
}
