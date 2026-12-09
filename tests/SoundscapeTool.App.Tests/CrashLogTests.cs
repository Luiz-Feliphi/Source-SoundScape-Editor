using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.Tests;

public sealed class CrashLogTests
{
    [Fact]
    public void Crash_is_appended_with_version_and_the_log_stays_bounded()
    {
        string dir = Path.Combine(Path.GetTempPath(), "SoundscapeTool-crashlog-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "crash.log");
        try
        {
            CrashLog.Write("Unhandled exception", new InvalidOperationException("boom"), path);
            string text = File.ReadAllText(path);
            Assert.Contains("Unhandled exception", text);
            Assert.Contains("boom", text);
            Assert.Contains("v" + UpdateService.CurrentVersion, text);

            File.WriteAllText(path, new string('x', (1 << 20) + 1));
            CrashLog.Write("Unobserved task exception", new IOException("second"), path);
            Assert.True(File.Exists(path + ".old"));
            Assert.Contains("second", File.ReadAllText(path));
            Assert.True(new FileInfo(path).Length < 1 << 20);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
