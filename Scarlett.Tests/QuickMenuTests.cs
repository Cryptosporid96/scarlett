using System.Linq;
using Scarlett.Services;
using Scarlett.Surfaces;
using Xunit;

namespace Scarlett.Tests
{
    public class QuickMenuTests
    {
        [Fact]
        public void ItHasEveryTabAndOpensOnTheGameTab()
        {
            var tabs = GameMenuEntries.TabsIn(GameMenuViewModel.QuickContext);
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Achievements, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, tabs);
            Assert.Equal(MenuTab.Game, QuickMenu.Opening);
            Assert.Contains(QuickMenu.Opening, tabs);
            // Not over a library game: no achievements to show, but the Game tab still has Resume, Home and the games to switch to.
            Assert.Equal(tabs.Where(t => t != MenuTab.Achievements), GameMenuEntries.Pick(GameMenuEntries.Tabs, new GameMenuWhere(GameMenuViewModel.QuickContext, HasGame: false)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnOpenQuickMenuClosesWhateverElseIsTrue(bool scarlettInFront) =>
            Assert.Equal(QuickMenuStep.Close, QuickMenu.ForAction(quickMenuOpen: true, fullMenuOpen: false, scarlettInFront));

        [Fact]
        public void TheFullMenuKeepsTheScreen()
        {
            Assert.Equal(QuickMenuStep.Ignore, QuickMenu.ForAction(quickMenuOpen: false, fullMenuOpen: true, scarlettInFront: false));
            Assert.Equal(QuickMenuStep.Ignore, QuickMenu.ForAction(quickMenuOpen: false, fullMenuOpen: true, scarlettInFront: true));
        }

        [Fact]
        public void ScarlettInFrontGetsTheMenuOverHome() =>
            Assert.Equal(QuickMenuStep.HomeMenu, QuickMenu.ForAction(quickMenuOpen: false, fullMenuOpen: false, scarlettInFront: true));

        [Fact]
        public void AnythingElseInFrontGetsTheSidebar() =>
            Assert.Equal(QuickMenuStep.Sidebar, QuickMenu.ForAction(quickMenuOpen: false, fullMenuOpen: false, scarlettInFront: false));

        [Theory]
        [InlineData(false, true, true, nameof(QuickMenuStep.Sidebar))]
        [InlineData(true, true, true, nameof(QuickMenuStep.FullMenu))]
        [InlineData(true, false, true, nameof(QuickMenuStep.Sidebar))]   // not a library game: the sidebar is tried, and its focus check decides
        [InlineData(true, true, false, nameof(QuickMenuStep.Sidebar))]   // the in-game menu is off: no full menu to stand in
        [InlineData(false, false, false, nameof(QuickMenuStep.Sidebar))]
        public void OnlyALibraryGameInExclusiveFullScreenGetsTheFullMenuInstead(bool exclusive, bool game, bool inGameMenu, string expected) =>
            Assert.Equal(expected, QuickMenu.Presentation(exclusive, game, inGameMenu).ToString());

        [Theory]
        [InlineData(true, true, nameof(QuickMenuStep.FullMenu))]
        [InlineData(true, false, nameof(QuickMenuStep.Widget))]
        [InlineData(false, true, nameof(QuickMenuStep.Widget))]
        [InlineData(false, false, nameof(QuickMenuStep.Widget))]
        public void WithoutTheFocusItFallsBackToTheFullMenuOrTheWidget(bool game, bool inGameMenu, string expected) =>
            Assert.Equal(expected, QuickMenu.Fallback(game, inGameMenu).ToString());

        [Theory]
        // Game Bar on screen: the press closes it, whatever is in front.
        [InlineData(true, true, true, false, true, nameof(QuickMenuStep.CloseGameBar))]
        [InlineData(true, false, true, false, false, nameof(QuickMenuStep.CloseGameBar))]
        [InlineData(true, false, false, true, true, nameof(QuickMenuStep.CloseGameBar))]
        // Game Bar closed with its frame still in front: the sidebar gets no focus over it, so the menu over Home.
        [InlineData(false, true, true, false, true, nameof(QuickMenuStep.HomeMenu))]
        [InlineData(false, true, true, false, false, nameof(QuickMenuStep.HomeMenu))]
        // A game or app in front: the sidebar, on the first look or the second.
        [InlineData(false, false, true, false, true, nameof(QuickMenuStep.Sidebar))]
        [InlineData(false, false, true, true, false, nameof(QuickMenuStep.Sidebar))]
        // No window in front: one more look, then the widget, or nothing where Quick access replaces Game Bar.
        [InlineData(false, false, false, false, true, nameof(QuickMenuStep.LookAgain))]
        [InlineData(false, false, false, false, false, nameof(QuickMenuStep.LookAgain))]
        [InlineData(false, false, false, true, false, nameof(QuickMenuStep.Widget))]
        [InlineData(false, false, false, true, true, nameof(QuickMenuStep.Ignore))]
        public void WhatIsInFrontDecidesBeforeAnythingOpens(bool gameBarOnScreen, bool gameBarFrame, bool something, bool lookedAgain,
            bool replacesGameBar, string expected) =>
            Assert.Equal(expected, QuickMenu.OverFront(gameBarOnScreen, gameBarFrame, something, lookedAgain, replacesGameBar).ToString());

        [Fact]
        public void TheFullMenuRowNeedsALibraryGameAndTheInGameMenu()
        {
            Assert.True(QuickMenu.OffersFullMenu(gameUnder: true, inGameMenu: true));
            Assert.False(QuickMenu.OffersFullMenu(gameUnder: true, inGameMenu: false));
            Assert.False(QuickMenu.OffersFullMenu(gameUnder: false, inGameMenu: true));
            Assert.False(QuickMenu.OffersFullMenu(gameUnder: false, inGameMenu: false));
        }

        [Fact]
        public void TheSidebarIsAThirdOfTheScreenWithinItsLimits()
        {
            Assert.Equal(400, QuickMenu.SidebarWidth(1000, 400, 520));   // a third would be narrower
            Assert.Equal(450, QuickMenu.SidebarWidth(1350, 400, 520));
            Assert.Equal(520, QuickMenu.SidebarWidth(1920, 400, 520));   // a third would be wider
        }

        [Fact]
        public void AnUnknownScreenWidthCountsAsTheDesignWidth()
        {
            double expected = System.Math.Clamp(InterfaceScale.DesignWidth / 3, 400, 520);
            Assert.Equal(expected, QuickMenu.SidebarWidth(double.NaN, 400, 520));
            Assert.Equal(expected, QuickMenu.SidebarWidth(0, 400, 520));
        }

        [Fact]
        public void ItsPixelsFollowTheScaleAndStayOnTheDisplay()
        {
            Assert.Equal(600, QuickMenu.SidebarPixels(400, 1.5, 1920));
            Assert.Equal(427, QuickMenu.SidebarPixels(426.7, 1, 1920));
            Assert.Equal(800, QuickMenu.SidebarPixels(520, 2, 800));
            Assert.Equal(0, QuickMenu.SidebarPixels(400, -1, 1920));
        }

        [Fact]
        public void TheOverlayMovesClearOfTheSidebarOnlyWhenItWouldBeUnderIt()
        {
            // Top left at 12 px: moves to just right of a 600 px sidebar, with the same 12 px gap.
            Assert.Equal(612, QuickMenu.OverlayX(12, 0, 12, 600));
            // Top right is already clear of it.
            Assert.Equal(1700, QuickMenu.OverlayX(1700, 0, 12, 600));
            // No sidebar: where it was. A work area starting further right counts from its edge.
            Assert.Equal(12, QuickMenu.OverlayX(12, 0, 12, 0));
            Assert.Equal(712, QuickMenu.OverlayX(112, 100, 12, 600));
        }

        [Fact]
        public void ClosingWithAButtonDownWaitsToGiveTheFocusBack()
        {
            // B (or A on Resume, or the menu button) still held as it closes: the game gets the focus once it is let go.
            Assert.Equal(QuickFocusBack.Wait, QuickMenu.FocusBack(giveBack: true, buttonDown: true, hiddenAtOnce: false));
            Assert.Equal(QuickFocusBack.Now, QuickMenu.FocusBack(giveBack: true, buttonDown: false, hiddenAtOnce: false));
        }

        [Fact]
        public void AWindowHiddenAtOnceCannotKeepTheFocusMeanwhile() =>
            Assert.Equal(QuickFocusBack.Now, QuickMenu.FocusBack(giveBack: true, buttonDown: true, hiddenAtOnce: true));

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AFocusThatGoesElsewhereIsNotGivenBack(bool buttonDown) =>
            Assert.Equal(QuickFocusBack.None, QuickMenu.FocusBack(giveBack: false, buttonDown, hiddenAtOnce: false));

        [Fact]
        public void AWaitingHandBackGoesOnceTheButtonsAreLetGoOrItHasWaitedLongEnough()
        {
            Assert.False(QuickMenu.HandBackNow(buttonDown: true, waitedMs: 0));
            Assert.False(QuickMenu.HandBackNow(buttonDown: true, waitedMs: QuickMenu.HandBackGiveUpMs - 1));
            Assert.True(QuickMenu.HandBackNow(buttonDown: false, waitedMs: 30));
            Assert.True(QuickMenu.HandBackNow(buttonDown: true, waitedMs: QuickMenu.HandBackGiveUpMs));
            // It looks often enough to follow a quick tap, and gives up within about a second.
            Assert.InRange(QuickMenu.HandBackPollMs, 1, 50);
            Assert.InRange(QuickMenu.HandBackGiveUpMs, 500, 2000);
        }
    }
}
