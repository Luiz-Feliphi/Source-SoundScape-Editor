using System.Text.Json;

namespace SoundscapeTool.App.Services;

/// <summary>
/// Where the application keeps its files. <c>SOUNDSCAPETOOL_HOME</c> (or a <c>portable.txt</c> next to the executable)
/// puts settings and cache in one folder instead of the user profile.
/// </summary>
public static class AppPaths
{
    private static readonly string? Home = ResolveHome();

    public static string ConfigDirectory { get; } = Home ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoundscapeTool");

    public static string CacheDirectory { get; } = Home is not null ? Path.Combine(Home, "cache") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundscapeTool", "cache");

    /// <summary>Where users and the community drop snippet files (see docs/snippets.md).</summary>
    public static string SnippetsDirectory => Path.Combine(ConfigDirectory, "snippets");

    public static bool IsPortable => Home is not null;

    private static string? ResolveHome()
    {
        string? env = Environment.GetEnvironmentVariable("SOUNDSCAPETOOL_HOME");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Path.GetFullPath(env);
        }

        string baseDir = AppContext.BaseDirectory;
        return File.Exists(Path.Combine(baseDir, "portable.txt")) ? Path.Combine(baseDir, "data") : null;
    }

    public static string SettingsFile => Path.Combine(ConfigDirectory, "settings.json");

    public static string InstallationsFile => Path.Combine(ConfigDirectory, "installations.json");
}

/// <summary>The drawn walls of the Spatial Preview as saved in the settings.</summary>
public sealed record WallLayout(IReadOnlyList<WallLine>? Walls, string? Surface, double Height, bool AutomaticRoom, bool OwnDspOutdoors, bool DetailedRooms);

/// <summary>One wall (or roof) of a <see cref="WallLayout"/>.</summary>
public sealed record WallLine(double X1, double Y1, double X2, double Y2, bool IsRoof);

/// <summary>User preferences persisted as JSON (<c>%AppData%/SoundscapeTool/settings.json</c>).</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string? ActiveInstallationId { get; set; }

    public List<string> RecentFiles { get; set; } = new();

    public List<string> OpenFiles { get; set; } = new();

    public double MasterVolume { get; set; } = 0.8;

    public bool LiveUpdate { get; set; } = true;

    public bool FollowSelection { get; set; } = true;

    public string ListenerPreset { get; set; } = "console";

    public double ListenerDistance { get; set; } = 36;

    public int ListenerPosition { get; set; }

    /// <summary>Engine profile chosen by hand (an <c>EngineProfile.Id</c>), or null to follow the active game.</summary>
    public string? EngineProfile { get; set; }

    public double LeftPanelWidth { get; set; } = 270;

    public double RightPanelWidth { get; set; } = 340;

    public double BottomPanelHeight { get; set; } = 260;

    /// <summary>Last folder of soundscape scripts browsed in the Reference tab (e.g. a game's <c>scripts</c> folder, or this
    /// project's own <c>tests/corpus</c> when running from a source checkout). Never bundled with the application itself.</summary>
    public string? ReferenceLibraryFolder { get; set; }

    /// <summary>Last folder the Audio editor's "Open sound" picker opened a file from, so it starts there next time.</summary>
    public string? LastSoundFolder { get; set; }

    /// <summary>Features whose "NEW" tag the user has already seen (hovered or clicked); see <c>Controls.NewBadge</c>.</summary>
    public HashSet<string> SeenFeatures { get; set; } = new();

    /// <summary>The walls drawn in the Spatial Preview, with their settings; null until something is drawn.</summary>
    public WallLayout? SpatialWalls { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged settings file must never stop the application; defaults are used instead, and the damaged file is kept
            // as settings.json.bad (like installations.json) so the next save does not destroy what could still be recovered.
            if (ex is JsonException)
            {
                try
                {
                    File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".bad", overwrite: true);
                }
                catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDirectory);
            string temp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience; failing to save them is not fatal.
        }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12)
        {
            RecentFiles.RemoveRange(12, RecentFiles.Count - 12);
        }
    }
}
