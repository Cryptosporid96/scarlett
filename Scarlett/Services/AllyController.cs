using Microsoft.Win32.SafeHandles;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Scarlett.Services.Devices;

namespace Scarlett.Services
{
    /// <summary>
    /// Writes button mappings to the Ally's controller chip (USB 0B05:1B4C on the Ally X and the Xbox Allys, 0B05:1ABE
    /// on the original ROG Ally), the way Armoury Crate does.
    /// Protocol from the Linux hid-asus Ally driver: feature report 0x5A on the vendor collection (usage page 0xFF31,
    /// usage 0x76), command 0x02 = set mapping for one button pair, written in the gamepad mode (command 0x01) the way
    /// G-Helper, Handheld Daemon and the Linux driver do (see Devices.AllyChipWrites). Each button gets one output: a controller button,
    /// or a keyboard key. Scarlett has the back buttons type keys, and the other buttons only while a Secondary-function
    /// paddle is held (SecondarySilence; Handheld Daemon maps A to Enter the same way, unverified by Scarlett on a
    /// device). The chip's second "macro" slot does nothing on this model (tested).
    /// Command 0x05 sets the trigger ranges (start, full, per trigger, in percent) on chips that report support for user
    /// calibration (command 0x0E answers 1 in byte 4). The chip forgets them when it resets, like the mappings.
    /// Commands 0x04 (stick dead zones), 0x06 and 0x1C (vibration strength) are built in <see cref="ControllerFeel"/>.
    /// </summary>
    internal static class AllyController
    {
        private const int ReportLength = 64;
        private const byte ReportId = 0x5A, CodePage = 0xD1, CmdSetMapping = 0x02, CmdCheckReady = 0x0A, CmdControllerDisabled = 0x0B;
        private const byte CmdSetTriggerRange = 0x05, CmdCheckUserCalSupport = 0x0E;
        private const byte CmdSetMode = 0x01, ModeGamepad = 0x01;
        private const byte TypeNone = 0, TypePad = 1, TypeKeyboard = 2;

        /// <summary>Pairs as the chip groups them: (pair index, first button, second button). Left back = M2 (first).</summary>
        private static readonly (byte Pair, GamepadInputId First, GamepadInputId Second)[] Pairs =
        {
            (0x01, GamepadInputId.DPadUp, GamepadInputId.DPadDown),
            (0x02, GamepadInputId.DPadLeft, GamepadInputId.DPadRight),
            (0x03, GamepadInputId.LS, GamepadInputId.RS),
            (0x04, GamepadInputId.LB, GamepadInputId.RB),
            (0x05, GamepadInputId.A, GamepadInputId.B),
            (0x06, GamepadInputId.X, GamepadInputId.Y),
            (0x08, GamepadInputId.BackLeft, GamepadInputId.BackRight),
        };

        /// <summary>Controller outputs the chip can produce.</summary>
        private static readonly Dictionary<GamepadInputId, byte> PadCodes = new()
        {
            [GamepadInputId.A] = 0x01, [GamepadInputId.B] = 0x02, [GamepadInputId.X] = 0x03, [GamepadInputId.Y] = 0x04,
            [GamepadInputId.LB] = 0x05, [GamepadInputId.RB] = 0x06, [GamepadInputId.LS] = 0x07, [GamepadInputId.RS] = 0x08,
            [GamepadInputId.DPadUp] = 0x09, [GamepadInputId.DPadDown] = 0x0A, [GamepadInputId.DPadLeft] = 0x0B, [GamepadInputId.DPadRight] = 0x0C,
            [GamepadInputId.LT] = 0x0D, [GamepadInputId.RT] = 0x0E,
        };

        /// <summary>Buttons whose output can be changed (triggers can't be remapped by the chip).</summary>
        public static readonly HashSet<GamepadInputId> Remappable = Pairs.SelectMany(p => new[] { p.First, p.Second }).ToHashSet();

        public static bool IsBackButton(GamepadInputId id) => id is GamepadInputId.BackLeft or GamepadInputId.BackRight;

        /// <summary>Outputs a button can be set to, in display order.</summary>
        public static readonly GamepadInputId[] Outputs =
        {
            GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y, GamepadInputId.LB, GamepadInputId.RB,
            GamepadInputId.LT, GamepadInputId.RT, GamepadInputId.LS, GamepadInputId.RS,
            GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft, GamepadInputId.DPadRight,
        };

        /// <summary>Windows virtual-key code → the chip's keyboard code (PS/2 set 2 style), for back buttons that type a key.</summary>
        private static readonly Dictionary<int, byte> KeyCodes = BuildKeyCodes();

        public static bool CanType(int vk) => KeyCodes.ContainsKey(vk);

        private static readonly Dictionary<byte, AllyChipWrites.PairMapping> _written = new();
        private static readonly object _lock = new();
        /// <summary>
        /// The gamepad mode was sent since the chip last came up (see <see cref="AllyChipWrites"/>): false at start, after
        /// the chip re-enumerates or goes missing, and after a wake (<see cref="ForgetMode"/>).
        /// </summary>
        private static bool _modeSet;

        /// <summary>
        /// What a button sends: a controller output (or Nothing), or else a key the chip types (0: none). Callers give
        /// the other buttons a key only to keep their press from the game (SecondarySilence).
        /// </summary>
        public readonly record struct Output(GamepadInputId Pad, int Key);

        /// <summary>
        /// Write every pair whose mapping differs from what was last written (or all of them when force is set).
        /// Runs on the caller's thread; takes a few milliseconds. Returns false if the controller wasn't found.
        /// </summary>
        public static bool Apply(Func<GamepadInputId, Output>? outputFor, TriggerRange? triggers = null, bool force = false, ChipFeel? feel = null)
        {
            lock (_lock)
            {
                if (force) { _written.Clear(); _writtenTriggers = null; ForgetFeel(); }
                using var h = OpenConfig();
                // Gone: it may come back reset, in its own mode.
                if (h == null) { _modeSet = false; return false; }
                if (!Ready(h)) { DebugLogger.Log("[Ally] controller never answered ready"); return false; }
                var wanted = new List<KeyValuePair<byte, AllyChipWrites.PairMapping>>(Pairs.Length);
                if (outputFor != null)
                    foreach (var (pair, first, second) in Pairs)
                    {
                        var a = Encode(first, outputFor(first));
                        var b = Encode(second, outputFor(second));
                        wanted.Add(new(pair, new AllyChipWrites.PairMapping(a.Type, a.Code, b.Type, b.Code)));
                    }
                // The mode only goes with a mapping of Scarlett's: with outputFor null another app has the buttons.
                var plan = AllyChipWrites.For(_modeSet || outputFor == null, _written, wanted);
                if (plan.SetMode)
                {
                    // Once per time the chip comes up, refused or not: a chip that refuses it isn't asked at every write.
                    // The Linux driver sends the trigger and stick settings again after a mode change too.
                    _modeSet = true;
                    _written.Clear(); _writtenTriggers = null; ForgetFeel();
                    bool taken = WriteGamepadMode(h);
                    DebugLogger.Log(taken ? "[Ally] gamepad mode set before the mapping" : $"[Ally] gamepad mode before the mapping failed: {Marshal.GetLastWin32Error()}");
                }
                if (triggers != null) WriteTriggers(h, triggers.Clamped());
                if (feel != null) WriteFeel(h, feel);
                if (outputFor == null) return true;
                foreach (var pair in plan.Pairs)
                {
                    var want = wanted.Find(w => w.Key == pair).Value;
                    var buf = new byte[ReportLength];
                    buf[0] = ReportId; buf[1] = CodePage; buf[2] = CmdSetMapping; buf[3] = pair; buf[4] = 0x2C;
                    Entry(buf, 5, want.Type, want.Code);     // first remap (16: first macro, unused)
                    Entry(buf, 27, want.Type2, want.Code2);  // second remap (38: second macro, unused)
                    if (HidD_SetFeature(h, buf, buf.Length)) _written[pair] = want;
                    else DebugLogger.Log($"[Ally] mapping pair {pair} failed: {Marshal.GetLastWin32Error()}");
                }
                return true;
            }
        }

        /// <summary>
        /// Disconnect the built-in controller and connect it again (the chip's "controller disabled" switch, as G-Helper
        /// uses it). Everything that reads the controller sees it unplugged and plugged back in, like after sleep: a game
        /// that was frozen through a real reconnect (Quick Resume) gets one while it's running, which is what brings
        /// Steam Input back in it. Takes about a second, blocks the caller. Returns false if the controller wasn't found
        /// or didn't come back on. The chip re-enumerates when switched, so the handle is reopened to switch it back on.
        /// </summary>
        public static bool Reconnect()
        {
            lock (_lock)
            {
                if (SwitchOff() is not bool wentOff) return false;
                // Switched on again whatever the off write said: see SwitchOff.
                System.Threading.Thread.Sleep(500);
                bool back = SwitchOn();
                if (!wentOff) DebugLogger.Log(back ? "[Ally] switched the controller on again after the failed disconnect" : "[Ally] the controller may be left off after the failed disconnect");
                return back;
            }
        }

        /// <summary>
        /// Switch the built-in controller off or on, the switch <see cref="Reconnect"/> uses (Enhanced sleep's download
        /// mode turns the controls off while the screen is dark). Switching on retries for up to 10 s while the chip
        /// re-enumerates, and forgets what was written, so write the mapping again afterwards (GameControllerMapping.Rewrite).
        /// Blocks the caller. Returns false if the controller wasn't found or didn't switch; after a switch-off that
        /// failed, the controller has been switched on again, so it is never left off behind a "false".
        /// </summary>
        public static bool SetEnabled(bool enabled)
        {
            lock (_lock)
            {
                if (enabled) return SwitchOn();
                if (SwitchOff() is not bool wentOff) return false;
                if (wentOff) return true;
                if (!SwitchOn()) DebugLogger.Log("[Ally] the controller may be left off after the failed disconnect");
                return false;
            }
        }

        /// <summary>
        /// The built-in gamepad is missing from Windows although the chip is there: something switched it off and never
        /// back on (a switch that failed halfway, a crash). Only judged on the Ally X and the Xbox Allys, whose gamepad
        /// is an interface of the same USB device as the chip.
        /// </summary>
        public static bool LeftOff()
        {
            lock (_lock)
            {
                bool chip = false, gamepad = false;
                foreach (var path in DevicePaths())
                {
                    if (!path.Contains("vid_0b05&pid_1b4c", StringComparison.OrdinalIgnoreCase)) continue;
                    chip = true;
                    if (path.Contains("&ig_", StringComparison.OrdinalIgnoreCase)) gamepad = true;
                }
                return chip && !gamepad;
            }
        }

        /// <summary>
        /// Windows has the built-in gamepad (its XInput HID collection, IG_ in the path) on the Ally's controller. False
        /// while it is switched off, by the chip or in Windows (<see cref="GamepadRestart"/>). Takes a few milliseconds.
        /// </summary>
        public static bool GamepadPresent()
        {
            lock (_lock)
                return DevicePaths().Any(p => p.Contains("&ig_", StringComparison.OrdinalIgnoreCase)
                    && (p.Contains("vid_0b05&pid_1b4c", StringComparison.OrdinalIgnoreCase) || p.Contains("vid_0b05&pid_1abe", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// The off switch. Null: the controller wasn't found. False: the chip is there but the write reported a failure.
        /// That doesn't mean the controller stayed on: the chip re-enumerates as it switches, and on the ROG Xbox Ally X
        /// the write has failed (error 31) with the gamepad gone from Windows all the same. So every caller switches
        /// the controller on again after a false.
        /// </summary>
        private static bool? SwitchOff()
        {
            using var h = OpenConfig();
            if (h == null) return null;
            if (HidD_SetFeature(h, SwitchReport(off: true), ReportLength)) return true;
            DebugLogger.Log($"[Ally] disconnecting the controller failed: {Marshal.GetLastWin32Error()}");
            return false;
        }

        private static bool SwitchOn()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                using (var h = OpenConfig())
                    if (h != null && HidD_SetFeature(h, SwitchReport(off: false), ReportLength)) break;
                if (sw.ElapsedMilliseconds > 10000)
                {
                    DebugLogger.Log($"[Ally] the controller didn't come back on: {Marshal.GetLastWin32Error()}");
                    return false;
                }
                System.Threading.Thread.Sleep(100);
            }
            _written.Clear(); _writtenTriggers = null; ForgetFeel(); _modeSet = false;
            return true;
        }

        private static byte[] SwitchReport(bool off)
        {
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = CmdControllerDisabled; buf[3] = 1; buf[4] = off ? (byte)2 : (byte)1;
            return buf;
        }

        /// <summary>
        /// Put the built-in controls in gamepad mode: command 0x01 with mode 1 (2 = WASD, 3 = mouse; the Linux hid-asus
        /// Ally driver's xpad modes, and what G-Helper writes when it switches). G-Helper's Auto controller mode leaves
        /// the chip in mouse mode outside games, and it stays there once G-Helper is ended. G-Helper writes its own button
        /// mapping too, so write Scarlett's again afterwards (GameControllerMapping.Rewrite).
        /// Takes a few milliseconds. Returns false if the controller wasn't found or didn't take it.
        /// </summary>
        public static bool SetGamepadMode()
        {
            lock (_lock)
            {
                using var h = OpenConfig();
                if (h == null || !Ready(h)) return false;
                if (!WriteGamepadMode(h))
                {
                    DebugLogger.Log($"[Ally] gamepad mode failed: {Marshal.GetLastWin32Error()}");
                    return false;
                }
                _written.Clear(); _writtenTriggers = null; ForgetFeel(); _modeSet = true;
                return true;
            }
        }

        /// <summary>Command 0x01 with mode 1 (gamepad), on a handle the caller has open and ready. True when the chip took it.</summary>
        private static bool WriteGamepadMode(SafeFileHandle h)
        {
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = CmdSetMode; buf[3] = 1; buf[4] = ModeGamepad;
            return HidD_SetFeature(h, buf, buf.Length);
        }

        /// <summary>
        /// The chip may have come up again by itself (a wake): the next mapping write sets the gamepad mode first and
        /// writes every pair (see <see cref="AllyChipWrites"/>).
        /// </summary>
        public static void ForgetMode()
        {
            lock (_lock) _modeSet = false;
        }

        /// <summary>
        /// Send ready-made reports to the chip in order (the stick lighting's, see AllyLighting), under the lock the
        /// mapping uses, so the two never interleave; the handles are closed again at once. 64-byte reports with id 0x5A
        /// go to the configuration collection, the mapping's. Reports with id 0x5D (ASUS's Aura id) go to whichever of
        /// the controller's vendor collections takes the first of them (found by trying it, remembered after), padded to
        /// that collection's feature length. Every report is tried, also after one is refused. Takes a few milliseconds.
        /// Returns whether each report was taken, or null if the controller wasn't found.
        /// </summary>
        public static bool[]? Send(IReadOnlyList<byte[]> reports, string what)
        {
            lock (_lock)
            {
                using var h = OpenConfig();
                if (h == null) return null;
                if (!Ready(h)) { DebugLogger.Log($"[Ally] controller never answered ready ({what})"); return null; }
                var taken = new bool[reports.Count];
                SafeFileHandle? aura = null;
                int auraLength = 0;
                bool auraLooked = false;
                try
                {
                    for (int i = 0; i < reports.Count; i++)
                    {
                        var report = reports[i];
                        if (report.Length == ReportLength && report[0] == ReportId) taken[i] = HidD_SetFeature(h, report, ReportLength);
                        else if (report.Length > 1 && report[0] == AuraReportId)
                        {
                            if (!auraLooked)
                            {
                                // The search sends this first report itself, to the collection that takes it.
                                auraLooked = true;
                                aura = OpenAura(report, out auraLength);
                                taken[i] = aura != null;
                                if (aura == null) DebugLogger.Log($"[Ally] {what}: no collection took report id 0x{AuraReportId:X2}");
                                continue;
                            }
                            if (aura != null) taken[i] = HidD_SetFeature(aura, Fit(report, auraLength), auraLength);
                        }
                        if (!taken[i])
                            DebugLogger.Log($"[Ally] {what}: report {i + 1} of {reports.Count} (0x{report.ElementAtOrDefault(0):X2} 0x{report.ElementAtOrDefault(1):X2}) failed: {Marshal.GetLastWin32Error()}");
                    }
                }
                finally { aura?.Dispose(); }
                return taken;
            }
        }

        private const byte AuraReportId = 0x5D;
        /// <summary>The collection that last took a 0x5D report: tried first next time.</summary>
        private static string? _auraPath;

        /// <summary>
        /// The controller's vendor collection (usage page 0xFF31) that takes <paramref name="first"/>, a 0x5D report,
        /// sent to each in turn (Windows refuses a report id a collection doesn't declare); the one last found first.
        /// Null if none took it. <paramref name="length"/>: that collection's feature report length.
        /// </summary>
        private static SafeFileHandle? OpenAura(byte[] first, out int length)
        {
            length = 0;
            var paths = DevicePaths().ToList();
            if (_auraPath != null && paths.Remove(_auraPath)) paths.Insert(0, _auraPath);
            foreach (var path in paths)
            {
                var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); continue; }
                if (HidD_GetPreparsedData(h, out var pd))
                {
                    HidP_GetCaps(pd, out var caps);
                    HidD_FreePreparsedData(pd);
                    int size = caps.FeatureReportByteLength;
                    if (caps.UsagePage == 0xFF31 && size > 1 && HidD_SetFeature(h, Fit(first, size), size))
                    {
                        if (_auraPath != path)
                            DebugLogger.Log($"[Ally] report id 0x{AuraReportId:X2} taken by the collection with usage 0x{caps.Usage:X2} ({size}-byte feature reports)");
                        _auraPath = path;
                        length = size;
                        return h;
                    }
                }
                h.Dispose();
            }
            _auraPath = null;
            return null;
        }

        /// <summary>A report cut or zero-padded to a collection's feature report length.</summary>
        private static byte[] Fit(byte[] report, int length)
        {
            var buf = new byte[length];
            Array.Copy(report, buf, Math.Min(report.Length, length));
            return buf;
        }

        internal static bool IsBuiltInGamepad(ushort vendorId, ushort productId) =>
            vendorId == 0x0B05 && productId is 0x1ABE or 0x1B4C;

        private static TriggerRange? _writtenTriggers;
        private static bool? _triggerSupport;

        /// <summary>
        /// Whether this controller's chip takes trigger ranges (asked once). Null when no Ally controller was found.
        /// Takes a few milliseconds the first time.
        /// </summary>
        public static bool? TriggersSupported
        {
            get
            {
                lock (_lock)
                {
                    if (_triggerSupport != null) return _triggerSupport;
                    using var h = OpenConfig();
                    if (h == null || !Ready(h)) return null;
                    _triggerSupport = Query(h, CmdCheckUserCalSupport) is byte[] reply && reply[4] == 0x01;
                    DebugLogger.Log($"[Ally] trigger ranges supported: {_triggerSupport}");
                    return _triggerSupport;
                }
            }
        }

        private static void WriteTriggers(SafeFileHandle h, TriggerRange t)
        {
            if (Equals(_writtenTriggers, t)) return;
            _triggerSupport ??= Query(h, CmdCheckUserCalSupport) is byte[] reply && reply[4] == 0x01;
            if (_triggerSupport != true) return;
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = CmdSetTriggerRange; buf[3] = 4;
            // The chip takes a range per trigger (where output starts, where it reaches 100%): the actuation point is the
            // top of the range, with output starting at once. Instant is a few percent in, past the trigger's resting noise.
            buf[4] = 0; buf[5] = (byte)TriggerRange.Effective(t.Left); buf[6] = 0; buf[7] = (byte)TriggerRange.Effective(t.Right);
            if (HidD_SetFeature(h, buf, buf.Length))
            {
                _writtenTriggers = t;
                DebugLogger.Log($"[Ally] trigger actuation: left {t.Left}%, right {t.Right}%");
            }
            else DebugLogger.Log($"[Ally] trigger ranges failed: {Marshal.GetLastWin32Error()}");
        }

        // ── Stick dead zones and vibration strength ─────────────────────

        private static StickDeadZones? _writtenDeadZones;
        private static int? _writtenVibration;
        private static bool _present;

        /// <summary>
        /// Whether the built-in controller's configuration collection was found and answered (remembered once it has).
        /// Takes a few milliseconds until then.
        /// </summary>
        public static bool Present
        {
            get
            {
                lock (_lock)
                {
                    if (_present) return true;
                    using var h = OpenConfig();
                    return _present = h != null && Ready(h);
                }
            }
        }

        private static void ForgetFeel() { _writtenDeadZones = null; _writtenVibration = null; }

        /// <summary>
        /// Write what changed of the dead zones and vibration strength. The reports clamp their values (ControllerFeel),
        /// so nothing out of range reaches the chip. A failed write is logged and tried again on the next apply.
        /// </summary>
        private static void WriteFeel(SafeFileHandle h, ChipFeel feel)
        {
            if (feel.DeadZones is { } zones && !Equals(_writtenDeadZones, zones))
            {
                if (HidD_SetFeature(h, ControllerFeel.DeadZoneReport(zones), ControllerFeel.ReportLength))
                {
                    _writtenDeadZones = zones.Copy();
                    DebugLogger.Log($"[Ally] stick dead zones: left {zones.LeftInner}-{zones.LeftOuter}%, right {zones.RightInner}-{zones.RightOuter}%");
                }
                else DebugLogger.Log($"[Ally] stick dead zones failed: {Marshal.GetLastWin32Error()}");
            }
            if (feel.Vibration is int strength && _writtenVibration != strength)
            {
                bool ok = HidD_SetFeature(h, ControllerFeel.VibrationReport(strength), ControllerFeel.ReportLength);
                if (!ok) DebugLogger.Log($"[Ally] vibration strength failed: {Marshal.GetLastWin32Error()}");
                // The trigger motors are a separate setting on the Xbox Allys; they follow the grips.
                else if (feel.TriggerMotors && !HidD_SetFeature(h, ControllerFeel.TriggerVibrationReport(strength), ControllerFeel.ReportLength))
                {
                    DebugLogger.Log($"[Ally] trigger vibration strength failed: {Marshal.GetLastWin32Error()}");
                    ok = false;
                }
                if (ok)
                {
                    _writtenVibration = strength;
                    DebugLogger.Log($"[Ally] vibration strength: {strength}%" + (feel.TriggerMotors ? " (grips and triggers)" : ""));
                }
            }
        }

        /// <summary>Send a one-byte query command and read the chip's reply (null if it didn't answer it).</summary>
        private static byte[]? Query(SafeFileHandle h, byte cmd)
        {
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = cmd; buf[3] = 1;
            if (!HidD_SetFeature(h, buf, buf.Length)) return null;
            var reply = new byte[ReportLength];
            reply[0] = ReportId;
            return HidD_GetFeature(h, reply, reply.Length) && reply[2] == cmd ? reply : null;
        }

        private static (byte Type, byte Code) Encode(GamepadInputId button, Output o)
        {
            if (o.Pad != GamepadInputId.Nothing && PadCodes.TryGetValue(o.Pad, out var pad)) return (TypePad, pad);
            if (o.Key > 0 && KeyCodes.TryGetValue(o.Key, out var kb)) return (TypeKeyboard, kb);
            return (TypeNone, 0);
        }

        private static void Entry(byte[] buf, int offset, byte type, byte code)
        {
            buf[offset] = type;
            if (type == TypePad) buf[offset + 1] = code;
            else if (type == TypeKeyboard) buf[offset + 2] = code;
        }

        private static bool Ready(SafeFileHandle h)
        {
            for (int i = 0; i < 6; i++)
            {
                var buf = new byte[ReportLength];
                buf[0] = ReportId; buf[1] = CodePage; buf[2] = CmdCheckReady; buf[3] = 1;
                if (HidD_SetFeature(h, buf, buf.Length))
                {
                    var reply = new byte[ReportLength];
                    reply[0] = ReportId;
                    if (HidD_GetFeature(h, reply, reply.Length) && reply[2] == CmdCheckReady) return true;
                }
                System.Threading.Thread.Sleep(2);
            }
            return false;
        }

        private static SafeFileHandle? OpenConfig()
        {
            foreach (var path in DevicePaths())
            {
                var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); continue; }
                if (HidD_GetPreparsedData(h, out var pd))
                {
                    HidP_GetCaps(pd, out var caps);
                    HidD_FreePreparsedData(pd);
                    if (caps.UsagePage == 0xFF31 && caps.Usage == 0x76 && caps.FeatureReportByteLength == ReportLength) return h;
                }
                h.Dispose();
            }
            return null;
        }

        private static IEnumerable<string> DevicePaths()
        {
            HidD_GetHidGuid(out var guid);
            var set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) yield break;
            try
            {
                for (int i = 0; ; i++)
                {
                    var did = new DeviceInterfaceData { cbSize = Marshal.SizeOf<DeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did)) break;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                    var buf = Marshal.AllocHGlobal(size);
                    string? path = null;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, buf, size, out _, IntPtr.Zero))
                            path = Marshal.PtrToStringUni(buf + 4);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                    // 1B4C: Ally X and the Xbox Allys; 1ABE: the original ROG Ally. The collection is checked in OpenConfig.
                    if (path != null && (path.Contains("vid_0b05&pid_1b4c", StringComparison.OrdinalIgnoreCase)
                                         || path.Contains("vid_0b05&pid_1abe", StringComparison.OrdinalIgnoreCase))) yield return path;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        private static Dictionary<int, byte> BuildKeyCodes()
        {
            var d = new Dictionary<int, byte>
            {
                [0x1B] = 0x76, [0x70] = 0x05, [0x71] = 0x06, [0x72] = 0x04, [0x73] = 0x0C, [0x74] = 0x03, [0x75] = 0x0B,
                [0x76] = 0x80, [0x77] = 0x0A, [0x78] = 0x01, [0x79] = 0x09, [0x7A] = 0x78, [0x7B] = 0x07, [0x7C] = 0x08,
                [0x7D] = 0x10, [0x7E] = 0x18, [0xC0] = 0x0E, [0xBD] = 0x4E, [0xBB] = 0x55, [0x08] = 0x66, [0x09] = 0x0D,
                [0xDB] = 0x54, [0xDD] = 0x5B, [0xDC] = 0x5D, [0x14] = 0x58, [0xBA] = 0x4C, [0xDE] = 0x52, [0x0D] = 0x5A,
                [0xA0] = 0x88, [0x10] = 0x88, [0xA1] = 0x89, [0x5B] = 0x82, [0xA4] = 0x8A, [0x12] = 0x8A, [0xA5] = 0x8B,
                [0x20] = 0x29, [0x5D] = 0x84, [0xA3] = 0x8D, [0x2C] = 0xC3, [0x91] = 0x7E, [0x13] = 0x91, [0x2D] = 0xC2,
                [0x24] = 0x94, [0x21] = 0x96, [0x2E] = 0xC0, [0x23] = 0x95, [0x22] = 0x97,
                [0x26] = 0x98, [0x28] = 0x99, [0x25] = 0x9A, [0x27] = 0x9B, [0xBC] = 0x41, [0xBE] = 0x49, [0xBF] = 0x4A,
                [0x90] = 0x77, [0x6F] = 0x90, [0x6A] = 0x7C, [0x6D] = 0x7B, [0x6B] = 0x79, [0x6E] = 0x71,
                [0x60] = 0x70, [0x61] = 0x69, [0x62] = 0x72, [0x63] = 0x7A, [0x64] = 0x6B, [0x65] = 0x73, [0x66] = 0x74,
                [0x67] = 0x6C, [0x68] = 0x75, [0x69] = 0x7D,
            };
            byte[] digits = { 0x45, 0x16, 0x1E, 0x26, 0x25, 0x2E, 0x36, 0x3D, 0x3E, 0x46 };   // 0-9
            for (int i = 0; i < 10; i++) d[0x30 + i] = digits[i];
            byte[] letters =
            {
                0x1C, 0x32, 0x21, 0x23, 0x24, 0x2B, 0x34, 0x33, 0x43, 0x3B, 0x42, 0x4B, 0x3A,   // A-M
                0x31, 0x44, 0x4D, 0x15, 0x2D, 0x1B, 0x2C, 0x3C, 0x2A, 0x1D, 0x22, 0x35, 0x1A,   // N-Z
            };
            for (int i = 0; i < 26; i++) d[0x41 + i] = letters[i];
            return d;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInterfaceData { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct HidCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, string? e, IntPtr p, int f);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr d, ref Guid g, int i, ref DeviceInterfaceData did);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref DeviceInterfaceData did, IntPtr buf, int size, out int req, IntPtr d);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);
    }
}
