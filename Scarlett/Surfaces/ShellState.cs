using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Where the player was in the shell, saved before a live rebuild and put back after it (docs/theme-packages.md,
    /// section 3), everything by ID so the new layout can be asked for it: the tab showing, the cursor as the focus manager
    /// keeps it, each tab's own pick, the overlays open from the bottom up, and Settings. A plain record, written to
    /// <c>LocalState\shell-state.json</c> when the rebuild has to fall back to a restart. Free of WinUI.
    /// </summary>
    internal sealed record ShellState
    {
        /// <summary>The theme drawn when the state was saved.</summary>
        public string ThemeId { get; init; } = "";

        /// <summary>The tab showing, by its ID (<see cref="ShellTabs"/>).</summary>
        public string Tab { get; init; } = ShellTabs.Home;

        /// <summary>The cursor on the tab showing, or on the header (<see cref="CursorState.InFrame"/>).</summary>
        public CursorState? Cursor { get; init; }

        /// <summary>Each tab's own pick by the tab's ID: the focus ID its screen reports (Home's game, the Store's item, the friend picked).</summary>
        public Dictionary<string, string> Picks { get; init; } = new(StringComparer.Ordinal);

        /// <summary>The Library's section, sort, store filter and search text.</summary>
        public LibraryState? Library { get; init; }

        /// <summary>The overlays open over the tab, the bottom one first.</summary>
        public List<OverlayState> Overlays { get; init; } = new();

        /// <summary>Settings, when it was open.</summary>
        public SettingsState? Settings { get; init; }

        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public string ToJson() => JsonSerializer.Serialize(this, Options);

        /// <summary>The state written by <see cref="ToJson"/>, or null when the text isn't one.</summary>
        public static ShellState? FromJson(string json)
        {
            try { return JsonSerializer.Deserialize<ShellState>(json, Options); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>The cursor: on the header (<paramref name="InFrame"/>) or in a region of the tab, at a place in it, on an item by its focus ID.</summary>
    internal sealed record CursorState(bool InFrame, string Region, int Place = 0, string? Item = null);

    /// <summary>The Library's own pick: its rail's section by ID, the sort and store filter by name, and the search text.</summary>
    internal sealed record LibraryState(string? Section, string? Sort, string? StoreFilter, string Query = "");

    /// <summary>
    /// An overlay by its screen's ID (<see cref="Overlays.GamePage"/>, <see cref="Overlays.HomeMenu"/>), with what it shows:
    /// the game page's title and copy (a library game's key) or store product's key.
    /// </summary>
    internal sealed record OverlayState(string Id, string? Title = null, string? Key = null, string? StoreKey = null, int? Index = null);

    /// <summary>
    /// Settings by category ID, the row and rows it was on (SettingsView.Position), the theme's page by theme ID, and
    /// Browse themes when it was open.
    /// </summary>
    internal sealed record SettingsState(string? Category, string? Row, bool InCategory, Dictionary<string, string> Rows, string? ThemePage = null,
        BrowseState? Browse = null);

    /// <summary>Browse themes: the theme its grid's cursor was on, and the catalogue theme's page open over it, by theme ID.</summary>
    internal sealed record BrowseState(string? Cursor, string? Page);

    /// <summary>The overlays' IDs as <see cref="OverlayState.Id"/> names them.</summary>
    internal static class Overlays
    {
        public const string GamePage = "game-page", MediaViewer = "media-viewer", HomeMenu = "home-menu";
    }

    /// <summary>
    /// <c>LocalState\shell-state.json</c>: the state and the theme drawn before a rebuild that failed, written just before
    /// Scarlett restarts, read back once by the next start and deleted.
    /// </summary>
    internal static class ShellStateFile
    {
        public const string Name = "shell-state.json";

        /// <summary>
        /// The file's contents: the state to put back, the theme that was drawn before the rebuild failed, and what the
        /// rebuild was for (what the next start tells the player).
        /// </summary>
        internal sealed record Saved(ShellState State, string PreviousThemeId, Themes.RebuildPurpose Purpose = Themes.RebuildPurpose.Apply);

        private sealed record Contents(ShellState State, string PreviousThemeId, Themes.RebuildPurpose Purpose = Themes.RebuildPurpose.Apply);

        /// <summary>Writes the file through a temporary one, so a start never reads half of it. False when it couldn't be written.</summary>
        public static bool Write(string path, ShellState state, string previousThemeId, Themes.RebuildPurpose purpose = Themes.RebuildPurpose.Apply)
        {
            try
            {
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(new Contents(state, previousThemeId, purpose), new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Shell] couldn't write {Name}: {e.Message}");
                return false;
            }
        }

        /// <summary>The file's contents, once: it is deleted whether it could be read or not. Null when there is none or it is damaged.</summary>
        public static Saved? Take(string path)
        {
            if (!File.Exists(path)) return null;
            Saved? saved = null;
            try
            {
                var contents = JsonSerializer.Deserialize<Contents>(File.ReadAllText(path));
                if (contents?.State != null) saved = new Saved(contents.State, contents.PreviousThemeId ?? "", contents.Purpose);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                DebugLogger.Log($"[Shell] {Name} couldn't be read: {e.Message}");
            }
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DebugLogger.Log($"[Shell] {Name} couldn't be deleted: {e.Message}"); }
            return saved;
        }
    }
}
