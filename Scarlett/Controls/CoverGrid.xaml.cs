using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>A small store logo shown in a tile's corner.</summary>
    public sealed class StoreIcon : INotifyPropertyChanged
    {
        /// <summary>An empty slot's: a tile's store slots past its stores show this one (hidden), never a null.</summary>
        internal static readonly StoreIcon None = new();

        private ImageSource? _image;
        public ImageSource? Image
        {
            get => _image;
            set { _image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// How a <see cref="CoverItem"/> is drawn: <see cref="Cover"/>, its art filling a card (with its name on the card while
    /// there is none); <see cref="Icon"/>, an icon alone (<see cref="Metrics.CoverGrid.IconSize"/>) with its name under it,
    /// on no card, and no glow; <see cref="Captioned"/>, one card with its art on top and a caption under it (its name, a
    /// quiet line and a short mark at the right), the caption <see cref="Metrics.CoverGrid.CaptionHeight"/> high
    /// (<see cref="CoverGrid.CaptionHeight"/>).
    /// </summary>
    public enum CoverTileShape { Cover, Icon, Captioned }

    /// <summary>Picks a tile's template by its shape (<see cref="CoverItem.Shape"/>).</summary>
    public sealed partial class CoverTemplateSelector : DataTemplateSelector
    {
        public DataTemplate Cover { get; set; } = null!;
        public DataTemplate Icon { get; set; } = null!;
        public DataTemplate Captioned { get; set; } = null!;

        protected override DataTemplate SelectTemplateCore(object item) => item switch
        {
            CoverItem { Shape: CoverTileShape.Icon } => Icon,
            CoverItem { Shape: CoverTileShape.Captioned } => Captioned,
            _ => Cover,
        };

        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
    }

    /// <summary>A tile in a <see cref="CoverGrid"/>.</summary>
    public sealed class CoverItem : INotifyPropertyChanged
    {
        private ImageSource? _art;
        private CardArtwork? _artwork;
        internal Func<Task<string?>>? Artwork { get; init; }
        internal int DecodeWidth { get; init; } = 300;

        public string Title { get; init; } = "";
        /// <summary>How the tile is drawn: a cover (the default) or an icon with its name under it.</summary>
        public CoverTileShape Shape { get; init; }
        /// <summary>A captioned tile: the quiet line under its name ("By Ada"); empty for none.</summary>
        public string Byline { get; init; } = "";
        /// <summary>A captioned tile: the short mark at the right of its caption ("Installed"); empty for none.</summary>
        public string Mark { get; init; } = "";
        public Visibility BylineVisibility => Byline.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>A captioned tile's caption, under its art.</summary>
        public double CaptionHeight => Metrics.CoverGrid.CaptionHeight;
        /// <summary>Room at the caption's sides, as wide as a card's insets.</summary>
        public Thickness CaptionPadding => new(Metrics.CoverGrid.CardInsets, 0, Metrics.CoverGrid.CardInsets, 0);
        /// <summary>An icon tile's icon, square.</summary>
        public double IconSize => Metrics.CoverGrid.IconSize;
        /// <summary>Inside the focus ring, all round (half the card insets on each side).</summary>
        public Thickness Inset => new(Metrics.CoverGrid.CardInsets / 2);
        /// <summary>An icon tile shows its <see cref="Icon"/> glyph in the icon's place until (or unless) its art is there.</summary>
        public Visibility IconMarkVisibility => Icon.Length > 0 && _art == null ? Visibility.Visible : Visibility.Collapsed;
        private readonly Stretch _artStretch = Stretch.UniformToFill;
        public Stretch ArtStretch { get => Shaped ? Stretch.Uniform : _artStretch; init => _artStretch = value; }
        /// <summary>
        /// Set for an emulated game shown as its cartridge or case: the art is the tile, an image with its own outline,
        /// shown whole on a clear background, with a focus ring that follows the outline.
        /// </summary>
        internal Scarlett.Services.Library.CartridgeTemplate? Cartridge { get; init; }
        private bool Shaped => Cartridge != null;
        private static SolidColorBrush TileSurface => Palette.SharedPaint(Palette.ArtPlaceholder);
        private static readonly Brush NoSurface = new SolidColorBrush(Palette.Clear);
        /// <summary>The tile's own rectangle, which a shaped tile drops once its art is in.</summary>
        public Brush Surface => Shaped && _art != null ? NoSurface : TileSurface;
        public Visibility TitleVisibility => Shaped && _art != null ? Visibility.Collapsed : Visibility.Visible;
        private string _badge = "";
        public string Badge
        {
            get => _badge;
            set
            {
                if (_badge == value) return;
                _badge = value;
                PropertyChanged?.Invoke(this, new(nameof(Badge)));
                PropertyChanged?.Invoke(this, new(nameof(BadgeVisibility)));
            }
        }
        /// <summary>Segoe Fluent glyph for tiles without art (e.g. "Add game").</summary>
        public string Icon { get; init; } = "";
        public object? Tag { get; init; }
        /// <summary>1 normally; lower for games that aren't installed.</summary>
        public double Opacity { get; init; } = 1;
        public List<StoreIcon> StoreIcons { get; init; } = new();
        // The tile's four store slots (there are four stores with icons), the first ones in use: see CoverGrid.xaml.
        public StoreIcon StoreIcon0 => StoreIconAt(0);
        public StoreIcon StoreIcon1 => StoreIconAt(1);
        public StoreIcon StoreIcon2 => StoreIconAt(2);
        public StoreIcon StoreIcon3 => StoreIconAt(3);
        public Visibility StoreVisibility0 => StoreSlot(0);
        public Visibility StoreVisibility1 => StoreSlot(1);
        public Visibility StoreVisibility2 => StoreSlot(2);
        public Visibility StoreVisibility3 => StoreSlot(3);
        private StoreIcon StoreIconAt(int slot) => slot < StoreIcons.Count ? StoreIcons[slot] : StoreIcon.None;
        private Visibility StoreSlot(int slot) => slot < StoreIcons.Count ? Visibility.Visible : Visibility.Collapsed;
        public string StoresText { get; init; } = "";
        public Visibility StoresVisibility => StoresText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        internal Action<CoverItem>? Tapped { get; set; }

        public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility IconVisibility => Icon.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public HorizontalAlignment TitleAlignment => Icon.Length > 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left;

        public ImageSource? Art
        {
            get => _art;
            set
            {
                bool shown = _art != null;
                _art = value;
                PropertyChanged?.Invoke(this, new(nameof(Art)));
                if (shown == (value != null)) return;
                if (Shape == CoverTileShape.Icon) PropertyChanged?.Invoke(this, new(nameof(IconMarkVisibility)));
                if (!Shaped) return;
                PropertyChanged?.Invoke(this, new(nameof(Surface)));
                PropertyChanged?.Invoke(this, new(nameof(TitleVisibility)));
            }
        }

        /// <summary>The local art file once its lookup has finished; null before that or when there is none.</summary>
        internal string? ArtPath => _artwork?.Path;
        /// <summary>Nothing more to wait for: the tile has no art to look up, or its lookup has finished.</summary>
        internal bool ArtSettled => Artwork == null || _artwork?.IsResolved == true;
        /// <summary>Raised on the UI thread each time the art lookup finishes.</summary>
        internal event Action<CoverItem>? ArtResolved;

        internal void ShowArtwork()
        {
            if (Artwork == null) return;
            if (_artwork == null)
            {
                _artwork = new CardArtwork(Artwork, DecodeWidth, image => Art = image, shareImages: true);
                _artwork.Resolved += () => ArtResolved?.Invoke(this);
            }
            _artwork.Show();
        }

        internal void HideArtwork() => _artwork?.Hide();

        public void OnTapped() => Tapped?.Invoke(this);

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// A controller-driven cover grid (Library, Game Pass, Store) with a focus ring that glides between covers.
    /// </summary>
    public sealed partial class CoverGrid : UserControl
    {
        private static double RingSpeed => Motion.RingSpeed;
        private static double CardInsets => Metrics.CoverGrid.CardInsets; // Six pixels on each side inside the focus ring.
        // The tiles shown, as the repeater's source: a new list that keeps most of the same tiles is applied step by step
        // (ListEdits), so the tiles that stay keep their elements.
        private ObservableCollection<CoverItem> _items = new();
        // Past this many steps a new list is given to the repeater whole, which makes every tile in view again.
        private const int MaxListEdits = 24;
        private readonly Dictionary<UIElement, CoverItem> _realized = new();
        private bool _active = true, _bringPending;
        private readonly Stopwatch _clock = new();
        private bool _animating, _snap = true;
        private readonly CartridgeRing _shapeRing = new();
        private double _artAspectRatio;
        // The scroller reaches this far past the control (its content pads back) so glows aren't cut at the covers' edge.
        // Sideways the Library rail is 32 away and the window edge 32 in Game Pass; above, covers scroll under the header.
        private static double SideBleed => Metrics.CoverGrid.SideBleed;
        private static double TopBleed => Metrics.CoverGrid.TopBleed;
        private readonly Dictionary<UIElement, CardGlow> _glows = new();
        private readonly Stack<CardGlow> _glowPool = new();
        private CardGlow? _focusedGlow;
        private bool _placeQueued;
        // Glows are placed again only where something changed: these tiles (new, resized, moved, their art found), or
        // all of them when the grid itself changed (its size, its columns, its list).
        private readonly HashSet<UIElement> _glowsToPlace = new();
        private readonly List<UIElement> _placing = new();
        private bool _placeAllGlows, _placeAfterLayout;

        /// <summary>
        /// Set to have the log say how long the covers took: one line each time the grid is filled or shown again, once
        /// every tile on screen has its cover or is known to have none ("[Art] library: 18 covers on screen after 240 ms"),
        /// and one before it when some are still being looked up ("12 of 18 covers on screen after 40 ms").
        /// </summary>
        internal string? LogName { get; set; }
        private long _coversAsked;
        private bool _coversTimed, _coversCheckQueued, _coversPartLogged;
        private int _placeRetries;

        public int Columns { get; set; } = 6;

        /// <summary>
        /// For a grid that spans the screen (Library, Game Pass search, a full-screen panel): on a screen wider than the
        /// design's 1280 (an ultrawide fitted to 1720 × 720), the extra width gains columns of the width they have on the
        /// design, so the covers keep their shape instead of each growing wider and being cropped. A grid in a side panel
        /// doesn't grow with the screen and keeps its columns.
        /// </summary>
        public bool WidensWithScreen { get; set; }
        private int _designColumns = 6;
        private double _captionHeight;
        /// <summary>
        /// Tiles of a set shape (<see cref="SetAspectColumns"/>) with a caption under their art (<see cref="CoverTileShape.Captioned"/>):
        /// the caption's height, added to each tile's. 0 (the default): the tile is its art alone.
        /// </summary>
        public double CaptionHeight
        {
            get => _captionHeight;
            set
            {
                if (_captionHeight == value) return;
                _captionHeight = value;
                if (_artAspectRatio > 0) SizeAspectColumns(ActualWidth);
            }
        }
        /// <summary>The least tile width SetColumns asked for; 0 for tiles of a set shape (SetAspectColumns).</summary>
        private double _minItemWidth = 150;
        public int Index { get; private set; }
        public IReadOnlyList<CoverItem> Items => _items;
        public CoverItem? Current => Index < _items.Count ? _items[Index] : null;

        /// <summary>A pressed (or a focused tile tapped).</summary>
        public event Action<CoverItem>? Activated;

        public CoverGrid()
        {
            InitializeComponent();
            Scroll.Margin = new Thickness(-SideBleed, -TopBleed, -SideBleed, 0);
            // No scroll anchoring: the grid says where to scroll (BringIntoView). Anchoring moved the offset again as the
            // repeater laid rows out while a scroll ran, and on the Go 2 (150 %) up and down presses in quick turns ended
            // in a layout cycle, after which nothing drew again until Scarlett was restarted.
            Scroll.VerticalAnchorRatio = double.NaN;
            ScrollContent.Padding = new Thickness(SideBleed, TopBleed, SideBleed, 0);
            Repeater.ElementPrepared += (_, e) =>
            {
                if ((uint)e.Index >= (uint)_items.Count) return;
                long t = FrameProbe.Stamp();
                var item = _items[e.Index];
                // A tile can be shown by two elements for a moment while the list changes step by step (one being made
                // for its new place before the old is let go): it listens for its art once, and keeps its art until
                // the last element showing it goes.
                if (_realized.Remove(e.Element, out var previous) && !_realized.ContainsValue(previous)) previous.ArtResolved -= OnArtResolved;
                if (!_realized.ContainsValue(item)) item.ArtResolved += OnArtResolved;
                _realized[e.Element] = item;
                if (_active && IsLoaded) item.ShowArtwork();
                if (_glows.TryGetValue(e.Element, out var glow)) glow.SetArt(null); // reused in place: hidden until placed again
                else
                {
                    glow = _glowPool.Count > 0 ? _glowPool.Pop() : NewGlow();
                    _glows[e.Element] = glow;
                    if (e.Element is FrameworkElement fe) fe.SizeChanged += OnCoverSizeChanged;
                }
                if (e.Index == Index) FocusGlow(GlowFocused(item) ? glow : null);
                else if (glow == _focusedGlow) FocusGlow(null);
                if (e.Index == Index) Kick();
                QueuePlaceGlow(e.Element);
                FrameProbe.AddWorkSince("grid:tile", t);
            };
            Repeater.ElementClearing += (_, e) =>
            {
                bool shownElsewhere = false;
                if (_realized.Remove(e.Element, out var item))
                {
                    shownElsewhere = _realized.ContainsValue(item);
                    if (!shownElsewhere)
                    {
                        item.HideArtwork();
                        item.ArtResolved -= OnArtResolved;
                    }
                }
                if (_glows.Remove(e.Element, out var glow))
                {
                    if (e.Element is FrameworkElement fe) fe.SizeChanged -= OnCoverSizeChanged;
                    ReleaseGlow(glow);
                }
                _glowsToPlace.Remove(e.Element);
                if (item == Current)
                {
                    if (shownElsewhere) Kick();
                    else HideRing();
                }
            };
            // A tile that stays while others come or go before it moves: its glow follows once it has been laid out there.
            Repeater.ElementIndexChanged += (_, e) =>
            {
                _glowsToPlace.Add(e.Element);
                PlaceGlowsAfterLayout();
                if (e.NewIndex == Index || e.OldIndex == Index)
                {
                    UpdateGlowFocus();
                    Kick();
                }
            };
            Loaded += (_, _) => Resume();
            Unloaded += (_, _) => Suspend();
            Repeater.SizeChanged += (_, _) => { Kick(); QueuePlaceGlows(); };
            Ring.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            _shapeRing.Element.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            Overlay.Children.Add(_shapeRing.Element);
            _ringPlace = MakeRingPlace();
            SizeChanged += (_, e) =>
            {
                ApplyColumns(e.NewSize.Width);
                if (_artAspectRatio > 0) SizeAspectColumns(e.NewSize.Width);
                _snap = true;
                Kick();
                QueuePlaceGlows();
            };
            // The ring sits in the scrolled content, so scrolling doesn't move it: it is only looked at again while it
            // hasn't found its cover (one being made as the grid scrolls to it).
            Scroll.ViewChanged += (_, _) => { if (!_ringPlaced) Kick(); };
            ClipTilesAtTheTop();
        }

        /// <summary>
        /// The scroller reaches TopBleed above the grid's own top, so the top row's glow and ring aren't cut off there.
        /// The tiles themselves stop at the grid's top: scrolled, a row partly above would otherwise be drawn in that strip,
        /// up against what sits over the grid (the search bar over the results). Their glows and the ring stop there too
        /// once scrolled (ScrollTopClip): only the tiles did, and the glows of a row scrolled away stayed up to the search bar. The clip follows the scroller on the
        /// compositor, so it keeps up with an animated scroll.
        /// </summary>
        private void ClipTilesAtTheTop()
        {
            // A rectangle far wider and taller than any grid, its top edge at the scroller's offset (the tiles' own
            // coordinates start at the grid's top): a geometric clip doesn't go by the visual's size, which XAML doesn't set.
            const float Far = 1_000_000;
            var visual = ElementCompositionPreview.GetElementVisual(Repeater);
            var compositor = visual.Compositor;
            var area = compositor.CreateRectangleGeometry();
            area.Size = new Vector2(2 * Far, 2 * Far);
            var follow = compositor.CreateExpressionAnimation("Vector2(-far, Max(0, -scroll.Translation.Y))");
            follow.SetScalarParameter("far", Far);
            follow.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(Scroll));
            area.StartAnimation(nameof(CompositionRectangleGeometry.Offset), follow);
            visual.Clip = compositor.CreateGeometricClip(area);
            // The glows and the ring stop at the same line once scrolled; at rest the top row's still reach above it.
            ScrollTopClip.Apply(Glows, Scroll, 0, TopBleed);
            ScrollTopClip.Apply(Overlay, Scroll, 0, TopBleed);
        }

        private bool _ringVisible = true;

        /// <param name="keepArtwork">
        /// Inactive but likely back soon (another tab while Scarlett is in front): keep the decoded covers, so coming back
        /// doesn't decode them all again in one go. They're released once it's called without this.
        /// </param>
        internal void SetActive(bool active, bool keepArtwork = false)
        {
            if (_active == active)
            {
                if (!active && !keepArtwork) HideRealizedArtwork();
                return;
            }
            _active = active;
            if (active && IsLoaded) Resume();
            else Suspend(keepArtwork);
        }

        private void HideRealizedArtwork()
        {
            foreach (var item in _realized.Values) item.HideArtwork();
            // The pictures kept for tiles made again go too: what is let go here is meant to free the memory.
            SharedImages.Clear();
        }

        private void Resume()
        {
            if (!_active) return;
            AskForTiles();
            TimeCovers();
            foreach (var item in _realized.Values) item.ShowArtwork();
            if (_bringPending) QueueBringIntoView();
            Kick();
            UpdateGlowFocus();
            QueuePlaceGlows();
        }

        // Which tiles exist goes by what XAML last took to be in view, and that goes by where the grid was when it was
        // last drawn. A grid whose list was set while its tab was off to the side (ShellPage.TabFar) has no tiles, and
        // isn't told when the tab comes back: it stayed empty until its list changed. So a grid that comes back with
        // less than a row measures again on the frames that follow, until XAML has drawn it in its place (the frame
        // the tab comes back in is too early) and the tiles are there.
        private int _tileFrames;
        private const int TileFrames = 30;

        private bool MissingTiles => _realized.Count < Math.Min(_items.Count, Math.Max(1, Columns));

        private void AskForTiles()
        {
            if (_tileFrames > 0 || !MissingTiles) return;
            _tileFrames = TileFrames;
            CompositionTarget.Rendering += OnTileFrame;
        }

        private void OnTileFrame(object? sender, object e)
        {
            if (_active && IsLoaded && MissingTiles && --_tileFrames > 0)
            {
                Repeater.InvalidateMeasure();
                return;
            }
            int asked = TileFrames - _tileFrames;
            if (LogName != null && _active && asked > 0)
                DebugLogger.Log($"[Art] {LogName}: {_realized.Count} of {_items.Count} tiles after asking again for {asked} frames");
            _tileFrames = 0;
            CompositionTarget.Rendering -= OnTileFrame;
        }

        private void Suspend(bool keepArtwork = false)
        {
            if (!keepArtwork) HideRealizedArtwork();
            StopRendering();
            _snap = true;
        }

        private void QueueBringIntoView() => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active || !IsLoaded || !_bringPending) return;
            _bringPending = false;
            BringIntoView(false);
        });

        /// <summary>Hide the focus ring while controller focus is elsewhere (rail, header).</summary>
        public void SetRingVisible(bool visible)
        {
            if (_ringVisible == visible) return;
            _ringVisible = visible;
            if (visible) Kick();
            else { HideRing(); StopRendering(); _snap = true; }
            UpdateGlowFocus();
        }

        public void SetColumns(int columns, double minWidth, double minHeight)
        {
            _designColumns = columns;
            _artAspectRatio = 0;
            _minItemWidth = minWidth;
            Layout.ItemsStretch = UniformGridLayoutItemsStretch.Fill;
            ApplyColumns(ActualWidth);
            Layout.MinItemHeight = minHeight;
            QueuePlaceGlows();
        }

        public void SetAspectColumns(int columns, double aspectRatio)
        {
            _designColumns = columns;
            _artAspectRatio = aspectRatio;
            ApplyColumns(ActualWidth);
            Layout.ItemsStretch = UniformGridLayoutItemsStretch.None;
            SizeAspectColumns(ActualWidth);
            QueuePlaceGlows();
        }

        /// <summary>The columns for a grid <paramref name="width"/> wide: the design's, plus any <see cref="WidensWithScreen"/> adds.</summary>
        private void ApplyColumns(double width)
        {
            int columns = _designColumns;
            double screen = WidensWithScreen ? (XamlRoot?.Content as InterfaceScaleHost)?.LayoutSize.Width ?? 0 : 0;
            double extra = screen - InterfaceScale.DesignWidth;
            if (extra > 0 && width > extra)
                columns += (int)Math.Round(extra / ((width - extra) / _designColumns)); // the extra width over a design column's width
            // Tiles of a least width: as many columns as fit (GridFit), with tiles narrow enough that the layout draws
            // exactly those, so the cursor's steps match the rows drawn. (Tiles of a set shape are sized from the columns.)
            if (_artAspectRatio <= 0 && _minItemWidth > 0)
            {
                var (fit, itemWidth) = GridFit.Fit(width, columns, _minItemWidth, Layout.MinColumnSpacing);
                if (Layout.MinItemWidth != itemWidth)
                {
                    Layout.MinItemWidth = itemWidth;
                    if (fit != columns || itemWidth < _minItemWidth)
                        DebugLogger.Log($"[CoverGrid] {width:0} wide: {fit} columns of {itemWidth:0} (asked for {columns} of {_minItemWidth:0})");
                }
                columns = fit;
            }
            if (columns == Columns && Layout.MaximumRowsOrColumns == columns) return;
            Columns = columns;
            Layout.MaximumRowsOrColumns = columns;
            // The selected game moves to another row: keep it in view once the grid has laid out again.
            if (_items.Count > 0) { _bringPending = true; QueueBringIntoView(); }
        }

        private void SizeAspectColumns(double width)
        {
            double cellWidth = Math.Floor((width - Layout.MinColumnSpacing * (Columns - 1)) / Columns);
            if (cellWidth <= CardInsets) return;
            Layout.MinItemWidth = cellWidth;
            Layout.MinItemHeight = (cellWidth - CardInsets) / _artAspectRatio + CardInsets + _captionHeight;
        }

        /// <summary>
        /// The grid shows exactly these tiles, the same objects in the same order: setting them again would only move the
        /// cursor (to the start, or to the tile with the focus tag).
        /// </summary>
        public bool Shows(IReadOnlyList<CoverItem> items)
        {
            if (items.Count != _items.Count) return false;
            for (int i = 0; i < items.Count; i++)
                if (!ReferenceEquals(items[i], _items[i])) return false;
            return true;
        }

        /// <summary>
        /// Shows these tiles. When most of them are tiles shown now (the same objects, as the Library keeps them), the list
        /// changes step by step: the tiles that stay keep their elements, art and glows, and only those that come or go are
        /// made or dropped. Otherwise every tile is made again.
        /// </summary>
        public void SetItems(IEnumerable<CoverItem> items, string emptyText, object? focusTag = null)
        {
            var list = items.ToList();
            var wasCurrent = Current;
            var edits = _items.Count > 0 && list.Count > 0 ? ListEdits.Plan(_items, list, MaxListEdits) : null;
            if (edits != null)
            {
                // The repeater follows each step (ElementClearing, ElementIndexChanged, and ElementPrepared when it next
                // lays out); the tiles' own state follows from those.
                ListEdits.Apply(_items, edits);
            }
            else
            {
                foreach (var old in _realized.Values)
                {
                    old.HideArtwork();
                    old.ArtResolved -= OnArtResolved;
                }
                _realized.Clear();
                foreach (var (element, glow) in _glows)
                {
                    if (element is FrameworkElement fe) fe.SizeChanged -= OnCoverSizeChanged;
                    ReleaseGlow(glow);
                }
                _glows.Clear();
                _glowsToPlace.Clear();
                _items = new ObservableCollection<CoverItem>(list);
            }
            int focus = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].Tapped = OnTileTapped;
                if (focusTag != null && Equals(_items[i].Tag, focusTag)) focus = i;
            }
            Index = focus;
            EmptyText.Text = emptyText;
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // The ring stays on a tile that is still the current one (it goes straight to where that tile is now).
            if (edits == null || !ReferenceEquals(wasCurrent, Current)) HideRing();
            _snap = true;
            TimeCovers();
            if (edits == null) Repeater.ItemsSource = _items;
            _bringPending = true;
            if (_active && IsLoaded) QueueBringIntoView();
            UpdateGlowFocus();
            if (edits == null) QueuePlaceGlows();
            else
            {
                // Tiles that stayed may have moved: placed once the repeater has laid them out in their new places.
                _placeAllGlows = true;
                PlaceGlowsAfterLayout();
                Kick();
            }
        }

        private void OnTileTapped(CoverItem item)
        {
            int i = _items.IndexOf(item);
            if (i == Index) Activated?.Invoke(item);
            else SetIndex(i);
        }

        public bool Handle(PadButton b)
        {
            switch (b)
            {
                case PadButton.Left when Index % Step() > 0: return SetIndex(Index - 1);
                case PadButton.Right when Index % Step() < Step() - 1: return SetIndex(Index + 1);
                case PadButton.Up: return SetIndex(Index - Step());
                case PadButton.Down: return SetIndex(Math.Min(Index + Step(), _items.Count - 1));
                case PadButton.A when Current != null: Activated?.Invoke(Current); return true;
            }
            return false;
        }

        /// <summary>
        /// The columns the cursor steps by: the ones the layout drew, read off the tiles it placed (the most in one row),
        /// so Down lands on the tile under the cursor even when the layout fits another number than <see cref="Columns"/>.
        /// A mismatch is logged once for each width.
        /// </summary>
        private int Step()
        {
            var rows = new Dictionary<int, int>();
            foreach (var element in _realized.Keys)
                if (element is FrameworkElement { ActualWidth: > 0 } tile)
                {
                    int y = (int)Math.Round(tile.ActualOffset.Y);
                    rows[y] = rows.GetValueOrDefault(y) + 1;
                }
            if (rows.Count < 2) return Math.Max(1, Columns); // one row: nothing below to land on
            int drawn = rows.Values.Max();
            if (drawn == Columns) return Columns;
            if (_stepMismatchWidth != ActualWidth)
            {
                _stepMismatchWidth = ActualWidth;
                DebugLogger.Log(FormattableString.Invariant($"[CoverGrid] {LogName ?? "grid"}: {ActualWidth:0.##} wide draws {drawn} columns of {Layout.MinItemWidth:0.##}, not {Columns}: the cursor steps by {drawn}"));
            }
            return drawn;
        }

        private double _stepMismatchWidth = -1;

        public bool SetIndex(int i)
        {
            if (i < 0 || i >= _items.Count || i == Index) return false;
            Index = i;
            UiSound.Play(ElementSoundKind.Focus);
            UpdateGlowFocus();
            BringIntoView(true);
            return true;
        }

        public void BringIntoView(bool animate)
        {
            if (!_active || !IsLoaded || Index >= _items.Count) return;
            // Where the row is, from the grid's own shape: no tile is made for it (making one while the repeater lays
            // out could feed back into its layout), and the scroll is the ScrollViewer's own, so nothing else moves it.
            double h = Repeater.TryGetElement(Index) is FrameworkElement { ActualHeight: > 0 } fe ? fe.ActualHeight : Layout.MinItemHeight;
            double top = TopBleed + Index / Step() * (h + Layout.MinRowSpacing);
            // 35% down the visible grid; the viewport also covers the glow's strip above it, so aim past that.
            double room = Scroll.ViewportHeight - h;
            double ratio = room > TopBleed ? (TopBleed + 0.35 * (room - TopBleed)) / room : 0.35;
            double offset = Math.Clamp(top - ratio * Math.Max(0, room), 0, Math.Max(0, Scroll.ScrollableHeight));
            if (Math.Abs(offset - Scroll.VerticalOffset) >= 0.5)
                Scroll.ChangeView(null, offset, null, disableAnimation: !animate);
            Kick();
        }

        // ── Glows (one per realized cover, in a layer beneath all of them) ──

        private CardGlow NewGlow()
        {
            var glow = new CardGlow();
            Glows.Children.Add(glow.Element);
            return glow;
        }

        private void ReleaseGlow(CardGlow glow)
        {
            if (glow == _focusedGlow) FocusGlow(null);
            glow.SetArt(null);
            _glowPool.Push(glow);
        }

        // Tiles with a glyph, icon-shaped tiles and cartridges (drawn on a clear background) get none. A captioned tile's
        // glow takes its art's colour and lies behind the whole card, caption included.
        private static string? GlowArt(CoverItem item) =>
            item.Artwork != null && item.Icon.Length == 0 && item.Cartridge == null && item.Shape is CoverTileShape.Cover or CoverTileShape.Captioned ? item.ArtPath : null;

        // Games that aren't installed keep their glow at rest.
        private bool GlowFocused(CoverItem item) => _ringVisible && _active && item.Opacity >= 1;

        private void FocusGlow(CardGlow? glow)
        {
            if (glow == _focusedGlow) return;
            _focusedGlow?.SetFocused(false);
            _focusedGlow = glow;
            glow?.SetFocused(true);
        }

        private void UpdateGlowFocus()
        {
            CardGlow? glow = null;
            if (Current is { } item && GlowFocused(item) && Repeater.TryGetElement(Index) is { } el) _glows.TryGetValue(el, out glow);
            FocusGlow(glow);
        }

        private void OnArtResolved(CoverItem item)
        {
            foreach (var (element, shown) in _realized)
                if (ReferenceEquals(shown, item)) _glowsToPlace.Add(element);
            _placeRetries = 0;
            QueuePlacement();
            if (LogName == null || _coversTimed || _coversCheckQueued) return;
            // Looked at once the tiles being laid out now are all there: a cover on disk resolves while its tile is prepared.
            _coversCheckQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _coversCheckQueued = false;
                if (_coversTimed || !_active || _realized.Count == 0) return;
                double ms = Stopwatch.GetElapsedTime(_coversAsked).TotalMilliseconds;
                int settled = _realized.Values.Count(tile => tile.ArtSettled);
                if (settled < _realized.Count)
                {
                    // The first look says how many came straight from disk; the rest are being found or downloaded.
                    if (!_coversPartLogged) DebugLogger.Log(FormattableString.Invariant($"[Art] {LogName}: {settled} of {_realized.Count} covers on screen after {ms:F0} ms"));
                    _coversPartLogged = true;
                    return;
                }
                _coversTimed = true;
                int without = _realized.Values.Count(tile => tile.Artwork != null && tile.ArtPath == null);
                DebugLogger.Log(FormattableString.Invariant(
                    $"[Art] {LogName}: {_realized.Count} covers on screen after {ms:F0} ms{(without > 0 ? $" ({without} without art)" : "")}"));
            });
        }

        /// <summary>Starts the clock for <see cref="LogName"/>'s line: the covers on screen are being asked for again.</summary>
        private void TimeCovers()
        {
            _coversAsked = Stopwatch.GetTimestamp();
            _coversTimed = _coversPartLogged = false;
        }

        private void OnCoverSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is UIElement element) QueuePlaceGlow(element);
        }

        /// <summary>Every glow is placed again: the grid's size, columns or list changed.</summary>
        private void QueuePlaceGlows()
        {
            _placeAllGlows = true;
            _placeRetries = 0;
            QueuePlacement();
        }

        /// <summary>One tile's glow is placed again: the tile is new, or its size changed.</summary>
        private void QueuePlaceGlow(UIElement element)
        {
            _glowsToPlace.Add(element);
            _placeRetries = 0;
            QueuePlacement();
        }

        // Tiles moved by a change to the list are where they belong only once the repeater has laid them out again, so
        // their glows are placed after the next layout rather than at once.
        private void PlaceGlowsAfterLayout()
        {
            if (_placeAfterLayout) return;
            _placeAfterLayout = true;
            Repeater.LayoutUpdated += OnLaidOutForGlows;
        }

        private void OnLaidOutForGlows(object? sender, object e)
        {
            Repeater.LayoutUpdated -= OnLaidOutForGlows;
            _placeAfterLayout = false;
            _placeRetries = 0;
            QueuePlacement();
        }

        private void QueuePlacement()
        {
            if (_placeQueued || _glows.Count == 0) return;
            _placeQueued = DispatcherQueue.TryEnqueue(PlaceGlows);
        }

        /// <summary>
        /// Puts each glow that needs it on its cover's card (positions are only known after layout) and gives it the art's
        /// colour. The glows' layer and the tiles' repeater share the scrolled content, so one transform between the two
        /// and each tile's own offset in the repeater say where its card is: a transform for every glow on every new tile
        /// was most of a step down the grid.
        /// </summary>
        private void PlaceGlows()
        {
            _placeQueued = false;
            long t = FrameProbe.Stamp();
            bool all = _placeAllGlows;
            _placeAllGlows = false;
            Point origin;
            try { origin = Repeater.TransformToVisual(Glows).TransformPoint(new Point(0, 0)); }
            catch
            {
                // Not in the visual tree yet: look again shortly.
                _placeAllGlows |= all;
                if (_placeRetries++ < 4) QueuePlacement();
                return;
            }
            bool unplaced = false;
            if (all)
            {
                _glowsToPlace.Clear();
                foreach (var (element, glow) in _glows) unplaced |= !PlaceGlow(element, glow, origin);
            }
            else
            {
                _placing.Clear();
                _placing.AddRange(_glowsToPlace);
                _glowsToPlace.Clear();
                foreach (var element in _placing)
                    if (_glows.TryGetValue(element, out var glow)) unplaced |= !PlaceGlow(element, glow, origin);
                _placing.Clear();
            }
            // Covers realized but not yet arranged: look again shortly, a few times at most (a hidden grid never arranges).
            if (unplaced && _placeRetries++ < 4) QueuePlacement();
            FrameProbe.AddWorkSince("grid:glows", t);
        }

        /// <summary>Places one glow; false (and kept for the next look) when its tile hasn't been laid out yet.</summary>
        private bool PlaceGlow(UIElement element, CardGlow glow, Point origin)
        {
            if (!_realized.TryGetValue(element, out var item) || element is not FrameworkElement el) return true;
            double w = el.ActualWidth - CardInsets, h = el.ActualHeight - CardInsets;
            if (w <= 0 || h <= 0)
            {
                _glowsToPlace.Add(element);
                return false;
            }
            var at = el.ActualOffset;
            var g = glow.Element;
            Canvas.SetLeft(g, origin.X + at.X + CardInsets / 2);
            Canvas.SetTop(g, origin.Y + at.Y + CardInsets / 2);
            g.Width = w;
            g.Height = h;
            glow.SetArt(GlowArt(item));
            return true;
        }

        // ── Ring animation ──────────────────────────────────────────────
        // The ring's glide from cover to cover runs on the compositor (RingGlide): a press looks once at where the cover
        // is and starts one animation, where the ring used to be moved through XAML's layout on every frame of its glide
        // (about a third of a second after each press). Its size still eases frame by frame, but only changes when the
        // covers' size does. Its fades are its own Opacity, as before.

        // RingHost's place: "P" is where the ring is going (animated), "S" the display's scale. Its visual's Translation
        // follows P rounded to whole pixels, as XAML's layout rounded the ring's Canvas place, so it rests as sharp.
        private readonly CompositionPropertySet _ringPlace;
        // The glide under way, and when it set off: where the ring is now, without asking the compositor.
        private RingGlide _glide;
        private long _glideAt;
        // The ring's size, eased frame by frame when the covers' size changes.
        private double _ringW, _ringH;
        // Where the next glide starts from instead of where the ring is: the cartridge the cursor was last on.
        private (double X, double Y)? _ringFrom;
        // The ring is on its cover: scrolling needn't look again.
        private bool _ringPlaced;

        private CompositionPropertySet MakeRingPlace()
        {
            ElementCompositionPreview.SetIsTranslationEnabled(RingHost, true);
            var visual = ElementCompositionPreview.GetElementVisual(RingHost);
            var compositor = visual.Compositor;
            var place = compositor.CreatePropertySet();
            place.InsertVector3("P", Vector3.Zero);
            place.InsertScalar("S", 1);
            var follow = compositor.CreateExpressionAnimation("Vector3(Round(g.P.X * g.S) / g.S, Round(g.P.Y * g.S) / g.S, 0)");
            follow.SetReferenceParameter("g", place);
            visual.StartAnimation("Translation", follow);
            return place;
        }

        private void Kick()
        {
            _ringPlaced = false;
            if (_animating || !_active || !IsLoaded || !_ringVisible || _items.Count == 0) return;
            _animating = true;
            _clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, object e)
        {
            long t = FrameProbe.Stamp();
            double dt = Math.Min(_clock.Elapsed.TotalSeconds, 0.05);
            _clock.Restart();
            if (!Step(dt)) StopRendering();
            FrameProbe.AddWorkSince("grid:ring", t);
        }

        private void StopRendering()
        {
            if (!_animating) return;
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
        }

        private void HideRing()
        {
            _ringPlaced = false;
            Ring.Opacity = 0;
            _shapeRing.Element.Opacity = 0;
        }

        private static bool Approach(ref double v, double t, double k)
        {
            double d = t - v;
            if (Math.Abs(d) < RingGlide.Settle) { v = t; return false; }
            v += d * k;
            return true;
        }

        /// <summary>Puts the ring on the current cover. True while it needs another frame (its size easing).</summary>
        private bool Step(double dt)
        {
            if (Index >= _items.Count) return false;
            if (Repeater.TryGetElement(Index) is not FrameworkElement el || el.ActualWidth == 0)
            {
                HideRing();
                return false;
            }
            Point p;
            try { p = el.TransformToVisual(Overlay).TransformPoint(new Point(0, 0)); }
            catch { return false; } // not in the visual tree yet
            if (_items[Index].Cartridge is { } cartridge)
            {
                // A cartridge or case: the ring follows its outline. It sits where the image is, inside the tile's margin.
                double boxW = el.ActualWidth - CardInsets, boxH = el.ActualHeight - CardInsets;
                double scale = Math.Min(boxW / cartridge.Width, boxH / cartridge.Height);
                double rw = cartridge.Width * scale, rh = cartridge.Height * scale;
                // The plain ring fades where it is, and glides from this tile to the next.
                _ringFrom = (p.X, p.Y);
                _ringW = el.ActualWidth;
                _ringH = el.ActualHeight;
                _snap = false;
                _shapeRing.Show(cartridge, rw);
                Canvas.SetLeft(_shapeRing.Element, p.X + (el.ActualWidth - rw) / 2);
                Canvas.SetTop(_shapeRing.Element, p.Y + (el.ActualHeight - rh) / 2);
                _shapeRing.Element.Width = rw;
                _shapeRing.Element.Height = rh;
                _shapeRing.Element.Opacity = 1;
                Ring.Opacity = 0;
                _ringPlaced = true;
                return false;
            }
            _shapeRing.Element.Opacity = 0;
            bool snap = _snap;
            double k = snap ? 1 : 1 - Math.Exp(-RingSpeed * dt);
            _snap = false;
            double w = _ringW, h = _ringH;
            bool sizing = Approach(ref w, el.ActualWidth, k) | Approach(ref h, el.ActualHeight, k);
            _ringW = w;
            _ringH = h;
            if (Ring.Width != w) Ring.Width = w;
            if (Ring.Height != h) Ring.Height = h;
            MoveRing(p.X, p.Y, snap);
            Ring.Opacity = 1;
            _ringPlaced = !sizing;
            return sizing;
        }

        /// <summary>Sends the ring to (<paramref name="x"/>, <paramref name="y"/>): straight there, or gliding on the compositor.</summary>
        private void MoveRing(double x, double y, bool snap)
        {
            long now = Stopwatch.GetTimestamp();
            bool restart = _ringFrom != null;
            var (fromX, fromY) = _ringFrom ?? _glide.Position(Stopwatch.GetElapsedTime(_glideAt, now).TotalSeconds);
            _ringFrom = null;
            // Already on its way there (or there): the glide under way goes on.
            if (!snap && !restart && x == _glide.ToX && y == _glide.ToY) return;
            var glide = snap ? RingGlide.At(x, y) : RingGlide.Plan(fromX, fromY, x, y, RingSpeed);
            _glide = glide;
            _glideAt = now;
            _ringPlace.InsertScalar("S", (float)(XamlRoot?.RasterizationScale ?? 1));
            if (glide.Jumps || restart)
            {
                _ringPlace.StopAnimation("P");
                _ringPlace.InsertVector3("P", glide.Jumps ? new Vector3((float)x, (float)y, 0) : new Vector3((float)fromX, (float)fromY, 0));
                if (glide.Jumps) return;
            }
            // From where the ring is now on the compositor (a glide under way included) to the cover.
            var compositor = _ringPlace.Compositor;
            var move = compositor.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, new Vector3((float)x, (float)y, 0),
                CompositionEasingFunction.CreateExponentialEasingFunction(compositor, CompositionEasingFunctionMode.Out, (float)glide.Exponent));
            move.Duration = TimeSpan.FromSeconds(glide.Seconds);
            _ringPlace.StartAnimation("P", move);
        }
    }
}
