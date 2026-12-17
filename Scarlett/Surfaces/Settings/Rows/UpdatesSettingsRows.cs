using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Updates and about: the version, updates and the handheld's drivers, then troubleshooting, then about
    /// Scarlett, a group of rows each. The update check, repair and the tour are the shell's; the recent log is a page of
    /// its own here.
    /// </summary>
    internal sealed partial class UpdatesSettingsRows : SettingsRowsBase
    {
        public UpdatesSettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.UpdatesId, rail: 1100, hub: 1200,
                () => new(L10n.Get("UpdatesAndAbout"), "\uE895", UpdatesSummary));
            AddRows("updates", SettingsViewModel.UpdatesId, 0, UpdateRows);
            AddRows("updates.troubleshooting", SettingsViewModel.UpdatesId, 50, TroubleshootingRows);
            AddRows("updates.about", SettingsViewModel.UpdatesId, 100, AboutRows);
        }

        /// <summary>The version, the update check, the handheld's drivers on an Ally or a Legion Go, and how updates come (updates).</summary>
        private PadRow[] UpdateRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Updates")),
                new() { Label = L10n.Get("Version"), Glyph = "", Fact = true, Value = () => AppVersion },
                new() { Label = L10n.Get("CheckForUpdates"), Glyph = "", Value = () => UpdateCheck.StatusText,
                    Detail = L10n.Get("CheckForUpdatesDescription"),
                    Invoke = Shell.CheckForUpdate },
                ChannelRow(),
                .. DriverRows(),
                new() { Label = L10n.Get("InstallUpdatesAutomatically"), Glyph = "",
                    Detail = L10n.Get("InstallUpdatesAutomaticallyDescription"),
                    IsOn = () => d.AutoUpdate, Adjust = dir => { d.AutoUpdate = !d.AutoUpdate; Saved(nameof(d.AutoUpdate)); } },
                new() { Label = L10n.Get("UpdateMessages"), Glyph = "",
                    Detail = L10n.Get("UpdateMessagesDescription"),
                    IsOn = () => d.UpdateNotify, Adjust = _ => { d.UpdateNotify = !d.UpdateNotify; Saved(nameof(d.UpdateNotify)); } },
                new() { Label = L10n.Get("WhatSNew"), Glyph = "", Detail = L10n.Get("OpenTheReleaseNotesOnGitHub"),
                    Invoke = () => Host.OpenUri(ExperimentalFeatures.Channel == UpdateChannel.Experimental
                        ? UpdateCheck.AllReleasesPage : UpdateCheck.ReleasesPage) },
            ];
        }

        /// <summary>
        /// Stable or Experimental: which releases the update check offers, and whether the features in
        /// <see cref="ExperimentalFeatures"/> are on. A change rebuilds Settings (gated rows come and go) and checks again.
        /// </summary>
        private PadRow ChannelRow()
        {
            var d = SettingsStore.Data;
            UpdateChannel[] channels = [UpdateChannel.Stable, UpdateChannel.Experimental];
            static string Describe(UpdateChannel channel) =>
                L10n.Get(channel == UpdateChannel.Experimental ? "UpdateChannelExperimentalDescription" : "UpdateChannelStableDescription");
            UIElement Preview(UpdateChannel channel) => new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = Describe(channel), FontSize = TypeRamp.Body, TextWrapping = TextWrapping.WrapWholeWords, Foreground = new SolidColorBrush(Palette.Text) },
                    new TextBlock { Text = L10n.Get("UpdateChannelKeepsBuild"), FontSize = TypeRamp.Body, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Foreground = new SolidColorBrush(Palette.Text) },
                },
            };
            return new()
            {
                Label = L10n.Get("UpdateChannel"), Glyph = "\uE8AB",
                Detail = $"{Describe(ExperimentalFeatures.Channel)} {L10n.Get("UpdateChannelKeepsBuild")}",
                Options = [L10n.Get("UpdateChannelStable"), L10n.Get("UpdateChannelExperimental")],
                Selected = () => Array.IndexOf(channels, ExperimentalFeatures.Channel),
                PreviewOption = i => Preview(channels[i]),
                Choose = i =>
                {
                    d.UpdateChannel = ExperimentalFeatures.Saved(channels[i]);
                    Saved(nameof(d.UpdateChannel));
                    DebugLogger.Log($"[Update] channel: {channels[i]}");
                    // The shell checks GitHub again on the new channel (ShellPage.Settings.cs); the rows the
                    // channel gates come and go.
                    Settings.Rebuild();
                },
            };
        }

        /// <summary>The recent log and repairing Scarlett, for when something goes wrong (updates.troubleshooting).</summary>
        private PadRow[] TroubleshootingRows() =>
        [
            PadRow.Section(L10n.Get("Troubleshooting")),
            new() { Label = L10n.Get("RecentLog"), Glyph = "", OpensPage = true, Detail = L10n.Get("RecentLogDescription"),
                Invoke = OpenDiagnosticLog },
            new() { Label = L10n.Get("RepairScarlett"), Glyph = "", Detail = L10n.Get("RepairScarlettDescription"),
                Invoke = Shell.RepairScarlett },
        ];

        /// <summary>The tour, the Discord, the licence and thanks (updates.about).</summary>
        private PadRow[] AboutRows() =>
        [
            PadRow.Section(L10n.Get("About")),
            new() { Label = L10n.Get("TakeTheTour"), Glyph = "", Detail = L10n.Get("TakeTheTourDescription"),
                Invoke = Shell.RestartWelcomeTour },
            new() { Label = L10n.Get("ScarlettOnDiscord"), Glyph = "", Detail = L10n.Get("ScarlettOnDiscordDescription"),
                Value = () => UpdateCheck.DiscordInvite.Replace("https://", ""),
                Invoke = () => Host.OpenUri(UpdateCheck.DiscordInvite),
                Preview = DiscordPreview },
            new() { Label = L10n.Get("License"), Glyph = "", Fact = true, Value = () => L10n.Get("MIT"), Detail = L10n.Get("LicenseDescription") },
            new() { Label = L10n.Get("ThanksToOmniConsole"), Glyph = "", Fact = true, Detail = L10n.Get("ThanksToOmniConsoleDescription") },
        ];

        /// <summary>The recent log page, latest entries first, with a way to copy it.</summary>
        private void OpenDiagnosticLog()
        {
            string[] lines;
            try { lines = DebugLogger.RecentLines(); }
            catch (IOException) { Host.ShowToast(L10n.Get("CouldnTReadTheLatestLog"), NoticeKind.Error); return; }
            var panel = new PadPanel(PanelSide.Full, L10n.Get("RecentLog"), L10n.Get("LatestEntriesFirst"), settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("CopyRecentLog"), Enabled = lines.Length > 0, Invoke = () =>
                    {
                        var data = new DataPackage();
                        data.SetText(string.Join(Environment.NewLine, lines));
                        Clipboard.SetContent(data);
                        Host.ShowToast(L10n.Get("LogCopied"));
                    } }
            };
            if (lines.Length == 0) rows.Add(PadRow.Section(L10n.Get("NoLogEntriesYet")));
            rows.AddRange(lines.Reverse().Select(line => new PadRow { Label = line, PreviewDetail = line }));
            panel.List.SetRows(rows);
            Settings.OpenPage(panel, L10n.Get("RecentLog"), wide: true);
        }

        /// <summary>"0.1.10 · Up to date".</summary>
        private static string UpdatesSummary() => $"{AppVersion} · {UpdateCheck.StatusText}";

        /// <summary>A QR code of the Discord invite, to join from a phone.</summary>
        private static UIElement DiscordPreview()
        {
            var code = new Image { Width = 180, Height = 180, HorizontalAlignment = HorizontalAlignment.Left };
            _ = ShowDiscordCodeAsync(code);
            return new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    code,
                    new TextBlock { Text = L10n.Get("ScanWithYourPhone"), FontSize = TypeRamp.Body, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.Text) },
                },
            };

            static async Task ShowDiscordCodeAsync(Image image)
            {
                try { await PhoneCode.ShowAsync(image, new Uri(UpdateCheck.DiscordInvite)); }
                catch (Exception ex) { DebugLogger.Log($"[Settings] QR code: {ex.GetType().Name}"); }
            }
        }

        private static string AppVersion
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            }
        }
    }
}
