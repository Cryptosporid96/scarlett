using Microsoft.UI.Dispatching;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Extensions
{
    // Start-up, safe mode and recovery (docs/theme-packages.md, step 6): the theme this start draws, decided once in
    // App.OnLaunched before any window is built, and the one place every arrangement takes it and Scarlett Default from.
    internal static partial class ActiveTheme
    {
        /// <summary>Scarlett started with <c>--safe-mode</c> (read in Program.Main before anything that depends on the theme).</summary>
        public static bool SafeMode { get; private set; }

        /// <summary>The theme this start draws and, when the picked theme isn't it, which and why (<see cref="ThemeStartState"/>).</summary>
        public static ThemeStartState Start { get; private set; } = ThemeStartState.ScarlettDefault;

        /// <summary>The ID of the theme drawn since this start.</summary>
        public static string InUseId => Start.ThemeId;

        /// <summary>
        /// The theme this start draws, loaded and validated once, or null for Scarlett Default. No device yet: the shell
        /// gives it its own (<see cref="ThemeStartState.Sources"/>).
        /// </summary>
        public static ThemeLoadResult? Loaded => Start.Loaded;

        /// <summary>
        /// The picked theme that this start doesn't draw, for its row on the Themes page, or null: two unfinished starts
        /// in a row (<see cref="ThemeStartNote.FellBack"/>, the selection has moved off it), missing or failing
        /// validation (<see cref="ThemeStartNote.CantBeUsed"/>) or written for a newer Scarlett
        /// (<see cref="ThemeStartNote.NeedsNewerScarlett"/>), both with the selection kept. Safe mode isn't one: the page
        /// shows its own state.
        /// </summary>
        public static (string Id, ThemeStartNote Why)? NotUsedAtStart => Start.TellsPlayer ? (Start.NotUsedId!, Start.Note) : null;

        /// <summary>Program.Main: this start was asked for <c>--safe-mode</c>.</summary>
        internal static void UseSafeMode() => SafeMode = true;

        /// <summary>
        /// Decides the theme this start draws (<see cref="ThemeStart.Choose"/>), before the token values are applied and
        /// any window is built. Safe mode, a Debug build's development theme, or the store's selection. Logged with
        /// the time it took.
        /// </summary>
        public static void Begin()
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                Start = ThemeStart.Choose(() => Store, SafeMode, DevPreview.Theme, HomeArrangement.Bundled);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Themes] start: the store couldn't be read ({e.Message}); Scarlett Default");
                Start = ThemeStartState.ScarlettDefault;
            }
            if (Start != ThemeStartState.ScarlettDefault || SafeMode)
                DebugLogger.Log($"[Themes] start: {Start.ThemeId}{(SafeMode ? " (safe mode)" : "")}{(Start.NotUsedId is { } id ? $", not {id}: {Start.Note}" : "")}" +
                    $" in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
        }

        private static ThemeLoadResult? _scarlettDefault;

        /// <summary>
        /// Scarlett Default, loaded and validated once for every arrangement (the shell's frame first, with
        /// <paramref name="timings"/>, which its log line reports), with no device: each caller gives it the shell's.
        /// UI thread.
        /// </summary>
        public static ThemeLoadResult ScarlettDefault(LayoutTimings? timings = null) =>
            _scarlettDefault ??= ThemeStart.LoadScarlettDefault(Official, timings);

        private static readonly Func<string, IPackageFiles?> Official = OfficialThemes.In(typeof(ActiveTheme).Assembly);

        /// <summary>
        /// The shell read whether it is in front (<see cref="ThemeStore.ShellInFront"/>): a start that began behind a
        /// game doesn't count against the theme until Scarlett comes to the front. Nothing for a start that wrote no
        /// marker (safe mode, Scarlett Default, a development theme). UI thread; the marker is written at most twice a
        /// start, and after that each call only takes the store's lock.
        /// </summary>
        public static void ShellInFront(bool inFront)
        {
            if (Start.Marked) Store.ShellInFront(inFront);
        }

        /// <summary>The shell has been interactive for ten seconds: this start finished, so the marker goes, and what an operation that stopped half-way left is cleaned up. Off the UI thread.</summary>
        public static void ShellInteractive()
        {
            bool marked = Start.Marked;
            if (!marked && !Directory.Exists(Root)) return;
            _ = Task.Run(() =>
            {
                try
                {
                    if (marked) Store.ShellInteractive();
                    Store.CleanUp();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    DebugLogger.Log("[Themes] after start: " + e.Message);
                }
            });
        }

        /// <summary>A theme's name as the store lists it, or its ID.</summary>
        public static string NameOf(string id)
        {
            try
            {
                return Store.List().FirstOrDefault(t => t.Id == id)?.Name ?? id;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return id;
            }
        }

        /// <summary>The theme picked in the store that isn't an official one, or null: what safe mode's page offers to reset or remove.</summary>
        public static string? SelectedImported()
        {
            string selected = Store.SelectedId;
            return OfficialThemes.IsOfficial(selected) ? null : selected;
        }

        // ── Restarting ───────────────────────────────────────────────────────

        /// <summary>Settings → Extensions → Restart in safe mode: Scarlett starts again with Scarlett Default and safe mode's page.</summary>
        public static void RestartInSafeMode()
        {
            DebugLogger.Log("[Themes] restarting in safe mode");
            App.RestartApp(new StartArguments(SafeMode: true).ForRestart);
        }

        /// <summary>Safe mode's Restart normally: Scarlett starts again with the selected theme.</summary>
        public static void RestartNormally()
        {
            DebugLogger.Log("[Themes] restarting normally");
            App.RestartApp();
        }

        /// <summary>
        /// Reset theme (safe mode's page, the recovery panel): selects Scarlett Default; the theme stays installed. True
        /// when the selection was written.
        /// </summary>
        public static bool ResetToDefault()
        {
            var result = Store.Select(ThemeLoader.DefaultId);
            DebugLogger.Log($"[Themes] reset to Scarlett Default: {result}");
            return result == StoreResult.Done;
        }

        // ── Opening a .scarlett-theme from File Explorer ─────────────────────

        private static string? _pendingImport;
        private static Action<string>? _importRequested;

        /// <summary>
        /// A <c>.scarlett-theme</c> opened from File Explorer (the file type association), on the UI thread, with its
        /// full path: the Themes page imports it. A file opened before anything listens (Scarlett started by opening it)
        /// is kept and handed to the first listener as it subscribes, so subscribing once when the shell is built is
        /// enough. Each file is handed over once.
        /// </summary>
        public static event Action<string>? ImportRequested
        {
            add
            {
                _importRequested += value;
                if (value != null && TakePendingImport() is { } path)
                    DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() => value(path));
            }
            remove => _importRequested -= value;
        }

        /// <summary>The file waiting for a listener, taken (null when none is waiting).</summary>
        public static string? TakePendingImport()
        {
            string? path = _pendingImport;
            _pendingImport = null;
            return path;
        }

        /// <summary>Program and App: a <c>.scarlett-theme</c> or <c>.scarlett-plugin</c> was opened. UI thread once the shell is up; any thread before.</summary>
        internal static void OfferImport(string path)
        {
            DebugLogger.Log($"[Extensions] opened from File Explorer: {Path.GetFileName(path)}");
            if (_importRequested is { } listeners) listeners(path);
            else _pendingImport = path;
        }
    }
}
