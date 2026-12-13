using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class HomeFramedArtTests
    {
        // The meta line, a gap, and the buttons: what sits under the card without a friends' line.
        private const double Under = 24 + 12 + 6 + 46;

        [Fact]
        public void BetweenTheBladesOnAGo2TheWholeHeroFits()
        {
            // Home is 1024 wide between Blades' blades on the Go 2's 1280×800.
            var (w, h) = HomeFramedArt.Card(1024, 800, HomeFramedArt.DefaultAspect, Under);
            Assert.Equal(1024 - 2 * HomeFramedArt.Side, w, 3);
            Assert.Equal(w / HomeFramedArt.DefaultAspect, h, 3);
        }

        [Fact]
        public void TheButtonsStayClearOfTheRow()
        {
            foreach (var (across, height) in new[] { (1024.0, 800.0), (1024.0, 720.0), (1376.0, 720.0), (2200.0, 900.0) })
            {
                var (_, h) = HomeFramedArt.Card(across, height, HomeFramedArt.DefaultAspect, Under);
                double buttonsEnd = HomeFramedArt.Top + h + HomeFramedArt.BelowCard + Under;
                Assert.True(buttonsEnd <= height - HomeFramedArt.RowRoom - HomeFramedArt.RowGap + 0.001, $"{across}x{height}");
            }
        }

        [Fact]
        public void TheButtonsStayClearOfQuickResumesStrip()
        {
            // The strip stands above the row in the label's place and is taller: the card gives up the difference.
            foreach (var (across, height) in new[] { (1024.0, 800.0), (1024.0, 720.0), (1376.0, 720.0), (2200.0, 900.0) })
            {
                foreach (double? stripTop in new double?[] { null, height - 362, height - 380 })
                {
                    double room = HomeFramedArt.RowRoomFor(height, strip: true, stripTop);
                    var (_, h) = HomeFramedArt.Card(across, height, HomeFramedArt.DefaultAspect, Under, room);
                    double buttonsEnd = HomeFramedArt.Top + h + HomeFramedArt.BelowCard + Under;
                    double stripStarts = stripTop ?? height - HomeFramedArt.RowRoomWithStrip;
                    Assert.True(buttonsEnd <= stripStarts - HomeFramedArt.RowGap + 0.001, $"{across}x{height}, strip at {stripTop}");
                    var (_, without) = HomeFramedArt.Card(across, height, HomeFramedArt.DefaultAspect, Under);
                    Assert.True(h <= without, $"{across}x{height}: the strip never makes the card taller");
                }
            }
        }

        [Fact]
        public void TheRowsRoomIsTheLabelsUntilTheStripShows()
        {
            Assert.Equal(HomeFramedArt.RowRoom, HomeFramedArt.RowRoomFor(720, strip: false, stripTop: null));
            // A top left over from when the strip last showed says nothing once it is hidden.
            Assert.Equal(HomeFramedArt.RowRoom, HomeFramedArt.RowRoomFor(720, strip: false, stripTop: 300));
        }

        [Fact]
        public void TheStripsRoomIsMeasuredOnceItIsLaidOut()
        {
            Assert.Equal(720 - 352.0, HomeFramedArt.RowRoomFor(720, strip: true, stripTop: 352));
            Assert.Equal(800 - 430.5, HomeFramedArt.RowRoomFor(800, strip: true, stripTop: 430.5));
        }

        [Theory]
        [InlineData(null)]   // just shown: not laid out yet
        [InlineData(0.0)]    // at the screen's top: not a place the layout puts it
        [InlineData(-40.0)]
        [InlineData(720.0)]  // off the bottom
        [InlineData(900.0)]
        public void AStripNotLaidOutYetHasAStandIn(double? stripTop) =>
            Assert.Equal(HomeFramedArt.RowRoomWithStrip, HomeFramedArt.RowRoomFor(720, strip: true, stripTop));

        [Fact]
        public void AStripNeverGivesTheCardMoreRoomThanTheLabel()
        {
            // A layout that puts the strip low: the row itself still needs its room.
            Assert.Equal(HomeFramedArt.RowRoom, HomeFramedArt.RowRoomFor(720, strip: true, stripTop: 700));
            Assert.True(HomeFramedArt.RowRoomWithStrip > HomeFramedArt.RowRoom);
        }

        [Fact]
        public void AHeldCardKeepsTheArtsShape()
        {
            // 16:9 (1280×720): too short for the whole width, so the card gets narrower rather than cutting the art.
            var (w, h) = HomeFramedArt.Card(1024, 720, HomeFramedArt.DefaultAspect, Under);
            Assert.True(w < 1024 - 2 * HomeFramedArt.Side);
            Assert.Equal(HomeFramedArt.DefaultAspect, w / h, 3);
        }

        [Fact]
        public void AnUltrawideCardIsCappedByTheScreensHeight()
        {
            // A tall ultrawide window: the width alone would make the card 773 tall.
            var (_, h) = HomeFramedArt.Card(2400, 1400, 3, 0);
            Assert.Equal(1400 * HomeFramedArt.HeightShare, h, 3);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void ArtNotOpenYetUsesAHerosShape(double aspect)
        {
            var (w, h) = HomeFramedArt.Card(1024, 800, aspect, Under);
            Assert.Equal(HomeFramedArt.DefaultAspect, w / h, 3);
        }

        [Fact]
        public void TheTintIsFaint()
        {
            Assert.Equal(56, HomeFramedArt.TintAlpha(0));
            Assert.Equal(120, HomeFramedArt.TintAlpha(1));
            Assert.Equal(120, HomeFramedArt.TintAlpha(4));
        }

        [Fact]
        public void ASmallCardGetsASmallerLogo()
        {
            Assert.Equal(120, HomeFramedArt.LogoHeight(120, 305));      // the Go 2: the banner's logo fits
            Assert.Equal(92.8, HomeFramedArt.LogoHeight(120, 232), 3);  // 16:9 art held short
            Assert.Equal(HomeFramedArt.BannerLogoWidth, HomeFramedArt.LogoWidth(944));
            Assert.Equal(206.5, HomeFramedArt.LogoWidth(413), 3);
        }
    }
}
