using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Plugins;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → In game → Arrange tabs: every tab of Quick access and the full menu in the order they show, the menu's
    /// own and the plugins', with the plugin tabs remembered from the saved order whose plugin is off or removed (dimmed,
    /// "Not installed" or "Off", so they keep their place for when it is back). A picks a tab up, Up / Down move it, A
    /// puts it down (the order is saved then) and B puts it back; X shows or hides the tab (not Game or System, and not
    /// below <see cref="QuickTabOrder.MinShown"/> shown); Y resets the order after asking. The menu reads the order as it
    /// next opens (QuickTabOrder.Arrange).
    /// </summary>
    internal sealed partial class InGameSettingsRows
    {
        /// <summary>Opens the Arrange tabs page in Settings (or as a panel of its own when Settings isn't open).</summary>
        public void OpenTabsPage()
        {
            var page = new QuickTabsPage(this);
            Settings.OpenPage(page.Panel, L10n.Get("ArrangeTabs"), L10n.Get("ArrangeTabsDescription"));
        }

        /// <summary>The page's state while it is open: the order on screen and the plugin tabs registered as it opened.</summary>
        private sealed class QuickTabsPage
        {
            private readonly InGameSettingsRows _rows;
            private readonly IReadOnlyList<string> _builtIns = GameMenuEntries.Tabs.Select(e => e.Id).ToList();
            private readonly Dictionary<string, QuickAccessTab> _pluginTabs;
            /// <summary>The plugin tabs' keys in the registry's order: where a tab the saved order doesn't have goes.</summary>
            private readonly List<string> _pluginKeys = new();
            /// <summary>Every tab registered now, by key: what showing and hiding count (QuickTabOrder.CanHide).</summary>
            private readonly List<string> _available;
            /// <summary>The order on screen; saved as a tab is put down where it wasn't.</summary>
            private List<string> _order = new();
            /// <summary>The order as saved (or as it would be by default), to tell a real move from a tab put down in place.</summary>
            private List<string> _saved = new();

            public PadPanel Panel { get; }

            public QuickTabsPage(InGameSettingsRows rows)
            {
                _rows = rows;
                var plugins = rows._plugins.AllTabs();
                _pluginTabs = new Dictionary<string, QuickAccessTab>(StringComparer.Ordinal);
                foreach (var tab in plugins)
                    if (_pluginTabs.TryAdd(tab.Key, tab)) _pluginKeys.Add(tab.Key);
                _available = _builtIns.Concat(_pluginKeys).ToList();

                Panel = new PadPanel(PanelSide.Full, L10n.Get("InGame"), L10n.Get("ArrangeTabs"), settingsRows: true);
                Panel.List.MoveRow = (from, to) =>
                {
                    _order = QuickTabOrder.Move(_order, from, to);
                    return BuildRows();
                };
                Panel.List.Dropped = kept =>
                {
                    if (kept) SaveOrder();
                    else _order = _saved.ToList();
                };
                // X shows or hides the focused tab. Every other press is Settings' own (Y runs the rows' Reset order).
                Panel.ExtraInput = button => button == PadButton.X && ToggleHidden();
                // Subscribed before Settings' own handler (added when the page is shown), which reads these hints.
                Panel.List.Updated += Hints;
                Load();
            }

            /// <summary>The order as saved, and the rows drawn from it, the cursor on the first.</summary>
            private void Load()
            {
                _order = QuickTabOrder.Listed(_builtIns, _pluginKeys, SettingsStore.Data.QuickTabOrder);
                _saved = _order.ToList();
                Panel.List.SetRows(BuildRows());
                Hints();
            }

            private static IReadOnlyCollection<string>? Hidden => SettingsStore.Data.QuickTabsHidden;

            private List<PadRow> BuildRows() => _order.Select(Row).ToList();

            /// <summary>One tab's row: its glyph and name, dimmed while hidden or not installed, with Reset order on Y.</summary>
            private PadRow Row(string key)
            {
                string label, glyph;
                string? detail = null;
                Func<string> value;
                bool absent = false;
                if (GameMenuEntries.TabFor(key) is MenuTab tab)
                {
                    label = GameMenuSurface.CardTabName(tab);
                    glyph = GameMenuSurface.MenuTabGlyph(tab);
                    if (!QuickTabOrder.Hideable(key)) detail = L10n.Get("TabAlwaysShown");
                    value = () => QuickTabOrder.IsHidden(key, Hidden) ? L10n.Get("Hidden") : "";
                }
                else if (_pluginTabs.TryGetValue(key, out var plugin))
                {
                    label = plugin.Head.Title;
                    glyph = string.IsNullOrEmpty(plugin.Head.Glyph) ? PluginTabHead.DefaultGlyph : plugin.Head.Glyph;
                    detail = L10n.Format("TabFromPlugin0", PluginName(plugin.Head.PluginId));
                    value = () => QuickTabOrder.IsHidden(key, Hidden) ? L10n.Get("Hidden") : "";
                }
                else
                {
                    // A plugin tab remembered from the saved order: its plugin is off (or not started yet) or removed.
                    absent = true;
                    string pluginId = key[..key.IndexOf('/')];
                    var installed = PluginInstalled(pluginId);
                    label = installed?.Name ?? key;
                    glyph = PluginTabHead.DefaultGlyph;
                    detail = L10n.Get("TabPluginNotRunning");
                    string state = L10n.Get(installed != null ? "Off" : "NotInstalled");
                    value = () => state;
                }
                return new PadRow
                {
                    Label = label, Glyph = glyph, Detail = detail, Value = value, Movable = true,
                    Dimmed = () => absent || QuickTabOrder.IsHidden(key, Hidden),
                    ExtraLabel = () => L10n.Get("ResetOrder"),
                    ExtraAction = AskReset,
                };
            }

            /// <summary>The installed plugin with this ID, or null (removed, or the store can't be read).</summary>
            private InstalledPlugin? PluginInstalled(string id)
            {
                try { return _rows._plugins.Store.Find(id); }
                catch (Exception e)
                {
                    DebugLogger.Log($"[Settings] the plugin store couldn't be read for the tab order: {e.Message}");
                    return null;
                }
            }

            private string PluginName(string id) => PluginInstalled(id)?.Name ?? id;

            /// <summary>The key of the tab the cursor is on, or null.</summary>
            private string? FocusedKey => Panel.List.Index is int i && i >= 0 && i < _order.Count ? _order[i] : null;

            /// <summary>
            /// X: the focused tab shown or hidden. Game and System, and tabs not installed now, do nothing; hiding one
            /// that would leave fewer than four shown says so instead.
            /// </summary>
            private bool ToggleHidden()
            {
                if (FocusedKey is not { } key || !QuickTabOrder.Hideable(key) || !_available.Contains(key)) return true;
                var d = SettingsStore.Data;
                bool hidden = QuickTabOrder.IsHidden(key, d.QuickTabsHidden);
                if (!hidden && !QuickTabOrder.CanHide(key, _available, d.QuickTabsHidden))
                {
                    _rows.Host.ShowToast(L10n.Format("AtLeast0TabsStayShown", QuickTabOrder.MinShown));
                    return true;
                }
                d.QuickTabsHidden = QuickTabOrder.WithHidden(d.QuickTabsHidden, key, hide: !hidden);
                Saved(nameof(d.QuickTabsHidden));
                UiSound.Play(ElementSoundKind.Invoke);
                Panel.List.RefreshValues();
                return true;
            }

            /// <summary>The order on screen saved, when the tab put down moved.</summary>
            private void SaveOrder()
            {
                if (_order.SequenceEqual(_saved)) return;
                var d = SettingsStore.Data;
                d.QuickTabOrder = _order.ToList();
                _saved = _order.ToList();
                Saved(nameof(d.QuickTabOrder));
            }

            /// <summary>Y: after asking, Scarlett's own order with every tab shown; the plugin tabs not installed are forgotten.</summary>
            private void AskReset() =>
                _rows.Host.Confirm(PanelSide.Full, L10n.Get("ResetTabOrderQuestion"), L10n.Get("Reset"), () =>
                {
                    var d = SettingsStore.Data;
                    d.QuickTabOrder = null;
                    d.QuickTabsHidden = null;
                    Saved(nameof(d.QuickTabOrder));
                    Load();
                });

            /// <summary>The hints follow the focus: holding a tab, or the focused tab's own (X only where it can be hidden).</summary>
            private void Hints()
            {
                var hints = new List<(string, string)>();
                if (Panel.List.RowHeld)
                {
                    hints.Add(("↑↓", L10n.Get("Move")));
                    hints.Add(("A", L10n.Get("PutDown")));
                    hints.Add(("B", L10n.Get("TabPutBack")));
                }
                else
                {
                    hints.Add(("↑↓", L10n.Get("Move")));
                    hints.Add(("A", L10n.Get("PickUp")));
                    if (FocusedKey is { } key && QuickTabOrder.Hideable(key) && _available.Contains(key))
                        hints.Add(("X", L10n.Get(QuickTabOrder.IsHidden(key, Hidden) ? "Show" : "Hide")));
                    hints.Add(("Y", L10n.Get("ResetOrder")));
                    hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
                    hints.Add(("← / B", L10n.Get("Back")));
                }
                var array = hints.ToArray();
                Panel.SettingsHints = array;
                Panel.SetHints(array);
            }
        }
    }
}
