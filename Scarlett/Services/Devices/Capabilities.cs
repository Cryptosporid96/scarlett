using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Scarlett.Models;

namespace Scarlett.Services.Devices
{
    // What a handheld can do, one small interface each (see IHandheld). Plain values, enums and resource keys only:
    // how a capability is shown is the page's business, so a new device never needs a UI change to be offered it.

    /// <summary>The firmware's fan profiles: which one the fans follow, chosen in Settings and the in-game menu.</summary>
    internal interface IThermalControl
    {
        /// <summary>The firmware offers the profiles. Checked once, the first time it is asked (it may ask the firmware).</summary>
        bool Available { get; }
        /// <summary>The choices in the order they are stepped through: the id saved in settings, the mode it stands for, its label's resource key.</summary>
        (string Id, string Mode, string Key)[] Choices { get; }
        /// <summary>Choose a profile by its id. Returns an error to show, or null.</summary>
        string? Set(string? id);
        /// <summary>A saved choice as one of <see cref="Choices"/>' ids: the default for anything unknown.</summary>
        string Normalize(string? id);
        /// <summary>The label's resource key for a saved choice.</summary>
        string KeyFor(string? id);
        /// <summary>Why the profiles can't be chosen on this device although it has them (a resource key), or null.</summary>
        string? UnsupportedReasonKey { get; }
        /// <summary>The resource key of the line under the row that says what the choices do on this device.</summary>
        string DescriptionKey => "FanModeDescription";
    }

    /// <summary>
    /// Power levels of the device's own: Silent, Performance and Turbo (the in-game menu's ids "silent", "perf", "turbo")
    /// stand for watts this device decides, from a preset chosen in Settings (the maker's own modes first) with a value
    /// per level that can be set apart from it. Where a device has none, the levels are Scarlett's fixed 13 / 17 / 25 W.
    /// </summary>
    internal interface IPowerLevels
    {
        /// <summary>The presets' ids, the device's own first.</summary>
        string[] Presets { get; }
        /// <summary>The preset in use (one of <see cref="Presets"/>).</summary>
        string Preset { get; }
        /// <summary>A preset's name, as a resource key.</summary>
        string PresetKey(string preset);
        /// <summary>The resource key of the line under the Power levels row, such as it being experimental here.</summary>
        string DescriptionKey { get; }
        /// <summary>Choose a preset: every level takes its values. Saved, and the limit in force follows.</summary>
        void SetPreset(string preset);
        /// <summary>The watts each level would take from <paramref name="preset"/>, lowest level first, before any is set apart (for a preview).</summary>
        IReadOnlyList<int> PresetWatts(string preset);
        /// <summary>The watts a level stands for now, or null for an id that isn't one of the levels.</summary>
        int? Watts(string level);
        /// <summary>The lowest and highest watts a level can be set to: the device's range, between its neighbours'.</summary>
        (int Min, int Max) Range(string level);
        /// <summary>Set a level's watts, apart from the preset (back at the preset's value it follows the preset again). Saved.</summary>
        void SetWatts(string level, int watts);
        /// <summary>A level is set apart from the preset.</summary>
        bool Changed { get; }
        /// <summary>Every level back to the preset's values. Saved.</summary>
        void Reset();
        /// <summary>The resource key of a quiet line under a level's row: what it runs as on this device now, or null.</summary>
        string? LevelNoteKey(string level);
        /// <summary>
        /// The level chosen stays in force over Home while games are frozen, in place of the idle limit (a Legion Go's power
        /// button takes its colour from it). False: Home with frozen games runs at the idle limit, as on a device without levels.
        /// </summary>
        bool HoldsOverHome => false;
    }

    /// <summary>A limit the battery stops charging at, kinder to it on a device that is mostly plugged in.</summary>
    internal interface IChargeLimit
    {
        /// <summary>The limits offered (percent), lowest first.</summary>
        int[] Choices { get; }
        /// <summary>Write a limit. True when the device took it.</summary>
        bool Set(int percent);
        /// <summary>Why the limit can't be set on this device although it has one (a resource key), or null.</summary>
        string? UnsupportedReasonKey { get; }
        /// <summary>The resource key of the line under the row that says what the limits do on this device.</summary>
        string DescriptionKey => "60Percent80Percent100PercentLowerIsKinder";
    }

    /// <summary>
    /// The memory the firmware sets aside for the graphics (video memory), from the sizes the firmware offers. A size
    /// written applies only after the device restarts: what is read is the size for the next start, not always the one
    /// in use now. Sizes are in MB; 0 is Auto (the firmware decides) where the firmware offers it.
    /// </summary>
    internal interface IGraphicsMemory
    {
        /// <summary>
        /// The firmware has the setting and it can be used now. Asked of it when first needed, then kept; where the firmware
        /// answers off the calling thread (a Legion's helper), false until the answer is in (<see cref="Changed"/>).
        /// </summary>
        bool Available { get; }
        /// <summary>
        /// The sizes offered, in the firmware's order, Auto (0) first where the firmware offers it, as last read; empty while
        /// it isn't <see cref="Available"/>.
        /// </summary>
        IReadOnlyList<long> ChoicesMb { get; }
        /// <summary>The size that applies from the next start, as last read; null while unknown.</summary>
        long? StoredMb { get; }
        /// <summary>
        /// Write a size. Only one of the sizes the firmware offers when asked again now is ever written; anything else is
        /// refused. True when the firmware took it. May finish off the calling thread; nothing is restarted.
        /// </summary>
        Task<bool> Set(long megabytes);
        /// <summary>Read the sizes offered and the stored one again (where the firmware answers off the calling thread, in the background).</summary>
        void Refresh();
        /// <summary>
        /// Why a device known to have the setting can't offer it now (a resource key: the row shows, blocked, with it), or
        /// null: the row then shows only while <see cref="Available"/>.
        /// </summary>
        string? UnavailableReasonKey => null;
        /// <summary>
        /// What <see cref="Available"/>, <see cref="ChoicesMb"/> or <see cref="StoredMb"/> say changed after a read that
        /// finished in the background (any thread). Never raised where every read is done on the calling thread.
        /// </summary>
        event Action? Changed;
    }

    /// <summary>The device's own temperature and fan readings. Each is null while the device doesn't report it.</summary>
    internal interface ISensorReadings
    {
        /// <summary>°C.</summary>
        int? CpuTemperature { get; }
        /// <summary>°C.</summary>
        int? GpuTemperature { get; }
        /// <summary>Revolutions per minute.</summary>
        int? FanRpm { get; }
    }

    /// <summary>
    /// The built-in controller switched off and back on: around a sleep with a game frozen, and while download mode is
    /// dark. Every method blocks: call them off the UI thread.
    /// </summary>
    internal interface IControllerPower
    {
        /// <summary>The controller was found (asked of the hardware the first time; takes a few milliseconds).</summary>
        bool Present { get; }
        /// <summary>Scarlett switched the controller off and hasn't switched it on again, in this run or one that crashed.</summary>
        bool IsOff { get; }
        /// <summary>Switch the controller off. True when it went off (it stays off until <see cref="TurnOn"/>).</summary>
        bool TurnOff();
        /// <summary>
        /// Undo <see cref="TurnOff"/>, and bring back a controller left off some other way. <paramref name="post"/> runs the
        /// follow-up work that belongs on the UI thread there (the shape of the host event bus's post); null runs it here.
        /// </summary>
        void TurnOn(Action<Action>? post);
        /// <summary>Restarting only the gamepad, in Windows, can be set up here (false while that is still being checked).</summary>
        bool RestartTasksAvailable { get; }
        /// <summary>That restart is set up (false while that is still being checked).</summary>
        bool RestartTasksInstalled { get; }
        /// <summary>Start a restart of only the gamepad. True when it was started.</summary>
        bool StartRestart();
        /// <summary>The built-in gamepad as Windows sees it, which that restart switches; null where there is none.</summary>
        IWindowsGamepad? WindowsGamepad { get; }
        /// <summary>
        /// A note for the setting that chooses how the controller is switched (a resource key), where that works
        /// differently on this device; null for none.
        /// </summary>
        string? RestartNoteKey => null;
        /// <summary>
        /// Gamepad only (the gamepad tasks) is offered here: in Settings and on the update screen. False on the Legion Go
        /// line-up, where Windows refuses the switch-off while a program has the gamepad open and applies it after the
        /// next standby, which left the controller off (Go 2, 2026-12-15). A Legion that already has the tasks keeps
        /// them, and GamepadRestart's check, until it is switched back in Settings.
        /// </summary>
        bool OffersGamepadOnly => true;
        /// <summary>
        /// The controller's own mode can be switched for sleep (Switch controller mode, experimental): its gamepad leaves
        /// Windows before a game is frozen in a way no program can refuse, and comes back once the game runs. A Legion Go 2.
        /// </summary>
        bool OffersModeSwitch => false;
        /// <summary>Switch controller mode is chosen (and offered here).</summary>
        bool ModeSwitchChosen => false;
        /// <summary>Choose Switch controller mode, or not (saved). Does nothing where it isn't offered.</summary>
        void ChooseModeSwitch(bool on) { }
        /// <summary>
        /// Switch the controller off before a game is frozen for sleep. The same as <see cref="TurnOff"/>, but where
        /// Switch controller mode is chosen: only this switches the mode, so nothing else writes it.
        /// </summary>
        bool TurnOffForFreeze() => TurnOff();
        /// <summary>
        /// <see cref="TurnOn"/> as Scarlett closes, which waits only a few seconds: a device whose switch-on takes longer
        /// starts it and leaves the rest to its next start.
        /// </summary>
        void TurnOnBeforeExit(Action<Action>? post) => TurnOn(post);
        /// <summary>
        /// The device can disconnect and reconnect its whole controller without the gamepad tasks (the Ally's chip
        /// switch). Quick Resume falls back on it when the tasks aren't set up or the gamepad didn't come back.
        /// </summary>
        bool HasWholeSwitch => false;
        /// <summary>
        /// Disconnect the whole controller and connect it again, once (<see cref="HasWholeSwitch"/>). Blocks for about a
        /// second. True when the controller went off and came back.
        /// </summary>
        bool ReconnectWhole() => false;
        /// <summary>
        /// Windows said devices changed (any thread). Must return at once: a device with work to do then queues it.
        /// </summary>
        void DevicesChanged() { }
        /// <summary>
        /// The device woke from sleep (any thread). Must return at once: a device with work to do then queues it.
        /// </summary>
        void Woke() { }
    }

    /// <summary>
    /// The built-in gamepad as Windows sees it: the device GamepadRestart switches off and on, the way Device Manager
    /// does, with tasks set up once (<see cref="IControllerPower.RestartTasksInstalled"/>).
    /// </summary>
    internal interface IWindowsGamepad
    {
        /// <summary>The device has its controller, so the tasks can be set up (may ask the hardware the first time).</summary>
        bool ControllerPresent { get; }
        /// <summary>Windows has the gamepad now: false while it is switched off. Takes a few milliseconds.</summary>
        bool GamepadPresent();
        /// <summary>Which device the tasks' setup looks for.</summary>
        GamepadInterfaceIds Ids { get; }
    }

    /// <summary>Which edge of the screen a device's power button is nearest to.</summary>
    internal enum HintSide { Left, Right }

    /// <summary>The power button as Enhanced sleep sees it: whether its presses can be told apart, and where it is.</summary>
    internal interface IPowerButton
    {
        /// <summary>The device's part of whether Enhanced sleep can run here (living room and development preview are the caller's).</summary>
        bool CanRun { get; }
        /// <summary>The model has an Xbox button, or null when the model isn't known.</summary>
        bool? HasXboxButton { get; }
        /// <summary>
        /// A device whose button may only be seen through Windows' power events, depending on the model: the family
        /// PowerButtonAccess.NeedsTrace judges.
        /// </summary>
        bool NeedsTraceFamily { get; }
        /// <summary>How far in from <see cref="HintEdgeSide"/> the sleep screen's hint is centred, as a share of the screen's width.</summary>
        double HintInset { get; }
        /// <summary>The edge of the screen the power button is on.</summary>
        HintSide HintEdgeSide { get; }
        /// <summary>
        /// A round power button, this share of the screen's width across: the sleep screen's hint dips in as a half circle
        /// that wide. Null for a long button (the ROG Ally's), drawn as a wider flat-bottomed dip.
        /// </summary>
        double? HintRoundDiameter => null;
        /// <summary>A note under Enhanced sleep (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey => null;
        /// <summary>
        /// The resource key of the line that says, before Enhanced sleep is turned on, that it asks once for
        /// administrator approval (where PowerButtonAccess.NeedsTrace).
        /// </summary>
        string NeedsApprovalKey => "EnhancedSleepNeedsApproval";
        /// <summary>The resource key of the line under Settings' Set up Enhanced sleep row.</summary>
        string SetUpDescriptionKey => "SetUpEnhancedSleepDescription";
        /// <summary>
        /// Download mode's screen-off through the virtual display (Sleep.PanelOff) was proven on this device: the panel
        /// truly off while the system stays awake. Only then is its set-up (Sleep.PanelOffSetup) offered.
        /// </summary>
        bool PanelOffProven => false;
    }

    /// <summary>The lights around the sticks, where Scarlett knows how to set them.</summary>
    internal interface IStickLighting
    {
        /// <summary>Scarlett can set this model's lights.</summary>
        bool Supported { get; }
        /// <summary>Download mode's screen-off: dark with the screen, back after. Blocks for a few milliseconds.</summary>
        void SetDark(bool dark);
        /// <summary>Why the lights can't be set on this device although it has them (a resource key), or null.</summary>
        string? UnsupportedReasonKey { get; }
        /// <summary>A note under the lighting switch (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey { get; }
        /// <summary>How the lights are set on the controller itself (AllyLighting does the rest), or null where Scarlett can't.</summary>
        IControllerLights? Controller { get; }
    }

    /// <summary>
    /// Vibration strength on a controller that takes only that (no dead zones), from the shared vibration settings
    /// (ControllerFeel's percent steps, a default and per-game values). The Ally's is part of <see cref="IControllerConfig.Feel"/>.
    /// </summary>
    internal interface IVibrationStrength
    {
        /// <summary>A note for the vibration row (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey { get; }
        /// <summary>The user changed a vibration strength on this device (before it is saved): from now on the stored values are this device's to write.</summary>
        void UserChanged();
        /// <summary>
        /// The strength for the context in front, in percent (null or 100: the device's own). Called on every context
        /// change and settings save: writes, off the calling thread, only when it differs from what was last written,
        /// and only values the user picked on this device.
        /// </summary>
        void Apply(int? percent);
    }

    /// <summary>
    /// The controller's touchpad switched on or off: one setting for the device, not per game. Nothing is written until
    /// the user switches it on this device; that choice is remembered and sent again whenever the controller may have
    /// lost it (start, a wake, a reattach).
    /// </summary>
    internal interface ITouchpadSwitch
    {
        /// <summary>A note for the row (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey { get; }
        /// <summary>Why it can't be switched now (a resource key), or null when it can.</summary>
        string? UnavailableReasonKey { get; }
        /// <summary>It can be switched now.</summary>
        bool Available => UnavailableReasonKey == null;
        /// <summary>On or off as the controller said at the last read; null while unknown (not read yet, no read command, no answer).</summary>
        bool? Reported { get; }
        /// <summary>The user's choice on this device; null while none was made here.</summary>
        bool? Chosen { get; }
        /// <summary>What the row shows: the choice, else what the controller said, else on (a touchpad's own state).</summary>
        bool On => Chosen ?? Reported ?? true;
        /// <summary>The user switched it (on this device): remembered and saved here, written off the calling thread.</summary>
        void Set(bool on);
        /// <summary>Once, at start: read it, and send the choice again each time the controller comes back.</summary>
        void Start();
        /// <summary>
        /// Held off for a while whatever the user chose (a sleep screen is up: a tap on the touchpad there is a click
        /// that takes the screen from it), and given back afterwards: the user's choice, else as the controller said
        /// before. Their choice is not changed. A hold left behind by a run that ended is given back at the next start.
        /// </summary>
        void HoldOff(bool hold);
    }

    /// <summary>
    /// The light of the power button, on or off: one setting for the device. Nothing is written until the user switches
    /// it on this device; after that the choice is written again whenever the firmware may have dropped it (start, a
    /// wake), and only where the light reads otherwise.
    /// </summary>
    internal interface IPowerLight
    {
        /// <summary>A note for the row (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey { get; }
        /// <summary>Why it can't be switched now (a resource key), or null when it can.</summary>
        string? UnavailableReasonKey { get; }
        /// <summary>It can be switched now.</summary>
        bool Available => UnavailableReasonKey == null;
        /// <summary>The firmware said it has no such light: the row is hidden.</summary>
        bool Absent { get; }
        /// <summary>On or off as the light read last; null while unknown (not read yet, no answer).</summary>
        bool? Reported { get; }
        /// <summary>The user's choice on this device; null while none was made here.</summary>
        bool? Chosen { get; }
        /// <summary>What the row shows: the light as read, else the choice, else on (the light's own state).</summary>
        bool On => Reported ?? Chosen ?? true;
        /// <summary>The user switched it (on this device): remembered and saved here, written off the calling thread.</summary>
        void Set(bool on);
        /// <summary>Once, at start: read it whenever the firmware can be asked, and write the choice again where it reads otherwise.</summary>
        void Start();
        /// <summary>What <see cref="On"/> or <see cref="Absent"/> say may have changed (any thread).</summary>
        event Action? Changed;
    }

    /// <summary>
    /// Back buttons the controller itself sends as gamepad buttons, set with its own remap command: which buttons can
    /// (DeviceButtonInfo.RemapCode) and what they are set to (a press set to a controller button in the device button
    /// maps) are decided elsewhere; this writes it. Written only while Scarlett controls the device and no other control
    /// app has the controller. Only buttons Scarlett mapped are ever written back to disabled, so a mapping made in the
    /// maker's software stays; handing the device back disables every mapping Scarlett left.
    /// </summary>
    internal interface IBackButtonRemap
    {
        /// <summary>A note for the back buttons page (a resource key), such as it being experimental here, or null.</summary>
        string? NoteKey { get; }
        /// <summary>Once, at start: write again when the controller comes back or Scarlett takes control, and clear on a hand-back.</summary>
        void Start();
        /// <summary>
        /// The state the maps want now (button id → controller button; null: disabled), for every button that can be
        /// one. Writes, off the calling thread and one write at a time, only what differs from what was written last.
        /// </summary>
        void Apply(IReadOnlyDictionary<string, GamepadInputId?> wanted);
    }

    /// <summary>What the built-in controller's own chip takes from Scarlett, and which of its inputs are its own.</summary>
    internal interface IControllerConfig
    {
        /// <summary>The chip remaps buttons itself, back buttons included.</summary>
        bool HardwareRemapping { get; }
        /// <summary>The chip takes trigger actuation points (may ask the chip the first time).</summary>
        bool TriggerRanges { get; }
        /// <summary>The chip takes dead zones and vibration strength (may ask the chip the first time).</summary>
        bool Feel { get; }
        /// <summary>One of the controller's back buttons.</summary>
        bool IsBackButton(GamepadInputId id);
        /// <summary>A gamepad with these USB ids is this device's own controller, not one plugged in.</summary>
        bool IsBuiltInGamepad(ushort vendorId, ushort productId);
        /// <summary>Vibration strength alone, where the controller takes it without the dead zones of <see cref="Feel"/>; null otherwise.</summary>
        IVibrationStrength? Vibration { get; }
        /// <summary>The touchpad's on / off switch, where Scarlett knows the controller's command; null otherwise.</summary>
        ITouchpadSwitch? Touchpad { get; }
        /// <summary>Back buttons sent as controller buttons by the controller itself, where Scarlett knows its command; null otherwise.</summary>
        IBackButtonRemap? BackButtons { get; }
        /// <summary>Gyro moved onto the right stick by the controller itself, where Scarlett knows its command; null otherwise.</summary>
        IGyroStick? GyroStick => null;
    }

    /// <summary>
    /// The controller's own gyro to right stick: the controller adds its motion to the right stick, so a game sees one
    /// controller whose stick also follows the gyro, with nothing for Windows or the game to tell apart (gyro aiming's
    /// "Use gyro as right stick"). Scarlett asks for it while a game with that choice is in front and turns it off
    /// everywhere else; it only ever turns off what it turned on itself.
    /// </summary>
    internal interface IGyroStick
    {
        /// <summary>Once, at start: turn off what an earlier run left on, and send the wish again when the controller comes back.</summary>
        void Start();
        /// <summary>What the controller should do now: <paramref name="wanted"/>, or off (null). Sent only on change, off the calling thread.</summary>
        void Want(GyroStickWanted? wanted, string why);
        /// <summary>Off now, waiting for the controller (Scarlett is closing).</summary>
        void OffNow(string why);
    }

    /// <summary>
    /// Gyro on the right stick as gyro aiming's settings ask for it: while <paramref name="Hold"/> is held
    /// (<see cref="GamepadInputId.Nothing"/>: always), at a sensitivity in gyro aiming's percent, mirrored left to right or not.
    /// </summary>
    internal sealed record GyroStickWanted(GamepadInputId Hold, int Sensitivity, bool InvertHorizontal);

    /// <summary>The device's extra front buttons, as far as Scarlett handles them.</summary>
    internal interface IDeviceButtons
    {
        /// <summary>The family the buttons' names and limits follow (the living-room case is the caller's).</summary>
        DeviceButtonFamily? Family { get; }
        /// <summary>The buttons are the maker's software's while it is in control: Scarlett leaves them alone until it has the device.</summary>
        bool OemOwnsButtonsWhileOemInControl { get; }
        /// <summary>The button that opens Scarlett's menu over a game, by its name on the device.</summary>
        string MenuButtonName { get; }
        /// <summary>
        /// The device's system button (the Xbox Allys' Xbox button), which Windows' shell takes before any app, or null
        /// for a device without one.
        /// </summary>
        ISystemButton? SystemButton { get; }
    }

    /// <summary>
    /// A system button Windows' shell takes before any app (it opens Game Bar on the Xbox Allys' Xbox button). It is
    /// free for Scarlett while something keeps it from the shell: then Windows no longer reacts to it, and Scarlett reads
    /// it and runs what Settings → Controller sets for it. How it is kept from the shell (a driver today) is the
    /// implementation's business, so another driver or device only needs an implementation of its own.
    /// </summary>
    internal interface ISystemButton
    {
        /// <summary>The button's name, as a resource key ("DeviceButtonXbox").</summary>
        string NameKey { get; }
        /// <summary>The button is free for Scarlett now: <see cref="Block"/> is <see cref="SystemButtonBlock.None"/>.</summary>
        bool Free { get; }
        /// <summary>Why it isn't free (<see cref="SystemButtonBlock.Checking"/> until <see cref="Start"/> has read it).</summary>
        SystemButtonBlock Block { get; }
        /// <summary>
        /// Read whether it is free, once, off the UI thread; <see cref="Changed"/> follows. What is read holds for the
        /// session: a change of the driver's settings only reaches Windows' shell after a restart.
        /// </summary>
        void Start();
        /// <summary>Raised (on a pool thread) when <see cref="Block"/> has changed.</summary>
        event Action? Changed;
    }
}
