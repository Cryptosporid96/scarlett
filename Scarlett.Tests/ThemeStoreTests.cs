using Scarlett.Extensions;
using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Stands for Scarlett ending in the middle of an operation: the store doesn't catch it.</summary>
    internal sealed class Crash : Exception
    {
    }

    public sealed class ThemeStoreTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-store-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private ThemeStore Store() => new(_root, PackageArchiveTests.Official);

        private static byte[] Theme(string id = "example.midnight", string version = "1.0.0", string accent = "#E0313B") => new TestZip()
            .Add("manifest.json", $$"""{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "{{id}}", "name": "Midnight", "version": "{{version}}", "theme": "theme.json" }""")
            .Add("theme.json", $$"""{ "apiVersion": 1, "colors": { "accent": "{{accent}}" }, "templates": { "midnight-card": "templates/card.json" } }""")
            .Add("templates/card.json", PackageArchiveTests.Card)
            .Build();

        private static ImportPlan Check(ThemeStore store, byte[] archive) => store.Check(new MemoryStream(archive));

        private static StoreResult Install(ThemeStore store, byte[] archive) => store.Install(Check(store, archive));

        private string[] VersionFolders(string id) =>
            Directory.Exists(Path.Combine(_root, ThemeStore.ThemesFolder, id))
                ? Directory.GetDirectories(Path.Combine(_root, ThemeStore.ThemesFolder, id)).Select(n => Path.GetFileName(n)).OrderBy(n => n).ToArray()
                : Array.Empty<string>();

        private string[] StagingFolders() =>
            Directory.Exists(Path.Combine(_root, ThemeStore.StagingFolder)) ? Directory.GetDirectories(Path.Combine(_root, ThemeStore.StagingFolder)) : Array.Empty<string>();

        // ── Install ──────────────────────────────────────────────────────────

        [Fact]
        public void ANewThemeIsInstalledListedAndLoads()
        {
            var store = Store();
            Assert.Equal(IndexState.Missing, store.IndexState);
            var plan = Check(store, Theme());
            Assert.Equal(ImportKind.New, plan.Kind);
            Assert.True(plan.CanInstall);
            Assert.Equal(("example.midnight", "Midnight", "1.0.0"), (plan.Id, plan.Name, plan.Version));

            Assert.Equal(StoreResult.Done, store.Install(plan));

            var folder = Assert.Single(VersionFolders("example.midnight"));
            Assert.Equal("1.0.0-" + plan.Check.Files!.Hash[..8], folder);
            Assert.Empty(StagingFolders());
            Assert.True(File.Exists(Path.Combine(_root, ThemeStore.ThemesFolder, "example.midnight", folder, "templates", "card.json")));
            Assert.Equal(new[] { "scarlett.default", "scarlett.blades", "example.midnight" }, store.List().Select(t => t.Id));
            Assert.Equal("Scarlett Default", store.List()[0].Name);
            Assert.True(store.List()[0].IsOfficial);
            var loaded = store.Load("example.midnight");
            Assert.Empty(loaded.Problems);
            Assert.Equal("#E0313B", loaded.Theme!.Tokens["colors"]["accent"].Text);

            // The index on disk says the same to a store opened afresh, as at the next start.
            var again = Store();
            Assert.Equal(IndexState.Read, again.IndexState);
            Assert.Equal(store.Index.Themes["example.midnight"], again.Index.Themes["example.midnight"]);
        }

        [Fact]
        public void TheSameArchiveTwiceIsAlreadyInstalled()
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, Install(store, Theme()));
            var plan = Check(store, Theme());
            Assert.Equal(ImportKind.SameArchive, plan.Kind);
            Assert.False(plan.CanInstall);
            Assert.Equal(StoreResult.AlreadyInstalled, store.Install(plan));
            Assert.Single(VersionFolders("example.midnight"));
        }

        [Fact]
        public void AnArchiveWithErrorsIsRefusedAndNothingIsWritten()
        {
            var store = Store();
            var plan = Check(store, Theme(id: "scarlett.midnight"));
            Assert.False(plan.CanInstall);
            Assert.Equal(StoreResult.Refused, store.Install(plan));
            Assert.False(Directory.Exists(_root));
        }

        [Fact]
        public void AnotherVersionIsReportedThenReplacesTheOldOneWhichIsKept()
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "1.0.0")));

            var plan = Check(store, Theme(version: "1.10.0"));
            Assert.Equal(ImportKind.OtherVersion, plan.Kind);
            Assert.Equal("1.0.0", plan.Installed!.Current.Version);
            Assert.False(plan.IsOlder);
            Assert.Equal(StoreResult.Done, store.Install(plan));
            var theme = store.Index.Themes["example.midnight"];
            Assert.Equal(("1.10.0", "1.0.0"), (theme.Current.Version, theme.Previous!.Version));
            Assert.Equal(2, VersionFolders("example.midnight").Length);

            // A third keeps only the one before it.
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "2.0.0")));
            theme = store.Index.Themes["example.midnight"];
            Assert.Equal(("2.0.0", "1.10.0"), (theme.Current.Version, theme.Previous!.Version));
            Assert.Equal(new[] { theme.Current.Folder, theme.Previous.Folder }.OrderBy(n => n), VersionFolders("example.midnight"));

            Assert.True(Check(store, Theme(version: "1.9.2")).IsOlder);
        }

        [Fact]
        public void ImportingTheKeptPreviousVersionAgainSwapsWithoutUnpacking()
        {
            var store = Store();
            Install(store, Theme(version: "1.0.0"));
            Install(store, Theme(version: "2.0.0"));
            var folders = VersionFolders("example.midnight");
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "1.0.0")));
            var theme = store.Index.Themes["example.midnight"];
            Assert.Equal(("1.0.0", "2.0.0"), (theme.Current.Version, theme.Previous!.Version));
            Assert.Equal(folders, VersionFolders("example.midnight"));
        }

        [Fact]
        public void APlanMadeBeforeTheIndexChangedIsStale()
        {
            var store = Store();
            var first = Check(store, Theme(version: "1.0.0"));
            var second = Check(store, Theme(version: "2.0.0"));
            Assert.Equal(StoreResult.Done, store.Install(first));
            Assert.Equal(StoreResult.Stale, store.Install(second));
        }

        [Fact]
        public void OneOperationRunsAtATime()
        {
            var store = Store();
            var archive = Theme();
            var results = new StoreResult[4];
            Parallel.For(0, results.Length, i => results[i] = Install(store, archive));
            Assert.Single(results, r => r == StoreResult.Done);
            Assert.All(results.Where(r => r != StoreResult.Done), r => Assert.True(r is StoreResult.AlreadyInstalled or StoreResult.Stale));
            Assert.Single(VersionFolders("example.midnight"));
        }

        // ── Roll back and remove ─────────────────────────────────────────────

        [Fact]
        public void RollingBackSwapsTheCurrentAndThePreviousVersion()
        {
            var store = Store();
            Install(store, Theme(version: "1.0.0"));
            Assert.Equal(StoreResult.NothingToRollBack, store.RollBack("example.midnight"));
            Install(store, Theme(version: "2.0.0"));

            Assert.Equal(StoreResult.Done, store.RollBack("example.midnight"));
            Assert.Equal("1.0.0", Store().Index.Themes["example.midnight"].Current.Version);
            Assert.Equal("#E0313B", store.Load("example.midnight").Theme!.Tokens["colors"]["accent"].Text);
            Assert.Equal(StoreResult.Done, store.RollBack("example.midnight"));
            Assert.Equal("2.0.0", store.Index.Themes["example.midnight"].Current.Version);

            Assert.Equal(StoreResult.NotInstalled, store.RollBack("example.dusk"));
            Assert.Equal(StoreResult.Official, store.RollBack(ThemeLoader.DefaultId));
        }

        [Fact]
        public void RemovingTheThemeInUseSelectsScarlettDefaultAndDeletesItsFolders()
        {
            var store = Store();
            Install(store, Theme(version: "1.0.0"));
            Install(store, Theme(version: "2.0.0"));
            Assert.Equal(StoreResult.Done, store.Select("example.midnight"));
            Assert.Equal("example.midnight", store.SelectedId);

            Assert.Equal(StoreResult.Done, store.Remove("example.midnight"));

            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);
            Assert.Null(store.Index.Selected);
            Assert.False(Directory.Exists(Path.Combine(_root, ThemeStore.ThemesFolder, "example.midnight")));
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId }, store.List().Select(t => t.Id));
            Assert.Equal(StoreResult.NotInstalled, store.Remove("example.midnight"));
        }

        [Fact]
        public void OfficialThemesAreAlwaysListedAndNeverRemoved()
        {
            var store = Store();
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId }, store.List().Select(t => t.Id));
            Assert.All(store.List(), listing => Assert.True(listing.IsOfficial));
            Assert.Equal(StoreResult.Official, store.Remove(ThemeLoader.DefaultId));
            Assert.Equal(StoreResult.Official, store.Remove(OfficialThemes.BladesId));
            Assert.Equal(StoreResult.Official, store.RollBack(OfficialThemes.BladesId));
            Install(store, Theme(id: "example.aardvark"));
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId, "example.aardvark" }, store.List().Select(t => t.Id));
            Assert.NotNull(store.Open(ThemeLoader.DefaultId));
            var scarlett = store.Load(ThemeLoader.DefaultId);
            Assert.Empty(scarlett.Problems);
            Assert.Equal(1, scarlett.Theme!.Tokens["measures"]["homeRow.glow"].Number);
            // Blades builds on Scarlett Default and loads clean; selecting it is kept, as an imported theme's is.
            Assert.NotNull(store.Open(OfficialThemes.BladesId));
            Assert.Empty(store.Load(OfficialThemes.BladesId).Problems);
            Assert.Equal(StoreResult.Done, store.Select(OfficialThemes.BladesId));
            Assert.Equal(OfficialThemes.BladesId, store.SelectedId);
        }

        // ── Selection ────────────────────────────────────────────────────────

        [Fact]
        public void APendingThemeBecomesTheSelectionOnlyWhenKept()
        {
            var store = Store();
            Install(store, Theme());
            Assert.Equal(StoreResult.NotInstalled, store.Propose("example.dusk"));
            Assert.Equal(StoreResult.NotInstalled, store.Propose("scarlett.dev.list-home"));

            Assert.Equal(StoreResult.Done, store.Propose("example.midnight"));
            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);
            Assert.Equal("example.midnight", store.PendingId);
            Assert.Equal(StoreResult.Done, store.GoBack());
            Assert.Null(store.PendingId);
            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);

            store.Propose("example.midnight");
            Assert.Equal(StoreResult.Done, store.Keep());
            Assert.Equal("example.midnight", store.SelectedId);
            Assert.Equal(ThemeLoader.DefaultId, store.Index.Previous);
            Assert.Equal(StoreResult.NothingPending, store.Keep());
        }

        [Fact]
        public void AStartWhileThePromptWasUpUsesTheCommittedSelection()
        {
            var store = Store();
            Install(store, Theme());
            store.Propose("example.midnight");

            var restarted = Store();
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, null), restarted.BeginStart());
            Assert.Null(restarted.PendingId);
            Assert.Null(Store().Index.Pending);
        }

        [Fact]
        public void ADevelopmentOrUnknownSelectionMeansScarlettDefault()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, ThemeIndex.FileName), """{ "format": 1, "selected": "scarlett.dev.list-home", "pending": "example.gone", "themes": {} }""");
            var store = Store();
            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);
            Assert.Null(store.PendingId);
        }

        // ── An update of the theme in use, on trial ──────────────────────────

        private const string Id = "example.midnight", OldAccent = "#E0313B", NewAccent = "#3060E0";

        private static StoreResult InstallOnTrial(ThemeStore store, byte[] archive) => store.Install(Check(store, archive), onTrial: true);

        /// <summary>Version 1.0.0 installed and selected, then 2.0.0 (another accent) installed on trial: an update of the theme in use.</summary>
        private ThemeStore UpdatedOnTrial()
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "1.0.0", accent: OldAccent)));
            Assert.Equal(StoreResult.Done, store.Select(Id));
            Assert.Equal(StoreResult.Done, InstallOnTrial(store, Theme(version: "2.0.0", accent: NewAccent)));
            return store;
        }

        private static (string Current, string? Previous) Versions(ThemeStore store) =>
            (store.Index.Themes[Id].Current.Version, store.Index.Themes[Id].Previous?.Version);

        [Fact]
        public void AnUpdateOnTrialIsCurrentWithTheOldVersionKept()
        {
            var store = UpdatedOnTrial();
            Assert.Equal(Id, store.TrialId);
            Assert.Equal(("2.0.0", "1.0.0"), Versions(store));
            Assert.Equal(NewAccent, store.Load(Id).Theme!.Tokens["colors"]["accent"].Text);
            // Written in the same commit: a store opened afresh sees the trial.
            Assert.Equal(Id, Store().TrialId);
        }

        [Fact]
        public void GoingBackFromAnUpdateOnTrialMakesTheOldVersionCurrentAgain()
        {
            var store = UpdatedOnTrial();
            Assert.Equal(StoreResult.Done, store.Propose(Id));

            Assert.Equal(StoreResult.Done, store.GoBack());

            Assert.Equal(("1.0.0", "2.0.0"), Versions(store));
            Assert.Null(store.TrialId);
            Assert.Null(store.PendingId);
            Assert.Equal(Id, store.SelectedId);
            Assert.Equal(OldAccent, store.Load(Id).Theme!.Tokens["colors"]["accent"].Text);
            Assert.Equal(("1.0.0", "2.0.0"), Versions(Store()));
            Assert.Equal(StoreResult.NothingPending, store.GoBack());
        }

        [Fact]
        public void GoingBackWithATrialAndNothingPendingStillRollsBack()
        {
            // The install went through but the pending entry was never written (the new version couldn't be used).
            var store = UpdatedOnTrial();
            Assert.Equal(StoreResult.Done, store.GoBack());
            Assert.Equal(("1.0.0", "2.0.0"), Versions(store));
            Assert.Null(store.TrialId);
        }

        [Fact]
        public void KeepingAnUpdateOnTrialKeepsTheNewVersion()
        {
            var store = UpdatedOnTrial();
            store.Propose(Id);

            Assert.Equal(StoreResult.Done, store.Keep());

            Assert.Equal(("2.0.0", "1.0.0"), Versions(store));
            Assert.Null(store.TrialId);
            Assert.Null(Store().Index.Trial);
            Assert.Equal(Id, store.SelectedId);
            Assert.Equal(NewAccent, store.Load(Id).Theme!.Tokens["colors"]["accent"].Text);
        }

        [Fact]
        public void AStartAfterAnUpdateNeverKeptGoesBackToTheOldVersion()
        {
            var store = UpdatedOnTrial();
            store.Propose(Id);

            var restarted = Store();
            Assert.Equal(new StartPlan(Id, null), restarted.BeginStart());

            Assert.Equal(("1.0.0", "2.0.0"), Versions(restarted));
            Assert.Null(restarted.TrialId);
            Assert.Null(restarted.PendingId);
            Assert.Equal(OldAccent, restarted.Load(Id).Theme!.Tokens["colors"]["accent"].Text);
            Assert.Null(Store().Index.Trial);
        }

        [Fact]
        public void SelectingAnotherThemeEndsATrialByRollingBack()
        {
            var store = UpdatedOnTrial();
            store.Propose(Id);

            Assert.Equal(StoreResult.Done, store.Select(ThemeLoader.DefaultId));

            Assert.Equal(("1.0.0", "2.0.0"), Versions(store));
            Assert.Null(store.TrialId);
            Assert.Null(store.PendingId);
            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);
        }

        [Fact]
        public void ANewThemeInstalledOnTrialIsNotOnTrial()
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, InstallOnTrial(store, Theme()));
            Assert.Null(store.TrialId);
            Assert.Null(store.Index.Trial);
        }

        [Fact]
        public void InstallingAnotherVersionNotOnTrialEndsTheTrialWithItKept()
        {
            var store = UpdatedOnTrial();
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "3.0.0")));
            Assert.Null(store.TrialId);
            Assert.Equal(("3.0.0", "2.0.0"), Versions(store));
        }

        [Fact]
        public void TheKeptPreviousVersionInstalledOnTrialIsATrialToo()
        {
            var store = UpdatedOnTrial();
            store.Propose(Id);
            store.Keep();

            // 1.0.0 is the version kept before 2.0.0: the swap is on trial, and going back swaps again.
            Assert.Equal(StoreResult.Done, InstallOnTrial(store, Theme(version: "1.0.0", accent: OldAccent)));
            Assert.Equal(Id, store.TrialId);
            Assert.Equal(("1.0.0", "2.0.0"), Versions(store));
            Assert.Equal(StoreResult.Done, store.GoBack());
            Assert.Equal(("2.0.0", "1.0.0"), Versions(store));
            Assert.Null(store.TrialId);
        }

        [Fact]
        public void RemovingOrRollingBackTheThemeOnTrialEndsTheTrial()
        {
            var store = UpdatedOnTrial();
            Assert.Equal(StoreResult.Done, store.RollBack(Id));
            Assert.Null(store.TrialId);
            Assert.Equal(("1.0.0", "2.0.0"), Versions(store));

            Assert.Equal(StoreResult.Done, InstallOnTrial(store, Theme(version: "3.0.0")));
            Assert.Equal(Id, store.TrialId);
            Assert.Equal(StoreResult.Done, store.Remove(Id));
            Assert.Null(store.Index.Trial);
        }

        private static readonly string HashA = new('a', 64), HashB = new('b', 64);

        [Fact]
        public void TheIndexKeepsItsTrial()
        {
            var theme = new InstalledTheme(Id, "Midnight", new InstalledVersion("2-bbbbbbbb", "2", HashB, DateTimeOffset.MinValue),
                new InstalledVersion("1-aaaaaaaa", "1", HashA, DateTimeOffset.MinValue));
            var index = ThemeIndex.Empty.With(theme) with { Selected = Id, Pending = Id, Trial = Id };

            var read = ThemeIndex.Parse(index.ToBytes())!;

            Assert.Equal((Id, Id, Id), (read.Selected, read.Pending, read.Trial));
            Assert.Equal(theme, read.Themes[Id]);
            Assert.Null(ThemeIndex.Parse(ThemeIndex.Empty.With(theme).ToBytes())!.Trial);
        }

        [Theory]
        [InlineData("example.gone")]
        [InlineData("example.single")]
        public void TheIndexDropsATrialWithNothingToGoBackTo(string trial)
        {
            var read = ThemeIndex.Parse(Encoding.UTF8.GetBytes($$"""
                { "format": 1, "trial": "{{trial}}", "themes": {
                  "example.single": { "name": "S", "current": { "folder": "1-aaaaaaaa", "version": "1", "hash": "{{HashA}}" } } } }
                """))!;
            Assert.Contains("example.single", read.Themes.Keys);
            Assert.Null(read.Trial);
        }

        // ── A damaged or missing index ───────────────────────────────────────

        [Theory]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("""{ "format": 99, "selected": "example.midnight" }""")]
        public void ADamagedIndexMeansScarlettDefaultAndKeepsTheFiles(string text)
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            File.WriteAllText(Path.Combine(_root, ThemeIndex.FileName), text);

            var damaged = Store();
            Assert.Equal(IndexState.Corrupt, damaged.IndexState);
            Assert.Equal(ThemeLoader.DefaultId, damaged.SelectedId);
            Assert.Equal(new[] { ThemeLoader.DefaultId, OfficialThemes.BladesId }, damaged.List().Select(t => t.Id));
            damaged.CleanUp();
            Assert.Single(VersionFolders("example.midnight"));
        }

        [Fact]
        public void IndexEntriesThatLeadOutsideTheStoreAreLeftOut()
        {
            Directory.CreateDirectory(_root);
            string hash = new string('a', 64);
            File.WriteAllText(Path.Combine(_root, ThemeIndex.FileName), $$"""
                { "format": 1, "selected": "example.midnight", "themes": {
                  "example.midnight": { "name": "M", "current": { "folder": "..\\..\\x-aaaaaaaa", "version": "1", "hash": "{{hash}}" } },
                  "scarlett.fake": { "name": "F", "current": { "folder": "1-aaaaaaaa", "version": "1", "hash": "{{hash}}" } },
                  "example.good": { "name": "G", "current": { "folder": "1-aaaaaaaa", "version": "1", "hash": "{{hash}}" } } } }
                """);
            var store = Store();
            Assert.Equal(IndexState.Read, store.IndexState);
            Assert.Equal(new[] { "example.good" }, store.Index.Themes.Keys);
            Assert.Equal(ThemeLoader.DefaultId, store.SelectedId);
        }

        // ── Operations that stop half-way ────────────────────────────────────

        [Theory]
        [InlineData(ThemeStore.Unpacking)]
        [InlineData(ThemeStore.Unpacked)]
        [InlineData(ThemeStore.Moved)]
        [InlineData(ThemeStore.IndexWritten)]
        public void ScarlettEndingDuringAnInstallLeavesTheIndexNamingOnlyWholeFolders(string point)
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, Install(store, Theme(version: "1.0.0")));
            var before = store.Index;
            store.Checkpoint = at => { if (at == point) throw new Crash(); };

            Assert.Throws<Crash>(() => Install(store, Theme(version: "2.0.0")));

            var restarted = Store();
            Assert.Equal(before.Themes["example.midnight"], restarted.Index.Themes["example.midnight"]);
            restarted.CleanUp();
            Assert.Empty(StagingFolders());
            Assert.False(File.Exists(Path.Combine(_root, ThemeIndex.FileName + ".tmp")));
            Assert.Equal(new[] { before.Themes["example.midnight"].Current.Folder }, VersionFolders("example.midnight"));
            Assert.Empty(restarted.Load("example.midnight").Problems);
        }

        [Fact]
        public void ScarlettEndingBeforeAFirstInstallIsWrittenLeavesNothingInstalled()
        {
            var store = Store();
            store.Checkpoint = at => { if (at == ThemeStore.Moved) throw new Crash(); };
            Assert.Throws<Crash>(() => Install(store, Theme()));

            var restarted = Store();
            Assert.Equal(IndexState.Missing, restarted.IndexState);
            restarted.CleanUp();
            Assert.False(Directory.Exists(Path.Combine(_root, ThemeStore.ThemesFolder, "example.midnight")));
        }

        [Theory]
        [InlineData(ThemeStore.Unpacking)]
        [InlineData(ThemeStore.Moved)]
        [InlineData(ThemeStore.IndexWritten)]
        public void AFullDiskUndoesTheInstallAndKeepsTheOldVersion(string point)
        {
            var store = Store();
            Install(store, Theme(version: "1.0.0"));
            var before = store.Index;
            store.Checkpoint = at => { if (at == point) throw new IOException("There is not enough space on the disk."); };

            Assert.Equal(StoreResult.Failed, Install(store, Theme(version: "2.0.0")));

            Assert.Equal(before, store.Index);
            Assert.Equal(before.Themes["example.midnight"], Store().Index.Themes["example.midnight"]);
            Assert.Empty(StagingFolders());
            Assert.False(File.Exists(Path.Combine(_root, ThemeIndex.FileName + ".tmp")));
            Assert.Equal(new[] { before.Themes["example.midnight"].Current.Folder }, VersionFolders("example.midnight"));
        }

        [Fact]
        public void AFolderThatCannotBeMovedLeavesNothingBehind()
        {
            var store = Store();
            var plan = Check(store, Theme());
            // A file where the version's folder goes.
            string themeFolder = Path.Combine(_root, ThemeStore.ThemesFolder, "example.midnight");
            Directory.CreateDirectory(themeFolder);
            File.WriteAllText(Path.Combine(themeFolder, PackageFolders.VersionFolder("1.0.0", plan.Check.Files!.Hash)), "in the way");

            Assert.Equal(StoreResult.Failed, store.Install(plan));
            Assert.Empty(StagingFolders());
            Assert.Empty(store.Index.Themes);
            Assert.False(File.Exists(Path.Combine(_root, ThemeIndex.FileName)));
        }

        [Fact]
        public void AFailedIndexWriteForARemovalKeepsTheTheme()
        {
            var store = Store();
            Install(store, Theme());
            store.Checkpoint = at => { if (at == ThemeStore.IndexWritten) throw new IOException("Access is denied."); };
            Assert.Equal(StoreResult.Failed, store.Remove("example.midnight"));
            Assert.Single(VersionFolders("example.midnight"));
            Assert.Contains("example.midnight", Store().Index.Themes.Keys);
        }

        // ── The start marker ─────────────────────────────────────────────────

        [Fact]
        public void TwoUnfinishedStartsInARowFallBackToThePreviousSelection()
        {
            var store = Store();
            Install(store, Theme(id: "example.dusk"));
            Install(store, Theme(id: "example.midnight"));
            store.Select("example.dusk");
            store.Select("example.midnight");

            Assert.Equal(new StartPlan("example.midnight", null), Store().BeginStart());
            Assert.Equal(new StartPlan("example.midnight", null), Store().BeginStart());
            Assert.Equal(new StartPlan("example.dusk", "example.midnight"), Store().BeginStart());
            Assert.Equal("example.dusk", Store().SelectedId);

            // The fallback fails in turn: Scarlett Default, not back to the first.
            Assert.Equal(new StartPlan("example.dusk", null), Store().BeginStart());
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.dusk"), Store().BeginStart());
        }

        [Fact]
        public void AStartThatFinishesClearsTheMarker()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            for (int i = 0; i < 5; i++)
            {
                var start = Store();
                Assert.Equal(new StartPlan("example.midnight", null), start.BeginStart());
                start.ShellInteractive();
            }
            Assert.False(File.Exists(Path.Combine(_root, ThemeStore.MarkerFile)));
        }

        /// <summary>
        /// A start that doesn't finish: Scarlett ends with the shell read in front, behind another window, or (null)
        /// before the shell is shown.
        /// </summary>
        private StartPlan UnfinishedStart(bool? inFront)
        {
            var start = Store();
            var plan = start.BeginStart();
            if (inFront is { } front) start.ShellInFront(front);
            return plan;
        }

        [Fact]
        public void StartsBehindAGameDontFallBack()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            for (int i = 0; i < 5; i++)
                Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: false));
            Assert.Equal("example.midnight", Store().SelectedId);
        }

        [Fact]
        public void TwoUnfinishedStartsInFrontStillFallBack()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: true));
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: true));
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.midnight"), UnfinishedStart(inFront: true));
        }

        [Fact]
        public void AStartThatComesToTheFrontCountsAgain()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            for (int i = 0; i < 2; i++)
            {
                var start = Store();
                Assert.Equal(new StartPlan("example.midnight", null), start.BeginStart());
                start.ShellInFront(false);
                start.ShellInFront(true);
                // In front once: going behind a game again doesn't take the start back out.
                start.ShellInFront(false);
            }
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.midnight"), Store().BeginStart());
        }

        [Fact]
        public void StartsBehindAGameBetweenFailedStartsInFrontDontResetTheCount()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: true));
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: false));
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: false));
            // Ending before the shell is shown counts.
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: null));
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.midnight"), UnfinishedStart(inFront: false));
        }

        [Fact]
        public void AFinishedStartIsntWrittenBackByALateReading()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            var start = Store();
            start.BeginStart();
            start.ShellInFront(false);
            start.ShellInteractive();
            start.ShellInFront(true);
            Assert.False(File.Exists(Path.Combine(_root, ThemeStore.MarkerFile)));
        }

        [Fact]
        public void AStartSetAsideForAPreviewKeepsTheUnfinishedStartsBeforeIt()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: true));

            // The player previews another theme in the first ten seconds: this start counts against no theme, and its ten
            // seconds don't clear the count from before it.
            var start = Store();
            Assert.Equal(new StartPlan("example.midnight", null), start.BeginStart());
            start.ShellInFront(true);
            start.SetStartAside();
            start.ShellInFront(false);
            start.ShellInFront(true);
            start.ShellInteractive();

            Assert.Equal(new StartPlan("example.midnight", null), UnfinishedStart(inFront: true));
            Assert.Equal(new StartPlan(ThemeLoader.DefaultId, "example.midnight"), Store().BeginStart());
        }

        [Fact]
        public void AFirstStartSetAsideLeavesNoMarker()
        {
            var store = Store();
            Install(store, Theme());
            store.Select("example.midnight");
            var start = Store();
            start.BeginStart();
            start.SetStartAside();
            Assert.False(File.Exists(Path.Combine(_root, ThemeStore.MarkerFile)));
        }

        [Fact]
        public void ScarlettDefaultNeverFallsBack()
        {
            for (int i = 0; i < 4; i++) Assert.Equal(new StartPlan(ThemeLoader.DefaultId, null), Store().BeginStart());
        }

        // ── Names ────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("1.0.0", "1.0.0-0123abcd")]
        [InlineData("2.0 beta/../x", "2.0beta..x-0123abcd")]
        [InlineData("...", "v-0123abcd")]
        [InlineData("nul.1", "v-0123abcd")]
        [InlineData("", "v-0123abcd")]
        public void AVersionFolderIsAlwaysASafeName(string version, string folder)
        {
            string hash = "0123abcd" + new string('0', 56);
            Assert.Equal(folder, PackageFolders.VersionFolder(version, hash));
            Assert.True(PackageFolders.IsVersionFolder(folder));
        }

        [Theory]
        [InlineData("1.10.0", "1.9.2", 1)]
        [InlineData("1.0", "1.0.0", 0)]
        [InlineData("0.9", "1.0", -1)]
        [InlineData("1.0.0-beta", "1.0.0-alpha", 1)]
        public void VersionsCompareByTheirParts(string a, string b, int order) => Assert.Equal(order, PackageFolders.CompareVersions(a, b));
    }
}
