namespace Scarlett.Services
{
    internal static partial class ExperimentalFeatures
    {
        /// <summary>The update channel the player chose (Settings → Updates and about → Update channel).</summary>
        internal static UpdateChannel Channel => ChannelFrom(SettingsStore.Data.UpdateChannel);

        /// <summary>Whether the feature is on: only on the Experimental channel. Ask where the feature starts.</summary>
        internal static bool IsOn(ExperimentalFeature feature) => IsOn(feature, Channel);
    }
}
