using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// The background check of the theme catalogue, beside the drivers' (ShellPage.AnnounceUpdateAsync): with an imported
    /// theme installed it asks the catalogue (at most every few hours, ThemeCatalogue.GetAsync) and says, once each, that
    /// an update is waiting in Settings → Appearance (when update messages are on) and that the theme in use was blocked
    /// (always). Nothing is installed or switched by itself. The decisions are <see cref="CatalogueNotices"/>'. UI thread.
    /// </summary>
    internal static class CatalogueAnnouncer
    {
        private static bool _running;

        /// <summary>How many imported themes have an update in the catalogue, by the last look: the dot on Settings counts them.</summary>
        public static int UpdatesWaiting { get; private set; }

        /// <param name="toast">Says one line.</param>
        /// <param name="counted">Called once <see cref="UpdatesWaiting"/> has been counted again (the dot follows).</param>
        public static async Task AnnounceAsync(Action<string, NoticeKind> toast, Action counted)
        {
            // The saved copy is read into memory now, away from this thread, so Browse themes and the Themes rows have it
            // without waiting (no request is made for it).
            _ = ActiveCatalogue.Service.LoadAsync();
            if (_running || !CatalogueNotices.ChecksInBackground(ActiveTheme.Store.Index)) return;
            _running = true;
            try
            {
                var snapshot = await ActiveCatalogue.Service.GetAsync(refresh: false);
                // Back on the UI thread.
                var store = ActiveTheme.Store;
                var settings = SettingsStore.Data;
                var notices = CatalogueNotices.Decide(snapshot.Index, store.Index, store.SelectedId, ActiveCatalogue.Scarlett,
                    settings.ThemeNoticesAnnounced, settings.UpdateNotify);
                UpdatesWaiting = notices.Waiting;
                counted();
                if (notices.Announced.Count == 0) return;
                settings.ThemeNoticesAnnounced = CatalogueNotices.Remember(settings.ThemeNoticesAnnounced, notices.Announced);
                SettingsStore.Save();
                if (!notices.SaysAnything) return;
                var lines = new List<string>();
                if (notices.Blocked is { } blocked) lines.Add(L10n.Format("ThemeBlockedNotice0", NameOf(blocked)));
                if (notices.Updates.Count == 1)
                    lines.Add(L10n.Format("ThemeUpdateAvailable01", NameOf(notices.Updates[0].Installed), notices.Updates[0].Entry.Version));
                else if (notices.Updates.Count > 1)
                    lines.Add(L10n.Format("ThemeUpdatesAvailable0", notices.Updates.Count));
                toast(string.Join(" ", lines), notices.Blocked != null ? NoticeKind.Error : NoticeKind.Info);
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Catalogue] background check failed: {e.Message}");
            }
            finally
            {
                _running = false;
            }
        }

        /// <summary>Counts the waiting updates again from the index held now (a theme was just installed or updated).</summary>
        public static void Recount()
        {
            var store = ActiveTheme.Store;
            UpdatesWaiting = !CatalogueNotices.ChecksInBackground(store.Index) ? 0
                : CatalogueNotices.Decide(ActiveCatalogue.Service.Current.Index, store.Index, store.SelectedId, ActiveCatalogue.Scarlett,
                    Array.Empty<string>(), updateNotify: false).Waiting;
        }

        private static string NameOf(InstalledTheme theme) => PackageManifest.DisplayText(theme.Name) ?? theme.Id;
    }
}
