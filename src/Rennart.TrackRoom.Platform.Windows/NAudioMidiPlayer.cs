using System.Diagnostics;
using NAudio.Midi;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Platform.Windows;

internal static class MidiTiming
{
    public static MidiPlaybackData Read(string path)
    {
        var file = new MidiFile(path, false);
        var ticksPerQuarter = Math.Max(1, file.DeltaTicksPerQuarterNote);
        var sourceEvents = file.Events.SelectMany(track => track).ToArray();
        var tempoEvents = sourceEvents.OfType<TempoEvent>()
            .OrderBy(x => x.AbsoluteTime).ToArray();
        var segments = new List<TempoSegment> { new(0, 0, 500_000) };
        long currentTick = 0;
        var currentSeconds = 0d;
        var microseconds = 500_000d;
        foreach (var tempo in tempoEvents)
        {
            var tick = Math.Max(0, tempo.AbsoluteTime);
            if (tick > currentTick)
            {
                currentSeconds += (tick - currentTick) * microseconds / ticksPerQuarter / 1_000_000d;
                currentTick = tick;
            }
            microseconds = Math.Max(1, tempo.MicrosecondsPerQuarterNote);
            segments.Add(new TempoSegment(tick, currentSeconds, microseconds));
        }

        double ToSeconds(long ticks)
        {
            TempoSegment segment = segments[0];
            for (var i = 1; i < segments.Count && segments[i].Tick <= ticks; i++) segment = segments[i];
            return segment.Seconds + (ticks - segment.Tick) * segment.MicrosecondsPerQuarter / ticksPerQuarter / 1_000_000d;
        }

        var timed = new List<TimedMidiEvent>();
        foreach (var midiEvent in sourceEvents)
        {
            var message = GetShortMessage(midiEvent);
            if (message is null) continue;
            timed.Add(new TimedMidiEvent(ToSeconds(midiEvent.AbsoluteTime), midiEvent, message.Value, IsStateEvent(midiEvent)));
        }
        timed = timed.OrderBy(x => x.Seconds).ToList();
        var lastTick = sourceEvents.Length == 0 ? 0 : sourceEvents.Max(x => x.AbsoluteTime);
        var duration = Math.Max(ToSeconds(lastTick) + 0.25, timed.Count == 0 ? 0 : timed[^1].Seconds + 0.25);
        return new MidiPlaybackData(timed, TimeSpan.FromSeconds(duration));
    }

    public static double ReadDurationSeconds(string path) => Read(path).Duration.TotalSeconds;

    private static int? GetShortMessage(MidiEvent midiEvent) => midiEvent switch
    {
        NoteEvent note => note.GetAsShortMessage(),
        ControlChangeEvent control => control.GetAsShortMessage(),
        PatchChangeEvent program => program.GetAsShortMessage(),
        PitchWheelChangeEvent pitch => pitch.GetAsShortMessage(),
        ChannelAfterTouchEvent pressure => pressure.GetAsShortMessage(),
        _ => null
    };

    private static bool IsStateEvent(MidiEvent midiEvent) =>
        midiEvent is ControlChangeEvent or PatchChangeEvent or PitchWheelChangeEvent or ChannelAfterTouchEvent;
}

internal sealed record MidiPlaybackData(IReadOnlyList<TimedMidiEvent> Events, TimeSpan Duration);
internal sealed record TimedMidiEvent(double Seconds, MidiEvent Event, int Message, bool IsState);
internal sealed record TempoSegment(long Tick, double Seconds, double MicrosecondsPerQuarter);

public sealed class NAudioMidiPlayer : IAudioPlayer
{
    private readonly object _sync = new();
    private readonly Stopwatch _clock = new();
    private Timer? _timer;
    private MidiOut? _output;
    private IReadOnlyList<TimedMidiEvent> _events = [];
    private TimeSpan _duration;
    private TimeSpan _position;
    private int _nextEvent;
    private bool _isPlaying;
    private bool _isPaused;
    private double _volume = 0.8;

    public event EventHandler? PlaybackStopped;
    public event EventHandler? PositionChanged;
    public string? CurrentPath { get; private set; }
    public bool IsPlaying { get { lock (_sync) return _isPlaying; } }
    public bool IsPaused { get { lock (_sync) return _isPaused; } }
    public TimeSpan Duration { get { lock (_sync) return _duration; } }
    public TimeSpan Position
    {
        get
        {
            lock (_sync) return _position + (_isPlaying ? _clock.Elapsed : TimeSpan.Zero);
        }
    }

    public double Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 1); // MIDI Mapper has no common PCM volume contract.
    }

    public void Play(string path)
    {
        Stop();
        if (MidiOut.NumberOfDevices <= 0)
            throw new InvalidOperationException("No Windows MIDI output device is available.");
        var data = MidiTiming.Read(path);
        var output = new MidiOut(0);
        lock (_sync)
        {
            CurrentPath = path;
            _output = output;
            _events = data.Events;
            _duration = data.Duration;
            _position = TimeSpan.Zero;
            _nextEvent = 0;
            _isPlaying = true;
            _isPaused = false;
            _clock.Restart();
            _timer = new Timer(TimerCallback, null, 0, 10);
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (!_isPlaying) return;
            AdvanceClock();
            _isPlaying = false;
            _isPaused = true;
            _clock.Reset();
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            SilenceOutput();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_isPaused && _output is not null)
            {
                SendStateBefore(_position.TotalSeconds);
                _nextEvent = FindNextEvent(_position.TotalSeconds);
                _isPaused = false;
                _isPlaying = true;
                _clock.Restart();
                _timer?.Change(0, 10);
            }
            else if (_output is null && CurrentPath is not null)
            {
                // Handled outside the lock below.
            }
            else return;
        }
        if (!_isPlaying && CurrentPath is not null) Play(CurrentPath);
    }

    public void Stop()
    {
        lock (_sync)
        {
            _isPlaying = false;
            _isPaused = false;
            _clock.Reset();
            _position = TimeSpan.Zero;
            _duration = TimeSpan.Zero;
            _nextEvent = 0;
            _events = [];
            _timer?.Dispose();
            _timer = null;
            SilenceOutput();
            _output?.Dispose();
            _output = null;
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_sync)
        {
            if (_output is null) return;
            _position = position < TimeSpan.Zero ? TimeSpan.Zero : position > _duration ? _duration : position;
            _nextEvent = FindNextEvent(_position.TotalSeconds);
            SilenceOutput();
            SendStateBefore(_position.TotalSeconds);
            if (_isPlaying) _clock.Restart();
        }
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TimerCallback(object? state)
    {
        EventHandler? completed = null;
        lock (_sync)
        {
            if (!_isPlaying || _output is null) return;
            AdvanceClock();
            var seconds = _position.TotalSeconds;
            while (_nextEvent < _events.Count && _events[_nextEvent].Seconds <= seconds)
            {
                _output.Send(_events[_nextEvent].Message);
                _nextEvent++;
            }
            if (_nextEvent >= _events.Count && _position >= _duration)
            {
                _isPlaying = false;
                _isPaused = false;
                _clock.Reset();
                _timer?.Dispose();
                _timer = null;
                SilenceOutput();
                _output.Dispose();
                _output = null;
                completed = PlaybackStopped;
            }
        }
        completed?.Invoke(this, EventArgs.Empty);
    }

    private void AdvanceClock()
    {
        _position += _clock.Elapsed;
        _clock.Restart();
    }

    private int FindNextEvent(double seconds)
    {
        var index = 0;
        while (index < _events.Count && _events[index].Seconds < seconds) index++;
        return index;
    }

    private void SendStateBefore(double seconds)
    {
        if (_output is null) return;
        foreach (var midiEvent in _events.Where(x => x.IsState && x.Seconds <= seconds))
            _output.Send(midiEvent.Message);
    }

    private void SilenceOutput()
    {
        if (_output is null) return;
        for (var channel = 1; channel <= 16; channel++)
            _output.Send(new ControlChangeEvent(0, channel, MidiController.AllNotesOff, 0).GetAsShortMessage());
        _output.Reset();
    }

    public void Dispose() => Stop();
}

/// <summary>Routes audio files and MIDI to their respective Windows backends.</summary>
public sealed class CompositeMediaPlayer : IAudioPlayer
{
    private readonly NAudioAudioPlayer _audio;
    private readonly NAudioMidiPlayer _midi;
    private IAudioPlayer? _current;
    private double _volume = 0.8;

    public CompositeMediaPlayer(NAudioAudioPlayer audio, NAudioMidiPlayer midi)
    {
        _audio = audio;
        _midi = midi;
        _audio.PlaybackStopped += ForwardStopped;
        _midi.PlaybackStopped += ForwardStopped;
        _audio.PositionChanged += ForwardPosition;
        _midi.PositionChanged += ForwardPosition;
        _current = _audio;
    }

    public event EventHandler? PlaybackStopped;
    public event EventHandler? PositionChanged;
    public bool IsPlaying => _current?.IsPlaying == true;
    public bool IsPaused => _current?.IsPaused == true;
    public string? CurrentPath => _current?.CurrentPath;
    public TimeSpan Position => _current?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration => _current?.Duration ?? TimeSpan.Zero;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            _audio.Volume = _volume;
            _midi.Volume = _volume;
        }
    }

    public void Play(string path)
    {
        Stop();
        _current = TrackMedia.IsMidiExtension(Path.GetExtension(path)) ? _midi : _audio;
        _current.Volume = _volume;
        _current.Play(path);
    }

    public void Pause() => _current?.Pause();
    public void Resume() => _current?.Resume();
    public void Seek(TimeSpan position) => _current?.Seek(position);
    public void Stop()
    {
        _audio.Stop();
        _midi.Stop();
    }
    public void Dispose() => Stop();

    private void ForwardStopped(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _current)) PlaybackStopped?.Invoke(this, e);
    }
    private void ForwardPosition(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _current)) PositionChanged?.Invoke(this, e);
    }
}
