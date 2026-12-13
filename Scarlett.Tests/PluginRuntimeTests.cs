using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Plugins;
using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What a runtime told Scarlett, noted as it happened, with a way to wait for it.</summary>
    internal sealed class TestSink : IPluginSink
    {
        public readonly ConcurrentQueue<string> Logs = new(), Toasts = new();
        public readonly ConcurrentQueue<PluginTabHead> Tabs = new();
        public readonly ConcurrentQueue<IReadOnlyList<PluginRow>> RowSets = new(), PageRowSets = new();
        public readonly ConcurrentQueue<PluginTabHead> Pages = new();
        public readonly ConcurrentQueue<PluginActionHead> Actions = new();
        public readonly ConcurrentQueue<PluginListHead> Lists = new();
        public readonly ConcurrentQueue<(PluginListKind Kind, string Id, IReadOnlyList<string> Ids)> ListSets = new();
        public int Problems, TurnedOff;

        public void Log(string pluginId, string line) => Logs.Enqueue(line);

        public void Toast(string pluginId, string text) => Toasts.Enqueue(text);

        public void TabAdded(PluginRuntime runtime, PluginTabHead head) => Tabs.Enqueue(head);

        public void PageAdded(PluginRuntime runtime, PluginTabHead head) => Pages.Enqueue(head);

        public void Rows(string pluginId, string tabId, IReadOnlyList<PluginRow> rows) =>
            (tabId == PluginRuntime.PageId ? PageRowSets : RowSets).Enqueue(rows);

        public void ActionAdded(PluginRuntime runtime, PluginActionHead head) => Actions.Enqueue(head);

        public void ListAdded(PluginRuntime runtime, PluginListHead head) => Lists.Enqueue(head);

        public void ListIds(string pluginId, PluginListKind kind, string listId, IReadOnlyList<string> ids) => ListSets.Enqueue((kind, listId, ids));

        public void Problem(PluginRuntime runtime, bool turnOff)
        {
            Interlocked.Increment(ref Problems);
            if (turnOff) Interlocked.Increment(ref TurnedOff);
        }

        /// <summary>Waits until <paramref name="done"/> holds, at most ten seconds.</summary>
        public static bool Wait(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done())
            {
                if (DateTime.UtcNow > until) return false;
                Thread.Sleep(10);
            }
            return true;
        }
    }

    public sealed class PluginRuntimeTests : IDisposable
    {
        private readonly string _data = Path.Combine(Path.GetTempPath(), "scarlett-plugin-data-" + Guid.NewGuid().ToString("N") + ".json");
        private readonly List<PluginRuntime> _started = new();
        private readonly EventBus _bus = new();
        private readonly TestSink _sink = new();

        public void Dispose()
        {
            foreach (var runtime in _started)
            {
                runtime.Stop();
                runtime.Join(TimeSpan.FromSeconds(5));
            }
            if (File.Exists(_data)) File.Delete(_data);
        }

        private PluginRuntime Start(string script, string permissions = "[\"quickaccess.tab\", \"library.read\"]")
        {
            var files = new MemoryPackageFiles(new Dictionary<string, string>
            {
                ["manifest.json"] = PluginPackageTests.Manifest(permissions: permissions),
                ["main.js"] = script,
            });
            var manifest = PluginManifest.Parse(Encoding.UTF8.GetBytes(PluginPackageTests.Manifest(permissions: permissions)), new List<LayoutProblem>())!;
            var runtime = new PluginRuntime(new PluginLoad(manifest, script, new string('a', 64), files), new PluginStorage(_data),
                new PluginServices(_bus, new HttpClient(), _sink));
            _started.Add(runtime);
            runtime.Start();
            return runtime;
        }

        [Fact]
        public void TheScriptRunsWithTheApi()
        {
            Start("scarlett.log('api', scarlett.apiVersion, { a: 1 }); scarlett.ui.toast('hi');");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1 && _sink.Toasts.Count == 1));
            Assert.Equal("api 1 {\"a\":1}", _sink.Logs.Single());
            Assert.Equal("hi", _sink.Toasts.Single());
        }

        [Fact]
        public void TheEngineHasNoWayOutButScarlett()
        {
            Start("""
                const seen = [];
                for (const name of ['require', 'System', 'importNamespace', 'process', 'fetch', 'XMLHttpRequest']) seen.push(typeof globalThis[name]);
                try { eval('1'); seen.push('eval ran'); } catch (e) { seen.push('no eval'); }
                try { new Function('return 1')(); seen.push('Function ran'); } catch (e) { seen.push('no Function'); }
                try { scarlett.log = null; } catch (e) { seen.push('frozen'); }
                scarlett.log(seen.join(','));
                """);
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal("undefined,undefined,undefined,undefined,undefined,undefined,no eval,no Function,frozen", _sink.Logs.Single());
        }

        [Fact]
        public void ARowsCallThatNeverEndsIsAStrikeAfterItsBudget()
        {
            // A UI callback's budget, not the 10 s of other work: the test doesn't wait long.
            var runtime = Start("scarlett.quickAccess.addTab({ id: 'spin', title: 'Spin', rows: () => { while (true) {} } });");
            Assert.True(TestSink.Wait(() => _sink.Tabs.Count == 1));
            var started = DateTime.UtcNow;
            runtime.TabShown("spin", true);
            Assert.True(TestSink.Wait(() => _sink.Problems == 1));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
            Assert.Equal(1, runtime.Account.Count);
            Assert.Contains("Took too long in rows()", runtime.Account.LastError);
            Assert.Equal(0, _sink.TurnedOff);
            Assert.Empty(_sink.RowSets);
        }

        [Fact]
        public void ARegularExpressionPastItsLimitIsAStrikeAndThePluginGoesOn()
        {
            // Catastrophic backtracking: the expression's own limit (250 ms) ends it, past the script's try, and Scarlett
            // counts it as a call that took too long. The plugin's thread is still there for its next call.
            var runtime = Start("""
                let first = true;
                scarlett.quickAccess.addTab({ id: 'slow', title: 'Slow', rows: () => {
                  if (first) {
                    first = false;
                    try { /^(a+)+$/.test('a'.repeat(40) + '!'); } catch (e) { scarlett.log('caught'); }
                  }
                  return [{ type: 'heading', text: 'Fine' }];
                } });
                """);
            Assert.True(TestSink.Wait(() => _sink.Tabs.Count == 1));
            runtime.TabShown("slow", true);
            Assert.True(TestSink.Wait(() => _sink.Problems == 1));
            Assert.Equal(1, runtime.Account.Count);
            Assert.Contains("Took too long in rows()", runtime.Account.LastError);
            Assert.Empty(_sink.Logs);

            runtime.TabShown("slow", false);
            runtime.TabShown("slow", true);
            Assert.True(TestSink.Wait(() => !_sink.RowSets.IsEmpty));
            Assert.Equal(1, runtime.Account.Count);
        }

        [Fact]
        public void RecursionWithoutEndIsAStrike()
        {
            var runtime = Start("function f(n) { return f(n + 1) + 1; } f(0);");
            Assert.True(TestSink.Wait(() => _sink.Problems == 1));
            Assert.Contains("Nested calls too deeply", runtime.Account.LastError);
        }

        [Fact]
        public void AnErrorIsNotedButIsntAStrike()
        {
            var runtime = Start("scarlett.log('before'); null.boom;");
            Assert.True(TestSink.Wait(() => _sink.Problems == 1));
            Assert.Equal(0, runtime.Account.Count);
            Assert.Contains("main.js", runtime.Account.LastError);
        }

        [Fact]
        public void TheThirdStrikeTurnsThePluginOff()
        {
            var account = new PluginStrikes();
            Assert.False(account.Strike(PluginLimit.Time, "a timer"));
            Assert.False(account.Strike(PluginLimit.Memory, "a timer"));
            Assert.True(account.Strike(PluginLimit.Statements, "a timer"));
            Assert.Contains("strike 3 of 3", account.LastError);
        }

        [Fact]
        public void StoredDataPersistsAndHasACap()
        {
            var runtime = Start("""
                scarlett.storage.set('minutes', 45);
                scarlett.storage.set('notes', { a: [1, 2] });
                let refused = false;
                try { scarlett.storage.set('big', 'x'.repeat(300 * 1024)); } catch (e) { refused = true; }
                scarlett.log(refused, scarlett.storage.get('minutes'), scarlett.storage.keys().join('+'));
                """);
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal("true 45 minutes+notes", _sink.Logs.Single());
            runtime.Stop();
            Assert.True(runtime.Join(TimeSpan.FromSeconds(5)));

            var again = new PluginStorage(_data);
            Assert.Equal("45", again.Get("minutes"));
            Assert.Equal("{\"a\":[1,2]}", again.Get("notes"));
        }

        [Fact]
        public void StorageRefusesWhatWouldPassItsCap()
        {
            var storage = new PluginStorage(_data);
            Assert.Null(storage.Set("a", "\"" + new string('x', 200 * 1024) + "\""));
            Assert.NotNull(storage.Set("b", "\"" + new string('x', 100 * 1024) + "\""));
            Assert.Null(storage.Get("b"));
            Assert.NotNull(storage.Set("", "1"));
            storage.Remove("a");
            Assert.Null(storage.Set("b", "\"" + new string('x', 100 * 1024) + "\""));
        }

        [Fact]
        public void GameEventsNeedLibraryRead()
        {
            Start("""
                try { scarlett.events.on('game.started', () => {}); scarlett.log('listening'); } catch (e) { scarlett.log('refused'); }
                scarlett.events.on('device.wake', (p) => scarlett.log('woke', p.slept));
                """, permissions: "[\"quickaccess.tab\"]");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1 && _bus.HasSubscribers<DeviceWake>()));
            Assert.Equal("refused", _sink.Logs.Single());
            _bus.Publish(new DeviceWake(true));
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 2));
            Assert.Equal("woke true", _sink.Logs.Last());
        }

        [Fact]
        public void AGameEventCarriesTheGame()
        {
            Start("scarlett.events.on('game.started', (p) => scarlett.log(p.game.title, p.game.id, p.game.playtime));");
            Assert.True(TestSink.Wait(() => _bus.HasSubscribers<GameStarted>()));
            _bus.Publish(new GameStarted(new GameInfo("g-0123456789abcdef", "Hades", "steam", true, null, TimeSpan.FromMinutes(2), GameArtwork.None)));
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Equal("Hades g-0123456789abcdef 120", _sink.Logs.Single());
        }

        [Fact]
        public void StoppingReleasesTheListeners()
        {
            var runtime = Start("scarlett.events.on('device.sleep', () => {});");
            Assert.True(TestSink.Wait(() => _bus.HasSubscribers<DeviceSleep>()));
            runtime.Stop();
            Assert.False(_bus.HasSubscribers<DeviceSleep>());
            Assert.True(runtime.Join(TimeSpan.FromSeconds(5)));
        }

        [Fact]
        public void AFetchToAnUnlistedSiteIsRejected()
        {
            Start("scarlett.fetch('https://example.com/').then(() => scarlett.log('fetched'), (e) => scarlett.log('rejected', e.message));");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.StartsWith("rejected example.com isn't one of the sites", _sink.Logs.Single());
        }

        [Fact]
        public void ATabGivesItsRowsWhenShownAndHearsChanges()
        {
            var runtime = Start("""
                let on = false;
                scarlett.quickAccess.addTab({
                  id: 'session', title: 'Session', icon: '',
                  rows: () => [{ type: 'heading', text: 'Now' }, { type: 'toggle', id: 'remind', label: 'Remind me', value: on }],
                  onChange: (id, value) => { on = value; },
                });
                """);
            Assert.True(TestSink.Wait(() => _sink.Tabs.Count == 1));
            var head = _sink.Tabs.Single();
            Assert.Equal(("example.session-timer/session", "Session", ""), (head.Key, head.Title, head.Glyph));

            var tab = new QuickAccessTab(head, runtime);
            tab.Shown(true);
            Assert.True(TestSink.Wait(() => _sink.RowSets.Count == 1));
            tab.SetRows(_sink.RowSets.Single());
            Assert.False(tab.Rows![1].IsOn);

            tab.Change("remind", 1);
            Assert.True(tab.Rows[1].IsOn); // drawn at once
            Assert.True(TestSink.Wait(() => _sink.RowSets.Count == 2));
            Assert.True(_sink.RowSets.Last()[1].IsOn); // and the plugin agreed
        }

        [Fact]
        public void TheSamplePluginCountsTheSessionAndSavesItsReminder()
        {
            string script = File.ReadAllText(Path.Combine(ThemeSchemaTests.RepoRoot(), "samples", "plugins", "session-timer", "main.js"));
            Start(script);
            Assert.True(TestSink.Wait(() => _sink.Tabs.Count == 1 && _bus.HasSubscribers<GameStarted>()));
            var tab = new QuickAccessTab(_sink.Tabs.Single(), _started.Single());
            _bus.Publish(new GameStarted(new GameInfo("g-0123456789abcdef", "Hades", "steam", true, null, null, GameArtwork.None)));
            tab.Shown(true);
            Assert.True(TestSink.Wait(() => _sink.RowSets.Any(rows => rows.Any(r => r.Text == "Hades"))));
            var rows = _sink.RowSets.Last();
            tab.SetRows(rows);
            Assert.Equal(new[] { PluginRowType.Heading, PluginRowType.Value, PluginRowType.Value, PluginRowType.Button, PluginRowType.Heading,
                PluginRowType.Toggle, PluginRowType.Slider }, rows.Select(r => r.Type));
            Assert.Equal(60, rows.Single(r => r.Id == "minutes").Number);

            int sets = _sink.RowSets.Count;
            tab.Change("minutes", 90);
            Assert.True(TestSink.Wait(() => _sink.RowSets.Count > sets && _sink.RowSets.Last().Single(r => r.Id == "minutes").Number == 90));
            tab.Shown(false);
            Assert.Equal("90", new PluginStorage(_data).Get("minutes"));
        }

        [Fact]
        public void ATabNeedsItsPermission()
        {
            Start("try { scarlett.quickAccess.addTab({ id: 'x', title: 'X', rows: [] }); } catch (e) { scarlett.log(e.message); }", permissions: "[]");
            Assert.True(TestSink.Wait(() => _sink.Logs.Count == 1));
            Assert.Contains("quickaccess.tab", _sink.Logs.Single());
            Assert.Empty(_sink.Tabs);
        }

        // ── Rows ─────────────────────────────────────────────────────────────

        [Fact]
        public void RowsAreCheckedOneByOne()
        {
            var rows = PluginRows.Parse("""
                [
                  { "type": "heading", "text": "Session" },
                  { "type": "value", "label": "Played", "value": "12 min" },
                  { "type": "slider", "id": "after", "label": "Remind after", "min": 15, "max": 180, "step": 15, "value": 50, "unit": "min" },
                  { "type": "choice", "id": "how", "label": "How", "options": ["Toast", "Nothing"], "value": 7 },
                  { "type": "button", "id": "reset", "label": "Start again" },
                  { "type": "toggle", "label": "No id" },
                  { "type": "button", "id": "reset", "label": "Same id" },
                  { "type": "video", "id": "v" }
                ]
                """, out var problem);
            Assert.Equal(new[] { PluginRowType.Heading, PluginRowType.Value, PluginRowType.Slider, PluginRowType.Choice, PluginRowType.Button },
                rows.Select(r => r.Type));
            Assert.Equal(45, rows[2].Number); // snapped to its steps
            Assert.Equal(1, rows[3].Number);   // within its options
            Assert.Equal("Row 5 was left out: a toggle row needs an \"id\" of 1 to 32 letters, digits, - and _.", problem);
        }

        [Fact]
        public void RowsThatArentAnArrayAreNone()
        {
            Assert.Empty(PluginRows.Parse("{\"type\":\"text\"}", out var problem));
            Assert.NotNull(problem);
        }

        [Fact]
        public void AValueChangeKeepsTheShape()
        {
            var a = PluginRows.Parse("""[{ "type": "value", "label": "Played", "value": "1 min" }, { "type": "toggle", "id": "t", "label": "T", "value": false }]""", out _);
            var b = PluginRows.Parse("""[{ "type": "value", "label": "Played", "value": "2 min" }, { "type": "toggle", "id": "t", "label": "T", "value": true }]""", out _);
            var c = PluginRows.Parse("""[{ "type": "value", "label": "Played", "value": "2 min" }]""", out _);
            Assert.True(PluginRows.SameShape(a, b));
            Assert.False(PluginRows.SameShape(a, c));
        }

        [Fact]
        public void LongTextIsCut()
        {
            var rows = PluginRows.Parse($$"""[{ "type": "heading", "text": "{{new string('a', 500)}}" }]""", out _);
            Assert.Equal(PluginRows.MaxText + 1, rows[0].Text!.Length);
        }

        // ── Refresh and the tab point ────────────────────────────────────────

        [Fact]
        public void RefreshesAreMergedWithinTheGap()
        {
            var gate = new RefreshGate();
            var t = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(TimeSpan.Zero, gate.Ask(t));
            gate.Pulled(t);
            Assert.Equal(TimeSpan.FromMilliseconds(150), gate.Ask(t.AddMilliseconds(100)));
            Assert.Null(gate.Ask(t.AddMilliseconds(120)));
            gate.Pulled(t.AddMilliseconds(250));
            Assert.Equal(TimeSpan.Zero, gate.Ask(t.AddMilliseconds(600)));
        }

        private sealed class NoCalls : IPluginTabCalls
        {
            public void TabShown(string tabId, bool shown) { }
            public void TabAction(string tabId, string rowId) { }
            public void TabChange(string tabId, string rowId, object value) { }
        }

        private static QuickAccessTab Tab(string plugin, string tab) => new(new PluginTabHead(plugin, tab, tab, PluginTabHead.DefaultGlyph, null), new NoCalls());

        [Fact]
        public void PluginTabsComeInTheirOrderAndGoWithTheirPlugin()
        {
            var registry = new ContributionRegistry();
            var where = new GameMenuWhere(GameMenuViewModel.QuickContext, true);
            void Add(QuickAccessTab tab, int order) => registry.Add(QuickAccessTabs.Point, tab.Key, tab, order, owner: tab.Head.PluginId);
            Add(Tab("example.zeta", "z"), 20);
            Add(Tab("example.alpha", "a1"), 10);
            Add(Tab("example.alpha", "a2"), 10);
            Assert.Equal(new[] { "example.alpha/a1", "example.alpha/a2", "example.zeta/z" }, QuickAccessTabs.In(registry, where).Select(t => t.Key));

            registry.RemoveOwner("example.alpha");
            Assert.Equal(new[] { "example.zeta/z" }, QuickAccessTabs.In(registry, where).Select(t => t.Key));

            for (int i = 0; i < 9; i++) Add(Tab("example.many", "t" + i), 30);
            Assert.Equal(QuickAccessTabs.MaxShown, QuickAccessTabs.In(registry, where).Count);
        }

        [Fact]
        public void HiddenPluginTabsDontCountAgainstTheCap()
        {
            var registry = new ContributionRegistry();
            var where = new GameMenuWhere(GameMenuViewModel.QuickContext, true);
            for (int i = 0; i < 8; i++) registry.Add(QuickAccessTabs.Point, "example.many/t" + i, Tab("example.many", "t" + i), 10, owner: "example.many");
            var hidden = new HashSet<string> { "example.many/t0", "example.many/t2" };
            Assert.Equal(new[] { "example.many/t1", "example.many/t3", "example.many/t4", "example.many/t5", "example.many/t6", "example.many/t7" },
                QuickAccessTabs.In(registry, where, hidden.Contains).Select(t => t.Key));
            // Every tab registered, hidden or not, for Settings' Arrange tabs page.
            Assert.Equal(8, QuickAccessTabs.All(registry).Count);
        }
    }
}
