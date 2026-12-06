using System.Buffers.Binary;
using System.Text;

namespace SoundscapeTool.Tests.Audio;

/// <summary>Builds small RIFF/WAVE files in memory.</summary>
public static class TestWaves
{
    public enum LoopMarker
    {
        None,
        Cue,
        Smpl,
    }

    /// <summary>16-bit PCM with a constant sample value (easy to check after mixing).</summary>
    public static byte[] Pcm16(int frames, int channels = 1, int rate = 44100, short value = 16384, LoopMarker marker = LoopMarker.None, int loopStart = 0)
    {
        var data = new byte[frames * channels * 2];
        for (int i = 0; i < frames * channels; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), value);
        }

        return Build(Fmt(1, channels, rate, channels * 2, 16), data, marker, loopStart);
    }

    public static byte[] Pcm8(byte[] samples, int rate = 22050) => Build(Fmt(1, 1, rate, 1, 8), samples, LoopMarker.None, 0);

    public static byte[] Pcm24(int frames) => Build(Fmt(1, 1, 44100, 3, 24), new byte[frames * 3], LoopMarker.None, 0);

    public static byte[] Format(ushort tag, int bits = 16) => Build(Fmt(tag, 1, 44100, bits / 8, bits), new byte[16], LoopMarker.None, 0);

    /// <summary>One mono MS-ADPCM block: predictor 0 (coefficients 256, 0), delta 16, header samples s1/s2, then zero nibbles.</summary>
    public static byte[] MsAdpcm(short s1, short s2, int nibbleBytes)
    {
        int samplesPerBlock = 2 + (nibbleBytes * 2);
        int blockAlign = 7 + nibbleBytes;
        var fmt = new byte[20 + 2 + (7 * 4)];
        Fmt(2, 1, 22050, blockAlign, 4).CopyTo(fmt, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(16), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(18), (ushort)samplesPerBlock);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(20), 7);
        short[,] coefs = { { 256, 0 }, { 512, -256 }, { 0, 0 }, { 192, 64 }, { 240, 0 }, { 460, -208 }, { 392, -232 } };
        for (int i = 0; i < 7; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(22 + (i * 4)), coefs[i, 0]);
            BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(24 + (i * 4)), coefs[i, 1]);
        }

        var block = new byte[blockAlign];
        block[0] = 0;
        BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(1), 16);
        BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(3), s1);
        BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(5), s2);
        return Build(fmt, block, LoopMarker.None, 0);
    }

    /// <summary>One mono IMA-ADPCM block: predictor, step index 0, then zero nibbles.</summary>
    public static byte[] ImaAdpcm(short predictor, int groups)
    {
        int blockAlign = 4 + (groups * 4);
        var fmt = Fmt(0x11, 1, 22050, blockAlign, 4);
        var block = new byte[blockAlign];
        BinaryPrimitives.WriteInt16LittleEndian(block, predictor);
        return Build(fmt, block, LoopMarker.None, 0);
    }

    private static byte[] Fmt(ushort tag, int channels, int rate, int blockAlign, int bits)
    {
        var fmt = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt, tag);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(4), rate);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(8), rate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), (ushort)bits);
        return fmt;
    }

    private static byte[] Build(byte[] fmt, byte[] data, LoopMarker marker, int loopStart)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write("RIFF"u8);
        w.Write(0);
        w.Write("WAVE"u8);
        Chunk(w, "fmt ", fmt);
        if (marker == LoopMarker.Cue)
        {
            var cue = new byte[4 + 24];
            BinaryPrimitives.WriteInt32LittleEndian(cue, 1);
            BinaryPrimitives.WriteInt32LittleEndian(cue.AsSpan(4 + 20), loopStart);
            Chunk(w, "cue ", cue);
        }

        Chunk(w, "data", data);
        if (marker == LoopMarker.Smpl)
        {
            var smpl = new byte[36 + 24];
            BinaryPrimitives.WriteInt32LittleEndian(smpl.AsSpan(28), 1);
            BinaryPrimitives.WriteInt32LittleEndian(smpl.AsSpan(36 + 4), 0);
            BinaryPrimitives.WriteInt32LittleEndian(smpl.AsSpan(36 + 8), loopStart);
            Chunk(w, "smpl", smpl);
        }

        w.Flush();
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        return bytes;
    }

    private static void Chunk(BinaryWriter w, string id, byte[] body)
    {
        w.Write(Encoding.ASCII.GetBytes(id));
        w.Write(body.Length);
        w.Write(body);
        if ((body.Length & 1) != 0)
        {
            w.Write((byte)0);
        }
    }
}
