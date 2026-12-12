using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class FriendsViewModelTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        private static Person Steam(string name, bool online = false, string? game = null, string? last = null, int hoursAgo = 0) =>
            new(FriendService.Steam, name.ToLowerInvariant(), name, null, online, game, last, hoursAgo > 0 ? Now.AddHours(-hoursAgo) : null);

        private static Person Xbox(string name, bool online = false, string? game = null) =>
            new(FriendService.Xbox, name.ToLowerInvariant(), name, null, online, game, null, null);

        private sealed class Harness
        {
            public List<Person> People = new();
            public readonly List<string> Opened = new(), Profiles = new();
            public readonly FriendsViewModel Model;

            public Harness(params Person[] people)
            {
                People.AddRange(people);
                Model = new FriendsViewModel(() => People, Opened.Add, Profiles.Add);
                Model.Refresh();
            }

            public string[] Names => Model.List.Select(p => p.Name).ToArray();
        }

        [Fact]
        public void ThePageIsNotBuiltAgainForATimeAlone()
        {
            var h = new Harness(Steam("Ada", last: "Hades", hoursAgo: 3), Steam("Bo", online: true));
            string key = h.Model.ContentKey();

            // A refresh that moves the time, even into other words ("3 h ago" to "5 h ago"): the page changes those words in place.
            h.People[0] = h.People[0] with { LastSeen = Now.AddHours(-3).AddMinutes(-20) };
            Assert.Equal(key, h.Model.ContentKey());
            h.People[0] = h.People[0] with { LastSeen = Now.AddHours(-5) };
            Assert.Equal(key, h.Model.ContentKey());

            // A time where there was none changes only the words too.
            h.People[1] = h.People[1] with { Online = false, LastSeen = Now.AddDays(-2) };
            string offline = h.Model.ContentKey();
            Assert.NotEqual(key, offline); // went offline: drawn differently
            h.People[1] = h.People[1] with { LastSeen = null };
            Assert.Equal(offline, h.Model.ContentKey());
        }

        [Fact]
        public void ThePageIsBuiltAgainWhenAFriendOrTheOrderChanges()
        {
            var h = new Harness(Steam("Ada", last: "Hades", hoursAgo: 3), Steam("Bo", last: "Celeste", hoursAgo: 4), Xbox("Cy"));
            string key = h.Model.ContentKey();

            // Somebody starts a game.
            h.People[2] = h.People[2] with { Online = true, Game = "Forza Horizon 6" };
            string playing = h.Model.ContentKey();
            Assert.NotEqual(key, playing);

            // The same words for both, but the other was seen last: they change places in the offline list.
            h.People[0] = h.People[0] with { LastSeen = Now.AddHours(-4).AddMinutes(-30) };
            h.People[1] = h.People[1] with { LastSeen = Now.AddHours(-4).AddMinutes(-10) };
            string a = h.Model.ContentKey();
            h.People[1] = h.People[1] with { LastSeen = Now.AddHours(-4).AddMinutes(-50) };
            Assert.NotEqual(a, h.Model.ContentKey());

            // The filter is part of what is shown.
            h.Model.Run(FriendsViewModel.FilterNext);
            Assert.NotEqual(a, h.Model.ContentKey());
        }

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[]
                {
                    "friends.filter", "friends.filters", "friends.offline", "friends.online", "friends.people", "friends.playing", "friends.selected",
                    "friends.selected.place",
                },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[]
                {
                    "friends.filter.next", "friends.filter.previous", "friends.filter.set", "friends.play", "friends.profile", "friends.select",
                    "friends.select.next", "friends.select.previous",
                },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
        }

        [Fact]
        public void PlayingComesFirstThenOnlineThenOfflineWithALastGameFirst()
        {
            var h = new Harness(
                Steam("Zed"), Steam("Mia", last: "Hades", hoursAgo: 5), Steam("Bo", online: true), Steam("Ann", online: true, game: "Celeste"),
                Steam("Kai", last: "Tunic", hoursAgo: 1), Steam("Al", online: true), Steam("Lu", online: true, game: "Balatro"));
            Assert.Equal(new[] { "Ann", "Lu", "Al", "Bo", "Kai", "Mia", "Zed" }, h.Names);
            Assert.Equal(new[] { "Ann", "Lu" }, h.Model.Playing.Select(p => p.Name));
            Assert.Equal(new[] { "Al", "Bo" }, h.Model.Online.Select(p => p.Name));
            Assert.Same(h.Model.List, h.Model.Read(FriendsViewModel.PeopleFeed));
        }

        [Fact]
        public void TheSameFriendStaysSelectedWhenARefreshMovesThem()
        {
            var h = new Harness(Steam("Ann", online: true), Steam("Bo", online: true), Steam("Cy", online: true));
            Assert.True(h.Model.Run(FriendsViewModel.SelectAt, 2));
            Assert.Equal("Cy", h.Model.Selected?.Name);
            // Cy starts a game: playing comes first, and the selection follows.
            h.People[2] = Steam("Cy", online: true, game: "Celeste");
            h.Model.Refresh();
            Assert.Equal(0, h.Model.Index);
            Assert.Equal("Cy", h.Model.Selected?.Name);
            Assert.Equal("steam:cy", h.Model.SelectedKey);
        }

        [Fact]
        public void SelectionStopsAtTheEnds()
        {
            var h = new Harness(Steam("Ann", online: true), Steam("Bo", online: true));
            Assert.False(h.Model.Run(FriendsViewModel.SelectPrevious));
            Assert.True(h.Model.Run(FriendsViewModel.SelectNext));
            Assert.Equal("Bo", h.Model.Selected?.Name);
            Assert.False(h.Model.Run(FriendsViewModel.SelectNext));
            Assert.False(h.Model.Run(FriendsViewModel.SelectAt, 5));
            Assert.False(h.Model.Run("friends.unknown"));
        }

        [Fact]
        public void TheFilterNarrowsTheListStartsAtTheTopAndWrapsAround()
        {
            var h = new Harness(Steam("Ann", online: true), Xbox("Bo", online: true), Steam("Cy", online: true));
            Assert.Equal(new (FriendService?, int)[] { (null, 3), (FriendService.Steam, 2), (FriendService.Xbox, 1) }, h.Model.FilterOptions());
            h.Model.Run(FriendsViewModel.SelectAt, 2);

            Assert.True(h.Model.Run(FriendsViewModel.FilterNext));
            Assert.Equal(FriendService.Steam, h.Model.Filter);
            Assert.Equal(new[] { "Ann", "Cy" }, h.Names);
            Assert.Equal(0, h.Model.Index);

            Assert.True(h.Model.Run(FriendsViewModel.FilterNext));
            Assert.Equal(new[] { "Bo" }, h.Names);
            Assert.True(h.Model.Run(FriendsViewModel.FilterNext));
            Assert.Null(h.Model.Filter);
            Assert.True(h.Model.Run(FriendsViewModel.FilterPrevious));
            Assert.Equal(FriendService.Xbox, h.Model.Filter);

            Assert.False(h.Model.Run(FriendsViewModel.FilterSet, FriendService.Xbox));
            Assert.True(h.Model.Run(FriendsViewModel.FilterSet, null));
            Assert.Equal(3, h.Model.List.Count);
        }

        [Fact]
        public void OneServiceHasNothingToFilter()
        {
            var h = new Harness(Steam("Ann", online: true), Steam("Bo"));
            Assert.Equal(2, h.Model.FilterOptions().Count); // All and Steam: the same list
            var none = new Harness();
            Assert.Single(none.Model.FilterOptions());
            Assert.False(none.Model.Run(FriendsViewModel.FilterNext));
        }

        [Fact]
        public void PlayOpensTheGameShownAndProfileTheFriendsPage()
        {
            var h = new Harness(Steam("Ann", online: true, game: "Celeste"), Steam("Bo", last: "Hades", hoursAgo: 2), Steam("Cy"));
            Assert.True(h.Model.Run(FriendsViewModel.Play));
            h.Model.Run(FriendsViewModel.SelectNext);
            Assert.True(h.Model.Run(FriendsViewModel.Play));
            Assert.Equal(new[] { "Celeste", "Hades" }, h.Opened);

            h.Model.Run(FriendsViewModel.SelectNext);
            Assert.False(h.Model.Run(FriendsViewModel.Play)); // nothing known to play
            Assert.True(h.Model.Run(FriendsViewModel.Profile));
            Assert.Equal(new[] { "https://steamcommunity.com/profiles/cy/" }, h.Profiles);
        }

        [Fact]
        public void NobodyMeansNothingSelectedAndNothingToDo()
        {
            var h = new Harness();
            Assert.Null(h.Model.Selected);
            Assert.Null(h.Model.SelectedKey);
            Assert.False(h.Model.Run(FriendsViewModel.Play));
            Assert.False(h.Model.Run(FriendsViewModel.Profile));
            Assert.False(h.Model.Run(FriendsViewModel.SelectNext));
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>Every feed's value now, as a test compares it: the lists by the friends in them, in order.</summary>
        private static Dictionary<string, object?> Snapshot(FriendsViewModel model)
        {
            var values = new Dictionary<string, object?>();
            foreach (var id in model.FeedIds) values[id] = model.Read(id);
            return values;
        }

        private static bool SameValue(object? a, object? b) => (a, b) switch
        {
            (IReadOnlyList<Person> x, IReadOnlyList<Person> y) => x.SequenceEqual(y),
            (IReadOnlyList<(FriendService?, int)> x, IReadOnlyList<(FriendService?, int)> y) => x.SequenceEqual(y),
            _ => Equals(a, b),
        };

        [Fact]
        public void FeedChangedNamesEachChangedFeedOnceAndNothingElse()
        {
            var h = new Harness(Steam("Ann", online: true, game: "Celeste"), Steam("Bo", last: "Hades", hoursAgo: 2), Xbox("Cy", online: true));
            var told = new List<string>();
            h.Model.FeedChanged += told.Add;

            void Check(string what, Action call)
            {
                var before = Snapshot(h.Model);
                told.Clear();
                call();
                var after = Snapshot(h.Model);
                var changed = h.Model.FeedIds.Where(id => !SameValue(before[id], after[id])).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                Assert.True(told.Count == told.Distinct().Count(), $"{what}: a feed was announced twice: {string.Join(", ", told)}");
                Assert.True(changed.SequenceEqual(told.OrderBy(id => id, StringComparer.Ordinal)),
                    $"{what}: changed {string.Join(", ", changed)}; announced {string.Join(", ", told)}");
            }

            Check("the same refresh", () => h.Model.Refresh());
            Check("next friend", () => h.Model.Run(FriendsViewModel.SelectNext));
            Check("previous friend", () => h.Model.Run(FriendsViewModel.SelectPrevious));
            Check("previous past the top", () => h.Model.Run(FriendsViewModel.SelectPrevious));
            Check("pick the last", () => h.Model.Run(FriendsViewModel.SelectAt, 2));
            Check("pick it again", () => h.Model.Run(FriendsViewModel.SelectAt, 2));
            Check("pick off the list", () => h.Model.Run(FriendsViewModel.SelectAt, 9));
            Check("filter to Steam", () => h.Model.Run(FriendsViewModel.FilterNext));
            Check("filter to Xbox", () => h.Model.Run(FriendsViewModel.FilterNext));
            Check("Xbox again", () => h.Model.Run(FriendsViewModel.FilterSet, FriendService.Xbox));
            Check("everyone", () => h.Model.Run(FriendsViewModel.FilterSet, null));
            Check("play", () => h.Model.Run(FriendsViewModel.Play));
            Check("profile", () => h.Model.Run(FriendsViewModel.Profile));
            h.People[1] = h.People[1] with { Online = true, Game = "Hades" };
            Check("refresh with Bo playing", () => h.Model.Refresh());
            h.People.Add(Steam("Dee"));
            Check("refresh with a new friend", () => h.Model.Refresh());
            h.People.RemoveAt(0);
            Check("refresh without the friend picked", () => h.Model.Refresh());
            h.People.Clear();
            Check("refresh with nobody", () => h.Model.Refresh());
        }

        [Fact]
        public void NothingIsNotedWithoutAListener()
        {
            // No subscriber: the calls behave as before and nothing is announced to anyone.
            var h = new Harness(Steam("Ann", online: true), Xbox("Bo"));
            Assert.True(h.Model.Run(FriendsViewModel.SelectNext));
            Assert.True(h.Model.Run(FriendsViewModel.FilterNext));
            h.Model.Refresh();
            Assert.Equal(new[] { "Ann" }, h.Names);

            var told = new List<string>();
            h.Model.FeedChanged += told.Add;
            h.Model.Refresh();
            Assert.Empty(told);
        }
    }
}
