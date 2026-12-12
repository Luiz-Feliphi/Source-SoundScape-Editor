using System.Runtime.InteropServices;
using System.Text;

namespace SoundscapeTool.App.Services;

/// <summary>A running Source game: its main window and title.</summary>
public sealed record GameWindow(IntPtr Handle, string Title);

/// <summary>
/// Sends console commands to a running Source game, the way Hammer does: the engine's main window (class <c>Valve001</c>) runs the
/// text of a <c>WM_COPYDATA</c> message as console input (<c>Cbuf_AddText</c> in engine/sys_mainwind.cpp). Both TF2's and Garry's Mod's
/// shipped engine.dll register that window class; the round trip itself has not been confirmed against a running game from this tool.
/// </summary>
public static class GameConsole
{
    private const string WindowClass = "Valve001";
    private const int WmCopyData = 0x004A;

    /// <summary>Visible Source game windows.</summary>
    public static IReadOnlyList<GameWindow> FindWindows()
    {
        var found = new List<GameWindow>();
        if (!OperatingSystem.IsWindows())
        {
            return found;
        }

        EnumWindows((hwnd, _) =>
        {
            var cls = new StringBuilder(64);
            if (IsWindowVisible(hwnd) && GetClassName(hwnd, cls, cls.Capacity) > 0 && cls.ToString() == WindowClass)
            {
                var title = new StringBuilder(256);
                GetWindowText(hwnd, title, title.Capacity);
                found.Add(new GameWindow(hwnd, title.ToString()));
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Sends <paramref name="commands"/> (separated by ';') to the game window. False when it did not accept them.</summary>
    public static bool Send(GameWindow window, string commands)
    {
        byte[] text = Encoding.UTF8.GetBytes(commands + "\0");
        var buffer = Marshal.AllocHGlobal(text.Length);
        try
        {
            Marshal.Copy(text, 0, buffer, text.Length);
            var data = new CopyDataStruct { dwData = IntPtr.Zero, cbData = text.Length, lpData = buffer };
            // SMTO_ABORTIFHUNG: a frozen game must not freeze the editor.
            IntPtr ok = SendMessageTimeout(window.Handle, WmCopyData, IntPtr.Zero, ref data, 0x0002, 2000, out IntPtr result);
            return ok != IntPtr.Zero && result != IntPtr.Zero;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Reload the client's soundscape scripts from disk and force one (playsoundscape, cl_soundscape_flush and stopsoundscape are
    /// FCVAR_CHEAT, hence sv_cheats 1). Not soundscape_flush: the server answers it with a cl_soundscape_flush run on a later frame,
    /// whose Init() clears the forced soundscape again (checked in Garry's Mod: the old line never played).
    /// </summary>
    public static string PlayCommands(string soundscape) =>
        $"sv_cheats 1; cl_soundscape_flush; playsoundscape \"{soundscape.Replace("\"", string.Empty)}\"";

    public const string StopCommands = "stopsoundscape";

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, ref CopyDataStruct lParam, int flags, int timeout, out IntPtr result);
}
