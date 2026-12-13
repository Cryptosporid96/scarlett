using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Plugins;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Step 2 of the plugins (docs/plugins.md): a plugin's Settings page, its ≡ Options rows, its Home shelf and Library
    /// collections, and reading the library; what each adds to its contribution point, and that it all goes with the
    /// plugin.
    /// </summary>
    public sealed class PluginPointsTests : IDisposable
    {
        private const string Contributions = "[\"settings.page\", \"game.action\", \"home.shelf\", \"library.collection\", \"library.read\"]";

        private readonly string _data = Path.Combine(Path.GetTempPath(), "scarlett-plugin-data-" + Guid.NewGuid().ToString("N") + ".json");
        private readonly List<PluginRuntime> _started = new();
        private readonly EventBus _bus = new();
        private readonly TestSink _sink = new();
        private readonly List<Game> _games = new()
        {
            Game("Hades", GameSource.Steam), Game("Celeste", GameSource.Epic), Game("Hollow Knight", GameSource.Gog),
        };
        private int _version;

        public void Dispose()
        {
            foreach (var runtime in _started)
            {
                runtime.Stop();
                runtime.Join(TimeSpan.FromSeconds(5));
            }
            if (File.Exists(_data)) File.Delete(_data);
        }

        private static Game Game(string name, GameSource source, long lastPlayed = 0) => new()
        {
            Key = $"{source}:{name}".ToLowerInvariant(), Source = source, SourceId = name, Name = name, LastPlayed = lastPlayed,
        };

        private string Id(int game) => GameInfo.IdFor(_games[game].Key);

        private PluginLibrary Library() => new(() => _games, game => game.Name == "Hades" ? 3600 : null, () => _version);

        private PluginRuntime Start(string script, string permissions = Contributions, TimeSpan? uiBudget = null)
        {
            var files = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = PluginPackageTests.Manifest(permissions: permissions),
                ["main.js"] = script,
            });
            var manifest = PluginManifest.Parse(Encoding.UTF8.GetBytes(PluginPackageTests.Manifest(permissions: permissions)), new List<LayoutProblem>())!;
            var runtime = new PluginRuntime(new PluginLoad(manifest, script, new string('a', 64), files), new PluginStorage(_data),
                new PluginServices(_bus, new HttpClient(), _sink, Library(), uiBudget));
            _started.Add(runtime);
            runtime.Start();
            return runtime;
        }

        private static GameInfo Info(Game game) => GameInfo.From(game);

        // ── Permissions ──────────────────────────────────────────────────────

        [Fact]
        public void TheStepTwoPermissionsAreOpenAndTheHooksAreNot()
        {
            foreach (var name in new[] { "settings.page", "game.action", "home.shelf", "library.collection" })
                Assert.True(PluginPermissions.Find(name)!.IsOpen, name);
            Assert.False(PluginPermissions.Find("hook.power")!.IsOpen);
            var problems = new List<LayoutProblem>();
            var manifest = PluginManifest.Parse(Encoding.UTF8.GetBytes(PluginPackageTests.Manifest(permissions: Contributions)), problems);
            Assert.NotNull(manifest);
            Assert.DoesNotContain(problems, p => p.IsError);
            Assert.True(manifest!.Has(PluginPermissions.HomeShelf));
        }

        [Fact]
        public void EachNewPointNeedsItsPermission()
        {
            Start("""
                const tries = {
                  page: () => scarlett.settings.addPage({ title: 'P', rows: [] }),
                  action: () => scarlett.gameActions.add({ id: 'a', label: 'A', onRun: () => {} }),
                  shelf: () => scarlett.home.addShelf({ id: 's', title: 'S', games: [] }),
                  collection: () => scarlett.library.addCollection({ id: 'c', title: 'C', games: [] }),
                  games: () => scarlett.library.games(),
                  get: () => scarlett.library.get('g-0123456789abcdef'),
                };
                for (const [name, f] of Object.entries(tries)) {
                  try { f(); scarlett.log(name, 'allowed'); } catch (e) { scarlett.log(name, e.message); }
                }
                """, permissions: "[\"quickaccess.tab\"]");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 6));
            var logs = _sink.Logs.ToArray();
            Assert.Contains("settings.page", logs[0]);
            Assert.Contains("game.action", logs[1]);
            Assert.Contains("home.shelf", logs[2]);
            Assert.Contains("library.collection", logs[3]);
            Assert.Contains("library.read", logs[4]);
            Assert.Contains("library.read", logs[5]);
            Assert.Empty(_sink.Pages);
            Assert.Empty(_sink.Actions);
            Assert.Empty(_sink.Lists);
        }

        // ── The Settings page ────────────────────────────────────────────────

        [Fact]
        public void ThePageGivesItsRowsWhenShownAndAfterAnAction()
        {
            var runtime = Start("""
                let presses = 0;
                scarlett.settings.addPage({
                  title: 'Timer', icon: '\uE713',
                  rows: () => [{ type: 'value', label: 'Pressed', value: String(presses) }, { type: 'button', id: 'press', label: 'Press' }],
                  onAction: (id) => { if (id === 'press') presses++; },
                  onShow: () => scarlett.log('shown'), onHide: () => scarlett.log('hidden'),
                });
                try { scarlett.settings.addPage({ title: 'Again', rows: [] }); } catch (e) { scarlett.log(e.message); }
                """);
            Assert.True(TestSink.Wait(() => _sink.Pages.Count == 1 && _sink.Logs.Count == 1));
            Assert.Contains("at most 1 Settings page", _sink.Logs.Single());
            var head = _sink.Pages.Single();
            Assert.Equal((PluginRuntime.PageId, "Timer", "\uE713"), (head.TabId, head.Title, head.Glyph));
            Assert.Empty(_sink.Tabs); // a page is not a Quick access tab

            var page = new QuickAccessTab(head, runtime);
            page.Shown(true);
            Assert.True(TestSink.Wait(() => _sink.PageRowSets.Count == 1));
            Assert.Empty(_sink.RowSets);
            page.SetRows(_sink.PageRowSets.Single());
            Assert.Equal("0", page.Rows![0].Text);

            page.Press("press");
            Assert.True(TestSink.Wait(() => _sink.PageRowSets.Count == 2));
            Assert.Equal("1", _sink.PageRowSets.Last()[0].Text);
            page.Shown(false);
            Assert.True(TestSink.Wait(() => _sink.Logs.Contains("hidden")));
        }

        [Fact]
        public void APageDoesntTakeATabsPlace()
        {
            Start("""
                scarlett.settings.addPage({ title: 'Settings', rows: [] });
                scarlett.quickAccess.addTab({ id: 'one', title: 'One', rows: [] });
                scarlett.quickAccess.addTab({ id: 'two', title: 'Two', rows: [] });
                scarlett.log('done');
                """, permissions: "[\"settings.page\", \"quickaccess.tab\"]");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal("done", _sink.Logs.Single());
            Assert.Equal(2, _sink.Tabs.Count);
        }

        // ── ≡ Options rows ───────────────────────────────────────────────────

        [Fact]
        public void RowsAreCheckedAndAtMostFour()
        {
            Start("""
                const add = (spec) => { try { scarlett.gameActions.add(spec); return 'ok'; } catch (e) { return e.message; } };
                const run = () => {};
                scarlett.log([
                  add({ id: 'pin', label: 'Pin', detail: 'Keep it first', sources: ['steam', 'gog'], onRun: run }),
                  add({ id: 'Pin!', label: 'Bad id', onRun: run }),
                  add({ id: 'pin', label: 'Twice', onRun: run }),
                  add({ id: 'store', label: 'Store', sources: ['itch'], onRun: run }),
                  add({ id: 'blank', label: '  ', onRun: run }),
                  add({ id: 'norun', label: 'No run' }),
                  add({ id: 'b', label: 'B', onRun: run }),
                  add({ id: 'c', label: 'C', onRun: run }),
                  add({ id: 'd', label: 'D', onRun: run }),
                  add({ id: 'e', label: 'E', onRun: run }),
                ].join('|'));
                """);
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            var results = _sink.Logs.Single().Split('|');
            Assert.Equal("ok", results[0]);
            Assert.Contains("id is 1 to 32", results[1]);
            Assert.Contains("already", results[2]);
            Assert.Contains("stores Scarlett knows", results[3]);
            Assert.Contains("label is 1 to 48", results[4]);
            Assert.Contains("onRun", results[5]);
            Assert.Equal(new[] { "ok", "ok", "ok" }, results[6..9]);
            Assert.Contains("at most 4", results[9]);

            var pin = _sink.Actions.First();
            Assert.Equal(("example.session-timer/pin", "Pin", "Keep it first"), (pin.Key, pin.Label, pin.Detail));
            Assert.True(pin.Applies("steam"));
            Assert.False(pin.Applies("epic"));
            Assert.True(_sink.Actions.Last().Applies("epic")); // no sources: every store
        }

        [Fact]
        public void ChoosingARowCallsOnRunWithTheGame()
        {
            var runtime = Start("scarlett.gameActions.add({ id: 'pin', label: 'Pin', onRun: (game) => scarlett.log('ran', game.title, game.id, game.source) });");
            Assert.True(TestSink.Wait(() => _sink.Actions.Count == 1));
            runtime.RunAction("pin", Info(_games[0]));
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal($"ran Hades {Id(0)} steam", _sink.Logs.Single());
        }

        [Fact]
        public void AnOnRunThatNeverEndsIsAStrikeAfterTheUiBudget()
        {
            var runtime = Start("scarlett.gameActions.add({ id: 'spin', label: 'Spin', onRun: () => { while (true) {} } });");
            Assert.True(TestSink.Wait(() => _sink.Actions.Count == 1));
            var started = DateTime.UtcNow;
            runtime.RunAction("spin", Info(_games[0]));
            Assert.True(TestSink.Wait(() => _sink.Problems == 1));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
            Assert.Contains("onRun", runtime.Account.LastError);
            Assert.Equal(1, runtime.Account.Count);
        }

        // ── Shelves and collections ──────────────────────────────────────────

        [Fact]
        public void AShelfGivesItsGamesOnceAddedWithUnknownAndBrokenIdsLeftOut()
        {
            var runtime = Start($$"""
                scarlett.home.addShelf({ id: 'mine', title: 'Mine', games: () => ['{{Id(1)}}', 'g-ffffffffffffffff', 'nope', '{{Id(1)}}', { id: '{{Id(0)}}' }] });
                try { scarlett.home.addShelf({ id: 'other', title: 'Other', games: [] }); } catch (e) { scarlett.log(e.message); }
                """);
            Assert.True(TestSink.Wait(() => _sink.ListSets.Count == 1 && _sink.Logs.Count == 1));
            Assert.Contains("at most one shelf", _sink.Logs.Single());
            var head = _sink.Lists.Single();
            Assert.Equal((PluginListKind.Shelf, "example.session-timer/mine", "Mine"), (head.Kind, head.Key, head.Title));
            var (kind, id, ids) = _sink.ListSets.Single();
            Assert.Equal((PluginListKind.Shelf, "mine"), (kind, id));
            // In the plugin's order, once each; an ID no game has is dropped quietly, one that isn't an ID is the last error.
            Assert.Equal(new[] { Id(1), Id(0) }, ids);
            Assert.Contains("Item 3 was left out", runtime.Account.LastError);
            Assert.Equal(0, runtime.Account.Count);
        }

        [Fact]
        public void AShelfShowsAtMost24Games()
        {
            var ids = PluginGameIds.Parse("[" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"g-{i:x16}\"")) + "]",
                PluginLimits.ShelfGames, "A shelf shows", out var problem);
            Assert.Equal(24, ids.Count);
            Assert.Equal("A shelf shows at most 24 games; the rest are left out.", problem);
        }

        [Fact]
        public void GameIdsAreGameInfosIds()
        {
            Assert.True(PluginGameIds.IsGameId(GameInfo.IdFor("steam:620")));
            Assert.False(PluginGameIds.IsGameId("g-0123456789ABCDEF"));
            Assert.False(PluginGameIds.IsGameId("g-0123"));
            Assert.False(PluginGameIds.IsGameId("steam:620"));
            Assert.Empty(PluginGameIds.Parse("{\"id\":\"g-0123456789abcdef\"}", 24, "A shelf shows", out var problem));
            Assert.StartsWith("games() returns an array", problem);
        }

        [Fact]
        public void CollectionsAreAtMostTwoAndRefreshPullsAgain()
        {
            var runtime = Start($$"""
                let ids = ['{{Id(2)}}'];
                const first = scarlett.library.addCollection({ id: 'first', title: 'First', games: () => ids });
                scarlett.library.addCollection({ id: 'second', title: 'Second', games: ['{{Id(0)}}'] });
                try { scarlett.library.addCollection({ id: 'third', title: 'Third', games: [] }); } catch (e) { scarlett.log(e.message); }
                scarlett.events.on('device.wake', () => { ids = ['{{Id(0)}}', '{{Id(2)}}']; first.refresh(); });
                """);
            Assert.True(TestSink.Wait(() => _sink.ListSets.Count == 2 && _sink.Logs.Count == 1 && _bus.HasSubscribers<DeviceWake>()));
            Assert.Contains("at most 2 collections", _sink.Logs.Single());
            Assert.Equal(new[] { "first", "second" }, _sink.Lists.Select(l => l.ListId));
            Assert.All(_sink.Lists, l => Assert.Equal(PluginListKind.Collection, l.Kind));

            _bus.Publish(new DeviceWake(false));
            Assert.True(TestSink.Wait(() => _sink.ListSets.Count == 3));
            Assert.Equal("first", _sink.ListSets.Last().Id);
            Assert.Equal(new[] { Id(0), Id(2) }, _sink.ListSets.Last().Ids);

            // The screen coming on asks again, in the background.
            runtime.ListShown(PluginListKind.Collection, "second");
            Assert.True(TestSink.Wait(() => _sink.ListSets.Count == 4));
            Assert.Equal("second", _sink.ListSets.Last().Id);
        }

        [Fact]
        public void AListHoldsTheLastIdsAndSaysWhenTheyChanged()
        {
            var list = new PluginGameList(new PluginListHead("example.plugin", PluginListKind.Shelf, "mine", "Mine"), new NoListCalls());
            Assert.Null(list.Ids);
            Assert.True(list.SetIds(new[] { "g-0000000000000001" }));
            Assert.False(list.SetIds(new[] { "g-0000000000000001" }));
            Assert.True(list.SetIds(Array.Empty<string>()));
            Assert.Equal(PluginLimits.ShelfGames, list.Head.MaxGames);
        }

        // ── Reading the library ──────────────────────────────────────────────

        [Fact]
        public void TheLibraryIsReadAsGameInfo()
        {
            Start($$"""
                const games = scarlett.library.games();
                const hades = scarlett.library.get('{{Id(0)}}');
                scarlett.log(games.length, games.map(g => g.title).join('+'), hades.playtime, hades.source, scarlett.library.get('g-ffffffffffffffff'));
                """, permissions: "[\"library.read\"]");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal("3 Hades+Celeste+Hollow Knight 3600 steam null", _sink.Logs.Single());
        }

        [Fact]
        public void TheSnapshotIsKeptUntilTheLibraryChanges()
        {
            int made = 0;
            var library = new PluginLibrary(() => { made++; return _games; }, _ => null, () => _version);
            var first = library.Current();
            Assert.Same(first, library.Current());
            Assert.Same(first.Json, first.Json);
            Assert.Equal(1, made);
            _version++;
            Assert.NotSame(first, library.Current());
            Assert.Equal(2, made);

            var snapshot = library.Current();
            Assert.True(snapshot.Has(Id(1)));
            Assert.False(snapshot.Has("g-ffffffffffffffff"));
            // Unknown IDs and hidden games are left out of what a shelf shows.
            var shown = snapshot.Resolve(new[] { Id(2), "g-ffffffffffffffff", Id(0) }, game => game.Name == "Hades");
            Assert.Equal(new[] { "Hollow Knight" }, shown.Select(g => g.Name));
            Assert.Empty(snapshot.Resolve(null));
        }

        // ── The contribution points ──────────────────────────────────────────

        private sealed class NoListCalls : IPluginListCalls
        {
            public void ListShown(PluginListKind kind, string listId) { }
        }

        private sealed class NoTabCalls : IPluginTabCalls
        {
            public void TabShown(string tabId, bool shown) { }
            public void TabAction(string tabId, string rowId) { }
            public void TabChange(string tabId, string rowId, object value) { }
        }

        private static PluginGameList List(string plugin, PluginListKind kind, string id, params string[] ids)
        {
            var list = new PluginGameList(new PluginListHead(plugin, kind, id, id + " title"), new NoListCalls());
            list.SetIds(ids);
            return list;
        }

        private IReadOnlyList<Game> Resolve(IReadOnlyList<string>? ids) => Library().Current().Resolve(ids);

        [Fact]
        public void AShelfJoinsHomesRowAfterTheGamesPlayedLast()
        {
            var registry = new ContributionRegistry();
            HomeShelves.Register(registry);
            var recent = new List<Game> { _games[0] };
            var home = new HomeViewModel(Array.Empty<Game>, () => recent, () => 10, () => QuickResumePlacement.Row, registry, _ => { }, _ => { }, _ => { }, () => { });

            Assert.True(PluginPoints.AddShelf(registry, List("example.plugin", PluginListKind.Shelf, "mine", Id(2), Id(1)), Resolve, place: 0));
            // A shelf with nothing in the library yet is left out.
            Assert.True(PluginPoints.AddShelf(registry, List("example.empty", PluginListKind.Shelf, "none"), Resolve, place: 1));
            home.Refresh();
            Assert.Equal(new[] { "Hades", "Hollow Knight", "Celeste" }, home.Games.Select(g => g.Name));
            var group = Assert.Single(home.ShelfGroups);
            Assert.Equal(new HomeRowGroup(1, 2, "mine title"), group);
            Assert.True(home.Grouped);

            // The tile picked stays on its game when the shelf lists it again, the copy nearest where it was.
            Assert.True(home.Run(HomeViewModel.Select, 2));
            home.Refresh();
            Assert.Equal(2, home.Index);

            Assert.Equal(2, registry.RemoveOwner("example.plugin") + registry.RemoveOwner("example.empty"));
            home.Refresh();
            Assert.Equal(new[] { "Hades" }, home.Games.Select(g => g.Name));
            Assert.Empty(home.ShelfGroups);
            Assert.False(home.Grouped);
        }

        [Fact]
        public void ACollectionGoesUnderGamesBeforeAppsAndListsInThePluginsOrder()
        {
            var registry = new ContributionRegistry();
            LibraryCollections.Register(registry, LibraryCollections.Point, () => LibraryCatalog.Build(_games, new List<Game>(), new Dictionary<GameSource, List<StoreItem>>()),
                Array.Empty<Game>, Array.Empty<Game>, _ => null, key => key);
            var model = new LibraryViewModel(registry, LibraryCollections.Point, () => LibraryCatalog.Build(_games, new List<Game>(), new Dictionary<GameSource, List<StoreItem>>()),
                Array.Empty<Game>, () => new List<(Game, AchievementGameSummary)>(), () => 0, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, () => { });
            var list = List("example.plugin", PluginListKind.Collection, "picks", Id(2), "g-ffffffffffffffff", Id(0));
            Assert.True(PluginPoints.AddCollection(registry, list, Resolve, place: 0));
            model.LayOut();
            Assert.Equal(new[] { "installed", "allGames", "emulated", "achievements", "example.plugin/picks", "apps", "downloads" }, model.Sections);
            Assert.False(model.IsBuiltIn("example.plugin/picks"));
            Assert.Equal("picks title", model.Collection("example.plugin/picks")!.Label());
            Assert.Equal(2, model.Count("example.plugin/picks"));

            Assert.True(model.Run(LibraryViewModel.SelectSection, model.Sections.ToList().IndexOf("example.plugin/picks")));
            Assert.False(model.HasSort);
            Assert.Equal(new[] { "Hollow Knight", "Hades" }, model.List().Tiles.Select(t => ((Game)t.Tag).Name));
            Assert.True(model.Run(LibraryViewModel.Search, "hol"));
            Assert.Equal(new[] { "Hollow Knight" }, model.List().Tiles.Select(t => ((Game)t.Tag).Name));

            registry.RemoveOwner("example.plugin");
            model.LayOut();
            Assert.DoesNotContain("example.plugin/picks", model.Sections);
        }

        [Fact]
        public void EverythingAPluginAddsGoesWithItAndNothingElse()
        {
            var registry = new ContributionRegistry();
            HomeShelves.Register(registry);
            var page = new QuickAccessTab(new PluginTabHead("example.plugin", PluginRuntime.PageId, "Page", PluginTabHead.DefaultGlyph, null), new NoTabCalls());
            Assert.True(PluginPoints.AddPage(registry, page, 0));
            Assert.False(PluginPoints.AddPage(registry, page, 0)); // one page a plugin
            Assert.Same(page, PluginPoints.Page(registry, "example.plugin"));
            PluginPoints.AddShelf(registry, List("example.plugin", PluginListKind.Shelf, "mine"), Resolve, 0);
            PluginPoints.AddCollection(registry, List("example.plugin", PluginListKind.Collection, "picks"), Resolve, 0);
            PluginPoints.AddCollection(registry, List("example.other", PluginListKind.Collection, "picks"), Resolve, 1);

            Assert.Equal(3, registry.RemoveOwner("example.plugin"));
            Assert.Null(PluginPoints.Page(registry, "example.plugin"));
            Assert.Equal(new[] { HomeShelves.QuickResumeDock, HomeShelves.QuickResumeStrip, HomeShelves.QuickResumeRow, HomeShelves.Recent },
                registry.All(HomeShelves.Point).Select(c => c.Id));
            Assert.Equal("example.other/picks", Assert.Single(registry.All(LibraryCollections.Point)).Id);
        }

        // ── The sample ───────────────────────────────────────────────────────

        [Fact]
        public void TheRecentlyPlayedSampleAddsOneOfEach()
        {
            _games[1].LastPlayed = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            _games[2].LastPlayed = DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds();
            string folder = Path.Combine(ThemeSchemaTests.RepoRoot(), "samples", "plugins", "recently-played");
            // What the sample does, not how fast: a loaded runner can starve the plugin's below-normal thread past the
            // 250 ms a UI callback has, which would be a strike and skip the refresh this waits for.
            var runtime = Start(File.ReadAllText(Path.Combine(folder, "main.js")), uiBudget: TimeSpan.FromSeconds(5));
            Assert.True(TestSink.Wait(() => _sink.Pages.Count == 1 && _sink.Actions.Count == 1 && _sink.ListSets.Count == 2));
            var shelf = _sink.ListSets.First(l => l.Kind == PluginListKind.Shelf);
            Assert.Equal(new[] { Id(1), Id(2) }, shelf.Ids); // played last first; Hades was never played
            Assert.Empty(_sink.ListSets.First(l => l.Kind == PluginListKind.Collection).Ids);

            // Pinning a game puts it first on the shelf and into the collection.
            runtime.RunAction(_sink.Actions.Single().ActionId, Info(_games[0]));
            Assert.True(TestSink.Wait(() => _sink.ListSets.Count >= 4));
            Assert.True(TestSink.Wait(() => _sink.ListSets.Any(l => l.Kind == PluginListKind.Collection && l.Ids.SequenceEqual(new[] { Id(0) }))));
            Assert.True(TestSink.Wait(() => _sink.ListSets.Any(l => l.Kind == PluginListKind.Shelf && l.Ids.FirstOrDefault() == Id(0))));
            Assert.Equal(0, runtime.Account.Count);
            Assert.Null(runtime.Account.LastError);
        }
    }
}
