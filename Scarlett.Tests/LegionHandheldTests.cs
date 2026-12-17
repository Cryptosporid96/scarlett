using Scarlett.Services;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class LegionHandheldTests
    {
        [Theory]
        [InlineData("  lenovo ", "LENOVO", "83E1", "legion-go")]
        [InlineData("LENOVO", "LENOVO", "83N1", "legion-go-2")]
        [InlineData("LENOVO", "LENOVO", "83L3", "legion-go-s")]
        [InlineData("LENOVO", "LENOVO", "83Q3", "legion-go-s")]
        public void RecognizesSupportedHardware(string maker, string boardMaker, string product, string id)
        {
            Assert.Equal(id, LegionHandheld.Match(maker, boardMaker, product)?.Id);
        }

        [Fact]
        public void ListsEveryModelToPickFrom()
        {
            Assert.Equal(new[] { "legion-go", "legion-go-2", "legion-go-s" }, LegionHandheld.All.Select(model => model.Id));
        }

        [Fact]
        public void TheLegionGo2IsFullySupportedAndTheOthersStayExperimental()
        {
            Assert.Equal(new[] { ("legion-go", true), ("legion-go-2", false), ("legion-go-s", true) },
                LegionHandheld.All.Select(model => (model.Id, model.IsExperimental)));
            Assert.Equal(new[] { "legion-go", "legion-go-s" },
                Scarlett.Services.Power.LegionModel.Models.Where(model => model.IsExperimental).Select(model => model.Id));
            Assert.False(LegionHandheld.Match("LENOVO", "LENOVO", "83N0")!.IsExperimental);
            Assert.False(LegionHandheld.Match("LENOVO", "LENOVO", "83N1")!.IsExperimental);
            Assert.True(LegionHandheld.Match("LENOVO", "LENOVO", "83E1")!.IsExperimental);
            Assert.True(LegionHandheld.Match("LENOVO", "LENOVO", "83L3")!.IsExperimental);
        }

        [Theory]
        [InlineData("", "", "")]
        [InlineData("ASUSTeK COMPUTER INC.", "", "ROG Xbox Ally X RC73X")]
        [InlineData("Other manufacturer", "", "83E1")]
        [InlineData("LENOVO", "LENOVO", "83E10")]
        [InlineData("Micro-Star International Co., Ltd.", "Micro-Star International Co., Ltd.", "Claw 8 AI+ A2VM")]
        [InlineData("ONE-NETBOOK", "ONE-NETBOOK", "ONEXPLAYER X1 mini")]
        public void LeavesUnknownHardwareOnTheGenericPath(string maker, string boardMaker, string product)
        {
            Assert.Null(LegionHandheld.Match(maker, boardMaker, product));
        }
    }
}
