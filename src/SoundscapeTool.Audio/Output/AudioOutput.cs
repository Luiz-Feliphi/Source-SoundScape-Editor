using NAudio.CoreAudioApi;
using NAudio.Wave;
using SoundscapeTool.Audio.Mixing;

namespace SoundscapeTool.Audio.Output;

/// <summary>Plays a <see cref="Mixer"/> on the default Windows output device.</summary>
public sealed class AudioOutput : IDisposable
{
    private IWavePlayer? _player;

    private AudioOutput(Mixer mixer, IWavePlayer player, string description)
    {
        Mixer = mixer;
        _player = player;
        Description = description;
    }

    public Mixer Mixer { get; }

    /// <summary>Which API and device rate are in use, for the status bar.</summary>
    public string Description { get; }

    public bool IsPlaying => _player?.PlaybackState == PlaybackState.Playing;

    /// <summary>
    /// Opens the default device. WASAPI shared mode is used at the device's own mix rate so no extra resampling
    /// happens; if that fails, WinMM (waveOut) at 44.1 kHz is used instead.
    /// </summary>
    public static AudioOutput Open(int latencyMs = 60)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Audio output is only implemented for Windows.");
        }

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            int rate = device.AudioClient.MixFormat.SampleRate;
            var mixer = new Mixer(rate);
            var wasapi = new WasapiOut(device, AudioClientShareMode.Shared, true, latencyMs);
            wasapi.Init(new MixerSampleProvider(mixer));
            return new AudioOutput(mixer, wasapi, $"WASAPI · {device.FriendlyName} · {rate} Hz");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            var mixer = new Mixer(44100);
            var waveOut = new WaveOutEvent { DesiredLatency = Math.Max(latencyMs, 100) };
            waveOut.Init(new MixerSampleProvider(mixer));
            return new AudioOutput(mixer, waveOut, "WinMM · default device · 44100 Hz");
        }
    }

    public void Start() => _player?.Play();

    public void Pause() => _player?.Pause();

    public void Dispose()
    {
        _player?.Stop();
        _player?.Dispose();
        _player = null;
    }

    private sealed class MixerSampleProvider : ISampleProvider
    {
        private readonly Mixer _mixer;

        public MixerSampleProvider(Mixer mixer)
        {
            _mixer = mixer;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(mixer.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count) => _mixer.Read(buffer, offset, count);
    }
}
