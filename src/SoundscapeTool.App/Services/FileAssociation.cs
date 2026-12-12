using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SoundscapeTool.App.Services;

/// <summary>
/// Makes Windows open .ssp files with this executable, for the current user only (HKCU, no administrator rights).
/// The installer does the same; this is for the portable build.
/// </summary>
public static class FileAssociation
{
    public const string ProgId = "SoundscapeTool.Progress";

    /// <summary>Registers .ssp for <paramref name="exePath"/>. Returns false on non-Windows systems.</summary>
    public static bool RegisterProgressFiles(string exePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgressFile.Extension))
        {
            ext.SetValue(string.Empty, ProgId);
        }

        using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
        {
            prog.SetValue(string.Empty, "SoundScapeProgress");
            using var icon = prog.CreateSubKey("DefaultIcon");
            icon.SetValue(string.Empty, $"\"{exePath}\",0");
            using var command = prog.CreateSubKey(@"shell\open\command");
            command.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
        }

        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED: Explorer refreshes icons at once
        return true;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
