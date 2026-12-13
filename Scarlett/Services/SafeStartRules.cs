using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Scarlett.Services
{
    /// <summary>A start that found the run before it had ended uncleanly, and the game in front at that start ("" for none).</summary>
    internal readonly record struct UncleanStart(DateTime At, string Game);

    /// <summary>
    /// What a start decided (<see cref="SafeStartRules.Decide"/>): whether it is a safe start, how many unclean exits with
    /// the same game in front were counted, and how long ago the first of them was.
    /// </summary>
    internal readonly record struct SafeStartDecision(bool On, int Count, TimeSpan Span);

    /// <summary>What a run wrote at its start (LocalState\run-marker): its process, when it started and the app's version.</summary>
    internal readonly record struct RunMarker(int Pid, DateTime Started, string Version);

    /// <summary>
    /// A running process as the close check sees it: its name as Windows lists it (Process.ProcessName: the file name
    /// without ".exe") and its full path, null when it can't be read (a protected process).
    /// </summary>
    internal readonly record struct RunningProcess(string Name, string? Path);

    /// <summary>
    /// The decisions of SafeStart, free of Windows calls so they are tested: which program in front counts as a game,
    /// the list of unclean starts as it is kept, and whether this start holds back the optional in-game work. A start is
    /// a safe start when the runs before it ended uncleanly at least <see cref="Needed"/> times within
    /// <see cref="Window"/>, each time with the same game in front as now. A start with no game in front never is: what
    /// would be held is work done for the game in front, and a loop with nothing in front isn't one this guards against.
    /// </summary>
    internal static class SafeStartRules
    {
        /// <summary>How many unclean exits with the same game in front make a safe start (the one just found counts).</summary>
        public const int Needed = 2;

        /// <summary>How many unclean starts the list keeps.</summary>
        public const int Kept = 5;

        /// <summary>How far back an unclean exit counts.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The key a program in front is counted under: its path in lower case, or "" when it isn't a game: nothing in
        /// front, Scarlett itself (<paramref name="ownProgram"/>: the power button daemon is the same program), or
        /// anything in the Windows folder (File Explorer and the shell, Task Manager). A program whose window doesn't
        /// answer is counted like any other (SafeStart reads the window behind Windows' "not responding" ghost).
        /// </summary>
        public static string GameKey(string? program, string ownProgram, string windowsFolder)
        {
            if (string.IsNullOrWhiteSpace(program)) return "";
            string path = program.Trim();
            if (string.Equals(path, ownProgram, StringComparison.OrdinalIgnoreCase)) return "";
            string windows = windowsFolder.TrimEnd('\\', '/');
            if (windows.Length > 0 && path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return "";
            return path.ToLowerInvariant();
        }

        /// <summary>The list with <paramref name="latest"/> added, oldest first, the last <see cref="Kept"/> kept.</summary>
        public static List<UncleanStart> Add(IEnumerable<UncleanStart> earlier, UncleanStart latest)
        {
            var all = earlier.Append(latest).OrderBy(s => s.At).ToList();
            return all.Skip(Math.Max(0, all.Count - Kept)).ToList();
        }

        /// <summary>
        /// Whether this start, with <paramref name="game"/> in front (a <see cref="GameKey"/>), holds back the optional
        /// in-game work: <paramref name="starts"/> (the one just found included) has at least <see cref="Needed"/>
        /// entries with that game from the last <see cref="Window"/> before <paramref name="now"/>. Off for "": no game.
        /// </summary>
        public static SafeStartDecision Decide(IReadOnlyList<UncleanStart> starts, DateTime now, string? game)
        {
            if (string.IsNullOrEmpty(game)) return new SafeStartDecision(false, 0, TimeSpan.Zero);
            var counted = starts.Where(s => s.At <= now && now - s.At <= Window && string.Equals(s.Game, game, StringComparison.OrdinalIgnoreCase)).ToList();
            var span = counted.Count == 0 ? TimeSpan.Zero : now - counted.Min(s => s.At);
            return new SafeStartDecision(counted.Count >= Needed, counted.Count, span);
        }

        /// <summary>How many unclean starts in the list are from the last <see cref="Window"/>, whatever was in front (for the log).</summary>
        public static int Recent(IReadOnlyList<UncleanStart> starts, DateTime now) => starts.Count(s => s.At <= now && now - s.At <= Window);

        /// <summary>
        /// The run before ended for an update rather than a failure: its marker names another version of Scarlett (an update
        /// installed over it ends it without its own clean exit). An unreadable or older marker without a version doesn't say.
        /// </summary>
        public static bool EndedForUpdate(RunMarker? left, string version) =>
            left is { } marker && marker.Version.Length > 0 && version.Length > 0 && !string.Equals(marker.Version, version, StringComparison.Ordinal);

        // ── Lifting it ────────────────────────────────────────────────

        /// <summary>
        /// Whether the game a safe start began behind (<paramref name="game"/>: its full path) has closed: the process that
        /// was in front has exited (<paramref name="processAlive"/> false; one frozen by Quick Resume hasn't), and nothing
        /// in <paramref name="running"/> is the same program (<see cref="IsSameProgram"/>), as when the game restarted
        /// itself or a launcher handed over to it under another process.
        /// </summary>
        public static bool GameClosed(bool processAlive, string game, IEnumerable<RunningProcess> running) =>
            !processAlive && !running.Any(p => IsSameProgram(p, game));

        /// <summary>
        /// A running process is the program <paramref name="game"/> (its full path): the same path, or the same name where
        /// the path can't be read. That one is taken for the game, so the hold isn't lifted under a game that runs on.
        /// </summary>
        public static bool IsSameProgram(RunningProcess process, string game)
        {
            string file = Path.GetFileName(game.Trim());
            if (!string.Equals(process.Name, Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(process.Name, file, StringComparison.OrdinalIgnoreCase)) return false;
            return process.Path == null || string.Equals(process.Path.Trim(), game.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// No game is in front, so a safe start whose game has closed may be lifted: no window in front (<paramref name="pid"/>
        /// 0), or a program <see cref="GameKey"/> doesn't count (Scarlett, the Windows folder). A window whose program
        /// can't be read (<paramref name="program"/> null with a process) is taken for a game.
        /// </summary>
        public static bool NoGameInFront(string? program, int pid, string ownProgram, string windowsFolder) =>
            program == null ? pid == 0 : GameKey(program, ownProgram, windowsFolder).Length == 0;

        // ── The files ─────────────────────────────────────────────────

        /// <summary>The list as LocalState\unclean-starts.json keeps it: [{"at": UTC time, "game": key}], oldest first.</summary>
        public static string WriteList(IEnumerable<UncleanStart> starts)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartArray();
                foreach (var s in starts)
                {
                    json.WriteStartObject();
                    json.WriteString("at", s.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                    json.WriteString("game", s.Game);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>The list read back; entries that can't be read are left out, and a file that can't be read is an empty list.</summary>
        public static List<UncleanStart> ReadList(string? text)
        {
            var starts = new List<UncleanStart>();
            if (string.IsNullOrWhiteSpace(text)) return starts;
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return starts;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.String
                        || !DateTime.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)) continue;
                    string game = item.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : "";
                    starts.Add(new UncleanStart(when.ToUniversalTime(), game));
                }
            }
            catch (JsonException) { }
            return starts;
        }

        /// <summary>The run marker's text.</summary>
        public static string WriteMarker(RunMarker marker)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("pid", marker.Pid);
                json.WriteString("started", marker.Started.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                json.WriteString("version", marker.Version);
                json.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>A run marker read back, or null when it can't be (a run that ended while writing it still counts as unclean).</summary>
        public static RunMarker? ReadMarker(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                int pid = root.TryGetProperty("pid", out var p) && p.TryGetInt32(out int id) ? id : 0;
                var started = root.TryGetProperty("started", out var s) && s.ValueKind == JsonValueKind.String
                    && DateTime.TryParse(s.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when) ? when.ToUniversalTime() : DateTime.MinValue;
                string version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                return new RunMarker(pid, started, version);
            }
            catch (JsonException) { return null; }
        }
    }
}
