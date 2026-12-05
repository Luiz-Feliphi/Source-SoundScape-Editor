using System.Buffers.Binary;
using System.Text;

namespace SoundscapeTool.Audio.Decoding;

/// <summary>
/// RIFF/WAVE decoder. Loop points follow <c>CAudioSourceWave</c> (<c>engine/audio/snd_wave_source.cpp</c>): the first
/// cue's sample offset, or the first forward (type 0) loop of a <c>smpl</c> chunk; the loop always runs to the end.
/// </summary>
public static class WavDecoder
{
    private const ushort FormatPcm = 1;
    private const ushort FormatMsAdpcm = 2;
    private const ushort FormatFloat = 3;
    private const ushort FormatImaAdpcm = 0x11;
    private const ushort FormatExtensible = 0xFFFE;

    private static readonly int[] MsAdaptation = { 230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230 };

    private static readonly int[] ImaIndex = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

    private static readonly int[] ImaStep =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
        130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060,
        1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
        7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    };

    public static bool IsWave(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8);

    public static AudioClip Decode(byte[] data)
    {
        if (!IsWave(data))
        {
            throw new InvalidDataException("Not a RIFF/WAVE file.");
        }

        ReadOnlySpan<byte> fmt = default;
        ReadOnlySpan<byte> pcm = default;
        bool haveFmt = false;
        bool haveData = false;
        int loopStart = -1;

        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            string id = Encoding.ASCII.GetString(data, pos, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4)), (uint)(data.Length - pos - 8));
            var body = data.AsSpan(pos + 8, size);
            switch (id)
            {
                case "fmt ":
                    fmt = body;
                    haveFmt = true;
                    break;
                case "data":
                    pcm = body;
                    haveData = true;
                    break;
                case "cue ":
                    // cue count, then { name, position, fccChunk, chunkStart, blockStart, sampleOffset }
                    if (body.Length >= 4 + 24 && BinaryPrimitives.ReadInt32LittleEndian(body) > 0)
                    {
                        loopStart = BinaryPrimitives.ReadInt32LittleEndian(body[(4 + 20)..]);
                    }

                    break;
                case "smpl":
                    // 9 dwords, then loops { id, type, start, end, fraction, playCount }; only forward loops count.
                    if (body.Length >= 36 + 24 && BinaryPrimitives.ReadInt32LittleEndian(body[28..]) > 0 &&
                        BinaryPrimitives.ReadInt32LittleEndian(body[(36 + 4)..]) == 0)
                    {
                        loopStart = BinaryPrimitives.ReadInt32LittleEndian(body[(36 + 8)..]);
                    }

                    break;
            }

            pos += 8 + size + (size & 1);
        }

        if (!haveFmt || fmt.Length < 16 || !haveData)
        {
            throw new InvalidDataException("WAVE file without fmt or data chunk.");
        }

        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
        int blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
        if (tag == FormatExtensible && fmt.Length >= 26)
        {
            tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);
        }

        if (channels is < 1 or > 2)
        {
            throw new NotSupportedException($"{channels} channels are not supported (the engine plays mono and stereo).");
        }

        string layout = $"{rate} Hz {(channels == 1 ? "mono" : "stereo")}";
        return tag switch
        {
            FormatPcm => new AudioClip(DecodePcm(pcm, bits, channels), channels, rate, loopStart, $"PCM {bits}-bit {layout}", bits is 8 or 16),
            FormatFloat => new AudioClip(DecodeFloat(pcm, bits, channels), channels, rate, loopStart, $"Float {bits}-bit {layout}", false),
            FormatMsAdpcm => new AudioClip(DecodeMsAdpcm(pcm, fmt, channels, blockAlign), channels, rate, loopStart, $"MS-ADPCM {layout}", true),
            FormatImaAdpcm => new AudioClip(DecodeImaAdpcm(pcm, channels, blockAlign), channels, rate, loopStart, $"IMA-ADPCM {layout}", false),
            _ => throw new NotSupportedException($"WAVE format 0x{tag:X4} is not supported."),
        };
    }

    private static float[] DecodePcm(ReadOnlySpan<byte> data, int bits, int channels)
    {
        int bytes = bits / 8;
        if (bytes is < 1 or > 4)
        {
            throw new NotSupportedException($"{bits}-bit PCM is not supported.");
        }

        int count = data.Length / bytes / channels * channels;
        var output = new float[count];
        for (int i = 0; i < count; i++)
        {
            var s = data.Slice(i * bytes, bytes);
            output[i] = bytes switch
            {
                1 => (s[0] - 128) / 128f,
                2 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                3 => ((s[0] << 8) | (s[1] << 16) | (s[2] << 24)) / 2147483648f,
                _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
            };
        }

        return output;
    }

    private static float[] DecodeFloat(ReadOnlySpan<byte> data, int bits, int channels)
    {
        int bytes = bits / 8;
        int count = data.Length / bytes / channels * channels;
        var output = new float[count];
        for (int i = 0; i < count; i++)
        {
            output[i] = bits == 64
                ? (float)BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(i * 8, 8))
                : BinaryPrimitives.ReadSingleLittleEndian(data.Slice(i * 4, 4));
        }

        return output;
    }

    private static float[] DecodeMsAdpcm(ReadOnlySpan<byte> data, ReadOnlySpan<byte> fmt, int channels, int blockAlign)
    {
        if (fmt.Length < 22 || blockAlign <= 0)
        {
            throw new InvalidDataException("MS-ADPCM format chunk is too short.");
        }

        int samplesPerBlock = BinaryPrimitives.ReadUInt16LittleEndian(fmt[18..]);
        int numCoef = BinaryPrimitives.ReadUInt16LittleEndian(fmt[20..]);
        var coef1 = new int[numCoef];
        var coef2 = new int[numCoef];
        for (int i = 0; i < numCoef && 22 + (i * 4) + 4 <= fmt.Length; i++)
        {
            coef1[i] = BinaryPrimitives.ReadInt16LittleEndian(fmt[(22 + (i * 4))..]);
            coef2[i] = BinaryPrimitives.ReadInt16LittleEndian(fmt[(24 + (i * 4))..]);
        }

        var output = new List<float>(data.Length * 2);
        var pred = new int[channels];
        var delta = new int[channels];
        var s1 = new int[channels];
        var s2 = new int[channels];

        for (int blockStart = 0; blockStart + (7 * channels) <= data.Length; blockStart += blockAlign)
        {
            var block = data.Slice(blockStart, Math.Min(blockAlign, data.Length - blockStart));
            int p = 0;
            for (int c = 0; c < channels; c++)
            {
                pred[c] = Math.Min(block[p++], numCoef - 1);
            }

            for (int c = 0; c < channels; c++, p += 2)
            {
                delta[c] = BinaryPrimitives.ReadInt16LittleEndian(block[p..]);
            }

            for (int c = 0; c < channels; c++, p += 2)
            {
                s1[c] = BinaryPrimitives.ReadInt16LittleEndian(block[p..]);
            }

            for (int c = 0; c < channels; c++, p += 2)
            {
                s2[c] = BinaryPrimitives.ReadInt16LittleEndian(block[p..]);
            }

            // The two header samples come first (older one first).
            for (int c = 0; c < channels; c++)
            {
                output.Add(s2[c] / 32768f);
            }

            for (int c = 0; c < channels; c++)
            {
                output.Add(s1[c] / 32768f);
            }

            // Then nibbles, high nibble first; channels alternate nibble by nibble.
            int nibbles = Math.Max(0, (samplesPerBlock - 2) * channels);
            int total = Math.Min(nibbles, (block.Length - p) * 2);
            for (int n = 0; n < total; n++)
            {
                int c = n % channels;
                byte b = block[p + (n >> 1)];
                int nibble = (n & 1) == 0 ? b >> 4 : b & 0x0F;
                int signed = nibble >= 8 ? nibble - 16 : nibble;
                int predicted = ((s1[c] * coef1[pred[c]]) + (s2[c] * coef2[pred[c]])) >> 8;
                int sample = Math.Clamp(predicted + (signed * delta[c]), short.MinValue, short.MaxValue);
                s2[c] = s1[c];
                s1[c] = sample;
                delta[c] = Math.Max(16, (MsAdaptation[nibble] * delta[c]) >> 8);
                output.Add(sample / 32768f);
            }
        }

        return output.ToArray();
    }

    private static float[] DecodeImaAdpcm(ReadOnlySpan<byte> data, int channels, int blockAlign)
    {
        if (blockAlign <= 4 * channels)
        {
            throw new InvalidDataException("IMA-ADPCM block size is invalid.");
        }

        var output = new List<float>(data.Length * 2);
        var predictor = new int[channels];
        var index = new int[channels];
        var decoded = new List<float>[channels];

        for (int blockStart = 0; blockStart + (4 * channels) <= data.Length; blockStart += blockAlign)
        {
            var block = data.Slice(blockStart, Math.Min(blockAlign, data.Length - blockStart));
            for (int c = 0; c < channels; c++)
            {
                predictor[c] = BinaryPrimitives.ReadInt16LittleEndian(block[(c * 4)..]);
                index[c] = Math.Clamp((int)block[(c * 4) + 2], 0, 88);
                decoded[c] = new List<float> { predictor[c] / 32768f };
            }

            // After the headers, data comes in 4-byte groups per channel (8 samples each), low nibble first.
            for (int p = 4 * channels; p + (4 * channels) <= block.Length; p += 4 * channels)
            {
                for (int c = 0; c < channels; c++)
                {
                    for (int n = 0; n < 8; n++)
                    {
                        byte v = block[p + (c * 4) + (n >> 1)];
                        int nibble = (n & 1) == 0 ? v & 0x0F : v >> 4;
                        int step = ImaStep[index[c]];
                        int diff = step >> 3;
                        if ((nibble & 4) != 0)
                        {
                            diff += step;
                        }

                        if ((nibble & 2) != 0)
                        {
                            diff += step >> 1;
                        }

                        if ((nibble & 1) != 0)
                        {
                            diff += step >> 2;
                        }

                        predictor[c] = Math.Clamp((nibble & 8) != 0 ? predictor[c] - diff : predictor[c] + diff, short.MinValue, short.MaxValue);
                        index[c] = Math.Clamp(index[c] + ImaIndex[nibble], 0, 88);
                        decoded[c].Add(predictor[c] / 32768f);
                    }
                }
            }

            int frames = decoded.Min(d => d.Count);
            for (int i = 0; i < frames; i++)
            {
                for (int c = 0; c < channels; c++)
                {
                    output.Add(decoded[c][i]);
                }
            }
        }

        return output.ToArray();
    }
}
