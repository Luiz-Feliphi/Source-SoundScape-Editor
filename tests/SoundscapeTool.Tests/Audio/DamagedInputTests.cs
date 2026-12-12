using System.Buffers.Binary;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.SourceFs.Maps;
using SoundscapeTool.Tests.Preview;

namespace SoundscapeTool.Tests.Audio;

/// <summary>
/// Damaged files found by fuzzing (LTS audit): each used to throw an exception the app does not catch, which closed it.
/// Callers handle <see cref="InvalidDataException"/> as "not a playable / loadable file".
/// </summary>
public sealed class DamagedInputTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Damaged_mp3_frames_are_reported_as_invalid_data(int seed)
    {
        // Valid MPEG-1 layer III 128 kbps 44.1 kHz frame headers with random frame data: NLayer threw IndexOutOfRange.
        var rng = new Random(seed);
        var data = new List<byte>();
        for (int f = 0; f < 8; f++)
        {
            data.AddRange(new byte[] { 0xFF, 0xFB, 0x90, 0x64 });
            var payload = new byte[413];
            rng.NextBytes(payload);
            data.AddRange(payload);
        }

        Assert.Throws<InvalidDataException>(() => AudioDecoder.Decode(data.ToArray(), "damaged.mp3"));
    }

    private static int LumpOffset(byte[] bsp, int index) => BinaryPrimitives.ReadInt32LittleEndian(bsp.AsSpan(8 + (index * 16)));

    [Fact]
    public void Texdata_name_index_that_overflows_is_ignored()
    {
        var bsp = TestBsp.Build(TestBsp.Room(new(-64, -64, 0), new(64, 64, 128)));
        // nameStringTableID of the first dtexdata_t (offset 12): ×4 overflowed int and passed the bounds check.
        BinaryPrimitives.WriteInt32LittleEndian(bsp.AsSpan(LumpOffset(bsp, 2) + 12), 0x40000001);

        var map = BspMap.Load(bsp);
        Assert.True(map.BrushCount > 0);
    }

    [Fact]
    public void Bsp_node_that_points_back_up_the_tree_is_refused()
    {
        var bsp = TestBsp.Build(TestBsp.Room(new(-64, -64, 0), new(64, 64, 128)));
        // Node 0's front child = node 0: a cycle the trace would follow forever on the audio thread.
        BinaryPrimitives.WriteInt32LittleEndian(bsp.AsSpan(LumpOffset(bsp, 5) + 4), 0);

        Assert.Throws<InvalidDataException>(() => BspMap.Load(bsp));
    }

    [Fact]
    public void Bsp_brush_side_past_the_end_is_refused()
    {
        var bsp = TestBsp.Build(TestBsp.Room(new(-64, -64, 0), new(64, 64, 128)));
        // dbrush_t.firstside of the first brush far past the sides lump.
        BinaryPrimitives.WriteInt32LittleEndian(bsp.AsSpan(LumpOffset(bsp, 18)), 1_000_000);

        Assert.Throws<InvalidDataException>(() => BspMap.Load(bsp));
    }
}
