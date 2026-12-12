using Scarlett.Services.Library;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class SgdbPickTests
    {
        private static SgdbImage Hero(string name, int score = 0, int up = 0, string style = "alternate", int width = 1920,
            string mime = "image/png", bool nsfw = false, bool humor = false, bool epilepsy = false, string extension = ".png") =>
            new($"https://cdn2.steamgriddb.com/hero/{name}{extension}", "", style, width, width * 620 / 1920, mime,
                nsfw, humor, epilepsy, score, up, null);

        // Lower case and letters only, as UnifiedStore.Key compares titles.
        private static string Key(string title) => new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        [Fact]
        public void The_most_popular_hero_comes_first()
        {
            var picked = SgdbPick.AutomaticHeroes(new[] { Hero("low", score: 2, up: 9), Hero("top", score: 7, up: 7), Hero("tie", score: 2, up: 12) });
            Assert.Equal(new[] { "top", "tie", "low" }, picked.Select(h => h.Url.Split('/')[^1].Split('.')[0]));
        }

        [Fact]
        public void Adult_joke_flashing_blurred_and_small_heroes_are_left_out()
        {
            var picked = SgdbPick.AutomaticHeroes(new[]
            {
                Hero("nsfw", score: 99, nsfw: true), Hero("humor", score: 98, humor: true), Hero("epilepsy", score: 97, epilepsy: true),
                Hero("blurred", score: 96, style: "Blurred"), Hero("small", score: 95, width: 1600), Hero("kept", score: 1),
                Hero("material", score: 0, style: "material"), Hero("big", score: 0, width: 3840),
            });
            Assert.Equal(new[] { "kept", "material", "big" }, picked.Select(h => h.Url.Split('/')[^1].Split('.')[0]));
        }

        [Theory]
        [InlineData("image/webp", ".webp")]
        [InlineData("image/gif", ".gif")]
        [InlineData("image/png", ".webm")]
        [InlineData("video/mp4", ".mp4")]
        public void Animated_heroes_are_left_out(string mime, string extension) =>
            Assert.Empty(SgdbPick.AutomaticHeroes(new[] { Hero("moving", score: 50, mime: mime, extension: extension) }));

        [Fact]
        public void No_hero_left_gives_none() => Assert.Empty(SgdbPick.AutomaticHeroes(Array.Empty<SgdbImage>()));

        [Fact]
        public void A_title_matches_the_one_game_with_its_exact_name()
        {
            var matches = new[] { (11, "Hades II"), (12, "Hades"), (13, "Hades: Battle Out of Hell") };
            Assert.Equal(12, SgdbPick.SingleExact(matches, "HADES", Key));
            Assert.Equal(11, SgdbPick.SingleExact(matches, "Hades II", Key));
            Assert.Null(SgdbPick.SingleExact(matches, "Hades 2", Key));
        }

        [Fact]
        public void A_close_name_is_no_match()
        {
            var matches = new[] { (21, "Hollow Knight: Silksong"), (22, "Hollow Knight Voidheart Edition") };
            Assert.Null(SgdbPick.SingleExact(matches, "Hollow Knight", Key));
            Assert.Null(SgdbPick.SingleExact(matches, "", Key));
        }

        [Fact]
        public void Two_games_with_the_same_name_are_no_match_by_themselves_but_the_picker_gets_the_first()
        {
            var matches = new[] { (31, "DOOM"), (32, "Doom"), (31, "DOOM") };
            Assert.Null(SgdbPick.SingleExact(matches, "Doom", Key));
            Assert.Equal(31, SgdbPick.FirstExact(matches, "Doom", Key));
        }

        [Fact]
        public void The_same_game_listed_twice_is_still_one_match() =>
            Assert.Equal(41, SgdbPick.SingleExact(new[] { (41, "Celeste"), (41, "Celeste") }, "Celeste", Key));

        [Fact]
        public void Requests_are_spaced_and_a_burst_waits_its_turn()
        {
            var pacer = new RequestPacer(TimeSpan.FromMilliseconds(334));
            var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(TimeSpan.Zero, pacer.Reserve(now));
            Assert.Equal(TimeSpan.FromMilliseconds(334), pacer.Reserve(now));
            Assert.Equal(TimeSpan.FromMilliseconds(668), pacer.Reserve(now));
            // Idle for a while: the next goes at once.
            Assert.Equal(TimeSpan.Zero, pacer.Reserve(now.AddSeconds(5)));
        }

        [Fact]
        public void Too_many_requests_holds_everyone_back()
        {
            var pacer = new RequestPacer(TimeSpan.FromMilliseconds(334));
            var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
            pacer.Hold(now, TimeSpan.FromSeconds(30));
            Assert.Equal(TimeSpan.FromSeconds(30), pacer.Reserve(now));
            // A shorter pause doesn't shorten a longer one.
            pacer.Hold(now, TimeSpan.FromSeconds(1));
            Assert.Equal(TimeSpan.FromSeconds(30) + TimeSpan.FromMilliseconds(334), pacer.Reserve(now));
        }

        [Fact]
        public void The_back_off_is_what_was_asked_within_bounds()
        {
            Assert.Equal(TimeSpan.FromMinutes(1), RequestPacer.BackOff(null));
            Assert.Equal(TimeSpan.FromSeconds(5), RequestPacer.BackOff(TimeSpan.FromSeconds(1)));
            Assert.Equal(TimeSpan.FromSeconds(42), RequestPacer.BackOff(TimeSpan.FromSeconds(42)));
            Assert.Equal(TimeSpan.FromMinutes(5), RequestPacer.BackOff(TimeSpan.FromHours(1)));
        }
    }
}
