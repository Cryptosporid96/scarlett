using System.Linq;
using Scarlett.Services;
using Scarlett.Surfaces;
using Xunit;

namespace Scarlett.Tests
{
    public class ScarlettMenuTests
    {
        [Fact]
        public void OverAGameTheMenuHasEveryTabAndOpensOnTheGame()
        {
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Achievements, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, GameMenuEntries.TabsIn(GameMenuViewModel.OverGameContext));
            Assert.Equal(MenuTab.Game, ScarlettMenu.Opening(home: false));
        }

        [Fact]
        public void OverHomeTheCardHasEveryTabAndOpensOnTheGameTab()
        {
            // Quick access's card over Home: the same tabs as beside a game, opening on the Game tab's lists.
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, GameMenuEntries.TabsIn(GameMenuViewModel.OverHomeContext));
            // Beside a game the card also has the game's Achievements; over Home no game is in front.
            Assert.Equal(GameMenuEntries.TabsIn(GameMenuViewModel.QuickContext).Where(t => t != MenuTab.Achievements), GameMenuEntries.TabsIn(GameMenuViewModel.OverHomeContext));
            Assert.Equal(MenuTab.Game, ScarlettMenu.Opening(home: true));
        }

        [Fact]
        public void BumpersGoRoundTheEnds()
        {
            // Game, Performance, Controller, System: as over Home and over a game.
            Assert.Equal(4, GameMenuEntries.TabsIn(GameMenuViewModel.OverHomeContext).Count);
            Assert.Equal(3, ScarlettMenu.Next(4, 2, +1));
            Assert.Equal(0, ScarlettMenu.Next(4, 3, +1));
            Assert.Equal(0, ScarlettMenu.Next(4, 1, -1));
            Assert.Equal(3, ScarlettMenu.Next(4, 0, -1));
            // Two plugin tabs after the four: round all six.
            Assert.Equal(5, ScarlettMenu.Next(6, 0, -1));
            Assert.Equal(0, ScarlettMenu.Next(6, 5, +1));
        }

        [Fact]
        public void ATabTheStripDoesntHaveStartsFromTheFirst()
        {
            Assert.Equal(0, ScarlettMenu.Next(3, -1, +1));
            Assert.Equal(-1, ScarlettMenu.Next(0, -1, +1));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, true)]
        public void AnOpenMenuClosesWhateverIsInFront(bool scarlettInFront, bool fromButton) =>
            Assert.Equal(MenuRequestStep.CloseMenu, ScarlettMenu.Decide(menuOpen: true, gameStarting: false, inGameMenu: true,
                gameInFront: !scarlettInFront, scarlettInFront, fromButton));

        [Fact]
        public void AGameInFrontGetsTheMenuWhenTheInGameMenuIsOn()
        {
            Assert.Equal(MenuRequestStep.OpenGameMenu, ScarlettMenu.Decide(false, false, inGameMenu: true, gameInFront: true, scarlettInFront: false, quickMenuOutside: true));
            Assert.Equal(MenuRequestStep.OpenQuickMenu, ScarlettMenu.Decide(false, false, inGameMenu: false, gameInFront: true, scarlettInFront: false, quickMenuOutside: true));
            Assert.Equal(MenuRequestStep.ReturnHome, ScarlettMenu.Decide(false, false, inGameMenu: false, gameInFront: true, scarlettInFront: false, quickMenuOutside: false));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void ScarlettInFrontGetsTheMenuOverHomeWhateverTheSettingAndButton(bool inGameMenu, bool fromButton) =>
            Assert.Equal(MenuRequestStep.OpenHomeMenu, ScarlettMenu.Decide(false, false, inGameMenu, gameInFront: false, scarlettInFront: true, fromButton));

        [Fact]
        public void WhileAGameStartsTheButtonOpensQuickAccessOverTheLoadingScreen()
        {
            // The launch screen is Scarlett's own, but a press then is for the game that is starting, not Home: the
            // device's button opens Quick access over it, whatever the in-game menu setting; other presses wait as before.
            Assert.Equal(MenuRequestStep.OpenQuickMenu, ScarlettMenu.Decide(false, gameStarting: true, inGameMenu: true, gameInFront: false, scarlettInFront: true, quickMenuOutside: true));
            Assert.Equal(MenuRequestStep.Ignore, ScarlettMenu.Decide(false, gameStarting: true, inGameMenu: true, gameInFront: false, scarlettInFront: true, quickMenuOutside: false));
            Assert.Equal(MenuRequestStep.OpenQuickMenu, ScarlettMenu.Decide(false, gameStarting: true, inGameMenu: false, gameInFront: false, scarlettInFront: true, quickMenuOutside: true));
            Assert.Equal(MenuRequestStep.ReturnHome, ScarlettMenu.Decide(false, gameStarting: true, inGameMenu: true, gameInFront: false, scarlettInFront: false, quickMenuOutside: false));
        }

        [Fact]
        public void AnotherAppInFrontOpensTheQuickMenuOrGoesHome()
        {
            Assert.Equal(MenuRequestStep.OpenQuickMenu, ScarlettMenu.Decide(false, false, inGameMenu: true, gameInFront: false, scarlettInFront: false, quickMenuOutside: true));
            Assert.Equal(MenuRequestStep.ReturnHome, ScarlettMenu.Decide(false, false, inGameMenu: true, gameInFront: false, scarlettInFront: false, quickMenuOutside: false));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void APressWhileTheQuickMenuIsOpenClosesIt(bool gameUnder) =>
            Assert.Equal(MenuRequestStep.CloseMenu, ScarlettMenu.Decide(menuOpen: true, gameStarting: false, inGameMenu: true,
                gameInFront: gameUnder, scarlettInFront: true, quickMenuOutside: true));

        [Fact]
        public void TheDeviceButtonNeverSendsAnAllyHome()
        {
            foreach (bool inGameMenu in new[] { true, false })
                foreach (bool game in new[] { true, false })
                    foreach (bool starting in new[] { true, false })
                        Assert.NotEqual(MenuRequestStep.ReturnHome, ScarlettMenu.Decide(false, starting, inGameMenu, game, scarlettInFront: false, quickMenuOutside: true));
        }

        // MenuLayout is internal, so the cases say whether the side rail is expected.
        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("top", false)]
        [InlineData("hub", false)]
        [InlineData("Rail", false)]
        [InlineData("rail", true)]
        public void TheMenuLayoutIsTheTopBarUnlessTheRailIsSaved(string? saved, bool rail) =>
            Assert.Equal(rail ? MenuLayout.SideRail : MenuLayout.TopBar, ScarlettMenu.LayoutFor(saved));

        [Fact]
        public void ASavedLayoutReadsBackTheSame()
        {
            Assert.Equal(MenuLayout.TopBar, ScarlettMenu.LayoutFor(ScarlettMenu.LayoutValue(MenuLayout.TopBar)));
            Assert.Equal(MenuLayout.SideRail, ScarlettMenu.LayoutFor(ScarlettMenu.LayoutValue(MenuLayout.SideRail)));
            Assert.Equal("top", ScarlettMenu.LayoutValue(MenuLayout.TopBar));
        }

        [Fact]
        public void PercentTilesStepByFiveAndStopAtTheEnds()
        {
            Assert.Equal(55, ScarlettMenu.StepPercent(50, +1));
            Assert.Equal(45, ScarlettMenu.StepPercent(50, -1));
            Assert.Equal(100, ScarlettMenu.StepPercent(98, +1));
            Assert.Equal(0, ScarlettMenu.StepPercent(3, -1));
            Assert.Equal(100, ScarlettMenu.StepPercent(100, +3));
        }

        [Fact]
        public void CyclingTilesGoRoundAndStartOverFromAnUnknownChoice()
        {
            Assert.Equal(1, ScarlettMenu.NextInCycle(5, 0));
            Assert.Equal(0, ScarlettMenu.NextInCycle(5, 4));
            Assert.Equal(1, ScarlettMenu.NextInCycle(5, -1));
            Assert.Equal(-1, ScarlettMenu.NextInCycle(0, 0));
        }

        [Fact]
        public void SettingsBoardTakesUpToThreeColumnsAsTheWidthAllows()
        {
            Assert.Equal(3, ScarlettMenu.BoardColumns(1184, 340, 20));   // 720p, top bar
            Assert.Equal(2, ScarlettMenu.BoardColumns(928, 340, 20));    // 125% interface size
            Assert.Equal(3, ScarlettMenu.BoardColumns(1824, 340, 20));   // never more than three
            Assert.Equal(1, ScarlettMenu.BoardColumns(200, 340, 20));    // never fewer than one
            Assert.Equal(1, ScarlettMenu.BoardColumns(double.NaN, 340, 20));
            Assert.Equal(2, ScarlettMenu.BoardColumns(700, 340, 20));    // exactly two
            Assert.Equal(1, ScarlettMenu.BoardColumns(699, 340, 20));
        }

        [Fact]
        public void BoardColumnsShareTheWidthUpToAMaximum()
        {
            Assert.Equal(380, ScarlettMenu.BoardColumnWidth(1180, 3, 20, 520), 3);
            Assert.Equal(520, ScarlettMenu.BoardColumnWidth(1824, 3, 20, 520), 3);
            Assert.Equal(454, ScarlettMenu.BoardColumnWidth(928, 2, 20, 520), 3);
        }

        [Fact]
        public void CardsGoToTheShortestColumnInOrder()
        {
            // Three columns: the first three cards one each, the fourth under the shortest (the second), the fifth under
            // the third, which is then the shortest.
            Assert.Equal(new[] { 0, 1, 2, 1, 2 }, ScarlettMenu.PlaceCards(new double[] { 300, 100, 150, 120, 80 }, 3, 500, 16));
            // Equal columns: the first of them.
            Assert.Equal(new[] { 0, 1, 0 }, ScarlettMenu.PlaceCards(new double[] { 100, 100, 100 }, 2, 500, 16));
            // Fewer cards than columns: the rest stay empty.
            Assert.Equal(new[] { 0 }, ScarlettMenu.PlaceCards(new double[] { 400 }, 3, 500, 16));
            Assert.Empty(ScarlettMenu.PlaceCards(new double[0], 3, 500, 16));
        }

        [Fact]
        public void CardsThatDoNotFitStartAColumnPastTheScreen()
        {
            // Two columns of 300 in a room of 400: the third card fits under neither, so it goes in a third column (the
            // board pages sideways), and the fourth goes under it there while it is the shortest.
            Assert.Equal(new[] { 0, 1, 2, 2 }, ScarlettMenu.PlaceCards(new double[] { 300, 300, 200, 100 }, 2, 400, 16));
            // A card taller than the room still gets a column, alone.
            Assert.Equal(new[] { 0, 1, 2 }, ScarlettMenu.PlaceCards(new double[] { 600, 100, 450 }, 2, 500, 16));
            // Just fits: the gap counts.
            Assert.Equal(new[] { 0, 0 }, ScarlettMenu.PlaceCards(new double[] { 200, 184 }, 1, 400, 16));
            Assert.Equal(new[] { 0, 1 }, ScarlettMenu.PlaceCards(new double[] { 200, 185 }, 1, 400, 16));
        }

        [Fact]
        public void AFrozenGameShowsThroughAWindowThatLeavesItTheFocus() =>
            Assert.Equal(MenuPresentation.OverFrozenGame, ScarlettMenu.Presentation(freeze: true, exclusiveFullScreen: false, preferKeyboard: false));

        [Fact]
        public void AGameLeftRunningShowsThroughAWindowThatTakesTheFocus()
        {
            // The pause setting off, or a game that can't be frozen (paused with Escape, or not at all): the game runs on.
            Assert.Equal(MenuPresentation.OverRunningGame, ScarlettMenu.Presentation(freeze: false, exclusiveFullScreen: false, preferKeyboard: false));
            // From the keyboard the menu needs the focus for its keys, frozen game or not.
            Assert.Equal(MenuPresentation.OverRunningGame, ScarlettMenu.Presentation(freeze: true, exclusiveFullScreen: false, preferKeyboard: true));
            Assert.Equal(MenuPresentation.OverRunningGame, ScarlettMenu.Presentation(freeze: false, exclusiveFullScreen: false, preferKeyboard: true));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void ExclusiveFullScreenAlwaysGetsTheMenuInScarlettsWindow(bool freeze, bool preferKeyboard) =>
            Assert.Equal(MenuPresentation.InScarlett, ScarlettMenu.Presentation(freeze, exclusiveFullScreen: true, preferKeyboard));

        [Theory]
        [InlineData(-1, 0, 3, 0)]   // three tabs: all show
        [InlineData(-1, 3, 4, 0)]   // four: all show
        [InlineData(-1, 0, 10, 0)]  // opening on the first tab
        [InlineData(0, 3, 10, 0)]   // still in the window: it stays
        [InlineData(0, 4, 10, 1)]   // one past its right edge: moves one
        [InlineData(1, 1, 10, 1)]
        [InlineData(3, 2, 10, 2)]   // one past its left edge: moves one
        [InlineData(0, 9, 10, 6)]   // LB round the start to the last tab: the last four
        [InlineData(6, 0, 10, 0)]   // RB round the end to the first: the first four
        [InlineData(-1, 9, 10, 6)]  // placed for the first time on the last tab
        [InlineData(5, 7, 8, 4)]    // a window left past the end after tabs went away comes back in
        public void TheTabWindowMovesByTheLeastThatShowsTheTab(int first, int index, int count, int expected) =>
            Assert.Equal(expected, ScarlettMenu.WindowStart(first, index, count, 4));
    }
}
