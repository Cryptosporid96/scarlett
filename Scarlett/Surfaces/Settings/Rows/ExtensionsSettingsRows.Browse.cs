using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    // Browse themes (docs/theme-packages.md, "Browse themes"): Scarlett's online catalogue as a grid of picture tiles over
    // the Themes rows, a catalogue theme's page, and installing or updating a theme from it. The decisions are
    // CataloguePage's; the catalogue itself (index, downloads, pictures) is ActiveCatalogue.Service. The grid page and the
    // tiles know nothing of themes: they take tiles (CatalogueTile) and an "open this entry" callback, and themes are
    // their only caller.
    internal sealed partial class ExtensionsSettingsRows
    {
        private const string GlyphBrowse = "", GlyphUpdate = "", GlyphSample = "";

        /// <summary>
        /// One tile of a catalogue grid, as shown: its entry's ID (the tile's tag), name, second line, mark, whether it is
        /// dimmed, and its picture. Two lists of equal tiles look the same, so a grid isn't filled again for nothing.
        /// </summary>
        private sealed record CatalogueTile(string Id, string Name, string Byline, string Mark, bool Dimmed, CataloguePicture? Picture, bool Thumb);

        /// <summary>
        /// Whether a page is still in Settings' pages, and a token cancelled when it leaves them: what a download or a
        /// picture fetch started for it goes by, so B stops the work and nothing happens on a page that is gone. Settings
        /// itself closing ends it too: the pages inside it aren't closed one by one then.
        /// </summary>
        private sealed class PageLife
        {
            private readonly CancellationTokenSource _stop = new();

            public PageLife(PadPanel page, SettingsSurface settings)
            {
                page.Closed += End;
                settings.WhenClosed(End);
            }

            private void End()
            {
                if (!Open) return;
                Open = false;
                _stop.Cancel();
            }

            public bool Open { get; private set; } = true;

            /// <summary>Cancelled when the page closes.</summary>
            public CancellationToken Closing => _stop.Token;
        }

        /// <summary>A catalogue grid page that is open (or was): what it shows and whether it is still in Settings' pages.</summary>
        private sealed class CatalogueGridPage(PadPanel page, CoverGrid grid, SettingsSurface settings)
        {
            public PadPanel Page { get; } = page;
            public CoverGrid Grid { get; } = grid;
            /// <summary>The Settings view it was opened in; a rebuilt shell has another.</summary>
            public SettingsView? View { get; } = settings.Active;
            public PageLife Life { get; } = new(page, settings);
            public bool Open => Life.Open;
            public bool Loading { get; set; }
            public bool Filled { get; set; }
            public bool Offline { get; set; }
            public BrowseText Text { get; set; }
            public IReadOnlyList<CatalogueTile> Shown { get; set; } = Array.Empty<CatalogueTile>();
            /// <summary>The entry the cursor should land on once the tiles are there (a rebuilt shell putting it back).</summary>
            public string? Focus { get; set; }
        }

        /// <summary>A catalogue theme's page that is open (or was), by its entry's ID.</summary>
        private sealed class CataloguePageShown(PadPanel page, string id, SettingsSurface settings)
        {
            public PadPanel Page { get; } = page;
            public string Id { get; } = id;
            public PageLife Life { get; } = new(page, settings);
            public bool Open => Life.Open;
            /// <summary>What an install or update started from it is doing now ("Downloading …"), under its main row; null when nothing is.</summary>
            public string? Working { get; set; }
        }

        private CatalogueGridPage? _browse;
        private CataloguePageShown? _cataloguePage;

        /// <summary>The catalogue's index while an imported theme is installed, else null: with only official themes nothing is read.</summary>
        private static CatalogueIndex? CatalogueIndexFor() => Store.Index.Themes.Count == 0 ? null : ActiveCatalogue.Service.Current.Index;

        private bool _awaitingCatalogue;

        /// <summary>
        /// The Themes rows are being built: the catalogue's saved index is read into memory if this run hasn't yet (away
        /// from this thread, and only while an imported theme is installed). When that brings anything, the rows and an
        /// open theme's page are drawn again, so "From the Scarlett catalogue", an update's line and a block don't wait for
        /// the next time Settings is opened.
        /// </summary>
        private async void LoadCatalogueForRows()
        {
            if (_awaitingCatalogue || Store.Index.Themes.Count == 0) return;
            var load = ActiveCatalogue.Service.LoadAsync();
            if (load.IsCompleted) return;
            _awaitingCatalogue = true;
            var snapshot = await load;
            _awaitingCatalogue = false;
            // Back on the UI thread. Nothing saved, or Settings closed meanwhile: nothing to draw again.
            if (snapshot.Source == CatalogueSource.None || Settings.Active == null) return;
            RefreshThemePage();
        }

        private static InstalledTheme? InstalledOf(string id) => Store.Index.Themes.TryGetValue(id, out var installed) ? installed : null;

        /// <summary>The block that covers an imported theme's installed file, and the catalogue entry it can be updated to.</summary>
        private static (CatalogueBlock? Block, CatalogueEntry? Update) CatalogueFacts(ThemeEntry entry)
        {
            if (entry.Listing.IsOfficial || CatalogueIndexFor() is not { } index || InstalledOf(entry.Id) is not { } installed) return (null, null);
            return (CatalogueRules.BlockOf(index, installed.Id, installed.Current.Hash), CatalogueRules.UpdateFor(index, installed, ActiveCatalogue.Scarlett));
        }

        // ── Where Browse is, across a live rebuild ───────────────────────────

        /// <summary>Browse themes showing in this Settings (with a catalogue theme's page over it or not), or null: what a live rebuild saves.</summary>
        internal BrowseState? BrowseShowing =>
            _browse is { Open: true } browse && browse.View != null && Settings.Active == browse.View
                ? new BrowseState(browse.Grid.Current?.Tag as string, _cataloguePage is { Open: true } shown ? shown.Id : null)
                : null;

        /// <summary>Opens Browse themes inside the open Settings, the cursor on the theme it was on, and the theme's page over it if it was open.</summary>
        internal void ShowBrowse(BrowseState state)
        {
            OpenBrowse(state.Cursor);
            if (state.Page is { } id) OpenCataloguePage(id);
        }

        // ── The grid ─────────────────────────────────────────────────────────

        /// <summary>Browse themes: the catalogue's themes as picture tiles, A opening a theme's page.</summary>
        private void OpenBrowse(string? focusId) =>
            _browse = OpenCatalogueGrid(L10n.Get("Themes"), L10n.Get("BrowseThemes"), L10n.Get("BrowseThemesDescription"),
                L10n.Get("CatalogueEmpty"), ThemeTiles, OpenCataloguePage, focusId);

        /// <summary>The themes Browse lists (CatalogueRules.Listed), as tiles with their marks for this device.</summary>
        private static IReadOnlyList<CatalogueTile> ThemeTiles(CatalogueIndex index)
        {
            var installed = Store.Index;
            var scarlett = ActiveCatalogue.Scarlett;
            return CatalogueRules.Listed(index).Select(entry =>
            {
                var state = CatalogueRules.StateOf(entry, installed, scarlett);
                var (picture, thumb) = CataloguePage.TilePicture(entry);
                string byline = CataloguePage.SecondLine(entry.Author is { } author ? L10n.Format("ThemeBy0", author) : null,
                    CataloguePage.ShowsSample(entry), L10n.Get("ThemeSample"));
                string mark = CataloguePage.MarkOf(state) switch
                {
                    TileMark.Installed => L10n.Get("ThemeMarkInstalled"),
                    TileMark.Update => L10n.Get("ThemeMarkUpdate"),
                    TileMark.NeedsNewer => L10n.Format("ThemeMarkNeeds0", entry.RequiresScarlett ?? ""),
                    _ => "",
                };
                return new CatalogueTile(entry.Id, entry.Name, byline, mark, CataloguePage.Dimmed(state), picture, thumb);
            }).ToList();
        }

        /// <summary>
        /// Tiles as the grid's items: captioned, the picture loaded from the catalogue's cache while the tile is in view.
        /// A picture still being fetched when the page closes is given up (<paramref name="closing"/>).
        /// </summary>
        private static List<CoverItem> CatalogueItems(IEnumerable<CatalogueTile> tiles, CancellationToken closing) =>
            tiles.Select(tile => new CoverItem
            {
                Shape = CoverTileShape.Captioned,
                Title = tile.Name,
                Byline = tile.Byline,
                Mark = tile.Mark,
                Tag = tile.Id,
                Opacity = tile.Dimmed ? CataloguePage.DimmedOpacity : 1,
                Artwork = tile.Picture is { } picture ? () => ActiveCatalogue.Service.PictureAsync(picture, tile.Thumb, closing) : null,
                DecodeWidth = CataloguePage.TileDecodeWidth,
            }).ToList();

        /// <summary>
        /// A full page of the catalogue's tiles, three across, inside Settings (B goes back to the rows under it). It fills
        /// at once from what is held or saved, then asks the catalogue (at most every few hours) and fills again only when what it
        /// shows changed; coming back to it from an entry's page fills it again the same way, so the marks follow. With
        /// nothing saved and the catalogue out of reach it says so, and Y (or the button, by touch) asks again.
        /// </summary>
        private CatalogueGridPage OpenCatalogueGrid(string eyebrow, string title, string detail, string emptyText,
            Func<CatalogueIndex, IReadOnlyList<CatalogueTile>> tilesOf, Action<string> open, string? focusId)
        {
            var grid = new CoverGrid { WidensWithScreen = true, CaptionHeight = Metrics.CoverGrid.CaptionHeight }; // a full-screen page
            grid.SetAspectColumns(3, 16.0 / 10);
            var tryAgain = new Button { Content = L10n.Get("CatalogueTryAgain"), Margin = new Thickness(6, 0, 0, 8), Visibility = Visibility.Collapsed };
            var page = new PadPanel(PanelSide.Full, eyebrow, title, settingsRows: true) { Extra = tryAgain };
            page.SetBody(grid);
            var shown = new CatalogueGridPage(page, grid, Settings) { Focus = focusId };

            void Hints()
            {
                // A opens a tile: not offered while there is none (loading, empty, out of reach).
                var hints = new List<(string, string)>();
                if (shown.Shown.Count > 0) hints.Add(("A", L10n.Get("Open")));
                if (shown.Offline) hints.Add(("Y", L10n.Get("CatalogueTryAgain")));
                hints.Add(("B", L10n.Get("Back")));
                var all = hints.ToArray();
                page.SettingsHints = all;
                page.SetHints(all);
                page.List.RefreshValues(); // Settings redraws its hints on the list's update
            }

            void Fill(CatalogueSnapshot snapshot)
            {
                var tiles = tilesOf(snapshot.Index);
                bool hadTiles = shown.Shown.Count > 0;
                var text = CataloguePage.TextOf(snapshot.Source, tiles.Count, shown.Loading);
                if (!shown.Filled || text != shown.Text || !tiles.SequenceEqual(shown.Shown))
                {
                    string? focus = shown.Focus ?? grid.Current?.Tag as string;
                    if (tiles.Count > 0) shown.Focus = null;
                    shown.Filled = true;
                    shown.Text = text;
                    shown.Shown = tiles;
                    grid.SetItems(CatalogueItems(tiles, shown.Life.Closing), text switch
                    {
                        BrowseText.Loading => L10n.Get("CatalogueLoading"),
                        BrowseText.Offline => L10n.Get("CatalogueOffline"),
                        BrowseText.Empty => emptyText,
                        _ => "",
                    }, focus);
                }
                bool offline = CataloguePage.OffersTryAgain(snapshot.Source, shown.Loading);
                if (offline == shown.Offline && hadTiles == (shown.Shown.Count > 0)) return;
                shown.Offline = offline;
                tryAgain.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
                Hints();
            }

            async void Load(bool refresh)
            {
                if (shown.Loading) return;
                shown.Loading = true;
                // What is held in memory, at once; then the saved copy, the first time read away from this thread, so
                // the tiles are there before the catalogue has answered (or without it answering at all).
                Fill(ActiveCatalogue.Service.Current);
                await ActiveCatalogue.Service.LoadAsync();
                if (shown.Open) Fill(ActiveCatalogue.Service.Current);
                if (refresh) Host.ShowToast(L10n.Get("CatalogueLoading"), NoticeKind.Working);
                // The saved copy is read and the catalogue asked away from this thread; a page closed meanwhile stops the asking.
                var snapshot = await ActiveCatalogue.Service.GetAsync(refresh, shown.Life.Closing);
                // Back on the UI thread (the page's).
                shown.Loading = false;
                if (refresh) Host.HideToast();
                if (shown.Open) Fill(snapshot);
            }

            page.ExtraInput = button =>
            {
                if (button == PadButton.Y && shown.Offline)
                {
                    Load(refresh: true);
                    return true;
                }
                return button != PadButton.B && grid.Handle(button);
            };
            page.FocusChanged = grid.SetRingVisible;
            tryAgain.Click += (_, _) => Load(refresh: true);
            grid.Activated += item =>
            {
                if (item.Tag is string id) open(id);
            };
            // Back from an entry's page (the page is shown again): its mark as it now stands.
            grid.Loaded += (_, _) =>
            {
                if (shown.Open && shown.Filled && !shown.Loading) Fill(ActiveCatalogue.Service.Current);
            };
            Hints();
            Settings.OpenPage(page, title, detail, wide: true);
            Load(refresh: false);
            return shown;
        }

        // ── A catalogue theme's page ─────────────────────────────────────────

        /// <summary>A theme from the catalogue: what it is, its pictures beside it, and one row to install, update or open it.</summary>
        private void OpenCataloguePage(string id)
        {
            if (CataloguePage.Find(CatalogueRules.Listed(ActiveCatalogue.Service.Current.Index), id) is not { } entry) return;
            var page = new PadPanel(PanelSide.Full, L10n.Get("BrowseThemes"), entry.Name, settingsRows: true);
            var shown = new CataloguePageShown(page, id, Settings);
            _cataloguePage = shown;
            FillCataloguePage(shown, entry);
            Settings.OpenPage(page, entry.Name, entry.Description);
        }

        /// <summary>The page again for the entry with this ID as the catalogue and the store now have it, while it is open.</summary>
        private void RefillCataloguePage(CataloguePageShown shown)
        {
            if (!shown.Open || _cataloguePage != shown) return;
            if (CataloguePage.Find(CatalogueRules.Listed(ActiveCatalogue.Service.Current.Index), shown.Id) is { } entry) FillCataloguePage(shown, entry);
        }

        /// <summary>
        /// The facts (version, maker, publisher, what it changes, a sample, the Scarlett it needs), then the one main row:
        /// Install and preview, Update to, Installed (its own page), or blocked when this Scarlett can't use it. Its
        /// screenshots show beside the rows (Y steps through them).
        /// </summary>
        private void FillCataloguePage(CataloguePageShown shown, CatalogueEntry entry)
        {
            var page = shown.Page;
            var state = CatalogueRules.StateOf(entry, Store.Index, ActiveCatalogue.Scarlett);
            var shots = entry.Screenshots;
            int shot = 0;
            Func<UIElement>? pictures = shots.Count == 0 ? null : () => CataloguePictureView.Of(shots[shot % shots.Count], shown.Life.Closing);
            // With the main row blocked nothing has the cursor: the page's own preview shows the pictures then.
            page.Preview = pictures;

            // The main row first, with the cursor on it on arrival; the facts follow. The description is the page's own
            // (the side pane shows it), so the row has no line under it but what it is doing or why it can't.
            string? needs = state == EntryState.NeedsNewerScarlett ? L10n.Format("NeedsScarlett0", entry.RequiresScarlett ?? "") : null;
            Func<string?> nextLabel = () => shots.Count > 1 ? L10n.Get("NextPicture") : null;
            Action next = () => shot = (shot + 1) % Math.Max(1, shots.Count);
            Func<string?> working = () => shown.Working;
            var rows = new List<PadRow>
            {
                CataloguePage.ActionOf(state) switch
                {
                    CatalogueAction.OpenInstalled => new PadRow
                    {
                        Label = L10n.Get("ThemeMarkInstalled"), Glyph = GlyphApply, OpensPage = true,
                        Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                        Invoke = () => OpenThemePage(entry.Id),
                    },
                    CatalogueAction.Update => new PadRow
                    {
                        Label = L10n.Format("UpdateTo0", entry.Version), Glyph = GlyphUpdate, Note = working,
                        Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                        Invoke = () => UpdateFromCatalogue(entry, shown.Life, () => RefillCataloguePage(shown), SayOn(shown)),
                    },
                    CatalogueAction.Blocked => new PadRow
                    {
                        Label = L10n.Get("InstallAndPreview"), Glyph = GlyphImport,
                        Preview = pictures,
                        Blocked = () => needs,
                    },
                    _ => new PadRow
                    {
                        Label = L10n.Get("InstallAndPreview"), Glyph = GlyphImport, Note = working,
                        Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                        Invoke = () => InstallFromCatalogue(entry, shown),
                    },
                },
                new() { Label = L10n.Get("ThemeVersion"), Glyph = GlyphInfo, Fact = true, Value = () => entry.Version },
            };
            if (entry.Author is { } author)
                rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "\uE77B", Fact = true, Value = () => author });
            rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "\uE8D7", Fact = true, Value = () => L10n.Get("FromTheCatalogue") });
            if (entry.Changes is { } changes && CataloguePage.ChangedParts(changes) is { Count: > 0 } parts)
            {
                // In words, on one line: what it changes, never how many, and nothing for what it leaves alone.
                string changed = string.Join(CataloguePage.Separator, parts.Select(part => L10n.Get(part switch
                {
                    ChangedPart.Screens => "ThemeChangesScreens",
                    ChangedPart.Templates => "ThemeChangesTemplates",
                    _ => "ThemeChangesValues",
                })));
                rows.Add(new() { Label = L10n.Get("ThemeChanges"), Glyph = "\uE790", Fact = true, Value = () => changed });
            }
            if (CataloguePage.ShowsSample(entry))
                rows.Add(new() { Label = L10n.Get("ThemeSample"), Glyph = GlyphSample, Fact = true, Detail = L10n.Get("ThemeSampleDetail") });
            page.List.SetRows(rows);
        }

        // ── Install and update ───────────────────────────────────────────────

        /// <summary>
        /// Install and preview: the theme downloaded, checked against the index and as a hand import is, installed, then
        /// straight into its preview. B while it downloads stops it, and nothing is installed. A page left once the
        /// unpacking has begun leaves the theme installed, with no preview starting wherever the player is by then. A
        /// preview that can't start says why in its own toast; the theme stays installed.
        /// </summary>
        private async void InstallFromCatalogue(CatalogueEntry entry, CataloguePageShown shown)
        {
            if (!BeginCatalogueWork()) return;
            bool installed;
            try
            {
                var say = SayOn(shown);
                installed = await DownloadAndCheck(entry, shown.Life, say) is { } plan && await InstallChecked(entry, plan, say);
            }
            finally
            {
                _busy = false;
            }
            if (!installed) return;
            AfterCatalogueInstall(entry.Id);
            RefillCataloguePage(shown);
            if (EntryOf(entry.Id) is not { } installedEntry) return;
            Host.ShowToast(L10n.Format("ThemeInstalled0", installedEntry.Name));
            if (!shown.Open || Settings.Active == null) return;
            Preview(installedEntry);
        }

        /// <summary>
        /// Update to: the newer version downloaded and checked as Install and preview does; B while it downloads stops
        /// it. A theme not in use is simply updated (the version before is kept, for Go back to version). The theme in
        /// use is updated on trial (<see cref="UpdateThemeInUse"/>).
        /// </summary>
        /// <param name="life">The page the update was started from.</param>
        /// <param name="refill">Fills that page again once the theme is updated, while it is still open.</param>
        /// <param name="say">Shows what is being done on that page too (under the row), or null: the toast alone says it.</param>
        private async void UpdateFromCatalogue(CatalogueEntry entry, PageLife life, Action refill, Action<string?>? say = null)
        {
            if (!BeginCatalogueWork()) return;
            try
            {
                if (await DownloadAndCheck(entry, life, say) is not { } plan) return;
                if (Store.SelectedId == entry.Id && ThemePage.OutcomeOf(plan) != ImportOutcome.AlreadyInstalled)
                {
                    UpdateThemeInUse(entry, plan);
                    return;
                }
                if (!await InstallChecked(entry, plan, say)) return;
            }
            finally
            {
                _busy = false;
            }
            AfterCatalogueInstall(entry.Id);
            Host.ShowToast(L10n.Format("ThemeUpdatedTo01", EntryOf(entry.Id)?.Name ?? entry.Name, entry.Version));
            if (life.Open) refill();
        }

        /// <summary>
        /// What an install or update started from a catalogue theme's page is doing, shown under its main row (the same
        /// words as the toast) while the page is open; null takes the line away.
        /// </summary>
        private static Action<string?> SayOn(CataloguePageShown shown) => text =>
        {
            shown.Working = text;
            if (shown.Open) shown.Page.List.RefreshValues();
        };

        /// <summary>
        /// Whether an install or an update may start now, taking the busy mark when it may. While another is still going
        /// a toast says so; while a preview holds settings the preview's own gate has said why.
        /// </summary>
        private bool BeginCatalogueWork()
        {
            if (_busy)
            {
                Host.ShowToast(L10n.Get("ThemeStillInstalling"));
                return false;
            }
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return false;
            _busy = true;
            return true;
        }

        /// <summary>
        /// An update of the theme in use: the shell is built again in the new version and the Keep theme prompt asks, as
        /// for Apply. The new version is installed on trial (ThemeStore.Install) only once the shell can be built again
        /// and just before it is, so a refusal (a game starting, the menu over a game) installs nothing and says why. Not
        /// kept (Go back, the countdown at 0, Scarlett closing before an answer), the version before is current again:
        /// ThemeStore.GoBack and BeginStart roll a trial back. The unpacking runs on this thread, in the moment before the
        /// shell is torn down: it can't run elsewhere without a gap in which the shell could no longer be built.
        /// </summary>
        private void UpdateThemeInUse(CatalogueEntry entry, ImportPlan plan)
        {
            Host.HideToast();
            string? why = ThemeChange.ProposeUpdate(entry.Id, () =>
            {
                StoreResult result;
                try
                {
                    result = Store.Install(plan, onTrial: true);
                }
                catch (Exception e)
                {
                    DebugLogger.Log($"[Themes] install failed: {e}");
                    result = StoreResult.Failed;
                }
                DebugLogger.Log($"[Themes] {plan.Id} {plan.Version} (in use) install on trial from the catalogue: {result}");
                return InstallRefusal(result);
            });
            // The store may hold the new version now (kept or not is the prompt's business): what was read of the theme is stale.
            _loads.Remove(entry.Id);
            CatalogueAnnouncer.Recount();
            if (why != null) Host.ShowToast(why, NoticeKind.Error);
        }

        /// <summary>Why an install didn't happen, in the words its toast uses, or null when the theme is installed.</summary>
        private static string? InstallRefusal(StoreResult result) => result switch
        {
            StoreResult.Done or StoreResult.AlreadyInstalled => null,
            StoreResult.Stale => L10n.Get("ThemesChangedTryAgain"),
            StoreResult.Refused => L10n.Get("ThemeCantBeImported"),
            _ => L10n.Get("ThemeNotInstalled"),
        };

        /// <summary>The installed theme is read again, the lists rebuilt, and the waiting updates counted again.</summary>
        private void AfterCatalogueInstall(string id)
        {
            _loads.Remove(id);
            CatalogueAnnouncer.Recount();
            Settings.Rebuild();
        }

        /// <summary>
        /// Downloads an entry's file (its size and SHA-256 checked against the index), checks it as a hand import is
        /// (ThemeStore.Check, off the UI thread) and makes sure it is the entry's theme (its ID and version). Nothing is
        /// written. The toast says how far the download is, in steps. The checked archive, or null: the page was closed
        /// meanwhile (the download is stopped and nothing more is said), or a toast said why.
        /// </summary>
        private async Task<ImportPlan?> DownloadAndCheck(CatalogueEntry entry, PageLife life, Action<string?>? say)
        {
            // The toast, and the line under the row that started it.
            void Working(string text)
            {
                Host.ShowToast(text, NoticeKind.Working);
                say?.Invoke(text);
            }

            Working(L10n.Format("Downloading0", entry.Name));
            bool downloading = true;
            int said = 0;
            // Made on the UI thread, so the reports arrive on it; one that arrives late changes nothing.
            var progress = new Progress<long>(bytes =>
            {
                int step = CataloguePage.ProgressStep(bytes, entry.File.Size);
                if (!downloading || !life.Open || step <= said) return;
                said = step;
                Working(L10n.Format("Downloading01Percent", entry.Name, step));
            });
            var download = await ActiveCatalogue.Service.DownloadAsync(entry, life.Closing, progress);
            downloading = false;
            // Whatever comes next says so itself; the line under the row is only for work in progress.
            say?.Invoke(null);
            if (download.Result == DownloadResult.Cancelled || !life.Open || Settings.Active == null)
            {
                DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue: the page was closed; nothing installed");
                Host.HideToast();
                return null;
            }
            if (download.Result != DownloadResult.Done || download.Bytes is not { } bytes)
            {
                DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue: {download.Result}");
                Host.ShowToast(L10n.Get(download.Result == DownloadResult.NotAsListed ? "CatalogueFileNotListed" : "CatalogueUnreachable"), NoticeKind.Error);
                return null;
            }
            ImportPlan plan;
            try
            {
                plan = await Task.Run(() => Store.Check(new MemoryStream(bytes, writable: false)));
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue couldn't be checked: {e.Message}");
                Host.ShowToast(L10n.Get("CatalogueFileNotListed"), NoticeKind.Error);
                return null;
            }
            var outcome = ThemePage.OutcomeOf(plan);
            bool entrys = CatalogueRules.IsEntrysTheme(entry, plan.Id, plan.Version);
            DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue checked: {outcome}, {plan.Check.Problems.Count} problems{(entrys ? "" : ", not the entry's theme")}");
            if (!entrys || outcome is ImportOutcome.CantImport or ImportOutcome.NeedsNewerScarlett)
            {
                Host.ShowToast(L10n.Get("CatalogueFileNotListed"), NoticeKind.Error);
                return null;
            }
            // Closed while the archive was checked: as when it is closed during the download.
            if (!life.Open || Settings.Active == null)
            {
                Host.HideToast();
                return null;
            }
            return plan;
        }

        /// <summary>
        /// Installs a checked archive away from the UI thread, unless this very file is installed already. True when the
        /// entry's file is installed now; otherwise a toast said why.
        /// </summary>
        private async Task<bool> InstallChecked(CatalogueEntry entry, ImportPlan plan, Action<string?>? say)
        {
            // This very file is installed already: nothing to install.
            if (ThemePage.OutcomeOf(plan) == ImportOutcome.AlreadyInstalled)
            {
                Host.HideToast();
                return true;
            }
            string installing = L10n.Format("Installing0", entry.Name);
            Host.ShowToast(installing, NoticeKind.Working);
            say?.Invoke(installing);
            StoreResult result;
            try
            {
                result = await Task.Run(() => Store.Install(plan));
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Themes] install failed: {e}");
                result = StoreResult.Failed;
            }
            say?.Invoke(null);
            DebugLogger.Log($"[Themes] {plan.Id} {plan.Version} install from the catalogue: {result}");
            if (InstallRefusal(result) is { } why)
            {
                Host.ShowToast(why, NoticeKind.Error);
                return false;
            }
            Host.HideToast();
            return true;
        }
    }
}
