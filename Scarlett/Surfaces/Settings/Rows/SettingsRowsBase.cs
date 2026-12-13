using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the rows of Scarlett's own Settings categories work with: the shell as every screen has it, what they still
    /// reach in the shell beyond that, Settings itself (to build its rows again, or open a page inside it) and the registry
    /// they register on.
    /// </summary>
    internal sealed record SettingsRowsContext(IShellHost Host, ISettingsHost Shell, SettingsSurface Settings, ContributionRegistry Registry);

    /// <summary>
    /// One of Scarlett's own Settings categories (or a part of one): it registers its category (settings.category) and
    /// its groups of rows (settings.rows) the way a plugin's will, and holds what its rows need between builds. Its rows
    /// are built again on every build of Settings, so those that depend on the device profile or on who controls
    /// performance follow it. A row that changes a setting saves it with <see cref="Saved"/>, and the screens that show
    /// the setting follow by themselves; it doesn't call into them.
    /// </summary>
    internal abstract class SettingsRowsBase
    {
        private readonly ContributionRegistry _registry;

        protected SettingsRowsBase(SettingsRowsContext context)
        {
            Host = context.Host;
            Shell = context.Shell;
            Settings = context.Settings;
            _registry = context.Registry;
        }

        /// <summary>The shell: toasts, confirmations, panels over the screen.</summary>
        protected IShellHost Host { get; }

        /// <summary>What the rows still reach in the shell beyond <see cref="Host"/>.</summary>
        protected ISettingsHost Shell { get; }

        /// <summary>Settings itself: its rows built or read again, a page opened inside it.</summary>
        protected SettingsSurface Settings { get; }

        /// <summary>Registers the category and its groups of rows. Called once, as the shell starts.</summary>
        public abstract void Register();

        /// <summary>
        /// A setting was changed: it's saved, and the screens that show it follow by themselves (setting.changed; the shell
        /// applies the settings first, ShellPage.Settings.cs).
        /// </summary>
        /// <param name="setting">The setting's name in ScarlettSettingsData.</param>
        internal static void Saved(string setting)
        {
            // The last stop before the file: Settings' lists hold a theme preview's changes back before they are made
            // (PadList), so this only catches a row that changed a setting some other way; it isn't written or announced.
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            SettingsStore.Save();
            HostEvents.SettingChanged(setting);
        }

        /// <summary>
        /// A Settings category, at <paramref name="rail"/> in the rail and <paramref name="hub"/> among the hub's tiles (a
        /// hundred apart, so a plugin's can go between two), in both layouts unless <paramref name="visible"/> says
        /// otherwise (for the layout; true: the hub).
        /// </summary>
        protected void AddCategory(string id, int rail, int hub, Func<SettingsCategoryHead> head, Func<bool, bool>? visible = null) =>
            _registry.Add(ShellContributions.SettingsCategories, id,
                new SettingsCategoryContribution<SettingsCategoryHead>(_ => head()) { HubOrder = hub }, rail, visible);

        /// <summary>
        /// A group of rows of a Settings category, at <paramref name="order"/> among the category's groups (a hundred
        /// apart), in both layouts unless <paramref name="visible"/> says otherwise (for the layout; true: the hub).
        /// </summary>
        protected void AddRows(string id, string category, int order, Func<IReadOnlyList<PadRow>> rows, Func<bool, bool>? visible = null) =>
            _registry.Add(ShellContributions.SettingsRows, id, new SettingsRowGroup<PadRow>(category, _ => rows()), order, visible);
    }
}
