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
        // Anywhere else the sidebar stays without the focus: never Game Bar.
        [InlineData(true, false, nameof(QuickMenuStep.WithoutFocus))]
        [InlineData(false, true, nameof(QuickMenuStep.WithoutFocus))]
        [InlineData(false, false, nameof(QuickMenuStep.WithoutFocus))]
        public void WithoutTheFocusItGivesWayToTheFullMenuOrStaysWithoutIt(bool game, bool inGameMenu, string expected) =>
            Assert.Equal(expected, QuickMenu.FocusRefused(game, inGameMenu).ToString());

        [Theory]
        [InlineData(false, nameof(QuickMenuStep.Widget))]
        [InlineData(true, nameof(QuickMenuStep.Ignore))]
        public void ASidebarThatCouldNotOpenOnlyFallsBackToTheWidgetWhileGameBarIsKept(bool replacesGameBar, string expected) =>
            Assert.Equal(expected, QuickMenu.CouldNotOpen(replacesGameBar).ToString());

        [Theory]
        [InlineData(true, false, false, nameof(QuickWithoutFocus.Focused))]
        [InlineData(false, true, false, nameof(QuickWithoutFocus.Stays))]   // mid-switch
        [InlineData(false, false, true, nameof(QuickWithoutFocus.Stays))]   // back to the window that kept the focus
        [InlineData(false, false, false, nameof(QuickWithoutFocus.Closes))] // anything else
        public void OpenWithoutTheFocusItClosesOnceTheFocusMovesOn(bool toSidebar, bool toNothing, bool toKeeper, string expected) =>
            Assert.Equal(expected, QuickMenu.WithoutFocusFrontChanged(toSidebar, toNothing, toKeeper).ToString());

        [Theory]
        // Game Bar on screen: closed, then Quick access where it replaces Game Bar; otherwise the press only closes it.
        [InlineData(true, true, false, true, nameof(QuickMenuStep.CloseGameBarThenOpen))]
        [InlineData(true, false, true, true, nameof(QuickMenuStep.CloseGameBarThenOpen))]
        [InlineData(true, true, false, false, nameof(QuickMenuStep.CloseGameBar))]
        [InlineData(true, false, true, false, nameof(QuickMenuStep.CloseGameBar))]
        // Something to open over (the window in front, or what shows under Game Bar's frame): the sidebar.
        [InlineData(false, true, false, true, nameof(QuickMenuStep.Sidebar))]
        [InlineData(false, true, true, false, nameof(QuickMenuStep.Sidebar))]
        // Nothing: one more look, then the widget, or nothing where Quick access replaces Game Bar.
        [InlineData(false, false, false, true, nameof(QuickMenuStep.LookAgain))]
        [InlineData(false, false, false, false, nameof(QuickMenuStep.LookAgain))]
        [InlineData(false, false, true, false, nameof(QuickMenuStep.Widget))]
        [InlineData(false, false, true, true, nameof(QuickMenuStep.Ignore))]
        public void WhatIsInFrontDecidesBeforeAnythingOpens(bool gameBarOnScreen, bool something, bool lookedAgain,
            bool replacesGameBar, string expected) =>
            Assert.Equal(expected, QuickMenu.OverFront(gameBarOnScreen, something, lookedAgain, replacesGameBar).ToString());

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

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ATileThatClosedTheCardWaitsForTheWindowUnderItToBeInFront(bool needsFront)
        {
            // In front again: it runs, however soon.
            Assert.Equal(QuickAfterClose.Run, QuickMenu.AfterClose(menuOpen: false, front: true, needsFront, waitedMs: 0));
            // Not yet (a button is still down, or Windows hasn't moved the focus): it looks again.
            Assert.Equal(QuickAfterClose.Wait, QuickMenu.AfterClose(menuOpen: false, front: false, needsFront, waitedMs: 0));
            Assert.Equal(QuickAfterClose.Wait, QuickMenu.AfterClose(menuOpen: false, front: false, needsFront, waitedMs: QuickMenu.BackToFrontWaitMs - 1));
            // A menu opened meanwhile: dropped, whatever is in front and however long it waited.
            Assert.Equal(QuickAfterClose.MenuOpened, QuickMenu.AfterClose(menuOpen: true, front: false, needsFront, waitedMs: 0));
            Assert.Equal(QuickAfterClose.MenuOpened, QuickMenu.AfterClose(menuOpen: true, front: true, needsFront, waitedMs: QuickMenu.BackToFrontWaitMs));
        }

        [Fact]
        public void AfterTheWaitTheKeyboardStillOpensButNothingIsRecorded()
        {
            // The touch keyboard isn't tied to a window; Windows records the window in front, which would be the wrong one.
            Assert.Equal(QuickAfterClose.Run, QuickMenu.AfterClose(menuOpen: false, front: false, needsFront: false, waitedMs: QuickMenu.BackToFrontWaitMs));
            Assert.Equal(QuickAfterClose.NotInFront, QuickMenu.AfterClose(menuOpen: false, front: false, needsFront: true, waitedMs: QuickMenu.BackToFrontWaitMs));
            // It outlasts the hand-back's own wait for a held button, and looks often enough not to feel late.
            Assert.True(QuickMenu.BackToFrontWaitMs > QuickMenu.HandBackGiveUpMs);
            Assert.InRange(QuickMenu.BackToFrontPollMs, 1, 50);
        }
    }
}
