using Scarlett.Extensions;
using Scarlett.Layout;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Settings → Appearance → Themes as the page decides it (ThemePage): the list's order and marks, what a theme's page
    /// offers and how a checked archive is described.
    /// </summary>
    public sealed class ThemePageTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-themes-page-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private ThemeStore Store() => new(_root, PackageArchiveTests.Official);

        private static byte[] Theme(string id, string name, string version = "1.0.0", string colors = """{ "accent": "#E0313B" }""",
            string extra = "") => new TestZip()
            .Add("manifest.json", $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "{{name}}", "version": "{{version}}", "theme": "theme.json"{{extra}} }""")
            .Add("theme.json", $$"""{ "apiVersion": 1, "colors": {{colors}}, "templates": { "midnight-card": "templates/card.json" } }""")
            .Add("templates/card.json", PackageArchiveTests.Card)
            .Build();

        private static ImportPlan Check(ThemeStore store, byte[] archive) => store.Check(new MemoryStream(archive));

        private static void Install(ThemeStore store, byte[] archive) => Assert.Equal(StoreResult.Done, store.Install(Check(store, archive)));

        private static System.Collections.Generic.List<ThemeEntry> Entries(ThemeStore store) =>
            ThemePage.Entries(store.List(), store.SelectedId, listing => store.Load(listing.Id));

        // ── The list ─────────────────────────────────────────────────────────

        [Fact]
        public void ScarlettDefaultComesFirstAndIsInUseUntilAnotherIsSelected()
        {
            var store = Store();
            var entries = Entries(store);
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId }, entries.Select(e => e.Id));
            var only = entries[0];
            Assert.Equal(ThemeLoader.DefaultId, only.Id);
            Assert.True(only.InUse);
            Assert.True(only.Listing.IsOfficial);
            Assert.Equal(ThemeHealth.Fine, only.Health);
            Assert.False(only.CanApply);
            Assert.False(only.CanRemove);
            Assert.False(only.CanGoBack);
            Assert.False(ThemePage.ShowsReset(store.SelectedId));
            // Blades is listed after it, can be applied and can't be removed or taken back to another version.
            var blades = entries[1];
            Assert.Equal(("Blades", "Scarlett"), (blades.Name, blades.Author));
            Assert.True(blades.Listing.IsOfficial);
            Assert.Equal(ThemeHealth.Fine, blades.Health);
            Assert.False(blades.InUse);
            Assert.True(blades.CanApply);
            Assert.False(blades.CanRemove);
            Assert.False(blades.CanGoBack);
        }

        [Fact]
        public void ImportedThemesFollowTheOfficialOnesByNameAndTheSelectedOneIsMarked()
        {
            var store = Store();
            Install(store, Theme("example.zebra", "Zebra"));
            Install(store, Theme("example.aurora", "aurora", extra: """, "author": "Ada", "description": "Soft\nlights." """));
            Assert.Equal(StoreResult.Done, store.Select("example.zebra"));

            var entries = Entries(store);
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId, "example.aurora", "example.zebra" }, entries.Select(e => e.Id));
            Assert.Equal(new[] { false, false, false, true }, entries.Select(e => e.InUse));
            var aurora = entries[2];
            Assert.Equal(("aurora", "Ada", "Soft lights."), (aurora.Name, aurora.Author, aurora.Description));
            Assert.True(aurora.CanApply);
            Assert.True(aurora.CanRemove);
            Assert.False(entries[3].CanApply);
            Assert.True(entries[0].CanApply);
            Assert.True(entries[1].CanApply);
            Assert.True(ThemePage.ShowsReset(store.SelectedId));
        }

        [Fact]
        public void NoThemeThatComesWithScarlettCanBeRemoved()
        {
            // Its page says why in place of Remove; the store refuses it whatever the page offers, in use or not.
            var store = Store();
            Install(store, Theme("example.midnight", "Midnight"));
            foreach (string id in OfficialThemes.Ids)
            {
                Assert.Equal(StoreResult.Done, store.Select(id));
                var entry = Assert.Single(Entries(store), e => e.Id == id);
                Assert.True(entry.Listing.IsOfficial);
                Assert.False(entry.CanRemove);
                Assert.Equal(StoreResult.Official, store.Remove(id));
            }
            foreach (string id in OfficialThemes.Ids)
                Assert.Equal(StoreResult.Official, store.Remove(id));
            Assert.Equal(OfficialThemes.Ids.Concat(new[] { "example.midnight" }), store.List().Select(t => t.Id));
            // An imported theme can be.
            Assert.True(Assert.Single(Entries(store), e => e.Id == "example.midnight").CanRemove);
        }

        [Fact]
        public void GoBackIsOfferedOnceAPreviousVersionIsKept()
        {
            var store = Store();
            Install(store, Theme("example.midnight", "Midnight", "1.0.0"));
            Assert.False(Entries(store)[2].CanGoBack);
            Install(store, Theme("example.midnight", "Midnight", "1.1.0"));
            var midnight = Entries(store)[2];
            Assert.True(midnight.CanGoBack);
            Assert.Equal(("1.1.0", "1.0.0"), (midnight.Listing.Version, midnight.Listing.PreviousVersion));
        }

        [Fact]
        public void AThemeThatCantLoadCantBeApplied()
        {
            var listing = new ThemeListing("example.broken", "Broken", "1.0.0", false, null);
            var rejected = new ThemeLoadResult(null, new[]
            {
                LayoutProblem.Warning("theme.json", "$.colors", "A warning."),
                LayoutProblem.Error("manifest.json", "$", "Gone."),
            });
            var entry = ThemePage.Entry(listing, ThemeLoader.DefaultId, rejected);
            Assert.Equal(ThemeHealth.CantBeUsed, entry.Health);
            Assert.False(entry.CanApply);
            Assert.Equal(1, entry.Errors);
            // Errors first.
            Assert.True(entry.Problems[0].IsError);

            var newer = ThemePage.Entry(listing, ThemeLoader.DefaultId, new ThemeLoadResult(null, new[]
            {
                LayoutProblem.NeedsNewer("manifest.json", "$.apiVersion", "Newer."),
            }));
            Assert.Equal(ThemeHealth.NeedsNewerScarlett, newer.Health);
            Assert.False(newer.CanApply);
        }

        // ── Problems ─────────────────────────────────────────────────────────

        [Fact]
        public void ProblemsShowErrorsFirstAndAtMostTwenty()
        {
            var problems = Enumerable.Range(0, 30)
                .Select(i => i % 2 == 0 ? LayoutProblem.Warning("w.json", "$", "w" + i) : LayoutProblem.Error("e.json", "$", "e" + i))
                .ToList();
            var (shown, more) = ThemePage.Shown(problems);
            Assert.Equal(ThemePage.MaxProblemsShown, shown.Count);
            Assert.Equal(10, more);
            Assert.All(shown.Take(15), p => Assert.True(p.IsError));
            Assert.Equal("e1", shown[0].Message);
            Assert.Equal("w0", shown[15].Message);

            var few = ThemePage.Shown(problems.Take(3));
            Assert.Equal(3, few.Shown.Count);
            Assert.Equal(0, few.More);
        }

        [Theory]
        [InlineData("$", "theme.json")]
        [InlineData("", "theme.json")]
        [InlineData("$.colors.text", "theme.json, colors.text")]
        [InlineData("$[2]", "theme.json, [2]")]
        public void AProblemSaysWhereItIs(string path, string where) =>
            Assert.Equal(where, ThemePage.Where(LayoutProblem.Error("theme.json", path, "x")));

        // ── Import ───────────────────────────────────────────────────────────

        [Fact]
        public void AnArchiveIsDescribedByHowItStandsAgainstWhatIsInstalled()
        {
            var store = Store();
            var first = Theme("example.midnight", "Midnight", "1.2.0");
            Assert.Equal(ImportOutcome.New, ThemePage.OutcomeOf(Check(store, first)));
            Install(store, first);
            Assert.Equal(ImportOutcome.AlreadyInstalled, ThemePage.OutcomeOf(Check(store, first)));
            Assert.Equal(ImportOutcome.OtherVersion, ThemePage.OutcomeOf(Check(store, Theme("example.midnight", "Midnight", "1.10.0"))));
            Assert.Equal(ImportOutcome.OlderVersion, ThemePage.OutcomeOf(Check(store, Theme("example.midnight", "Midnight", "1.1.9"))));
            Assert.Equal(ImportOutcome.CantImport, ThemePage.OutcomeOf(Check(store, new byte[] { 1, 2, 3 })));
            Assert.Equal(ImportOutcome.CantImport, ThemePage.OutcomeOf(Check(store, Theme("scarlett.mine", "Mine"))));
            Assert.Equal(ImportOutcome.NeedsNewerScarlett, ThemePage.OutcomeOf(Check(store, new TestZip()
                .Add("manifest.json", PackageArchiveTests.Manifest("example.midnight", LayoutLimits.ApiVersion + 1))
                .Add("theme.json", """{ "apiVersion": 1 }""")
                .Build())));
        }

        [Fact]
        public void WhatAThemeChangesIsCountedFromItsOwnPackage()
        {
            var store = Store();
            var plan = Check(store, Theme("example.midnight", "Midnight", colors: """{ "accent": "#E0313B", "text": "#F4F4F4" }"""));
            Assert.Equal((0, 1, 2), ThemePage.Changes(plan.Check.Theme!));
        }
    }
}
