using System.Windows.Forms;
using Valet.Logging;

namespace Valet.Power;

internal sealed class PowerActions
{
    private CancellationTokenSource? _pendingCts;
    private DateTimeOffset? _pendingFireAt;
    private int _suspendInFlight;

    /// <summary>
    /// Runs immediately before SetSuspendState — wired to the lifecycle machine so Kodi gets a
    /// clean shutdown while we still have time, rather than racing the OS teardown.
    /// </summary>
    public Action? BeforeSuspend { get; set; }

    /// <summary>
    /// Runs when <see cref="BeforeSuspend"/> already ran but the suspend did not happen — cancelled
    /// mid-prep, or SetSuspendState refused. Lets the lifecycle machine undo the Kodi shutdown.
    /// </summary>
    public Action? SuspendAborted { get; set; }

    public bool IsPending => _pendingCts is not null;

    public int? PendingSecondsRemaining => _pendingFireAt is null
        ? null
        : Math.Max(0, (int)Math.Ceiling((_pendingFireAt.Value - DateTimeOffset.UtcNow).TotalSeconds));

    public void SuspendNow()
    {
        // The tray item and /sleep both dispatch this to a background thread now, so two of them
        // can overlap. Without this guard the second would run CloseGracefully against a Kodi the
        // first already sent WM_CLOSE to, find no window, and force-kill it mid-shutdown.
        if (Interlocked.CompareExchange(ref _suspendInFlight, 1, 0) != 0)
        {
            Log.Info("SuspendNow ignored — a suspend is already in progress");
            return;
        }

        try
        {
            CancelPendingSuspend();
            RunBeforeSuspend();
            Log.Info("SuspendNow → SetSuspendState(Suspend)");
            if (!Application.SetSuspendState(PowerState.Suspend, force: true, disableWakeEvent: true))
            {
                // Kodi is already closed at this point — let the lifecycle machine bring it back.
                Log.Warn("SetSuspendState refused the suspend");
                RunSuspendAborted();
            }
        }
        finally
        {
            Volatile.Write(ref _suspendInFlight, 0);
        }
    }

    private void RunBeforeSuspend()
    {
        try { BeforeSuspend?.Invoke(); }
        catch (Exception ex) { Log.Error("BeforeSuspend hook", ex); }
    }

    private void RunSuspendAborted()
    {
        try { SuspendAborted?.Invoke(); }
        catch (Exception ex) { Log.Error("SuspendAborted hook", ex); }
    }

    public void BeginDelayedSuspend(int seconds)
    {
        if (seconds <= 0)
        {
            SuspendNow();
            return;
        }

        CancelPendingSuspend();
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        _pendingFireAt = DateTimeOffset.UtcNow.AddSeconds(seconds);
        Log.Info($"BeginDelayedSuspend({seconds}s)");

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);

                // Close Kodi *before* claiming the pending slot. The hook can take ~10s, and
                // committing first would make CancelPendingSuspend report false for that whole
                // window while the box hadn't actually slept yet — a client that fires
                // /sleep/cancel as the countdown hits zero would be told it failed, then sleep.
                Log.Info("Delayed suspend firing");
                RunBeforeSuspend();

                if (Interlocked.CompareExchange(ref _pendingCts, null, cts) == cts)
                {
                    _pendingFireAt = null;
                    if (!Application.SetSuspendState(PowerState.Suspend, force: true, disableWakeEvent: true))
                    {
                        Log.Warn("SetSuspendState refused the delayed suspend");
                        RunSuspendAborted();
                    }
                }
                else
                {
                    Log.Info("Delayed suspend cancelled while preparing — not suspending");
                    RunSuspendAborted();
                }
            }
            catch (OperationCanceledException)
            {
                Log.Info("Delayed suspend cancelled");
            }
            finally
            {
                cts.Dispose();
            }
        });
    }

    public bool CancelPendingSuspend()
    {
        var cts = Interlocked.Exchange(ref _pendingCts, null);
        _pendingFireAt = null;
        if (cts is null) return false;
        cts.Cancel();
        return true;
    }
}
