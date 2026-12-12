using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.Audio.Effects;

public enum EffectCategory
{
    Volume,
    Dynamics,
    TimeBased,
    Modulation,
    Filters,
    Distortion,
    Restoration,
    Creative,
}

/// <summary>What the Effects Studio draws for an effect. Every graph is computed by running the effect's own processing.</summary>
public enum EffectVisual
{
    /// <summary>Magnitude response of an impulse through the effect (filters, EQ).</summary>
    FrequencyResponse,

    /// <summary>The impulse response over time (echo and delay repeats).</summary>
    Impulse,

    /// <summary>Steady-state output level against input level (dynamics).</summary>
    Transfer,

    /// <summary>Output sample against input sample for a slow ramp (waveshapers).</summary>
    Shape,

    /// <summary>A room drawn to scale with the reverb's decay (reverbs).</summary>
    Room,

    /// <summary>Left against right of the processed selection (stereo effects).</summary>
    Stereo,

    /// <summary>The selection's waveform before and after.</summary>
    Waveform,

    /// <summary>The selection's average spectrum before and after.</summary>
    Spectrum,
}

/// <param name="Decimals">Digits shown and kept; 0 makes the parameter a whole number (a choice or a count).</param>
/// <param name="Logarithmic">The slider moves in ratios (frequencies, times).</param>
public sealed record EffectParameter(string Id, string Label, double Min, double Max, double Default, string Unit = "", string Help = "", int Decimals = 1, bool Logarithmic = false);

public sealed record EffectPreset(string Name, IReadOnlyDictionary<string, double> Values);

/// <summary>Processes an interleaved buffer in place; <c>p</c> reads a parameter by id (defaults filled in).</summary>
public delegate void EffectProcess(float[] samples, int channels, int rate, Func<string, double> p);

/// <summary>An effect of the Effects Studio: real processing, its parameters, presets and the graph that explains it.</summary>
public sealed class AudioEffect
{
    private readonly EffectProcess _process;

    public AudioEffect(string id, string name, EffectCategory category, EffectVisual visual, string description,
        IReadOnlyList<EffectParameter> parameters, EffectProcess process, IReadOnlyList<EffectPreset> presets)
    {
        Id = id;
        Name = name;
        Category = category;
        Visual = visual;
        Description = description;
        Parameters = parameters;
        _process = process;
        Presets = presets;
    }

    public string Id { get; }

    public string Name { get; }

    public EffectCategory Category { get; }

    public EffectVisual Visual { get; }

    public string Description { get; }

    public IReadOnlyList<EffectParameter> Parameters { get; }

    public IReadOnlyList<EffectPreset> Presets { get; }

    public Dictionary<string, double> Defaults() => Parameters.ToDictionary(p => p.Id, p => p.Default);

    /// <summary>Processes an interleaved buffer in place; missing values take their defaults, all are clamped to their range.</summary>
    public void Process(float[] samples, int channels, int rate, IReadOnlyDictionary<string, double>? values)
    {
        if (samples.Length < channels)
        {
            return;
        }

        _process(samples, channels, rate, id =>
        {
            var def = Parameters.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException($"{Name} has no parameter '{id}'.");
            double v = values is not null && values.TryGetValue(id, out double x) && double.IsFinite(x) ? x : def.Default;
            return Math.Clamp(v, def.Min, def.Max);
        });
    }

    /// <summary>Applies the effect to <paramref name="range"/> of <paramref name="clip"/> (or all of it), in place.</summary>
    public void Apply(AudioClip clip, FrameRange? range, IReadOnlyDictionary<string, double>? values)
    {
        var r = range ?? new FrameRange(0, clip.FrameCount);
        int start = Math.Clamp(r.Start, 0, clip.FrameCount);
        int end = Math.Clamp(r.End, start, clip.FrameCount);
        var buffer = new float[(end - start) * clip.Channels];
        Array.Copy(clip.Samples, start * clip.Channels, buffer, 0, buffer.Length);
        Process(buffer, clip.Channels, clip.SampleRate, values);
        Array.Copy(buffer, 0, clip.Samples, start * clip.Channels, buffer.Length);
    }

    public override string ToString() => Name;
}
