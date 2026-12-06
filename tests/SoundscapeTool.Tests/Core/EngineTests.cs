using SoundscapeTool.Core.Engine;

namespace SoundscapeTool.Tests.Core;

public class EngineTests
{
    [Theory]
    [InlineData("10,20", 10, 10)]
    [InlineData("0.5", 0.5, 0)]
    [InlineData("8 20", 8, 0)] // atof stops at the space: the engine reads 8
    [InlineData(" 3 , 5", 3, 2)]
    [InlineData("5,,9", 5, 4)] // strtok skips empty fields
    [InlineData("", 0, 0)]
    [InlineData("abc", 0, 0)]
    [InlineData("20,10", 20, -10)]
    [InlineData("1,2,3", 1, 1)]
    public void ReadIntervalMatchesEngine(string text, double start, double range)
    {
        var interval = Interval.Read(text);
        Assert.Equal(start, interval.Start, 6);
        Assert.Equal(range, interval.Range, 6);
    }

    [Fact]
    public void IntervalSampleStaysInBounds()
    {
        var random = new Random(1);
        var interval = Interval.Read("20,10");
        for (int i = 0; i < 1000; i++)
        {
            double v = interval.Sample(random);
            Assert.InRange(v, 10, 20);
        }
    }

    [Theory]
    [InlineData("1.5e2x", 150)]
    [InlineData("-.5", -0.5)]
    [InlineData("+7", 7)]
    [InlineData("e5", 0)]
    [InlineData("3e", 3)]
    public void AtofReadsLongestPrefix(string text, double expected) => Assert.Equal(expected, EngineNumbers.Atof(text), 6);

    [Theory]
    [InlineData("3", 3)]
    [InlineData("3.9", 3)]
    [InlineData("-2", -2)]
    [InlineData("x", 0)]
    [InlineData("7abc", 7)]
    public void KeyValuesIntMatchesGetInt(string text, int expected) => Assert.Equal(expected, EngineNumbers.KeyValuesInt(text));

    [Theory]
    [InlineData("SNDLVL_NORM", 75, true)]
    [InlineData("sndlvl_gunfire", 140, true)]
    [InlineData("SNDLVL_TALKING", 80, true)]
    [InlineData("SNDLVL_42dB", 42, true)]
    [InlineData("SNDLVL_181dB", 75, false)]
    [InlineData("SNDLVL_LOUD", 75, false)]
    public void SoundLevelNames(string name, int level, bool known)
    {
        Assert.Equal(level, SoundLevels.FromName(name, out bool k));
        Assert.Equal(known, k);
    }

    [Theory]
    [InlineData(0.8, 75)]
    [InlineData(1.0, 70)]
    [InlineData(0.0, 0)]
    [InlineData(2.0, 60)]
    public void AttenuationToSoundLevel(double attenuation, int level) =>
        Assert.Equal(level, SoundLevels.FromAttenuation(attenuation));

    [Theory]
    [InlineData("*ambient/a.wav", "sound/ambient/a.wav")]
    [InlineData("#)^ambient\\b.wav", "sound/ambient/b.wav")]
    [InlineData("ambient/c.wav", "sound/ambient/c.wav")]
    public void SoundCharsAreStripped(string value, string path) => Assert.Equal(path, SoundChars.ToSoundPath(value));
}
