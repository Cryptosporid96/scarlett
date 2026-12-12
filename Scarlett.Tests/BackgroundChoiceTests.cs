using Scarlett.Layout;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The Background choice of Settings → System: Scarlett's own greys are Scarlett Default's values, every tint keeps
    /// their brightness steps, the Theme entry gives the theme's own family, and the widget is sent the background that
    /// shows.
    /// </summary>
    public sealed class BackgroundChoiceTests
    {
        private static TokenValues Values(string themeJson)
        {
            var problems = new List<LayoutProblem>();
            var theme = LayoutParser.ParseTheme("theme.json", themeJson, problems);
            Assert.DoesNotContain(problems, p => p.IsError);
            return TokenValues.From(theme!.Tokens);
        }

        private static int Brightness(uint argb) => (int)Math.Round((((argb >> 16) & 0xFF) + ((argb >> 8) & 0xFF) + (argb & 0xFF)) / 3.0);

        [Fact]
        public void ScarlettsOwnBackgroundIsScarlettDefaultsValues()
        {
            var json = File.ReadAllText(Path.Combine(LayoutCatalogTests.DefaultPackageFolder(), "theme.json"));
            var scarlettDefault = Values(json);
            var family = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            Assert.Equal(BackgroundChoice.Tokens, family.Keys);
            foreach (var name in BackgroundChoice.Tokens)
                Assert.Equal(scarlettDefault.Color(name), family[name]);
        }

        [Fact]
        public void EveryTintKeepsScarlettsBrightnessStepsAndIsTinted()
        {
            var scarlett = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            foreach (var id in BackgroundChoice.Ids.Where(BackgroundChoice.IsTint))
            {
                var tint = BackgroundChoice.Family(id);
                Assert.Equal(BackgroundChoice.Tokens, tint.Keys);
                foreach (var name in BackgroundChoice.Tokens)
                {
                    Assert.Equal(0xFFu, tint[name] >> 24);
                    Assert.InRange(Brightness(tint[name]), Brightness(scarlett[name]) - 1, Brightness(scarlett[name]) + 1);
                }
                // Quiet, but not grey: the lightest step shows the tint.
                uint border = tint["border"];
                int spread = new[] { (int)(border >> 16) & 0xFF, (int)(border >> 8) & 0xFF, (int)border & 0xFF }.Max()
                    - new[] { (int)(border >> 16) & 0xFF, (int)(border >> 8) & 0xFF, (int)border & 0xFF }.Min();
                Assert.InRange(spread, 8, 48);
                // Darker steps stay darker: the surfaces keep their order.
                Assert.True(Brightness(tint["background"]) < Brightness(tint["surfaceSunken"]));
                Assert.True(Brightness(tint["surfaceSunken"]) < Brightness(tint["surface"]));
                Assert.True(Brightness(tint["surface"]) < Brightness(tint["surfaceRaised"]));
                Assert.True(Brightness(tint["surfaceRaised"]) < Brightness(tint["surfaceFocused"]));
            }
        }

        [Fact]
        public void ScarlettsOwnComesFirstAndTheIdsAreTheSavedOnes()
        {
            Assert.Equal(new[] { "scarlett", "slate", "midnight", "plum", "forest", "cocoa" }, BackgroundChoice.Ids);
            Assert.False(BackgroundChoice.IsTint(BackgroundChoice.Scarlett));
            Assert.False(BackgroundChoice.IsTint(ThemeColorChoice.Id));
            Assert.False(BackgroundChoice.IsTint(null));
            Assert.True(BackgroundChoice.IsTint("plum"));
        }

        [Fact]
        public void AnUnknownChoiceOrTheThemeEntryGivesScarlettsOwn()
        {
            var scarlett = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            Assert.Equal(scarlett, BackgroundChoice.Family("teal"));
            Assert.Equal(scarlett, BackgroundChoice.Family(ThemeColorChoice.Id));
            Assert.Equal(scarlett, BackgroundChoice.Family(null));
        }

        [Fact]
        public void AThemeGivesABackgroundWhenItSetsAnyOfTheFamily()
        {
            Assert.True(BackgroundChoice.Gives(new[] { "text", "surfaceRaised" }));
            Assert.False(BackgroundChoice.Gives(new[] { "text", "accent", "gameBarChrome" }));
            Assert.False(BackgroundChoice.Gives(Array.Empty<string>()));

            var family = BackgroundChoice.ThemeFamily(new Dictionary<string, uint> { ["surface"] = 0xFF202030, ["text"] = 0xFFF4F4F4 });
            Assert.Equal(0xFF202030u, family["surface"]);
            Assert.Equal(BackgroundChoice.Family(BackgroundChoice.Scarlett)["background"], family["background"]);
            Assert.False(family.ContainsKey("text"));
        }

        [Fact]
        public void TheWidgetIsSentATintOverTheThemesValuesAndNotTheThemesBackground()
        {
            var theme = Values("""{ "colors": { "surface": "#202030", "text": "#F0F0F0" } }""");
            var tint = BackgroundChoice.Family("forest");
            var sent = theme.Without(ThemeColorChoice.HeldBack(true, true, backgroundIsTheme: false)).With(tint);
            Assert.Equal(tint["surface"], sent.Color("surface"));
            Assert.Equal(0xFFF0F0F0u, sent.Color("text"));
            var block = TokenValues.ForWidget("example.theme", sent, null, TokenValues.None)!;
            Assert.Equal(tint["background"], block.ColorValues["background"]);
            Assert.Equal(tint["divider"], block.ColorValues["divider"]);

            // Scarlett's own background over a theme's: the theme's is held back and the widget keeps its own values.
            var own = theme.Without(ThemeColorChoice.HeldBack(true, true, backgroundIsTheme: false)).With(BackgroundChoice.None);
            Assert.Null(own.Color("surface"));
            Assert.Same(theme, theme.With(BackgroundChoice.None));
        }
    }
}
