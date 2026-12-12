using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>One image in a SteamGridDB answer, with what the automatic choice judges it by.</summary>
    public sealed record SgdbImage(string Url, string Thumb, string? Style, int Width, int Height, string? Mime,
        bool Nsfw, bool Humor, bool Epilepsy, int Score, int Upvotes, string? Language);

    /// <summary>
    /// The rules for using SteamGridDB art without being asked: which hero a game gets when it has no official banner,
    /// and which SteamGridDB game a title stands for.
    /// </summary>
    public static class SgdbPick
    {
        /// <summary>A hero narrower than this is too soft for Home's full-width banner.</summary>
        public const int MinHeroWidth = 1920;

        /// <summary>
        /// The heroes a game may get on its own, most popular first: still pictures at least <see cref="MinHeroWidth"/>
        /// wide, with nothing marked adult, joke or flashing, and not the "blurred" style (a smeared copy of other art).
        /// Popular is SteamGridDB's score (up votes less down votes), then the up votes.
        /// </summary>
        public static List<SgdbImage> AutomaticHeroes(IEnumerable<SgdbImage> heroes) => heroes
            .Where(hero => !hero.Nsfw && !hero.Humor && !hero.Epilepsy && !Animated(hero)
                           && !string.Equals(hero.Style, "blurred", StringComparison.OrdinalIgnoreCase)
                           && hero.Width >= MinHeroWidth)
            .OrderByDescending(hero => hero.Score).ThenByDescending(hero => hero.Upvotes)
            .ToList();

        /// <summary>
        /// A moving picture: a video, or a GIF or WebP, which SteamGridDB uses for its animated art. Home shows a still
        /// banner.
        /// </summary>
        public static bool Animated(SgdbImage image) =>
            image.Url.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)
            || image.Url.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            || image.Url.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            || image.Url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
            || image.Mime is "image/gif" or "image/webp" or "video/webm" or "video/mp4";

        /// <summary>
        /// The SteamGridDB game a title stands for when art is chosen without asking: the one game whose name is the same
        /// as the title's (compared by <paramref name="key"/>). None when no game has that name, or when more than one
        /// does: a remake and its original share a name, and the wrong one's art is worse than none.
        /// </summary>
        public static int? SingleExact(IEnumerable<(int Id, string Name)> matches, string title, Func<string, string> key)
        {
            var wanted = key(title);
            if (wanted.Length == 0) return null;
            return matches.Where(match => match.Id > 0 && key(match.Name) == wanted).Select(match => match.Id)
                .Distinct().Take(2).ToArray() is [var id] ? id : null;
        }

        /// <summary>The first game with the title's name, for the artwork picker, where the player sees what they get.</summary>
        public static int? FirstExact(IEnumerable<(int Id, string Name)> matches, string title, Func<string, string> key)
        {
            var wanted = key(title);
            if (wanted.Length == 0) return null;
            var first = matches.FirstOrDefault(match => match.Id > 0 && key(match.Name) == wanted);
            return first.Id > 0 ? first.Id : null;
        }
    }

    /// <summary>
    /// Spaces requests to one service: each waits its turn, at most one per <c>spacing</c>, and a "too many requests"
    /// answer holds everyone back until the service said to come back. Thread-safe.
    /// </summary>
    public sealed class RequestPacer
    {
        private readonly TimeSpan _spacing;
        private readonly object _gate = new();
        private DateTime _next = DateTime.MinValue;

        public RequestPacer(TimeSpan spacing) => _spacing = spacing;

        /// <summary>Takes the next turn: how long to wait from <paramref name="now"/> before sending.</summary>
        public TimeSpan Reserve(DateTime now)
        {
            lock (_gate)
            {
                var start = _next > now ? _next : now;
                _next = start + _spacing;
                return start - now;
            }
        }

        /// <summary>The service asked for a pause: no turn starts before <paramref name="now"/> + <paramref name="pause"/>.</summary>
        public void Hold(DateTime now, TimeSpan pause)
        {
            lock (_gate)
            {
                var until = now + pause;
                if (until > _next) _next = until;
            }
        }

        /// <summary>
        /// How long to stay away after "too many requests": what the service asked, kept between 5 seconds and 5 minutes,
        /// or a minute when it didn't say.
        /// </summary>
        public static TimeSpan BackOff(TimeSpan? asked)
        {
            if (asked is not TimeSpan wait) return TimeSpan.FromMinutes(1);
            if (wait < TimeSpan.FromSeconds(5)) return TimeSpan.FromSeconds(5);
            return wait > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : wait;
        }
    }
}
