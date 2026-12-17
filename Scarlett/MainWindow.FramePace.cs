using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Scarlett.Services;
using System;

namespace Scarlett
{
    // Scarlett's window getting its frame pace back after a game preset changed the refresh rate under it
    // (RefreshPaceRules): minimised and restored once, with no animation (transitions are off on this window), when
    // Scarlett is next in front with the normal settings back. Nothing else in Scarlett is told: the foreground monitor
    // holds its news until the window is back, the full-screen keeper ignores the presenter changes the minimise makes,
    // and the shell keeps reading itself as in front.
    public sealed partial class MainWindow
    {
        private const int SwShowMinNoActive = 7, SwRestore = 9;
        private static readonly TimeSpan PaceLook = TimeSpan.FromMilliseconds(400);
        private static readonly TimeSpan PaceMinimised = TimeSpan.FromMilliseconds(150);
        // A switch still being written when Scarlett came in front is waited for, a look every PaceLook, this many times.
        private const int PaceBusyLooks = 25;

        private DispatcherQueueTimer? _paceLook, _paceBack;
        private int _paceBusyLooks;
        private bool _paceResetting;

        /// <summary>A preset switch finished, or a preset changed (UI thread): a reset may be owed now.</summary>
        private void OnPresetSwitched() => ResetFramePaceSoon();

        /// <summary>Look shortly at whether the reset is owed and can be done (after a switch, or on coming to the front).</summary>
        private void ResetFramePaceSoon()
        {
            if (_shuttingDown || _paceResetting || !GamePresets.PaceResetOwed) return;
            if (_paceLook == null)
            {
                _paceLook = DispatcherQueue.CreateTimer();
                _paceLook.Interval = PaceLook;
                _paceLook.IsRepeating = false;
                _paceLook.Tick += (_, _) => ResetFramePaceIfOwed();
            }
            _paceBusyLooks = 0;
            _paceLook.Stop();
            _paceLook.Start();
        }

        private void ResetFramePaceIfOwed()
        {
            if (_paceResetting) return;
            bool owed = GamePresets.PaceResetOwed;
            bool inFront = GameSession.IsForeground(_hwnd);
            bool busy = GamePresets.SwitchBusy;
            bool now = RefreshPaceRules.ResetNow(owed, inFront, busy, GamePresets.GamePresetInForce,
                Services.Sleep.SleepCoordinator.Current == Services.Sleep.SleepFlowState.Idle, DesktopMode.Active, _shuttingDown);
            if (!now)
            {
                // The normal settings are often still being written as Scarlett comes in front (back from a frozen game):
                // their switch's news can come before the worker lets go of the queue, so look again.
                if (owed && inFront && busy && ++_paceBusyLooks < PaceBusyLooks) _paceLook?.Start();
                return;
            }

            GamePresets.PaceResetDone();
            _paceResetting = true;
            _ownPresenterSwitch++;
            ForegroundMonitor.Hold();
            bool minimised = true;
            // Minimised without handing the foreground to another window (a frozen game's, say).
            try { ShowWindow(_hwnd, SwShowMinNoActive); }
            catch (Exception ex) { minimised = false; DebugLogger.Log($"[Display] frame pace: minimising Scarlett's window failed: {ex.Message}"); }
            if (_paceBack == null)
            {
                _paceBack = DispatcherQueue.CreateTimer();
                _paceBack.Interval = PaceMinimised;
                _paceBack.IsRepeating = false;
                _paceBack.Tick += (_, _) => RestoreAfterPaceReset();
            }
            if (minimised) _paceBack.Start();
            else RestoreAfterPaceReset();
        }

        /// <summary>
        /// Second half of the reset: the window back and in front. A foreground change held meanwhile is passed on once by
        /// ForegroundMonitor.Release, so desktop controls, the gyro, power and the rest read where the foreground is.
        /// </summary>
        private void RestoreAfterPaceReset()
        {
            bool front = false;
            string? failure = null;
            try
            {
                ShowWindow(_hwnd, SwRestore);
                front = App.TakeForeground(_hwnd, App.KeepOnTop);
            }
            catch (Exception ex) { failure = ex.Message; }
            finally
            {
                _ownPresenterSwitch--;
                _paceResetting = false;
                ForegroundMonitor.Release();
            }
            DebugLogger.Log("[Display] frame pace: a game's preset changed the refresh rate while Scarlett was covered, so Scarlett's window "
                + $"was minimised and restored once to get its frame pace back (in front after: {front}{(failure != null ? $", {failure}" : "")})");
            try
            {
                if (!_shuttingDown && FullScreenWanted && (AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen || HasFrame()))
                    CheckFullScreenSoon("Scarlett's window was restored after its frame pace reset");
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] full-screen check after the frame pace reset failed: {ex.Message}"); }
        }
    }
}
