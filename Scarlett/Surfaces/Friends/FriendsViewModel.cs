using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    internal enum FriendService { Steam, Epic, Xbox }

    /// <summary>A friend on one service, with what they play now or played last.</summary>
    internal sealed record Person(FriendService Service, string Id, string Name, string? Avatar, bool Online,
        string? Game, string? LastGame, DateTimeOffset? LastSeen)
    {
        public string Key => Service.ToString().ToLowerInvariant() + ":" + Id;
        public string ServiceName => Service.ToString();
        public string? ShownGame => Game ?? LastGame;
        public string ProfileUrl => Service switch
        {
            FriendService.Steam => $"https://steamcommunity.com/profiles/{Id}/",
            FriendService.Epic => $"https://store.epicgames.com/u/{Id}",
            _ => $"https://www.xbox.com/play/user/{Uri.EscapeDataString(Name)}",
        };
    }

    /// <summary>
    /// The Friends page's model: Steam, Epic and Xbox friends in one list, grouped into playing, online and offline,
    /// with one selected. Offline friends with a known last game come first, so the page opens on a game even when
    /// nobody is online. A filter by service narrows the list. After every action and <see cref="Refresh"/> it announces
    /// each feed that changed (<see cref="SurfaceModel.FeedChanged"/>), as Home's and the Library's models do; with nothing
    /// listening nothing is noted.
    /// </summary>
    internal sealed class FriendsViewModel : SurfaceModel
    {
        // Data feeds
        public const string PeopleFeed = "friends.people", PlayingFeed = "friends.playing", OnlineFeed = "friends.online",
            OfflineFeed = "friends.offline", FiltersFeed = "friends.filters", FilterFeed = "friends.filter", SelectedFeed = "friends.selected",
            PlaceFeed = "friends.selected.place";

        // Actions
        public const string FilterPrevious = "friends.filter.previous", FilterNext = "friends.filter.next", FilterSet = "friends.filter.set",
            SelectPrevious = "friends.select.previous", SelectNext = "friends.select.next", SelectAt = "friends.select",
            Play = "friends.play", Profile = "friends.profile";

        private static readonly IReadOnlyList<Person> None = Array.Empty<Person>();

        private readonly Func<IReadOnlyList<Person>> _people;
        private readonly Action<string> _openTitle, _openProfile;

        /// <param name="people">Everyone, from every linked service (FriendsFeed).</param>
        /// <param name="openTitle">Opens a game by name: its page, or its store page when it isn't in the library.</param>
        /// <param name="openProfile">Opens a friend's profile page.</param>
        public FriendsViewModel(Func<IReadOnlyList<Person>> people, Action<string> openTitle, Action<string> openProfile)
        {
            _people = people;
            _openTitle = openTitle;
            _openProfile = openProfile;

            AddFeed(PeopleFeed, () => List);
            AddFeed(PlayingFeed, () => Playing);
            AddFeed(OnlineFeed, () => Online);
            AddFeed(OfflineFeed, () => Offline);
            AddFeed(FiltersFeed, () => FilterOptions());
            AddFeed(FilterFeed, () => Filter);
            AddFeed(SelectedFeed, () => Selected);
            AddFeed(PlaceFeed, () => Index);

            AddAction(FilterPrevious, _ => StepFilter(-1));
            AddAction(FilterNext, _ => StepFilter(+1));
            AddAction(FilterSet, arg => SetFilter(arg as FriendService?));
            AddAction(SelectPrevious, _ => Index > 0 && Select(Index - 1));
            AddAction(SelectNext, _ => Index < List.Count - 1 && Select(Index + 1));
            AddAction(SelectAt, arg => arg is int i && Select(i));
            AddAction(Play, _ =>
            {
                if (Selected?.ShownGame is not string game) return false;
                _openTitle(game);
                return true;
            });
            AddAction(Profile, _ =>
            {
                if (Selected is not Person p) return false;
                _openProfile(p.ProfileUrl);
                return true;
            });
        }

        /// <summary>The service shown, or null for everyone.</summary>
        public FriendService? Filter { get; private set; }

        public IReadOnlyList<Person> Playing { get; private set; } = None;
        public IReadOnlyList<Person> Online { get; private set; } = None;
        public IReadOnlyList<Person> Offline { get; private set; } = None;

        /// <summary>Playing, then online, then offline: the page's order, which <see cref="Index"/> counts in.</summary>
        public IReadOnlyList<Person> List { get; private set; } = None;

        public int Index { get; private set; }

        public Person? Selected => Index < List.Count ? List[Index] : null;

        /// <summary>The friend last shown, so a refresh keeps them selected wherever the list puts them.</summary>
        public string? SelectedKey { get; private set; }

        /// <summary>Regroups from the friends as they are now, keeping the same friend selected.</summary>
        public void Refresh()
        {
            var before = Note();
            Regroup();
            Tell(before);
        }

        private void Regroup()
        {
            (Playing, Online, Offline) = Arrange();
            List = Playing.Concat(Online).Concat(Offline).ToList();

            var key = SelectedKey;
            int kept = key == null ? -1 : List.ToList().FindIndex(p => p.Key == key);
            Index = kept >= 0 ? kept : Math.Clamp(Index, 0, Math.Max(0, List.Count - 1));
            Remember();
        }

        /// <summary>The friends of the service shown, in the page's three groups and their order.</summary>
        private (List<Person> Playing, List<Person> Online, List<Person> Offline) Arrange()
        {
            var people = Filter is FriendService s ? _people().Where(p => p.Service == s).ToList() : _people().ToList();
            var byName = StringComparer.CurrentCultureIgnoreCase;
            var playing = people.Where(p => p.Game != null).OrderBy(p => p.Name, byName).ToList();
            var online = people.Where(p => p.Online && p.Game == null).OrderBy(p => p.Name, byName).ToList();
            // Offline: friends with a known last game first (most recent first), then the rest by when they were last seen.
            var offline = people.Where(p => !p.Online)
                .OrderBy(p => p.LastGame == null)
                .ThenByDescending(p => p.LastSeen ?? DateTimeOffset.MinValue)
                .ThenBy(p => p.Name, byName).ToList();
            return (playing, online, offline);
        }

        /// <summary>"All" first, then each service that has friends, with how many.</summary>
        public IReadOnlyList<(FriendService? Filter, int Count)> FilterOptions()
        {
            var people = _people();
            var options = new List<(FriendService?, int)> { (null, people.Count) };
            foreach (var s in Enum.GetValues<FriendService>())
            {
                int n = people.Count(p => p.Service == s);
                if (n > 0) options.Add((s, n));
            }
            return options;
        }

        /// <summary>
        /// What the page is built from: each friend in the page's order with what is drawn of them, but not their times.
        /// The page is rebuilt when this changes. Times only change the words of a line ("5 minutes ago", "yesterday"),
        /// which the page sets in place: with the words of the times in it, a visit a minute or more after the last
        /// rebuilt the whole page (50–140 ms, and as long again to draw, at low power). A time that moves a friend
        /// still changes it, through the order.
        /// </summary>
        public string ContentKey()
        {
            var (playing, online, offline) = Arrange();
            static string Shown(Person p) => $"{p.Key}|{p.Name}|{p.Avatar}|{p.Online}|{p.Game}|{p.LastGame}";
            return $"{Filter}|{_people().Count}|{playing.Count}|{online.Count}\n{string.Join("\n", playing.Concat(online).Concat(offline).Select(Shown))}";
        }

        private bool SetFilter(FriendService? filter)
        {
            if (Filter == filter) return false;
            var before = Note();
            Filter = filter;
            Index = 0;
            SelectedKey = null;
            Regroup();
            Tell(before);
            return true;
        }

        private bool StepFilter(int delta)
        {
            var options = FilterOptions();
            if (options.Count < 2) return false;
            int i = Math.Max(0, options.ToList().FindIndex(o => o.Filter == Filter));
            return SetFilter(options[(i + delta + options.Count) % options.Count].Filter);
        }

        private bool Select(int index)
        {
            if (index < 0 || index >= List.Count) return false;
            var before = Note();
            Index = index;
            Remember();
            Tell(before);
            return true;
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values before a change, to compare with after it; null when nothing listens, so nothing is noted.</summary>
        private sealed record Values(IReadOnlyList<Person> People, IReadOnlyList<Person> Playing, IReadOnlyList<Person> Online,
            IReadOnlyList<Person> Offline, IReadOnlyList<(FriendService? Filter, int Count)> Filters, FriendService? Filter, Person? Selected, int Index);

        private Values? Note() => HasFeedListeners ? new Values(List, Playing, Online, Offline, FilterOptions(), Filter, Selected, Index) : null;

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent.
        /// The lists are made again on every regroup, so they are compared by the friends in them (a friend is a record,
        /// so one whose name, status or game changed counts as changed). The filters read the friends as they are, so they
        /// are announced when an action finds them changed.
        /// </summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            if (!before.People.SequenceEqual(List)) Announce(PeopleFeed);
            if (!before.Playing.SequenceEqual(Playing)) Announce(PlayingFeed);
            if (!before.Online.SequenceEqual(Online)) Announce(OnlineFeed);
            if (!before.Offline.SequenceEqual(Offline)) Announce(OfflineFeed);
            if (!before.Filters.SequenceEqual(FilterOptions())) Announce(FiltersFeed);
            if (before.Filter != Filter) Announce(FilterFeed);
            if (before.Selected != Selected) Announce(SelectedFeed);
            if (before.Index != Index) Announce(PlaceFeed);
        }

        private void Remember() => SelectedKey = List.Count == 0 ? null : List[Math.Clamp(Index, 0, List.Count - 1)].Key;
    }
}
