using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Friends tab: the list on the left (LT/RT filters by service), the selected friend's current or last game
    /// filling the right side. The view for <see cref="FriendsViewModel"/>; the friends come from <see cref="FriendsFeed"/>.
    /// Its three parts (the chips, the list and the panel beside it) are arranged from Scarlett Default's
    /// <c>friends.json</c> the first time the page is built, and filled again on every build after.
    /// </summary>
    internal sealed class FriendsSurface : ISurface, IWarmSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>The list, as the tab's layout names it: the one region, where the cursor starts.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Friends layout draws itself (a list of friends, a button), once it is drawn; null under Scarlett Default.</summary>
        private DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private readonly IShellHost _host;
        private readonly FriendsFeed _feed;
        private readonly Grid _view;
        private readonly FriendsViewModel _model;
        private readonly SurfaceLayoutResult _layout;

        private readonly List<Border> _rows = new();
        /// <summary>Each row's status line ("Hades · 3 h ago") and the words it shows, so a time can change in place.</summary>
        private readonly List<(TextBlock View, string Text)> _statuses = new();
        private ScrollViewer? _scroll;
        // The parts, made and arranged the first time the page is built: the chips, the list's place (it holds the list's
        // scroll, which is made again on every build, as before) and the panel beside it.
        private StackPanel? _filters;
        private Grid? _list;
        private Grid? _spotlight;
        /// <summary>The spotlight's line under the friend's name, and the words it shows.</summary>
        private TextBlock? _spotlightStatus;
        private string? _spotlightStatusText;
        private string? _builtKey;

        // The selected row's look, set on the rows that change rather than on every row each time.
        private int _ringRow = -1, _fillRow = -1;
        private SolidColorBrush? _fill;
        private Windows.UI.Color _fillColor;
        /// <summary>The list that already follows the selection once it has a size (one Loaded handler per list).</summary>
        private ScrollViewer? _followOnLoad;

        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout when the page is first built.</param>
        /// <param name="layouts">Where the shell's screens take their layouts from at start-up (the start's theme and Scarlett Default), which the tab's layout is resolved from.</param>
        public FriendsSurface(IShellHost host, FriendsFeed feed, Grid view, LayoutSources layouts)
        {
            _host = host;
            _feed = feed;
            _view = view;
            _model = new FriendsViewModel(() => feed.People, host.OpenTitle, host.OpenUri);
            // Resolved now, as the cursor needs the regions before the tab is first shown; drawn when the page is first built.
            _layout = layouts.Resolve(FriendsLayout.Surface, FriendsLayout.Resolve);
            var plan = _layout.Plan ?? FriendsLayout.LastResort();
            Focus = DrawnRegions.HasGeneric(plan) ? DrawnRegions.Focus(plan, _model, () => _drawn) : FriendsLayout.Focus(plan);
            Action changed = () =>
            {
                if (_host.IsShowing(this)) Show();
                else
                {
                    _changes++; // a build ahead under way starts over
                    _host.WarmSoon(this);
                }
            };
            // The feed outlives the page (ShellSession): the subscription goes with the page's lifetime.
            host.Lifetime.On(() => feed.Changed += changed, () => feed.Changed -= changed, "FriendsFeed.Changed");
        }

        public string Id => "friends";
        public FrameworkElement View => _view;
        public string? FocusId => _model.SelectedKey;

        public void Activate()
        {
            long t = FrameProbe.Stamp();
            if (!_feed.Loaded) _feed.RefreshSoon();
            Show();
            _ = _feed.RefreshAsync();
            FrameProbe.AddWorkSince("friends:activate", t);
        }

        public void Deactivate() { }

        // With the friends Scarlett already has: the lists themselves are only asked for when the tab is opened.
        // Times are left for Show, as they are out of date again by the time the tab is opened.
        public void Warm()
        {
            if (!IsBuilt()) Build();
        }

        // ── Built ahead in pieces ───────────────────────────────────────
        //
        // Building the page behind Home took 25–36 ms in the VM in one go (more with a long list, and several frames at
        // 7 W), and a press that came meanwhile waited for all of it. The shell's warm-up (WarmStep) builds it in pieces a
        // frame or so apart instead: whether it needs building (the friends' key), the frame (chips, the empty list, the
        // spotlight) put in the page, the list's lines a couple of ms at a time (each lot laid out in its own frame), and
        // last the spotlight and the selection. The page doesn't count as built (_builtKey) until the last piece, so a tab
        // shown partway is built in one go as it shows (Show), exactly as without the warm-up. The friends changing
        // (_changes) starts the pieces over; a build in one go overtakes them.

        private enum WarmPiece { Start, Key, Frame, Rows, Finish }

        // About this much of the UI thread for each lot of the list's lines.
        private const double WarmPieceMs = 2;

        private WarmPiece _warmNext;
        private int _changes, _warmFor;
        private string? _warmKey;
        private StackPanel? _warmList;
        private List<FriendLine>? _warmLines;
        private int _warmLine;

        public bool WarmStep()
        {
            if (_host.IsShowing(this))
            {
                _warmNext = WarmPiece.Start;
                return false;
            }
            if (_warmNext == WarmPiece.Start || _warmFor != _changes)
            {
                _warmFor = _changes;
                _warmNext = WarmPiece.Key;
            }
            long t = FrameProbe.Stamp();
            var piece = _warmNext;
            bool more;
            try { more = BuildPiece(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH/friends] {ex}");
                more = false;
            }
            if (!more)
            {
                _warmNext = WarmPiece.Start;
                _warmList = null;
                _warmLines = null;
            }
            FrameProbe.AddWorkSince("warm:friends:" + piece.ToString().ToLowerInvariant(), t);
            return more;
        }

        /// <summary>The next piece of the page built ahead (<see cref="_warmNext"/>). Returns whether there is more.</summary>
        private bool BuildPiece()
        {
            switch (_warmNext)
            {
                case WarmPiece.Key:
                    _warmKey = BuiltKey();
                    if (_warmKey == _builtKey && _spotlight != null) return false; // built from the friends as they are
                    _warmNext = WarmPiece.Frame;
                    return true;
                case WarmPiece.Frame:
                {
                    _model.Refresh();
                    _builtKey = null; // partway: showing the tab now builds it in one go
                    _warmList = NewFrame();
                    _warmLines = Lines();
                    _warmLine = 0;
                    _warmNext = WarmPiece.Rows;
                    return true;
                }
                case WarmPiece.Rows:
                {
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var lines = _warmLines!;
                    while (_warmLine < lines.Count)
                    {
                        _warmList!.Children.Add(Line(lines[_warmLine++]));
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= WarmPieceMs) break;
                    }
                    if (_warmLine >= lines.Count) _warmNext = WarmPiece.Finish;
                    return true;
                }
                case WarmPiece.Finish:
                    ShowSpotlight();
                    RefreshFocus();
                    _builtKey = _warmKey;
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The page up to date for showing. Rebuilding it (rows, avatars) cost 100+ ms at low power, so only when what it
        /// shows changed; times alone ("5 minutes ago" becoming "7 minutes ago", which made nearly every visit rebuild)
        /// change only the words of the lines that have them.
        /// </summary>
        private void Show()
        {
            if (!IsBuilt()) { Build(); return; }
            _model.Refresh(); // the same friends in the same order (the key says so), with their latest times
            UpdateTimes();
        }

        /// <summary>Built, and from the friends as they are now (all but their times).</summary>
        private bool IsBuilt() => _builtKey == BuiltKey() && _spotlight != null;

        /// <summary>
        /// What the page is built from: the friends and their order (FriendsViewModel.ContentKey, without times), and
        /// whether the friends have been asked for and any service answered (the spotlight's message when there are none).
        /// </summary>
        private string BuiltKey() => $"{_feed.Loaded}|{_feed.AnyLinked}|{_model.ContentKey()}";

        /// <summary>Set the words of the time-bearing lines that read differently now, on the page as built.</summary>
        private void UpdateTimes()
        {
            var people = _model.List;
            for (int i = 0; i < _statuses.Count && i < people.Count; i++)
            {
                string text = StatusLine(people[i]);
                if (text == _statuses[i].Text) continue;
                _statuses[i].View.Text = text;
                _statuses[i] = (_statuses[i].View, text);
            }
            if (_spotlightStatus is { } line && _model.Selected is Person p)
            {
                string text = SpotlightLine(p);
                if (text != _spotlightStatusText)
                {
                    line.Text = text;
                    _spotlightStatusText = text;
                }
            }
        }

        public bool HandleInput(PadButton button)
        {
            if (_drawn != null && _drawn.Input(_host, this, button)) return true;
            switch (button)
            {
                case PadButton.LT: if (_model.Run(FriendsViewModel.FilterPrevious)) Filtered(); return true;
                case PadButton.RT: if (_model.Run(FriendsViewModel.FilterNext)) Filtered(); return true;
                case PadButton.B: _host.GoHome(); return true;
                case PadButton.Up when _model.Run(FriendsViewModel.SelectPrevious): break;
                case PadButton.Up: _host.Leave(button); return true;
                case PadButton.Down when _model.Run(FriendsViewModel.SelectNext): break;
                case PadButton.Down: return true;
                case PadButton.A: _model.Run(FriendsViewModel.Play); return true;
                case PadButton.Y: _model.Run(FriendsViewModel.Profile); return true;
                default: return false;
            }
            UiSound.Play(ElementSoundKind.Focus);
            ShowSpotlight();
            RefreshFocus();
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (_model.Selected is Person p)
            {
                if (p.ShownGame is string game) hints.Add(("A", L10n.Get(_host.EntryForTitle(game)?.Installed == true ? "Play" : "Open") + " " + game));
                hints.Add(("Y", L10n.Get("Profile")));
            }
            if (_model.FilterOptions().Count > 1) hints.Add(("LT RT", L10n.Get("Filter")));
            hints.Add(("B", L10n.Get("Home")));
        }

        /// <summary>
        /// The selected row's ring (while the cursor is in the list) and fill, and the list following it. Called on every
        /// tab switch and cursor move, for every tab: the rows' look is set only on the rows whose look changes (one
        /// shared fill brush, new only with the theme's colour), and the list follows only while Friends is showing
        /// (showing it calls this again).
        /// </summary>
        public void RefreshFocus()
        {
            long t = FrameProbe.Stamp();
            bool showing = _host.IsShowing(this);
            int index = _model.Index;
            int ring = _host.HasFocus(this) ? index : -1;
            var fillColor = Palette.LightAt(Theming.Opacity.Fill);
            bool newFill = _fill == null || fillColor != _fillColor;
            if (newFill)
            {
                _fill = new SolidColorBrush(fillColor);
                _fillColor = fillColor;
            }
            if (ring != _ringRow)
            {
                if (Row(_ringRow) is { } was) was.BorderBrush = NoRing;
                if (Row(ring) is { } now) now.BorderBrush = Palette.FocusRingBrush;
                _ringRow = ring;
            }
            if (index != _fillRow || newFill)
            {
                if (index != _fillRow && Row(_fillRow) is { } was) was.Background = null;
                if (Row(index) is { } now) now.Background = _fill;
                _fillRow = index;
            }
            if (showing && index < _rows.Count && _scroll is { } scroll)
            {
                if (scroll.ViewportHeight > 0) Follow(scroll);
                else if (_followOnLoad != scroll)
                {
                    _followOnLoad = scroll;
                    scroll.Loaded += (_, _) => Follow(scroll);
                }
            }
            _drawn?.ShowCursor(_host, this);
            if (showing) _host.UpdateFooter();
            FrameProbe.AddWorkSince("friends:focus", t);
        }

        private Border? Row(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;

        /// <summary>Keep the selected friend about a third of the way down the list.</summary>
        private void Follow(ScrollViewer scroll)
        {
            if (scroll != _scroll || _model.Index >= _rows.Count || scroll.Content is not UIElement list || scroll.ViewportHeight <= 0) return;
            double y = _rows[_model.Index].TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            scroll.ChangeView(null, Math.Max(0, y - scroll.ViewportHeight * 0.35), null, false);
        }

        private void Filtered()
        {
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        // ── Page ────────────────────────────────────────────────────────

        private void Build()
        {
            _warmNext = WarmPiece.Start; // overtakes a build ahead under way
            _model.Refresh();
            var list = NewFrame();
            foreach (var line in Lines()) list.Children.Add(Line(line));

            ShowSpotlight();
            RefreshFocus();
            _builtKey = BuiltKey();
        }

        /// <summary>
        /// The page's frame for a build: the parts arranged the first time (<see cref="Arrange"/>), the filter chips filled
        /// again, and a new, empty list in the list's part (the caller fills it, see <see cref="Lines"/>). The rows of the
        /// build before are let go.
        /// </summary>
        private StackPanel NewFrame()
        {
            if (_spotlight == null) Arrange();

            _filters!.Children.Clear();
            if (_feed.People.Count > 0) FilterChips(_filters);

            _rows.Clear();
            _statuses.Clear();
            _ringRow = _fillRow = -1; // the new rows have neither
            var list = new StackPanel { Spacing = 2, Padding = new Thickness(0, 0, 8, 8) };
            _scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled };
            _list!.Children.Clear();
            _list.Children.Add(_scroll);
            return list;
        }

        /// <summary>A line of the list: a group's header (its title, green for those playing) or a friend's row.</summary>
        private readonly record struct FriendLine(string Header, bool Green, Person? Person);

        /// <summary>The list's lines in order: playing, online and offline, each a header and its friends (a group with none is left out).</summary>
        private List<FriendLine> Lines()
        {
            var lines = new List<FriendLine>();
            void Section(string title, IReadOnlyList<Person> group, bool green = false)
            {
                if (group.Count == 0) return;
                lines.Add(new FriendLine($"{title} · {group.Count}", green, null));
                foreach (var p in group) lines.Add(new FriendLine("", false, p));
            }
            Section(L10n.Get("PlayingNow"), _model.Playing, green: true);
            Section(L10n.Get("Online"), _model.Online);
            Section(L10n.Get("Offline"), _model.Offline);
            return lines;
        }

        /// <summary>A line's view: the header's words, or the friend's row (which <see cref="_rows"/> takes in).</summary>
        private FrameworkElement Line(FriendLine line) => line.Person is { } p ? FriendRow(p) : new TextBlock
        {
            Text = line.Header, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Margin = new Thickness(12, 10, 0, 4),
            Foreground = line.Green ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary),
        };

        /// <summary>
        /// Makes the three parts and moves them where the tab's layout puts them in the view, once, the first time the page
        /// is built (nothing is made before then, as before). Logged as "[Layout] friends: … ms"; the resolve was done
        /// when the tab was made, so it shows as 0.
        /// </summary>
        private void Arrange()
        {
            _filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _list = new Grid();
            _spotlight = new Grid { CornerRadius = Theming.Shape.CornerXXL, Background = new SolidColorBrush(Palette.Surface) };
            var drawn = SurfaceArrangement.Draw(FriendsLayout.Surface, _layout, FriendsLayout.LastResort, _view,
                new SurfaceBinding
                {
                    Model = _model,
                    Items = Items,
                    Parts = new Dictionary<string, FrameworkElement>
                    {
                        [FriendsLayout.Filters] = _filters, [FriendsLayout.List] = _list, [FriendsLayout.Spotlight] = _spotlight,
                    },
                    Dispatcher = _view.DispatcherQueue,
                });
            _drawn = DrawnRegions.Of(drawn);
        }

        private Border FriendRow(Person p)
        {
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 7, 10, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var face = Avatar(p, 40);
            if (!p.Online) face.Opacity = 0.7;
            row.Children.Add(face);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Name, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string statusText = StatusLine(p);
            var status = new TextBlock { Text = statusText, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis };
            text.Children.Add(status);
            _statuses.Add((status, statusText));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var badge = new Border
            {
                BorderBrush = new SolidColorBrush(Palette.Border), BorderThickness = new Thickness(1),
                CornerRadius = Theming.Shape.CornerLarge, Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = p.ServiceName, FontSize = TypeRamp.Caption, Foreground = new SolidColorBrush(Palette.TextSecondary) },
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
            var view = new Border { CornerRadius = Theming.Shape.CornerLarge, BorderThickness = Theming.Shape.FocusRingThickness, BorderBrush = NoRing, Child = row, Tag = p };
            int index = _rows.Count;
            view.Tapped += (_, _) =>
            {
                _model.Run(FriendsViewModel.SelectAt, index);
                ShowSpotlight();
                RefreshFocus();
            };
            _rows.Add(view);
            return view;
        }

        /// <summary>A friend's fields (<c>friends.people</c> and the groups, <c>friends.selected</c>) for a layout's templates, in the tab's own words.</summary>
        public static readonly IItemProjection Items = new FriendProjection(StatusLine);

        private static string StatusLine(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            if (p.LastGame != null) return p.LastSeen is DateTimeOffset s ? $"{p.LastGame} · {RelativeTime.AgoLower(s)}" : L10n.Format("LastPlayed0", p.LastGame);
            return p.LastSeen is DateTimeOffset seen ? L10n.Format("LastOnline0", RelativeTime.AgoLower(seen)) : L10n.Get("Offline");
        }

        private void ShowSpotlight()
        {
            if (_spotlight is not { } host) return;
            host.Children.Clear();
            _spotlightStatus = null;
            _spotlightStatusText = null;
            if (_model.Selected is not Person p)
            {
                string message = !_feed.Loaded ? L10n.Get("CheckingYourFriends")
                    : _feed.AnyLinked ? L10n.Get("NoFriendsToShowYet")
                    : L10n.Get("LinkSteamEpicOrXboxInSettings");
                host.Children.Add(new TextBlock
                {
                    Text = message, FontSize = TypeRamp.Subtitle, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40),
                });
                return;
            }

            if (p.ShownGame is string game)
            {
                // A faint copy of the game's background fills the panel; the game itself is shown as square art.
                var backdrop = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
                backdrop.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                host.Children.Add(backdrop);
                string key = UnifiedStore.Key(game);
                var dispatcher = _view.DispatcherQueue;
                _ = Task.Run(async () =>
                {
                    var path = await ArtworkService.StoreArtAsync(null, game, ArtKind.Hero, $"store_u_{key}_hero");
                    if (path != null) dispatcher.TryEnqueue(() =>
                    {
                        if (_model.SelectedKey != p.Key) return;
                        backdrop.Source = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 960 };
                        backdrop.Opacity = 0.18;
                    });
                });
            }

            var layout = new Grid { Padding = new Thickness(32), RowSpacing = 24 };
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (p.ShownGame is string shown)
            {
                var entry = _host.EntryForTitle(shown);
                var gameRow = new Grid { ColumnSpacing = 28, VerticalAlignment = VerticalAlignment.Top };
                gameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                gameRow.ColumnDefinitions.Add(new ColumnDefinition());
                var tile = new Grid
                {
                    Width = 300, Height = 300, CornerRadius = Theming.Shape.CornerXL,
                    Background = new SolidColorBrush(Palette.SurfaceRaised),
                };
                // Home's square tiles: SteamGridDB's square art, or the game's background with its logo on top.
                var probe = entry?.Primary ?? new Game { Name = shown, Source = GameSource.Manual, Key = "friend:" + UnifiedStore.Key(shown) };
                _ = _host.LoadSquareArtAsync(probe, tile);
                gameRow.Children.Add(tile);

                var about = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                about.Children.Add(new TextBlock
                {
                    Text = L10n.Get(p.Game != null ? "PlayingNowUpper" : "LastPlayedUpper"), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, CharacterSpacing = TypeRamp.OverlineSpacing,
                    Foreground = p.Game != null ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary),
                });
                about.Children.Add(new TextBlock { Text = shown, FontSize = TypeRamp.Headline, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
                about.Children.Add(new TextBlock
                {
                    Text = entry == null ? L10n.Get("NotInYourLibrary") : entry.Installed ? L10n.Get("Installed") : L10n.Get("YouOwnIt"),
                    FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Palette.TextSecondary),
                });
                Grid.SetColumn(about, 1);
                gameRow.Children.Add(about);
                layout.Children.Add(gameRow);
            }

            var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Bottom };
            var face = Avatar(p, 72);
            who.Children.Add(new Border
            {
                CornerRadius = Theming.Shape.PillCorner(78), Padding = new Thickness(3), Child = face,
                BorderThickness = new Thickness(3), BorderBrush = p.Online ? Palette.AccentBrush : NoRing,
            });
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            name.Children.Add(new TextBlock { Text = p.Name, FontSize = TypeRamp.Headline, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
            _spotlightStatusText = SpotlightLine(p);
            _spotlightStatus = new TextBlock { Text = _spotlightStatusText, FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap };
            name.Children.Add(_spotlightStatus);
            who.Children.Add(name);
            Grid.SetRow(who, 1);
            layout.Children.Add(who);
            host.Children.Add(layout);
            _host.UpdateFooter();
        }

        private static string SpotlightLine(Person p) => p.ServiceName + " · " + SpotlightStatus(p);

        private static string SpotlightStatus(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            string when = p.LastSeen is DateTimeOffset s ? RelativeTime.AgoLower(s) : "";
            if (p.LastGame != null) return when.Length > 0 ? L10n.Format("LastPlayed0On1", p.LastGame, when) : L10n.Format("LastPlayed0", p.LastGame);
            return when.Length > 0 ? L10n.Format("LastOnline0", when) : L10n.Get("Offline");
        }

        /// <summary>LT, a chip per filter with how many friends it shows, and RT, into the chips' part.</summary>
        private void FilterChips(StackPanel chips)
        {
            chips.Children.Add(PadPanel.Glyph("LT"));
            foreach (var (filter, count) in _model.FilterOptions())
            {
                bool on = filter == _model.Filter;
                var chip = new Border
                {
                    CornerRadius = Theming.Shape.CornerXXL, Padding = new Thickness(14, 6, 14, 6),
                    Background = new SolidColorBrush(on ? Palette.Selection : Palette.LightAt(Theming.Opacity.Fill)),
                    Child = new TextBlock
                    {
                        Text = filter is FriendService s ? $"{s} {count}" : L10n.Format("All0", count),
                        FontSize = TypeRamp.BodySmall, FontWeight = on ? TypeRamp.SemiBold : TypeRamp.Regular,
                        Foreground = new SolidColorBrush(on ? Palette.TextOnLight : Palette.TextSecondary),
                    },
                };
                chip.Tapped += (_, _) => { if (_model.Run(FriendsViewModel.FilterSet, filter)) Filtered(); };
                chips.Children.Add(chip);
            }
            chips.Children.Add(PadPanel.Glyph("RT"));
        }

        /// <summary>The friend's picture over a coloured initial (shown while it loads, or when there's no picture).</summary>
        private static Grid Avatar(Person p, double size)
        {
            var face = new Grid { Width = size, Height = size };
            int hash = 0;
            foreach (char c in p.Key) hash = unchecked(hash * 31 + c);
            face.Children.Add(new Ellipse { Fill = new SolidColorBrush(Palette.Avatars[(hash & int.MaxValue) % Palette.Avatars.Length]) });
            var initial = p.Name.FirstOrDefault(char.IsLetterOrDigit);
            face.Children.Add(new TextBlock
            {
                Text = initial == default ? "?" : char.ToUpperInvariant(initial).ToString(), FontSize = size * 0.38, FontWeight = TypeRamp.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            if (p.Avatar is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                face.Children.Add(new Ellipse
                {
                    Fill = new ImageBrush { ImageSource = new BitmapImage(uri) { DecodePixelWidth = (int)(size * 2) }, Stretch = Stretch.UniformToFill },
                });
            if (p.Online && size < 60)
                face.Children.Add(new Ellipse
                {
                    Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -1, -1),
                    Fill = Palette.AccentBrush, Stroke = new SolidColorBrush(Palette.TextOnLight), StrokeThickness = 2,
                });
            return face;
        }
    }
}
