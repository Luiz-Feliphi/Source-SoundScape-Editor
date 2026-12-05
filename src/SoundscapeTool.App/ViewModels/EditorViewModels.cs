using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.ViewModels;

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

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isSet;

    [ObservableProperty]
    private string _reading = string.Empty;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private IBrush? _statusBrush;

    public FieldViewModel(string key, string label, string tooltip, Func<string?> read, Action<string?> write, Func<string?, string> describe,
        IReadOnlyList<string>? suggestions = null, FieldKind kind = FieldKind.Text)
    {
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

    public bool ShowTextBox => IsText && !HasSuggestions;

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
    }

    [RelayCommand]
    private void Remove()
    {
        _write(null);
        Refresh();
    }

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

    public ObservableCollection<WaveItemViewModel> Waves { get; } = new();

    public bool HasWaves => Rule is RandomRule;

    public bool IsNested => Rule is NestedRule;

    public ObservableCollection<string> Unknown { get; } = new();

    public bool HasUnknown => Unknown.Count > 0;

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
        e.Add(e.Scalar(Keys.Dsp, "DSP", "Room effect preset applied while this soundscape is active (dsp_presets.txt). Not simulated in the preview.", Describe.Dsp, Describe.DspPresets));
        e.Add(e.Scalar(Keys.DspPlayer, "DSP (player)", "DSP preset for sounds made by the player.", Describe.Dsp, Describe.DspPresets));
        e.Add(e.Scalar(Keys.DspVolume, "DSP volume", "Sets the dsp_volume convar while active.", v => v is null ? "Not set: dsp_volume is reverted to its default." : $"dsp_volume {EngineNumbers.Format(EngineNumbers.Atof(v))}"));
        e.Add(e.Scalar(Keys.SoundMixer, "Sound mixer", "Name of a sound mixer from soundmixers.txt (sets snd_soundmixer). Not simulated.", v => v is null ? "Not set: snd_soundmixer is reverted." : "snd_soundmixer " + v));
        e.LoadUnknown(soundscape.UnknownEntries);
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
                AddPositionalFields(e, rule, allowRandom: false);
                break;
            case RandomRule random:
                e.KindLabel = "PLAYRANDOM";
                e.KindBrush = Palette.Random;
                e.Help = "Plays one wave picked at random from the list, again and again. The first shot comes after half a wait.";
                e.Add(e.Scalar(Keys.Time, "Time", "Seconds between shots, measured from the start of each shot. A range draws a new wait every time.", Describe.Time));
                e.Add(e.Scalar(Keys.Volume, "Volume", "Drawn for every shot. Without a volume the engine plays nothing.", v => Describe.Volume(v, "random")));
                e.Add(e.Scalar(Keys.Pitch, "Pitch", "Drawn for every shot. Without a pitch the engine refuses to play (pitch 0).", v => Describe.Pitch(v, 0)));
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
        e.Add(new FieldViewModel(Keys.SuppressOnRestore, "Suppress on restore", "Do not restart this sound when a saved game is loaded.",
            () => rule.Get(Keys.SuppressOnRestore), v => e._main.Edit("Change suppress_on_restore", () => rule.Set(Keys.SuppressOnRestore, v)),
            v => v is null ? "Restarted when a save is loaded." : EngineNumbers.Atoi(v) != 0 ? "Not restarted when a save is loaded." : "Restarted (value is 0).",
            kind: FieldKind.Flag));
    }

    private FieldViewModel Scalar(string key, string label, string tooltip, Func<string?, string> describe, IReadOnlyList<string>? suggestions = null)
    {
        var rule = Rule;
        var soundscape = Soundscape;
        Func<string?> read = rule is not null ? () => rule.Get(key) : () => soundscape.Get(key);
        Action<string?> write = rule is not null
            ? v => _main.Edit($"Change {key}", () => rule.Set(key, v), $"{key}@{rule.Node.GetHashCode()}")
            : v => _main.Edit($"Change {key}", () => soundscape.Set(key, v), $"{key}@{soundscape.Node.GetHashCode()}");
        return new FieldViewModel(key, label, tooltip, read, write, describe, suggestions);
    }

    private void Add(FieldViewModel field) => Fields.Add(field);

    private void LoadWaves(RandomRule random)
    {
        Waves.Clear();
        int i = 1;
        foreach (var node in random.WaveEntries)
        {
            Waves.Add(new WaveItemViewModel(node, i++, (n, v) => _main.Edit("Change wave", () => n.Value = v, $"rndwave@{n.GetHashCode()}")));
        }
    }

    private void LoadUnknown(IEnumerable<KvNode> nodes)
    {
        Unknown.Clear();
        foreach (var n in nodes)
        {
            Unknown.Add(n.IsBlock ? $"\"{n.Key}\" {{ … }}  (kept as is)" : $"\"{n.Key}\" \"{n.Value}\"  (kept as is)");
        }

        OnPropertyChanged(nameof(HasUnknown));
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
