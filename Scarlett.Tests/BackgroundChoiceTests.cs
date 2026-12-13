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
    /// their brightness steps but for brighter outlines, the Theme entry gives the theme's own family, and the widget is
    /// sent the background that shows.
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
        public void ScarlettDefaultsOwnValuesGiveNoBackgroundOfTheirOwn()
        {
            // Every theme based on Scarlett Default carries these, so none of them adds a Theme entry on their account.
            var json = File.ReadAllText(Path.Combine(LayoutCatalogTests.DefaultPackageFolder(), "theme.json"));
            Assert.False(BackgroundChoice.Gives(Values(json).ColorValues));
        }

        // The steps a tint's outlines sit on: brighter than Scarlett's divider (0x2E) and border (0x4A).
        private static readonly Dictionary<string, int> TintOutlines = new() { ["divider"] = 0x3C, ["border"] = 0x5E };

        private static int Spread(uint argb)
        {
            int[] channels = { (int)(argb >> 16) & 0xFF, (int)(argb >> 8) & 0xFF, (int)argb & 0xFF };
            return channels.Max() - channels.Min();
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
                    int step = TintOutlines.TryGetValue(name, out int outline) ? outline : Brightness(scarlett[name]);
                    Assert.InRange(Brightness(tint[name]), step - 1, step + 1);
                }
                // Quiet, but not grey: the lightest step shows the tint.
                Assert.InRange(Spread(tint["border"]), 8, 64);
                // Darker steps stay darker: the surfaces keep their order.
                Assert.True(Brightness(tint["background"]) < Brightness(tint["surfaceSunken"]));
                Assert.True(Brightness(tint["surfaceSunken"]) < Brightness(tint["surface"]));
                Assert.True(Brightness(tint["surface"]) < Brightness(tint["surfaceRaised"]));
                Assert.True(Brightness(tint["surfaceRaised"]) < Brightness(tint["surfaceFocused"]));
            }
        }

        [Fact]
        public void ATintsOutlinesAreBrighterThanScarlettsAndKeepTheTint()
        {
            var scarlett = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            foreach (var id in BackgroundChoice.Ids.Where(BackgroundChoice.IsTint))
            {
                var tint = BackgroundChoice.Family(id);
                foreach (var name in TintOutlines.Keys)
                {
                    Assert.True(Brightness(tint[name]) > Brightness(scarlett[name]) + 8, $"{id} {name}");
                    // Easier to see on the surfaces around them, the border above the most raised one.
                    Assert.True(Brightness(tint[name]) > Brightness(tint["surfaceRaised"]), $"{id} {name}");
                    Assert.True(Spread(tint[name]) >= 8, $"{id} {name}");
                }
                Assert.True(Brightness(tint["border"]) > Brightness(tint["surfaceFocused"]));
                Assert.True(Brightness(tint["divider"]) < Brightness(tint["border"]));
                // The same colour as the rest of the family: the channel that leads on the surface leads on the outlines.
                Assert.Equal(Leading(tint["surface"]), Leading(tint["divider"]));
                Assert.Equal(Leading(tint["surface"]), Leading(tint["border"]));
            }

            static int Leading(uint argb)
            {
                int[] channels = { (int)(argb >> 16) & 0xFF, (int)(argb >> 8) & 0xFF, (int)argb & 0xFF };
                return Array.IndexOf(channels, channels.Max());
            }
        }

        [Fact]
        public void ScarlettsOwnOutlinesStayAsTheyWere()
        {
            var scarlett = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            Assert.Equal(0xFF2E2E2Eu, scarlett["divider"]);
            Assert.Equal(0xFF4A4A4Au, scarlett["border"]);
            // A theme's own background keeps its outlines; the ones it leaves out are Scarlett's own.
            var theme = BackgroundChoice.ThemeFamily(new Dictionary<string, uint> { ["border"] = 0xFF303040 });
            Assert.Equal(0xFF303040u, theme["border"]);
            Assert.Equal(0xFF2E2E2Eu, theme["divider"]);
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
        public void AThemeGivesABackgroundWhenItSetsAnyOfTheFamilyToAColourOfItsOwn()
        {
            var own = BackgroundChoice.Family(BackgroundChoice.Scarlett);
            Assert.True(BackgroundChoice.Gives(new Dictionary<string, uint> { ["text"] = 0xFFF4F4F4, ["surfaceRaised"] = 0xFF303040 }));
            Assert.False(BackgroundChoice.Gives(new Dictionary<string, uint> { ["text"] = 0xFFF4F4F4, ["accent"] = 0xFF107C10, ["gameBarChrome"] = 0xFF202020 }));
            Assert.False(BackgroundChoice.Gives(new Dictionary<string, uint>()));

            // A theme based on Scarlett Default carries all of Default's values (Blades does): that is no background of its own.
            var basedOnDefault = new Dictionary<string, uint>(own) { ["text"] = 0xFFF4F4F4 };
            Assert.False(BackgroundChoice.Gives(basedOnDefault));
            // Nor is setting one token to the value Default already gives it.
            Assert.False(BackgroundChoice.Gives(new Dictionary<string, uint> { ["surface"] = own["surface"] }));
            // One value of its own among Default's is.
            basedOnDefault["border"] = 0xFF5A4A6A;
            Assert.True(BackgroundChoice.Gives(basedOnDefault));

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
