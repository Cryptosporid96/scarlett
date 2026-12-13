using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings: its panel, the category list in the layout chosen (<see cref="SettingsView"/>), and the pages opened inside
    /// it. The view for <see cref="SettingsViewModel"/>. Settings is a panel, so it is on the surface stack's panel layer
    /// (<see cref="PanelStack"/>) rather than a screen of its own there: its pages open inside it, and other panels opened
    /// while it shows go over it. The categories are the registry's (settings.category, which the shell fills), in the
    /// model's order, and so are their rows (settings.rows, a category's groups one after the other), each built afresh on
    /// every build.
    /// </summary>
    internal sealed class SettingsSurface
    {
        private readonly IShellHost _host;
        private readonly PanelStack _panels;
        private readonly ContributionRegistry _contributions;
        private readonly SettingsViewModel _model = new();
        /// <summary>Where the next Settings opened at the top opens instead (<see cref="OpenNextAt"/>).</summary>
        private SettingsView.Position? _nextStart;

        private readonly LayoutPlan _layout;

        /// <param name="host">The shell, which gets the keyboard focus back when a page closes.</param>
        /// <param name="panels">The panels Settings opens on.</param>
        /// <param name="contributions">The registry the Settings categories and their rows are on.</param>
        /// <param name="layout">Settings' layout, resolved once when the shell is built, which every Settings view is drawn from.</param>
        public SettingsSurface(IShellHost host, PanelStack panels, ContributionRegistry contributions, LayoutPlan layout)
        {
            _host = host;
            _panels = panels;
            _contributions = contributions;
            _layout = layout;
        }

        /// <summary>Settings' view while Settings is the top panel (with a page of its own open or not), otherwise null.</summary>
        public SettingsView? Active => _panels.Count > 0 ? _panels[^1].Body as SettingsView : null;

        /// <summary>
        /// Calls <paramref name="closed"/> once when the Settings open now closes (its panel leaves the screen, whatever
        /// pages are open inside it: those aren't closed one by one then). With no Settings open nothing is called.
        /// </summary>
        public void WhenClosed(Action closed)
        {
            if (Active == null) return;
            var panel = _panels[^1];
            void Once()
            {
                panel.Closed -= Once;
                closed();
            }
            panel.Closed += Once;
        }

        /// <summary>Settings' categories and rows are built again, when Settings is the top panel: a change added or removed rows.</summary>
        public void Rebuild() => Active?.Rebuild();

        /// <summary>The rows showing read their values again, when Settings is the top panel.</summary>
        public void Refresh() => Active?.Refresh();

        /// <summary>Settings → Appearance → Settings layout: the tiles ("hub") rather than the sidebar ("rail").</summary>
        public static bool HubLayout => SettingsPlaces.IsHub(SettingsStore.Data.SettingsLayout);

        /// <summary>Save the layout choice: the Settings layout row, and the setup and update screens' page (FeatureSteps).</summary>
        internal static void SaveLayout(bool hub)
        {
            SettingsStore.Data.SettingsLayout = SettingsPlaces.Layout(hub);
            SettingsStore.Save();
        }

        /// <summary>
        /// Settings' panel, opened at <paramref name="start"/> (a category, possibly entered) or at the top, for the shell to
        /// open on the panels.
        /// </summary>
        public PadPanel Create(SettingsView.Position? start)
        {
            start ??= _nextStart;
            _nextStart = null;
            var panel = new PadPanel(PanelSide.Full, "", L10n.Get("Settings"))
            {
                Background = new SolidColorBrush(Palette.SurfaceSunken),
                Padding = new Thickness(30, 24, 30, 20),
            };
            // SettingsView draws its own head ("Settings", the layout switch, the hub's device and page heads).
            panel.HideHead();
            ShowView(panel, start);
            return panel;
        }

        /// <summary>
        /// The next Settings opened at the top (IShellHost.OpenSettings) opens at <paramref name="start"/> instead: a page
        /// opened over Settings from elsewhere (Quick access's Connections tiles) then has its category under it, for B to go
        /// back to. Null takes it back, for when Settings didn't open.
        /// </summary>
        public void OpenNextAt(SettingsView.Position? start) => _nextStart = start;

        /// <summary>
        /// A page over the screen: inside Settings when Settings is open (B goes back to the page before), otherwise a panel
        /// of its own (B closes it).
        /// </summary>
        public void OpenPage(PadPanel panel, string name, string? detail = null, bool wide = false)
        {
            if (Active is { } settings)
            {
                panel.Back = () =>
                {
                    if (Active != settings || settings.ActivePage != panel) return;
                    settings.Back();
                    _host.FocusShell();
                };
                settings.Push(panel, name, detail, wide);
            }
            else _panels.Push(panel);
        }

        /// <summary>Save the layout choice and, when Settings is open in the other layout, switch it there.</summary>
        public void SetLayout(bool hub)
        {
            SaveLayout(hub);
            if (Active is not { } old || old.IsHub == hub) return;
            // After the press that asked for it has finished with the old view.
            old.DispatcherQueue.TryEnqueue(() =>
            {
                if (Active != old || old.IsHub == HubLayout) return;
                var where = old.Where();
                old.Detach();
                ShowView(_panels[^1], where);
                _host.FocusShell();
            });
        }

        /// <summary>
        /// Settings, while open, goes to <paramref name="place"/> (a category entered at one of its rows), the way a layout
        /// switch puts it at the same place: for a row that points at a setting kept in another category.
        /// </summary>
        public void GoTo(SettingsView.Position place)
        {
            if (Active is not { } old) return;
            // After the press that asked for it has finished with the old view.
            old.DispatcherQueue.TryEnqueue(() =>
            {
                if (Active != old) return;
                // Every other category keeps the row it was on.
                var rows = old.Where().Rows;
                old.Detach();
                ShowView(_panels[^1], place with { Rows = rows });
                _host.FocusShell();
            });
        }

        /// <summary>
        /// Put a Settings view of the chosen layout into the Settings panel (replacing the one there), opened at
        /// <paramref name="start"/> (the other layout's place) or at the top.
        /// </summary>
        private void ShowView(PadPanel panel, SettingsView.Position? start)
        {
            bool hub = HubLayout;
            var view = new SettingsView(panel, () => Build(hub), _model, _layout, hub, start)
            {
                Device = Device,
            };
            panel.SetBody(view);
            panel.ExtraInput = view.Handle;
        }

        /// <summary>
        /// Every category of the layout, in the model's order, each with the rows of its groups (settings.rows); SettingsView
        /// leaves out those with nothing to show.
        /// </summary>
        private IReadOnlyList<SettingsView.Category> Build(bool hub) =>
            SettingsViewModel.Order(_contributions, ShellContributions.SettingsCategories, hub).Select(c =>
            {
                var rows = SettingsViewModel.Rows(_contributions, ShellContributions.SettingsRows, c.Id, hub);
                var head = c.Value.Build(hub);
                return new SettingsView.Category(c.Id, head.Name, head.Glyph, rows, head.Summary, head.CustomPage, head.Opened);
            }).ToArray();

        /// <summary>The hub header's device: the detected hardware, and the chosen Device profile when it is another one.</summary>
        private static (string Glyph, string Name, string? Profile) Device()
        {
            var detected = DeviceProfile.Detected;
            var chosen = DeviceProfile.Get(SettingsStore.Data.DeviceProfile);
            string name = detected?.DisplayName ?? AllyModel.Unrecognized?.Name ?? L10n.Get("OtherWindowsPC");
            string? profile = chosen == detected ? null : L10n.Format("DeviceProfile0", chosen.DisplayName);
            return (DeviceProfile.IsLivingRoom ? "" : "", name, profile);
        }
    }
}
