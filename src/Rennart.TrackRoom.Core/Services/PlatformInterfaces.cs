using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Core.Services;

public interface IAudioPlayer : IDisposable
{
    event EventHandler? PlaybackStopped;
    event EventHandler? PositionChanged;
    bool IsPlaying { get; }
    bool IsPaused { get; }
    string? CurrentPath { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    double Volume { get; set; }
    void Play(string path);
    void Pause();
    void Resume();
    void Stop();
    void Seek(TimeSpan position);
}

public sealed record AudioBitrateInfo(int? Kbps, bool IsVariable);

public interface IAudioDecoder
{
    WaveformData DecodePeaks(string path, int peakCount, CancellationToken cancellationToken = default);
    double ReadDurationSeconds(string path);
    AudioBitrateInfo ReadBitrate(string path);
}

public sealed record Mp3TextMetadata(
    string Title,
    string Artist,
    string Album,
    string Genre,
    string Comments)
{
    public static Mp3TextMetadata Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
}

public interface IAudioTagReader
{
    Mp3TextMetadata ReadMp3Text(string path);
}

public interface ISystemFileOperations
{
    void MoveToRecycleBin(string path, bool isDirectory);
    void ShowInFileManager(string path);
}

public interface IWaveformCache
{
    string CacheDirectory { get; }
    bool TryRead(Guid trackId, long size, DateTimeOffset dateModified, int peakCount, out WaveformData data);
    void Write(Guid trackId, long size, DateTimeOffset dateModified, WaveformData data);
    void Remove(Guid trackId);
    void Clear();
}
