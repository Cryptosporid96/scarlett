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
            Assert.Equal(135, width);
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
            Assert.Equal(144, width);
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
        [InlineData(706, 6)]   // the Go 2's Library between Blades' blades: 5 columns of 138 sat exactly on the line
        [InlineData(703, 6)]
        [InlineData(920, 6)]   // six of 150 exactly: Scarlett Default's tiles on the line too
        [InlineData(959, 6)]
        [InlineData(1100, 8)]
        public void TheColumnsHoldWhenTheLayoutMeasuresAHairNarrower(double gridWidth, int asked)
        {
            var (columns, width) = GridFit.Fit(gridWidth, asked, 150, 4);
            Assert.Equal(columns, GridFit.Drawn(gridWidth - 1, width, 4, columns));
        }

        [Fact]
        public void TheGo2sLibraryHadNoSlackBefore()
        {
            // 706 wide, 5 columns of 138: 5.000 tiles fit, so a measure a hair narrower drew 4.
            Assert.Equal(4, GridFit.Drawn(705.9, 138, 4, 5));
            Assert.Equal(5, GridFit.Drawn(705.9, GridFit.Fit(706, 6, 150, 4).ItemWidth, 4, 5));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void AGridNotLaidOutYetKeepsWhatItAskedFor(double gridWidth) =>
            Assert.Equal((6, 150.0), GridFit.Fit(gridWidth, 6, 150, 4));
    }
}
