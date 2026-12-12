using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Each theme's own highlight and background picks: looked up by theme id, added only when one is saved, and the
    /// highlight saved before themes kept their own moved into Scarlett Default's, once. The accent is one pick for every
    /// theme: accents a build saved for each theme become that one pick again, and applying, resetting or going back to a
    /// theme leaves it as it is.
    /// </summary>
    public sealed class ThemeColorPicksTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-theme-colors-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Fact]
        public void EachThemeHasItsOwnPicksAndOneWithoutHasNone()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.Null(ThemeColorPicks.For(all, "example.red"));
            ThemeColorPicks.Edit(all, "example.red").Background = "plum";
            ThemeColorPicks.Edit(all, ThemeLoader.DefaultId).Highlight = "blue";
            Assert.Equal("plum", ThemeColorPicks.For(all, "example.red")!.Background);
            Assert.Null(ThemeColorPicks.For(all, "example.red")!.Highlight);
            Assert.Equal("blue", ThemeColorPicks.For(all, ThemeLoader.DefaultId)!.Highlight);
            // Editing again changes the same picks.
            ThemeColorPicks.Edit(all, "example.red").Highlight = ThemeColorChoice.Id;
            Assert.Equal(("plum", ThemeColorChoice.Id), (ThemeColorPicks.For(all, "example.red")!.Background, ThemeColorPicks.For(all, "example.red")!.Highlight));
            Assert.Equal(2, all.Count);
        }

        // ── From before each theme kept its own ─────────────────────────────

        [Fact]
        public void TheOldHighlightBecomesScarlettDefaultsPick()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.True(ThemeColorPicks.MigrateHighlight(all, ThemeLoader.DefaultId, "accent"));
            var picks = ThemeColorPicks.For(all, ThemeLoader.DefaultId)!;
            Assert.Equal(("accent", (string?)null, (string?)null), (picks.Highlight, picks.Background, picks.LegacyAccent));
            Assert.Single(all);
        }

        [Fact]
        public void NothingMovesWithoutAnOldHighlightAndScarlettDefaultsOwnPickStays()
        {
            var all = new Dictionary<string, ColorPicks>();
            Assert.False(ThemeColorPicks.MigrateHighlight(all, ThemeLoader.DefaultId, null));
            Assert.Empty(all);

            all[ThemeLoader.DefaultId] = new ColorPicks { Highlight = "purple" };
            Assert.True(ThemeColorPicks.MigrateHighlight(all, ThemeLoader.DefaultId, "white"));
            Assert.Equal("purple", all[ThemeLoader.DefaultId].Highlight);
        }

        [Fact]
        public void AnAccentFromBeforeThemesKeptTheirOwnStaysAsItIs()
        {
            // Settings from then have AccentColor and no accent in any theme's picks.
            var all = new Dictionary<string, ColorPicks> { [ThemeLoader.DefaultId] = new ColorPicks { Highlight = "white" } };
            string? accent = "teal";
            Assert.False(ThemeColorPicks.MigrateAccent(all, () => throw new InvalidOperationException("not asked"), ThemeLoader.DefaultId, ref accent));
            Assert.Equal("teal", accent);
            Assert.Equal("white", all[ThemeLoader.DefaultId].Highlight);
        }

        // ── From the builds that kept an accent for each theme ──────────────

        [Fact]
        public void TheSelectedThemesAccentBecomesTheOnePick()
        {
            var all = new Dictionary<string, ColorPicks>
            {
                [ThemeLoader.DefaultId] = new ColorPicks { LegacyAccent = "blue", Highlight = "white" },
                ["example.red"] = new ColorPicks { LegacyAccent = "pink", Background = "plum" },
            };
            string? accent = "windows";
            Assert.True(ThemeColorPicks.MigrateAccent(all, () => "example.red", ThemeLoader.DefaultId, ref accent));
            Assert.Equal("pink", accent);
            Assert.Null(all[ThemeLoader.DefaultId].LegacyAccent);
            Assert.Null(all["example.red"].LegacyAccent);
            Assert.Equal(("white", "plum"), (all[ThemeLoader.DefaultId].Highlight, all["example.red"].Background));
        }

        [Fact]
        public void WithoutAnAccentForTheSelectedThemeScarlettDefaultsIsTheOnePick()
        {
            // As on a device: the selected theme had no picks, Scarlett Default an accent of Theme and a highlight.
            var json = """{"scarlett.default":{"Accent":"theme","Highlight":"purple"}}""";
            var all = JsonSerializer.Deserialize<Dictionary<string, ColorPicks>>(json)!;
            string? accent = "windows";
            Assert.True(ThemeColorPicks.MigrateAccent(all, () => "test.list-home", ThemeLoader.DefaultId, ref accent));
            Assert.Equal(ThemeColorChoice.Id, accent);
            Assert.Equal("""{"scarlett.default":{"Highlight":"purple"}}""", JsonSerializer.Serialize(all));
        }

        [Fact]
        public void WithNeitherTheAccentStaysAndPicksLeftEmptyGo()
        {
            var all = new Dictionary<string, ColorPicks>
            {
                ["example.red"] = new ColorPicks { LegacyAccent = "pink" },
                ["example.blue"] = new ColorPicks { Highlight = "blue" },
            };
            string? accent = "teal";
            Assert.True(ThemeColorPicks.MigrateAccent(all, () => "example.blue", ThemeLoader.DefaultId, ref accent));
            Assert.Equal("teal", accent);
            Assert.Equal(new[] { "example.blue" }, all.Keys);
            // Once moved, nothing more to do.
            Assert.False(ThemeColorPicks.MigrateAccent(all, () => "example.blue", ThemeLoader.DefaultId, ref accent));
        }

        [Fact]
        public void PicksAreSavedWithoutTheOnesNotMadeAndNeverWithAnAccent()
        {
            var json = JsonSerializer.Serialize(new Dictionary<string, ColorPicks> { ["example.red"] = new ColorPicks { Background = "slate" } });
            Assert.Equal("""{"example.red":{"Background":"slate"}}""", json);
            var read = JsonSerializer.Deserialize<Dictionary<string, ColorPicks>>("""{"example.red":{},"scarlett.default":{"Accent":"blue","Unknown":1}}""")!;
            Assert.Null(read["example.red"].Highlight);
            Assert.Equal("blue", read[ThemeLoader.DefaultId].LegacyAccent);
        }

        // ── Applying a theme ─────────────────────────────────────────────────

        private static byte[] Theme(string id, string colors) => new TestZip()
            .Add("manifest.json", $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "{{id}}", "version": "1.0.0", "theme": "theme.json" }""")
            .Add("theme.json", $$"""{ "apiVersion": 1, "colors": {{colors}}, "templates": { "midnight-card": "templates/card.json" } }""")
            .Add("templates/card.json", PackageArchiveTests.Card)
            .Build();

        [Fact]
        public void AThemeAccentPickShowsEachAppliedThemesOwnAccentAndEachThemeBringsBackItsOwnPicks()
        {
            var store = new ThemeStore(_root, PackageArchiveTests.Official);
            Assert.Equal(StoreResult.Done, store.Install(store.Check(new MemoryStream(Theme("example.red", """{ "accent": "#E0313B" }""")))));
            Assert.Equal(StoreResult.Done, store.Install(store.Check(new MemoryStream(Theme("example.plain", """{ "text": "#F4F4F4" }""")))));
            bool GivesAccent() => store.Load(store.SelectedId).Theme?.Values.Color("accent") != null;

            // The one accent pick is Theme (it isn't in any theme's picks, so applying one can't change it); each theme
            // has a highlight of its own.
            const string accent = ThemeColorChoice.Id;
            var all = new Dictionary<string, ColorPicks>();
            ThemeColorPicks.Edit(all, ThemeLoader.DefaultId).Highlight = "white";
            ThemeColorPicks.Edit(all, "example.red").Highlight = "pink";

            // Apply a theme with an accent: its own shows.
            Assert.Equal(StoreResult.Done, store.Select("example.red"));
            Assert.True(ThemeColorChoice.Shows(accent, GivesAccent()));
            Assert.Equal("pink", ThemeColorPicks.For(all, store.SelectedId)!.Highlight);

            // One without: Scarlett's accent shows, and the pick is still Theme.
            Assert.Equal(StoreResult.Done, store.Select("example.plain"));
            Assert.False(ThemeColorChoice.Shows(accent, GivesAccent()));
            Assert.Null(ThemeColorPicks.For(all, store.SelectedId));

            // Back to the one before, then Reset theme: each brings its own highlight back, under the same accent pick.
            Assert.Equal(StoreResult.Done, store.Select(store.Index.Previous!));
            Assert.Equal("example.red", store.SelectedId);
            Assert.True(ThemeColorChoice.Shows(accent, GivesAccent()));
            Assert.Equal(StoreResult.Done, store.Select(ThemeLoader.DefaultId));
            Assert.False(ThemeColorChoice.Shows(accent, GivesAccent()));
            Assert.Equal("white", ThemeColorPicks.For(all, store.SelectedId)!.Highlight);
            // No theme was given an accent of its own on the way.
            Assert.DoesNotContain("Accent", JsonSerializer.Serialize(all));
        }
    }
}
