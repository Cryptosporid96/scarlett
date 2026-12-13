using Scarlett.HostApi;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Plugins
{
    /// <summary>What a plugin's tab is called and looks like in the strip: its title, and a glyph or a small picture.</summary>
    /// <param name="Glyph">A Segoe Fluent Icons glyph; ignored when <paramref name="Png"/> is given.</param>
    /// <param name="Png">The bytes of a .png in the plugin's package, or null.</param>
    internal sealed record PluginTabHead(string PluginId, string TabId, string Title, string Glyph, byte[]? Png)
    {
        /// <summary>The glyph a tab gets when its plugin names none: a puzzle piece.</summary>
        public const string DefaultGlyph = "";

        /// <summary>Its ID on the contribution point and in the menu: the plugin's ID and the tab's, unique across plugins.</summary>
        public string Key => PluginId + "/" + TabId;
    }

    /// <summary>What a tab asks of the plugin behind it. Each call is queued to the plugin's own thread and returns at once.</summary>
    internal interface IPluginTabCalls
    {
        /// <summary>The tab came on screen (Scarlett wants fresh rows) or left it.</summary>
        void TabShown(string tabId, bool shown);

        /// <summary>A button row was pressed.</summary>
        void TabAction(string tabId, string rowId);

        /// <summary>A toggle (a bool), a choice (its index) or a slider (its number) changed.</summary>
        void TabChange(string tabId, string rowId, object value);
    }

    /// <summary>
    /// A plugin's tab in Quick access, as the menu holds it: its head, the rows it last had (null until the first come),
    /// and the calls back to the plugin. A plugin's Settings page is held the same way, with
    /// <see cref="PluginRuntime.PageId"/> as its tab ID (<see cref="PluginPoints.SettingsPages"/>): the same rows, the
    /// same calls. Used on the UI thread only: the plugin's rows reach it through the host, posted to the dispatcher. No
    /// XAML: linked into the tests.
    /// </summary>
    internal sealed class QuickAccessTab
    {
        private readonly IPluginTabCalls _calls;

        public QuickAccessTab(PluginTabHead head, IPluginTabCalls calls)
        {
            Head = head;
            _calls = calls;
        }

        public PluginTabHead Head { get; }

        public string Key => Head.Key;

        /// <summary>The rows last drawn, or null before the plugin has given any (the tab shows "Loading").</summary>
        public IReadOnlyList<PluginRow>? Rows { get; private set; }

        /// <summary>
        /// The rows changed: true when they are drawn another way (the tab is built again), false when only values
        /// changed (put into the controls in place).
        /// </summary>
        public event Action<bool>? Changed;

        /// <summary>New rows from the plugin.</summary>
        public void SetRows(IReadOnlyList<PluginRow> rows)
        {
            bool reshaped = Rows == null || !PluginRows.SameShape(Rows, rows);
            Rows = rows;
            Changed?.Invoke(reshaped);
        }

        public void Shown(bool shown) => _calls.TabShown(Head.TabId, shown);

        public void Press(string rowId) => _calls.TabAction(Head.TabId, rowId);

        /// <summary>
        /// The player changed a row: the change is drawn at once, without waiting on the plugin, whose next rows replace
        /// it. A value outside the row's range is brought into it.
        /// </summary>
        public void Change(string rowId, double value)
        {
            if (Rows == null) return;
            var rows = Rows.ToArray();
            int at = Array.FindIndex(rows, r => r.Id == rowId);
            if (at < 0) return;
            var row = rows[at];
            object sent;
            switch (row.Type)
            {
                case PluginRowType.Toggle:
                    rows[at] = row with { Number = value != 0 ? 1 : 0 };
                    sent = value != 0;
                    break;
                case PluginRowType.Choice:
                    int index = (int)Math.Clamp(Math.Round(value), 0, row.Options!.Count - 1);
                    rows[at] = row with { Number = index };
                    sent = index;
                    break;
                case PluginRowType.Slider:
                    double number = PluginRows.Snap(value, row.Min, row.Max, row.Step);
                    rows[at] = row with { Number = number };
                    sent = number;
                    break;
                default:
                    return;
            }
            if (rows[at] == row) return;
            Rows = rows;
            Changed?.Invoke(false);
            _calls.TabChange(Head.TabId, rowId, sent);
        }
    }

    /// <summary>
    /// The <c>quickaccess.tab</c> contribution point (docs/plugins.md, "The contribution point"): plugins' tabs, after the
    /// menu's own until the player arranges them (Settings → In game → Arrange tabs, QuickTabOrder), in every place Quick
    /// access shows. The registry orders them by order hint and then by when they were added; the hint is the plugin's
    /// place among the running plugins by ID, so tabs keep the same order however the plugins happened to start. No XAML:
    /// linked into the tests.
    /// </summary>
    internal static class QuickAccessTabs
    {
        public const string PointId = "quickaccess.tab";

        /// <summary>
        /// The most plugin tabs the strip shows, after the built-in ones. Quick access shows four tabs at a time and moves
        /// along to the rest; the full menu's top bar and side rail show every tab at once, so this keeps them in reach.
        /// </summary>
        public const int MaxShown = 6;

        public static readonly ContributionPoint<QuickAccessTab, GameMenuWhere> Point = new(PointId);

        /// <summary>
        /// The plugin tabs that show here, in order, at most <see cref="MaxShown"/>. Those <paramref name="hidden"/> says
        /// the player hid (by key) are left out first, so they don't count against the cap.
        /// </summary>
        public static IReadOnlyList<QuickAccessTab> In(ContributionRegistry registry, GameMenuWhere where, Func<string, bool>? hidden = null)
        {
            var visible = registry.Visible(Point, where);
            var tabs = new List<QuickAccessTab>(Math.Min(visible.Count, MaxShown));
            foreach (var contribution in visible)
            {
                if (tabs.Count == MaxShown) break;
                if (hidden?.Invoke(contribution.Value.Key) == true) continue;
                tabs.Add(contribution.Value);
            }
            return tabs;
        }

        /// <summary>Every plugin tab registered now, wherever it shows, in the registry's order (for Settings' Arrange tabs page).</summary>
        public static IReadOnlyList<QuickAccessTab> All(ContributionRegistry registry) =>
            registry.All(Point).Select(c => c.Value).ToList();
    }

    /// <summary>
    /// When a tab's rows are pulled again after <c>tab.refresh()</c>: at once when the last pull is
    /// <see cref="PluginLimits.RefreshGap"/> ago, otherwise once at the end of the gap, however many calls came in
    /// between. Used on the plugin's thread. No XAML: linked into the tests.
    /// </summary>
    internal sealed class RefreshGate
    {
        private DateTime _last = DateTime.MinValue;
        private bool _waiting;

        /// <summary>
        /// A refresh was asked for at <paramref name="now"/>: how long to wait before pulling (zero: now), or null when a
        /// pull is waiting already and this one merges into it.
        /// </summary>
        public TimeSpan? Ask(DateTime now)
        {
            if (_waiting) return null;
            var due = _last + PluginLimits.RefreshGap;
            if (now >= due) return TimeSpan.Zero;
            _waiting = true;
            return due - now;
        }

        /// <summary>The rows were pulled at <paramref name="now"/> (for a refresh, the tab coming on screen, or a change).</summary>
        public void Pulled(DateTime now)
        {
            _last = now;
            _waiting = false;
        }
    }
}
