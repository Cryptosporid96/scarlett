using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Desktop controls, a category of its own so the feature is easy to find. Its one group has the same rows
    /// as the page under the Desktop map's picture, plus a way to that picture; the controller map editor builds them
    /// (<see cref="ControllerPages.DesktopControlsRows"/>).
    /// </summary>
    internal sealed class DesktopControlsSettingsRows : SettingsRowsBase
    {
        /// <summary>The controller map editor, which builds the rows.</summary>
        private readonly ControllerPages _controller;
        /// <summary>The UI thread's queue (the rows are made there): a change to the map is followed there.</summary>
        private readonly DispatcherQueue _dispatcher;
        /// <summary>The row labels Settings → Desktop controls was last built with, to tell when rows came or went.</summary>
        private string? _desktopSettingsShape;
        private bool _desktopSettingsWatched;

        public DesktopControlsSettingsRows(SettingsRowsContext context, ControllerPages controller) : base(context)
        {
            _controller = controller;
            _dispatcher = DispatcherQueue.GetForCurrentThread();
        }

        public override void Register()
        {
            AddCategory(SettingsViewModel.DesktopControlsId, rail: 900, hub: 700,
                () => new(L10n.Get("DesktopControls"), "\uE962", ControllerPages.DesktopControlsSummary));
            AddRows("desktopControls", SettingsViewModel.DesktopControlsId, 0, Rows);
        }

        /// <summary>
        /// The desktopControls group: the controller map editor's desktop controls rows with the way to the Desktop map's
        /// picture. Rows come and go with aim assist and the app lists, so a change that alters them builds Settings again
        /// (the focus stays on its row by label).
        /// </summary>
        private IReadOnlyList<PadRow> Rows()
        {
            var rows = _controller.DesktopControlsRows(withMapRow: true);
            _desktopSettingsShape = Shape(rows);
            if (!_desktopSettingsWatched)
            {
                _desktopSettingsWatched = true;
                Action changed = () => _dispatcher.TryEnqueue(() =>
                {
                    if (Settings.Active is { } settings && _desktopSettingsShape != null
                        && _desktopSettingsShape != Shape(_controller.DesktopControlsRows(withMapRow: true)))
                        settings.Rebuild();
                });
                Host.Lifetime.On(() => ControllerMap.Changed += changed, () => ControllerMap.Changed -= changed, "ControllerMap.Changed");
            }
            return rows;

            static string Shape(List<PadRow> rows) => string.Join("\n", rows.Select(row => (row.Header ? "#" : "") + row.Label));
        }
    }
}
