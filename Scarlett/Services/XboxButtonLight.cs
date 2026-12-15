using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// The light in the Xbox button of the ROG Xbox Ally X20. It is a bit of the controller chip's power-state mask
    /// (<see cref="StickLightingReports.LightPower"/>), and the chip doesn't keep it: it comes back dark when the chip
    /// restarts (the device starts or wakes), and Armoury Crate sends it again. With Scarlett in control nothing did,
    /// so the button stayed dark. Rules:
    /// <list type="bullet">
    /// <item>Only on the X20, the one model the report is known on.</item>
    /// <item>Only while Scarlett may set the lights (<see cref="AllyLighting.HeldBy"/>): in control, and no other
    /// control app running. Otherwise the light is that app's.</item>
    /// <item>On unless switched off in Settings → System. Unlike the rings it is written before anything was changed
    /// there: left alone, it would be dark.</item>
    /// <item>Sent when <see cref="AllyLighting"/> writes the rings again (start, chip reset, wake, Scarlett gets the
    /// lights back), before them; dark while download mode has the screen off.</item>
    /// </list>
    /// Every write blocks for a few milliseconds and logs its failure instead of throwing: off the UI thread only.
    /// </summary>
    internal static class XboxButtonLight
    {
        private static volatile bool _dark;

        public static bool Supported => AllyModel.Current?.BoardPrefix == AllyModel.XboxAllyX20Board;

        /// <summary>What Settings shows: on until the user switches it off.</summary>
        public static bool On => SettingsStore.Data.XboxButtonLight ?? true;

        /// <summary>
        /// Whether the button is lit now: the bit every power-state mask sends (<see cref="Devices.AllyAuraLights.SendLitStates"/>
        /// sends the mask with the rings too). False on every other model.
        /// </summary>
        public static bool Lit => Supported && On && !_dark;

        /// <summary>The user switched the light (already saved): write it now, then the rings as Armoury Crate does.</summary>
        public static void Changed() => _ = Task.Run(() =>
        {
            Write("changed in Settings");
            if (SettingsStore.Data.StickLighting != null) AllyLighting.Changed();
        });

        /// <summary>Download mode's screen-off: the button goes dark with the screen and comes back after.</summary>
        public static void SetDark(bool dark)
        {
            if (_dark == dark) return;
            _dark = dark;
            Write(dark ? "dark with the screen" : "back on with the screen");
        }

        /// <summary>Send the light as set. True when the chip took it.</summary>
        public static bool Write(string why)
        {
            try
            {
                // Held with the rings on a safe start (SafeStart).
                if (!Supported || SafeStart.Active) return false;
                if (AllyLighting.HeldBy() is { } held)
                {
                    DebugLogger.Log($"[Lighting] Xbox button light not written ({why}): {held.Name} has the lights");
                    return false;
                }
                bool on = Lit;
                // The rings' bits as the rings are set (dark asleep when they are off), so this mask never undoes theirs.
                var report = StickLightingReports.LightPower(StickLightingReports.RingsLitBesidesAwake(SettingsStore.Data.StickLighting), on);
                if (AllyController.Send(new[] { report }, "Xbox button light") is not { } taken)
                {
                    DebugLogger.Log($"[Lighting] Xbox button light not written ({why}): the controller wasn't found");
                    return false;
                }
                DebugLogger.Log($"[Lighting] Xbox button light {(on ? "on" : "off")} ({why}): {StickLightingReports.Describe(report, 5)}: {(taken[0] ? "ok" : "refused")}");
                return taken[0];
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] writing the Xbox button light failed ({why}): {ex.Message}");
                return false;
            }
        }
    }
}
