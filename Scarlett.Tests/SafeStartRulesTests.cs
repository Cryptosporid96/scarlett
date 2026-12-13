using Scarlett.Services;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SafeStartRulesTests
    {
        private const string Game = @"c:\xboxgames\hollow knight silksong\content\silksong.exe";
        private const string Other = @"c:\games\hades\hades.exe";
        private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        private static UncleanStart Ago(double minutes, string game = Game) => new(Now - TimeSpan.FromMinutes(minutes), game);

        [Fact]
        public void TwoWithinFiveMinutesWithTheSameGameAreASafeStart()
        {
            var decision = SafeStartRules.Decide(new[] { Ago(2), Ago(0) }, Now, Game);
            Assert.True(decision.On);
            Assert.Equal(2, decision.Count);
            Assert.Equal(TimeSpan.FromMinutes(2), decision.Span);
        }

        [Fact]
        public void TwoWithDifferentGamesAreNot()
        {
            Assert.False(SafeStartRules.Decide(new[] { Ago(2, Other), Ago(0) }, Now, Game).On);
        }

        [Fact]
        public void OneIsNot()
        {
            var decision = SafeStartRules.Decide(new[] { Ago(0) }, Now, Game);
            Assert.False(decision.On);
            Assert.Equal(1, decision.Count);
        }

        [Fact]
        public void OneOlderThanFiveMinutesDoesNotCount()
        {
            Assert.False(SafeStartRules.Decide(new[] { Ago(5.5), Ago(0) }, Now, Game).On);
            Assert.True(SafeStartRules.Decide(new[] { Ago(5), Ago(0) }, Now, Game).On); // exactly five minutes still counts
        }

        [Fact]
        public void NoGameInFrontIsNeverASafeStart()
        {
            Assert.False(SafeStartRules.Decide(new[] { Ago(1, ""), Ago(0, "") }, Now, "").On);
            Assert.False(SafeStartRules.Decide(new[] { Ago(1), Ago(0) }, Now, null).On);
        }

        [Fact]
        public void TheGameIsMatchedWhateverTheCase()
        {
            Assert.True(SafeStartRules.Decide(new[] { Ago(1, Game.ToUpperInvariant()), Ago(0) }, Now, Game).On);
        }

        [Fact]
        public void TheListKeepsTheLastFiveOldestFirst()
        {
            var starts = Enumerable.Range(1, 6).Select(i => Ago(10 - i)).ToList();
            var kept = SafeStartRules.Add(starts, Ago(0, Other));
            Assert.Equal(SafeStartRules.Kept, kept.Count);
            Assert.Equal(Other, kept[^1].Game);
            Assert.Equal(Now - TimeSpan.FromMinutes(7), kept[0].At);
            Assert.True(kept.Zip(kept.Skip(1)).All(pair => pair.First.At <= pair.Second.At));
        }

        [Fact]
        public void ScarlettAndWindowsProgramsAreNoGame()
        {
            const string own = @"C:\Program Files\WindowsApps\Scarlett_0.2.6.0_x64__abc\Scarlett.exe";
            const string windows = @"C:\WINDOWS";
            Assert.Equal("", SafeStartRules.GameKey(null, own, windows));
            Assert.Equal("", SafeStartRules.GameKey(own, own, windows));
            Assert.Equal("", SafeStartRules.GameKey(@"C:\Windows\explorer.exe", own, windows));
            Assert.Equal("", SafeStartRules.GameKey(@"C:\Windows\System32\Taskmgr.exe", own, windows));
            Assert.Equal(Game, SafeStartRules.GameKey(@"C:\XboxGames\Hollow Knight Silksong\Content\Silksong.exe", own, windows));
        }

        [Fact]
        public void TheListAndTheMarkerReadBackAsWritten()
        {
            var starts = new[] { Ago(3), Ago(1, Other), Ago(0, "") };
            Assert.Equal(starts, SafeStartRules.ReadList(SafeStartRules.WriteList(starts)));
            Assert.Empty(SafeStartRules.ReadList("not json"));
            Assert.Empty(SafeStartRules.ReadList(null));

            var marker = new RunMarker(4242, Now, "0.2.6.55");
            Assert.Equal<RunMarker?>(marker, SafeStartRules.ReadMarker(SafeStartRules.WriteMarker(marker)));
            Assert.Null(SafeStartRules.ReadMarker(""));
        }

        [Fact]
        public void TheGameHasClosedOnlyOnceNoProcessIsItsProgram()
        {
            const string path = @"C:\XboxGames\Hollow Knight Silksong\Content\Silksong.exe";
            var none = Array.Empty<RunningProcess>();
            Assert.True(SafeStartRules.GameClosed(false, path, none));
            // Still running (frozen by Quick Resume included): not closed.
            Assert.False(SafeStartRules.GameClosed(true, path, none));
            // The same program under another process (a restart, a launcher handing over): not closed, whatever the case.
            Assert.False(SafeStartRules.GameClosed(false, path, new[] { new RunningProcess("silksong", path.ToLowerInvariant()) }));
            // The same name where the path can't be read is taken for it.
            Assert.False(SafeStartRules.GameClosed(false, path, new[] { new RunningProcess("Silksong", null) }));
            // The same name in another folder is another program.
            Assert.True(SafeStartRules.GameClosed(false, path, new[] { new RunningProcess("Silksong", @"D:\Mods\Silksong.exe") }));
        }

        [Fact]
        public void OnlyScarlettNothingOrWindowsInFrontLetsTheHoldLift()
        {
            const string own = @"C:\Program Files\WindowsApps\Scarlett_0.2.6.0_x64__abc\Scarlett.exe";
            const string windows = @"C:\WINDOWS";
            Assert.True(SafeStartRules.NoGameInFront(own, 1200, own, windows));
            Assert.True(SafeStartRules.NoGameInFront(null, 0, own, windows)); // no window in front
            Assert.True(SafeStartRules.NoGameInFront(@"C:\Windows\explorer.exe", 900, own, windows));
            Assert.False(SafeStartRules.NoGameInFront(@"C:\games\hades\hades.exe", 3100, own, windows));
            Assert.False(SafeStartRules.NoGameInFront(null, 3100, own, windows)); // a window whose program can't be read
        }

        [Fact]
        public void AMarkerFromAnotherVersionIsAnUpdate()
        {
            Assert.True(SafeStartRules.EndedForUpdate(new RunMarker(1, Now, "0.2.6.54"), "0.2.6.55"));
            Assert.False(SafeStartRules.EndedForUpdate(new RunMarker(1, Now, "0.2.6.55"), "0.2.6.55"));
            Assert.False(SafeStartRules.EndedForUpdate(new RunMarker(1, Now, ""), "0.2.6.55"));
            Assert.False(SafeStartRules.EndedForUpdate(null, "0.2.6.55")); // unreadable: still unclean
        }
    }
}
