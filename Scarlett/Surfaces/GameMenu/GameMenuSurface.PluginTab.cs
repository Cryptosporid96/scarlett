using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Plugins;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Windows.UI;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Plugins' tabs in Quick access (docs/plugins.md, "Quick access rows"): in the strip after the menu's own (or where the
    /// player put them: Settings → In game → Arrange tabs), and
    /// their rows drawn with the same rows, switches, choices and sliders as the settings tabs (BuildMenuSettings), so
    /// they follow the theme, the layout and the controller by themselves. A tab shows the rows its plugin last gave, or
    /// a short "Loading" line the first time: opening never waits on a plugin. Its values change in place; rows of
    /// another shape build the tab again.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>One tab of the strip: a built-in one, or a plugin's (<see cref="Plugin"/> set).</summary>
        private readonly record struct StripTab(MenuTab Tab, QuickAccessTab? Plugin);

        /// <summary>A plugin's PNG icon, decoded once for as long as its tab lives.</summary>
        private static readonly ConditionalWeakTable<PluginTabHead, BitmapImage> PluginIcons = new();

        /// <summary>A row drawn by BuildMenuSettings' Row, as the plugin tab uses it.</summary>
        private delegate Border PluginRowDraw(StackPanel host, RowKind kind, string label, Func<JsonObject, string> value, Action? activate,
            Action<int>? adjust, string? detail, Func<JsonObject, bool>? on, Func<JsonObject, double?>? fraction, string? icon);

        /// <summary>Choices side by side, drawn by BuildMenuSettings' Segments.</summary>
        private delegate void PluginSegmentsDraw(StackPanel host, string label, string[] options, Func<JsonObject, int> selected, Action<int> choose,
            Func<JsonObject, string> value, string? detail);

        private readonly PluginHost _plugins;

        /// <summary>The plugin tab on screen, told so (QuickAccessTab.Shown) and listened to, or null.</summary>
        private QuickAccessTab? _pluginTabShown;

        /// <summary>
        /// The strip in order (the model's <see cref="GameMenuViewModel.Strip"/>): the built-in tabs and the plugins', in
        /// the player's order (Settings → In game → Arrange tabs), the hidden ones left out. Every place the tabs show
        /// (the card's icons, the full menu's top bar and side rail) is built from this.
        /// </summary>
        private List<StripTab> StripTabs()
        {
            var strip = new List<StripTab>(_model.StripCount);
            var plugins = _model.PluginTabs.Count > 0 ? ShownPluginTabs() : null;
            foreach (var key in _model.Strip)
            {
                if (GameMenuEntries.TabFor(key) is MenuTab tab) strip.Add(new StripTab(tab, null));
                else if (plugins?.FirstOrDefault(t => t.Key == key) is { } plugin) strip.Add(new StripTab(MenuTab.Plugin, plugin));
            }
            return strip;
        }

        /// <summary>The player hid the tab with this key (Settings → In game → Arrange tabs).</summary>
        private static bool IsTabHidden(string key) => QuickTabOrder.IsHidden(key, SettingsStore.Data.QuickTabsHidden);

        /// <summary>The plugin tabs that show where the menu is open, the hidden ones left out (as the model reads them).</summary>
        private IReadOnlyList<QuickAccessTab> ShownPluginTabs() => _plugins.Tabs(_model.Where, IsTabHidden);

        /// <summary>A tab's icon in the strip: its glyph, or a plugin's picture.</summary>
        private static FrameworkElement StripIcon(StripTab tab, double size)
        {
            if (tab.Plugin?.Head is { Png: { } png } head)
            {
                if (!PluginIcons.TryGetValue(head, out var picture))
                {
                    picture = new BitmapImage { DecodePixelWidth = 64 };
                    _ = picture.SetSourceAsync(new MemoryStream(png).AsRandomAccessStream());
                    PluginIcons.AddOrUpdate(head, picture);
                }
                return new Image { Source = picture, Width = size, Height = size };
            }
            return new FontIcon { Glyph = tab.Plugin?.Head.Glyph ?? MenuTabGlyph(tab.Tab), FontSize = size };
        }

        /// <summary>A tab's name: a plugin tab's title, a built-in's own (the card names Performance Command Center).</summary>
        private string StripName(StripTab tab, bool card = false) =>
            tab.Plugin?.Head.Title ?? (card ? TabName(tab.Tab) : MenuTabName(tab.Tab));

        /// <summary>The showing tab's name, for the side rail's top line.</summary>
        private string CurrentTabName() => _model.Tab == MenuTab.Plugin && CurrentPluginTab() is { } tab ? tab.Head.Title : MenuTabName(_model.Tab);

        private void SelectStripTab(StripTab tab)
        {
            _model.Run(GameMenuViewModel.SelectTab, tab.Plugin != null ? tab.Plugin.Key : tab.Tab);
            ShowMenuTab();
        }

        private QuickAccessTab? CurrentPluginTab() =>
            _model.PluginTab is { } key ? ShownPluginTabs().FirstOrDefault(t => t.Key == key) : null;

        /// <summary>
        /// Plugins added or took tabs while the menu is open: the strip is built again in place, on the same tab (or, its
        /// plugin gone, on the nearest one before it).
        /// </summary>
        private void OnPluginTabsChanged()
        {
            if (!_menuOpen || _tourMenuShowing || _menuResuming || !_model.RefreshPluginTabs()) return;
            _menuBackdropReuse = _menuBackdrop?.Source;
            try { BuildGameMenu(shown: true); }
            finally { _menuBackdropReuse = null; }
            if (_menuSidebar != null) _menuSidebar.Translation = System.Numerics.Vector3.Zero;
            RefreshMenuState();
        }

        /// <summary>
        /// The tab about to be drawn: a plugin tab coming on screen is told so (and asked for fresh rows) and listened to;
        /// the one leaving is told it left.
        /// </summary>
        private void FollowPluginTab()
        {
            var showing = _menuOpen && _model.Tab == MenuTab.Plugin ? CurrentPluginTab() : null;
            if (showing == _pluginTabShown) return;
            LeavePluginTab();
            if (showing == null) return;
            _pluginTabShown = showing;
            showing.Changed += OnPluginRows;
            showing.Shown(true);
        }

        /// <summary>The plugin tab left the screen (another tab, the menu closed, the page going).</summary>
        private void LeavePluginTab()
        {
            if (_pluginTabShown is not { } tab) return;
            _pluginTabShown = null;
            tab.Changed -= OnPluginRows;
            tab.Shown(false);
        }

        /// <summary>New rows from the plugin: values put in place, or the tab built again when they are drawn another way.</summary>
        private void OnPluginRows(bool reshaped)
        {
            if (!_menuOpen || _model.Tab != MenuTab.Plugin) return;
            if (reshaped) FillMenuRows();
            else RefreshPluginValues();
        }

        /// <summary>
        /// Every value on the tab drawn again from the rows. The rows' values come from the plugin, not from Command
        /// Center's state, so they are drawn whether or not it has reported yet.
        /// </summary>
        private void RefreshPluginValues()
        {
            var st = _menuState ?? new JsonObject();
            foreach (var item in _menuItems) item.Update?.Invoke(st);
            foreach (var readout in _menuReadouts) readout(st);
            UpdateMenuDetail(refresh: true);
        }

        /// <summary>
        /// A plugin tab's rows, in BuildMenuSettings' cards: the rows before the first heading in a card under the tab's
        /// title, each heading starting a card of its own.
        /// </summary>
        private void BuildPluginTab(Action<string, Action<StackPanel>> addCard, PluginRowDraw row, PluginSegmentsDraw segments,
            Action<StackPanel, string> note, Color valueColor)
        {
            if (CurrentPluginTab() is not { } tab) return;
            var rows = tab.Rows;
            if (rows == null || rows.Count == 0)
            {
                addCard(tab.Head.Title, body => note(body, L10n.Get(rows == null ? "PluginTabLoading" : "PluginTabEmpty")));
                return;
            }
            // Each row's value as the plugin last gave it, by its place: a change of shape builds the tab again.
            PluginRow At(int i) => tab.Rows is { } now && i < now.Count ? now[i] : rows[i];

            int start = 0;
            while (start < rows.Count)
            {
                string title = rows[start].Type == PluginRowType.Heading ? rows[start].Text! : tab.Head.Title;
                int first = rows[start].Type == PluginRowType.Heading ? start + 1 : start;
                int end = first;
                while (end < rows.Count && rows[end].Type != PluginRowType.Heading) end++;
                addCard(title, body =>
                {
                    for (int i = first; i < end; i++) DrawRow(body, i);
                });
                start = end;
            }

            void DrawRow(StackPanel body, int i)
            {
                var r = rows[i];
                string id = r.Id ?? "";
                switch (r.Type)
                {
                    case PluginRowType.Text:
                        note(body, r.Text!);
                        break;
                    case PluginRowType.Value:
                        ValueRow(body, r.Label!, () => At(i).Text ?? "", valueColor);
                        break;
                    case PluginRowType.Toggle:
                        row(body, RowKind.Switch, r.Label!, _ => L10n.Get(At(i).IsOn ? "On" : "Off"), null, _ => tab.Change(id, At(i).IsOn ? 0 : 1),
                            r.Detail, _ => At(i).IsOn, null, null);
                        break;
                    case PluginRowType.Choice:
                        var options = r.Options!.ToArray();
                        segments(body, r.Label!, options, _ => (int)At(i).Number, index => tab.Change(id, index),
                            _ => options[Math.Clamp((int)At(i).Number, 0, options.Length - 1)], r.Detail);
                        break;
                    case PluginRowType.Slider:
                        row(body, RowKind.Slider, r.Label!, _ => PluginRows.Format(At(i)), null, dir => tab.Change(id, At(i).Number + dir * r.Step),
                            r.Detail, null, _ => (At(i).Number - r.Min) / (r.Max - r.Min), null);
                        break;
                    case PluginRowType.Button:
                        row(body, RowKind.Button, r.Label!, _ => "", () => tab.Press(id), null, r.Detail, null, null, "");
                        break;
                }
            }
        }

        /// <summary>A label and its live text across the card. Not focusable: there is nothing to do with it.</summary>
        private void ValueRow(StackPanel host, string label, Func<string> value, Color valueColor)
        {
            var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(6, 2, 6, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Body, Foreground = Paint(valueColor), TextTrimming = TextTrimming.CharacterEllipsis });
            var text = new TextBlock { FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            host.Children.Add(grid);
            _menuReadouts.Add(_ => text.Text = value());
        }
    }
}
