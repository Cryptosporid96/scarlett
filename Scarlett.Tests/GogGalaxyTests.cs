using Scarlett.Models;
using Scarlett.Services.Library;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GogGalaxyTests
    {
        private static Game Gog(string sourceId = "1495134320", string? launchArgs = null) => new()
        {
            Key = "gog:" + sourceId,
            Source = GameSource.Gog,
            SourceId = sourceId,
            Name = "The Witcher 3: Wild Hunt - Game of the Year Edition",
            InstallDir = @"C:\Program Files (x86)\GOG Galaxy\Games\The Witcher 3 Wild Hunt GOTY\",
            LaunchKind = LaunchKind.Exe,
            LaunchTarget = @"C:\Program Files (x86)\GOG Galaxy\Games\The Witcher 3 Wild Hunt GOTY\REDprelauncher.exe",
            LaunchArgs = launchArgs,
        };

        [Fact]
        public void GalaxyIsAskedForTheGamesIdAndInstallFolder()
        {
            // The folder's trailing backslash is trimmed, so the quote after it doesn't escape.
            Assert.Equal(@"/command=runGame /gameId=1495134320 /path=""C:\Games\Witcher""",
                GogGalaxy.RunGameArguments("1495134320", @"C:\Games\Witcher\"));
            Assert.Equal("/command=runGame /gameId=1495134320", GogGalaxy.RunGameArguments("1495134320", null));
            Assert.Equal("/command=runGame /gameId=1495134320", GogGalaxy.RunGameArguments("1495134320", ""));
        }

        [Fact]
        public void OnlyAGogGameStartsThroughGalaxyWhenItIsInstalled()
        {
            const string client = @"C:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe";
            Assert.True(GogGalaxy.Launches(Gog(), client));
            // Galaxy isn't installed: the game starts through its own program.
            Assert.False(GogGalaxy.Launches(Gog(), null));
            // No id to launch by, or arguments Galaxy can't pass on.
            Assert.False(GogGalaxy.Launches(Gog(sourceId: ""), client));
            Assert.False(GogGalaxy.Launches(Gog(launchArgs: "-nointro"), client));
            // Not a GOG game at all.
            Assert.False(GogGalaxy.Launches(new Game { Source = GameSource.Steam, SourceId = "10", LaunchKind = LaunchKind.Exe }, client));
            Assert.False(GogGalaxy.Launches(new Game { Source = GameSource.Gog, SourceId = "1", LaunchKind = LaunchKind.Uri, LaunchTarget = "gog://1" }, client));
        }

        [Theory]
        [InlineData("GOG GALAXY", true)]
        [InlineData(" gog galaxy ", true)]
        [InlineData("GOG GALAXY 2.0", false)]
        [InlineData("Steam", false)]
        [InlineData(null, false)]
        public void TheUninstallEntryIsGalaxysOwn(string? displayName, bool galaxy) =>
            Assert.Equal(galaxy, GogGalaxy.IsGalaxy(displayName));
    }
}
