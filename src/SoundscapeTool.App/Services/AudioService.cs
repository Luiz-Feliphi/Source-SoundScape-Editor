using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Dsp;
using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Audio.Output;
using SoundscapeTool.Preview;

namespace SoundscapeTool.App.Services;

/// <summary>
/// Owns the output device, the mixer, the clip cache and the preview scheduler. The device is opened on first use so a
/// machine without audio can still edit files.
/// </summary>
public sealed class AudioService : IDisposable
{
    private readonly Func<string, byte[]?> _readFile;
    private AudioOutput? _output;
    private Voice? _fileVoice;
    private DspPresetFile? _dspPresets;

    public AudioService(Func<string, byte[]?> readFile)
    {
        _readFile = readFile;
        Clips = new ClipCache(path => _readFile(path));
    }

    public ClipCache Clips { get; }

    public PreviewEngine? Engine { get; private set; }

    public Mixer? Mixer => _output?.Mixer;

    public string DeviceDescription => _output?.Description ?? "Audio device not opened yet.";

    public string? Error { get; private set; }

    public bool IsRunning => _output?.IsPlaying == true;

    public float MasterVolume
    {
        get => _output?.Mixer.MasterGain ?? _pendingVolume;
        set
        {
            _pendingVolume = value;
            if (_output is not null)
            {
                _output.Mixer.MasterGain = value;
            }
        }
    }

    private float _pendingVolume = 0.8f;

    /// <summary>Opens the device if needed. Returns false (and sets <see cref="Error"/>) when no device can be used.</summary>
    public bool EnsureOpen()
    {
        if (_output is not null)
        {
            return true;
        }

        try
        {
            _output = AudioOutput.Open();
            _output.Mixer.MasterGain = _pendingVolume;
            var bus = new DspBus(_output.Mixer.SampleRate);
            bus.SetLibrary(_dspPresets);
            _output.Mixer.Dsp = bus;
            Engine = new PreviewEngine(_output.Mixer, Clips) { PlayerClassName = _playerClass };
            Engine.SetSoundMixers(SoundMixers);
            Error = null;
            return true;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException or NAudio.MmException)
        {
            Error = "No audio output: " + ex.Message;
            return false;
        }
    }

    /// <summary>The DSP bus of the open device, or null before the first play.</summary>
    public DspBus? Dsp => _output?.Mixer.Dsp;

    /// <summary>Whether room effects can be rendered: the active game provided a <c>dsp_presets.txt</c>.</summary>
    public bool HasDspPresets => _dspPresets is not null;

    /// <summary>Loads the room presets of the active game (null clears them; the preview then plays dry).</summary>
    public void SetDspPresets(string? text)
    {
        _dspPresets = string.IsNullOrWhiteSpace(text) ? null : DspPresetFile.Parse(text);
        _output?.Mixer.Dsp?.SetLibrary(_dspPresets);
    }

    private string _playerClass = "CBasePlayer";

    /// <summary>The active game's <c>scripts/soundmixers.txt</c>, or null when it has none (mix groups then play at 1).</summary>
    public SoundMixerFile? SoundMixers { get; private set; }

    /// <summary>Loads the mix groups and mixers of the active game, and the client class its local player has.</summary>
    public void SetSoundMixers(string? text, string playerClass)
    {
        SoundMixers = string.IsNullOrWhiteSpace(text) ? null : SoundMixerFile.Parse(text);
        _playerClass = playerClass;
        if (Engine is { } engine)
        {
            engine.PlayerClassName = playerClass;
            engine.SetSoundMixers(SoundMixers);
        }
    }

    public void Resume()
    {
        if (EnsureOpen())
        {
            _output!.Start();
        }
    }

    public void Pause() => _output?.Pause();

    private bool _filesUnderwater;
    private bool _auditioningFile; // PlayFile, not the audio editor's PlayClip

    /// <summary>Files played from the Asset Browser are heard through the game's <c>dsp_water</c> preset.</summary>
    public bool FilesUnderwater
    {
        get => _filesUnderwater;
        set
        {
            _filesUnderwater = value;
            SyncAuditionWater();
        }
    }

    private void SyncAuditionWater()
    {
        if (Dsp is { } dsp)
        {
            dsp.AuditionUnderwater = _filesUnderwater && _auditioningFile;
        }
    }

    /// <summary>Plays one file on its own (Asset Browser), centred like an ambient sound, replacing the previous one.</summary>
    public ClipResult PlayFile(string wave)
    {
        var result = Clips.Load(wave);
        if (result.Clip is null || !EnsureOpen())
        {
            return result;
        }

        StopFile();
        _auditioningFile = true;
        SyncAuditionWater();
        var (l, r) = EngineSpatializer.Compute(1.0, 0, 0, 0, fromPlayer: true, omni: false);
        _fileVoice = _output!.Mixer.Play(result.Clip, l, r, 100, tag: "file", audition: true);
        Engine?.SetExternalSound(_fileVoice, wave);
        _output.Start();
        return result;
    }

    /// <summary>Plays an in-memory clip (the audio editor's selection) like <see cref="PlayFile"/>; a clip with a loop point repeats.
    /// <paramref name="pitch"/> is the engine's percentage: 50 plays at half speed (and an octave lower), like a slowed tape.</summary>
    public bool PlayClip(AudioClip clip, double pitch = 100)
    {
        if (!EnsureOpen())
        {
            return false;
        }

        StopFile();
        _auditioningFile = false;
        SyncAuditionWater();
        var (l, r) = EngineSpatializer.Compute(1.0, 0, 0, 0, fromPlayer: true, omni: false);
        _fileVoice = _output!.Mixer.Play(clip, l, r, pitch, tag: "file", audition: true);
        _output.Start();
        return true;
    }

    public void StopFile()
    {
        if (_fileVoice is not null && _output is not null)
        {
            _output.Mixer.Stop(_fileVoice);
            Engine?.SetExternalSound(null, null);
        }

        _fileVoice = null;
    }

    public bool IsFilePlaying => _fileVoice is { Finished: false };

    private Voice? _underwaterVoice;

    /// <summary>The active game's <c>Player.AmbientUnderWater</c>, or null when its scripts do not define one.</summary>
    public GameSound? UnderwaterSound { get; set; }

    /// <summary>
    /// The sound the game client starts in <c>CBasePlayer::SetPlayerUnderwater(true)</c> and stops when the player comes up
    /// (baseplayer_shared.cpp): emitted by the player itself, so it is centred and at full distance gain, and it goes
    /// through dsp_water with the rest of the mix. Returns false when the game has no such sound or its wave is missing.
    /// </summary>
    public bool SetUnderwaterAmbience(bool on)
    {
        if (!on || UnderwaterSound is not { } sound)
        {
            if (_underwaterVoice is not null && _output is not null)
            {
                _output.Mixer.Stop(_underwaterVoice);
            }

            _underwaterVoice = null;
            return !on;
        }

        if (_underwaterVoice is { Finished: false })
        {
            return true;
        }

        if (Clips.Load(sound.Wave).Clip is not { } clip || !EnsureOpen())
        {
            return false;
        }

        var (l, r) = EngineSpatializer.Compute(sound.Volume, 0, 0, 0, fromPlayer: true, omni: false);
        _underwaterVoice = _output!.Mixer.Play(clip, l, r, 100, tag: "underwater");
        return true;
    }

    public double FilePosition => _fileVoice?.PositionSeconds ?? 0;

    public void Dispose()
    {
        Engine?.Dispose();
        _output?.Dispose();
    }
}
