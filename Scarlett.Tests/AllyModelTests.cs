using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Model detection from the values Windows keeps in HKLM\HARDWARE\DESCRIPTION\System\BIOS. Product names are the
    /// ones other Ally tools record for real devices (Handheld Daemon, Handheld Companion).
    /// </summary>
    public sealed class AllyModelTests
    {
        private const string Asustek = "ASUSTeK COMPUTER INC.";

        [Theory]
        [InlineData("ROG XBOX Ally X RC74XA RC74XA", "RC74XA", "ROG Xbox Ally X20")]
        [InlineData("ROG Xbox Ally X RC73XA_RC73XA", "RC73XA", "ROG Xbox Ally X")]
        [InlineData("ROG Xbox Ally RC73YA_RC73YA", "RC73YA", "ROG Xbox Ally")]
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA", "ROG Ally X")]
        [InlineData("ROG Ally RC71L_RC71L", "RC71L", "ROG Ally")]
        public void RecognizesEachAlly(string product, string board, string expected) =>
            Assert.Equal(expected, AllyModel.Match(Asustek, Asustek, product, board)?.Name);

        [Theory]
        [InlineData("ROG XBOX Ally X RC74XB RC74XB", "RC74XB")] // a later revision
        [InlineData("", "RC74XA")]                              // product name missing: the board is enough
        [InlineData("ROG XBOX Ally X", "RC74XA_RC74XA")]        // board with a suffix
        public void RecognizesTheX20FromAnyRevisionOrField(string product, string board) =>
            Assert.Equal("ROG Xbox Ally X20", AllyModel.Match(Asustek, Asustek, product, board)?.Name);

        [Theory]
        [InlineData("ASUS", Asustek)]   // system maker shortened
        [InlineData("", Asustek)]       // only the board maker set
        [InlineData("Microsoft", "ASUSTeK Computer Inc.")]
        [InlineData(Asustek, "")]
        public void AcceptsAsusFromEitherManufacturerField(string maker, string boardMaker) =>
            Assert.Equal("ROG Xbox Ally X20", AllyModel.Match(maker, boardMaker, "ROG XBOX Ally X RC74XA RC74XA", "RC74XA")?.Name);

        [Theory]
        [InlineData(8, 8)]    // low limits apply as set: no boost floors
        [InlineData(20, 20)]
        [InlineData(5, 5)]    // the Z2 Extreme's lowest manual limit
        [InlineData(3, 5)]
        [InlineData(50, 35)]  // the X20's maximum
        public void X20LimitsApplyAsSet(int watts, int expected)
        {
            var x20 = AllyModel.Match(Asustek, Asustek, "ROG XBOX Ally X RC74XA RC74XA", "RC74XA")!;
            Assert.Equal((expected, expected, expected), x20.PowerLimits(watts));
        }

        [Theory]
        [InlineData("ROG XBOX Ally X RC74XA RC74XA", "RC74XA", 5)]  // X20: Z2 Extreme
        [InlineData("ROG XBOX Ally X RC74XB RC74XB", "RC74XB", 5)]  // a later X20 revision
        [InlineData("ROG Xbox Ally X RC73XA_RC73XA", "RC73XA", 5)]  // Xbox Ally X: Z2 Extreme
        [InlineData("ROG Xbox Ally RC73YA_RC73YA", "RC73YA", 7)]    // Z2 A
        [InlineData("ROG Ally X RC72LA_RC72LA_000123206", "RC72LA", 7)]
        [InlineData("ROG Ally RC71L_RC71L", "RC71L", 7)]
        public void LowestManualLimitFollowsTheModel(string product, string board, int lowest)
        {
            var model = AllyModel.Match(Asustek, Asustek, product, board)!;
            Assert.Equal(lowest, model.MinWatts);
            Assert.Equal((lowest, lowest, lowest), model.PowerLimits(5));
            Assert.Equal((3, 3, 3), model.PowerLimits(3, floor: 3)); // download mode's dark override still goes below
            Assert.Equal((12, 12, 12), model.PowerLimits(12));
        }

        [Fact]
        public void AnUnrecognizedAllyKeepsSevenWatts()
        {
            var model = AllyModel.MatchUnrecognized(Asustek, Asustek, "ROG Ally Z RC75XA_RC75XA", "RC75XA")!;
            Assert.Equal(AllyModel.StandardMinWatts, model.MinWatts);
            Assert.Equal((7, 7, 7), model.PowerLimits(5));
        }

        [Theory]
        [InlineData("ROG Ally Z RC75XA_RC75XA", "RC75XA", "RC75XA")]  // a future model: board code
        [InlineData("ROG Ally Z RC75XA_RC75XA", "", "RC75XA")]        // product name only
        [InlineData("", "rc75x", "RC75X")]
        public void TreatsAnUnknownRc7CodeAsANewerAllyWithSafeLimits(string product, string board, string code)
        {
            var model = AllyModel.MatchUnrecognized(Asustek, Asustek, product, board);
            Assert.NotNull(model);
            Assert.Equal(code, model!.BoardPrefix);
            Assert.Equal(AllyModel.UnrecognizedMaxWatts, model.PowerLimits(35).Sustained);
            Assert.Null(AllyModel.Match(Asustek, Asustek, product, board));
        }

        [Theory]
        [InlineData(Asustek, "ROG Xbox Ally X RC73XA_RC73XA", "RC73XA")]          // known: not "unrecognized"
        [InlineData("Micro-Star International Co., Ltd.", "Claw RC75XA", "RC75XA")] // not ASUS
        [InlineData(Asustek, "ROG Zephyrus G14 GA403UV_GA403UV", "GA403UV")]      // ASUS, not an Ally
        [InlineData(Asustek, "ROG Flow Z13 GZ302EA", "GZ302EA")]
        public void OnlyUnknownAsusAllysCountAsUnrecognized(string maker, string product, string board) =>
            Assert.Null(AllyModel.MatchUnrecognized(maker, maker, product, board));

        [Theory]
        [InlineData("Micro-Star International Co., Ltd.", "Micro-Star International Co., Ltd.", "Claw RC74XA", "RC74XA")] // not ASUS
        [InlineData(Asustek, Asustek, "ROG Zephyrus G14 GA403UV_GA403UV", "GA403UV")]                                     // ASUS, not an Ally
        [InlineData("", "", "", "")]
        public void IgnoresOtherMachines(string maker, string boardMaker, string product, string board) =>
            Assert.Null(AllyModel.Match(maker, boardMaker, product, board));
    }
}
