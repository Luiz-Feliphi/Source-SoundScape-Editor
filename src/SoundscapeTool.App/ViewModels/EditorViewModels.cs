using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.ViewModels;

/// <summary>Slider bounds of a numeric key; a value like <c>"0.4,0.8"</c> is a range the engine draws from.</summary>
public sealed record NumberSpec(double Lower, double Upper, double Step, double Default);

/// <summary>A titled set of fields in the properties panel.</summary>
public sealed partial class FieldGroup : ObservableObject
{
    private readonly Action<FieldGroup>? _copy;

    [ObservableProperty]
    private bool _isExpanded = true;

    public FieldGroup(string title, IEnumerable<FieldViewModel> fields, Action<FieldGroup>? copy = null)
    {
        Title = title;
        Fields = new ObservableCollection<FieldViewModel>(fields);
        _copy = copy;
    }

    public string Title { get; }

    public ObservableCollection<FieldViewModel> Fields { get; }

    /// <summary>Only rule properties can be copied (a soundscape's own keys are not rule properties).</summary>
    public bool CanCopy => _copy is not null;

    [RelayCommand]
    private void Copy() => _copy?.Invoke(this);
}

public enum FieldKind
{
    Text,
    Wave,
    Flag,
}

/// <summary>
/// One key of a rule or soundscape. Typing writes through the undo history; clearing the text keeps the key (so its
/// place in the file is kept); <see cref="RemoveCommand"/> deletes it.
/// </summary>
public sealed partial class FieldViewModel : ObservableObject
{
    private readonly Func<string?> _read;
    private readonly Action<string?> _write;
    private readonly Func<string?, string> _describe;
    private bool _refreshing;
    private bool _syncing;
    private bool _composing;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isSet;

    [ObservableProperty]
    private double _min;

    [ObservableProperty]
    private double _max;

    [ObservableProperty]
    private bool _isRangeMode;

    [ObservableProperty]
    private bool _numbersValid = true;

    [ObservableProperty]
    private string _reading = string.Empty;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private IBrush? _statusBrush;

    public FieldViewModel(string key, string label, string tooltip, Func<string?> read, Action<string?> write, Func<string?, string> describe,
        IReadOnlyList<string>? suggestions = null, FieldKind kind = FieldKind.Text, NumberSpec? number = null, IReadOnlyList<string>? quickValues = null)
    {
        Number = number;
        QuickValues = quickValues ?? Array.Empty<string>();
        Key = key;
        Label = label;
        Tooltip = tooltip;
        _read = read;
        _write = write;
        _describe = describe;
        Suggestions = suggestions ?? Array.Empty<string>();
        Kind = kind;
        Refresh();
    }

    public string Key { get; }

    public string Label { get; }

    public string Tooltip { get; }

    public FieldKind Kind { get; }

    public bool IsWave => Kind == FieldKind.Wave;

    public bool IsFlag => Kind == FieldKind.Flag;

    public bool IsText => Kind != FieldKind.Flag;

    public IReadOnlyList<string> Suggestions { get; }

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool ShowTextBox => IsText && !HasSuggestions && Number is null;

    public string Group { get; set; } = "General";

    public NumberSpec? Number { get; }

    public IReadOnlyList<string> QuickValues { get; }

    public bool HasQuickValues => QuickValues.Count > 0;

    public bool IsNumber => Number is not null;

    public double Lower => Number?.Lower ?? 0;

    public double Upper => Number?.Upper ?? 1;

    public double Step => Number?.Step ?? 0.1;

    public bool ShowSliders => Number is not null && NumbersValid;

    public bool ShowMax => ShowSliders && IsRangeMode;

    public string MinLabel => IsRangeMode ? "min" : "value";

    partial void OnNumbersValidChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSliders));
        OnPropertyChanged(nameof(ShowMax));
    }

    partial void OnIsRangeModeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMax));
        OnPropertyChanged(nameof(MinLabel));
        if (!_syncing)
        {
            if (value)
            {
                Max = Min;
            }

            Compose();
        }
    }

    partial void OnMinChanged(double value)
    {
        if (_syncing)
        {
            return;
        }

        if (IsRangeMode && Max < value)
        {
            _syncing = true;
            Max = value;
            _syncing = false;
        }

        Compose();
    }

    partial void OnMaxChanged(double value)
    {
        if (_syncing)
        {
            return;
        }

        if (Min > value)
        {
            _syncing = true;
            Min = value;
            _syncing = false;
        }

        Compose();
    }

    private static string FormatNumber(double v) => Math.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Writes the slider values as <c>"min"</c> or <c>"min,max"</c>.</summary>
    private void Compose()
    {
        _composing = true;
        Text = IsRangeMode ? $"{FormatNumber(Min)},{FormatNumber(Max)}" : FormatNumber(Min);
        _composing = false;
    }

    /// <summary>Reads <c>"a"</c> or <c>"a,b"</c> into the sliders; anything else leaves only the text box.</summary>
    private void SyncNumbers(string? value)
    {
        if (Number is null)
        {
            return;
        }

        _syncing = true;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (string.IsNullOrWhiteSpace(value))
        {
            Min = Max = Number.Default;
            IsRangeMode = false;
            NumbersValid = true;
        }
        else
        {
            var parts = value.Split(',');
            bool ok = parts.Length is 1 or 2 && double.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float, inv, out var a);
            double b = 0;
            if (ok && parts.Length == 2)
            {
                ok = double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float, inv, out b);
            }

            NumbersValid = ok;
            if (ok)
            {
                double.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float, inv, out var first);
                Min = first;
                IsRangeMode = parts.Length == 2;
                Max = parts.Length == 2 ? b : first;
            }
        }

        _syncing = false;
    }

    [RelayCommand]
    private void ApplyQuick(string? value) => Text = value ?? string.Empty;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    partial void OnStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    /// <summary>Checkbox view of a 0/1 key (only <c>suppress_on_restore</c>).</summary>
    public bool Flag
    {
        get => EngineNumbers.Atoi(Text) != 0;
        set
        {
            if (value != Flag)
            {
                _write(value ? "1" : null);
                Refresh();
            }
        }
    }

    public void Refresh()
    {
        string? value = _read();
        _refreshing = true;
        if ((value ?? string.Empty) != Text)
        {
            Text = value ?? string.Empty;
        }

        IsSet = value is not null;
        Reading = _describe(value);
        SyncNumbers(value);
        _refreshing = false;
        OnPropertyChanged(nameof(Flag));
    }

    partial void OnTextChanged(string value)
    {
        if (_refreshing)
        {
            return;
        }

        _write(value);
        IsSet = true;
        Reading = _describe(value);
        if (!_composing)
        {
            SyncNumbers(value);
        }
    }

    [RelayCommand]
    private void Remove()
    {
        _write(null);
        Refresh();
    }

    /// <summary>Set by the panel for rule fields: copies this one value for Paste properties.</summary>
    public Action<FieldViewModel>? CopyRequested { get; set; }

    public bool CanCopy => CopyRequested is not null && Kind != FieldKind.Wave;

    [RelayCommand]
    private void CopyValue() => CopyRequested?.Invoke(this);

    /// <summary>Sets the value from outside (drag and drop, asset browser).</summary>
    public void Assign(string value) => Text = value;
}

/// <summary>One entry of a <c>rndwave</c> block.</summary>
public sealed partial class WaveItemViewModel : ObservableObject
{
    private readonly Action<KvNode, string> _write;
    private bool _refreshing;

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private IBrush? _statusBrush;

    [ObservableProperty]
    private int _number;

    public WaveItemViewModel(KvNode node, int number, Action<KvNode, string> write)
    {
        Node = node;
        _number = number;
        _write = write;
        _text = node.IsPair ? node.Value ?? string.Empty : "{ block }";
        IsEditable = node.IsPair;
    }

    public KvNode Node { get; }

    public bool IsEditable { get; }

    /// <summary>Key of the entry; the engine accepts any key inside rndwave.</summary>
    public string Key => Node.Key;

    public void Refresh()
    {
        if (!Node.IsPair)
        {
            return;
        }

        _refreshing = true;
        if ((Node.Value ?? string.Empty) != Text)
        {
            Text = Node.Value ?? string.Empty;
        }

        _refreshing = false;
    }

    partial void OnTextChanged(string value)
    {
        if (!_refreshing && IsEditable)
        {
            _write(Node, value);
        }
    }

    /// <summary>Sets the value from outside (drag and drop).</summary>
    public void Assign(string value) => Text = value;
}

/// <summary>A rule that nests the soundscape being shown; <see cref="GoCommand"/> jumps to it.</summary>
public sealed partial class UsedByItem : ObservableObject
{
    private readonly MainViewModel _main;

    public UsedByItem(MainViewModel main, Soundscape owner, SoundscapeRule rule, string title, string detail)
    {
        _main = main;
        Owner = owner;
        Rule = rule;
        Title = title;
        Detail = detail;
    }

    public Soundscape Owner { get; }

    public SoundscapeRule Rule { get; }

    public string Title { get; }

    public string Detail { get; }

    [RelayCommand]
    private void Go() => _main.GoToRule(Owner, Rule);
}

/// <summary>The properties panel: either a soundscape's own keys or one rule's keys.</summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    private EditorViewModel(MainViewModel main, Soundscape soundscape, SoundscapeRule? rule)
    {
        _main = main;
        Soundscape = soundscape;
        Rule = rule;
    }

    public Soundscape Soundscape { get; }

    public SoundscapeRule? Rule { get; }

    public string KindLabel { get; private set; } = "SOUNDSCAPE";

    public IBrush KindBrush { get; private set; } = Palette.Accent;

    public string Title => Rule is null ? Soundscape.Name : RuleViewModel.TitleOf(Rule);

    public string Help { get; private set; } = string.Empty;

    public ObservableCollection<FieldViewModel> Fields { get; } = new();

    /// <summary>The fields under their headings (Source, Sound, Timing, Spatial…), in display order.</summary>
    public ObservableCollection<FieldGroup> Groups { get; } = new();

    /// <summary>Rules elsewhere that nest this soundscape (shown when no rule is selected).</summary>
    public ObservableCollection<UsedByItem> UsedBy { get; } = new();

    public bool ShowUsedBy => Rule is null;

    public bool HasUsedBy => UsedBy.Count > 0;

    public bool HasNoUsers => Rule is null && UsedBy.Count == 0;

    public string UsedByTitle => UsedBy.Count == 1 ? "USED AS NESTED BY 1 RULE" : $"USED AS NESTED BY {UsedBy.Count} RULES";

    private void LoadUsedBy()
    {
        UsedBy.Clear();
        if (Rule is null)
        {
            foreach (var user in _main.FindUsers(Soundscape.Name))
            {
                UsedBy.Add(user);
            }
        }

        OnPropertyChanged(nameof(HasUsedBy));
        OnPropertyChanged(nameof(HasNoUsers));
        OnPropertyChanged(nameof(UsedByTitle));
    }

    public ObservableCollection<WaveItemViewModel> Waves { get; } = new();

    public bool HasWaves => Rule is RandomRule;

    public bool IsNested => Rule is NestedRule;

    public ObservableCollection<string> Unknown { get; } = new();

    public bool HasUnknown => Unknown.Count > 0;

    /// <summary>A soundscape's own unknown entries (a rule shows its own under Advanced).</summary>
    public bool HasUnknownSoundscapeEntries => Rule is null && HasUnknown;

    public string WavesTitle => Waves.Count == 1 ? "Waves · 1 entry" : $"Waves · {Waves.Count} entries";

    public FieldViewModel? WaveField => Fields.FirstOrDefault(f => f.IsWave);

    public static EditorViewModel ForSoundscape(MainViewModel main, Soundscape soundscape)
    {
        var e = new EditorViewModel(main, soundscape, null)
        {
            Help = "Settings of the soundscape itself. A nested soundscape never changes DSP or the sound mixer.",
        };
        var s = soundscape;
        e.Add(new FieldViewModel("name", "Name", "Referenced by env_soundscape entities and by playsoundscape.",
            () => s.Name, v => main.Edit("Rename soundscape", () => s.Name = string.IsNullOrEmpty(v) ? s.Name : v, "rename"), v => Describe.Name(main, s, v)));
        if (e.Shows(KeyScope.Soundscape, Keys.FadeTime))
        {
            e.Add(e.Scalar(Keys.FadeTime, "Fade time", "Seconds over which this soundscape fades in (top-level soundscape only; Garry's Mod and Portal 2-era branches, not TF2 or CS:S). " +
                    "0 is ignored: soundscape_fadetime is used, and 3 s if that is 0 too; use a value near 0 for an almost instant start. Not a fade of the audio file.",
                v => v is null ? "Not set: soundscape_fadetime (3 s)." : EngineNumbers.Atof(v) > 0 ? $"Loops after this key fade in over {EngineNumbers.Format(EngineNumbers.Atof(v))} s." : "0 or less: ignored, soundscape_fadetime is used."));
        }

        e.Add(e.Scalar(Keys.Dsp, "DSP", "Room effect preset applied while this soundscape is active (dsp_presets.txt).", Describe.Dsp, Describe.DspPresets));
        e.Add(e.Scalar(Keys.DspPlayer, "DSP (player)", "DSP preset for sounds made by the player.", Describe.Dsp, Describe.DspPresets));
        e.Add(e.Scalar(Keys.DspVolume, "DSP volume", "Sets the dsp_volume convar while active.", v => v is null ? "Not set: dsp_volume is reverted to its default." : $"dsp_volume {EngineNumbers.Format(EngineNumbers.Atof(v))}"));
        if (e.Shows(KeyScope.Soundscape, Keys.SoundMixer))
        {
            e.Add(e.Scalar(Keys.SoundMixer, "Sound mixer", "Name of a sound mixer from the game's scripts/soundmixers.txt (sets snd_soundmixer). Its group volumes and ducking are applied in the preview; an unknown name keeps the previous mixer, as in the game.",
                v => v is null ? "Not set: snd_soundmixer is reverted." : "snd_soundmixer " + v));
        }
        e.LoadUnknown(soundscape.UnknownEntries);
        e.LoadUsedBy();
        return e;
    }

    public static EditorViewModel ForRule(MainViewModel main, Soundscape soundscape, SoundscapeRule rule)
    {
        var e = new EditorViewModel(main, soundscape, rule);
        switch (rule)
        {
            case LoopingRule loop:
                e.KindLabel = "PLAYLOOPING";
                e.KindBrush = Palette.Loop;
                e.Help = "Plays one wave continuously. The file repeats only if it has a loop point (cue or smpl chunk); otherwise it plays once.";
                e.Add(new FieldViewModel(Keys.Wave, "Wave", "Path relative to the game's sound/ folder. Drop a file from the Asset Browser here.",
                    () => loop.Wave, v => main.Edit("Change wave", () => loop.Wave = v, $"wave@{loop.Node.GetHashCode()}"), Describe.Wave, kind: FieldKind.Wave));
                e.Add(e.Scalar(Keys.Volume, "Volume", "0–1, or a range \"min,max\" drawn once when the loop starts.", v => Describe.Volume(v, "loop")));
                e.Add(e.Scalar(Keys.Pitch, "Pitch", "Percent; 100 plays the file as recorded. A range is drawn once and truncated to an integer.", v => Describe.Pitch(v, 100)));
                AddPositionalFields(e, rule, allowRandom: main.Preview.ActiveProfile.LoopRandomPosition);
                if (e.Shows(KeyScope.Looping, Keys.Radius))
                {
                    e.Add(e.Scalar(Keys.Radius, "Radius", "Garry's Mod only: above 0 the soundlevel becomes 0 and the volume follows the distance instead of the volume key: 1 within the radius, 1/(1 + 0.5·(d − r)/r) beyond, easing to 0.01 past 100× the radius.",
                        v => v is null ? "Not set." : EngineNumbers.Atof(v) > 0 ? $"Radius {EngineNumbers.Format(EngineNumbers.Atof(v))} units: full volume within it, the volume key is ignored." : "0 or less: no effect."));
                }

                break;
            case RandomRule random:
                e.KindLabel = "PLAYRANDOM";
                e.KindBrush = Palette.Random;
                e.Help = "Plays one wave picked at random from the list, again and again. The first shot comes after half a wait.";
                e.Add(e.Scalar(Keys.Volume, "Volume", "Drawn for every shot. Without a volume the engine plays nothing.", v => Describe.Volume(v, "random")));
                e.Add(e.Scalar(Keys.Pitch, "Pitch", "Drawn for every shot. Without a pitch the engine refuses to play (pitch 0).", v => Describe.Pitch(v, 0)));
                e.Add(e.Scalar(Keys.Time, "Time", "Seconds between shots, measured from the start of each shot. A range draws a new wait every time.", Describe.Time));
                AddPositionalFields(e, rule, allowRandom: true);
                e.LoadWaves(random);
                break;
            case NestedRule nested:
                e.KindLabel = "PLAYSOUNDSCAPE";
                e.KindBrush = Palette.Nested;
                e.Help = "Plays another soundscape inside this one. Its sounds are scaled by this volume and shifted by the positions below.";
                e.Add(new FieldViewModel(Keys.Name, "Soundscape", "The soundscape to nest.",
                    () => nested.Name, v => main.Edit("Change nested soundscape", () => nested.Name = v, $"name@{nested.Node.GetHashCode()}"),
                    v => Describe.NestedName(main, v), main.AllSoundscapeNames()));
                e.Add(e.Scalar(Keys.Volume, "Volume", "Multiplies the volume of every sound of the nested soundscape (drawn once).", v => v is null ? "Not set: 1 (unchanged)." : Describe.Volume(v, "nested")));
                e.Add(e.Scalar(Keys.Position, "Position offset", "Added to every position used by the nested soundscape.", v => v is null ? "Not set: 0." : $"Positions shifted by {EngineNumbers.KeyValuesInt(v)}."));
                e.Add(e.Scalar(Keys.PositionOverride, "Position override", "Forces every sound of the nested soundscape (ambient ones too) to come from this position.", v => Describe.Override(v, all: true), Describe.Positions));
                e.Add(e.Scalar(Keys.AmbientPositionOverride, "Ambient position override", "Gives sounds without a position this position instead of playing them everywhere.", v => Describe.Override(v, all: false), Describe.Positions));
                if (e.Shows(KeyScope.Nested, Keys.AmbientOriginOverride))
                {
                    e.Add(e.Scalar(Keys.AmbientOriginOverride, "Ambient origin override", "Garry's Mod only: \"x,y,z\" map point for every sound of the nested soundscape that has no position. Replaces one set further up.",
                        v => v is null ? "Not set." : $"Unpositioned sounds play from {v}."));
                }

                break;
        }

        e.LoadUnknown(rule.UnknownEntries);
        return e;
    }

    private static void AddPositionalFields(EditorViewModel e, SoundscapeRule rule, bool allowRandom)
    {
        var sound = (SoundRule)rule;
        e.Add(e.Scalar(Keys.Position, "Position", allowRandom
                ? "Index of an env_soundscape position (0–7), \"random\" for a point around the listener, or empty to play everywhere."
                : "Index of an env_soundscape position (0–7), or empty to play everywhere.",
            v => Describe.Position(v, allowRandom), allowRandom ? Describe.PositionsWithRandom : Describe.Positions));
        e.Add(e.Scalar(Keys.SoundLevel, "Sound level", "How far the sound carries (dB or SNDLVL_ name). Ignored for sounds without a position.",
            v => Describe.SoundLevel(v, sound), SoundLevels.Named.Select(n => n.Name).ToList()));
        e.Add(e.Scalar(Keys.Attenuation, "Attenuation", "Old-style attenuation, converted to a sound level (50 + 20 / a). Applied in file order with soundlevel.",
            Describe.Attenuation));
        if (e.Shows(rule is LoopingRule ? KeyScope.Looping : KeyScope.Random, Keys.Origin))
        {
            e.Add(e.Scalar(Keys.Origin, "Origin", "Garry's Mod only: \"x,y,z\" map point the sound plays from, instead of a position index.",
                v => v is null ? "Not set." : $"Plays from the map point {v}."));
        }

        e.Add(new FieldViewModel(Keys.SuppressOnRestore, "Suppress on restore", "Do not restart this sound when a saved game is loaded.",
            () => rule.Get(Keys.SuppressOnRestore), v => e._main.Edit("Change suppress_on_restore", () => rule.Set(Keys.SuppressOnRestore, v)),
            v => v is null ? "Restarted when a save is loaded." : EngineNumbers.Atoi(v) != 0 ? "Not restarted when a save is loaded." : "Restarted (value is 0).",
            kind: FieldKind.Flag));
    }

    private static readonly Dictionary<string, NumberSpec> Numbers = new()
    {
        [Keys.Volume] = new NumberSpec(0, 1, 0.05, 1),
        [Keys.Pitch] = new NumberSpec(1, 255, 1, 100),
        [Keys.Time] = new NumberSpec(0, 120, 0.5, 10),
        [Keys.DspVolume] = new NumberSpec(0, 2, 0.05, 1),
        [Keys.FadeTime] = new NumberSpec(0, 30, 0.5, 1),
    };

    private static readonly Dictionary<string, string[]> Quick = new()
    {
        [Keys.Volume] = new[] { "0.25", "0.5", "0.75", "1", "0.4,0.8" },
        [Keys.Pitch] = new[] { "80", "100", "120", "95,105" },
        [Keys.Time] = new[] { "5", "10,20", "30,60" },
        [Keys.Position] = new[] { "0", "1", "2", "3", "4", "5", "6", "7" },
        [Keys.FadeTime] = new[] { "0.5", "1.0", "2", "3" },
    };

    /// <summary>Show a key the active engine reads, or one the file already sets (never hide data).</summary>
    private bool Shows(KeyScope scope, string key) =>
        _main.Preview.ActiveProfile.Reads(scope, key) || (Rule is { } r ? r.Get(key) : Soundscape.Get(key)) is not null;

    private string GroupOf(string key) => (Rule, key) switch
    {
        (null, Keys.Name) => "Identity",
        (null, Keys.FadeTime) => "Transitions",
        (null, Keys.SoundMixer) => "Sound mixer",
        (null, _) => "DSP",
        (NestedRule, Keys.Name or Keys.Volume) => "Audio",
        (_, Keys.Wave or Keys.Volume or Keys.Pitch) => "Audio",
        (_, Keys.Time) => "Timing",
        (_, Keys.SuppressOnRestore) => "Behaviour",
        _ => "Spatial",
    };

    private FieldViewModel Scalar(string key, string label, string tooltip, Func<string?, string> describe, IReadOnlyList<string>? suggestions = null)
    {
        Numbers.TryGetValue(key, out var number);
        Quick.TryGetValue(key, out var quick);
        // A position list already shows its choices as a drop-down; keep the chips for quick one-click use.
        if (key == Keys.Position && Rule is RandomRule)
        {
            quick = quick?.Concat(new[] { "random" }).ToArray();
        }

        var rule = Rule;
        var soundscape = Soundscape;
        Func<string?> read = rule is not null ? () => rule.Get(key) : () => soundscape.Get(key);
        Action<string?> write = rule is not null
            ? v => _main.Edit($"Change {key}", () => rule.Set(key, v), $"{key}@{rule.Node.GetHashCode()}")
            : v => _main.Edit($"Change {key}", () => soundscape.Set(key, v), $"{key}@{soundscape.Node.GetHashCode()}");
        return new FieldViewModel(key, label, tooltip, read, write, describe, suggestions, number: number, quickValues: quick);
    }

    private void Add(FieldViewModel field)
    {
        field.Group = GroupOf(field.Key);
        if (Rule is { } rule)
        {
            field.CopyRequested = f => _main.CopyProperties(rule, new[] { f.Key }, f.Label);
        }

        Fields.Add(field);
        var group = Groups.FirstOrDefault(g => g.Title == field.Group);
        if (group is null)
        {
            group = new FieldGroup(field.Group, Array.Empty<FieldViewModel>(),
                Rule is { } r ? g => _main.CopyProperties(r, g.Fields.Select(f => f.Key), g.Title.ToLowerInvariant() + " settings") : null);
            Groups.Add(group);
        }

        group.Fields.Add(field);
    }

    public bool IsRule => Rule is not null;

    /// <summary>Copies every property of the rule that another rule could take (not the wave or the nested name).</summary>
    [RelayCommand]
    private void CopyAllProperties()
    {
        if (Rule is { } rule)
        {
            _main.CopyProperties(rule, null, "nothing");
        }
    }

    /// <summary>Shows this rule in the text editor next to the visual one, for keys the panel has no control for.</summary>
    [RelayCommand]
    private void EditAsText() => _main.ShowInText(Rule?.Node ?? Soundscape.Node);

    [RelayCommand]
    private Task OpenInAudioEditor(string? wave) => _main.OpenInAudioEditorAsync(wave);

    [RelayCommand]
    private void MoveWaveUp(WaveItemViewModel? wave) => MoveWave(wave, -1);

    [RelayCommand]
    private void MoveWaveDown(WaveItemViewModel? wave) => MoveWave(wave, 1);

    private void MoveWave(WaveItemViewModel? wave, int delta)
    {
        if (wave is null || Rule is not RandomRule { RndWave: { } block } random)
        {
            return;
        }

        var entries = random.WaveEntries;
        int i = entries.ToList().IndexOf(wave.Node);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= entries.Count)
        {
            return;
        }

        // Move next to the neighbour entry, so comments and other lines inside rndwave keep their places.
        _main.Edit("Move wave", () => block.MoveChild(wave.Node, block.IndexOf(entries[j])));
    }

    /// <summary>Copies the paths of the rndwave entries, to paste them into another random rule.</summary>
    [RelayCommand]
    private void CopyWaves()
    {
        _main.CopiedWaves = Waves.Where(w => w.IsEditable && w.Text.Length > 0).Select(w => w.Text).ToList();
        _main.StatusText = $"Copied {_main.CopiedWaves.Count} wave path(s).";
    }

    [RelayCommand]
    private void PasteWaves()
    {
        if (Rule is RandomRule random && _main.CopiedWaves is { Count: > 0 } waves)
        {
            _main.Edit("Paste waves", () =>
            {
                foreach (string w in waves)
                {
                    random.AddWave(w);
                }
            });
            _main.StatusText = $"Added {waves.Count} wave(s) to rndwave.";
        }
    }

    private void LoadWaves(RandomRule random)
    {
        Waves.Clear();
        int i = 1;
        foreach (var node in random.WaveEntries)
        {
            Waves.Add(new WaveItemViewModel(node, i++, (n, v) => _main.Edit("Change wave", () => n.Value = v, $"rndwave@{n.GetHashCode()}")));
        }

        OnPropertyChanged(nameof(WavesTitle));
    }

    private void LoadUnknown(IEnumerable<KvNode> nodes)
    {
        Unknown.Clear();
        foreach (var n in nodes)
        {
            Unknown.Add(n.IsBlock ? $"\"{n.Key}\" {{ … }}  (kept as is)" : $"\"{n.Key}\" \"{n.Value}\"  (kept as is)");
        }

        OnPropertyChanged(nameof(HasUnknown));
        OnPropertyChanged(nameof(HasUnknownSoundscapeEntries));
    }

    /// <summary>Re-reads every value after an edit made in place.</summary>
    public void Refresh()
    {
        foreach (var f in Fields)
        {
            f.Refresh();
        }

        if (Rule is RandomRule random)
        {
            var nodes = random.WaveEntries;
            if (nodes.Count != Waves.Count || nodes.Where((n, i) => !ReferenceEquals(n, Waves[i].Node)).Any())
            {
                LoadWaves(random);
            }
            else
            {
                foreach (var w in Waves)
                {
                    w.Refresh();
                }
            }
        }

        LoadUnknown(Rule?.UnknownEntries ?? Soundscape.UnknownEntries);
        LoadUsedBy();
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>Shows where each wave resolves in the active game.</summary>
    public void ApplyReferences(Func<string, WaveReference?> check)
    {
        if (WaveField is { } field)
        {
            var r = string.IsNullOrEmpty(field.Text) ? null : check(field.Text);
            (field.StatusText, field.StatusBrush) = r is null ? (null, null) : Describe.Reference(r);
        }

        foreach (var w in Waves)
        {
            var r = w.IsEditable ? check(w.Text) : null;
            (string text, IBrush? brush) = r is null ? (string.Empty, null) : Describe.Reference(r);
            w.StatusText = text;
            w.StatusBrush = brush;
        }
    }

    [RelayCommand]
    private void OpenNested()
    {
        if (Rule is NestedRule nested)
        {
            _main.GoToSoundscape(nested.Name);
        }
    }

    [RelayCommand]
    private void AddWave() => _main.AddWaveToSelectedRandom(string.Empty);

    [RelayCommand]
    private void RemoveWave(WaveItemViewModel? wave)
    {
        if (wave is not null && Rule is RandomRule random)
        {
            _main.Edit("Remove wave", () => random.RemoveWave(wave.Node));
        }
    }

    [RelayCommand]
    private void PlayWave(string? wave)
    {
        if (!string.IsNullOrWhiteSpace(wave))
        {
            _main.Assets.PlayWave(wave);
        }
    }

    [RelayCommand]
    private void LocateWave(string? wave)
    {
        if (!string.IsNullOrWhiteSpace(wave))
        {
            _main.Assets.Locate(wave);
        }
    }

    [RelayCommand]
    private void UseSelectedAsset()
    {
        if (_main.Assets.SelectedItem is { IsFolder: false } item && WaveField is { } field)
        {
            field.Assign(item.SoundPath);
        }
    }
}

/// <summary>Brushes shared by view models (kept in sync with the application resources).</summary>
public static class Palette
{
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E6A23C"));
    public static readonly IBrush Loop = new SolidColorBrush(Color.Parse("#4DB6C2"));
    public static readonly IBrush Random = new SolidColorBrush(Color.Parse("#E6A23C"));
    public static readonly IBrush Nested = new SolidColorBrush(Color.Parse("#9D84E3"));
    public static readonly IBrush Error = new SolidColorBrush(Color.Parse("#E5534B"));
    public static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#D6A42E"));
    public static readonly IBrush Info = new SolidColorBrush(Color.Parse("#5C9DDB"));
    public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#58AE5C"));
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8B939E"));
}
