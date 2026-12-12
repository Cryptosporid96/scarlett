using Scarlett.HostApi;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// settings.category: a Settings category, built afresh by <paramref name="Build"/> on every build of Settings, for the
    /// layout (true: the hub): its name, its icon, its summary line and, for one without rows, its own page. Its rows are
    /// the settings.rows groups registered for its ID (<see cref="SettingsRowGroup{TRow}"/>). Its order hint places it in
    /// the rail; <see cref="HubOrder"/> places it among the hub's tiles when that differs. Visible for the layout.
    /// </summary>
    internal sealed record SettingsCategoryContribution<TCategory>(Func<bool, TCategory> Build)
    {
        /// <summary>Its order hint among the hub's tiles; null for the same as in the rail.</summary>
        public int? HubOrder { get; init; }
    }

    /// <summary>
    /// settings.rows: a group of rows of one Settings category (<paramref name="Category"/>, a settings.category ID), built
    /// afresh by <paramref name="Build"/> on every build of Settings, for the layout (true: the hub). Its order hint places
    /// it among the category's groups. Visible for the layout: Sleep's rows are a group of Quick Resume in the rail only.
    /// </summary>
    internal sealed record SettingsRowGroup<TRow>(string Category, Func<bool, IReadOnlyList<TRow>> Build);

    /// <summary>
    /// The Settings root's model: its categories in each layout's order (the sidebar, "rail", and the tiles, "hub"), as the
    /// registry has them (settings.category), the ones shown, and the category open, which a rebuild, a layout switch and
    /// LB / RB keep or move by ID, and a category's rows as the registry has them (settings.rows), group by group. The pages
    /// opened from the rows and how the cursor moves on screen are the view's (SettingsView). After every action,
    /// <see cref="Open"/>, <see cref="Rebuilt"/> and <see cref="Show"/> it announces each feed that changed
    /// (<see cref="SurfaceModel.FeedChanged"/>), as Home's and the Library's models do; with nothing listening nothing is noted.
    /// </summary>
    internal sealed class SettingsViewModel : SurfaceModel
    {
        /// <summary>The contribution point's ID.</summary>
        public const string PointId = "settings.category";

        /// <summary>The contribution point of the categories' rows.</summary>
        public const string RowsPointId = "settings.rows";

        // Data feeds
        public const string LayoutFeed = "settings.layout", CategoriesFeed = "settings.categories", CategoryFeed = "settings.category";

        // Actions
        public const string SelectCategory = "settings.category.select", PreviousCategory = "settings.category.previous",
            NextCategory = "settings.category.next";

        // The categories' IDs: stable (not localized), shared by both layouts. A rebuild finds the open category by them.
        public const string HomeId = "home", PerformanceId = "performance", InGameId = "inGame", OverlayId = "overlay",
            QuickResumeId = "quickResume", SleepId = "sleep", LibraryId = "library", StorageId = "storage", AccountsId = "accounts",
            ControllerId = "controller", DesktopControlsId = "desktopControlsSettings", SystemId = "system", ConnectionsId = "connections",
            UpdatesId = "updates", AppearanceId = "appearance", PluginsId = "plugins";

        public SettingsViewModel()
        {
            AddFeed(LayoutFeed, () => SettingsPlaces.Layout(Hub));
            AddFeed(CategoriesFeed, () => Categories);
            AddFeed(CategoryFeed, () => Selected);

            AddAction(SelectCategory, arg => arg is string id && Move(IndexOf(Categories, id)));
            AddAction(PreviousCategory, _ => Move(Neighbour(-1)));
            AddAction(NextCategory, _ => Move(Neighbour(+1)));
        }

        /// <summary>Settings is shown as tiles (the hub) rather than the sidebar (the rail).</summary>
        public bool Hub { get; private set; }

        /// <summary>The categories shown, in order: the layout's, without those with nothing to show (no rows, no page of their own).</summary>
        public IReadOnlyList<string> Categories { get; private set; } = Array.Empty<string>();

        /// <summary>The category open (on the hub, the tile last opened, or the first), or null before Settings is built.</summary>
        public string? Selected { get; private set; }

        /// <summary>The open category's place among <see cref="Categories"/>, or -1.</summary>
        public int SelectedIndex => Selected == null ? -1 : IndexOf(Categories, Selected);

        /// <summary>The logical ID of the category open, so a theme swap can put Settings back there. Null before it's built.</summary>
        public string? FocusId => Selected == null ? null : "settings." + Selected;

        /// <summary>The view goes to the category at this place (an action moved the selection).</summary>
        public Action<int>? Moved { get; set; }

        /// <summary>
        /// The categories registered for a layout, in its order: the rail goes by their order hints, the hub by their hub order
        /// where they have one (equal hints keep the registry's order). The view leaves out those with nothing to show.
        /// </summary>
        public static IReadOnlyList<Contribution<SettingsCategoryContribution<TCategory>, bool>> Order<TCategory>(
            ContributionRegistry registry, ContributionPoint<SettingsCategoryContribution<TCategory>, bool> point, bool hub)
        {
            var shown = registry.Visible(point, hub);
            return hub ? shown.OrderBy(c => c.Value.HubOrder ?? c.Order).ToArray() : shown;
        }

        /// <summary>
        /// A category's rows for a layout: those of every group registered for it that shows in the layout, one group after
        /// the other by their order hints (equal hints keep the registry's order). A group that can't be built is logged and
        /// left out, so one group can't take Settings down with it.
        /// </summary>
        public static IReadOnlyList<TRow> Rows<TRow>(ContributionRegistry registry,
            ContributionPoint<SettingsRowGroup<TRow>, bool> point, string category, bool hub)
        {
            var rows = new List<TRow>();
            foreach (var group in registry.Visible(point, hub))
            {
                if (group.Value.Category != category) continue;
                try { rows.AddRange(group.Value.Build(hub)); }
                catch (Exception ex) { DebugLogger.Log($"[Settings] {group.Owner}'s rows {group.Id} failed: {ex}"); }
            }
            return rows;
        }

        /// <summary>Where a category of the other layout is in this one: Sleep is a section of Quick Resume in the rail.</summary>
        public static string? InLayout(string? id, bool hub) => !hub && id == SleepId ? QuickResumeId : id;

        /// <summary>
        /// Settings is built in a layout with these categories shown, at <paramref name="startId"/> and
        /// <paramref name="startRow"/> (the other layout's place) or at the top: the category holding that row (the one with
        /// that ID first), else the one with that ID, else the first. Returns the place it opens at.
        /// </summary>
        /// <param name="holds">The category at a place has a row of that label (not a section header).</param>
        public int Open(bool hub, IReadOnlyList<string> shown, string? startId, string? startRow, Func<int, string, bool> holds)
        {
            var before = Note();
            Hub = hub;
            Categories = shown;
            int first = StartIndex(shown, startId, startRow, holds);
            Selected = first < shown.Count ? shown[first] : null;
            Tell(before);
            return first;
        }

        private static int StartIndex(IReadOnlyList<string> shown, string? startId, string? startRow, Func<int, string, bool> holds)
        {
            if (startRow is { } row)
            {
                for (int i = 0; i < shown.Count; i++)
                    if (shown[i] == startId && holds(i, row)) return i;
                for (int i = 0; i < shown.Count; i++)
                    if (holds(i, row)) return i;
            }
            return Math.Max(0, startId == null ? -1 : IndexOf(shown, startId));
        }

        /// <summary>
        /// The categories were built again (rows that come and go with the device profile or power control, categories that
        /// become empty or not). The open one stays, by ID; when it's gone, the one now at its place (or the last) opens.
        /// Returns that place, and whether the open category is still there.
        /// </summary>
        public (int Index, bool Kept) Rebuilt(IReadOnlyList<string> shown)
        {
            var before = Note();
            int old = Math.Max(0, SelectedIndex);
            int index = Selected == null ? -1 : IndexOf(shown, Selected);
            bool kept = index >= 0;
            if (!kept) index = Math.Min(old, shown.Count - 1);
            Categories = shown;
            Selected = index >= 0 ? shown[index] : null;
            Tell(before);
            return (index, kept);
        }

        /// <summary>The view shows the category at this place.</summary>
        public void Show(int index)
        {
            if (index < 0 || index >= Categories.Count) return;
            var before = Note();
            Selected = Categories[index];
            Tell(before);
        }

        /// <summary>The place LB (-1) or RB (+1) goes to: the category before or after the open one, round from the ends.</summary>
        private int Neighbour(int step)
        {
            int count = Categories.Count;
            return count == 0 ? -1 : (Math.Max(0, SelectedIndex) + step + count) % count;
        }

        private bool Move(int index)
        {
            if (index < 0 || index >= Categories.Count) return false;
            var before = Note();
            Selected = Categories[index];
            Moved?.Invoke(index);
            Tell(before);
            return true;
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values before a change, to compare with after it; null when nothing listens, so nothing is noted.</summary>
        private sealed record Values(bool Hub, IReadOnlyList<string> Categories, string? Selected);

        private Values? Note() => HasFeedListeners ? new Values(Hub, Categories, Selected) : null;

        /// <summary>Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent.</summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            if (before.Hub != Hub) Announce(LayoutFeed);
            if (!before.Categories.SequenceEqual(Categories)) Announce(CategoriesFeed);
            if (before.Selected != Selected) Announce(CategoryFeed);
        }

        private static int IndexOf(IReadOnlyList<string> ids, string id)
        {
            for (int i = 0; i < ids.Count; i++)
                if (ids[i] == id) return i;
            return -1;
        }
    }
}
