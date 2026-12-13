using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Plugins;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Plugins (docs/plugins.md): each installed plugin with whether it is on, Import a plugin,
    /// and a page for each plugin with what it may do, the sites it reaches, its last error and the time it used this
    /// session, Turn on / off, Go back to version and Remove; and, while a plugin that added one runs, Open settings, its
    /// own page drawn from its rows. Turning a plugin on shows the approval page first; the approval is kept against the
    /// version's hash (PluginStore). Every change goes through the session's <see cref="PluginHost"/>, which starts and
    /// stops the plugin with it.
    /// </summary>
    internal sealed partial class ExtensionsSettingsRows
    {
        private const string GlyphPlugin = "", GlyphOn = "", GlyphOff = "", GlyphPermission = "", GlyphSite = "",
            GlyphTime = "";

        private readonly PluginHost _plugins;

        /// <summary>The plugin's page opened last, kept up to date while it shows.</summary>
        private (PadPanel Page, string Id)? _pluginPage;

        /// <summary>A plugin's own Settings page while it shows: its panel and the rows it is drawn from.</summary>
        private (PadPanel Panel, QuickAccessTab Rows)? _ownPage;

        /// <summary>Where the plugin page shown has its Turn on / Turn off row, so a refill can keep the focus on it.</summary>
        private int _pluginToggleAt = -1;

        private void RegisterPlugins()
        {
            AddRows("plugins.list", SettingsViewModel.PluginsId, 0, PluginRows);
            Host.Lifetime.On(() => _plugins.Changed += OnPluginsChanged, () => _plugins.Changed -= OnPluginsChanged, "PluginHost.Changed");
        }

        /// <summary>A plugin started, stopped or broke a limit: what shows of it is drawn again.</summary>
        private void OnPluginsChanged()
        {
            if (Settings.Active == null) return;
            // A plugin's own page goes with the plugin: turned off, removed, updated or struck out.
            if (_ownPage is { } own && Settings.Active.ActivePage == own.Panel && _plugins.Page(own.Rows.Head.PluginId) != own.Rows)
                own.Panel.Back?.Invoke();
            if (_pluginPage is { } shown && Settings.Active.ActivePage == shown.Page)
            {
                if (_plugins.Store.Find(shown.Id) is { } plugin) FillPluginPage(shown.Page, plugin, KeepFocus(shown.Page));
                else shown.Page.Back?.Invoke();
            }
            Settings.Refresh();
        }

        /// <summary>The plugins and Import a plugin (plugins.list), with no heading: the category is Plugins.</summary>
        private PadRow[] PluginRows()
        {
            var rows = new List<PadRow>();
            foreach (var plugin in _plugins.Store.List())
            {
                string id = plugin.Id;
                rows.Add(new PadRow
                {
                    Label = plugin.Name, Glyph = GlyphPlugin, OpensPage = true,
                    Value = () => _plugins.Store.Find(id) is { } p ? ShortState(p) : "",
                    Detail = plugin.Current.Version,
                    Note = () => _plugins.Store.Find(id) is { } p ? Trouble(p) : null,
                    Invoke = () => OpenPluginPage(id),
                });
            }
            rows.Add(new PadRow
            {
                Label = L10n.Get("ImportAPlugin"), Glyph = GlyphImport, OpensPage = true, Detail = L10n.Get("ImportAPluginDescription"),
                Invoke = ImportPlugin,
            });
            return rows.ToArray();
        }

        /// <summary>"On" or "Off", as the list shows it.</summary>
        private static string ShortState(InstalledPlugin plugin) => L10n.Get(plugin.Enabled ? "PluginOn" : "PluginOff");

        /// <summary>Why a plugin that should run doesn't, or why it went off by itself; null when nothing is wrong.</summary>
        private string? Trouble(InstalledPlugin plugin)
        {
            if (plugin.OffReason == PluginOffReason.Limits) return L10n.Get("PluginTurnedOffLimits");
            if (!plugin.Enabled) return null;
            if (!PluginHost.CanRun) return L10n.Get("PluginOffInSafeMode");
            if (!plugin.Current.Approved) return L10n.Get("PluginWaitingForApproval");
            if (!_plugins.IsRunning(plugin.Id) && _plugins.Account(plugin.Id)?.LastError != null) return L10n.Get("PluginNotRunning");
            return null;
        }

        /// <summary>A plugin's whole state, as its page shows it.</summary>
        private string State(InstalledPlugin plugin) => Trouble(plugin) ?? L10n.Get(plugin.Enabled ? "PluginOn" : "PluginOff");

        // ── A plugin's page ──────────────────────────────────────────────────

        private void OpenPluginPage(string id, PluginPageFocus focus = PluginPageFocus.Top)
        {
            if (_plugins.Store.Find(id) is not { } plugin) return;
            var page = new PadPanel(PanelSide.Full, L10n.Get("Plugins"), plugin.Name, settingsRows: true);
            FillPluginPage(page, plugin, focus);
            Settings.OpenPage(page, plugin.Name, _plugins.Store.Manifest(id)?.Description);
            _pluginPage = (page, id);
        }

        /// <summary>
        /// A plugin's page: its version, maker and publisher, its state, Turn on / off, what it may do and where it reaches,
        /// its last error and the time it used, then Go back to version and Remove.
        /// </summary>
        private void FillPluginPage(PadPanel page, InstalledPlugin plugin, PluginPageFocus focus = PluginPageFocus.Top)
        {
            int was = page.List.Index;
            string id = plugin.Id;
            var manifest = _plugins.Store.Manifest(id);
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("ThemeVersion"), Glyph = GlyphInfo, Fact = true, Value = () => plugin.Current.Version },
            };
            if (manifest?.Author is { } author)
                rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "", Fact = true, Value = () => author });
            rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => L10n.Get("PublisherNotVerified") });
            rows.Add(new() { Label = L10n.Get("ThemeStatus"), Glyph = "", Fact = true,
                Value = () => _plugins.Store.Find(id) is { } p ? State(p) : "" });

            // Its own page, while it runs: the plugin adds it as it starts.
            if (_plugins.Page(id) is { } own)
                rows.Add(new()
                {
                    Label = L10n.Get("PluginOpenSettings"), Glyph = own.Head.Glyph, OpensPage = true, Detail = own.Head.Title,
                    Invoke = () => OpenOwnPage(id),
                });
            int toggleAt = rows.Count;
            if (plugin.Enabled && plugin.Current.Approved)
                rows.Add(new() { Label = L10n.Get("PluginTurnOff"), Glyph = GlyphOff, Invoke = () => TurnOff(id) });
            else
                rows.Add(new()
                {
                    Label = L10n.Get("PluginTurnOn"), Glyph = GlyphOn, Detail = L10n.Get("PluginTurnOnDetail"),
                    Blocked = () => manifest == null ? L10n.Get("PluginCantBeRead") : null,
                    Invoke = () => OpenApprovalPage(id),
                });

            if (manifest != null) AddAccess(rows, manifest);

            rows.Add(PadRow.Section(L10n.Get("PluginThisSession")));
            rows.Add(new() { Label = L10n.Get("PluginLastError"), Glyph = GlyphWarning, Fact = true,
                Value = () => _plugins.Account(id)?.LastError ?? L10n.Get("PluginNoErrors") });
            rows.Add(new() { Label = L10n.Get("PluginTimeUsed"), Glyph = GlyphTime, Fact = true,
                Value = () => L10n.Format("PluginSeconds0", (_plugins.Account(id)?.TimeUsed ?? TimeSpan.Zero).TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)) });

            if (plugin.Previous is { } previous)
                rows.Add(new()
                {
                    Label = L10n.Format("GoBackToVersion0", previous.Version), Glyph = GlyphGoBack,
                    Invoke = () => AskToGoBack(plugin, previous.Version),
                });
            rows.Add(new() { Label = L10n.Get("Remove"), Glyph = GlyphRemove, Invoke = () => AskToRemove(plugin, page) });
            _pluginToggleAt = toggleAt;
            page.List.SetRows(rows, focus switch
            {
                PluginPageFocus.Toggle => toggleAt,
                PluginPageFocus.Same => Math.Clamp(was, 0, rows.Count - 1),
                _ => 0,
            });
        }

        /// <summary>What a plugin may do, each permission in words, and the sites it reaches (or that it reaches none).</summary>
        private static void AddAccess(List<PadRow> rows, PluginManifest manifest)
        {
            rows.Add(PadRow.Section(L10n.Get("PluginPermissions")));
            if (manifest.Permissions.Count == 0)
                rows.Add(new() { Label = L10n.Get("PluginNoPermissions"), Glyph = GlyphPermission, Fact = true });
            foreach (var permission in manifest.Permissions)
                rows.Add(new() { Label = PermissionText(permission), Glyph = GlyphPermission, Detail = permission, Fact = true });
            rows.Add(PadRow.Section(L10n.Get("PluginNetwork")));
            if (manifest.Network.Count == 0)
                rows.Add(new() { Label = L10n.Get("PluginNoNetwork"), Glyph = GlyphSite, Fact = true });
            foreach (var site in manifest.Network)
                rows.Add(new() { Label = site, Glyph = GlyphSite, Detail = L10n.Get(site.StartsWith("*.", StringComparison.Ordinal) ? "PluginSiteAndBelow" : "PluginSiteDetail"), Fact = true });
        }

        /// <summary>A permission in words. Only the ones open now can be installed, so only they are worded.</summary>
        private static string PermissionText(string permission) => permission switch
        {
            PluginPermissions.LibraryRead => L10n.Get("PermissionLibraryRead"),
            PluginPermissions.QuickAccessTab => L10n.Get("PermissionQuickAccessTab"),
            PluginPermissions.SettingsPage => L10n.Get("PermissionSettingsPage"),
            PluginPermissions.GameAction => L10n.Get("PermissionGameAction"),
            PluginPermissions.HomeShelf => L10n.Get("PermissionHomeShelf"),
            PluginPermissions.LibraryCollection => L10n.Get("PermissionLibraryCollection"),
            _ => permission,
        };

        // ── A plugin's own page ──────────────────────────────────────────────

        /// <summary>
        /// The plugin's own page (settings.page), drawn with Settings' own rows from the rows it last gave, or "Loading"
        /// the first time: opening never waits on the plugin, which is asked for fresh rows as the page comes on and after
        /// each action or change. Values change in place; rows of another shape draw the page again.
        /// </summary>
        private void OpenOwnPage(string id)
        {
            if (_plugins.Page(id) is not { } rows || _plugins.Store.Find(id) is not { } plugin) return;
            var panel = new PadPanel(PanelSide.Full, plugin.Name, rows.Head.Title, settingsRows: true);
            panel.List.SetRows(OwnRows(rows));
            void OnRows(bool reshaped)
            {
                if (_ownPage?.Panel != panel) return;
                if (!reshaped)
                {
                    panel.List.RefreshValues();
                    return;
                }
                int focus = panel.List.Index;
                panel.List.SetRows(OwnRows(rows), Math.Max(0, focus));
            }
            void OnClosed()
            {
                if (_ownPage?.Panel != panel) return;
                _ownPage = null;
                panel.Closed -= OnClosed;
                rows.Changed -= OnRows;
                rows.Shown(false);
            }
            rows.Changed += OnRows;
            panel.Closed += OnClosed;
            _ownPage = (panel, rows);
            Settings.OpenPage(panel, rows.Head.Title, plugin.Name);
            rows.Shown(true);
        }

        /// <summary>
        /// The plugin's rows as Settings draws them: a heading as a section, a text or a value as a fact, a toggle as a
        /// switch, a choice as a picker, a slider as a stepper with its bar, a button as an action. Each reads the row's
        /// value as the plugin last gave it, by its place (a change of shape draws the page again).
        /// </summary>
        private static List<PadRow> OwnRows(QuickAccessTab page)
        {
            var list = new List<PadRow>();
            var rows = page.Rows;
            if (rows == null || rows.Count == 0)
            {
                list.Add(new() { Label = L10n.Get(rows == null ? "PluginTabLoading" : "PluginTabEmpty"), Fact = true });
                return list;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int at = i;
                PluginRow Now() => page.Rows is { } now && at < now.Count ? now[at] : rows[at];
                var r = rows[i];
                string rowId = r.Id ?? "";
                list.Add(r.Type switch
                {
                    PluginRowType.Heading => PadRow.Section(r.Text!),
                    PluginRowType.Text => new PadRow { Label = r.Text!, Fact = true },
                    PluginRowType.Value => new PadRow { Label = r.Label!, Fact = true, Value = () => Now().Text ?? "" },
                    PluginRowType.Toggle => new PadRow
                    {
                        Label = r.Label!, Detail = r.Detail, IsOn = () => Now().IsOn,
                        Adjust = _ => { if (!Held()) page.Change(rowId, Now().IsOn ? 0 : 1); },
                    },
                    PluginRowType.Choice => new PadRow
                    {
                        Label = r.Label!, Detail = r.Detail, Options = r.Options, Selected = () => (int)Now().Number,
                        Choose = index => { if (!Held()) page.Change(rowId, index); },
                    },
                    PluginRowType.Slider => new PadRow
                    {
                        Label = r.Label!, Detail = r.Detail, Stepper = true, Value = () => Scarlett.Plugins.PluginRows.Format(Now()),
                        Adjust = dir => { if (!Held()) page.Change(rowId, Now().Number + dir * r.Step); },
                        Fraction = () => r.Max > r.Min ? (Now().Number - r.Min) / (r.Max - r.Min) : 0,
                    },
                    _ => new PadRow { Label = r.Label!, Detail = r.Detail, Invoke = () => { if (!Held()) page.Press(rowId); } },
                });
            }
            return list;

            // A theme preview holds back every change: the plugin's onChange and onAction aren't called.
            static bool Held() => ThemePreview.Holds(PreviewGate.SaveSetting);
        }

        // ── Turning on: the approval page ────────────────────────────────────

        /// <summary>
        /// What the plugin may do and where it reaches, then Approve and turn on. The approval is for the version shown: if
        /// another is installed while the page is up, approving is refused and the page asks again.
        /// </summary>
        private void OpenApprovalPage(string id)
        {
            if (_plugins.Store.Find(id) is not { } plugin || _plugins.Store.Manifest(id) is not { } manifest) return;
            string hash = plugin.Current.Hash;
            // Approved before (turned off by the player, or by its limits): on again without asking again.
            if (plugin.Current.Approved)
            {
                TurnOn(id, hash, null);
                return;
            }
            string title = L10n.Format("PluginApproveTitle0", plugin.Name);
            var page = new PadPanel(PanelSide.Full, L10n.Get("Plugins"), title, settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Format("PluginApproveDetail0", plugin.Name), Glyph = GlyphInfo, Fact = true },
                new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => L10n.Get("PublisherNotVerified") },
            };
            AddAccess(rows, manifest);
            rows.Add(new() { Label = L10n.Get("PluginApprove"), Glyph = GlyphOn, Invoke = () => TurnOn(id, hash, page) });
            rows.Add(new() { Label = L10n.Get("Later"), Glyph = "", Invoke = () => page.Back?.Invoke() });
            page.List.SetRows(rows, rows.Count - 2);
            Settings.OpenPage(page, title, L10n.Get("PluginApproveNote"));
        }

        private void TurnOn(string id, string hash, PadPanel? approval)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var result = _plugins.Approve(id, hash);
            if (result == StoreResult.Stale)
            {
                Host.ShowToast(L10n.Get("PluginsChangedTryAgain"), NoticeKind.Error);
                approval?.Back?.Invoke();
                return;
            }
            if (result != StoreResult.Done)
            {
                Host.ShowToast(L10n.Get("PluginNotChanged"), NoticeKind.Error);
                return;
            }
            DebugLogger.Log($"[Plugins] {id} approved and turned on");
            approval?.Back?.Invoke();
            RefreshPluginPage(id);
        }

        private void TurnOff(string id)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            if (_plugins.Disable(id) != StoreResult.Done) Host.ShowToast(L10n.Get("PluginNotChanged"), NoticeKind.Error);
            else DebugLogger.Log($"[Plugins] {id} turned off");
            RefreshPluginPage(id);
        }

        private void RefreshPluginPage(string id)
        {
            if (_pluginPage is { } shown && shown.Id == id && _plugins.Store.Find(id) is { } plugin) FillPluginPage(shown.Page, plugin, PluginPageFocus.Toggle);
            Settings.Rebuild();
        }

        // ── Go back, remove ──────────────────────────────────────────────────

        private void AskToGoBack(InstalledPlugin plugin, string version)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            Host.Confirm(PanelSide.Full, L10n.Format("GoBackToPluginVersion0Of1", version, plugin.Name), L10n.Format("GoBackToVersion0", version), () =>
            {
                if (_plugins.RollBack(plugin.Id) != StoreResult.Done)
                {
                    Host.ShowToast(L10n.Get("PluginNotChanged"), NoticeKind.Error);
                    return;
                }
                DebugLogger.Log($"[Plugins] {plugin.Id} back to {version}");
                Host.ShowToast(L10n.Format("ThemeBackToVersion01", plugin.Name, version));
                RefreshPluginPage(plugin.Id);
            });
        }

        private void AskToRemove(InstalledPlugin plugin, PadPanel page)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            Host.Confirm(PanelSide.Full, L10n.Format("RemovePlugin0", plugin.Name), L10n.Get("Remove"), () =>
            {
                if (_plugins.Remove(plugin.Id) != StoreResult.Done)
                {
                    Host.ShowToast(L10n.Get("PluginNotChanged"), NoticeKind.Error);
                    return;
                }
                Host.ShowToast(L10n.Format("Removed0", plugin.Name));
                page.Back?.Invoke();
                Settings.Rebuild();
            });
        }

        // ── Import ───────────────────────────────────────────────────────────

        /// <summary>The file browser, filtered to plugin files and opening in Downloads.</summary>
        private void ImportPlugin()
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            _files.BrowseForFile(L10n.Get("ImportAPlugin"), L10n.Get("ChooseAPluginFile"),
                path => path.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase),
                (path, browser) => CheckPluginFile(path, browser), downloads, L10n.Get("OpenImport"));
        }

        /// <summary>Checks the archive away from the UI thread (nothing is written), then shows what it found.</summary>
        private async void CheckPluginFile(string path, PadPanel? browser)
        {
            if (_busy) return;
            _busy = true;
            Host.ShowToast(L10n.Get("CheckingThePlugin"), NoticeKind.Working);
            PluginImportPlan? plan = null;
            try
            {
                plan = await Task.Run(() =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return _plugins.Store.Check(stream);
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Plugins] {Path.GetFileName(path)} couldn't be read: {e.Message}");
            }
            finally
            {
                _busy = false;
            }
            if (plan == null)
            {
                Host.ShowToast(L10n.Get("PluginFileUnreadable"), NoticeKind.Error);
                return;
            }
            Host.HideToast();
            DebugLogger.Log($"[Plugins] {Path.GetFileName(path)} checked: {plan.Kind}, {plan.Check.Problems.Count} problems");
            if (Settings.Active == null) return;
            OpenPluginImportPage(plan, Path.GetFileName(path), browser);
        }

        /// <summary>
        /// What the archive is: name, version and publisher, how it stands against what is installed, what it may do and
        /// where it reaches (and what an update adds), Install when it can be installed, and its problems.
        /// </summary>
        private void OpenPluginImportPage(PluginImportPlan plan, string fileName, PadPanel? browser)
        {
            bool newer = plan.Check.NeedsNewerScarlett;
            bool cant = plan.Check.HasErrors;
            string headline = L10n.Get(newer ? "PluginNeedsNewerScarlett"
                : cant ? "PluginCantBeImported"
                : plan.Kind == ImportKind.SameArchive ? "PluginAlreadyInstalled"
                : plan.IsOlder ? "PluginOlderVersion"
                : plan.Kind == ImportKind.OtherVersion ? "PluginOtherVersion"
                : "PluginReadyToInstall");
            string name = plan.Manifest?.Name ?? fileName;

            var page = new PadPanel(PanelSide.Full, L10n.Get("ImportAPlugin"), name, settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = headline, Glyph = cant ? GlyphError : plan.IsOlder ? GlyphWarning : GlyphInfo, Fact = true },
            };
            if (plan.Manifest is { } manifest)
            {
                rows.Add(new() { Label = L10n.Get("ThemeVersion"), Glyph = "", Fact = true, Value = () => manifest.Version });
                if (plan.Installed is { } installed && plan.Kind != ImportKind.SameArchive)
                    rows.Add(new() { Label = L10n.Get("InstalledVersion"), Glyph = "", Fact = true, Value = () => installed.Current.Version });
                if (manifest.Author is { } author)
                    rows.Add(new() { Label = L10n.Get("ThemeAuthor"), Glyph = "", Fact = true, Value = () => author });
                rows.Add(new() { Label = L10n.Get("ThemePublisher"), Glyph = "", Fact = true, Value = () => L10n.Get("PublisherNotVerified") });
                if (plan.Installed != null && (plan.NewPermissions.Count > 0 || plan.NewSites.Count > 0))
                    rows.Add(new()
                    {
                        Label = L10n.Format("PluginAsksForMore0", string.Join(", ", plan.NewPermissions.Select(PermissionText).Concat(plan.NewSites))),
                        Glyph = GlyphWarning, Fact = true,
                    });
                AddAccess(rows, manifest);
            }
            if (plan.CanInstall)
                rows.Add(new()
                {
                    Label = plan.Installed is { } replaced
                        ? L10n.Format("ReplaceVersion0With1", replaced.Current.Version, plan.Manifest!.Version)
                        : L10n.Get("InstallPlugin"),
                    Glyph = GlyphImport,
                    Detail = L10n.Get(plan.Installed is { Enabled: true } ? "PluginUpdateNeedsApproval" : "PluginComesInOff"),
                    Invoke = () => InstallPlugin(plan, name, page),
                });
            var (shown, more) = ThemePage.Shown(plan.Check.Problems);
            AddProblems(rows, shown, more);
            page.List.SetRows(rows);
            Settings.OpenPage(page, name, headline);
        }

        /// <summary>Installs a checked archive, then opens its page in the import page's place, on Turn on.</summary>
        private async void InstallPlugin(PluginImportPlan plan, string name, PadPanel page)
        {
            if (_busy || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            _busy = true;
            Host.ShowToast(L10n.Format("Installing0", name), NoticeKind.Working);
            StoreResult result;
            try
            {
                result = await _plugins.InstallAsync(plan);
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Plugins] install failed: {e}");
                result = StoreResult.Failed;
            }
            finally
            {
                _busy = false;
            }
            DebugLogger.Log($"[Plugins] {plan.Manifest?.Id} {plan.Manifest?.Version} install: {result}");
            switch (result)
            {
                case StoreResult.Done:
                    Host.ShowToast(L10n.Format("PluginInstalled0", name));
                    break;
                case StoreResult.AlreadyInstalled:
                    Host.ShowToast(L10n.Get("PluginAlreadyInstalled"));
                    return;
                case StoreResult.Stale:
                    Host.ShowToast(L10n.Get("PluginsChangedTryAgain"), NoticeKind.Error);
                    return;
                case StoreResult.Refused:
                    Host.ShowToast(L10n.Get("PluginCantBeImported"), NoticeKind.Error);
                    return;
                default:
                    Host.ShowToast(L10n.Get("PluginNotInstalled"), NoticeKind.Error);
                    return;
            }
            Settings.Rebuild();
            if (Settings.Active?.ActivePage != page || plan.Manifest?.Id is not { } id) return;

            // Installed, off (or, for an update, waiting for approval): the plugin's own page takes the import page's place,
            // on its Turn on, so turning it on (or off, or removing it) shows there as on the page opened from the list.
            page.Back?.Invoke();
            OpenPluginPage(id, PluginPageFocus.Toggle);
        }

        /// <summary>Where a plugin's page puts the focus when its rows are filled again.</summary>
        private enum PluginPageFocus { Top, Toggle, Same }

        /// <summary>A refill while the player is on the page: on Turn on / off if they were there, else on the same row.</summary>
        private PluginPageFocus KeepFocus(PadPanel page) => page.List.Index == _pluginToggleAt ? PluginPageFocus.Toggle : PluginPageFocus.Same;
    }
}
