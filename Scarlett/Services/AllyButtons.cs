using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Listens to the ROG Ally's extra buttons (ASUS HID device) in the background, the way AnyFSE does,
    /// so the Library button can open Scarlett's Library. Events arrive on a background thread.
    /// Clicks come from the buttons' vendor collection (MI_02 COL01, <c>5A &lt;code&gt;</c>: Library 147, Command Center
    /// 166, each a pulse followed by a zero). Holds come from the controller chip's own keyboard interface (MI_03): on a
    /// ROG Xbox Ally X (0B05:1B4C, measured 2026-12-05 with the Armoury Crate SE service stopped) holding a button for
    /// about a second types F21 (Command Center) or F22 (Library) as a down and an up 1 ms apart, and sends no click
    /// code; see <see cref="AllyButtonGestures"/>. So on an Ally the listener also takes keyboards (input sink only,
    /// never RIDEV_NOLEGACY, so typing is unaffected), acts only on keys from the ASUS controller, and drops every other
    /// keyboard's keys unread. What the older Allys' chip types for a hold is not yet known.
    /// On a Legion Go it listens to Lenovo's controller instead (<see cref="LegionButtons"/>) and reports Legion L
    /// as the Command Center button and Legion R as the Library button, so the rest of Scarlett treats them alike
    /// (the raw log there: AllyButtonsLegionRawLog). Its back buttons and wheel click are reported by id, down and up
    /// (<see cref="ExtraButton"/>); every one held is reported up when the controller goes away or stops reporting.
    /// The controller reports each button down and up, so a hold is timed here (<see cref="DevicePressOrHold"/>): a
    /// button with a hold set somewhere (<see cref="TimesHold"/>) presses on release or holds past the hold time, the
    /// others press on the way down. The back buttons with the Secondary function role hold the secondary layer while
    /// down (<see cref="DeviceLayerHeld"/>), taken for each press as its button goes down.
    /// </summary>
    public static partial class AllyButtons
    {
        // Button codes (second byte of the HID report). On the Xbox Ally models the Library button
        // reports 147, and on some firmware 56 (the old "Armoury Crate" code). On the Xbox Ally X20, 56 is taken for a
        // held Command Center button instead and never reaches Pressed (AllyButtonGestures, an inference).
        public const byte LibraryPress = AllyButtonGestures.LibraryPress, LegacyAcPress = AllyButtonGestures.ArmouryCratePress;
        /// <summary>The Command Center / Armoury Crate button (left side on the Xbox Ally models).</summary>
        public const byte CommandCenterPress = AllyButtonGestures.CommandCenterPress;

        /// <summary>A button was pressed (the chip reports clicks, not presses and releases).</summary>
        public static event Action<byte>? Pressed;
        /// <summary>A button with a hold shortcut was held (its press code). Arrives on a background thread, like <see cref="Pressed"/>.</summary>
        public static event Action<byte>? Held;
        /// <summary>
        /// One of the device's extra buttons (DeviceButtons.ExtrasOn: a Legion Go's back buttons, its wheel's click) went
        /// down (true) or up (false), by its id, with whether the secondary layer was held as it went down. Every down is
        /// followed by an up, also when the controller detaches or stops reporting. A button with a hold set somewhere
        /// is reported down and up together when it is let go before the hold time (<see cref="ExtraHeld"/> otherwise).
        /// On the listener's thread.
        /// </summary>
        public static event Action<string, bool, bool>? ExtraButton;
        /// <summary>
        /// A Legion controller reports again: the first report under a device handle (start, a reattach, a mode change)
        /// or the first after two seconds without any. For settings the controller may have lost. On the listener's thread.
        /// </summary>
        public static event Action? LegionControllerSeen;
        /// <summary>Which buttons (by press code) have a hold shortcut right now. Asked on the listener's thread. Null: none.</summary>
        public static Func<byte, bool>? HasHold { get; set; }

        /// <summary>
        /// Legion L or R pressed (as <see cref="CommandCenterPress"/> or <see cref="LibraryPress"/>), with whether the
        /// secondary layer was held as the button went down. Their holds are raised as <see cref="Held"/>. On the
        /// listener's thread.
        /// </summary>
        public static event Action<byte, bool>? LegionPressed;
        /// <summary>An extra button with a hold (DeviceButtonInfo.Hold) stayed down past the hold time, by its id. On the listener's thread.</summary>
        public static event Action<string>? ExtraHeld;
        /// <summary>
        /// Whether a Legion button (by its id in the maps: "commandCenter", "library", an extra's) has its holds timed
        /// as it goes down: it obeys its map and has a hold set in some map. Asked on the listener's thread. Null: none.
        /// </summary>
        public static Func<string, bool>? TimesHold { get; set; }
        /// <summary>
        /// Whether an extra button holds the secondary layer as it goes down: it has the Secondary function role and
        /// obeys its map. Asked on the listener's thread. Null: none.
        /// </summary>
        public static Func<string, bool>? IsLayerButton { get; set; }
        /// <summary>Whether a back button with the Secondary function role is held now. Read from any thread.</summary>
        public static bool DeviceLayerHeld => _deviceLayerHeld;
        private static volatile bool _deviceLayerHeld;

        private static Thread? _thread;
        private static WndProc? _proc; // keep the delegate alive
        // Which model this is decides what the Armoury Crate button's codes mean (the Xbox Ally X20: a held Command Center), and
        // whether the Library button has codes of its own (the X20's 160 and 164).
        private static readonly AllyButtonGestures _gestures =
            new(AllyButtonGestures.CommandCenterHoldsByArmouryCrateCode(Power.AllyModel.Current?.BoardPrefix),
                AllyButtonGestures.ActionButtonByOwnCodes(Power.AllyModel.Current?.BoardPrefix))
            {
                // The X20's Action button is on the Experimental channel only.
                ActionButtonAllowed = () => ExperimentalFeatures.IsOn(ExperimentalFeature.X20ActionButton),
            };

        /// <summary>
        /// Whether a back paddle's stand-in key (by virtual-key code) came up within the last <paramref name="withinMs"/>,
        /// as the chip's keyboard reported it. For a device button's click, asked on the listener's thread as it arrives.
        /// </summary>
        internal static bool StandInReleasedWithin(ushort vk, int withinMs, long now) => _gestures.StandInReleasedWithin(vk, withinMs, now);

        /// <summary>Act as if a button was pressed, or held (testing).</summary>
        public static void Simulate(byte code, bool held = false) => (held ? Held : Pressed)?.Invoke(code);

        public static void Start()
        {
            if (_thread != null) return;
            try
            {
                var flag = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-button-log");
                _rawLog = System.IO.File.Exists(flag);
            }
            catch { }
            _thread = new Thread(Run) { IsBackground = true, Name = "AllyButtons" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private static void Run()
        {
            DebugLogger.Log("[AllyButtons] starting");
            try
            {
                if (Power.LegionModel.Current != null) { RunLegion(); return; }
                var device = FindDevice(out var usagePage, out var usage);
                if (device == IntPtr.Zero)
                {
                    // Not on an Ally: nothing to listen to. On an Ally (a newer model whose controller is laid out
                    // differently, or one whose collection isn't listed yet): listen on the usage the Xbox Ally X's buttons
                    // use, which Windows delivers from whichever device has it, and to the chip's keyboard for the holds.
                    if (Power.AllyModel.Current == null)
                    {
                        DebugLogger.Log("[AllyButtons] ASUS button device not found");
                        return;
                    }
                    (usagePage, usage) = (ButtonsUsagePage, ButtonsUsage);
                    DebugLogger.Log($"[AllyButtons] ASUS button device not found on {Power.AllyModel.Current.Name}; listening on usage page 0x{usagePage:X4} usage 0x{usage:X4} anyway");
                }
                _proc = WindowProc;
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettAllyButtons", hInstance = GetModuleHandle(null) };
                RegisterClassEx(ref wc);
                var hwnd = CreateWindowEx(0, "ScarlettAllyButtons", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                DebugLogger.Log($"[AllyButtons] window 0x{hwnd:X} (err {Marshal.GetLastWin32Error()}), usage page 0x{usagePage:X4} usage 0x{usage:X4}");
                var rid = new RAWINPUTDEVICE { usUsagePage = usagePage, usUsage = usage, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
                if (!RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                {
                    DebugLogger.Log($"[AllyButtons] RegisterRawInputDevices failed: {Marshal.GetLastWin32Error()}");
                    return;
                }
                DebugLogger.Log($"[AllyButtons] listening (usage page 0x{usagePage:X4}, usage 0x{usage:X4})");
                if (_gestures.IsCommandCenterHoldCode(LegacyAcPress))
                    DebugLogger.Log($"[AllyButtons] {Power.AllyModel.Current?.Name}: codes 56 and 167 count as a hold of Command Center (button {CommandCenterPress}), not as the Library button");
                if (AllyButtonGestures.ActionButtonByOwnCodes(Power.AllyModel.Current?.BoardPrefix))
                    DebugLogger.Log($"[AllyButtons] {Power.AllyModel.Current?.Name}: codes {AllyButtonGestures.X20ActionPress} and {AllyButtonGestures.X20ActionHold} count as a press and a hold of the Library button ({LibraryPress})");
                // The chip's keyboard types the holds. Registered even if it isn't listed yet (it may come and go with
                // the controller's mode). Input sink only, never RIDEV_NOLEGACY: typing everywhere stays exactly as it was.
                if (Power.AllyModel.Current != null || _rawLog)
                {
                    var keys = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
                    bool keyboardOn = RegisterRawInputDevices(new[] { keys }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                    DebugLogger.Log(keyboardOn ? "[AllyButtons] listening to the controller's keyboard for holds"
                        : $"[AllyButtons] keyboard registration failed: {Marshal.GetLastWin32Error()}");
                }
                if (_rawLog)
                {
                    StartRawLog(hwnd, usagePage, usage);
                    StartSystemKeyLog();
                    BackgroundGamepad.SetRawProbe(true);
                }
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AllyButtons] failed: {ex.Message}");
            }
            finally
            {
                if (_rawLog) StopRawLog();
            }
        }

        // ── Legion Go ───────────────────────────────────────────────────

        private const int LegionBufferSize = 4096;
        private static IntPtr _legionBuffer;
        private static LegionButtons.Buttons _legionHeld;
        private static readonly DevicePressOrHold _legionGestures = new();
        private static readonly DeviceLayerHold _legionLayer = new();
        /// <summary>When a Legion controller's button report last arrived (Environment.TickCount64; 0: none yet).</summary>
        private static long _legionLastReport;
        private static readonly IntPtr LegionWatchTimer = new(3);
        /// <summary>The Legion listener's window (zero until it runs), where <see cref="LetGoLegionButtons"/> posts.</summary>
        private static IntPtr _legionWindow;
        /// <summary>WM_APP + 1: let go of every held Legion button, on the listener's thread.</summary>
        private const uint LegionLetGoMessage = 0x8000 + 1;
        /// <summary>
        /// Held buttons with no report for this long are let go. The controllers report continuously (about 42 a second
        /// on a Go 2, nothing pressed), so a silence this long means they are gone (detached, asleep, switched off).
        /// </summary>
        private const long LegionSilentMs = 1000;
        /// <summary>A silence at least this long before a report counts as the controller coming back (<see cref="LegionControllerSeen"/>).</summary>
        private const long LegionBackAfterMs = 2000;
        // Which Legion controller each HID device is (null: some other device with the same usage). The controller
        // comes back as a new device when it changes mode, so devices are looked up as their reports arrive.
        private static readonly System.Collections.Generic.Dictionary<IntPtr, Power.LegionControllerKind?> _legionDevices = new();
        // With the raw log on: a Legion controller's other collections on the same usage, logged but never decoded.
        private static readonly System.Collections.Generic.HashSet<IntPtr> _legionRawOnly = new();

        private static void RunLegion()
        {
            LogLegionDevices();
            _legionBuffer = Marshal.AllocHGlobal(LegionBufferSize);
            _proc = LegionWindowProc;
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettLegionButtons", hInstance = GetModuleHandle(null) };
            RegisterClassEx(ref wc);
            var hwnd = CreateWindowEx(0, "ScarlettLegionButtons", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            _legionWindow = hwnd;
            // Device notices too, so a controller that goes away lets go of its held buttons at once.
            var rid = new RAWINPUTDEVICE { usUsagePage = LegionButtons.UsagePage, usUsage = LegionButtons.Usage, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */ | 0x00002000 /* RIDEV_DEVNOTIFY */, hwndTarget = hwnd };
            if (!RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                DebugLogger.Log($"[AllyButtons] Legion: RegisterRawInputDevices failed: {Marshal.GetLastWin32Error()}");
                return;
            }
            DebugLogger.Log($"[AllyButtons] Legion: listening (usage page 0x{LegionButtons.UsagePage:X4}, usage 0x{LegionButtons.Usage:X4})");
            if (_rawLog) StartLegionRawLog(hwnd);
            SetTimer(hwnd, LegionWatchTimer, 250, IntPtr.Zero);
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private static IntPtr LegionWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FF /* WM_INPUT */)
            {
                // The controller reports continuously (sticks, motion), so nothing is allocated per report.
                uint size = LegionBufferSize;
                uint header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                // Keyboards are registered only for the raw log: a key is read only from the controller's own keyboard,
                // decided on its header alone.
                if (_rawLog)
                {
                    uint headerSize = header;
                    if (GetRawInputData(lParam, 0x10000005 /* RID_HEADER */, _legionBuffer, ref headerSize, header) != uint.MaxValue
                        && Marshal.ReadInt32(_legionBuffer) == 1 /* RIM_TYPEKEYBOARD */)
                    {
                        IntPtr keyboard = Marshal.ReadIntPtr(_legionBuffer, 8);
                        if (IsLegionControllerKeyboard(keyboard))
                        {
                            uint got = GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, _legionBuffer, ref size, header);
                            if (got != uint.MaxValue) LogRawKey(keyboard, _legionBuffer, (int)header, got);
                        }
                        return DefWindowProc(hwnd, msg, wParam, lParam);
                    }
                }
                uint read = GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, _legionBuffer, ref size, header);
                if (read != uint.MaxValue && read >= header + 8 && Marshal.ReadInt32(_legionBuffer) == 2 /* RIM_TYPEHID */)
                {
                    IntPtr device = Marshal.ReadIntPtr(_legionBuffer, 8); // RAWINPUTHEADER.hDevice
                    bool newDevice = false;
                    if (!_legionDevices.TryGetValue(device, out var kind))
                    {
                        string name = DeviceName(device);
                        _legionDevices[device] = kind = LegionButtons.Match(name);
                        DebugLogger.Log($"[AllyButtons] Legion: device {name} -> {kind?.ToString() ?? "ignored"}");
                        if (_rawLog && kind == null && LegionButtons.IsControllerPath(name)) _legionRawOnly.Add(device);
                        newDevice = kind != null;
                    }
                    // RAWHID: DWORD dwSizeHid, DWORD dwCount, BYTE bRawData[]
                    int reportSize = Marshal.ReadInt32(_legionBuffer, (int)header), count = Marshal.ReadInt32(_legionBuffer, (int)header + 4);
                    bool logged = _rawLog && (kind != null || _legionRawOnly.Contains(device));
                    if ((kind != null || logged) && reportSize > 0 && header + 8 + (long)reportSize * count <= read)
                    {
                        unsafe
                        {
                            for (int i = 0; i < count; i++)
                            {
                                var report = new ReadOnlySpan<byte>((byte*)_legionBuffer + header + 8 + i * reportSize, reportSize);
                                if (logged) LogLegionRaw(device, report);
                                if (kind is { } controller && LegionButtons.Decode(controller, report) is { } held)
                                {
                                    // Each trigger on its own, for gyro aiming (the gamepad's shared axis can't tell both from neither).
                                    if (LegionButtons.DecodeTriggers(controller, report) is var (lt, rt))
                                        SeparateTriggers.Current.Report(lt, rt, Environment.TickCount64);
                                    LegionReported(device, controller, newDevice);
                                    newDevice = false;
                                    LegionChanged(held);
                                }
                            }
                        }
                    }
                }
            }
            else if (msg == 0x00FE /* WM_INPUT_DEVICE_CHANGE */ && wParam == (IntPtr)2 /* GIDC_REMOVAL */)
            {
                // A controller gone (detached, or back under another handle after a mode change): whatever it held is let go,
                // and the handle is looked up again should it come back.
                if (_legionDevices.Remove(lParam, out var gone) && gone != null)
                {
                    DebugLogger.Log("[AllyButtons] Legion: the controller went away");
                    LegionLetGo();
                }
                _legionRawOnly.Remove(lParam);
            }
            else if (msg == LegionLetGoMessage)
            {
                if (_legionHeld != LegionButtons.Buttons.None) DebugLogger.Log($"[AllyButtons] Legion: the screen turned off with {_legionHeld} held; letting go");
                LegionLetGo();
                return IntPtr.Zero;
            }
            else if (msg == 0x0113 /* WM_TIMER */ && wParam == LegionWatchTimer)
            {
                if (_legionHeld != LegionButtons.Buttons.None && Environment.TickCount64 - _legionLastReport > LegionSilentMs)
                {
                    DebugLogger.Log($"[AllyButtons] Legion: no report for {LegionSilentMs} ms with {_legionHeld} held; letting go");
                    LegionLetGo();
                }
                return IntPtr.Zero;
            }
            else if (msg == 0x0113 /* WM_TIMER */ && wParam == RawLogTimer)
            {
                FlushStaleRepeats();
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        /// <summary>
        /// A button report from a Legion controller: note when, and say so when the controller is new or back after a
        /// silence. A new device in a mode with an XInput gamepad (Xbox mode: <see cref="Devices.LegionSleepFacts.Gamepad"/>)
        /// is also reported to Quick Resume as the built-in controller arriving: Windows.Gaming.Input has gone silent
        /// after a wake on a Go 2, while these reports still came. Only a new device: the controller comes back from a
        /// sleep or a mode change under a new handle, while a report after a silence is the same device still there (six
        /// of those against 105 new devices in two days of a Go 2's log, which reports all the time, not on change).
        /// </summary>
        private static void LegionReported(IntPtr device, Power.LegionControllerKind kind, bool newDevice)
        {
            long now = Environment.TickCount64;
            bool back = newDevice || (_legionLastReport != 0 && now - _legionLastReport >= LegionBackAfterMs);
            _legionLastReport = now;
            if (!back) return;
            DebugLogger.Log($"[AllyButtons] Legion: the controller reports{(newDevice ? "" : " again")}");
            if (newDevice && Devices.LegionControllerReports.ParsePath(DeviceName(device)) is { } ids && Devices.LegionSleepFacts.Gamepad(kind).Matches(ids.Vid, ids.Pid))
                QuickResume.OnBuiltInControllerBack();
            try { LegionControllerSeen?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] Legion: controller seen handler failed: {ex.Message}"); }
        }

        /// <summary>
        /// The controller went away or silent: a press or hold still being timed goes nowhere, then every held button is
        /// let go (the back buttons' keys go up, the layer ends).
        /// </summary>
        private static void LegionLetGo()
        {
            SeparateTriggers.Current.Forget();
            _legionGestures.Cancel();
            LegionChanged(LegionButtons.Buttons.None);
        }

        /// <summary>
        /// The screen turned off (a sleep, download mode's dark screen): every held Legion button is let go and a press or
        /// hold still being timed goes nowhere, on the listener's thread, as when the controller goes silent. A button
        /// still down when the controller reports again presses anew. Any thread; nothing on any other device.
        /// </summary>
        public static void LetGoLegionButtons()
        {
            var window = _legionWindow;
            if (window != IntPtr.Zero) PostMessage(window, LegionLetGoMessage, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>Legion L and R, the buttons that stand for the Ally's Command Center and Library buttons, by slot id.</summary>
        private static readonly (LegionButtons.Buttons Bit, string Id)[] LegionFront =
        {
            (LegionButtons.Buttons.LegionL, DeviceButtons.CommandCenter), (LegionButtons.Buttons.LegionR, DeviceButtons.Library),
        };

        private static void LegionChanged(LegionButtons.Buttons held)
        {
            var before = _legionHeld;
            var pressed = held & ~before;
            _legionHeld = held;
            if (held != 0) NoteInput(); // Sleep when idle: a device button is input
            long now = Environment.TickCount64;
            if (held != before)
            {
                // Legion L and R only: the back buttons sit under the fingers and go down many times a minute.
                if ((pressed & (LegionButtons.Buttons.LegionL | LegionButtons.Buttons.LegionR)) is var named && named != 0)
                    DebugLogger.Log($"[AllyButtons] Legion: {named}");
                var extras = LegionButtons.ExtraChanges(before, held);
                // The layer first, so a role button and another button going down in the same report count as held together.
                foreach (var (id, down) in extras)
                {
                    if (down) _legionLayer.Press(id, IsLayerButton?.Invoke(id) == true);
                    else _legionLayer.Release(id);
                }
                bool layer = _legionLayer.Held;
                _deviceLayerHeld = layer;
                // The back buttons and the wheel's click before Legion L and R: down and up each, for keys held with the button.
                foreach (var (id, down) in extras)
                    RaiseLegion(down ? _legionGestures.Press(id, now, TimesHold?.Invoke(id) == true, layer) : _legionGestures.Release(id, now));
                foreach (var (bit, id) in LegionFront)
                {
                    if ((before & bit) == (held & bit)) continue;
                    RaiseLegion((held & bit) != 0 ? _legionGestures.Press(id, now, TimesHold?.Invoke(id) == true, layer) : _legionGestures.Release(id, now));
                }
            }
            // Every report: a timed button still down may have reached the hold time.
            foreach (var gesture in _legionGestures.Tick(now)) RaiseLegion(gesture);
        }

        /// <summary>A Legion button's press, hold or release, raised as the Ally's buttons are (Legion L and R) or by id (the extra buttons).</summary>
        private static void RaiseLegion(DevicePressOrHold.Gesture? gesture)
        {
            if (gesture is not { } g) return;
            if (g.Kind != DevicePressOrHold.Kind.Up && BringsBackFrozenGame($"Legion: {g.Button}")) return;
            if (HoldShortcuts.PressCodeFor(g.Button) is { } code)
            {
                if (g.Kind is DevicePressOrHold.Kind.Down or DevicePressOrHold.Kind.Tap) LegionPressed?.Invoke(code, g.Layer);
                else if (g.Kind == DevicePressOrHold.Kind.Hold)
                {
                    DebugLogger.Log($"[AllyButtons] Legion: {g.Button} held");
                    Held?.Invoke(code);
                }
                return;
            }
            switch (g.Kind)
            {
                case DevicePressOrHold.Kind.Down:
                    ExtraButton?.Invoke(g.Button, true, g.Layer);
                    break;
                case DevicePressOrHold.Kind.Up:
                    ExtraButton?.Invoke(g.Button, false, false);
                    break;
                case DevicePressOrHold.Kind.Tap:
                    ExtraButton?.Invoke(g.Button, true, g.Layer);
                    ExtraButton?.Invoke(g.Button, false, false);
                    break;
                case DevicePressOrHold.Kind.Hold:
                    DebugLogger.Log($"[AllyButtons] Legion: {g.Button} held");
                    ExtraHeld?.Invoke(g.Button);
                    break;
            }
        }

        private static string DeviceName(IntPtr device)
        {
            uint len = 0;
            GetRawInputDeviceInfo(device, 0x20000007 /* RIDI_DEVICENAME */, IntPtr.Zero, ref len);
            if (len == 0 || len > 4096) return "";
            var namePtr = Marshal.AllocHGlobal((int)len * 2);
            try
            {
                GetRawInputDeviceInfo(device, 0x20000007, namePtr, ref len);
                return Marshal.PtrToStringUni(namePtr) ?? "";
            }
            finally { Marshal.FreeHGlobal(namePtr); }
        }

        /// <summary>Lists Lenovo's HID devices once, so a log from a device shows what its controller looks like to Windows.</summary>
        private static void LogLegionDevices()
        {
            uint count = 0;
            uint entry = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref count, entry);
            var list = new RAWINPUTDEVICELIST[count];
            GetRawInputDeviceList(list, ref count, entry);
            foreach (var d in list)
            {
                if (d.dwType != 2) continue;
                string name = DeviceName(d.hDevice);
                string upper = name.ToUpperInvariant();
                if (upper.Contains("VID_17EF") || upper.Contains("VID_1A86"))
                    DebugLogger.Log($"[AllyButtons] Legion HID: {name} -> {LegionButtons.Match(name)?.ToString() ?? "ignored"}");
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FF /* WM_INPUT */)
            {
                uint size = 0;
                uint header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                // A key from any keyboard but the ASUS controller is dropped on its header alone, before its key is read.
                if (!FromControllerOrHid(lParam, header)) return DefWindowProc(hwnd, msg, wParam, lParam);
                GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, IntPtr.Zero, ref size, header);
                var buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, 0x10000003, buf, ref size, header) == size)
                    {
                        var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
                        if (hdr.dwType == 2 /* RIM_TYPEHID */)
                        {
                            // With dev-button-log on, every report is logged first; the extra collections stop there.
                            bool buttons = !_rawLog || LogRaw(hdr.hDevice, buf, (int)header, size);
                            // RAWHID: DWORD dwSizeHid, DWORD dwCount, BYTE bRawData[dwSizeHid * dwCount]
                            int dataOffset = (int)header + 8;
                            if (buttons && size >= dataOffset)
                            {
                                int reportSize = Marshal.ReadInt32(buf, (int)header), count = Marshal.ReadInt32(buf, (int)header + 4);
                                if (reportSize >= 2 && count > 0 && dataOffset + (long)reportSize * count <= size)
                                {
                                    // One message can carry several reports (a click and its zero, say): each one counts.
                                    for (int i = 0; i < count; i++)
                                    {
                                        byte code = Marshal.ReadByte(buf, dataOffset + i * reportSize + 1);
                                        if (code == 0) continue;
                                        NoteInput(); // Sleep when idle: a device button is input
                                        DebugLogger.Log($"[AllyButtons] button {code}");
                                        if (!AllyButtonGestures.IsKnownCode(code) && _loggedUnknownCodes.Add(code))
                                            DebugLogger.Log($"[AllyButtons] unknown button code {code} (0x{code:X2}) first seen: report {ReportBytes(buf, dataOffset + i * reportSize, reportSize)}");
                                        var gesture = _gestures.Report(code, Environment.TickCount64, HasHoldShortcut);
                                        if (gesture == null && _gestures.IsCommandCenterHoldCode(code))
                                            DebugLogger.Log($"[AllyButtons] button {CommandCenterPress} held (code {code}): ignored, "
                                                + (code == AllyButtonGestures.ArmouryCrateLongPressEnd ? "the hold's end"
                                                    : HasHoldShortcut(CommandCenterPress) ? "same hold" : "no hold shortcut"));
                                        Raise(gesture);
                                    }
                                }
                            }
                        }
                        else if (hdr.dwType == 1 /* RIM_TYPEKEYBOARD */) ControllerKey(hdr.hDevice, buf, (int)header, size);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            else if (msg == 0x0113 /* WM_TIMER */ && wParam == RawLogTimer)
            {
                FlushStaleRepeats();
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static bool HasHoldShortcut(byte code) => HasHold?.Invoke(code) == true;

        /// <summary>
        /// The usage of the collection that carries the buttons' clicks on the ROG Xbox Ally X (MI_02 COL01, read from
        /// its log 2026-12-11): what <see cref="FindDevice"/> also looks for on an Ally whose collection isn't MI_02 COL01.
        /// </summary>
        private const ushort ButtonsUsagePage = 0xFF31, ButtonsUsage = 0x0076;

        // Keys from the chip's keyboard already logged once this run (by virtual-key code), so a log shows what a model
        // whose chip types something else for a hold (the X20's is not known) sends, without a line per paddle press.
        private static readonly System.Collections.Generic.HashSet<ushort> _loggedControllerKeys = new();

        // Codes on the buttons' collection that Scarlett has no meaning for, already logged with their report this run.
        // Every code gets its "[AllyButtons] button N" line as it arrives; this one says the code is new to Scarlett and
        // shows the whole report, so a hold that a model sends as a code of its own (the X20's Library hold is not known)
        // can be told from the log.
        private static readonly System.Collections.Generic.HashSet<byte> _loggedUnknownCodes = new();

        /// <summary>The first bytes (eight at most) of one report in a WM_INPUT buffer, as hex.</summary>
        private static string ReportBytes(IntPtr buf, int offset, int reportSize)
        {
            var bytes = new byte[Math.Min(8, reportSize)];
            Marshal.Copy(buf + offset, bytes, 0, bytes.Length);
            return BitConverter.ToString(bytes);
        }

        // ── The controller chip's keyboard ──

        // Whether each keyboard (by handle) is the ASUS controller. Handles change when the device comes back.
        private static readonly System.Collections.Generic.Dictionary<IntPtr, bool> _controllerKeyboards = new();

        /// <summary>
        /// Whether a WM_INPUT is worth reading: anything but a keyboard, or a key from the ASUS controller's own keyboard.
        /// Injected keys have no device (handle 0) and are dropped like any other keyboard's.
        /// </summary>
        private static bool FromControllerOrHid(IntPtr lParam, uint header)
        {
            uint size = header;
            var hdrBuf = Marshal.AllocHGlobal((int)header);
            try
            {
                if (GetRawInputData(lParam, 0x10000005 /* RID_HEADER */, hdrBuf, ref size, header) != header) return true;
                var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(hdrBuf);
                return hdr.dwType != 1 /* RIM_TYPEKEYBOARD */ || IsControllerKeyboard(hdr.hDevice);
            }
            finally { Marshal.FreeHGlobal(hdrBuf); }
        }

        private static bool IsControllerKeyboard(IntPtr device)
        {
            if (device == IntPtr.Zero) return false;
            if (!_controllerKeyboards.TryGetValue(device, out bool asus))
                _controllerKeyboards[device] = asus = DeviceName(device).ToUpperInvariant().Contains("VID_0B05");
            return asus;
        }

        /// <summary>A key from the ASUS controller's keyboard (already checked): logged with dev-button-log, and holds raised.</summary>
        private static void ControllerKey(IntPtr device, IntPtr buf, int header, uint size)
        {
            if (!IsControllerKeyboard(device)) return; // checked on the header already; never read another keyboard's key
            if (_rawLog) LogRawKey(device, buf, header, size);
            // RAWKEYBOARD: USHORT MakeCode, Flags, Reserved, VKey; UINT Message; ULONG ExtraInformation (16 bytes).
            if (size < header + 16) return;
            ushort flags = (ushort)Marshal.ReadInt16(buf, header + 2), vk = (ushort)Marshal.ReadInt16(buf, header + 6);
            bool up = (flags & 1) != 0; // RI_KEY_BREAK
            if (!up) NoteInput(); // Sleep when idle: a held device button is input
            if (!up && _loggedControllerKeys.Add(vk))
                DebugLogger.Log($"[AllyButtons] controller key 0x{vk:X2} (make 0x{(ushort)Marshal.ReadInt16(buf, header):X2}) first seen"
                    + (AllyButtonGestures.HoldButtonForKey(vk) is { } held ? $": hold of button {held}" : ""));
            // A back paddle's stand-in key: when it comes up is kept for a device button let go together with the paddle.
            _gestures.StandInKey(vk, up, Environment.TickCount64);
            var gesture = _gestures.Key(vk, up, Environment.TickCount64, HasHoldShortcut);
            if (gesture == null && !up && AllyButtonGestures.HoldButtonForKey(vk) is { } button)
                DebugLogger.Log($"[AllyButtons] button {button} held (key 0x{vk:X2}): ignored, "
                    + (HasHoldShortcut(button) ? "same hold" : "no hold shortcut"));
            Raise(gesture);
        }

        private static void Raise(AllyButtonGestures.Gesture? gesture)
        {
            if (gesture is not { } g) return;
            if (BringsBackFrozenGame($"button {g.Button}")) return;
            if (g.Kind == AllyButtonGestures.Kind.Hold)
            {
                DebugLogger.Log($"[AllyButtons] button {g.Button} held");
                Held?.Invoke(g.Button);
            }
            else Pressed?.Invoke(g.Button);
        }

        /// <summary>
        /// A device button pressed while a game frozen for a sleep waited for input (Sleep.SleepCoordinator.NextInputResumes,
        /// marked in <see cref="NoteInput"/>): the press was noted as input, which brings the game back (and the controller
        /// with it, once the game runs); its own action is not passed on, as it would open over the game coming back. True
        /// when it was held back.
        /// </summary>
        private static bool BringsBackFrozenGame(string what)
        {
            long at = Interlocked.Read(ref _resumedByPressAt);
            if (at == 0 || Environment.TickCount64 - at > ResumePressMs) return false;
            DebugLogger.Log($"[AllyButtons] {what}: brought back the game frozen for sleep, not passed on");
            return true;
        }

        // When a device button went down while a game frozen for sleep waited for input (TickCount64; 0: never). What that
        // press raises within ResumePressMs is held back: a timed button raises its tap only when let go, after the resume.
        private static long _resumedByPressAt;
        private const long ResumePressMs = 2000;

        /// <summary>A device button is input (Sleep when idle, a frozen game waiting for input); noted first if it brings that game back.</summary>
        private static void NoteInput()
        {
            if (Sleep.SleepCoordinator.NextInputResumes) Interlocked.Exchange(ref _resumedByPressAt, Environment.TickCount64);
            UserActivity.Note();
        }

        /// <summary>The ASUS HID collection that carries the extra buttons (VID 0B05, interface 2, collection 1).</summary>
        private static IntPtr FindDevice(out ushort usagePage, out ushort usage)
        {
            usagePage = usage = 0;
            IntPtr fallback = IntPtr.Zero;
            uint count = 0;
            uint entry = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref count, entry);
            var list = new RAWINPUTDEVICELIST[count];
            GetRawInputDeviceList(list, ref count, entry);
            foreach (var d in list)
            {
                if (d.dwType != 2) continue;
                uint len = 0;
                GetRawInputDeviceInfo(d.hDevice, 0x20000007 /* RIDI_DEVICENAME */, IntPtr.Zero, ref len);
                var namePtr = Marshal.AllocHGlobal((int)len * 2);
                string name;
                try
                {
                    GetRawInputDeviceInfo(d.hDevice, 0x20000007, namePtr, ref len);
                    name = (Marshal.PtrToStringUni(namePtr) ?? "").ToUpperInvariant();
                }
                finally { Marshal.FreeHGlobal(namePtr); }
                if (!name.Contains("VID_0B05")) continue;
                var hid = HidUsage(d.hDevice);
                DebugLogger.Log($"[AllyButtons] ASUS HID: {name}" + (hid is { } u ? $" (usage page 0x{u.Page:X4} usage 0x{u.Usage:X4})" : ""));
                if (hid is not { } found) continue;
                if (name.Contains("MI_02") && name.Contains("COL01"))
                {
                    (usagePage, usage) = found;
                    return d.hDevice;
                }
                // Another layout (a newer Ally): the collection with the Xbox Ally X's buttons usage, unless an MI_02 COL01 comes.
                if (fallback == IntPtr.Zero && found == (ButtonsUsagePage, ButtonsUsage)) fallback = d.hDevice;
            }
            if (fallback != IntPtr.Zero)
            {
                (usagePage, usage) = (ButtonsUsagePage, ButtonsUsage);
                DebugLogger.Log("[AllyButtons] no MI_02 COL01 collection: using the one with the buttons' usage");
            }
            return fallback;
        }

        /// <summary>A HID collection's usage page and usage, or null when Windows doesn't give them.</summary>
        private static (ushort Page, ushort Usage)? HidUsage(IntPtr device)
        {
            var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
            uint infoSize = info.cbSize;
            var infoPtr = Marshal.AllocHGlobal((int)infoSize);
            try
            {
                Marshal.StructureToPtr(info, infoPtr, false);
                uint got = GetRawInputDeviceInfo(device, 0x2000000b /* RIDI_DEVICEINFO */, infoPtr, ref infoSize);
                if (got == 0 || got == uint.MaxValue) return null;
                info = Marshal.PtrToStructure<RID_DEVICE_INFO>(infoPtr);
                return (info.hid.usUsagePage, info.hid.usUsage);
            }
            finally { Marshal.FreeHGlobal(infoPtr); }
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProc lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
        [StructLayout(LayoutKind.Sequential)] private struct RID_DEVICE_INFO_HID { public uint dwVendorId, dwProductId, dwVersionNumber; public ushort usUsagePage, usUsage; }
        [StructLayout(LayoutKind.Explicit, Size = 32)] private struct RID_DEVICE_INFO { [FieldOffset(0)] public uint cbSize; [FieldOffset(4)] public uint dwType; [FieldOffset(8)] public RID_DEVICE_INFO_HID hid; }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr proc);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList([In, Out] RAWINPUTDEVICELIST[]? list, ref uint count, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
    }
}
