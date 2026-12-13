using Scarlett.Layout;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The Theme entry of Settings → Appearance → Accent colour, Highlight colour and Background (decision 3): offered while
    /// the theme in use gives the colour, the choice of a theme the player picked no colour for where it gives one, and
    /// the only way the theme's colour shows or reaches the widget.
    /// </summary>
    public sealed class ThemeColorChoiceTests
    {
        [Fact]
        public void TheThemeEntryIsOfferedFirstOnlyWhileTheThemeGivesTheColour()
        {
            var choices = new[] { "windows", "blue" };
            Assert.Equal(new[] { ThemeColorChoice.Id, "windows", "blue" }, ThemeColorChoice.Offer(choices, themeGives: true));
            Assert.Equal(choices, ThemeColorChoice.Offer(choices, themeGives: false));
        }

        [Fact]
        public void TheThemesColourShowsOnlyWhereThePlayerPickedTheme()
        {
            Assert.True(ThemeColorChoice.Shows(ThemeColorChoice.Id, themeGives: true));
            Assert.False(ThemeColorChoice.Shows(ThemeColorChoice.Id, themeGives: false));
            Assert.False(ThemeColorChoice.Shows("blue", themeGives: true));
            Assert.False(ThemeColorChoice.Shows(null, themeGives: true));
        }

        [Fact]
        public void AThemeWithoutAPickShowsItsOwnColourWhereItGivesOneAndScarlettsDefaultWhereItDoesnt()
        {
            Assert.Equal(ThemeColorChoice.Id, ThemeColorChoice.Pick(null, themeGives: true, fallback: "windows"));
            Assert.Equal("windows", ThemeColorChoice.Pick(null, themeGives: false, fallback: "windows"));
            Assert.Equal("blue", ThemeColorChoice.Pick("blue", themeGives: true, fallback: "windows"));
            Assert.Equal("blue", ThemeColorChoice.Pick("blue", themeGives: false, fallback: "windows"));
            // A Theme pick kept for a theme that no longer gives the colour is kept, and shows Scarlett's default.
            Assert.Equal(ThemeColorChoice.Id, ThemeColorChoice.Pick(ThemeColorChoice.Id, themeGives: false, fallback: "white"));
            Assert.False(ThemeColorChoice.Shows(ThemeColorChoice.Pick(ThemeColorChoice.Id, themeGives: false, fallback: "white"), themeGives: false));
        }

        [Fact]
        public void TheWidgetIsSentOnlyTheThemeColoursThatShow()
        {
            Assert.Equal(new[] { "accent", "accentMuted", "accentDim", "focusRing" }, ThemeColorChoice.HeldBack(false, false, true).ToArray());
            Assert.Equal(new[] { "focusRing" }, ThemeColorChoice.HeldBack(true, false, true).ToArray());
            Assert.Equal(new[] { "accent", "accentMuted", "accentDim" }, ThemeColorChoice.HeldBack(false, true, true).ToArray());
            Assert.Empty(ThemeColorChoice.HeldBack(true, true, true));
            Assert.Equal(BackgroundChoice.Tokens, ThemeColorChoice.HeldBack(true, true, false));

            var values = TokenValues.From(LayoutParser.ParseTheme("theme.json",
                """{ "apiVersion": 1, "colors": { "accent": "#E0313B", "focusRing": "#FFFFFF", "text": "#F4F4F4", "surface": "#202030" } }""",
                new List<LayoutProblem>())!.Tokens);
            var kept = values.Without(ThemeColorChoice.HeldBack(accentIsTheme: false, highlightIsTheme: true, backgroundIsTheme: true));
            Assert.Equal(new[] { "focusRing", "surface", "text" }, kept.ColorValues.Keys.OrderBy(k => k, StringComparer.Ordinal));
            kept = values.Without(ThemeColorChoice.HeldBack(accentIsTheme: true, highlightIsTheme: true, backgroundIsTheme: false));
            Assert.Equal(new[] { "accent", "focusRing", "text" }, kept.ColorValues.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Same(values, values.Without(Array.Empty<string>()));
        }
    }
}
