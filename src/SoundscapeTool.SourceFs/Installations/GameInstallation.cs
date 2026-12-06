using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundscapeTool.SourceFs.Installations;

/// <summary>A game or mod the user works with, identified by its <c>gameinfo.txt</c>.</summary>
public sealed class GameInstallation
{
    public required string GameInfoPath { get; set; }

    /// <summary>Display name; defaults to the gameinfo <c>game</c> value.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Overrides the engine base directory (default: the parent of the mod folder).</summary>
    public string? BaseDirectory { get; set; }

    public int? SteamAppId { get; set; }

    /// <summary>How it was added: <c>steam</c>, <c>sourcemod</c> or <c>manual</c>.</summary>
    public string Source { get; set; } = "manual";

    [JsonIgnore]
    public string Id => MakeId(GameInfoPath);

    [JsonIgnore]
    public string ModDirectory => Path.GetDirectoryName(Path.GetFullPath(GameInfoPath))!;

    [JsonIgnore]
    public bool Exists => File.Exists(GameInfoPath);

    /// <summary>Garry's Mod plays .ogg through its own audio code; Source SDK 2013 does not.</summary>
    [JsonIgnore]
    public bool SupportsOgg => SteamAppId == 4000;

    public static string MakeId(string gameInfoPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(gameInfoPath).ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public GameInfo LoadGameInfo()
    {
        var info = GameInfo.Load(GameInfoPath);
        if (!string.IsNullOrWhiteSpace(BaseDirectory))
        {
            info.BaseDirectory = BaseDirectory;
        }

        return info;
    }

    /// <summary>Creates an installation from a <c>gameinfo.txt</c> or from a folder that contains one.</summary>
    public static GameInstallation FromPath(string path, string source = "manual")
    {
        string file = Directory.Exists(path) ? Path.Combine(path, "gameinfo.txt") : path;
        if (!File.Exists(file))
        {
            throw new FileNotFoundException("No gameinfo.txt found. Choose the game's content folder (the one with gameinfo.txt).", file);
        }

        var info = GameInfo.Load(file);
        return new GameInstallation
        {
            GameInfoPath = Path.GetFullPath(file),
            Name = string.IsNullOrWhiteSpace(info.Game) ? Path.GetFileName(info.ModDirectory) : info.Game,
            SteamAppId = info.SteamAppId,
            Source = source,
        };
    }

    public override string ToString() => $"{Name} ({ModDirectory})";
}

/// <summary>The user's list of installations, persisted as JSON.</summary>
public sealed class InstallationStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public InstallationStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    public List<GameInstallation> Installations { get; private set; } = new();

    public static InstallationStore Load(string filePath)
    {
        var store = new InstallationStore(filePath);
        if (File.Exists(filePath))
        {
            try
            {
                store.Installations = JsonSerializer.Deserialize<List<GameInstallation>>(File.ReadAllText(filePath), Options) ?? new();
            }
            catch (JsonException)
            {
                // A damaged settings file must not stop the app; keep a copy for the user and start empty.
                File.Copy(filePath, filePath + ".bad", overwrite: true);
            }
        }

        return store;
    }

    public GameInstallation? Find(string id) => Installations.FirstOrDefault(i => i.Id == id);

    /// <summary>Adds the installation unless one with the same gameinfo already exists; returns the stored one.</summary>
    public GameInstallation Add(GameInstallation installation)
    {
        var existing = Find(installation.Id);
        if (existing is not null)
        {
            return existing;
        }

        Installations.Add(installation);
        return installation;
    }

    public bool Remove(string id) => Installations.RemoveAll(i => i.Id == id) > 0;

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Installations, Options));
        File.Move(temp, FilePath, overwrite: true);
    }
}
