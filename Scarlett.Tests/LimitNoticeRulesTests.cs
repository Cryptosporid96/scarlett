using Scarlett.Services;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What the Power card and the notification say about a limit the firmware doesn't hold, refused or restricted.</summary>
    public sealed class LimitNoticeRulesTests
    {
        [Fact]
        public void ARestrictionSaysTheRangeOnTheCard()
        {
            var restricted = new LimitRefusal(11, 25, 25, 30, null, Held: 25, RangeMin: 20, RangeMax: 25);
            Assert.True(restricted.Restricted);
            var (key, values) = LimitNoticeRules.Card(restricted);
            Assert.Equal("LimitRestricted0123", key);
            Assert.Equal(new object?[] { 11, 25, 20, 25 }, values);
        }

        [Fact]
        public void ARestrictionToOneValueOrAnUnknownRangeSaysTheValueOnly()
        {
            foreach (var refusal in new[]
            {
                new LimitRefusal(11, 25, 25, 30, null, Held: 25, RangeMin: 25, RangeMax: 25),
                new LimitRefusal(11, 25, 25, 30, null, Held: 25),
                new LimitRefusal(11, 25, 25, 30, null, Held: 25, RangeMin: 20),
            })
            {
                var (key, values) = LimitNoticeRules.Card(refusal);
                Assert.Equal("LimitRestrictedFixed01", key);
                Assert.Equal(new object?[] { 11, 25 }, values);
            }
        }

        [Fact]
        public void ARefusalWithLenovosModeSaysTheModeAndTheReads()
        {
            var refused = new LimitRefusal(11, 35, 37, null, "Quiet");
            Assert.False(refused.Restricted);
            var (key, values) = LimitNoticeRules.Card(refused);
            Assert.Equal("LimitNotAppliedReads01234", key);
            Assert.Equal(new object?[] { 11, "Quiet", "35", "37", "?" }, values);
        }

        [Fact]
        public void ARefusalWithoutAModeSaysTheReads()
        {
            var (key, values) = LimitNoticeRules.Card(new LimitRefusal(11, null, 37, 45, null));
            Assert.Equal("LimitNotApplied0123", key);
            Assert.Equal(new object?[] { 11, "?", "37", "45" }, values);
        }

        [Fact]
        public void ARestrictionIsAnnouncedAsInformation()
        {
            var (key, values, kind) = LimitNoticeRules.Toast(new LimitRefusal(11, 25, 25, 30, null, Held: 25, RangeMin: 25, RangeMax: 25));
            Assert.Equal("LimitRestrictedToast01", key);
            Assert.Equal(new object?[] { 11, 25 }, values);
            Assert.Equal(NoticeKind.Info, kind);
        }

        [Fact]
        public void ARefusalIsAnnouncedAsAnErrorWithTheSustainedLimitRead()
        {
            var (key, values, kind) = LimitNoticeRules.Toast(new LimitRefusal(11, 35, 37, 45, "Balanced"));
            Assert.Equal("LimitNotAppliedReadsToast012", key);
            Assert.Equal(new object?[] { 11, "Balanced", "35" }, values);
            Assert.Equal(NoticeKind.Error, kind);

            var (noModeKey, noModeValues, noModeKind) = LimitNoticeRules.Toast(new LimitRefusal(11, null, null, null, null));
            Assert.Equal("LimitNotAppliedReadsToast01", noModeKey);
            Assert.Equal(new object?[] { 11, "?" }, noModeValues);
            Assert.Equal(NoticeKind.Error, noModeKind);
        }
    }
}
