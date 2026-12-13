using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Plugins
{
    /// <summary>
    /// What a running plugin tells Scarlett. Called on the plugin's own thread: an implementation posts what reaches the
    /// screen to the dispatcher.
    /// </summary>
    internal interface IPluginSink
    {
        void Log(string pluginId, string line);

        void Toast(string pluginId, string text);

        void TabAdded(PluginRuntime runtime, PluginTabHead head);

        /// <summary>The plugin added its Settings page (its tab ID is <see cref="PluginRuntime.PageId"/>).</summary>
        void PageAdded(PluginRuntime runtime, PluginTabHead head);

        /// <summary>New rows for a tab, or for the Settings page when <paramref name="tabId"/> is <see cref="PluginRuntime.PageId"/>.</summary>
        void Rows(string pluginId, string tabId, IReadOnlyList<PluginRow> rows);

        void ActionAdded(PluginRuntime runtime, PluginActionHead head);

        void ListAdded(PluginRuntime runtime, PluginListHead head);

        /// <summary>A shelf's or collection's games, by GameInfo ID, each one in the library when the list was read.</summary>
        void ListIds(string pluginId, PluginListKind kind, string listId, IReadOnlyList<string> ids);

        /// <summary>A limit was broken or an error thrown (<see cref="PluginRuntime.Account"/> has it); <paramref name="turnOff"/> on the last strike.</summary>
        void Problem(PluginRuntime runtime, bool turnOff);
    }

    /// <summary>
    /// What a runtime is given from outside: the event bus, the client fetch uses, where it reports, the library as
    /// plugins read it (null: an empty library, and every game ID is taken as known), and the budget of a UI callback
    /// (null: <see cref="PluginLimits.UiBudget"/>; the tests of what a plugin does, rather than of the budget, give a
    /// longer one, as their machines may starve the plugin's below-normal thread past 250 ms).
    /// </summary>
    internal sealed record PluginServices(EventBus Bus, HttpClient Http, IPluginSink Sink, PluginLibrary? Library = null, TimeSpan? UiBudget = null);

    /// <summary>
    /// One plugin running (docs/plugins.md, "The runtime"): a Jint engine on a thread of its own, below normal priority,
    /// that does nothing but the plugin's work, one job at a time from its queue. The engine has strict mode, no CLR
    /// access and no code from strings; its only ways out are the native functions PluginApi.js wraps into the
    /// <c>scarlett</c> object. Each call into it runs under a budget (<see cref="PluginLimits"/>): breaking one stops the
    /// call and is a strike (<see cref="PluginStrikes"/>); a script error stops the call and is noted.
    /// Everything that comes in from other threads (tabs, the Settings page, ≡ Options rows, shelves and collections,
    /// events, timers, fetch results) is queued here; everything that goes out goes through <see cref="IPluginSink"/>.
    /// No XAML: linked into the tests.
    /// </summary>
    internal sealed class PluginRuntime : IPluginTabCalls, IPluginListCalls, IPluginActionCalls
    {
        /// <summary>
        /// The Settings page's tab ID: its rows are held and pulled as a tab's are. Not a tab ID a plugin can give (those
        /// are a–z, 0–9 and hyphens), so it never meets one.
        /// </summary>
        public const string PageId = "@page";

        private const string ApiResource = "Scarlett.PluginApi.js";
        private const int QueueCapacity = 256;

        private readonly PluginLoad _load;
        private readonly PluginStorage _storage;
        private readonly PluginServices _services;
        private readonly BlockingCollection<Action> _queue = new(QueueCapacity);
        private readonly object _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly CallBudget _budget = new();
        private readonly Dictionary<string, TabState> _tabs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PluginActionHead> _actions = new(StringComparer.Ordinal);
        private readonly Dictionary<(PluginListKind Kind, string Id), ListState> _lists = new();
        private readonly Dictionary<int, TimerState> _timers = new();
        private readonly Dictionary<string, IDisposable> _listening = new(StringComparer.Ordinal);
        private Thread? _thread;
        private Engine? _engine;
        private JsValue _internals = JsValue.Undefined;
        private int _nextTimer, _fetches;
        private DateTime _toastAt = DateTime.MinValue, _logMinute;
        private int _logLines;
        private volatile bool _stopping;

        public PluginRuntime(PluginLoad load, PluginStorage storage, PluginServices services)
        {
            _load = load;
            _storage = storage;
            _services = services;
        }

        public string Id => _load.Manifest.Id;

        public PluginManifest Manifest => _load.Manifest;

        /// <summary>Its strikes, last error and time used this run.</summary>
        public PluginStrikes Account { get; } = new();

        public bool Stopped => _stopping;

        /// <summary>Starts the plugin's thread, which builds the engine and runs the plugin's script.</summary>
        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Plugin " + Id };
            _thread.Start();
        }

        /// <summary>
        /// Stops the plugin: the call running now ends at its next statement, nothing queued runs, timers, listeners and
        /// fetches end. Returns at once; the thread ends by itself.
        /// </summary>
        public void Stop()
        {
            lock (_gate)
            {
                if (_stopping) return;
                _stopping = true;
                _budget.Stopping = true;
                _queue.CompleteAdding();
                foreach (var timer in _timers.Values) timer.Timer.Dispose();
                _timers.Clear();
                foreach (var listener in _listening.Values) listener.Dispose();
                _listening.Clear();
            }
            _stop.Cancel();
        }

        /// <summary>Waits for the thread to end, for the tests.</summary>
        internal bool Join(TimeSpan timeout) => _thread?.Join(timeout) ?? true;

        /// <summary>Queues work for the plugin's thread. False when it is stopping, or its queue is full (the work is dropped).</summary>
        private bool Post(Action job)
        {
            lock (_gate)
            {
                if (_stopping) return false;
                if (_queue.TryAdd(job)) return true;
            }
            DebugLogger.Log($"[Plugins] {Id}: its queue is full; work dropped");
            return false;
        }

        private void Run()
        {
            try
            {
                if (Load())
                    foreach (var job in _queue.GetConsumingEnumerable())
                    {
                        if (_stopping) break;
                        try
                        {
                            job();
                        }
                        catch (Exception e) when (e is not PluginStoppedException)
                        {
                            // A job's own work outside a call into the plugin: logged, and the next job still runs.
                            DebugLogger.Log($"[Plugins] {Id}: a job failed: {e}");
                        }
                    }
            }
            catch (Exception e)
            {
                // Nothing a plugin does should reach here; if something does, the plugin ends rather than Scarlett.
                DebugLogger.Log($"[Plugins] {Id} ended: {e}");
            }
            finally
            {
                _storage.Flush();
            }
        }

        // ── The engine ───────────────────────────────────────────────────────

        private bool Load()
        {
            _engine = new Engine(options =>
            {
                options.Strict();
                options.DisableStringCompilation();
                options.LimitRecursion(PluginLimits.RecursionDepth);
                options.MaxStatements(PluginLimits.Statements);
                options.LimitMemory(PluginLimits.MemoryBytes);
                options.Constraints.MaxArraySize = PluginLimits.MaxArrayLength;
                options.Constraints.RegexTimeout = PluginLimits.RegexTimeout;
                options.Constraints.Constraints.Add(_budget);
            });
            string api;
            using (var stream = typeof(PluginRuntime).Assembly.GetManifestResourceStream(ApiResource)
                ?? throw new InvalidOperationException(ApiResource + " isn't in the assembly."))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                api = reader.ReadToEnd();

            bool built = Call("loading", PluginLimits.BackgroundBudget, engine =>
            {
                var factory = engine.Evaluate(api, "scarlett-api.js");
                _internals = engine.Call(factory, new[] { HostObject(engine) });
            });
            if (!built || _stopping) return false;
            Call(_load.Manifest.Main, PluginLimits.BackgroundBudget, engine => engine.Execute(_load.Script, _load.Manifest.Main));
            return !_stopping;
        }

        /// <summary>The budget of a call the UI waits on (rows, games, onAction, onChange, onShow, onHide, onRun).</summary>
        private TimeSpan UiBudget => _services.UiBudget ?? PluginLimits.UiBudget;

        /// <summary>
        /// Runs one call into the plugin under its budget, then its promise jobs, and settles the account: a broken limit
        /// is a strike, an error is noted. True when it ran to the end.
        /// </summary>
        private bool Call(string where, TimeSpan budget, Action<Engine> work)
        {
            var engine = _engine;
            if (_stopping || engine == null) return false;
            long started = Stopwatch.GetTimestamp();
            _budget.Begin(budget);
            PluginLimit? broke = null;
            try
            {
                work(engine);
                engine.Advanced.ProcessTasks();
                return true;
            }
            catch (PluginStoppedException) { }
            catch (CallTimeoutException) { broke = PluginLimit.Time; }
            // A regular expression that ran past its own limit (PluginLimits.RegexTimeout), and the engine's own time
            // limit: Jint ends the run with these, past any try in the script, like the limits below.
            catch (TimeoutException) { broke = PluginLimit.Time; }
            catch (MemoryLimitExceededException) { broke = PluginLimit.Memory; }
            catch (OutOfMemoryException) { broke = PluginLimit.Memory; }
            catch (StatementsCountOverflowException) { broke = PluginLimit.Statements; }
            catch (RecursionDepthOverflowException) { broke = PluginLimit.Recursion; }
            catch (InsufficientExecutionStackException) { broke = PluginLimit.Recursion; }
            catch (JavaScriptException e)
            {
                Account.Error($"{where}: {e.Message}{Location(e)}");
                _services.Sink.Problem(this, false);
            }
            catch (Exception e) when (e is JintException or Acornima.ParseErrorException or ArgumentException or InvalidOperationException
                or JsonException or FormatException or OverflowException)
            {
                Account.Error($"{where}: {e.Message}");
                _services.Sink.Problem(this, false);
            }
            catch (Exception e)
            {
                // Anything else the engine or a host call ends a run with (PlatformNotSupportedException is another of
                // Jint's): noted, and the plugin's thread goes on to its next job rather than ending.
                DebugLogger.Log($"[Plugins] {Id}: {where} ended with {e.GetType().Name}: {e.Message}");
                Account.Error($"{where}: {e.Message}");
                _services.Sink.Problem(this, false);
            }
            finally
            {
                _budget.End();
                Account.AddTime(Stopwatch.GetElapsedTime(started));
                _storage.Flush();
            }
            // A call stopped part-way leaves the engine's call stack as it was then.
            engine.Advanced.ResetCallStack();
            if (broke is PluginLimit limit)
            {
                bool off = Account.Strike(limit, where);
                DebugLogger.Log($"[Plugins] {Id}: {Account.LastError}");
                _services.Sink.Problem(this, off);
            }
            return false;
        }

        private static string Location(JavaScriptException e) =>
            e.Location.Start.Line > 0 ? $" (line {e.Location.Start.Line})" : "";

        private JsValue Internal(string name) => _internals.AsObject().Get(name);

        // ── The host object PluginApi.js closes over ─────────────────────────

        private JsValue HostObject(Engine engine)
        {
            var host = new JsObject(engine);
            void Add(string name, Func<JsValue[], JsValue> body) =>
                host.Set(name, new ClrFunction(engine, name, (_, args) => body(args)));

            Add("log", args => { Log(Text(args, 0) ?? ""); return JsValue.Undefined; });
            Add("toast", args => { Toast(Text(args, 0) ?? ""); return JsValue.Undefined; });
            Add("storageGet", args => Text(args, 0) is { } key && _storage.Get(key) is { } json ? new JsString(json) : JsValue.Undefined);
            Add("storageSet", args => Result(_storage.Set(Text(args, 0) ?? "", Text(args, 1) ?? "null")));
            Add("storageRemove", args => { if (Text(args, 0) is { } key) _storage.Remove(key); return JsValue.Undefined; });
            Add("storageKeys", _ => new JsString(JsonSerializer.Serialize(_storage.Keys)));
            Add("listen", args => Result(Listen(Text(args, 0) ?? "")));
            Add("fetch", args => { Fetch(Text(args, 0) ?? "", Text(args, 1) ?? "{}", Arg(args, 2)); return JsValue.Undefined; });
            Add("addTab", args => Result(AddTab(Text(args, 0) ?? "", Text(args, 1) ?? "", Text(args, 2) ?? "", Text(args, 3) ?? "")));
            Add("refresh", args => { if (Text(args, 0) is { } tab) Refresh(tab); return JsValue.Undefined; });
            Add("has", args => Manifest.Has(Text(args, 0) ?? "") ? JsBoolean.True : JsBoolean.False);
            Add("addPage", args => Result(AddPage(Text(args, 0) ?? "", Text(args, 1) ?? "")));
            Add("addAction", args => Result(AddAction(Text(args, 0) ?? "", Text(args, 1) ?? "", Text(args, 2), Text(args, 3) ?? "[]")));
            Add("addList", args => Result(AddList(Text(args, 0) ?? "", Text(args, 1) ?? "", Text(args, 2) ?? "")));
            Add("refreshList", args =>
            {
                if (ListKind(Text(args, 0)) is { } kind && Text(args, 1) is { } list) RefreshList(kind, list);
                return JsValue.Undefined;
            });
            Add("libraryGames", _ => new JsString(_services.Library?.Current().Json ?? "[]"));
            Add("libraryGet", args => Text(args, 0) is { } id && _services.Library?.Current().JsonOf(id) is { } json ? new JsString(json) : JsValue.Null);
            Add("timer", args => AddTimer(Arg(args, 0).IsNumber() ? Arg(args, 0).AsNumber() : 0, Arg(args, 1).IsBoolean() && Arg(args, 1).AsBoolean()));
            Add("clearTimer", args => { if (Arg(args, 0).IsNumber()) ClearTimer((int)Arg(args, 0).AsNumber()); return JsValue.Undefined; });
            return host;
        }

        private static JsValue Arg(JsValue[] args, int i) => i < args.Length ? args[i] : JsValue.Undefined;

        private static string? Text(JsValue[] args, int i) => Arg(args, i) is { } v && v.IsString() ? v.AsString() : null;

        /// <summary>A host function's answer: null when it went through, otherwise the sentence PluginApi.js throws.</summary>
        private static JsValue Result(string? problem) => problem == null ? JsValue.Null : new JsString(problem);

        private void Log(string line)
        {
            var now = DateTime.UtcNow;
            if (now - _logMinute >= TimeSpan.FromMinutes(1))
            {
                _logMinute = now;
                _logLines = 0;
            }
            if (++_logLines > PluginLimits.LogLinesPerMinute) return;
            if (line.Length > PluginLimits.LogLength) line = line[..PluginLimits.LogLength] + "…";
            _services.Sink.Log(Id, _logLines == PluginLimits.LogLinesPerMinute ? line + " (more lines this minute are left out)" : line);
        }

        private void Toast(string text)
        {
            var now = DateTime.UtcNow;
            text = text.Trim();
            if (text.Length == 0 || now - _toastAt < PluginLimits.ToastGap) return;
            _toastAt = now;
            _services.Sink.Toast(Id, text.Length > PluginLimits.ToastLength ? text[..PluginLimits.ToastLength] + "…" : text);
        }

        // ── Events ───────────────────────────────────────────────────────────

        private string? Listen(string name)
        {
            if (Array.IndexOf(EventNames.All, name) < 0) return $"Scarlett has no event \"{name}\". It has {string.Join(", ", EventNames.All)}.";
            if (name.StartsWith("game.", StringComparison.Ordinal) && !Manifest.Has(PluginPermissions.LibraryRead))
                return $"\"{name}\" needs the \"{PluginPermissions.LibraryRead}\" permission in the manifest.";
            lock (_gate)
            {
                if (_stopping || _listening.ContainsKey(name)) return null;
                var bus = _services.Bus;
                Action<Action> post = a => Post(a);
                _listening[name] = name switch
                {
                    EventNames.GameStarted => bus.Subscribe<GameStarted>(e => Deliver(name, PluginGameJson.Payload(e.Game)), Id, post),
                    EventNames.GameExited => bus.Subscribe<GameExited>(e => Deliver(name, PluginGameJson.Payload(e.Game)), Id, post),
                    EventNames.GameSuspended => bus.Subscribe<GameSuspended>(e => Deliver(name, PluginGameJson.Payload(e.Game)), Id, post),
                    EventNames.GameResumed => bus.Subscribe<GameResumed>(e => Deliver(name, PluginGameJson.Payload(e.Game)), Id, post),
                    EventNames.LibraryChanged => bus.Subscribe<LibraryChanged>(_ => Deliver(name, "{}"), Id, post),
                    EventNames.DeviceSleep => bus.Subscribe<DeviceSleep>(_ => Deliver(name, "{}"), Id, post),
                    _ => bus.Subscribe<DeviceWake>(e => Deliver(name, e.Slept ? "{\"slept\":true}" : "{\"slept\":false}"), Id, post),
                };
            }
            return null;
        }

        private void Deliver(string name, string json) =>
            Call(name, PluginLimits.BackgroundBudget, engine => engine.Call(Internal("dispatch"), _internals, new JsValue[] { new JsString(name), new JsString(json) }));

        // ── fetch ────────────────────────────────────────────────────────────

        private void Fetch(string url, string requestJson, JsValue done)
        {
            void Finish(string? error, string? json) => Post(() =>
            {
                _fetches--;
                Call("a fetch's answer", PluginLimits.BackgroundBudget, engine =>
                    engine.Call(done, JsValue.Undefined, new JsValue[] { error == null ? JsValue.Null : new JsString(error), json == null ? JsValue.Null : new JsString(json) }));
            });

            _fetches++;
            if (_fetches > PluginLimits.FetchesAtOnce)
            {
                Finish($"A plugin fetches at most {PluginLimits.FetchesAtOnce} things at once.", null);
                return;
            }
            var send = PluginFetch.SendAsync(_services.Http, Manifest.Network, url, requestJson, _stop.Token);
            send.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully) Finish(null, task.Result);
                else if (task.Exception?.InnerException is PluginFetchException refused) Finish(refused.Message, null);
                else if (!_stop.IsCancellationRequested) Finish("The request failed: " + (task.Exception?.InnerException?.Message ?? "it was stopped"), null);
            }, TaskScheduler.Default);
        }

        // ── Timers ───────────────────────────────────────────────────────────

        private JsValue AddTimer(double ms, bool repeat)
        {
            var delay = TimeSpan.FromMilliseconds(Math.Max(ms, PluginLimits.TimerMinimum.TotalMilliseconds));
            if (delay > TimeSpan.FromDays(1)) delay = TimeSpan.FromDays(1);
            lock (_gate)
            {
                if (_stopping) return new JsString("The plugin is stopping.");
                if (_timers.Count >= PluginLimits.Timers) return new JsString($"A plugin has at most {PluginLimits.Timers} timers at once. Clear one first.");
                int id = ++_nextTimer;
                var state = new TimerState(repeat);
                state.Timer = new Timer(_ => Tick(id), null, delay, repeat ? delay : Timeout.InfiniteTimeSpan);
                _timers[id] = state;
                return JsNumber.Create(id);
            }
        }

        private void Tick(int id)
        {
            lock (_gate)
            {
                // A repeating timer whose last tick hasn't run yet skips this one rather than piling up.
                if (!_timers.TryGetValue(id, out var state) || state.Queued) return;
                state.Queued = true;
                if (!state.Repeat) _timers.Remove(id);
            }
            Post(() =>
            {
                lock (_gate)
                    if (_timers.TryGetValue(id, out var state)) state.Queued = false;
                Call("a timer", PluginLimits.BackgroundBudget, engine => engine.Call(Internal("fire"), _internals, new JsValue[] { JsNumber.Create(id) }));
            });
        }

        private void ClearTimer(int id)
        {
            lock (_gate)
                if (_timers.Remove(id, out var state)) state.Timer.Dispose();
        }

        private sealed class TimerState
        {
            public TimerState(bool repeat) => Repeat = repeat;

            public bool Repeat { get; }

            public Timer Timer = null!;

            public bool Queued;
        }

        // ── Quick access tabs ────────────────────────────────────────────────

        private string? AddTab(string id, string title, string icon, string content)
        {
            if (!Manifest.Has(PluginPermissions.QuickAccessTab))
                return $"Adding a tab needs the \"{PluginPermissions.QuickAccessTab}\" permission in the manifest.";
            if (!IsId(id)) return "A tab's id is 1 to 32 of a–z, 0–9 and hyphens, such as \"session\".";
            if (_tabs.ContainsKey(id)) return $"The plugin has a tab \"{id}\" already.";
            if (_tabs.Count - (_tabs.ContainsKey(PageId) ? 1 : 0) >= PluginLimits.TabsPerPlugin) return $"A plugin adds at most {PluginLimits.TabsPerPlugin} tabs.";
            title = title.Trim();
            if (title.Length is 0 or > 32) return "A tab's title is 1 to 32 characters.";
            if (content != "rows") return "Scarlett draws a tab's content from rows (content: \"rows\"); other kinds come later.";
            byte[]? png = null;
            string glyph = PluginTabHead.DefaultGlyph;
            if (icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                if (!PackagePaths.IsSafe(icon) || _load.Files.TryRead(icon, PluginLimits.FileBytes, out var bytes) != PackageRead.Ok)
                    return $"There is no {icon} in the plugin.";
                png = bytes;
            }
            else if (icon.Length > 2) return "A tab's icon is a Segoe Fluent Icons glyph, such as \"\\uE916\", or a .png in the plugin.";
            else if (icon.Length > 0) glyph = icon;
            _tabs[id] = new TabState();
            _services.Sink.TabAdded(this, new PluginTabHead(Id, id, title, glyph, png));
            return null;
        }

        /// <summary>An ID a plugin gives a tab, a ≡ Options row, a shelf or a collection: 1 to 32 of a–z, 0–9 and hyphens.</summary>
        private static bool IsId(string id)
        {
            if (id.Length is 0 or > 32) return false;
            foreach (char c in id)
                if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
            return true;
        }

        private void Refresh(string tabId)
        {
            // A tab off screen is asked for its rows when it comes on: nothing to do until then.
            if (!_tabs.TryGetValue(tabId, out var tab) || !tab.Visible) return;
            if (tab.Gate.Ask(DateTime.UtcNow) is not TimeSpan wait) return;
            if (wait <= TimeSpan.Zero)
            {
                Post(() => Pull(tabId));
                return;
            }
            var timer = new Timer(_ => Post(() => Pull(tabId)));
            tab.Waiting?.Dispose();
            tab.Waiting = timer;
            timer.Change(wait, Timeout.InfiniteTimeSpan);
        }

        /// <summary>Asks the plugin for a tab's rows and hands them to Scarlett.</summary>
        private void Pull(string tabId)
        {
            if (!_tabs.TryGetValue(tabId, out var tab)) return;
            tab.Gate.Pulled(DateTime.UtcNow);
            tab.Waiting?.Dispose();
            tab.Waiting = null;
            string? json = null;
            if (!Call("rows()", UiBudget, engine => json = engine.Call(Internal("rows"), _internals, new JsValue[] { new JsString(tabId) }).AsString())
                || json == null) return;
            var rows = PluginRows.Parse(json, out var problem);
            if (problem != null)
            {
                Account.Error($"{(tabId == PageId ? "The settings page" : $"The \"{tabId}\" tab")}: {problem}");
                _services.Sink.Problem(this, false);
            }
            _services.Sink.Rows(Id, tabId, rows);
        }

        public void TabShown(string tabId, bool shown) => Post(() =>
        {
            if (!_tabs.TryGetValue(tabId, out var tab) || tab.Visible == shown) return;
            tab.Visible = shown;
            Call(shown ? "onShow" : "onHide", UiBudget, engine =>
                engine.Call(Internal("shown"), _internals, new JsValue[] { new JsString(tabId), shown ? JsBoolean.True : JsBoolean.False }));
            if (shown) Pull(tabId);
        });

        public void TabAction(string tabId, string rowId)
        {
            // A theme preview calls no plugin for a change (docs/theme-packages.md, section 4): Quick access's tab and the
            // Settings page show their rows, and a press on one is held back here, before the plugin hears of it.
            if (ThemePreview.Holds(tabId == PageId ? PreviewGate.SaveSetting : PreviewGate.QuickAccessChange)) return;
            Post(() =>
            {
                if (!_tabs.ContainsKey(tabId)) return;
                Call("onAction", UiBudget, engine =>
                    engine.Call(Internal("action"), _internals, new JsValue[] { new JsString(tabId), new JsString(rowId) }));
                Pull(tabId);
            });
        }

        public void TabChange(string tabId, string rowId, object value)
        {
            if (ThemePreview.Holds(tabId == PageId ? PreviewGate.SaveSetting : PreviewGate.QuickAccessChange)) return;
            Post(() =>
            {
                if (!_tabs.ContainsKey(tabId)) return;
                JsValue sent = value switch
                {
                    bool on => on ? JsBoolean.True : JsBoolean.False,
                    int index => JsNumber.Create(index),
                    double number => JsNumber.Create(number),
                    _ => JsValue.Undefined,
                };
                Call("onChange", UiBudget, engine =>
                    engine.Call(Internal("change"), _internals, new JsValue[] { new JsString(tabId), new JsString(rowId), sent }));
                Pull(tabId);
            });
        }

        private sealed class TabState
        {
            public readonly RefreshGate Gate = new();
            public bool Visible;
            public Timer? Waiting;
        }

        // ── The Settings page ────────────────────────────────────────────────

        /// <summary>
        /// The plugin's page in Settings: held and pulled as a tab is (<see cref="PageId"/>), so it is asked for rows when
        /// it comes on screen and after each action or change, and <c>page.refresh()</c> follows the tabs' gap.
        /// </summary>
        private string? AddPage(string title, string icon)
        {
            if (!Manifest.Has(PluginPermissions.SettingsPage))
                return $"Adding a Settings page needs the \"{PluginPermissions.SettingsPage}\" permission in the manifest.";
            if (_tabs.ContainsKey(PageId)) return $"A plugin adds at most {PluginLimits.PagesPerPlugin} Settings page.";
            title = title.Trim();
            if (title.Length is 0 or > 48) return "A page's title is 1 to 48 characters.";
            if (icon.Length > 2) return "A page's icon is a Segoe Fluent Icons glyph, such as \"\\uE713\".";
            _tabs[PageId] = new TabState();
            _services.Sink.PageAdded(this, new PluginTabHead(Id, PageId, title, icon.Length > 0 ? icon : PluginTabHead.DefaultGlyph, null));
            return null;
        }

        // ── ≡ Options rows ───────────────────────────────────────────────────

        private string? AddAction(string id, string label, string? detail, string sourcesJson)
        {
            if (!Manifest.Has(PluginPermissions.GameAction))
                return $"Adding a row to ≡ Options needs the \"{PluginPermissions.GameAction}\" permission in the manifest.";
            if (!IsId(id)) return "A row's id is 1 to 32 of a–z, 0–9 and hyphens, such as \"pin\".";
            if (_actions.ContainsKey(id)) return $"The plugin has a row \"{id}\" already.";
            if (_actions.Count >= PluginLimits.ActionsPerPlugin) return $"A plugin adds at most {PluginLimits.ActionsPerPlugin} rows to ≡ Options.";
            label = label.Trim();
            if (label.Length is 0 or > 48) return "A row's label is 1 to 48 characters.";
            detail = detail?.Trim();
            if (detail is { Length: 0 }) detail = null;
            if (detail is { Length: > PluginRows.MaxText }) detail = detail[..PluginRows.MaxText] + "…";
            var sources = new List<string>();
            using (var document = JsonDocument.Parse(sourcesJson, new JsonDocumentOptions { MaxDepth = 4 }))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array) return "A row's sources are a list of stores, such as [\"steam\", \"gog\"].";
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    string? source = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                    if (source == null || Array.IndexOf(Sources, source) < 0)
                        return $"A row's sources are stores Scarlett knows: {string.Join(", ", Sources)}.";
                    if (!sources.Contains(source)) sources.Add(source);
                }
            }
            var head = new PluginActionHead(Id, id, label, detail, sources);
            _actions[id] = head;
            _services.Sink.ActionAdded(this, head);
            return null;
        }

        /// <summary>The stores a row can be limited to, by their GameInfo source names.</summary>
        internal static readonly string[] Sources = { "steam", "xbox", "epic", "gog", "manual", "emulated" };

        public void RunAction(string actionId, GameInfo game)
        {
            if (ThemePreview.Holds(PreviewGate.PluginAction)) return;
            string json = PluginGameJson.Info(game);
            Post(() =>
            {
                if (!_actions.ContainsKey(actionId)) return;
                Call("onRun", UiBudget, engine =>
                    engine.Call(Internal("run"), _internals, new JsValue[] { new JsString(actionId), new JsString(json) }));
            });
        }

        // ── Shelves and collections ──────────────────────────────────────────

        private static PluginListKind? ListKind(string? word) => word switch
        {
            "shelf" => PluginListKind.Shelf,
            "collection" => PluginListKind.Collection,
            _ => null,
        };

        private static string Word(PluginListKind kind) => kind == PluginListKind.Shelf ? "shelf" : "collection";

        /// <summary>
        /// A shelf on Home or a collection in the Library. Its first list is asked for once the script has run (it shows
        /// nothing until then); later ones when its screen comes on and on <c>refresh()</c>.
        /// </summary>
        private string? AddList(string word, string id, string title)
        {
            if (ListKind(word) is not { } kind) return "Scarlett has no such list.";
            var (permission, most, noun) = kind == PluginListKind.Shelf
                ? (PluginPermissions.HomeShelf, PluginLimits.ShelvesPerPlugin, "shelf")
                : (PluginPermissions.LibraryCollection, PluginLimits.CollectionsPerPlugin, "collection");
            if (!Manifest.Has(permission)) return $"Adding a {noun} needs the \"{permission}\" permission in the manifest.";
            if (!IsId(id)) return $"A {noun}'s id is 1 to 32 of a–z, 0–9 and hyphens, such as \"favourites\".";
            if (_lists.ContainsKey((kind, id))) return $"The plugin has a {noun} \"{id}\" already.";
            int count = 0;
            foreach (var key in _lists.Keys) if (key.Kind == kind) count++;
            if (count >= most) return most == 1 ? $"A plugin adds at most one {noun}." : $"A plugin adds at most {most} {noun}s.";
            title = title.Trim();
            if (title.Length is 0 or > 32) return $"A {noun}'s title is 1 to 32 characters.";
            _lists[(kind, id)] = new ListState();
            _services.Sink.ListAdded(this, new PluginListHead(Id, kind, id, title));
            Post(() => PullList(kind, id));
            return null;
        }

        /// <summary>
        /// <c>refresh()</c> on a shelf or collection: its games are pulled again at once, or at the end of the gap since the
        /// last pull, extra calls merged. Unlike a tab's, whether its screen shows doesn't matter: Home and the Library show
        /// the last list the moment they open, so it is kept fresh. On the plugin's thread.
        /// </summary>
        private void RefreshList(PluginListKind kind, string listId)
        {
            if (!_lists.TryGetValue((kind, listId), out var list)) return;
            if (list.Gate.Ask(DateTime.UtcNow) is not TimeSpan due) return;
            if (due <= TimeSpan.Zero)
            {
                Post(() => PullList(kind, listId));
                return;
            }
            var timer = new Timer(_ => Post(() => PullList(kind, listId)));
            list.Waiting?.Dispose();
            list.Waiting = timer;
            timer.Change(due, Timeout.InfiniteTimeSpan);
        }

        public void ListShown(PluginListKind kind, string listId) => Post(() => RefreshList(kind, listId));

        /// <summary>Asks the plugin for a list's games and hands Scarlett the ones in the library.</summary>
        private void PullList(PluginListKind kind, string listId)
        {
            if (!_lists.TryGetValue((kind, listId), out var list)) return;
            list.Gate.Pulled(DateTime.UtcNow);
            list.Waiting?.Dispose();
            list.Waiting = null;
            string? json = null;
            if (!Call("games()", UiBudget, engine =>
                    json = engine.Call(Internal("games"), _internals, new JsValue[] { new JsString(Word(kind)), new JsString(listId) }).AsString())
                || json == null) return;
            var ids = PluginGameIds.Parse(json, kind == PluginListKind.Shelf ? PluginLimits.ShelfGames : PluginLimits.CollectionGames,
                kind == PluginListKind.Shelf ? "A shelf shows" : "A collection lists", out var problem);
            if (problem != null)
            {
                Account.Error($"The \"{listId}\" {Word(kind)}: {problem}");
                _services.Sink.Problem(this, false);
            }
            // A game no longer in the library (uninstalled, or the ID kept from long ago) is simply left out.
            if (_services.Library?.Current() is { } library)
                ids = ids.Where(library.Has).ToList();
            _services.Sink.ListIds(Id, kind, listId, ids);
        }

        private sealed class ListState
        {
            public readonly RefreshGate Gate = new();
            public Timer? Waiting;
        }

        // ── The budget ───────────────────────────────────────────────────────

        /// <summary>
        /// Each call's time, checked at every statement: the budget is set before each call (a UI callback's is shorter
        /// than other work's), and a stop request ends the call at once.
        /// </summary>
        private sealed class CallBudget : Constraint
        {
            private long _deadline = long.MaxValue;

            public volatile bool Stopping;

            public void Begin(TimeSpan budget) => _deadline = Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency);

            public void End() => _deadline = long.MaxValue;

            public override void Check()
            {
                if (Stopping) throw new PluginStoppedException();
                if (Stopwatch.GetTimestamp() > _deadline) throw new CallTimeoutException();
            }

            // The deadline is the call's, set by Begin; the engine's own resets don't move it.
            public override void Reset() { }
        }

        private sealed class CallTimeoutException : Exception { }

        private sealed class PluginStoppedException : Exception { }
    }
}
