using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The card's Game tab (Quick access, beside a game or app and over Home): beside a game, the full menu's Game tab laid
    /// out for a narrow column, doing what it does with the same commands, questions and messages (MenuGoHome's Quick
    /// access form, MenuSuspend, MenuAskClose, MenuSwitchTo, AskKillSuspended); everywhere, what is open and what was
    /// played lately. Its sections are the model's (GameMenuEntries.Sections), each drawn by a part built on its own and
    /// knowing nothing of the others' insides (as docs/layout-renderer.md cuts a screen into parts): the header (what it
    /// is over), the actions (the Resume bar, then a tile for each other button the model offers), the Resume list (running and
    /// suspended games and apps, with the memory the suspended ones hold), Recent, and over Home a line while both lists
    /// are empty; the two lists share a heading part and a row part. Built only while the tab shows, with no timer of its
    /// own: the header's status line is the menu's, kept current by its state, and the lists are read from what Scarlett
    /// already knows (PowerService's scan, Quick Resume, the library).
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>A Game tab button's icon and name, by its ID: the full menu's tiles and Quick access's draw it the same.</summary>
        private static (string Glyph, string Label) GameActionLook(string id) => id switch
        {
            GameMenuViewModel.Home => ("", L10n.Get("Home")),
            GameMenuViewModel.BackToScarlett => ("", L10n.Get("BackToScarlett")), // Home's icon: it stands where Home does
            GameMenuViewModel.Suspend => ("", L10n.Get("Suspend")),
            GameMenuViewModel.CloseGame => ("", L10n.Get("CloseGame")),
            _ => ("", L10n.Get("Resume")),
        };

        /// <summary>The library app Quick access is over, when it is over one rather than a library game (OpenQuickMenu).</summary>
        private Game? _menuApp;
        /// <summary>The name of the program Quick access is over when it is in neither list (null: not known).</summary>
        private string? _menuProgramName;
        /// <summary>Games and apps closed from the Resume list while the card is open: left out until their processes are seen gone.</summary>
        private readonly HashSet<string> _quickClosed = new();
        /// <summary>The words of the Resume heading's "X  …" hint, which say what X does on the row with the cursor.</summary>
        private TextBlock? _menuCloseHintLabel;

        /// <summary>The library games and apps running now, for the model's Resume list (GameMenuViewModel.OpenNow).</summary>
        private IEnumerable<QuickRow> QuickRunningRows() =>
            PowerService.RunningGames().Concat(PowerService.RunningApps())
                .Where(g => !_quickClosed.Contains(g.Key))
                .Select(g => new QuickRow(g.Key, g.Name, g.IsApp ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.Running, null));

        /// <summary>
        /// The library's games and apps that have been played, with when, for the model's Recent list
        /// (GameMenuViewModel.Recent). Home's Jump back in (LibraryService.Recent, games only) is left as it is.
        /// </summary>
        private static IEnumerable<QuickRow> QuickPlayedRows() =>
            LibraryService.Games.Concat(LibraryService.Apps)
                .Where(g => g.LastPlayed > 0)
                .Select(g => new QuickRow(g.Key, g.Name, g.IsApp ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.None,
                    DateTimeOffset.FromUnixTimeSeconds(g.LastPlayed).LocalDateTime));

        /// <summary>The library app <paramref name="window"/> belongs to, if it is one (not a game: GameForForegroundProcess has said no).</summary>
        private static Game? QuickMenuAppIn(IntPtr window) =>
            PowerService.GameOrAppForForegroundProcess(DesktopControlsService.WindowProcessId(window)) is { IsApp: true } app ? app : null;

        /// <summary>
        /// The Game tab on the card: the sections the model lists (GameMenuEntries.Sections: header, actions, the Resume list,
        /// Recent; over Home the lists alone, or the empty line), one under the other across the card's list width, each
        /// drawn by its part, scrolling when they don't fit. The cursor starts on the first thing: Resume beside a game,
        /// the first row of the first list with one over Home. Down goes through the action tiles, the Resume list's rows,
        /// Recent's rows, then the Full menu row.
        /// </summary>
        private void BuildQuickGameTab()
        {
            long lap = FrameProbe.Stamp();
            _menuCloseHintLabel = null;
            var plan = PlanQuickGameTab();
            lap = MenuLap("menu:data", lap);
            // Over Home the parts last built (or built ahead, Warm) are put back when they would come out the same.
            if (ReusableQuickGame(plan) is { } last)
            {
                int before = _menuItems.Count;
                try
                {
                    ReuseQuickGameTab(last, plan);
                    MenuLap("menu:game-reused", lap);
                    return;
                }
                catch (Exception ex)
                {
                    // WinUI refused a kept part (one still held somewhere): the kept parts are dropped and the tab is built
                    // anew below, so the card still opens. Before, the whole opening failed, at every other press.
                    // Not tried again this run: on a Legion Go 2 it failed at every opening once it had failed, and each
                    // failure costs an exception before the build it ends in anyway.
                    _quickGameReuseFailed = true;
                    DebugLogger.Log($"[GameMenu] putting the Game tab back failed (0x{ex.HResult:X8}, scroller in "
                        + $"{VisualTreeHelper.GetParent(last.Scroller)?.GetType().Name ?? "nothing"}), building it anew from now on: {ex.Message.Trim()}");
                    if (last.Scroller != null) _menuBody?.Children.Remove(last.Scroller);
                    if (_menuItems.Count > before) _menuItems.RemoveRange(before, _menuItems.Count - before);
                    _quickGameBuild = null;
                    _menuList = null;
                    _menuCloseHint = null;
                    _menuCloseHintLabel = null;
                }
            }
            if (plan.Keep) _quickGameBuild = null; // built again below (beside a game the one over Home stays as it is)

            var column = QuickGameColumn(MenuListWidth);
            _menuList = column; // follows the sidebar's width (FitMenuList)
            int first = _menuItems.Count;
            _quickPending = plan.Keep ? new List<Func<bool>>() : null;
            _quickLines = plan.Keep ? plan.Lines : null; // the rows' lines as the plan read them, read once
            _quickLineBlocks = plan.Keep ? new Dictionary<string, TextBlock>() : null;
            _quickAppsPart = null;
            _quickAppsStrip = null;
            _quickAppsScroller = null;
            List<Func<bool>>? pending;
            Dictionary<string, TextBlock>? lineBlocks;
            try
            {
                foreach (var section in plan.Sections)
                    if (QuickGameSection(section, plan.Lists, plan.Library) is { } part) column.Children.Add(part);
            }
            finally
            {
                pending = _quickPending;
                lineBlocks = _quickLineBlocks;
                _quickPending = null;
                _quickLines = null;
                _quickLineBlocks = null;
            }
            var scroller = QuickGameScroller(column);
            _menuBody!.Children.Add(scroller);
            // Kept unless something it shows changed while it was being built (DropQuickGameBuild).
            if (plan.Keep && pending != null && lineBlocks != null && plan.Epoch == Volatile.Read(ref _quickGameEpoch))
                _quickGameBuild = new QuickGameBuild(plan.Key, plan.Refs, column, _menuItems.GetRange(first, _menuItems.Count - first), pending)
                {
                    Scroller = scroller, CloseHint = _menuCloseHint, CloseHintLabel = _menuCloseHintLabel,
                    AppsPart = _quickAppsPart, AppsStrip = _quickAppsStrip, AppsScroller = _quickAppsScroller, LineBlocks = lineBlocks,
                };
            _quickAppsPart = null;
            _quickAppsStrip = null;
            _quickAppsScroller = null;
            MenuLap("menu:game-built", lap);
        }

        /// <summary>
        /// What the Game tab is built from, read once for one build: its lists, the library's entries for their rows, its
        /// sections, and over Home (<see cref="Keep"/>) the key and references a kept build is checked against
        /// (<see cref="QuickGameBuild"/>), with the rows' lines as they read now.
        /// </summary>
        private sealed class QuickGamePlan
        {
            public required int Epoch { get; init; }
            public required QuickLists Lists { get; init; }
            public required Dictionary<string, Game> Library { get; init; }
            public required IReadOnlyList<string> Sections { get; init; }
            public required bool Keep { get; init; }
            public required List<object?> Refs { get; init; }
            public required Dictionary<string, string> Lines { get; init; }
            public required string Key { get; init; }
        }

        /// <summary>
        /// Reads what the Game tab shows now (<see cref="QuickGamePlan"/>). The lists are read once for the tab (each asks which
        /// library games and apps run), after what ended outside Scarlett since it last looked is dropped (no timer:
        /// checked here, as the tab is built). Each row's game or app is looked up once, in one pass over the library.
        /// </summary>
        private QuickGamePlan PlanQuickGameTab()
        {
            int epoch = Volatile.Read(ref _quickGameEpoch);
            HomeFeed.ConfirmOpen();
            var (open, recent, apps) = _model.Lists();
            var lists = new QuickLists(open) { Recent = recent, Apps = apps };
            var library = GameMenuViewModel.EntriesFor(LibraryService.Games.Concat(LibraryService.Apps), g => g.Key,
                open.Concat(recent).Concat(apps).Select(r => r.Id));
            var sections = _model.SectionsWith(lists.Empty);
            // Over Home the parts last built are put back when they would come out the same (QuickGameBuild).
            bool keep = _menuHome && !_menuInQuickWindow && !_tourMenuShowing
                && !sections.Contains(GameMenuViewModel.HeaderSection) && !sections.Contains(GameMenuViewModel.ActionsSection);
            var refs = new List<object?>();
            var lines = new Dictionary<string, string>();
            string key = keep ? QuickGameKey(sections, lists, library, refs, lines) : "";
            return new QuickGamePlan { Epoch = epoch, Lists = lists, Library = library, Sections = sections, Keep = keep, Refs = refs, Lines = lines, Key = key };
        }

        /// <summary>The Game tab as last built, when <paramref name="plan"/> says it would come out the same now; otherwise null.</summary>
        private QuickGameBuild? ReusableQuickGame(QuickGamePlan plan) =>
            plan.Keep && !_quickGameReuseFailed && _quickGameBuild is { } last && last.Key == plan.Key && last.Refs.SequenceEqual(plan.Refs, ReferenceEqualityComparer.Instance)
                && last.Pending.All(arrived => arrived()) && KeptScrollersAtStart(last)
                ? last : null;

        /// <summary>
        /// The kept build's scrollers are where a new build's would start: the tab's at the top with the column in it, the
        /// Apps row's at its start. Scrolled, it is built anew rather than put back. Its parts are never moved into new
        /// scrollers: a scroller out of the window keeps holding what it showed after its content is cleared, so WinUI
        /// refused the moved parts as the card opened (on a Legion Go 2, every other opening over Home failed).
        /// </summary>
        private static bool KeptScrollersAtStart(QuickGameBuild last) =>
            last.Scroller is { } scroller && ReferenceEquals(scroller.Content, last.Column) && scroller.VerticalOffset == 0
            && (last.AppsScroller is not { } apps || apps.HorizontalOffset == 0);

        /// <summary>The Game tab's column, <paramref name="width"/> wide (the card's list width), its parts one under the other.</summary>
        private static StackPanel QuickGameColumn(double width) => new()
        {
            Spacing = BoardCardGap, Width = width, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, SettingsTopPad, 0, SidebarInset),
        };

        /// <summary>The Game tab's scroller: up and down, with no bar.</summary>
        private static ScrollViewer QuickGameScroller(StackPanel column) => new() { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };

        // ── The Game tab over Home, kept between builds ─────────────────

        /// <summary>
        /// The Game tab over Home as last built: its column of parts, the items in it (in the cursor's order), the Resume
        /// heading's close hint, the Apps row's parts, and what it was built from. Building the tab is most of what opening
        /// the card costs (well over a hundred elements, each made and laid out anew), and the lists seldom change between
        /// two openings: when they would come out the same, the same parts are put back (ReuseQuickGameTab). Over Home only
        /// (beside a game the card is in another window, whose elements these can't be) and not in the tour.
        /// It is put back only when its <see cref="Key"/> (the palette, the sizes and the pad's faces it was drawn with;
        /// the sections; each row's name, state, art and order) and its <see cref="Refs"/> (the library's games and
        /// apps and Quick Resume's entries the rows' presses hold, by reference) are what they are now, and every picture
        /// it was waiting for (<see cref="Pending"/>) has arrived, as a new build would show it. Dropped outright
        /// (DropQuickGameBuild) when the accent, the pad's faces, the settings, the library or Quick Resume change. The rows'
        /// lines ("Last played 5 min ago") aren't in the key: they change with the time alone, and are set again in place.
        /// </summary>
        private sealed class QuickGameBuild
        {
            public QuickGameBuild(string key, List<object?> refs, StackPanel column, List<MenuItem> items, List<Func<bool>> pending)
            {
                Key = key;
                Refs = refs;
                Column = column;
                Items = items;
                Pending = pending;
            }

            public string Key { get; }
            public List<object?> Refs { get; }
            public StackPanel Column { get; }
            public List<MenuItem> Items { get; }
            /// <summary>For each picture fetched as it was built (art, an app's icon): true once it is there.</summary>
            public List<Func<bool>> Pending { get; }
            /// <summary>The scroller it was last shown in (each build has its own: a new one starts at the top).</summary>
            public ScrollViewer? Scroller { get; set; }
            public FrameworkElement? CloseHint { get; init; }
            public TextBlock? CloseHintLabel { get; init; }
            public StackPanel? AppsPart { get; init; }
            public StackPanel? AppsStrip { get; init; }
            public ScrollViewer? AppsScroller { get; set; }
            /// <summary>Each row's line under its name, by the row's ID: set again in place as it is put back ("5 min ago" moves on).</summary>
            public Dictionary<string, TextBlock> LineBlocks { get; init; } = new();
        }

        private QuickGameBuild? _quickGameBuild;
        // Putting the kept tab back failed once (ReuseQuickGameTab): it is built anew at each opening for the rest of the run.
        private bool _quickGameReuseFailed;
        // Counts the drops, so a build that something changed under isn't kept (the events can come from any thread).
        private int _quickGameEpoch;
        // While the Game tab is built to be kept: the pictures it waits for, and the Apps row's parts (QuickAppsRow).
        private List<Func<bool>>? _quickPending;
        private Dictionary<string, string>? _quickLines;
        // And each row's line, so it can be set again in place (QuickGameBuild.LineBlocks).
        private Dictionary<string, TextBlock>? _quickLineBlocks;
        private StackPanel? _quickAppsPart, _quickAppsStrip;
        private ScrollViewer? _quickAppsScroller;

        /// <summary>The Game tab over Home is built anew next time (something it shows may look different now). Any thread.</summary>
        private void DropQuickGameBuild()
        {
            Interlocked.Increment(ref _quickGameEpoch);
            _quickGameBuild = null;
            WarmHomeCardSoon(); // and built ahead again once Scarlett is idle
        }

        /// <summary>
        /// What the Game tab over Home would be built from now, as text (<see cref="QuickGameBuild.Key"/>), with the objects its
        /// rows' presses would hold added to <paramref name="refs"/> and each shown row's line (by its ID) to
        /// <paramref name="lines"/>: read as the parts read it (QuickOpenNowList, QuickRecentList, QuickAppsRow, QuickListRow,
        /// QuickRowPicture).
        /// </summary>
        private static string QuickGameKey(IReadOnlyList<string> sections, QuickLists lists, IReadOnlyDictionary<string, Game> library, List<object?> refs,
            Dictionary<string, string> lines)
        {
            static uint Argb(Windows.UI.Color c) => (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
            var key = new StringBuilder();
            // What every part is drawn with.
            key.Append(Argb(Palette.Surface)).Append(',').Append(Argb(Palette.TextSecondary)).Append(',').Append(Argb(Palette.OverlayLight))
                .Append(',').Append(Argb(Palette.Text)).Append(',').Append(Argb(Palette.Shade)).Append(',').Append(Argb(Palette.Accent))
                .Append('|').Append(TypeRamp.Body).Append(',').Append(TypeRamp.Title).Append(',').Append(Shape.CornerXL.TopLeft)
                .Append(',').Append(Metrics.GameMenu.ResumeHeight).Append(',').Append(Metrics.GameMenu.QuickRecentThumbHeight)
                .Append(',').Append(Metrics.GameMenu.QuickAppIconSize).Append(',').Append(Metrics.GameMenu.QuickAppTileWidth)
                .Append(',').Append(Metrics.GameMenu.QuickTileGap).Append('|').Append(PadFace.PlayStation);
            foreach (var section in sections) key.Append('\u001e').Append(section);

            // A list's rows; with their art, and their lines (the Apps row has none) read for the build to take from here,
            // which are left out of the key (set again in place when it is put back).
            void Rows(string list, List<QuickRow> rows, bool shown, bool frozen)
            {
                key.Append('\u001e').Append(list);
                foreach (var row in rows)
                {
                    library.TryGetValue(row.Id, out var game);
                    refs.Add(game);
                    key.Append('\u001f').Append(row.Id).Append('\u001d').Append(row.Name).Append('\u001d').Append(row.State);
                    if (shown)
                    {
                        lines[row.Id] = QuickRowLine(row);
                        if (game is { IsApp: false }) key.Append('\u001d').Append(game.LocalLandscape ?? game.LocalHero ?? game.LocalCover);
                    }
                    if (frozen && row.State == QuickRowState.Suspended) refs.Add(QuickResume.Games.FirstOrDefault(x => x.Key == row.Id));
                }
            }
            Rows("open", lists.Open, shown: true, frozen: true);
            Rows("recent", lists.Recent, shown: true, frozen: false);
            Rows("apps", lists.Apps, shown: false, frozen: false);
            // The memory the suspended games hold, under the Resume list.
            key.Append('\u001e').Append(QuickResume.Games.Sum(x => x.CommitBytes));
            return key.ToString();
        }

        /// <summary>
        /// The Game tab's parts as last built (<see cref="QuickGameBuild"/>), put back: in the scroller they were last shown
        /// in (at its start: ReusableQuickGame), taken out of the frame of the opening it was last in, its items in the
        /// cursor's order. The cursor's rings and the close hint are drawn after it, as after a build (FillMenuRows:
        /// UpdateMenuFocus).
        /// </summary>
        private void ReuseQuickGameTab(QuickGameBuild last, QuickGamePlan plan)
        {
            // The lines as they read now (the time since a game was suspended or last played moves on).
            foreach (var (id, line) in plan.Lines)
                if (last.LineBlocks.TryGetValue(id, out var block) && block.Text != line) block.Text = line;
            var scroller = last.Scroller!;
            // Still in the body of an earlier opening's frame (the frame was built anew since): out of it first.
            if (VisualTreeHelper.GetParent(scroller) is Panel shownIn) shownIn.Children.Remove(scroller);
            if (scroller.Parent is Panel kept) kept.Children.Remove(scroller);
            last.Column.Width = MenuListWidth;
            _menuList = last.Column;
            _menuCloseHint = last.CloseHint;
            _menuCloseHintLabel = last.CloseHintLabel;
            _menuItems.AddRange(last.Items);
            _menuBody!.Children.Add(scroller);
        }

        /// <summary>The Game tab's lists as the model gives them, read once for one build of the tab.</summary>
        private sealed record QuickLists(List<QuickRow> Open)
        {
            public List<QuickRow> Recent { get; init; } = new();
            public List<QuickRow> Apps { get; init; } = new();
            public bool Empty => Open.Count == 0 && Recent.Count == 0 && Apps.Count == 0;
        }

        /// <summary>A section of the Game tab, by its ID; null for one with nothing to show (an empty list) or not known here.</summary>
        private FrameworkElement? QuickGameSection(string id, QuickLists lists, IReadOnlyDictionary<string, Game> library) => id switch
        {
            GameMenuViewModel.HeaderSection => QuickGameHeader(),
            GameMenuViewModel.ActionsSection => QuickGameActions(),
            GameMenuViewModel.OpenNowSection => QuickOpenNowList(lists.Open, library),
            GameMenuViewModel.RecentSection => QuickRecentList(lists.Recent, library),
            GameMenuViewModel.AppsSection => QuickAppsRow(lists.Apps, library),
            GameMenuViewModel.EmptySection => QuickListsEmpty(),
            _ => null,
        };

        /// <summary>
        /// The empty part over Home, while nothing is open and nothing was played lately: one muted line saying the lists
        /// fill up. It takes no cursor.
        /// </summary>
        private static FrameworkElement QuickListsEmpty() => new TextBlock
        {
            Text = MenuText("QuickAccessListsEmpty"), FontSize = TypeRamp.Body, Foreground = Paint(MenuMuted), TextWrapping = TextWrapping.WrapWholeWords,
            Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0),
        };

        /// <summary>
        /// The header part: the art of the game or library app in front across the sidebar with its name and status line
        /// over the art's darkened foot (QuickGameBanner), or just the two lines where there is no art to show (what is
        /// in front isn't in the library, or its art isn't on disk); outside the library the title is the program's name
        /// ("Not a game in your library" when it has none), and "Desktop" over the bare desktop (GameMenuSurface.DesktopMode.cs). The status line, running · playing for · FPS, is kept current
        /// by ApplyMenuState.
        /// </summary>
        private FrameworkElement QuickGameHeader()
        {
            var front = _menuGame ?? _menuApp;
            string? art = front is { } game ? game.LocalHero ?? game.LocalLandscape ?? game.LocalCover : null;
            bool banner = art != null && ClipSheet.ArtBrush(art, QuickBannerPixels) != null;
            var title = new TextBlock
            {
                Text = front?.Name ?? (_menuDesktopHeader ? L10n.Get("QuickAccessDesktop") : _menuProgramName ?? L10n.Get("QuickAccessNoGame")), FontSize = banner ? TypeRamp.Title : TypeRamp.TitleLarge, FontWeight = TypeRamp.DisplayWeight,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.WrapWholeWords,
            };
            var status = new TextBlock { FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextBody), Text = MenuStatusLine(), TextTrimming = TextTrimming.CharacterEllipsis };
            _menuLiveStatus = status;
            var words = new StackPanel { Spacing = Shape.RingGap, Children = { title, status } };
            if (banner) return QuickGameBanner(art!, words);
            words.Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0);
            return words;
        }

        // The banner's art is decoded for the sidebar at its widest, at twice the units for a sharp picture on a dense screen.
        private static int QuickBannerPixels => (int)(SidebarMaxWidth * 2);

        /// <summary>
        /// The banner part: <paramref name="art"/> filling a rounded card, darkened towards its foot so
        /// <paramref name="words"/> read over any picture, with the tiles' hairline edge.
        /// </summary>
        private static Border QuickGameBanner(string art, FrameworkElement words)
        {
            var shade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(0), Offset = 0 });
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(Theming.Opacity.Half), Offset = 0.6 });
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(Theming.Opacity.Badge), Offset = 1 });
            words.VerticalAlignment = VerticalAlignment.Bottom;
            return new Border
            {
                Height = Metrics.GameMenu.QuickBannerHeight, CornerRadius = Shape.CornerXL, Background = ClipSheet.ArtBrush(art, QuickBannerPixels),
                BorderBrush = Paint(MenuTileEdge), BorderThickness = new Thickness(1),
                // The shade is a child with the card's corners, so it stays inside them.
                Child = new Border { CornerRadius = Shape.CornerXL, Background = shade, Padding = new Thickness(CardPadX, 0, CardPadX, Shape.RadiusMedium), Child = words },
            };
        }

        /// <summary>
        /// The actions part: Resume across the top (A closes the sidebar and the game is in front again), then the model's
        /// other buttons as tiles side by side (Home, Suspend and Close game over a library game; Home and Close over a
        /// library app; Home alone otherwise).
        /// </summary>
        private FrameworkElement QuickGameActions()
        {
            var actions = _model.Actions;
            var tiles = actions.Where(id => id != GameMenuViewModel.Resume).ToList();
            var grid = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < Math.Max(1, tiles.Count); c++) grid.ColumnDefinitions.Add(new ColumnDefinition());

            if (actions.Contains(GameMenuViewModel.Resume))
            {
                var dark = Paint(Palette.TextOnAccent);
                var resume = new Border
                {
                    Height = ResumeHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(CardPadX, 0, CardPadX, 0), Background = Palette.AccentBrush,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = QuickTileGap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            // A PlayStation pad's cross comes as a picture: the black one where this button's ink is dark.
                            KeyGlyph("A", dark, dark: Palette.TextOnAccent.R + Palette.TextOnAccent.G + Palette.TextOnAccent.B < 384),
                            new TextBlock { Text = L10n.Get("Resume"), FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, Foreground = dark, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                };
                Grid.SetColumnSpan(resume, Math.Max(1, tiles.Count));
                grid.Children.Add(resume);
                ByPress(AddItem(resume, 0, 0, () => _model.Run(GameMenuViewModel.Resume)));
            }

            for (int i = 0; i < tiles.Count; i++)
            {
                var id = tiles[i];
                var (glyph, label) = GameActionLook(id);
                if (id == GameMenuViewModel.CloseGame && _menuGame == null) label = L10n.Get("Close"); // over a library app
                // One line with "…"; on the lit tile a name that doesn't fit scrolls (the tile can't grow).
                var name = new FitText
                {
                    Overflow = TextOverflow.Scroll, HorizontalAlignment = HorizontalAlignment.Center,
                    Block = { Text = label, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, TextAlignment = TextAlignment.Center },
                };
                var tile = new Border
                {
                    Height = QuickTileHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusMedium), Background = TileFill,
                    Child = new StackPanel
                    {
                        Spacing = Shape.RadiusSmall, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = glyph, FontSize = TypeRamp.Title, HorizontalAlignment = HorizontalAlignment.Center },
                            name,
                        },
                    },
                };
                Grid.SetRow(tile, 1);
                Grid.SetColumn(tile, i);
                grid.Children.Add(tile);
                ByPress(AddItem(tile, 1, i, () => _model.Run(id))).Fit(name).Idle = Paint(MenuTileEdge);
            }
            return grid;
        }

        /// <summary>
        /// A list's heading part ("OPEN NOW", "RECENT"), in the cards' heading style, with an "X  …" hint at its right
        /// when <paramref name="closeHint"/> (shown while the cursor is on a row X closes, saying what X does there).
        /// </summary>
        private FrameworkElement QuickListHeading(string title, bool closeHint)
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing,
                Foreground = MenuBrush(MenuMuted), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!closeHint) return head;
            var label = new TextBlock { Text = MenuText("CloseSuspendedGame"), FontSize = TypeRamp.Label, Foreground = MenuBrush(MenuMuted), VerticalAlignment = VerticalAlignment.Center };
            var hint = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = Shape.RadiusSmall, Visibility = Visibility.Collapsed,
                Children = { PadPanel.Glyph("X"), label },
            };
            Grid.SetColumn(hint, 1);
            head.Children.Add(hint);
            _menuCloseHint = hint;
            _menuCloseHintLabel = label;
            return head;
        }

        /// <summary>
        /// The Resume list part: its heading, a row for each library game or app open now besides the one in front (every one
        /// over Home; the model's order: running ones by name, then suspended ones, latest first), and the memory the
        /// suspended games hold. A on a running row brings it to the front (QuickSwitchToRunning); on a suspended one it is
        /// resumed as the full menu's Switch to does, behind the resume screen (MenuSwitchTo); either way the game in front
        /// (over Home: the one running behind Home) is suspended first when the setting says so. X closes it after a
        /// question: a suspended game with the full menu's (AskKillSuspended), a running one with Close game's
        /// (AskCloseRunning). Y is Full menu beside a game. Nothing when nothing else is open.
        /// </summary>
        private FrameworkElement? QuickOpenNowList(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var list = new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(MenuText("Resume"), closeHint: true) } };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var game);
                var el = QuickListRow(row, game, compact: false, out var words);
                list.Children.Add(el);
                var key = row.Id;
                MenuItem item;
                if (row.State == QuickRowState.Suspended)
                {
                    item = ByPress(AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.SwitchTo, key)));
                    if (QuickResume.Games.FirstOrDefault(x => x.Key == key) is { } frozen)
                    {
                        item.X = () => AskKillSuspended(frozen);
                        item.XLabel = MenuText("CloseSuspendedGame");
                    }
                }
                else
                {
                    item = ByPress(AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.SwitchToRunning, key)));
                    if (game != null)
                    {
                        item.X = () => AskCloseRunning(game);
                        item.XLabel = MenuText(game.IsApp ? "Close" : "CloseGame");
                    }
                }
                item.Idle = MenuBrush(MenuTileEdge);
                item.Fit(words);
            }

            long held = QuickResume.Games.Sum(x => x.CommitBytes);
            if (held > 0 && rows.Any(r => r.State == QuickRowState.Suspended))
                list.Children.Add(new TextBlock
                {
                    Text = MenuFormat("Text000GBHeldBySuspendedGames", held / 1073741824.0),
                    FontSize = TypeRamp.BodySmall, Foreground = MenuBrush(MenuMuted), Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0),
                });
            return list;
        }

        /// <summary>
        /// The Recent part: its heading and a compact row for each library game or app played lately that isn't open
        /// (the model's: newest first, at most GameMenuViewModel.RecentCap, none hidden in the library). A starts it
        /// (QuickStartRecent). No X. Nothing when there is nothing to list.
        /// </summary>
        private FrameworkElement? QuickRecentList(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var list = new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(MenuText("QuickAccessRecent"), closeHint: false) } };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var game);
                var el = QuickListRow(row, game, compact: true, out var words);
                list.Children.Add(el);
                var key = row.Id;
                ByPress(AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.StartRecent, key))).Fit(words).Idle = MenuBrush(MenuTileEdge);
            }
            return list;
        }

        /// <summary>
        /// The Apps row part: the library's apps used lately that aren't open, side by side under their heading, the
        /// latest first, scrolling sideways when they don't fit. A starts one at once, as a Recent row does. Null with
        /// no rows.
        /// </summary>
        private FrameworkElement? QuickAppsRow(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = QuickTileGap };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var app);
                var el = QuickAppTile(row, app, out var name);
                strip.Children.Add(el);
                var key = row.Id;
                // No outline at rest: the icon stands on its own; the focus ring still comes with the cursor.
                ByPress(AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.StartRecent, key))).Fit(name);
            }
            var scroller = QuickAppsScroller(strip);
            var part = new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(MenuText("Apps"), closeHint: false), scroller } };
            if (_quickPending != null)
            {
                // Kept with the tab (QuickGameBuild), so a row scrolled sideways can be given a new scroller.
                _quickAppsPart = part;
                _quickAppsStrip = strip;
                _quickAppsScroller = scroller;
            }
            return part;
        }

        /// <summary>The Apps row's scroller: sideways only, with no bar.</summary>
        private static ScrollViewer QuickAppsScroller(StackPanel strip) => new()
        {
            Content = strip, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        /// <summary>
        /// A tile of the Apps row: the app's bare icon (QuickAppIcon) with its name under it on one line (<paramref name="name"/>,
        /// scrolling on the lit tile), on no fill of its own (clear, so all of it takes a tap). No "Last played" line: it is an app.
        /// </summary>
        private Border QuickAppTile(QuickRow row, Game? app, out FitText name)
        {
            var icon = QuickAppIcon(app, Metrics.GameMenu.QuickAppIconSize, TypeRamp.Title);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            name = new FitText
            {
                Overflow = TextOverflow.Scroll, Width = Metrics.GameMenu.QuickAppTileWidth,
                Block = { Text = row.Name, FontSize = TypeRamp.Label, TextAlignment = TextAlignment.Center },
            };
            return new Border
            {
                CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusSmall), Background = MenuBrush(Palette.Clear),
                Child = new StackPanel { Spacing = Shape.RingGap, Children = { icon, name } },
            };
        }

        /// <summary>
        /// An app's bare icon part, <paramref name="size"/> units square: the app mark (<paramref name="markSize"/>) until
        /// the icon is there, read from Scarlett's copy (ArtworkService, ArtKind.Icon) without holding up the card, or for
        /// good when the app has none. No plate behind either.
        /// </summary>
        private Grid QuickAppIcon(Game? app, double size, double markSize)
        {
            var mark = new FontIcon { Glyph = "\uECAA" /* AppIconDefault */, FontSize = markSize, Foreground = MenuBrush(MenuMuted) };
            var picture = new Border { Width = size, Height = size };
            if (app != null)
            {
                _ = FillAppIconAsync(picture, mark, app);
                // The tab is kept only once the icon is there (FillAppIconAsync puts the mark away then).
                _quickPending?.Add(() => mark.Visibility == Visibility.Collapsed);
            }
            return new Grid { Width = size, Height = size, Children = { mark, picture } };
        }

        // An app's icon is decoded at twice its largest size on the card, for a sharp picture on a dense screen.
        private static int QuickAppIconPixels => (int)Math.Ceiling(Metrics.GameMenu.QuickAppIconSize * 2);

        /// <summary>Puts the app's icon on <paramref name="picture"/> once it is read, in place of <paramref name="mark"/>.</summary>
        private static async Task FillAppIconAsync(Border picture, UIElement mark, Game app)
        {
            try
            {
                // Known from an earlier build: no look on disk again (AppIconFiles).
                var path = KnownAppIcon(app) ?? await ArtworkService.GetAsync(app, ArtKind.Icon);
                if (path == null || ClipSheet.ArtBrush(path, QuickAppIconPixels) is not { } brush) return;
                RememberAppIcon(app, path);
                picture.Background = brush;
                mark.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] app icon failed: " + ex.Message); }
        }

        /// <summary>The width of a row's picture part: 16:9 at <paramref name="height"/>.</summary>
        private static double QuickPictureWidth(double height) => Math.Round(height * 16 / 9);

        /// <summary>
        /// A row's picture part: the game's art at <paramref name="height"/> (16:9) over a placeholder with the game mark,
        /// which shows while there is no art (it is fetched when the library has none on disk). An app's is its bare icon
        /// (QuickAppIcon) centred in the same width, so the rows' words line up.
        /// </summary>
        private Grid QuickRowPicture(Game? game, double height, CornerRadius corners, double markSize)
        {
            if (game is { IsApp: true })
            {
                var icon = QuickAppIcon(game, Math.Min(height, Metrics.GameMenu.QuickAppIconSize), markSize);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                return new Grid { Width = QuickPictureWidth(height), Height = height, Children = { icon } };
            }
            string? art = game?.LocalLandscape ?? game?.LocalHero ?? game?.LocalCover;
            var thumb = new Border
            {
                Height = height, Width = QuickPictureWidth(height), CornerRadius = corners,
                Background = art != null ? ClipSheet.ArtBrush(art) : null,
            };
            if (art == null && game != null)
            {
                _ = FillCardArtAsync(thumb, game);
                // The tab is kept only once the art is there.
                _quickPending?.Add(() => thumb.Background != null);
            }
            return new Grid
            {
                Children =
                {
                    new Border
                    {
                        CornerRadius = corners, Background = MenuBrush(Palette.LightAt(Theming.Opacity.Subtle)),
                        Child = new FontIcon { Glyph = "\uE7FC" /* Game */, FontSize = markSize, Foreground = MenuBrush(MenuMuted) },
                    },
                    thumb,
                },
            };
        }

        /// <summary>
        /// One game or app in Quick access's lists: its picture (the art on disk, or Scarlett's copy, as the shelf's cards
        /// get it; a game mark under it until there is one), its name and a line under it ("Running", "Suspended 5 min
        /// ago", "Last played …"), and on a Resume list row a round mark at its end, in the colours Home marks a running and
        /// a suspended game with. <paramref name="compact"/> (Recent): a smaller picture, the name in regular weight, no
        /// mark and less padding. No gameplay clips: a still picture, so nothing plays beside the game. <paramref name="words"/>:
        /// the name and the line, one line each with "…", scrolling on the lit row (its picture sets the row's height).
        /// </summary>
        private Border QuickListRow(QuickRow row, Game? game, bool compact, out FitText[] words)
        {
            var picture = QuickRowPicture(game, compact ? Metrics.GameMenu.QuickRecentThumbHeight : ResumeHeight,
                compact ? Shape.CornerMedium : Shape.CornerLarge, compact ? TypeRamp.Body : TypeRamp.Title);

            string line = _quickLines != null && _quickLines.TryGetValue(row.Id, out var known) ? known : QuickRowLine(row);
            var lineFit = new FitText { Overflow = TextOverflow.Scroll, Block = { Text = line, FontSize = TypeRamp.Label, Foreground = MenuBrush(MenuMuted) } };
            if (_quickLineBlocks != null) _quickLineBlocks[row.Id] = lineFit.Block; // set again in place when the tab is put back
            var nameFit = new FitText
            {
                Overflow = TextOverflow.Scroll,
                Block = { Text = row.Name, FontSize = compact ? TypeRamp.Body : TypeRamp.BodyLarge, FontWeight = compact ? TypeRamp.Regular : TypeRamp.Bold },
            };
            words = new[] { nameFit, lineFit };
            var text = new StackPanel
            {
                Spacing = compact ? 0 : Shape.RingGap, VerticalAlignment = VerticalAlignment.Center, Children = { nameFit, lineFit },
            };
            var g = new Grid { ColumnSpacing = QuickTileGap };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(picture);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            if (!compact && row.State != QuickRowState.None)
            {
                // Home's marks: its running game's line is in the accent, a suspended one's in the secondary text colour.
                var mark = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = Metrics.GameMenu.QuickStateMarkSize, Height = Metrics.GameMenu.QuickStateMarkSize, VerticalAlignment = VerticalAlignment.Center,
                    Fill = row.State == QuickRowState.Running ? Palette.AccentBrush : MenuBrush(Palette.TextSecondary),
                    Margin = new Thickness(0, 0, Shape.RadiusSmall, 0),
                };
                Grid.SetColumn(mark, 2);
                g.Children.Add(mark);
            }
            return new Border
            {
                CornerRadius = Shape.CornerXL, Padding = new Thickness(compact ? Shape.RadiusSmall : Shape.RadiusMedium), Background = MenuBrush(MenuSurface), Child = g,
            };
        }

        /// <summary>The line under a row's name: "Running", "Suspended 5 min ago", "Last played …".</summary>
        private static string QuickRowLine(QuickRow row) => row.State switch
        {
            QuickRowState.Running => MenuText("Running"),
            QuickRowState.Suspended => MenuFormat("Suspended0Ago", Duration(DateTime.Now - (row.At ?? DateTime.Now))),
            _ => row.At is DateTime at ? MenuText("LastPlayed2") + RelativeTime.Ago(new DateTimeOffset(at).ToUnixTimeSeconds()) : "",
        };

        /// <summary>
        /// X on a running row of the Resume list: Close game's question (Close &lt;name&gt;?, it closes at once and unsaved work is
        /// lost), then the game or app is force closed as Close game closes the one in front (GameSession.ForceClose,
        /// every process of it), the list is drawn again without it, and the card stays open.
        /// </summary>
        private void AskCloseRunning(Game g) =>
            AskInMenu(L10n.Format("Close0", g.Name), L10n.Get(g.IsApp ? "QuickAccessAppClosesRightAway" : "TheGameClosesRightAwayAnythingSince"),
                L10n.Get(g.IsApp ? "Close" : "CloseGame"), () =>
                {
                    GameSession.ForceClose(g);
                    _quickClosed.Add(g.Key); // the scan sees it gone only later
                    ShowToast(L10n.Format("0Closed", g.Name));
                    if (_menuOpen && _menuCard) FillMenuBody();
                }, Palette.Danger);

        /// <summary>
        /// A on a running row of the Resume list: the game in front is suspended first when Settings say so (as Switch to
        /// does), the focus is handed from the card's window to the other game's window while that still has it, the
        /// card closes, and the other game or app is brought to the front as Home's Return to game does
        /// (HomeFeed.ReturnToRunning). Over Home the menu closes and Home's Return to game does the rest. With no window to
        /// bring up (it closed since the list was drawn), it starts as a Recent row does (OpenNowRules.SwitchTo).
        /// </summary>
        private void QuickSwitchToRunning(string key)
        {
            if (!_menuOpen || !_menuCard || LibraryService.Games.Concat(LibraryService.Apps).FirstOrDefault(x => x.Key == key) is not { } next) return;
            if (ThemePreview.Holds(PreviewGate.Resume) || !SuspendMenuGameForSwitch()) return;
            var window = GameSession.MainWindow(next);
            if (!OpenNowRules.SwitchTo(window != IntPtr.Zero))
            {
                // The game in front is suspended already (when Settings say so): starting it asks nothing more of it.
                DebugLogger.Log($"[QuickMenu] {next.Name} has no window any more: starting it");
                QuickStartRecent(key);
                return;
            }
            DebugLogger.Log($"[QuickMenu] switching to {next.Name}, running (window 0x{window.ToInt64():X}, over Home={_menuHome})");
            HandFocusFromMenuWindow(window);
            HideGameMenu();
            _homeFeed.ReturnToRunning(next);
        }

        /// <summary>
        /// A on a Recent row: the game in front is suspended first when Settings say so (otherwise it keeps running), the
        /// card closes at once (beside a game it hands the focus to Scarlett first, which comes to the front at Home), and
        /// the game or app starts with the normal launch flow, its page as the loading screen (IShellHost.StartGame,
        /// LaunchSurface.Launch, which suspends a game running behind Home first when the setting says so).
        /// </summary>
        private void QuickStartRecent(string key)
        {
            if (!_menuOpen || !_menuCard || LibraryService.Games.Concat(LibraryService.Apps).FirstOrDefault(x => x.Key == key) is not { } next) return;
            if (ThemePreview.Holds(PreviewGate.Launch)) return;
            // The loading screen is Scarlett's: in desktop mode, Back to Scarlett first, and the game starts there.
            if (BackToScarlettFirst(DesktopCardAction.StartRecent, () => _host.StartGame(next))) return;
            if (!SuspendMenuGameForSwitch()) return;
            DebugLogger.Log($"[QuickMenu] starting {next.Name} from Recent (over Home={_menuHome})");
            LeaveCardForScarlett();
            _host.StartGame(next);
        }

        /// <summary>
        /// The card closes for one of Scarlett's own screens: over Home at once, where Scarlett is in front already (and
        /// nothing of the menu is left under a loading screen); beside a game or app as Home does from the menu (the focus
        /// handed to Scarlett while the card's window has it, Scarlett at Home in front).
        /// </summary>
        private void LeaveCardForScarlett()
        {
            if (_menuHome) HideGameMenu();
            else ReturnHomeFromGameMenu();
        }
    }
}
