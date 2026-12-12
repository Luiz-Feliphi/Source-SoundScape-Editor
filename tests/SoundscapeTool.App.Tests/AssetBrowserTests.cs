using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.App.Tests;

/// <summary>The Assets tab: hiding Garry's Mod's addons, and hearing its sounds underwater.</summary>
public sealed class AssetBrowserTests
{
    /// <summary>A game with an addon that replaces ambient/wind.wav and adds ambient/addon.wav.</summary>
    private static GameInstallation NewGame(string folder, int appId, bool dsp = false)
    {
        string root = AudioEditor2Tests.TempFolder();
        string mod = Path.Combine(root, folder);
        foreach (string wave in new[] { "sound/ambient/wind.wav", "addons/pack/sound/ambient/wind.wav", "addons/pack/sound/ambient/addon.wav" })
        {
            string path = Path.Combine(mod, wave);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AudioEditor2Tests.WriteWave(path);
        }

        if (dsp)
        {
            Directory.CreateDirectory(Path.Combine(mod, "scripts"));
            File.WriteAllText(Path.Combine(mod, "scripts", "dsp_presets.txt"), "{ 0 LINEAR 0.2 0.7 0 0 80 0.5 { 0 } }");
        }

        File.WriteAllText(Path.Combine(mod, "gameinfo.txt"),
            $"\"GameInfo\" {{ \"game\" \"{folder}\" \"FileSystem\" {{ \"SteamAppId\" \"{appId}\" \"SearchPaths\" {{ \"game\" \"{folder}/addons/*\" \"game\" \"{folder}\" }} }} }}");
        return GameInstallation.FromPath(mod);
    }

    private static async Task<string[]> Names(MainViewModel vm)
    {
        Dispatcher.UIThread.RunJobs();
        await vm.Assets.RefreshTask;
        return vm.Assets.Items.Select(i => i.SoundPath + "|" + (i.Entry!.ContainerPath.Contains("addons") ? "addon" : "game")).ToArray();
    }

    [AvaloniaFact]
    public async Task Addon_sounds_can_be_hidden_in_Garrys_Mod_and_only_there()
    {
        using var vm = new MainViewModel(new FakeDialogs());
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.ShowAssets();
        var assets = vm.Assets;
        await vm.Game.SetActiveAsync(NewGame("garrysmod", 4000));
        assets.CurrentFolder = "sound/ambient/";
        Assert.Equal(new[] { "ambient/addon.wav|addon", "ambient/wind.wav|addon" }, await Names(vm));
        var box = window.FindControl<CheckBox>("HideAddonsBox")!;
        Assert.True(box.IsVisible);

        box.IsChecked = true;
        Assert.Equal(new[] { "ambient/wind.wav|game" }, await Names(vm)); // the game's own copy, not the addon's
        assets.IncludeShadowed = true;
        Assert.Equal(new[] { "ambient/wind.wav|game" }, await Names(vm));
        assets.SearchText = "addon";
        Assert.Empty(await Names(vm));
        assets.SearchText = string.Empty;
        assets.IncludeShadowed = false;

        // Team Fortress 2: no box, and the choice made in Garry's Mod hides nothing, even in a folder of that name.
        await vm.Game.SetActiveAsync(NewGame("tf", 440));
        Assert.Equal(new[] { "ambient/addon.wav|addon", "ambient/wind.wav|addon" }, await Names(vm));
        Assert.False(box.IsVisible);

        await vm.Game.SetActiveAsync(NewGame("garrysmod", 4000)); // and back
        Assert.Equal(new[] { "ambient/wind.wav|game" }, await Names(vm));
        Assert.True(box.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Underwater_in_the_assets_is_its_own_switch_and_needs_the_games_presets()
    {
        using var vm = new MainViewModel(new FakeDialogs());
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.ShowAssets();
        var button = window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("AssetUnderwater")!;

        await vm.Game.SetActiveAsync(NewGame("garrysmod", 4000));
        Dispatcher.UIThread.RunJobs();
        Assert.False(button.IsEnabled);

        await vm.Game.SetActiveAsync(NewGame("garrysmod", 4000, dsp: true));
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.IsEnabled);

        vm.Preview.Underwater = true; // the soundscape's box
        Assert.False(vm.Audio.FilesUnderwater);
        vm.Preview.Underwater = false;
        button.IsChecked = true;
        Assert.True(vm.Audio.FilesUnderwater);
        Assert.False(vm.Preview.Underwater);
        button.IsChecked = false;
        Assert.False(vm.Audio.FilesUnderwater);
        window.Close();
    }
}
