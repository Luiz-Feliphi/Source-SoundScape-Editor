using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SoundscapeTool.Audio.Mixing;

namespace SoundscapeTool.Tests.Audio;

public class MixerDeviceBufferTests
{
    // NAudio hands the mixer the device's byte[] disguised as float[]; stale data in it must not survive a block.
    [Fact]
    public void SilentMixerClearsTheDevicesByteBuffer()
    {
        var device = new SampleToWaveProvider(new Source(new Mixer(48000)));
        var bytes = new byte[4096 * 8];
        Array.Fill(bytes, (byte)0x3D);

        device.Read(bytes, 0, bytes.Length);

        Assert.All(bytes, b => Assert.Equal(0, b));
    }

    private sealed class Source(Mixer mixer) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(mixer.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count) => mixer.Read(buffer, offset, count);
    }
}
