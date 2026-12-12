using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace SoundscapeTool.App.Services;

/// <summary>A newer release found on GitHub; <paramref name="Sha256"/> is the asset digest GitHub computed (lowercase hex).</summary>
public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl, string Sha256);

/// <summary>
/// Finds a newer release on GitHub and installs it: the portable zip is downloaded and unpacked, and once the app has exited a
/// small script copies it over this installation (keeping its portable.txt / data, so portable stays portable) and starts it again.
/// </summary>
public static class UpdateService
{
    private const string Repository = "Luiz-Feliphi/Source-SoundScape-Editor";
    private const string AssetSuffix = "-win-x64-portable.zip";

    public static Version CurrentVersion { get; } = Normalize(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0));

    /// <summary>Folder of the running executable, or null for a development build (dotnet run), which is never updated in place.</summary>
    public static string? InstallDirectory =>
        Environment.ProcessPath is { } exe && Path.GetDirectoryName(exe) is { } dir && !File.Exists(Path.Combine(dir, "SoundscapeTool.dll"))
            ? dir
            : null;

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var http = CreateClient();
        string json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancel);
        return ParseRelease(json, CurrentVersion);
    }

    /// <summary>The release in GitHub's JSON when it is newer than <paramref name="current"/> and carries a Windows portable zip.</summary>
    public static UpdateInfo? ParseRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version) || Normalize(version) <= Normalize(current) ||
            !root.TryGetProperty("assets", out var assets))
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            // Only a github.com https link with GitHub's own SHA-256 digest is trusted: the file is checked against it before use.
            if (asset.GetProperty("name").GetString() is { } name && name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase) &&
                asset.GetProperty("browser_download_url").GetString() is { } url &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String &&
                d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                digest.Length == 7 + 64 && digest[7..].All(Uri.IsHexDigit))
            {
                return new UpdateInfo(Normalize(version), tag, url, digest[7..].ToLowerInvariant());
            }
        }

        return null;
    }

    /// <summary>Downloads and unpacks the update; returns the folder holding the new files.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancel = default)
    {
        string work = Path.Combine(Path.GetTempPath(), "SoundscapeTool-update", update.Version.ToString());
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        Directory.CreateDirectory(work);
        string zip = Path.Combine(work, "update.zip");
        using (var http = CreateClient())
        using (var response = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(zip);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                hash.AppendData(buffer, 0, read);
                done += read;
                if (total > 0)
                {
                    progress?.Report((double)done / total.Value);
                }
            }

            if (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != update.Sha256)
            {
                throw new InvalidDataException("The downloaded update does not match the SHA-256 digest GitHub published for it; it was not installed.");
            }
        }

        string files = Path.Combine(work, "files");
        ZipFile.ExtractToDirectory(zip, files);
        if (!File.Exists(Path.Combine(files, "SoundscapeTool.exe")))
        {
            throw new InvalidDataException("The downloaded update does not contain SoundscapeTool.exe.");
        }

        return files;
    }

    /// <summary>Starts the script that waits for this process to exit, copies <paramref name="files"/> over
    /// <paramref name="installDirectory"/> and starts the new version.</summary>
    public static void ApplyAfterExit(string files, string installDirectory)
    {
        string script = Path.Combine(Path.GetDirectoryName(files)!, "apply-update.ps1");
        // With a BOM, Windows PowerShell reads the paths as UTF-8 (user names with accents).
        File.WriteAllText(script, BuildScript(Environment.ProcessId, files, installDirectory), new UTF8Encoding(true));
        Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        });
    }

    public static string BuildScript(int processId, string files, string installDirectory)
    {
        static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        return $$"""
            Wait-Process -Id {{processId}} -ErrorAction SilentlyContinue
            $src = {{Quote(files)}}
            $dst = {{Quote(installDirectory)}}
            # A copy that fails half-way would leave a mix of two versions: keep the old files and put them back on failure.
            $bak = Join-Path (Split-Path -Parent $src) 'backup'
            Remove-Item -LiteralPath $bak -Recurse -Force -ErrorAction SilentlyContinue
            Copy-Item -LiteralPath $dst -Destination $bak -Recurse -Force -ErrorAction SilentlyContinue
            $ok = $false
            for ($i = 0; $i -lt 20; $i++) {
                try {
                    Get-ChildItem -LiteralPath $src -Force | Where-Object { $_.Name -ne 'portable.txt' } |
                        Copy-Item -Destination $dst -Recurse -Force -ErrorAction Stop
                    $ok = $true
                    break
                } catch { Start-Sleep -Milliseconds 500 }
            }
            if (-not $ok -and (Test-Path -LiteralPath $bak)) {
                Get-ChildItem -LiteralPath $bak -Force | Copy-Item -Destination $dst -Recurse -Force -ErrorAction SilentlyContinue
            }
            Start-Process -FilePath (Join-Path $dst 'SoundscapeTool.exe')
            """;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SoundscapeTool/{CurrentVersion}");
        return http;
    }
}
