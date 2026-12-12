using Scarlett.Controls;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ShelfWindowTests
    {
        /// <summary>Rows of the given height one under another, the page scrolled down by <paramref name="scrolled"/>.</summary>
        private static (double Top, double Height)[] Rows(int count, double height, double scrolled) =>
            Enumerable.Range(0, count).Select(i => (i * height - scrolled, height)).ToArray();

        [Fact]
        public void RowsPartlyInViewCount()
        {
            var rows = new (double, double)[] { (-300, 200), (-50, 200), (200, 200), (450, 200) };
            Assert.Equal((1, 2), ShelfWindow.RowsInView(rows, 400));
        }

        [Fact]
        public void ARowOnlyTouchingTheViewsEdgeIsOutOfView()
        {
            var rows = new (double, double)[] { (-200, 200), (0, 200), (200, 200), (400, 200) };
            Assert.Equal((1, 2), ShelfWindow.RowsInView(rows, 400));
        }

        [Fact]
        public void ARowNotLaidOutYetIsOutOfView()
        {
            var rows = new (double, double)[] { (0, 0), (0, 200), (200, 0) };
            Assert.Equal((1, 1), ShelfWindow.RowsInView(rows, 400));
        }

        [Fact]
        public void NoRowInViewIsNull()
        {
            Assert.Null(ShelfWindow.RowsInView(new (double, double)[] { (500, 200), (700, 200) }, 400));
            Assert.Null(ShelfWindow.RowsInView(new (double, double)[0], 400));
        }

        [Fact]
        public void TilesInViewFollowTheRowsScroll()
        {
            // Tiles 100 apart, the first 20 in, 450 of the row visible.
            Assert.Equal((0, 5), ShelfWindow.TilesInView(0, 450, 20, 100, 10));
            Assert.Equal((3, 8), ShelfWindow.TilesInView(320, 450, 20, 100, 10));
            Assert.Equal((8, 10), ShelfWindow.TilesInView(900, 450, 20, 100, 10));
        }

        [Fact]
        public void ARowWithNothingToShowHasNoTilesInView()
        {
            Assert.Equal((0, 0), ShelfWindow.TilesInView(0, 450, 20, 100, 0));
            Assert.Equal((0, 0), ShelfWindow.TilesInView(0, 0, 20, 100, 10));
            Assert.Equal((0, 0), ShelfWindow.TilesInView(5000, 450, 20, 100, 10));
        }

        [Fact]
        public void WideningStaysWithinTheRow()
        {
            Assert.Equal((2, 9), ShelfWindow.Widen((3, 8), 1, 10));
            Assert.Equal((0, 6), ShelfWindow.Widen((0, 5), 1, 10));
            Assert.Equal((7, 10), ShelfWindow.Widen((8, 10), 1, 10));
            Assert.Equal((0, 0), ShelfWindow.Widen((0, 0), 1, 10));
        }

        [Fact]
        public void SteppingDownARowBringsInOnlyARowThatWasAlreadyNextToTheView()
        {
            var before = ShelfWindow.RowsInView(Rows(8, 200, 0), 500)!.Value;
            var after = ShelfWindow.RowsInView(Rows(8, 200, 200), 500)!.Value;
            var near = ShelfWindow.Widen((before.First, before.Last + 1), 1, 8);
            Assert.Equal((0, 2), before);
            Assert.Equal((1, 3), after);
            Assert.InRange(after.Last, near.Start, near.End - 1);
        }

        [Fact]
        public void SteppingAlongARowBringsInOnlyATileThatWasAlreadyNextToTheView()
        {
            var before = ShelfWindow.TilesInView(300, 450, 20, 100, 10);
            var after = ShelfWindow.TilesInView(400, 450, 20, 100, 10);
            var near = ShelfWindow.Widen(before, 1, 10);
            Assert.True(after.Start >= near.Start && after.End <= near.End);
        }
    }
}
