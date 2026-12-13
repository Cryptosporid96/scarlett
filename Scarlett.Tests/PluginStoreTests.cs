using Scarlett.Extensions;
using Scarlett.Plugins;
using System;
using System.IO;
using System.Linq;
using Xunit;
using static Scarlett.Tests.PluginPackageTests;

namespace Scarlett.Tests
{
    public sealed class PluginStoreTests : IDisposable
    {
        private const string Id = "example.session-timer";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-plugins-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private PluginStore Store() => new(_root);

        private static PluginImportPlan Check(PluginStore store, TestZip zip) => store.Check(new MemoryStream(zip.Build()));

        private static PluginImportPlan Install(PluginStore store, TestZip zip)
        {
            var plan = Check(store, zip);
            Assert.Equal(StoreResult.Done, store.Install(plan));
            return plan;
        }

        private string[] VersionFolders() =>
            Directory.Exists(Path.Combine(_root, Id)) ? Directory.GetDirectories(Path.Combine(_root, Id)).Select(n => Path.GetFileName(n)!).OrderBy(n => n).ToArray() : Array.Empty<string>();

        [Fact]
        public void APluginComesInOffAndLoadsOnceApproved()
        {
            var store = Store();
            var plan = Install(store, Plugin());
            Assert.Equal(ImportKind.New, plan.Kind);
            var installed = store.Find(Id)!;
            Assert.False(installed.Enabled);
            Assert.False(installed.Current.Approved);
            Assert.False(installed.Runs);
            Assert.Equal("1.0.0-" + plan.Check.Hash![..8], Assert.Single(VersionFolders()));

            Assert.Equal(StoreResult.Stale, store.Approve(Id, new string('0', 64)));
            Assert.Equal(StoreResult.Done, store.Approve(Id, plan.Check.Hash!));
            Assert.True(store.Find(Id)!.Runs);

            var load = store.Load(Id, out var problem);
            Assert.Null(problem);
            Assert.Equal(Main, load!.Script);
            Assert.Equal(plan.Check.Hash, load.Hash);

            // The index on disk says the same to a store opened afresh.
            Assert.Equal(store.Find(Id), Store().Find(Id));
        }

        [Fact]
        public void TheSameFilesAgainAreAlreadyInstalled()
        {
            var store = Store();
            Install(store, Plugin());
            var again = Check(store, Plugin());
            Assert.Equal(ImportKind.SameArchive, again.Kind);
            Assert.Equal(StoreResult.AlreadyInstalled, store.Install(again));
        }

        [Fact]
        public void AnUpdateNeedsApprovalAgainAndRollingBackKeepsTheOldOne()
        {
            var store = Store();
            var first = Install(store, Plugin());
            store.Approve(Id, first.Check.Hash!);

            var update = Check(store, Plugin(Manifest(version: "1.1.0", permissions: "[\"quickaccess.tab\", \"library.read\"]", network: "[\"api.example.com\"]")));
            Assert.Equal(ImportKind.OtherVersion, update.Kind);
            Assert.Equal(new[] { "library.read" }, update.NewPermissions);
            Assert.Equal(new[] { "api.example.com" }, update.NewSites);
            Assert.Equal(StoreResult.Done, store.Install(update));

            var updated = store.Find(Id)!;
            Assert.True(updated.Enabled); // still on, but waiting for approval
            Assert.False(updated.Runs);
            Assert.Equal("1.1.0", updated.Current.Version);
            Assert.Equal("1.0.0", updated.Previous!.Version);
            Assert.Equal(2, VersionFolders().Length);

            Assert.Equal(StoreResult.Done, store.RollBack(Id));
            var back = store.Find(Id)!;
            Assert.Equal("1.0.0", back.Current.Version);
            Assert.True(back.Runs);
        }

        [Fact]
        public void ImportingTheKeptVersionAgainKeepsItsApprovalSoItRunsAtOnce()
        {
            // PluginHost.InstallAsync stops the plugin, installs, then starts it when it Runs: going back to the kept
            // version this way must leave it able to run, as Go back to version does.
            var store = Store();
            var first = Install(store, Plugin());
            store.Approve(Id, first.Check.Hash!);
            Install(store, Plugin(Manifest(version: "1.1.0")));
            Assert.False(store.Find(Id)!.Runs);

            var again = Check(store, Plugin());
            Assert.Equal(ImportKind.OtherVersion, again.Kind);
            Assert.Equal(StoreResult.Done, store.Install(again));
            var back = store.Find(Id)!;
            Assert.Equal("1.0.0", back.Current.Version);
            Assert.True(back.Enabled);
            Assert.True(back.Runs);
        }

        [Fact]
        public void FilesChangedOnDiskDontLoad()
        {
            var store = Store();
            var plan = Install(store, Plugin());
            store.Approve(Id, plan.Check.Hash!);
            File.AppendAllText(Path.Combine(_root, Id, VersionFolders()[0], "main.js"), "\nscarlett.log('added');");
            Assert.Null(store.Load(Id, out var problem));
            Assert.Contains("changed", problem);
        }

        [Fact]
        public void TurningOffKeepsTheApprovalAndTheReason()
        {
            var store = Store();
            var plan = Install(store, Plugin());
            store.Approve(Id, plan.Check.Hash!);
            Assert.Equal(StoreResult.Done, store.Disable(Id, PluginOffReason.Limits));
            var off = store.Find(Id)!;
            Assert.False(off.Enabled);
            Assert.Equal(PluginOffReason.Limits, off.OffReason);
            Assert.True(off.Current.Approved);

            Assert.Equal(StoreResult.Done, store.Approve(Id, plan.Check.Hash!));
            Assert.Null(store.Find(Id)!.OffReason);
        }

        [Fact]
        public void RemovingTakesTheFoldersAndTheData()
        {
            var store = Store();
            Install(store, Plugin());
            Directory.CreateDirectory(Path.Combine(_root, PluginStore.DataFolder));
            File.WriteAllText(store.DataPath(Id), "{\"a\":1}");
            Assert.Equal(StoreResult.Done, store.Remove(Id));
            Assert.Null(store.Find(Id));
            Assert.False(Directory.Exists(Path.Combine(_root, Id)));
            Assert.False(File.Exists(store.DataPath(Id)));
        }

        [Fact]
        public void AStopBeforeTheIndexLeavesNothingInstalledAndCleanUpTidies()
        {
            var store = Store();
            store.Checkpoint = point => { if (point == PackageFolders.Moved) throw new Crash(); };
            Assert.Throws<Crash>(() => store.Install(Check(store, Plugin())));

            var next = Store();
            Assert.Null(next.Find(Id));
            Assert.Single(VersionFolders());
            Directory.CreateDirectory(Path.Combine(_root, PluginStore.DataFolder));
            File.WriteAllText(Path.Combine(_root, PluginStore.DataFolder, "example.gone.json"), "{}");
            next.CleanUp();
            Assert.Empty(VersionFolders());
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, PluginStore.DataFolder)));
        }

        [Fact]
        public void TheIndexDropsWhatDoesntMakeSense()
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes($$"""
                { "format": 1, "plugins": {
                  "scarlett.own": { "name": "x", "enabled": true, "current": { "folder": "1.0-aaaaaaaa", "version": "1.0", "hash": "{{new string('a', 64)}}" } },
                  "example.escape": { "name": "x", "enabled": true, "current": { "folder": "..\\..", "version": "1.0", "hash": "{{new string('a', 64)}}" } },
                  "example.good": { "name": "Good", "enabled": true, "current": { "folder": "1.0-aaaaaaaa", "version": "1.0", "hash": "{{new string('a', 64)}}", "approved": "{{new string('a', 64)}}" } }
                } }
                """);
            var index = PluginIndex.Parse(bytes)!;
            Assert.Equal(new[] { "example.good" }, index.Plugins.Keys);
            Assert.True(index.Plugins["example.good"].Runs);
        }
    }
}
