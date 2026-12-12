namespace SoundscapeTool.App.Services;

/// <summary>Appends fatal errors to crash.log in the settings folder, so a crash on a user's machine can be diagnosed.</summary>
public static class CrashLog
{
    private const long MaxBytes = 1 << 20;

    public static string FilePath => Path.Combine(AppPaths.ConfigDirectory, "crash.log");

    public static void Write(string what, object? error, string? path = null)
    {
        path ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
            {
                File.Move(path, path + ".old", overwrite: true); // keep the log bounded: one previous file
            }

            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {what} · v{UpdateService.CurrentVersion} · {Environment.OSVersion}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing else can be done while the process is going down.
        }
    }
}
