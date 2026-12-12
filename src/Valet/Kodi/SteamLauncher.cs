using System.Diagnostics;
using System.IO;
using Valet.Logging;

namespace Valet.Kodi;

internal static class SteamLauncher
{
    private const string Args = "-bigpicture";

    public static bool LaunchBigPicture(string configuredPath)
    {
        var path = Resolve(configuredPath);
        if (string.IsNullOrEmpty(path))
        {
            Log.Warn("Steam launch skipped — no steam.exe found (set steamPath in config)");
            return false;
        }
        if (!File.Exists(path))
        {
            Log.Warn($"Steam launch skipped — file not found at {path}");
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = path,
                Arguments = Args,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            };
            using var p = Process.Start(psi);
            Log.Info($"Steam launched (Big Picture): {path} (pid={p?.Id.ToString() ?? "?"})");
            return p is not null;
        }
        catch (Exception ex)
        {
            Log.Error($"Steam launch failed: {path}", ex);
            return false;
        }
    }

    /// <summary>
    /// Asks Steam to shut down completely (documented <c>steam://exit</c> — the same as the user
    /// quitting Steam by hand). Fire-and-forget: the caller watches the BP window to see whether it
    /// actually went away. Handing the URL to steam.exe forwards it to the running instance; when
    /// steam.exe can't be resolved we fall back to the shell's steam:// protocol handler.
    /// </summary>
    public static bool Exit(string configuredPath)
    {
        const string url = "steam://exit";
        var exe = ResolveExecutable(configuredPath);
        try
        {
            var psi = exe is not null
                ? new ProcessStartInfo { FileName = exe, Arguments = url, UseShellExecute = true,
                                         WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty }
                : new ProcessStartInfo { FileName = url, UseShellExecute = true };
            using var p = Process.Start(psi);
            Log.Info($"Requested Steam to exit ({url} via {exe ?? "shell handler"})");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Steam exit request failed", ex);
            return false;
        }
    }

    /// <summary>
    /// The steam.exe Valet would launch, or null if none exists. Lets callers report "not
    /// configured" cleanly before attempting a launch.
    /// </summary>
    public static string? ResolveExecutable(string configuredPath)
    {
        var path = Resolve(configuredPath);
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
    }

    private static string Resolve(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) &&
            !string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return configured;
        }

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steam.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Steam", "steam.exe"),
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return string.Empty;
    }
}
