using Scarlett.Services.Power;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>How Scarlett reaches a Legion Go's firmware.</summary>
    internal enum LegionLinkKind
    {
        /// <summary>Not decided yet, or no way at all: the helper isn't installed (Legion Space has the device).</summary>
        None,
        /// <summary>Development preview on a PC that isn't a Legion Go: nothing is written.</summary>
        Preview,
        /// <summary>Windows lets Scarlett call the firmware itself (<see cref="LegionDirect"/>).</summary>
        Direct,
        /// <summary>The helper that stays running and answers on its pipe (<see cref="LegionHelperClient"/>).</summary>
        Helper,
        /// <summary>
        /// The one-shot helper an older Scarlett installed: power limits and Lenovo's modes only, one PowerShell start per
        /// change (LegionPower.AskOldHelper). Everything else waits until the handoff renews it.
        /// </summary>
        OldHelper,
    }

    /// <summary>
    /// The one way Scarlett talks to a Legion Go's firmware: which way that is (<see cref="Kind"/>), the requests
    /// (<see cref="Call"/>, the helper's protocol whichever way answers), the firmware's events, and one queue all firmware
    /// work runs on, in order, off the UI thread. Power limits (LegionPower), the fan and the charge limit
    /// (<see cref="LegionFirmware"/>), the power button light (<see cref="LegionPowerLight"/>), video memory
    /// (<see cref="LegionGraphicsMemory"/>) and the readings (<see cref="LegionSensors"/>) all go through here.
    /// </summary>
    internal static class LegionLink
    {
        private static readonly object QueueGate = new();
        private static Task _work = Task.CompletedTask;
        private static LegionHelperClient? _client;
        private static LegionDirect? _direct;
        private static LegionModel? _model;
        private static volatile bool _paused;
        private static int _reconnecting;
        /// <summary>The installed helper's protocol while it is the one in use (<see cref="LegionLinkKind.Helper"/>), else null.</summary>
        private static int? _helperVersion;

        internal static LegionLinkKind Kind { get; private set; }

        /// <summary>Requests of the current protocol can be made: directly, through the current helper, or in a preview.</summary>
        internal static bool Ready => Kind is LegionLinkKind.Direct or LegionLinkKind.Helper or LegionLinkKind.Preview;

        /// <summary>
        /// Why the fan, the charge limit and the readings can't be used although Scarlett controls the device (a resource
        /// key), or null when they can: the helper is the older one, or missing, and the handoff has to run again.
        /// </summary>
        internal static string? UnavailableReasonKey => Ready ? null : "LegionHelperNeeded";

        /// <summary>
        /// Why a request that came with helper protocol <paramref name="since"/> can't be made (a resource key), or null
        /// when it can: <see cref="UnavailableReasonKey"/>, or the helper in use is an older one that doesn't take it yet
        /// (<see cref="HelperBehind"/>: the handoff, run again, renews it).
        /// </summary>
        internal static string? UnavailableReasonKeyFor(int since) =>
            UnavailableReasonKey ?? (Kind == LegionLinkKind.Helper && _helperVersion < since ? "LegionHelperNeeded" : null);

        /// <summary>
        /// Requests of helper protocol <paramref name="version"/> can be made now: Scarlett calls the firmware itself, or the
        /// helper in use is that version or newer. False in a preview, with an older helper and with none.
        /// </summary>
        internal static bool HelperAtLeast(int version) =>
            Kind == LegionLinkKind.Direct || (Kind == LegionLinkKind.Helper && _helperVersion >= version);

        /// <summary>
        /// The helper in use serves the pipe but is an older one than this Scarlett installs (<see cref="LegionHelperProtocol.Version"/>):
        /// everything works through it, and the handoff should run again to put the current one in its place.
        /// </summary>
        internal static bool HelperBehind { get; private set; }

        /// <summary>
        /// The helper answers again: it connected, or it caught up with requests that had timed out (any thread). A write
        /// that got no answer meanwhile can be sent again now.
        /// </summary>
        internal static event Action? HelperAnswering;

        /// <summary>A firmware event: "mode" with the new mode, or "resume" (any thread).</summary>
        internal static event Action<string, uint?>? FirmwareEvent;

        /// <summary>
        /// The firmware can be asked now: Scarlett calls it itself (raised at start), or the helper answers (it connected,
        /// or caught up). Any thread. For what reads the firmware as soon as it can, such as the power button light
        /// (<see cref="LegionPowerLight"/>).
        /// </summary>
        internal static event Action? Reachable;

        /// <summary>Where the helper is installed (a folder only administrators can write to).</summary>
        internal static string HelperPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Scarlett", "legion-power.ps1");

        /// <summary>
        /// The installed helper's protocol: null for none (no file or no task), 1 for an older Scarlett's one-shot helper.
        /// Its first line says (<see cref="LegionHelperProtocol.VersionOf"/>); Program Files is readable by every user.
        /// </summary>
        internal static int? InstalledHelperVersion()
        {
            try
            {
                if (!LegionSpace.HelperInstalled || !File.Exists(HelperPath)) return null;
                using var reader = new StreamReader(HelperPath);
                return LegionHelperProtocol.VersionOf(reader.ReadLine());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lenovo] helper file not readable: {ex.Message}");
                return null;
            }
        }

        /// <summary>Decide how the firmware is reached (at start, with <paramref name="direct"/> from LegionPower's own check).</summary>
        internal static void Start(LegionModel model, bool direct, bool preview)
        {
            _model = model;
            if (preview) Kind = LegionLinkKind.Preview;
            else if (direct)
            {
                Kind = LegionLinkKind.Direct;
                if (_direct == null)
                {
                    _direct = new LegionDirect(model);
                    _direct.EventLine += OnEventLine;
                    _direct.Watch();
                }
                RaiseReachable();
            }
            else Refresh("start");
        }

        /// <summary>
        /// Look again at the installed helper (after a handoff, which may have renewed or removed it) and connect to it in
        /// the background when it is the current one.
        /// </summary>
        internal static void Refresh(string why)
        {
            _paused = false;
            if (Kind is LegionLinkKind.Preview or LegionLinkKind.Direct || _model == null) return;
            int? version = InstalledHelperVersion();
            var kind = version switch
            {
                null => LegionLinkKind.None,
                >= LegionHelperProtocol.FirstPipeVersion => LegionLinkKind.Helper,
                _ => LegionLinkKind.OldHelper,
            };
            if (kind != Kind || why == "start")
                DebugLogger.Log($"[Lenovo] firmware reached through: {Describe(kind, version)} ({why})");
            Kind = kind;
            HelperBehind = kind == LegionLinkKind.Helper && version < LegionHelperProtocol.Version;
            _helperVersion = kind == LegionLinkKind.Helper ? version : null;
            if (kind != LegionLinkKind.Helper) { _client?.Close(); return; }
            if (_client == null)
            {
                _client = new LegionHelperClient(LegionHelperProtocol.PipeName, LegionScripts.HelperTask);
                _client.EventLine += OnEventLine;
                _client.Disconnected += Reconnect;
                _client.Answering += OnAnswering;
            }
            Queue(() => _client?.EnsureConnected());
        }

        private static string Describe(LegionLinkKind kind, int? version) => kind switch
        {
            LegionLinkKind.Helper when version < LegionHelperProtocol.Version => $"an older Scarlett's helper (protocol {version}): working, until the handoff runs again to renew it",
            LegionLinkKind.Helper => $"Scarlett's helper (protocol {version})",
            LegionLinkKind.OldHelper => "an older Scarlett's one-shot helper: power limits only, a few seconds each, until the handoff runs again",
            _ => "nothing (Scarlett's helper isn't installed)",
        };

        /// <summary>
        /// A handoff is about to run: it stops the helper, and a reconnect meanwhile would start it again. Ended by
        /// <see cref="Refresh"/>.
        /// </summary>
        internal static void Pause()
        {
            _paused = true;
            _client?.Close();
        }

        /// <summary>One request, answered in the helper's protocol ("ok …" / "error …"), or null for no answer. Blocks: queue it.</summary>
        internal static string? Call(string command)
        {
            if (_paused) return null;
            switch (Kind)
            {
                case LegionLinkKind.Direct:
                    return _direct?.Call(command);
                case LegionLinkKind.Helper:
                    return _client?.Call(command);
                case LegionLinkKind.Preview:
                    DebugLogger.Log($"[Lenovo] preview: would ask the firmware '{command}'");
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// End the helper and start it again: a new process with new firmware objects (LegionLimitRecovery's last step). True
        /// when it answers again. Blocks for seconds: on the queue only. Nothing to do when the firmware is reached another way.
        /// </summary>
        internal static bool RestartHelper()
        {
            if (Kind != LegionLinkKind.Helper || _paused || _client is not { } client) return false;
            DebugLogger.Log("[Lenovo] helper: ended to start it again");
            client.Call("quit");
            client.Close();
            // Its process has to be gone before its task is started again: a start while it runs is ignored.
            Thread.Sleep(2000);
            // One try: a failed EnsureConnected waits 10 s before it tries again, so a second call would only return false.
            bool answering = client.EnsureConnected();
            DebugLogger.Log(answering ? "[Lenovo] helper: started again and answering" : "[Lenovo] helper: not answering after starting it again");
            return answering;
        }

        /// <summary>The firmware work queued so far: done once all of it has run.</summary>
        internal static Task Pending { get { lock (QueueGate) return _work; } }

        /// <summary>Run firmware work in order, off the UI thread; a failure is logged, never thrown.</summary>
        internal static void Queue(Action action)
        {
            lock (QueueGate)
                _work = _work.ContinueWith(_ =>
                {
                    try { action(); }
                    catch (Exception ex) { DebugLogger.Log($"[Lenovo] firmware work failed: {ex.GetType().Name} {ex.Message}"); }
                }, TaskScheduler.Default);
        }

        private static void OnEventLine(string line)
        {
            if (LegionHelperProtocol.ParseEvent("event " + line) is not { } e) return;
            DebugLogger.Log($"[Lenovo] firmware event: {line}");
            try { FirmwareEvent?.Invoke(e.Kind, e.Value); }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] firmware event not handled: {ex.GetType().Name} {ex.Message}"); }
        }

        private static void OnAnswering()
        {
            try { HelperAnswering?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] helper answering again: not handled: {ex.GetType().Name} {ex.Message}"); }
            RaiseReachable();
        }

        private static void RaiseReachable()
        {
            try { Reachable?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] firmware reachable: not handled: {ex.GetType().Name} {ex.Message}"); }
        }

        /// <summary>The connection dropped: keep one while Scarlett runs, a few seconds later (the helper may have restarted).</summary>
        private static void Reconnect()
        {
            if (_paused || Kind != LegionLinkKind.Helper || Interlocked.Exchange(ref _reconnecting, 1) != 0) return;
            _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ =>
            {
                Volatile.Write(ref _reconnecting, 0);
                if (!_paused && Kind == LegionLinkKind.Helper) Queue(() => _client?.EnsureConnected());
            }, TaskScheduler.Default);
        }
    }
}
