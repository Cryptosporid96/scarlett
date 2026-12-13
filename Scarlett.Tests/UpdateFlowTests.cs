using Scarlett.Services;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class UpdateFlowTests
    {
        [Fact]
        public void TheBaselineIs019() => Assert.Equal(new Version(0, 1, 9), UpdateFlow.Baseline);

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("garbage")]
        [InlineData("1")]
        [InlineData("0.1.x")]
        public void NothingReadableSavedMeansTheBaseline(string? saved) =>
            Assert.Equal(UpdateFlow.Baseline, UpdateFlow.LastSeen(saved));

        [Theory]
        [InlineData("0.1.10", 0, 1, 10)]
        [InlineData("0.1.10.0", 0, 1, 10)]
        [InlineData("0.2", 0, 2, 0)]
        [InlineData(" 1.0.3 ", 1, 0, 3)]
        public void SavedVersionsAreReadAsThreeParts(string saved, int major, int minor, int build)
        {
            var seen = UpdateFlow.LastSeen(saved);
            Assert.Equal(new Version(major, minor, build), seen);
            Assert.Equal(-1, seen.Revision);
        }

        [Theory]
        [InlineData(null, "0.1.10", true)]
        // 0.1.9 never saved the version it showed: updating from it to 0.2.0 is an update.
        [InlineData(null, "0.2.0", true)]
        [InlineData(null, "0.1.9", false)]
        [InlineData(null, "0.1.8", false)]
        [InlineData("garbage", "0.1.10", true)]
        [InlineData("0.1.9", "0.1.10", true)]
        [InlineData("0.1.9", "0.2.0", true)]
        [InlineData("0.1.10", "0.1.10", false)]
        [InlineData("0.1.10.0", "0.1.10", false)]
        [InlineData("0.1.10", "0.1.10.0", false)]
        [InlineData("0.1.11", "0.1.10", false)]
        [InlineData("1.0.0", "0.9.9", false)]
        public void AnUpdateIsANewerInstalledVersion(string? saved, string installed, bool update) =>
            Assert.Equal(update, UpdateFlow.IsUpdate(saved, Version.Parse(installed)));

        [Theory]
        [InlineData("0.1.10", "0.1.10")]
        [InlineData("0.1.10.0", "0.1.10")]
        [InlineData("0.1.10.7", "0.1.10")]
        [InlineData("0.2", "0.2.0")]
        [InlineData("1.0.0", "1.0.0")]
        public void VersionsAreFormattedWithThreeParts(string version, string text) =>
            Assert.Equal(text, UpdateFlow.Format(Version.Parse(version)));

        [Fact]
        public void AFormattedVersionReadsBackAsTheSameVersion()
        {
            var version = new Version(0, 1, 10, 0);
            Assert.Equal(new Version(0, 1, 10), UpdateFlow.LastSeen(UpdateFlow.Format(version)));
            Assert.False(UpdateFlow.IsUpdate(UpdateFlow.Format(version), version));
        }

        [Fact]
        public void PendingKeepsCatalogueOrderAndLeavesOutSeenIds()
        {
            var catalogue = new[] { "sleep", "download-mode", "hold-shortcuts", "emulated" };
            Assert.Equal(new[] { "download-mode", "emulated" }, UpdateFlow.Pending(catalogue, new[] { "emulated-x", "hold-shortcuts", "sleep" }));
        }

        [Fact]
        public void NothingSeenLeavesTheWholeCataloguePending()
        {
            var catalogue = new[] { "sleep", "emulated" };
            Assert.Equal(catalogue, UpdateFlow.Pending(catalogue, null));
            Assert.Equal(catalogue, UpdateFlow.Pending(catalogue, Array.Empty<string>()));
        }

        [Fact]
        public void EverythingSeenLeavesNothingPending()
        {
            Assert.Empty(UpdateFlow.Pending(new[] { "sleep" }, new[] { "sleep", "old" }));
            Assert.Empty(UpdateFlow.Pending(Array.Empty<string>(), null));
        }

        /// <summary>The feature steps' ids, in FeatureSteps.Catalogue's order.</summary>
        private static readonly string[] StepIds =
        {
            FeatureStepIds.EnhancedSleep, FeatureStepIds.HoldShortcuts, FeatureStepIds.EmulatedGames, FeatureStepIds.SettingsLayout,
            FeatureStepIds.Colors, FeatureStepIds.LegionControl, FeatureStepIds.LegionPowerLevels, FeatureStepIds.EnhancedSleepCompat,
            FeatureStepIds.LegionEnhancedSleep, FeatureStepIds.SleepAnimation, FeatureStepIds.Hibernate,
            FeatureStepIds.PanelOff, FeatureStepIds.LegionControllerReconnect, FeatureStepIds.AchievementPopups, FeatureStepIds.QuickAccess,
            FeatureStepIds.Discord,
        };

        /// <summary>Every 0.2.0 step, as an update from 0.2.0 has them saved.</summary>
        private static readonly string[] Seen020 =
            { "enhanced-sleep", "hibernate", "sleep-animation", "hold-shortcuts", "emulated-games", "settings-layout", "discord" };

        /// <summary>0.2.0's steps that are first-run setup only from 0.2.1 on.</summary>
        private static readonly string[] SetupOnly020 = { "enhanced-sleep", "hold-shortcuts", "emulated-games", "settings-layout" };

        /// <summary>
        /// 0.2.0's sleep animation and Hibernate: on the update screen only with the compatibility page (an Ally) or the
        /// Legion Go's Enhanced sleep set-up.
        /// </summary>
        private static readonly string[] AfterSleepCompat = { "sleep-animation", "hibernate" };

        /// <summary>
        /// What the update screen offers someone coming from 0.2.0 or earlier: 0.2.1's steps, 0.2.2's colors, 0.2.4's
        /// Quick access, 0.2.5's Legion Go pages and screen-off set-up and 0.2.8's Legion Go gamepad set-up (each where it
        /// applies and is wanted: FeatureSteps; the sleep animation and Hibernate after the compatibility page or the
        /// Legion Go's set-up turns Enhanced sleep on), the colors first and the invitation last.
        /// </summary>
        private static readonly string[] New021 =
        {
            FeatureStepIds.Colors, FeatureStepIds.LegionControl, FeatureStepIds.LegionPowerLevels, FeatureStepIds.EnhancedSleepCompat,
            FeatureStepIds.LegionEnhancedSleep, FeatureStepIds.SleepAnimation, FeatureStepIds.Hibernate,
            FeatureStepIds.PanelOff, FeatureStepIds.LegionControllerReconnect, FeatureStepIds.AchievementPopups, FeatureStepIds.QuickAccess,
            FeatureStepIds.Discord,
        };

        /// <summary>
        /// 0.2.5's pages on an update from 0.2.1 to 0.2.4, in order, with the sleep animation and Hibernate that follow the
        /// Legion Go's Enhanced sleep set-up (FeatureSteps shows them only there).
        /// </summary>
        private static readonly string[] Legion025 =
        {
            FeatureStepIds.LegionControl, FeatureStepIds.LegionPowerLevels, FeatureStepIds.LegionEnhancedSleep,
            FeatureStepIds.SleepAnimation, FeatureStepIds.Hibernate, FeatureStepIds.PanelOff,
        };

        /// <summary>0.2.1's once-per-install steps.</summary>
        private static readonly string[] Update021 = { FeatureStepIds.EnhancedSleepCompat, FeatureStepIds.AchievementPopups };

        /// <summary>0.2.2's once-per-install steps.</summary>
        private static readonly string[] Update022 = { FeatureStepIds.Colors };

        /// <summary>0.2.4's once-per-install steps.</summary>
        private static readonly string[] Update024 = { FeatureStepIds.QuickAccess };

        /// <summary>0.2.5's once-per-install steps.</summary>
        private static readonly string[] Update025 =
        {
            FeatureStepIds.LegionControl, FeatureStepIds.LegionPowerLevels, FeatureStepIds.LegionEnhancedSleep, FeatureStepIds.PanelOff,
        };

        /// <summary>0.2.8's once-per-install steps.</summary>
        private static readonly string[] Update028 = { FeatureStepIds.LegionControllerReconnect };

        /// <summary>
        /// 0.2.5's pages and 0.2.8's, in order, as an update from 0.2.1 to 0.2.4 offers them: 0.2.8's Legion Go gamepad
        /// set-up comes straight after 0.2.5's screen-off set-up. Below Legion025 and Update028 because static fields are
        /// set in the order they are written.
        /// </summary>
        private static readonly string[] Since025 = Legion025.Concat(Update028).ToArray();

        /// <summary>Everything a 0.2.1 install has seen: 0.2.0's steps and 0.2.1's.</summary>
        private static readonly string[] Seen021 = Seen020.Concat(Update021).ToArray();

        [Fact]
        public void FeatureStepIdsNeverChange()
        {
            // Saved in SeenUpdateSteps: a renamed id would ask its step again of everyone who has answered it.
            Assert.Equal(
                new[]
                {
                    "enhanced-sleep", "hold-shortcuts", "emulated-games", "settings-layout", "colors", "legion-control",
                    "legion-power-levels", "enhanced-sleep-compat", "legion-enhanced-sleep", "sleep-animation", "hibernate",
                    "panel-off", "legion-controller-reconnect", "achievement-popups", "quick-access", "discord",
                },
                StepIds);
            Assert.Equal(StepIds.Length, StepIds.Distinct().Count());
        }

        [Fact]
        public void TheRetiredApprovalIdIsNeverUsedAgain()
        {
            // 0.2.1's test builds saved it for the approval page; the compatibility page took over under a new id.
            Assert.Equal("enhanced-sleep-approval", FeatureStepIds.EnhancedSleepApproval);
            Assert.DoesNotContain(FeatureStepIds.EnhancedSleepApproval, StepIds);
        }

        [Fact]
        public void EveryStepSaysWhichReleaseItCameInAndWhichScreensItIsOn()
        {
            Assert.Equal(StepIds.OrderBy(id => id), FeatureStepIds.Introduced.Select(step => step.Id).OrderBy(id => id));
            Assert.Equal(SetupOnly020, StepIds.Where(id => FeatureStepIds.ScreenOf(id) == StepScreen.SetupOnly));
            Assert.Equal(new[] { FeatureStepIds.Discord }, StepIds.Where(id => FeatureStepIds.ScreenOf(id) == StepScreen.EveryUpdate));
            Assert.Equal(AfterSleepCompat, StepIds.Where(id => FeatureStepIds.ScreenOf(id) == StepScreen.AfterSleepCompat));
            Assert.Equal(
                StepIds.Where(id => Update021.Contains(id) || Update022.Contains(id) || Update024.Contains(id) || Update025.Contains(id)
                    || Update028.Contains(id)),
                StepIds.Where(id => FeatureStepIds.ScreenOf(id) == StepScreen.Update));
            Assert.All(Update021, id => Assert.Equal(new Version(0, 2, 1), FeatureStepIds.Introduced.Single(step => step.Id == id).Version));
            Assert.All(Update022, id => Assert.Equal(new Version(0, 2, 2), FeatureStepIds.Introduced.Single(step => step.Id == id).Version));
            Assert.All(Update024, id => Assert.Equal(new Version(0, 2, 4), FeatureStepIds.Introduced.Single(step => step.Id == id).Version));
            Assert.All(Update025, id => Assert.Equal(new Version(0, 2, 5), FeatureStepIds.Introduced.Single(step => step.Id == id).Version));
            Assert.All(Update028, id => Assert.Equal(new Version(0, 2, 8), FeatureStepIds.Introduced.Single(step => step.Id == id).Version));
        }

        [Fact]
        public void AnIdWithoutAnEntryCountsAsAnUpdateScreenStep() =>
            Assert.Equal(StepScreen.Update, FeatureStepIds.ScreenOf("some-later-step"));

        public static TheoryData<string[]?> SeenBefore021 => new()
        {
            null,                           // 0.1.9: nothing saved
            Array.Empty<string>(),          // a dev build that saved nothing
            new[] { "enhanced-sleep", "hibernate" },                       // a dev build part-way through 0.2.0
            new[] { "enhanced-sleep", "sleep-animation", "hold-shortcuts", "emulated-games", "settings-layout", "discord" },
            Seen020,                        // 0.2.0
            Seen020.Append(FeatureStepIds.EnhancedSleepApproval).ToArray(), // 0.2.1's test builds
        };

        [Theory]
        [MemberData(nameof(SeenBefore021))]
        public void TheUpdateTo021OffersOnlyWhatIsNewInIt(string[]? seen)
        {
            var offered = UpdateFlow.Offered(StepIds, seen, inviteOff: false);
            Assert.Equal(New021, offered);
            Assert.All(SetupOnly020, id => Assert.DoesNotContain(id, offered));
        }

        [Fact]
        public void SetupOnlyStepsAreNeverOfferedWhateverWasSeen()
        {
            foreach (var seen in new string[]?[] { null, Array.Empty<string>(), Seen020, StepIds })
                Assert.All(SetupOnly020, id => Assert.DoesNotContain(id, UpdateFlow.Offered(StepIds, seen, inviteOff: false)));
        }

        [Fact]
        public void A021StepIsStillOfferedToSomeoneWhoSkips021()
        {
            // Updating from 0.2.0 straight to a later release: 0.2.1's steps were never offered, so they still are.
            var offered = UpdateFlow.Offered(StepIds, Seen020, inviteOff: false);
            Assert.All(Update021, id => Assert.Contains(id, offered));
        }

        [Fact]
        public void TheUpdateFrom021OffersTheColorsQuickAccessAndTheInvitation()
        {
            Assert.Equal(
                Since025.Prepend(FeatureStepIds.Colors).Append(FeatureStepIds.QuickAccess).Append(FeatureStepIds.Discord),
                UpdateFlow.Offered(StepIds, Seen021, inviteOff: false));
            Assert.Equal(
                Since025.Prepend(FeatureStepIds.Colors).Append(FeatureStepIds.QuickAccess), UpdateFlow.Offered(StepIds, Seen021, inviteOff: true));
        }

        [Fact]
        public void TheUpdateFrom023OffersQuickAccessOnceBeforeTheInvitation()
        {
            // 0.2.3 added no step, so its installs have what 0.2.2's have: everything but Quick access.
            var seen023 = Seen021.Concat(Update022).ToArray();
            Assert.Equal(
                Since025.Append(FeatureStepIds.QuickAccess).Append(FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, seen023, inviteOff: false));
            Assert.Equal(Since025.Concat(Update024), UpdateFlow.Offered(StepIds, seen023, inviteOff: true));
            Assert.DoesNotContain(FeatureStepIds.QuickAccess, UpdateFlow.Offered(StepIds, seen023.Concat(Update024), inviteOff: false));
        }

        [Fact]
        public void TheUpdateFrom024OffersThe025PagesOnceBeforeTheInvitation()
        {
            // Every step but 0.2.5's and 0.2.8's: the Legion Go pages and the screen-off set-up come once (where they apply:
            // FeatureSteps), then never again.
            var seen024 = StepIds.Except(Update025).Except(Update028).ToArray();
            Assert.Equal(Since025.Append(FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, seen024, inviteOff: false));
            Assert.Equal(Since025, UpdateFlow.Offered(StepIds, seen024, inviteOff: true));
            Assert.Empty(UpdateFlow.Offered(StepIds, seen024.Concat(Update025).Concat(Update028), inviteOff: true));
        }

        [Fact]
        public void TheUpdateFrom027OffersTheLegionGoGamepadSetUpOnceBeforeTheInvitation()
        {
            // Every step but 0.2.8's: the gamepad set-up comes once (on a Legion Go where it isn't set up: FeatureSteps).
            var seen027 = StepIds.Except(Update028).ToArray();
            Assert.Equal(Update028.Append(FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, seen027, inviteOff: false));
            Assert.Equal(Update028, UpdateFlow.Offered(StepIds, seen027, inviteOff: true));
            Assert.Empty(UpdateFlow.Offered(StepIds, seen027.Concat(Update028), inviteOff: true));
        }

        [Fact]
        public void TheLegionGoGamepadSetUpComesRightAfterTheScreenOffSetUp()
        {
            // After the sleep pages and the screen-off set-up, before the pages for every device.
            var ids = StepIds.ToList();
            Assert.Equal(ids.IndexOf(FeatureStepIds.PanelOff) + 1, ids.IndexOf(FeatureStepIds.LegionControllerReconnect));
            Assert.Equal(ids.IndexOf(FeatureStepIds.LegionControllerReconnect) + 1, ids.IndexOf(FeatureStepIds.AchievementPopups));
        }

        [Fact]
        public void TheColorsAreTheFirstStepAfterTheNotes()
        {
            // The notes are always the update screen's first page (UpdatePage); the colors come straight after them, so
            // the pages after show the colors chosen. The dev previews of updates from 0.2.0 and 0.2.1 have them too.
            foreach (var seen in new string[]?[]
                { null, Seen020, Seen021, UpdateFlow.SeenBy("0.2.0").ToArray(), UpdateFlow.SeenBy("0.2.1").ToArray() })
                foreach (bool inviteOff in new[] { false, true })
                    Assert.Equal(FeatureStepIds.Colors, UpdateFlow.Offered(StepIds, seen, inviteOff)[0]);
        }

        [Fact]
        public void The021StepsAreAskedOnce()
        {
            // Finishing (or setup on a fresh install) records every step as seen: only the invitation comes again.
            Assert.Equal(new[] { FeatureStepIds.Discord }, UpdateFlow.Offered(StepIds, StepIds, inviteOff: false));
            Assert.Empty(UpdateFlow.Offered(StepIds, StepIds, inviteOff: true));
        }

        [Fact]
        public void TheDiscordInvitationEndsEveryUpdateScreenUntilTurnedOff()
        {
            // Not once per install: 0.2.0 saved "discord" as seen, and it is offered all the same.
            foreach (var seen in new string[]?[] { null, Seen020, StepIds })
            {
                var offered = UpdateFlow.Offered(StepIds, seen, inviteOff: false);
                Assert.Equal(FeatureStepIds.Discord, offered.Last());
                Assert.DoesNotContain(FeatureStepIds.Discord, UpdateFlow.Offered(StepIds, seen, inviteOff: true));
            }
            Assert.Equal(New021.Where(id => id != FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, Seen020, inviteOff: true));
        }

        [Fact]
        public void TheSleepAnimationAndHibernateComeOnlyRightAfterAnEnhancedSleepPage()
        {
            // Whether or not 0.2.0 saved them as seen: someone the compatibility page (an Ally) or the Legion Go's set-up
            // turns Enhanced sleep on for may never have chosen. Each of those pages applies on one device family only, so
            // the two come straight after the pair.
            foreach (var seen in new string[]?[] { null, Seen020 })
            {
                var offered = UpdateFlow.Offered(StepIds, seen, inviteOff: true).ToList();
                int legion = offered.IndexOf(FeatureStepIds.LegionEnhancedSleep);
                Assert.Equal(offered.IndexOf(FeatureStepIds.EnhancedSleepCompat) + 1, legion);
                Assert.Equal(AfterSleepCompat, offered.Skip(legion + 1).Take(2));
            }
            // Either page still to come brings them: the Legion Go's after an Ally's compatibility page has been offered.
            var afterCompat = Seen020.Append(FeatureStepIds.EnhancedSleepCompat).ToList();
            var offeredLegion = UpdateFlow.Offered(StepIds, afterCompat, inviteOff: true).ToList();
            Assert.Equal(AfterSleepCompat, offeredLegion.Skip(offeredLegion.IndexOf(FeatureStepIds.LegionEnhancedSleep) + 1).Take(2));
            // Once both have been offered, neither comes back.
            var after = afterCompat.Append(FeatureStepIds.LegionEnhancedSleep);
            Assert.All(AfterSleepCompat, id => Assert.DoesNotContain(id, UpdateFlow.Offered(StepIds, after, inviteOff: false)));
        }

        [Fact]
        public void ThePreviewShowsWhatAnUpdateFromThatVersionWould()
        {
            Assert.Equal(Seen020.OrderBy(id => id), UpdateFlow.SeenBy("0.2.0").OrderBy(id => id));
            Assert.Equal(New021, UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy("0.2.0"), inviteOff: false));
            // Empty means 0.1.9: still none of 0.2.0's steps.
            Assert.Empty(UpdateFlow.SeenBy(""));
            Assert.Equal(New021, UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy(""), inviteOff: false));
            Assert.Equal(New021, UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy("0.1.8"), inviteOff: false));
            Assert.Equal(
                Since025.Prepend(FeatureStepIds.Colors).Append(FeatureStepIds.QuickAccess).Append(FeatureStepIds.Discord),
                UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy("0.2.1"), inviteOff: false));
            foreach (string from in new[] { "0.2.2", "0.2.3" })
                Assert.Equal(
                    Since025.Append(FeatureStepIds.QuickAccess).Append(FeatureStepIds.Discord),
                    UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy(from), inviteOff: false));
            Assert.Equal(Since025.Append(FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy("0.2.4"), inviteOff: false));
            foreach (string from in new[] { "0.2.5", "0.2.6", "0.2.7" })
                Assert.Equal(Update028.Append(FeatureStepIds.Discord), UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy(from), inviteOff: false));
            Assert.Equal(new[] { FeatureStepIds.Discord }, UpdateFlow.Offered(StepIds, UpdateFlow.SeenBy("0.2.8"), inviteOff: false));
        }
    }
}
