using System.Diagnostics;
using System.Text;
using Valet.Logging;
using Valet.Native;

namespace Valet.Kodi;

internal sealed class SteamWatcher : IDisposable
{
    // Modern Steam renders Big Picture (and the whole desktop client) from steamwebhelper.exe, not
    // steam.exe — so the BP window is owned by steamwebhelper. Both names are treated as "Steam".
    private static readonly string[] SteamProcessNames = { "steam", "steamwebhelper" };
    private const string BigPictureTitleHint = "Big Picture";

    // Throttle for the "couldn't find BP while Steam is running" diagnostic dump.
    private static readonly TimeSpan DiagInterval = TimeSpan.FromSeconds(10);

    private readonly System.Threading.Timer _timer;
    private volatile bool _isActive;
    private volatile bool _disposed;
    private IntPtr _bpmWindow;
    private DateTime _lastDiagUtc = DateTime.MinValue;

    public bool IsBigPictureActive => _isActive;

    /// <summary>
    /// Big Picture HWND as of the last poll — cached, refreshed only by the 500 ms timer, so it
    /// can be up to that stale. Callers resolving it repeatedly (e.g. Foreground.ActivateWithRetry)
    /// depend on this watcher still running; stale handles are caught by its IsWindow check.
    /// </summary>
    public IntPtr BigPictureWindow => Volatile.Read(ref _bpmWindow);

    public SteamWatcher()
    {
        _timer = new System.Threading.Timer(_ => Poll(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(500));
    }

    private void Poll()
    {
        if (_disposed) return;
        try
        {
            var steam = SteamProcessMap();
            var hwnd = FindBigPictureWindow(steam);
            Volatile.Write(ref _bpmWindow, hwnd);

            var nowActive = hwnd != IntPtr.Zero;
            if (nowActive != _isActive)
            {
                if (nowActive)
                    Log.Info($"SteamWatcher: BPM appeared — {Describe(hwnd, steam)}");
                else
                    Log.Info("SteamWatcher: BPM gone");
                _isActive = nowActive;
            }

            // When Steam is up but we can't see Big Picture, dump the candidate windows (throttled)
            // so the title/class/process of whatever Steam *is* showing can be confirmed on the box.
            if (!nowActive && steam.Count > 0) MaybeLogSteamWindows(steam);
        }
        catch (Exception ex)
        {
            Log.Error("SteamWatcher poll", ex);
        }
    }

    /// <summary>
    /// Minimizes any visible Steam window (skipping Big Picture). Called when returning to MEDIA so
    /// the desktop Steam client doesn't sit in front of Kodi. No-op when Steam is set to minimize to
    /// tray, since it then has no visible window.
    /// </summary>
    public static void MinimizeClientWindows()
    {
        try
        {
            var steam = SteamProcessMap();
            if (steam.Count == 0) return;

            var minimized = 0;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;

                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                if (!steam.ContainsKey(pid)) return true;

                var title = WindowTitle(hwnd);
                if (title.Length == 0) return true;
                if (title.Contains(BigPictureTitleHint, StringComparison.OrdinalIgnoreCase)) return true;

                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_MINIMIZE);
                minimized++;
                return true;
            }, IntPtr.Zero);

            if (minimized > 0) Log.Info($"Minimized {minimized} Steam client window(s)");
        }
        catch (Exception ex)
        {
            Log.Error("MinimizeClientWindows", ex);
        }
    }

    /// <summary>pid → process name for every running Steam-family process.</summary>
    private static Dictionary<uint, string> SteamProcessMap()
    {
        var map = new Dictionary<uint, string>();
        foreach (var name in SteamProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                map[(uint)p.Id] = name;
                p.Dispose();
            }
        }
        return map;
    }

    private static string WindowTitle(IntPtr hwnd)
    {
        var len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string WindowClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        var n = NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString() : string.Empty;
    }

    public static IntPtr FindBigPictureWindow() => FindBigPictureWindow(SteamProcessMap());

    private static IntPtr FindBigPictureWindow(Dictionary<uint, string> steam)
    {
        if (steam.Count == 0) return IntPtr.Zero;

        var found = IntPtr.Zero;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!steam.ContainsKey(pid)) return true;

            if (WindowTitle(hwnd).Contains(BigPictureTitleHint, StringComparison.OrdinalIgnoreCase))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static string Describe(IntPtr hwnd, Dictionary<uint, string> steam)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var proc = steam.TryGetValue(pid, out var n) ? n : "?";
        var rect = NativeMethods.GetWindowRect(hwnd, out var r) ? $"{r.Width}x{r.Height}" : "?";
        return $"pid={pid} proc={proc}.exe title='{WindowTitle(hwnd)}' class='{WindowClass(hwnd)}' size={rect}";
    }

    private void MaybeLogSteamWindows(Dictionary<uint, string> steam)
    {
        var now = DateTime.UtcNow;
        if (now - _lastDiagUtc < DiagInterval) return;
        _lastDiagUtc = now;

        var lines = new List<string>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!steam.ContainsKey(pid)) return true;
            if (NativeMethods.GetWindowTextLength(hwnd) <= 0) return true;
            lines.Add("  " + Describe(hwnd, steam));
            return true;
        }, IntPtr.Zero);

        Log.Info(lines.Count == 0
            ? $"SteamWatcher: Steam running ({string.Join(",", steam.Values.Distinct())}) but no visible titled windows; no Big Picture match"
            : "SteamWatcher: no Big Picture match; visible Steam windows:\n" + string.Join("\n", lines));
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
