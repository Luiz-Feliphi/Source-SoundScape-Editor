using SoundscapeTool.KeyValues;

namespace SoundscapeTool.SourceFs.Installations;

/// <summary>
/// Finds Source games in Steam libraries without scanning the disk: Steam's own <c>libraryfolders.vdf</c> lists the
/// libraries, and only <c>steamapps/common/*/*/gameinfo.txt</c> and <c>steamapps/sourcemods/*/gameinfo.txt</c> are checked.
/// </summary>
public static class SteamDiscovery
{
    public static string? FindSteamRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                foreach (var (key, value) in new[] { (@"Software\Valve\Steam", "SteamPath"), (@"Software\WOW6432Node\Valve\Steam", "InstallPath"), (@"Software\Valve\Steam", "InstallPath") })
                {
                    using var k = hive.OpenSubKey(key);
                    if (k?.GetValue(value) is string path && Directory.Exists(path))
                    {
                        return Path.GetFullPath(path);
                    }
                }
            }
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string candidate in new[] { Path.Combine(home, ".steam", "steam"), Path.Combine(home, ".local", "share", "Steam") })
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Library roots from <c>steamapps/libraryfolders.vdf</c> (old and new formats), the Steam root first.</summary>
    public static IReadOnlyList<string> FindLibraries(string steamRoot)
    {
        var libraries = new List<string> { Path.GetFullPath(steamRoot) };
        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (var path in ParseLibraryFolders(File.ReadAllText(vdf)))
            {
                if (Directory.Exists(path) && !libraries.Any(l => string.Equals(l, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
                {
                    libraries.Add(Path.GetFullPath(path));
                }
            }
        }

        return libraries;
    }

    public static IEnumerable<string> ParseLibraryFolders(string vdfText)
    {
        var doc = KvDocument.Parse(vdfText);
        var root = doc.Entries.FirstOrDefault(e => e.IsBlock);
        if (root is null)
        {
            yield break;
        }

        foreach (var child in root.Children)
        {
            if (child.IsBlock && child.Find("path")?.Value is { } p)
            {
                yield return p.Replace(@"\\", @"\");
            }
            else if (child.IsPair && int.TryParse(child.Key, out _) && child.Value is { } legacy)
            {
                yield return legacy.Replace(@"\\", @"\");
            }
        }
    }

    /// <summary>Every <c>gameinfo.txt</c> two levels below <c>steamapps/common</c> and one below <c>sourcemods</c>.</summary>
    public static IReadOnlyList<GameInstallation> FindInstallations(string? steamRoot = null)
    {
        steamRoot ??= FindSteamRoot();
        var results = new List<GameInstallation>();
        if (steamRoot is null)
        {
            return results;
        }

        foreach (string library in FindLibraries(steamRoot))
        {
            string common = Path.Combine(library, "steamapps", "common");
            foreach (string game in SafeDirectories(common))
            {
                foreach (string mod in SafeDirectories(game))
                {
                    TryAdd(results, Path.Combine(mod, "gameinfo.txt"), "steam");
                }
            }

            foreach (string mod in SafeDirectories(Path.Combine(library, "steamapps", "sourcemods")))
            {
                TryAdd(results, Path.Combine(mod, "gameinfo.txt"), "sourcemod");
            }
        }

        // A source mod runs from its base game's folder (e.g. Source SDK Base 2013); its search paths are relative to it.
        var libraries = FindLibraries(steamRoot);
        foreach (var mod in results.Where(r => r.Source == "sourcemod" && r.SteamAppId is not null))
        {
            mod.BaseDirectory = FindAppInstallDirectory(libraries, mod.SteamAppId!.Value);
        }

        return results;
    }

    /// <summary>The game folder of a Steam app, from <c>steamapps/appmanifest_&lt;id&gt;.acf</c> (<c>installdir</c>).</summary>
    public static string? FindAppInstallDirectory(IEnumerable<string> libraries, int appId)
    {
        foreach (string library in libraries)
        {
            string manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest))
            {
                continue;
            }

            var state = KvDocument.Parse(File.ReadAllText(manifest)).Entries.FirstOrDefault(e => e.IsBlock);
            if (state?.Find("installdir")?.Value is { } dir)
            {
                string full = Path.Combine(library, "steamapps", "common", dir);
                if (Directory.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    private static void TryAdd(List<GameInstallation> results, string gameInfo, string source)
    {
        if (!File.Exists(gameInfo))
        {
            return;
        }

        try
        {
            results.Add(GameInstallation.FromPath(gameInfo, source));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        if (!Directory.Exists(path))
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }
}
