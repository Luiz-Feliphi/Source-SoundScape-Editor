namespace SoundscapeTool.Audio.Decoding;

/// <summary>Decodes a sound file's bytes into an <see cref="AudioClip"/> (WAVE by content, otherwise MP3).</summary>
public static class AudioDecoder
{
    public static AudioClip Decode(byte[] data, string? fileName = null)
    {
        if (WavDecoder.IsWave(data))
        {
            return WavDecoder.Decode(data);
        }

        string ext = Path.GetExtension(fileName ?? string.Empty);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) || (data.Length >= 4 && data.AsSpan(0, 4).SequenceEqual("OggS"u8)))
        {
            throw new NotSupportedException("Ogg Vorbis preview is not supported yet.");
        }

        return DecodeMp3(data);
    }

    public static AudioClip Decode(Stream stream, string? fileName = null)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Decode(ms.ToArray(), fileName);
    }

    /// <summary>MP3 through NLayer. The engine never loops MP3s, so no loop point is read.</summary>
    private static AudioClip DecodeMp3(byte[] data)
    {
        try
        {
            return DecodeMp3Frames(data);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or EndOfStreamException or NullReferenceException or OverflowException)
        {
            // NLayer fails this way on damaged frames; callers handle InvalidDataException as "not a playable file".
            throw new InvalidDataException("Not a playable MP3 file (damaged data).", ex);
        }
    }

    private static AudioClip DecodeMp3Frames(byte[] data)
    {
        using var mpeg = new NLayer.MpegFile(new MemoryStream(data, writable: false));
        int channels = mpeg.Channels;
        int rate = mpeg.SampleRate;
        var samples = new List<float>((int)Math.Min((long)data.Length * 6, 1 << 26));
        var buffer = new float[16384];
        int read;
        while ((read = mpeg.ReadSamples(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                samples.Add(buffer[i]);
            }
        }

        if (samples.Count == 0 || channels is < 1 or > 2)
        {
            throw new InvalidDataException("Not a playable MP3 file.");
        }

        return new AudioClip(samples.ToArray(), channels, rate, -1, $"MP3 {rate} Hz {(channels == 1 ? "mono" : "stereo")}", engineSupported: true);
    }
}
