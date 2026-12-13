using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scarlett.Models;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The frame rate limit, per game. The AMD driver has one limit for everything (<see cref="AmdGraphics"/>), so
    /// Scarlett keeps the choices itself and writes the one that applies whenever the running game changes, the way the
    /// power limit follows the game: a game with Game preset on keeps its own limit (in its preset, GamePresets), every
    /// other game and everything outside games gets the default. Until a limit is chosen in Scarlett nothing is written, so a limit set in AMD's
    /// own software stays; after that Scarlett's choice is written over it at the next change of game.
    /// </summary>
    internal static class FrameLimit
    {
        private static readonly object Gate = new();
        private static int _wanted;
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            PowerService.Changed += ApplySoon;
            PowerService.ControlChanged += _ => ApplySoon();
            if (SettingsStore.Data.FrameLimitOnBeforeCap != null)
            {
                // What that build can have written is a target Dynamic had then. Recorded now, before a target can be
                // changed in this build: one changed later would make the old cap look like the player's own limit.
                if (SettingsStore.Data.FrameLimitCapTargets == null)
                {
                    SettingsStore.Data.FrameLimitCapTargets = DynamicTargetsNow();
                    SettingsStore.Save();
                }
                Volatile.Write(ref _capOwed, true);
                // A write the driver turned down is tried again once AMD Software's service runs: look again then.
                AmdGraphics.Changed += ApplySoon;
            }
            ApplySoon(); // a limit left in the driver by a game that was running when Scarlett last closed
        }

        // An earlier build's cap may still be in the driver (PutBackAfterOldCap): looked at with every check until settled.
        private static bool _capOwed;
        private static bool _capSaid;

        /// <summary>
        /// For a device that ran a development build of 0.2.6 in which Dynamic put its frame rate target over the
        /// driver's limit: that build saved what the driver had before, and may have been closed with its target still
        /// in the driver. The player's own limit goes back (the limit chosen in Scarlett, else exactly what the driver
        /// had). The saved value is dropped only once the driver reads as the player's limit, or as something that
        /// build can't have written (the player changed it since): a write the driver turns down, as the Legion Go 2's
        /// does until AMD Software's service runs, is tried again at every check. Nothing sets the saved value any
        /// more. Under <see cref="Gate"/>, off the UI thread.
        /// </summary>
        private static void PutBackAfterOldCap()
        {
            var d = SettingsStore.Data;
            if (d.FrameLimitOnBeforeCap is not bool on)
            {
                Volatile.Write(ref _capOwed, false);
                return;
            }
            try
            {
                var before = new FrameRateLimits.Before(on, d.FrameLimitFpsBeforeCap);
                var caps = d.FrameLimitCapTargets ?? DynamicTargetsNow();
                int? chosen = Target();
                var driver = AmdGraphics.Read().FrameLimit;
                var (what, back) = FrameRateLimits.AfterOldCap(driver.Supported, driver.On, driver.Fps, chosen, before, caps);
                if (what == FrameRateLimits.OldCap.Write)
                {
                    if (!_capSaid) DebugLogger.Log($"[FrameLimit] {(back.On ? back.Fps + " FPS" : "off")} again: an earlier build left Dynamic's target in the driver ({driver.Fps} FPS)");
                    AmdGraphics.SetFrameLimit(back.On, back.Fps > 0 ? back.Fps : null);
                    driver = AmdGraphics.Read().FrameLimit;
                    what = FrameRateLimits.AfterOldCap(driver.Supported, driver.On, driver.Fps, chosen, before, caps).What;
                    if (what == FrameRateLimits.OldCap.Write && !_capSaid)
                        DebugLogger.Log("[FrameLimit] the driver did not take it; it is tried again at the next check");
                    _capSaid = true;
                }
                if (what is FrameRateLimits.OldCap.Wait or FrameRateLimits.OldCap.Write) return;
                DebugLogger.Log(what == FrameRateLimits.OldCap.Back
                    ? $"[FrameLimit] the driver has your limit again ({(driver.On ? driver.Fps + " FPS" : "off")}); the earlier build's saved value is dropped"
                    : $"[FrameLimit] the driver's limit was changed since an earlier build's cap ({(driver.On ? driver.Fps + " FPS" : "off")}): left as it is");
                d.FrameLimitOnBeforeCap = null;
                d.FrameLimitFpsBeforeCap = 0;
                d.FrameLimitCapTargets = null;
                SettingsStore.Save();
                Volatile.Write(ref _capOwed, false);
                AmdGraphics.Changed -= ApplySoon;
            }
            catch (System.Exception ex) { DebugLogger.Log($"[FrameLimit] putting the limit back after an earlier build's cap failed: {ex.Message}"); }
        }

        /// <summary>Every Dynamic target saved now: the default's and each game preset's, for both power sources (0: never chosen).</summary>
        private static System.Collections.Generic.List<int> DynamicTargetsNow()
        {
            var d = SettingsStore.Data;
            var targets = new System.Collections.Generic.List<int> { d.DefaultDynamicFpsBattery, d.DefaultDynamicFpsPlugged };
            foreach (var preset in d.GamePresets.Values.ToArray())
            {
                targets.Add(preset.DynamicFpsBattery);
                targets.Add(preset.DynamicFpsPlugged);
            }
            return targets.Distinct().ToList();
        }

        /// <summary>The running game whose preset the limit belongs to, or null: the default applies.</summary>
        private static Game? ProfileGame() =>
            PowerService.Supported && PowerService.ScarlettControl && PowerService.ForegroundGame is Game g && PowerService.HasProfile(g) ? g : null;

        private static int? GameLimit(Game? g) => g != null ? GamePresets.FrameLimit(g) : null;

        private static int? Target() => FrameRateLimits.Target(GameLimit(ProfileGame()), SettingsStore.Data.DefaultFrameLimit);

        private static int Of(AmdGraphics.FrameRate driver) => driver.On ? driver.Fps : 0;

        /// <summary>The default limit (0 = off): what the driver has until one is chosen in Scarlett.</summary>
        public static int Default(AmdGraphics.FrameRate driver) => SettingsStore.Data.DefaultFrameLimit ?? Of(driver);

        /// <summary>
        /// A limit chosen by the player (0 = off): for the running game when its Game preset is on, otherwise (or with
        /// <paramref name="asDefault"/>, as the menu over Home asks) as the default. Returns what to tell the player when
        /// the driver has no frame rate limit, or null.
        /// </summary>
        public static string? Set(int fps, bool asDefault = false)
        {
            var driver = AmdGraphics.Read().FrameLimit;
            if (!driver.Supported) return AmdGraphics.SetFrameLimit(fps > 0, fps > 0 ? fps : null);
            var d = SettingsStore.Data;
            var game = asDefault ? null : ProfileGame();
            d.DefaultFrameLimit = FrameRateLimits.DefaultAfter(d.DefaultFrameLimit, Of(driver), fps, game != null);
            if (game != null) GamePresets.SetFrameLimit(game, fps);
            SettingsStore.Save();
            DebugLogger.Log($"[FrameLimit] {game?.Name ?? "default"}: {(fps > 0 ? fps + " FPS" : "off")}");
            return Apply();
        }

        /// <summary>Writes the limit that applies now, and waits for it: after a change the player made, so what is shown next is true.</summary>
        public static string? Apply()
        {
            if (Target() is not int target) return null;
            Volatile.Write(ref _wanted, target);
            lock (Gate)
            {
                if (Volatile.Read(ref _capOwed)) PutBackAfterOldCap();
                return Write(target);
            }
        }

        /// <summary>The same off the calling thread, for a change of game: the last limit asked for is the one left in the driver.</summary>
        private static void ApplySoon()
        {
            bool owed = Volatile.Read(ref _capOwed);
            bool write = Target() is int;
            if (Target() is int target) Volatile.Write(ref _wanted, target);
            else if (!owed) return;
            Task.Run(() =>
            {
                lock (Gate)
                {
                    if (owed) PutBackAfterOldCap();
                    if (write) Write(Volatile.Read(ref _wanted));
                }
            });
        }

        private static string? Write(int target)
        {
            var driver = AmdGraphics.Read().FrameLimit;
            if (!driver.Supported || Of(driver) == target) return null;
            DebugLogger.Log($"[FrameLimit] {(target > 0 ? target + " FPS" : "off")} (was {(driver.On ? driver.Fps + " FPS" : "off")})");
            return AmdGraphics.SetFrameLimit(target > 0, target > 0 ? target : null);
        }
    }
}
