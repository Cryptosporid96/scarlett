namespace Scarlett.Services
{
    /// <summary>
    /// Where a setting is in Settings, for the hints that send people there ("Settings → Sleep"), and the layout Settings
    /// is shown in (ScarlettSettingsData.SettingsLayout). Free of WinUI so it can be tested on its own; the names are
    /// translated by the caller.
    /// </summary>
    internal static class SettingsPlaces
    {
        /// <summary>The saved value for the tile layout. Anything else, or nothing saved, is the sidebar (the default).</summary>
        internal const string HubLayout = "hub";
        /// <summary>The saved value for the sidebar layout.</summary>
        internal const string RailLayout = "rail";

        internal static bool IsHub(string? layout) => layout == HubLayout;

        /// <summary>The value saved for a layout choice: the tiles (<paramref name="hub"/>) or the sidebar.</summary>
        internal static string Layout(bool hub) => hub ? HubLayout : RailLayout;

        /// <summary>Names already translated, joined as the hints write a place: "Settings → Sleep".</summary>
        internal static string Path(params string[] names) => string.Join(" → ", names);
    }
}
