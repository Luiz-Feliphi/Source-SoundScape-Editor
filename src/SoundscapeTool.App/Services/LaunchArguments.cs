namespace SoundscapeTool.App.Services;

public enum LaunchKind
{
    /// <summary>A SoundScapeProgress session (.ssp): replaces the session.</summary>
    Progress,

    /// <summary>A soundscape script (.txt): opened as a document.</summary>
    Script,

    /// <summary>A sound the Audio editor reads (.wav, .mp3).</summary>
    Audio,

    /// <summary>The file does not exist (or the argument is not a usable path).</summary>
    Missing,

    /// <summary>The file exists but this tool does not open its type.</summary>
    Unsupported,
}

/// <summary>One command-line argument (or dropped file), resolved to a full path and what to do with it.</summary>
public sealed record LaunchItem(string Path, LaunchKind Kind, string? Problem = null);

/// <summary>
/// Classifies the files the app is started with (Explorer "Open with", the file association, a second instance forwarding its
/// arguments, or a drop on the window). Each argument is one path: the shell already split the command line, so spaces and
/// non-ASCII names arrive intact, and nothing here splits or joins strings.
/// </summary>
public static class LaunchArguments
{
    private static readonly string[] AudioExtensions = { ".wav", ".mp3" };

    /// <param name="args">The raw arguments; relative paths are resolved against <paramref name="workingDirectory"/>.</param>
    /// <param name="workingDirectory">The directory of the process that received them (a forwarded instance sends its own).</param>
    public static IReadOnlyList<LaunchItem> Classify(IEnumerable<string> args, string? workingDirectory = null)
    {
        var items = new List<LaunchItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in args)
        {
            string arg = raw.Trim().Trim('"');
            if (arg.Length == 0 || arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue; // switches are not files
            }

            string path;
            try
            {
                path = Path.GetFullPath(arg, workingDirectory ?? Environment.CurrentDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                items.Add(new LaunchItem(arg, LaunchKind.Missing, $"Not a valid path: {arg}"));
                continue;
            }

            if (seen.Add(path))
            {
                items.Add(Classify(path));
            }
        }

        return items;
    }

    public static LaunchItem Classify(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return new LaunchItem(fullPath, LaunchKind.Missing,
                Directory.Exists(fullPath) ? $"{fullPath} is a folder, not a file." : $"File not found: {fullPath}");
        }

        string ext = Path.GetExtension(fullPath);
        if (ext.Equals(ProgressFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return new LaunchItem(fullPath, LaunchKind.Progress);
        }

        if (ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return new LaunchItem(fullPath, LaunchKind.Script);
        }

        if (AudioExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return new LaunchItem(fullPath, LaunchKind.Audio);
        }

        return new LaunchItem(fullPath, LaunchKind.Unsupported,
            $"Cannot open {Path.GetFileName(fullPath)}: {(ext.Length == 0 ? "no extension" : ext)} is not a soundscape script (.txt), " +
            $"a sound (.wav, .mp3) or a progress file ({ProgressFile.Extension}).");
    }
}
