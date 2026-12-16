using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The loading screen's elements in ShellPage.xaml: the game page's overlay it lifts into a window of its own over the
    /// game, the root it comes from, and the stages and prompts inside the page's GpLaunch.
    /// </summary>
    internal sealed class LaunchParts
    {
        public required Grid Root, GamePageOverlay;
        public required TextBlock GpStageText;
        public required ProgressBar GpStageBar;
        public required Border GpPromptCard;
        public required TextBlock GpPromptOwner, GpPromptTitle, GpPromptText;
        public required StackPanel GpPromptButtons;
        public required TextBlock GpHint;
    }

    /// <summary>
    /// Launching from the game page: the page becomes the loading screen, kept on top of everything until the game's own
    /// window is up, then the screen is handed over. The view for <see cref="LaunchViewModel"/>. It sits behind the game
    /// page rather than on the surface stack: the page is the loading screen, and hands it its presses (through
    /// <see cref="IShellHost.LoadingScreenInput"/>) while it is one, so input reaches it as before. MainWindow asks whether
    /// a game is starting and closes the loading window through ShellPage.
    /// </summary>
    internal sealed class LaunchSurface
    {
        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private readonly IShellHost _host;
        private readonly GamePageSurface _gamePage;
        private readonly HomeFeed _homeFeed;
        private readonly LaunchParts _ui;
        private readonly LaunchViewModel _model;

        public LaunchSurface(IShellHost host, GamePageSurface gamePage, HomeFeed homeFeed, LaunchParts ui)
        {
            _host = host;
            _gamePage = gamePage;
            _homeFeed = homeFeed;
            _ui = ui;
            _model = new LaunchViewModel(
                () => _relayed is { } p ? new LaunchPromptInfo(p.Native, p.Owner, p.Title, p.Text, p.Buttons.Select(b => b.Label).ToList()) : null,
                () => _surfaced != IntPtr.Zero, () => _pendingWindow != null, Press);
        }

        // ShellPage.xaml's elements, by their names there.
        private Grid Root => _ui.Root;
        private Grid GamePageOverlay => _ui.GamePageOverlay;
        private TextBlock GpStageText => _ui.GpStageText;
        private ProgressBar GpStageBar => _ui.GpStageBar;
        private Border GpPromptCard => _ui.GpPromptCard;
        private TextBlock GpPromptOwner => _ui.GpPromptOwner;
        private TextBlock GpPromptTitle => _ui.GpPromptTitle;
        private TextBlock GpPromptText => _ui.GpPromptText;
        private StackPanel GpPromptButtons => _ui.GpPromptButtons;
        private TextBlock GpHint => _ui.GpHint;

        // ── Launching: the page becomes the loading screen ──────────────

        private bool _launching;
        private LaunchPrompt? _relayed;
        private readonly List<Border> _promptButtons = new();
        private IntPtr _surfaced;
        private DateTime _surfacedAt;
        /// <summary>
        /// The shown window the player has been back from (Y to the loading screen, or Scarlett came to the front): not
        /// surfaced by itself again — they may want to cancel instead. Reset with each launch.
        /// </summary>
        private IntPtr _leftSurfaced;
        /// <summary>The shown window's program has had the foreground since it was shown (see <see cref="KeepSurfacedInFront"/>).</summary>
        private bool _surfacedInFront;
        private LaunchPrompt? _pendingWindow;   // a launcher window the player can choose to show (Y)
        private IntPtr _loadingWindow;
        private GameSurfaceWindow? _loadingSurface;
        private int _loadingPageIndex = -1;

        /// <summary>Play was pressed: the game page is the loading screen until the game's window is up (or B).</summary>
        public bool Launching => _launching;

        /// <summary>The loading screen is kept on top while a game starts.</summary>
        public bool GameStarting => _loadingWindow != IntPtr.Zero;

        /// <summary>
        /// The loading screen is up in its own window while something else (the game, Xbox's launch screen, a launcher) has
        /// the focus: only the controller's raw reports reach Scarlett then.
        /// </summary>
        public bool LoadingOverGame => _loadingPageIndex >= 0 && !GameSession.IsForeground(_loadingWindow);

        /// <summary>
        /// Start the game and keep this page (now the loading screen) on top of everything (store clients,
        /// intermediate launchers) with real stages until the game's own window is ready, then hand over.
        /// Windows dialogs are relayed here; custom launcher windows that wait for input are shown on top.
        /// </summary>
        public async void Launch()
        {
            var g = _gamePage.LaunchGame;
            if (g == null || _launching) return;
            // A theme preview starts, wakes or returns to nothing: the page stays as it is (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(HomeFeed.RunState(g) == GameRunState.Closed ? PreviewGate.Launch : PreviewGate.Resume)) return;
            // What is listed as running or suspended but has ended since is dropped first: it starts as usual then.
            HomeFeed.ConfirmOpen();
            if (QuickResume.IsSuspended(g.Key)) { await _host.ResumeSuspendedAsync(g); return; }
            if (HomeFeed.RunState(g) == GameRunState.Running)
            {
                if (_homeFeed.TryReturnToRunning(g)) { _gamePage.Close(); return; }
                DebugLogger.Log($"[Launch] {g.Name} has no window left: starting it");
            }
            // Steam must switch to this game's own account (its Options → Steam account), and another Steam game would end
            // with Steam: ask first, and start this one once that has closed.
            if (SteamAccountSwitch.SwitchForOrNull(g) is { } account && SteamAccountSwitch.GameInTheWay(g) is { } inTheWay)
            {
                AskToCloseForAccount(g, account, inTheWay);
                return;
            }
            _homeFeed.SuspendRunningOtherThan(g); // another game in the background is suspended first
            var starting = _model.Note();
            _launching = true;
            _relayed = null;
            _surfaced = IntPtr.Zero;
            _leftSurfaced = IntPtr.Zero;
            _pendingWindow = null;
            _gamePage.ShowLoadingScreen();
            GpPromptCard.Visibility = Visibility.Collapsed;
            GpHint.Visibility = Visibility.Collapsed;
            _model.Start(L10n.Get("Starting"));
            GpStageText.Text = _model.Stage;
            GpStageBar.Value = _model.Progress;
            _model.Tell(starting);
            _gamePage.Refresh();
            var hwnd = App.MainHwnd;
            KeepLoadingWindowOnTop(hwnd);
            if (g.IsApp) LaunchMonitor.LockForeground(false); // the app must be free to come to the front
            int launchId = ++_launchId;
            bool handedOver = false;
            string? failure = null;
            bool showSteam = false; // Steam needs its sign-in for the game's account: its window comes up once the page is back
            string lastStep = "";
            var coveredBy = new HashSet<IntPtr>();
            bool saidMinimized = false;
            bool steppedAside = false;
            LaunchMonitor? monitor = null;
            // Apps have no launchers or anti-cheat to hide, so their loading screen never holds the front: it steps aside
            // for whatever the player (or the app) brings up, and gives up soon if nothing shows.
            bool app = g.IsApp;
            var limit = app ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10);
            IntPtr otherFront = IntPtr.Zero;
            try
            {
                UiSound.Play(ElementSoundKind.Invoke);
                // Keep enough memory free for this game. Old games closed for it get time to save, so this can take a
                // while: don't start the game if the player backed out meanwhile.
                await QuickResume.MakeRoomAsync();
                if (launchId != _launchId || !_launching || !_gamePage.IsOpen) return;
                var launchedAt = DateTime.UtcNow;
                // Started now (a resume never comes here): a preset's Battery life counts its play time from this moment.
                GamePresets.Launching(g);
                int? started = await LibraryService.LaunchAsync(g, step =>
                {
                    _model.Advance(step, _model.Progress);
                    GpStageText.Text = _model.Stage;
                });
                monitor = new LaunchMonitor(g, started, launchedAt);
                // Compare by key: the library refreshes while a game starts (last played changes), which
                // replaces the Game objects; that must not end the loading screen.
                bool Still() => launchId == _launchId && _launching && _gamePage.IsOpen && _gamePage.LaunchGame?.Key == g.Key;
                while (Still() && monitor.Elapsed < limit)
                {
                    await Task.Delay(350);
                    var stage = await Task.Run(monitor.Poll);
                    if (!Still()) break;
                    if (stage.Failure != null)
                    {
                        failure = stage.Failure;
                        DebugLogger.Log($"[Launch] {g.Name} failed: {failure}");
                        break;
                    }
                    _model.Advance(stage.Text, stage.Progress);
                    GpStageText.Text = _model.Stage;
                    GpStageBar.Value = _model.Progress;
                    var step = new string(stage.Text.Where(c => !char.IsDigit(c)).ToArray());
                    if (step != lastStep) { lastStep = step; DebugLogger.Log($"[Launch] {g.Name}: {stage.Text}"); }

                    if (stage.GameWindow != IntPtr.Zero)
                    {
                        handedOver = true;
                        ReleaseSurfaced();
                        LaunchMonitor.LockForeground(false);
                        LaunchMonitor.BringToFront(stage.GameWindow);
                        ReleaseLoadingWindow();
                        DebugLogger.Log($"[Launch] {g.Name} is up; handing over");
                        NoteProgram(g, monitor.GameProgram);
                        ReturnHomeWhenClosed(monitor, g, launchId);
                        await Task.Delay(300);
                        break;
                    }

                    if (app)
                    {
                        // Another window in front for two polls in a row (the app, under a process we couldn't match, or one
                        // the player picked in the app switcher): hand over to it. It can't be watched, so no return to Home.
                        var front = LaunchMonitor.Foreground;
                        bool other = front != hwnd && front != (_loadingSurface?.Handle ?? IntPtr.Zero) && LaunchMonitor.IsOtherAppWindow(front);
                        if (other && front == otherFront)
                        {
                            handedOver = true;
                            ReleaseLoadingWindow();
                            DebugLogger.Log($"[Launch] {g.Name}: another window came to the front; handing over");
                            break;
                        }
                        otherFront = other ? front : IntPtr.Zero;
                        continue;
                    }

                    // What a launcher shows changes the prompt and the window the model reports.
                    var prompting = _model.Note();
                    try
                    {
                        if (_surfaced != IntPtr.Zero) KeepSurfacedInFront(g, hwnd);

                        HandlePrompt(stage.Prompt);

                        // The game's own launcher in its folder (REDprelauncher, and its like) waits for the player's
                        // Play: bring it to the front by itself, instead of keeping it behind the loading screen. Not
                        // one the player has already been back from — they may want to cancel instead.
                        if (_pendingWindow is { FolderLauncher: true } pending && _surfaced == IntPtr.Zero
                            && pending.Hwnd != _leftSurfaced && LaunchMonitor.IsAlive(pending.Hwnd))
                            ShowPendingWindow();
                    }
                    finally { _model.Tell(prompting); }

                    if (_surfaced == IntPtr.Zero)
                    {
                        LaunchMonitor.PushBehind(monitor.OtherWindows);
                        // The game's own window minimized while the launch was going (Cyberpunk 2077 minimizes itself
                        // switching to full screen): nothing below can see an iconic window, so the hand-over would
                        // never come and the game would sit in the background. Bring it back.
                        var minimized = monitor.MinimizedGameWindow;
                        if (minimized != IntPtr.Zero)
                        {
                            if (!saidMinimized)
                            {
                                DebugLogger.Log($"[Launch] {g.Name}: its window is minimized while starting; restoring it");
                                saidMinimized = true;
                            }
                            LaunchMonitor.BringToFront(minimized);
                            // Step the loading screen out of the game's way without ending the launch: a topmost
                            // loading screen covering the game's window makes the game minimize itself again rather
                            // than start underneath it, and the restoring above and the minimize loop (Cyberpunk 2077
                            // switches to full screen behind a covered window). The game then finishes starting and
                            // the hand-over comes as usual.
                            steppedAside = true;
                            if (_loadingSurface?.IsOnScreen == true) _loadingSurface.StepBehind(minimized);
                            else
                            {
                                App.KeepOnTop = false;
                                LaunchMonitor.SetTopmost(hwnd, false);
                                LaunchMonitor.LockForeground(false);
                            }
                        }
                        // With the loading screen stepped aside, nothing re-covers the game: raising it again would
                        // send the game back to its taskbar.
                        if (!steppedAside)
                        {
                            if (_loadingPageIndex >= 0)
                            {
                                if (_loadingSurface?.IsOnScreen == true)
                                {
                                    LaunchMonitor.KeepLoadingAboveCover(_loadingSurface.Handle);
                                    _host.KeepQuickMenuOnTop();
                                    continue;
                                }
                                RestoreLoadingPage();
                                SetMainLoadingTopmost(hwnd);
                            }
                            LaunchMonitor.KeepLoadingAboveCover(hwnd);
                            // Quick access opened over the loading screen stays above it as it is raised again.
                            _host.KeepQuickMenuOnTop();
                            var foreground = LaunchMonitor.Foreground;
                            if (LaunchMonitor.IsCloaked(hwnd) && monitor.OtherWindows.Contains(foreground) && coveredBy.Add(foreground))
                            {
                                // Xbox mode hides inactive apps even when they are topmost. Recover once
                                // for each launcher that actually covered us, then keep focus during startup.
                                DebugLogger.Log($"[Launch] {g.Name}: restoring the loading screen after a launcher covered it");
                                LaunchMonitor.BringToFront(hwnd);
                                if (LaunchMonitor.Foreground != hwnd) App.ForceForeground();
                                LaunchMonitor.LockForeground(true);
                            }
                        }
                    }
                }
            }
            catch (SteamSignInNeededException ex)
            {
                // Nothing was started: the game would have opened on the wrong account. The message says what to do.
                DebugLogger.Log($"[Launch] {g.Key}: Steam isn't signed in to the game's account; not starting it");
                failure = ex.Message;
                showSteam = true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Launch] {g.Key} failed: {ex.Message}");
                failure = L10n.Format("CouldNotStartGame", g.Name, ex.Message);
            }
            finally
            {
                if (launchId == _launchId)
                {
                    var ending = _model.Note();
                    ReleaseSurfaced();
                    ReleaseLoadingWindow();
                    bool wasLaunching = _launching;
                    _launching = false;
                    _relayed = null;
                    _model.Tell(ending);
                    if (handedOver && _gamePage.LaunchGame?.Key == g.Key) _gamePage.Close();
                    else if (_gamePage.IsOpen)
                    {
                        // Gave up or cancelled: return to the game page.
                        _gamePage.ShowPageAgain();
                        if (failure != null) _host.ShowToast(failure, NoticeKind.Error);
                        if (showSteam) SteamAccountSwitch.ShowSteam();
                        else if (wasLaunching)
                        {
                            DebugLogger.Log($"[Launch] {g.Name}: no game window after {monitor?.Elapsed.TotalSeconds:0} s; back to the game page");
                            _host.ShowToast(L10n.Format("Message0DidnOpenWindowCheckApp", g.Name), NoticeKind.Error);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// "Close X and switch Steam to Y?": the game that ends with Steam goes on yes (no save), then this one starts. One
        /// Scarlett doesn't know (started outside it) can't be closed here: the player is told to close it.
        /// </summary>
        private void AskToCloseForAccount(Game g, SteamAccount account, (string Name, Game? Game) inTheWay)
        {
            if (inTheWay.Game == null)
            {
                _host.ShowToast(L10n.Format("Close0FirstToSwitchSteam", inTheWay.Name), NoticeKind.Error);
                return;
            }
            _host.Confirm(PanelSide.Full, L10n.Format("Close0AndSwitchSteamTo1", inTheWay.Name, account.Shown), L10n.Get("CloseAndSwitch"), async () =>
            {
                if (!await SteamAccountSwitch.CloseAsync(inTheWay.Game))
                {
                    _host.ShowToast(L10n.Format("WindowsDidntLetScarlettClose0", inTheWay.Name), NoticeKind.Error);
                    return;
                }
                if (_gamePage.LaunchGame?.Key == g.Key) Launch();
            });
        }

        private void KeepLoadingWindowOnTop(IntPtr hwnd)
        {
            if (_loadingWindow == hwnd) return;
            _loadingWindow = hwnd;
            try
            {
                _loadingSurface ??= new GameSurfaceWindow();
                _loadingPageIndex = Root.Children.IndexOf(GamePageOverlay);
                Root.Children.RemoveAt(_loadingPageIndex);
                _loadingSurface.Content = GamePageOverlay;
                _loadingSurface.ShowOver(hwnd);
                ClipRecorder.LoadingOver = true;
                _host.RefreshPresentation();
                return;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Launch] loading surface unavailable: {ex.Message}");
                RestoreLoadingPage();
            }
            SetMainLoadingTopmost(hwnd);
        }

        private static void SetMainLoadingTopmost(IntPtr hwnd)
        {
            App.KeepOnTop = true;
            LaunchMonitor.SetTopmost(hwnd, true);
            LaunchMonitor.LockForeground(true);
        }

        private void RestoreLoadingPage()
        {
            if (_loadingPageIndex < 0) return;
            ClipRecorder.LoadingOver = false;
            _loadingSurface?.Hide();
            if (_loadingSurface != null) _loadingSurface.Content = null;
            if (!Root.Children.Contains(GamePageOverlay)) Root.Children.Insert(_loadingPageIndex, GamePageOverlay);
            _loadingPageIndex = -1;
            _host.RefreshPresentation();
        }

        private void ReleaseLoadingWindow()
        {
            if (_loadingWindow == IntPtr.Zero) return;
            RestoreLoadingPage();
            // Locked while the loading screen holds the front, on the surface too (see ReturnToLoadingSurface).
            LaunchMonitor.LockForeground(false);
            if (App.KeepOnTop)
            {
                LaunchMonitor.SetTopmost(_loadingWindow, false);
                App.KeepOnTop = false;
            }
            _loadingWindow = IntPtr.Zero;
        }

        /// <summary>The loading screen's own window goes for good (Scarlett is closing).</summary>
        public void CloseLoadingSurface()
        {
            ReleaseLoadingWindow();
            _loadingSurface?.Dispose();
            _loadingSurface = null;
        }

        private int _launchId;

        /// <summary>When the game closes, come back to the Home screen (not the page you launched from).</summary>
        private async void ReturnHomeWhenClosed(LaunchMonitor monitor, Game g, int launchId)
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            int notRunning = 0;
            while (launchId == _launchId)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                bool running;
                try { running = await Task.Run(monitor.GameRunning); }
                catch { running = true; }
                // The window handed over may have been a launcher's; the game it starts is noted once it's in front.
                if (running && launchId == _launchId) NoteProgram(g, monitor.ForegroundProgram());
                notRunning = running ? 0 : notRunning + 1;
                if (notRunning < 2) continue; // gone for ~4 s (not just restarting into another process)
                if (launchId != _launchId) return;
                DebugLogger.Log($"[Launch] {g.Name} closed; returning to Home");
                _host.GoTo("home");
                App.ForceForeground();
                return;
            }
        }

        /// <summary>
        /// A game added by hand is often not the program that was added: that one is a launcher, a batch file or a shortcut,
        /// and the game is what it starts. Keep the program the game really runs as, so the in-game menu, time played and
        /// closing the game recognise it from now on.
        /// </summary>
        private static void NoteProgram(Game g, string? program)
        {
            if (g.Source != GameSource.Manual || g.IsApp || program == null || !GameIdentity.CanRunAs(program)) return;
            if (GameIdentity.Programs(g).Contains(program, StringComparer.OrdinalIgnoreCase)) return;
            LibraryService.RememberProgram(g, program);
        }

        /// <summary>A press while the game page is the loading screen: the model says what it does (<see cref="Press(string)"/>).</summary>
        public void HandleInput(PadButton b) => _model.Press(b);

        /// <summary>What an action does, by its ID, once the model has moved its own state.</summary>
        private bool Press(string action)
        {
            switch (action)
            {
                case LaunchViewModel.PreviousButton or LaunchViewModel.NextButton: UpdatePromptFocus(); break;
                case LaunchViewModel.ShowWindow: ShowPendingWindow(); break;
                case LaunchViewModel.Answer: AnswerPrompt(_relayed!.Buttons[_model.PromptIndex]); break;
                case LaunchViewModel.BackToLoading:
                    ReleaseSurfaced();
                    ReturnToLoadingSurface(restoreFocus: true);
                    break;
                case LaunchViewModel.Cancel:
                    // Stop covering the screen and go back to the game page (the game may still start).
                    _launching = false;
                    ReleaseSurfaced();
                    ReleaseLoadingWindow();
                    _gamePage.ShowPageAgain();
                    break;
                default: return false;
            }
            return true;
        }

        /// <summary>Put the window that may need the player above the loading screen (Y returns).</summary>
        private void ShowPendingWindow()
        {
            if (_pendingWindow is not LaunchPrompt w || !LaunchMonitor.IsAlive(w.Hwnd)) return;
            _surfaced = w.Hwnd;
            _surfacedAt = DateTime.UtcNow;
            if (_relayed is { Native: false }) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
            if (_loadingPageIndex >= 0) _loadingSurface?.Hide();
            LaunchMonitor.LockForeground(false);
            _surfacedInFront = LaunchMonitor.Surface(w.Hwnd);
            GpHint.Text = L10n.Format("Message0UseTouchControllerYReturns", w.Owner);
            GpHint.Visibility = Visibility.Visible;
            DebugLogger.Log($"[Launch] showing {w.Owner} window \"{w.Title}\" (in front: {_surfacedInFront})");
        }

        /// <summary>
        /// While a launcher window is shown: if Windows hasn't let it have the foreground yet, keep asking for a few
        /// seconds (Scarlett still being in front then is not the player coming back). Once it has been in front, the
        /// player getting back to Scarlett (app switcher, Xbox button) puts the loading screen back, with its
        /// controller input, instead of leaving a half-shown state.
        /// </summary>
        private void KeepSurfacedInFront(Game g, IntPtr hwnd)
        {
            var front = LaunchMonitor.Foreground;
            if (!_surfacedInFront)
            {
                if (LaunchMonitor.SameProcess(front, _surfaced)) { _surfacedInFront = true; return; }
                if (DateTime.UtcNow - _surfacedAt > TimeSpan.FromSeconds(3) || !LaunchMonitor.IsAlive(_surfaced)) return;
                _surfacedInFront = LaunchMonitor.Surface(_surfaced);
                if (_surfacedInFront) DebugLogger.Log($"[Launch] {g.Name}: the shown window has the foreground now");
                return;
            }
            if (DateTime.UtcNow - _surfacedAt <= TimeSpan.FromSeconds(1)) return;
            if (front == hwnd || (_loadingSurface != null && front == _loadingSurface.Handle))
            {
                DebugLogger.Log($"[Launch] {g.Name}: back in Scarlett; showing the loading screen again");
                ReleaseSurfaced();
                ReturnToLoadingSurface(restoreFocus: false);
            }
        }

        /// <summary>
        /// Put the loading screen back over a window that was shown. With <paramref name="restoreFocus"/> (the player
        /// pressed Y) Scarlett takes the foreground back too: the loading surface never activates, so without that the
        /// launcher would keep the front, and the controller, behind it.
        /// </summary>
        private void ReturnToLoadingSurface(bool restoreFocus)
        {
            if (restoreFocus)
            {
                LaunchMonitor.BringToFront(App.MainHwnd);
                if (LaunchMonitor.Foreground != App.MainHwnd) App.ForceForeground();
            }
            // Shown after taking the foreground, so the main window's brief trip through the topmost band can't end above it.
            if (_loadingPageIndex >= 0) _loadingSurface?.ShowOver(_loadingWindow);
            LaunchMonitor.LockForeground(true);
        }

        /// <summary>Show / update / clear whatever needs the player right now.</summary>
        private void HandlePrompt(LaunchPrompt? p)
        {
            if (_surfaced != IntPtr.Zero && (p == null || p.Hwnd != _surfaced) && !LaunchMonitor.IsAlive(_surfaced))
            {
                ReleaseSurfaced();
                ReturnToLoadingSurface(restoreFocus: LaunchMonitor.IsCloaked(App.MainHwnd));
            }

            if (p == null || p.Native) _pendingWindow = null;
            if (p == null)
            {
                if (_relayed != null) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
                if (_surfaced == IntPtr.Zero) GpHint.Visibility = Visibility.Collapsed;
                return;
            }

            if (p.Native)
            {
                if (_relayed?.Hwnd != p.Hwnd || _relayed.Buttons.Count != p.Buttons.Count) ShowRelayedPrompt(p);
                return;
            }

            // A launcher's own window has been up a while: it may want input (sign-in, update), or it may
            // just be its normal UI. Never cover the loading screen with it; offer it instead.
            _pendingWindow = p;
            if (p.Alert)
            {
                // Probably an error or a question (from the game itself, or Xbox): say so on the loading screen.
                if (_surfaced == IntPtr.Zero && _relayed?.Hwnd != p.Hwnd) ShowRelayedPrompt(p);
                return;
            }
            if (_relayed is { Native: false }) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
            if (_surfaced == IntPtr.Zero)
            {
                GpHint.Text = p.Hint ?? L10n.Format("0IsOpenAndMayNeedYouPressY", p.Owner);
                GpHint.Visibility = Visibility.Visible;
            }
        }

        private void ShowRelayedPrompt(LaunchPrompt p)
        {
            _relayed = p;
            _model.NewPrompt();
            GpPromptOwner.Text = p.Native ? L10n.Format("0RelayedByScarlett", p.Owner) : L10n.Format("0NeedsYou", p.Owner);
            GpPromptTitle.Text = p.Native ? (p.Title.Length > 0 ? p.Title : p.Owner)
                : p.Heading ?? L10n.Format("0OpenedAWindow", p.Title.Length > 0 && p.Title != p.Owner ? p.Title : p.Owner);
            GpPromptText.Text = p.Native || p.Text.Length > 0 ? p.Text
                : L10n.Get("ItMayBeAnErrorSignInOrAQuestion");
            GpPromptText.Visibility = p.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            GpPromptButtons.Children.Clear();
            _promptButtons.Clear();
            var labels = p.Native ? p.Buttons : new List<PromptButton> { new(L10n.Get("ShowIt"), IntPtr.Zero) };
            foreach (var button in labels)
            {
                var b = new Border
                {
                    Height = 44, Padding = new Thickness(20, 0, 20, 0), CornerRadius = Shape.CornerMedium,
                    Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                    BorderThickness = Shape.FocusRingThickness, BorderBrush = NoRing,
                    Child = new TextBlock { Text = button.Label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                };
                b.Tapped += (_, _) =>
                {
                    var before = _model.Note();
                    if (p.Native) AnswerPrompt(button); else ShowPendingWindow();
                    _model.Tell(before);
                };
                _promptButtons.Add(b);
                GpPromptButtons.Children.Add(b);
            }
            UpdatePromptFocus();
            GpPromptCard.Visibility = Visibility.Visible;
            UiSound.Play(ElementSoundKind.Show);
            DebugLogger.Log(p.Native
                ? $"[Launch] relaying dialog from {p.Owner}: \"{p.Title}\" ({p.Buttons.Count} buttons)"
                : $"[Launch] {p.Owner} window may need the player: \"{p.Title}\"");
        }

        private void UpdatePromptFocus()
        {
            for (int i = 0; i < _promptButtons.Count; i++)
                _promptButtons[i].BorderBrush = i == _model.PromptIndex ? RingBrush : NoRing;
        }

        private void AnswerPrompt(PromptButton button)
        {
            DebugLogger.Log($"[Launch] answering dialog: {button.Label}");
            LaunchMonitor.Click(button);
            UiSound.Play(ElementSoundKind.Invoke);
            _relayed = null;
            GpPromptCard.Visibility = Visibility.Collapsed;
        }

        private void ReleaseSurfaced()
        {
            if (_surfaced == IntPtr.Zero) return;
            LaunchMonitor.Unsurface(_surfaced);
            _leftSurfaced = _surfaced;
            _surfaced = IntPtr.Zero;
            _surfacedInFront = false;
            GpHint.Visibility = Visibility.Collapsed;
        }
    }
}
