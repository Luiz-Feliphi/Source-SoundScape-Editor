using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Audio.Mixing;
using static SoundscapeTool.Tests.Audio.TestWaves;

namespace SoundscapeTool.Tests.Audio;

public class WavDecoderTests
{
    [Fact]
    public void DecodesPcm16WithoutLoopPoint()
    {
        var clip = WavDecoder.Decode(Pcm16(100, channels: 2, rate: 22050));
        Assert.Equal(2, clip.Channels);
        Assert.Equal(22050, clip.SampleRate);
        Assert.Equal(100, clip.FrameCount);
        Assert.Equal(0.5f, clip.Samples[0], 4);
        Assert.False(clip.HasLoopPoint);
        Assert.True(clip.EngineSupported);
    }

    [Theory]
    [InlineData(LoopMarker.Cue)]
    [InlineData(LoopMarker.Smpl)]
    public void ReadsLoopPointFromCueOrSmpl(LoopMarker marker)
    {
        var clip = WavDecoder.Decode(Pcm16(1000, marker: marker, loopStart: 250));
        Assert.Equal(250, clip.LoopStart);
    }

    [Fact]
    public void LoopPointOutsideTheDataIsIgnored()
    {
        Assert.False(WavDecoder.Decode(Pcm16(100, marker: LoopMarker.Cue, loopStart: 5000)).HasLoopPoint);
    }

    [Fact]
    public void DecodesUnsigned8Bit()
    {
        var clip = WavDecoder.Decode(Pcm8(new byte[] { 0, 128, 255 }));
        Assert.Equal(-1f, clip.Samples[0], 4);
        Assert.Equal(0f, clip.Samples[1], 4);
        Assert.True(clip.Samples[2] > 0.99f);
        Assert.True(clip.EngineSupported);
    }

    [Fact]
    public void TwentyFourBitDecodesButIsNotEngineSupported()
    {
        var clip = WavDecoder.Decode(Pcm24(10));
        Assert.Equal(10, clip.FrameCount);
        Assert.False(clip.EngineSupported);
    }

    [Fact]
    public void DecodesMsAdpcmHeaderSamplesThenPrediction()
    {
        var clip = WavDecoder.Decode(MsAdpcm(s1: 1000, s2: 500, nibbleBytes: 2));
        Assert.Equal(6, clip.FrameCount);
        Assert.Equal(500 / 32768f, clip.Samples[0], 5);
        Assert.Equal(1000 / 32768f, clip.Samples[1], 5);

        // Coefficient pair (256, 0) and zero nibbles: every predicted sample repeats s1.
        Assert.All(clip.Samples.Skip(2), s => Assert.Equal(1000 / 32768f, s, 5));
        Assert.True(clip.EngineSupported);
    }

    [Fact]
    public void DecodesImaAdpcmAndFlagsItUnsupportedByTheEngine()
    {
        var clip = WavDecoder.Decode(ImaAdpcm(predictor: 100, groups: 1));
        Assert.Equal(9, clip.FrameCount);
        Assert.All(clip.Samples, s => Assert.Equal(100 / 32768f, s, 5));
        Assert.False(clip.EngineSupported);
    }

    [Fact]
    public void RejectsUnknownFormatsAndNonWaves()
    {
        Assert.Throws<NotSupportedException>(() => WavDecoder.Decode(Format(0x55)));
        Assert.Throws<InvalidDataException>(() => WavDecoder.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }));
    }

    [Fact]
    public void AudioDecoderRefusesOgg()
    {
        var ogg = "OggS"u8.ToArray().Concat(new byte[64]).ToArray();
        Assert.Throws<NotSupportedException>(() => AudioDecoder.Decode(ogg, "sound/music/a.ogg"));
    }
}

public class MixerTests
{
    private static float[] Render(Mixer mixer, int frames)
    {
        var buffer = new float[frames * 2];
        mixer.Read(buffer, 0, buffer.Length);
        return buffer;
    }

    [Theory]
    [InlineData(1f, 0.8f)]   // facing the listener: the left (front) take only
    [InlineData(-1f, 0.2f)]  // facing away: the right (rear) take only
    [InlineData(0f, 0.5f)]   // side on: half of each
    public void StereoDirectionalWaveCrossfadesFrontAndRearTakes(float face, float expected)
    {
        // SW_Mix16StereoDirectional: x = r + (l - r) * (1 + dspface) / 2 on both sides.
        var samples = Enumerable.Repeat(new[] { 0.8f, 0.2f }, 4000).SelectMany(x => x).ToArray();
        var mixer = new Mixer(44100);
        var voice = mixer.Play(new AudioClip(samples, 2, 44100, 0, "test", true), 1, 1);
        voice.Directional = true;
        voice.DspFace = face;

        var output = Render(mixer, 512);
        Assert.Equal(expected, output[256 * 2], 3);
        Assert.Equal(expected, output[(256 * 2) + 1], 3);
    }

    [Fact]
    public void StereoWaveWithoutDirectionalKeepsItsChannels()
    {
        var samples = Enumerable.Repeat(new[] { 0.8f, 0.2f }, 4000).SelectMany(x => x).ToArray();
        var mixer = new Mixer(44100);
        mixer.Play(new AudioClip(samples, 2, 44100, 0, "test", true), 1, 1).DspFace = -1f;

        var output = Render(mixer, 512);
        Assert.Equal(0.8f, output[256 * 2], 3);
        Assert.Equal(0.2f, output[(256 * 2) + 1], 3);
    }

    [Fact]
    public void NonLoopingVoicePlaysOnceAndFinishes()
    {
        var mixer = new Mixer(44100);
        var clip = WavDecoder.Decode(Pcm16(1000));
        var voice = mixer.Play(clip, 1, 1);
        var finished = new List<Voice>();
        mixer.VoiceFinished += finished.Add;

        var output = Render(mixer, 2048);
        Assert.Equal(0.5f, output[0], 3);
        Assert.Equal(0f, output[1500 * 2]);
        Assert.True(voice.Finished);
        Assert.Single(finished);
        Assert.Equal(0, mixer.VoiceCount);
    }

    [Fact]
    public void VoiceWithLoopPointKeepsPlaying()
    {
        var mixer = new Mixer(44100);
        var clip = WavDecoder.Decode(Pcm16(1000, marker: LoopMarker.Cue, loopStart: 200));
        var voice = mixer.Play(clip, 1, 1);
        var output = Render(mixer, 10_000);
        Assert.False(voice.Finished);
        Assert.Equal(0.5f, output[9_999 * 2], 3);
        Assert.InRange(voice.Position, 200, 1000);
    }

    [Fact]
    public void PitchChangesPlaybackSpeedAndSampleRateIsHonoured()
    {
        var mixer = new Mixer(44100);
        var voice = mixer.Play(WavDecoder.Decode(Pcm16(100_000, rate: 22050)), 1, 1, pitch: 200);
        Render(mixer, 4410);

        // 22050 Hz source at pitch 200 on a 44100 Hz mix advances one source frame per output frame.
        Assert.Equal(4410, voice.Position, 3);
    }

    [Fact]
    public void GainsAndMasterGainScaleTheOutput()
    {
        var mixer = new Mixer(44100) { MasterGain = 0.5f };
        mixer.Play(WavDecoder.Decode(Pcm16(10_000)), 1f, 0.25f);
        var output = Render(mixer, 1024);
        Assert.Equal(0.25f, output[600 * 2], 3);
        Assert.Equal(0.0625f, output[(600 * 2) + 1], 3);
    }

    [Fact]
    public void TickRunsBeforeEveryBlock()
    {
        var mixer = new Mixer(44100);
        int ticks = 0;
        double seconds = 0;
        mixer.Tick += dt =>
        {
            ticks++;
            seconds += dt;
        };

        Render(mixer, Mixer.BlockFrames * 3);
        Assert.Equal(3, ticks);
        Assert.Equal(Mixer.BlockFrames * 3 / 44100.0, seconds, 9);
        Assert.Equal(seconds, mixer.Time, 9);
    }
}
