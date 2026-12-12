using Microsoft.UI.Dispatching;
using Scarlett.Extensions;
using Scarlett.HostApi;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Scarlett.Plugins
{
    /// <summary>
    /// Every plugin while Scarlett runs (docs/plugins.md, "The runtime"): the store, the running plugins, their Quick
    /// access tabs on the session's registry, and the account of each (strikes, last error, time used). Made once with
    /// the session, so plugins and their tabs outlive a live rebuild of the shell. Used on the UI thread; a plugin's own
    /// thread reaches it only through <see cref="IPluginSink"/>, whose calls are posted here.
    ///
    /// With no plugin on, it does nothing: the store isn't even opened until the start a few seconds after the shell is
    /// up (<see cref="StartSoon"/>), or Settings → Extensions asks for it.
    /// </summary>
    internal sealed class PluginHost : IPluginSink
    {
        /// <summary>How long after the shell is up the plugins that are on start: never on the way to the first frame.</summary>
        public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(3);

        private readonly ContributionRegistry _registry;
        private readonly DispatcherQueue _dispatcher;
        private readonly Func<Action<string, NoticeKind>?> _toast;
        private readonly Lazy<PluginStore> _store = new(() => new PluginStore(Path.Combine(ActiveTheme.Root, "plugins")));
        private readonly Lazy<HttpClient> _http = new(PluginFetch.CreateClient);
        private readonly Dictionary<string, PluginRuntime> _running = new(StringComparer.Ordinal);
        // The account of a plugin no longer running, so Settings still shows why it stopped.
        private readonly Dictionary<string, PluginStrikes> _accounts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
        private bool _startQueued, _closed;

        /// <param name="toast">The page's toast, null between pages.</param>
        public PluginHost(ContributionRegistry registry, DispatcherQueue dispatcher, Func<Action<string, NoticeKind>?> toast)
        {
            _registry = registry;
            _dispatcher = dispatcher;
            _toast = toast;
        }

        public PluginStore Store => _store.Value;

        /// <summary>Plugins run in this start: not in safe mode, which starts with them off without changing which are on.</summary>
        public static bool CanRun => !ActiveTheme.SafeMode;

        /// <summary>A plugin started or stopped, its account changed, or the store did: Settings shows it again. UI thread.</summary>
        public event Action? Changed;

        /// <summary>Plugin tabs came or went: an open menu builds its strip again. UI thread.</summary>
        public event Action? TabsChanged;

        public bool IsRunning(string id) => _running.ContainsKey(id);

        /// <summary>A plugin's account: the running one's, or the last run's.</summary>
        public PluginStrikes? Account(string id) =>
            _running.TryGetValue(id, out var runtime) ? runtime.Account : _accounts.GetValueOrDefault(id);

        /// <summary>The plugin tabs that show here, in order, without those <paramref name="hidden"/> says the player hid.</summary>
        public IReadOnlyList<QuickAccessTab> Tabs(Surfaces.GameMenuWhere where, Func<string, bool>? hidden = null) =>
            QuickAccessTabs.In(_registry, where, hidden);

        /// <summary>Every plugin tab registered now, in order (QuickAccessTabs.All).</summary>
        public IReadOnlyList<QuickAccessTab> AllTabs() => QuickAccessTabs.All(_registry);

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
            var runtime = new PluginRuntime(load, new PluginStorage(Store.DataPath(id)), new PluginServices(HostEvents.Bus, _http.Value, this));
            _running[id] = runtime;
            _accounts.Remove(id);
            runtime.Start();
            DebugLogger.Log($"[Plugins] {id} {load.Manifest.Version} started");
            Changed?.Invoke();
        }

        /// <summary>Stops a running plugin and takes its tabs away; its account is kept for Settings.</summary>
        public void Stop(string id)
        {
            if (!_running.Remove(id, out var runtime)) return;
            runtime.Stop();
            _accounts[id] = runtime.Account;
            if (_registry.RemoveOwner(id) > 0) TabsChanged?.Invoke();
            DebugLogger.Log($"[Plugins] {id} stopped");
            Changed?.Invoke();
        }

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
        /// Installs a checked archive away from the UI thread. A running plugin being updated stops first: the new version
        /// needs approving before it runs.
        /// </summary>
        public async Task<StoreResult> InstallAsync(PluginImportPlan plan)
        {
            if (plan.Manifest?.Id is { } id) Stop(id);
            var result = await Task.Run(() => Store.Install(plan));
            Changed?.Invoke();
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

        void IPluginSink.TabAdded(PluginRuntime runtime, PluginTabHead head) => _dispatcher.TryEnqueue(() =>
        {
            if (!_running.TryGetValue(head.PluginId, out var current) || current != runtime) return;
            // The plugin's place by ID: its tabs keep their place whichever plugin started first.
            var ids = Store.Index.Plugins.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            int order = Math.Max(0, ids.IndexOf(head.PluginId)) * 10;
            if (_registry.Add(QuickAccessTabs.Point, head.Key, new QuickAccessTab(head, runtime), order, owner: head.PluginId))
                TabsChanged?.Invoke();
        });

        void IPluginSink.Rows(string pluginId, string tabId, IReadOnlyList<PluginRow> rows) => _dispatcher.TryEnqueue(() =>
        {
            if (_running.ContainsKey(pluginId) && _registry.Find(QuickAccessTabs.Point, pluginId + "/" + tabId) is { } tab)
                tab.Value.SetRows(rows);
        });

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
