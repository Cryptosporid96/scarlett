using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The tour's elements in ShellPage.xaml (the overlay and its card), and the parts of the shell its stops point at.
    /// </summary>
    internal sealed class WelcomeTourParts
    {
        public required Grid WelcomeTour;
        public required Microsoft.UI.Xaml.Shapes.Path TourDim;
        public required Border TourRing, WelcomeTourMenuHost, TourCard, TourPrompt, TourSkipBar;
        public required TextBlock WelcomeTourCount, WelcomeTourTitle, WelcomeTourBody;
        public required StackPanel TourPromptRow;
        public required Button WelcomeTourSkip;
        public required FrameworkElement RowHost, OptionsButton, HeaderPower, LibraryView, QrDock, QrStripRow;

        /// <summary>The tabs as the frame draws them now: the header's icons, or, with blades, the blade RB opens.</summary>
        public required Func<FrameworkElement> TabsTarget;
    }

    /// <summary>
    /// The first-run tour: a guided walk through the real launcher. Each stop highlights one part of the screen and asks
    /// for the button that uses it (move along Home, open options, close them, switch tabs, ...); the press goes through
    /// to the launcher, so the user learns by doing. Buttons that would leave the tour (playing a game, closing one) are
    /// held back until it's over. Holding B for a second skips the tour; Settings → Updates and about can start it again.
    ///
    /// The view for <see cref="WelcomeTourViewModel"/>: the surface stack's guide while it runs, so it sees each press
    /// before the panels, the screens and the shell's own buttons, as it did at the top of the shell's input. The overlay,
    /// the spotlight, the arrow to the button and the in-game menu's preview are here, unchanged. Home, the panels and the
    /// menu it watches are reached through <see cref="IShellHost"/> and the screens themselves.
    /// </summary>
    internal sealed class WelcomeTourSurface : ISurface
    {
        private readonly IShellHost _host;
        private readonly SurfaceStack _stack;
        private readonly HomeSurface _homeSurface;
        private readonly LibrarySurface _librarySurface;
        private readonly GameMenuSurface _gameMenu;
        private readonly WelcomeTourParts _ui;
        private readonly WelcomeTourViewModel _model;

        /// <param name="stack">The surface stack, whose guide the tour is while it runs.</param>
        /// <param name="homeSurface">Home, where the tour runs: its hero's game decides the options stops.</param>
        /// <param name="librarySurface">The Library, which a stop asks to go to.</param>
        /// <param name="gameMenu">Scarlett's menu: a stop opens it over Home, and the tour previews it over a game.</param>
        public WelcomeTourSurface(IShellHost host, SurfaceStack stack, HomeSurface homeSurface, LibrarySurface librarySurface,
            GameMenuSurface gameMenu, WelcomeTourParts ui)
        {
            _host = host;
            _stack = stack;
            _homeSurface = homeSurface;
            _librarySurface = librarySurface;
            _gameMenu = gameMenu;
            _ui = ui;
            _model = new WelcomeTourViewModel(() => _homeSurface.HeroGame != null, Press);
            ui.WelcomeTourSkip.Click += WelcomeTourSkip_Click;
        }

        // ShellPage.xaml's elements, by their names there.
        private Grid WelcomeTour => _ui.WelcomeTour;
        private Microsoft.UI.Xaml.Shapes.Path TourDim => _ui.TourDim;
        private Border TourRing => _ui.TourRing;
        private Border WelcomeTourMenuHost => _ui.WelcomeTourMenuHost;
        private Border TourCard => _ui.TourCard;
        private Border TourPrompt => _ui.TourPrompt;
        private Border TourSkipBar => _ui.TourSkipBar;
        private TextBlock WelcomeTourCount => _ui.WelcomeTourCount;
        private TextBlock WelcomeTourTitle => _ui.WelcomeTourTitle;
        private TextBlock WelcomeTourBody => _ui.WelcomeTourBody;
        private StackPanel TourPromptRow => _ui.TourPromptRow;
        private FrameworkElement RowHost => _ui.RowHost;
        private FrameworkElement OptionsButton => _ui.OptionsButton;
        private FrameworkElement HeaderPower => _ui.HeaderPower;
        private FrameworkElement TabStripHost => _ui.TabsTarget();
        private FrameworkElement LibraryView => _ui.LibraryView;
        private FrameworkElement QrDock => _ui.QrDock;
        private FrameworkElement QrStripRow => _ui.QrStripRow;
        private DispatcherQueue DispatcherQueue => WelcomeTour.DispatcherQueue;

        // What the tour asks of the shell, by the names it had there.
        private bool LauncherIsActive => _host.LauncherIsActive;
        private bool HomeMenuOpen => _gameMenu.HomeMenuOpen;
        private void CloseAllPanels() => _host.CloseAllPanels();
        private static string MenuButtonName => LivingRoomPanels.MenuButtonName;

        /// <summary>Where the tour is, from its model.</summary>
        private int _tourIndex => _model.Index;

        public string Id => "tour";
        public FrameworkElement View => WelcomeTour;
        public string? FocusId => _model.FocusId;

        /// <summary>Which stop it is at (<see cref="TourActive"/> first).</summary>
        public TourStop Stop => CurrentTourStop;

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton button) => HandleWelcomeTour(button);

        // The tour adds no hints: the screen's show under it.
        public void AddHints(List<(string Glyph, string Label)> hints) { }

        public void RefreshFocus() { }

        /// <summary>What the model's actions do, by their IDs.</summary>
        private bool Press(string id)
        {
            switch (id)
            {
                case WelcomeTourViewModel.Next: NextTourStop(); return true;
                case WelcomeTourViewModel.OpenMenu: return TryOpenTourMenu();
                case WelcomeTourViewModel.Skip: FinishWelcomeTour(); return true;
            }
            return false;
        }

        /// <summary>The tour finished or was skipped (not when it only went off screen).</summary>
        public event Action? Finished;

        /// <summary>Scarlett came to the front or went behind: the tour's timer runs only while Scarlett is in front.</summary>
        public void Present(bool launcher)
        {
            if (TourActive && _tourTimer != null)
            {
                if (launcher && !_tourTimer.IsEnabled) _tourTimer.Start();
                else if (!launcher) { _tourTimer.Stop(); _tourSkipSince = null; }
            }
        }

        private static readonly TimeSpan TourSkipHold = TimeSpan.FromSeconds(1.1);
        private static bool CanShowTourMenu => SettingsStore.Data.InGameMenu
            && (DeviceProfile.IsLivingRoom || (PowerService.Supported && PowerService.ScarlettControl && CommandCenterOpensMenu));

        /// <summary>
        /// The Command Center press still opens the menu in games. On an Ally it can be set to something else (Settings →
        /// Controller, the In games map), and then the tour's in-game menu stop would ask for a press that does
        /// something else.
        /// </summary>
        private static bool CommandCenterOpensMenu => AllyModel.Current == null
            || DeviceButtons.PressOpensMenu(SettingsStore.Data.DeviceButtons, "");

        private DispatcherTimer? _tourTimer;
        private DateTime? _tourSkipSince;
        private int _tourNudge;

        public bool TourActive => WelcomeTour.Visibility == Visibility.Visible;
        private TourStop CurrentTourStop => _model.Stop;

        /// <summary>Start the tour the first time the launcher shows Home after setup; keep it on screen while it runs.</summary>
        public void ShowWelcomeTourIfNeeded()
        {
            var settings = SettingsStore.Data;
            if (!_host.ShellVisible || !settings.OnboardingCompleted || settings.WelcomeTourCompleted)
            {
                if (TourActive) HideWelcomeTour();
                return;
            }
            if (TourActive)
            {
                CheckTourProgress();
                return;
            }
            if (!_host.IsShowing(_homeSurface) || _host.PageOrMenuOpen) return;

            CloseAllPanels();
            _model.Start(CanShowTourMenu);
            _tourSkipSince = null;
            if (!_host.HasFocus(_homeSurface)) _host.MoveCursor(); // the tour starts on the game row
            WelcomeTour.Visibility = Visibility.Visible;
            _stack.ShowGuide(this);
            if (_tourTimer == null)
            {
                _tourTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                var timer = _tourTimer;
                _host.Lifetime.Defer(timer.Stop, "the tour's timer");
                _tourTimer.Tick += (_, _) => TourTick();
            }
            if (LauncherIsActive) _tourTimer.Start();
            EnterTourStop();
            DebugLogger.Log("[Onboarding] tour started");
        }

        /// <summary>Settings → Updates and about → Take the tour.</summary>
        public void RestartWelcomeTour()
        {
            SettingsStore.Data.WelcomeTourCompleted = false;
            SettingsStore.Save();
            CloseAllPanels();
            if (!_host.IsShowing(_homeSurface)) _host.GoHome(); // starts the tour
            else ShowWelcomeTourIfNeeded();
        }

        // ── Stops ───────────────────────────────────────────────────────

        private void EnterTourStop()
        {
            _model.Enter();
            var stop = CurrentTourStop;
            bool hasGame = _homeSurface.HeroGame != null;
            bool moreTabs = _host.IsTabVisible(ShellTabs.GamePass) || _host.IsTabVisible(ShellTabs.Store) || _host.IsTabVisible(ShellTabs.Friends);

            (string title, string body, (string Glyph, string Text)[] prompt) = stop switch
            {
                TourStop.Welcome => (L10n.Get("TourWelcomeTitle"), L10n.Get("TourWelcomeBody"),
                    new[] { ("A", L10n.Get("StartTheTour")) }),
                TourStop.Browse => (L10n.Get("TourBrowseTitle"),
                    hasGame ? L10n.Get("TourBrowseBodyWithGame") : L10n.Get("TourBrowseBodyNoGame"),
                    new[] { ("◂ ▸", L10n.Get("MoveAlongTheRow")) }),
                TourStop.Options => (L10n.Get("TourOptionsTitle"),
                    PowerService.Supported ? L10n.Get("TourOptionsBodyPower") : L10n.Get("TourOptionsBodyPlain"),
                    new[] { ("≡", L10n.Get("OpenOptionsForThisGame")) }),
                TourStop.CloseOptions => (L10n.Get("TourCloseOptionsTitle"), L10n.Get("TourCloseOptionsBody"),
                    new[] { ("B", L10n.Get("CloseThePanel")) }),
                // The menu's power rows are only there where Scarlett can set power.
                TourStop.System => (L10n.Get("TourSystemTitle"),
                    (PowerService.Supported ? L10n.Get("TourSystemBody") : L10n.Get("TourSystemBodyPlain"))
                        + (MenuButtonAtHome ? " " + L10n.Format("TourSystemMenuButton", MenuButton, CommandCenterWhere()).Replace("  ", " ") : ""),
                    new[] { ("⧉", L10n.Get("OpenSystem")) }),
                TourStop.CloseSystem => (L10n.Get("TourCloseSystemTitle"), L10n.Get("TourCloseSystemBody"),
                    new[] { ("B", L10n.Get("CloseSystem")) }),
                TourStop.Library => (L10n.Get("TourLibraryTitle"),
                    moreTabs ? L10n.Get("TourLibraryBodyAllPages") : L10n.Get("TourLibraryBodyHomeAndLibrary"),
                    new[] { ("RB", L10n.Get("GoToLibrary")) }),
                TourStop.BackHome => (L10n.Get("TourBackHomeTitle"), L10n.Get("TourBackHomeBody"),
                    new[] { ("LB", L10n.Get("BackToHome")), ("B", L10n.Get("AlsoWorks")) }),
                TourStop.QuickResume => (L10n.Get("QuickResume"),
                    QuickResumeExplainer(),
                    new[] { ("A", L10n.Get("Next")) }),
                TourStop.GameMenu => (L10n.Get("InGameMenu"),
                    DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", MenuButtonName)
                        : L10n.Format("TourGameMenuBody", MenuButton, CommandCenterWhere()),
                    DeviceProfile.IsLivingRoom ? new[] { ("A", L10n.Get("PreviewInGameMenu")) }
                        : new[] { ("⊞", MenuButton), ("A", L10n.Get("AlsoWorksHere")) }),
                TourStop.GameMenuPreview => (L10n.Get("TourGameMenuPreviewTitle"),
                    PowerService.Supported ? L10n.Get("TourGameMenuPreviewBodyPower") : L10n.Get("TourGameMenuPreviewBodyPlain"),
                    new[] { ("A", L10n.Get("Next")) }),
                _ => (L10n.Get("TourDoneTitle"), L10n.Get("TourDoneBody"),
                    new[] { ("A", L10n.Get("StartPlaying")) }),
            };

            var (shown, total) = _model.Progress;
            WelcomeTourCount.Text = L10n.Format("TourProgress", shown, total);
            WelcomeTourTitle.Text = title;
            WelcomeTourBody.Text = body;
            TourPromptRow.Children.Clear();
            foreach (var (glyph, text) in prompt)
            {
                TourPromptRow.Children.Add(PadPanel.Glyph(glyph));
                TourPromptRow.Children.Add(new TextBlock { Text = text, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            }
            PlaceTourSpotlight();
            _tourPointerStop = -1; // placed by the timer once the overlay has its size
            DebugLogger.Log($"[Onboarding] tour: {stop}");
        }

        /// <summary>The button that opens Scarlett's menu over a game: the Ally's Command Center, the Legion Go's Legion L.</summary>
        private static string MenuButton => Services.Devices.Handheld.Current.DeviceButtons?.MenuButtonName ?? "Command Center";

        /// <summary>
        /// That button opens the menu in Scarlett too: on an Ally or a Legion Go that isn't a living-room PC, while Scarlett
        /// is in control (otherwise the button is Armoury Crate's or Legion Space's) and its press isn't set to something else.
        /// </summary>
        private static bool MenuButtonAtHome => !DeviceProfile.IsLivingRoom && Services.Devices.Handheld.Current.DeviceButtons != null
            && PowerService.ScarlettControl && CommandCenterOpensMenu;

        /// <summary>Where the Command Center button is on this model, in words.</summary>
        private static string CommandCenterWhere() => AllyModel.Current?.BoardPrefix switch
        {
            "RC73X" or "RC73Y" or AllyModel.XboxAllyX20Board => L10n.Get("CommandCenterRightOfXboxButton"),
            "RC72L" or "RC71L" => L10n.Get("CommandCenterLowerLeftOfScreen"),
            _ => "",
        };

        private string QuickResumeExplainer()
        {
            string where = HomeSurface.DockLayout ? L10n.Get("QuickResumeInThePanelOnTheRight")
                : HomeSurface.RowLayout ? L10n.Get("QuickResumeAtTheStartOfTheRow") : L10n.Get("QuickResumeInTheStripAboveTheRow");
            return SettingsStore.Data.AutoSuspendOnSwitch
                ? L10n.Format("TourQuickResumeAutoSuspendBody", where)
                : L10n.Format("TourQuickResumeManualBody", where);
        }

        /// <summary>The part of the screen the current stop is about (null: dim everything).</summary>
        private FrameworkElement? TourTarget() => _model.Target switch
        {
            // Under a development layout without the row, the layout's list of games stands in for it.
            WelcomeTourViewModel.RowTarget => _homeSurface.RowStandIn ?? RowHost,
            WelcomeTourViewModel.OptionsTarget => OptionsButton,
            WelcomeTourViewModel.PanelTarget => _host.TopPanel,
            WelcomeTourViewModel.SystemTarget => HeaderPower,
            WelcomeTourViewModel.SidebarTarget => HomeMenuOpen ? _gameMenu.Sidebar : null,
            WelcomeTourViewModel.TabsTarget => TabStripHost,
            WelcomeTourViewModel.LibraryTarget => LibraryView,
            WelcomeTourViewModel.QuickResumeTarget => HomeSurface.DockLayout && QrDock.Visibility == Visibility.Visible ? QrDock
                : QrStripRow.Visibility == Visibility.Visible ? QrStripRow : _homeSurface.RowStandIn ?? RowHost,
            _ => null,
        };

        /// <summary>True once the launcher is where the current stop asked the user to go.</summary>
        private bool TourStopDone() => CurrentTourStop switch
        {
            TourStop.Browse => _model.Moves >= 2,
            TourStop.Options => _host.TopPanel != null,
            TourStop.CloseOptions => _host.TopPanel == null,
            TourStop.System => HomeMenuOpen,
            TourStop.CloseSystem => !_gameMenu.IsOpen,
            TourStop.Library => _host.IsShowing(_librarySurface),
            TourStop.BackHome => _host.IsShowing(_homeSurface),
            TourStop.GameMenu => _gameMenu.TourPreviewShowing,
            _ => false,
        };

        private void CheckTourProgress()
        {
            if (!TourActive || !TourStopDone()) return;
            NextTourStop();
        }

        private void NextTourStop()
        {
            if (!_model.HasNext) { FinishWelcomeTour(); return; }
            if (CurrentTourStop == TourStop.GameMenuPreview) CloseTourMenu();
            _model.Advance();
            UiSound.Play(ElementSoundKind.MoveNext);
            EnterTourStop();
        }

        // ── Input ───────────────────────────────────────────────────────

        /// <summary>Called first for every press. Returns true when the tour used the press (the launcher doesn't see it).</summary>
        private bool HandleWelcomeTour(PadButton button)
        {
            if (!TourActive) return false;
            if (button == PadButton.B) _tourSkipSince ??= DateTime.UtcNow;

            var stop = CurrentTourStop;
            if (button == PadButton.A && stop is TourStop.Welcome or TourStop.QuickResume or TourStop.GameMenuPreview or TourStop.Done)
            {
                UiSound.Play(ElementSoundKind.Invoke);
                NextTourStop();
                return true;
            }
            if (button == PadButton.A && stop == TourStop.GameMenu)
            {
                UiSound.Play(ElementSoundKind.Invoke);
                TryOpenTourMenu();
                return true;
            }
            if (!_model.Allows(button))
            {
                if (button != PadButton.B) NudgeTour(); // B may be the start of a hold
                return true;
            }

            if (stop == TourStop.Browse) _model.Moved();
            DispatcherQueue.TryEnqueue(CheckTourProgress); // after the launcher has handled the press
            return false;
        }

        /// <summary>Runs while the tour is up: follows the highlighted element (panels slide in) and times the B hold.</summary>
        private void TourTick()
        {
            if (!TourActive) { _tourTimer?.Stop(); return; }

            if (_tourSkipSince is DateTime since)
            {
                if (!_host.ButtonHeld(PadButton.B))
                {
                    _tourSkipSince = null;
                    TourSkipBar.Width = 0;
                }
                else
                {
                    double progress = Math.Clamp((DateTime.UtcNow - since) / TourSkipHold, 0, 1);
                    TourSkipBar.Width = progress * ((FrameworkElement)TourSkipBar.Parent).ActualWidth;
                    if (progress >= 1)
                    {
                        DebugLogger.Log($"[Onboarding] tour skipped at {CurrentTourStop}");
                        FinishWelcomeTour();
                        return;
                    }
                }
            }

            CheckTourProgress();
            if (TourActive)
            {
                PlaceTourSpotlight();
                if (_tourPointerStop != _tourIndex) PlaceTourPointer();
                PulseTourPointer();
            }
        }

        /// <summary>A press the tour holds back: flash the prompt so it's clear what to press instead.</summary>
        private async void NudgeTour()
        {
            int token = ++_tourNudge;
            TourPrompt.Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim));
            await System.Threading.Tasks.Task.Delay(220);
            if (token == _tourNudge) TourPrompt.Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill));
        }

        // ── Spotlight ───────────────────────────────────────────────────

        private Rect _tourHole = Rect.Empty;

        private void PlaceTourSpotlight()
        {
            double w = WelcomeTour.ActualWidth, h = WelcomeTour.ActualHeight;
            if (w <= 0 || h <= 0) return;

            Rect hole = Rect.Empty;
            if (CurrentTourStop == TourStop.CloseSystem && HomeMenuOpen && _gameMenu.Sidebar != null)
            {
                // The menu's sidebar: its place once it has slid in (it may still be sliding), the full height on the left.
                hole = new Rect(0, 0, Math.Min(w, _gameMenu.SidebarWidth + 10), h);
            }
            else if (TourTarget() is { } target && target.Visibility == Visibility.Visible && target.ActualWidth > 0 && target.ActualHeight > 0)
            {
                try
                {
                    var bounds = target.TransformToVisual(WelcomeTour).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
                    const double pad = 10;
                    double x = Math.Max(0, bounds.X - pad), y = Math.Max(0, bounds.Y - pad);
                    hole = new Rect(x, y, Math.Min(w, bounds.Right + pad) - x, Math.Min(h, bounds.Bottom + pad) - y);
                }
                catch (ArgumentException) { } // not in the tree yet
            }

            bool menu = CurrentTourStop == TourStop.GameMenuPreview;
            TourDim.Visibility = menu ? Visibility.Collapsed : Visibility.Visible;
            if (hole != _tourHole || TourDim.Data == null)
            {
                _tourHole = hole;
                var dim = new GeometryGroup { FillRule = FillRule.EvenOdd };
                dim.Children.Add(new RectangleGeometry { Rect = new Rect(0, 0, w, h) });
                if (!hole.IsEmpty) dim.Children.Add(new RectangleGeometry { Rect = hole });
                TourDim.Data = dim;

                TourRing.Visibility = hole.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
                if (!hole.IsEmpty)
                {
                    TourRing.Margin = new Thickness(hole.X, hole.Y, 0, 0);
                    TourRing.Width = hole.Width;
                    TourRing.Height = hole.Height;
                }
            }

            // Keep the card clear of the highlight: below it when the highlight is near the top, above it otherwise.
            bool top = menu || !hole.IsEmpty && hole.Y + hole.Height / 2 > h * 0.55;
            TourCard.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            TourCard.Margin = top ? new Thickness(0, 88, 0, 0) : new Thickness(0, 0, 0, 64);
            if (!hole.IsEmpty && !menu && hole.Height > h * 0.6)
            {
                // A tall panel: sit the card beside it instead.
                bool panelOnLeft = hole.X + hole.Width / 2 < w / 2;
                TourCard.HorizontalAlignment = panelOnLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                TourCard.VerticalAlignment = VerticalAlignment.Center;
                TourCard.Margin = new Thickness(48, 0, 48, 0);
            }
            else TourCard.HorizontalAlignment = HorizontalAlignment.Center;
        }

        // ── Pointing at the physical button ─────────────────────────────

        private Canvas? _tourPointerLayer;
        private FrameworkElement? _tourPointer;
        private Windows.Foundation.Point _tourPointerDirection;
        private int _tourPointerStop = -1;

        /// <summary>
        /// On a recognized ROG Ally, with Scarlett on its built-in screen, an arrow at the edge of the screen points out
        /// to where the button physically is. The positions come from the same measurements as the controller pictures
        /// (front view: the button and the screen's place on the device), so this works offline too.
        /// </summary>
        private void PlaceTourPointer()
        {
            _tourPointerLayer ??= AddTourPointerLayer();
            if (_tourPointerStop == _tourIndex) return;
            _tourPointerLayer.Children.Clear();
            _tourPointer = null;

            double w = WelcomeTour.ActualWidth, h = WelcomeTour.ActualHeight;
            if (w <= 0 || h <= 0) return;
            _tourPointerStop = _tourIndex;
            if (h <= w * 0.4 || h > w) return; // landscape only
            if (AllyModel.Current?.BoardPrefix is not { } board || _model.Button is not { } name) return;
            if (DevicePhotos.Info(board, "front") is not { } front || !front.TryGetProperty("screen", out var screen)
                || !front.TryGetProperty("buttons", out var buttons)) return;
            if (!BuiltInDisplay.Contains(App.MainHwnd)) return;

            double sx = screen[0].GetDouble(), sy = screen[1].GetDouble(), sw = screen[2].GetDouble(), sh = screen[3].GetDouble();
            double bx, by;
            if (name is "LB" or "RB")
            {
                // The bumpers are on the device's top edge, above its corners.
                bx = name == "LB" ? sx - sw * 0.12 : sx + sw * 1.12;
                by = sy - sh * 0.35;
            }
            else if (name == "DPad" && buttons.TryGetProperty("DPadLeft", out var left) && buttons.TryGetProperty("DPadRight", out var right))
            {
                bx = (left[0].GetDouble() + right[0].GetDouble()) / 2;
                by = (left[1].GetDouble() + right[1].GetDouble()) / 2;
            }
            else if (buttons.TryGetProperty(name, out var b))
            {
                bx = b[0].GetDouble();
                by = b[1].GetDouble();
            }
            else return;

            // Into window coordinates (the window is the screen), then to the nearest point on the edge.
            double px = (bx - sx) / sw * w, py = (by - sy) / sh * h;
            double ex = Math.Clamp(px, 0, w), ey = Math.Clamp(py, 0, h);
            double dx = px - ex, dy = py - ey, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1) return; // on the screen itself: nothing to point at
            dx /= length; dy /= length;
            _tourPointerDirection = new Windows.Foundation.Point(dx, dy);

            const double arrowSize = 44, badgeSize = 54, inset = 40; // room for the pulse
            double ax = Math.Clamp(ex - dx * inset, inset, w - inset), ay = Math.Clamp(ey - dy * inset, inset, h - inset);
            double bcx = ax - dx * (arrowSize / 2 + badgeSize / 2 + 4), bcy = ay - dy * (arrowSize / 2 + badgeSize / 2 + 4);

            var pointer = new Canvas { IsHitTestVisible = false };
            var arrow = new FontIcon
            {
                Glyph = "\uE72A", // Forward
                FontSize = arrowSize,
                Width = arrowSize, Height = arrowSize,
                Foreground = new SolidColorBrush(Palette.Text),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = Math.Atan2(dy, dx) * 180 / Math.PI },
            };
            Canvas.SetLeft(arrow, ax - arrowSize / 2);
            Canvas.SetTop(arrow, ay - arrowSize / 2);
            var badge = new Border
            {
                Width = badgeSize, Height = badgeSize,
                CornerRadius = Shape.PillCorner(badgeSize),
                Background = new SolidColorBrush(Palette.Alpha(Palette.SurfaceSunken, 0xF0)),
                Child = new Viewbox { Width = 30, Height = 30, Child = PadPanel.Glyph(PointerGlyph(name)) },
            };
            Canvas.SetLeft(badge, bcx - badgeSize / 2);
            Canvas.SetTop(badge, bcy - badgeSize / 2);
            pointer.Children.Add(badge);
            pointer.Children.Add(arrow);
            _tourPointerLayer.Children.Add(pointer);
            _tourPointer = pointer;
        }

        private static string PointerGlyph(string button) => button switch
        {
            "DPad" => "◂ ▸",
            "Menu" => "≡",
            "View" => "⧉",
            "CommandCenter" => "⊞",
            _ => button,
        };

        private Canvas AddTourPointerLayer()
        {
            var layer = new Canvas { IsHitTestVisible = false };
            WelcomeTour.Children.Add(layer);
            return layer;
        }

        /// <summary>A slow nudge toward the button, from the tour's timer.</summary>
        private void PulseTourPointer()
        {
            if (_tourPointer == null) return;
            double t = DateTime.UtcNow.TimeOfDay.TotalSeconds;
            float push = (float)((1 - Math.Cos(t * Math.PI * 2 / 1.1)) * 6);
            _tourPointer.Translation = new System.Numerics.Vector3((float)_tourPointerDirection.X * push, (float)_tourPointerDirection.Y * push, 0);
        }

        // ── In-game menu preview ────────────────────────────────────────

        /// <summary>The Command Center button while the tour asks for it: show the real in-game menu with a sample game.</summary>
        public bool TryOpenTourMenu()
        {
            if (!TourActive || !CanShowTourMenu || _gameMenu.IsOpen) return false;
            if (CurrentTourStop == TourStop.GameMenuPreview)
            {
                NextTourStop(); // pressed again: close it
                return true;
            }
            if (CurrentTourStop != TourStop.GameMenu) return false;

            // Reuse the real Game tab in a read-only host. No game window, game timer or hardware actions are involved.
            CloseAllPanels();
            _gameMenu.ShowTourPreview(WelcomeTourMenuHost);
            CheckTourProgress();
            return true;
        }

        private void CloseTourMenu()
        {
            if (!_gameMenu.TourPreviewShowing) return;
            WelcomeTourMenuHost.Child = null;
            _gameMenu.CloseTourPreview();
        }

        // ── End ─────────────────────────────────────────────────────────

        private void WelcomeTourSkip_Click(object sender, RoutedEventArgs e) => FinishWelcomeTour();

        /// <summary>Take the tour off screen without finishing it (the launcher went away); it starts over next time.</summary>
        public void HideWelcomeTour()
        {
            CloseTourMenu();
            _tourTimer?.Stop();
            _tourSkipSince = null;
            TourSkipBar.Width = 0;
            WelcomeTour.Visibility = Visibility.Collapsed;
            _model.End();
            _stack.HideGuide(this);
        }

        private void FinishWelcomeTour()
        {
            HideWelcomeTour();
            CloseAllPanels();
            SettingsStore.Data.WelcomeTourCompleted = true;
            SettingsStore.Save();
            if (!_host.IsShowing(_homeSurface)) _host.GoHome();
            _host.FocusShell();
            DebugLogger.Log("[Onboarding] tour finished");
            Finished?.Invoke();
        }
    }
}
