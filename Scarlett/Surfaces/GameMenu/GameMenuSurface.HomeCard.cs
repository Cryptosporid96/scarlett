using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace Scarlett.Surfaces
{
    // Opening the card over Home used to build all of it in the press: its frame (the tab strip, the foot, the dim over
    // Home), then the Game tab's lists, a few hundred elements with the code that makes them, well past a frame on the
    // Ally. Now the frame is kept between openings (HomeCard) and put back while it would come out the same, as the Game
    // tab already is (QuickGameBuild); and both are built ahead, hidden and out of the tree, while Scarlett is idle after
    // start (the shell's warm-up, IWarmSurface), in small steps a few frames apart, so the first opening only has to put
    // them back and show them. What either shows is checked again as the card opens: a part whose data changed since is
    // built again then, as before.
    internal sealed partial class GameMenuSurface : IWarmSurface
    {
        private readonly DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        // ── Strings and brushes the card's parts share ─────────────────

        // The menu's strings as read from the resources once: each read goes through the resource loader, and the card's
        // rows read the same few again for every row and every opening. Scarlett's language only changes on its next start
        // (AppLanguage), so what was read is right for the whole run, whichever language that is.
        private static readonly ConcurrentDictionary<string, string> MenuStrings = new();

        /// <summary>The menu's string <paramref name="key"/> (L10n.Get), read once a run.</summary>
        private static string MenuText(string key) => MenuStrings.GetOrAdd(key, static k => L10n.Get(k));

        /// <summary>The menu's string <paramref name="key"/> with <paramref name="values"/> put in (L10n.Format).</summary>
        private static string MenuFormat(string key, params object?[] values) =>
            string.Format(CultureInfo.CurrentCulture, MenuText(key), values);

        // One brush per colour for the card's parts in Scarlett's window, shared by every part drawn in it rather than a new
        // one each (no part changes a brush it was given; a new look gives a part another brush). By the colour itself, so a
        // palette change simply asks for others: nothing has to be dropped. The card in its own window beside a game keeps
        // brushes of its own.
        private readonly Dictionary<uint, SolidColorBrush> _menuBrushes = new();

        private static uint Argb(Color c) => (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;

        /// <summary>A brush of <paramref name="c"/> for a part of the card: shared over Home, a new one in the card's own window.</summary>
        private SolidColorBrush MenuBrush(Color c)
        {
            if (_menuInQuickWindow) return Paint(c);
            uint key = Argb(c);
            if (!_menuBrushes.TryGetValue(key, out var brush)) _menuBrushes[key] = brush = Paint(c);
            return brush;
        }

        // An app's icon file as ArtworkService last gave it, by the app's key, so a build of the card doesn't look on disk
        // for each app's icon again (the lookup checks files before it answers). Forgotten when ArtworkService replaces or
        // deletes an art file (ArtworkService.FilesChanged: a refresh, a new pick) and when the library changes.
        private static readonly ConcurrentDictionary<string, string> AppIconFiles = new();
        private static int _appIconFilesStamp = int.MinValue;

        /// <summary>The icon file found for <paramref name="app"/> before, while no art file has been replaced since; null otherwise.</summary>
        private static string? KnownAppIcon(Game app)
        {
            int stamp = ArtworkService.FilesChanged;
            if (stamp != Volatile.Read(ref _appIconFilesStamp))
            {
                AppIconFiles.Clear();
                Volatile.Write(ref _appIconFilesStamp, stamp);
                return null;
            }
            return AppIconFiles.TryGetValue(app.Key, out var path) ? path : null;
        }

        /// <summary>Keeps the icon file found for <paramref name="app"/>, unless art files changed while it was looked for.</summary>
        private static void RememberAppIcon(Game app, string path)
        {
            if (ArtworkService.FilesChanged == Volatile.Read(ref _appIconFilesStamp)) AppIconFiles[app.Key] = path;
        }

        private void ForgetAppIcons() => AppIconFiles.Clear();

        // ── The card's frame over Home, kept between openings ─────────

        /// <summary>
        /// The card's frame over Home as last built (BuildHomeSidebar): the dim over Home and the card with its tab strip,
        /// body and foot, and the parts the menu keeps hold of. Put back (PutBackHomeCard) while its <see cref="Key"/> (the
        /// card's width, its tabs, and the colours, sizes, motion and pad faces it was drawn with) is what it would be now.
        /// Dropped outright (DropHomeCard) when the accent, the pad's faces or the settings change. Each opening has a new
        /// visuals grid of its own (late steps of an opening tell openings apart by it): only what is in it is kept.
        /// </summary>
        private sealed class HomeCard
        {
            public required string Key { get; init; }
            public required int Epoch { get; init; }
            public required double Width { get; init; }
            public required FrameworkElement Dim { get; init; }
            public required Border Sidebar { get; init; }
            public required Grid Body { get; init; }
            public required TextBlock Status { get; init; }
            public required List<Action<bool>> TabMarks { get; init; }
            public required List<FrameworkElement> TabIcons { get; init; }
            public required Canvas TabDotCanvas { get; init; }
            public required CompositionPropertySet TabDotEdges { get; init; }
            public required float TabDotLength { get; init; }
            public required bool TabDotVertical { get; init; }
            public required FrameworkElement CardHintsNormal { get; init; }
            public required Grid CardHintsHost { get; init; }
        }

        private HomeCard? _homeCard;
        // Counts the drops, so a frame something changed under while it was built isn't kept (the events can come from any thread).
        private int _homeCardEpoch;

        /// <summary>The card's frame is built anew next time (its look may be different now). Any thread.</summary>
        private void DropHomeCard()
        {
            Interlocked.Increment(ref _homeCardEpoch);
            _homeCard = null;
            WarmHomeCardSoon();
        }

        /// <summary>The card's width over Home: the same rule as beside a game (BuildHomeSidebar).</summary>
        private double HomeCardWidth => QuickMenu.SidebarWidth(Root.ActualWidth, SidebarMinWidth, SidebarMaxWidth);

        /// <summary>What the card's frame over Home <paramref name="width"/> wide would be drawn from now, as text (<see cref="HomeCard.Key"/>).</summary>
        private string HomeCardKey(double width)
        {
            var key = new StringBuilder();
            key.Append(width.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(_menuCard);
            // The strip in the player's order, hidden tabs left out: an arrangement changed in Settings builds the card anew.
            foreach (var tab in _model.Strip) key.Append(',').Append(tab);
            key.Append('|').Append(Argb(Palette.Surface)).Append(',').Append(Argb(Palette.Text)).Append(',').Append(Argb(Palette.TextTertiary))
                .Append(',').Append(Argb(Palette.Shade)).Append(',').Append(Argb(Palette.OverlayLight))
                .Append('|').Append(TypeRamp.TitleSmall).Append(',').Append(TypeRamp.BodySmall).Append(',').Append(TypeRamp.Caption)
                .Append(',').Append(Shape.CornerXXL.TopLeft).Append(',').Append(SidebarInset).Append(',').Append(QuickCardMargin)
                .Append(',').Append(Motion.Normal.Ticks).Append('|').Append(PadFace.PlayStation);
            return key.ToString();
        }

        /// <summary>The card's frame over Home built into <paramref name="visuals"/> (BuildHomeSidebar), and kept (<see cref="HomeCard"/>).</summary>
        private void BuildHomeCard(Grid visuals)
        {
            int epoch = Volatile.Read(ref _homeCardEpoch);
            BuildHomeSidebar(visuals);
            _homeCard = null;
            if (epoch != Volatile.Read(ref _homeCardEpoch) || visuals.Children.Count < 2 || visuals.Children[0] is not FrameworkElement dim
                || _menuSidebar is not { } sidebar || _menuBody is not { } body || _menuStatus is not { } status || _tabDotCanvas is not { } canvas
                || _tabDotEdges is not { } edges || _cardHintsNormal is not { } hints || _cardHintsHost is not { } hintsHost) return;
            _homeCard = new HomeCard
            {
                Key = HomeCardKey(_menuSidebarWidth), Epoch = epoch, Width = _menuSidebarWidth,
                Dim = dim, Sidebar = sidebar, Body = body, Status = status,
                TabMarks = new List<Action<bool>>(_menuTabMarks), TabIcons = new List<FrameworkElement>(_tabIcons),
                TabDotCanvas = canvas, TabDotEdges = edges, TabDotLength = _tabDotLength, TabDotVertical = _tabDotVertical,
                CardHintsNormal = hints, CardHintsHost = hintsHost,
            };
        }

        /// <summary>
        /// The card's frame as last built (<see cref="HomeCard"/>), put into <paramref name="visuals"/> as a new build would
        /// leave it: the card away to the left, the tabs' icons undimmed, the indicator out of sight until it is placed, no
        /// status yet. False (and a new build is due) when there is none, it would look different now, or it was taken
        /// off without sliding away (a new build starts away; it isn't moved there here, where the move could be seen).
        /// </summary>
        private bool PutBackHomeCard(Grid visuals)
        {
            if (_homeCard is not { } card || card.Epoch != Volatile.Read(ref _homeCardEpoch)) return false;
            // Still the content of the menu's own window from the last time over a game (it leaves it once the card is
            // shown): the frame isn't taken into that window, a new one is built as before.
            if (GameMenuOverlay.XamlRoot is { } overlayRoot && overlayRoot != Root.XamlRoot) return false;
            if (card.Key != HomeCardKey(HomeCardWidth))
            {
                _homeCard = null;
                return false;
            }
            float away = -(float)(card.Width + SidebarLeft);
            if (card.Sidebar.Translation != new System.Numerics.Vector3(away, 0, 0) || card.Sidebar.Opacity != 1)
            {
                _homeCard = null;
                return false;
            }
            // Out of the visuals of the opening it was last shown in.
            (card.Dim.Parent as Panel)?.Children.Remove(card.Dim);
            (card.Sidebar.Parent as Panel)?.Children.Remove(card.Sidebar);
            visuals.Children.Add(card.Dim);
            visuals.Children.Add(card.Sidebar);

            _menuSidebarWidth = card.Width;
            _menuSidebar = card.Sidebar;
            _menuBody = card.Body;
            _menuStatus = card.Status;
            _menuTabMarks.AddRange(card.TabMarks);
            _tabIcons.AddRange(card.TabIcons);
            _tabDotCanvas = card.TabDotCanvas;
            _tabDotEdges = card.TabDotEdges;
            _tabDotLength = card.TabDotLength;
            _tabDotVertical = card.TabDotVertical;
            _tabDotIndex = -1;
            _cardHintsNormal = card.CardHintsNormal;
            _cardHintsHost = card.CardHintsHost;
            // Command Center's hints (second), and the edit hints, once the board was edited (ShowCardHints puts them third
            // and fourth); which of them shows is set as the rows are (UpdateMenuFocus).
            FrameworkElement? HintsLine(int index) => card.CardHintsHost.Children.Count > index ? card.CardHintsHost.Children[index] as FrameworkElement : null;
            _cardHintsBoard = HintsLine(1);
            _cardHintsEdit = HintsLine(2);
            _cardHintsPanel = HintsLine(3);

            // As a new build starts. The clock and battery come with the menu's state (ApplyMenuState). The tabs' icons are
            // marked for the tab it opens on at once (FillMenuBody marks them again, then with nothing left to fade), as a
            // new frame's are before anything of it is drawn.
            card.Status.Text = "";
            for (int i = 0; i < card.TabIcons.Count && i < card.TabMarks.Count; i++)
            {
                bool on = _model.IsShowing(i);
                var mark = card.TabMarks[i];
                if (card.TabIcons[i] is Border { Child: UIElement icon }) AtOnce(icon, () => mark(on));
            }
            card.TabDotEdges.StopAnimation("L");
            card.TabDotEdges.StopAnimation("R");
            card.TabDotEdges.InsertScalar("L", -10000);
            card.TabDotEdges.InsertScalar("R", -10000 + card.TabDotLength);
            PlaceTabDotOnceShown(card.TabDotCanvas);
            return true;
        }

        /// <summary>Sets a property of <paramref name="element"/> with no implicit transition, so it is simply there.</summary>
        private static void AtOnce(UIElement element, Action set)
        {
            var opacity = element.OpacityTransition;
            var translation = element.TranslationTransition;
            element.OpacityTransition = null;
            element.TranslationTransition = null;
            set();
            element.OpacityTransition = opacity;
            element.TranslationTransition = translation;
        }

        /// <summary>
        /// A new frame places the indicator once its icons first have a size (their SizeChanged); a frame put back has it
        /// already, and is laid out again at the same size, which raises none. So it is placed once the frame is back in the
        /// window and laid out, before that frame is drawn.
        /// </summary>
        private void PlaceTabDotOnceShown(Canvas canvas)
        {
            EventHandler<object>? placed = null;
            placed = (_, _) =>
            {
                if (_tabDotCanvas != canvas || !_menuOpen)
                {
                    canvas.LayoutUpdated -= placed;
                    return;
                }
                if (canvas.XamlRoot == null) return; // not in the window yet
                canvas.LayoutUpdated -= placed;
                MoveTabDot(_model.TabIndex, animate: false);
            };
            canvas.LayoutUpdated += placed;
        }

        // ── Built ahead while Scarlett is idle ─────────────────────────

        // Steps are this far apart at least, each at the dispatcher's low priority, so Home's frames go out between them.
        private const int WarmStepGapMs = 20;

        /// <summary>A build of the card ahead, in steps: the frame, the Game tab's data, each of its sections, then its scroller.</summary>
        private sealed class HomeCardWarm
        {
            /// <summary>The menu's builds when it started: any opening since ends it (BuildGameMenu counts them).</summary>
            public required int Builds { get; init; }
            /// <summary>Asked for again while it was under way: once it ends, another is asked for.</summary>
            public bool Again;
            public QuickGamePlan? Plan;
            public double Width;
            public StackPanel? Column;
            public int Next;
            public readonly List<MenuItem> Items = new();
            public readonly List<Func<bool>> Pending = new();
            public readonly Dictionary<string, TextBlock> LineBlocks = new();
            public StackPanel? AppsPart, AppsStrip;
            public ScrollViewer? AppsScroller;
            public FrameworkElement? CloseHint;
            public TextBlock? CloseHintLabel;
        }

        private HomeCardWarm? _warm;
        private int _menuBuilds;
        private int _warmAsked;

        /// <summary>
        /// Asks the shell to have the card built ahead (<see cref="Warm"/>) once Scarlett is in front and left alone: after
        /// start, and after what was built is dropped or given up. Any thread; one request at a time.
        /// </summary>
        private void WarmHomeCardSoon()
        {
            if (Interlocked.Exchange(ref _warmAsked, 1) == 1) return;
            if (!_dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    Volatile.Write(ref _warmAsked, 0);
                    _host.WarmSoon(this);
                }))
                Volatile.Write(ref _warmAsked, 0);
        }

        /// <summary>
        /// The shell's warm-up, while Scarlett is in front and left alone: the card over Home is built ahead, hidden and out
        /// of the tree, in steps (WarmFrame, WarmData, WarmSection, WarmFinish), unless what is kept is current already.
        /// </summary>
        public void Warm()
        {
            if (_warm != null)
            {
                _warm.Again = true;
                return;
            }
            if (!WarmMayRun()) return;
            var warm = new HomeCardWarm { Builds = _menuBuilds };
            _warm = warm;
            NextWarmStep(warm, "frame", WarmFrame);
        }

        /// <summary>
        /// Nothing of the menu is open or showing (no menu, no quick menu, not the tour's preview) and the shell is up: the
        /// fields the build works in are free. A step that finds otherwise gives up; the menu's closing (HideGameMenu) or
        /// the preview's (CloseTourPreview) asks again.
        /// </summary>
        private bool WarmMayRun() =>
            !_menuOpen && !_tourMenuShowing && !_menuInQuickWindow && _menuVisuals == null && _menuItems.Count == 0
            && _host.ShellVisible && Root.ActualWidth > 0;

        /// <summary>Runs <paramref name="step"/> at least <see cref="WarmStepGapMs"/> from now, at low priority, timed as menu:warm.</summary>
        private void NextWarmStep(HomeCardWarm warm, string name, Action<HomeCardWarm> step)
        {
            _ = Task.Delay(WarmStepGapMs).ContinueWith(_ => _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_warm != warm) return;
                if (!WarmMayRun() || warm.Builds != _menuBuilds)
                {
                    EndWarm(warm, again: true); // given up for now: asked for again (the shell waits until Scarlett is idle)
                    return;
                }
                long at = FrameProbe.Stamp();
                try { step(warm); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[GameMenu] building Quick access ahead failed: {ex.Message}");
                    EndWarm(warm);
                }
                FrameProbe.AddWorkSince("menu:warm", at);
                FrameProbe.AddWorkSince("menu:warm:" + name, at);
            }), TaskScheduler.Default);
        }

        private void EndWarm(HomeCardWarm warm, bool again = false)
        {
            if (_warm != warm) return;
            _warm = null;
            if (again || warm.Again) WarmHomeCardSoon();
        }

        /// <summary>The model is over Home while <paramref name="build"/> runs (what the card's parts read), and closed again after.</summary>
        private void WhileOverHome(Action build)
        {
            _model.OpenOverHome(null);
            try { build(); }
            finally { _model.Closed(); }
        }

        /// <summary>The frame, unless the one kept is current.</summary>
        private void WarmFrame(HomeCardWarm warm)
        {
            WhileOverHome(() =>
            {
                if (_homeCard is { } card && card.Epoch == Volatile.Read(ref _homeCardEpoch) && card.Key == HomeCardKey(HomeCardWidth)) return;
                var closed = ClosedFields.Capture(this);
                try
                {
                    _menuTabMarks.Clear();
                    _tabIcons.Clear();
                    BuildHomeCard(new Grid());
                }
                finally { closed.Restore(this); }
            });
            NextWarmStep(warm, "data", WarmData);
        }

        /// <summary>The Game tab's data, read as an opening reads it: done when the tab kept is current, otherwise its sections follow.</summary>
        private void WarmData(HomeCardWarm warm)
        {
            QuickGamePlan? plan = null;
            WhileOverHome(() => plan = PlanQuickGameTab());
            // Not when a game on it has no art on disk: its picture would be fetched, and nothing is asked of the network
            // here (the opening builds the tab, and fetches it, as before).
            if (plan == null || !plan.Keep || ReusableQuickGame(plan) != null || plan.Library.Values.Any(g => !g.IsApp && (g.LocalLandscape ?? g.LocalHero ?? g.LocalCover) == null))
            {
                EndWarm(warm);
                return;
            }
            _quickGameBuild = null; // stale: the opening would build it again
            warm.Plan = plan;
            warm.Width = _homeCard?.Width ?? HomeCardWidth;
            warm.Column = QuickGameColumn(Math.Max(0, warm.Width - 2 * SidebarInset - 1)); // MenuListWidth at that width
            if (plan.Sections.Count > 0) NextWarmStep(warm, "section", WarmSection);
            else NextWarmStep(warm, "finish", WarmFinish);
        }

        /// <summary>
        /// One section of the Game tab, built as an opening builds it (QuickGameSection), in the menu's own fields for the
        /// step only: they are as they were before it once it is done, so nothing between two steps sees a half-built tab.
        /// </summary>
        private void WarmSection(HomeCardWarm warm)
        {
            var plan = warm.Plan!;
            if (plan.Epoch != Volatile.Read(ref _quickGameEpoch))
            {
                EndWarm(warm, again: true); // something it shows changed: built again from fresh data
                return;
            }
            string section = plan.Sections[warm.Next++];
            var closed = ClosedFields.Capture(this);
            _model.OpenOverHome(null); // what the parts read, as in WhileOverHome
            try
            {
                _menuSidebarWidth = warm.Width;
                _menuItems.AddRange(warm.Items);
                _quickPending = warm.Pending;
                _quickLines = plan.Lines;
                _quickLineBlocks = warm.LineBlocks;
                _quickAppsPart = warm.AppsPart;
                _quickAppsStrip = warm.AppsStrip;
                _quickAppsScroller = warm.AppsScroller;
                _menuCloseHint = warm.CloseHint;
                _menuCloseHintLabel = warm.CloseHintLabel;
                if (QuickGameSection(section, plan.Lists, plan.Library) is { } part) warm.Column!.Children.Add(part);
                warm.Items.Clear();
                warm.Items.AddRange(_menuItems);
                warm.AppsPart = _quickAppsPart;
                warm.AppsStrip = _quickAppsStrip;
                warm.AppsScroller = _quickAppsScroller;
                warm.CloseHint = _menuCloseHint;
                warm.CloseHintLabel = _menuCloseHintLabel;
            }
            finally
            {
                _menuItems.Clear();
                closed.Restore(this);
                _model.Closed();
            }
            if (warm.Next < plan.Sections.Count) NextWarmStep(warm, "section", WarmSection);
            else NextWarmStep(warm, "finish", WarmFinish);
        }

        /// <summary>The Game tab built ahead, in its scroller, kept as an opening keeps it (QuickGameBuild) unless something changed meanwhile.</summary>
        private void WarmFinish(HomeCardWarm warm)
        {
            var plan = warm.Plan!;
            if (plan.Epoch != Volatile.Read(ref _quickGameEpoch))
            {
                EndWarm(warm, again: true);
                return;
            }
            _quickGameBuild = new QuickGameBuild(plan.Key, plan.Refs, warm.Column!, new List<MenuItem>(warm.Items), warm.Pending)
            {
                Scroller = QuickGameScroller(warm.Column!), CloseHint = warm.CloseHint, CloseHintLabel = warm.CloseHintLabel,
                AppsPart = warm.AppsPart, AppsStrip = warm.AppsStrip, AppsScroller = warm.AppsScroller, LineBlocks = warm.LineBlocks,
            };
            EndWarm(warm);
            DebugLogger.Log($"[GameMenu] Quick access over Home built ahead ({warm.Items.Count} rows)");
        }

        /// <summary>
        /// The menu's fields a build ahead works in, as they were before a step: put back after it, so the menu finds them
        /// as it left them (it sets them all as it opens, but some are read while it is closed, such as the card the tour
        /// points at).
        /// </summary>
        private sealed class ClosedFields
        {
            private double _sidebarWidth;
            private Border? _sidebar;
            private Grid? _body;
            private TextBlock? _status;
            private FrameworkElement[] _tabIcons = Array.Empty<FrameworkElement>();
            private Action<bool>[] _tabMarks = Array.Empty<Action<bool>>();
            private Canvas? _dotCanvas;
            private CompositionPropertySet? _dotEdges;
            private bool _dotVertical;
            private float _dotLength, _dotCenter;
            private int _dotIndex;
            private FrameworkElement? _hintsNormal, _hintsBoard, _hintsEdit, _hintsPanel;
            private Grid? _hintsHost;
            private StackPanel? _list;
            private FrameworkElement? _closeHint;
            private TextBlock? _closeHintLabel;
            private List<Func<bool>>? _pending;
            private Dictionary<string, string>? _lines;
            private Dictionary<string, TextBlock>? _lineBlocks;
            private StackPanel? _appsPart, _appsStrip;
            private ScrollViewer? _appsScroller;

            public static ClosedFields Capture(GameMenuSurface m) => new()
            {
                _sidebarWidth = m._menuSidebarWidth, _sidebar = m._menuSidebar, _body = m._menuBody, _status = m._menuStatus,
                _tabIcons = m._tabIcons.ToArray(), _tabMarks = m._menuTabMarks.ToArray(),
                _dotCanvas = m._tabDotCanvas, _dotEdges = m._tabDotEdges, _dotVertical = m._tabDotVertical, _dotLength = m._tabDotLength,
                _dotCenter = m._tabDotCenter, _dotIndex = m._tabDotIndex,
                _hintsNormal = m._cardHintsNormal, _hintsBoard = m._cardHintsBoard, _hintsEdit = m._cardHintsEdit, _hintsPanel = m._cardHintsPanel,
                _hintsHost = m._cardHintsHost,
                _list = m._menuList, _closeHint = m._menuCloseHint, _closeHintLabel = m._menuCloseHintLabel,
                _pending = m._quickPending, _lines = m._quickLines, _lineBlocks = m._quickLineBlocks,
                _appsPart = m._quickAppsPart, _appsStrip = m._quickAppsStrip, _appsScroller = m._quickAppsScroller,
            };

            public void Restore(GameMenuSurface m)
            {
                m._menuSidebarWidth = _sidebarWidth;
                m._menuSidebar = _sidebar;
                m._menuBody = _body;
                m._menuStatus = _status;
                m._tabIcons.Clear();
                m._tabIcons.AddRange(_tabIcons);
                m._menuTabMarks.Clear();
                m._menuTabMarks.AddRange(_tabMarks);
                m._tabDotCanvas = _dotCanvas;
                m._tabDotEdges = _dotEdges;
                m._tabDotVertical = _dotVertical;
                m._tabDotLength = _dotLength;
                m._tabDotCenter = _dotCenter;
                m._tabDotIndex = _dotIndex;
                m._cardHintsNormal = _hintsNormal;
                m._cardHintsBoard = _hintsBoard;
                m._cardHintsEdit = _hintsEdit;
                m._cardHintsPanel = _hintsPanel;
                m._cardHintsHost = _hintsHost;
                m._menuList = _list;
                m._menuCloseHint = _closeHint;
                m._menuCloseHintLabel = _closeHintLabel;
                m._quickPending = _pending;
                m._quickLines = _lines;
                m._quickLineBlocks = _lineBlocks;
                m._quickAppsPart = _appsPart;
                m._quickAppsStrip = _appsStrip;
                m._quickAppsScroller = _appsScroller;
            }
        }
    }
}
