using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Plugins;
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
    /// <summary>
    /// The themes and the plugins (docs/theme-packages.md, section 2). Settings → Appearance → Themes, the first group of
    /// Appearance (<see cref="AppearanceSettingsRows"/> has the rest): every theme (the official ones first, then the
    /// imported ones by name, the one in use marked), Browse themes (Scarlett's online catalogue,
    /// ExtensionsSettingsRows.Browse.cs), Import a theme and, while another theme is in use, Reset theme. A
    /// theme's row opens its page: what it is, Preview, Apply, Go back to version and Remove (or why an official one
    /// can't be removed), and its problems. Importing goes through the add-game file browser, so it works with a
    /// controller. Every change goes through the one theme store (<see cref="ActiveTheme.Store"/>). Preview shows the
    /// whole launcher in the theme without applying it (<see cref="ThemePreview"/>); Apply and Reset theme build the
    /// shell again in the theme and ask "Keep it?" (<see cref="ThemeChange.Propose"/>). While a preview is on, what
    /// changes the themes or the plugins is held back. Settings → Plugins, its own category, is
    /// ExtensionsSettingsRows.Plugins.cs.
    /// </summary>
    internal sealed partial class ExtensionsSettingsRows : SettingsRowsBase
    {
        private const string ThemeFileExtension = ".scarlett-theme";
        private const string GlyphTheme = "", GlyphImport = "", GlyphReset = "", GlyphApply = "",
            GlyphGoBack = "", GlyphRemove = "", GlyphPreview = "\uE890", GlyphError = "", GlyphWarning = "", GlyphInfo = "";

        /// <summary>The file browser that adding games uses.</summary>
        private readonly AddGamePanels _files;

        /// <summary>Each theme's load, by ID, with the key it was loaded under (an official theme's version, an imported one's archive hash).</summary>
        private readonly Dictionary<string, (string Key, ThemeLoadResult Load)> _loads = new(StringComparer.Ordinal);

        /// <summary>An archive (a theme's or a plugin's) is being checked or installed: a second press waits for it.</summary>
        private bool _busy;

        public ExtensionsSettingsRows(SettingsRowsContext context, AddGamePanels files, PluginHost plugins) : base(context)
        {
            _files = files;
            _plugins = plugins;
        }

        private static ThemeStore Store => ActiveTheme.Store;

        public override void Register()
        {
            // The themes are Appearance's first group; that category is AppearanceSettingsRows'.
            AddRows("appearance.theme", SettingsViewModel.AppearanceId, 0, ThemeRows);
            AddCategory(SettingsViewModel.PluginsId, rail: 1050, hub: 1150, () => new(L10n.Get("Plugins"), "", PluginsSummary));
            RegisterPlugins();
        }

        /// <summary>The name of the theme in use, "Scarlett Default": Appearance's summary starts with it.</summary>
        internal string ThemeInUseName() => Entries().FirstOrDefault(e => e.InUse)?.Name ?? ThemeLoader.DefaultId;

        /// <summary>"2 on", or "None" with no plugin installed.</summary>
        private string PluginsSummary()
        {
            var plugins = _plugins.Store.List();
            return plugins.Count == 0 ? L10n.Get("NoPlugins") : L10n.Format("PluginsOn0", plugins.Count(p => p.Enabled));
        }

        // ── The themes ───────────────────────────────────────────────────────

        private List<ThemeEntry> Entries() => ThemePage.Entries(Store.List(), Store.SelectedId, LoadOf);

        private ThemeEntry? EntryOf(string id) => Entries().FirstOrDefault(e => e.Id == id);

        /// <summary>A theme's load, read again only when the theme changed (another version, an update of Scarlett for an official one).</summary>
        private ThemeLoadResult LoadOf(ThemeListing listing)
        {
            string key = listing.IsOfficial ? "official " + listing.Version
                : Store.Index.Themes.TryGetValue(listing.Id, out var installed) ? installed.Current.Hash : "";
            if (_loads.TryGetValue(listing.Id, out var cached) && cached.Key == key) return cached.Load;
            ThemeLoadResult load;
            try
            {
                load = Store.Load(listing.Id);
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Themes] {listing.Id} couldn't be read: {e.Message}");
                load = new ThemeLoadResult(null, new[] { LayoutProblem.Error(ThemeLoader.ManifestFile, "$", "The theme's files couldn't be read.") });
            }
            if (load.HasErrors) DebugLogger.Log($"[Themes] {listing.Id}: {load.Problems.Count(p => p.IsError)} errors, first: {load.Problems.First(p => p.IsError)}");
            _loads[listing.Id] = (key, load);
            return load;
        }

        /// <summary>The Themes group (appearance.theme).</summary>
        private PadRow[] ThemeRows()
        {
            LoadCatalogueForRows();
            var entries = Entries();
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("Themes")) };
            foreach (var entry in entries)
            {
                string id = entry.Id;
                rows.Add(new PadRow
                {
                    Label = entry.Name, Glyph = GlyphTheme, OpensPage = true,
                    Value = () => entry.InUse ? L10n.Get(NotDrawn(entry) ? "ThemeSelectedNotInUse" : "InUse") : entry.Listing.Version ?? "",
                    Detail = Byline(entry),
                    Note = () => ListNoteText(entry),
                    Invoke = () => OpenThemePage(id),
                });
            }
            rows.Add(new PadRow
            {
                Label = L10n.Get("BrowseThemes"), Glyph = GlyphBrowse, OpensPage = true, Detail = L10n.Get("BrowseThemesDescription"),
                // Looking at the catalogue during a preview changes nothing; installing from it is held back there.
                ChangesNothing = true,
                Invoke = () => OpenBrowse(null),
            });
            rows.Add(new PadRow
            {
                Label = L10n.Get("ImportATheme"), Glyph = GlyphImport, OpensPage = true, Detail = L10n.Get("ImportAThemeDescription"),
                Invoke = Import,
            });
            if (ThemePage.ShowsReset(Store.SelectedId) && entries.FirstOrDefault(e => e.Id == ThemeLoader.DefaultId) is { } scarlettDefault)
                rows.Add(ResetRow(scarlettDefault));
            return rows.ToArray();
        }

        /// <summary>Reset theme: Scarlett Default applied, with the Keep theme prompt (the list's row, and a blocked theme's page).</summary>
        private PadRow ResetRow(ThemeEntry scarlettDefault) => new()
        {
            Label = L10n.Get("ResetTheme"), Glyph = GlyphReset, Detail = L10n.Format("ResetThemeDescription0", scarlettDefault.Name),
            Invoke = () =>
            {
                if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                AskToApply(scarlettDefault);
            },
        };

        /// <summary>
        /// The line under a theme in the list (CataloguePage.NoteOf): blocked by the catalogue, else why it can't be used or
        /// didn't start, else an update from the catalogue.
        /// </summary>
        private string? ListNoteText(ThemeEntry entry)
        {
            string? own = HealthText(entry) ?? StartText(entry);
            var (block, update) = CatalogueFacts(entry);
            return CataloguePage.NoteOf(block, own != null, update) switch
            {
                ListNote.Blocked => L10n.Get("BlockedByCatalogue"),
                ListNote.Update => L10n.Format("UpdateTo0Available", update!.Version),
                _ => own,
            };
        }

        /// <summary>
        /// The selected theme isn't the one this start draws (it can't be used, or needs a newer Scarlett): Scarlett Default
        /// is on screen in its place (ActiveTheme.NotUsedAtStart), so the row doesn't say "In use".
        /// </summary>
        private static bool NotDrawn(ThemeEntry entry) =>
            ActiveTheme.NotUsedAtStart is { } notUsed && notUsed.Id == entry.Id && notUsed.Why != ThemeStartNote.FellBack;

        /// <summary>Why this start left the theme out when its files are fine: it didn't start properly twice in a row.</summary>
        private static string? StartText(ThemeEntry entry) =>
            ActiveTheme.NotUsedAtStart is { } notUsed && notUsed.Id == entry.Id && notUsed.Why == ThemeStartNote.FellBack
                ? L10n.Get("ThemeDidntStartTwice") : null;

        /// <summary>"By Ada · Publisher not verified", "By Ada · From the Scarlett catalogue", or "Official".</summary>
        private string Byline(ThemeEntry entry)
        {
            string publisher = PublisherText(entry);
            return entry.Author is { } author ? L10n.Format("ThemeBy0", author) + CataloguePage.Separator + publisher : publisher;
        }

        /// <summary>Official, from the Scarlett catalogue (the installed file is one it lists or listed), or not verified.</summary>
        private string PublisherText(ThemeEntry entry) => L10n.Get(
            entry.Listing.IsOfficial ? "OfficialTheme"
            : CatalogueIndexFor() is { } index && CataloguePage.FromCatalogue(index, InstalledOf(entry.Id)) ? "FromTheCatalogue"
            : "PublisherNotVerified");

        /// <summary>Why a theme can't be applied, or null when it can.</summary>
        private static string? HealthText(ThemeEntry entry) => HealthText(entry.Health, entry.Errors);

        /// <summary>
        /// Why a theme in this health, with this many errors, can't be applied, or null when it can: what its row says, and
        /// what Preview and Apply say when the theme turns out unusable as they load it.
        /// </summary>
        internal static string? HealthText(ThemeHealth health, int errors) => health switch
        {
            ThemeHealth.NeedsNewerScarlett => L10n.Get("NeedsANewerScarlett"),
            ThemeHealth.CantBeUsed => errors == 1 ? L10n.Get("CantBeUsedOneProblem") : L10n.Format("CantBeUsed0Problems", errors),
            _ => null,
        };

        // ── A theme's page ───────────────────────────────────────────────────

        private void OpenThemePage(string id)
        {
            if (EntryOf(id) is not { } entry) return;
            var page = new PadPanel(PanelSide.Full, L10n.Get("Themes"), entry.Name, settingsRows: true);
            FillThemePage(page, entry);
            Settings.OpenPage(page, entry.Name, entry.Description ?? Byline(entry));
            _themePage = (page, id);
        }

        /// <summary>The theme's page opened last, for <see cref="ThemePageShowing"/>.</summary>
        private (PadPanel Page, string Id)? _themePage;

        /// <summary>The ID of the theme whose page Settings shows now, or null: what a live rebuild saves to open it again.</summary>
        internal string? ThemePageShowing => _themePage is { } shown && Settings.Active?.ActivePage == shown.Page ? shown.Id : null;

        /// <summary>Opens the page of the theme with this ID inside the open Settings (a rebuilt shell putting it back).</summary>
        internal void ShowThemePage(string id) => OpenThemePage(id);

        /// <summary>The selection changed under the theme's page showing (Keep on the Keep theme prompt): its rows again, and the list's.</summary>
        internal void RefreshThemePage()
        {
            if (_themePage is { } shown && ThemePageShowing != null && EntryOf(shown.Id) is { } entry) FillThemePage(shown.Page, entry);
            Settings.Rebuild();
        }

        /// <summary>
        /// A theme's page: its version, maker and publisher, whether it can be used, then Preview and Apply (for a theme
        /// that isn't the one in use), Go back to version and Remove where they apply, then its problems, errors first.
        /// </summary>
        private void FillThemePage(PadPanel page, ThemeEntry entry)
        {
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("ThemeVersion"), Glyph = GlyphInfo, Fact = true, Value = () => entry.Listing.Version ?? "" },
            };
            if (entry.Author is { } author)
                rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "", Fact = true, Value = () => author });
            string publisher = PublisherText(entry);
            rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => publisher });
            if (entry.InUse || HealthText(entry) != null)
                rows.Add(new() { Label = L10n.Get("ThemeStatus"), Glyph = "", Fact = true,
                    Value = () => HealthText(entry) ?? L10n.Get("InUse") });

            // What the catalogue says of it: a block (with Reset theme under it for the theme in use: Scarlett never
            // switches the theme by itself), a withdrawal, and an update to its newer version.
            var (block, update) = CatalogueFacts(entry);
            switch (CataloguePage.StandingOf(block))
            {
                case CatalogueStanding.Blocked:
                    rows.Add(new() { Label = L10n.Get("BlockedByCatalogue"), Glyph = GlyphWarning, Fact = true, Detail = block!.Note });
                    if (CataloguePage.OffersReset(block, entry.InUse) && EntryOf(ThemeLoader.DefaultId) is { } scarlettDefault)
                        rows.Add(ResetRow(scarlettDefault));
                    break;
                case CatalogueStanding.Withdrawn:
                    rows.Add(new() { Label = L10n.Get("NoLongerInCatalogue"), Glyph = GlyphInfo, Fact = true });
                    break;
            }
            if (update != null)
                rows.Add(new()
                {
                    Label = L10n.Format("UpdateTo0", update.Version), Glyph = GlyphUpdate, PreviewDetail = update.Description,
                    Invoke = () => UpdateFromCatalogue(update, new PageLife(page, Settings), () =>
                    {
                        if (EntryOf(entry.Id) is { } changed) FillThemePage(page, changed);
                    }),
                });

            if (!entry.InUse)
            {
                rows.Add(new()
                {
                    Label = L10n.Get("PreviewTheme"), Glyph = GlyphPreview, Detail = L10n.Get("PreviewThemeDescription"),
                    Blocked = () => HealthText(entry),
                    // Moving to another theme during a preview: the row shows, it changes nothing.
                    ChangesNothing = true,
                    Invoke = () => Preview(entry),
                });
                rows.Add(new()
                {
                    Label = L10n.Get("ApplyTheme"), Glyph = GlyphApply,
                    Blocked = () => HealthText(entry),
                    Invoke = () =>
                    {
                        // During a preview the dialog's Apply is the way: this one would change the theme under it.
                        if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                        AskToApply(entry);
                    },
                });
            }
            if (entry.CanGoBack)
                rows.Add(new()
                {
                    Label = L10n.Format("GoBackToVersion0", entry.Listing.PreviousVersion!), Glyph = GlyphGoBack,
                    Invoke = () =>
                    {
                        if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                        AskToGoBack(entry, page);
                    },
                });
            if (entry.CanRemove)
                rows.Add(new()
                {
                    Label = L10n.Get("Remove"), Glyph = GlyphRemove,
                    Invoke = () =>
                    {
                        if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                        AskToRemove(entry, page);
                    },
                });
            else
                rows.Add(new() { Label = L10n.Get("OfficialThemeCantBeRemoved"), Glyph = GlyphInfo, Fact = true });

            AddProblems(rows, entry.Problems, 0);
            page.List.SetRows(rows);
        }

        /// <summary>
        /// A section of problems, errors first: each as the sentence the checks wrote, with the file and field under it.
        /// They can be stepped through (A does nothing), so the cursor reaches a long list.
        /// </summary>
        private static void AddProblems(List<PadRow> rows, IReadOnlyList<LayoutProblem> problems, int more)
        {
            if (problems.Count == 0) return;
            rows.Add(PadRow.Section(L10n.Get("ThemeProblems")));
            foreach (var problem in problems)
                rows.Add(new()
                {
                    Label = problem.Message, Glyph = problem.IsError ? GlyphError : GlyphWarning,
                    Detail = L10n.Format(problem.IsError ? "ThemeErrorIn0" : "ThemeWarningIn0", ThemePage.Where(problem)),
                });
            if (more > 0) rows.Add(new() { Label = L10n.Format("AndMoreProblems0", more), Glyph = "", Fact = true });
        }

        // ── Preview, apply, go back, remove ──────────────────────────────────

        /// <summary>
        /// Preview: the whole launcher in the theme, on Home, without applying it (docs/theme-packages.md, section 4).
        /// When it can't start (the shell can't be built again now, or the theme turns out unusable as it is loaded) nothing
        /// changes on screen and a toast says why.
        /// </summary>
        private void Preview(ThemeEntry entry)
        {
            if (entry.Health != ThemeHealth.Fine)
            {
                Host.ShowToast(HealthText(entry) ?? L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                return;
            }
            if (ThemePreview.Start(entry.Id) is { } why) Host.ShowToast(why, NoticeKind.Error);
        }

        /// <summary>
        /// Apply and Reset theme: notes the theme as pending, builds the shell again in it at once (decision 1), without
        /// restarting, and asks "Keep it?" (docs/theme-packages.md, section 5); only Keep selects it. Its highlight and
        /// background picks are its own (decision 3, ThemeColorPicks), the accent pick one for every theme. When the shell
        /// can't be built again now (a game starting, the menu over a game...) or the theme turns out unusable, nothing is
        /// written and a toast says why.
        /// </summary>
        private void AskToApply(ThemeEntry entry)
        {
            if (entry.Health != ThemeHealth.Fine)
            {
                Host.ShowToast(HealthText(entry) ?? L10n.Get("ThemeNotApplied"), NoticeKind.Error);
                return;
            }
            if (ThemeChange.Propose(entry.Id) is { } why) Host.ShowToast(why, NoticeKind.Error);
        }

        /// <summary>Asks, then makes the kept previous version current again; for the theme in use Scarlett restarts in it.</summary>
        private void AskToGoBack(ThemeEntry entry, PadPanel page)
        {
            string version = entry.Listing.PreviousVersion!;
            string question = L10n.Format(entry.InUse ? "GoBackToVersion0Of1InUse" : "GoBackToVersion0Of1", version, entry.Name);
            Host.Confirm(PanelSide.Full, question, L10n.Format("GoBackToVersion0", version), () =>
            {
                // The theme in use: the shell is built again in the version gone back to, once it can be.
                if (entry.InUse)
                {
                    string? why = Host.ApplyTheme(entry.Id, () =>
                    {
                        if (Store.RollBack(entry.Id) != StoreResult.Done) return L10n.Get("ThemeVersionNotChanged");
                        DebugLogger.Log($"[Themes] {entry.Id} back to {version}");
                        return null;
                    });
                    if (why != null) Host.ShowToast(why, NoticeKind.Error);
                    return;
                }
                if (Store.RollBack(entry.Id) != StoreResult.Done)
                {
                    Host.ShowToast(L10n.Get("ThemeVersionNotChanged"), NoticeKind.Error);
                    return;
                }
                DebugLogger.Log($"[Themes] {entry.Id} back to {version}");
                Host.ShowToast(L10n.Format("ThemeBackToVersion01", entry.Name, version));
                if (EntryOf(entry.Id) is { } changed) FillThemePage(page, changed);
                Settings.Rebuild();
            });
        }

        /// <summary>
        /// Asks (it can't be undone), then removes an imported theme. The theme in use gives way to Scarlett Default in the
        /// same write, and Scarlett restarts in it.
        /// </summary>
        private void AskToRemove(ThemeEntry entry, PadPanel page)
        {
            string scarlettDefault = EntryOf(ThemeLoader.DefaultId)?.Name ?? ThemeLoader.DefaultId;
            string question = entry.InUse ? L10n.Format("RemoveThemeInUseLive01", entry.Name, scarlettDefault) : L10n.Format("RemoveTheme0", entry.Name);
            Host.Confirm(PanelSide.Full, question, L10n.Get("Remove"), () =>
            {
                // The theme in use gives way to Scarlett Default in the same write: the shell is built again in it, once it can be.
                if (entry.InUse)
                {
                    string? why = Host.ApplyTheme(ThemeLoader.DefaultId, () =>
                    {
                        if (Store.Remove(entry.Id) != StoreResult.Done) return L10n.Get("ThemeNotRemoved");
                        _loads.Remove(entry.Id);
                        return null;
                    });
                    if (why != null) Host.ShowToast(why, NoticeKind.Error);
                    return;
                }
                if (Store.Remove(entry.Id) != StoreResult.Done)
                {
                    Host.ShowToast(L10n.Get("ThemeNotRemoved"), NoticeKind.Error);
                    return;
                }
                _loads.Remove(entry.Id);
                Host.ShowToast(L10n.Format("Removed0", entry.Name));
                page.Back?.Invoke();
                Settings.Rebuild();
            });
        }

        // ── Import ───────────────────────────────────────────────────────────

        /// <summary>
        /// A <c>.scarlett-theme</c> or <c>.scarlett-plugin</c> file opened from outside Scarlett (ActiveTheme.ImportRequested,
        /// through the shell): the same check and import page as one chosen in the file browser, with no browser to close
        /// afterwards. Which it is goes by its extension.
        /// </summary>
        internal void ImportFile(string path)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            if (path.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase)) CheckPluginFile(path, browser: null);
            else CheckFile(path, browser: null);
        }

        /// <summary>The file browser, filtered to theme files and opening in Downloads.</summary>
        private void Import()
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            _files.BrowseForFile(L10n.Get("ImportATheme"), L10n.Get("ChooseAThemeFile"),
                path => path.EndsWith(ThemeFileExtension, StringComparison.OrdinalIgnoreCase),
                (path, browser) => CheckFile(path, browser), downloads, L10n.Get("OpenImport"));
        }

        /// <summary>Checks the archive away from the UI thread (nothing is written), then shows what it found.</summary>
        private async void CheckFile(string path, PadPanel? browser)
        {
            if (_busy) return;
            _busy = true;
            Host.ShowToast(L10n.Get("CheckingTheTheme"), NoticeKind.Working);
            ImportPlan? plan = null;
            // Asked for while the archive is read, so the wait is one, not two.
            var blocks = BlocksForImportAsync();
            try
            {
                plan = await Task.Run(() =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return Store.Check(stream);
                });
                await blocks;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Themes] {Path.GetFileName(path)} couldn't be read: {e.Message}");
            }
            finally
            {
                _busy = false;
            }
            if (plan == null)
            {
                Host.ShowToast(L10n.Get("ThemeFileUnreadable"), NoticeKind.Error);
                return;
            }
            Host.HideToast();
            DebugLogger.Log($"[Themes] {Path.GetFileName(path)} checked: {ThemePage.OutcomeOf(plan)}, {plan.Check.Problems.Count} problems");
            // Settings closed while the file was read: nothing to show it in.
            if (Settings.Active == null) return;
            OpenImportPage(plan, Path.GetFileName(path), browser, blocks.Result);
        }

        /// <summary>The longest a hand import waits for the catalogue's blocks.</summary>
        private static readonly TimeSpan ImportBlocksWait = TimeSpan.FromSeconds(4);

        /// <summary>
        /// The catalogue's index for judging a hand import: what is held, after asking the catalogue when nothing was
        /// fetched lately (ThemeCatalogue.GetAsync, not forced), so a device that never opened Browse themes still
        /// knows the blocks. The wait is short: out of reach, or slow, the import goes on with what is held (which may
        /// be nothing). Only the public index is asked for; nothing about the file being imported is sent. Never throws.
        /// </summary>
        private static async Task<CatalogueIndex> BlocksForImportAsync()
        {
            using var limit = new System.Threading.CancellationTokenSource(ImportBlocksWait);
            try
            {
                return (await ActiveCatalogue.Service.GetAsync(refresh: false, limit.Token)).Index;
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Themes] the catalogue's blocks couldn't be asked for: {e.Message}");
                return ActiveCatalogue.Service.Current.Index;
            }
        }

        /// <summary>
        /// What the archive is: the theme's name, version and publisher, how it stands against what is installed (new, the
        /// same, another or an older version), what it changes, Install when it can be installed, and its problems (the
        /// first <see cref="ThemePage.MaxProblemsShown"/>, with a count of the rest).
        /// </summary>
        private void OpenImportPage(ImportPlan plan, string fileName, PadPanel? browser, CatalogueIndex catalogue)
        {
            var outcome = ThemePage.OutcomeOf(plan);
            string name = PackageManifest.DisplayText(plan.Name) ?? fileName;
            // An archive the catalogue blocks as broken or malicious, by its ID or its file's hash, is refused.
            var refused = CataloguePage.RefusedImport(catalogue, plan.Id, plan.Check.Files?.Hash);
            if (refused != null) DebugLogger.Log($"[Themes] {fileName} refused: blocked by the catalogue ({refused.Reason})");
            string headline = L10n.Get(refused != null ? "BlockedByCatalogue" : outcome switch
            {
                ImportOutcome.CantImport => "ThemeCantBeImported",
                ImportOutcome.NeedsNewerScarlett => "ThemeNeedsNewerScarlett",
                ImportOutcome.AlreadyInstalled => "ThemeAlreadyInstalled",
                ImportOutcome.OlderVersion => "ThemeOlderVersion",
                ImportOutcome.OtherVersion => "ThemeOtherVersion",
                _ => "ThemeReadyToInstall",
            });
            bool problem = refused != null || outcome is ImportOutcome.CantImport or ImportOutcome.NeedsNewerScarlett;

            var page = new PadPanel(PanelSide.Full, L10n.Get("ImportATheme"), name, settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = headline, Glyph = problem ? GlyphError : outcome == ImportOutcome.OlderVersion ? GlyphWarning : GlyphInfo, Fact = true,
                    Detail = refused?.Note },
            };
            if (plan.Version is { } version)
                rows.Add(new() { Label = L10n.Get("ThemeVersion"), Glyph = "", Fact = true, Value = () => version });
            if (plan.Installed is { } installed && outcome is not ImportOutcome.AlreadyInstalled)
                rows.Add(new() { Label = L10n.Get("InstalledVersion"), Glyph = "", Fact = true, Value = () => installed.Current.Version });
            if (plan.Check.Theme is { } theme && !problem)
            {
                var manifest = theme.Packages[0].Manifest;
                if (manifest.Author is { } author)
                    rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "", Fact = true, Value = () => author });
                rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => L10n.Get("PublisherNotVerified") });
                var (screens, templates, values) = ThemePage.Changes(theme);
                rows.Add(new() { Label = L10n.Get("ThemeChanges"), Glyph = "", Fact = true,
                    Value = () => L10n.Format("ThemeChanges012", screens, templates, values) });
            }
            if (plan.CanInstall && refused == null)
                rows.Add(new()
                {
                    Label = plan.Installed is { } replaced
                        ? L10n.Format("ReplaceVersion0With1", replaced.Current.Version, plan.Version ?? "")
                        : L10n.Get("InstallTheme"),
                    Glyph = GlyphImport,
                    Note = () => outcome == ImportOutcome.OlderVersion ? L10n.Get("ThemeOlderVersion") : null,
                    Invoke = () => Install(plan, name, page, browser),
                });
            var (shown, more) = ThemePage.Shown(plan.Check.Problems);
            AddProblems(rows, shown, more);
            page.List.SetRows(rows);
            Settings.OpenPage(page, name, headline);
        }

        /// <summary>Installs a checked archive away from the UI thread, then offers to apply the theme.</summary>
        private async void Install(ImportPlan plan, string name, PadPanel page, PadPanel? browser)
        {
            if (_busy || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            _busy = true;
            Host.ShowToast(L10n.Format("Installing0", name), NoticeKind.Working);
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
            finally
            {
                _busy = false;
            }
            DebugLogger.Log($"[Themes] {plan.Id} {plan.Version} install: {result}");
            switch (result)
            {
                case StoreResult.Done:
                    Host.ShowToast(L10n.Format("ThemeInstalled0", name));
                    break;
                case StoreResult.AlreadyInstalled:
                    Host.ShowToast(L10n.Get("ThemeAlreadyInstalled"));
                    return;
                case StoreResult.Stale:
                    Host.ShowToast(L10n.Get("ThemesChangedTryAgain"), NoticeKind.Error);
                    return;
                case StoreResult.Refused:
                    Host.ShowToast(L10n.Get("ThemeCantBeImported"), NoticeKind.Error);
                    return;
                default:
                    Host.ShowToast(L10n.Get("ThemeNotInstalled"), NoticeKind.Error);
                    return;
            }
            if (plan.Id is not { } id) return;
            _loads.Remove(id);
            Settings.Rebuild();
            if (Settings.Active == null || EntryOf(id) is not { } entry) return;

            // Installed: Preview, Apply or Later (or, for a new version of the theme in use, a restart into it or Later).
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Format("ThemeInstalled0", entry.Name), Glyph = GlyphApply, Fact = true },
            };
            if (!entry.InUse)
                rows.Add(new()
                {
                    Label = L10n.Get("PreviewTheme"), Glyph = GlyphPreview, Detail = L10n.Get("PreviewThemeDescription"),
                    Blocked = () => HealthText(entry),
                    // Moving to another theme during a preview: the row shows, it changes nothing.
                    ChangesNothing = true,
                    Invoke = () => Preview(entry),
                });
            rows.AddRange(new PadRow[]
            {
                new()
                {
                    Label = L10n.Get(entry.InUse ? "RestartNow" : "ApplyTheme"), Glyph = GlyphApply,
                    Blocked = () => HealthText(entry),
                    Invoke = () =>
                    {
                        if (entry.InUse) Host.ConfirmRestart(L10n.Format("RestartToUse0", entry.Name), L10n.Get("RestartNow"), App.RestartApp);
                        else AskToApply(entry);
                    },
                },
                new()
                {
                    Label = L10n.Get("Later"), Glyph = "",
                    Invoke = () =>
                    {
                        page.Back?.Invoke();
                        browser?.Back?.Invoke();
                    },
                },
            });
            page.List.SetRows(rows, 1);
        }
    }
}
