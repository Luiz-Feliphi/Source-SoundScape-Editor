namespace SoundscapeTool.Core.Engine;

/// <summary>Sound levels and attenuation as defined in <c>public/soundflags.h</c> and <c>SoundParametersInternal.cpp</c>.</summary>
public static class SoundLevels
{
    public const int Norm = 75;
    public const double AttnNorm = 0.8;

    /// <summary>The engine's lookup table, in its original order.</summary>
    public static IReadOnlyList<(string Name, int Level)> Named { get; } = new (string, int)[]
    {
        ("SNDLVL_NONE", 0), ("SNDLVL_20dB", 20), ("SNDLVL_25dB", 25), ("SNDLVL_30dB", 30), ("SNDLVL_35dB", 35),
        ("SNDLVL_40dB", 40), ("SNDLVL_45dB", 45), ("SNDLVL_50dB", 50), ("SNDLVL_55dB", 55), ("SNDLVL_IDLE", 60),
        ("SNDLVL_TALKING", 80), ("SNDLVL_60dB", 60), ("SNDLVL_65dB", 65), ("SNDLVL_STATIC", 66), ("SNDLVL_70dB", 70),
        ("SNDLVL_NORM", 75), ("SNDLVL_75dB", 75), ("SNDLVL_80dB", 80), ("SNDLVL_85dB", 85), ("SNDLVL_90dB", 90),
        ("SNDLVL_95dB", 95), ("SNDLVL_100dB", 100), ("SNDLVL_105dB", 105), ("SNDLVL_110dB", 110), ("SNDLVL_120dB", 120),
        ("SNDLVL_130dB", 130), ("SNDLVL_GUNFIRE", 140), ("SNDLVL_140dB", 140), ("SNDLVL_150dB", 150), ("SNDLVL_180dB", 180),
    };

    /// <summary>
    /// <c>TextToSoundLevel</c>: exact (case-insensitive) table match, else <c>SNDLVL_&lt;n&gt;</c> with 0 &lt; n ≤ 180,
    /// else <see cref="Norm"/>. <paramref name="known"/> is false in that last case (the engine prints "Unknown sound level").
    /// </summary>
    public static int FromName(string name, out bool known)
    {
        foreach (var (n, level) in Named)
        {
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            {
                known = true;
                return level;
            }
        }

        if (name.StartsWith("SNDLVL_", StringComparison.OrdinalIgnoreCase))
        {
            int value = EngineNumbers.Atoi(name["SNDLVL_".Length..]);
            if (value > 0 && value <= 180)
            {
                known = true;
                return value;
            }
        }

        known = false;
        return Norm;
    }

    /// <summary><c>ATTN_TO_SNDLVL(a)</c> = <c>(int)(50 + 20 / a)</c>, or 0 when <paramref name="attenuation"/> is 0.</summary>
    public static int FromAttenuation(double attenuation) =>
        attenuation == 0 ? 0 : (int)(float)(50 + 20 / (float)attenuation);

    /// <summary><c>SNDLVL_TO_ATTN(l)</c>.</summary>
    public static double ToAttenuation(int level) => level > 50 ? 20.0 / (level - 50) : 4.0;

    /// <summary>True when the value is read as a name (starts with <c>SNDLVL_</c>), as both soundscape processors check.</summary>
    public static bool IsNamed(string value) => value.StartsWith("SNDLVL_", StringComparison.OrdinalIgnoreCase);
}
