using System;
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
    ///
    /// One thing goes over all of that: the cap of a way of control (<see cref="Cap"/>). While Dynamic's rule is at work
    /// for a game the driver's limit is its frame rate target, so no frame above the target is drawn. This class stays
    /// the only writer: under a cap the limits above are kept and shown as the player's own (<see cref="Own"/>) but not
    /// written, and when the cap ends the driver gets back what it would have had without it. What the driver had
    /// before the cap is saved in the settings first, so a crash or a closed Scarlett puts it back at the next start.
    /// </summary>
    internal static class FrameLimit
    {
        private static readonly object Gate = new();
        private static int _wanted;
        private static bool _started;
        // The cap asked for (0: none), and what became of the last one written: 1 held by the driver, -1 not.
        private static int _cap, _capHeld;
        private static string? _capSaid;

        /// <summary>A cap is asked for and the driver holds it. Any thread.</summary>
        internal static bool CapHeld => Volatile.Read(ref _cap) > 0 && Volatile.Read(ref _capHeld) == 1;
        /// <summary>A cap is asked for and the driver did not take it (no frame rate limit, a refused write, another rate). Any thread.</summary>
        internal static bool CapFailed => Volatile.Read(ref _cap) > 0 && Volatile.Read(ref _capHeld) == -1;

        private static FrameRateLimits.Before? Marker =>
            SettingsStore.Data.FrameLimitOnBeforeCap is bool on ? new FrameRateLimits.Before(on, SettingsStore.Data.FrameLimitFpsBeforeCap) : null;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            PowerService.Changed += ApplySoon;
            PowerService.ControlChanged += _ => ApplySoon();
            // A cap left in the driver by a Scarlett that crashed or was ended: the player's own limit first.
            // Not when a way has asked for a cap of its own meanwhile: that one keeps the saved value and ends it itself.
            if (Marker != null) Task.Run(() => { lock (Gate) if (Volatile.Read(ref _cap) == 0) EndCap("left by the last run of Scarlett"); });
            ApplySoon(); // a limit left in the driver by a game that was running when Scarlett last closed
        }

        /// <summary>Scarlett is closing: a cap in force is taken off before it goes, and waited for (a few driver calls).</summary>
        public static void ShutDown()
        {
            Volatile.Write(ref _cap, 0);
            if (Marker == null) return;
            try { lock (Gate) EndCap("Scarlett is closing"); }
            catch (Exception ex) { DebugLogger.Log($"[FrameLimit] the cap was not taken off: {ex.Message}"); }
        }

        /// <summary>
        /// The cap of a way of control: <paramref name="fps"/> above 0 puts the driver's limit at that rate for as long
        /// as it is asked for (asking again with the same rate costs nothing), 0 ends it and puts the player's own limit
        /// back. Written off the calling thread; <see cref="CapHeld"/> and <see cref="CapFailed"/> say how it went.
        /// </summary>
        internal static void Cap(int fps)
        {
            fps = Math.Max(0, fps);
            if (Interlocked.Exchange(ref _cap, fps) == fps) return;
            if (fps > 0) Volatile.Write(ref _capHeld, 0);
            Task.Run(() =>
            {
                try { lock (Gate) WriteCap(); }
                catch (Exception ex) { DebugLogger.Log($"[FrameLimit] cap: {ex.Message}"); }
            });
        }

        /// <summary>
        /// Look at the driver again while a cap is asked for (off the UI thread, every half minute by the way's samples):
        /// a write the driver first turned down may have been taken once AMD Software's service was started, and AMD's
        /// own software may have changed the limit meanwhile. Nothing is written.
        /// </summary>
        internal static void CheckCap()
        {
            int cap = Volatile.Read(ref _cap);
            if (cap <= 0) return;
            lock (Gate)
            {
                if (Volatile.Read(ref _cap) != cap) return;
                var driver = AmdGraphics.Read().FrameLimit;
                NoteCap(cap, driver.Supported && FrameRateLimits.CapHeld(driver.On, driver.Fps, cap),
                    !driver.Supported ? "the graphics driver has no frame rate limit" : $"the driver's limit reads {(driver.On ? driver.Fps + " FPS" : "off")}");
            }
        }

        /// <summary>The latest cap asked for, written (Gate held): the driver's own value is saved first, once per cap.</summary>
        private static void WriteCap()
        {
            int cap = Volatile.Read(ref _cap);
            if (cap <= 0)
            {
                EndCap("the way stopped");
                return;
            }
            var driver = AmdGraphics.Read().FrameLimit;
            if (!driver.Supported)
            {
                NoteCap(cap, false, "the graphics driver has no frame rate limit");
                return;
            }
            if (Marker == null)
            {
                var d = SettingsStore.Data;
                d.FrameLimitFpsBeforeCap = driver.Fps;
                d.FrameLimitOnBeforeCap = driver.On;
                SettingsStore.Save();
            }
            if (!FrameRateLimits.CapHeld(driver.On, driver.Fps, cap))
            {
                DebugLogger.Log($"[FrameLimit] {cap} FPS, Dynamic's target (was {(driver.On ? driver.Fps + " FPS" : "off")})");
                AmdGraphics.SetFrameLimit(true, cap);
                driver = AmdGraphics.Read().FrameLimit;
            }
            NoteCap(cap, FrameRateLimits.CapHeld(driver.On, driver.Fps, cap),
                driver.Min > 0 && cap < driver.Min || driver.Max > 0 && cap > driver.Max
                    ? $"{cap} FPS is outside the driver's range {driver.Min}–{driver.Max}"
                    : $"the driver did not take it (its limit reads {(driver.On ? driver.Fps + " FPS" : "off")})");
        }

        /// <summary>How the cap went: kept for the way to read, and said in the log when it changes.</summary>
        private static void NoteCap(int cap, bool held, string whyNot)
        {
            Volatile.Write(ref _capHeld, held ? 1 : -1);
            string say = held ? $"{cap} FPS held" : $"{cap} FPS not held: {whyNot}";
            if (say == _capSaid) return;
            _capSaid = say;
            DebugLogger.Log(held
                ? $"[FrameLimit] the driver holds Dynamic's target of {cap} FPS"
                : $"[FrameLimit] Dynamic's target of {cap} FPS is not the driver's limit: {whyNot}. Dynamic works from the frames above its target instead");
        }

        /// <summary>
        /// The cap ends (Gate held): the driver gets the limit chosen in Scarlett as it is now, else exactly what it had
        /// before the cap, and the saved marker goes. Nothing to do without a marker: no cap was written.
        /// </summary>
        private static void EndCap(string why)
        {
            _capSaid = null;
            Volatile.Write(ref _capHeld, 0);
            if (Marker is not { } before) return;
            var driver = AmdGraphics.Read().FrameLimit;
            if (driver.Supported)
            {
                var back = FrameRateLimits.AfterCap(Target(), before);
                if (driver.On != back.On || (back.Fps > 0 && driver.Fps != back.Fps))
                {
                    DebugLogger.Log($"[FrameLimit] {(back.On ? back.Fps + " FPS" : "off")} again ({why}; Dynamic's target was {(driver.On ? driver.Fps + " FPS" : "off")})");
                    AmdGraphics.SetFrameLimit(back.On, back.Fps > 0 ? back.Fps : null);
                }
            }
            var d = SettingsStore.Data;
            d.FrameLimitOnBeforeCap = null;
            d.FrameLimitFpsBeforeCap = 0;
            SettingsStore.Save();
        }

        /// <summary>
        /// The player's own limit given what the driver has (FrameRateLimits.Own): under a cap, not the cap. For the
        /// menu's row and tile and for the highest target Dynamic may take.
        /// </summary>
        internal static AmdGraphics.FrameRate Own(AmdGraphics.FrameRate driver)
        {
            if (!driver.Supported || Marker is not { } before) return driver;
            var own = FrameRateLimits.Own(driver.On, driver.Fps, Target(), before);
            return driver with { On = own.On, Fps = own.Fps };
        }

        /// <summary>The running game whose preset the limit belongs to, or null: the default applies.</summary>
        private static Game? ProfileGame() =>
            PowerService.Supported && PowerService.ScarlettControl && PowerService.ForegroundGame is Game g && PowerService.HasProfile(g) ? g : null;

        private static int? GameLimit(Game? g) => g != null ? GamePresets.FrameLimit(g) : null;

        private static int? Target() => FrameRateLimits.Target(GameLimit(ProfileGame()), SettingsStore.Data.DefaultFrameLimit);

        private static int Of(AmdGraphics.FrameRate driver) => driver.On ? driver.Fps : 0;

        /// <summary>The default limit (0 = off): what the driver has (under a cap: had) until one is chosen in Scarlett.</summary>
        public static int Default(AmdGraphics.FrameRate driver) => SettingsStore.Data.DefaultFrameLimit ?? Of(Own(driver));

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
            d.DefaultFrameLimit = FrameRateLimits.DefaultAfter(d.DefaultFrameLimit, Of(Own(driver)), fps, game != null);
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
            lock (Gate) return Write(target);
        }

        /// <summary>The same off the calling thread, for a change of game: the last limit asked for is the one left in the driver.</summary>
        private static void ApplySoon()
        {
            if (Target() is not int target) return;
            Volatile.Write(ref _wanted, target);
            Task.Run(() => { lock (Gate) Write(Volatile.Read(ref _wanted)); });
        }

        private static string? Write(int target)
        {
            // Under a cap the choice is kept and shown, not written: it comes back when the cap ends (EndCap).
            if (Volatile.Read(ref _cap) > 0 || Marker != null) return null;
            var driver = AmdGraphics.Read().FrameLimit;
            if (!driver.Supported || Of(driver) == target) return null;
            DebugLogger.Log($"[FrameLimit] {(target > 0 ? target + " FPS" : "off")} (was {(driver.On ? driver.Fps + " FPS" : "off")})");
            return AmdGraphics.SetFrameLimit(target > 0, target > 0 ? target : null);
        }
    }
}
