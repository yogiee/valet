using Valet.App;
using Valet.Logging;
using Valet.Native;

namespace Valet.Kodi;

internal enum LifecycleState
{
    Booting,
    Media,
    Gaming,
}

/// <summary>Outcome of an on-demand launch/focus action (tray or HTTP), for a clean caller reply.</summary>
internal enum ActionOutcome
{
    Ok,
    NotConfigured, // no kodi.exe / steam.exe to launch
    NotRunning,    // nothing to focus
    GameRunning,   // refused: a Steam game is running, never yank it for Kodi
    Failed,        // launch or focus attempt didn't take
}

/// <param name="Game">For <see cref="ActionOutcome.GameRunning"/>: the running game's name, if known.</param>
internal readonly record struct ActionResult(ActionOutcome Outcome, string? Game = null)
{
    public bool Ok => Outcome == ActionOutcome.Ok;

    public static readonly ActionResult Success = new(ActionOutcome.Ok);
    public static readonly ActionResult NotConfigured = new(ActionOutcome.NotConfigured);
    public static readonly ActionResult NotRunning = new(ActionOutcome.NotRunning);
    public static readonly ActionResult Failed = new(ActionOutcome.Failed);
}

internal sealed class LifecycleStateMachine : IDisposable
{
    private readonly Config _config;
    private readonly KodiController _kodi;
    private readonly SteamWatcher _steam;
    private readonly SteamRunningGame _steamGame;
    private readonly PowerEvents _power;
    private readonly System.Threading.Timer _tickTimer;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _focusGate = new(1, 1);

    private LifecycleState _state = LifecycleState.Booting;
    private DateTime _readyAtUtc;
    private DateTime? _notGamingSinceUtc;
    private volatile bool _disposed;
    private volatile bool _suspending;
    private int _tickBusy;

    /// <summary>
    /// True when in-flight blocking work should give up: Valet is shutting down, or a suspend is
    /// underway. Without this, a tick already inside LaunchAndFocus would happily relaunch Kodi
    /// microseconds before SetSuspendState — defeating the clean-shutdown it just performed.
    /// </summary>
    private bool ShouldAbort() => _disposed || _suspending;

    private TimeSpan FocusTimeout => TimeSpan.FromSeconds(Math.Max(1, _config.FocusRetrySec));
    private TimeSpan WindowWait => TimeSpan.FromSeconds(Math.Max(1, _config.KodiWindowWaitSec));

    // How long "no game and no Big Picture" must hold before GAMING→MEDIA relaunches Kodi — rides
    // out Big Picture's window briefly vanishing between games. Read live (clamped 3–10s) so a
    // Settings change applies on the next tick without a restart.
    private TimeSpan GamingExitGrace => TimeSpan.FromSeconds(Math.Clamp(_config.GamingExitGraceSec, 3, 10));

    public LifecycleStateMachine(Config config, KodiController kodi, SteamWatcher steam, SteamRunningGame steamGame, PowerEvents power)
    {
        _config = config;
        _kodi = kodi;
        _steam = steam;
        _steamGame = steamGame;
        _power = power;

        _readyAtUtc = DateTime.UtcNow.AddSeconds(_config.BootDelaySec);
        _power.Suspending += OnSuspend;
        _power.Resuming += OnResume;

        _tickTimer = new System.Threading.Timer(_ => Tick(), null,
            TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));

        Log.Info($"Lifecycle started; bootDelay={_config.BootDelaySec}s wakeDelay={_config.WakeDelaySec}s");
    }

    public LifecycleState State
    {
        get { lock (_sync) return _state; }
    }

    public bool IsKodiRunning => _kodi.IsRunning();

    private void OnSuspend()
    {
        _suspending = true;
        // Backstop for OS-initiated sleep (lid, idle timer, Start menu). Valet-initiated sleep
        // goes through PrepareForSleep first, which has a far more generous budget — by the time
        // we get here Kodi is usually already gone and this returns immediately.
        // Synchronous, and deliberately short: Windows force-suspends after a few seconds regardless.
        _kodi.CloseGracefully(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// Closes Kodi cleanly ahead of a Valet-initiated suspend. Called *before* SetSuspendState,
    /// so unlike <see cref="OnSuspend"/> it isn't racing the OS teardown and can afford to wait.
    /// </summary>
    public void PrepareForSleep()
    {
        // Set before the running check: this also stops any in-flight tick from relaunching Kodi
        // behind us, which would otherwise leave it running across the suspend.
        _suspending = true;
        if (!_kodi.IsRunning()) return;
        Log.Info("Pre-sleep: closing Kodi");
        _kodi.CloseGracefully(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Undoes <see cref="PrepareForSleep"/> when the suspend didn't actually happen (cancelled
    /// mid-prep, or SetSuspendState refused). Kodi has already been closed by that point, so
    /// re-entering BOOTING is what gets it relaunched and focused on the next tick.
    /// </summary>
    public void AbortSleepPrep()
    {
        if (!_suspending) return;
        _suspending = false;
        lock (_sync)
        {
            _state = LifecycleState.Booting;
            _readyAtUtc = DateTime.UtcNow;
        }
        Log.Info("Sleep aborted after Kodi was closed → re-entering BOOTING to bring it back");
    }

    /// <summary>Brings Kodi to the foreground on demand (tray item). Blocking.</summary>
    public bool FocusKodi() => FocusKodiAction().Ok;

    // ---- On-demand launch / focus actions (tray + HTTP /launch, /focus) ----

    // How long to wait for Big Picture's window to go after asking Steam to exit.
    private static readonly TimeSpan SteamExitTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Explicit "switch to Kodi" (tray + HTTP /launch): the Steam→Kodi mirror of the Kodi→Steam
    /// handoff. Refuses while a Steam game is running. Otherwise exits Steam if Big Picture is up
    /// (else just minimizes the desktop client), commits MEDIA (skipping the game-exit grace — this
    /// was deliberate, not a window flicker), then launches and focuses Kodi.
    /// </summary>
    public ActionResult LaunchKodi()
    {
        if (_kodi.ResolveExecutable() is null)
        {
            Log.Info("LaunchKodi: no kodi.exe configured or auto-detected");
            return ActionResult.NotConfigured;
        }

        if (_steamGame.CurrentAppId is var appId and not 0)
        {
            var name = _steamGame.CurrentName;
            Log.Info($"LaunchKodi refused: Steam app {appId} ('{name ?? "<unknown>"}') is running");
            return new ActionResult(ActionOutcome.GameRunning, name);
        }

        if (!ExitSteamForKodi()) return ActionResult.Failed;

        return WithFocusGate(() => _kodi.LaunchAndFocus(WindowWait, FocusTimeout, ShouldAbort))
            ? ActionResult.Success : ActionResult.Failed;
    }

    /// <summary>
    /// Gets Steam out of Kodi's way: if Big Picture is up, exits Steam entirely (waiting for BP to
    /// go); otherwise minimizes any desktop client window. Then moves the state machine to MEDIA.
    /// False only when Big Picture wouldn't close — launching Kodi then would leave us in GAMING
    /// with Kodi up, and a later wake would close it.
    /// </summary>
    private bool ExitSteamForKodi()
    {
        if (_steam.IsBigPictureActive)
        {
            Log.Info("LaunchKodi: Big Picture is up with no game running — exiting Steam");
            SteamLauncher.Exit(_config.SteamPath);

            // Wait on the watcher's cached view (not a fresh enum) so that once we commit MEDIA
            // below, the very next tick agrees BP is gone and doesn't bounce us back to GAMING.
            var deadline = DateTime.UtcNow + SteamExitTimeout;
            while (_steam.IsBigPictureActive && DateTime.UtcNow < deadline && !ShouldAbort())
                Thread.Sleep(200);

            if (_steam.IsBigPictureActive)
            {
                Log.Warn($"LaunchKodi: Big Picture still up {SteamExitTimeout.TotalSeconds:F0}s after steam://exit — not launching Kodi");
                return false;
            }
            Log.Info("LaunchKodi: Big Picture gone");
        }
        else
        {
            // No BP: leave Steam running, just get any desktop client window off the screen.
            SteamWatcher.MinimizeClientWindows();
        }

        lock (_sync)
        {
            // Re-check under the lock: a game could have started while we waited on BP.
            if (_state != LifecycleState.Media && _steamGame.CurrentAppId == 0 && !_steam.IsBigPictureActive)
            {
                Log.Info($"State {_state} → {LifecycleState.Media} (explicit Kodi launch)");
                _state = LifecycleState.Media;
                _notGamingSinceUtc = null;
            }
        }

        return true;
    }

    /// <summary>Launches Steam Big Picture. The tick reconciles to GAMING (and focuses BPM) on the next pass.</summary>
    public ActionResult LaunchSteam()
    {
        if (SteamLauncher.ResolveExecutable(_config.SteamPath) is null)
        {
            Log.Info("LaunchSteam: no steam.exe configured or auto-detected");
            return ActionResult.NotConfigured;
        }
        return SteamLauncher.LaunchBigPicture(_config.SteamPath)
            ? ActionResult.Success : ActionResult.Failed;
    }

    /// <summary>Focuses Kodi. <see cref="ActionOutcome.NotRunning"/> when Kodi isn't running.</summary>
    public ActionResult FocusKodiAction()
    {
        if (!_kodi.IsRunning()) return ActionResult.NotRunning;
        return WithFocusGate(() => _kodi.Focus(FocusTimeout, ShouldAbort))
            ? ActionResult.Success : ActionResult.Failed;
    }

    /// <summary>Focuses Steam Big Picture. <see cref="ActionOutcome.NotRunning"/> when its window isn't present.</summary>
    public ActionResult FocusSteam()
    {
        if (_steam.BigPictureWindow == IntPtr.Zero) return ActionResult.NotRunning;
        return WithFocusGate(() => Foreground.ActivateWithRetry(
            () => _steam.BigPictureWindow, FocusTimeout, "Steam Big Picture", ShouldAbort))
            ? ActionResult.Success : ActionResult.Failed;
    }

    /// <summary>Focuses whatever surface should be on screen: Big Picture while gaming, else Kodi.</summary>
    public ActionResult FocusActive() =>
        ActiveSurface() == "steam" ? FocusSteam() : FocusKodiAction();

    /// <summary>Which surface should currently be on screen: "steam" while gaming, else "kodi".</summary>
    public string ActiveSurface() =>
        State == LifecycleState.Gaming || _steam.IsBigPictureActive ? "steam" : "kodi";

    /// <summary>
    /// Runs a focus/launch attempt under the shared gate, waiting (up to the focus timeout) for an
    /// in-flight tick focus to finish rather than skipping — an explicit user action should land.
    /// </summary>
    private bool WithFocusGate(Func<bool> attempt)
    {
        if (!_focusGate.Wait(FocusTimeout))
        {
            Log.Info("Action: focus gate busy — gave up");
            return false;
        }
        try { return attempt(); }
        finally { _focusGate.Release(); }
    }

    private void OnResume()
    {
        _suspending = false;
        lock (_sync)
        {
            _state = LifecycleState.Booting;
            _readyAtUtc = DateTime.UtcNow.AddSeconds(_config.WakeDelaySec);
        }
        Log.Info($"Resume → wake delay {_config.WakeDelaySec}s");
    }

    private void Tick()
    {
        if (_disposed) return;

        // Side effects below block for many seconds (graceful close + focus retry) while the
        // 500ms timer keeps firing. Without this guard a slow transition re-enters itself.
        if (Interlocked.CompareExchange(ref _tickBusy, 1, 0) != 0) return;
        try { TickCore(); }
        catch (Exception ex) { Log.Error("Lifecycle tick", ex); }
        finally { Volatile.Write(ref _tickBusy, 0); }
    }

    /// <summary>
    /// Runs a transition's side effects, rolling <see cref="_state"/> back if they throw.
    /// The state is committed under the lock before side effects run, so without the rollback a
    /// throwing side effect would leave us claiming (say) MEDIA with Kodi never launched — and the
    /// next tick would see no state change and never retry.
    /// </summary>
    private void RunSideEffects(LifecycleState previous, Action effects)
    {
        try
        {
            effects();
        }
        catch (Exception ex)
        {
            Log.Error($"Lifecycle side effects for → {State} failed; rolling back to {previous} to retry", ex);
            lock (_sync) { _state = previous; }
        }
    }

    private void TickCore()
    {
        LifecycleState previous;
        LifecycleState next;
        bool launchKodi = false;
        bool closeKodi = false;
        bool bpm;
        bool graceJustStarted = false;
        string transitionReason = "";

        lock (_sync)
        {
            if (DateTime.UtcNow < _readyAtUtc) return;

            previous = _state;
            bpm = _steam.IsBigPictureActive;
            var gameAppId = _steamGame.CurrentAppId;
            var gaming = bpm || gameAppId != 0;
            var gamingReason = (bpm, gameAppId != 0) switch
            {
                (true, true)  => $"BPM + app {gameAppId}",
                (true, false) => "BPM",
                (false, true) => $"app {gameAppId}",
                _             => "",
            };

            // Any gaming signal resets the exit grace timer — only an uninterrupted "not gaming"
            // stretch should count down toward relaunching Kodi.
            if (gaming) _notGamingSinceUtc = null;

            if (previous == LifecycleState.Booting)
            {
                if (gaming) { next = LifecycleState.Gaming; closeKodi = true; transitionReason = $"boot/{gamingReason}"; }
                else { next = LifecycleState.Media; launchKodi = true; transitionReason = "boot"; }
            }
            else if (previous == LifecycleState.Media && gaming)
            {
                next = LifecycleState.Gaming; closeKodi = true; transitionReason = $"{gamingReason} appeared";
            }
            else if (previous == LifecycleState.Gaming && !gaming)
            {
                // Hold GAMING until "not gaming" has persisted for GamingExitGrace — guards against
                // Big Picture's window briefly disappearing as a game launches or exits.
                if (_notGamingSinceUtc is null)
                {
                    _notGamingSinceUtc = DateTime.UtcNow;
                    graceJustStarted = true;
                    next = previous;
                }
                else if (DateTime.UtcNow - _notGamingSinceUtc.Value >= GamingExitGrace)
                {
                    next = LifecycleState.Media; launchKodi = true; transitionReason = "Steam gaming ended";
                }
                else
                {
                    next = previous;
                }
            }
            else
            {
                next = previous;
            }

            _state = next;
        }

        if (graceJustStarted)
            Log.Info($"Gaming signals cleared — holding GAMING up to {GamingExitGrace.TotalSeconds:F0}s before relaunching Kodi");

        if (next == previous) return;

        Log.Info($"State {previous} → {next} ({transitionReason})");

        // Side effects outside the lock — these block (graceful close up to 5s, focus retry up to
        // FocusRetrySec). The _tickBusy guard in Tick() keeps the timer from re-entering meanwhile,
        // and RunSideEffects rolls the state back if any of this throws.
        RunSideEffects(previous, () =>
        {
            // → GAMING: free the GPU, then put Big Picture up front.
            if (closeKodi && _kodi.IsRunning())
            {
                _kodi.CloseGracefully(TimeSpan.FromSeconds(5));
            }
            // Only chase Big Picture when BPM is what triggered this. A game launched directly gets
            // focus from Steam on its own, and retrying against a nonexistent BPM window would just
            // block for the full focus timeout.
            if (next == LifecycleState.Gaming && bpm && !ShouldAbort())
            {
                RunFocus(() => Foreground.ActivateWithRetry(
                    () => _steam.BigPictureWindow, FocusTimeout, "Steam Big Picture", ShouldAbort));
            }

            // → MEDIA: get the Steam client out of the way first, then bring Kodi up and focus it.
            if (next == LifecycleState.Media && !ShouldAbort())
            {
                // Booting is included deliberately: wake-from-sleep forces state back to Booting,
                // so gating on Gaming alone would never minimize Steam on the resume path — which
                // is one of the cases this exists for.
                if (previous != LifecycleState.Media && _config.MinimizeSteamOnGameExit)
                {
                    SteamWatcher.MinimizeClientWindows();
                }

                // Focus regardless of whether we launched: after a resume Kodi is often already
                // running but sitting behind the taskbar, which is the whole bug we're fixing.
                RunFocus(() => launchKodi || !_kodi.IsRunning()
                    ? _kodi.LaunchAndFocus(WindowWait, FocusTimeout, ShouldAbort)
                    : _kodi.Focus(FocusTimeout, ShouldAbort));
            }
        });
    }

    /// <summary>Runs a focus attempt under the shared gate, skipping if one is already in flight.</summary>
    private void RunFocus(Func<bool> attempt)
    {
        if (!_focusGate.Wait(0))
        {
            Log.Info("Skipping focus — another attempt already running");
            return;
        }
        try { attempt(); }
        finally { _focusGate.Release(); }
    }

    public void Dispose()
    {
        // _disposed first: it's what ShouldAbort polls, so an in-flight tick starts unwinding
        // immediately instead of e.g. spending 30s launching and focusing Kodi after the user
        // already quit Valet.
        _disposed = true;
        _power.Suspending -= OnSuspend;
        _power.Resuming -= OnResume;

        using var timerGone = new ManualResetEvent(false);
        if (_tickTimer.Dispose(timerGone))
        {
            timerGone.WaitOne(TimeSpan.FromSeconds(5));
        }

        // Wait out a tick that's mid-side-effect so Program.cs doesn't dispose kodiRpc/osd from
        // under it. Bounded — we're shutting down either way.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref _tickBusy) != 0 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        _focusGate.Dispose();
    }
}
