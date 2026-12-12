using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Drivers;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Updates and about → Drivers, on a ROG Ally or Legion Go (<see cref="DriverUpdates"/>): the newer
    /// drivers found, each installed when chosen, a newer BIOS as a link only, and the drivers kept before updates, which
    /// can be put back. While one installs a full-screen card covers Scarlett (the screen may go dark), and afterwards
    /// Scarlett asks before restarting: it never restarts by itself.
    /// </summary>
    internal sealed partial class UpdatesSettingsRows
    {
        private const string GlyphDriver = "";
        private PadPanel? _driversPage;

        /// <summary>The Drivers row, only on a handheld whose maker's catalog Scarlett reads.</summary>
        private PadRow[] DriverRows() => !DriverUpdates.Supported ? Array.Empty<PadRow>() : new PadRow[]
        {
            new() { Label = L10n.Get("Drivers"), Glyph = GlyphDriver, Detail = L10n.Get("DriversDescription"),
                Value = DriversStatus, OpensPage = true, Invoke = OpenDriversPage },
        };

        private static string DriversStatus() => DriverUpdates.Status switch
        {
            DriverUpdates.State.Checking => L10n.Get("CheckingForDriverUpdates"),
            DriverUpdates.State.Available => L10n.Format("DriverUpdatesCount0", DriverUpdates.Offers.Count),
            DriverUpdates.State.UpToDate => L10n.Get("UpToDate"),
            DriverUpdates.State.Failed => L10n.Get("CouldntCheck"),
            _ => L10n.Get("NotCheckedYet"),
        };

        private void OpenDriversPage()
        {
            var page = new PadPanel(PanelSide.Full, L10n.Get("UpdatesAndAbout"), L10n.Get("Drivers"), settingsRows: true);
            _driversPage = page;
            Action changed = () => page.DispatcherQueue.TryEnqueue(() => { if (_driversPage == page) FillDriversPage(page); });
            DriverUpdates.Changed += changed;
            page.Closed += () => { DriverUpdates.Changed -= changed; if (_driversPage == page) _driversPage = null; };
            FillDriversPage(page);
            Settings.OpenPage(page, L10n.Get("Drivers"), L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "DriversSourcesLenovo" : "DriversSourcesAsus"));
            if (DriverUpdates.Status == DriverUpdates.State.NotChecked) _ = DriverUpdates.CheckAsync();
        }

        private void FillDriversPage(PadPanel page)
        {
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("CheckForDriverUpdates"), Glyph = "", Value = DriversStatus,
                    Detail = DriverUpdates.CheckedAt is { } at ? L10n.Format("DriversLastChecked0", at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : null,
                    Blocked = () => DriverUpdates.Status == DriverUpdates.State.Checking || DriverUpdates.Installing ? L10n.Get("CheckingForDriverUpdates") : null,
                    Invoke = () => _ = DriverUpdates.CheckAsync(force: true) },
            };

            var offers = DriverUpdates.Offers;
            // The graphics driver's version even when nothing newer is offered for it, so "no update" can be checked.
            if (DriverUpdates.Graphics is { Version: { } gpu } && !offers.Any(o => o.Package.Kind == DriverKind.Graphics))
                rows.Add(new()
                {
                    Label = L10n.Get("GraphicsDriver"), Glyph = "\uE7F4", Fact = true, Value = () => gpu,
                    Detail = L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "GraphicsDriverNewestLenovo" : "GraphicsDriverNewestAsus"),
                });
            if (offers.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("DriverUpdatesSection")));
                foreach (var offer in offers)
                    rows.Add(new()
                    {
                        Label = offer.Package.Title, Glyph = GlyphDriver, Detail = OfferDetail(offer),
                        Value = () => L10n.Get("Install"),
                        Blocked = () => BlockText(DriverUpdates.Block()),
                        Invoke = () => ConfirmInstall(offer),
                    });
            }

            if (DriverUpdates.Bios is { } bios)
            {
                rows.Add(PadRow.Section(L10n.Get("Bios")));
                rows.Add(new()
                {
                    Label = L10n.Format("BiosAvailable0", bios.Version), Glyph = "",
                    Detail = L10n.Format(bios.Source == DriverSource.Lenovo ? "BiosLinkOnlyLenovo0" : "BiosLinkOnlyAsus0", bios.Installed),
                    Value = () => L10n.Get("OpenWebsite"),
                    Invoke = () => Host.OpenUri(bios.Page),
                });
            }

            var kept = DriverUpdates.Kept();
            if (kept.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("KeptDrivers")));
                foreach (var k in kept)
                    rows.Add(new()
                    {
                        Label = k.Device.Length > 0 ? k.Device : k.Title, Glyph = "",
                        Detail = L10n.Format("KeptDriverDetail01", k.Version, k.ReplacedBy),
                        Value = () => L10n.Get("PutBack"),
                        Blocked = () => BlockText(DriverUpdates.Block()),
                        Invoke = () => ConfirmRollBack(k),
                    });
            }

            rows.Add(new() { Label = L10n.Get("DriversNote"), Glyph = "", Fact = true });
            page.List.SetRows(rows);
        }

        /// <summary>"32.0.23033.5002 → 32.0.32029.2010 · ASUS · 829 MB · restart needed".</summary>
        private static string OfferDetail(DriverOffer offer)
        {
            var p = offer.Package;
            var parts = new List<string> { offer.Device.Version is { } installed ? $"{installed} → {DriverMatching.ShownVersion(p)}" : DriverMatching.ShownVersion(p) };
            parts.Add(L10n.Get(p.Source switch { DriverSource.Asus => "SourceAsus", DriverSource.Lenovo => "SourceLenovo", _ => "SourceWindowsUpdate" }));
            if (p.Size is long size && size > 0) parts.Add(size >= 1 << 30 ? $"{size / (double)(1 << 30):0.0} GB" : $"{Math.Max(1, size >> 20)} MB");
            if (p.Released is { } released) parts.Add(released.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
            if (p.NeedsRestart) parts.Add(L10n.Get("RestartNeeded"));
            return string.Join(" · ", parts);
        }

        private static string? BlockText(DriverInstallBlock block) => block switch
        {
            DriverInstallBlock.GameRunning => L10n.Get("DriverBlockedGameRunning"),
            DriverInstallBlock.GameFrozen => L10n.Get("DriverBlockedQuickResume"),
            DriverInstallBlock.OnBattery => L10n.Get("DriverBlockedOnBattery"),
            DriverInstallBlock.BatteryLow => L10n.Format("DriverBlockedBatteryLow0", DriverMatching.MinBatteryPercent),
            DriverInstallBlock.Downloading => L10n.Get("DriverBlockedDownloading"),
            DriverInstallBlock.Busy => L10n.Get("DriverBlockedBusy"),
            _ => null,
        };

        private void ConfirmInstall(DriverOffer offer)
        {
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            string version = DriverMatching.ShownVersion(offer.Package);
            Host.Confirm(PanelSide.Full, L10n.Format("InstallDriverQuestion01", offer.Package.Title, version), L10n.Get("Install"), () =>
            {
                // Checked again: the game, the charger or a download may have changed while the question was up.
                if (BlockText(DriverUpdates.Block()) is { } now) { Host.ShowToast(now); return; }
                var card = OpenInstallCard(offer.Package.Title);
                RunWithCard(card, DriverUpdates.InstallAsync(offer, (step, fraction) => card.DispatcherQueue.TryEnqueue(() => ShowStep(card, step, fraction))),
                    $"{offer.Package.Title} {version}", offer.Package.NeedsRestart);
            });
        }

        private void ConfirmRollBack(KeptDriver kept)
        {
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            Host.Confirm(PanelSide.Full, L10n.Format("PutBackDriverQuestion01", kept.Device.Length > 0 ? kept.Device : kept.Title, kept.Version), L10n.Get("PutBack"), () =>
            {
                if (BlockText(DriverUpdates.Block()) is { } now) { Host.ShowToast(now); return; }
                var card = OpenInstallCard(kept.Device.Length > 0 ? kept.Device : kept.Title);
                ShowStep(card, "approve", null);
                RunWithCard(card, DriverUpdates.RollBackAsync(kept, () => card.DispatcherQueue.TryEnqueue(() => ShowStep(card, "install", null))),
                    $"{kept.Device} {kept.Version}", needsRestart: false);
            });
        }

        /// <summary>The full-screen card while a driver installs: B does nothing, it closes when the install ends.</summary>
        private PadPanel OpenInstallCard(string title)
        {
            var card = new PadPanel(PanelSide.Full, L10n.Get("Drivers"), L10n.Format("InstallingDriver0", title)) { Back = () => { } };
            card.SetBody(new TextBlock
            {
                Text = L10n.Get("DriverStepPreparing"), FontSize = TypeRamp.Body, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Palette.Text), Margin = new Thickness(0, 12, 0, 0),
            });
            Host.OpenPanel(card);
            return card;
        }

        private static void ShowStep(PadPanel card, string step, double? fraction)
        {
            if (card.Body is not TextBlock text) return;
            text.Text = step switch
            {
                "download" => fraction is double f ? L10n.Format("DriverStepDownloading0", (int)Math.Round(f * 100)) : L10n.Get("DriverStepDownloadingNoSize"),
                "verify" => L10n.Get("DriverStepVerifying"),
                "approve" => L10n.Get("DriverStepApprove"),
                "install" => L10n.Get("DriverStepInstalling"),
                _ => L10n.Get("DriverStepPreparing"),
            };
        }

        private async void RunWithCard(PadPanel card, System.Threading.Tasks.Task<DriverScriptResult> work, string what, bool needsRestart)
        {
            DriverScriptResult result;
            try { result = await work; }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] {what}: {ex}"); result = DriverScriptResult.Failed; }
            Host.ClosePanel();
            switch (result)
            {
                case DriverScriptResult.Installed when !needsRestart:
                    Host.ShowToast(L10n.Format("DriverInstalled0", what));
                    break;
                case DriverScriptResult.Installed:
                case DriverScriptResult.InstalledNeedsRestart:
                    Host.ShowToast(L10n.Format("DriverInstalled0", what));
                    // Never restarts by itself: B leaves it for later.
                    Host.Confirm(PanelSide.Full, L10n.Get("RestartToFinishDriver"), L10n.Get("RestartNow"), PowerActions.Restart);
                    break;
                case DriverScriptResult.Declined:
                    Host.ShowToast(L10n.Get("DriverDeclined"));
                    break;
                case DriverScriptResult.DownloadFailed:
                    Host.ShowToast(L10n.Get("DriverDownloadFailed"), NoticeKind.Error);
                    break;
                case DriverScriptResult.HashMismatch or DriverScriptResult.BadSignature or DriverScriptResult.WrongSigner:
                    Host.ShowToast(L10n.Get("DriverNotTrusted"), NoticeKind.Error);
                    break;
                case DriverScriptResult.NotOffered:
                    Host.ShowToast(L10n.Get("DriverNoLongerOffered"), NoticeKind.Error);
                    _ = DriverUpdates.CheckAsync(force: true);
                    break;
                case DriverScriptResult.NoBackup:
                    Host.ShowToast(L10n.Get("KeptDriverMissing"), NoticeKind.Error);
                    break;
                default:
                    Host.ShowToast(L10n.Get("DriverInstallFailed"), NoticeKind.Error);
                    break;
            }
            if (_driversPage is { } page) FillDriversPage(page);
            Settings.Refresh();
        }
    }
}
