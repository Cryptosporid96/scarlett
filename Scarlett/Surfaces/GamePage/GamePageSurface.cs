using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The game page's elements in ShellPage.xaml (<see cref="GamePageOverlay"/> and what's in it, arranged from its layout), and the media viewer's
    /// (<see cref="MediaViewer"/>). The loading screen's stages and prompts, inside <see cref="GpLaunch"/>, are <see cref="LaunchSurface"/>'s.
    /// </summary>
    internal sealed class GamePageParts
    {
        public required Grid GamePageOverlay, GpArtHost;
        public required Image GpArt, GpLogo;
        public required Border GpBack;
        public required TextBlock GpBackText, GpTitle, GpStatus;
        public required StackPanel GpChips, GpActions;
        public required Border GpPrimary, GpPrimaryGlyph;
        public required TextBlock GpPrimaryGlyphText, GpPrimaryText;
        public required Border GpStore;
        public required Image GpStoreIcon;
        public required TextBlock GpStoreText;
        public required Border GpMore;
        public required StackPanel GpDownload;
        public required TextBlock GpDlTitle, GpDlDetail;
        public required ProgressBar GpDlBar;
        public required Border GpDlPause;
        public required TextBlock GpDlPauseText;
        public required Border GpDlCancel;
        public required Grid GpLaunch;
        /// <summary>The Performance strip's place (GamePageSurface.Performance.cs builds what is in it).</summary>
        public required StackPanel GpPerformance;
        public required StackPanel GpAbout, GpMediaBlock;
        public required Border GpDescFrame;
        public required ScrollViewer GpDescScroll;
        public required TextBlock GpDesc, GpMediaLabel;
        public required StackPanel GpMedia, GpHints;
        public required Grid MediaViewer;
        public required Image MediaImage;
        public required Grid MediaVideoHost;
    }

    /// <summary>
    /// The game page: one page for every game, opened from Home, Library, Game Pass, the Store or Friends, over the tab on
    /// the surface stack. Same layout in every case (art, title, what you own, one main button, store picker, about, media);
    /// only the main button follows the selected copy: Play / Install / Install with Game Pass / Buy. A download shows
    /// inline. The view for <see cref="GamePageViewModel"/>; its screenshots and trailers open in <see cref="Viewer"/>, an
    /// overlay of its own above it. Pressing Play turns the page into the loading screen, <see cref="LaunchSurface"/>'s (it
    /// hands the screen over to the game). ≡ Options, the panels and the View all grid the page may have been opened from
    /// are the shell's. Both are reached through <see cref="IShellHost"/>. The Performance strip, the game's preset as
    /// tiles, is GamePageSurface.Performance.cs.
    /// </summary>
    internal sealed partial class GamePageSurface : ISurface
    {
        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);
        private static SolidColorBrush XboxGreen => Palette.SharedPaint(Palette.XboxGreen);
        private static SolidColorBrush PlayWhite => Palette.SharedPaint(Palette.ButtonPrimary);
        private static SolidColorBrush Ink => Palette.SharedPaint(Palette.Background);

        private readonly IShellHost _host;
        private readonly ContributionRegistry _registry;
        private readonly LibraryFeed _library;
        private readonly StoreFeed _store;
        private readonly GamePageViewModel _model;
        private readonly GamePageParts _ui;
        private string _pageKey = "";
        /// <summary>The store record and title the open page's art was looked up with (<see cref="ReloadArt"/>).</summary>
        private StoreGame? _artStore;
        private string _artTitle = "";
        /// <summary>Counts banner swaps (<see cref="SwapBannerAsync"/>): only the newest one's picture is shown.</summary>
        private int _bannerSwap;
        private (StoreGame? Product, Task Load) _detailsLoad = (null, Task.CompletedTask); // the newest details load
        /// <summary>The media's frames on the page, in <see cref="GamePageViewModel.Media"/>'s order.</summary>
        private readonly List<Border> _mediaFrames = new();
        /// <summary>What the frames show (trailer or not, and the thumbnail), in order: a new list the same as this keeps them.</summary>
        private readonly List<(bool Video, string Thumb, Image Picture)> _mediaShown = new();
        /// <summary>
        /// Store data for library games the Store doesn't list (<see cref="NewStoreGame"/>), by page key, with the Steam ID
        /// the entry gave it: kept between opens like the Store's own games, so opening the page again finds its details
        /// (from the cache file, then the network) already in and doesn't read the file, fetch them and rebuild the page
        /// a second time. Invalidation: the player changing how the game's details are found (<see cref="ReloadDetails"/>);
        /// the entry giving another Steam ID or title; the Store listing the game (its record wins, as before); the oldest
        /// past <see cref="KeptProducts"/>. A load that was cut short (rate limits) leaves it not Enriched, so the next open loads again.
        /// </summary>
        private readonly RecentCache<string, (StoreGame Product, string? EntrySteam)> _libraryProducts = new(KeptProducts);
        private const int KeptProducts = 32;
        // Pictures the page decoded, by file and decode size, so the art, logo, store icon and thumbnails of a page opened
        // again aren't decoded (and uploaded) again: the hero alone is 1920 wide. Heroes are kept apart and fewer, as
        // they are big. Invalidation: everything goes when ArtworkService replaces or deletes an art file (its
        // FilesChanged, as the same name then holds another picture); a picture that fails to decode goes at once.
        private readonly RecentCache<(string Path, int Width, int Height), BitmapImage> _heroes = new(2), _pictures = new(48);
        private int _picturesFrom = ArtworkService.FilesChanged;
        // What the chips, the hints and the store icon were last built from: a Refresh with the same leaves them be.
        private string? _chipsFrom, _hintsFrom;
        private GameSource? _storeIconFor;

        /// <param name="registry">Where the page's buttons after the main one are registered; the built-ins are added here.</param>
        /// <param name="layout">The plan the page was arranged from (Scarlett Default's <c>game-page.json</c>, or its last resort), whose regions the cursor moves between.</param>
        public GamePageSurface(IShellHost host, ContributionRegistry registry, LibraryFeed library, StoreFeed store, GamePageParts ui, LayoutPlan layout)
        {
            _host = host;
            _registry = registry;
            _library = library;
            _store = store;
            _ui = ui;
            host.Lifetime.On(() => GameMetadataService.LaunchBoxChanged += RetryBareDetails, () => GameMetadataService.LaunchBoxChanged -= RetryBareDetails, "LaunchBoxChanged");
            GamePageViewModel.AddBuiltInButtons(registry, ShellContributions.GamePageActions,
                new GamePageAction<Border>(ui.GpStore, OpenCopyPicker),
                new GamePageAction<Border>(ui.GpMore, () => _host.OpenOptions()),
                new GamePageAction<Border>(ui.GpDlPause, TogglePageDownload),
                new GamePageAction<Border>(ui.GpDlCancel, () => { if (CurrentJob is DownloadJob j) CancelPageDownload(j); }));
            _model = new GamePageViewModel(() => library.Entries, g => QuickResume.IsSuspended(g.Key),
                item => DownloadManager.Find(item) is { Active: true }, () => host.Launching, PagePrimary,
                GamePageViewModel.Buttons(registry, ShellContributions.GamePageActions), layout);
            Viewer = new MediaViewerSurface(host, _model, ui);
            BuildPerformanceStrip(layout);

            GamePageOverlay.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            GamePageOverlay.SizeChanged += (_, _) => { FitArt(); FitShortPage(); };
            GpLogo.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            GpBack.Tapped += GpBack_Tapped;
            GpPrimary.Tapped += GpPrimary_Tapped;
            GpStore.Tapped += GpStore_Tapped;
            GpMore.Tapped += GpMore_Tapped;
            GpDlPause.Tapped += GpDlPause_Tapped;
            GpDlCancel.Tapped += GpDlCancel_Tapped;
            // The page covers the shell's footer and shows its own prompts: they follow the pad last
            // touched like every other one (Services\PadFace.cs), so redraw them when the face flips.
            host.Lifetime.On(() => PadFace.Changed += OnPadFaceChanged, () => PadFace.Changed -= OnPadFaceChanged, "PadFace.Changed");
        }

        /// <summary>The pad's faces flipped: redraw the page's own prompts. The listener thread may have
        /// raised it; the page is drawn on the UI thread's.</summary>
        private void OnPadFaceChanged()
        {
            if (!_model.IsOpen) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_model.IsOpen) return;
                ApplyPrimaryFace();
                RebuildHints();
            });
        }

        // ShellPage.xaml's elements, by their names there.
        private Grid GamePageOverlay => _ui.GamePageOverlay;
        private Grid GpArtHost => _ui.GpArtHost;
        private Image GpArt => _ui.GpArt;
        private Image GpLogo => _ui.GpLogo;
        private Border GpBack => _ui.GpBack;
        private TextBlock GpBackText => _ui.GpBackText;
        private TextBlock GpTitle => _ui.GpTitle;
        private TextBlock GpStatus => _ui.GpStatus;
        private StackPanel GpChips => _ui.GpChips;
        private StackPanel GpActions => _ui.GpActions;
        private Border GpPrimary => _ui.GpPrimary;
        private Border GpPrimaryGlyph => _ui.GpPrimaryGlyph;
        private TextBlock GpPrimaryGlyphText => _ui.GpPrimaryGlyphText;
        private TextBlock GpPrimaryText => _ui.GpPrimaryText;
        private Border GpStore => _ui.GpStore;
        private Image GpStoreIcon => _ui.GpStoreIcon;
        private TextBlock GpStoreText => _ui.GpStoreText;
        private Border GpMore => _ui.GpMore;
        private StackPanel GpDownload => _ui.GpDownload;
        private TextBlock GpDlTitle => _ui.GpDlTitle;
        private TextBlock GpDlDetail => _ui.GpDlDetail;
        private ProgressBar GpDlBar => _ui.GpDlBar;
        private Border GpDlPause => _ui.GpDlPause;
        private TextBlock GpDlPauseText => _ui.GpDlPauseText;
        private Border GpDlCancel => _ui.GpDlCancel;
        private Grid GpLaunch => _ui.GpLaunch;
        private StackPanel GpAbout => _ui.GpAbout;
        private StackPanel GpMediaBlock => _ui.GpMediaBlock;
        private Border GpDescFrame => _ui.GpDescFrame;
        private ScrollViewer GpDescScroll => _ui.GpDescScroll;
        private TextBlock GpDesc => _ui.GpDesc;
        private TextBlock GpMediaLabel => _ui.GpMediaLabel;
        private StackPanel GpMedia => _ui.GpMedia;
        private StackPanel GpHints => _ui.GpHints;
        private DispatcherQueue DispatcherQueue => _ui.GamePageOverlay.DispatcherQueue;

        public string Id => "game-page";
        public FrameworkElement View => GamePageOverlay;
        public string? FocusId => _model.FocusId;

        /// <summary>The screenshot and trailer viewer, which opens over the page.</summary>
        public MediaViewerSurface Viewer { get; }

        public bool IsOpen => _model.IsOpen;

        /// <summary>The installed copy that Play would start (null when the page is closed).</summary>
        public Game? LaunchGame => _model.LaunchGame;

        /// <summary>The store copy picked, for ≡ Options (null when the page is closed).</summary>
        public StoreItem? VersionItem => _model.VersionItem;

        /// <summary>The Store's data for the game: offers, description, media (null when the page is closed).</summary>
        public StoreGame? Product => _model.Product;

        private GameCopy? CurrentCopy => _model.Current;
        private DownloadJob? CurrentJob => CurrentCopy?.Item is StoreItem i && DownloadManager.Find(i) is { Active: true } j ? j : null;

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton button)
        {
            GamePageInput(button);
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            bool downloading = CurrentJob != null && !_host.Launching;
            if (_host.Launching) hints.Add(("B", L10n.Get("Cancel")));
            else if (downloading) { hints.Add(("A", GpDlPauseText.Text)); hints.Add(("X", L10n.Get("Cancel"))); hints.Add(("B", L10n.Get("Back"))); }
            else if (_model.Zone == GamePageZone.Performance && _model.PerformanceTile is string tile)
            {
                hints.Add(("A", L10n.Get(tile == GamePerformanceStrip.Preset && _performance.MakesOne ? "GamePageMakeAPreset" : "Change")));
                if (PerformanceTileHasWay) hints.Add(("X", L10n.Get("GamePresetWay")));
                hints.Add(("≡", L10n.Get("Options")));
                hints.Add(("B", L10n.Get("Back")));
            }
            else
            {
                hints.Add(("A", GpPrimaryText.Text.Split(" ·")[0]));
                if (_model.Copies.Count > 1) hints.Add(("Y", L10n.Get("ChooseStore")));
                hints.Add(("≡", L10n.Get("Options")));
                hints.Add(("B", L10n.Get("Back")));
            }
        }

        public void RefreshFocus() => UpdatePageFocus();

        // ── Opening ─────────────────────────────────────────────────────

        /// <summary>A game's or app's page, with that copy picked.</summary>
        public void OpenGame(Game g) => OpenEntry(_library.EntryFor(g), g);

        /// <summary>A title's page, with its copies on every store.</summary>
        public void OpenEntry(LibraryEntry e, Game? preferred = null) => Open(e, null, preferred);

        /// <summary>A Store game's page, with every store's offer (and your copies, when the title is in your library).</summary>
        public void OpenStoreProduct(StoreGame g)
        {
            var entry = _library.EntryForTitle(g.Title);
            Open(entry, g, null);
        }

        private void Open(LibraryEntry? entry, StoreGame? store, Game? preferred)
        {
            // Laps (frame probe), page:open:<part>: the page opens in one go on the UI thread, and the walk opens it
            // without a press, so these are what tells its cost apart.
            long open = FrameProbe.Stamp(), t = open;
            // Its Play button says Play, Resume or Return to game: what ended outside Scarlett since is dropped first.
            HomeFeed.ConfirmOpen();
            t = Lap("page:open:confirm", t);
            var title = entry?.Name ?? store?.Title ?? "";
            var match = entry?.MatchName is { Length: > 0 } m ? m : store?.Title ?? title; // store data and art follow the store's title
            _pageKey = UnifiedStore.Key(match);
            StoreGame? product;
            bool kept = false;
            if (store != null) product = store;
            else if (_store.Games.TryGetValue(_pageKey, out var known)) product = known;
            else (product, kept) = LibraryProduct(entry, _pageKey);
            // Reads the details cache file. A kept record had it read when it was made, and its own details load may
            // still be filling it in on another thread: it is left to that.
            if (entry != null && product != null && !kept) GameMetadataService.ApplyCached(product, _pageKey);
            t = Lap("page:open:product", t);
            _model.Open(entry, product, preferred);
            t = Lap("page:open:model", t);
            _host.OpenOverlay(this);
            _host.RefreshPresentation();
            t = Lap("page:open:host", t);

            GpTitle.Text = title;
            GpTitle.Visibility = Visibility.Visible;
            GpLogo.Visibility = Visibility.Collapsed;
            GpLogo.Source = null;
            GpArt.Source = null;
            _bannerSwap++; // a swap still decoding for the page shown before is dropped
            FitArt();
            // A kept record whose details are all in has no load coming to replace "Loading details" with what the first
            // open ended on: it says that at once.
            GpDesc.Text = PageDescription(kept && product!.Enriched ? "NoDescriptionAvailable" : "LoadingDetails");
            GpDescScroll.ChangeView(null, 0, null, true);
            GpBackText.Text = _host.BackLabel;
            GpActions.Visibility = Visibility.Visible;
            ShowDetails(true);
            GpLaunch.Visibility = Visibility.Collapsed;
            t = Lap("page:open:fields", t);
            BuildMedia(opening: true);
            t = Lap("page:open:media", t);
            Refresh();
            t = Lap("page:open:refresh", t);

            GamePageOverlay.IsHitTestVisible = true;
            GamePageOverlay.Opacity = 1;
            UiSound.Play(ElementSoundKind.Show);
            t = Lap("page:open:show", t);

            _artStore = store;
            _artTitle = match;
            LoadPageArt(entry?.Primary, store, match);
            if (product != null && !product.Enriched) _ = LoadPageDetailsAsync(product, entry, _pageKey);
            Lap("page:open:start", t);
            FrameProbe.AddWorkSince("page:open", open);
        }

        /// <summary>Times one part of the work since <paramref name="since"/> (frame probe) and starts the next.</summary>
        private static long Lap(string name, long since)
        {
            FrameProbe.AddWorkSince(name, since);
            return FrameProbe.Stamp();
        }

        /// <summary>The Store's data for a library game the Store doesn't list: the one kept from an earlier open (see
        /// <see cref="_libraryProducts"/>; Kept true) while the entry still gives the same title and Steam ID, otherwise a new one.</summary>
        private (StoreGame? Product, bool Kept) LibraryProduct(LibraryEntry? entry, string pageKey)
        {
            if (NewStoreGame(entry) is not StoreGame fresh) return (null, false);
            if (_libraryProducts.TryGet(pageKey, out var kept) && kept.Product.Title == fresh.Title && kept.EntrySteam == fresh.SteamAppId)
                return (kept.Product, true);
            _libraryProducts.Put(pageKey, (fresh, fresh.SteamAppId));
            return (fresh, false);
        }

        /// <summary>The About text: the player's own description always wins over the store's.</summary>
        private string PageDescription(string fallbackKey) =>
            GameMetadataService.Choices.Description(_model.Entry?.Games.Select(g => g.Key) ?? Enumerable.Empty<string>())
            ?? _model.Product?.Description ?? L10n.Get(fallbackKey);

        /// <summary>
        /// Where the details come from (the player's pick, a Steam match, the Xbox / GOG record), then every store's
        /// offer and Steam's record; a library game's result is kept on disk for next time.
        /// </summary>
        private async Task LoadPageDetailsAsync(StoreGame p, LibraryEntry? entry, string pageKey, bool reset = false)
        {
            // One load at a time per product: a reload (the player changed a pick) waits for the one still running, then
            // clears what it loaded, so two loads never fill the same lists at once.
            var earlier = _detailsLoad.Product == p ? _detailsLoad.Load : Task.CompletedTask;
            var load = Task.Run(async () =>
            {
                await earlier;
                if (reset) GameMetadataService.Reset(p);
                await GameMetadataService.ResolveAsync(p, entry);
                await UnifiedStore.EnrichAsync(p);
                if (entry != null) GameMetadataService.Remember(p, pageKey);
            });
            // Never faulted, so the next load can await it safely.
            _detailsLoad = (p, load.ContinueWith(t =>
            {
                if (t.Exception != null) DebugLogger.Log($"[Metadata] page details failed: {t.Exception.GetBaseException().Message}");
            }, TaskScheduler.Default));
            await _detailsLoad.Load;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_model.IsOpen || _model.Product != p) return;
                long t = FrameProbe.Stamp();
                // What the cache already showed is usually what the load found: only what differs is redone.
                var description = PageDescription("NoDescriptionAvailable");
                if (GpDesc.Text != description) GpDesc.Text = description;
                BuildMedia();
                _model.Rebuild(_model.LaunchGame);
                Refresh();
                // The Store's tiles show its own games' prices: a library game's record (NewStoreGame) isn't on any of
                // them, so there is nothing of it to update there.
                if (_store.Games.Values.Any(listed => ReferenceEquals(listed, p))) _store.RefreshPrices();
                FrameProbe.AddWorkSince("page:details", t);
            });
        }

        /// <summary>
        /// LaunchBox was turned on or its database updated: a game whose page found no details this session looks again the
        /// next time it opens (an open page at once). A page with details, or the player's own "No match", stays as it is.
        /// </summary>
        private void RetryBareDetails()
        {
            foreach (var p in _store.Games.Values)
                if (!p.OwnDetails && string.IsNullOrWhiteSpace(p.Description) && p.Screenshots.Count == 0) p.Enriched = false;
            if (_model.IsOpen && _model.Product is { Enriched: false } open && _model.Entry is LibraryEntry entry)
                _ = LoadPageDetailsAsync(open, entry, _pageKey);
        }

        /// <summary>
        /// The player changed how a game's details are found (≡ Options → Game details): forget what was loaded (and
        /// cached) and load them again, at once when its page is open, otherwise the next time it opens.
        /// </summary>
        public void ReloadDetails(Game g)
        {
            if (_model.IsOpen && _model.Entry is LibraryEntry entry && entry.Games.Contains(g) && _model.Product is StoreGame p)
            {
                GameMetadataService.Cache.Remove(_pageKey);
                GpDesc.Text = GameMetadataService.Choices.Description(entry.Games.Select(x => x.Key)) ?? L10n.Get("LoadingDetails");
                BuildMedia(empty: true);
                Refresh();
                _ = LoadPageDetailsAsync(p, entry, _pageKey, reset: true);
                return;
            }
            var e = _library.EntryFor(g);
            var key = UnifiedStore.Key(e.MatchName is { Length: > 0 } m ? m : e.Name);
            GameMetadataService.Cache.Remove(key);
            if (_store.Games.TryGetValue(key, out var known)) GameMetadataService.Reset(known);
            // A kept library record is made again at the next open, from scratch, as it was before records were kept.
            _libraryProducts.Remove(key);
        }

        /// <summary>The player wrote (or cleared) their own description for a game: an open page of it shows it at once.</summary>
        public void OwnDescriptionChanged(Game g)
        {
            if (_model.IsOpen && _model.Entry != null && _model.Entry.Games.Contains(g))
                GpDesc.Text = PageDescription(_model.Product?.Enriched == true ? "NoDescriptionAvailable" : "LoadingDetails");
        }

        /// <summary>Store data for a library game (description, media) when the Store hasn't loaded it yet.</summary>
        private static StoreGame? NewStoreGame(LibraryEntry? e)
        {
            if (e == null) return null;
            var steam = e.Games.FirstOrDefault(g => g.Source == GameSource.Steam)?.SourceId
                        ?? e.Owned.FirstOrDefault(o => o.Source == GameSource.Steam)?.Id;
            var title = e.MatchName is { Length: > 0 } m ? m : e.Name;
            return new StoreGame { Key = UnifiedStore.Key(title), Title = title, SteamAppId = steam };
        }

        /// <summary>
        /// The banner sits across the top of the page as it does on Home, at the same size, instead of being stretched
        /// over the whole page (which showed only its middle, zoomed in). The loading screen is this page too.
        /// </summary>
        private void FitArt()
        {
            double width = GamePageOverlay.ActualWidth, height = GamePageOverlay.ActualHeight;
            if (width > 0 && height > 0) GpArtHost.Height = BannerFit.Height(width, height);
        }

        /// <summary>
        /// Artwork was picked, reset or refreshed from ≡ Options (Change artwork): an open page shows its banner and logo
        /// again, which it otherwise only looks up as it opens, so the old ones stayed until it was opened again.
        /// </summary>
        public void ReloadArt()
        {
            if (_model.IsOpen) LoadPageArt(_model.Entry?.Primary, _artStore, _artTitle, reload: true);
        }

        private void LoadPageArt(Game? game, StoreGame? store, string title, bool reload = false)
        {
            _ = Task.Run(async () =>
            {
                string? hero = null, logo = null;
                if (game != null)
                {
                    hero = await ArtworkService.GetAsync(game, ArtKind.Hero) ?? await ArtworkService.GetAsync(game, ArtKind.Landscape);
                    logo = await ArtworkService.GetAsync(game, ArtKind.Logo);
                }
                var url = store?.HeroUrl ?? store?.WideUrl ?? store?.CoverUrl ?? _model.Entry?.Owned.FirstOrDefault()?.HeroUrl;
                hero ??= await ArtworkService.StoreArtAsync(url, title, ArtKind.Hero, $"store_u_{UnifiedStore.Key(title)}_hero");
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_model.IsOpen || _pageKey != UnifiedStore.Key(title)) return;
                    long t = FrameProbe.Stamp();
                    if (reload) _ = SwapBannerAsync(hero, title);
                    else if (hero != null) GpArt.Source = Picture(hero, 1920, 0, _heroes);
                    if (logo != null)
                    {
                        GpLogo.Source = Picture(logo, 0, 260);
                        GpLogo.Visibility = Visibility.Visible;
                        GpTitle.Visibility = Visibility.Collapsed;
                    }
                    else if (reload)
                    {
                        // The logo was reset and the game has none now: its name shows again.
                        GpLogo.Visibility = Visibility.Collapsed;
                        GpLogo.Source = null;
                        GpTitle.Visibility = Visibility.Visible;
                    }
                    FrameProbe.AddWorkSince("page:art", t);
                });
            });
        }

        /// <summary>
        /// The banner of a page already showing one, after its artwork changed: the new one is decoded first and swapped
        /// in, so the old one stays until then instead of the banner going blank. With none now (refreshed while offline,
        /// reset with no art to fall back on) or one that can't be read, the old one goes: its file may be gone.
        /// </summary>
        private async Task SwapBannerAsync(string? path, string title)
        {
            // Change artwork and then Reset to default straight away: the first decode can end last. Only the newest counts.
            int swap = ++_bannerSwap;
            BitmapImage? image = null;
            if (path != null)
            {
                try
                {
                    var decoded = new BitmapImage { DecodePixelWidth = 1920 };
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                    using var stream = await file.OpenReadAsync();
                    await decoded.SetSourceAsync(stream);
                    image = decoded;
                }
                catch (Exception ex) { DebugLogger.Log($"[GamePage] banner {path}: {ex.Message}"); }
            }
            if (swap != _bannerSwap || !_model.IsOpen || _pageKey != UnifiedStore.Key(title)) return;
            GpArt.Source = image;
        }

        /// <summary>A title was renamed: an open page of it takes the new name.</summary>
        public void Renamed(List<Game> copies)
        {
            if (_model.IsOpen && _model.Entry != null && _model.Entry.Games.Intersect(copies).Any())
            {
                _model.Renamed(_library.EntryFor(copies[0]));
                GpTitle.Text = _model.Entry.Name;
            }
        }

        // ── Rendering the current state ─────────────────────────────────

        /// <summary>
        /// Main button, store picker, chips, status, download panel and hints for the selected copy. Called again when
        /// downloads, the library, Quick Resume or play stats change while the page is open.
        /// </summary>
        public void Refresh()
        {
            if (!_model.IsOpen) return;
            if (!_host.Launching) _model.RefreshEntry(); // an install finished, or the library changed
            var c = CurrentCopy;
            var copies = _model.Copies;
            var job = CurrentJob;
            bool downloading = job != null && !_host.Launching;

            // Laps (frame probe), page:refresh:<part>.
            long t = FrameProbe.Stamp();
            // Chips: what you have, and where. Worked out as text first: the same chips as shown (a refresh from a
            // download tick, the details coming in, the same game opened again) leave the ones there be.
            var chips = new List<(string Text, Windows.UI.Color Dot)>();
            foreach (var copy in copies.Where(x => x.State != CopyState.NotOwned))
                chips.Add(((copy.Game is { Source: GameSource.Emulated } emulated ? EmuPlatforms.Get(emulated.Platform).Name : StoreName(copy.Source)) + " · " + copy.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibrary"),
                    _ => L10n.Get("GamePass"),
                }, StoreColor(copy.Source)));
            var cheapest = copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            if (cheapest?.Offer is StoreOffer co && co.RegularText != null && co.RegularText != co.PriceText)
                chips.Insert(0, (L10n.Format("OnSaleOn0", StoreName(co.Source)), Palette.Callout));
            t = Lap("page:refresh:copies", t);
            // Reads Steam's stats files when its last look is old (PlayStats keeps it a while).
            if (c?.Game is Game ag && !ag.IsApp && !SettingsStore.Data.HidePlayStats && PlayStats.AchievementSummary(ag) is { } earned)
                chips.Add((L10n.Get("Achievements") + " · " + L10n.Format("AchievementsCount", earned.Unlocked, earned.Total), Palette.Callout));
            t = Lap("page:refresh:achievements", t);
            // The Performance strip shows the power below, so the chip is only for a layout without it.
            if (c?.Game is Game pg && PowerService.Supported && !pg.IsApp && !_placesPerformance)
                chips.Add((PowerService.ScarlettControl
                        ? L10n.Get("Performance") + " · " + PowerService.Describe(PowerService.EffectiveWatts(pg, PowerService.Source)) + " " + PowerService.SourceName(PowerService.Source)
                        : L10n.Get("Performance") + " · " + PowerService.OemSoftware,
                    Palette.Callout));
            // The chips' own colours are part of what they were built from, so a change of theme still rebuilds them.
            var chipsFrom = string.Join("\n", chips.Select(chip => chip.Text + "\t" + chip.Dot))
                + "\n" + Palette.ShadeAt(Theming.Opacity.Pill) + Palette.TextStrong;
            if (chipsFrom != _chipsFrom)
            {
                GpChips.Children.Clear();
                foreach (var (text, dot) in chips) GpChips.Children.Add(Chip(text, dot));
                _chipsFrom = chipsFrom;
            }
            t = Lap("page:refresh:chips", t);

            // Status line
            GpStatus.Text = downloading ? L10n.Format("InstallingFrom0YouCanLeaveThisPage", StoreName(c!.Source))
                : c?.State switch
                {
                    CopyState.Installed when QuickResume.IsSuspended(c.Game!.Key) => L10n.Get("SuspendedWithQuickResumePicksUpWhereYouLeft"),
                    CopyState.Installed => (c.Game!.LastPlayed > 0 ? L10n.Get("LastPlayed2") + RelativeTime.Ago(c.Game.LastPlayed) : L10n.Get("InstalledNotPlayedYet"))
                                           + (!SettingsStore.Data.HidePlayStats && PlayStats.Describe(c.Game) is string played ? L10n.Format("0Played", played) : ""),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithYourGamePassMembership"),
                    CopyState.NotOwned => cheapest?.Offer is StoreOffer lo && lo.PriceText != null
                        ? L10n.Format("LowestPrice0On1", lo.PriceText, StoreName(lo.Source)) + (lo.RegularText != null && lo.RegularText != lo.PriceText ? L10n.Format("Was0", lo.RegularText) : "")
                        : L10n.Format("AvailableOn0", string.Join(", ", copies.Select(x => StoreName(x.Source)).Distinct())),
                    _ => L10n.Get("NotAvailableOnYourStores"),
                };

            t = Lap("page:refresh:status", t);

            // Main button
            GpActions.Visibility = downloading || _host.Launching ? Visibility.Collapsed : Visibility.Visible;
            GpDownload.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            bool play = c?.State == CopyState.Installed;
            GpPrimary.Background = play ? PlayWhite : XboxGreen;
            GpPrimaryText.Foreground = play ? Ink : new SolidColorBrush(Palette.Text);
            GpPrimaryGlyphText.Foreground = play ? Ink : new SolidColorBrush(Palette.Text);
            GpPrimaryGlyph.BorderBrush = play ? Ink : new SolidColorBrush(Palette.Text);
            ApplyPrimaryFace();
            GpPrimaryText.Text = _model.MainButton switch
            {
                GamePageButton.Resume => "Resume",
                GamePageButton.Open => L10n.Get("Open"),
                GamePageButton.Play => L10n.Get("Play"),
                GamePageButton.Install => L10n.Get("Install"),
                GamePageButton.InstallWithGamePass => L10n.Get("InstallWithGamePass"),
                GamePageButton.GetForFree => L10n.Get("GetForFree"),
                GamePageButton.Buy => L10n.Get("Buy") + (c?.Offer?.PriceText is string price ? " · " + price : ""),
                _ => L10n.Get("NotAvailable"),
            };

            t = Lap("page:refresh:button", t);

            // Store picker (which copy)
            GpStore.Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
            if (c != null)
            {
                GpStoreText.Text = StoreName(c.Source) + (c == cheapest && copies.Count(x => x.State == CopyState.NotOwned) > 1 ? L10n.Get("Lowest") : "")
                                   + (copies.Count > 1 ? L10n.Format("0Options", copies.Count) : "");
                // The icon it shows is the store's: the same store keeps it (it was looked up and set for that store),
                // rather than blanking it and looking it up again on every refresh.
                if (_storeIconFor != c.Source || GpStoreIcon.Source == null)
                {
                    GpStoreIcon.Source = null;
                    _storeIconFor = null;
                    if (LibraryFeed.StoreIconUrls.TryGetValue(c.Source, out var url))
                        _ = ArtworkService.GetUrlAsync(url, $"storeicon_{c.Source}").ContinueWith(task => DispatcherQueue.TryEnqueue(() =>
                        {
                            if (task.Result != null && CurrentCopy == c)
                            {
                                GpStoreIcon.Source = Picture(task.Result, 32, 0);
                                _storeIconFor = c.Source;
                            }
                        }), TaskScheduler.Default);
                }
            }
            t = Lap("page:refresh:store", t);

            // Download panel
            if (downloading)
            {
                // Waiting for a game to close isn't downloading: say so, and keep the bar still and empty.
                GpDlTitle.Text = job!.State == DownloadState.WaitingForGame ? L10n.Get("WaitingToStart")
                    : L10n.Get(job.State == DownloadState.Paused ? "PausedStatus" : job.State == DownloadState.Installing ? "InstallingStatus" : "DownloadingStatus") + $"{job.Progress:P0}";
                GpDlDetail.Text = job.State == DownloadState.Downloading
                    ? (job.BytesPerSecond > 0 ? DownloadJob.Size(job.BytesPerSecond) + "/s" : "") + (job.Remaining is TimeSpan left ? " · " + DownloadJob.Eta(left) : "")
                    : job.Status;
                GpDlBar.Value = job.Progress;
                GpDlBar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                GpDlPauseText.Text = job.State == DownloadState.Paused ? L10n.Get("Resume") : L10n.Get("Pause");
                GpDlPause.Opacity = job.CanPause || job.State == DownloadState.Paused ? 1 : 0.4;
            }

            RefreshPerformance();
            t = Lap("page:refresh:performance", t);

            // Hints: the page covers the frame's footer, so it shows its own.
            RebuildHints();
            t = Lap("page:refresh:hints", t);
            UpdatePageFocus();
            Lap("page:refresh:focus", t);
        }

        /// <summary>The main button's keycap follows the pad like every other prompt: the pad's cross in the
        /// button's own ink — dark on the white Play button, light on green — the letter when not.</summary>
        private void ApplyPrimaryFace()
        {
            bool play = CurrentCopy?.State == CopyState.Installed;
            GpPrimaryGlyph.Child = PadFace.PlayStation ? PlayStationGlyphs.Face("A", 16, dark: play)! : GpPrimaryGlyphText;
        }

        /// <summary>
        /// The hint bar's hints already made, by glyph and label, for the pad faces and colours in <see cref="_hintPartsInk"/>:
        /// a move along the Performance strip brings X's hint (a power tile) and takes it away again (the other tiles),
        /// and between the buttons and the strip A's hint changes, so the bar is put back together from hints made
        /// before rather than made anew each time.
        /// </summary>
        private readonly Dictionary<(string Glyph, string Label), StackPanel> _hintParts = new();
        private string? _hintPartsInk;

        /// <summary>The page's own hint bar, drawn for the pad whose faces are showing; rebuilt as the hints
        /// change and whenever the pad's faces flip.</summary>
        private void RebuildHints()
        {
            var hints = new List<(string Glyph, string Label)>();
            AddHints(hints);
            // The same hints for the same pad faces and colours are already there.
            string ink = PadFace.PlayStation.ToString() + Palette.TextSecondary + Palette.LightAt(Theming.Opacity.Glyph);
            var from = string.Join("\n", hints.Select(hint => hint.Glyph + "\t" + hint.Label)) + "\n" + ink;
            if (from == _hintsFrom) return;
            _hintsFrom = from;
            // Hints made for other faces or colours are made again; a bar that saw many labels (a download's Pause and
            // Resume, a store's Play and Install) starts over rather than keeping them all.
            if (ink != _hintPartsInk || _hintParts.Count > 24)
            {
                _hintParts.Clear();
                _hintPartsInk = ink;
            }
            GpHints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                // A hint is in the bar once; one already placed in this pass (the same twice) is made apart.
                if (!_hintParts.TryGetValue((g, l), out var sp) || sp.Parent != null)
                {
                    sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                    sp.Children.Add(PadPanel.Glyph(g));
                    sp.Children.Add(new TextBlock { Text = l, FontSize = TypeRamp.Label, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center });
                    _hintParts.TryAdd((g, l), sp);
                }
                GpHints.Children.Add(sp);
            }
        }

        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        private static Windows.UI.Color StoreColor(GameSource s) => s switch
        {
            GameSource.Steam => Palette.Store.Steam,
            GameSource.Xbox => Palette.Store.Xbox,
            GameSource.Epic => Palette.Store.Epic,
            GameSource.Gog => Palette.Store.Gog,
            _ => Palette.TextTertiary,
        };

        private static Border Chip(string text, Windows.UI.Color dot) => new()
        {
            Height = 26, Padding = new Thickness(10, 0, 10, 0), CornerRadius = Shape.PillCorner(26),
            Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Pill)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(dot), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Foreground = new SolidColorBrush(Palette.TextStrong) },
                },
            },
        };

        // ── Media ───────────────────────────────────────────────────────

        /// <param name="empty">Show no media: the product's are about to be loaded again.</param>
        /// <param name="opening">The page is opening: kept frames go back to the start of their row, as new ones would be.</param>
        private void BuildMedia(bool empty = false, bool opening = false)
        {
            _model.BuildMedia(empty);
            var media = _model.Media;
            GpMediaLabel.Visibility = media.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            // The same thumbnails in the same order as the frames show (the details load found what the cache had, or
            // the page opened again on the game it showed): the frames stay, with their pictures, rather than being made
            // and their pictures looked up, decoded and drawn again. A thumbnail that never came is asked for again.
            if (media.Count == _mediaShown.Count && media.Select(m => (m.Video, m.Thumb)).SequenceEqual(_mediaShown.Select(m => (m.Video, m.Thumb))))
            {
                foreach (var (_, thumb, picture) in _mediaShown)
                    if (picture.Source == null && thumb.Length > 0) _ = LoadThumbAsync(picture, thumb);
                if (opening && GpMedia.Parent is ScrollViewer row) row.ChangeView(0, null, null, disableAnimation: true);
                return;
            }
            GpMedia.Children.Clear();
            _mediaFrames.Clear();
            _mediaShown.Clear();
            foreach (var item in media) AddMedia(item.Video, item.Thumb);
        }

        // A thumbnail's slot, in view pixels.
        private const double ThumbWidth = 176, ThumbHeight = 99;

        private void AddMedia(bool video, string thumb)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            var inner = new Grid { Width = ThumbWidth * _thumbScale, Height = ThumbHeight * _thumbScale, CornerRadius = Shape.CornerSmall, Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { img } };
            if (video) inner.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.TitleLarge });
            var frame = new Border { Child = inner, BorderThickness = Shape.FocusRingThicknessLarge, CornerRadius = Shape.CornerLarge, BorderBrush = NoRing };
            int index = _mediaFrames.Count;
            frame.Tapped += (_, _) => { _model.Run(GamePageViewModel.SelectMedia, index); Viewer.Open(); };
            _mediaFrames.Add(frame);
            _mediaShown.Add((video, thumb, img));
            GpMedia.Children.Add(frame);
            if (thumb.Length > 0) _ = LoadThumbAsync(img, thumb);
        }

        /// <summary>
        /// A thumbnail's picture: fetched (or found on disk) and its pixel size read off the UI thread, then decoded at the
        /// size it is drawn at (it fills its slot, so <see cref="ArtDecode.Fill"/>; at twice the slot's width, as before,
        /// when the size can't be read) or taken from the pictures the page kept.
        /// </summary>
        private async Task LoadThumbAsync(Image img, string thumb)
        {
            try
            {
                var path = await ArtworkService.GetUrlAsync(thumb, "media_" + thumb.GetHashCode().ToString("X8")).ConfigureAwait(false);
                if (path == null) return;
                if (!ArtPixelSizes.TryGet(path, out _)) await ArtPixelSizes.LoadAsync(path).ConfigureAwait(false);
                DispatcherQueue.TryEnqueue(() =>
                {
                    long t = FrameProbe.Stamp();
                    // The slot is the frame's picture area, as drawn; before it is laid out, twice its width as before.
                    var slot = img.Parent is FrameworkElement area ? CardArtwork.Slot(area) : null;
                    var exact = slot is (double slotWidth, double slotHeight, double scale) && ArtPixelSizes.TryGet(path, out var size)
                        && size is (int width, int height) ? ArtDecode.Fill(slotWidth, slotHeight, scale, width, height) : null;
                    var (w, h) = exact ?? ((int)(ThumbWidth * 2), 0);
                    img.Source = Picture(path, w, h);
                    FrameProbe.AddWorkSince("page:thumb", t);
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePage] thumbnail failed: {ex.Message}"); }
        }

        /// <summary>
        /// A picture decoded at <paramref name="width"/> (or, when 0, <paramref name="height"/>) screen pixels: the one the
        /// page decoded before from the same file at the same size, else a new one, which is kept (see <see cref="_pictures"/>).
        /// </summary>
        private BitmapImage Picture(string path, int width, int height, RecentCache<(string Path, int Width, int Height), BitmapImage>? cache = null)
        {
            int changed = ArtworkService.FilesChanged;
            if (changed != _picturesFrom)
            {
                _heroes.Clear();
                _pictures.Clear();
                _picturesFrom = changed;
            }
            var kept = cache ?? _pictures;
            var key = (path, width, height);
            if (kept.TryGet(key, out var shown)) return shown;
            var image = new BitmapImage();
            if (width > 0) image.DecodePixelWidth = width;
            else image.DecodePixelHeight = height;
            image.UriSource = new Uri(path);
            kept.Put(key, image);
            // One that can't be decoded isn't kept: the next open tries the file again, as it always did.
            image.ImageFailed += (_, _) =>
            {
                if (kept.TryGet(key, out var current) && ReferenceEquals(current, image)) kept.Remove(key);
            };
            return image;
        }

        // ── Focus and input ─────────────────────────────────────────────

        /// <summary>A button's element on the page: the main button's, or the one registered with that ID.</summary>
        private Border? ButtonFor(string action) => action == GamePageViewModel.Primary
            ? GpPrimary : _registry.Find(ShellContributions.GamePageActions, action)?.Value.Element;

        private void UpdatePageFocus()
        {
            _model.KeepColumnInRange();
            var focused = _model.Zone == GamePageZone.Actions && !_host.Launching && _model.Column < _model.Actions.Count
                ? ButtonFor(_model.Actions[_model.Column]) : null;
            GpPrimary.BorderBrush = GpPrimary == focused ? RingBrush : NoRing;
            foreach (var button in _registry.All(ShellContributions.GamePageActions))
                button.Value.Element.BorderBrush = button.Value.Element == focused ? RingBrush : NoRing;
            GpDescFrame.BorderBrush = _model.Zone == GamePageZone.About ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
            for (int i = 0; i < _mediaFrames.Count; i++)
                _mediaFrames[i].BorderBrush = _model.Zone == GamePageZone.Media && i == _model.MediaIndex ? RingBrush : NoRing;
            if (_model.Zone == GamePageZone.Media && _model.MediaIndex < _mediaFrames.Count)
                _mediaFrames[_model.MediaIndex].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, HorizontalAlignmentRatio = 0.3 });
            UpdatePerformanceFocus();
        }

        private void GamePageInput(PadButton b)
        {
            if (_host.Launching) { _host.LoadingScreenInput(b); return; }
            switch (_model.Zone, b)
            {
                case (_, PadButton.B): Close(returnToCatalog: true); return;
                case (_, PadButton.Menu): _host.OpenOptions(); return;
                case (_, PadButton.Y) when _model.Copies.Count > 1: OpenCopyPicker(); return;
                case (_, PadButton.X) when CurrentJob is DownloadJob xj: CancelPageDownload(xj); return;
                case (GamePageZone.Actions, PadButton.A): _model.Run(GamePageViewModel.Activate); return;
                case (GamePageZone.Performance, PadButton.A): _model.Run(GamePageViewModel.Activate); return;
                case (GamePageZone.Performance, PadButton.X): PerformanceWay(); return;
                case (GamePageZone.Media, PadButton.A): Viewer.Open(); return;
                case (GamePageZone.About, PadButton.Up) when GpDescScroll.VerticalOffset > 1:
                    GpDescScroll.ChangeView(null, Math.Max(0, GpDescScroll.VerticalOffset - 110), null); return;
                case (GamePageZone.About, PadButton.Down): GpDescScroll.ChangeView(null, GpDescScroll.VerticalOffset + 110, null); return;
                case (_, PadButton.Left) when _model.Run(GamePageViewModel.Previous): break;
                case (_, PadButton.Right) when _model.Run(GamePageViewModel.Next): break;
                case (_, PadButton.Up) when _model.Run(GamePageViewModel.Up): break;
                case (_, PadButton.Down) when _model.Run(GamePageViewModel.Down): break;
                default: return;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdatePageFocus();
            RebuildHints(); // the strip's hints differ from the buttons', and between its tiles
        }

        private void GpBack_Tapped(object sender, TappedRoutedEventArgs e) { if (_host.Launching) _host.LoadingScreenInput(PadButton.B); else Close(returnToCatalog: true); }
        private void GpPrimary_Tapped(object sender, TappedRoutedEventArgs e) => PagePrimary();
        private void GpStore_Tapped(object sender, TappedRoutedEventArgs e) => OpenCopyPicker();
        private void GpMore_Tapped(object sender, TappedRoutedEventArgs e) => _host.OpenOptions();
        private void GpDlPause_Tapped(object sender, TappedRoutedEventArgs e) => TogglePageDownload();
        private void GpDlCancel_Tapped(object sender, TappedRoutedEventArgs e) { if (CurrentJob is DownloadJob j) CancelPageDownload(j); }

        /// <summary>A: Play (installed) · Install (owned / Game Pass, downloads right here) · Buy (store checkout).</summary>
        private async void PagePrimary()
        {
            // async void: an error escaping here would end the app. Log it and stay up.
            try { await PagePrimaryAsync(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] game page action: {ex}"); }
        }

        private async Task PagePrimaryAsync()
        {
            var c = CurrentCopy;
            if (c == null) return;
            switch (c.State)
            {
                case CopyState.Installed when c.Game != null && QuickResume.IsSuspended(c.Game.Key):
                    await _host.ResumeSuspendedAsync(c.Game);
                    break;
                case CopyState.Installed:
                    _host.Launch();
                    break;
                case CopyState.Owned or CopyState.GamePass when c.Item != null:
                    await _host.GetStoreItemAsync(c.Item);
                    Refresh();
                    break;
                case CopyState.NotOwned when c.Offer?.CheckoutUri != null:
                    if (ThemePreview.Holds(PreviewGate.Buy)) break;
                    if (DeviceProfile.IsLivingRoom) { _host.OpenPhoneCheckout(c.Offer.CheckoutUri); break; }
                    // Buying is the one hand-off to a store: its checkout. Come back and the game shows as owned.
                    _host.ShowToast(L10n.Format("OpeningCheckoutOn0", StoreName(c.Source)));
                    _host.OpenUri(c.Offer.CheckoutUri);
                    break;
            }
        }

        private void TogglePageDownload()
        {
            if (CurrentJob is not DownloadJob j || ThemePreview.Holds(PreviewGate.Install)) return;
            if (j.State == DownloadState.Paused) DownloadManager.Resume(j);
            else if (j.CanPause) DownloadManager.Pause(j);
            else _host.ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
            Refresh();
        }

        private void CancelPageDownload(DownloadJob j) =>
            _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", j.Title), L10n.Get("CancelDownload"), () => { DownloadManager.Cancel(j); Refresh(); });

        /// <summary>The store picker: every copy (play / install from a store, or buy), cheapest first for buying.</summary>
        private void OpenCopyPicker()
        {
            var copies = _model.Copies;
            if (copies.Count == 0) return;
            bool buying = copies.All(c => c.State == CopyState.NotOwned || c.State == CopyState.GamePass);
            var cheapest = copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            var rows = copies.Select((c, i) => new PadRow
            {
                Label = StoreName(c.Source),
                Detail = c.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithGamePass"),
                    _ => c == cheapest ? L10n.Get("LowestPrice") : null,
                },
                Value = () => (i == _model.CopyIndex ? "✓  " : "") + (c.State == CopyState.NotOwned ? c.Offer?.PriceText ?? "" : ""),
                Glyph = "",
                Invoke = () => { _model.Run(GamePageViewModel.SelectCopy, i); _host.ClosePanel(); Refresh(); },
            }).ToList();
            var p = new PadPanel(PanelSide.Right, L10n.Get(buying ? "BuyFrom" : "PlayOrInstallFrom"), GpTitle.Text, 440);
            p.List.SetRows(rows, _model.CopyIndex);
            _host.OpenPanel(p);
        }

        // ── Loading screen ──────────────────────────────────────────────

        /// <summary>Play: the page's own parts step aside for the loading screen, which <see cref="LaunchSurface"/> fills in.</summary>
        public void ShowLoadingScreen()
        {
            GpActions.Visibility = Visibility.Collapsed;
            GpDownload.Visibility = Visibility.Collapsed;
            ShowDetails(false);
            HidePerformance();
            GpLaunch.Visibility = Visibility.Visible;
            GpStatus.Text = "";
        }

        /// <summary>The loading screen gave up or was cancelled: back to the page.</summary>
        public void ShowPageAgain()
        {
            GpLaunch.Visibility = Visibility.Collapsed;
            ShowDetails(true);
            Refresh();
        }

        /// <summary>The description and the media show on the page, and step aside for the loading screen.</summary>
        private void ShowDetails(bool show)
        {
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            GpAbout.Visibility = visibility;
            GpMediaBlock.Visibility = visibility;
        }

        // ── Closing ─────────────────────────────────────────────────────

        /// <summary>
        /// Closes the page; the screen below gets the cursor back. <paramref name="returnToCatalog"/>: with B, so the View all
        /// grid it was opened from comes back.
        /// </summary>
        public void Close(bool returnToCatalog = false)
        {
            if (!_model.IsOpen) return;
            long close = FrameProbe.Stamp(), t = close;
            _model.Close();
            _host.CloseOverlay(this);
            _host.RefreshPresentation();
            t = Lap("page:close:host", t);
            GamePageOverlay.Opacity = 0;
            GamePageOverlay.IsHitTestVisible = false;
            _host.PageClosed(returnToCatalog);
            Lap("page:close:back", t);
            UiSound.Play(ElementSoundKind.Hide);
            FrameProbe.AddWorkSince("page:close", close);
        }
    }
}
