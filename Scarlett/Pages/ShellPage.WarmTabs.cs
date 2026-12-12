using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // A tab is laid out the first time it is shown, and the Library and Friends build their lists then: 200–350 ms on
    // the Ally at 7 W, in the middle of the first switch to each. After start, while Scarlett is in front and left
    // alone, the tabs are laid out one at a time behind Home instead (a hidden tab's view is drawn but not shown, see
    // LayerFade), so that the first switch is like any other. The timer runs only while Scarlett is in front: it stops
    // when a game, another app or desktop mode (the window hidden) takes the screen, and starts again when Scarlett is
    // back in front with tabs left to warm (ResumeWarmingTabs).
    //
    // A press that arrives while a tab is built ahead waits for the whole of it, and the warm-up starts after a pause, just
    // where a user who stopped to look presses next. So a tab can build in pieces (IWarmSurface.WarmStep): the shell asks
    // for the next one a frame or so later, for as long as Scarlett stays idle and in front and the tab stays hidden.
    // Pressing something holds the rest back (the timer goes back to its slow pace) until Scarlett is idle again; a tab
    // shown in between finishes as it shows and isn't asked again for that round.
    public sealed partial class ShellPage
    {
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _warmTimer;
        // Two steps a tab, in the tabs' order: lay its view out, then build what it shows.
        private int _warmStep;
        private long _lastInput = Environment.TickCount64;
        // Tabs whose content changed while they were hidden (IShellHost.WarmSoon), built again one at a time.
        private readonly List<IWarmSurface> _warmAgain = new();
        private long _warmedAgain;
        private bool _warmedFirst;
        // Set by the frame walk while it runs what is left of the warm-up before walking (developer only).
        private bool _perfWarming;
        /// <summary>The tab partway through building ahead (its WarmStep said there was more), with the name it is timed under.</summary>
        private IWarmSurface? _warmMore;
        private string _warmMoreLap = "";

        // A step takes the UI thread for up to a few frames: only when nobody has pressed or touched anything for this long.
        private const int WarmAfterIdleMs = 2500;
        // A library or a friends list that keeps changing (a scan, people coming and going) isn't rebuilt more often than this.
        private const int WarmAgainEveryMs = 5000;
        // How often the timer looks for something to do, and how soon a tab's next piece follows the last (a frame or so).
        private static readonly TimeSpan WarmTick = TimeSpan.FromMilliseconds(1200), WarmPieceGap = TimeSpan.FromMilliseconds(20);

        private void StartWarmingTabs()
        {
            AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _lastInput = Environment.TickCount64), handledEventsToo: true);
            _warmTimer = DispatcherQueue.CreateTimer();
            _warmTimer.Interval = WarmTick;
            _warmTimer.Tick += (_, _) => WarmNextTab();
            _warmTimer.Start();
            Lifetime.Defer(_warmTimer.Stop, "the tab warm-up");
        }

        void IShellHost.WarmSoon(IWarmSurface surface)
        {
            if (!_warmAgain.Contains(surface)) _warmAgain.Add(surface);
            // Not started yet (the page is still being put together): the first round covers it. Not while Scarlett isn't
            // in front either: it starts when Scarlett is (ResumeWarmingTabs).
            if (_warmTimer is { IsRunning: false } && LauncherIsActive) _warmTimer.Start();
        }

        /// <summary>Scarlett is in front: the timer runs again if there are tabs left to lay out or build again. Cheap.</summary>
        private void ResumeWarmingTabs()
        {
            if (_warmTimer is { IsRunning: false } && (_warmStep < _views.Length * 2 || _warmAgain.Count > 0 || _warmMore != null)) _warmTimer.Start();
        }

        private void WarmNextTab()
        {
            // Nothing to do while Scarlett isn't in front (a game, another app, desktop mode): no ticks until it is again.
            // The frame walk finishes the warm-up itself first (PerfPilot), whether or not Windows counts Scarlett in front.
            if (!LauncherIsActive && !_perfWarming)
            {
                _warmTimer?.Stop();
                return;
            }
            if (!_perfWarming && (GameStarting || TourActive || _perfRunning || !SettingsStore.Data.OnboardingCompleted
                || Environment.TickCount64 - _lastInput < WarmAfterIdleMs))
            {
                PaceWarming(more: false); // a tab partway through waits at the slow pace until Scarlett is idle again
                return;
            }
            if (_warmMore is { } partway)
            {
                WarmNextPiece(partway);
                return;
            }
            while (_warmStep < _views.Length * 2)
            {
                int at = _warmStep / 2;
                bool build = _warmStep % 2 == 1;
                _warmStep++;
                var tab = _tabs[at];
                // A tab switched off in Settings is laid out if it's ever switched on and opened.
                if (!tab.IsVisible(SettingsStore.Data) || tab.Value.Surface == ShowingTab) continue;
                long t = FrameProbe.Stamp();
                if (!build)
                {
                    if (_viewLaidOut[at]) continue;
                    LayOutView(at);
                    return;
                }
                if (tab.Value.Surface is not IWarmSurface warm) continue;
                _warmAgain.Remove(warm);
                WarmPiece(warm, "warm:" + tab.Id, t);
                return;
            }
            if (!_warmedFirst)
            {
                _warmedFirst = true;
                DebugLogger.Log("[Shell] tabs laid out ahead");
            }
            if (_warmAgain.Count > 0)
            {
                if (Environment.TickCount64 - _warmedAgain < WarmAgainEveryMs) return;
                var again = _warmAgain[0];
                _warmAgain.RemoveAt(0);
                // The tab showing keeps itself up to date.
                if (again is ISurface surface && surface == ShowingTab) return;
                _warmedAgain = Environment.TickCount64;
                WarmPiece(again, "warm-again", FrameProbe.Stamp());
                return;
            }
            _warmTimer?.Stop();
        }

        /// <summary>
        /// One piece of a tab's warm-up, timed under <paramref name="lap"/> from <paramref name="stamp"/>. With more to do,
        /// the tab is held as the one partway and the timer comes back for it shortly.
        /// </summary>
        private void WarmPiece(IWarmSurface warm, string lap, long stamp)
        {
            bool more;
            try { more = warm.WarmStep(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Shell] building {lap} ahead failed: {ex.Message}");
                more = false;
            }
            FrameProbe.AddWorkSince(lap, stamp);
            _warmMore = more ? warm : null;
            _warmMoreLap = more ? lap : "";
            PaceWarming(more);
        }

        /// <summary>The next piece of the tab partway, unless it is showing now: it finished as it showed, so this round is over.</summary>
        private void WarmNextPiece(IWarmSurface warm)
        {
            if (warm is ISurface surface && surface == ShowingTab)
            {
                _warmMore = null;
                PaceWarming(more: false);
                return;
            }
            WarmPiece(warm, _warmMoreLap, FrameProbe.Stamp());
        }

        /// <summary>The timer's pace: a frame or so while a tab has more to build ahead, its slow look-around otherwise.</summary>
        private void PaceWarming(bool more)
        {
            if (_warmTimer is not { } timer) return;
            var gap = more ? WarmPieceGap : WarmTick;
            if (timer.Interval != gap) timer.Interval = gap;
        }
    }
}
