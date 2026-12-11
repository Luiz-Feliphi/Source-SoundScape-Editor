using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.Validation;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: rule filter and problem badges, copy/paste of rules and properties, comparison, presets, focus mode.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Filters the rule list: words like <c>loop random nested muted soloed missing problems errors has:key</c>, or any text of a wave or name.</summary>
    [ObservableProperty]
    private string _ruleFilter = string.Empty;

    /// <summary>Hides the side and bottom panels to leave the rules alone on screen.</summary>
    [ObservableProperty]
    private bool _focusMode;

    private (bool Left, bool Right, bool Bottom) _beforeFocus;

    /// <summary>A detached copy of the last copied rule; also the "first" rule of Compare.</summary>
    private KvNode? _copiedRule;

    private IReadOnlyList<RuleProperty>? _copiedProperties;

    private string _copiedPropertiesFrom = string.Empty;

    public ObservableCollection<RulePreset> Presets { get; } = new();

    public static string UserPresetsPath => Path.Combine(AppPaths.ConfigDirectory, "rule-presets.txt");

    public bool HasCopiedProperties => _copiedProperties is { Count: > 0 };

    public string PastePropertiesText => HasCopiedProperties
        ? $"Paste {string.Join(", ", _copiedProperties!.Select(p => p.Key))} (from {_copiedPropertiesFrom}) into the selected rule"
        : "Nothing copied yet: use Copy on a group, on a field (right-click) or Copy all";

    public string RuleFilterStatus => string.IsNullOrWhiteSpace(RuleFilter) ? string.Empty : $"{Rules.Count(r => r.IsShown)} of {Rules.Count} rules";

    partial void OnRuleFilterChanged(string value) => ApplyRuleAnnotations();

    partial void OnFocusModeChanged(bool value)
    {
        if (value)
        {
            _beforeFocus = (ShowLeft, ShowRight, ShowBottom);
            ShowLeft = ShowRight = ShowBottom = false;
            StatusText = "Focus mode: F11 brings the panels back.";
        }
        else
        {
            (ShowLeft, ShowRight, ShowBottom) = _beforeFocus;
        }
    }

    [RelayCommand]
    private void ToggleFocusMode() => FocusMode = !FocusMode;

    // ---------------------------------------------------------------- problems on rules, filter

    /// <summary>Puts the Problems panel's findings on the rule rows and applies the rule filter.</summary>
    private void ApplyRuleAnnotations()
    {
        foreach (var r in Rules)
        {
            var mine = _allDiagnostics.Where(d => d.Node is { } n && IsWithin(n, r.Rule.Node)).ToList();
            int errors = mine.Count(d => d.Severity == Severity.Error);
            int warnings = mine.Count(d => d.Severity == Severity.Warning);
            r.WorstProblem = errors > 0 ? Severity.Error : warnings > 0 ? Severity.Warning : null;
            r.HasMissingWave = mine.Any(d => d.Code == "REF" && d.Severity == Severity.Error);
            r.ProblemBrush = errors > 0 ? Palette.Error : Palette.Warning;
            r.ProblemText = string.Join(" · ", new[]
            {
                errors == 0 ? null : errors == 1 ? "1 error" : $"{errors} errors",
                warnings == 0 ? null : warnings == 1 ? "1 warning" : $"{warnings} warnings",
            }.Where(t => t is not null));
            r.IsShown = RuleMatches(r, RuleFilter);
        }

        OnPropertyChanged(nameof(RuleFilterStatus));
    }

    /// <summary>Every word of the filter must match (case ignored).</summary>
    public static bool RuleMatches(RuleViewModel r, string? filter)
    {
        foreach (string word in (filter ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bool ok = word.ToLowerInvariant() switch
            {
                "loop" or "playlooping" => r.Rule is LoopingRule,
                "random" or "playrandom" => r.Rule is RandomRule,
                "nested" or "playsoundscape" => r.Rule is NestedRule,
                "muted" => r.IsMuted,
                "soloed" => r.IsSoloed,
                "missing" => r.HasMissingWave,
                "problems" or "warnings" => r.WorstProblem is not null,
                "errors" => r.WorstProblem == Severity.Error,
                var w when w.StartsWith("has:", StringComparison.Ordinal) => r.Rule.Node.Find(w[4..]) is not null,
                var w => Text(r).Contains(w, StringComparison.OrdinalIgnoreCase),
            };
            if (!ok)
            {
                return false;
            }
        }

        return true;

        static string Text(RuleViewModel r) => r.Rule switch
        {
            LoopingRule l => $"{l.Wave} {r.Summary}",
            RandomRule x => $"{string.Join(" ", x.Waves)} {r.Summary}",
            NestedRule n => $"{n.Name} {r.Summary}",
            _ => r.Summary,
        };
    }

    // ---------------------------------------------------------------- copy / paste / compare rules

    [RelayCommand(CanExecute = nameof(HasRule))]
    private async Task CopyRule()
    {
        if (SelectedRule is not { } r)
        {
            return;
        }

        _copiedRule = r.Rule.Node.Clone();
        var doc = KvDocument.Empty();
        doc.Root.AddChild(r.Rule.Node.Clone());
        await Dialogs.SetClipboardAsync(KvFormatter.Format(doc));
        PasteRuleCommand.NotifyCanExecuteChanged();
        CompareWithCopiedCommand.NotifyCanExecuteChanged();
        StatusText = $"Copied the {r.Rule.Key} rule \"{r.Title}\" (also as text, for the text editor).";
    }

    private bool CanPasteRule() => _copiedRule is not null && SelectedSoundscape is not null;

    /// <summary>Inserts the copied rule after the selected one: every key, unknown entries and comments included.</summary>
    [RelayCommand(CanExecute = nameof(CanPasteRule))]
    private void PasteRule()
    {
        if (SelectedSoundscape is not { } s || _copiedRule is not { } block)
        {
            return;
        }

        int after = SelectedRule?.Index ?? Rules.Count - 1;
        Edit("Paste rule", () => s.Soundscape.InsertRule(block, after));
        RebuildRules(Math.Min(after + 1, Rules.Count - 1));
    }

    /// <summary>The rules selected in the list, in the order they were picked (Ctrl+click adds one).</summary>
    public ObservableCollection<object> SelectedRules { get; } = new();

    private bool CanCompareSelected() => SelectedRules.Count == 2;

    /// <summary>Compares the two rules selected together, the first picked with the second.</summary>
    [RelayCommand(CanExecute = nameof(CanCompareSelected))]
    private Task CompareSelected() =>
        SelectedRules is [RuleViewModel first, RuleViewModel second]
            ? Compare(first.Rule, second, "First: the rule picked first. Second: the rule picked second.")
            : Task.CompletedTask;

    private bool CanCompare() => _copiedRule is not null && SelectedRule is not null;

    /// <summary>Compares the copied rule (it may come from another soundscape) with the selected one.</summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private Task CompareWithCopied() =>
        SelectedRule is { } target && _copiedRule is not null && SoundscapeRule.TryCreate(_copiedRule) is { } source
            ? Compare(source, target, "First: the copied rule. Second: the selected rule.")
            : Task.CompletedTask;

    /// <summary>Lists what differs between two rules and offers to copy the compatible values into the second.</summary>
    private async Task Compare(SoundscapeRule source, RuleViewModel target, string which)
    {
        var lines = RuleTools.Compare(source, target.Rule);
        if (lines.Count == 0)
        {
            await Dialogs.ShowMessageAsync("Compare rules", "The two rules are the same.");
            return;
        }

        var properties = RuleTools.Copy(source).Where(p => target.Rule.Get(p.Key) != p.Value).ToList();
        string message = which + "\n\n" + string.Join("\n", lines);
        if (properties.Count == 0)
        {
            await Dialogs.ShowMessageAsync("Compare rules", message);
            return;
        }

        if (await Dialogs.AskAsync("Compare rules", message + "\n\nCopy the first rule's values into the second (only the keys it reads)?", "Copy values", "Close", false) == true)
        {
            PasteInto(target.Rule, properties, "Copy values from compared rule");
        }
    }

    // ---------------------------------------------------------------- copy / paste properties

    /// <summary>Remembers some properties of a rule (a field, a group, or all of them) for Paste properties.</summary>
    public void CopyProperties(SoundscapeRule rule, IEnumerable<string>? keys, string what)
    {
        var copied = RuleTools.Copy(rule, keys);
        if (copied.Count == 0)
        {
            StatusText = $"Nothing to copy: {what} is not set on this rule.";
            return;
        }

        _copiedProperties = copied;
        _copiedPropertiesFrom = $"{rule.Key} \"{RuleViewModel.TitleOf(rule)}\"";
        OnPropertyChanged(nameof(HasCopiedProperties));
        OnPropertyChanged(nameof(PastePropertiesText));
        PastePropertiesCommand.NotifyCanExecuteChanged();
        StatusText = "Copied " + string.Join(", ", copied.Select(p => $"{p.Key} \"{p.Value}\""));
    }

    private bool CanPasteProperties() => HasCopiedProperties && SelectedRule is not null;

    [RelayCommand(CanExecute = nameof(CanPasteProperties))]
    private void PasteProperties()
    {
        if (SelectedRule is { } r && _copiedProperties is { } copied)
        {
            PasteInto(r.Rule, copied, "Paste properties");
        }
    }

    private void PasteInto(SoundscapeRule target, IReadOnlyList<RuleProperty> properties, string label)
    {
        PasteResult? result = null;
        Edit(label, () => result = RuleTools.Paste(target, properties));
        RefreshRuleControls();
        if (result is null)
        {
            return;
        }

        StatusText = (result.Applied.Count == 0 ? "Nothing pasted." : "Pasted " + string.Join(", ", result.Applied) + ".")
            + (result.Refused.Count == 0 ? string.Empty : $" Not pasted (a {target.Key} rule does not read them): {string.Join(", ", result.Refused)}.");
    }

    // ---------------------------------------------------------------- presets

    public void LoadPresets()
    {
        Presets.Clear();
        foreach (var p in RulePresets.Builtin.Concat(RulePresets.LoadUser(UserPresetsPath)))
        {
            Presets.Add(p);
        }
    }

    /// <summary>Adds a new rule from a preset after the selected one; existing rules are never changed.</summary>
    [RelayCommand]
    private void ApplyPreset(RulePreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        if (SelectedSoundscape is not { } s)
        {
            StatusText = "Select a soundscape first.";
            return;
        }

        int after = SelectedRule?.Index ?? Rules.Count - 1;
        Edit("Add " + preset.Name, () => s.Soundscape.InsertRule(preset.Rule, after));
        RebuildRules(Math.Min(after + 1, Rules.Count - 1));
        StatusText = $"Added \"{preset.Name}\": choose its wave{(preset.Kind == Keys.PlayRandom ? "s" : string.Empty)} next.";
    }

    [RelayCommand(CanExecute = nameof(HasRule))]
    private async Task SaveRuleAsPreset()
    {
        if (SelectedRule is not { } r)
        {
            return;
        }

        string? name = await Dialogs.PromptAsync("Save as preset", "Preset name (a user preset with this name is replaced):", r.Title);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            RulePresets.SaveUser(UserPresetsPath, name.Trim(), $"Saved from {r.Rule.Key} \"{r.Title}\"", r.Rule);
            LoadPresets();
            StatusText = $"Saved the preset \"{name.Trim()}\" ({UserPresetsPath}).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = "Could not save the preset: " + ex.Message;
        }
    }

    /// <summary>Wave paths copied from a rndwave list (Copy waves), for Paste waves.</summary>
    public IReadOnlyList<string>? CopiedWaves { get; set; }

    /// <summary>Opens the side-by-side view with this rule (or soundscape) selected in the text.</summary>
    public void ShowInText(KvNode node)
    {
        if (SelectedSoundscape?.Owner is not { } item)
        {
            return;
        }

        if (View == EditorView.Visual)
        {
            View = EditorView.Split;
        }

        RevealNode(item.Document, node);
    }

    // ---------------------------------------------------------------- audio editor

    /// <summary>Opens a wave of the active game in the Audio editor tab.</summary>
    public async Task OpenInAudioEditorAsync(string? wave)
    {
        if (string.IsNullOrWhiteSpace(wave))
        {
            return;
        }

        if (Game.Active is null)
        {
            StatusText = "Choose a game in the Assets tab first: the wave is read from its files.";
            return;
        }

        ShowLeft = true;
        LeftTab = 2;
        await AudioEditor.OpenGameSoundAsync(SoundChars.Skip(wave).Replace('\\', '/'));
    }
}
