using System.Collections.Concurrent;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Core.Engine;

namespace SoundscapeTool.Preview;

/// <summary>Result of loading a wave: the clip, or why it could not be loaded.</summary>
public sealed record ClipResult(string SoundPath, AudioClip? Clip, string? Error)
{
    public bool Ok => Clip is not null;
}

/// <summary>
/// Thread-safe cache of decoded sounds, keyed by game path (<c>sound/…</c>, sound characters stripped).
/// Misses are cached too, so a missing file is looked up once.
/// </summary>
public sealed class ClipCache
{
    private readonly ConcurrentDictionary<string, ClipResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _loadOrder = new();
    private readonly Func<string, byte[]?> _readFile;
    private long _bytes;

    /// <param name="readFile">Returns the bytes of a game path such as <c>sound/ambient/wind.wav</c>, or null when it does not exist.</param>
    public ClipCache(Func<string, byte[]?> readFile)
    {
        _readFile = readFile;
    }

    public int Count => _cache.Count;

    /// <summary>Decoded sample memory held by the cache.</summary>
    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>
    /// Memory budget for decoded samples; the oldest entries are dropped beyond it (voices that are playing keep their clip).
    /// </summary>
    public long MaxBytes { get; set; } = 768L * 1024 * 1024;

    public static string KeyFor(string wave) => SoundChars.ToSoundPath(wave);

    /// <summary>Loads (or returns the cached) clip. May be slow the first time: call from a background thread.</summary>
    public ClipResult Load(string wave)
    {
        string key = KeyFor(wave);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var result = Decode(key);
        if (!_cache.TryAdd(key, result))
        {
            return _cache[key];
        }

        _loadOrder.Enqueue(key);
        Interlocked.Add(ref _bytes, SizeOf(result));
        Trim(key);
        return result;
    }

    public bool TryGet(string wave, out ClipResult result) => _cache.TryGetValue(KeyFor(wave), out result!);

    public void Invalidate(string wave)
    {
        if (_cache.TryRemove(KeyFor(wave), out var removed))
        {
            Interlocked.Add(ref _bytes, -SizeOf(removed));
        }
    }

    public void Clear()
    {
        _cache.Clear();
        _loadOrder.Clear();
        Interlocked.Exchange(ref _bytes, 0);
    }

    private static long SizeOf(ClipResult result) => result.Clip is null ? 0 : (long)result.Clip.Samples.Length * sizeof(float);

    private void Trim(string keep)
    {
        while (Bytes > MaxBytes && _loadOrder.TryDequeue(out var oldest))
        {
            if (string.Equals(oldest, keep, StringComparison.OrdinalIgnoreCase))
            {
                _loadOrder.Enqueue(oldest);
                if (_loadOrder.Count == 1)
                {
                    return;
                }

                continue;
            }

            if (_cache.TryRemove(oldest, out var removed))
            {
                Interlocked.Add(ref _bytes, -SizeOf(removed));
            }
        }
    }

    private ClipResult Decode(string soundPath)
    {
        if (soundPath.Length <= "sound/".Length)
        {
            return new ClipResult(soundPath, null, "Empty wave path.");
        }

        byte[]? data;
        try
        {
            data = _readFile(soundPath);
        }
        catch (IOException ex)
        {
            return new ClipResult(soundPath, null, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new ClipResult(soundPath, null, ex.Message);
        }

        if (data is null)
        {
            return new ClipResult(soundPath, null, "File not found in the game's search paths.");
        }

        try
        {
            return new ClipResult(soundPath, AudioDecoder.Decode(data, soundPath), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        {
            return new ClipResult(soundPath, null, ex.Message);
        }
    }
}
