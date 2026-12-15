using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What Scarlett asks of a Legion controller, as steps: read what is there, log it, write, log the result. The
    /// bytes come from <see cref="LegionControllerReports"/> and go through <see cref="LegionHid.Send"/>, the one sender.
    /// Every method blocks for a few milliseconds per command (call off the UI thread) and never throws.
    /// <para>The 2025 firmware's commands (by product id, as the kernel driver speaks them) are tried first on 61EB–61EE.
    /// Handheld Daemon, Handheld Companion and LegionGoRemapper send the older commands to those ids, so when a read gets
    /// no answer at all, the older commands are sent for the rest of the run, and the log says so.</para>
    /// </summary>
    internal static class LegionController
    {
        private static volatile bool _newCommandsSilent;

        /// <summary>The command set to send a controller found with this protocol.</summary>
        private static LegionProtocol Speak(LegionProtocol device) =>
            device == LegionProtocol.Go2025 && _newCommandsSilent ? LegionProtocol.GoLegacy : device;

        private static LegionControllerSettings State => SettingsStore.Data.LegionController ??= new LegionControllerSettings();

        /// <summary>A read that went unanswered: on the 2025 firmware's ids, switch to the older commands for this run.</summary>
        private static void NoAnswer(LegionProtocol speaks, string what)
        {
            if (speaks != LegionProtocol.Go2025)
            {
                DebugLogger.Log($"[Legion] {what}: no answer from the controller");
                return;
            }
            _newCommandsSilent = true;
            DebugLogger.Log($"[Legion] {what}: the controller didn't answer the 2025 firmware's commands; sending the older Legion Go "
                + "commands from now on (Handheld Daemon, Handheld Companion and LegionGoRemapper send those on this firmware)");
        }

        private static bool AllTaken(LegionHid.Exchange exchange, IReadOnlyList<LegionCommand> commands) =>
            commands.Count > 0 && exchange.Results.Length == commands.Count
            && exchange.Results.Select((result, i) => result.Sent && (!commands[i].ExpectsReply || LegionControllerReports.Taken(result.Reply))).All(ok => ok);

        // ── Lights ──────────────────────────────────────────────────────

        /// <summary>
        /// The lights as the controller reports them, with the command set that reached it; the read is null on the
        /// older firmware (no read command) or when nothing answered. Null when the controller wasn't found.
        /// </summary>
        private static (LegionProtocol Speaks, LegionLightsRead? Read)? ReadLights(string why, bool withProfile)
        {
            LegionProtocol speaks = default;
            var exchange = LegionHid.Send($"{why}, reading the lights first", device =>
            {
                speaks = Speak(device);
                return LegionControllerReports.ReadLightsCommands(speaks);
            });
            if (exchange == null) return null;
            if (speaks == LegionProtocol.GoLegacy) return (speaks, null);
            byte? Value(int i) => exchange.Results.Length > i && exchange.Results[i].Reply is { Length: > 0 } data ? data[0] : null;
            byte? mode = Value(0), profile = Value(1), on = Value(2);
            if (mode == null && profile == null && on == null)
            {
                NoAnswer(speaks, $"{why}, reading the lights");
                return (Speak(exchange.Device), null);
            }
            byte[]? profileData = null;
            if (withProfile && profile is byte p && LegionControllerReports.ReadProfileCommand(speaks, p) is { } readProfile)
            {
                var read = LegionHid.Send($"{why}, reading light profile {p}", _ => new[] { readProfile });
                if (read?.Results[0].Reply is { Length: >= 6 } data) profileData = data[..6];
            }
            return (speaks, new LegionLightsRead(mode, profile, profileData, on is byte o ? LegionControllerReports.LightsOnOf(speaks, o) : null));
        }

        /// <summary>
        /// Shows a look: reads the lights first and logs them (the first time also keeping them as the original, see
        /// <see cref="LegionControllerSettings.LightsOriginal"/>), then writes. True when every command was taken (on the
        /// older firmware, which doesn't answer: sent).
        /// </summary>
        internal static bool SetLights(LegionLook look, string why)
        {
            var state = State;
            bool first = state.LightsOriginal == null;
            if (ReadLights(why, withProfile: first) is not { } read) return false;
            var (speaks, lights) = read;
            string seen = lights?.Describe()
                ?? (speaks == LegionProtocol.GoLegacy ? "can't be read (the older firmware has no read command)" : "no answer");
            if (first)
            {
                state.LightsOriginal = lights?.Describe() ?? "unreadable";
                SettingsStore.Save();
                DebugLogger.Log($"[Legion] the lights before Scarlett's first write: {seen}"
                    + (lights == null ? "; Scarlett can't put them back exactly" : ""));
            }
            else DebugLogger.Log($"[Legion] {why}: the lights read {seen}");
            bool custom = lights?.Mode is byte mode && !LegionControllerReports.IsCustomMode(speaks, mode);
            IReadOnlyList<LegionCommand> commands = Array.Empty<LegionCommand>();
            var exchange = LegionHid.Send(why, device => commands = LegionControllerReports.LightsCommands(Speak(device), look, custom));
            if (exchange == null) return false;
            bool ok = AllTaken(exchange, commands);
            DebugLogger.Log($"[Legion] {why}: " + (look.On
                    ? $"effect {StickLightingReports.Effects[Math.Clamp(look.Effect, 0, 3)].Id}, colour {look.R},{look.G},{look.B}, brightness {look.Percent}%"
                    : "lights off")
                + $" with the {Speak(exchange.Device)} commands: "
                + (ok ? Speak(exchange.Device) == LegionProtocol.GoLegacy ? "sent (this firmware doesn't answer)" : "taken" : "not all taken"));
            return ok;
        }

        /// <summary>Whether the lights are on, as the controller says; null where it can't say (older firmware, no answer, not found).</summary>
        internal static bool? ReadLightsOn(string why)
        {
            LegionProtocol speaks = default;
            var exchange = LegionHid.Send($"{why}, reading whether the lights are on", device =>
            {
                speaks = Speak(device);
                return LegionControllerReports.ReadLightsOnCommand(speaks) is { } c ? new[] { c } : Array.Empty<LegionCommand>();
            });
            bool? on = exchange?.Results is [{ Reply: [var value, ..] }] ? LegionControllerReports.LightsOnOf(speaks, value) : null;
            DebugLogger.Log($"[Legion] {why}: the lights read {(on is bool b ? b ? "on" : "off" : "unknown")}");
            return on;
        }

        // ── Vibration ───────────────────────────────────────────────────

        /// <summary>
        /// Sets a vibration strength, or (null) puts back what was there before Scarlett's first write: the strength read
        /// then, or, where it couldn't be read, <see cref="LegionControllerReports.LegacyRestore"/>. Reads first and logs
        /// what it found. True when done (nothing to put back counts).
        /// </summary>
        internal static bool SetVibration(LegionVibration? strength, string why)
        {
            var state = State;
            if (strength == null && !state.VibrationWritten) return true;
            LegionProtocol speaks = default;
            var read = LegionHid.Send($"{why}, reading the vibration first", device =>
            {
                speaks = Speak(device);
                return LegionControllerReports.ReadVibrationCommand(speaks) is { } c ? new[] { c } : Array.Empty<LegionCommand>();
            });
            if (read == null) return false;
            LegionVibration? current = null;
            if (speaks == LegionProtocol.Go2025)
            {
                if (read.Results is [{ Reply: [var value, ..] }]) current = LegionControllerReports.VibrationOf(speaks, value);
                else
                {
                    NoAnswer(speaks, $"{why}, reading the vibration");
                    speaks = Speak(read.Device);
                }
            }
            DebugLogger.Log($"[Legion] {why}: the vibration reads {current?.ToString() ?? (speaks == LegionProtocol.GoLegacy ? "unknown (the older firmware has no read command)" : "unknown")}");
            if (speaks == LegionProtocol.GoS)
            {
                DebugLogger.Log($"[Legion] {why}: the Legion Go S has no known vibration strength command; nothing written");
                return false;
            }

            LegionVibration target;
            if (strength is LegionVibration wanted)
            {
                if (!state.VibrationWritten)
                {
                    state.VibrationOriginal = current is LegionVibration c ? (int)c : null;
                    SettingsStore.Save();
                    DebugLogger.Log($"[Legion] the vibration before Scarlett's first write: {current?.ToString() ?? "unknown"}");
                }
                target = wanted;
            }
            else if (state.VibrationOriginal is int original && Enum.IsDefined(typeof(LegionVibration), original))
            {
                target = (LegionVibration)original;
                DebugLogger.Log($"[Legion] {why}: putting back the vibration read before Scarlett's first write, {target}");
            }
            else
            {
                // No read on this firmware, and none of the sources documents the level it ships with (see LegacyRestore).
                target = LegionControllerReports.LegacyRestore;
                DebugLogger.Log($"[Legion] {why}: the vibration before Scarlett's first write is unknown; setting {target}, "
                    + "the strongest, as Scarlett's 100% (no source documents the factory level)");
            }

            if (current == target)
            {
                DebugLogger.Log($"[Legion] {why}: the vibration is already {target}");
                Written(state, strength != null);
                return true;
            }
            IReadOnlyList<LegionCommand> commands = Array.Empty<LegionCommand>();
            var exchange = LegionHid.Send(why, device => commands = LegionControllerReports.VibrationCommands(Speak(device), target));
            if (exchange == null) return false;
            bool ok = AllTaken(exchange, commands);
            DebugLogger.Log($"[Legion] {why}: vibration {target} with the {Speak(exchange.Device)} commands: "
                + (ok ? Speak(exchange.Device) == LegionProtocol.GoLegacy ? "sent (this firmware doesn't answer)" : "taken" : "not taken"));
            if (ok) Written(state, strength != null);
            return ok;
        }

        // ── Touchpad ────────────────────────────────────────────────────

        /// <summary>
        /// Whether the touchpad is on, as the controller says, with the command set that reached it; the state is null on
        /// the older firmware (no read command) or when nothing answered. Null when the controller wasn't found.
        /// </summary>
        internal static (LegionProtocol Speaks, bool? On)? ReadTouchpad(string why)
        {
            LegionProtocol speaks = default;
            var exchange = LegionHid.Send($"{why}, reading the touchpad", device =>
            {
                speaks = Speak(device);
                return LegionControllerReports.ReadTouchpadCommand(speaks) is { } c ? new[] { c } : Array.Empty<LegionCommand>();
            });
            if (exchange == null) return null;
            bool? on = null;
            if (speaks == LegionProtocol.Go2025)
            {
                if (exchange.Results is [{ Reply: [var value, ..] }]) on = LegionControllerReports.TouchpadOnOf(speaks, value);
                else
                {
                    NoAnswer(speaks, $"{why}, reading the touchpad");
                    speaks = Speak(exchange.Device);
                }
            }
            DebugLogger.Log($"[Legion] {why}: the touchpad reads {(on is bool b ? b ? "on" : "off" : speaks == LegionProtocol.GoLegacy ? "unknown (the older firmware has no read command)" : "unknown")}");
            return (speaks, on);
        }

        /// <summary>
        /// Switches the touchpad on or off, reading it first (logged) and writing only where it differs or can't be read.
        /// True when the controller took it (on the older firmware, which doesn't answer: sent), or it already was so.
        /// </summary>
        internal static bool SetTouchpad(bool on, string why)
        {
            if (ReadTouchpad(why) is not { } read) return false;
            var (speaks, current) = read;
            if (speaks == LegionProtocol.GoS)
            {
                DebugLogger.Log($"[Legion] {why}: the Legion Go S has no known touchpad command; nothing written");
                return false;
            }
            if (current == on)
            {
                DebugLogger.Log($"[Legion] {why}: the touchpad is already {(on ? "on" : "off")}");
                return true;
            }
            IReadOnlyList<LegionCommand> commands = Array.Empty<LegionCommand>();
            var exchange = LegionHid.Send(why, device => commands = LegionControllerReports.TouchpadCommands(Speak(device), on));
            if (exchange == null) return false;
            bool ok = AllTaken(exchange, commands);
            DebugLogger.Log($"[Legion] {why}: touchpad {(on ? "on" : "off")} with the {Speak(exchange.Device)} commands: "
                + (ok ? Speak(exchange.Device) == LegionProtocol.GoLegacy ? "sent (this firmware doesn't answer)" : "taken" : "not taken"));
            return ok;
        }

        // ── Gamepad mode ────────────────────────────────────────────────

        /// <summary>
        /// The gamepad mode as the controller reports it: true XInput, false DirectInput, null unknown (no answer, another
        /// mode). Only the 2025 firmware's command, never the older ones. Null when the controller wasn't found or doesn't
        /// speak the 2025 firmware's commands.
        /// </summary>
        internal static bool? ReadGamepadMode(string why)
        {
            LegionProtocol speaks = default;
            var exchange = LegionHid.Send($"{why}, reading the gamepad mode", device =>
            {
                speaks = Speak(device);
                return LegionControllerReports.ReadGamepadModeCommand(speaks) is { } c ? new[] { c } : Array.Empty<LegionCommand>();
            });
            if (exchange == null || speaks != LegionProtocol.Go2025) return null;
            bool? xinput = exchange.Results is [{ Reply: [var value, ..] }] ? LegionControllerReports.XInputModeOf(speaks, value) : null;
            DebugLogger.Log($"[Legion] {why}: the gamepad mode reads {(xinput is bool x ? x ? "XInput" : "DirectInput" : "unknown")}");
            return xinput;
        }

        /// <summary>
        /// Writes the gamepad mode (2025 firmware only). True when the controller took it, false when it answered otherwise
        /// or not at all, null when nothing was written (no controller, or no command for it). The controller then leaves
        /// the bus and comes back with the other USB id, which takes about two seconds.
        /// </summary>
        internal static bool? SetGamepadMode(bool xinput, string why)
        {
            IReadOnlyList<LegionCommand> commands = Array.Empty<LegionCommand>();
            var exchange = LegionHid.Send(why, device =>
                commands = LegionControllerReports.GamepadModeCommand(Speak(device), xinput) is { } c ? new[] { c } : Array.Empty<LegionCommand>());
            if (exchange == null) return null;
            if (commands.Count == 0)
            {
                DebugLogger.Log($"[Legion] {why}: this controller has no known gamepad mode command; nothing written");
                return null;
            }
            bool ok = AllTaken(exchange, commands);
            DebugLogger.Log($"[Legion] {why}: gamepad mode {(xinput ? "XInput" : "DirectInput")} {(ok ? "taken" : "not taken")}");
            return ok;
        }

        // ── Back buttons ────────────────────────────────────────────────

        /// <summary>What a back button's remap write came to.</summary>
        internal enum RemapResult
        {
            /// <summary>The controller said it took it.</summary>
            Taken,
            /// <summary>Written, and no reply came (the older firmware documents none): taken as done.</summary>
            Unanswered,
            /// <summary>Both controllers refused it, or it couldn't be written.</summary>
            Refused,
            /// <summary>The controller's configuration collection wasn't found (detached, off).</summary>
            NotFound,
        }

        /// <summary>The controller each back button (by remap code) was taken on in this run, where that differs from what is assumed or was confirmed.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<byte, byte> _remapController = new();

        /// <summary>
        /// Sets a back button (its remap code) to send a controller button, or (null) disabled, with the remap command
        /// (<see cref="LegionControllerReports.Remap"/>), sent as it is whatever the firmware. Goes to the controller the
        /// button is on (<see cref="LegionControllerReports.RemapController"/>, or the one that took it before in this
        /// run); when that one refuses it, once to the other, which is then remembered for the button.
        /// </summary>
        internal static RemapResult SetBackButton(string name, byte button, GamepadInputId? target, string why)
        {
            if (LegionControllerReports.RemapAction(target) is not byte action)
            {
                DebugLogger.Log($"[Legion] {why}: {name} can't be set to {target} (no remap code)");
                return RemapResult.Refused;
            }
            string what = target is { } t ? $"{name} as {t}" : $"{name} disabled";
            byte first = _remapController.TryGetValue(button, out var known) ? known : LegionControllerReports.RemapController(button);
            var result = Write(first);
            if (result == RemapResult.Refused)
            {
                byte other = first == LegionControllerReports.LegacyLeft ? LegionControllerReports.LegacyRight : LegionControllerReports.LegacyLeft;
                DebugLogger.Log($"[Legion] {why}: the {Side(first)} controller refused {what}; trying the {Side(other)} one");
                result = Write(other);
                if (result == RemapResult.Taken) _remapController[button] = other;
            }
            else if (result == RemapResult.Taken) _remapController[button] = first;
            DebugLogger.Log($"[Legion] {why}: {what}: " + result switch
            {
                RemapResult.Taken => "taken",
                RemapResult.Unanswered => "sent, no reply (taken as done)",
                RemapResult.NotFound => "the controller wasn't found",
                _ => "refused",
            });
            return result;

            RemapResult Write(byte controller)
            {
                var exchange = LegionHid.Send(why, device => device == LegionProtocol.GoS
                    ? Array.Empty<LegionCommand>()
                    : new[] { LegionControllerReports.RemapCommand(controller, button, action, $"{what} ({Side(controller)})") });
                if (exchange == null) return RemapResult.NotFound;
                if (exchange.Results is not [var sent]) return RemapResult.Refused; // the Go S: no remap command known
                if (!sent.Sent) return RemapResult.Refused;
                return LegionControllerReports.RemapTaken(sent.Reply) switch
                {
                    true => RemapResult.Taken,
                    false => RemapResult.Refused,
                    null => RemapResult.Unanswered,
                };
            }

            static string Side(byte controller) => controller == LegionControllerReports.LegacyLeft ? "left" : "right";
        }

        private static void Written(LegionControllerSettings state, bool written)
        {
            if (state.VibrationWritten == written && written) return;
            state.VibrationWritten = written;
            // Put back: the next first write reads the device's own again.
            if (!written) state.VibrationOriginal = null;
            SettingsStore.Save();
        }
    }
}
