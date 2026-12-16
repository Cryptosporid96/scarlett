using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>Which releases Scarlett updates to (Settings → Updates and about → Update channel).</summary>
    public enum UpdateChannel
    {
        /// <summary>The default: releases whose features have been tried. Only GitHub's latest full release.</summary>
        Stable,
        /// <summary>New features early, which may break: pre-releases as well as full releases, the newest of them.</summary>
        Experimental,
    }

    /// <summary>
    /// Features that are only on in the Experimental update channel. On Stable each one is hidden and does nothing, but
    /// its saved settings are kept, so it comes back as it was when it graduates (its entry leaves this list) or the
    /// player switches channel. Anything that shipped in 0.2.7 or earlier is never on this list.
    /// Each feature is checked where it starts: the row, tile, menu item or button that would show or use it.
    /// </summary>
    public enum ExperimentalFeature
    {
        /// <summary>Legion Go 2: gyro aiming can move the right stick (Settings → Controller → Gyro output); on Stable the gyro stays a mouse.</summary>
        GyroRightStick,
        /// <summary>A Steam game's own Steam account (its Options, the switch at Play) and Settings → Library → Steam signs in as.</summary>
        SteamAccountPerGame,
        /// <summary>Quick access's Discord tiles and Settings → In game → Discord keys.</summary>
        DiscordTiles,
        /// <summary>The overlay's Frame time graph item.</summary>
        FrameTimeOverlay,
        /// <summary>
        /// Editable Silent / Performance / Turbo on every Ally (Settings → Performance → Power levels). On Stable each Ally
        /// uses its model's own watts, the original Ally's 10 / 15 / 25 W included, and the watts set here are kept.
        /// </summary>
        AllyPowerLevels,
        /// <summary>The ROG Xbox Ally X20's Action button acting as the Library button.</summary>
        X20ActionButton,
        /// <summary>Living-room PC: the controller's Xbox button opens Quick access when it replaces Game Bar.</summary>
        PcXboxButtonQuickAccess,
        /// <summary>Game preset where Scarlett has no power control (living-room PC, an unknown handheld).</summary>
        PcGamePreset,
    }

    internal static partial class ExperimentalFeatures
    {
        /// <summary>Every feature on the Experimental channel only, in the order the list above gives them.</summary>
        internal static IReadOnlyList<ExperimentalFeature> All { get; } = Enum.GetValues<ExperimentalFeature>();

        /// <summary>Whether the feature is on for a player on this channel: only on Experimental.</summary>
        internal static bool IsOn(ExperimentalFeature feature, UpdateChannel channel) =>
            channel == UpdateChannel.Experimental && Enum.IsDefined(feature);

        /// <summary>The channel a saved setting names: "experimental" or anything else (nothing saved: Stable).</summary>
        internal static UpdateChannel ChannelFrom(string? saved) =>
            string.Equals(saved?.Trim(), SavedExperimental, StringComparison.OrdinalIgnoreCase) ? UpdateChannel.Experimental : UpdateChannel.Stable;

        /// <summary>How a channel is saved: null for Stable (the default), "experimental".</summary>
        internal static string? Saved(UpdateChannel channel) => channel == UpdateChannel.Experimental ? SavedExperimental : null;

        private const string SavedExperimental = "experimental";
    }
}
