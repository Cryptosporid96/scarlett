using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Step = Scarlett.Services.SetupFlow.Step;

namespace Scarlett.Pages
{
    /// <summary>First-run choices. The manually selected profile never overrides physical hardware detection.</summary>
    public sealed partial class OnboardingPage : UserControl, IFeatureStepHost
    {
        private static readonly Uri SteamGridDbPreferences = new("https://www.steamgriddb.com/profile/preferences/api");
        internal static SolidColorBrush Muted => Palette.SharedPaint(Palette.TextSecondary);
        internal static SolidColorBrush White => Palette.SharedPaint(Palette.TextStrong);
        private static SolidColorBrush SurfaceBrush => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Fill));
        internal static SolidColorBrush Outline => Palette.SharedPaint(Palette.Alpha(Palette.OverlayLight, 0x47));
        // The background gradient for x:Bind in this page and UpdatePage (XAML can't reach a nested token class). Its end
        // has a trace of the accent, so both pages set the stops again when the colors change (FollowColors).
        public static Windows.UI.Color GradientStart => Palette.Onboarding.GradientStart;
        public static Windows.UI.Color GradientMiddle => Palette.Onboarding.GradientMiddle;
        public static Windows.UI.Color GradientEnd => Palette.Onboarding.GradientEnd;
        private readonly Dictionary<Button, Action> _actions = new();
        /// <summary>Buttons whose value Left and Right change (the hold shortcuts), with what a step does.</summary>
        private readonly Dictionary<Button, Action<int>> _cycles = new();
        private readonly List<(Button Button, Action ShowPreview)> _layoutChoices = new();
        /// <summary>The new-feature pages, shared with the update screen, and their answers (saved in Finish).</summary>
        private readonly FeatureSteps _features;

        private ControllerInput? _input;
        /// <summary>The page on screen.</summary>
        private Step _step;
        /// <summary>The pages shown before it, in order: Back returns to the last, whatever has changed since.</summary>
        private readonly List<Step> _shown = new();
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _previewTimer;
        private Action? _pendingPreview;
        private DeviceProfile? _detected;
        private DeviceProfile _device = DeviceProfile.OtherHandheld;
        private bool _devicePicker;
        private bool _autoSuspend;
        private bool _showGamePass;
        private bool _showStore;
        private bool _showFriends;
        private bool _showPlayStats = true;
        private string _homeLayout = "row";
        private string _homeTheme = "square";
        private string _updates = "notify"; // "auto", "notify" or "off"
        private bool _busy;
        private string? _error;
        private Control? _initialFocus;
        private int _layoutFocus;
        private ControlRequest? _requestedDeviceControl;

        public event Action? Completed;

        public OnboardingPage()
        {
            InitializeComponent();
            _features = new FeatureSteps(this, setup: true);
            PowerService.ControlChanged += OnDeviceControlChanged;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Escape
                    && XamlRoot is { } root
                    && FocusManager.GetFocusedElement(root) is TextBox or PasswordBox or WebView2) return;
                if (PadKeyboard.ButtonFor(e.Key) is not { } button) return;
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown || button is PadButton.Left or PadButton.Right or PadButton.Up or PadButton.Down)
                    OnPad(button);
            };
            Surface.SizeChanged += (_, e) => Surface.Padding = e.NewSize.Width < 840
                ? new Thickness(24, 20, 24, 20) : new Thickness(56, 28, 56, 28);
            Loaded += (_, _) =>
            {
                Palette.Changed -= FollowColors;
                Palette.Changed += FollowColors;
                FollowColors();
            };
            Unloaded += (_, _) => Palette.Changed -= FollowColors;
        }

        /// <summary>
        /// The background's trace of the accent, set once by x:Bind, follows the color choices: the Colors page shows
        /// each one as it is chosen. Palette.Changed comes on the UI thread.
        /// </summary>
        private void FollowColors()
        {
            GradientStartStop.Color = GradientStart;
            GradientMiddleStop.Color = GradientMiddle;
            GradientEndStop.Color = GradientEnd;
        }

        public void Show()
        {
            if (Visibility == Visibility.Visible) return;
            var settings = SettingsStore.Data;
            _detected = DeviceProfile.Detected;
            _device = DeviceProfile.Get(settings.DeviceProfile);
            _devicePicker = _detected == null || _device != _detected;
            _autoSuspend = settings.AutoSuspendOnSwitch;
            _homeLayout = settings.HomeQuickResume is "strip" or "dock" ? settings.HomeQuickResume : "row";
            _homeTheme = HomeTheme.FromId(settings.HomeTileStyle).Id;
            _updates = settings.AutoUpdate ? "auto" : settings.UpdateNotify ? "notify" : "off";
            _showGamePass = !settings.HideGamePass;
            _showStore = !settings.HideStore;
            _showFriends = !settings.HideFriends;
            _showPlayStats = !settings.HidePlayStats;
            _features.Load(settings, asksEnhancedSleep: true);
            _features.LookForEmulators(); // while the earlier pages are answered; the Emulated games page needs its result
            _shown.Clear();
            _step = Step.Device;
            _accountPage = AccountPage.List;
            DevicePhotos.Prefetch(_detected?.Ally?.BoardPrefix); // every view of this device, for Controller settings later
            Visibility = Visibility.Visible;
            Render();
            if (_input == null)
            {
                _input = new ControllerInput(DispatcherQueue);
                _input.Pressed += OnPad;
            }
            _input.Start();
            DebugLogger.Log("[Onboarding] started");
        }

        public void Hide()
        {
            _requestedDeviceControl = null;
            EndXboxSignIn();
            _input?.Stop();
            StopPreviewSwap();
            // Leaving setup unfinished (Scarlett's setup screen taking over) leaves the saved colors, not ones only previewed.
            _features.PutBackColors();
            Visibility = Visibility.Collapsed;
            // Collapsing doesn't unload the page, and the sleep animation previews play until they are unloaded.
            PageContent.Content = null;
        }

        private void Render()
        {
            _actions.Clear();
            _cycles.Clear();
            _layoutChoices.Clear();
            _layoutFocus = 0;
            _initialFocus = null;
            StopPreviewSwap();
            Actions.Children.Clear();
            Hint.Text = _error ?? "";
            RenderProgress();

            var page = FeatureId(_step) is { } feature ? _features.Render(feature) : _step switch
            {
                Step.Device => RenderDevice(),
                Step.DeviceControl => RenderDeviceControl(),
                Step.LivingRoom => RenderLivingRoom(),
                Step.QuickResume => RenderQuickResume(),
                Step.Home => RenderHome(),
                Step.Theme => RenderTheme(),
                Step.Pages => RenderPages(),
                Step.Updates => RenderUpdates(),
                Step.SteamGridDb => RenderSteamGridDb(),
                _ => RenderAccounts(),
            };
            PageContent.Content = page;
            PageScroll.ChangeView(null, 0, null);

            // Focus after the new page enters the visual tree.
            var first = _initialFocus ??= _actions.Keys.FirstOrDefault(button => button.Visibility == Visibility.Visible);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(PageContent.Content, page)) first?.Focus(FocusState.Keyboard);
            });
        }

        /// <summary>
        /// The pages shown so far, then the rest of the way. On the Device page that is the longer of a handheld's and
        /// a living-room PC's way, and pages that hang on an answer not given yet count, so the total never grows.
        /// </summary>
        private void RenderProgress()
        {
            int stage = _shown.Count;
            int count = stage + (_step == Step.Device
                ? SetupFlow.Remaining(_step, FactsFor(livingRoom: false), FactsFor(livingRoom: true))
                : SetupFlow.Remaining(_step, FactsFor(LivingRoomChosen)));
            ProgressBars.Children.Clear();
            ProgressText.Text = L10n.Format("SETUP0OF1", stage + 1, count);
            for (int i = 0; i < count; i++)
                ProgressBars.Children.Add(new Border
                {
                    Width = 24, Height = 3, CornerRadius = Shape.PillCorner(3), Background = i <= stage ? White : Outline,
                });
        }

        private UIElement RenderDevice()
        {
            if (_devicePicker || _detected == null)
            {
                var layout = Heading(
                    _detected == null ? L10n.Get("SETUP0OF1DeviceTitle") : L10n.Get("SETUP0OF1DeviceDetectedTitle"),
                    _detected == null ? L10n.Get("SETUP0OF1DeviceDescription") : L10n.Format("SETUP0OF1DeviceDetectedDescription", _detected.DisplayName));
                // The two choices that aren't a model sit side by side on top, then every handheld Scarlett knows by name.
                var general = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 14, 0, 0) };
                general.ColumnDefinitions.Add(new ColumnDefinition());
                general.ColumnDefinitions.Add(new ColumnDefinition());
                var grid = new Grid { RowSpacing = 10, ColumnSpacing = 10, Margin = new Thickness(0, 3, 0, 0) };
                const int columns = 3;
                for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
                static bool IsModel(DeviceProfile device) => device.Id != DeviceProfile.DesktopId && device != DeviceProfile.OtherHandheld;
                var choices = DeviceProfile.All.Where(device => !IsModel(device)).OrderByDescending(device => device.Id == DeviceProfile.DesktopId)
                    .Concat(DeviceProfile.All.Where(IsModel));
                for (int i = 0; i < DeviceProfile.All.Count(IsModel); i += columns) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                foreach (var (device, index) in choices.Select((device, index) => (device, index)))
                {
                    var item = new Grid { ColumnSpacing = 9 };
                    item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
                    item.ColumnDefinitions.Add(new ColumnDefinition());
                    var icon = new FontIcon { Glyph = device.Id == DeviceProfile.DesktopId ? "\uE7F4" : "\uE7FC", Height = 34, FontSize = TypeRamp.Title };
                    var picture = DeviceImage(device, 40, icon) ?? icon;
                    item.Children.Add(ShellPreview.Device(picture, padding: 4));
                    var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                    labels.Children.Add(Text(device.LocalizedName, TypeRamp.BodyLarge, strong: true));
                    labels.Children.Add(Text(device.IsExperimental ? L10n.Get("ExperimentalDeviceSupport") : device.LocalizedDetail, TypeRamp.Label, Muted));
                    Grid.SetColumn(labels, 1);
                    item.Children.Add(labels);
                    var button = MakeButton(item, () => { _device = device; Next(); });
                    button.MinHeight = 75;
                    button.Padding = new Thickness(10, 6, 10, 6);
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.VerticalAlignment = VerticalAlignment.Stretch;
                    if (device == _device) button.BorderBrush = White;
                    bool onTop = !IsModel(device);
                    int place = onTop ? index : index - general.ColumnDefinitions.Count;
                    (onTop ? general : grid).Children.Add(button);
                    Grid.SetColumn(button, onTop ? place : place % columns);
                    Grid.SetRow(button, onTop ? 0 : place / columns);
                }
                layout.Children.Add(general);
                layout.Children.Add(grid);
                if (_detected != null) AddBack();
                return layout;
            }

            var details = Heading(_detected.LocalizedName,
                _detected.IsExperimental ? L10n.Get("ExperimentalDeviceSupport") : _detected.LocalizedDetail,
                L10n.Get("RecognizedYourHandheld"));
            // The Go 2's control has been brought up to the Ally's; the other Legions' is still untried.
            details.Children.Add(Text(LegionModel.Current?.Id == "legion-go-2" ? L10n.Get("ExperimentalLegionGo2Description")
                : LegionModel.Current != null ? L10n.Get("ExperimentalLegionDescription")
                : _detected.IsExperimental ? L10n.Get("ExperimentalDeviceDescription")
                : L10n.Get("ScarlettUsesModelShowRightControls"), TypeRamp.Subtitle, Muted));
            var buttons = new StackPanel { Spacing = 9, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(MakeButton(L10n.Get("ThatsMyDevice"), Next, primary: true));
            buttons.Children.Add(MakeButton(L10n.Get("PickAnotherDevice"), () => { _devicePicker = true; Render(); }));
            details.Children.Add(buttons);
            var bigIcon = new FontIcon { Glyph = "\uE7FC", FontSize = 120, Height = 220, Foreground = Muted }; // tokens: local (illustration size)
            var detectedPicture = DeviceImage(_detected, 300, bigIcon) ?? bigIcon;
            return Split(details, ShellPreview.Device(detectedPicture));
        }

        private UIElement RenderLivingRoom()
        {
            var page = Heading(L10n.Get("PlayFromTheCouch"), L10n.Get("UseXboxCompatibleControllerOrKeyboard"));
            page.Children.Add(Benefit(L10n.Get("MoveAndSelect"), L10n.Get("MoveAndSelectDescription")));
            page.Children.Add(Benefit(L10n.Get("PagesAndOptions"), L10n.Get("PagesAndOptionsDescription")));
            page.Children.Add(Benefit(L10n.Get("GetBackToScarlett"), L10n.Get("GetBackToScarlettDescription")));
            AddAction(L10n.Get("Continue"), Next, primary: true);
            AddAction(L10n.Get("StartScarlettAtSignIn"), EnableLivingRoomStartup);
            AddBack();
            return Split(page, ControllerMapPreview.Create(null));
        }

        private async void EnableLivingRoomStartup()
        {
            _busy = true;
            try
            {
                var task = await StartupTask.GetAsync("ScarlettStartup");
                var result = task.State;
                if (result == StartupTaskState.Disabled) result = await task.RequestEnableAsync();
                Hint.Text = result is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy
                    ? L10n.Get("ScarlettWillStartWhenSignInToWindows") : L10n.Get("EnableScarlettInStartupApps");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Startup] {ex.Message}");
                Hint.Text = L10n.Get("EnableScarlettInStartupApps");
            }
            finally { _busy = false; }
        }

        private UIElement RenderDeviceControl()
        {
            var details = Heading(L10n.Get("DeviceControl"),
                L10n.Format("ChooseWhatManagesPowerOnYour", _detected?.Name));
            details.Children.Add(Benefit(L10n.Get("InGameMenu"), LegionModel.Current != null
                ? L10n.Get("PressLegionLToResumeSuspendAdjust")
                : L10n.Get("PressCommandCenterToResumeSuspend")));
            details.Children.Add(Benefit(L10n.Get("PerGameTDP"), L10n.Get("SetSeparateWattLimitsBatteryPluggedIn")));
            details.Children.Add(Benefit(L10n.Get("SavePowerWhenYouSuspend"), L10n.Get("LowerPowerLimitWhenGamesSuspended")));
            if (_detected?.IsExperimental == true)
                details.Children.Add(Text(PowerService.Oem(L10n.Get("ExperimentalPowerControlNote")), TypeRamp.Body, Muted));
            if (string.IsNullOrEmpty(Hint.Text))
                Hint.Text = L10n.Get("WindowsMayAskAdministratorApprovalChange");

            // Scarlett, then each control app Settings' Performance control lists (and the app in control if it isn't one
            // of them), each named. The one in control now is the filled button: "Keep" it, or "Use" another.
            bool active = PowerService.ScarlettControl;
            string owner = PowerService.ControlOwner.Id;
            AddAction(active ? L10n.Get("KeepScarlettControl") : L10n.Get("EnableScarlettControl"), () => SetDeviceControl(null), active);
            foreach (var app in PowerService.SetupControlChoices)
            {
                bool current = !active && app.Id == owner;
                string id = app.Id;
                AddAction(PowerService.Oem(L10n.Get(current ? "KeepArmouryCrate" : "UseArmouryCrate"), app.Name), () => SetDeviceControl(id), current);
            }
            AddBack();
            return Split(details, ShellPreview.GameMenu(GameMenuSurface.MenuTabs));
        }

        /// <summary>Hand the device to Scarlett (null) or to a control app (a ControlSoftware id), as Settings does.</summary>
        private async void SetDeviceControl(string? target)
        {
            if (_busy) return;
            _requestedDeviceControl = new ControlRequest(target);
            _busy = true;
            foreach (var button in _actions.Keys) button.IsEnabled = false;
            Hint.Text = L10n.Get("WaitingForWindowsApproval");
            try
            {
                // An app Scarlett can't switch off itself (Handheld Companion) has to be closed first. Keeping what is in
                // control changes nothing, so nothing is in its way.
                bool keeping = target == null ? PowerService.ScarlettControl
                    : !PowerService.ScarlettControl && PowerService.ControlOwner.Id == target;
                if (!keeping && await PowerService.SwitchBlockedByAsync(target) is { } blocking)
                    _error = L10n.Format("CloseAppToSwitchDeviceControl", blocking);
                else if (await PowerService.SwitchControlAsync(target))
                {
                    Next();
                    return;
                }
                else _error = L10n.Get("DeviceControlStayedAsItWas");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Onboarding] device control failed: {ex.Message}");
                _error = L10n.Get("CouldntChangeDeviceControlChooseAgain");
            }
            finally
            {
                _busy = false;
                foreach (var button in _actions.Keys) button.IsEnabled = true;
            }
            Render();
        }

        /// <summary>The device went where this page last asked for (a switch that finished after the page gave up on it).</summary>
        private void OnDeviceControlChanged(bool scarlett)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (Visibility == Visibility.Visible && !_busy && _step == Step.DeviceControl
                    && _requestedDeviceControl is { } request
                    && (request.Target == null ? scarlett : !scarlett && SettingsStore.Data.DeviceControlApp == request.Target)) Next();
            });
        }

        /// <summary>Where the Device control page asked the device to go: Scarlett (null) or a control app's id.</summary>
        private readonly record struct ControlRequest(string? Target);

        private UIElement RenderQuickResume()
        {
            var page = Heading(L10n.Get("HowShouldQuickResumeWork"),
                L10n.Get("ScarlettCanSuspendCurrentGameWhen"));
            var choices = Split(
                Choice(L10n.Get("AutomaticallySuspend"), L10n.Get("KeepPlaceFreeMemoryGamePlay"), _autoSuspend,
                    () => { _autoSuspend = true; Next(); }, ShellPreview.QuickResumeRow(suspended: true), badge: L10n.Get("Recommended")),
                Choice(L10n.Get("LeaveGamesRunning"), L10n.Get("SwitchGamesWithoutAutomaticallySuspendingThem"), !_autoSuspend,
                    () => { _autoSuspend = false; Next(); }, ShellPreview.QuickResumeRow(suspended: false)));
            choices.Margin = new Thickness(0, 8, 0, 0);
            page.Children.Add(choices);
            Hint.Text = L10n.Get("AConfirmBBack");
            return page;
        }

        private UIElement RenderUpdates()
        {
            var page = Heading(L10n.Get("HowShouldScarlettUpdate"),
                L10n.Get("NewVersionsBringFixesFeaturesCan"));
            var choices = new StackPanel { Spacing = 10, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var (id, title, description) in new[]
            {
                ("auto", L10n.Get("InstallUpdatesAutomatically"), L10n.Get("InstallUpdatesAutomaticallyDescription2")),
                ("notify", L10n.Get("TellMeWhenTheresAnUpdate"), L10n.Get("TellMeWhenTheresAnUpdateDescription")),
                ("off", L10n.Get("DontTellMe"), L10n.Get("DontTellMeDescription")),
            })
            {
                var choice = Choice(title, description, _updates == id, () => { _updates = id; Next(); });
                choices.Children.Add(choice);
                if (_updates == id) _initialFocus = choice;
            }
            page.Children.Add(choices);
            Hint.Text = L10n.Get("AConfirmBBack");
            return page;
        }

        private UIElement RenderHome()
        {
            var page = Heading(L10n.Get("WhereShouldQuickResumeGo"), L10n.Get("MoveBetweenOptionsPreviewWhereSuspended"));
            var preview = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var layouts = new[]
            {
                (Id: "row", Title: L10n.Get("Row"), Description: L10n.Get("SuspendedAndRecentGamesTogether")),
                (Id: "strip", Title: L10n.Get("Strip"), Description: L10n.Get("QuickResumeAboveYourRecentGames")),
                (Id: "dock", Title: L10n.Get("Panel"), Description: L10n.Get("SuspendedGamesBesideTheSpotlight")),
            };
            int previewed = -1;
            void ShowPreview(string layout, int index)
            {
                _layoutFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < _layoutChoices.Count; i++)
                    _layoutChoices[i].Button.BorderBrush = i == index ? White : Outline;
                preview.Content = ShellPreview.Home(layout, HomeTheme.FromId(_homeTheme), gamePass: _showGamePass, store: _showStore, friends: _showFriends);
            }

            foreach (var layout in layouts)
            {
                int index = _layoutChoices.Count;
                var button = Choice(layout.Title, layout.Description, false, () => { _homeLayout = layout.Id; Next(); });
                void Browse()
                {
                    if (index < _layoutChoices.Count && ReferenceEquals(_layoutChoices[index].Button, button))
                        ShowPreview(layout.Id, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                _layoutChoices.Add((button, Browse));
                page.Children.Add(button);
            }
            _initialFocus = _layoutChoices[0].Button;
            _layoutChoices[0].ShowPreview();
            Hint.Text = L10n.Get("AConfirmBBack");
            return Split(page, preview);
        }

        private UIElement RenderTheme()
        {
            var page = Heading(L10n.Get("PickATheme"), L10n.Get("HowGamesOnHomeLookCan"));
            var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
            var themes = HomeTheme.All;
            int previewed = -1;
            void ShowPreview(HomeTheme theme, int index)
            {
                _layoutFocus = index;
                if (previewed == index) return;
                previewed = index;
                for (int i = 0; i < _layoutChoices.Count; i++)
                    _layoutChoices[i].Button.BorderBrush = i == index ? White : Outline;
                preview.Content = ShellPreview.Home(_homeLayout, theme, gamePass: _showGamePass, store: _showStore, friends: _showFriends);
            }
            foreach (var theme in themes)
            {
                int index = _layoutChoices.Count;
                var button = Choice(theme.Title, theme.Description, false, () => { _homeTheme = theme.Id; Next(); });
                void Browse()
                {
                    if (index < _layoutChoices.Count && ReferenceEquals(_layoutChoices[index].Button, button))
                        ShowPreview(theme, index);
                }
                button.GotFocus += (_, _) => Browse();
                button.PointerMoved += (_, _) => Browse();
                _layoutChoices.Add((button, Browse));
                page.Children.Add(button);
            }
            int start = Math.Max(0, Array.FindIndex(themes, theme => theme.Id == _homeTheme));
            _initialFocus = _layoutChoices[start].Button;
            _layoutChoices[start].ShowPreview();
            Hint.Text = L10n.Get("AConfirmBBack");
            return Split(page, preview);
        }

        private UIElement RenderPages()
        {
            var page = Heading(L10n.Get("ChooseWhatScarlettShows"), L10n.Get("TurnOptionalPagesHomeDetailsOn"));
            var tabs = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void RefreshTabs() => tabs.Content = ShellPreview.Navigation(_showGamePass, _showStore, _showFriends);
            RefreshTabs();

            var rows = new StackPanel { Spacing = 7 };
            rows.Children.Add(DetailRow(L10n.Get("HomeAndLibrary"), L10n.Get("YourRecentGamesAndFullLibrary"), "\uE80F", Text(L10n.Get("AlwaysShown"), TypeRamp.Body, Muted)));
            var gamePass = Switch(L10n.Get("GamePass"), _showGamePass, value => { _showGamePass = value; RefreshTabs(); });
            rows.Children.Add(DetailRow(L10n.Get("GamePass"), L10n.Get("BrowseAndInstallGamePassGames"), "\uE7FC", gamePass));
            rows.Children.Add(DetailRow(L10n.Get("Store"), L10n.Get("BrowseDealsAndNewReleases"), "\uE719",
                Switch(L10n.Get("Store"), _showStore, value => { _showStore = value; RefreshTabs(); })));
            rows.Children.Add(DetailRow(L10n.Get("Friends"), L10n.Get("SeeWhatSteamEpicXboxFriends"), "\uE716",
                Switch(L10n.Get("Friends"), _showFriends, value => { _showFriends = value; RefreshTabs(); })));
            rows.Children.Add(DetailRow(L10n.Get("TimePlayedAndAchievements"), L10n.Get("UnderEachGameOnHomeOn"), "\uE734",
                Switch(L10n.Get("TimePlayedAndAchievements"), _showPlayStats, value => _showPlayStats = value)));
            _initialFocus = gamePass;

            var preview = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
            preview.Children.Add(Text(L10n.Get("VisibleTabs"), TypeRamp.Subtitle, Muted, strong: true));
            preview.Children.Add(tabs);
            page.Children.Add(Split(rows, preview));
            AddAction(L10n.Get("Continue"), Next, primary: true);
            AddBack();
            Hint.Text = L10n.Get("ATogglePageSettingsHome");
            return page;
        }

        internal static ToggleSwitch Switch(string name, bool enabled, Action<bool> update)
        {
            var toggle = new ToggleSwitch
            {
                IsOn = enabled, OnContent = L10n.Get("On"), OffContent = L10n.Get("Off"), MinWidth = 94, FocusVisualPrimaryBrush = Palette.FocusRingBrush,
            };
            AutomationProperties.SetName(toggle, L10n.Format("PageName", name));
            toggle.Toggled += (_, _) => update(toggle.IsOn);
            return toggle;
        }

        internal static Border DetailRow(string title, string detail, string glyph, FrameworkElement right)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.TitleSmall, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Text(title, TypeRamp.Subtitle, strong: true));
            text.Children.Add(Text(detail, TypeRamp.BodySmall, Muted));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            row.Children.Add(right);
            return new Border { Background = SurfaceBrush, Child = row, Padding = new Thickness(15, 7, 12, 7), CornerRadius = Shape.CornerLarge };
        }

        private UIElement RenderSteamGridDb()
        {
            var page = Heading(L10n.Get("CommunityArtwork"), L10n.Get("SteamGridDBAddsCommunityMadeCoversBanners"));
            Hint.Text = L10n.Get("YouCanChangeThisLaterInSettingsAccounts");

            if (ArtworkService.ApiKey != null)
            {
                page.Children.Add(Text(L10n.Get("YourSteamGridDBKeyIsAlreadySet"), TypeRamp.Subtitle, Muted));
                AddAction(L10n.Get("Continue"), Next, primary: true);
                AddBack();
                return Split(page, ShellPreview.Artwork());
            }

            page.Children.Add(Text(L10n.Get("SignSteamGridDBCreateAPIKeyPreferences"), TypeRamp.Subtitle, Muted));
            var keyBox = new PasswordBox
            {
                Header = L10n.Get("SteamGridDBAPIKey"),
                PlaceholderText = L10n.Get("PasteYourAPIKey"),
                PasswordRevealMode = PasswordRevealMode.Hidden,
                MaxWidth = 540,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            keyBox.Unloaded += (_, _) => keyBox.Password = "";
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            buttons.Children.Add(MakeButton(L10n.Get("OpenSteamGridDB"), async () =>
            {
                try
                {
                    if (await Windows.System.Launcher.LaunchUriAsync(SteamGridDbPreferences)) return;
                }
                catch { }
                if (keyBox.IsLoaded) Hint.Text = L10n.Get("CouldnOpenSteamGridDBVisitSteamgriddbCom");
            }));
            buttons.Children.Add(MakeButton(L10n.Get("PasteKey"), async () =>
            {
                try
                {
                    var clipboard = Clipboard.GetContent();
                    if (clipboard.Contains(StandardDataFormats.Text))
                    {
                        string value = (await clipboard.GetTextAsync()).Trim();
                        if (!keyBox.IsLoaded) return;
                        if (value.Length > 0) { keyBox.Password = value; return; }
                    }
                }
                catch { }
                if (keyBox.IsLoaded) Hint.Text = L10n.Get("CopyAPIKeyFromSteamGridDBThen");
            }));
            page.Children.Add(buttons);
            page.Children.Add(keyBox);

            AddAction(L10n.Get("SaveKeyAndContinue"), () =>
            {
                string key = keyBox.Password.Trim();
                if (key.Length == 0 || key.Any(char.IsWhiteSpace))
                {
                    Hint.Text = L10n.Get("PasteAPIKeyFromSteamGridDBSelect");
                    return;
                }
                if (!SecretStore.Set("SteamGridDB", key))
                {
                    Hint.Text = L10n.Get("WindowsCouldnSaveKeyTryAgain");
                    return;
                }
                ArtworkService.ClearMisses();
                Next();
            }, primary: true);
            AddAction(L10n.Get("SkipForNow"), Next);
            AddBack();
            page.Children.Add(Text(L10n.Get("ScarlettCanFetchArtworkFromStores"), TypeRamp.BodyLarge, Muted));
            return Split(page, ShellPreview.Artwork());
        }

        private void Finish()
        {
            var settings = SettingsStore.Data;
            settings.DeviceProfile = _device.Id;
            settings.AutoSuspendOnSwitch = _autoSuspend;
            settings.HomeQuickResume = _homeLayout;
            settings.HomeTileStyle = _homeTheme;
            settings.HideGamePass = !_showGamePass;
            settings.HideStore = !_showStore;
            settings.HideFriends = !_showFriends;
            settings.HidePlayStats = !_showPlayStats;
            settings.AutoUpdate = _updates == "auto";
            settings.UpdateNotify = _updates != "off";
            settings.XboxArtworkUpdateSeen = true;
            settings.OnboardingCompleted = true;
            // A fresh install has nothing to catch up on: the "Scarlett updated" screen counts from this version.
            settings.LastSeenVersion = UpdateFlow.Format(UpdateCheck.Installed);
            settings.SeenUpdateSteps = UpdatePage.StepIds.ToList();
            // The new-feature pages shown here, saved as the update screen saves them (after the device, which they go by).
            foreach (var step in _shown.Append(_step))
                if (FeatureId(step) is { } id) FeatureSteps.Get(id).Apply(_features);
            SettingsStore.Save();
            DebugLogger.Log($"[Onboarding] completed for {_device.Id}");
            Completed?.Invoke();
        }

        /// <summary>After setup: open "Add emulated games" on Home once the welcome tour is over.</summary>
        internal bool OpenEmulatedGames => _features.OpenEmulatedGames;

        /// <summary>After setup: turn LaunchBox metadata on and download its database (asked on the emulated games page).</summary>
        internal bool GetLaunchBox => _features.GetLaunchBox;

        private void Next()
        {
            _error = null;
            _requestedDeviceControl = null;
            // The page on screen counts as answered from here: the holds go by the Device control answer once it's given.
            _shown.Add(_step);
            var order = Order();
            int at = order.IndexOf(_step);
            if (at + 1 >= order.Count)
            {
                _shown.RemoveAt(_shown.Count - 1);
                Finish();
                return;
            }
            _step = order[at + 1];
            Render();
        }

        // ── Which pages ─────────────────────────────────────────────────

        private bool LivingRoomChosen => _device.Id == DeviceProfile.DesktopId;

        /// <summary>The pages in order for the device chosen, with the page on screen kept in.</summary>
        private List<Step> Order() => SetupFlow.Order(FactsFor(LivingRoomChosen), _step);

        /// <summary>Scarlett's control as the holds see it: until the Device control page is answered, as if it were on.</summary>
        private bool ControlForHolds => PowerService.ScarlettControl || (PowerService.HardwareSupported && !_shown.Contains(Step.DeviceControl));

        /// <summary>
        /// Judged by the device chosen here, which isn't saved until Finish, so not by DeviceProfile.IsLivingRoom (nor
        /// PowerButtonService.CanRun or ShellPage.HoldShortcutSlots(), which go by it).
        /// </summary>
        private SetupFlow.Facts FactsFor(bool livingRoom) => new(
            LivingRoom: livingRoom,
            DeviceControl: PowerService.HardwareSupported,
            HoldShortcuts: ShellPage.HoldShortcutSlots(livingRoom, ControlForHolds).Length > 0,
            EnhancedSleep: _features.SleepCanRun(livingRoom),
            Hibernate: _features.HibernateCanRun(livingRoom) && _features.WantsHibernate,
            SleepAnimation: _features.WantsSleepAnimation,
            EmulatedGames: _features.WantsEmulatedGames,
            QuickAccess: _features.QuickAccessCanRun(livingRoom));

        /// <summary>The pages that are FeatureSteps', by their id there.</summary>
        private static string? FeatureId(Step step) => step switch
        {
            Step.Colors => FeatureSteps.ColorsId,
            Step.HoldShortcuts => FeatureSteps.HoldShortcutsId,
            Step.EnhancedSleep => FeatureSteps.EnhancedSleepId,
            Step.Hibernate => FeatureSteps.HibernateId,
            Step.SleepAnimation => FeatureSteps.SleepAnimationId,
            Step.EmulatedGames => FeatureSteps.EmulatedGamesId,
            Step.SettingsLayout => FeatureSteps.SettingsLayoutId,
            Step.AchievementPopups => FeatureSteps.AchievementPopupsId,
            Step.QuickAccess => FeatureSteps.QuickAccessId,
            Step.Community => FeatureSteps.DiscordId,
            _ => null,
        };

        private void Back()
        {
            if (_busy) return;
            _error = null;
            _requestedDeviceControl = null;
            if (IsShowingAccount(AccountPage.EpicWeb) || IsShowingAccount(AccountPage.EpicCode))
            {
                ShowAccount(AccountPage.Epic);
                return;
            }
            if (IsShowingAccount(AccountPage.Steam) || IsShowingAccount(AccountPage.Epic) || IsShowingAccount(AccountPage.Xbox))
            {
                ShowAccount(AccountPage.List);
                return;
            }
            if (_shown.Count > 0)
            {
                _step = _shown[^1];
                _shown.RemoveAt(_shown.Count - 1);
            }
            else if (_devicePicker && _detected != null) { _device = _detected; _devicePicker = false; }
            Render();
        }

        private void AddBack() => AddAction(L10n.Get("Back"), Back);

        private Button AddAction(string label, Action action, bool primary = false)
        {
            var button = MakeButton(label, action, primary);
            Actions.Children.Add(button);
            return button;
        }

        /// <summary>A choice's name, with <paramref name="badge"/> ("Recommended") beside it. Shared with UpdatePage.</summary>
        internal static FrameworkElement ChoiceTitle(string label, string? badge)
        {
            if (badge == null) return Text(label, TypeRamp.Subtitle, strong: true);
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            title.Children.Add(Text(label, TypeRamp.Subtitle, strong: true));
            title.Children.Add(new Border
            {
                Background = White, CornerRadius = Shape.CornerSmall, Padding = new Thickness(8, 2, 8, 3), VerticalAlignment = VerticalAlignment.Center,
                Child = Text(badge, TypeRamp.Label, new SolidColorBrush(Palette.TextOnLight), strong: true),
            });
            return title;
        }

        private Button Choice(string label, string? description, bool selected, Action action, FrameworkElement? preview = null, string? badge = null)
        {
            var column = new StackPanel { Spacing = 4 };
            column.Children.Add(ChoiceTitle(label, badge));
            if (description != null) column.Children.Add(Text(description, TypeRamp.Body, Muted));
            if (preview != null)
            {
                preview.MaxHeight = 126;
                preview.Margin = new Thickness(0, 5, 0, 0);
                column.Children.Add(preview);
            }
            var button = MakeButton(column, action);
            button.Padding = new Thickness(13, 7, 13, 7);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (selected) button.BorderBrush = White;
            AutomationProperties.SetName(button, label);
            return button;
        }

        private Button MakeButton(object content, Action action, bool primary = false)
        {
            var button = new Button
            {
                Content = content, MinHeight = 46, Padding = new Thickness(16, 10, 16, 10),
                CornerRadius = Shape.CornerLarge, Background = primary ? White : SurfaceBrush,
                Foreground = primary ? new SolidColorBrush(Palette.TextOnLight) : White, BorderBrush = Outline,
                BorderThickness = new Thickness(1), FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold,
                // The ring in the highlight color, as on Home; the shared brush follows the Colors page as it changes.
                UseSystemFocusVisuals = true, FocusVisualPrimaryBrush = Palette.FocusRingBrush,
            };
            _actions.Add(button, action);
            button.Click += (_, _) => { if (!_busy) action(); };
            return button;
        }

        private void OnPad(PadButton button)
        {
            if (_busy || Visibility != Visibility.Visible) return;
            if (button == PadButton.B) { Back(); return; }
            if (_layoutChoices.Count > 0 && (button is PadButton.Up or PadButton.Down))
            {
                int next = Math.Clamp(_layoutFocus + (button == PadButton.Up ? -1 : 1), 0, _layoutChoices.Count - 1);
                if (next != _layoutFocus)
                {
                    var choice = _layoutChoices[next];
                    choice.ShowPreview();
                    choice.Button.Focus(FocusState.Programmatic);
                    UiSound.Play(ElementSoundKind.Focus);
                }
                return;
            }

            var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control ?? _initialFocus : _initialFocus;
            if (button == PadButton.A && _layoutChoices.Count > 0)
                focused = _layoutChoices[_layoutFocus].Button;
            if ((button is PadButton.Left or PadButton.Right) && focused is Button cycling && _cycles.TryGetValue(cycling, out var cycle))
            {
                cycle(button == PadButton.Left ? -1 : 1);
                UiSound.Play(ElementSoundKind.Focus);
                return;
            }
            if (button == PadButton.A && focused is ToggleSwitch toggle)
            {
                toggle.IsOn = !toggle.IsOn;
                UiSound.Play(ElementSoundKind.Invoke);
                return;
            }
            if (button == PadButton.A && focused is Button selected && _actions.TryGetValue(selected, out var action))
            {
                UiSound.Play(ElementSoundKind.Invoke);
                action();
                return;
            }

            var direction = button switch
            {
                PadButton.Left => FocusNavigationDirection.Left,
                PadButton.Right => FocusNavigationDirection.Right,
                PadButton.Up => FocusNavigationDirection.Up,
                PadButton.Down => FocusNavigationDirection.Down,
                _ => FocusNavigationDirection.None,
            };
            if (direction == FocusNavigationDirection.None
                || !FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = Surface }))
                return;
            // Down from the page lands on whichever action sits nearest under it, often Back. Go to the first one
            // (Continue) instead; Left and Right move along the actions from there.
            if (button == PadButton.Down && !ReferenceEquals(focused?.Parent, Actions) && XamlRoot is { } xamlRoot
                && FocusManager.GetFocusedElement(xamlRoot) is Button landed && ReferenceEquals(landed.Parent, Actions)
                && Actions.Children.OfType<Button>().FirstOrDefault(action => action.Visibility == Visibility.Visible) is { } first
                && !ReferenceEquals(first, landed))
                first.Focus(FocusState.Keyboard);
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>
        /// Show a browse list's preview once the selection has rested for a moment, as the update screen does (see
        /// UpdatePage.ShowPreviewSoon): the sleep animation previews can't be swapped on every step of a held Up or Down.
        /// </summary>
        private void ShowPreviewSoon(Action show)
        {
            _pendingPreview = show;
            if (_previewTimer == null)
            {
                _previewTimer = DispatcherQueue.CreateTimer();
                _previewTimer.Interval = TimeSpan.FromMilliseconds(140);
                _previewTimer.IsRepeating = false;
                _previewTimer.Tick += (_, _) =>
                {
                    var pending = _pendingPreview;
                    _pendingPreview = null;
                    if (Visibility == Visibility.Visible) pending?.Invoke();
                };
            }
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        private void StopPreviewSwap()
        {
            _previewTimer?.Stop();
            _pendingPreview = null;
        }

        // ── Hosting the feature steps ───────────────────────────────────

        bool IFeatureStepHost.LivingRoom => LivingRoomChosen;
        bool IFeatureStepHost.ScarlettControl => ControlForHolds;
        bool IFeatureStepHost.OnLastPage => Order()[^1] == _step;
        Control? IFeatureStepHost.InitialFocus { set => _initialFocus = value; }
        List<(Button Button, Action ShowPreview)> IFeatureStepHost.Browse => _layoutChoices;
        int IFeatureStepHost.BrowseFocus { set => _layoutFocus = value; }
        Button IFeatureStepHost.AddAction(string label, Action action, bool primary) => AddAction(label, action, primary);
        void IFeatureStepHost.AddBack() => AddBack();
        Button IFeatureStepHost.MakeButton(object content, Action action, bool primary) => MakeButton(content, action, primary);
        Button IFeatureStepHost.Choice(string label, string? description, bool selected, Action action, string? badge) =>
            Choice(label, description, selected, action, badge: badge);
        void IFeatureStepHost.SetHint(string text) => Hint.Text = text;
        void IFeatureStepHost.Next() => Next();
        void IFeatureStepHost.AddCycle(Button button, Action<int> cycle) => _cycles[button] = cycle;
        void IFeatureStepHost.ShowPreviewSoon(Action show) => ShowPreviewSoon(show);
        bool IFeatureStepHost.IsOnScreen(string id) => Visibility == Visibility.Visible && FeatureId(_step) == id;

        void IFeatureStepHost.PagesChanged()
        {
            if (Visibility == Visibility.Visible) RenderProgress();
        }

        internal static StackPanel Heading(string title, string body, string? context = null)
        {
            var column = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            if (context != null) column.Children.Add(Text(context, TypeRamp.BodyLarge, Muted));
            column.Children.Add(Text(title, TypeRamp.Display, strong: true));
            column.Children.Add(Text(body, TypeRamp.Subtitle, Muted));
            return column;
        }

        internal static Grid Split(FrameworkElement first, FrameworkElement second)
        {
            var grid = new Grid { ColumnSpacing = 26, VerticalAlignment = VerticalAlignment.Center };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(first);
            grid.Children.Add(second);
            Grid.SetColumn(second, 1);
            return grid;
        }

        internal static StackPanel Benefit(string title, string description)
        {
            var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 0) };
            panel.Children.Add(Text(title, TypeRamp.Subtitle, strong: true));
            panel.Children.Add(Text(description, TypeRamp.Body, Muted));
            return panel;
        }

        internal static TextBlock Text(string text, double size, Brush? foreground = null, bool strong = false) => new()
        {
            Text = text, FontSize = size, FontWeight = strong ? TypeRamp.Bold : TypeRamp.Regular,
            Foreground = foreground ?? White, TextWrapping = TextWrapping.Wrap,
        };

        /// <summary>
        /// The device's picture. For an Ally, ASUS's product image, downloaded the first time it's needed (see
        /// DevicePhotos): until it has arrived, or if it can't be downloaded (offline), <paramref name="placeholder"/>
        /// shows instead. For a Legion Go, Scarlett's own drawing of it.
        /// </summary>
        internal static FrameworkElement? DeviceImage(DeviceProfile device, double height, FrameworkElement? placeholder = null)
        {
            if (LegionDrawing.Front(device.Id, thumbnail: height < 100) is { } drawing)
                return new Viewbox { Child = drawing, MaxHeight = height, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            if (device.Ally is not { } ally || DevicePhotos.Info(ally.BoardPrefix, "front") == null) return null;
            var image = new Image
            {
                MaxHeight = height, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0, OpacityTransition = new ScalarTransition { Duration = Motion.Normal },
            };
            image.ImageOpened += (_, _) =>
            {
                image.Opacity = 1;
                if (placeholder != null) placeholder.Visibility = Visibility.Collapsed;
            };
            image.ImageFailed += (_, e) => DebugLogger.Log($"[Onboarding] device picture failed: {e.ErrorMessage}");
            var holder = new Grid { VerticalAlignment = VerticalAlignment.Center };
            if (placeholder != null) holder.Children.Add(placeholder);
            holder.Children.Add(image);
            Show();
            return holder;

            async void Show()
            {
                if (!await DevicePhotos.EnsureAsync(ally.BoardPrefix, "front")) return;
                image.Source = new BitmapImage(DevicePhotos.Uri(ally.BoardPrefix, "front")) { DecodePixelHeight = (int)Math.Max(80, height * 2) };
            }
        }
    }
}
