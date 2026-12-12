using Avalonia.Media;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;
using SoundscapeTool.Preview;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: reacting to the active game changing, and the hooks the preview uses (rule activity, timeline, drag-drop).</summary>
public sealed partial class MainViewModel
{
    // ---------------------------------------------------------------- game

    private void OnGameChanged()
    {
        if (Game.Active?.Id != _lastGameId)
        {
            _lastGameId = Game.Active?.Id;
            Audio.Clips.Clear();
            Audio.SetDspPresets(Game.ReadDspPresets());
            Audio.UnderwaterSound = Game.ReadGameSound("Player.AmbientUnderWater");
            Audio.SetSoundMixers(Game.ReadScript("scripts/soundmixers.txt"),
                PreviewEngine.PlayerClassForGame(Game.Active is { } g ? Path.GetFileName(g.ModDirectory) : null));
        }

        _checker = Game.CreateChecker();
        Assets.OnGameChanged();
        AudioEditor.OnGameChanged();
        OnPropertyChanged(nameof(GameStatus));
        Preview.OnProfileChanged();
        RefreshRuleControls();
        ApplyReferences();
        ScheduleValidate();
        LoadGameScriptsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The engine profile changed: the editor shows the keys it reads and the checks follow it.</summary>
    public void OnProfileChanged()
    {
        RefreshRuleControls();
        ScheduleValidate();
    }

    // ---------------------------------------------------------------- preview hooks

    public void RefreshRuleControls() => RebuildRules(SelectedRule?.Index);

    public void UpdateRuleActivity(PreviewSnapshot snap)
    {
        foreach (var r in Rules)
        {
            double level = 0;
            bool active = false;
            foreach (var s in snap.Sounds)
            {
                if (s.Origin.Involves(r.Rule.Node))
                {
                    active = true;
                    level = Math.Max(level, s.Audible ? s.EngineVolume : 0);
                }
            }

            r.IsActive = active;
            r.Level = level;
        }
    }

    public IReadOnlyList<(KvNode Lane, string Label, IBrush Brush)> TimelineLanes()
    {
        var soundscape = Library.Find(Preview.PlayingName) ?? SelectedSoundscape?.Soundscape;
        if (soundscape is null)
        {
            return Array.Empty<(KvNode, string, IBrush)>();
        }

        return soundscape.Rules.Select(r => (r.Node, $"{r.Key} · {RuleViewModel.TitleOf(r)}", r switch
        {
            LoopingRule => Palette.Loop,
            RandomRule => Palette.Random,
            _ => Palette.Nested,
        })).ToList();
    }

    public void UseWave(string soundPath)
    {
        switch (Editor?.Rule)
        {
            case LoopingRule when Editor.WaveField is { } field:
                field.Assign(soundPath);
                StatusText = "Wave set to " + soundPath;
                break;
            case RandomRule:
                AddWaveToSelectedRandom(soundPath);
                StatusText = "Added " + soundPath;
                break;
            default:
                StatusText = "Select a playlooping or playrandom rule to use this sound.";
                break;
        }
    }

    /// <summary>
    /// A sound dropped on the rule list: asks what it should become (a new loop, a new random rule, another wave of the
    /// random rule it was dropped on, or the wave of the loop it was dropped on) and does it as one undo step.
    /// </summary>
    public async Task DropWaveOnRulesAsync(string wave, RuleViewModel? target)
    {
        if (SelectedSoundscape is not { } s)
        {
            StatusText = "Select a soundscape first, then drop the sound on its rules.";
            return;
        }

        var choices = new List<DialogChoice>();
        if (target?.Rule is RandomRule)
        {
            choices.Add(new DialogChoice("add", $"Add to \"{target.Title}\"", "Another possible sound of this playrandom rule (rndwave)."));
        }

        if (target?.Rule is LoopingRule)
        {
            choices.Add(new DialogChoice("replace", $"Replace the wave of \"{target.Title}\"", "Keeps this playlooping rule's volume, pitch and position."));
        }

        choices.Add(new DialogChoice("loop", "New loop (playlooping)", "Plays this sound continuously."));
        choices.Add(new DialogChoice("random", "New random rule (playrandom)", "Plays this sound now and then, at random intervals."));

        string? choice = await Dialogs.ChooseAsync("Use this sound", wave, choices);
        if (choice is null)
        {
            return;
        }

        int after = target?.Index ?? SelectedRule?.Index ?? Rules.Count - 1;
        switch (choice)
        {
            case "add" when target?.Rule is RandomRule random:
                Edit("Add wave", () => random.AddWave(wave));
                RebuildRules(target.Index);
                break;
            case "replace" when target?.Rule is LoopingRule loop:
                Edit("Change wave", () => loop.Wave = wave);
                RebuildRules(target.Index);
                break;
            case "loop":
                Edit("Add playlooping", () => ((LoopingRule)s.Soundscape.AddRule(RuleKind.Looping, after)).Wave = wave);
                RebuildRules(Math.Min(after + 1, Rules.Count - 1));
                break;
            case "random":
                Edit("Add playrandom", () => ((RandomRule)s.Soundscape.AddRule(RuleKind.Random, after)).AddWave(wave));
                RebuildRules(Math.Min(after + 1, Rules.Count - 1));
                break;
        }
    }

    /// <summary>
    /// Adds a sound saved by the audio editor to the selected soundscape, after the selected rule, as one undo step: a
    /// playlooping rule for a loop, a playrandom rule otherwise. Returns the soundscape's name, or null when none is selected.
    /// </summary>
    public string? AddSoundToSoundscape(string wave, bool loop)
    {
        if (SelectedSoundscape is not { } s)
        {
            return null;
        }

        int after = SelectedRule?.Index ?? Rules.Count - 1;
        if (loop)
        {
            Edit("Add playlooping", () => ((LoopingRule)s.Soundscape.AddRule(RuleKind.Looping, after)).Wave = wave);
        }
        else
        {
            Edit("Add playrandom", () => ((RandomRule)s.Soundscape.AddRule(RuleKind.Random, after)).AddWave(wave));
        }

        RebuildRules(Math.Min(after + 1, Rules.Count - 1));
        return s.Name;
    }

    public void AddWaveToSelectedRandom(string soundPath)
    {
        if (Editor?.Rule is RandomRule random)
        {
            Edit("Add wave", () => random.AddWave(soundPath));
        }
    }

    /// <summary>Selects a nesting rule in the soundscape that contains it, in whichever open file that is.</summary>
    public bool GoToRule(Soundscape owner, SoundscapeRule rule)
    {
        var document = Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, owner.Script));
        if (document is null)
        {
            StatusText = $"The file of \"{owner.Name}\" is no longer open.";
            return false;
        }

        if (!string.IsNullOrEmpty(Filter))
        {
            Filter = string.Empty;
        }

        var item = document.Soundscapes.FirstOrDefault(s => ReferenceEquals(s.Soundscape.Node, owner.Node));
        if (item is null)
        {
            return false;
        }

        SelectedTreeItem = item;
        SelectedRule = Rules.FirstOrDefault(r => ReferenceEquals(r.Rule.Node, rule.Node)) ?? SelectedRule;
        return true;
    }

    /// <summary>The rules, in every open file, that nest the soundscape <paramref name="name"/>.</summary>
    public IReadOnlyList<UsedByItem> FindUsers(string name) => Library.FindNesters(name)
        .Select(n =>
        {
            var file = Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, n.Owner.Script))?.Document.FileName ?? "?";
            int index = n.Owner.Rules.ToList().IndexOf(n.Rule) + 1;
            string volume = n.Rule.Get(Keys.Volume) is { } v ? $" · volume {v}" : string.Empty;
            return new UsedByItem(this, n.Owner, n.Rule, n.Owner.Name, $"{file} · rule {index}{volume}");
        })
        .ToList();

    /// <summary>Selects the soundscape the engine would find for a name (first loaded file wins).</summary>
    public bool GoToSoundscape(string? name)
    {
        var target = Library.Find(name);
        var item = target is null ? null : Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, target.Script));
        if (target is null || item is null)
        {
            StatusText = $"No open file defines \"{name}\".";
            return false;
        }

        if (!string.IsNullOrEmpty(Filter))
        {
            Filter = string.Empty;
        }

        SelectedTreeItem = item.Soundscapes.FirstOrDefault(s => ReferenceEquals(s.Soundscape.Node, target.Node));
        return true;
    }

    public void ShowAssets()
    {
        ShowLeft = true;
        LeftTab = 1;
        Dialogs.ShowAssets();
    }
}
