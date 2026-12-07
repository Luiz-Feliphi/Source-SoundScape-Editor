using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;
using SoundscapeTool.Audio.Effects;

namespace SoundscapeTool.App.ViewModels;

/// <summary>A category title in the effect list (not selectable).</summary>
public sealed record EffectGroupHeader(string Title);

/// <summary>One slider of the chosen effect. Logarithmic parameters move in ratios (the slider runs 0–1000).</summary>
public sealed partial class EffectParameterViewModel : ObservableObject
{
    private readonly Action _changed;

    [ObservableProperty]
    private double _value;

    public EffectParameterViewModel(EffectParameter definition, double value, Action changed)
    {
        Definition = definition;
        _value = value;
        _changed = changed;
    }

    public EffectParameter Definition { get; }

    public string Label => Definition.Label;

    public string Help => string.IsNullOrEmpty(Definition.Help) ? $"{Definition.Label}: {Format(Definition.Min)} to {Format(Definition.Max)} {Definition.Unit}" : Definition.Help;

    /// <summary>Slider position 0–1000.</summary>
    public double Slider
    {
        get
        {
            var d = Definition;
            if (d.Logarithmic && d.Min > 0)
            {
                return 1000 * Math.Log(Value / d.Min) / Math.Log(d.Max / d.Min);
            }

            return 1000 * (Value - d.Min) / (d.Max - d.Min);
        }
        set
        {
            var d = Definition;
            double t = Math.Clamp(value / 1000, 0, 1);
            double v = d.Logarithmic && d.Min > 0 ? d.Min * Math.Pow(d.Max / d.Min, t) : d.Min + ((d.Max - d.Min) * t);
            Value = Math.Round(v, d.Decimals);
        }
    }

    /// <summary>The value as text, editable (invariant culture).</summary>
    public string Text
    {
        get => Format(Value);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                Value = Math.Round(Math.Clamp(v, Definition.Min, Definition.Max), Definition.Decimals);
            }
        }
    }

    public string Unit => Definition.Unit;

    private string Format(double v) => v.ToString(Definition.Decimals <= 0 ? "0" : "0." + new string('#', Definition.Decimals), CultureInfo.InvariantCulture);

    partial void OnValueChanged(double value)
    {
        OnPropertyChanged(nameof(Slider));
        OnPropertyChanged(nameof(Text));
        _changed();
    }
}

/// <summary>An effect with its settings in the chain.</summary>
public sealed partial class EffectChainItem : ObservableObject
{
    [ObservableProperty]
    private bool _enabled = true;

    public EffectChainItem(AudioEffect effect, Dictionary<string, double> values)
    {
        Effect = effect;
        Values = values;
    }

    public AudioEffect Effect { get; }

    public Dictionary<string, double> Values { get; }

    public string Name => Effect.Name;

    public string Summary => string.Join(" · ", Effect.Parameters.Take(3).Select(p =>
        $"{p.Label} {Values[p.Id].ToString(p.Decimals <= 0 ? "0" : "0.##", CultureInfo.InvariantCulture)}{(p.Unit.Length is > 0 and < 4 ? " " + p.Unit : string.Empty)}"));
}

/// <summary>What the graph shows, all measured from the effect's own processing (see <see cref="EffectAnalysis"/>).</summary>
public sealed class EffectGraph
{
    public EffectVisual Visual { get; init; }

    public int Rate { get; init; } = 44100;

    public double[] Frequencies { get; init; } = Array.Empty<double>();

    public double[] Response { get; init; } = Array.Empty<double>();

    public double[] SpectrumBefore { get; init; } = Array.Empty<double>();

    public float[] ImpulseLeft { get; init; } = Array.Empty<float>();

    public float[] ImpulseRight { get; init; } = Array.Empty<float>();

    public double[] TransferIn { get; init; } = Array.Empty<double>();

    public double[] TransferOut { get; init; } = Array.Empty<double>();

    public float[] Shape { get; init; } = Array.Empty<float>();

    /// <summary>Interleaved audio before and after (Stereo, Waveform); channels in <see cref="Channels"/>.</summary>
    public float[] Before { get; init; } = Array.Empty<float>();

    public float[] After { get; init; } = Array.Empty<float>();

    public int Channels { get; init; } = 1;

    /// <summary>Reverb drawing: room size 0–100 %, damping 0–100 %, RT60 in seconds.</summary>
    public double RoomSize { get; init; }

    public double Damping { get; init; }

    public double Decay { get; init; }

    public string Caption { get; init; } = string.Empty;

    public static EffectGraph Compute(AudioEffect effect, IReadOnlyDictionary<string, double> values, AudioClip? source)
    {
        int rate = source?.SampleRate ?? 44100;
        switch (effect.Visual)
        {
            case EffectVisual.FrequencyResponse:
            {
                var f = EffectAnalysis.LogFrequencies(rate);
                return new EffectGraph { Visual = effect.Visual, Rate = rate, Frequencies = f, Response = EffectAnalysis.FrequencyResponse(effect, values, rate, f),
                    Caption = "Frequency response, measured with an impulse through the effect" };
            }

            case EffectVisual.Impulse:
            {
                var (l, r) = EffectAnalysis.ImpulseResponse(effect, values, rate, 2.5);
                return new EffectGraph { Visual = effect.Visual, Rate = rate, ImpulseLeft = l, ImpulseRight = r,
                    Caption = "One click through the effect: each bar is a repeat (left above, right below)" };
            }

            case EffectVisual.Room:
            {
                var (l, r) = EffectAnalysis.ImpulseResponse(effect, values, rate, Math.Min(10, values["decay"] * 1.3 + 0.3));
                return new EffectGraph { Visual = effect.Visual, Rate = rate, ImpulseLeft = l, ImpulseRight = r,
                    RoomSize = values["size"], Damping = values["damping"], Decay = values["decay"],
                    Caption = "Room drawn to its relative size (darker walls absorb more) and the measured decay of a click" };
            }

            case EffectVisual.Transfer:
            {
                var input = Enumerable.Range(0, 31).Select(i => -60.0 + (i * 2)).ToArray();
                return new EffectGraph { Visual = effect.Visual, Rate = rate, TransferIn = input, TransferOut = EffectAnalysis.Transfer(effect, values, rate, input),
                    Caption = "Output level against input level, measured with steady 1 kHz tones" };
            }

            case EffectVisual.Shape:
                return new EffectGraph { Visual = effect.Visual, Rate = rate, Shape = EffectAnalysis.Shape(effect, values, rate),
                    Caption = "What each input sample becomes (a slow ramp from −1 to 1 through the effect)" };
        }

        // The rest show the user's own audio before and after.
        if (source is null || source.FrameCount == 0)
        {
            return new EffectGraph { Visual = effect.Visual, Rate = rate, Caption = "Open a sound to see this effect on it." };
        }

        var before = ClipEditing.Slice(source, new FrameRange(0, Math.Min(source.FrameCount, source.SampleRate * 5))).Samples;
        var after = (float[])before.Clone();
        effect.Process(after, source.Channels, rate, values);
        if (effect.Visual == EffectVisual.Spectrum)
        {
            var f = EffectAnalysis.LogFrequencies(rate);
            return new EffectGraph { Visual = effect.Visual, Rate = rate, Frequencies = f, Channels = source.Channels,
                SpectrumBefore = EffectAnalysis.Spectrum(before, source.Channels, rate, f), Response = EffectAnalysis.Spectrum(after, source.Channels, rate, f),
                Caption = "Average spectrum of the selection: before (grey) and after (orange)" };
        }

        return new EffectGraph { Visual = effect.Visual, Rate = rate, Before = before, After = after, Channels = source.Channels,
            Caption = effect.Visual == EffectVisual.Stereo
                ? (source.Channels == 2 ? "Stereo field of the selection (up = centre, sideways = difference between the sides): before grey, after orange" : "The sound is mono: it has no stereo field.")
                : "The selection's waveform: before (grey) and after (orange)" };
    }
}

/// <summary>
/// The Effects Studio: every effect of <see cref="EffectCatalog"/> with its parameters, presets, a graph measured from its real
/// processing, before/after listening, and a chain of effects applied in order. Applying always goes through the editor's undo.
/// </summary>
public sealed partial class EffectsStudioViewModel : ObservableObject
{
    private readonly AudioEditorViewModel _editor;
    private int _graphRequest;
    private int _previewRequest;
    private bool _previewing;

    [ObservableProperty]
    private object? _selectedItem;

    [ObservableProperty]
    private AudioEffect _selectedEffect;

    [ObservableProperty]
    private EffectPreset? _selectedPreset;

    [ObservableProperty]
    private EffectChainItem? _selectedChainItem;

    /// <summary>While on, every parameter change renders the preview again and restarts it.</summary>
    [ObservableProperty]
    private bool _livePreview = true;

    [ObservableProperty]
    private EffectGraph? _graph;

    [ObservableProperty]
    private string _status = "Choose an effect, shape it, listen with Preview, then Apply or add it to the chain.";

    // Debounces are DispatcherTimers (as elsewhere in the app), so nothing fires from a timer thread after the window is gone.
    private readonly DispatcherTimer _graphTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TaskCompletionSource? _graphPending;

    public EffectsStudioViewModel(AudioEditorViewModel editor)
    {
        _editor = editor;
        _graphTimer.Tick += (_, _) =>
        {
            _graphTimer.Stop();
            _ = MeasureGraphAsync();
        };
        _liveTimer.Tick += (_, _) =>
        {
            _liveTimer.Stop();
            _ = PreviewAsync(chainOnly: false);
        };
        Items = EffectCatalog.All.GroupBy(e => e.Category)
            .SelectMany(g => new object[] { new EffectGroupHeader(CategoryTitle(g.Key)) }.Concat(g))
            .ToList();
        _selectedEffect = EffectCatalog.Get("reverb");
        _selectedItem = _selectedEffect;
        LoadParameters(_selectedEffect.Defaults());
        _editor.ClipLoaded += () =>
        {
            if (!_loadingSource)
            {
                // Another sound was opened in the editor: none of the listed sources is the one being processed now.
                foreach (var s in Sources)
                {
                    s.IsActive = false;
                }
            }
        };
        _editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AudioEditorViewModel.EffectTargetText))
            {
                OnPropertyChanged(nameof(TargetText));
                RefreshGraph();
            }

        };
    }

    public IReadOnlyList<object> Items { get; }

    /// <summary>The Audio editor whose sound the studio processes (its undo takes back an Apply).</summary>
    public AudioEditorViewModel Editor => _editor;

    public ObservableCollection<EffectParameterViewModel> Parameters { get; } = new();

    public ObservableCollection<EffectChainItem> Chain { get; } = new();

    public IReadOnlyList<EffectPreset> Presets => SelectedEffect.Presets;

    public string TargetText => _editor.EffectTargetText;

    public string CategoryText => CategoryTitle(SelectedEffect.Category);

    public bool HasChain => Chain.Count > 0;

    public static string CategoryTitle(EffectCategory c) => c switch
    {
        EffectCategory.TimeBased => "TIME-BASED",
        EffectCategory.Filters => "FILTERS & EQ",
        EffectCategory.Distortion => "DISTORTION & SATURATION",
        EffectCategory.Restoration => "NOISE & RESTORATION",
        _ => c.ToString().ToUpperInvariant(),
    };

    /// <summary>The current settings of the chosen effect.</summary>
    public Dictionary<string, double> Values() => Parameters.ToDictionary(p => p.Definition.Id, p => p.Value);

    partial void OnSelectedItemChanged(object? value)
    {
        if (value is AudioEffect effect)
        {
            SelectedEffect = effect;
        }
        else if (value is EffectGroupHeader)
        {
            SelectedItem = SelectedEffect; // headers are not selectable
        }
    }

    partial void OnSelectedEffectChanged(AudioEffect value)
    {
        LoadParameters(value.Defaults());
        OnPropertyChanged(nameof(Presets));
        OnPropertyChanged(nameof(CategoryText));
        SelectedPreset = value.Presets[0];
        Status = value.Description;
    }

    partial void OnSelectedPresetChanged(EffectPreset? value)
    {
        if (value is not null)
        {
            LoadParameters(new Dictionary<string, double>(value.Values));
            ParametersChanged();
        }
    }

    private void LoadParameters(IReadOnlyDictionary<string, double> values)
    {
        Parameters.Clear();
        foreach (var p in SelectedEffect.Parameters)
        {
            Parameters.Add(new EffectParameterViewModel(p, values.TryGetValue(p.Id, out double v) ? v : p.Default, ParametersChanged));
        }

        RefreshGraph();
    }

    private void ParametersChanged()
    {
        RefreshGraph();
        if (_previewing && LivePreview)
        {
            _liveTimer.Stop();
            _liveTimer.Start();
        }
    }

    /// <summary>Completes when <see cref="Graph"/> shows the current settings.</summary>
    public Task GraphReady => _graphPending?.Task ?? Task.CompletedTask;

    /// <summary>Measures the graph in the background, a moment after the last change.</summary>
    private void RefreshGraph()
    {
        _graphRequest++;
        _graphPending ??= new TaskCompletionSource();
        _graphTimer.Stop();
        _graphTimer.Start();
    }

    private async Task MeasureGraphAsync()
    {
        int request = _graphRequest;
        var effect = SelectedEffect;
        var values = Values();
        var source = _editor.PreviewSource(out _);
        var graph = await Task.Run(() => EffectGraph.Compute(effect, values, source));
        if (request == _graphRequest)
        {
            Graph = graph;
            _graphPending?.TrySetResult();
            _graphPending = null;
        }
    }

    [RelayCommand]
    private void Reset()
    {
        SelectedPreset = SelectedEffect.Presets[0];
        LoadParameters(SelectedEffect.Defaults());
        ParametersChanged();
        Status = $"{SelectedEffect.Name}: back to its default settings.";
    }

    /// <summary>After: plays the selection (or 10 s from the cursor) through the chosen effect. Nothing is changed.</summary>
    [RelayCommand]
    private Task Preview() => PreviewAsync(chainOnly: false);

    /// <summary>Plays the enabled chain (and not the chosen effect unless it was added).</summary>
    [RelayCommand]
    private Task PreviewChain() => PreviewAsync(chainOnly: true);

    /// <summary>Before: plays the same audio untouched, to compare.</summary>
    [RelayCommand]
    private void PlayOriginal()
    {
        _previewing = false;
        if (_editor.PreviewSource(out int offset) is { } piece)
        {
            _editor.PlayPreview(piece, offset, "Playing the original (before).");
            Status = "Before: the original audio.";
        }
        else
        {
            Status = "Nothing to play: drop a sound on Sources (or open one in the Audio editor) first.";
        }
    }

    [RelayCommand]
    private void StopPreview()
    {
        _previewing = false;
        _previewRequest++;
        _liveTimer.Stop();
        _editor.Stop();
        Status = "Stopped.";
    }

    private async Task PreviewAsync(bool chainOnly)
    {
        int request = ++_previewRequest;

        if (_editor.PreviewSource(out int offset) is not { } piece)
        {
            Status = "Nothing to preview: drop a sound on Sources (or open one in the Audio editor) first.";
            return;
        }

        var steps = chainOnly ? ChainSteps() : new List<(AudioEffect, Dictionary<string, double>)> { (SelectedEffect, Values()) };
        if (steps.Count == 0)
        {
            Status = "The chain is empty (or every effect in it is off).";
            return;
        }

        Status = "Rendering the preview…";
        await Task.Run(() =>
        {
            foreach (var (effect, values) in steps)
            {
                effect.Process(piece.Samples, piece.Channels, piece.SampleRate, values);
            }
        });
        if (request != _previewRequest)
        {
            return;
        }

        _previewing = !chainOnly;
        string what = chainOnly ? "the chain" : SelectedEffect.Name;
        _editor.PlayPreview(piece, offset, $"Previewing {what} — nothing is changed until Apply.");
        Status = $"After: {what}" + (LivePreview && !chainOnly ? " (live: changes restart the preview)." : ".");
    }

    private string NotApplied() => _editor.HasClip
        ? "Not applied: the Audio editor is busy with another operation. Try again when it finishes."
        : "Nothing to apply to: drop a sound on Sources (or open one in the Audio editor) first.";

    private List<(AudioEffect, Dictionary<string, double>)> ChainSteps() =>
        Chain.Where(c => c.Enabled).Select(c => (c.Effect, new Dictionary<string, double>(c.Values))).ToList();

    /// <summary>Applies the chosen effect to the selection (or the whole sound) as one undo step.</summary>
    [RelayCommand]
    private async Task Apply()
    {
        _previewing = false;
        var effect = SelectedEffect;
        var values = Values();
        Status = await _editor.ApplyEffectAsync(effect.Name, (clip, range) => effect.Apply(clip, range, values))
            ? $"{effect.Name} applied. Ctrl+Z (here or in the editor) takes it back."
            : NotApplied();
        RefreshGraph();
    }

    [RelayCommand]
    private void AddToChain()
    {
        Chain.Add(new EffectChainItem(SelectedEffect, Values()));
        OnPropertyChanged(nameof(HasChain));
        Status = $"{SelectedEffect.Name} added to the chain ({Chain.Count} effect(s)).";
    }

    [RelayCommand]
    private async Task ApplyChain()
    {
        var steps = ChainSteps();
        if (steps.Count == 0)
        {
            Status = "The chain is empty (or every effect in it is off).";
            return;
        }

        _previewing = false;
        string label = "Chain: " + string.Join(" → ", steps.Select(s => s.Item1.Name));
        Status = await _editor.ApplyEffectAsync(label, (clip, range) =>
        {
            foreach (var (effect, values) in steps)
            {
                effect.Apply(clip, range, values);
            }
        })
            ? $"{label} applied as one undo step."
            : NotApplied();
        RefreshGraph();
    }

    /// <summary>Loads a chain entry's settings back into the editor panel.</summary>
    [RelayCommand]
    private void EditChainItem(EffectChainItem? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedItem = item.Effect;
        LoadParameters(item.Values);
        Status = $"Editing the settings of {item.Name} from the chain: Update in chain stores the changes.";
        SelectedChainItem = item;
    }

    [RelayCommand]
    private void UpdateChainItem()
    {
        if (SelectedChainItem is { } item && item.Effect == SelectedEffect)
        {
            int index = Chain.IndexOf(item);
            Chain[index] = new EffectChainItem(item.Effect, Values()) { Enabled = item.Enabled };
            SelectedChainItem = Chain[index];
            Status = $"{item.Name} in the chain now uses these settings.";
        }
        else
        {
            Status = "Select a chain entry of the same effect first (Edit on the entry).";
        }
    }

    [RelayCommand]
    private void RemoveChainItem(EffectChainItem? item)
    {
        if (item is not null && Chain.Remove(item))
        {
            OnPropertyChanged(nameof(HasChain));
        }
    }

    [RelayCommand]
    private void MoveChainItemUp(EffectChainItem? item) => Move(item, -1);

    [RelayCommand]
    private void MoveChainItemDown(EffectChainItem? item) => Move(item, 1);

    private void Move(EffectChainItem? item, int by)
    {
        int i = item is null ? -1 : Chain.IndexOf(item);
        int j = i + by;
        if (i >= 0 && j >= 0 && j < Chain.Count)
        {
            Chain.Move(i, j);
        }
    }

    [RelayCommand]
    private void ClearChain()
    {
        Chain.Clear();
        OnPropertyChanged(nameof(HasChain));
    }
}
