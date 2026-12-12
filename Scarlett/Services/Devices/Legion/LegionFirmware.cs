using Scarlett.Services.Power;
using System;
using System.IO;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Scarlett's fan and charge-limit writes on a Legion Go, experimental: what is chosen, what was written, and writing
    /// it again when the firmware may have dropped it. Every write goes through <see cref="LegionLink"/> (on its queue).
    /// <list type="bullet">
    /// <item>Nothing is written at startup: only when the user picks a value, and the fan choice again once Scarlett has
    /// Custom mode back (taking control, a mode change behind its back, resume from sleep), since the firmware drops the
    /// fan curve on a mode change or sleep (GoPilot, FanCurve.cs).</item>
    /// <item>Automatic puts back what Scarlett changed: full speed off, and on a model with fan curves the factory curve
    /// (Custom mode entered again, as GoPilot does). Handing the device back to Legion Space turns full speed off inside
    /// the handoff (<see cref="FullFanOffOnHandBack"/>).</item>
    /// <item>The charge limit is remembered as asked (ScarlettSettingsData.ChargeLimit), not read back: the firmware's
    /// reading can't be trusted on every model (GoPilot, LenovoWmi.GetChargeLimit).</item>
    /// </list>
    /// </summary>
    internal static class LegionFirmware
    {
        private static readonly object Gate = new();
        private static bool? _fullWritten, _curveWritten;

        /// <summary>Full fan speed and a fan curve of Scarlett's are in force, kept on disk so a restart still puts them back.</summary>
        private static string MemoryPath
        {
            get
            {
                string folder;
                try { folder = Windows.Storage.ApplicationData.Current.LocalFolder.Path; }
                catch { folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett"); }
                return Path.Combine(folder, "legion-firmware.txt");
            }
        }

        private static void Load()
        {
            if (_fullWritten != null) return;
            bool full = false, curve = false;
            try
            {
                if (File.Exists(MemoryPath))
                    foreach (var line in File.ReadAllLines(MemoryPath))
                    {
                        if (line.Trim() == "fullSpeed=1") full = true;
                        if (line.Trim() == "curve=1") curve = true;
                    }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] firmware memory not readable: {ex.Message}"); }
            _fullWritten = full;
            _curveWritten = curve;
        }

        private static void Remember(bool? full = null, bool? curve = null)
        {
            lock (Gate)
            {
                Load();
                if (full is bool f) _fullWritten = f;
                if (curve is bool c) _curveWritten = c;
                if (LegionModel.PreviewProduct != null) return;
                try { File.WriteAllText(MemoryPath, $"fullSpeed={(_fullWritten == true ? 1 : 0)}\ncurve={(_curveWritten == true ? 1 : 0)}\n"); }
                catch (Exception ex) { DebugLogger.Log($"[Legion] firmware memory not saved: {ex.Message}"); }
            }
        }

        /// <summary>Scarlett turned full fan speed on and hasn't turned it off: the handoff to Legion Space turns it off.</summary>
        internal static bool FullFanOffOnHandBack
        {
            get { lock (Gate) { Load(); return _fullWritten == true; } }
        }

        /// <summary>The handoff to Legion Space went through: whatever Scarlett had written is Legion Space's now.</summary>
        internal static void HandedBack() => Remember(full: false, curve: false);

        private static LegionModel? Model => LegionModel.Current;
        private static bool Curves => Model?.FanCurveFloor != null;

        /// <summary>The fan choice saved on this device (Automatic when it is another device's, or a curve on a model without them).</summary>
        internal static string FanChoice => LegionFanChoices.Normalize(SettingsStore.Data.FanMode, Curves);

        // ── Fan ─────────────────────────────────────────────────────────

        /// <summary>Write a fan choice, on the queue.</summary>
        internal static void ApplyFan(string choice) => LegionLink.Queue(() => ApplyFanNow(LegionFanChoices.Normalize(choice, Curves)));

        /// <summary>
        /// Write the fan choice again (nothing for Automatic): the firmware went back to Custom mode, Scarlett took control,
        /// or the device woke. Called on the queue.
        /// </summary>
        internal static void FanAgainNow(string why)
        {
            string choice = FanChoice;
            if (choice == LegionFanChoices.Automatic) return;
            DebugLogger.Log($"[Legion] fan mode {choice} written again: {why}");
            ApplyFanNow(choice);
        }

        /// <summary>The 15 s check read full fan speed as <paramref name="full"/>: write the choice again if the firmware dropped it.</summary>
        internal static void CheckFullSpeed(uint? full)
        {
            if (full == 0 && FanChoice == LegionFanChoices.FullSpeed) FanAgainNow("full fan speed was off");
        }

        private static void ApplyFanNow(string choice)
        {
            Load();
            if (!LegionLink.Ready) { DebugLogger.Log($"[Legion] fan mode {choice} not written: {LegionLink.Kind}"); return; }
            if (choice == LegionFanChoices.FullSpeed)
            {
                if (Send("fanfull 1", "full fan speed on")) Remember(full: true);
                return;
            }
            if (_fullWritten == true && Send("fanfull 0", "full fan speed off")) Remember(full: false);
            if (LegionFanChoices.IsCurve(choice) && Model?.FanCurveFloor is { } floor)
            {
                var curve = LegionFanTable.Preset(choice, floor);
                if (Send("fantable " + LegionFanTable.Format(curve), $"fan curve {choice}")) Remember(curve: true);
                return;
            }
            // Automatic: the factory curve back where Scarlett wrote one. Entering Custom mode again may reset the limits,
            // so they are written again right after.
            if (_curveWritten == true && Curves && Send("fanreset", "factory fan curve back"))
            {
                Remember(curve: false);
                LegionPower.WriteAgainNow("the factory fan curve was put back");
            }
        }

        // ── Charge limit ────────────────────────────────────────────────

        /// <summary>
        /// Set the charge limit (80 or 100), on the queue. False when it can't be sent now (logged); true once it is on its
        /// way. The caller remembers the choice: the firmware's reading isn't trusted.
        /// </summary>
        internal static bool SetCharge(int percent)
        {
            if (LegionCharge.ValueFor(percent) is not uint value)
            {
                DebugLogger.Log($"[Legion] charge limit {percent}% isn't one the firmware has (80 or 100)");
                return false;
            }
            if (!LegionLink.Ready)
            {
                DebugLogger.Log($"[Legion] charge limit {percent}% not set: {LegionLink.Kind}");
                return false;
            }
            DebugLogger.Log($"[Legion] charge limit → {percent}% (experimental)");
            LegionLink.Queue(() => Send($"charge {value}", $"charge limit {percent}%"));
            return true;
        }

        // ── The sender ──────────────────────────────────────────────────

        /// <summary>One request, its answer logged. True when the firmware took it.</summary>
        private static bool Send(string command, string what)
        {
            if (LegionLink.Kind == LegionLinkKind.Preview) { DebugLogger.Log($"[Legion] preview: would write {what} ({command})"); return true; }
            string? answer = LegionLink.Call(command);
            DebugLogger.Log($"[Legion] {what}: {answer ?? "no answer"}");
            return LegionHelperProtocol.IsOk(answer);
        }
    }
}
