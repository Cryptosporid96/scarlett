using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Drivers;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Updates and about → Drivers, on a ROG Ally or Legion Go (<see cref="DriverUpdates"/>): the newer
    /// drivers found, each installed when chosen or all at once, a newer BIOS as a link only, and the drivers kept before
    /// updates, which can be put back. Installs run in the background (the user's ruling 2026-12-12, in place of a
    /// full-screen card): each row shows its own driver's step with a spinner, the page can be left and opened again, and
    /// a toast says how it ended. Scarlett asks before restarting: it never restarts by itself.
    /// </summary>
    internal sealed partial class UpdatesSettingsRows
    {
        private const string GlyphDriver = "";
        private PadPanel? _driversPage;
        private bool _driversRefreshQueued;

        /// <summary>The Drivers row, only on a handheld whose maker's catalog Scarlett reads.</summary>
        private PadRow[] DriverRows() => !DriverUpdates.Supported ? Array.Empty<PadRow>() : new PadRow[]
        {
            new() { Label = L10n.Get("Drivers"), Glyph = GlyphDriver, Detail = L10n.Get("DriversDescription"),
                Value = DriversStatus, OpensPage = true, Invoke = OpenDriversPage },
        };

        private static string DriversStatus() =>
            DriverUpdates.Installing ? L10n.Get("DriversInstalling")
            : DriverUpdates.Status switch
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
            // The list changed (a check, an install ended): rows again, the focus kept where it was.
            Action changed = () => page.DispatcherQueue.TryEnqueue(() => { if (_driversPage == page) FillDriversPage(page, keepFocus: true); });
            // A row's step changed: the rows redrawn as they are, at most once per pass of the UI thread.
            Action progress = () =>
            {
                if (_driversRefreshQueued) return;
                _driversRefreshQueued = true;
                page.DispatcherQueue.TryEnqueue(() => { _driversRefreshQueued = false; if (_driversPage == page) page.List.RefreshValues(); });
            };
            DriverUpdates.Changed += changed;
            DriverUpdates.Progress += progress;
            page.Closed += () =>
            {
                DriverUpdates.Changed -= changed;
                DriverUpdates.Progress -= progress;
                if (_driversPage == page) _driversPage = null;
            };
            FillDriversPage(page, keepFocus: false);
            Settings.OpenPage(page, L10n.Get("Drivers"), L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "DriversSourcesLenovo" : "DriversSourcesAsus"));
            if (DriverUpdates.Status == DriverUpdates.State.NotChecked) _ = DriverUpdates.CheckAsync();
        }

        private void FillDriversPage(PadPanel page, bool keepFocus)
        {
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("CheckForDriverUpdates"), Glyph = "", Value = DriversStatus,
                    Detail = DriverUpdates.CheckedAt is { } at ? L10n.Format("DriversLastChecked0", at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : null,
                    Blocked = () => DriverUpdates.Status == DriverUpdates.State.Checking ? L10n.Get("CheckingForDriverUpdates")
                        : DriverUpdates.Installing ? L10n.Get("DriverBlockedBusy") : null,
                    Invoke = () => _ = DriverUpdates.CheckAsync(force: true) },
            };
            if (DriverUpdates.RestartPending)
                rows.Add(new()
                {
                    Label = L10n.Get("RestartToFinishDrivers"), Glyph = "", Value = () => L10n.Get("RestartNow"),
                    Invoke = () => Host.Confirm(PanelSide.Full, L10n.Get("RestartToFinishDriver"), L10n.Get("RestartNow"), PowerActions.Restart),
                });

            var offers = DriverUpdates.Offers;
            var done = DriverUpdates.Done;
            // The graphics driver's version even when nothing newer is offered for it, so "no update" can be checked.
            if (DriverUpdates.Graphics is { Version: { } gpu } && !offers.Concat(done).Any(o => o.Package.Kind == DriverKind.Graphics))
                rows.Add(new()
                {
                    Label = L10n.Get("GraphicsDriver"), Glyph = "", Fact = true, Value = () => gpu,
                    Detail = L10n.Get(DriverUpdates.Maker == DriverSource.Lenovo ? "GraphicsDriverNewestLenovo" : "GraphicsDriverNewestAsus"),
                });
            if (offers.Count + done.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Get("DriverUpdatesSection")));
                if (offers.Count >= 2)
                    rows.Add(new()
                    {
                        Label = L10n.Get("InstallAll"), Glyph = GlyphDriver, Detail = L10n.Format("InstallAllDetail0", offers.Count),
                        Value = () => DriverUpdates.Installing ? L10n.Get("DriverStateInstalling") : "",
                        Busy = () => DriverUpdates.Installing,
                        Blocked = () => DriverUpdates.Installing ? null : BlockText(DriverUpdates.Block()),
                        Invoke = () =>
                        {
                            if (DriverUpdates.Installing) return;
                            StartInstall(DriverUpdates.Offers);
                        },
                    });
                foreach (var offer in offers) rows.Add(OfferRow(offer));
                foreach (var offer in done)
                {
                    string key = offer.Key;
                    rows.Add(new()
                    {
                        Label = offer.Package.Title, Glyph = "", Fact = true, Detail = DriverMatching.ShownVersion(offer.Package),
                        Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("DriverStateInstalled")),
                    });
                }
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
                {
                    string key = DriverUpdates.KeptKey(k);
                    rows.Add(new()
                    {
                        Label = k.Device.Length > 0 ? k.Device : k.Title, Glyph = "",
                        Detail = L10n.Format("KeptDriverDetail01", k.Version, k.ReplacedBy),
                        Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("PutBack")),
                        Busy = () => Spinning(DriverUpdates.StateOf(key)),
                        Note = () => FailedText(DriverUpdates.StateOf(key)),
                        Blocked = () => Running(DriverUpdates.StateOf(key)) ? null : BlockText(DriverUpdates.Block()),
                        Invoke = () => { if (!Running(DriverUpdates.StateOf(key))) ConfirmRollBack(k); },
                    });
                }
            }

            rows.Add(new() { Label = L10n.Get("DriversNote"), Glyph = "", Fact = true });
            page.List.SetRows(rows, keepFocus ? Math.Max(0, page.List.Index) : 0);
        }

        /// <summary>A newer driver: Install, or where its install is, with a spinner while it runs.</summary>
        private PadRow OfferRow(DriverOffer offer)
        {
            string key = offer.Key;
            return new()
            {
                Label = offer.Package.Title, Glyph = GlyphDriver, Detail = OfferDetail(offer),
                Value = () => StepText(DriverUpdates.StateOf(key), L10n.Get("Install")),
                Busy = () => Spinning(DriverUpdates.StateOf(key)),
                Note = () => FailedText(DriverUpdates.StateOf(key)),
                // A row whose driver is in the install running stays focusable, to read its step.
                Blocked = () => Running(DriverUpdates.StateOf(key)) ? null : BlockText(DriverUpdates.Block()),
                Invoke = () => { if (!Running(DriverUpdates.StateOf(key))) StartInstall(new[] { offer }); },
            };
        }

        private void StartInstall(IReadOnlyList<DriverOffer> offers)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            // No question first: Windows' administrator prompt is the one.
            if (!DriverUpdates.Install(offers)) Host.ShowToast(L10n.Get("DriverBlockedBusy"));
        }

        private void ConfirmRollBack(KeptDriver kept)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (BlockText(DriverUpdates.Block()) is { } reason) { Host.ShowToast(reason); return; }
            Host.Confirm(PanelSide.Full, L10n.Format("PutBackDriverQuestion01", kept.Device.Length > 0 ? kept.Device : kept.Title, kept.Version), L10n.Get("PutBack"), () =>
            {
                // Checked again: the game, the charger or a download may have changed while the question was up.
                if (BlockText(DriverUpdates.Block()) is { } now) { Host.ShowToast(now); return; }
                if (!DriverUpdates.RollBack(kept)) Host.ShowToast(L10n.Get("DriverBlockedBusy"));
            });
        }

        /// <summary>In the install running (waiting its turn or under way).</summary>
        private static bool Running(InstallState? state) =>
            state?.Step is InstallStep.Waiting or InstallStep.Downloading or InstallStep.Checking or InstallStep.Approve or InstallStep.Installing;

        private static bool Spinning(InstallState? state) =>
            state?.Step is InstallStep.Downloading or InstallStep.Checking or InstallStep.Approve or InstallStep.Installing;

        private static string? FailedText(InstallState? state) =>
            state is { Step: InstallStep.Failed, Result: { } result } ? DriverResultText(result) : null;

        /// <summary>A row's value: <paramref name="idle"/> (Install, Put back) or the step its driver is at.</summary>
        private static string StepText(InstallState? state, string idle) => state?.Step switch
        {
            InstallStep.Waiting => L10n.Get("DriverStateWaiting"),
            InstallStep.Downloading => state.Fraction is double f ? L10n.Format("DriverStateDownloading0", (int)Math.Round(f * 100)) : L10n.Get("DriverStateDownloading"),
            InstallStep.Checking => L10n.Get("DriverStateChecking"),
            InstallStep.Approve => L10n.Get("DriverStateApprove"),
            InstallStep.Installing => L10n.Get("DriverStateInstalling"),
            InstallStep.Installed => L10n.Get("DriverStateInstalled"),
            InstallStep.NeedsRestart => L10n.Get("DriverStateRestart"),
            InstallStep.Failed => L10n.Get("DriverStateTryAgain"),
            _ => idle,
        };

        /// <summary>Why a driver didn't install (or wasn't put back), for its row and the toast.</summary>
        internal static string DriverResultText(DriverScriptResult result) => result switch
        {
            DriverScriptResult.Declined => L10n.Get("DriverDeclined"),
            DriverScriptResult.DownloadFailed => L10n.Get("DriverDownloadFailed"),
            DriverScriptResult.HashMismatch or DriverScriptResult.BadSignature or DriverScriptResult.WrongSigner => L10n.Get("DriverNotTrusted"),
            DriverScriptResult.NotOffered => L10n.Get("DriverNoLongerOffered"),
            DriverScriptResult.NoBackup => L10n.Get("KeptDriverMissing"),
            _ => L10n.Get("DriverInstallFailed"),
        };

        /// <summary>"32.0.23033.5002 → 32.0.32029.2010 · ASUS · 829 MB · restart needed".</summary>
        private static string OfferDetail(DriverOffer offer)
        {
            var p = offer.Package;
            var parts = new List<string> { offer.Device.Version is { } installed ? $"{installed} → {DriverMatching.ShownVersion(p)}" : DriverMatching.ShownVersion(p) };
            parts.Add(L10n.Get(p.Source switch { DriverSource.Asus => "SourceAsus", DriverSource.Lenovo => "SourceLenovo", _ => "SourceWindowsUpdate" }));
            if (p.Size is long size && size > 0) parts.Add(size >= 1 << 30 ? $"{size / (double)(1 << 30):0.0} GB" : $"{Math.Max(1, size >> 20)} MB");
            if (p.Released is { } released) parts.Add(released.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
            if (p.NeedsRestart) parts.Add(L10n.Get("RestartNeeded"));
            if (p.Kind == DriverKind.Graphics) parts.Add(L10n.Get("ScreenMayBlink"));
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
    }
}
