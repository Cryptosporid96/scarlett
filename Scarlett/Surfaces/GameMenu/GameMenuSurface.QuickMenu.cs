using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// "Quick access", the card: a floating, slightly see-through card with the menu's tabs (BuildSidebarFrame). Two of
    /// the surface's presentations draw it, and what is true of the card (<see cref="_menuCard"/>: its frame and foot, the
    /// tab names, the Game tab's lists, the Command Center tab's tiles, what a list row's press does) is the same in both:
    /// over Home, in Scarlett's own window over Home's dim (GameMenuSurface.OpenHomeMenu); and as the quick menu, in a
    /// window of its own beside a running game or app, which keeps running and drawing beside it (nothing is paused,
    /// frozen or copied, and the performance overlay stays up, moved clear of it). What is true only of that window
    /// (<see cref="_menuInQuickWindow"/>: taking the foreground as Game Bar does, so the game stops reading the controller;
    /// closing when the focus goes elsewhere; the leaving picture; the overlay's inset; the Full menu row, Y) is here.
    /// Tabs, as the model lists them (GameMenuEntries): Game (beside a game the header, Resume, Home / Suspend / Close
    /// game; everywhere what is open now and what was played recently: GameMenuSurface.QuickGameTab.cs; it opens there,
    /// QuickMenu.Opening and ScarlettMenu.Opening), Command Center (a board of quick tiles the player can edit, the same
    /// everywhere: GameMenuSurface.CommandCenter.cs), Controller and System. It shares the surface's state
    /// (<see cref="_menuOpen"/>, the model's tabs and cursor, the rows and tiles, the Game tab's commands) with the
    /// full-screen menu: one menu is open at a time. MainWindow decides when it opens (QuickMenu.ForAction,
    /// ScarlettMenu.Decide); the shell checks it may (ShellPage.OpenQuickMenu, ShellPage.OpenHomeMenu).
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>
        /// The menu is drawn as the card, Quick access (the model's context: beside a game or app, or over Home): its look
        /// and content. The rows read it by this name.
        /// </summary>
        private bool _menuCard => _model.Card;

        /// <summary>
        /// The card is in its own window beside a game or app (the model's quick context), not in Scarlett's window over
        /// Home: what only that window does (the foreground, focus loss, the leaving picture, the overlay inset, Full menu).
        /// </summary>
        private bool _menuInQuickWindow => _model.Quick;

        private GameSurfaceWindow? _quickWindow;
        // Set once the sidebar's window is seen in front after opening: losing the focus only closes it from then on.
        private bool _quickFocused;
        // Windows refused the sidebar the focus and it stayed open without it (QuickMenuStep.WithoutFocus), the window
        // that kept the focus then: the sidebar closes once the focus goes anywhere else (QuickMenu.WithoutFocusFrontChanged).
        private bool _quickWithoutFocus;
        private IntPtr _quickFocusKeeper;
        // Counts openings and closings, so a check or message from an earlier one does nothing.
        private int _quickGeneration;
        private bool _quickForegroundWatched;
        // Until then (Environment.TickCount64) the sidebar keeps its place without the focus: see HoldQuickFocus.
        private long _quickFocusHeldUntil;

        /// <summary>
        /// For this long the sidebar neither fails its check for the focus nor closes for having lost it: something
        /// known has taken the focus and is on its way out (Game Bar, opened by Windows with the same swipe from the
        /// left edge that opened the sidebar, while MainWindow closes it).
        /// </summary>
        public void HoldQuickFocus(int ms) => _quickFocusHeldUntil = Math.Max(_quickFocusHeldUntil, Environment.TickCount64 + ms);

        /// <summary>Ask for the focus again for the open sidebar (what took it has gone).</summary>
        public void RetakeQuickFocus()
        {
            if (!QuickOpen || _quickWindow is not { } window) return;
            LaunchMonitor.BringToFront(window.Handle);
            bool front = GameSession.IsForeground(window.Handle) || App.TakeForeground(window.Handle, keepOnTop: true);
            DebugLogger.Log($"[QuickMenu] focus asked for again: in front={front}");
            if (!front) return;
            _quickFocused = true;
            _quickWithoutFocus = false;
            GameMenuOverlay.Focus(FocusState.Programmatic);
            RefreshPresentation();
        }
        /// <summary>
        /// The sidebar leaving: a still picture of it in the window, sliding away after the menu has closed
        /// (HideQuickMenuWindow). Null when nothing is leaving; replaced or dropped, a late end of the slide does nothing.
        /// </summary>
        private Grid? _quickLeaving;
        /// <summary>Where the Full menu row goes, above the clock and the hints (BuildSidebarFrame).</summary>
        private Grid? _quickFullMenuHost;

        /// <summary>The network, battery and time at the screen's top right while the card is open beside a game or app.</summary>
        private QuickStatusStrip? _quickStatus;
        /// <summary>The strip shows for this opening: the card's foot leaves out its own clock and battery (BuildSidebarFrame).</summary>
        private bool _quickStatusShown;

        // A hand-back of the focus waiting for the controller's buttons to be let go (CloseQuickMenu): the window the menu
        // was over (zero: none waiting), since when, and the timer that looks.
        private IntPtr _quickHandBackTo;
        private long _quickHandBackSince;
        private DispatcherQueueTimer? _quickHandBackTimer;
        /// <summary>
        /// The sidebar has left, and its window, showing nothing, is still up only to keep the focus for a waiting hand-back;
        /// it hides once that is done.
        /// </summary>
        private bool _quickWindowWaits;

        /// <summary>How long after taking the focus the sidebar checks that it really is in front.</summary>
        private const int QuickFocusCheckMs = 200;
        /// <summary>How long the Full menu row waits for the game to be in front again before the full menu opens over it.</summary>
        private const int QuickHandOverMs = 500;

        /// <summary>The quick menu is open.</summary>
        public bool QuickOpen => _menuOpen && _menuInQuickWindow;

        /// <summary>The open card's window goes back above the topmost windows (the loading screen raised again under it).</summary>
        public void KeepQuickOnTop()
        {
            if (QuickOpen && _quickWindow is { } window) window.ReturnOnTop();
        }

        /// <summary>The Full menu row (Y) asks for the full in-game menu over this game, in front of it.</summary>
        public event Action<Game, IntPtr>? FullMenuRequested;

        /// <summary>
        /// The sidebar could not take the focus and has closed: the game (null: not a library game) and window it was
        /// over, for MainWindow's fallback (QuickMenu.FocusRefused: the full menu over a recognised game).
        /// </summary>
        public event Action<Game?, IntPtr>? QuickMenuFailed;

        /// <summary>The card shows its Command Center tab (the Performance tab): the quick tiles, two across.</summary>
        private bool CardTilesShown => _menuCard && _model.Tab == MenuTab.Performance;

        /// <summary>
        /// Open the quick menu over <paramref name="target"/> (the window in front), <paramref name="game"/> being the
        /// library game it belongs to, if any. False when it can't open now (another menu, the tour's preview, or the
        /// window failed): the caller falls back. Taking the focus is checked a moment later; if it didn't hold, the
        /// sidebar closes and <see cref="QuickMenuFailed"/> says so.
        /// </summary>
        public bool OpenQuickMenu(IntPtr target, Game? game)
        {
            if (_menuOpen || _tourMenuShowing) return false;
            // A panel left open in Scarlett's window (Settings) stays as it is: the card is opened over it
            // (OpenOverPanels), so it has the presses ahead of it until it closes.
            string under = UnderCardName();
            try
            {
                var (display, pixelsPerUnit, _) = GameSurfaceWindow.Measure(target);
                _menuSidebarWidth = QuickMenu.SidebarWidth(pixelsPerUnit > 0 ? display.Width / pixelsPerUnit : double.NaN, SidebarMinWidth, SidebarMaxWidth);
                if (_quickWindow == null)
                {
                    _quickWindow = new GameSurfaceWindow(activating: true);
                    _quickWindow.Deactivated += OnQuickWindowDeactivated;
                    GameSurfaceWindow.DisplayChanged += OnQuickDisplayChanged;
                }
                WireMenuKeys();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickMenu] its window is unavailable: {ex.Message}");
                return false;
            }
            // Opened again while the last one's window still keeps the focus for the game: this one takes it over.
            DropQuickHandBack("opened again", reopening: true);

            _menuGame = game;
            _menuHwnd = target;
            // Over something that isn't a library game: a library app is what is in front, named and closed as a game is
            // (not suspended); anything else is named by its program.
            _menuApp = game == null ? QuickMenuAppIn(target) : null;
            _menuProgramName = game == null && _menuApp == null ? DesktopControlsService.ProgramName(target) : null;
            // In desktop mode (Scarlett's window hidden): Back to Scarlett in Home's place, no Full menu row (the full menu
            // needs Scarlett's window), and the bare desktop named so in the header.
            bool desktop = _host.InDesktopMode;
            _menuDesktopHeader = DesktopModeRules.HeaderIsDesktop(game != null || _menuApp != null, DesktopMode.IsBareDesktop(target), desktop, _menuProgramName != null);
            _quickClosed.Clear();
            _menuPaused = false;
            _menuAllowFreeze = false;
            _model.OpenQuick((game ?? _menuApp)?.Key ?? "", QuickMenu.OffersFullMenu(game != null, SettingsStore.Data.InGameMenu) && DesktopModeRules.FullMenuAllowed(desktop),
                app: game == null && _menuApp != null, desktop: desktop);
            _menuClose = "";
            _menuState = null;
            _homeMenuClosing = null;
            _menuInShell = false;
            _menuSeeThrough = false;
            _menuOpenId++;
            _menuPressedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _quickFocused = false;
            _quickWithoutFocus = false;
            _quickFocusKeeper = IntPtr.Zero;
            int generation = ++_quickGeneration;
            _menuOpen = true;
            _host.OpenOverPanels(this);
            if (under.Length > 0) DebugLogger.Log($"[QuickMenu] Scarlett has {under} open; it stays open under the card");
            // The game beside the card keeps every core busy: the card's drawing goes ahead of it while it is on screen.
            UiPriority.BesideGame(true);
            var window = _quickWindow;
            // Before the focus moves: what the player is playing stays the game beside the sidebar throughout.
            GameSession.SetQuickMenu(window.Handle, target);
            GameControllerMapping.MenuContextChanged();
            try
            {
                // Before the card is built: its foot leaves out the clock and battery the strip shows.
                _quickStatusShown = ShowQuickStatus(target);
                string phases = $"status {MenuElapsed}";
                BuildGameMenu(shown: true);
                phases += $", built {MenuElapsed}";
                // The full menu's windows may still hold the overlay from the last time over a game.
                ClearMenuWindows();
                GameMenuOverlay.Background = Paint(Palette.Clear);
                TakeBackLeavingWindow(window);
                // The sidebar is built away to the left and transparent, so the window's first frame shows nothing of it.
                window.Content = GameMenuOverlay;
                var bounds = window.ShowSidebar(target, QuickWindowWidth);
                phases += $", shown {MenuElapsed}";
                OverlayService.SetSidebarInset(bounds.Width);
                SlideQuickSidebarIn(generation);
                // Asked for plainly first: TakeForeground taps Alt to be allowed the focus, and that tap reaches the game
                // or app in front, so it is kept for when Windows refuses the plain request.
                LaunchMonitor.BringToFront(window.Handle);
                bool front = GameSession.IsForeground(window.Handle) || App.TakeForeground(window.Handle, keepOnTop: true);
                phases += $", focus {MenuElapsed}";
                GameMenuOverlay.Focus(FocusState.Programmatic);
                RefreshPresentation();
                _menuTimer ??= CreateMenuTimer();
                _menuTimer.Start();
                RefreshMenuState();
                if (!_quickForegroundWatched)
                {
                    ForegroundMonitor.Changed += OnQuickForegroundChanged;
                    _quickForegroundWatched = true;
                }
                UiSound.Play(ElementSoundKind.Show);
                DebugLogger.Log($"[QuickMenu] opened over {(game?.Name ?? (_menuApp != null ? $"the app {_menuApp.Name}" : "a window outside the library"))} (0x{target.ToInt64():X}): "
                    + $"{bounds.Width}x{bounds.Height} px at {bounds.X},{bounds.Y}, {_menuSidebarWidth:0} units wide, in front at once={front}, {MenuElapsed} ({phases})");
                _ = CheckQuickFocusAsync(generation, front);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickMenu] opening failed: {ex}");
                HideGameMenu(atOnce: true); // the caller falls back: nothing of this one stays on screen over it
                return false;
            }
        }

        /// <summary>
        /// Shortly after opening: is the sidebar really in front? Windows can refuse a window the focus (an elevated
        /// window in front, which Scarlett may not take it from; Game Bar's closed frame), or another app takes it back.
        /// Over a recognised game (in-game menu on) the game would go on reading the controller under a menu that also
        /// reads it, so the sidebar closes and MainWindow opens the full menu, which freezes it. Anywhere else the sidebar
        /// stays open without the focus (QuickMenu.FocusRefused): the controller reaches it in the background as it
        /// always does, and a touch on it gives it the focus.
        /// </summary>
        private async Task CheckQuickFocusAsync(int generation, bool frontAtOnce)
        {
            await Task.Delay(QuickFocusCheckMs);
            if (generation != _quickGeneration || !QuickOpen || _quickWindow is not { } window) return;
            // Held (HoldQuickFocus): look once the hold is over, asking for the focus again first if it went.
            while (!GameSession.IsForeground(window.Handle) && _quickFocusHeldUntil - Environment.TickCount64 is > 0 and var held)
            {
                await Task.Delay((int)Math.Min(held, 5000) + 50);
                if (generation != _quickGeneration || !QuickOpen || !ReferenceEquals(_quickWindow, window)) return;
                if (_quickFocusHeldUntil > Environment.TickCount64 || GameSession.IsForeground(window.Handle)) continue;
                RetakeQuickFocus();
                await Task.Delay(100);
                if (generation != _quickGeneration || !QuickOpen || !ReferenceEquals(_quickWindow, window)) return;
            }
            bool front = GameSession.IsForeground(window.Handle);
            DebugLogger.Log($"[QuickMenu] focus after {QuickFocusCheckMs} ms: in front={front} (at once={frontAtOnce}, "
                + $"foreground 0x{LaunchMonitor.Foreground.ToInt64():X}, pid {GameSession.ActualForegroundProcessId})");
            if (front)
            {
                _quickFocused = true;
                RefreshPresentation();
                return;
            }
            var game = _menuGame;
            var over = _menuHwnd;
            bool inGameMenu = SettingsStore.Data.InGameMenu && DesktopModeRules.FullMenuAllowed(_host.InDesktopMode);
            if (QuickMenu.FocusRefused(game != null, inGameMenu) == QuickMenuStep.WithoutFocus)
            {
                _quickWithoutFocus = true;
                _quickFocusKeeper = LaunchMonitor.Foreground;
                DebugLogger.Log($"[QuickMenu] could not take the focus (kept by 0x{_quickFocusKeeper.ToInt64():X}, {MenuFront.ProgramOf(_quickFocusKeeper) ?? "unknown"}): "
                    + "staying open without it, the controller read in the background");
                RefreshPresentation();
                return;
            }
            DebugLogger.Log("[QuickMenu] could not take the focus: closing it for the full menu");
            HideGameMenu(atOnce: true); // the full menu opens now, with nothing of this one over it
            QuickMenuFailed?.Invoke(game, over);
        }

        // WM_ACTIVATE (inactive) arrives inside the window's message: look once it has returned.
        private void OnQuickWindowDeactivated()
        {
            int generation = _quickGeneration;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation == _quickGeneration) QuickMenuLostFocus("deactivated");
            });
        }

        private void OnQuickForegroundChanged()
        {
            if (QuickOpen) QuickMenuLostFocus("foreground changed");
        }

        /// <summary>
        /// Something else has the focus (the Start menu, a notification, another app, the game clicked): the sidebar closes
        /// and leaves the focus where it went. True when it closed. Not before its own focus was confirmed, and not while
        /// Windows has nothing in front for a moment, mid-switch. Open without the focus, it closes once the focus moves
        /// on from the window that kept it, and goes on as usual once it has the focus itself (QuickMenu.WithoutFocusFrontChanged).
        /// </summary>
        private bool QuickMenuLostFocus(string why)
        {
            if (!QuickOpen || _quickWindow is not { } window || _menuResuming) return false;
            if (_quickWithoutFocus)
            {
                var now = LaunchMonitor.Foreground;
                switch (QuickMenu.WithoutFocusFrontChanged(now == window.Handle, now == IntPtr.Zero, now == _quickFocusKeeper))
                {
                    case QuickWithoutFocus.Focused:
                        _quickWithoutFocus = false;
                        _quickFocused = true;
                        GameMenuOverlay.Focus(FocusState.Programmatic);
                        RefreshPresentation();
                        DebugLogger.Log("[QuickMenu] has the focus now (it was open without it)");
                        return false;
                    case QuickWithoutFocus.Closes:
                        DebugLogger.Log($"[QuickMenu] open without the focus, which went on ({why}) to 0x{now.ToInt64():X} (pid {GameSession.ActualForegroundProcessId}): closing");
                        CloseQuickMenu("focus went elsewhere", giveBack: false);
                        return true;
                    default:
                        return false;
                }
            }
            if (!_quickFocused) return false;
            if (Environment.TickCount64 < _quickFocusHeldUntil) return false;
            var front = LaunchMonitor.Foreground;
            if (front == IntPtr.Zero || front == window.Handle) return false;
            DebugLogger.Log($"[QuickMenu] lost the focus ({why}) to 0x{front.ToInt64():X} (pid {GameSession.ActualForegroundProcessId}): closing");
            CloseQuickMenu("focus lost", giveBack: false);
            return true;
        }

        /// <summary>
        /// Close the quick menu (B, the button again, focus lost…). With <paramref name="giveBack"/>, the window it opened
        /// over gets the focus again, if the sidebar had it and that window is still there; otherwise the focus stays
        /// wherever it is. The menu closes at once either way; the sidebar then slides away, or with
        /// <paramref name="atOnce"/> its window is hidden at once. Closed by a controller button (B, A on Resume, the
        /// button that opens it, a hold) that is still down, the focus goes back only once every button is let go
        /// (QuickMenu.FocusBack): the game would otherwise read that button as pressed the moment it is in front, or see
        /// it let go. The sidebar's window keeps the focus meanwhile (HandBackWhenLetGo).
        /// </summary>
        public void CloseQuickMenu(string why, bool giveBack, bool atOnce = false)
        {
            if (!QuickOpen) return;
            var over = _menuHwnd;
            bool hadFocus = _quickWindow != null && GameSession.IsForeground(_quickWindow.Handle);
            bool back = giveBack && hadFocus && over != IntPtr.Zero && LaunchMonitor.IsAlive(over);
            var focus = QuickMenu.FocusBack(back, back && QuickButtonsDown(), atOnce);
            DebugLogger.Log($"[QuickMenu] closing ({why}); focus back to 0x{over.ToInt64():X}: "
                + focus switch { QuickFocusBack.Now => "now", QuickFocusBack.Wait => "once the controller's buttons are let go", _ => "no" });
            if (focus == QuickFocusBack.Wait)
            {
                // Set before the menu closes: the window and the focus seam are kept for it (ReleaseQuickMenu, LeaveQuickMenuAsync).
                _quickHandBackTo = over;
                _quickHandBackSince = Environment.TickCount64;
                HideGameMenu(atOnce);
                HandBackWhenLetGo();
                UiSound.Play(ElementSoundKind.Hide);
                return;
            }
            bool now = focus == QuickFocusBack.Now;
            // While the sidebar still has the focus, Windows lets Scarlett hand it on; once it is hidden it may not.
            if (now) LaunchMonitor.BringToFront(over);
            HideGameMenu(atOnce);
            if (now && !GameSession.IsForeground(over))
            {
                LaunchMonitor.BringToFront(over);
                DebugLogger.Log($"[QuickMenu] focus back after closing: {GameSession.IsForeground(over)}");
            }
            UiSound.Play(ElementSoundKind.Hide);
        }

        /// <summary>
        /// A controller button is down as a game would read it: any pad's through XInput and a PlayStation pad's
        /// (ControllerInput.IsAnyButtonDown), the Xbox button, and the controller's raw reports where those are read (a
        /// Legion Go 2 whose XInput reads nothing after a sleep: ControllerInput's stand-in).
        /// </summary>
        private static bool QuickButtonsDown() =>
            ControllerInput.IsAnyButtonDown() || ControllerInput.IsXboxButtonDown() || BackgroundGamepad.Current.Buttons != 0;

        /// <summary>
        /// Look every few milliseconds (QuickMenu.HandBackPollMs) for the controller's buttons to be let go, then give the
        /// focus back (QuickMenu.HandBackNow: at most after about a second, whatever is held).
        /// </summary>
        private void HandBackWhenLetGo()
        {
            if (_quickHandBackTimer == null)
            {
                _quickHandBackTimer = DispatcherQueue.CreateTimer();
                var timer = _quickHandBackTimer;
                _host.Lifetime.Defer(timer.Stop, "Quick access's hand-back timer");
                _quickHandBackTimer.Interval = TimeSpan.FromMilliseconds(QuickMenu.HandBackPollMs);
                _quickHandBackTimer.IsRepeating = true;
                _quickHandBackTimer.Tick += (_, _) => HandBackTick();
            }
            _quickHandBackTimer.Start();
        }

        private void HandBackTick()
        {
            if (_quickHandBackTo == IntPtr.Zero)
            {
                _quickHandBackTimer?.Stop();
                return;
            }
            // A menu opened meanwhile that didn't say so (each opening drops it first): it has the focus to decide.
            if (_menuOpen)
            {
                DropQuickHandBack("a menu is open", reopening: QuickOpen);
                return;
            }
            long waited = Environment.TickCount64 - _quickHandBackSince;
            bool down = QuickButtonsDown();
            if (!QuickMenu.HandBackNow(down, waited)) return;
            FinishQuickHandBack(down ? $"with a button still down after {waited} ms" : $"after buttons let go: {waited} ms", hideWindow: true);
        }

        /// <summary>
        /// The waiting hand-back goes ahead now: the window the menu was over gets the focus, if the sidebar's window
        /// still has it (whatever took it meanwhile keeps it), and the focus seam lets go. With <paramref name="hideWindow"/>,
        /// a window that stayed up only for this hides once the focus has gone.
        /// </summary>
        private void FinishQuickHandBack(string how, bool hideWindow)
        {
            var over = _quickHandBackTo;
            if (over == IntPtr.Zero) return;
            _quickHandBackTo = IntPtr.Zero;
            _quickHandBackTimer?.Stop();
            bool kept = _quickWindow != null && GameSession.IsForeground(_quickWindow.Handle);
            bool alive = LaunchMonitor.IsAlive(over);
            if (kept && alive) LaunchMonitor.BringToFront(over);
            if (!QuickOpen) GameSession.SetQuickMenu(IntPtr.Zero, IntPtr.Zero);
            if (hideWindow && _quickWindowWaits) HideQuickWindowNow();
            if (kept && alive && !GameSession.IsForeground(over)) LaunchMonitor.BringToFront(over);
            DebugLogger.Log($"[QuickMenu] focus back {how}: in front={GameSession.IsForeground(over)}"
                + (kept ? "" : alive ? " (something else had taken the focus: left there)" : " (its window has gone)"));
        }

        /// <summary>
        /// A menu opens while a hand-back waits: the hand-back is dropped and the focus stays for the menu. Opened again
        /// (<paramref name="reopening"/>), the quick menu takes the window and the focus seam over as they are; another
        /// menu (the full one, the one over Home) puts the focus where it wants it, and the window kept for the game goes
        /// once that opening is done.
        /// </summary>
        private void DropQuickHandBack(string why, bool reopening)
        {
            if (_quickHandBackTo == IntPtr.Zero) return;
            _quickHandBackTo = IntPtr.Zero;
            _quickHandBackTimer?.Stop();
            DebugLogger.Log($"[QuickMenu] focus back dropped after {Environment.TickCount64 - _quickHandBackSince} ms: {why}");
            if (reopening) return;
            GameSession.SetQuickMenu(IntPtr.Zero, IntPtr.Zero);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_quickWindowWaits && !QuickOpen) HideQuickWindowNow();
            });
        }

        /// <summary>
        /// The status strip at the screen's top right, over <paramref name="target"/>'s display, in the card's look and
        /// fading in as the card slides in. False when it isn't shown (the card's foot then keeps its clock).
        /// </summary>
        private bool ShowQuickStatus(IntPtr target)
        {
            _quickStatus ??= new QuickStatusStrip(DispatcherQueue, Palette.Alpha(Palette.Surface, SidebarQuickAlpha),
                Palette.LightAt(Theming.Opacity.Subtle), Shape.CornerXXL, QuickCardMargin);
            return _quickStatus.Show(target, SidebarSlide);
        }

        /// <summary>
        /// The state side of closing, first in HideGameMenu: the checks and messages of this opening do nothing from now
        /// on, the foreground watch and the foreground seam let go (the game is what the player plays again).
        /// </summary>
        private void ReleaseQuickMenu()
        {
            _quickGeneration++;
            _quickFocused = false;
            _quickWithoutFocus = false;
            _quickFocusKeeper = IntPtr.Zero;
            if (_quickForegroundWatched)
            {
                ForegroundMonitor.Changed -= OnQuickForegroundChanged;
                _quickForegroundWatched = false;
            }
            // Kept while a hand-back waits (CloseQuickMenu): the sidebar's window still has the focus, and the game beside it
            // is still what the player plays (the overlay, power, a new opening over it: MainWindow.OpenQuickMenu).
            if (_quickHandBackTo == IntPtr.Zero) GameSession.SetQuickMenu(IntPtr.Zero, IntPtr.Zero);
            _quickFullMenuHost = null;
            _quickStatusShown = false;
        }

        /// <summary>
        /// The window side of closing, last in HideGameMenu (the menu has let go of everything else): the sidebar's
        /// visuals leave the menu's overlay for a host of their own in the window, which slides them away and then hides
        /// (LeaveQuickMenuAsync). A still picture: nothing of the menu points into it any more, it takes no presses, and
        /// the window neither takes the focus nor reports losing it meanwhile. With <paramref name="atOnce"/>, hidden now.
        /// </summary>
        private void HideQuickMenuWindow(bool atOnce)
        {
            if (_quickWindow is not { } window) return;
            var visuals = _menuVisuals;
            var panel = _menuSidebar;
            if (atOnce || visuals == null || panel == null || !GameMenuOverlay.Children.Contains(visuals))
            {
                // Nothing to slide away, but a hand-back waits for the controller: the window stays up, empty, keeping the
                // focus until it is done.
                if (!atOnce && _quickHandBackTo != IntPtr.Zero)
                {
                    _quickStatus?.Leave(SidebarLeave);
                    window.Leaving = true;
                    window.Content = null;
                    _quickWindowWaits = true;
                    return;
                }
                HideQuickWindowNow();
                return;
            }
            GameMenuOverlay.Children.Remove(visuals);
            var leaving = new Grid { IsHitTestVisible = false };
            leaving.Children.Add(visuals);
            _quickLeaving = leaving;
            window.Leaving = true;
            window.Content = leaving;
            ForgetMenuPicture();
            SidebarMotion(panel, SidebarLeave, fade: true);
            SidebarAway(panel, panel.Width + panel.Margin.Left, fade: true); // its width and the card's margin: out of sight
            _quickStatus?.Leave(SidebarLeave);
            // Closed while Command Center's board was edited: the panel beside the card leaves with it.
            if (_boardPanel is { } edit)
            {
                SidebarMotion(edit, SidebarLeave, fade: true);
                SidebarAway(edit, edit.Width + edit.Margin.Left, fade: true);
            }
            _ = LeaveQuickMenuAsync(leaving);
        }

        /// <summary>
        /// Once the sidebar has slid away, its window hides, unless Quick access opened again meanwhile, or a hand-back
        /// still waits for the controller (CloseQuickMenu): then it stays up, showing nothing, and keeps the focus until
        /// that is done (FinishQuickHandBack hides it).
        /// </summary>
        private async Task LeaveQuickMenuAsync(Grid leaving)
        {
            await Task.Delay(SidebarLeave);
            if (_quickLeaving != leaving) return;
            if (_quickHandBackTo != IntPtr.Zero)
            {
                _quickWindowWaits = true;
                return;
            }
            HideQuickWindowNow();
        }

        /// <summary>
        /// The quick menu's window hidden and emptied now, a leaving sidebar with it, and the performance overlay back at
        /// the screen's edge (only now: it would otherwise jump under a sidebar still on screen).
        /// </summary>
        private void HideQuickWindowNow()
        {
            // A hand-back still waiting goes first, while the window still has the focus to hand on.
            FinishQuickHandBack("as its window went", hideWindow: false);
            _quickLeaving = null;
            _quickWindowWaits = false;
            _quickStatus?.Hide();
            OverlayService.SetSidebarInset(0);
            UiPriority.BesideGame(false); // nothing of the card is on screen any more
            if (_quickWindow == null) return;
            _quickWindow.Hide();
            _quickWindow.Content = null;
        }

        /// <summary>
        /// Opening while the last sidebar is still leaving: that picture is dropped (the new content replaces it in the
        /// same window, which stays shown) and the window is in use again.
        /// </summary>
        private void TakeBackLeavingWindow(GameSurfaceWindow window)
        {
            if (_quickLeaving != null) DebugLogger.Log("[QuickMenu] opened again while the last one was leaving");
            _quickLeaving = null;
            _quickWindowWaits = false;
            window.Leaving = false;
        }

        /// <summary>
        /// Quick access's panel slides and fades in once it is in its window's tree and that has had a moment to draw it
        /// where it waits, so the window never shows it in place before the slide. Input does not wait for it.
        /// </summary>
        private void SlideQuickSidebarIn(int generation)
        {
            if (_menuSidebar is not { } panel) return;
            // At normal priority once laid out: at low, beside a busy game, the slide waited behind everything else queued.
            void Start() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (generation != _quickGeneration || !ReferenceEquals(panel, _menuSidebar)) return;
                SidebarIn(panel);
                DebugLogger.Log($"[QuickMenu] laid out and sliding in, {MenuElapsed}");
            });
            if (panel.IsLoaded)
            {
                Start();
                return;
            }
            RoutedEventHandler? loaded = null;
            loaded = (_, _) =>
            {
                panel.Loaded -= loaded;
                Start();
            };
            panel.Loaded += loaded;
        }

        /// <summary>
        /// The leaving sidebar lets go of what the menu's fields held of it (HideGameMenu lets go of the rest), so nothing
        /// of the closed menu updates it as it leaves. The next opening builds them all again.
        /// </summary>
        private void ForgetMenuPicture()
        {
            _menuBody = null;
            _menuStatus = null;
            _menuList = null;
            _menuLiveStatus = null;
            _menuCloseHint = null;
            _menuCloseHintLabel = null;
            _menuPowerHint = null;
            _menuPauseIcon = null;
            _menuPauseLabel = null;
            _menuHintsNormal = _menuHintsGrab = null;
            _cardHintsNormal = _cardHintsBoard = _cardHintsEdit = _cardHintsPanel = null;
            _cardHintsHost = null;
            _menuGrabbed = null;
            _menuTabMarks.Clear();
            _menuReadouts.Clear();
            _menuSheets.Clear();
            _tabIcons.Clear();
            _tabDotCanvas = null;
            _tabDotEdges = null;
            _tabDotIndex = -1;
        }

        /// <summary>A display mode change while the sidebar is leaving: its window, sized for the old mode, goes at once.</summary>
        private void OnQuickDisplayChanged()
        {
            if (_quickLeaving != null) HideQuickWindowNow();
        }

        /// <summary>Scarlett is closing: the quick menu's window goes (CloseGameMenuWindow has closed the menu already, at once).</summary>
        private void DisposeQuickWindow()
        {
            DropQuickHandBack("Scarlett is closing", reopening: true); // nothing is left to hand on from
            _quickHandBackTimer?.Stop();
            _quickWindowWaits = false;
            _quickStatus?.Dispose();
            _quickStatus = null;
            _quickLeaving = null;
            if (_quickWindow != null) GameSurfaceWindow.DisplayChanged -= OnQuickDisplayChanged;
            _quickWindow?.Dispose();
            _quickWindow = null;
        }

        /// <summary>Put the sidebar back at the left of the game's display, as wide as it should be there (after a display mode change).</summary>
        private void PlaceQuickMenu()
        {
            if (!QuickOpen || _quickWindow == null) return;
            try
            {
                var (display, pixelsPerUnit, _) = GameSurfaceWindow.Measure(_menuHwnd);
                double width = QuickMenu.SidebarWidth(pixelsPerUnit > 0 ? display.Width / pixelsPerUnit : double.NaN, SidebarMinWidth, SidebarMaxWidth);
                if (Math.Abs(width - _menuSidebarWidth) > 0.5)
                {
                    _menuSidebarWidth = width;
                    if (_menuSidebar != null) _menuSidebar.Width = width;
                    FitMenuList();
                }
                var bounds = _quickWindow.ShowSidebar(_menuHwnd, QuickWindowWidth);
                OverlayService.SetSidebarInset(bounds.Width);
                _quickStatus?.Place();
                DebugLogger.Log($"[QuickMenu] placed again: {bounds.Width}x{bounds.Height} px at {bounds.X},{bounds.Y}");
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickMenu] could not place it again: {ex.Message}"); }
        }

        /// <summary>
        /// The Full menu row (Y): the sidebar closes, the game gets the focus back, and once it is in front (or after
        /// about half a second) MainWindow opens the full in-game menu over it, which pauses it as usual.
        /// </summary>
        private async void QuickMenuFullMenu()
        {
            if (!QuickOpen || !_model.OffersFullMenu || _menuGame is not { } game) return;
            var over = _menuHwnd;
            if (!LaunchMonitor.IsAlive(over)) over = GameSession.MainWindow(game);
            // At once: the full menu may open within the slide, and it may take a copy of the screen for its backdrop
            // (MenuBackdrop.Capture), which would have the leaving sidebar in it.
            CloseQuickMenu("full menu", giveBack: true, atOnce: true);
            if (over == IntPtr.Zero)
            {
                DebugLogger.Log($"[QuickMenu] full menu: {game.Name} has no window any more");
                return;
            }
            LaunchMonitor.BringToFront(over);
            int waited = 0;
            while (!GameSession.IsForeground(over) && waited < QuickHandOverMs)
            {
                await Task.Delay(50);
                waited += 50;
            }
            DebugLogger.Log($"[QuickMenu] full menu for {game.Name}: game in front={GameSession.IsForeground(over)} after {waited} ms");
            FullMenuRequested?.Invoke(game, over);
        }

        /// <summary>
        /// Home from Quick access (its Game tab's Home tile, and rows that open one of Scarlett's pages): Scarlett comes to
        /// the front first, while the sidebar still has the focus to hand on, and the game keeps running behind it.
        /// </summary>
        private void QuickMenuGoHome()
        {
            // In desktop mode Home is Back to Scarlett.
            if (BackToScarlettFirst(DesktopCardAction.OpenScarlettPage, null)) return;
            DebugLogger.Log("[QuickMenu] going Home; the game keeps running");
            LaunchMonitor.BringToFront(App.MainHwnd);
            ReturnHomeFromGameMenu();
        }

        /// <summary>
        /// One of Scarlett's pages from the card beside a game or app (Settings, a controller map, the living room's quick
        /// settings; OpenFromMenu): Scarlett comes to the front first, while the card still has the focus to hand on, at
        /// Home with the page opened on top, and the game or app keeps running. Once the page closes (B at its top level,
        /// or closed), the game or app is put back in front if it is still there (ReturnAfterCardPage); if it is gone,
        /// Scarlett stays at Home as before.
        /// </summary>
        private void QuickMenuOpenPage(Action open)
        {
            var over = _menuHwnd;
            var front = _menuGame ?? _menuApp;
            string name = front?.Name ?? _menuProgramName ?? "the window in front";
            DebugLogger.Log($"[QuickMenu] opening one of Scarlett's pages; {name} keeps running");
            LaunchMonitor.BringToFront(App.MainHwnd);
            ReturnHomeFromGameMenu();
            open();
            if (_host.TopPanel is not PadPanel page)
            {
                DebugLogger.Log("[QuickMenu] the page did not open: Scarlett is at Home");
                return;
            }
            DebugLogger.Log($"[QuickMenu] {PanelName(page)} open in Scarlett (in front={GameSession.IsForeground(App.MainHwnd)}); closing it goes back to {name}");
            void Closed()
            {
                page.Closed -= Closed;
                // Once the press that closed it is done: whatever it opened in its place (the game page, another panel) counts.
                DispatcherQueue.TryEnqueue(() => ReturnAfterCardPage(PanelName(page), over, front, name));
            }
            page.Closed += Closed;
        }

        /// <summary>
        /// A page opened from the card beside a game or app has closed (OpenNowRules.AfterCardPage): with Scarlett still in
        /// front and nothing else of it open, the window the card was beside comes back to the front (or, for a library
        /// game or app whose window has changed, its window now), as Home's Return to game brings it; if it is gone,
        /// Scarlett stays at Home. No timer: the page's own closing asks once.
        /// </summary>
        private void ReturnAfterCardPage(string page, IntPtr over, Game? front, string name)
        {
            bool inFront = GameSession.IsForeground(App.MainHwnd);
            bool busy = _menuOpen || _host.TopPanel != null || _host.PageOrMenuOpen || _host.Launching;
            var window = IntPtr.Zero;
            if (inFront && !busy)
                window = LaunchMonitor.IsAlive(over) ? over : front != null ? GameSession.MainWindow(front) : IntPtr.Zero;
            switch (OpenNowRules.AfterCardPage(inFront, busy, window != IntPtr.Zero))
            {
                case CardPageReturn.BackToWindow:
                    DebugLogger.Log($"[QuickMenu] {page} closed: back to {name} (0x{window.ToInt64():X})");
                    LaunchMonitor.BringToFront(window);
                    break;
                case CardPageReturn.Home:
                    DebugLogger.Log($"[QuickMenu] {page} closed: {name} is gone, staying at Home");
                    break;
                default:
                    DebugLogger.Log($"[QuickMenu] {page} closed: staying in Scarlett (in front={inFront}, something else open={busy})");
                    break;
            }
        }

        /// <summary>A panel's name for the log: its title.</summary>
        private static string PanelName(PadPanel panel) => panel.Title is { Length: > 0 } title ? title : "a panel";

        /// <summary>What of Scarlett's is open under the card (the top panel's name), for the log; empty when no panel is.</summary>
        private string UnderCardName() => _host.TopPanel is PadPanel panel ? PanelName(panel) : "";

        /// <summary>A controller map from the menu: over Home and the full menu it opens on top; the quick menu goes Home first (it is too narrow).</summary>
        private void MenuOpenControllerMap(Game? game, bool inGames = false)
        {
            if (_menuInQuickWindow) OpenFromMenu(() => OpenControllerMap(game, inGames));
            else OpenControllerMap(game, inGames);
        }

        /// <summary>The quick menu's frame: the card, in its own window beside the game or app.</summary>
        private void BuildQuickSidebar(Grid visuals) => BuildSidebarFrame(visuals);

        /// <summary>A tab's heading part on the card, in the cards' heading style (BuildMenuSettings).</summary>
        private static TextBlock QuickTabHeading(string title) => new()
        {
            Text = title.ToUpperInvariant(), FontSize = TypeRamp.Label, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing,
            Foreground = Paint(MenuMuted), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(Shape.RadiusSmall, 0, 0, 0),
        };

        /// <summary>
        /// The card's foot part: clock and battery (<paramref name="status"/>, ApplyMenuState fills them
        /// in) on the left, the button hints on the right. Beside a game the status strip at the screen's top right shows
        /// them instead, and the foot leaves them out (BuildSidebarFrame).
        /// </summary>
        private static FrameworkElement QuickSidebarFoot(TextBlock status, FrameworkElement hints)
        {
            var foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition());
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            status.Margin = new Thickness(6, 0, 6, 0);
            status.FontSize = TypeRamp.BodySmall;
            status.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(status);
            hints.Margin = new Thickness(0);
            hints.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(hints, 1);
            foot.Children.Add(hints);
            // A hairline over it: the tab's rows scroll under the foot's edge, not into the clock and the hints. The layout
            // sets it apart from what is above it (quickaccess.json).
            return new Border
            {
                Padding = new Thickness(0, 12, 0, 0), Child = foot,
                BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Hairline)), BorderThickness = new Thickness(0, 1, 0, 0),
            };
        }

        /// <summary>The Full menu row at the foot of every tab, where it is offered: last in the focus order, and Y from anywhere.</summary>
        private void AddQuickFullMenuRow()
        {
            if (_quickFullMenuHost == null) return;
            _quickFullMenuHost.Children.Clear();
            // Not while Command Center's board is edited: Y sizes a tile then, and the edit has its own buttons.
            if (!_model.OffersFullMenu || (_model.Editing && CardTilesShown)) return;
            var glyph = PadPanel.Glyph("Y");
            glyph.VerticalAlignment = VerticalAlignment.Center;
            var row = QuickActionRow(glyph, L10n.Get("QuickMenuFullMenu"), out var name);
            row.Margin = new Thickness(0, 8, 0, 0);
            _quickFullMenuHost.Children.Add(row);
            AddItem(row, int.MaxValue, 0, () => _model.Run(GameMenuViewModel.FullMenu)).Fit(name).Title = L10n.Get("QuickMenuFullMenu");
        }
    }
}
