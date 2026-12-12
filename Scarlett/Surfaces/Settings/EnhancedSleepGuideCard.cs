using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Sleep;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using Windows.UI;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Enhanced sleep's setup guide: a card over Settings with one line per step (approve the administrator prompt, sign
    /// out where Windows needs it, press the power button once, ready), ticking each off as it happens. A panel of its own
    /// on top of Settings (as the shell's other prompts are), so it has the controller while it is up and B, ≡ or View
    /// always close it, as they close any panel; closing cancels nothing. While open it reads where the setup stands about
    /// once a second; what it shows is <see cref="EnhancedSleepGuideViewModel"/>'s. The look is the control switch's
    /// progress window's (ControlSwitchWindow).
    /// </summary>
    internal sealed class EnhancedSleepGuideCard
    {
        private static SolidColorBrush Muted => Palette.SharedPaint(Palette.TextTertiary);

        private readonly IShellHost _host;
        private readonly Action _runSetup;
        private readonly Func<(PowerButtonAccessState Access, PowerButtonDaemonState Daemon, bool SetupRunning)> _read;
        private readonly EnhancedSleepGuideViewModel _model;
        private readonly DispatcherQueueTimer _timer;
        private PadPanel? _panel;
        private StackPanel? _list;
        private TextBlock? _help;
        private StackPanel? _hints;

        /// <summary>The card went (B, A when done, or a tap beside it).</summary>
        public event Action? Closed;

        /// <param name="runSetup">Starts Enhanced sleep's one-time setup (its administrator prompt).</param>
        /// <param name="read">Where the setup stands; null reads it from Windows and the daemon (a development preview makes it up).</param>
        public EnhancedSleepGuideCard(IShellHost host, Action runSetup,
            Func<(PowerButtonAccessState Access, PowerButtonDaemonState Daemon, bool SetupRunning)>? read = null)
        {
            _host = host;
            _runSetup = runSetup;
            _read = read ?? (() => (PowerButtonAccessService.State, PowerButtonService.DaemonState, PowerButtonAccessService.SetupRunning));
            _model = new EnhancedSleepGuideViewModel(Press);
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            // Often enough to tick a step soon after it happens; State reads the registry and a group, so not every frame.
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (_, _) => Poll();
        }

        /// <summary>The card is up.</summary>
        public bool IsOpen => _panel != null;

        /// <summary>
        /// Opens the card over what is showing (Settings), reading where the setup stands; with <paramref name="startSetup"/>
        /// and the setup still needed, the setup starts at once (its administrator prompt). Already open: only that.
        /// </summary>
        public void Open(bool startSetup)
        {
            if (_panel == null)
            {
                _model.Reset();
                _panel = Build();
                _host.OpenPanel(_panel);
                _timer.Start();
            }
            Poll(force: true);
            if (startSetup && _model.View.A == EnhancedSleepGuideA.RunSetup) _runSetup();
        }

        /// <summary>The setup started (from the card or the row under the switch): the approval line spins again.</summary>
        public void SetupStarted()
        {
            if (_model.SetupStarted()) Draw();
        }

        /// <summary>A setup ended: the approval line ticks, or says why it didn't.</summary>
        public void SetupFinished(PowerButtonAccessResult result, PowerButtonAccessState state)
        {
            if (_model.SetupFinished(result, state)) Draw();
        }

        private void Poll(bool force = false)
        {
            if (_panel == null) return;
            bool wasComplete = _model.View.Complete;
            bool changed;
            try
            {
                var now = _read();
                changed = _model.Update(now.Access, now.Daemon, now.SetupRunning);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Sleep] the setup guide couldn't read where Enhanced sleep stands: " + ex.Message);
                return;
            }
            if (!changed && !force) return;
            Draw();
            if (changed && !wasComplete && _model.View.Complete)
            {
                DebugLogger.Log("[Sleep] setup guide: Enhanced sleep now handles the power button");
                UiSound.Play(ElementSoundKind.Invoke);
            }
        }

        private bool Press(string id)
        {
            switch (id)
            {
                case EnhancedSleepGuideViewModel.RunSetup:
                    _runSetup();
                    return true;
                case EnhancedSleepGuideViewModel.Close:
                    Close();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Closes the card when it is the panel on top (it always is while it has the controller).</summary>
        private void Close()
        {
            if (_panel != null && ReferenceEquals(_host.TopPanel, _panel)) _panel.Back?.Invoke();
        }

        /// <summary>The panel went (closed by the panel stack, whatever closed it): stop reading.</summary>
        private void OnPanelClosed()
        {
            if (_panel == null) return;
            _timer.Stop();
            _panel = null;
            _list = null;
            _help = null;
            _hints = null;
            Closed?.Invoke();
        }

        // ── Drawing ─────────────────────────────────────────────────────

        private PadPanel Build()
        {
            var panel = new PadPanel(PanelSide.Full, "", L10n.Get("SetUpEnhancedSleep"))
            {
                Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Scrim)),
                Padding = new Thickness(0),
            };
            panel.HideHead();
            panel.SetHints();
            // A, and the D-pad kept from Settings under the card; B, ≡ and View are left to close it as any panel.
            panel.ExtraInput = button => button switch
            {
                PadButton.A => _model.Run(EnhancedSleepGuideViewModel.Primary) || true,
                PadButton.B or PadButton.Menu or PadButton.View => false,
                _ => true,
            };
            panel.Closed += OnPanelClosed;
            // A tap beside the card closes it, as a tap on the shade closes the other panels.
            panel.Tapped += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, panel)) return;
                e.Handled = true;
                _model.Run(EnhancedSleepGuideViewModel.Close);
            };

            _list = new StackPanel { Spacing = 12, Margin = new Thickness(0, 6, 0, 0) };
            // Room for its longest text (three lines), so the card keeps its place as the steps change.
            _help = new TextBlock { FontSize = TypeRamp.Body, Foreground = Muted, TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 20, MinHeight = 60 };
            _hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Margin = new Thickness(0, 6, 0, 0) };
            var card = new Border
            {
                Width = 540,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Palette.Alpha(Palette.Surface, 0xF5)),
                BorderBrush = new SolidColorBrush(Palette.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = Theming.Shape.CornerXXL,
                Padding = new Thickness(28, 22, 28, 22),
                Child = new StackPanel
                {
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = L10n.Get("EnhancedSleep"), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold,
                            CharacterSpacing = TypeRamp.OverlineSpacing, Foreground = Muted,
                        },
                        new TextBlock
                        {
                            Text = L10n.Get("SetUpEnhancedSleep"), FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.SemiBold,
                            TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, -8, 0, 0),
                        },
                        _list,
                        _help,
                        _hints,
                    },
                },
            };
            // Taps on the card itself stay on it.
            card.Tapped += (_, e) => e.Handled = true;
            var body = new Grid();
            body.Children.Add(card);
            panel.SetBody(body);
            // Over the whole panel (its head and hints rows are empty): centred on the screen.
            Grid.SetRow(body, 0);
            Grid.SetRowSpan(body, 4);
            return panel;
        }

        private void Draw()
        {
            if (_list == null || _help == null || _hints == null) return;
            var view = _model.View;
            _list.Children.Clear();
            foreach (var line in view.Lines) _list.Children.Add(Line(line));

            var focus = view.Focus;
            _help.Text = Help(focus, view);
            _help.Foreground = focus.Status == EnhancedSleepStepStatus.Failed ? new SolidColorBrush(Palette.DangerText) : Muted;

            _hints.Children.Clear();
            string? a = view.A switch
            {
                EnhancedSleepGuideA.RunSetup => L10n.Get("Retry"),
                EnhancedSleepGuideA.Close => L10n.Get("Done"),
                _ => null,
            };
            if (a != null) _hints.Children.Add(Hint("A", a, EnhancedSleepGuideViewModel.Primary));
            _hints.Children.Add(Hint("B", L10n.Get("Close"), EnhancedSleepGuideViewModel.Close));
        }

        /// <summary>What the line that is current (or failed) asks of the player, or why it failed. Shared with the update screen's Legion Go page.</summary>
        internal static string Help(EnhancedSleepStepLine line, EnhancedSleepGuideView view)
        {
            var button = Services.Devices.Handheld.Current.PowerButton;
            return line.Step switch
            {
                EnhancedSleepGuideStep.Approve when view.SetupFailure is { } failure =>
                    PowerButtonAccessService.Message(failure, PowerButtonAccessState.NeedsSetup),
                EnhancedSleepGuideStep.Approve => L10n.Get(button?.SetUpDescriptionKey ?? "SetUpEnhancedSleepDescription"),
                EnhancedSleepGuideStep.SignOut => L10n.Get("EnhancedSleepSetUpSignOut"),
                EnhancedSleepGuideStep.PressButton when view.ButtonFailed => L10n.Get("PowerButtonFailedDescription"),
                EnhancedSleepGuideStep.PressButton => L10n.Get("PowerButtonListeningDescription"),
                _ => L10n.Get("EnhancedSleepReadyDescription"),
            };
        }

        private static string Label(EnhancedSleepGuideStep step) => step switch
        {
            EnhancedSleepGuideStep.Approve => L10n.Get("EnhancedSleepStepApprove"),
            EnhancedSleepGuideStep.SignOut => L10n.Get("EnhancedSleepStepSignOut"),
            EnhancedSleepGuideStep.PressButton => L10n.Get("EnhancedSleepStepPress"),
            _ => L10n.Get("EnhancedSleepStepReady"),
        };

        /// <summary>
        /// A line as the control switch's window draws its steps: ticked, spinning, failed or a dim dot. Shared with the
        /// update screen's Legion Go page.
        /// </summary>
        internal static Grid Line(EnhancedSleepStepLine line)
        {
            var icon = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
            Color accent = Palette.Accent;
            switch (line.Status)
            {
                case EnhancedSleepStepStatus.Current:
                    icon.Children.Add(new ProgressRing { Width = 20, Height = 20, IsActive = true, Foreground = new SolidColorBrush(Palette.Text) });
                    break;
                case EnhancedSleepStepStatus.Done:
                    icon.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Subtitle, Foreground = new SolidColorBrush(accent) });
                    break;
                case EnhancedSleepStepStatus.Failed:
                    icon.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Palette.DangerText) });
                    break;
                default:
                    icon.Children.Add(new Ellipse
                    {
                        Width = 8, Height = 8, Fill = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    });
                    break;
            }
            var text = new TextBlock
            {
                Text = Label(line.Step), FontSize = TypeRamp.Subtitle, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = line.Status is EnhancedSleepStepStatus.Current or EnhancedSleepStepStatus.Failed ? TypeRamp.SemiBold : TypeRamp.Regular,
                Opacity = line.Status switch { EnhancedSleepStepStatus.Waiting => 0.45, EnhancedSleepStepStatus.Done => 0.75, _ => 1 },
            };
            var grid = new Grid { ColumnSpacing = 14 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(icon);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        /// <summary>A button hint, which a tap runs too.</summary>
        private FrameworkElement Hint(string glyph, string label, string action)
        {
            var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            hint.Children.Add(PadPanel.Glyph(glyph));
            hint.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.BodySmall, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
            hint.Tapped += (_, e) =>
            {
                e.Handled = true;
                _model.Run(action);
            };
            return hint;
        }
    }
}
