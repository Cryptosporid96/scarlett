using Scarlett.Controls;
using Xunit;

namespace Scarlett.Tests
{
    public class GridFitTests
    {
        [Fact]
        public void BetweenBladesTheLibraryDropsAColumnRatherThanDrawFewerThanItCounts()
        {
            // The Library's grid between Blades' blades: 703 wide, asked for 6 columns of 150 (920 with the gaps).
            var (columns, width) = GridFit.Fit(703, 6, 150, 4);
            Assert.Equal(5, columns);
            Assert.Equal(137, width);
            Assert.Equal(columns, GridFit.Drawn(703, width, 4, columns));
            // Before: the layout fitted 4 columns of 150 while the cursor stepped by 6.
            Assert.Equal(4, GridFit.Drawn(703, 150, 4, 6));
        }

        [Fact]
        public void ScarlettDefaultsLibraryKeepsItsColumnsAndWidth()
        {
            var (columns, width) = GridFit.Fit(959, 6, 150, 4);
            Assert.Equal(6, columns);
            Assert.Equal(150, width);
        }

        [Fact]
        public void ASlightlyNarrowGridKeepsItsColumnsWithNarrowerTiles()
        {
            var (columns, width) = GridFit.Fit(900, 6, 150, 4);
            Assert.Equal(6, columns);
            Assert.Equal(146, width);
            Assert.Equal(6, GridFit.Drawn(900, width, 4, 6));
        }

        [Theory]
        [InlineData(300, 6)]
        [InlineData(703, 6)]
        [InlineData(1100, 8)]
        [InlineData(2400, 12)]
        [InlineData(140, 6)]
        public void TheLayoutAlwaysDrawsTheColumnsTheCursorCounts(double gridWidth, int asked)
        {
            var (columns, width) = GridFit.Fit(gridWidth, asked, 150, 4);
            Assert.Equal(columns, GridFit.Drawn(gridWidth, width, 4, columns));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void AGridNotLaidOutYetKeepsWhatItAskedFor(double gridWidth) =>
            Assert.Equal((6, 150.0), GridFit.Fit(gridWidth, 6, 150, 4));
    }
}
