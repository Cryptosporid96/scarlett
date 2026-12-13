using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Steam's controller log (logs\controller.txt), read from a mark onwards; what its lines say is
    /// <see cref="SteamInputLogLines"/>. Steam writes "Queueing activation for controller: N app: APPID" when Steam Input
    /// takes the controller for that game: after a reconnect, the sign Quick Resume waits for. It writes the same line at
    /// every focus change to the game too, with no device change (seen on a Legion Go 2, 2026-12-13), so on its own it
    /// never says the controller came back; only "PollState Changed from 0 to 1" does.
    /// </summary>
    internal sealed class SteamInputLog
    {
        private readonly string _path;
        private long _mark;

        private SteamInputLog(string path, long mark) { _path = path; _mark = mark; }

        /// <summary>The log from its current end, or null when Steam or its log isn't found.</summary>
        public static SteamInputLog? Open()
        {
            if (Library.GameSources.SteamPath() is not { } steam) return null;
            var path = Path.Combine(steam, "logs", "controller.txt");
            return Length(path) is long length ? new SteamInputLog(path, length) : null;
        }

        /// <summary>
        /// Since the mark, Steam opened the controller: with the mark taken right before a game is unfrozen, the controller
        /// came back while the game was running, which is all Steam Input needs (after a short standby the controller
        /// returns about a second after wake, when Scarlett has already unfrozen the game). Activation lines don't count:
        /// the resume itself brings the game to the front, and Steam writes one at every focus change. Steam's log can
        /// trail the real arrival by a moment, so the caller weighs this against its own sighting
        /// (<see cref="ControllerReturnRules"/>). With <paramref name="builtIn"/> (USB vendor and product), an opening of
        /// some other controller doesn't count. Moves the mark.
        /// </summary>
        public bool OpenedSinceMark(Func<ushort, ushort, bool>? builtIn = null)
        {
            bool opened = SteamInputLogLines.ShowsOpened(ReadNew(), builtIn, out var other);
            // Said, so a built-in controller Steam names by other ids than Scarlett knows shows up in one read of the log.
            if (!opened && other is { } ids)
                DebugLogger.Log($"[QuickResume] Steam opened controller {ids.Vid:x4}:{ids.Pid:x4} since the mark: not the built-in one, so not counted as it coming back");
            return opened;
        }

        public enum Outcome
        {
            /// <summary>Steam Input took the controller for the app.</summary>
            Took,
            /// <summary>The controller settled in Steam, but Steam Input took it for another app (<see cref="Result.App"/>).</summary>
            OtherApp,
            /// <summary>The controller settled in Steam with no activation at all.</summary>
            Settled,
            /// <summary>Steam was still opening and losing the controller when the time ran out.</summary>
            Unsettled,
        }

        public readonly record struct Result(Outcome Outcome, string? App = null);

        /// <summary>
        /// From the mark on, wait for Steam Input to take the controller for <paramref name="appId"/>, or for the controller
        /// to settle in Steam without that: open, with no further close, for <paramref name="quiet"/>. A reconnect doesn't
        /// show in Steam as one connect: the Ally's controller opened, failed and reopened a few times over about 6 s
        /// (2026-12-08), so silence soon after it says nothing. Gives up after <paramref name="limit"/>. Moves the mark.
        /// </summary>
        public async Task<Result> WaitForActivationAsync(string appId, TimeSpan quiet, TimeSpan limit)
        {
            var sw = Stopwatch.StartNew();
            string? other = null;
            bool open = false;
            var changed = TimeSpan.Zero;
            while (true)
            {
                foreach (var line in ReadNew().Split('\n'))
                {
                    if (SteamInputLogLines.ActivationApp(line) is { } app)
                    {
                        if (app == appId) return new(Outcome.Took, appId);
                        other = app;
                    }
                    else if (SteamInputLogLines.IsOpened(line)) { open = true; changed = sw.Elapsed; }
                    else if (SteamInputLogLines.IsClosed(line)) { open = false; changed = sw.Elapsed; }
                }
                if (open && sw.Elapsed - changed >= quiet) return other != null ? new(Outcome.OtherApp, other) : new(Outcome.Settled);
                if (sw.Elapsed >= limit) return other != null ? new(Outcome.OtherApp, other) : new(Outcome.Unsettled);
                await Task.Delay(200);
            }
        }

        /// <summary>What Steam wrote since the mark. Steam starts a new file when the log grows large: then from its start.</summary>
        private string ReadNew()
        {
            try
            {
                using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < _mark) _mark = 0;
                if (fs.Length == _mark) return "";
                fs.Position = _mark;
                var bytes = new byte[fs.Length - _mark];
                int read = fs.Read(bytes, 0, bytes.Length);
                // Up to the last complete line: Steam may be halfway through writing one.
                int end = Array.LastIndexOf(bytes, (byte)'\n', Math.Max(0, read - 1));
                if (end < 0) return "";
                _mark += end + 1;
                return Encoding.UTF8.GetString(bytes, 0, end + 1);
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        private static long? Length(string path)
        {
            try { return new FileInfo(path) is { Exists: true } f ? f.Length : null; }
            catch (Exception) { return null; }
        }
    }
}
