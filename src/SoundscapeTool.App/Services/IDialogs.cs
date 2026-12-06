namespace SoundscapeTool.App.Services;

/// <summary>What the view models need from the window (pickers, prompts, clipboard), so they stay testable.</summary>
/// <summary>One choice of <see cref="IDialogs.ChooseAsync"/>.</summary>
public sealed record DialogChoice(string Id, string Title, string Description);

public interface IDialogs
{
    /// <summary>Shows the choices as large buttons; returns the chosen <see cref="DialogChoice.Id"/>, or null when cancelled.</summary>
    Task<string?> ChooseAsync(string title, string message, IReadOnlyList<DialogChoice> choices);

    Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool allowMultiple = true, string? startingFolder = null);

    Task<string?> OpenFolderAsync(string title);

    Task<string?> SaveFileAsync(string title, string suggestedName);

    /// <summary>Returns true for <paramref name="yes"/>, false for <paramref name="no"/>, null when cancelled.</summary>
    Task<bool?> AskAsync(string title, string message, string yes, string no, bool allowCancel);

    Task<string?> PromptAsync(string title, string message, string initial);

    Task ShowMessageAsync(string title, string message);

    Task SetClipboardAsync(string text);

    /// <summary>Selects a range of the text editor and scrolls it into view.</summary>
    void RevealInText(int offset, int length);

    /// <summary>Brings the Asset Browser tab to the front.</summary>
    void ShowAssets();
}
