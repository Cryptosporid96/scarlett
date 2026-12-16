using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace ScarlettSetup
{
    public partial class MainWindow : Window
    {
        private static readonly string[] NavTitles = { "Welcome", "Check your PC", "Install", "Ready" };
        private readonly string _version = Setup.Display(Assembly.GetExecutingAssembly().GetName().Version);
        private Setup _setup;
        private int _page;
        private bool _running;
        private bool _homeIsScarlett;

        public MainWindow() : this(false) { }

        public MainWindow(bool update)
        {
            InitializeComponent();
            VersionText.Text = $"Version {_version}\nFree and open source (MIT)";
            SourceInitialized += (s, e) => UseDarkTitleBar();
            Closing += (s, e) => { if (_running) e.Cancel = true; };
            ShowPage(0);
            Loaded += (s, e) =>
            {
                if (!update)
                {
                    InstallButton.Focus();
                    return;
                }

                OnStart(s, e);
                if (CheckNext.IsEnabled) OnInstall(s, e);
            };
            new GamepadNavigation(this, PageButtons, GamepadBack);
        }

        /// <summary>The current page's buttons, left to right, for <see cref="GamepadNavigation"/>.</summary>
        private Button[] PageButtons()
        {
            switch (_page)
            {
                case 0: return new[] { InstallButton, LicenseButton };
                case 1: return new[] { CheckNext, BackButton };
                case 2: return new[] { RetryButton, LogButton };
                default: return _opening ? new Button[0] : new[] { ReadyPrimary, ReadySecondary, ReadyClose };
            }
        }

        private bool GamepadBack()
        {
            if (_page != 1 || _running) return false;
            OnBack(BackButton, new RoutedEventArgs());
            return true;
        }

        // ── Pages ───────────────────────────────────────────────────────────────

        private void ShowPage(int page)
        {
            _page = page;
            WelcomePage.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
            CheckPage.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
            InstallPage.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
            ReadyPage.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;

            Nav.Children.Clear();
            for (int i = 0; i < NavTitles.Length; i++)
                Nav.Children.Add(NavRow(i, NavTitles[i], i < page ? StepState.Done : i == page ? StepState.Working : StepState.Waiting));
        }

        private UIElement NavRow(int index, string title, StepState state)
        {
            bool current = state == StepState.Working;
            var badge = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                Background = current ? Brush("#111111") : state == StepState.Done ? Brush("#3E4541") : Brushes.Transparent,
                BorderBrush = Brush("#6E7671"), BorderThickness = new Thickness(state == StepState.Waiting ? 1.5 : 0),
                Child = state == StepState.Done
                    ? (UIElement)Check("#ECEEED", 11)
                    : new TextBlock { Text = (index + 1).ToString(), FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = current ? Brushes.White : Brush("#A3ABA6"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(badge);
            row.Children.Add(new TextBlock { Text = title, Margin = new Thickness(12, 0, 0, 0), FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Medium, Foreground = current ? Brush("#111111") : state == StepState.Done ? Brush("#C4CAC6") : Brush("#A3ABA6") });
            return new Border { Child = row, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(10), Background = current ? Brushes.White : Brushes.Transparent };
        }

        // ── Welcome → Check ─────────────────────────────────────────────────────

        private void OnStart(object sender, RoutedEventArgs e)
        {
            CheckList.Children.Clear();
            bool windowsOk = Setup.WindowsSupported;
            bool xbox = Setup.XboxModeAvailable;
            bool handheld = xbox && Setup.XboxModeHandheldEdition;

            CheckList.Children.Add(CheckRow(windowsOk ? StepState.Done : StepState.Failed,
                $"Windows 11, version 24H2 (build {Setup.MinimumBuild}.{Setup.MinimumUpdate}) or later",
                windowsOk ? Setup.WindowsVersionText
                : Setup.WindowsBuild == Setup.MinimumBuild
                    ? $"{Setup.WindowsVersionText}. Install the latest updates in Settings › Windows Update, then run setup again."
                    : $"{Setup.WindowsVersionText}. Update Windows, then run setup again."));
            CheckList.Children.Add(CheckRow(handheld ? StepState.Done : StepState.Waiting,
                "Xbox mode, handheld edition",
                handheld ? "Found"
                : xbox ? "This PC has the limited edition, which doesn't allow a custom home screen. Scarlett still installs; the README explains how to switch."
                : "Not found on this PC. Scarlett still installs and works as a launcher from the desktop.", warn: !handheld));
            CheckList.Children.Add(Setup.DeveloperModeOn
                ? CheckRow(StepState.Done, "Developer Mode", "On")
                : CheckRow(StepState.Waiting, "Developer Mode, just while installing",
                    "Windows needs it to let Scarlett be an Xbox mode home app. Setup turns it on for a moment and back off right after", info: true));
            CheckList.Children.Add(CheckRow(StepState.Waiting, "Scarlett’s signing certificate",
                "Trusted during install, so Windows can verify Scarlett’s packages", info: true));

            CheckNext.IsEnabled = windowsOk;
            CheckHint.Text = windowsOk ? "Everything Scarlett needs is here" : "Scarlett can’t be installed on this version of Windows";
            ShowPage(1);
            if (windowsOk) CheckNext.Focus();
        }

        private void OnBack(object sender, RoutedEventArgs e)
        {
            ShowPage(0);
            InstallButton.Focus();
        }

        private void OnLicense(object sender, RoutedEventArgs e) => Setup.OpenAsUser("https://github.com/Eltarras/scarlett/blob/main/LICENSE");

        // ── Install ─────────────────────────────────────────────────────────────

        private async void OnInstall(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            _running = true;
            _setup = new Setup();
            _setup.Changed += () => Dispatcher.BeginInvoke(new Action(RenderInstall));
            InstallTitle.Text = "Installing Scarlett";
            ErrorText.Visibility = Visibility.Collapsed;
            InstallButtons.Visibility = Visibility.Collapsed;
            ShowPage(2);
            RenderInstall();

            try
            {
                await _setup.RunAsync();
                _running = false;
                ShowReady();
            }
            catch (Exception ex)
            {
                _running = false;
                Setup.Log("FAILED: " + ex);
                _setup.Fail("Failed");
                InstallTitle.Text = "Scarlett couldn’t be installed";
                string details = (ex as SetupException)?.Details;
                ErrorText.Text = (ex is SetupException ? ex.Message : "Something went wrong: " + ex.Message)
                               + (string.IsNullOrWhiteSpace(details) ? "" : "\n\n" + Shorten(details))
                               + "\n\nThe log shows which steps finished.";
                ErrorText.Visibility = Visibility.Visible;
                InstallButtons.Visibility = Visibility.Visible;
                RenderInstall();
                RetryButton.Focus();
            }
        }

        private void RenderInstall()
        {
            if (_setup == null) return;
            Bar.Width = Math.Max(0, (Bar.Parent as Grid).ActualWidth * _setup.Progress);
            int pct = (int)Math.Round(_setup.Progress * 100);
            ProgressText.Text = _setup.Progress >= 1 ? "All done" : $"{pct}%";
            StepList.Children.Clear();
            foreach (var step in _setup.Steps)
                StepList.Children.Add(InstallRow(step));
        }

        private static string Shorten(string s)
        {
            s = s.Trim();
            int cut = s.IndexOf("NOTE:", StringComparison.OrdinalIgnoreCase);
            if (cut > 0) s = s.Substring(0, cut).Trim();
            return s.Length > 420 ? s.Substring(0, 420) + "…" : s;
        }

        // ── Ready ───────────────────────────────────────────────────────────────

        private void ShowReady()
        {
            _homeIsScarlett = HomeAppIsScarlett();
            bool handheld = Setup.XboxModeAvailable && Setup.XboxModeHandheldEdition;
            ReadyTitle.Text = _setup.WasUpdate ? "Scarlett is up to date" : "You’re all set";
            if (_homeIsScarlett || !handheld)
            {
                ReadyBody.Text = _homeIsScarlett
                    ? "Scarlett is your Xbox mode home screen. On first launch it asks a few quick questions about your device and how you like to play."
                    : "Scarlett is installed. Open it from the Start menu.";
                ReadyPrimary.Content = "Open Scarlett";
                ReadySecondary.Visibility = Visibility.Collapsed;
            }
            else
            {
                ReadyBody.Text = "One last step: in Xbox mode settings, set Choose home app to Scarlett. Then press the Xbox button, or restart, to land in Scarlett.";
                ReadyPrimary.Content = "Choose Scarlett as home app";
                ReadySecondary.Content = "Open Scarlett";
                ReadySecondary.Visibility = Visibility.Visible;
            }
            ShowPage(3);
            ReadyPrimary.Focus();
        }

        private void OnReadyPrimary(object sender, RoutedEventArgs e)
        {
            if (ReadySecondary.Visibility == Visibility.Visible) Setup.OpenXboxModeSettings();
            else OpenScarlett();
        }

        private void OnReadySecondary(object sender, RoutedEventArgs e) => OpenScarlett();

        private bool _opening;

        /// <summary>
        /// Opens Scarlett, and keeps setup on screen until Scarlett's window is up. Closing right away let Windows hand the
        /// screen to whatever was behind setup (the Xbox app, in Xbox mode) before Scarlett appeared.
        /// </summary>
        private async void OpenScarlett()
        {
            if (_opening) return;
            _opening = true;
            var buttons = new[] { ReadyPrimary, ReadySecondary, ReadyClose };
            foreach (var b in buttons) b.IsEnabled = false;
            OpeningSpinner.Child = Badge(StepState.Working, 20);
            OpeningText.Text = "Opening Scarlett…";
            OpeningRow.Visibility = Visibility.Visible;

            bool shown = await Setup.LaunchScarlettAndWaitAsync(TimeSpan.FromSeconds(45));
            if (shown)
            {
                // Scarlett has the foreground now; leave quietly without taking it back.
                await System.Threading.Tasks.Task.Delay(400);
                Close();
                return;
            }

            _opening = false;
            foreach (var b in buttons) b.IsEnabled = true;
            OpeningSpinner.Child = WarnBadge();
            OpeningText.Text = "Scarlett is taking longer than usual to open. Try again, or open it from the Start menu.";
            Activate();
            (ReadySecondary.Visibility == Visibility.Visible ? ReadySecondary : ReadyPrimary).Focus();
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();

        private void OnLog(object sender, RoutedEventArgs e) => Setup.OpenAsUser(Setup.LogPath);

        private static bool HomeAppIsScarlett()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration"))
                    return string.Equals(key?.GetValue("GamingHomeApp") as string, Setup.FamilyName + "!App", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // ── Rows ────────────────────────────────────────────────────────────────

        private UIElement CheckRow(StepState state, string title, string detail, bool warn = false, bool info = false)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = info ? Badge(StepState.Waiting, 30, outline: "#6E7671")
                     : warn ? WarnBadge() : Badge(state, 30);
            grid.Children.Add(icon);
            var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, FontSize = 15.5, FontWeight = FontWeights.Bold });
            text.Children.Add(new TextBlock { Text = detail, FontSize = 13.5, Foreground = Brush("#A3ABA6"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return new Border { Child = grid, Background = Brush("#0FFFFFFF"), CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 14, 20, 14), Margin = new Thickness(0, 0, 0, 8) };
        }

        private UIElement InstallRow(Step step)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(Badge(step.State, 26));
            var title = new TextBlock { Text = step.Title, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center,
                Foreground = step.State == StepState.Waiting ? Brush("#8F9892") : Brush("#ECEEED") };
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);
            var detail = new TextBlock { Text = step.Detail, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center,
                Foreground = step.State == StepState.Failed ? Brush("#FF6B6B") : Brush("#A3ABA6") };
            Grid.SetColumn(detail, 2);
            grid.Children.Add(detail);
            return grid;
        }

        private static FrameworkElement Badge(StepState state, double size, string outline = "#4A524D")
        {
            switch (state)
            {
                case StepState.Done:
                    return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brushes.White, Child = Check("#111111", size * 0.5), VerticalAlignment = VerticalAlignment.Center };
                case StepState.Failed:
                    return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brush("#FF6B6B"), VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "!", FontWeight = FontWeights.ExtraBold, FontSize = size * 0.55, Foreground = Brush("#111111"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                case StepState.Working:
                    var arc = new Ellipse { Width = size, Height = size, StrokeThickness = 3, Stroke = Brushes.White, StrokeDashArray = new DoubleCollection { 4, 100 }, StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform() };
                    var spin = new System.Windows.Media.Animation.DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(0.9))) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
                    arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, spin);
                    var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
                    g.Children.Add(new Ellipse { Stroke = Brush("#33FFFFFF"), StrokeThickness = 3 });
                    g.Children.Add(arc);
                    return g;
                default:
                    return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderBrush = Brush(outline), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
            }
        }

        private static FrameworkElement WarnBadge() => new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderBrush = Brush("#F5B544"), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "!", FontWeight = FontWeights.ExtraBold, FontSize = 15, Foreground = Brush("#F5B544"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        private static UIElement Check(string color, double size) => new Path
        {
            Data = Geometry.Parse("M5,12 L10,17 L19,7"), Stroke = Brush(color), StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = size, Height = size, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        private static SolidColorBrush Brush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        // ── Dark title bar ──────────────────────────────────────────────────────

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void UseDarkTitleBar()
        {
            try
            {
                int on = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
            catch { }
        }
    }
}
