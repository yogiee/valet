using System.Diagnostics;
using System.Text;
using Valet.Logging;
using Valet.Native;

namespace Valet.Kodi;

internal sealed class SteamWatcher : IDisposable
{
    private const string SteamProcessName = "steam";
    private const string BigPictureTitleHint = "Big Picture";

    private readonly System.Threading.Timer _timer;
    private volatile bool _isActive;
    private volatile bool _disposed;
    private IntPtr _bpmWindow;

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
            var hwnd = FindBigPictureWindow();
            Volatile.Write(ref _bpmWindow, hwnd);
            var nowActive = hwnd != IntPtr.Zero;
            if (nowActive != _isActive)
            {
                Log.Info($"SteamWatcher: BPM {(nowActive ? "appeared" : "gone")}");
                _isActive = nowActive;
            }
        }
        catch (Exception ex)
        {
            Log.Error("SteamWatcher poll", ex);
        }
    }

    /// <summary>
    /// Minimizes any visible Steam client window (skipping Big Picture). Called when returning to
    /// MEDIA so the desktop Steam client doesn't sit in front of Kodi. No-op when Steam is
    /// configured to minimize to tray, since it then has no visible window.
    /// </summary>
    public static void MinimizeClientWindows()
    {
        try
        {
            var steamPids = SteamPids();
            if (steamPids.Count == 0) return;

            var minimized = 0;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;

                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                if (!steamPids.Contains(pid)) return true;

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

    private static HashSet<uint> SteamPids()
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName(SteamProcessName))
        {
            pids.Add((uint)p.Id);
            p.Dispose();
        }
        return pids;
    }

    private static string WindowTitle(IntPtr hwnd)
    {
        var len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static IntPtr FindBigPictureWindow()
    {
        var steamPids = SteamPids();
        if (steamPids.Count == 0) return IntPtr.Zero;

        var found = IntPtr.Zero;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!steamPids.Contains(pid)) return true;

            if (WindowTitle(hwnd).Contains(BigPictureTitleHint, StringComparison.OrdinalIgnoreCase))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
