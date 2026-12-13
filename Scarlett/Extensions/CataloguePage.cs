using System;
using System.Collections.Generic;

namespace Scarlett.Extensions
{
    /// <summary>The one short mark at the right of a Browse tile's caption.</summary>
    /// <summary>A part of Scarlett a theme changes: screens it lays out, templates of its own, colours and sizes it sets.</summary>
    internal enum ChangedPart { Screens, Templates, Values }

    internal enum TileMark { None, Installed, Update, NeedsNewer }

    /// <summary>What the Browse grid says in place of tiles: nothing (there are tiles), loading, nothing listed, or the catalogue out of reach.</summary>
    internal enum BrowseText { None, Loading, Empty, Offline }

    /// <summary>The one main row on a catalogue theme's page.</summary>
    internal enum CatalogueAction { Install, Update, OpenInstalled, Blocked }

    /// <summary>How the catalogue stands on an installed theme: nothing to say, blocked (broken or malicious), or withdrawn.</summary>
    internal enum CatalogueStanding { None, Blocked, Withdrawn }

    /// <summary>Which quiet line a theme's row in the Themes list shows: the block, the theme's own note, an update, or none.</summary>
    internal enum ListNote { None, Blocked, OwnNote, Update }

    /// <summary>
    /// What Settings → Appearance → Themes shows of Scarlett's online catalogue (docs/theme-packages.md, "Browse themes"),
    /// free of XAML: a Browse tile's mark and dimming, what the grid says without tiles, the main row of a catalogue theme's
    /// page, and how a block, a withdrawal or an update shows on an installed theme and on a hand import. The rows that
    /// draw it are <c>ExtensionsSettingsRows.Browse.cs</c>.
    /// </summary>
    internal static class CataloguePage
    {
        /// <summary>A tile of a theme this Scarlett can't use: as dim as the Library's tile of a game that isn't installed.</summary>
        public const double DimmedOpacity = 0.45;

        /// <summary>The width a tile's picture is decoded at: about the width a tile is drawn at, three across.</summary>
        public const int TileDecodeWidth = 640;

        public static TileMark MarkOf(EntryState state) => state switch
        {
            EntryState.Installed => TileMark.Installed,
            EntryState.UpdateAvailable => TileMark.Update,
            EntryState.NeedsNewerScarlett => TileMark.NeedsNewer,
            _ => TileMark.None,
        };

        /// <summary>A theme this Scarlett can't use is drawn dimmed.</summary>
        public static bool Dimmed(EntryState state) => state == EntryState.NeedsNewerScarlett;

        /// <summary>
        /// What the grid says when it has no tiles: while the first load runs with nothing saved, Loading; with no index at
        /// all once it ran, Offline (Y tries again); with an index that lists nothing, Empty.
        /// </summary>
        public static BrowseText TextOf(CatalogueSource source, int listed, bool loading) =>
            listed > 0 ? BrowseText.None
            : source == CatalogueSource.None ? (loading ? BrowseText.Loading : BrowseText.Offline)
            : BrowseText.Empty;

        /// <summary>Y (and the touch button) try again only while the catalogue couldn't be reached and nothing is saved.</summary>
        public static bool OffersTryAgain(CatalogueSource source, bool loading) => source == CatalogueSource.None && !loading;

        /// <summary>The picture a tile shows: the entry's thumb, or its first screenshot when it has none, or none at all.</summary>
        public static (CataloguePicture? Picture, bool Thumb) TilePicture(CatalogueEntry entry) =>
            entry.Thumb is { } thumb ? (thumb, true)
            : entry.Screenshots.Count > 0 ? (entry.Screenshots[0], false)
            : (null, false);

        /// <summary>The separator between parts of one line, as a theme's byline in the Themes list has it.</summary>
        public const string Separator = " · ";

        /// <summary>
        /// What a theme changes, as the parts its page names in words (no counts, and nothing for a part it leaves
        /// alone), in the order screens, templates, values. Empty when the index says it changes nothing.
        /// </summary>
        public static IReadOnlyList<ChangedPart> ChangedParts(CatalogueChanges changes)
        {
            var parts = new List<ChangedPart>(3);
            if (changes.Screens > 0) parts.Add(ChangedPart.Screens);
            if (changes.Templates > 0) parts.Add(ChangedPart.Templates);
            if (changes.Values > 0) parts.Add(ChangedPart.Values);
            return parts;
        }

        /// <summary>
        /// How far a download is, in percent rounded down to a ten (0 to 100): what the toast says, so it changes ten
        /// times at most however many blocks arrive. A size that makes no sense gives 0.
        /// </summary>
        public static int ProgressStep(long bytes, long size) =>
            size <= 0 || bytes <= 0 ? 0 : (int)Math.Min(10, bytes * 10 / size) * 10;

        /// <summary>Whether an entry is marked as a sample, as the website marks it: on its tile and as a fact on its page.</summary>
        public static bool ShowsSample(CatalogueEntry entry) => entry.Sample;

        /// <summary>
        /// A tile's second line: "By Ada", "By Ada · Sample", "Sample" or nothing, from the localized "By …" text (null
        /// without an author) and the localized word for a sample.
        /// </summary>
        public static string SecondLine(string? byAuthor, bool sample, string sampleWord)
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrEmpty(byAuthor)) parts.Add(byAuthor);
            if (sample) parts.Add(sampleWord);
            return string.Join(Separator, parts);
        }

        /// <summary>The main row of a catalogue theme's page, by how the entry stands on this device.</summary>
        public static CatalogueAction ActionOf(EntryState state) => state switch
        {
            EntryState.Installed => CatalogueAction.OpenInstalled,
            EntryState.UpdateAvailable => CatalogueAction.Update,
            EntryState.NeedsNewerScarlett => CatalogueAction.Blocked,
            _ => CatalogueAction.Install,
        };

        /// <summary>How a block shows on an installed theme: broken and malicious alike block it, withdrawn is only said.</summary>
        public static CatalogueStanding StandingOf(CatalogueBlock? block) =>
            block == null ? CatalogueStanding.None
            : block.Reason == BlockReason.Withdrawn ? CatalogueStanding.Withdrawn
            : CatalogueStanding.Blocked;

        /// <summary>Reset theme is offered under the block for the theme in use: Scarlett never switches the theme by itself.</summary>
        public static bool OffersReset(CatalogueBlock? block, bool inUse) => inUse && StandingOf(block) == CatalogueStanding.Blocked;

        /// <summary>
        /// The quiet line under a theme's row in the Themes list: a block first, then the theme's own note (it can't be
        /// used, or didn't start), then an update, otherwise none. A withdrawal isn't said in the list.
        /// </summary>
        public static ListNote NoteOf(CatalogueBlock? block, bool hasOwnNote, CatalogueEntry? update) =>
            StandingOf(block) == CatalogueStanding.Blocked ? ListNote.Blocked
            : hasOwnNote ? ListNote.OwnNote
            : update != null ? ListNote.Update
            : ListNote.None;

        /// <summary>
        /// The block that refuses a hand-imported archive, or null: its ID or its file's hash is blocked as broken or
        /// malicious. A withdrawn theme can still be imported by hand.
        /// </summary>
        public static CatalogueBlock? RefusedImport(CatalogueIndex index, string? id, string? hash) =>
            CatalogueRules.BlockOf(index, id, hash) is { } block && StandingOf(block) == CatalogueStanding.Blocked ? block : null;

        /// <summary>An imported theme whose installed file the catalogue lists (or listed): its publisher is the catalogue.</summary>
        public static bool FromCatalogue(CatalogueIndex index, InstalledTheme? installed) =>
            installed != null && CatalogueRules.FromCatalogue(index, installed.Id, installed.Current.Hash);

        /// <summary>The entry listed with this ID, or null.</summary>
        public static CatalogueEntry? Find(IEnumerable<CatalogueEntry> entries, string id)
        {
            foreach (var entry in entries)
                if (string.Equals(entry.Id, id, StringComparison.Ordinal)) return entry;
            return null;
        }
    }
}
