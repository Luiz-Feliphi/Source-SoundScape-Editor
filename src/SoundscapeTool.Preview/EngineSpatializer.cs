namespace SoundscapeTool.Preview;

/// <summary>
/// Per-channel gains the Source engine gives a sound on 2-speaker output, ported from <c>SND_Spatialize</c>,
/// <c>SND_GetGainFromMult</c> (<c>engine/sound_shared.cpp</c>), <c>CAudioDeviceBase::SpatializeChannel</c> /
/// <c>GetSpeakerVol</c> (<c>engine/audio/snd_dev_common.cpp</c>) and <c>RemapPlayerOrMusicVols</c>.
/// Not modelled: occlusion by world geometry, DSP room effects, sound mixer groups, the user's volume setting.
/// </summary>
public static class EngineSpatializer
{
    // Defaults of snd_refdist, snd_refdb, snd_foliage_db_loss, snd_gain_max, snd_gain_min.
    public const double RefDist = 36;
    public const double RefDb = 60;
    public const double FoliageDbLoss = 4;
    public const double GainMax = 1;
    public const double GainMin = 0.01;

    /// <summary><c>MAX_SNDLVL_VALUE</c>: 0–255 are normal levels, 256–511 the GoldSrc-compatible encoding.</summary>
    public const int MaxSoundLevel = 511;

    private const double CompExpMax = 2.5;
    private const double CompExpMin = 0.8;
    private const double CompThresh = 0.5;
    private const double DbMax = 140;
    private const double DbMed = 90;
    private const double VolCurvePower = 1.5;

    /// <summary><c>SNDLVL_TO_DIST_MULT</c>; 0 for sound level 0 (no attenuation).</summary>
    public static double DistMult(int soundLevel) =>
        soundLevel == 0 ? 0 : Math.Pow(10, RefDb / 20) / Math.Pow(10, soundLevel / 20.0) / RefDist;

    /// <summary><c>DIST_MULT_TO_SNDLVL</c>.</summary>
    public static int SoundLevelFromDistMult(double distMult) =>
        distMult == 0 ? 0 : (int)(20 * Math.Log10(Math.Pow(10, RefDb / 20) / (distMult * RefDist)));

    /// <summary><c>SNDLEVEL_IS_COMPATIBILITY_MODE</c>: levels 256–511 use GoldSrc's linear attenuation.</summary>
    public static bool IsCompatibilityLevel(int soundLevel) => soundLevel >= 256;

    /// <summary>The level the mixer uses (<c>SNDLEVEL_FROM_COMPATIBILITY_MODE</c> for 256–511).</summary>
    public static int EffectiveLevel(int soundLevel) => IsCompatibilityLevel(soundLevel) ? soundLevel - 256 : soundLevel;

    /// <summary>
    /// <c>SND_GetGain</c> for a world sound with <c>snd_gain</c> = 1: the GoldSrc-compatible linear falloff for encoded
    /// levels 256–511, otherwise <see cref="GainFromDistance"/>.
    /// </summary>
    public static double Gain(int soundLevel, double distance)
    {
        int level = EffectiveLevel(soundLevel);
        double distMult = DistMult(level);
        if (IsCompatibilityLevel(soundLevel))
        {
            double attenuation = Core.Engine.SoundLevels.ToAttenuation(SoundLevelFromDistMult(distMult));
            return Math.Clamp(1.0 - (distance * attenuation / 1000.0), 0, 1);
        }

        return distMult == 0 ? 1 : GainFromDistance(level, distance);
    }

    /// <summary><c>SND_GetGainFromMult</c> with <c>snd_gain</c> = 1.</summary>
    public static double GainFromDistance(int soundLevel, double distance)
    {
        double distMult = DistMult(soundLevel);
        double gain = 1;
        if (distMult == 0)
        {
            return gain;
        }

        double additionalDb = FoliageDbLoss * (distance / 1200);
        double relative = distance * distMult * Math.Pow(10, additionalDb / 20);
        gain = relative > 0.1 ? gain / relative : gain * 10;

        if (gain > CompThresh)
        {
            double power = CompExpMax;
            int level = SoundLevelFromDistMult(distMult);
            if (level > DbMed)
            {
                power = CompExpMax + ((level - DbMed) * (CompExpMin - CompExpMax) / (DbMax - DbMed));
            }

            double y = -1.0 / (Math.Pow(CompThresh, power) * (CompThresh - 1));
            gain = 1.0 - (1.0 / (y * Math.Pow(gain, power)));
            gain *= GainMax;
        }

        if (gain < GainMin)
        {
            gain = GainMin * (2.0 - (relative * GainMin));
            if (gain <= 0)
            {
                gain = 0.001;
            }
        }

        return gain;
    }

    /// <summary>Left/right gains (0–1) for a sound.</summary>
    /// <param name="volume">Script volume (the engine clamps it to 0–1 when converting to 0–255).</param>
    /// <param name="soundLevel">Sound level in dB; 0 means no distance attenuation; 256–511 are GoldSrc-compatible.</param>
    /// <param name="distance">Distance from the listener in game units (inches).</param>
    /// <param name="azimuth">Direction of the source: 0 = in front, 90 = right, -90 = left, 180 = behind.</param>
    /// <param name="fromPlayer">True for <c>EmitAmbientSound</c> (soundscape sounds without a position).</param>
    /// <param name="omni">The channel's wave type is <c>CHAR_OMNI</c> (see <see cref="IsOmni"/>): no panning.</param>
    public static (float Left, float Right) Compute(double volume, int soundLevel, double distance, double azimuth, bool fromPlayer, bool omni)
    {
        int masterVol = Math.Clamp((int)(volume * 255), 0, 255);
        double distMult = DistMult(EffectiveLevel(soundLevel));
        double mono = 0;
        if (distMult <= 0)
        {
            mono = 1; // "don't pan sounds with no attenuation"
        }
        else if (omni && !fromPlayer)
        {
            mono = 1; // omni-directional sources only attenuate by distance
        }

        double gain = distMult > 0 ? Gain(soundLevel, distance) : 1;

        // Engine yaw is measured from listener-right, counter-clockwise; player sounds come from just in front.
        double engineYaw = fromPlayer ? 90 : NormalizeDegrees(90 - azimuth);
        double rf = SpeakerVol(engineYaw, mono, 45, speakerIndex: 0);
        double lf = SpeakerVol(engineYaw, mono, 135, speakerIndex: 1);
        double rr = SpeakerVol(engineYaw, mono, 315, speakerIndex: 2);
        double lr = SpeakerVol(engineYaw, mono, 225, speakerIndex: 3);
        rf = Math.Clamp(rf + (rr * 0.75), 0, 1);
        lf = Math.Clamp(lf + (lr * 0.75), 0, 1);

        int right = Math.Clamp((int)(masterVol * gain * rf), 0, 255);
        int left = Math.Clamp((int)(masterVol * gain * lf), 0, 255);

        if (fromPlayer && mono >= 1)
        {
            // RemapPlayerOrMusicVols: on stereo output both channels get the summed volume.
            int total = Math.Clamp(right + left, 0, 255);
            right = left = total;
        }

        return (left / 255f, right / 255f);
    }

    /// <summary>
    /// Wave type as <c>S_StartDynamicSound</c> sets it: <c>@</c> among the leading sound characters makes it omni,
    /// <c>)</c> makes it spatial stereo, and a stereo file with no type (and not <c>#</c> dry) defaults to omni.
    /// </summary>
    public static bool IsOmni(string wave, bool stereoFile)
    {
        int lead = 0;
        while (lead < wave.Length && Core.Engine.SoundChars.All.Contains(wave[lead]))
        {
            lead++;
        }

        var chars = wave.AsSpan(0, lead);
        if (chars.Contains('@'))
        {
            return true;
        }

        bool typed = chars.IndexOfAny(")<>^") >= 0;
        return stereoFile && !typed && !chars.Contains('#');
    }

    /// <summary><c>GetSpeakerVol</c> for the 4-speaker layout mixed down to 2 channels, source at pitch 0.</summary>
    private static double SpeakerVol(double yawSource, double mono, double yawSpeaker, int speakerIndex)
    {
        double adif = Math.Abs(yawSource - yawSpeaker);
        if (adif > 180)
        {
            adif = 360 - adif;
        }

        double scale = adif >= 90 ? 0 : 1.0 - Math.Pow(adif / 90.0, VolCurvePower);

        // XfadeSpeakerVolToMono with fmix2channels: fronts go to 0.9, rears to 0.
        double target = speakerIndex < 2 ? 0.9 : 0.0;
        return scale + ((target - scale) * mono);
    }

    private static double NormalizeDegrees(double degrees)
    {
        degrees %= 360;
        return degrees < 0 ? degrees + 360 : degrees;
    }
}
