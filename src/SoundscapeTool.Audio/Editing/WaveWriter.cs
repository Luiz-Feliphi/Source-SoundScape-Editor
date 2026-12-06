using System.Buffers.Binary;
using System.Text;

namespace SoundscapeTool.Audio.Editing;

/// <summary>
/// Writes 16-bit PCM WAVE files the Source engine can play. A loop is stored the way the engine reads it: a <c>cue </c> chunk
/// with the loop's first frame and a <c>smpl</c> chunk with one forward loop. The engine loops from that frame to the end of
/// the file, so the loop end is always the last frame.
/// </summary>
public static class WaveWriter
{
    /// <param name="samples">Interleaved samples in [-1, 1].</param>
    /// <param name="loopStartFrame">First frame of the loop, or -1 for a sound that plays once.</param>
    public static byte[] Write(float[] samples, int channels, int sampleRate, int loopStartFrame = -1)
    {
        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "Only mono and stereo are supported.");
        }

        int frames = samples.Length / channels;
        if (loopStartFrame >= frames)
        {
            throw new ArgumentOutOfRangeException(nameof(loopStartFrame), "The loop must start inside the sound.");
        }

        int dataBytes = frames * channels * 2;
        bool loop = loopStartFrame >= 0;
        int cueBytes = loop ? 8 + 4 + 24 : 0;
        int smplBytes = loop ? 8 + 36 + 24 : 0;
        using var ms = new MemoryStream(12 + 8 + 16 + 8 + dataBytes + cueBytes + smplBytes);
        using var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        w.Write("RIFF"u8);
        w.Write(0); // patched below
        w.Write("WAVE"u8);

        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);

        if (loop)
        {
            // cue count, then { id, position, "data", chunkStart, blockStart, sampleOffset }
            w.Write("cue "u8);
            w.Write(4 + 24);
            w.Write(1);
            w.Write(1);
            w.Write(0);
            w.Write("data"u8);
            w.Write(0);
            w.Write(0);
            w.Write(loopStartFrame);

            // manufacturer, product, sample period, MIDI note, pitch fraction, SMPTE format/offset, loop count, sampler data,
            // then { id, type (0 = forward), start, end, fraction, play count (0 = forever) }
            w.Write("smpl"u8);
            w.Write(36 + 24);
            w.Write(0);
            w.Write(0);
            w.Write(1_000_000_000 / sampleRate);
            w.Write(60);
            w.Write(0);
            w.Write(0);
            w.Write(0);
            w.Write(1);
            w.Write(0);
            w.Write(1);
            w.Write(0);
            w.Write(loopStartFrame);
            w.Write(frames - 1);
            w.Write(0);
            w.Write(0);
        }

        w.Write("data"u8);
        w.Write(dataBytes);
        Span<byte> pair = stackalloc byte[2];
        foreach (float s in samples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pair, ToInt16(s));
            w.Write(pair);
        }

        w.Flush();
        byte[] result = ms.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    private static short ToInt16(float s)
    {
        float scaled = Math.Clamp(s, -1f, 1f) * 32767f;
        return (short)MathF.Round(scaled);
    }
}
