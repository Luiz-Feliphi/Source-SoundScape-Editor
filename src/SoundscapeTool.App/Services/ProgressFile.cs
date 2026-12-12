using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SoundscapeTool.Audio;

namespace SoundscapeTool.App.Services;

/// <summary>One open soundscape file as it was when the progress was saved: its current text, saved or not.</summary>
public sealed record ProgressDocument(string Text, string? Path, string? Origin, bool ReadOnly, bool Dirty);

/// <summary>One sound marked in the Audio editor.</summary>
public sealed record ProgressSegment(string Name, string Folder, bool IsLoop, int LoopStart, int Start, int End, int CrossfadeMs);

/// <summary>The Audio editor's work; the edited sound itself is stored next to it, in <c>audio.bin</c>.</summary>
public sealed record ProgressAudio(
    string FileName, string BaseName, string DestinationFolder, bool Mono, double ThresholdDb, double MinSilence, double MinSound,
    bool SourceHadLoopPoint, ProgressSegment[] Segments, int SelectedSegment, int SelectionStart, int SelectionEnd, int Cursor,
    ProgressEnvelopePoint[]? Envelope = null);

/// <summary>A point of the Audio editor's volume envelope (added after version 1 files; absent in older ones, which still load).</summary>
public sealed record ProgressEnvelopePoint(int Frame, double Gain);

/// <summary>Everything a progress file (.ssp) restores.</summary>
public sealed record ProgressState(
    int Version, DateTime SavedAt, ProgressDocument[] Documents, int ActiveDocument, string? SelectedSoundscape, int SelectedRule,
    int LeftTab, ProgressAudio? Audio);

/// <summary>
/// SoundScapeProgress (.ssp): a zip with <c>progress.json</c> (open files, selection, Audio editor work) and <c>audio.bin</c>
/// (the Audio editor's sound as 32-bit float samples, so edits are kept without loss).
/// </summary>
public static class ProgressFile
{
    public const string Extension = ".ssp";
    public const int CurrentVersion = 1;

    private const string StateEntry = "progress.json";
    private const string AudioEntry = "audio.bin";
    private const int AudioMagic = 0x41505353; // "SSPA"

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Writes atomically (temporary file, then replace) so a failed autosave never breaks the previous one.</summary>
    public static void Save(string path, ProgressState state, AudioClip? clip)
    {
        string temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry(StateEntry, CompressionLevel.Optimal).Open())
            {
                JsonSerializer.Serialize(s, state, Json);
            }

            if (clip is not null && state.Audio is not null)
            {
                using var s = zip.CreateEntry(AudioEntry, CompressionLevel.Fastest).Open();
                WriteClip(s, clip);
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Reads a progress file. <paramref name="clip"/> is null when the Audio editor's sound is missing or unreadable.</summary>
    public static ProgressState Load(string path, out AudioClip? clip)
    {
        clip = null;
        using var zip = ZipFile.OpenRead(path);
        var stateEntry = zip.GetEntry(StateEntry) ?? throw new InvalidDataException("Not a SoundScapeProgress file: progress.json is missing.");
        ProgressState state;
        using (var s = stateEntry.Open())
        {
            state = JsonSerializer.Deserialize<ProgressState>(s, Json) ?? throw new InvalidDataException("The progress file is empty.");
        }

        if (state.Version > CurrentVersion)
        {
            throw new InvalidDataException("This progress file was made by a newer version of Soundscape Tool.");
        }

        if (state.Audio is not null && zip.GetEntry(AudioEntry) is { } audio)
        {
            try
            {
                using var s = audio.Open();
                clip = ReadClip(s);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
            {
                clip = null;
            }
        }

        return state;
    }

    private static void WriteClip(Stream stream, AudioClip clip)
    {
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        w.Write(AudioMagic);
        w.Write(clip.Channels);
        w.Write(clip.SampleRate);
        w.Write(clip.LoopStart);
        w.Write(clip.EngineSupported);
        w.Write(clip.Format);
        w.Write(clip.Samples.Length);
        w.Write(MemoryMarshal.AsBytes(clip.Samples.AsSpan()));
    }

    private static AudioClip ReadClip(Stream stream)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (r.ReadInt32() != AudioMagic)
        {
            throw new InvalidDataException("Unknown audio data.");
        }

        int channels = r.ReadInt32();
        int rate = r.ReadInt32();
        int loopStart = r.ReadInt32();
        bool engineSupported = r.ReadBoolean();
        string format = r.ReadString();
        int count = r.ReadInt32();
        if (count < 0 || rate <= 0)
        {
            throw new InvalidDataException("Bad audio header.");
        }

        var samples = new float[count];
        stream.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
        return new AudioClip(samples, channels, rate, loopStart, format, engineSupported);
    }
}
