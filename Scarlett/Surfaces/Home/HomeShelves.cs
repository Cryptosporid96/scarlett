using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>What a <c>home.shelf</c>'s visibility is asked about: where Quick Resume goes and how many games are in it.</summary>
    internal readonly record struct HomeShelfContext(QuickResumePlacement Placement, int QuickResumeGames);

    /// <summary>
    /// home.shelf: a shelf of Home. <paramref name="Piece"/> is the piece of Home's layout that draws it: a Home part's
    /// name, or <c>carousel</c> for the row. Scarlett's own shelves are drawn by Home itself; a plugin's
    /// (docs/plugins.md, "The contribution points") is a group of its own in the row, with its <paramref name="Title"/>
    /// over its first tile and the <paramref name="Games"/> it lists now.
    /// </summary>
    /// <param name="Title">A plugin's shelf: the name over its games.</param>
    /// <param name="Games">A plugin's shelf: its games in the library now, read each time Home builds the row.</param>
    internal sealed record HomeShelf(string Piece, string? Title = null, Func<IReadOnlyList<Game>>? Games = null);

    /// <summary>A plugin's shelf as Home's row shows it: its title and its games.</summary>
    internal sealed record HomeShelfGames(string Title, IReadOnlyList<Game> Games);

    /// <summary>
    /// Home's built-in shelves (docs/modular-architecture.md, "Contribution registry"): Quick Resume in the panel, in the
    /// strip or leading the row, and the games played last in the row. Home asks the registry which of them show
    /// (<see cref="Shows"/>) rather than deciding it inline, and which plugins' shelves follow them in the row
    /// (<see cref="Added"/>). No XAML: the app and the tests register them through it.
    /// </summary>
    internal static class HomeShelves
    {
        public const string PointId = "home.shelf";

        public const string QuickResumeDock = "quickResumeDock", QuickResumeStrip = "quickResumeStrip", QuickResumeRow = "quickResumeRow",
            Recent = "recent";

        /// <summary>The piece that is Home's row.</summary>
        public const string Row = "carousel";

        /// <summary>The point Home's shelves are filled from. Visible for where Quick Resume goes and how many games are in it.</summary>
        public static readonly ContributionPoint<HomeShelf, HomeShelfContext> Point = new(PointId);

        /// <summary>
        /// Registers the built-in shelves, a hundred apart in the order Home stacks them, top to bottom: Quick Resume's
        /// panel (0, with the panel placement), its strip (100, with the strip placement), its group at the start of the
        /// row (200, with the row placement), each only with games in Quick Resume; then the games played last (300,
        /// always: the row, with its Full library tile, shows even when it is empty).
        /// </summary>
        public static void Register(ContributionRegistry registry)
        {
            registry.Add(Point, QuickResumeDock, new HomeShelf("home.quickResume.dock"), order: 0,
                visible: c => c.Placement == QuickResumePlacement.Dock && c.QuickResumeGames > 0);
            registry.Add(Point, QuickResumeStrip, new HomeShelf("home.quickResume.strip"), order: 100,
                visible: c => c.Placement == QuickResumePlacement.Strip && c.QuickResumeGames > 0);
            registry.Add(Point, QuickResumeRow, new HomeShelf(Row), order: 200,
                visible: c => c.Placement == QuickResumePlacement.Row && c.QuickResumeGames > 0);
            registry.Add(Point, Recent, new HomeShelf(Row), order: 300);
        }

        /// <summary>Whether the shelf <paramref name="id"/> shows in this context; false when nothing by that ID is registered.</summary>
        public static bool Shows(ContributionRegistry registry, string id, HomeShelfContext context) =>
            registry.Find(Point, id)?.IsVisible(context) == true;

        /// <summary>
        /// The plugins' shelves that show in this context, in their order, each with the games it lists now (none left out
        /// for being empty: the row leaves those out). One whose games can't be read is logged and left out.
        /// </summary>
        public static IReadOnlyList<HomeShelfGames> Added(ContributionRegistry registry, HomeShelfContext context)
        {
            List<HomeShelfGames>? shelves = null;
            foreach (var shelf in registry.Visible(Point, context))
            {
                if (shelf.Owner == ContributionRegistry.ScarlettOwner || shelf.Value is not { Piece: Row, Games: { } games }) continue;
                try
                {
                    (shelves ??= new()).Add(new HomeShelfGames(shelf.Value.Title ?? shelf.Id, games()));
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Home] {shelf.Owner}'s shelf {shelf.Id} couldn't be read: {ex.Message}");
                }
            }
            return shelves ?? (IReadOnlyList<HomeShelfGames>)Array.Empty<HomeShelfGames>();
        }
    }
}
