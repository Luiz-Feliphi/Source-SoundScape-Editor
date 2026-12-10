using System.Runtime.InteropServices;
using System.Text;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.Tests;

/// <summary>
/// The "▶ In game" round trip against a stand-in for the engine's main window: a window of class <c>Valve001</c> that does what
/// engine/sys_mainwind.cpp does with <c>WM_COPYDATA</c> (takes the text as console input and returns 1). This checks the editor's
/// side of the protocol; it is not a run against a real game.
/// </summary>
public sealed class GameConsoleTests
{
    [Fact]
    public void Commands_reach_a_Valve001_window_as_WM_COPYDATA_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fake = new FakeEngineWindow();
        var window = Assert.Single(GameConsole.FindWindows(), w => w.Handle == fake.Handle);
        Assert.Equal("Fake Source game", window.Title);

        Assert.True(GameConsole.Send(window, GameConsole.PlayCommands("tunnel.\"drip\"")));
        Assert.True(GameConsole.Send(window, GameConsole.StopCommands));

        Assert.Equal(new[] { "sv_cheats 1; cl_soundscape_flush; playsoundscape \"tunnel.drip\"", "stopsoundscape" }, fake.Received);
    }

    [Fact]
    public void A_window_that_does_not_handle_the_message_reports_failure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fake = new FakeEngineWindow(handle: false);
        Assert.False(GameConsole.Send(new GameWindow(fake.Handle, "x"), "echo hi"));
    }

    private sealed class FakeEngineWindow : IDisposable
    {
        private const int WmCopyData = 0x004A;
        private const int WmClose = 0x0010;
        private const uint WsPopup = 0x80000000;
        private const uint WsVisible = 0x10000000;
        private const uint WsExToolWindow = 0x00000080;
        private const uint WsExNoActivate = 0x08000000;

        private static readonly object ClassLock = new();
        private static readonly WndProc Proc = WindowProc;
        private static readonly Dictionary<IntPtr, FakeEngineWindow> Windows = new();
        private static bool _registered;

        private readonly bool _handle;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();

        public FakeEngineWindow(bool handle = true)
        {
            _handle = handle;
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
            Assert.True(_ready.Wait(5000), "the fake game window was not created");
        }

        public IntPtr Handle { get; private set; }

        public List<string> Received { get; } = new();

        public void Dispose()
        {
            PostMessage(Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(5000);
        }

        private void Run()
        {
            lock (ClassLock)
            {
                if (!_registered)
                {
                    var wc = new WndClassEx
                    {
                        cbSize = Marshal.SizeOf<WndClassEx>(),
                        lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                        hInstance = GetModuleHandle(null),
                        lpszClassName = "Valve001",
                    };
                    Assert.NotEqual(0, RegisterClassEx(ref wc));
                    _registered = true;
                }

                // Visible (FindWindows lists visible windows only) but 1×1 off screen and never activated.
                Handle = CreateWindowEx(WsExToolWindow | WsExNoActivate, "Valve001", "Fake Source game", WsPopup | WsVisible, -10000, -10000, 1, 1,
                    IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
                Windows[Handle] = this;
            }

            _ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                DispatchMessage(ref msg);
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            FakeEngineWindow? self;
            lock (ClassLock)
            {
                Windows.TryGetValue(hwnd, out self);
            }

            if (msg == WmCopyData && self is not null && self._handle)
            {
                var data = Marshal.PtrToStructure<CopyDataStruct>(lParam);
                var bytes = new byte[data.cbData];
                Marshal.Copy(data.lpData, bytes, 0, bytes.Length);
                self.Received.Add(Encoding.UTF8.GetString(bytes).TrimEnd('\0'));
                return 1; // lRet = 1: handled
            }

            if (msg == WmClose)
            {
                lock (ClassLock)
                {
                    Windows.Remove(hwnd);
                }

                DestroyWindow(hwnd);
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyDataStruct
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WndClassEx
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr hwnd;
            public int message;
            public IntPtr wParam;
            public IntPtr lParam;
            public int time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassEx(ref WndClassEx wc);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DispatchMessage(ref Msg msg);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int code);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? name);
    }
}
