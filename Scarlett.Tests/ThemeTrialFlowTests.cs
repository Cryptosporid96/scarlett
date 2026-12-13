using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The theme preview's and the Keep theme prompt's decisions (ThemeTrialFlow, docs/theme-packages.md, sections 4 and
    /// 5): which state follows which event, and what each way out draws and where it lands. MainWindow.Preview.cs only
    /// carries these out.
    /// </summary>
    public sealed class ThemeTrialFlowTests
    {
        private static readonly ThemeStartState Midnight = new("example.midnight", null, null, ThemeStartNote.None, true);
        private static readonly ShellState ThemePage = new() { ThemeId = "example.midnight", Tab = ShellTabs.Home };
        private static readonly ShellState LaterPlace = new() { ThemeId = "scarlett.blades" };

        /// <summary>A flow with a preview of Blades shown at <paramref name="now"/>, begun from the theme's page with Midnight in use.</summary>
        private static ThemeTrialFlow Previewing(long now = 0)
        {
            var flow = new ThemeTrialFlow();
            Assert.Equal(PreviewAsk.Build, flow.AskPreview("scarlett.blades", null, "example.midnight"));
            Assert.True(flow.PreviewBuilding(Midnight));
            flow.PlaceSaved(ThemePage);
            flow.PreviewShown(now);
            return flow;
        }

        /// <summary>Looks at the clock every quarter second for <paramref name="ms"/> with the same readings; the last answer.</summary>
        private static TrialTick Run(ThemeTrialFlow flow, ref long now, long ms, bool input = false, bool asleep = false, TrialFront front = TrialFront.Scarlett)
        {
            var tick = TrialTick.Nothing;
            for (long t = 250; t <= ms; t += 250)
            {
                now += 250;
                tick = flow.Look(now, input, asleep, front);
                if (tick is TrialTick.LeavePreview or TrialTick.GoBack) return tick;
            }
            return tick;
        }

        // ── Starting a preview ───────────────────────────────────────────────

        [Fact]
        public void PreviewingTheThemeShownIsNothingAndThePromptMakesItWait()
        {
            var flow = new ThemeTrialFlow();
            Assert.Equal(PreviewAsk.AlreadyShown, flow.AskPreview("example.midnight", null, "example.midnight"));

            flow = Previewing();
            Assert.Equal(PreviewAsk.AlreadyShown, flow.AskPreview("scarlett.blades", "scarlett.blades", "scarlett.blades"));
            // During a preview the theme in use (drawn before) can be previewed: that moves to it.
            Assert.Equal(PreviewAsk.Build, flow.AskPreview("example.midnight", "scarlett.blades", "scarlett.blades"));

            Assert.True(flow.ApplyPreview("scarlett.blades", "Blades", 0));
            Assert.Equal(PreviewAsk.Busy, flow.AskPreview("example.midnight", null, "scarlett.blades"));
            Assert.False(flow.CanPropose);
        }

        [Fact]
        public void MovingToAnotherThemeKeepsWhereTheFirstBeganAndTheThemeBefore()
        {
            var flow = Previewing();
            Assert.False(flow.PreviewBuilding(ThemeStartState.ScarlettDefault));
            flow.PlaceSaved(LaterPlace);
            Assert.Equal(TrialStage.Previewing, flow.Stage);
            Assert.Same(Midnight, flow.Before);
            Assert.Same(ThemePage, flow.Return);

            var exit = flow.Leave()!;
            Assert.Same(Midnight, exit.Draw);
            Assert.Same(ThemePage, exit.Land);
            Assert.False(exit.DropPending);
            Assert.Equal(TrialStage.None, flow.Stage);
        }

        [Fact]
        public void AFirstPreviewNotBuiltLeavesNoTrialAMoveKeepsTheOneOn()
        {
            var flow = new ThemeTrialFlow();
            bool first = flow.PreviewBuilding(Midnight);
            flow.PreviewNotBuilt(first);
            Assert.Equal(TrialStage.None, flow.Stage);
            Assert.Null(flow.Before);

            flow = Previewing();
            first = flow.PreviewBuilding(ThemeStartState.ScarlettDefault);
            flow.PreviewNotBuilt(first);
            Assert.Equal(TrialStage.Previewing, flow.Stage);
            Assert.Same(Midnight, flow.Before);
        }

        // ── Ways out of the preview ──────────────────────────────────────────

        [Fact]
        public void TwoMinutesWithoutAPressInScarlettLeave()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, PreviewIdle.LeaveAfterMs - 250));
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250));
        }

        [Fact]
        public void InputInScarlettKeepsThePreviewInputInAGameDoesNot()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 3 * PreviewIdle.LeaveAfterMs, input: true));

            // A game in front: input there doesn't count, and the two minutes run out.
            flow = Previewing(now);
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, PreviewIdle.LeaveAfterMs, input: true, front: TrialFront.Game));
        }

        [Fact]
        public void AfterAGameWasInFrontThePreviewEndsAsSoonAsScarlettIsBack()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 2000, front: TrialFront.Game));
            Assert.True(flow.LeaveWhenInFront);
            // Another program between the game and Scarlett (a pop-up) changes nothing.
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 1000, front: TrialFront.Other));
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250, input: true));
            // The player stays where they came back to (Home), not on the theme's page.
            var exit = flow.Leave()!;
            Assert.Same(Midnight, exit.Draw);
            Assert.Null(exit.Land);
        }

        [Fact]
        public void TheDialogsLeaveAndTheTwoMinutesGoBackToTheThemesPage()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, PreviewIdle.LeaveAfterMs));
            Assert.Same(ThemePage, flow.Leave()!.Land);
        }

        [Fact]
        public void InputWindowsDatesLateIsStillSeen()
        {
            // A tap at t=100 that Windows' last-input time reports at t=900, dated 100, after looks at 250, 500 and 750.
            var mark = new InputMark();
            mark.Reset(0);
            Assert.False(mark.Moved(0));
            Assert.False(mark.Moved(0));
            Assert.True(mark.Moved(100));
            Assert.False(mark.Moved(100));
            // A pad press noted at its own time later still moves it.
            Assert.True(mark.Moved(1200));
        }

        [Fact]
        public void TheShellIsDrawnWholeBelowTheBar()
        {
            // 1280 × 720 (an Ally at 150 %) under a 44-high bar: the full layout, smaller, centred, below the bar.
            var (scale, left, top) = ThemePreview.BelowBar(1280, 720, 44);
            Assert.Equal(676.0 / 720, scale, 6);
            Assert.Equal(44, top);
            Assert.Equal(1280 - 2 * left, 1280 * scale, 6);
            Assert.Equal(720, 720 * scale + top, 6);
            // Not laid out yet: drawn as it is.
            Assert.Equal((1.0, 0.0, 0.0), ThemePreview.BelowBar(0, 0, 44));
        }

        [Fact]
        public void ABriefVisitByAnotherProgramDoesntEndThePreview()
        {
            // Quick Settings, Windows' Game Bar, a maker's overlay, a Steam pop-up or a consent prompt for a few seconds.
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 5000, input: true, front: TrialFront.Other));
            Assert.False(flow.LeaveWhenInFront);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 3 * PreviewIdle.LeaveAfterMs, input: true));
        }

        [Fact]
        public void ScarlettsOwnWindowsInFrontKeepThePreviewGoingWithInput()
        {
            // Quick access over Home is Scarlett's own window: browsing it for longer than two minutes keeps the preview.
            Assert.Equal(TrialFront.Scarlett, ThemeTrialFlow.Front(42, 42, _ => true));
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 3 * PreviewIdle.LeaveAfterMs, input: true, front: ThemeTrialFlow.Front(42, 42, _ => false)));
            Assert.False(flow.LeaveWhenInFront);
        }

        [Fact]
        public void OnlyALibraryGameCountsAsAGameInFront()
        {
            Assert.Equal(TrialFront.Game, ThemeTrialFlow.Front(7000, 42, pid => pid == 7000));
            Assert.Equal(TrialFront.Other, ThemeTrialFlow.Front(7001, 42, pid => pid == 7000));
            // No window in front, or the system's idle process, is nobody's.
            Assert.Equal(TrialFront.Other, ThemeTrialFlow.Front(0, 42, _ => true));
        }

        [Fact]
        public void SleepDuringAPreviewStartsTheTwoMinutesAgain()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, PreviewIdle.LeaveAfterMs - 1000));
            // Asleep for longer than two minutes: no leave while asleep, and the two minutes start again at the wake.
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 3 * PreviewIdle.LeaveAfterMs, asleep: true));
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, PreviewIdle.LeaveAfterMs - 250));
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250));
            // A gap in the looks (the device slept without Scarlett's sleep) counts the same.
            flow = Previewing(now);
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, PreviewIdle.LeaveAfterMs - 1000));
            now += 10 * PreviewIdle.LeaveAfterMs;
            Assert.Equal(TrialTick.Nothing, flow.Look(now, false, false, TrialFront.Scarlett));
        }

        [Fact]
        public void TheMenuButtonOverAGameGoesBackToScarlettWhereThePreviewEnds()
        {
            Assert.False(new ThemeTrialFlow().BackToScarlett());
            long now = 0;
            var flow = Previewing(now);
            Assert.True(flow.BackToScarlett());
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250));
            Assert.Null(flow.Leave()!.Land);
        }

        [Fact]
        public void AWayOutTheWindowCantTakeIsAskedForAgain()
        {
            // The window couldn't build the shell (a game starting): it didn't call Leave, so the flow asks again.
            long now = 0;
            var flow = Previewing(now);
            Assert.True(flow.BackToScarlett());
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250));
            Assert.Equal(TrialTick.LeavePreview, Run(flow, ref now, 250));
        }

        // ── The Keep theme prompt ────────────────────────────────────────────

        [Fact]
        public void ApplyFromThePreviewAsksAtOnceAndGoBackLandsWhereThePreviewBegan()
        {
            long now = 0;
            var flow = Previewing(now);
            Assert.True(flow.ApplyPreview("scarlett.blades", "Blades", now));
            Assert.Equal(TrialStage.Asking, flow.Stage);
            Assert.Equal("scarlett.blades", flow.AskingId);
            Assert.Equal(KeepPromptClock.Seconds, flow.SecondsLeft);
            Assert.False(flow.ApplyPreview("scarlett.blades", "Blades", now));
            Assert.Null(flow.Leave());

            var exit = flow.GoBack(timedOut: false)!;
            Assert.Same(Midnight, exit.Draw);
            Assert.Same(ThemePage, exit.Land);
            Assert.True(exit.DropPending);
            Assert.False(exit.SayWentBack);
            Assert.Equal(TrialStage.None, flow.Stage);
        }

        [Fact]
        public void ApplyAsksOnceTheShellIsUpAndTheCountdownGoesBackSayingSo()
        {
            var flow = new ThemeTrialFlow();
            Assert.True(flow.CanPropose);
            flow.Proposing("scarlett.blades", "Blades", Midnight);
            flow.PlaceSaved(ThemePage);
            Assert.True(flow.Busy);
            // Before the prompt shows there is no countdown.
            long now = 0;
            Assert.Equal(TrialTick.Nothing, Run(flow, ref now, 60_000));

            flow.Ask(now);
            Assert.Equal(TrialTick.ShowSeconds, Run(flow, ref now, 1000));
            Assert.Equal(TrialTick.GoBack, Run(flow, ref now, KeepPromptClock.Seconds * 1000));
            var exit = flow.GoBack(timedOut: true)!;
            Assert.Same(Midnight, exit.Draw);
            Assert.Same(ThemePage, exit.Land);
            Assert.True(exit.SayWentBack);
            Assert.False(flow.Busy);
        }

        [Fact]
        public void SleepPausesTheCountdown()
        {
            var flow = new ThemeTrialFlow();
            flow.Proposing("scarlett.blades", "Blades", Midnight);
            long now = 0;
            flow.Ask(now);
            Assert.NotEqual(TrialTick.GoBack, Run(flow, ref now, 60_000, asleep: true));
            Assert.Equal(KeepPromptClock.Seconds, flow.SecondsLeft);
        }

        [Fact]
        public void KeepAndAbandonEndTheTrialDrawingNothing()
        {
            var flow = Previewing();
            flow.ApplyPreview("scarlett.blades", "Blades", 0);
            flow.Kept();
            Assert.Equal(TrialStage.None, flow.Stage);
            Assert.Null(flow.GoBack(timedOut: false));
            Assert.Equal(TrialTick.Stop, flow.Look(0, false, false, TrialFront.Scarlett));

            flow = Previewing();
            flow.Abandon();
            Assert.Equal(TrialStage.None, flow.Stage);
            Assert.Null(flow.Leave());
        }

        [Fact]
        public void TheUpdateWaitsWhileATrialIsOn()
        {
            var flow = new ThemeTrialFlow();
            Assert.False(flow.Busy);
            flow = Previewing();
            Assert.True(flow.Busy);
            flow.ApplyPreview("scarlett.blades", "Blades", 0);
            Assert.True(flow.Busy);
            flow.GoBack(timedOut: false);
            Assert.False(flow.Busy);
        }

        // ── After a restart ──────────────────────────────────────────────────

        [Fact]
        public void ARestartAfterAPreviewSaysThePreviewWasntShown()
        {
            Assert.Equal("PreviewNotShownRestarted0", ThemeTrialFlow.RestartNoteKey(RebuildPurpose.Preview));
            Assert.Equal("ThemeNotAppliedRestarted0", ThemeTrialFlow.RestartNoteKey(RebuildPurpose.KeepPrompt));
            Assert.Equal("ThemeAppliedAfterRestart", ThemeTrialFlow.RestartNoteKey(RebuildPurpose.Apply));
            // Leave's or Go back's rebuild draws the theme selected all along: the plain text.
            Assert.Equal("ThemeAppliedAfterRestart", ThemeTrialFlow.RestartNoteKey(RebuildPurpose.WayBack));

            string folder = Path.Combine(Path.GetTempPath(), "scarlett-trial-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, ShellStateFile.Name);
                Assert.True(ShellStateFile.Write(path, ThemePage, "example.midnight", RebuildPurpose.Preview));
                Assert.Equal(RebuildPurpose.Preview, ShellStateFile.Take(path)!.Purpose);
                // A file written without one (before this) is a plain Apply.
                File.WriteAllText(path, $$"""{ "State": {{ThemePage.ToJson()}}, "PreviousThemeId": "example.midnight" }""");
                Assert.Equal(RebuildPurpose.Apply, ShellStateFile.Take(path)!.Purpose);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
