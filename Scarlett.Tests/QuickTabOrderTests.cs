using Scarlett.Services;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class QuickTabOrderTests
    {
        private static readonly string[] BuiltIns = { "game", "achievements", "performance", "controller", "system" };
        private static readonly string[] Plugins = { "example.timer/session", "example.notes/notes" };

        [Fact]
        public void WithNothingSavedItIsScarlettsOrderWithThePluginTabsAfter()
        {
            Assert.Equal(new[] { "game", "achievements", "performance", "controller", "system", "example.timer/session", "example.notes/notes" },
                QuickTabOrder.Arrange(BuiltIns, Plugins, null, null));
        }

        [Fact]
        public void TheSavedOrderComesFirstPluginTabsAmongTheBuiltInOnes()
        {
            var saved = new[] { "example.notes/notes", "game", "system", "performance", "example.timer/session", "controller", "achievements" };
            Assert.Equal(saved, QuickTabOrder.Arrange(BuiltIns, Plugins, saved, null));
        }

        [Fact]
        public void ANewPluginTabGoesAtTheEndShown()
        {
            var saved = new[] { "system", "game", "example.timer/session", "performance", "controller", "achievements" };
            Assert.Equal(new[] { "system", "game", "example.timer/session", "performance", "controller", "achievements", "example.notes/notes" },
                QuickTabOrder.Arrange(BuiltIns, Plugins, saved, null));
        }

        [Fact]
        public void ANewBuiltInTabLandsAtItsDefaultSpot()
        {
            // Saved before Scarlett had the Achievements tab: it goes right after Game, the tab before it by default.
            var saved = new[] { "controller", "game", "performance", "system" };
            Assert.Equal(new[] { "controller", "game", "achievements", "performance", "system" },
                QuickTabOrder.Arrange(BuiltIns, Array.Empty<string>(), saved, null));
            // With nothing before it placed, it goes first.
            Assert.Equal(new[] { "game", "controller", "system" },
                QuickTabOrder.Arrange(new[] { "game", "controller", "system" }, Array.Empty<string>(), new[] { "controller", "system" }, null));
        }

        [Fact]
        public void HiddenTabsAreLeftOutButGameAndSystemNeverAre()
        {
            var hidden = new[] { "achievements", "example.timer/session", "game", "system" };
            Assert.Equal(new[] { "game", "performance", "controller", "system", "example.notes/notes" },
                QuickTabOrder.Arrange(BuiltIns, Plugins, null, hidden));
            Assert.True(QuickTabOrder.IsHidden("achievements", hidden));
            Assert.False(QuickTabOrder.IsHidden("game", hidden));
            Assert.False(QuickTabOrder.IsHidden("system", hidden));
            Assert.False(QuickTabOrder.IsHidden("controller", null));
        }

        [Fact]
        public void SavedKeysThatArentHereAreSkippedAndTheRestKeepTheirOrder()
        {
            // A plugin turned off, a tab this place doesn't have, a key no Scarlett knows, and a repeat.
            var saved = new[] { "example.gone/tab", "system", "achievements", "unknown", "game", "system", "performance", "controller" };
            Assert.Equal(new[] { "system", "game", "performance", "controller" },
                QuickTabOrder.Arrange(new[] { "game", "performance", "controller", "system" }, Array.Empty<string>(), saved, null));
        }

        [Fact]
        public void SettingsListsEveryTabWithTheRememberedPluginTabsInTheirPlaces()
        {
            var saved = new[] { "example.gone/tab", "system", "unknown", "game", "example.timer/session" };
            var hidden = new[] { "performance" };
            // Hidden ones too; a key that is neither here nor a plugin's is dropped; the rest are placed as the strip places them.
            Assert.Equal(new[] { "example.gone/tab", "system", "game", "achievements", "performance", "controller", "example.timer/session", "example.notes/notes" },
                QuickTabOrder.Listed(BuiltIns, Plugins, saved));
            // The strip from the same order leaves out the absent and the hidden.
            Assert.Equal(new[] { "system", "game", "achievements", "controller", "example.timer/session", "example.notes/notes" },
                QuickTabOrder.Arrange(BuiltIns, Plugins, QuickTabOrder.Listed(BuiltIns, Plugins, saved), hidden));
        }

        [Fact]
        public void AtLeastFourTabsStayShown()
        {
            var available = new List<string>(BuiltIns);
            Assert.True(QuickTabOrder.CanHide("achievements", available, null));
            Assert.False(QuickTabOrder.CanHide("game", available, null));
            Assert.False(QuickTabOrder.CanHide("system", available, null));
            // Five shown: one more may go, then four are left.
            var hidden = QuickTabOrder.WithHidden(null, "achievements", hide: true);
            Assert.Equal(new[] { "achievements" }, hidden);
            Assert.False(QuickTabOrder.CanHide("achievements", available, hidden)); // hidden already
            Assert.False(QuickTabOrder.CanHide("performance", available, hidden));
            // A plugin tab makes room for one more.
            available.Add("example.timer/session");
            Assert.True(QuickTabOrder.CanHide("performance", available, hidden));
            // Showing again takes it out; none hidden is null.
            Assert.Null(QuickTabOrder.WithHidden(hidden, "achievements", hide: false));
            Assert.Null(QuickTabOrder.WithHidden(null, "game", hide: true));
        }

        [Fact]
        public void AMoveTakesTheKeyOutAndPutsItInAtItsNewPlace()
        {
            var order = new[] { "a", "b", "c", "d" };
            Assert.Equal(new[] { "b", "c", "a", "d" }, QuickTabOrder.Move(order, 0, 2));
            Assert.Equal(new[] { "d", "a", "b", "c" }, QuickTabOrder.Move(order, 3, 0));
            Assert.Equal(order, QuickTabOrder.Move(order, 1, 9));
            Assert.Equal(new[] { "a", "b", "c", "d" }, order);
        }
    }
}
