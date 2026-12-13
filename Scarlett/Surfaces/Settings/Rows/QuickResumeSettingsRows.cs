using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Quick Resume: suspending games when switching, where Quick Resume sits on Home, and gameplay clips, a
    /// group of rows each. How the controller comes back after sleep is under Sleep (<see cref="SleepSettingsRows"/>).
    /// </summary>
    internal sealed class QuickResumeSettingsRows : SettingsRowsBase
    {
        /// <summary>Home → Quick Resume → Position, in the order Settings lists them.</summary>
        private static readonly string[] QuickResumePositions = { "row", "strip", "dock" };
        /// <summary>Home → Gameplay clips, in the order Settings lists them.</summary>
        private static readonly string[] ClipPlaces = { "both", "home", "menu", "off" };

        public QuickResumeSettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.QuickResumeId, rail: 400, hub: 100,
                () => new(L10n.Get("QuickResume"), "\uE768", QuickResumeSummary));
            AddRows("quickResume", SettingsViewModel.QuickResumeId, 0, QuickResumeRows);
            AddRows("quickResume.onHome", SettingsViewModel.QuickResumeId, 100, OnHomeRows);
            AddRows("quickResume.clips", SettingsViewModel.QuickResumeId, 200, ClipRows);
        }

        private static string[] QuickResumePositionLabels() => new[] { L10n.Get("Row"), L10n.Get("Strip"), L10n.Get("Panel") };
        private static string[] ClipPlaceLabels() => new[] { L10n.Get("HomeAndMenu"), L10n.Get("HomeOnly"), L10n.Get("InGameMenuOnly"), L10n.Get("Off") };

        /// <summary>Suspend when switching games (quickResume).</summary>
        private PadRow[] QuickResumeRows()
        {
            var d = SettingsStore.Data;
            return
            [
                new() { Label = L10n.Get("SuspendWhenSwitchingGames"), Glyph = "",
                    Detail = L10n.Get("SuspendWhenSwitchingGamesDescription"),
                    IsOn = () => d.AutoSuspendOnSwitch, Adjust = _ => { d.AutoSuspendOnSwitch = !d.AutoSuspendOnSwitch; Saved(nameof(d.AutoSuspendOnSwitch)); } },
            ];
        }

        /// <summary>Where Quick Resume sits on Home, and what it shows behind it (quickResume.onHome).</summary>
        private PadRow[] OnHomeRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("OnHome")),
                new() { Label = L10n.Get("Position"), Glyph = "",
                    PreviewDetail = L10n.Get("PositionDescription"),
                    Options = QuickResumePositionLabels(),
                    Selected = () => Math.Max(0, Array.IndexOf(QuickResumePositions, d.HomeQuickResume)),
                    Choose = i => { d.HomeQuickResume = QuickResumePositions[i]; Saved(nameof(d.HomeQuickResume)); },
                    Preview = () => HomeSettingsRows.HomePreview(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle)),
                    PreviewOption = i => HomeSettingsRows.HomePreview(QuickResumePositions[i], HomeTheme.FromId(d.HomeTileStyle)) },
                new() { Label = L10n.Get("Background"), Glyph = "",
                    Detail = L10n.Get("BackgroundDescription"),
                    Options = new[] { L10n.Get("FrozenFrame"), L10n.Get("GameArt") },
                    Selected = () => d.QuickResumeFrameHero ? 0 : 1,
                    Choose = i => { d.QuickResumeFrameHero = i == 0; Saved(nameof(d.QuickResumeFrameHero)); } },
            ];
        }

        /// <summary>Gameplay clips: where they show, and where they start (quickResume.clips).</summary>
        private PadRow[] ClipRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Clips")),
                new() { Label = L10n.Get("GameplayClips"), Glyph = "",
                    Detail = L10n.Get("GameplayClipsDescription"),
                    Options = ClipPlaceLabels(),
                    Selected = () => Math.Max(0, Array.IndexOf(ClipPlaces, d.QuickResumeClipsWhere)),
                    Choose = i => { d.QuickResumeClipsWhere = ClipPlaces[i]; Saved(nameof(d.QuickResumeClipsWhere)); } },
                new() { Label = L10n.Get("ClipStarts"), Glyph = "", Stepper = true, Indent = true,
                    Detail = L10n.Get("ClipStartsDescription"),
                    Note = () => d.ClipsRecord ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("GameplayClips")),
                    Value = () => d.ClipsRecord ? L10n.Format("Text0SBefore", d.QuickResumeClipOffset) : "—",
                    Adjust = dir =>
                    {
                        var order = new[] { 0, 5, 10, 15, 20, 30 };
                        int i = Math.Max(0, Array.IndexOf(order, d.QuickResumeClipOffset));
                        d.QuickResumeClipOffset = order[Math.Clamp(i + dir, 0, order.Length - 1)];
                        Saved(nameof(d.QuickResumeClipOffset));
                    } },
            ];
        }

        /// <summary>"Row · Clips: Home and menu".</summary>
        private static string QuickResumeSummary()
        {
            var d = SettingsStore.Data;
            string position = QuickResumePositionLabels()[Math.Max(0, Array.IndexOf(QuickResumePositions, d.HomeQuickResume))];
            string clips = ClipPlaceLabels()[Math.Max(0, Array.IndexOf(ClipPlaces, d.QuickResumeClipsWhere))];
            return $"{position} · {L10n.Format("Clips0", clips)}";
        }
    }
}
