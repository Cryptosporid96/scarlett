using Scarlett.Layout;
using Scarlett.Theming;
using System.Collections.Generic;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Each theme's own colour picks: looked up by theme id, added only when one is saved, and the accent and highlight
    /// saved before themes kept their own moved into Scarlett Default's, once.
    /// </summary>
    public sealed class ThemeColorPicksTests
    {
        [Fact]
        public void EachThemeHasItsOwnPicksAndOneWithoutHasNone()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.Null(ThemeColorPicks.For(all, "example.red"));
            ThemeColorPicks.Edit(all, "example.red").Background = "plum";
            ThemeColorPicks.Edit(all, ThemeLoader.DefaultId).Accent = "blue";
            Assert.Equal("plum", ThemeColorPicks.For(all, "example.red")!.Background);
            Assert.Null(ThemeColorPicks.For(all, "example.red")!.Accent);
            Assert.Equal("blue", ThemeColorPicks.For(all, ThemeLoader.DefaultId)!.Accent);
            // Editing again changes the same picks.
            ThemeColorPicks.Edit(all, "example.red").Accent = ThemeColorChoice.Id;
            Assert.Equal(("plum", ThemeColorChoice.Id), (ThemeColorPicks.For(all, "example.red")!.Background, ThemeColorPicks.For(all, "example.red")!.Accent));
            Assert.Equal(2, all.Count);
        }

        [Fact]
        public void TheOldAccentAndHighlightBecomeScarlettDefaultsPicks()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.True(ThemeColorPicks.Migrate(all, ThemeLoader.DefaultId, "teal", "accent"));
            var picks = ThemeColorPicks.For(all, ThemeLoader.DefaultId)!;
            Assert.Equal(("teal", "accent", (string?)null), (picks.Accent, picks.Highlight, picks.Background));
            Assert.Single(all);
        }

        [Fact]
        public void NothingMovesWithoutAnOldPickAndScarlettDefaultsOwnPicksStay()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.False(ThemeColorPicks.Migrate(all, ThemeLoader.DefaultId, null, null));
            Assert.Empty(all);

            all[ThemeLoader.DefaultId] = new ColorPicks { Accent = "purple" };
            Assert.True(ThemeColorPicks.Migrate(all, ThemeLoader.DefaultId, "teal", null));
            Assert.Equal("purple", all[ThemeLoader.DefaultId].Accent);
        }

        [Fact]
        public void PicksAreSavedWithoutTheOnesNotMadeAndReadWithFieldsMissing()
        {
            var json = JsonSerializer.Serialize(new Dictionary<string, ColorPicks> { ["example.red"] = new ColorPicks { Background = "slate" } });
            Assert.Equal("""{"example.red":{"Background":"slate"}}""", json);
            var read = JsonSerializer.Deserialize<Dictionary<string, ColorPicks>>("""{"example.red":{},"scarlett.default":{"Accent":"blue","Unknown":1}}""")!;
            Assert.Null(read["example.red"].Accent);
            Assert.Equal("blue", read[ThemeLoader.DefaultId].Accent);
        }
    }
}
