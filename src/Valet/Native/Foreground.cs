using System.Runtime.InteropServices;
using Valet.Logging;

namespace Valet.Native;

/// <summary>
/// Verified foreground activation.
///
/// Windows deliberately makes SetForegroundWindow unreliable: a process that doesn't own the
/// current foreground window is normally refused. The standard workaround is to AttachThreadInput
/// ourselves to the foreground thread first, which puts us in the same input queue and lifts the
/// restriction for the duration of the attach.
///
/// Just as important: every attempt is *verified* by reading GetForegroundWindow back, and
/// <see cref="ActivateWithRetry"/> keeps trying for a few seconds. That retry is what makes
/// wake-from-sleep work — after resume the shell reasserts itself for a second or two, so a single
/// fire-and-forget call loses the race and focus lands on the taskbar.
/// </summary>
internal static class Foreground
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

    private static uint? _savedLockTimeout;

    /// <summary>
    /// Sets the foreground lock timeout to 0 so Windows stops refusing activation outright.
    /// Call once at startup, and pair with <see cref="RestoreLockTimeout"/> on exit — this is a
    /// session-wide setting affecting every application, not just Valet, and it persists until
    /// logoff. We don't pass SPIF_UPDATEINIFILE, so nothing is written to the registry.
    /// </summary>
    public static void DisableLockTimeout()
    {
        try
        {
            var buf = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                if (NativeMethods.SystemParametersInfo(
                        NativeMethods.SPI_GETFOREGROUNDLOCKTIMEOUT, 0, buf, 0))
                {
                    _savedLockTimeout = (uint)Marshal.ReadInt32(buf);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }

            // For the SET action the value travels *in* pvParam, not behind it.
            var ok = NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, IntPtr.Zero,
                NativeMethods.SPIF_SENDCHANGE);
            Log.Info($"Foreground lock timeout cleared: {ok} (was {_savedLockTimeout?.ToString() ?? "unknown"})");
        }
        catch (Exception ex)
        {
            Log.Error("DisableLockTimeout", ex);
        }
    }

    /// <summary>Restores the pre-Valet foreground lock timeout. Best-effort; no-op if unknown.</summary>
    public static void RestoreLockTimeout()
    {
        if (_savedLockTimeout is not { } saved || saved == 0) return;
        try
        {
            NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, new IntPtr(saved),
                NativeMethods.SPIF_SENDCHANGE);
            Log.Info($"Foreground lock timeout restored to {saved}");
        }
        catch (Exception ex)
        {
            Log.Error("RestoreLockTimeout", ex);
        }
    }

    public static bool IsForeground(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == hwnd;

    /// <summary>Single activation attempt. Returns true only if the window really is foreground after.</summary>
    public static bool TryActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        if (NativeMethods.GetForegroundWindow() == hwnd) return true;

        if (NativeMethods.IsIconic(hwnd))
        {
            // Async: the synchronous ShowWindow blocks until the *target* process pumps its
            // message loop, which a hung Kodi/Steam window may never do. We don't need the
            // restore to have completed before trying to activate — the retry loop covers it.
            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
        }

        var foreground = NativeMethods.GetForegroundWindow();
        var ourThread = NativeMethods.GetCurrentThreadId();
        uint foregroundThread = 0, targetThread = 0;

        if (foreground != IntPtr.Zero)
        {
            foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        }
        targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);

        var attachedForeground = foregroundThread != 0 && foregroundThread != ourThread &&
            NativeMethods.AttachThreadInput(ourThread, foregroundThread, true);
        var attachedTarget = targetThread != 0 && targetThread != ourThread && targetThread != foregroundThread &&
            NativeMethods.AttachThreadInput(ourThread, targetThread, true);

        try
        {
            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget) NativeMethods.AttachThreadInput(ourThread, targetThread, false);
            if (attachedForeground) NativeMethods.AttachThreadInput(ourThread, foregroundThread, false);
        }

        // Cross-process activation isn't guaranteed to be visible in GetForegroundWindow by the
        // time we return, so this can report a false negative. That's why TryActivate is only
        // meant to be used through ActivateWithRetry — the next attempt takes the fast path above
        // and reports success. Used standalone it will occasionally under-report.
        return NativeMethods.GetForegroundWindow() == hwnd;
    }

    /// <summary>
    /// Resolves and activates a window, retrying until it sticks or <paramref name="timeout"/> elapses.
    /// The resolver is re-invoked each attempt because the target window may not exist yet
    /// (e.g. Kodi still starting up).
    /// </summary>
    /// <remarks>Blocking — call from a background thread, never the UI thread.</remarks>
    public static bool ActivateWithRetry(Func<IntPtr> resolve, TimeSpan timeout, string label,
        Func<bool>? abort = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        var attempts = 0;

        while (true)
        {
            if (abort?.Invoke() == true)
            {
                Log.Info($"Focus {label}: aborted after {attempts} attempt(s)");
                return false;
            }
            attempts++;
            IntPtr hwnd;
            try { hwnd = resolve(); }
            catch (Exception ex) { Log.Error($"Focus {label}: resolver threw", ex); hwnd = IntPtr.Zero; }

            if (hwnd != IntPtr.Zero && TryActivate(hwnd))
            {
                Log.Info($"Focus {label}: ok after {attempts} attempt(s)");
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                Log.Warn($"Focus {label}: gave up after {attempts} attempt(s) / {timeout.TotalSeconds:F0}s");
                return false;
            }

            Thread.Sleep(RetryInterval);
        }
    }
}
