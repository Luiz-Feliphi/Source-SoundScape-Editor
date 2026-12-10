using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.App.ViewModels;

/// <summary>An open file in the left panel, with its soundscapes as children.</summary>
public sealed partial class DocumentItem : ObservableObject
{
    public DocumentItem(ScriptDocument document)
    {
        Document = document;
        Rebuild(null);
    }

    public ScriptDocument Document { get; }

    public ObservableCollection<SoundscapeItem> Soundscapes { get; } = new();

    [ObservableProperty]
    private bool _isExpanded = true;

    public string Title => Document.FileName;

    /// <summary>What a screen reader announces for the tree item (the container's automation name comes from ToString).</summary>
    public override string ToString() => Title;

    /// <summary>Unsaved changes: the tree shows a dot after the file name, like VS Code's modified marker.</summary>
    public bool IsDirty => Document.IsDirty;

    public string Tooltip => Document.Path ?? Document.Origin ?? "Not saved yet";

    public bool IsReadOnly => Document.IsReadOnly;

    /// <summary>Recreates the soundscape items (after undo, redo or text editing) and applies the filter.</summary>
    public void Rebuild(string? filter)
    {
        Soundscapes.Clear();
        foreach (var s in Document.Script.Soundscapes)
        {
            if (string.IsNullOrWhiteSpace(filter) || s.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Soundscapes.Add(new SoundscapeItem(this, s));
            }
        }
    }

    public void RefreshTitle()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Tooltip));
        OnPropertyChanged(nameof(IsReadOnly));
        foreach (var s in Soundscapes)
        {
            s.Refresh();
        }
    }
}

public sealed partial class SoundscapeItem : ObservableObject
{
    public SoundscapeItem(DocumentItem owner, Soundscape soundscape)
    {
        Owner = owner;
        Soundscape = soundscape;
    }

    public DocumentItem Owner { get; }

    public Soundscape Soundscape { get; }

    public string Name => Soundscape.Name;

    public override string ToString() => $"{Name}, {Summary}";

    public string Summary => SummaryOf(Soundscape);

    /// <summary>"2 loop · 1 random" style summary of a soundscape's rules, shared with the Reference tab.</summary>
    public static string SummaryOf(Soundscape soundscape)
    {
        var rules = soundscape.Rules;
        int loops = rules.Count(r => r is LoopingRule);
        int randoms = rules.Count(r => r is RandomRule);
        int nested = rules.Count(r => r is NestedRule);
        var parts = new List<string>();
        if (loops > 0)
        {
            parts.Add($"{loops} loop");
        }

        if (randoms > 0)
        {
            parts.Add($"{randoms} random");
        }

        if (nested > 0)
        {
            parts.Add($"{nested} nested");
        }

        return parts.Count == 0 ? "empty" : string.Join(" · ", parts);
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>One rule row of the visual editor, with its preview-only controls (mute, solo, gain, variant).</summary>
public sealed partial class RuleViewModel : ObservableObject
{
    private readonly PreviewViewModel _preview;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isSoloed;

    [ObservableProperty]
    private double _gain = 1.0;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private double _level;

    /// <summary>False when the rule filter hides this row (the rule itself is untouched).</summary>
    [ObservableProperty]
    private bool _isShown = true;

    /// <summary>"2 errors · 1 warning" from the Problems panel, empty when the rule has none.</summary>
    [ObservableProperty]
    private string _problemText = string.Empty;

    [ObservableProperty]
    private IBrush? _problemBrush;

    /// <summary>The worst problem of this rule, or null.</summary>
    public SoundscapeTool.Core.Validation.Severity? WorstProblem { get; set; }

    /// <summary>A wave of this rule is missing in the active game.</summary>
    public bool HasMissingWave { get; set; }

    public bool HasProblem => ProblemText.Length > 0;

    partial void OnProblemTextChanged(string value) => OnPropertyChanged(nameof(HasProblem));

    /// <summary>How many waves the rule can play (1 for a loop with a wave, the rndwave count for a random rule).</summary>
    public string WaveCountText => Rule switch
    {
        RandomRule r => r.WaveEntries.Count == 1 ? "1 wave" : $"{r.WaveEntries.Count} waves",
        _ => string.Empty,
    };

    public RuleViewModel(SoundscapeRule rule, int index, PreviewViewModel preview)
    {
        Rule = rule;
        Index = index;
        _preview = preview;
        var controls = preview.CurrentControls;
        _isMuted = controls.Muted.Contains(rule.Node);
        _isSoloed = controls.Soloed.Contains(rule.Node);
        _gain = controls.LayerGain.TryGetValue(rule.Node, out double g) ? g : 1.0;
        if (rule is RandomRule random)
        {
            int? forced = controls.ForcedVariant.TryGetValue(rule.Node, out int f) ? f : null;
            Variants = new[] { "Random (engine)" }.Concat(random.WaveEntries.Select((w, i) => $"{i + 1}: {System.IO.Path.GetFileName(w.Value ?? w.Key)}")).ToList();
            _selectedVariant = forced is { } v ? v + 1 : 0;
        }
    }

    public SoundscapeRule Rule { get; }

    public int Index { get; }

    public string Title => TitleOf(Rule);

    public override string ToString() => $"{Kind}: {Title}";

    public string Kind => Rule switch
    {
        LoopingRule => "LOOP",
        RandomRule => "RANDOM",
        NestedRule => "NESTED",
        _ => "?",
    };

    public IBrush KindBrush => Rule switch
    {
        LoopingRule => Palette.Loop,
        RandomRule => Palette.Random,
        _ => Palette.Nested,
    };

    public string Summary => SummaryOf(Rule);

    public bool IsRandom => Rule is RandomRule;

    public IReadOnlyList<string> Variants { get; } = Array.Empty<string>();

    private int _selectedVariant;

    /// <summary>0 = engine random choice; n = always play wave n (preview only).</summary>
    public int SelectedVariant
    {
        get => _selectedVariant;
        set
        {
            if (SetProperty(ref _selectedVariant, value))
            {
                _preview.SetForcedVariant(Rule.Node, value <= 0 ? null : value - 1);
            }
        }
    }

    partial void OnIsMutedChanged(bool value) => _preview.SetMuted(Rule.Node, value);

    partial void OnIsSoloedChanged(bool value) => _preview.SetSolo(Rule.Node, value);

    partial void OnGainChanged(double value) => _preview.SetLayerGain(Rule.Node, value);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(WaveCountText));
    }

    public static string TitleOf(SoundscapeRule rule) => rule switch
    {
        LoopingRule l => string.IsNullOrEmpty(l.Wave) ? "(no wave)" : System.IO.Path.GetFileName(SoundChars.Skip(l.Wave)),
        RandomRule r => r.WaveEntries.Count == 0 ? "(no waves)" : r.WaveEntries.Count == 1
            ? System.IO.Path.GetFileName(SoundChars.Skip(r.WaveEntries[0].Value ?? string.Empty))
            : $"{r.WaveEntries.Count} waves",
        NestedRule n => string.IsNullOrEmpty(n.Name) ? "(no soundscape)" : n.Name!,
        _ => rule.Key,
    };

    public static string SummaryOf(SoundscapeRule rule)
    {
        var parts = new List<string>();
        switch (rule)
        {
            case LoopingRule l:
                parts.Add("vol " + (l.Volume ?? "0 (silent)"));
                if (l.Pitch is not null)
                {
                    parts.Add("pitch " + l.Pitch);
                }

                break;
            case RandomRule r:
                parts.Add("every " + (r.Time ?? "0") + " s");
                parts.Add("vol " + (r.Volume ?? "0 (silent)"));
                if (r.Pitch is not null)
                {
                    parts.Add("pitch " + r.Pitch);
                }

                break;
            case NestedRule n:
                if (n.Volume is not null)
                {
                    parts.Add("vol ×" + n.Volume);
                }

                if (n.PositionOverride is not null)
                {
                    parts.Add("override " + n.PositionOverride);
                }

                if (n.AmbientPositionOverride is not null)
                {
                    parts.Add("ambient override " + n.AmbientPositionOverride);
                }

                break;
        }

        if (rule.Position is { } p)
        {
            parts.Add("pos " + p);
        }
        else if (rule is SoundRule)
        {
            parts.Add("ambient");
        }

        if (rule is SoundRule { SoundLevel: { } sl })
        {
            parts.Add(sl.StartsWith("SNDLVL_", StringComparison.OrdinalIgnoreCase) ? sl : sl + " dB");
        }

        return string.Join("  ·  ", parts);
    }
}
