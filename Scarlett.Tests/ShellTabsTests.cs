using Scarlett.HostApi;
using Scarlett.Surfaces;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ShellTabsTests
    {
        private static readonly ContributionPoint<string, ISet<string>> Tabs = new(ShellTabs.PointId);

        /// <summary>
        /// The header as the shell registers it: the built-in tabs a hundred apart, Game Pass, the Store and Friends hidden by
        /// their settings (here, the set of hidden tabs). Added out of order, as plugins' pages would be.
        /// </summary>
        private static IReadOnlyList<Contribution<string, ISet<string>>> Header()
        {
            var registry = new ContributionRegistry();
            registry.Add(Tabs, ShellTabs.Friends, "Friends", 400, hidden => !hidden.Contains(ShellTabs.Friends));
            registry.Add(Tabs, ShellTabs.Home, "Home", 0);
            registry.Add(Tabs, ShellTabs.Store, "Store", 300, hidden => !hidden.Contains(ShellTabs.Store));
            registry.Add(Tabs, ShellTabs.Library, "Library", 100);
            registry.Add(Tabs, ShellTabs.GamePass, "Game Pass", 200, hidden => !hidden.Contains(ShellTabs.GamePass));
            return registry.All(Tabs);
        }

        private static readonly ISet<string> NoneHidden = new HashSet<string>();

        [Fact]
        public void TheTabsAreInTheHeadersOrderUnderTheirScreensIds()
        {
            // The screens' IDs (ISurface.Id) and the Game Bar's "home" / "library" go by these: they never change.
            Assert.Equal("nav.tab", ShellTabs.PointId);
            Assert.Equal(new[] { "home", "library", "game-pass", "store", "friends" },
                new[] { ShellTabs.Home, ShellTabs.Library, ShellTabs.GamePass, ShellTabs.Store, ShellTabs.Friends });
            var header = Header();
            Assert.Equal(new[] { "home", "library", "game-pass", "store", "friends" }, Ids(header));
        }

        [Fact]
        public void EachHiddenTabIsPassedOverByItself()
        {
            var header = Header();
            var gamePass = new HashSet<string> { "game-pass" };
            Assert.False(header[2].IsVisible(gamePass));
            Assert.True(header[3].IsVisible(gamePass));
            Assert.True(header[4].IsVisible(gamePass));
            // Home and the Library always show.
            var all = new HashSet<string> { "home", "library", "game-pass", "store", "friends" };
            Assert.True(header[0].IsVisible(all));
            Assert.True(header[1].IsVisible(all));
        }

        [Fact]
        public void RbAndLbStepAlongTheHeader()
        {
            var header = Header();
            Assert.Equal("library", ShellTabs.Step(header, NoneHidden, "home", +1));
            Assert.Equal("game-pass", ShellTabs.Step(header, NoneHidden, "library", +1));
            Assert.Equal("store", ShellTabs.Step(header, NoneHidden, "game-pass", +1));
            Assert.Equal("friends", ShellTabs.Step(header, NoneHidden, "store", +1));
            Assert.Equal("store", ShellTabs.Step(header, NoneHidden, "friends", -1));
            Assert.Equal("home", ShellTabs.Step(header, NoneHidden, "library", -1));
        }

        [Fact]
        public void TheEndsWrapRound()
        {
            var header = Header();
            Assert.Equal("home", ShellTabs.Step(header, NoneHidden, "friends", +1));
            Assert.Equal("friends", ShellTabs.Step(header, NoneHidden, "home", -1));
        }

        [Fact]
        public void HiddenTabsArePassedOver()
        {
            var header = Header();
            var hidden = new HashSet<string> { "game-pass", "friends" };
            Assert.Equal("store", ShellTabs.Step(header, hidden, "library", +1));
            Assert.Equal("home", ShellTabs.Step(header, hidden, "store", +1));
            Assert.Equal("store", ShellTabs.Step(header, hidden, "home", -1));
            Assert.Equal("library", ShellTabs.Step(header, hidden, "store", -1));
        }

        [Fact]
        public void WithOnlyHomeAndTheLibraryTheyTakeTurns()
        {
            var header = Header();
            var hidden = new HashSet<string> { "game-pass", "store", "friends" };
            Assert.Equal("library", ShellTabs.Step(header, hidden, "home", +1));
            Assert.Equal("home", ShellTabs.Step(header, hidden, "library", +1));
            Assert.Equal("library", ShellTabs.Step(header, hidden, "home", -1));
        }

        [Fact]
        public void APageAddedBetweenTwoTabsIsSteppedThroughInItsPlace()
        {
            var registry = new ContributionRegistry();
            foreach (var tab in Header()) registry.Add(Tabs, tab.Id, tab.Value, tab.Order);
            registry.Add(Tabs, "example.backlog", "Backlog", 150, owner: "example.plugin");
            var header = registry.All(Tabs);

            Assert.Equal(new[] { "home", "library", "example.backlog", "game-pass", "store", "friends" }, Ids(header));
            Assert.Equal("example.backlog", ShellTabs.Step(header, NoneHidden, "library", +1));
            Assert.Equal("game-pass", ShellTabs.Step(header, NoneHidden, "example.backlog", +1));
        }

        [Fact]
        public void WithNothingElseShownTheTabStays()
        {
            var registry = new ContributionRegistry();
            registry.Add(Tabs, "home", "Home");
            registry.Add(Tabs, "never", "Never", 100, _ => false);
            var header = registry.All(Tabs);
            Assert.Equal("home", ShellTabs.Step(header, NoneHidden, "home", +1));
            Assert.Equal("home", ShellTabs.Step(header, NoneHidden, "home", -1));
        }

        [Fact]
        public void AFramesOrderPutsTheTabsItNamesFirstAndTheRestInTheirOwnOrder()
        {
            var header = Header();
            // Blades: Home in the middle, and LB / RB step through that order, round from the ends.
            var blades = ShellTabs.Ordered(header, tab => tab.Id, new[] { "friends", "library", "home", "game-pass", "store" });
            Assert.Equal(new[] { "friends", "library", "home", "game-pass", "store" }, Ids(blades));
            Assert.Equal("game-pass", ShellTabs.Step(blades, NoneHidden, "home", +1));
            Assert.Equal("library", ShellTabs.Step(blades, NoneHidden, "home", -1));
            Assert.Equal("friends", ShellTabs.Step(blades, NoneHidden, "store", +1));
            // A tab the order leaves out (a plugin's page) follows in its own place among the rest; an ID with no tab is skipped.
            Assert.Equal(new[] { "store", "home", "library", "game-pass", "friends" }, Ids(ShellTabs.Ordered(header, tab => tab.Id, new[] { "store", "news", "home" })));
            Assert.Same(header, ShellTabs.Ordered(header, tab => tab.Id, null));
            Assert.Same(header, ShellTabs.Ordered(header, tab => tab.Id, new string[0]));
        }

        private static string[] Ids(IReadOnlyList<Contribution<string, ISet<string>>> tabs)
        {
            var ids = new string[tabs.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = tabs[i].Id;
            return ids;
        }
    }
}
