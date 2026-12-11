using System.Diagnostics;
using System.IO;
using Valet.Logging;
using Valet.Native;

namespace Valet.Kodi;

internal sealed class KodiController
{
    private const string KodiProcessName = "kodi";
    private const string KodiWindowClass = "Kodi";
    private const string XbmcWindowClass = "XBMC";

    private readonly Func<string> _kodiPathResolver;

    public KodiController(Func<string> kodiPathResolver)
    {
        _kodiPathResolver = kodiPathResolver;
    }

    /// <summary>
    /// Optional graceful-quit hook, wired to <see cref="KodiJsonRpc.TryQuit"/> in Program.
    /// Preferred over WM_CLOSE because it lets Kodi flush its library DB before exiting.
    /// </summary>
    public Func<bool>? RpcQuit { get; set; }

    public bool IsRunning()
    {
        var procs = Process.GetProcessesByName(KodiProcessName);
        try { return procs.Length > 0; }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    /// <summary>Kodi's main window, or IntPtr.Zero if it has no visible window yet.</summary>
    public IntPtr FindMainWindow()
    {
        var hwnd = NativeMethods.FindWindow(KodiWindowClass, null);
        if (hwnd == IntPtr.Zero) hwnd = NativeMethods.FindWindow(XbmcWindowClass, null);
        if (hwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(hwnd)) return hwnd;

        // Fall back to scanning by process — covers class-name changes across Kodi versions.
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName(KodiProcessName))
        {
            pids.Add((uint)p.Id);
            p.Dispose();
        }
        if (pids.Count == 0) return IntPtr.Zero;

        var found = IntPtr.Zero;
        NativeMethods.EnumWindows((h, _) =>
        {
            if (!NativeMethods.IsWindowVisible(h)) return true;
            NativeMethods.GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid)) return true;
            if (NativeMethods.GetWindowTextLength(h) <= 0) return true;
            found = h;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    /// <summary>
    /// Brings Kodi to the foreground, retrying until it sticks. Blocking.
    /// <paramref name="abort"/> is polled between attempts so shutdown/suspend can cut it short.
    /// </summary>
    public bool Focus(TimeSpan timeout, Func<bool>? abort = null) =>
        Foreground.ActivateWithRetry(FindMainWindow, timeout, "Kodi", abort);

    /// <summary>
    /// Launches Kodi (if needed), waits for its window to actually appear, then focuses it.
    /// Waiting on the window rather than just the process is what stops the focus attempt from
    /// firing into the void while Kodi is still starting.
    /// </summary>
    public bool LaunchAndFocus(TimeSpan windowWait, TimeSpan focusTimeout, Func<bool>? abort = null)
    {
        if (abort?.Invoke() == true) return false;
        if (!IsRunning() && !Launch()) return false;

        var deadline = DateTime.UtcNow + windowWait;
        while (FindMainWindow() == IntPtr.Zero)
        {
            if (abort?.Invoke() == true) return false;
            if (DateTime.UtcNow >= deadline)
            {
                Log.Warn($"Kodi window did not appear within {windowWait.TotalSeconds:F0}s — focusing anyway");
                break;
            }
            Thread.Sleep(250);
        }

        return Focus(focusTimeout, abort);
    }

    /// <summary>
    /// The kodi.exe Valet would launch, or null if none exists (unconfigured + not auto-detected,
    /// or a configured path that doesn't exist). Lets callers report "not configured" cleanly.
    /// </summary>
    public string? ResolveExecutable()
    {
        var path = ResolvePath();
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
    }

    public bool Launch()
    {
        var path = ResolvePath();
        if (string.IsNullOrEmpty(path))
        {
            Log.Warn("Kodi launch skipped — no kodi.exe found (set kodiPath in config)");
            return false;
        }
        if (!File.Exists(path))
        {
            Log.Warn($"Kodi launch skipped — file not found at {path}");
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            };
            using var p = Process.Start(psi);
            Log.Info($"Kodi launched: {path} (pid={p?.Id.ToString() ?? "?"})");
            return p is not null;
        }
        catch (Exception ex)
        {
            Log.Error($"Kodi launch failed: {path}", ex);
            return false;
        }
    }

    public void CloseGracefully(TimeSpan timeout)
    {
        if (!IsRunning()) return;

        var deadline = DateTime.UtcNow + timeout;

        // 1. Application.Quit over JSON-RPC — cleanest exit; lets Kodi flush its library DB.
        //    Give it a slice of the budget, but never the whole thing.
        if (RpcQuit is not null)
        {
            bool requested;
            try { requested = RpcQuit(); }
            catch (Exception ex) { Log.Info($"Kodi RPC quit threw: {ex.Message}"); requested = false; }

            if (requested)
            {
                Log.Info("Kodi quit requested via JSON-RPC");
                var rpcDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(
                    Math.Min(3, Math.Max(1, timeout.TotalSeconds / 2)));
                if (WaitForExit(rpcDeadline < deadline ? rpcDeadline : deadline))
                {
                    Log.Info("Kodi exited via JSON-RPC");
                    return;
                }
                Log.Info("Kodi still running after JSON-RPC quit — falling back to WM_CLOSE");
            }
        }

        // 2. WM_CLOSE to the main window.
        if (!IsRunning()) return;

        var hwnd = FindMainWindow();
        if (hwnd != IntPtr.Zero)
        {
            Log.Info("Posting WM_CLOSE to Kodi window");
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            if (WaitForExit(deadline))
            {
                Log.Info("Kodi closed gracefully");
                return;
            }
        }
        else
        {
            // No window but the process is alive — almost always Kodi mid-shutdown, having already
            // destroyed its window while it flushes the library DB. Killing here would corrupt
            // exactly what the graceful path is protecting. Spend the remaining budget waiting.
            Log.Info("Kodi has no window but is still running — waiting for it to finish exiting");
            if (WaitForExit(deadline))
            {
                Log.Info("Kodi exited");
                return;
            }
        }

        // 3. Last resort.
        Log.Warn($"Kodi did not exit within {timeout.TotalSeconds:F1}s — force killing");
        ForceKill();
    }

    private bool WaitForExit(DateTime deadlineUtc)
    {
        while (DateTime.UtcNow < deadlineUtc)
        {
            if (!IsRunning()) return true;
            Thread.Sleep(100);
        }
        return !IsRunning();
    }

    private static void ForceKill()
    {
        foreach (var p in Process.GetProcessesByName(KodiProcessName))
        {
            try { p.Kill(); } catch (Exception ex) { Log.Error($"Kill kodi pid={p.Id}", ex); }
            finally { p.Dispose(); }
        }
    }

    private string ResolvePath()
    {
        var configured = _kodiPathResolver();
        if (!string.IsNullOrWhiteSpace(configured) &&
            !string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return configured;
        }

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Kodi", "kodi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Kodi", "kodi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Kodi", "kodi.exe"),
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return string.Empty;
    }
}
