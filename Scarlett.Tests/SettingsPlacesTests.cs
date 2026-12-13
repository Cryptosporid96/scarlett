using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The Settings layout choice, and how the onboarding hints write a place in Settings.</summary>
    public sealed class SettingsPlacesTests
    {
        [Theory]
        [InlineData("hub", true)]
        [InlineData("rail", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("tiles", false)]
        public void OnlyTheSavedTileLayoutIsTheHub(string? layout, bool hub) => Assert.Equal(hub, SettingsPlaces.IsHub(layout));

        [Fact]
        public void ALayoutChoiceIsSavedAsTheValueItIsReadBackAs()
        {
            Assert.Equal("hub", SettingsPlaces.Layout(hub: true));
            Assert.Equal("rail", SettingsPlaces.Layout(hub: false));
            Assert.True(SettingsPlaces.IsHub(SettingsPlaces.Layout(hub: true)));
            Assert.False(SettingsPlaces.IsHub(SettingsPlaces.Layout(hub: false)));
        }

        [Fact]
        public void PlacesAreJoinedWithArrows()
        {
            Assert.Equal("Settings → Sleep", SettingsPlaces.Path("Settings", "Sleep"));
            Assert.Equal("设置 → 睡眠", SettingsPlaces.Path("设置", "睡眠"));
            Assert.Equal("Settings", SettingsPlaces.Path("Settings"));
        }
    }
}
