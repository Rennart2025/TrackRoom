using NAudio.Wave;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Platform.Windows;

public sealed class NAudioAudioPlayer : IAudioPlayer
{
    private AudioFileReader? _reader;
    private WaveOutEvent? _output;
    private double _volume = 0.8;
    private bool _suppressStopped;

    public event EventHandler? PlaybackStopped;
    public event EventHandler? PositionChanged;
    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;
    public bool IsPaused => _output?.PlaybackState == PlaybackState.Paused;
    public string? CurrentPath { get; private set; }
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;
    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_reader is not null) _reader.Volume = (float)_volume;
        }
    }

    public void Play(string path)
    {
        Stop();
        CurrentPath = path;
        _reader = new AudioFileReader(path) { Volume = (float)_volume };
        _output = new WaveOutEvent();
        _output.PlaybackStopped += OnPlaybackStopped;
        _output.Init(_reader);
        _output.Play();
    }

    public void Pause()
    {
        if (IsPlaying) _output!.Pause();
    }

    public void Resume()
    {
        if (IsPaused) _output!.Play();
        else if (_output is null && CurrentPath is not null) Play(CurrentPath);
    }

    public void Stop()
    {
        _suppressStopped = true;
        try
        {
            _output?.Stop();
            _output?.Dispose();
            _reader?.Dispose();
        }
        finally
        {
            _output = null;
            _reader = null;
            _suppressStopped = false;
        }
    }

    public void Seek(TimeSpan position)
    {
        if (_reader is null) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (position > _reader.TotalTime) position = _reader.TotalTime;
        _reader.CurrentTime = position;
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
    {
        // WaveOut can deliver Stop asynchronously after a new output has started.
        // Only the currently active output is allowed to signal natural completion.
        if (_suppressStopped || !ReferenceEquals(sender, _output)) return;
        PlaybackStopped?.Invoke(this, args);
    }

    public void Dispose() => Stop();
}

public sealed class NAudioDecoder : IAudioDecoder
{
    public double ReadDurationSeconds(string path)
    {
        if (TrackMedia.IsMidiExtension(Path.GetExtension(path)))
            return MidiTiming.ReadDurationSeconds(path);
        using var reader = new AudioFileReader(path);
        return reader.TotalTime.TotalSeconds;
    }

    public AudioBitrateInfo ReadBitrate(string path)
    {
        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new WaveFileReader(path);
            var kbps = (int)Math.Round(reader.WaveFormat.AverageBytesPerSecond * 8d / 1000d);
            return new AudioBitrateInfo(kbps, false);
        }

        if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new Mp3FileReader(path);
            double weightedBits = 0;
            double seconds = 0;
            int? firstBitrate = null;
            var variable = false;
            while (reader.ReadNextFrame() is { } frame)
            {
                firstBitrate ??= frame.BitRate;
                if (frame.BitRate != firstBitrate.Value) variable = true;
                if (frame.SampleRate <= 0) continue;
                var frameSeconds = (double)frame.SampleCount / frame.SampleRate;
                seconds += frameSeconds;
                weightedBits += frame.BitRate * frameSeconds;
            }
            // CBR means the nominal frame bitrate (for example exactly 320),
            // not an average inflated by MPEG frame headers. VBR uses the
            // duration-weighted mean of each frame's nominal bitrate.
            var kbps = !variable && firstBitrate.HasValue
                ? firstBitrate.Value / 1000
                : seconds > 0 ? (int?)Math.Round(weightedBits / seconds / 1000d)
                : firstBitrate is { } bitrate ? bitrate / 1000 : null;
            return new AudioBitrateInfo(kbps, variable);
        }

        return new AudioBitrateInfo(null, false);
    }

    public WaveformData DecodePeaks(string path, int peakCount, CancellationToken cancellationToken = default)
    {
        if (TrackMedia.IsMidiExtension(Path.GetExtension(path))) return WaveformData.Empty;
        peakCount = Math.Clamp(peakCount, 16, 8192);
        using var reader = new AudioFileReader(path);
        var channels = reader.WaveFormat.Channels;
        var totalFrames = Math.Max(1, reader.Length / (4L * channels));
        var peaks = new float[peakCount];
        var buffer = new float[Math.Max(1024, reader.WaveFormat.SampleRate * channels / 4)];
        var framesProcessed = 0L;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frames = read / channels;
            for (var frame = 0; frame < frames; frame++)
            {
                var globalFrame = framesProcessed + frame;
                var bin = (int)Math.Min(peakCount - 1, globalFrame * peakCount / totalFrames);
                var maximum = 0f;
                for (var channel = 0; channel < channels; channel++)
                    maximum = Math.Max(maximum, Math.Abs(buffer[frame * channels + channel]));
                peaks[bin] = Math.Max(peaks[bin], maximum);
            }
            framesProcessed += frames;
        }
        return new WaveformData(peaks, reader.TotalTime.TotalSeconds);
    }
}
