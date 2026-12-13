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

        /// <summary>A catalogue grid page that is open (or was): what it shows and whether it is still in Settings' pages.</summary>
        private sealed class CatalogueGridPage(PadPanel page, CoverGrid grid, SettingsView? view)
        {
            public PadPanel Page { get; } = page;
            public CoverGrid Grid { get; } = grid;
            /// <summary>The Settings view it was opened in; a rebuilt shell has another.</summary>
            public SettingsView? View { get; } = view;
            public bool Open { get; set; } = true;
            public bool Loading { get; set; }
            public bool Filled { get; set; }
            public bool Offline { get; set; }
            public BrowseText Text { get; set; }
            public IReadOnlyList<CatalogueTile> Shown { get; set; } = Array.Empty<CatalogueTile>();
            /// <summary>The entry the cursor should land on once the tiles are there (a rebuilt shell putting it back).</summary>
            public string? Focus { get; set; }
        }

        /// <summary>A catalogue theme's page that is open (or was), by its entry's ID.</summary>
        private sealed class CataloguePageShown(PadPanel page, string id)
        {
            public PadPanel Page { get; } = page;
            public string Id { get; } = id;
            public bool Open { get; set; } = true;
        }

        private CatalogueGridPage? _browse;
        private CataloguePageShown? _cataloguePage;

        /// <summary>The catalogue's index while an imported theme is installed, else null: with only official themes nothing is read.</summary>
        private static CatalogueIndex? CatalogueIndexFor() => Store.Index.Themes.Count == 0 ? null : ActiveCatalogue.Service.Current.Index;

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

        /// <summary>Tiles as the grid's items: captioned, the picture loaded from the catalogue's cache while the tile is in view.</summary>
        private static List<CoverItem> CatalogueItems(IEnumerable<CatalogueTile> tiles) =>
            tiles.Select(tile => new CoverItem
            {
                Shape = CoverTileShape.Captioned,
                Title = tile.Name,
                Byline = tile.Byline,
                Mark = tile.Mark,
                Tag = tile.Id,
                Opacity = tile.Dimmed ? CataloguePage.DimmedOpacity : 1,
                Artwork = tile.Picture is { } picture ? () => ActiveCatalogue.Service.PictureAsync(picture, tile.Thumb) : null,
                DecodeWidth = CataloguePage.TileDecodeWidth,
            }).ToList();

        /// <summary>
        /// A full page of the catalogue's tiles, three across, inside Settings (B goes back to the rows under it). It fills
        /// at once from what is saved, then asks the catalogue (at most every few hours) and fills again only when what it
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
            var shown = new CatalogueGridPage(page, grid, Settings.Active) { Focus = focusId };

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
                    grid.SetItems(CatalogueItems(tiles), text switch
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
                Fill(ActiveCatalogue.Service.Current);
                if (refresh) Host.ShowToast(L10n.Get("CatalogueLoading"), NoticeKind.Working);
                var snapshot = await ActiveCatalogue.Service.GetAsync(refresh);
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
            page.Closed += () => shown.Open = false;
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
            var shown = new CataloguePageShown(page, id);
            page.Closed += () => shown.Open = false;
            _cataloguePage = shown;
            FillCataloguePage(page, entry);
            Settings.OpenPage(page, entry.Name, entry.Description);
        }

        /// <summary>The page again for the entry with this ID as the catalogue and the store now have it, while it is open.</summary>
        private void RefillCataloguePage(PadPanel page, string id)
        {
            if (_cataloguePage is not { Open: true } shown || shown.Page != page) return;
            if (CataloguePage.Find(CatalogueRules.Listed(ActiveCatalogue.Service.Current.Index), id) is { } entry) FillCataloguePage(page, entry);
        }

        /// <summary>
        /// The facts (version, maker, publisher, what it changes, a sample, the Scarlett it needs), then the one main row:
        /// Install and preview, Update to, Installed (its own page), or blocked when this Scarlett can't use it. Its
        /// screenshots show beside the rows (Y steps through them).
        /// </summary>
        private void FillCataloguePage(PadPanel page, CatalogueEntry entry)
        {
            var state = CatalogueRules.StateOf(entry, Store.Index, ActiveCatalogue.Scarlett);
            var shots = entry.Screenshots;
            int shot = 0;
            Func<UIElement>? pictures = shots.Count == 0 ? null : () => CataloguePictureView.Of(shots[shot % shots.Count]);
            // With the main row blocked nothing has the cursor: the page's own preview shows the pictures then.
            page.Preview = pictures;

            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("ThemeVersion"), Glyph = GlyphInfo, Fact = true, Value = () => entry.Version },
            };
            if (entry.Author is { } author)
                rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "", Fact = true, Value = () => author });
            rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => L10n.Get("FromTheCatalogue") });
            if (entry.Changes is { } changes)
                rows.Add(new() { Label = L10n.Get("ThemeChanges"), Glyph = "", Fact = true,
                    Value = () => L10n.Format("ThemeChanges012", changes.Screens, changes.Templates, changes.Values) });
            if (CataloguePage.ShowsSample(entry))
                rows.Add(new() { Label = L10n.Get("ThemeSample"), Glyph = GlyphSample, Fact = true, Detail = L10n.Get("ThemeSampleDetail") });
            string? needs = state == EntryState.NeedsNewerScarlett ? L10n.Format("NeedsScarlett0", entry.RequiresScarlett ?? "") : null;
            if (needs != null)
                rows.Add(new() { Label = L10n.Get("ThemeStatus"), Glyph = GlyphWarning, Fact = true, Value = () => needs });

            Func<string?> nextLabel = () => shots.Count > 1 ? L10n.Get("NextPicture") : null;
            Action next = () => shot = (shot + 1) % Math.Max(1, shots.Count);
            string id = entry.Id;
            rows.Add(CataloguePage.ActionOf(state) switch
            {
                CatalogueAction.OpenInstalled => new PadRow
                {
                    Label = L10n.Get("ThemeMarkInstalled"), Glyph = GlyphApply, OpensPage = true,
                    PreviewDetail = entry.Description, Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                    Invoke = () => OpenThemePage(id),
                },
                CatalogueAction.Update => new PadRow
                {
                    Label = L10n.Format("UpdateTo0", entry.Version), Glyph = GlyphUpdate,
                    PreviewDetail = entry.Description, Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                    Invoke = () => UpdateFromCatalogue(entry, () => RefillCataloguePage(page, id)),
                },
                CatalogueAction.Blocked => new PadRow
                {
                    Label = L10n.Get("InstallAndPreview"), Glyph = GlyphImport,
                    PreviewDetail = entry.Description, Preview = pictures,
                    Blocked = () => needs,
                },
                _ => new PadRow
                {
                    Label = L10n.Get("InstallAndPreview"), Glyph = GlyphImport,
                    PreviewDetail = entry.Description, Preview = pictures, ExtraLabel = nextLabel, ExtraAction = next,
                    Invoke = () => InstallFromCatalogue(entry, page),
                },
            });
            page.List.SetRows(rows);
        }

        // ── Install and update ───────────────────────────────────────────────

        /// <summary>
        /// Install and preview: the theme downloaded, checked against the index and as a hand import is, installed, then
        /// straight into its preview. A preview that can't start says why in its own toast; the theme stays installed.
        /// </summary>
        private async void InstallFromCatalogue(CatalogueEntry entry, PadPanel page)
        {
            if (_busy || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            _busy = true;
            bool installed;
            try
            {
                installed = await DownloadAndInstall(entry);
            }
            finally
            {
                _busy = false;
            }
            if (!installed) return;
            AfterCatalogueInstall(entry.Id);
            RefillCataloguePage(page, entry.Id);
            if (Settings.Active == null || EntryOf(entry.Id) is not { } installedEntry) return;
            Host.ShowToast(L10n.Format("ThemeInstalled0", installedEntry.Name));
            Preview(installedEntry);
        }

        /// <summary>
        /// Update to: the newer version downloaded, checked and installed as Install and preview does (the version before
        /// is kept, for Go back to version). A theme not in use is simply updated; for the theme in use the shell is built
        /// again in the new version, as going back to a version does.
        /// </summary>
        private async void UpdateFromCatalogue(CatalogueEntry entry, Action refill)
        {
            if (_busy || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            _busy = true;
            bool installed;
            try
            {
                installed = await DownloadAndInstall(entry);
            }
            finally
            {
                _busy = false;
            }
            if (!installed) return;
            AfterCatalogueInstall(entry.Id);
            if (Store.SelectedId == entry.Id)
            {
                DebugLogger.Log($"[Themes] {entry.Id} in use updated to {entry.Version}; building the shell in it");
                if (Host.ApplyTheme(entry.Id) is { } why) Host.ShowToast(why, NoticeKind.Error);
                return;
            }
            Host.ShowToast(L10n.Format("ThemeUpdatedTo01", EntryOf(entry.Id)?.Name ?? entry.Name, entry.Version));
            refill();
        }

        /// <summary>The installed theme is read again, the lists rebuilt, and the waiting updates counted again.</summary>
        private void AfterCatalogueInstall(string id)
        {
            _loads.Remove(id);
            CatalogueAnnouncer.Recount();
            Settings.Rebuild();
        }

        /// <summary>
        /// Downloads an entry's file (its size and SHA-256 checked against the index), checks it as a hand import is
        /// (ThemeStore.Check, off the UI thread), makes sure it is the entry's theme (its ID and version), and installs it
        /// unless this very file is installed already. True when the entry's file is installed now; otherwise a toast said why.
        /// </summary>
        private async Task<bool> DownloadAndInstall(CatalogueEntry entry)
        {
            Host.ShowToast(L10n.Format("Downloading0", entry.Name), NoticeKind.Working);
            var download = await ActiveCatalogue.Service.DownloadAsync(entry);
            if (download.Result != DownloadResult.Done || download.Bytes is not { } bytes)
            {
                DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue: {download.Result}");
                Host.ShowToast(L10n.Get(download.Result == DownloadResult.NotAsListed ? "CatalogueFileNotListed" : "CatalogueUnreachable"), NoticeKind.Error);
                return false;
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
                return false;
            }
            var outcome = ThemePage.OutcomeOf(plan);
            bool entrys = CatalogueRules.IsEntrysTheme(entry, plan.Id, plan.Version);
            DebugLogger.Log($"[Themes] {entry.Id} {entry.Version} from the catalogue checked: {outcome}, {plan.Check.Problems.Count} problems{(entrys ? "" : ", not the entry's theme")}");
            if (!entrys || outcome is ImportOutcome.CantImport or ImportOutcome.NeedsNewerScarlett)
            {
                Host.ShowToast(L10n.Get("CatalogueFileNotListed"), NoticeKind.Error);
                return false;
            }
            // This very file is installed already: nothing to install.
            if (outcome == ImportOutcome.AlreadyInstalled)
            {
                Host.HideToast();
                return true;
            }
            Host.ShowToast(L10n.Format("Installing0", entry.Name), NoticeKind.Working);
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
            DebugLogger.Log($"[Themes] {plan.Id} {plan.Version} install from the catalogue: {result}");
            switch (result)
            {
                case StoreResult.Done:
                case StoreResult.AlreadyInstalled:
                    Host.HideToast();
                    return true;
                case StoreResult.Stale:
                    Host.ShowToast(L10n.Get("ThemesChangedTryAgain"), NoticeKind.Error);
                    return false;
                case StoreResult.Refused:
                    Host.ShowToast(L10n.Get("ThemeCantBeImported"), NoticeKind.Error);
                    return false;
                default:
                    Host.ShowToast(L10n.Get("ThemeNotInstalled"), NoticeKind.Error);
                    return false;
            }
        }
    }
}
