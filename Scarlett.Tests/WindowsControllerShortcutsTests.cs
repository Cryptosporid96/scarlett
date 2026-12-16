using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class WindowsControllerShortcutsTests
    {
        private const int NotSet = WindowsControllerShortcuts.NotSet;

        [Theory]
        [InlineData(1)]
        [InlineData(NotSet)]
        public void TakesTheShortcutAndPutsItBack(int before)
        {
            int? restore = null;
            Assert.Equal(0, WindowsControllerShortcuts.Next(true, before, ref restore));
            Assert.Equal(before, restore);
            // Already off: nothing more to write while Scarlett keeps it.
            Assert.Null(WindowsControllerShortcuts.Next(true, 0, ref restore));
            Assert.Equal(before, restore);
            Assert.Equal(before, WindowsControllerShortcuts.Next(false, 0, ref restore));
            Assert.Null(restore);
            Assert.Null(WindowsControllerShortcuts.Next(false, before, ref restore));
        }

        [Fact]
        public void LeavesAShortcutTheUserTurnedOffAlone()
        {
            int? restore = null;
            Assert.Null(WindowsControllerShortcuts.Next(true, 0, ref restore));
            Assert.Null(restore);
            Assert.Null(WindowsControllerShortcuts.Next(false, 0, ref restore));
        }

        [Fact]
        public void KeepsAShortcutTheUserTurnedBackOn()
        {
            int? restore = NotSet;
            Assert.Null(WindowsControllerShortcuts.Next(false, 1, ref restore));
            Assert.Null(restore);
        }

        [Fact]
        public void TakesTheShortcutAgainAfterWindowsSettingsGaveItBack()
        {
            int? restore = NotSet;
            Assert.Equal(0, WindowsControllerShortcuts.Next(true, 1, ref restore));
            Assert.Equal(NotSet, restore);
        }

        [Theory]
        // A living-room PC: off while the Xbox button is Scarlett's (the menu button, or Quick access), whatever else says.
        [InlineData(true, true, false, true)]
        [InlineData(true, false, false, false)]
        [InlineData(true, false, true, false)]
        // Anywhere else (an Xbox Ally): off only while Scarlett has taken the Xbox button; the menu button setting is
        // the living room's and doesn't count.
        [InlineData(false, true, false, false)]
        [InlineData(false, false, true, true)]
        [InlineData(false, true, true, true)]
        [InlineData(false, false, false, false)]
        public void OneRuleDecidesTheXboxButtonShortcut(bool livingRoomMenu, bool livingRoomTakes, bool xboxAllyTakes, bool off)
        {
            Assert.Equal(off, WindowsControllerShortcuts.XboxButtonOff(livingRoomMenu, livingRoomTakes, xboxAllyTakes));
        }

        [Theory]
        // Nothing of Scarlett's on it: Windows keeps it and opens Game Bar.
        [InlineData(false, false, "Windows")]
        // Quick access in place of Game Bar: the Xbox button is what opens Game Bar on a PC, so it opens Quick access
        // (Muted-Green-2880's report: the switch did nothing for an 8BitDo Ultimate 2's Xbox button).
        [InlineData(false, true, "QuickAccess")]
        // The menu button comes first: turning the switch on never takes the menu away from it.
        [InlineData(true, false, "Menu")]
        [InlineData(true, true, "Menu")]
        public void TheLivingRoomXboxButtonIsTheMenuButtonFirstThenQuickAccess(bool xboxButtonMenu, bool quickAccess, string role)
        {
            Assert.Equal(role, LivingRoomXboxButton.Role(xboxButtonMenu, quickAccess).ToString());
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, true)]
        public void WindowsLetsGoOfTheLivingRoomXboxButtonWheneverScarlettHasIt(bool xboxButtonMenu, bool quickAccess, bool off)
        {
            bool takes = LivingRoomXboxButton.TakesButton(LivingRoomXboxButton.Role(xboxButtonMenu, quickAccess));
            Assert.Equal(off, WindowsControllerShortcuts.XboxButtonOff(livingRoomMenu: true, takes, xboxAllyTakesButton: false));
            // Not a living-room PC: the living room's choices count for nothing.
            Assert.False(WindowsControllerShortcuts.XboxButtonOff(livingRoomMenu: false, takes, xboxAllyTakesButton: false));
        }
    }
}
