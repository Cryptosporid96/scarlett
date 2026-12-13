using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Extensions;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Scarlett.Plugins
{
    /// <summary>
    /// Every plugin while Scarlett runs (docs/plugins.md, "The runtime"): the store, the running plugins, what they add on
    /// the session's registry (Quick access tabs, Settings pages, ≡ Options rows, Home shelves and Library collections,
    /// each owned by the plugin's ID), and the account of each (strikes, last error, time used). Made once with the
    /// session, so plugins and what they add outlive a live rebuild of the shell. Used on the UI thread; a plugin's own
    /// thread reaches it only through <see cref="IPluginSink"/>, whose calls are posted here.
    ///
    /// With no plugin on, it does nothing: the store isn't even opened until the start a few seconds after the shell is
    /// up (<see cref="StartSoon"/>), or Settings → Plugins asks for it.
    /// </summary>
    internal sealed class PluginHost : IPluginSink
    {
        /// <summary>How long after the shell is up the plugins that are on start: never on the way to the first frame.</summary>
        public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(3);

        private readonly ContributionRegistry _registry;
        private readonly DispatcherQueue _dispatcher;
        private readonly Func<Action<string, NoticeKind>?> _toast;
        private readonly Func<Action?> _closePanels;
        private readonly Lazy<PluginStore> _store = new(() => new PluginStore(Path.Combine(ActiveTheme.Root, "plugins")));
        private readonly Lazy<HttpClient> _http = new(PluginFetch.CreateClient);
        private readonly Dictionary<string, PluginRuntime> _running = new(StringComparer.Ordinal);
        // The account of a plugin no longer running, so Settings still shows why it stopped.
        private readonly Dictionary<string, PluginStrikes> _accounts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
        // The running plugins' shelves and collections, by kind and key, for their lists to find them.
        private readonly Dictionary<(PluginListKind Kind, string Key), PluginGameList> _lists = new();
        // The library as plugins read it, made with the first plugin that starts.
        private PluginLibrary? _library;
        private long _playVersion;
        private bool _startQueued, _closed;

        /// <param name="toast">The page's toast, null between pages.</param>
        /// <param name="closePanels">Closes the page's panels (a ≡ Options row was chosen), null between pages.</param>
        public PluginHost(ContributionRegistry registry, DispatcherQueue dispatcher, Func<Action<string, NoticeKind>?> toast, Func<Action?> closePanels)
        {
            _registry = registry;
            _dispatcher = dispatcher;
            _toast = toast;
            _closePanels = closePanels;
        }

        public PluginStore Store => _store.Value;

        /// <summary>Plugins run in this start: not in safe mode, which starts with them off without changing which are on.</summary>
        public static bool CanRun => !ActiveTheme.SafeMode;

        /// <summary>A plugin started or stopped, its account changed, or the store did: Settings shows it again. UI thread.</summary>
        public event Action? Changed;

        /// <summary>Plugin tabs came or went: an open menu builds its strip again. UI thread.</summary>
        public event Action? TabsChanged;

        /// <summary>A plugin's Home shelf came, went or lists other games: Home builds its row again. UI thread.</summary>
        public event Action? ShelvesChanged;

        /// <summary>A plugin's Library collection came, went or lists other games: the Library lays out again. UI thread.</summary>
        public event Action? CollectionsChanged;

        public bool IsRunning(string id) => _running.ContainsKey(id);

        /// <summary>A plugin's account: the running one's, or the last run's.</summary>
        public PluginStrikes? Account(string id) =>
            _running.TryGetValue(id, out var runtime) ? runtime.Account : _accounts.GetValueOrDefault(id);

        /// <summary>The plugin tabs that show here, in order, without those <paramref name="hidden"/> says the player hid.</summary>
        public IReadOnlyList<QuickAccessTab> Tabs(Surfaces.GameMenuWhere where, Func<string, bool>? hidden = null) =>
            QuickAccessTabs.In(_registry, where, hidden);

        /// <summary>Every plugin tab registered now, in order (QuickAccessTabs.All).</summary>
        public IReadOnlyList<QuickAccessTab> AllTabs() => QuickAccessTabs.All(_registry);

        /// <summary>The plugin's Settings page while it runs, or null.</summary>
        public QuickAccessTab? Page(string id) => PluginPoints.Page(_registry, id);

        /// <summary>
        /// Home or the Library came on screen: each running plugin's shelves or collections are asked for a fresh list in
        /// the background (the screen shows the last one meanwhile). Nothing happens with no plugin running.
        /// </summary>
        public void ShowLists(PluginListKind kind)
        {
            if (_lists.Count == 0) return;
            foreach (var list in _lists.Values)
                if (list.Head.Kind == kind) list.Shown();
        }

        /// <summary>The library as plugins read it: made once a plugin starts, never before.</summary>
        private PluginLibrary Library()
        {
            if (_library != null) return _library;
            // Time played changes no list LibraryService hands out, so it is counted here.
            PlayStats.Changed += () => System.Threading.Interlocked.Increment(ref _playVersion);
            return _library = new PluginLibrary(() => LibraryService.Games, PlayStats.SecondsPlayed,
                () => (LibraryService.Games, System.Threading.Interlocked.Read(ref _playVersion)));
        }

        /// <summary>The games with these IDs in the library now, in their order, hidden ones left out: what a shelf or collection shows.</summary>
        private IReadOnlyList<Game> Resolve(IReadOnlyList<string>? ids) =>
            ids == null || ids.Count == 0 ? Array.Empty<Game>() : Library().Current().Resolve(ids, LibraryService.IsHidden);

        /// <summary>A plugin's place among the installed plugins by ID: what it adds keeps its order whichever plugin started first.</summary>
        private int Place(string pluginId)
        {
            var ids = Store.Index.Plugins.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            return Math.Max(0, ids.IndexOf(pluginId));
        }

        // ── Starting and stopping ────────────────────────────────────────────

        /// <summary>
        /// Once, a few seconds after the shell is up (not in safe mode): the store is opened and tidied away from the UI
        /// thread, then each plugin that is on and approved starts.
        /// </summary>
        public void StartSoon()
        {
            if (_startQueued || !CanRun) return;
            _startQueued = true;
            var timer = _dispatcher.CreateTimer();
            timer.Interval = StartDelay;
            timer.IsRepeating = false;
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                List<string> ids;
                try
                {
                    ids = await Task.Run(() =>
                    {
                        Store.CleanUp();
                        return Store.List().Where(p => p.Runs).Select(p => p.Id).ToList();
                    });
                }
                catch (Exception e)
                {
                    DebugLogger.Log($"[Plugins] the store couldn't be read: {e.Message}");
                    return;
                }
                foreach (var id in ids) Start(id);
            };
            timer.Start();
        }

        /// <summary>
        /// Starts a plugin that is on and approved: its files are read and checked away from the UI thread, then its
        /// thread starts. Nothing happens in safe mode, or when it is running or loading already.
        /// </summary>
        public async void Start(string id)
        {
            if (!CanRun || _closed || _running.ContainsKey(id) || !_loading.Add(id)) return;
            PluginLoad? load = null;
            string? problem = null;
            try
            {
                load = await Task.Run(() => Store.Find(id) is { Runs: true } ? Store.Load(id, out problem) : null);
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
            finally
            {
                _loading.Remove(id);
            }
            // Turned off, removed or updated while it was read, or Scarlett is closing.
            if (load == null || _closed || Store.Find(id) is not { Runs: true } plugin || plugin.Current.Hash != load.Hash || _running.ContainsKey(id))
            {
                if (problem != null)
                {
                    DebugLogger.Log($"[Plugins] {id} not started: {problem}");
                    var account = new PluginStrikes();
                    account.Error(problem);
                    _accounts[id] = account;
                    Changed?.Invoke();
                }
                return;
            }
            var runtime = new PluginRuntime(load, new PluginStorage(Store.DataPath(id)), new PluginServices(HostEvents.Bus, _http.Value, this, Library()));
            _running[id] = runtime;
            _accounts.Remove(id);
            runtime.Start();
            DebugLogger.Log($"[Plugins] {id} {load.Manifest.Version} started");
            Changed?.Invoke();
        }

        /// <summary>
        /// Stops a running plugin and takes away everything it added (its tabs, page, ≡ Options rows, shelves and
        /// collections, by its ID as their owner); its account is kept for Settings.
        /// </summary>
        public void Stop(string id)
        {
            if (!_running.Remove(id, out var runtime)) return;
            runtime.Stop();
            _accounts[id] = runtime.Account;
            bool tabs = Owns(QuickAccessTabs.Point, id), shelves = Owns(HomeShelves.Point, id), collections = Owns(LibraryCollections.Point, id);
            foreach (var key in _lists.Keys.Where(k => k.Key.StartsWith(id + "/", StringComparison.Ordinal)).ToList()) _lists.Remove(key);
            _registry.RemoveOwner(id);
            if (tabs) TabsChanged?.Invoke();
            if (shelves) ShelvesChanged?.Invoke();
            if (collections) CollectionsChanged?.Invoke();
            DebugLogger.Log($"[Plugins] {id} stopped");
            Changed?.Invoke();
        }

        private bool Owns<TValue, TContext>(ContributionPoint<TValue, TContext> point, string id) => _registry.All(point).Any(c => c.Owner == id);

        /// <summary>Scarlett is closing: every plugin stops, and none starts again.</summary>
        public void StopAll()
        {
            _closed = true;
            foreach (var id in _running.Keys.ToList()) Stop(id);
        }

        // ── What Settings changes ────────────────────────────────────────────

        /// <summary>The player approved the plugin as shown for <paramref name="hash"/>: it is on, and starts.</summary>
        public StoreResult Approve(string id, string hash)
        {
            var result = Store.Approve(id, hash);
            if (result == StoreResult.Done)
            {
                Changed?.Invoke();
                Start(id);
            }
            return result;
        }

        /// <summary>The player turned the plugin off.</summary>
        public StoreResult Disable(string id)
        {
            Stop(id);
            var result = Store.Disable(id);
            Changed?.Invoke();
            return result;
        }

        public StoreResult RollBack(string id)
        {
            Stop(id);
            var result = Store.RollBack(id);
            Changed?.Invoke();
            Start(id);
            return result;
        }

        public StoreResult Remove(string id)
        {
            Stop(id);
            var result = Store.Remove(id);
            _accounts.Remove(id);
            Changed?.Invoke();
            return result;
        }

        /// <summary>
        /// Installs a checked archive away from the UI thread. A running plugin being updated stops first: a new version
        /// needs approving before it runs. The version kept before this one keeps its approval, so going back to it by
        /// importing it again starts it at once when the plugin is on (Start does nothing for one that can't run).
        /// </summary>
        public async Task<StoreResult> InstallAsync(PluginImportPlan plan)
        {
            string? id = plan.Manifest?.Id;
            if (id != null) Stop(id);
            var result = await Task.Run(() => Store.Install(plan));
            Changed?.Invoke();
            if (result == StoreResult.Done && id != null) Start(id);
            return result;
        }

        // ── What a running plugin tells Scarlett (on its own thread) ─────────

        void IPluginSink.Log(string pluginId, string line) => DebugLogger.Log($"[Plugin {pluginId}] {line}");

        void IPluginSink.Toast(string pluginId, string text) => _dispatcher.TryEnqueue(() =>
        {
            if (!_running.TryGetValue(pluginId, out var runtime)) return;
            // Named, so the player knows a plugin said it and which.
            _toast()?.Invoke($"{runtime.Manifest.Name}: {text}", NoticeKind.Info);
        });

        /// <summary>Whether this runtime is still the plugin's running one (not stopped, nor replaced by a later start).</summary>
        private bool Current(PluginRuntime runtime) => _running.TryGetValue(runtime.Id, out var current) && current == runtime;

        void IPluginSink.TabAdded(PluginRuntime runtime, PluginTabHead head) => _dispatcher.TryEnqueue(() =>
        {
            if (!Current(runtime)) return;
            // The plugin's place by ID: its tabs keep their place whichever plugin started first.
            if (_registry.Add(QuickAccessTabs.Point, head.Key, new QuickAccessTab(head, runtime), Place(head.PluginId) * 10, owner: head.PluginId))
                TabsChanged?.Invoke();
        });

        void IPluginSink.PageAdded(PluginRuntime runtime, PluginTabHead head) => _dispatcher.TryEnqueue(() =>
        {
            // Settings shows the plugin's entry again, with Open settings.
            if (Current(runtime) && PluginPoints.AddPage(_registry, new QuickAccessTab(head, runtime), Place(head.PluginId))) Changed?.Invoke();
        });

        void IPluginSink.Rows(string pluginId, string tabId, IReadOnlyList<PluginRow> rows) => _dispatcher.TryEnqueue(() =>
        {
            if (!_running.ContainsKey(pluginId)) return;
            var held = tabId == PluginRuntime.PageId ? PluginPoints.Page(_registry, pluginId)
                : _registry.Find(QuickAccessTabs.Point, pluginId + "/" + tabId)?.Value;
            held?.SetRows(rows);
        });

        void IPluginSink.ActionAdded(PluginRuntime runtime, PluginActionHead head) => _dispatcher.TryEnqueue(() =>
        {
            if (Current(runtime)) AddGameAction(runtime, head);
        });

        void IPluginSink.ListAdded(PluginRuntime runtime, PluginListHead head) => _dispatcher.TryEnqueue(() =>
        {
            if (!Current(runtime)) return;
            var list = new PluginGameList(head, runtime);
            int place = Place(head.PluginId);
            if (head.Kind == PluginListKind.Shelf)
            {
                if (!PluginPoints.AddShelf(_registry, list, Resolve, place)) return;
                _lists[(head.Kind, head.Key)] = list;
            }
            else
            {
                if (!PluginPoints.AddCollection(_registry, list, Resolve, place)) return;
                _lists[(head.Kind, head.Key)] = list;
            }
            // Nothing shows until its first list comes (an empty shelf or collection isn't drawn as a shelf), but the
            // Library's rail names a collection at once.
            if (head.Kind == PluginListKind.Collection) CollectionsChanged?.Invoke();
        });

        void IPluginSink.ListIds(string pluginId, PluginListKind kind, string listId, IReadOnlyList<string> ids) => _dispatcher.TryEnqueue(() =>
        {
            if (!_running.ContainsKey(pluginId) || !_lists.TryGetValue((kind, pluginId + "/" + listId), out var list) || !list.SetIds(ids)) return;
            if (kind == PluginListKind.Shelf) ShelvesChanged?.Invoke();
            else CollectionsChanged?.Invoke();
        });

        // ── ≡ Options rows ───────────────────────────────────────────────────

        /// <summary>
        /// A plugin's row in ≡ Options (game.action): after Scarlett's own, under a heading with the plugin's name (added
        /// with its first row, shown while any of its rows is), for a library game from one of the row's stores. Opening
        /// ≡ Options builds the row from what the plugin gave when it added it: the plugin is called only when the row is
        /// chosen, and the panels close then.
        /// </summary>
        private void AddGameAction(PluginRuntime runtime, PluginActionHead head)
        {
            string pluginId = head.PluginId, heading = "plugin:" + pluginId;
            int order = PluginPoints.GameActionsOrder + Place(pluginId) * 10;
            if (_registry.Find(ShellContributions.GameActions, heading) == null)
                _registry.Add(ShellContributions.GameActions, heading, new GameAction(_ => PadRow.Section(runtime.Manifest.Name)), order,
                    target => _registry.All(ShellContributions.GameActions).Any(c => c.Owner == pluginId && c.Id != heading && c.IsVisible(target)),
                    owner: pluginId);
            _registry.Add(ShellContributions.GameActions, head.Key, new GameAction(target =>
            {
                var game = target.Game!;
                return new PadRow
                {
                    Label = head.Label, Detail = head.Detail, Glyph = PluginTabHead.DefaultGlyph,
                    Invoke = () =>
                    {
                        // ≡ Options stays open in a theme preview, and the plugin isn't called (docs/theme-packages.md, section 4).
                        if (ThemePreview.Holds(PreviewGate.PluginAction)) return;
                        var info = GameInfo.From(game, PlayStats.SecondsPlayed(game));
                        _closePanels()?.Invoke();
                        runtime.RunAction(head.ActionId, info);
                    },
                };
            }), order + 1, target => target.Game is { IsApp: false } g && head.Applies(GameInfo.SourceName(g.Source)), owner: pluginId);
        }

        void IPluginSink.Problem(PluginRuntime runtime, bool turnOff) => _dispatcher.TryEnqueue(() =>
        {
            if (!_running.TryGetValue(runtime.Id, out var current) || current != runtime) return;
            if (turnOff)
            {
                Stop(runtime.Id);
                Store.Disable(runtime.Id, PluginOffReason.Limits);
                DebugLogger.Log($"[Plugins] {runtime.Id} turned off after {PluginLimits.Strikes} strikes");
                _toast()?.Invoke(L10n.Format("PluginTurnedOff0", runtime.Manifest.Name), NoticeKind.Error);
            }
            Changed?.Invoke();
        });
    }
}
