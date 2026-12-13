using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace HuiYi.App;

/// The Windows calls WPF doesn't wrap: windows that never take focus, windows kept out of screen
/// captures, the global push-to-talk key, and launch at login.
internal static class Native
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WDA_NONE = 0x0;
    private const uint WDA_MONITOR = 0x1;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    /// A panel that never takes focus from the meeting app and stays off the taskbar and Alt-Tab.
    public static void MakeNonActivating(Window w)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// Kept out of screen shares and recordings (Windows 10 2004+; older systems show it black).
    public static void SetCapturable(Window w, bool capturable)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        if (capturable) { SetWindowDisplayAffinity(hwnd, WDA_NONE); return; }
        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)) SetWindowDisplayAffinity(hwnd, WDA_MONITOR);
    }

    // MARK: Push-to-talk key

    public const int VK_RCONTROL = 0xA3, VK_RMENU = 0xA5;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    /// Watches one push-to-talk key system-wide without installing a global WH_KEYBOARD_LL hook
    /// (which Windows silently drops on UI stalls and antivirus tools often block on unsigned builds).
    /// Polls GetAsyncKeyState every 20 ms on a lightweight background thread.
    public sealed class KeyWatch : IDisposable
    {
        private readonly ManualResetEventSlim stop = new();
        private readonly Thread thread;
        private volatile int key;
        private volatile bool down;
        private int disposed;

        public int Key
        {
            get => key;
            set
            {
                if (key != value)
                {
                    key = value;
                    down = false;
                    Log.Debug($"key: watch vk=0x{value:X2}");
                }
            }
        }

        public event Action? Down;
        public event Action? Up;

        public KeyWatch(int key)
        {
            this.key = key;
            Log.Debug($"key: watch ready vk=0x{key:X2}");
            thread = new Thread(RunLoop) { IsBackground = true, Name = "HuiYi.KeyWatch" };
            thread.Start();
        }

        private void RunLoop()
        {
            while (!stop.Wait(20))
            {
                var vk = key;
                var pressed = (GetAsyncKeyState(vk) & 0x8000) != 0;
                if (pressed && !down)
                {
                    down = true;
                    Log.Debug($"key: down vk=0x{vk:X2}");
                    Down?.Invoke();
                }
                else if (!pressed && down)
                {
                    down = false;
                    Log.Debug($"key: up vk=0x{vk:X2}");
                    Up?.Invoke();
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Set();
            if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(500);
            stop.Dispose();
        }
    }

    // MARK: Launch at login

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "HuiYi";

    public static void SetLaunchAtLogin(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null) return;
            if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue(RunName, false);
        }
        catch (Exception e)
        {
            Log.Debug($"login item: {e.Message}");
        }
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { Log.Debug($"open: {e.Message}"); }
    }

    // MARK: Fullscreen / Focus Assist detection

    private const int QUNS_ACCEPTS_NOTIFICATIONS = 5;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int pquns);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, char[] lpClassName, int nMaxCount);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    /// True when Windows reports DND/fullscreen/busy or the foreground window covers an entire monitor (e.g. borderless fullscreen games).
    public static bool IsUserBusyOrFullscreen()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0 && state != QUNS_ACCEPTS_NOTIFICATIONS)
                return true;

            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            var clsBuf = new char[128];
            var len = GetClassNameW(fg, clsBuf, clsBuf.Length);
            var cls = len > 0 ? new string(clsBuf, 0, len) : "";
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                return false;

            var monitor = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref mi)) return false;

            RECT rect;
            if (DwmGetWindowAttribute(fg, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(fg, out rect)) return false;
            }

            var mon = mi.rcMonitor;
            return rect.Left <= mon.Left + 2
                && rect.Top <= mon.Top + 2
                && rect.Right >= mon.Right - 2
                && rect.Bottom >= mon.Bottom - 2;
        }
        catch
        {
            return false;
        }
    }
}
