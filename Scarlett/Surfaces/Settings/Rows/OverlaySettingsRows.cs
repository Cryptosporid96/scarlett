using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Overlay: the detailed options behind the Command Center tile. The frame counter's setup, while it is
    /// needed, and what each style shows are a group each, under their own headings.
    /// </summary>
    internal sealed class OverlaySettingsRows : SettingsRowsBase
    {
        public OverlaySettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.OverlayId, rail: 300, hub: 400, () => new(L10n.Get("Overlay"), "\uE9D9", OverlaySummary));
            AddRows("overlay", SettingsViewModel.OverlayId, 0, OverlayRows);
            AddRows("overlay.frameCounter", SettingsViewModel.OverlayId, 100, () => FrameCounterSetupRows().ToList());
            AddRows("overlay.whatEachStyleShows", SettingsViewModel.OverlayId, 200, WhatEachStyleShowsRows);
        }

        /// <summary>Where an id sits in one of the overlay lists (the first entry when it isn't there).</summary>
        private static int IndexOf((string Id, string Key)[] list, string current) =>
            Math.Max(0, Array.FindIndex(list, x => x.Id == current));

        private static string[] Labels((string Id, string Key)[] list) => list.Select(x => list.Label(x.Id)).ToArray();

        /// <summary>The overlay's style, and where and how big it is (overlay).</summary>
        private IReadOnlyList<PadRow> OverlayRows()
        {
            var d = SettingsStore.Data;
            void Changed() { SettingsStore.Save(); OverlayService.Changed(); }
            string? OverlayOff() => d.OverlayStyle == "off" ? L10n.Get("UsedWhenTheOverlayIsOn") : null;
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("Style"), Glyph = "",
                    Detail = L10n.Get("StyleDescription"),
                    Options = Labels(OverlayService.Styles),
                    Selected = () => IndexOf(OverlayService.Styles, d.OverlayStyle),
                    Choose = i => { d.OverlayStyle = OverlayService.Styles[i].Id; Changed(); } },
                new() { Label = L10n.Get("Position"), Glyph = "",
                    Indent = true, Note = OverlayOff,
                    Options = Labels(OverlayService.Positions),
                    Selected = () => IndexOf(OverlayService.Positions, d.OverlayPos),
                    Choose = i => { d.OverlayPos = OverlayService.Positions[i].Id; Changed(); } },
                new() { Label = L10n.Get("Size"), Glyph = "",
                    Indent = true, Note = OverlayOff,
                    Options = Labels(OverlayService.Sizes),
                    Selected = () => IndexOf(OverlayService.Sizes, d.OverlaySize),
                    Choose = i => { d.OverlaySize = OverlayService.Sizes[i].Id; Changed(); } },
            };
            return rows;
        }

        /// <summary>Per style, what it shows, each on a page of its own (overlay.whatEachStyleShows).</summary>
        private IReadOnlyList<PadRow> WhatEachStyleShowsRows()
        {
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("WhatEachStyleShows")) };
            foreach (var (id, key) in OverlayService.Styles.Where(s => s.Id != "off"))
            {
                string label = L10n.Get(key);
                rows.Add(new()
                {
                    Label = label, Glyph = "", OpensPage = true,
                    Detail = L10n.Format("ChooseWhatThe0OverlayShows", label.ToLowerInvariant()),
                    Value = () => Summary(OverlayService.ItemsFor(id).Where(item => OverlayService.ItemOffered(id, item)).ToList()),
                    Invoke = () => OpenOverlayItemsPage(id, label),
                });
            }
            return rows;

            static string Summary(List<string> items) =>
                items.Count == 0 ? L10n.Get("Nothing") : items.Count <= 3
                    ? string.Join(", ", items.Select(i => OverlayService.Catalog.Label(i)))
                    : L10n.Format("0Items", items.Count);
        }

        /// <summary>
        /// The frame counter's one-time setup while this account can't read frame times (FpsService.Status): the action
        /// while it is needed; while an earlier setup waits for a sign-out, that fact and the same action, which turns it
        /// on now without signing out; nothing once it works.
        /// </summary>
        private IEnumerable<PadRow> FrameCounterSetupRows()
        {
            switch (FpsService.Status)
            {
                case "setup":
                    yield return PadRow.Section(L10n.Get("FrameCounter"));
                    yield return new() { Label = L10n.Get("SetUpFrameCounter"), Glyph = "\uEC4A",
                        Detail = L10n.Get("SetUpFrameCounterOnceDescription"),
                        Invoke = Host.RunFpsSetup };
                    break;
                case "signin":
                    yield return PadRow.Section(L10n.Get("FrameCounter"));
                    yield return new() { Label = L10n.Get("FrameCounterSetupStatus"), Glyph = "\uEC4A", Fact = true,
                        Value = () => L10n.Get("FrameCounterSignOutNeeded"),
                        Detail = L10n.Get("FrameCounterSetUpSignOutOrRestart") };
                    yield return new() { Label = L10n.Get("SetUpFrameCounter"), Glyph = "\uEC4A",
                        Detail = L10n.Get("FinishFrameCounterSetupDescription"),
                        Invoke = Host.RunFpsSetup };
                    break;
            }
        }

        private void OpenOverlayItemsPage(string style, string label)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Overlay"), label, settingsRows: true);
            panel.List.SetRows(OverlayService.Catalog.Where(item => OverlayService.ItemOffered(style, item.Id)).Select(item => new PadRow
            {
                Label = L10n.Get(item.Key),
                Detail = item.Id switch
                {
                    "temp" => L10n.Get("AddsTemperaturesNextToCpuAndGpu"),
                    FrameTimeGraph.ItemId => L10n.Get("FrameTimeGraphDescription"),
                    "framelimit" => L10n.Get("OverlayFrameLimitDescription"),
                    "clock" => L10n.Get("OverlayClockSpeedDescription"),
                    "power" => L10n.Get("OverlayPowerLimitDescription"),
                    "vram" => L10n.Get("OverlayVideoMemoryDescription"),
                    "frozen" => L10n.Get("OverlayFrozenGamesDescription"),
                    _ => null,
                },
                IsOn = () => OverlayService.ItemsFor(style).Contains(item.Id),
                Adjust = _ => OverlayService.Toggle(style, item.Id),
            }).ToList());
            Settings.OpenPage(panel, label, L10n.Format("WhatThe0OverlayShowsInThisOrder", label.ToLowerInvariant()));
        }

        /// <summary>"Off", or "Row · Top right".</summary>
        private static string OverlaySummary()
        {
            var d = SettingsStore.Data;
            string style = OverlayService.Styles.Label(d.OverlayStyle);
            return d.OverlayStyle == "off" ? style : $"{style} · {OverlayService.Positions.Label(d.OverlayPos)}";
        }
    }
}
