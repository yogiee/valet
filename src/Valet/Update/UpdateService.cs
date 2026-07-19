using Valet.App;
using Valet.Logging;
using Valet.Notify;

namespace Valet.Update;

internal enum UpdateMode
{
    /// <summary>Download, verify and install unattended once the box is idle.</summary>
    Auto,
    /// <summary>Toast when a new version exists; user installs from Settings.</summary>
    Notify,
    /// <summary>Never check in the background.</summary>
    Disabled,
}

/// <summary>
/// Background update policy: when to check, and what to do when something is found.
/// The mechanics (fetch, SHA256, silent install, relaunch) all live in <see cref="UpdateChecker"/>.
/// </summary>
/// <remarks>
/// Unlike a desktop app, an HTPC update is genuinely disruptive — installing means closing Kodi and
/// restarting Valet, and doing that 40 minutes into a film is worse than not updating at all. So
/// Auto mode never installs while something is playing or a game is running; it defers and retries
/// on the next tick. The update will land the next time the box is genuinely idle.
/// </remarks>
internal sealed class UpdateService : IDisposable
{
    // First check is delayed so it doesn't pile onto logon, and so we aren't hammering GitHub at
    // exactly the moment every other startup task is running.
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DeferredRetry = TimeSpan.FromMinutes(15);

    private readonly Config _config;
    private readonly Func<Task<bool>> _isBusy;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private bool _notifiedForTag;
    private string? _lastNotifiedTag;

    public UpdateService(Config config, Func<Task<bool>> isBusy)
    {
        _config = config;
        _isBusy = isBusy;
    }

    public static UpdateMode ParseMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "auto" => UpdateMode.Auto,
        "notify" => UpdateMode.Notify,
        "disabled" or "off" or "none" => UpdateMode.Disabled,
        _ => UpdateMode.Auto,
    };

    public UpdateMode Mode => ParseMode(_config.AutoUpdateMode);

    public void Start()
    {
        if (Mode == UpdateMode.Disabled)
        {
            Log.Info("Auto-update disabled by config — background checks not started");
            return;
        }

        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
        Log.Info($"Auto-update started: mode={Mode.ToString().ToLowerInvariant()} " +
                 $"channel={_config.AutoUpdateChannel} interval={IntervalHours()}h");
    }

    private int IntervalHours() => Math.Clamp(_config.AutoUpdateIntervalHours, 1, 24 * 7);

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested)
            {
                var deferred = await RunOnceAsync(ct).ConfigureAwait(false);

                // A deferred install retries sooner than the full interval — otherwise an update
                // found during a film would wait a whole day for its next chance.
                var wait = deferred ? DeferredRetry : TimeSpan.FromHours(IntervalHours());
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            Log.Error("Update loop", ex);
        }
    }

    /// <summary>Runs one check + policy decision. Returns true if an install was deferred.</summary>
    private async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        // Re-read the mode each pass so a Settings change takes effect without a restart.
        var mode = Mode;
        if (mode == UpdateMode.Disabled) return false;

        using var checker = new UpdateChecker(_config);
        var result = await checker.CheckAsync(ct).ConfigureAwait(false);

        switch (result.Status)
        {
            case UpdateStatus.UpToDate:
                Log.Info($"Up to date ({result.CurrentVersion} == {result.LatestTag})");
                return false;

            case UpdateStatus.NoReleases:
                Log.Info("No releases on GitHub yet — auto-update inactive");
                return false;

            case UpdateStatus.Error:
                Log.Warn($"Update check error: {result.ErrorMessage}");
                return false;
        }

        Log.Info($"Update available: {result.LatestTag} (current {result.CurrentVersion}), mode={mode}");

        if (mode == UpdateMode.Notify)
        {
            NotifyOnce(result);
            return false;
        }

        if (await IsBusyAsync().ConfigureAwait(false))
        {
            Log.Info($"Deferring install of {result.LatestTag} — playback or a game is active; " +
                     $"retrying in {DeferredRetry.TotalMinutes:F0}m");
            NotifyOnce(result);
            return true;
        }

        Log.Info($"Installing {result.LatestTag} unattended");
        var path = await checker.DownloadAndInstallAsync(result, ct).ConfigureAwait(false);
        if (path is null)
        {
            // Download or SHA256 verification failed — fall back to telling the user rather than
            // silently retrying forever.
            Log.Warn("Unattended install failed — notifying instead");
            NotifyOnce(result);
        }
        return false;
    }

    private async Task<bool> IsBusyAsync()
    {
        try
        {
            return await _isBusy().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Treat an unknown state as busy: skipping an update is always safer than interrupting.
            Log.Warn($"Busy probe failed ({ex.Message}) — assuming busy and deferring");
            return true;
        }
    }

    /// <summary>Toasts at most once per released version, so a 24h loop can't nag daily.</summary>
    private void NotifyOnce(UpdateCheckResult result)
    {
        if (_notifiedForTag && _lastNotifiedTag == result.LatestTag) return;
        _notifiedForTag = true;
        _lastNotifiedTag = result.LatestTag;

        Toast.Show(
            $"Valet update available: {result.LatestTag}",
            Mode == UpdateMode.Auto
                ? "Will install automatically once playback stops."
                : "Right-click the tray icon → Settings → Auto Update → Check for updates now to install.",
            scenario: "reminder");
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* shutting down */ }
        _cts.Dispose();
    }
}
