using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Core.Services;

namespace Rennart.TrackRoom.Infrastructure;

public sealed class WaveformCache : IWaveformCache
{
    private const uint Magic = 0x31575254; // TRW1
    public WaveformCache(string cacheDirectory) => CacheDirectory = cacheDirectory;
    public string CacheDirectory { get; }

    public bool TryRead(Guid trackId, long size, DateTimeOffset dateModified, int peakCount, out WaveformData data)
    {
        var path = GetPath(trackId, peakCount);
        data = WaveformData.Empty;
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != Magic) return false;
            if (reader.ReadInt64() != size || reader.ReadInt64() != dateModified.Ticks) return false;
            var duration = reader.ReadDouble();
            var count = reader.ReadInt32();
            if (count != peakCount || count < 0) return false;
            var peaks = new float[count];
            for (var i = 0; i < count; i++) peaks[i] = reader.ReadSingle();
            data = new WaveformData(peaks, duration);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Write(Guid trackId, long size, DateTimeOffset dateModified, WaveformData data)
    {
        Directory.CreateDirectory(CacheDirectory);
        var path = GetPath(trackId, data.Peaks.Length);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(Magic);
            writer.Write(size);
            writer.Write(dateModified.Ticks);
            writer.Write(data.DurationSeconds);
            writer.Write(data.Peaks.Length);
            foreach (var peak in data.Peaks) writer.Write(peak);
        }
        File.Move(temporary, path, true);
    }

    public void Remove(Guid trackId)
    {
        if (!Directory.Exists(CacheDirectory)) return;
        foreach (var file in Directory.EnumerateFiles(CacheDirectory, trackId.ToString("N") + "-*.trw"))
            try { File.Delete(file); } catch { }
    }

    public void Clear()
    {
        if (!Directory.Exists(CacheDirectory)) return;
        foreach (var file in Directory.EnumerateFiles(CacheDirectory, "*.trw"))
            try { File.Delete(file); } catch { }
    }

    private string GetPath(Guid trackId, int peakCount) => Path.Combine(CacheDirectory, $"{trackId:N}-{peakCount}.trw");
}

public sealed class WaveformService(IAudioDecoder decoder, IWaveformCache cache)
{
    private readonly SemaphoreSlim _workers = new(2, 2);

    public async Task<WaveformData> GetOrRenderAsync(TrackRecord track, int peakCount, CancellationToken cancellationToken)
    {
        if (track.IsMissing || TrackMedia.IsMidiExtension(track.Extension)) return WaveformData.Empty;
        if (cache.TryRead(track.Id, track.Size, track.DateModified, peakCount, out var cached)) return cached;
        await _workers.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cache.TryRead(track.Id, track.Size, track.DateModified, peakCount, out cached)) return cached;
            var data = await Task.Run(() => decoder.DecodePeaks(track.FullPath, peakCount, cancellationToken), cancellationToken).ConfigureAwait(false);
            cache.Write(track.Id, track.Size, track.DateModified, data);
            return data;
        }
        finally
        {
            _workers.Release();
        }
    }
}
