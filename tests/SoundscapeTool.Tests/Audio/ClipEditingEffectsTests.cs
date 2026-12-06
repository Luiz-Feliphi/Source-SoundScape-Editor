using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.Tests.Audio;

public class ClipEditingEffectsTests
{
    private static AudioClip Clip(params float[] samples) => new(samples, channels: 1, sampleRate: 1000, loopStart: -1, format: "test", engineSupported: true);

    [Fact]
    public void NormalizeRaisesThePeakToMinusOneDb()
    {
        var clip = Clip(0.1f, -0.2f, 0.05f);
        ClipEditing.Normalize(clip);
        Assert.Equal(0.891f, Math.Abs(clip.Samples[1]), 2);
    }

    [Fact]
    public void GainScalesAndClips()
    {
        var clip = Clip(0.5f, -0.5f);
        ClipEditing.Gain(clip, null, 12); // ~x4
        Assert.Equal(1f, clip.Samples[0]);
        Assert.Equal(-1f, clip.Samples[1]);
    }

    [Fact]
    public void FadeInStartsSilentAndEndsAtOriginalLevel()
    {
        var clip = Clip(1f, 1f, 1f);
        ClipEditing.FadeIn(clip);
        Assert.Equal(0f, clip.Samples[0], 3);
        Assert.Equal(1f, clip.Samples[2], 3);
    }

    [Fact]
    public void FadeOutEndsSilent()
    {
        var clip = Clip(1f, 1f, 1f);
        ClipEditing.FadeOut(clip);
        Assert.Equal(1f, clip.Samples[0], 3);
        Assert.Equal(0f, clip.Samples[2], 3);
    }

    [Fact]
    public void ReverseFlipsFrameOrderWithinRange()
    {
        var clip = Clip(1f, 2f, 3f, 4f);
        ClipEditing.Reverse(clip, new FrameRange(1, 3));
        Assert.Equal(new[] { 1f, 3f, 2f, 4f }, clip.Samples);
    }

    [Fact]
    public void SilenceZeroesOnlyTheGivenRange()
    {
        var clip = Clip(1f, 1f, 1f, 1f);
        ClipEditing.Silence(clip, new FrameRange(1, 3));
        Assert.Equal(new[] { 1f, 0f, 0f, 1f }, clip.Samples);
    }

    [Fact]
    public void RemoveAndInsertAreInverse()
    {
        var clip = Clip(1, 2, 3, 4, 5);
        var removed = ClipEditing.Remove(clip, new FrameRange(1, 3));
        Assert.Equal(new[] { 1f, 4f, 5f }, removed.Samples);
        var back = ClipEditing.Insert(removed, 1, ClipEditing.Slice(clip, new FrameRange(1, 3)));
        Assert.Equal(clip.Samples, back.Samples);
        Assert.Throws<ArgumentException>(() => ClipEditing.Insert(clip, 0, new AudioClip(new float[2], 1, 2000, -1, "x", true)));
    }

    [Fact]
    public void WithChannelsAveragesToMonoAndDuplicatesToStereo()
    {
        var stereo = ClipEditing.WithChannels(Clip(0.2f, 0.4f), 2);
        Assert.Equal(new[] { 0.2f, 0.2f, 0.4f, 0.4f }, stereo.Samples);
        var mono = ClipEditing.WithChannels(new AudioClip(new[] { 0.2f, 0.6f }, 2, 1000, -1, "x", true), 1);
        Assert.Equal(0.4f, Assert.Single(mono.Samples), 5);
    }

    [Fact]
    public void CrossfadeLoopKeepsLengthAndLoopPointAndBlendsTheSeam()
    {
        var samples = Enumerable.Range(0, 100).Select(i => i < 50 ? 0f : 1f).ToArray();
        var faded = ClipEditing.CrossfadeLoop(new AudioClip(samples, 1, 1000, 20, "x", true), 20, 10);
        Assert.Equal(100, faded.FrameCount);
        Assert.Equal(20, faded.LoopStart);
        Assert.True(faded.Samples[99] < 0.5f); // the end now leads into the (silent) audio before the loop start
        Assert.Equal(1f, faded.Samples[80]);   // outside the fade nothing changes
    }
}
