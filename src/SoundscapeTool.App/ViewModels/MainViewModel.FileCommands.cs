using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: new/open/save/close commands, loading a game's scripts, and rebuilding its manifest.</summary>
public sealed partial class MainViewModel
{
    // ---------------------------------------------------------------- file commands

    [RelayCommand]
    private void NewFile()
    {
        var item = AddDocument(ScriptDocument.New());
        SelectFirstSoundscape(item);
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        foreach (var path in await Dialogs.OpenFilesAsync("Open soundscape files"))
        {
            OpenPath(path);
        }
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        string? folder = await Dialogs.OpenFolderAsync("Open every soundscape file of a folder");
        if (folder is null)
        {
            return;
        }

        var files = Directory.EnumerateFiles(folder, "*.txt").Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f))).OrderBy(f => f).ToList();
        foreach (var f in files)
        {
            OpenPath(f, select: false);
        }

        StatusText = $"Opened {files.Count} soundscape file(s) from {folder}";
        if (Documents.LastOrDefault() is { } last)
        {
            SelectFirstSoundscape(last);
        }
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (path is not null)
        {
            OpenPath(path);
        }
    }

    /// <summary>Opens the scripts the game loads (manifest order), so nested soundscapes resolve like in game.</summary>
    [RelayCommand(CanExecute = nameof(HasActiveGame))]
    private async Task LoadGameScripts()
    {
        if (Game.Active is not { } game)
        {
            return;
        }

        string? map = await Dialogs.PromptAsync("Load game soundscapes",
            "Map name (optional): also loads scripts/soundscapes_<map>.txt like the engine does.", string.Empty);
        if (map is null)
        {
            return;
        }

        try
        {
            var scripts = await Task.Run(() => Game.LoadGameScripts(game, map.Trim()));
            int added = 0;
            foreach (var s in scripts)
            {
                bool open = Documents.Any(d => d.Document.Path is { } p && s.DiskPath is not null && string.Equals(Path.GetFullPath(p), Path.GetFullPath(s.DiskPath), StringComparison.OrdinalIgnoreCase));
                if (!open)
                {
                    AddDocument(ScriptDocument.FromText(s.Text, s.DiskPath, s.Location));
                    added++;
                }
            }

            StatusText = $"{game.Name}: {scripts.Count} script(s) in the manifest, {added} opened.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dialogs.ShowMessageAsync("Load game soundscapes", ex.Message);
        }
    }

    /// <summary>
    /// Adds every soundscape script of a <c>scripts</c> folder to its <c>soundscapes_manifest.txt</c> (creating it when
    /// needed), so the engine loads them. Existing entries, their order and comments are kept; nothing is removed.
    /// </summary>
    [RelayCommand]
    private async Task RebuildManifest()
    {
        string? folder = ActiveDocument?.Document.Path is { } p ? Path.GetDirectoryName(p) : null;
        if (folder is null || !Path.GetFileName(folder).Equals("scripts", StringComparison.OrdinalIgnoreCase))
        {
            folder = await Dialogs.OpenFolderAsync("Choose the scripts folder of your game or mod");
            if (folder is null)
            {
                return;
            }
        }

        string manifestPath = Path.Combine(folder, SoundscapeManifest.FileName);
        try
        {
            var manifest = File.Exists(manifestPath) ? SoundscapeManifest.Parse(await File.ReadAllTextAsync(manifestPath)) : SoundscapeManifest.New();
            var scripts = Directory.EnumerateFiles(folder, "*.txt")
                .Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(SoundscapeManifest.GamePathFor)
                .ToList();
            var added = manifest.AddMissing(scripts);
            var notHere = manifest.Missing(gp => File.Exists(Path.Combine(folder, Path.GetFileName(gp))));
            string missingNote = notHere.Count == 0
                ? string.Empty
                : "\n\nListed but not in this folder (they may come from a VPK or another search path, so they were kept):\n  " +
                  string.Join("\n  ", notHere);

            if (added.Count == 0)
            {
                await Dialogs.ShowMessageAsync("Rebuild manifest", $"{manifestPath} already lists every soundscape script of the folder." + missingNote);
                return;
            }

            string verb = File.Exists(manifestPath) ? "Add" : "Create the manifest with";
            bool? ok = await Dialogs.AskAsync("Rebuild manifest",
                $"{verb} {added.Count} script(s) in {manifestPath}?\n\n  " + string.Join("\n  ", added) + missingNote, "Save", "Cancel", false);
            if (ok != true)
            {
                return;
            }

            string temp = manifestPath + ".tmp";
            await File.WriteAllTextAsync(temp, manifest.ToText(), new System.Text.UTF8Encoding(false));
            File.Move(temp, manifestPath, overwrite: true);
            StatusText = $"Manifest saved: {added.Count} script(s) added.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Rebuild manifest", ex.Message);
        }
    }

    private bool HasActiveGame() => Game.Active is not null;

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task Save() => await SaveDocument(ActiveDocument, saveAs: false);

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task SaveAs() => await SaveDocument(ActiveDocument, saveAs: true);

    [RelayCommand]
    private async Task SaveAll()
    {
        foreach (var d in Documents.Where(d => d.Document.IsDirty).ToList())
        {
            if (!await SaveDocument(d, saveAs: false))
            {
                return;
            }
        }
    }

    private bool HasDocument() => ActiveDocument is not null;

    private async Task<bool> SaveDocument(DocumentItem? item, bool saveAs)
    {
        if (item is null)
        {
            return false;
        }

        FlushText();
        var doc = item.Document;
        string? path = doc.Path;
        if (saveAs || path is null || doc.IsReadOnly)
        {
            path = await Dialogs.SaveFileAsync("Save soundscape file", doc.FileName);
            if (path is null)
            {
                return false;
            }
        }

        try
        {
            doc.Save(path);
            AddRecent(path);
            item.RefreshTitle();
            OnPropertyChanged(nameof(WindowTitle));
            StatusText = "Saved " + path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Save", $"Could not save {path}:\n{ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private async Task CloseFile(DocumentItem? item)
    {
        item ??= ActiveDocument;
        if (item is null || !await ConfirmDiscard(item))
        {
            return;
        }

        Documents.Remove(item);
        Library.Remove(item.Document.Script);
        if (ReferenceEquals(item, ActiveDocument))
        {
            ActiveDocument = null;
            SelectedSoundscape = null;
            if (Documents.FirstOrDefault() is { } next)
            {
                SelectFirstSoundscape(next);
            }
            else
            {
                TextReplaced?.Invoke(string.Empty);
                OnPropertyChanged(nameof(WindowTitle));
            }
        }

        ScheduleValidate();
    }

    private async Task<bool> ConfirmDiscard(DocumentItem item)
    {
        FlushText();
        if (!item.Document.IsDirty)
        {
            return true;
        }

        var answer = await Dialogs.AskAsync("Unsaved changes", $"Save changes to {item.Document.FileName}?", "Save", "Don't save", allowCancel: true);
        return answer switch
        {
            true => await SaveDocument(item, saveAs: false),
            false => true,
            null => false,
        };
    }

    /// <summary>Asks about every unsaved file; false cancels closing the window.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        foreach (var d in Documents.ToList())
        {
            if (!await ConfirmDiscard(d))
            {
                return false;
            }
        }

        return true;
    }
}
