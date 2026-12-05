namespace SoundscapeTool.Audio;

/// <summary>A decoded sound: interleaved float samples in [-1, 1], one or two channels, at the file's own rate.</summary>
public sealed class AudioClip
{
    public AudioClip(float[] samples, int channels, int sampleRate, int loopStart, string format, bool engineSupported)
    {
        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "Only mono and stereo are supported.");
        }

        Samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
        LoopStart = loopStart >= 0 && loopStart < samples.Length / channels ? loopStart : -1;
        Format = format;
        EngineSupported = engineSupported;
    }

    public float[] Samples { get; }

    public int Channels { get; }

    public int SampleRate { get; }

    /// <summary>Frames (samples per channel).</summary>
    public int FrameCount => Samples.Length / Channels;

    public double Duration => SampleRate > 0 ? (double)FrameCount / SampleRate : 0;

    /// <summary>
    /// Loop start in frames from a <c>cue </c> or <c>smpl</c> chunk, or -1. The engine loops a sound only when this is set,
    /// from here to the end of the file; without it the sound plays once.
    /// </summary>
    public int LoopStart { get; }

    public bool HasLoopPoint => LoopStart >= 0;

    /// <summary>Human-readable source format, e.g. "PCM 16-bit 44100 Hz stereo".</summary>
    public string Format { get; }

    /// <summary>False when the Source engine would not play this encoding (it reads PCM 8/16-bit, MS-ADPCM and MP3).</summary>
    public bool EngineSupported { get; }
}
