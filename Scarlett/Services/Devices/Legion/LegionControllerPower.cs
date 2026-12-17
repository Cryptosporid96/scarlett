using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Gaming.Input;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Legion Go's gamepad switched off before a game is frozen for sleep, and on again once it has resumed
    /// (experimental). The controller drops and comes back around standby (its chip disconnects on suspend:
    /// https://lwn.net/Articles/998996/), which is what crashed Unity games on the Ally while they were frozen
    /// (SleepCoordinator.ControllerOffBeforeFreezeAsync): the same fix is needed here.
    /// No software power-off command for the Legion controllers is known, so the only switch is Windows' own:
    /// <see cref="GamepadRestart"/> disables and enables the XInput gamepad's USB interface (<see cref="LegionSleepFacts.Gamepad"/>:
    /// interface 0 on a Go 2), the way Device Manager does, through tasks set up once with one admin prompt (Settings →
    /// Quick Resume, Controller reconnect after sleep, Gamepad only). The interface Legion L / R, the back buttons, the
    /// touchpad switch and the back-button remap use stays on. Without the tasks nothing is switched (<see cref="TurnOff"/>
    /// says false), as there is no chip switch to fall back on (<see cref="IControllerPower.HasWholeSwitch"/> stays false).
    /// Gamepad only writes nothing to the controller; Switch controller mode (below) writes its gamepad mode setting.
    /// Safety: the switch-off only runs while Enhanced sleep is on (<see cref="PowerButtonService.Enabled"/>); Quick
    /// Resume's restart (<see cref="StartRestart"/>) does not need it. A flag file is written before the switch-off, so a
    /// crash midway is undone by <see cref="TurnOn"/> at the next start (SleepCoordinator.Init); the switch-on task also
    /// runs at every sign-in. A switch-on that fails (the controller in another mode, or not back yet right after a wake)
    /// is tried again in this run when Windows says devices changed and the controller is in Xbox mode
    /// (<see cref="DevicesChanged"/>, <see cref="LegionSwitchOnRetry"/>), rather than only at the next start.
    /// Every step is logged with [Legion].
    /// <para>Switch controller mode (experimental, off by default; <see cref="LegionModeSwitchRules.OfferedOn"/>: the Go 2):
    /// for a game frozen for sleep only (<see cref="TurnOffForFreeze"/>), the controller's own gamepad mode is set to
    /// DirectInput, which makes it leave the bus and come back with another USB id that has no XInput gamepad, and to
    /// XInput again once the game runs (<see cref="TurnOn"/>), once each way per sleep, never after the freeze or in
    /// download mode. Back means the controller reads XInput with 61EB on the bus, not Windows.Gaming.Input (silent after
    /// a wake on a Go 2); devices-changed notices clear the flag whenever it is back (the controller's own mode switch
    /// included) and switch back a controller left in DirectInput. Windows can't refuse that (it is a surprise removal, not a
    /// request), and it needs no admin rights or tasks; the disable above was refused while programs had the gamepad open
    /// and then applied after the next standby, which left the controller off (Go 2, 2026-12-15). This one does write
    /// the controller's setting, once each way per sleep with a frozen game. The flag file says which switch it was
    /// (<see cref="LegionModeSwitchRules.FlagOf"/>), so a run that ends in DirectInput is switched back at the next start.</para>
    /// </summary>
    internal sealed class LegionControllerPower : IControllerPower
    {
        private const string FileName = "legion-controller-off";

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LegionControllerPower> Models = new();

        /// <summary>
        /// The model's controller, one per model for the run. Its state is the flag file and GamepadRestart's tasks, but
        /// for the switch-on retry, which lasts only this run.
        /// </summary>
        internal static LegionControllerPower For(LegionModel model) =>
            Models.GetOrAdd(model.Id, _ => new LegionControllerPower(model.Controller, LegionModeSwitchRules.OfferedOn(model.Id)));

        private readonly LegionWindowsGamepad _gamepad;
        private readonly LegionSwitchOnRetry _retry = new();
        // One switch at a time: a retry must not run into TurnOff, TurnOn or StartRestart.
        private readonly object _switch = new();
        // Why the last look did nothing, so the same reason is logged once and not at every notice. Under _switch.
        private string _lastSkip = "";

        private readonly bool _offersModeSwitch;

        private LegionControllerPower(LegionControllerKind kind, bool offersModeSwitch)
        {
            _gamepad = new LegionWindowsGamepad(LegionSleepFacts.Gamepad(kind));
            _offersModeSwitch = offersModeSwitch;
        }

        /// <summary>
        /// The XInput gamepad is there (not in a DirectInput or FPS mode, which have none to switch). Where the mode switch
        /// is offered, also when the controller is on the bus in Xbox mode: Windows.Gaming.Input went silent after a wake
        /// on a Go 2 while the controller was there.
        /// </summary>
        public bool Present => _gamepad.GamepadPresent() || (_offersModeSwitch && XInputOnBus());

        public bool IsOff => Flag != LegionModeSwitchRules.Flag.None;

        /// <summary>What the flag file says was switched off (None: nothing).</summary>
        private static LegionModeSwitchRules.Flag Flag
        {
            get
            {
                try
                {
                    var path = StateFile;
                    bool exists = File.Exists(path);
                    return LegionModeSwitchRules.FlagOf(exists, exists ? File.ReadAllText(path) : null);
                }
                catch { return LegionModeSwitchRules.Flag.None; }
            }
        }

        public bool OffersModeSwitch => _offersModeSwitch;

        public bool ModeSwitchChosen => _offersModeSwitch && SettingsStore.Data.LegionController?.ModeSwitchForSleep == true;

        public void ChooseModeSwitch(bool on)
        {
            (SettingsStore.Data.LegionController ??= new LegionControllerSettings()).ModeSwitchForSleep = on;
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] Switch controller mode {(on ? "on" : "off")}");
        }

        /// <summary>
        /// Before a game is frozen for sleep: the mode switch where it is chosen, else <see cref="TurnOff"/> (Gamepad only,
        /// where it is still set up). Only while Enhanced sleep is on.
        /// </summary>
        public bool TurnOffForFreeze()
        {
            if (!ModeSwitchChosen) return TurnOff();
            try
            {
                if (!PowerButtonService.Enabled) { DebugLogger.Log("[Legion] controller left on: Enhanced sleep is off"); return false; }
                lock (_switch) return ModeOff();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Legion] switching the controller to DirectInput failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>How long the controller gets to come back on the bus after an XInput write (about 2 s on a Go 2).</summary>
        private static readonly TimeSpan ModeBackWait = TimeSpan.FromSeconds(5);
        /// <summary>The wait before another try when the controller wasn't found (still coming back after a wake).</summary>
        private static readonly TimeSpan ModeNotFoundWait = TimeSpan.FromMilliseconds(1500);
        /// <summary>After the DirectInput controller's first interface is there, the time its others take (about 1 s on a Go 2).</summary>
        private static readonly TimeSpan DirectInputSettle = TimeSpan.FromMilliseconds(1200);

        /// <summary>The controller in Xbox mode (61EB), DirectInput (61EC), and in any of its modes, by its HID interfaces.</summary>
        private static readonly GamepadInterfaceIds XInputIds = new(0x17EF, new ushort[] { 0x61EB }, Array.Empty<int>(), ThroughXusb: true),
            DirectInputIds = new(0x17EF, new ushort[] { 0x61EC }, Array.Empty<int>(), ThroughXusb: true),
            AnyMode = new(0x17EF, new ushort[] { 0x61EB, 0x61EC, 0x61ED, 0x61EE }, Array.Empty<int>(), ThroughXusb: true);

        private static bool XInputOnBus() => LegionHid.AnyPresent(XInputIds);

        // Switched (or maybe switched) to DirectInput for a game frozen for sleep, and TurnOn hasn't run yet: notice looks
        // only clear the flag then, never write. Only this run (a flag left by another run is switched back at the start).
        private volatile bool _modeHeld;
        // XInput writes after Windows said devices changed, since the controller was last back in Xbox mode.
        private int _noticeWrites;
        // A look after a devices-changed notice is queued or running (1), and whether another notice came meanwhile (2).
        private int _modeLook;

        /// <summary>
        /// The controller to DirectInput, so its XInput gamepad leaves the bus while the game still runs, and the DirectInput
        /// controller arrives too, all within <see cref="LegionModeSwitchRules.SwitchOffBudget"/>. The flag first. A write
        /// that went nowhere or was refused gives up at once; a gamepad that doesn't leave in time gets XInput written back
        /// (the write only, no wait), and the device sleeps without the switch. In both, a flag that stays counts as held
        /// (<see cref="_modeHeld"/>) until the thaw's <see cref="TurnOn"/> confirms the controller is back: looks meanwhile
        /// only clear the flag, so nothing is written with the game frozen. Under <see cref="_switch"/>.
        /// </summary>
        private bool ModeOff()
        {
            if (!XInputOnBus()) { DebugLogger.Log("[Legion] controller mode left as it is: the controller isn't on the bus in Xbox mode"); return false; }
            try { File.WriteAllText(StateFile, LegionModeSwitchRules.ModeFlag); }
            catch (Exception ex) { DebugLogger.Log($"[Legion] controller mode left as it is (flag not written): {ex.Message}"); return false; }
            DebugLogger.Log("[Legion] switching the controller to DirectInput for the freeze (its XInput gamepad leaves the bus)");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool? taken = LegionController.SetGamepadMode(xinput: false, "before the freeze");
            bool? read = taken == false ? LegionController.ReadGamepadMode("the DirectInput write wasn't taken") : null;
            if (LegionModeSwitchRules.AfterDirectInputWrite(taken, read) == LegionModeSwitchRules.AfterWrite.GiveUp)
            {
                DebugLogger.Log($"[Legion] controller mode left as it is: the DirectInput write {(taken == null ? "wasn't sent" : "wasn't taken")}");
                if (taken == false && read == null)
                {
                    // Unknown: maybe on its way to DirectInput. The flag stays and the controller counts as held until the
                    // thaw's TurnOn switches it back: looks in between only clear the flag, never write with the game frozen.
                    _modeHeld = true;
                    ModeNotice();
                }
                else ClearFlag();
                return false;
            }
            var budget = LegionModeSwitchRules.SwitchOffBudget;
            while (XInputOnBus() && clock.Elapsed < budget) System.Threading.Thread.Sleep(150);
            if (XInputOnBus())
            {
                DebugLogger.Log($"[Legion] the XInput gamepad didn't leave the bus in {budget.TotalSeconds:0} s; writing XInput back and sleeping without the switch");
                // The write only, no wait (the sleep screen has waited enough). Held until the thaw's TurnOn, which
                // confirms it (as do the looks, which only clear the flag meanwhile): nothing is written with the game frozen.
                _modeHeld = true;
                LegionController.SetGamepadMode(xinput: true, "didn't switch off");
                ModeNotice();
                return false;
            }
            DebugLogger.Log($"[Legion] the XInput gamepad left the bus after {clock.ElapsedMilliseconds} ms (Windows.Gaming.Input: {(_gamepad.GamepadPresent() ? "still listed" : "gone")})");
            _modeHeld = true;
            // The DirectInput controller arrives too while the game still runs, so the frozen game isn't handed that either.
            while (!LegionHid.AnyPresent(DirectInputIds) && clock.Elapsed < budget) System.Threading.Thread.Sleep(150);
            if (LegionHid.AnyPresent(DirectInputIds))
            {
                var left = budget - clock.Elapsed;
                if (left > TimeSpan.Zero) System.Threading.Thread.Sleep(left < DirectInputSettle ? left : DirectInputSettle);
                DebugLogger.Log($"[Legion] controller in DirectInput after {clock.ElapsedMilliseconds} ms");
            }
            else DebugLogger.Log($"[Legion] the DirectInput controller didn't show up within {budget.TotalSeconds:0} s; going on with the freeze");
            return true;
        }

        /// <summary>
        /// The controller back to Xbox mode, up to <paramref name="maxTries"/> tries: back means it reads XInput with 61EB
        /// on the bus (<see cref="LegionModeSwitchRules.Back"/>); Windows.Gaming.Input is only logged, as it went silent
        /// after a wake on a Go 2. XInput is written only when it doesn't read XInput already. The flag goes once it is back;
        /// when it isn't, devices-changed notices keep trying (<see cref="DevicesChanged"/>), and the next start does.
        /// Under <see cref="_switch"/>. Blocks for a few seconds.
        /// </summary>
        private bool ModeOn(string why, int maxTries = LegionModeSwitchRules.MaxTries)
        {
            try { return ModeOnTries(why, maxTries); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Legion] switching the controller back to XInput failed: {ex.Message}; looking again later");
                ModeNotice();
                return false;
            }
        }

        private bool ModeOnTries(string why, int maxTries)
        {
            _modeHeld = false;
            DebugLogger.Log($"[Legion] switching the controller back to XInput ({why})");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int tries = 1; ; tries++)
            {
                bool? read = LegionController.ReadGamepadMode($"switching back, try {tries}");
                bool back = LegionModeSwitchRules.Back(read, XInputOnBus());
                if (!back && read == null && !LegionHid.AnyPresent(AnyMode))
                {
                    DebugLogger.Log($"[Legion] the controller isn't on the bus yet (try {tries} of {maxTries})");
                    System.Threading.Thread.Sleep(ModeNotFoundWait);
                }
                else if (!back)
                {
                    if (LegionModeSwitchRules.WriteXInput(read)) LegionController.SetGamepadMode(xinput: true, $"switching back, try {tries}");
                    var wait = System.Diagnostics.Stopwatch.StartNew();
                    // Gone from the bus first (the old id leaving), then back as 61EB: read once it is there.
                    while (!XInputOnBus() && wait.Elapsed < ModeBackWait) System.Threading.Thread.Sleep(150);
                    if (XInputOnBus()) back = LegionModeSwitchRules.Back(LegionController.ReadGamepadMode($"switching back, try {tries}, on the bus"), XInputOnBus());
                }
                var next = tries >= maxTries && !back ? LegionModeSwitchRules.Next.GiveUp : LegionModeSwitchRules.AfterTry(back, tries);
                if (next == LegionModeSwitchRules.Next.Done)
                {
                    ModeBack();
                    DebugLogger.Log($"[Legion] controller in XInput again after {clock.ElapsedMilliseconds} ms (Windows.Gaming.Input: {(_gamepad.GamepadPresent() ? "gamepad listed" : "not listed yet")})");
                    return true;
                }
                if (next == LegionModeSwitchRules.Next.GiveUp)
                {
                    DebugLogger.Log($"[Legion] the controller isn't back in XInput after {tries} {(tries == 1 ? "try" : "tries")}; trying again when devices change, "
                        + "and at the next start (the controller's own mode switch also brings it back)");
                    // A later look too, in case nothing on the bus changes by itself.
                    ModeNotice();
                    return false;
                }
            }
        }

        /// <summary>Back in Xbox mode: the flag goes, and the notice retries start over. Under <see cref="_switch"/>.</summary>
        private void ModeBack()
        {
            ClearFlag();
            _modeHeld = false;
            Interlocked.Exchange(ref _noticeWrites, 0);
        }

        /// <summary>
        /// Before Scarlett closes, with the controller switched to DirectInput: one XInput write, its answer, and no wait
        /// for the controller's return (closing waits only seconds). The flag stays until the next start reads it back.
        /// </summary>
        public void TurnOnBeforeExit(Action<Action>? post)
        {
            if (Flag != LegionModeSwitchRules.Flag.Mode)
            {
                TurnOn(post);
                return;
            }
            try
            {
                lock (_switch)
                {
                    _modeHeld = false;
                    bool? read = LegionController.ReadGamepadMode("Scarlett is closing");
                    if (LegionModeSwitchRules.Back(read, XInputOnBus())) { ModeBack(); return; }
                    if (LegionModeSwitchRules.WriteXInput(read)) LegionController.SetGamepadMode(xinput: true, "Scarlett is closing");
                    DebugLogger.Log("[Legion] Scarlett is closing: XInput written; the next start checks that the controller is back and clears the flag");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] switching the controller back before closing failed: {ex.Message}"); }
        }

        /// <summary>
        /// A devices-changed notice with the mode flag there: after a moment (the controller takes about two seconds to come
        /// over), one look (<see cref="LegionModeSwitchRules.AfterNotice"/>), and another if notices came while it ran.
        /// </summary>
        private void ModeNotice()
        {
            if (Interlocked.Exchange(ref _modeLook, 2) != 0) return;
            _ = Task.Run(async () =>
            {
                do
                {
                    Interlocked.Exchange(ref _modeLook, 1);
                    await Task.Delay(2000);
                    try
                    {
                        lock (_switch)
                        {
                            var flag = Flag;
                            if (flag != LegionModeSwitchRules.Flag.Mode) continue;
                            bool? read = LegionController.ReadGamepadMode("devices changed");
                            switch (LegionModeSwitchRules.AfterNotice(flag, _modeHeld, read, XInputOnBus(), Volatile.Read(ref _noticeWrites)))
                            {
                                case LegionModeSwitchRules.Look.ClearFlag:
                                    ModeBack();
                                    DebugLogger.Log("[Legion] the controller is back in XInput: the mode flag is cleared");
                                    break;
                                case LegionModeSwitchRules.Look.WriteXInput:
                                    int n = Interlocked.Increment(ref _noticeWrites);
                                    DebugLogger.Log($"[Legion] the controller still reads DirectInput: switching it back (write {n} of {LegionModeSwitchRules.MaxTries} after a devices-changed notice)");
                                    LegionController.SetGamepadMode(xinput: true, "devices changed");
                                    break;
                            }
                        }
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Legion] looking at the controller mode failed: {ex.Message}"); }
                }
                while (Interlocked.CompareExchange(ref _modeLook, 0, 1) != 1);
            });
        }

        public bool TurnOff()
        {
            try
            {
                if (!PowerButtonService.Enabled) { DebugLogger.Log("[Legion] controller left on: Enhanced sleep is off"); return false; }
                if (!GamepadRestart.Installed) { DebugLogger.Log("[Legion] controller left on: Gamepad only isn't set up, and there is no other switch on this device"); return false; }
                lock (_switch)
                {
                    if (!_gamepad.GamepadPresent()) { DebugLogger.Log("[Legion] controller left on: its XInput gamepad isn't there"); return false; }
                    // Meant to be off from here: a switch-on that failed earlier is not tried again.
                    _retry.SwitchingOff();
                    // First: a crash mid-switch still turns it back on at the next start.
                    try { File.WriteAllText(StateFile, LegionModeSwitchRules.GamepadFlag); }
                    catch (Exception ex) { DebugLogger.Log($"[Legion] controller left on (flag not written): {ex.Message}"); return false; }
                    DebugLogger.Log("[Legion] switching the gamepad off (its USB interface disabled in Windows)");
                    bool off = false;
                    try { off = GamepadRestart.SwitchOff(); }
                    finally
                    {
                        // Not off (or the switch threw): never leave it half switched; on again at once.
                        if (!off)
                        {
                            DebugLogger.Log("[Legion] the gamepad didn't switch off; switching it on again");
                            SwitchOn();
                        }
                    }
                    if (off) DebugLogger.Log("[Legion] gamepad off");
                    return off;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Legion] switching the gamepad off failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Undo <see cref="TurnOff"/>, from this run or one that crashed (the flag file says so). Does nothing when the
        /// flag isn't there: a gamepad left off by a run that ended some other way is switched on by the sign-in task.
        /// When the switch-on fails it is tried again once the controller is back in Xbox mode (<see cref="DevicesChanged"/>).
        /// Nothing to write again afterwards (the controller's own settings were never touched), so
        /// <paramref name="post"/> isn't needed.
        /// </summary>
        public void TurnOn(Action<Action>? post)
        {
            try
            {
                if (!IsOff) return;
                lock (_switch)
                {
                    var flag = Flag;
                    if (flag == LegionModeSwitchRules.Flag.None) return;
                    if (flag == LegionModeSwitchRules.Flag.Mode)
                    {
                        ModeOn("the controller was switched to DirectInput");
                        return;
                    }
                    DebugLogger.Log("[Legion] switching the gamepad on (its USB interface enabled in Windows)");
                    if (SwitchOn()) DebugLogger.Log("[Legion] gamepad on");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] switching the gamepad on failed: {ex.Message}"); }
        }

        /// <summary>
        /// Switch the gamepad on (not a retry) and clear the flag when it worked; when it didn't, the retry starts over.
        /// Under <see cref="_switch"/>. Blocks.
        /// </summary>
        private bool SwitchOn()
        {
            bool on = false;
            try { on = GamepadRestart.SwitchOn(); }
            finally
            {
                if (on)
                {
                    ClearFlag();
                    _retry.SwitchedOn();
                }
                else
                {
                    _retry.SwitchOnFailed();
                    _lastSkip = "";
                    DebugLogger.Log("[Legion] the gamepad didn't come back on; trying again when the controller is back in Xbox mode (or at the next start)");
                }
            }
            return on;
        }

        public bool RestartTasksAvailable => GamepadRestart.Available;
        public bool RestartTasksInstalled => GamepadRestart.Installed;

        /// <summary>
        /// Quick Resume's reconnect (a restart of the gamepad's interface). Unlike the switch-off it doesn't need Enhanced
        /// sleep: a game frozen by a game switch misses the controller going and coming back at any sleep, Windows' own
        /// included, and only a reconnect while it runs brings Steam Input back in it. One switch at a time
        /// (<see cref="_switch"/>: it waits for a switch-on try that is running), and never while the gamepad is marked
        /// off: a restart does nothing for a disabled interface, and the switch-on still to come (TurnOn, or the retry)
        /// is the reconnect the game gets. Blocks.
        /// </summary>
        public bool StartRestart()
        {
            lock (_switch)
            {
                if (IsOff)
                {
                    DebugLogger.Log("[Legion] gamepad not restarted: it is switched off, and switching it on is what brings it back");
                    return false;
                }
                DebugLogger.Log("[Legion] restarting the gamepad (its USB interface restarted in Windows)");
                bool started = GamepadRestart.Start();
                DebugLogger.Log(started ? "[Legion] gamepad restart started" : "[Legion] gamepad restart didn't start");
                return started;
            }
        }

        /// <summary>
        /// Windows said devices changed (any thread; returns at once). With the mode flag there, a look is queued
        /// (<see cref="ModeNotice"/>): the flag goes once the controller is back in Xbox mode, however it got there, and a
        /// controller left in DirectInput is switched back. After a failed switch-on of the gamepad's interface, a look is
        /// queued: it switches the gamepad on again when the controller is in Xbox mode (<see cref="LegionSwitchOnRetry"/> decides).
        /// </summary>
        public void DevicesChanged()
        {
            if (Flag == LegionModeSwitchRules.Flag.Mode) ModeNotice();
            if (!_retry.Notice()) return;
            _ = Task.Run(RetryAsync);
        }

        /// <summary>One look, and another for each notice that came while it ran (<see cref="LegionSwitchOnRetry.LookEnded"/>).</summary>
        private async Task RetryAsync()
        {
            do
            {
                try
                {
                    while (true)
                    {
                        LegionSwitchOnRetry.Step step;
                        lock (_switch)
                        {
                            // Checked under the lock, so a TurnOff or TurnOn that just ran is seen.
                            step = _retry.Next(TimeSpan.FromMilliseconds(Environment.TickCount64), Flag == LegionModeSwitchRules.Flag.Gamepad, LegionHid.AnyPresent(_gamepad.Ids));
                            if (step.Kind == LegionSwitchOnRetry.Kind.Try)
                            {
                                _lastSkip = "";
                                DebugLogger.Log($"[Legion] the controller is in Xbox mode: switching the gamepad on again (try {_retry.Tries} of {LegionSwitchOnRetry.MaxTries})");
                                bool on = false;
                                try { on = GamepadRestart.SwitchOn(); }
                                finally
                                {
                                    _retry.Tried(on);
                                    if (on) ClearFlag();
                                    DebugLogger.Log(on ? "[Legion] gamepad on" : $"[Legion] the gamepad didn't come back on (try {_retry.Tries} of {LegionSwitchOnRetry.MaxTries})");
                                }
                            }
                        }
                        if (step.Kind == LegionSwitchOnRetry.Kind.Skip && step.Why.Length > 0)
                        {
                            bool said;
                            lock (_switch) { said = _lastSkip == step.Why; _lastSkip = step.Why; }
                            if (!said) DebugLogger.Log($"[Legion] not switching the gamepad on again yet: {step.Why}");
                        }
                        if (step.Kind != LegionSwitchOnRetry.Kind.Wait) break;
                        await Task.Delay(step.Wait);
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Legion] trying the gamepad on again failed: {ex.Message}"); }
            }
            while (_retry.LookEnded());
        }

        public IWindowsGamepad? WindowsGamepad => _gamepad;
        public string? RestartNoteKey => LegionModel.CurrentIsExperimental ? "ControllerReconnectLegionNote" : "ControllerReconnectLegionSupportedNote";
        /// <summary>Not offered: the switch-off is refused while programs have the gamepad open (IControllerPower.OffersGamepadOnly).</summary>
        public bool OffersGamepadOnly => false;

        private static void ClearFlag()
        {
            try { File.Delete(StateFile); }
            catch (Exception ex) { DebugLogger.Log($"[Legion] couldn't remove the controller flag: {ex.Message}"); }
        }

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }

    /// <summary>
    /// A Legion's XInput gamepad as Windows sees it: found through Windows.Gaming.Input by its USB ids (Xbox mode only),
    /// the way Quick Resume tells the built-in gamepad from others.
    /// </summary>
    internal sealed class LegionWindowsGamepad : IWindowsGamepad
    {
        internal LegionWindowsGamepad(GamepadInterfaceIds ids) => Ids = ids;

        public GamepadInterfaceIds Ids { get; }

        /// <summary>
        /// Always: the controls (or, on the Go and Go 2, the receiver in the tablet) are part of the device. Asking
        /// Windows.Gaming.Input this early at startup could miss them; the setup itself finds the gamepad or says it
        /// couldn't.
        /// </summary>
        public bool ControllerPresent => true;

        public bool GamepadPresent()
        {
            try
            {
                foreach (var raw in RawGameController.RawGameControllers)
                    if (Ids.Matches(raw.HardwareVendorId, raw.HardwareProductId) && Gamepad.FromGameController(raw) != null) return true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] couldn't list the gamepads: {ex.Message}"); }
            return false;
        }
    }
}
