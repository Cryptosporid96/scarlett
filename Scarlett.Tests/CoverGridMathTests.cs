using Scarlett.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The cover grid's WinUI-free parts: its kept pictures (RecentCache), its ring's glide and its list's steps.</summary>
    public sealed class CoverGridMathTests
    {
        // ── RecentCache ─────────────────────────────────────────────────

        [Fact]
        public void TheValueUsedLongestAgoGoesPastTheLimit()
        {
            var cache = new RecentCache<string, int>(2);
            cache.Put("a", 1);
            cache.Put("b", 2);
            Assert.True(cache.TryGet("a", out _)); // "a" is now the most recent
            cache.Put("c", 3);
            Assert.Equal(2, cache.Count);
            Assert.False(cache.TryGet("b", out _));
            Assert.True(cache.TryGet("a", out int a));
            Assert.Equal(1, a);
            Assert.True(cache.TryGet("c", out int c));
            Assert.Equal(3, c);
        }

        [Fact]
        public void PuttingAKeyAgainReplacesItsValueAndKeepsOne()
        {
            var cache = new RecentCache<(string, int), string>(3);
            cache.Put(("cover", 300), "old");
            cache.Put(("cover", 300), "new");
            cache.Put(("cover", 600), "wide");
            Assert.Equal(2, cache.Count);
            Assert.True(cache.TryGet(("cover", 300), out var value));
            Assert.Equal("new", value);
        }

        [Fact]
        public void RemoveAndClearForget()
        {
            var cache = new RecentCache<string, int>(4);
            cache.Put("a", 1);
            cache.Put("b", 2);
            Assert.True(cache.Remove("a"));
            Assert.False(cache.Remove("a"));
            Assert.False(cache.TryGet("a", out _));
            cache.Clear();
            Assert.Equal(0, cache.Count);
            Assert.False(cache.TryGet("b", out _));
            // Still works after a clear, up to the limit.
            for (int i = 0; i < 10; i++) cache.Put("k" + i, i);
            Assert.Equal(4, cache.Count);
            Assert.True(cache.TryGet("k9", out _));
            Assert.False(cache.TryGet("k5", out _));
        }

        // ── RingGlide ───────────────────────────────────────────────────

        private const double Speed = 18; // Motion.RingSpeed at normal motion

        /// <summary>The ring as it used to move: a fixed fraction of the way left each frame, there once closer than Settle.</summary>
        private static List<double> OldSteps(double from, double to, double frame)
        {
            var at = new List<double> { from };
            double v = from, k = 1 - Math.Exp(-Speed * frame);
            while (true)
            {
                double d = to - v;
                if (Math.Abs(d) < RingGlide.Settle) { v = to; at.Add(v); break; }
                v += d * k;
                at.Add(v);
            }
            return at;
        }

        [Theory]
        [InlineData(0, 240)]     // a step down a row
        [InlineData(500, 340)]   // a step back across a column
        [InlineData(0, 1200)]    // a long jump (a new section's first tile)
        public void TheGlideFollowsTheOldFrameByFrameCurve(double from, double to)
        {
            const double frame = 1.0 / 120;
            var glide = RingGlide.Plan(from, 0, to, 0, Speed);
            var old = OldSteps(from, to, frame);
            for (int n = 0; n < old.Count + 10; n++)
            {
                double expected = n < old.Count ? old[n] : to;
                Assert.InRange(glide.Position(n * frame).X, expected - 0.31, expected + 0.31);
            }
            // It ends on the cover, about when the old steps did: they were there on the frame after the one that came
            // within Settle, and old holds the start and then one value a frame.
            Assert.Equal(to, glide.Position(glide.Seconds).X);
            Assert.InRange(glide.Seconds, (old.Count - 4) * frame, (old.Count - 1) * frame);
        }

        [Fact]
        public void BothAxesKeepTogether()
        {
            var glide = RingGlide.Plan(0, 0, 300, 100, Speed);
            for (double t = 0; t < glide.Seconds; t += 0.01)
            {
                var (x, y) = glide.Position(t);
                Assert.Equal(x / 300, y / 100, 6);
            }
            Assert.Equal((300.0, 100.0), glide.Position(glide.Seconds + 1));
        }

        [Fact]
        public void TinyMovesAndNoMotionJump()
        {
            Assert.True(RingGlide.Plan(10, 10, 10.2, 10.1, Speed).Jumps);
            Assert.True(RingGlide.Plan(0, 0, 0, 0, Speed).Jumps);
            // Reduced motion: Motion.RingSpeed is 1000, which takes well under a frame.
            var reduced = RingGlide.Plan(0, 0, 240, 0, 1000);
            Assert.True(reduced.Jumps || reduced.Seconds < 0.01);
            Assert.Equal((240.0, 0.0), reduced.Position(0.01));
            var at = RingGlide.At(5, 6);
            Assert.Equal((5.0, 6.0), at.Position(0));
        }

        [Fact]
        public void TheExponentIsTheLogOfTheDistanceInSettles()
        {
            var glide = RingGlide.Plan(0, 0, 0, 300, Speed);
            Assert.Equal(Math.Log(300 / RingGlide.Settle), glide.Exponent, 9);
            Assert.Equal(glide.Exponent / Speed, glide.Seconds, 9);
            Assert.Equal(0, glide.Progress(0));
            Assert.Equal(1, glide.Progress(glide.Seconds));
        }

        // ── ListEdits ───────────────────────────────────────────────────

        private sealed class Tile(string name)
        {
            public override string ToString() => name;
        }

        private static List<Tile> Tiles(int count) => Enumerable.Range(0, count).Select(i => new Tile("t" + i)).ToList();

        private static void AssertTurnsInto(List<Tile> from, List<Tile> to, int maxEdits = 1000)
        {
            var edits = ListEdits.Plan(from, to, maxEdits);
            Assert.NotNull(edits);
            var work = new List<Tile>(from);
            ListEdits.Apply(work, edits!);
            Assert.Equal(to.Count, work.Count);
            for (int i = 0; i < to.Count; i++) Assert.Same(to[i], work[i]);
        }

        [Fact]
        public void TheSameListTakesNoSteps()
        {
            var tiles = Tiles(20);
            var edits = ListEdits.Plan(tiles, new List<Tile>(tiles), 24);
            Assert.NotNull(edits);
            Assert.Empty(edits!);
        }

        [Fact]
        public void OneGameAddedRemovedOrPlayedTakesOneStep()
        {
            var tiles = Tiles(50);
            var added = new List<Tile>(tiles);
            added.Insert(7, new Tile("new"));
            var edits = ListEdits.Plan(tiles, added, 24)!;
            Assert.Single(edits);
            Assert.Equal(ListEditKind.Insert, edits[0].Kind);
            AssertTurnsInto(tiles, added);

            var removed = new List<Tile>(tiles);
            removed.RemoveAt(30);
            Assert.Single(ListEdits.Plan(tiles, removed, 24)!);
            AssertTurnsInto(tiles, removed);

            // Recently played: the game played comes to the front.
            var played = new List<Tile>(tiles);
            var game = played[40];
            played.RemoveAt(40);
            played.Insert(0, game);
            edits = ListEdits.Plan(tiles, played, 24)!;
            Assert.Single(edits);
            Assert.Equal(ListEditKind.Move, edits[0].Kind);
            AssertTurnsInto(tiles, played);
        }

        [Fact]
        public void AnyMixOfStepsEndsOnTheNewList()
        {
            var random = new Random(7);
            for (int round = 0; round < 200; round++)
            {
                var pool = Tiles(30);
                var from = pool.OrderBy(_ => random.Next()).Take(random.Next(0, 25)).ToList();
                var to = pool.OrderBy(_ => random.Next()).Take(random.Next(0, 25)).ToList();
                AssertTurnsInto(from, to);
                // Mostly the same, a little changed.
                var near = new List<Tile>(from);
                if (near.Count > 0) near.RemoveAt(random.Next(near.Count));
                near.Insert(random.Next(near.Count + 1), new Tile("n" + round));
                if (near.Count > 2) (near[0], near[^1]) = (near[^1], near[0]);
                AssertTurnsInto(from, near);
            }
        }

        [Fact]
        public void ANewSortOrAnObjectTwiceStartsOver()
        {
            var tiles = Tiles(100);
            var reversed = Enumerable.Reverse(tiles).ToList();
            Assert.Null(ListEdits.Plan(tiles, reversed, 24));
            Assert.Null(ListEdits.Plan(tiles, Tiles(100), 24)); // all new objects

            var twice = new List<Tile>(tiles.Take(5)) { tiles[0] };
            Assert.Null(ListEdits.Plan(tiles.Take(5).ToList(), twice, 24));
            Assert.Null(ListEdits.Plan(twice, tiles.Take(5).ToList(), 24));
        }
    }
}
