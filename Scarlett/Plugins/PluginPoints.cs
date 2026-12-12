using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Plugins
{
    /// <summary>
    /// A row a plugin adds to ≡ Options (<c>game.action</c>): its ID in the plugin, its label and line under it, and the
    /// stores whose games get it (every store when empty).
    /// </summary>
    /// <param name="Sources">GameInfo source names (<c>steam</c>, <c>xbox</c>, …); empty for every store.</param>
    internal sealed record PluginActionHead(string PluginId, string ActionId, string Label, string? Detail, IReadOnlyList<string> Sources)
    {
        /// <summary>Its ID on the contribution point: the plugin's ID and the action's, unique across plugins.</summary>
        public string Key => PluginId + "/" + ActionId;

        /// <summary>Whether a game from this store (a GameInfo source name) gets the row.</summary>
        public bool Applies(string source) => Sources.Count == 0 || Sources.Contains(source);
    }

    /// <summary>What a plugin's list of games is drawn as: a shelf on Home, or a collection in the Library.</summary>
    internal enum PluginListKind { Shelf, Collection }

    /// <summary>A plugin's shelf or collection as Scarlett names it: its kind, its ID in the plugin and its title.</summary>
    internal sealed record PluginListHead(string PluginId, PluginListKind Kind, string ListId, string Title)
    {
        /// <summary>Its ID on the contribution point: the plugin's ID and the list's, unique across plugins.</summary>
        public string Key => PluginId + "/" + ListId;

        /// <summary>The most games it holds: a shelf's or a collection's limit.</summary>
        public int MaxGames => Kind == PluginListKind.Shelf ? PluginLimits.ShelfGames : PluginLimits.CollectionGames;
    }

    /// <summary>What a shelf or collection asks of the plugin behind it. Queued to the plugin's own thread; returns at once.</summary>
    internal interface IPluginListCalls
    {
        /// <summary>The screen that shows the list came on: Scarlett would like a fresh one, without waiting for it.</summary>
        void ListShown(PluginListKind kind, string listId);
    }

    /// <summary>What a ≡ Options row asks of the plugin behind it. Queued to the plugin's own thread; returns at once.</summary>
    internal interface IPluginActionCalls
    {
        /// <summary>The player chose the row for this game.</summary>
        void RunAction(string actionId, GameInfo game);
    }

    /// <summary>
    /// A plugin's shelf or collection as the screens hold it: its head, the game IDs it last gave (null until the first
    /// come), and the call back to the plugin. Used on the UI thread only: the plugin's lists reach it through the host,
    /// posted to the dispatcher. The IDs are turned into games where it is drawn, against the library as it is then. No
    /// XAML: linked into the tests.
    /// </summary>
    internal sealed class PluginGameList
    {
        private readonly IPluginListCalls _calls;

        public PluginGameList(PluginListHead head, IPluginListCalls calls)
        {
            Head = head;
            _calls = calls;
        }

        public PluginListHead Head { get; }

        public string Key => Head.Key;

        /// <summary>The game IDs last given, in the plugin's order, or null before the first list comes.</summary>
        public IReadOnlyList<string>? Ids { get; private set; }

        /// <summary>A new list from the plugin. True when it differs from the last one (the screen draws it again).</summary>
        public bool SetIds(IReadOnlyList<string> ids)
        {
            if (Ids != null && Ids.SequenceEqual(ids, StringComparer.Ordinal)) return false;
            Ids = ids;
            return true;
        }

        /// <summary>The screen that shows it came on: the plugin is asked for a fresh list in the background.</summary>
        public void Shown() => _calls.ListShown(Head.Kind, Head.ListId);
    }

    /// <summary>
    /// Reads the game IDs a plugin's <c>games()</c> returned, as JSON (docs/plugins.md, "Shelves and collections"): an
    /// array of GameInfo IDs, or of GameInfo objects, whose <c>id</c> is taken. An item that isn't one is dropped and
    /// the first reason is returned, for the plugin's last error; a repeated ID is kept once; past the list's limit the
    /// rest are dropped. Whether each ID is a game in the library is the caller's to check. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginGameIds
    {
        /// <summary>A GameInfo ID: <c>g-</c> and 16 of 0–9 and a–f (GameInfo.IdFor).</summary>
        public static bool IsGameId(string? id)
        {
            if (id is not { Length: 18 } || !id.StartsWith("g-", StringComparison.Ordinal)) return false;
            for (int i = 2; i < id.Length; i++)
                if (id[i] is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }

        /// <param name="what">The list in words, for the problem past its limit ("A shelf shows").</param>
        public static IReadOnlyList<string> Parse(string json, int max, string what, out string? problem)
        {
            problem = null;
            var ids = new List<string>();
            const string Shape = "games() returns an array of game IDs, such as [\"g-0123456789abcdef\"].";
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            }
            catch (JsonException)
            {
                problem = Shape;
                return ids;
            }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    problem = Shape;
                    return ids;
                }
                var seen = new HashSet<string>(StringComparer.Ordinal);
                int at = 0;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    at++;
                    string? id = item.ValueKind switch
                    {
                        JsonValueKind.String => item.GetString(),
                        JsonValueKind.Object when item.TryGetProperty("id", out var field) && field.ValueKind == JsonValueKind.String => field.GetString(),
                        _ => null,
                    };
                    if (!IsGameId(id))
                    {
                        problem ??= $"Item {at} was left out: a game's ID is \"g-\" and 16 of 0–9 and a–f, as GameInfo gives it.";
                        continue;
                    }
                    if (!seen.Add(id!)) continue;
                    if (ids.Count == max)
                    {
                        problem ??= $"{what} at most {max} games; the rest are left out.";
                        break;
                    }
                    ids.Add(id!);
                }
            }
            return ids;
        }
    }

    /// <summary>
    /// Where what plugins add goes on the session's contribution registry (docs/plugins.md, "The contribution points"),
    /// and the order hints that put it after Scarlett's own. Each contribution is owned by its plugin's ID, so
    /// <see cref="ContributionRegistry.RemoveOwner"/> takes everything a plugin added when it stops, and a live rebuild
    /// of the shell keeps it (the registry outlives the page). ≡ Options' rows are registered by the host itself, as
    /// their rows are controls. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginPoints
    {
        /// <summary>
        /// settings.page: a plugin's own page in Settings, opened from its entry in Settings → Extensions → Plugins. Its
        /// rows are a Quick access tab's (<see cref="QuickAccessTab"/>, with <see cref="PluginRuntime.PageId"/> as its tab
        /// ID). Visible for Settings' layout, as its categories are (every page shows in both).
        /// </summary>
        public static readonly ContributionPoint<QuickAccessTab, bool> SettingsPages = new("settings.page");

        /// <summary>
        /// ≡ Options' plugin rows: the heading with the plugin's name, then its rows, after Scarlett's own (the last is at
        /// 1100), ten apart by the plugin's place.
        /// </summary>
        public const int GameActionsOrder = 10_000;

        /// <summary>Home's plugin shelves: after the built-in ones (the last is at 300), ten apart by the plugin's place.</summary>
        public const int ShelvesOrder = 1_000;

        /// <summary>
        /// The Library's plugin collections: among the game lists, after Achievements (300) and before Apps (400), so they
        /// show under the rail's Games heading; one apart by the plugin's place, up to 49.
        /// </summary>
        public const int CollectionsOrder = 350;

        /// <summary>The settings page of this plugin, or null when it has none (or isn't running).</summary>
        public static QuickAccessTab? Page(ContributionRegistry registry, string pluginId) =>
            registry.Find(SettingsPages, pluginId)?.Value;

        /// <summary>Adds a plugin's settings page. False, logged, when it has one already.</summary>
        public static bool AddPage(ContributionRegistry registry, QuickAccessTab page, int place) =>
            registry.Add(SettingsPages, page.Head.PluginId, page, place, owner: page.Head.PluginId);

        /// <summary>
        /// Adds a plugin's shelf to Home's point: a group of games in the row (<see cref="HomeShelves.Row"/>), its title
        /// over its first tile, after the built-in shelves.
        /// </summary>
        /// <param name="games">The games with these IDs in the library now, in their order (unknown and hidden ones left out).</param>
        public static bool AddShelf(ContributionRegistry registry, PluginGameList list, Func<IReadOnlyList<string>?, IReadOnlyList<Game>> games, int place) =>
            registry.Add(HomeShelves.Point, list.Key, new HomeShelf(HomeShelves.Row, list.Head.Title, () => games(list.Ids)),
                ShelvesOrder + place * 10, owner: list.Head.PluginId);

        /// <summary>
        /// Adds a plugin's collection to the Library's rail: its games in the plugin's order, searched by name, as covers.
        /// No sort or store filter: the plugin's order is the point of it.
        /// </summary>
        /// <param name="games">The games with these IDs in the library now, in their order (unknown and hidden ones left out).</param>
        public static bool AddCollection(ContributionRegistry registry, PluginGameList list, Func<IReadOnlyList<string>?, IReadOnlyList<Game>> games,
            int place)
        {
            var collection = new LibraryCollection(() => list.Head.Title, query =>
            {
                var shown = games(list.Ids).Where(g => LibraryCatalog.MatchesSearch(g.Name, query.Search)).ToList();
                return new LibraryListing(shown.Select(g => new LibraryTile(g)).ToList(), shown.Count);
            }, () => games(list.Ids).Count);
            return registry.Add(LibraryCollections.Point, list.Key, collection, CollectionsOrder + Math.Min(place, 49), owner: list.Head.PluginId);
        }
    }
}
