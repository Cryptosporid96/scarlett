using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Pages
{
    /// <summary>
    /// "Scarlett updated": the first time Scarlett starts after an update, before the launcher, what changed since the
    /// version last seen (from CHANGELOG.md, built into the app), then a setup step for each new feature that needs a
    /// choice, and the Discord invitation until it is turned off (see FeatureSteps.cs, UpdateFlow.Offered). Looks and works like first-run setup. Answers are only applied when the last
    /// page is done, so Back changes nothing and closing Scarlett part-way brings the whole screen back next time.
    /// </summary>
    public sealed partial class UpdatePage : UserControl, IFeatureStepHost
    {
        private const string NotesPage = "notes";
        private const string ChangelogResource = "Scarlett.Changelog.md";
        private static SolidColorBrush Muted => Palette.SharedPaint(Palette.TextSecondary);
        private static SolidColorBrush White => Palette.SharedPaint(Palette.TextStrong);
        private static SolidColorBrush SurfaceBrush => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Fill));
        private static SolidColorBrush Outline => Palette.SharedPaint(Palette.Alpha(Palette.OverlayLight, 0x47));

        private readonly Dictionary<Button, Action> _actions = new();
        /// <summary>Buttons whose value Left and Right change (the hold shortcuts), with what a step does.</summary>
        private readonly Dictionary<Button, Action<int>> _cycles = new();
        /// <summary>A list whose preview follows the selection; Up and Down move through it, as in first-run setup.</summary>
        private readonly List<(Button Button, Action ShowPreview)> _browse = new();

        private ControllerInput? _input;
        private Control? _initialFocus;
        private int _browseFocus;
        private DispatcherQueueTimer? _previewTimer;
        private Action? _pendingPreview;
        /// <summary>Finished, or found nothing to show, in this run: the launcher comes next from now on.</summary>
        private bool _handled;
        /// <summary>The dev-update-screen preview (see DevPreview): the steps whatever the device, the unreleased notes, not marked as seen.</summary>
        private bool _preview;
        private Version _from = UpdateFlow.Baseline;
        private Version _to = UpdateFlow.Baseline;
        /// <summary>The version updated from was saved (or named in the preview), not assumed from a missing value.</summary>
        private bool _fromKnown;
        private IReadOnlyList<ReleaseSection> _notes = Array.Empty<ReleaseSection>();
        private readonly FeatureSteps _features;
        private List<FeatureSteps.Step> _offered = new();
        /// <summary>The page on screen: <see cref="NotesPage"/> or a step's id.</summary>
        private string _current = NotesPage;

        /// <summary>The last page is done and the answers are saved; the launcher should show Home.</summary>
        public event Action? Completed;

        public UpdatePage()
        {
            InitializeComponent();
            _features = new FeatureSteps(this, setup: false);
            PreviewKeyDown += (_, e) =>
            {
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

        /// <summary>The background's trace of the accent follows the color choices, as in first-run setup (OnboardingPage.FollowColors).</summary>
        private void FollowColors()
        {
            GradientStartStop.Color = OnboardingPage.GradientStart;
            GradientMiddleStop.Color = OnboardingPage.GradientMiddle;
            GradientEndStop.Color = OnboardingPage.GradientEnd;
        }

        /// <summary>The screen is up. Safe to ask from any thread: the Ally's buttons are reported on their own.</summary>
        internal bool IsShowing => _showing;

        private volatile bool _showing;

        /// <summary>
        /// Asked each time the launcher is about to show. True while the update screen is up: it already was, or
        /// Scarlett was updated since the screen was last finished and there are notes or steps to show. False to go
        /// on to the launcher. An update with nothing to show is recorded straight away.
        /// </summary>
        internal bool TryShow()
        {
            if (IsShowing) return true;
            if (_handled) return false;
            var settings = SettingsStore.Data;
            _to = UpdateCheck.Installed;
            string? previewFrom = DevPreview.UpdateScreenFrom;
            _preview = previewFrom != null;
            if (!_preview && !UpdateFlow.IsUpdate(settings.LastSeenVersion, _to))
            {
                _handled = true;
                return false;
            }
            // Scarlett is the device's home app: this screen going wrong must never keep it from starting.
            try { return Start(settings, previewFrom); }
            catch (Exception ex)
            {
                GiveUp(ex);
                return false;
            }
        }

        /// <summary>Everything after the version check in <see cref="TryShow"/>; anything it throws makes the screen give up.</summary>
        private bool Start(ScarlettSettingsData settings, string? previewFrom)
        {
            string? from = _preview ? previewFrom : settings.LastSeenVersion;
            _from = UpdateFlow.LastSeen(from);
            _fromKnown = Version.TryParse(from?.Trim(), out _);
            _notes = LoadNotes(_from, _to, includeUnreleased: _preview);
            // What is new since then (setup-only steps never), and the Discord invitation unless turned off (UpdateFlow.Offered).
            var pending = UpdateFlow.Offered(StepIds, _preview ? UpdateFlow.SeenBy(previewFrom) : settings.SeenUpdateSteps, settings.DiscordInviteOff);
            _offered = FeatureSteps.Catalogue.Where(step => pending.Contains(step.Id) && (_preview || step.AppliesHere(_features))).ToList();
            _features.Load(settings, asksEnhancedSleep: false, preview: _preview,
                asksSleepCompat: _offered.Any(step => step.Id == FeatureSteps.EnhancedSleepCompatId),
                asksLegionSleep: _offered.Any(step => step.Id == FeatureSteps.LegionSleepId));
            _current = "";
            var pages = PageOrder();
            if (pages.Count == 0)
            {
                DebugLogger.Log($"[Update] {UpdateFlow.Format(_from)} -> {UpdateFlow.Format(_to)}: no notes and no new steps for this device, nothing to show");
                _handled = true;
                if (!_preview)
                {
                    RecordSeen(settings);
                    SettingsStore.Save();
                }
                return false;
            }

            _current = pages[0];
            _showing = true;
            Visibility = Visibility.Visible;
            // The screen-off set-up's state is read in the background: its page comes or goes once it is known.
            _features.WatchPanelOff();
            Render();
            if (_input == null)
            {
                _input = new ControllerInput(DispatcherQueue);
                _input.Pressed += OnPad;
            }
            _input.Start();
            DebugLogger.Log($"[Update] started: {UpdateFlow.Format(_from)} -> {UpdateFlow.Format(_to)}, "
                + $"notes for {_notes.Count} release(s), steps: {(_offered.Count > 0 ? string.Join(", ", _offered.Select(step => step.Id)) : "none")}"
                + (_preview ? " (dev preview: not marked as seen; answers are applied)" : ""));
            return true;
        }

        public void Hide()
        {
            _showing = false;
            Visibility = Visibility.Collapsed;
            _input?.Stop();
            StopPreviewSwap();
            _features.StopWatchingPanelOff();
            _features.StopWatchingLegionSleep();
            // Leaving unfinished (Scarlett's setup screen taking over, or the screen failing) leaves the saved colors, not
            // ones the Colors page only previewed. Finish has saved them by now.
            _features.PutBackColors();
            // Collapsing doesn't unload the page, and the sleep animation previews play until they are unloaded.
            PageContent.Content = null;
            PageHeader.Content = null;
        }

        /// <summary>Every step's id, in order. A fresh install records them all as seen (OnboardingPage.Finish).</summary>
        internal static IEnumerable<string> StepIds => FeatureSteps.Catalogue.Select(step => step.Id);

        /// <summary>After <see cref="Completed"/>: open "Add emulated games" over Home.</summary>
        internal bool OpenEmulatedGames => _features.OpenEmulatedGames;

        /// <summary>The notes from the changelog built into the app, newest release first; none if it can't be read.</summary>
        private static IReadOnlyList<ReleaseSection> LoadNotes(Version from, Version to, bool includeUnreleased)
        {
            try
            {
                using var stream = typeof(UpdatePage).Assembly.GetManifestResourceStream(ChangelogResource);
                if (stream == null)
                {
                    DebugLogger.Log("[Update] the changelog isn't in the app; no notes");
                    return Array.Empty<ReleaseSection>();
                }
                using var reader = new StreamReader(stream);
                return ReleaseNotes.Between(reader.ReadToEnd(), from, to, includeUnreleased).Where(section => section.Notes.Count > 0).ToList();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] couldn't read the changelog: {ex.Message}");
                return Array.Empty<ReleaseSection>();
            }
        }

        /// <summary>
        /// The pages in order: the notes if there are any, then each offered step that is still wanted. The page on
        /// screen always stays in, so a step that stops being wanted while it shows (the emulator search finishing)
        /// doesn't lose its place.
        /// </summary>
        private List<string> PageOrder()
        {
            var pages = new List<string>();
            if (_notes.Count > 0) pages.Add(NotesPage);
            foreach (var step in _offered)
                if (step.Id == _current || step.Wanted(_features)) pages.Add(step.Id);
            return pages;
        }

        private void Render()
        {
            _actions.Clear();
            _cycles.Clear();
            _browse.Clear();
            _browseFocus = 0;
            _initialFocus = null;
            StopPreviewSwap();
            Actions.Children.Clear();
            Hint.Text = "";
            PageHeader.Content = null;
            RenderProgress();

            bool notes = _current == NotesPage;
            var page = notes ? RenderNotes() : _features.Render(_current);
            PageContent.VerticalContentAlignment = notes ? VerticalAlignment.Top : VerticalAlignment.Center;
            PageContent.Content = page;
            PageScroll.ChangeView(null, 0, null, disableAnimation: true);

            // Focus after the new page enters the visual tree.
            var first = _initialFocus ??= _actions.Keys.FirstOrDefault(button => button.Visibility == Visibility.Visible);
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(PageContent.Content, page)) first?.Focus(FocusState.Keyboard);
            });
        }

        private void RenderProgress()
        {
            var pages = PageOrder();
            int stage = Math.Max(0, pages.IndexOf(_current));
            ProgressText.Text = L10n.Format("UpdateProgress", stage + 1, pages.Count);
            ProgressBars.Children.Clear();
            for (int i = 0; i < pages.Count; i++)
                ProgressBars.Children.Add(new Border
                {
                    Width = 24, Height = 3, CornerRadius = Shape.PillCorner(3), Background = i <= stage ? White : Outline,
                });
        }

        // ── What's new ──────────────────────────────────────────────────

        /// <summary>
        /// The notes: titled ones as cards, the rest (fixes) listed under them. With several releases skipped, each
        /// release has its own group. The heading stays put above them while they scroll.
        /// </summary>
        private UIElement RenderNotes()
        {
            PageHeader.Content = OnboardingPage.Heading(
                L10n.Format("WhatsNewIn0", UpdateFlow.Format(_to)),
                // A missing saved version means 0.1.9 or older, so it isn't named.
                _fromKnown ? L10n.Format("UpdatedFrom0", UpdateFlow.Format(_from)) : L10n.Get("UpdatedFromEarlier"),
                L10n.Get("ScarlettUpdated"));

            var column = new StackPanel { Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var section in _notes)
            {
                if (_notes.Count > 1)
                    column.Children.Add(OnboardingPage.Text(section.Version is { } version
                        ? L10n.Format("ScarlettVersion0", UpdateFlow.Format(version))
                        : L10n.Get("UpdateNotesUnreleased"), TypeRamp.TitleSmall, strong: true));
                var titled = section.Notes.Where(note => note.Title != null).ToList();
                if (titled.Count > 0) column.Children.Add(NoteCards(titled));
                var fixes = section.Notes.Where(note => note.Title == null).ToList();
                if (fixes.Count == 0) continue;
                var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 6) };
                list.Children.Add(OnboardingPage.Text(L10n.Get("FixesAndImprovements"), TypeRamp.BodyLarge, Muted, strong: true));
                foreach (var fix in fixes) list.Children.Add(Bullet(fix.Body));
                column.Children.Add(list);
            }

            AddAction(L10n.Get("Continue"), Next, primary: true);
            Hint.Text = L10n.Get("UpdateNotesHint");
            return column;
        }

        /// <summary>Two cards to a row: the note's title, and the start of its text.</summary>
        private static Grid NoteCards(IReadOnlyList<ReleaseNote> notes)
        {
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < notes.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var text = new StackPanel { Spacing = 4 };
                text.Children.Add(OnboardingPage.Text(notes[i].Title!, TypeRamp.Subtitle, strong: true));
                string lead = ReleaseNotes.Lead(notes[i].Body);
                if (lead.Length > 0)
                {
                    // The note's first sentence; the line limit only catches an unusually long one.
                    var body = OnboardingPage.Text(lead, TypeRamp.Body, Muted);
                    body.MaxLines = 4;
                    body.TextTrimming = TextTrimming.CharacterEllipsis;
                    text.Children.Add(body);
                }
                var card = new Border
                {
                    Background = SurfaceBrush, CornerRadius = Shape.CornerLarge, Padding = new Thickness(15, 10, 15, 12), Child = text,
                };
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                grid.Children.Add(card);
            }
            return grid;
        }

        private static Grid Bullet(string text)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(OnboardingPage.Text("·", TypeRamp.Body, Muted, strong: true));
            var body = OnboardingPage.Text(text, TypeRamp.Body, Muted);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            return row;
        }

        // ── Moving through the pages ────────────────────────────────────

        private void Next()
        {
            var pages = PageOrder();
            int at = pages.IndexOf(_current);
            if (at + 1 >= pages.Count)
            {
                Finish();
                return;
            }
            _current = pages[at + 1];
            Render();
        }

        /// <summary>Back a page. Nothing on the first one: the update has happened, there is nowhere to go back to.</summary>
        private void Back()
        {
            var pages = PageOrder();
            int at = pages.IndexOf(_current);
            if (at <= 0) return;
            _current = pages[at - 1];
            Render();
        }

        /// <summary>Apply the answers of the steps that were shown, record what was seen (outside the preview), and hand over.</summary>
        private void Finish()
        {
            var pages = PageOrder();
            foreach (var step in _offered)
                if (pages.Contains(step.Id)) step.Apply(_features);
            var settings = SettingsStore.Data;
            if (!_preview) RecordSeen(settings);
            SettingsStore.Save();
            DebugLogger.Log($"[Update] finished: {UpdateFlow.Format(_to)}" + (_preview ? " (dev preview: answers applied, not marked as seen)" : " recorded as seen"));
            _handled = true;
            Hide();
            Completed?.Invoke();
        }

        /// <summary>
        /// Runs anything that builds a page or applies the answers (input, buttons, the preview swap). If it throws while
        /// the screen is up, the screen gives up and the launcher shows Home. Errors after the screen has handed over
        /// (from the launcher, through <see cref="Completed"/>) are not this screen's and go on as before.
        /// </summary>
        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) when (_showing)
            {
                GiveUp(ex);
                Completed?.Invoke();
            }
        }

        /// <summary>
        /// The one way out when the screen fails: log it, take it down, and (outside the dev preview) count this version
        /// and every step as seen, so a broken optional screen doesn't come back at every start. No answers are applied;
        /// the features are all in Settings.
        /// </summary>
        private void GiveUp(Exception ex)
        {
            DebugLogger.Log($"[Update] the update screen failed on page '{_current}', going on to the launcher: {ex}");
            _handled = true;
            _showing = false;
            try { Hide(); }
            catch (Exception hideEx) { DebugLogger.Log($"[Update] hiding the update screen failed: {hideEx.Message}"); }
            if (_preview) return;
            try
            {
                RecordSeen(SettingsStore.Data);
                SettingsStore.Save();
            }
            catch (Exception saveEx) { DebugLogger.Log($"[Update] recording the update as seen failed: {saveEx.Message}"); }
        }

        /// <summary>
        /// This version's screen is done, and every step in the catalogue counts as offered, including the ones that
        /// don't apply to this device, so none comes up after a later update. Two exceptions, each for a page whose
        /// state is read in the background, so this screen can be done before the answer is there: the screen-off page
        /// while nothing is known yet of where its set-up stands, and the Legion Go's Gamepad only page while its tasks
        /// haven't been looked for yet (or the device is docked as a console, where the page never shows). Such a page
        /// stays unseen, and is offered after the next update.
        /// </summary>
        private void RecordSeen(ScarlettSettingsData settings)
        {
            settings.LastSeenVersion = UpdateFlow.Format(UpdateCheck.Installed);
            bool panelOffKnown = true, reconnectSettled = true;
            try { panelOffKnown = Services.Sleep.PanelOffSetup.Known; } catch { }
            try { reconnectSettled = _features.LegionControllerReconnectSettled; } catch { }
            var seen = StepIds.Where(id => (panelOffKnown || id != FeatureSteps.PanelOffId)
                                        && (reconnectSettled || id != FeatureSteps.LegionControllerReconnectId));
            settings.SeenUpdateSteps = (settings.SeenUpdateSteps ?? new List<string>()).Union(seen).ToList();
        }

        // ── Controls ────────────────────────────────────────────────────

        private void AddBack()
        {
            if (PageOrder().IndexOf(_current) > 0) AddAction(L10n.Get("Back"), Back);
        }

        private Button AddAction(string label, Action action, bool primary = false)
        {
            var button = MakeButton(label, action, primary);
            Actions.Children.Add(button);
            return button;
        }

        private Button Choice(string label, string? description, bool selected, Action action, string? badge = null)
        {
            var column = new StackPanel { Spacing = 4 };
            column.Children.Add(OnboardingPage.ChoiceTitle(label, badge));
            if (description != null) column.Children.Add(OnboardingPage.Text(description, TypeRamp.Body, Muted));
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
            button.Click += (_, _) => Guard(action);
            return button;
        }

        /// <summary>
        /// Show a browse list's preview once the selection has rested for a moment. SleepScreen.Preview plays on a
        /// timer that starts when it is loaded and stops when it is unloaded; swapping on every step of a held Up or
        /// Down would add and remove previews within a frame, where those two events can arrive out of order.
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
                    if (IsShowing && pending != null) Guard(pending);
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

        bool IFeatureStepHost.LivingRoom => DeviceProfile.IsLivingRoom;
        bool IFeatureStepHost.ScarlettControl => Services.Power.PowerService.ScarlettControl;
        bool IFeatureStepHost.OnLastPage => PageOrder()[^1] == _current;
        Control? IFeatureStepHost.InitialFocus { set => _initialFocus = value; }
        List<(Button Button, Action ShowPreview)> IFeatureStepHost.Browse => _browse;
        int IFeatureStepHost.BrowseFocus { set => _browseFocus = value; }
        Button IFeatureStepHost.AddAction(string label, Action action, bool primary) => AddAction(label, action, primary);
        void IFeatureStepHost.AddBack() => AddBack();
        Button IFeatureStepHost.MakeButton(object content, Action action, bool primary) => MakeButton(content, action, primary);
        Button IFeatureStepHost.Choice(string label, string? description, bool selected, Action action, string? badge) =>
            Choice(label, description, selected, action, badge);
        void IFeatureStepHost.SetHint(string text) => Hint.Text = text;
        void IFeatureStepHost.Next() => Next();
        void IFeatureStepHost.AddCycle(Button button, Action<int> cycle) => _cycles[button] = cycle;
        void IFeatureStepHost.ShowPreviewSoon(Action show) => ShowPreviewSoon(show);
        bool IFeatureStepHost.IsOnScreen(string id) => IsShowing && _current == id;

        void IFeatureStepHost.PagesChanged()
        {
            if (IsShowing) RenderProgress();
        }

        private void OnPad(PadButton button) => Guard(() => HandlePad(button));

        private void HandlePad(PadButton button)
        {
            if (!IsShowing) return;
            // While "Going to sleep" or download mode is up, its own buttons only (B cancels), as in the launcher. The
            // keyboard comes through here too.
            if (Services.Sleep.SleepCoordinator.Active) { Services.Sleep.SleepCoordinator.OnPadButton(button); return; }
            if (button == PadButton.B) { Back(); return; }
            // The notes scroll under the heading while Continue keeps the focus.
            if (_current == NotesPage && button is PadButton.Up or PadButton.Down)
            {
                double by = button == PadButton.Up ? -120 : 120;
                PageScroll.ChangeView(null, Math.Clamp(PageScroll.VerticalOffset + by, 0, PageScroll.ScrollableHeight), null);
                return;
            }
            if (_browse.Count > 0 && (button is PadButton.Up or PadButton.Down))
            {
                int next = Math.Clamp(_browseFocus + (button == PadButton.Up ? -1 : 1), 0, _browse.Count - 1);
                if (next != _browseFocus)
                {
                    var choice = _browse[next];
                    choice.ShowPreview();
                    choice.Button.Focus(FocusState.Programmatic);
                    UiSound.Play(ElementSoundKind.Focus);
                }
                return;
            }

            var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control ?? _initialFocus : _initialFocus;
            if (button == PadButton.A && _browse.Count > 0)
                focused = _browse[_browseFocus].Button;
            if ((button is PadButton.Left or PadButton.Right) && focused is Button cycling && _cycles.TryGetValue(cycling, out var cycle))
            {
                cycle(button == PadButton.Left ? -1 : 1);
                UiSound.Play(ElementSoundKind.Focus);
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
            if (direction != FocusNavigationDirection.None
                && FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = Surface }))
                UiSound.Play(ElementSoundKind.Focus);
        }
    }
}
