using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The theme preview and the Keep theme prompt (docs/theme-packages.md, sections 4 and 5), the parts that need no
    /// window: the prompt's countdown, which sleep pauses; View on its own, which opens the preview's dialog and never
    /// takes the recovery panel's View and ≡ hold; the preview's two-minute timeout; where a preview puts the player; and
    /// what a crash during a preview or with the prompt up leaves for the next start.
    /// </summary>
    public sealed class ThemePreviewFlowTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-preview-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        // ── The Keep theme prompt's countdown ────────────────────────────────

        /// <summary>Looks at the clock every quarter second from <paramref name="from"/> for <paramref name="ms"/>; returns the time after.</summary>
        private static long Run(KeepPromptClock clock, long from, long ms, bool asleep = false)
        {
            long now = from;
            for (long t = 250; t <= ms; t += 250)
            {
                now = from + t;
                clock.Look(now, asleep);
            }
            return now;
        }

        [Fact]
        public void ThePromptCountsDownFifteenSecondsThenGoesBack()
        {
            var clock = new KeepPromptClock();
            clock.Start(1000);
            Assert.Equal(15, clock.SecondsLeft);
            Assert.False(clock.Expired);

            Assert.False(clock.Look(1250, asleep: false));
            Assert.Equal(15, clock.SecondsLeft);
            long now = Run(clock, 1250, 750);
            Assert.Equal(14, clock.SecondsLeft);
            Assert.True(clock.Look(now + 1000, asleep: false));
            Assert.Equal(13, clock.SecondsLeft);

            now = Run(clock, now + 1000, 12_750);
            Assert.Equal(1, clock.SecondsLeft);
            Assert.False(clock.Expired);
            Run(clock, now, 250);
            Assert.True(clock.Expired);
            Assert.Equal(0, clock.SecondsLeft);
        }

        [Fact]
        public void SleepPausesTheCountdownAndItResumesWithWhatWasLeft()
        {
            var clock = new KeepPromptClock();
            clock.Start(0);
            long now = Run(clock, 0, 5000);
            Assert.Equal(10, clock.SecondsLeft);

            // Scarlett's own sleep: the countdown stands, however long it lasts.
            now = Run(clock, now, 60_000, asleep: true);
            Assert.Equal(10, clock.SecondsLeft);

            // Windows slept the device under Scarlett: one look, a long time after the last, counts for nothing.
            now += 3_600_000;
            clock.Look(now, asleep: false);
            Assert.Equal(10, clock.SecondsLeft);

            // Awake again: the ten seconds left run out.
            now = Run(clock, now, 9750);
            Assert.False(clock.Expired);
            Run(clock, now, 250);
            Assert.True(clock.Expired);
        }

        [Fact]
        public void AGapUpToFiveSecondsCountsALongerOneIsASleep()
        {
            var clock = new KeepPromptClock();
            clock.Start(0);
            clock.Look(KeepPromptClock.SleptAfterMs, asleep: false);
            Assert.Equal(10, clock.SecondsLeft);
            clock.Look(KeepPromptClock.SleptAfterMs * 2 + 1, asleep: false);
            Assert.Equal(10, clock.SecondsLeft);
        }

        // ── View on its own ──────────────────────────────────────────────────

        /// <summary>Feeds the polls in order: "V" View alone, "VM" View and ≡, "M" ≡ alone, "A" another button, "" nothing. Returns the polls that said yes.</summary>
        private static List<int> Feed(ViewAlone view, params string[] polls)
        {
            var yes = new List<int>();
            for (int i = 0; i < polls.Length; i++)
            {
                string p = polls[i];
                bool viewDown = p.Contains('V');
                bool others = p.Replace("V", "").Length > 0;
                if (view.Update(viewDown, others, counting: true)) yes.Add(i);
            }
            return yes;
        }

        [Fact]
        public void ViewPressedAloneOpensTheDialogAsItIsLetGo()
        {
            var view = new ViewAlone();
            Assert.Equal(new[] { 3 }, Feed(view, "", "V", "V", "", ""));
            // Once per press, and again for the next.
            Assert.Equal(new[] { 2 }, Feed(view, "V", "V", "", "", ""));
        }

        [Fact]
        public void ViewWithMenuIsTheRecoveryHoldNeverTheDialog()
        {
            var view = new ViewAlone();
            // View first, then ≡ for the hold, let go in either order.
            Assert.Empty(Feed(view, "V", "VM", "VM", "VM", "V", ""));
            Assert.Empty(Feed(view, "V", "VM", "M", ""));
            // ≡ first, then View.
            Assert.Empty(Feed(view, "M", "VM", "V", ""));
            // A face button pressed while View is down spoils it too.
            Assert.Empty(Feed(view, "V", "VA", "V", ""));
            // Another button going down at the very poll View comes up: not alone either.
            Assert.Empty(Feed(view, "V", "A", ""));
            // And none of these spoil the next press on its own.
            Assert.Equal(new[] { 1 }, Feed(view, "V", ""));
        }

        [Fact]
        public void ViewOverAGameOrUnseenNeverCounts()
        {
            var view = new ViewAlone();
            // Down while the reader was over a game, let go in the launcher.
            Assert.False(view.Update(true, false, counting: false));
            Assert.False(view.Update(false, false, counting: true));
            // Pressed in the launcher, let go over a game.
            Assert.False(view.Update(true, false, counting: true));
            Assert.False(view.Update(false, false, counting: false));
            // The reader stopped with View down: the press is forgotten.
            Assert.False(view.Update(true, false, counting: true));
            view.Reset();
            Assert.False(view.Update(false, false, counting: true));
        }

        // ── The preview's timeout ────────────────────────────────────────────

        /// <summary>Looks every quarter second after <paramref name="from"/> up to <paramref name="to"/>; returns the first time it said leave, or -1.</summary>
        private static long Walk(PreviewIdle idle, long from, long to, bool asleep = false)
        {
            for (long now = from + 250; now <= to; now += 250)
                if (idle.Look(now, pressed: false, asleep)) return now;
            return -1;
        }

        [Fact]
        public void TwoMinutesWithoutAPressLeaveThePreview()
        {
            var idle = new PreviewIdle();
            idle.Start(0);
            Assert.Equal(PreviewIdle.LeaveAfterMs, Walk(idle, 0, 200_000));
        }

        [Fact]
        public void AnyInputStartsTheTwoMinutesAgain()
        {
            var idle = new PreviewIdle();
            idle.Start(0);
            Assert.Equal(-1, Walk(idle, 0, 100_000));
            Assert.False(idle.Look(100_250, pressed: true, asleep: false));
            // Two minutes after the press, not after the start.
            Assert.Equal(100_250 + PreviewIdle.LeaveAfterMs, Walk(idle, 100_250, 400_000));
        }

        [Fact]
        public void ScarlettsSleepAndTheWakeCountAsAPress()
        {
            var idle = new PreviewIdle();
            idle.Start(0);
            Assert.Equal(-1, Walk(idle, 0, 110_000));
            // However long Scarlett's sleep lasts, the preview is still up after it, for two minutes more.
            Assert.Equal(-1, Walk(idle, 110_000, 1_000_000, asleep: true));
            Assert.Equal(1_000_000 + PreviewIdle.LeaveAfterMs, Walk(idle, 1_000_000, 2_000_000));
        }

        [Fact]
        public void ASleepUnderScarlettCountsAsAPress()
        {
            var idle = new PreviewIdle();
            idle.Start(0);
            Assert.Equal(-1, Walk(idle, 0, 110_000));
            // Windows slept the device: one look an hour after the last is the wake.
            long woke = 110_000 + 3_600_000;
            Assert.False(idle.Look(woke, pressed: false, asleep: false));
            Assert.Equal(woke + PreviewIdle.LeaveAfterMs, Walk(idle, woke, woke + 200_000));
        }

        // ── Where a preview puts the player ──────────────────────────────────

        [Fact]
        public void APreviewLandsOnHomeWithSettingsAndOverlaysClosedAndThePicksKept()
        {
            var saved = new ShellState
            {
                ThemeId = ThemeLoader.DefaultId,
                Tab = ShellTabs.Library,
                Cursor = new CursorState(false, "settings-list", 3, "theme:example.midnight"),
                Picks = new Dictionary<string, string> { [ShellTabs.Home] = "steam:504230" },
                Library = new LibraryState("installed", "Name", null),
                Overlays = { new OverlayState(Overlays.GamePage, "Celeste", "steam:504230") },
                Settings = new SettingsState("appearance", "Midnight", true, new Dictionary<string, string>(), "example.midnight"),
            };
            var landing = PreviewLanding.Of(saved);

            Assert.Equal(ShellTabs.Home, landing.Tab);
            Assert.Null(landing.Cursor);
            Assert.Empty(landing.Overlays);
            Assert.Null(landing.Settings);
            Assert.Equal(saved.Picks, landing.Picks);
            Assert.Equal(saved.Library, landing.Library);
            // The state as saved is what Leave puts back: untouched.
            Assert.Equal(ShellTabs.Library, saved.Tab);
            Assert.Single(saved.Overlays);
            Assert.Equal("example.midnight", saved.Settings!.ThemePage);
        }

        // ── A crash during a preview or with the prompt up ───────────────────

        private ThemeStore Store() => new(_root, PackageArchiveTests.Official);

        private void Install(params string[] ids)
        {
            var store = Store();
            foreach (string id in ids)
                Assert.Equal(StoreResult.Done, store.Install(store.Check(new MemoryStream(PackageArchiveTests.GoodTheme(id).Build()))));
        }

        [Fact]
        public void ACrashWithThePromptUpStartsInTheThemeSelectedAndCountsAgainstNeither()
        {
            Install("example.dusk", "example.midnight");
            Store().Select("example.dusk");
            Store().BeginStart();
            Store().ShellInteractive();

            // Apply: midnight pending, the prompt up; Scarlett ends before Keep, again and again.
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(StoreResult.Done, Store().Propose("example.midnight"));
                var start = Store().BeginStart();
                Assert.Equal(new StartPlan("example.dusk", null), start);
                Assert.Null(Store().PendingId);
                // The shell came up: the start finished (or a preview or a prompt cleared the marker early).
                Store().ShellInteractive();
            }
            Assert.Equal("example.dusk", Store().SelectedId);
        }

        [Fact]
        public void APreviewWritesNothingSoACrashInItLeavesTheSelectionAlone()
        {
            Install("example.midnight");
            Store().Select("example.midnight");
            string index = File.ReadAllText(Path.Combine(_root, ThemeIndex.FileName));

            // Each start ends during a preview of Scarlett Default, the start set aside as the preview began.
            for (int i = 0; i < 4; i++)
            {
                var start = Store();
                Assert.Equal(new StartPlan("example.midnight", null), start.BeginStart());
                start.SetStartAside();
            }
            Assert.Equal(index, File.ReadAllText(Path.Combine(_root, ThemeIndex.FileName)));
            Assert.Equal("example.midnight", Store().SelectedId);
        }

        [Fact]
        public void WithoutSettingTheStartAsideATrialInTheFirstSecondsWouldCountAgainstTheThemeSelected()
        {
            // What SetStartAside prevents: two starts in a row that end in a preview before the ten seconds were up
            // would make the theme selected (which started properly) fall back.
            Install("example.midnight");
            Store().Select("example.midnight");
            Assert.Equal(new StartPlan("example.midnight", null), Store().BeginStart());
            Assert.Equal(new StartPlan("example.midnight", null), Store().BeginStart());
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.midnight"), Store().BeginStart());
        }

        [Fact]
        public void TheThemeCheckedBeforeARebuildSaysWhetherItCanBeUsed()
        {
            Install("example.midnight");
            var store = Store();
            var fine = ThemeStart.ForRebuild("example.midnight", store.Load("example.midnight"));
            Assert.Equal("example.midnight", fine.ThemeId);
            Assert.Null(fine.NotUsedId);
            Assert.False(fine.Marked);

            var missing = ThemeStart.ForRebuild("example.gone", store.Load("example.gone"));
            Assert.Equal(ThemeLoader.DefaultId, missing.ThemeId);
            Assert.Equal("example.gone", missing.NotUsedId);
            Assert.Equal(ThemeStartNote.CantBeUsed, missing.Note);
        }
    }
}
