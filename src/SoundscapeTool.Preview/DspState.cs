namespace SoundscapeTool.Preview;

/// <summary>
/// The engine-wide audio settings a soundscape writes: <c>dsp_room</c>, <c>dsp_player</c>, <c>dsp_volume</c> and
/// <c>snd_soundmixer</c>. They are console variables, so they outlive the soundscape that set them, except the last two,
/// which <c>C_SoundscapeSystem::StartNewSoundscape</c> reverts to their defaults when the new soundscape does not write them.
/// </summary>
public sealed record DspState(int Room, int Player, double Volume, string SoundMixer)
{
    public const double DefaultVolume = 1.0;
    public const string DefaultSoundMixer = "Default_Mix";

    public static DspState Default { get; } = new(0, 0, DefaultVolume, DefaultSoundMixer);

    /// <summary>The wet/dry share the engine uses for sounds at the default mix settings: <c>dsp_volume</c> above 1 does not reduce the dry sound.</summary>
    public bool IsDefault => this == Default;
}
