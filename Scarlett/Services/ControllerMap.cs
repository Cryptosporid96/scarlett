using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>What a slot holds, as people choose it.</summary>
    internal enum FunctionKind
    {
        /// <summary>Untouched: the button itself (primary) or nothing (secondary).</summary>
        Default,
        /// <summary>The button sends nothing.</summary>
        Nothing,
        /// <summary>Another controller button (primary only, written to the controller chip).</summary>
        ControllerButton,
        /// <summary>A keyboard key or combination (a KeyCombo value).</summary>
        Keyboard,
        /// <summary>A Windows action (a HoldShortcuts action id; secondary only).</summary>
        WindowsAction,
        /// <summary>Back paddles' primary only: the paddle switches the other buttons to their secondary function while held.</summary>
        SecondaryFunction,
    }

    /// <summary>A button's two slots.</summary>
    internal enum MapSlot { Primary, Secondary }

    /// <summary>How the panel groups buttons.</summary>
    internal enum ButtonGroup { Face, BumpersAndTriggers, StickClicks, DPad, BackPaddles }

    // The device buttons (Command Center, Library…) come after the back paddles: see ControllerMap.DeviceButtons.cs.

    /// <summary>One function a slot can hold. Make them with the static members (ButtonFunction.Keyboard(…) etc.).</summary>
    internal readonly record struct ButtonFunction(FunctionKind Kind, GamepadInputId Button = GamepadInputId.Nothing, int Key = 0, string? Action = null)
    {
        public static ButtonFunction Default => new(FunctionKind.Default);
        public static ButtonFunction None => new(FunctionKind.Nothing);
        public static ButtonFunction Secondary => new(FunctionKind.SecondaryFunction);
        public static ButtonFunction Controller(GamepadInputId button) => new(FunctionKind.ControllerButton, button);
        /// <summary>keyCombo: a virtual-key code, with KeyCombo modifier flags for a combination (what KeyPicker.Picked gives).</summary>
        public static ButtonFunction Keyboard(int keyCombo) => new(FunctionKind.Keyboard, Key: keyCombo);
        /// <summary>action: one of <see cref="ControllerMap.WindowsActions"/>.</summary>
        public static ButtonFunction Windows(string action) => new(FunctionKind.WindowsAction, Action: action);
    }

    /// <summary>Whether something is possible; ReasonKey (a resource key, for L10n.Get) says why not, or adds a note.</summary>
    internal readonly record struct Availability(bool Available, string? ReasonKey = null)
    {
        public static Availability Yes => new(true);
        public static Availability No(string reasonKey) => new(false, reasonKey);
    }

    /// <summary>A button as the panel shows it.</summary>
    /// <param name="Name">Long name: "A button", "Left back button".</param>
    /// <param name="Label">Short name: "A", "LB", "Left stick click", "Left back button".</param>
    /// <param name="Exists">The current device has it (back paddles only on an Ally).</param>
    /// <param name="Changeable">Its primary can be changed here (false for an Ally's back paddles without chip remapping).</param>
    internal sealed record MapButton(GamepadInputId Id, string Name, string Label, ButtonGroup Group, bool IsPaddle, bool Exists, bool Changeable);

    /// <summary>A button's primary in one map.</summary>
    /// <param name="Function">What it does in this map now: SecondaryFunction for a paddle in that role.</param>
    /// <param name="IsDefault">Untouched: does what it does without any setting.</param>
    /// <param name="Inherited">A game's map: it follows the default map for this button (no own setting).</param>
    /// <param name="AlongsideKey">With a ControllerButton function: a key also typed in games (settings made on the old page), else 0.</param>
    /// <param name="Paused">A paddle set to Secondary function: its own primary, kept but unused until the role is removed.</param>
    internal sealed record PrimaryState(ButtonFunction Function, bool IsDefault, bool Inherited, int AlongsideKey, ButtonFunction? Paused);

    /// <summary>What one slot of one button may hold on this device.</summary>
    /// <param name="Slot">The slot exists and can be edited at all here.</param>
    /// <param name="InactiveReasonKey">Secondary slots while no paddle is set to Secondary function: kept, do nothing; show greyed with this reason.</param>
    /// <param name="Outputs">The controller buttons ControllerButton may pick (empty when not available).</param>
    /// <param name="NoteKey">A note to show with the slot (a resource key), e.g. the known limit of the secondary layer.</param>
    internal sealed record SlotOptions(Availability Slot, string? InactiveReasonKey,
        Availability Default, Availability Nothing, Availability ControllerButton, Availability Keyboard,
        Availability WindowsAction, Availability SecondaryFunction, Availability UseDefault,
        IReadOnlyList<GamepadInputId> Outputs, string? NoteKey)
    {
        public Availability For(FunctionKind kind) => kind switch
        {
            FunctionKind.Default => Default,
            FunctionKind.Nothing => Nothing,
            FunctionKind.ControllerButton => ControllerButton,
            FunctionKind.Keyboard => Keyboard,
            FunctionKind.WindowsAction => WindowsAction,
            _ => SecondaryFunction,
        };
    }

    /// <summary>A map the panel can edit.</summary>
    /// <param name="Game">null = a base map: Global, or In games when <paramref name="InGames"/> is set. May be an app.</param>
    /// <param name="InGames">The In games map (only the device buttons can be changed in it).</param>
    /// <param name="Title">"Global", "In games", "Hades", "Hades  ·  3 changed".</param>
    /// <param name="Changes">Buttons and slots this map changes.</param>
    /// <param name="HasOwnMap">A game or app with its own map (always true for the base maps).</param>
    /// <param name="IsRunning">The game is running now.</param>
    /// <param name="IsEditing">This is the map being edited.</param>
    internal sealed record MapEntry(Game? Game, bool InGames, string Title, int Changes, bool HasOwnMap, bool IsRunning, bool IsEditing);

    /// <summary>
    /// Everything the Controller panel needs about button mapping, so the UI never touches how it is stored. Each button
    /// has two slots, both per map (the default map, which is the Global map's gamepad side, or a game's own map that
    /// falls back to it per button): a primary, and a secondary performed while a back paddle set to "Secondary
    /// function" is held. Which paddle holds the layer is one setting for every map. All members run on the UI thread.
    /// Writes save the settings at once and raise <see cref="Changed"/>; the controller chip and the run-time listener
    /// (GameControllerMapping) follow on their own.
    /// Storage behind it: DefaultPadRemap / GamePadRemaps (controller-button output on the chip), DefaultControllerMap /
    /// GameControllerMaps (keyboard key or combination; 0 in a game's map = nothing here), SecondaryPaddles (the role),
    /// SecondaryFunctions / GameSecondaryFunctions (SecondaryLayer.NothingHere in a game's map = nothing here; see
    /// <see cref="SecondaryLayer"/>).
    /// The Desktop map (desktop controls, in apps that aren't games) is a third kind of map with an API of its own here
    /// (<see cref="EditingDesktop"/> and the Desktop members): one function per button, no secondary, stored only in
    /// DesktopControls through <see cref="DesktopMap"/>.
    /// </summary>
    internal static partial class ControllerMap
    {
        static ControllerMap()
        {
            SettingsStore.Changed += () => Changed?.Invoke();
        }

        /// <summary>Something in the mappings changed (any settings save, or the map being edited). Refresh what is shown.</summary>
        public static event Action? Changed;

        // ------------------------------------------------------------------ device and buttons

        /// <summary>Scarlett writes the controller chip here (ROG Ally, ROG Ally X, ROG Xbox Ally, ROG Xbox Ally X).</summary>
        public static bool ChipRemapping => GameControllerMapping.HardwareRemappingAvailable;

        /// <summary>The 16 buttons in panel order (face, bumpers and triggers, stick clicks, D-pad, back paddles), with what the device has.</summary>
        public static IReadOnlyList<MapButton> Buttons() =>
            GameControllerMapping.Buttons.Select(b => new MapButton(b.Id, ButtonName(b.Id), ButtonLabel(b.Id), GroupOf(b.Id),
                SecondaryLayer.IsPaddle(b.Id), Exists(b.Id), Changeable(b.Id))).ToList();

        /// <summary>Back paddles exist when the chosen profile is an Ally or the hardware is remappable (as the old page shows them).</summary>
        public static bool Exists(GamepadInputId id) =>
            !SecondaryLayer.IsPaddle(id) || DeviceProfile.Get(SettingsStore.Data.DeviceProfile).Ally != null || ChipRemapping;

        /// <summary>Its primary can be changed: every front button; back paddles only with chip remapping.</summary>
        public static bool Changeable(GamepadInputId id) =>
            Exists(id) && (!SecondaryLayer.IsPaddle(id) || ChipRemapping);

        public static ButtonGroup GroupOf(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => ButtonGroup.Face,
            GamepadInputId.LB or GamepadInputId.RB or GamepadInputId.LT or GamepadInputId.RT => ButtonGroup.BumpersAndTriggers,
            GamepadInputId.LS or GamepadInputId.RS => ButtonGroup.StickClicks,
            GamepadInputId.BackLeft or GamepadInputId.BackRight => ButtonGroup.BackPaddles,
            _ => ButtonGroup.DPad,
        };

        // ------------------------------------------------------------------ primary (per map)

        /// <summary>A button's primary in a map (map = null: the default map; a game's map falls back to it).</summary>
        public static PrimaryState GetPrimary(Game? map, GamepadInputId id)
        {
            var (stored, isDefault, alongside) = StoredPrimary(map, id);
            bool inherited = map != null && OwnPad(map, id) == null && OwnKey(map, id) == null;
            if (GameControllerMapping.IsSecondaryPaddle(id))
                return new PrimaryState(ButtonFunction.Secondary, false, false, 0, stored);
            return new PrimaryState(stored, isDefault, inherited, alongside, null);
        }

        /// <summary>
        /// Set a button's primary in a map. Default: the button itself (a paddle: nothing), also in a game's map (where it
        /// overrides the default map; use <see cref="UsePrimaryDefault"/> to follow it). Keyboard on a front button types
        /// the key alongside the button, in games only (the button's own press still reaches the game); on a paddle the
        /// paddle sends only the key, everywhere. SecondaryFunction (paddles) sets the paddle's global role and keeps its
        /// other primary paused; any other choice for a paddle removes that role. Returns false when the slot can't take
        /// the function here (see <see cref="Options"/>); nothing changes then.
        /// </summary>
        public static bool SetPrimary(Game? map, GamepadInputId id, ButtonFunction function)
        {
            var options = Options(map, id, MapSlot.Primary);
            if (!options.Slot.Available || !options.For(function.Kind).Available) return false;
            bool paddle = SecondaryLayer.IsPaddle(id);
            var self = Self(id);
            var data = SettingsStore.Data;
            switch (function.Kind)
            {
                case FunctionKind.SecondaryFunction:
                    SecondaryLayer.SetPaddle(data.SecondaryPaddles, id, true);
                    break;
                case FunctionKind.Default:
                    // A game's map only needs its own setting when the default map changes the button.
                    if (map == null || StoredPrimary(null, id).IsDefault) { WritePad(map, id, null); WriteKey(map, id, null); }
                    else { if (ChipRemapping) WritePad(map, id, self); WriteKey(map, id, 0); }
                    break;
                case FunctionKind.Nothing:
                    WritePad(map, id, GamepadInputId.Nothing);
                    WriteKey(map, id, map == null ? null : 0);
                    break;
                case FunctionKind.ControllerButton:
                    if (!options.Outputs.Contains(function.Button)) return false;
                    WritePad(map, id, function.Button);
                    WriteKey(map, id, map == null ? null : 0);
                    break;
                case FunctionKind.Keyboard:
                    if (KeyCombo.Key(function.Key) == 0) return false;
                    // A paddle types only the key (the chip types it, or F13 / F14 that Scarlett turns into it); a front
                    // button stays itself and the key is typed alongside it in games.
                    if (paddle || map == null || ChipRemapping) WritePad(map, id, paddle ? GamepadInputId.Nothing : self);
                    WriteKey(map, id, function.Key);
                    break;
                default:
                    return false;
            }
            if (paddle && function.Kind != FunctionKind.SecondaryFunction)
                SecondaryLayer.SetPaddle(data.SecondaryPaddles, id, false);
            SettingsStore.Save();
            return true;
        }

        /// <summary>A game's map: drop its own setting for the button so it follows the default map ("Use default").</summary>
        public static bool UsePrimaryDefault(Game map, GamepadInputId id)
        {
            if (!Changeable(id)) return false;
            WritePad(map, id, null);
            WriteKey(map, id, null);
            SettingsStore.Save();
            return true;
        }

        /// <summary>X on a primary: the default map goes back to Default; a game's map follows the default map again.</summary>
        public static bool ClearPrimary(Game? map, GamepadInputId id) =>
            map == null ? SetPrimary(null, id, ButtonFunction.Default) : UsePrimaryDefault(map, id);

        /// <summary>
        /// Clear a whole map: a game's (or app's) own keys, buttons, secondary functions, triggers, dead zones, vibration
        /// and device buttons; for the Global map (null) its keys, secondary functions, triggers, dead zones, vibration,
        /// front buttons and device buttons (the back paddles keep their setting, as on the old page, and so does which
        /// paddle holds the secondary layer, which is one setting for every map).
        /// </summary>
        public static void ClearMap(Game? map)
        {
            var data = SettingsStore.Data;
            if (map != null)
            {
                data.GameControllerMaps.Remove(map.Key); data.GamePadRemaps.Remove(map.Key); data.GameTriggers.Remove(map.Key);
                data.GameSecondaryFunctions.Remove(map.Key);
                data.DeviceButtons = DeviceButtons.WithoutGame(data.DeviceButtons, map.Key);
            }
            else
            {
                data.DefaultControllerMap.Clear();
                data.SecondaryFunctions.Clear();
                data.DefaultTriggers = new TriggerRange();
                foreach (var id in data.DefaultPadRemap.Keys.Where(k => !Handheld.IsBackButton(k)).ToList()) data.DefaultPadRemap.Remove(id);
                data.DeviceButtons = DeviceButtons.WithoutBase(data.DeviceButtons, inGames: false);
            }
            ClearFeel(map);
            SettingsStore.Save();
        }

        /// <summary>
        /// A map's dead zones and vibration back to default. A game's map follows the default map again; the default map
        /// gets the chip's own values written out rather than nothing, so the chip doesn't keep what was set. Does not save.
        /// </summary>
        public static void ClearFeel(Game? map)
        {
            var data = SettingsStore.Data;
            if (map != null) { data.GameDeadZones.Remove(map.Key); data.GameVibration.Remove(map.Key); return; }
            if (data.DefaultDeadZones != null) data.DefaultDeadZones = new StickDeadZones();
            if (data.DefaultVibration != null) data.DefaultVibration = ControllerFeel.VibrationDefault;
        }

        // ------------------------------------------------------------------ secondary (per map; the layer's role is global)

        /// <summary>
        /// The secondary layer exists on this device: chip remapping (the Allys' paddles), or back buttons of the
        /// device's own that can hold it (a Legion Go or Go 2, experimental: <see cref="DeviceLayerAvailable"/>);
        /// elsewhere nothing of it is shown or runs.
        /// </summary>
        public static bool SecondaryLayerAvailable => ChipRemapping || DeviceLayerAvailable;

        /// <summary>The layer is on: available and at least one paddle (or back button) is set to Secondary function. Otherwise secondaries are kept but do nothing.</summary>
        public static bool SecondaryLayerActive => GameControllerMapping.SecondaryLayerActive;

        /// <summary>
        /// Whether the panel shows the secondary functions: always where the chip has the layer (greyed, with the paddle
        /// roles one press away, until a paddle has the role); where the device's back buttons hold it, once one of them
        /// has the role, which is set on that back button's own page.
        /// </summary>
        public static bool SecondaryRowsShown => ChipRemapping || (DeviceLayerAvailable && SecondaryLayerActive);

        /// <summary>
        /// "Another controller button" as a secondary is not possible: Scarlett has no virtual controller, and the chip's
        /// second slot does nothing on this model. Show it as unavailable (<see cref="SecondaryControllerButtonReasonKey"/>).
        /// </summary>
        public const bool SecondaryControllerButtonSupported = false;
        public const string SecondaryControllerButtonReasonKey = "SecondaryControllerButtonUnavailable";

        /// <summary>
        /// What the game gets while the layer is held, to state once near it: on the chip's Allys, nothing from the
        /// buttons with a secondary while <see cref="SecondaryHidesOwnPress"/> is on, else their own press, with only
        /// their ordinary keyboard key replaced. Where back buttons hold the layer (a Legion Go), their own press always
        /// (experimental).
        /// </summary>
        public static string SecondaryLimitKey => !ChipRemapping ? "SecondaryBackButtonNote"
            : SecondaryHidesOwnPress ? "SecondaryOwnPressHidden" : "SecondaryOwnPressStillReachesGame";

        /// <summary>The same for one button: the triggers can't be kept back (the chip doesn't remap them), so their own press still reaches the game.</summary>
        public static string SecondaryLimitKeyFor(GamepadInputId id) =>
            ChipRemapping && SecondaryHidesOwnPress && !AllyController.Remappable.Contains(id) ? "SecondaryOwnPressStillReachesGame" : SecondaryLimitKey;

        /// <summary>
        /// On the chip's Allys: while a Secondary-function paddle is held, the buttons with a secondary send nothing to the
        /// game (SecondarySilence). Experimental, on by default, one setting for every map.
        /// </summary>
        public static bool SecondaryHidesOwnPress => SettingsStore.Data.SecondaryHidesOwnPress;

        public static void SetSecondaryHidesOwnPress(bool on)
        {
            if (SettingsStore.Data.SecondaryHidesOwnPress == on) return;
            SettingsStore.Data.SecondaryHidesOwnPress = on;
            SettingsStore.Save();
        }

        /// <summary>Paddles set to Secondary function (empty without chip remapping, where there are none to set).</summary>
        public static IReadOnlyList<GamepadInputId> SecondaryPaddles =>
            ChipRemapping ? SettingsStore.Data.SecondaryPaddles.Where(SecondaryLayer.IsPaddle).ToList() : Array.Empty<GamepadInputId>();

        public static bool IsSecondaryPaddle(GamepadInputId id) => GameControllerMapping.IsSecondaryPaddle(id);

        /// <summary>
        /// Set or clear a paddle's Secondary-function role (global, both paddles share one layer). Its own primary is kept
        /// and comes back when the role is removed. False when the layer isn't available or id isn't a paddle.
        /// </summary>
        public static bool SetPaddleRole(GamepadInputId paddle, bool secondary)
        {
            if (!ChipRemapping || !SecondaryLayer.IsPaddle(paddle)) return false;
            SecondaryLayer.SetPaddle(SettingsStore.Data.SecondaryPaddles, paddle, secondary);
            SettingsStore.Save();
            return true;
        }

        /// <summary>
        /// A button's secondary function in a map (map = null: the Global map; a game's map falls back to it per button):
        /// Default (none), Nothing (the game's own nothing, over a secondary the Global map has), Keyboard or
        /// WindowsAction. Kept while the layer is off.
        /// </summary>
        public static ButtonFunction GetSecondary(Game? map, GamepadInputId id)
        {
            var (f, own) = SecondaryLayer.Of(SettingsStore.Data.SecondaryFunctions, map == null ? null : OwnSecondaries(map), id);
            if (f == null) return ButtonFunction.Default;
            if (SecondaryLayer.IsNothingHere(f)) return own ? ButtonFunction.None : ButtonFunction.Default;
            return KeyCombo.Key(f.Key) != 0 ? ButtonFunction.Keyboard(f.Key) : ButtonFunction.Windows(f.Action!);
        }

        /// <summary>The button has a secondary that does something in this map (its own, or the Global map's it follows).</summary>
        public static bool HasSecondary(Game? map, GamepadInputId id) => GetSecondary(map, id).Kind is FunctionKind.Keyboard or FunctionKind.WindowsAction;

        /// <summary>A game's map: it follows the Global map's secondary for this button (no own setting).</summary>
        public static bool SecondaryInherited(Game? map, GamepadInputId id) => map != null && OwnSecondary(map, id) == null;

        /// <summary>
        /// The map sets the button's secondary itself, which is what X clears: in the Global map a secondary that does
        /// something, in a game's map any own setting (its own nothing too).
        /// </summary>
        public static bool SecondaryIsOwn(Game? map, GamepadInputId id) => map == null ? HasSecondary(null, id) : !SecondaryInherited(map, id);

        /// <summary>
        /// Set a button's secondary in a map: Keyboard or WindowsAction; Default / Nothing for none. In the Global map
        /// none removes it. In a game's map a function becomes the game's own, over the Global map's; none becomes the
        /// game's own nothing where the Global map has a secondary for the button (so the game doesn't get it), and
        /// otherwise drops the game's own setting, as a primary set to default does. Use <see cref="UseSecondaryDefault"/>
        /// to follow the Global map. Works while the layer is off (kept, does nothing until a paddle has the role). False
        /// for paddles, ControllerButton, without the layer, or where the map being edited fixes the gamepad buttons.
        /// </summary>
        public static bool SetSecondary(Game? map, GamepadInputId id, ButtonFunction function)
        {
            var options = Options(map, id, MapSlot.Secondary);
            if (!options.Slot.Available || !options.For(function.Kind).Available) return false;
            SecondaryFunction? value = function.Kind switch
            {
                FunctionKind.Keyboard when KeyCombo.Key(function.Key) != 0 => new SecondaryFunction { Key = function.Key },
                FunctionKind.WindowsAction when SecondaryLayer.IsKnownAction(function.Action) => new SecondaryFunction { Action = function.Action },
                FunctionKind.Default or FunctionKind.Nothing => null,
                _ => new SecondaryFunction(),
            };
            if (value is { Key: 0, Action: null }) return false;
            var data = SettingsStore.Data;
            if (map == null) SecondaryLayer.Set(data.SecondaryFunctions, id, value);
            else
            {
                // None in a game's map only needs its own setting when the Global map gives the button a secondary.
                if (value == null && SecondaryLayer.Of(data.SecondaryFunctions, null, id).Value != null) value = SecondaryLayer.NothingHere();
                WriteSecondary(map, id, value);
            }
            SettingsStore.Save();
            return true;
        }

        /// <summary>A game's map: drop its own secondary for the button so it follows the Global map ("Use default").</summary>
        public static bool UseSecondaryDefault(Game map, GamepadInputId id)
        {
            if (!Options(map, id, MapSlot.Secondary).UseDefault.Available) return false;
            WriteSecondary(map, id, null);
            SettingsStore.Save();
            return true;
        }

        /// <summary>X on a secondary: the Global map's is removed; a game's map follows the Global map's again.</summary>
        public static bool ClearSecondary(Game? map, GamepadInputId id) =>
            map == null ? SetSecondary(null, id, ButtonFunction.Default) : UseSecondaryDefault(map, id);

        // ------------------------------------------------------------------ capabilities

        /// <summary>What a slot of a button may hold in a map on this device, with reasons for what it can't.</summary>
        public static SlotOptions Options(Game? map, GamepadInputId id, MapSlot slot)
        {
            bool paddle = SecondaryLayer.IsPaddle(id), chip = ChipRemapping;
            var no = Availability.No("ButtonNotOnThisDevice");
            if (!Exists(id) || id == GamepadInputId.Nothing)
                return new SlotOptions(no, null, no, no, no, no, no, no, no, Array.Empty<GamepadInputId>(), null);

            if (slot == MapSlot.Secondary)
            {
                var slotOk = !SecondaryLayerAvailable ? Availability.No("SecondaryNeedsChipRemapping")
                    : paddle ? Availability.No("PaddlesHaveNoSecondary")
                    // Like the primaries: the In games map and apps follow the Global map's secondaries (see PadLockedReasonKey).
                    : PadLockedReasonKey is { } lockedHere ? Availability.No(lockedHere) : Availability.Yes;
                if (!slotOk.Available)
                    return new SlotOptions(slotOk, null, slotOk, slotOk, slotOk, slotOk, slotOk, slotOk, slotOk, Array.Empty<GamepadInputId>(), null);
                // A button that sends nothing in this map can't be seen pressed, so its secondary can't start there.
                string note = GameControllerMapping.OutputOf(map, id) == GamepadInputId.Nothing ? "SecondaryNeedsAPress" : SecondaryLimitKeyFor(id);
                return new SlotOptions(Availability.Yes, SecondaryLayerActive ? null : "SecondaryInactive",
                    Availability.Yes, Availability.Yes, Availability.No(SecondaryControllerButtonReasonKey), Availability.Yes,
                    Availability.Yes, Availability.No("SecondaryFunctionIsForPaddles"),
                    map != null ? Availability.Yes : Availability.No("UseDefaultIsForGameMaps"),
                    Array.Empty<GamepadInputId>(), note);
            }

            // In the In games map the buttons follow the Global map, and in apps they are themselves: only the map being
            // edited can say so, since the gamepad side has no such maps (see PadLockedReasonKey).
            if (PadLockedReasonKey is { } locked)
            {
                var fixedHere = Availability.No(locked);
                return new SlotOptions(fixedHere, null, fixedHere, fixedHere, fixedHere, fixedHere, fixedHere, fixedHere, fixedHere, Array.Empty<GamepadInputId>(), null);
            }
            if (paddle && !chip)
            {
                var blocked = Availability.No("AssignThisButtonInYourDeviceControllerSoftware");
                return new SlotOptions(blocked, null, blocked, blocked, blocked, blocked, blocked, blocked, blocked, Array.Empty<GamepadInputId>(), null);
            }
            var output = !chip ? Availability.No("NeedsChipRemapping")
                : paddle || AllyController.Remappable.Contains(id) ? Availability.Yes
                : Availability.No("TheTriggersCantBeChangedOnTheAlly");
            return new SlotOptions(Availability.Yes, null,
                Default: Availability.Yes,
                Nothing: output,
                ControllerButton: output,
                Keyboard: Availability.Yes,
                WindowsAction: Availability.No("WindowsActionsAreSecondaryOnly"),
                SecondaryFunction: paddle ? Availability.Yes : Availability.No("SecondaryFunctionIsForPaddles"),
                UseDefault: map != null ? Availability.Yes : Availability.No("UseDefaultIsForGameMaps"),
                Outputs: output.Available ? AllyController.Outputs : Array.Empty<GamepadInputId>(),
                NoteKey: paddle ? (map != null ? "PaddleKeyNoteEveryGameRole" : "PaddleKeyNote") : "ButtonKeyNote");
        }

        // ------------------------------------------------------------------ names

        /// <summary>
        /// The Windows actions a secondary can run, in display order (HoldShortcuts ids; name them with <see cref="ActionName"/>):
        /// without Game Bar while "Open Quick access instead of Game Bar" is on (DeviceButtons.WindowsActionChoices).
        /// </summary>
        public static IReadOnlyList<string> WindowsActions => DeviceButtons.WindowsActionChoices(QuickAccessReplacesGameBar);

        /// <summary>The actions of a list a picker offers (DeviceButtons.Offered): without Game Bar while Quick access replaces it.</summary>
        public static IReadOnlyList<string> OfferedActions(IEnumerable<string> actions) => DeviceButtons.Offered(actions, QuickAccessReplacesGameBar);

        /// <summary>A saved Windows action as a picker ticks it: Game Bar as Quick access while Quick access replaces it.</summary>
        public static string? DisplayedAction(string? saved) => saved == null ? null : DeviceButtons.EffectiveAction(saved, QuickAccessReplacesGameBar);

        /// <summary>
        /// "Task View", "Game Bar"… for a HoldShortcuts action id, named as it runs: Game Bar is named Quick access while
        /// "Open Quick access instead of Game Bar" is on (DeviceButtons.EffectiveAction).
        /// </summary>
        public static string ActionName(string action) => DeviceButtons.EffectiveAction(action, QuickAccessReplacesGameBar) switch
        {
            HoldShortcuts.TaskView => L10n.Get("HoldActionTaskView"),
            HoldShortcuts.QuickMenu => L10n.Get("HoldActionQuickMenu"),
            HoldShortcuts.GameBar => L10n.Get("HoldActionGameBar"),
            HoldShortcuts.Screenshot => L10n.Get("HoldActionScreenshot"),
            HoldShortcuts.Record => L10n.Get("HoldActionRecord"),
            HoldShortcuts.Keyboard => L10n.Get("HoldActionKeyboard"),
            HoldShortcuts.TaskManager => L10n.Get("HoldActionTaskManager"),
            HoldShortcuts.DesktopControls => L10n.Get("HoldActionDesktopControls"),
            _ => L10n.Get("HoldActionNothing"),
        };

        /// <summary>Long button name: "A button", "LB", "Left stick click", "Left back button".</summary>
        public static string ButtonName(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => L10n.Format("0Button", id),
            _ => ButtonLabel(id),
        };

        /// <summary>Short button name, as an output: "A", "LB", "D-pad left", "Nothing".</summary>
        public static string ButtonLabel(GamepadInputId id) => id switch
        {
            GamepadInputId.Nothing => L10n.Get("Nothing"),
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => id.ToString(),
            _ => GameControllerMapping.LabelOf(id),
        };

        /// <summary>"H", "Left Shift", "Ctrl + Shift + S" for a key value (KeyCombo).</summary>
        public static string KeyName(int value) =>
            KeyCombo.Name(value, KeyPicker.NameOf, key => L10n.Format("Key0", $"0x{key:X2}"), ModifierName);

        /// <summary>The name of a KeyCombo modifier flag: "Ctrl", "Shift", "Alt", "Win".</summary>
        public static string ModifierName(int flag) => flag switch
        {
            KeyCombo.Ctrl => L10n.Get("ModifierCtrl"),
            KeyCombo.Shift => L10n.Get("ModifierShift"),
            KeyCombo.Alt => L10n.Get("ModifierAlt"),
            _ => L10n.Get("ModifierWin"),
        };

        /// <summary>
        /// A function's name in a slot of a button: "A (default)", "Nothing", "B", "Ctrl + Shift + S", "Task View",
        /// "Secondary function". A secondary's Default reads "Nothing".
        /// </summary>
        public static string FunctionName(GamepadInputId id, MapSlot slot, ButtonFunction function) => function.Kind switch
        {
            FunctionKind.Default => slot == MapSlot.Secondary || SecondaryLayer.IsPaddle(id) ? L10n.Get("Nothing")
                : L10n.Format("FunctionDefault0", ButtonLabel(id)),
            FunctionKind.Nothing => L10n.Get("Nothing"),
            FunctionKind.ControllerButton => function.Button == id ? ButtonLabel(id) + L10n.Get("ItselfSuffix") : ButtonLabel(function.Button),
            FunctionKind.Keyboard => KeyName(function.Key),
            FunctionKind.WindowsAction => ActionName(function.Action ?? ""),
            _ => L10n.Get("SecondaryFunction"),
        };

        /// <summary>The primary as one line: "A (default)", "B + H", "Ctrl + Shift + S  ·  default", "Secondary function".</summary>
        public static string PrimaryText(Game? map, GamepadInputId id)
        {
            var p = GetPrimary(map, id);
            string text = FunctionName(id, MapSlot.Primary, p.Function);
            if (p.AlongsideKey != 0) text += " + " + KeyName(p.AlongsideKey);
            if (map != null && p.Inherited && !p.IsDefault) text += L10n.Get("DefaultSuffixMid");
            return text;
        }

        /// <summary>
        /// The secondary as one line in a map: "Nothing", "Ctrl + Shift + S", "Task View", "Task View  ·  default" (a
        /// game's map following the Global map's).
        /// </summary>
        public static string SecondaryText(Game? map, GamepadInputId id)
        {
            var f = GetSecondary(map, id);
            string text = FunctionName(id, MapSlot.Secondary, f);
            if (SecondaryInherited(map, id) && f.Kind != FunctionKind.Default) text += L10n.Get("DefaultSuffixMid");
            return text;
        }

        // ------------------------------------------------------------------ maps

        private static Game? _editing;

        /// <summary>
        /// The map being edited: a game's or app's own, or null for a base map (Global, or In games while
        /// <see cref="EditingInGames"/>; setting this leaves the In games or Desktop map, see <see cref="Edit"/>). Shared with
        /// the in-game menu; reset each run.
        /// </summary>
        public static Game? Editing
        {
            get => _editing;
            set => Edit(value);
        }

        /// <summary>
        /// The maps to choose from: the two base maps (Global, In games), then games with their own map, then
        /// every other game, then, where the device has device buttons (the only thing an app's map holds), apps the
        /// same way. Within each group the running game comes first, then the most recently played, then by name.
        /// </summary>
        public static IReadOnlyList<MapEntry> Maps()
        {
            var running = PowerService.RunningGames().Select(g => g.Key).ToHashSet();
            if (PowerService.ForegroundGame is { } fg) running.Add(fg.Key);
            var list = new List<MapEntry>
            {
                new(null, false, MapTitle(null), ChangeCount(null), true, false, !_desktop && _editing == null && !_editingInGames),
                new(null, true, L10n.Get("MapInGames"), InGamesChangeCount(), true, false, !_desktop && EditingInGames),
            };
            var entries = LibraryService.Games.Where(g => !g.IsApp).ToList();
            if (DeviceFamily != null) entries.AddRange(LibraryService.Apps);
            foreach (bool app in new[] { false, true })
                foreach (bool own in new[] { true, false })
                    foreach (var g in entries.Where(g => g.IsApp == app && HasOwnMap(g) == own)
                        .OrderByDescending(g => running.Contains(g.Key)).ThenByDescending(g => g.LastPlayed)
                        .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
                        list.Add(new MapEntry(g, false, MapTitle(g), ChangeCount(g), own, running.Contains(g.Key), !_desktop && _editing?.Key == g.Key));
            return list;
        }

        /// <summary>The game (or app) has its own keys, buttons, secondary functions or device buttons.</summary>
        public static bool HasOwnMap(Game game) =>
            SettingsStore.Data.GameControllerMaps.ContainsKey(game.Key) || SettingsStore.Data.GamePadRemaps.ContainsKey(game.Key)
            || SettingsStore.Data.GameSecondaryFunctions.ContainsKey(game.Key)
            || DeviceButtons.HasGameMap(SettingsStore.Data.DeviceButtons, game.Key);

        /// <summary>
        /// Buttons and slots a map changes: a game's buttons with their own primary; the Global map's buttons that differ
        /// from themselves (the back paddles' first-run D-pad left / right not counted). Secondary functions the map sets
        /// itself count as one more each (a game's own nothing too), where the device has the layer, and device button
        /// slots the map sets count too, where the device has them. The In games map: <see cref="InGamesChangeCount"/>.
        /// </summary>
        public static int ChangeCount(Game? map)
        {
            var data = SettingsStore.Data;
            int device = DeviceFamily == null ? 0 : DeviceButtons.ChangeCount(data.DeviceButtons, false, map?.Key);
            int secondaries = !SecondaryLayerAvailable ? 0
                : map != null ? (OwnSecondaries(map)?.Keys.Count(id => OwnSecondary(map, id) != null) ?? 0)
                : data.SecondaryFunctions.Count(entry => !SecondaryLayer.IsPaddle(entry.Key) && SecondaryLayer.IsSet(entry.Value));
            if (map != null)
                return device + secondaries + (data.GameControllerMaps.TryGetValue(map.Key, out var keys) ? keys.Keys : Enumerable.Empty<GamepadInputId>())
                    .Union(data.GamePadRemaps.TryGetValue(map.Key, out var pads) ? pads.Keys : Enumerable.Empty<GamepadInputId>()).Count();
            return device + secondaries + data.DefaultControllerMap.Where(k => k.Value != 0).Select(k => k.Key)
                .Union(data.DefaultPadRemap.Where(p => !IsSeeded(p.Key, p.Value)).Select(p => p.Key)).Count();

            static bool IsSeeded(GamepadInputId id, GamepadInputId output) =>
                (id == GamepadInputId.BackLeft && output == GamepadInputId.DPadLeft) || (id == GamepadInputId.BackRight && output == GamepadInputId.DPadRight);
        }

        /// <summary>"Global" (null), "Hades", "Hades  ·  3 changed". The In games map: <see cref="EditingTitle"/>.</summary>
        public static string MapTitle(Game? map)
        {
            if (map == null) return L10n.Get("MapGlobal");
            int n = ChangeCount(map);
            return n > 0 ? L10n.Format("0DotNChanged", map.Name, n) : map.Name;
        }

        // ------------------------------------------------------------------ the Desktop map

        private static bool _desktop;

        /// <summary>
        /// The picture page edits the Desktop map (what the controller does in apps that aren't games) instead of
        /// <see cref="Editing"/>. Kept beside Editing rather than in it, so the game or default map underneath comes back
        /// when this is cleared. Setting <see cref="Editing"/> clears it, so the in-game menu opening a game's map never
        /// lands here; Settings clears it when it closes.
        /// </summary>
        public static bool EditingDesktop
        {
            get => _desktop;
            set
            {
                if (value == _desktop) return;
                _desktop = value;
                Changed?.Invoke();
            }
        }

        /// <summary>The desktop controls settings in use. Never change it in place (the output thread reads it): see <see cref="ChangeDesktop"/>.</summary>
        public static DesktopControlsSettings Desktop => SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings();

        /// <summary>
        /// Put a changed copy of the desktop controls settings in place and save. <paramref name="change"/> gets the
        /// settings in use and returns a new instance (a Copy, or one of the DesktopMap helpers that return one). This
        /// only ever writes DesktopControls, never the maps the controller chip carries, so no edit here reaches the chip.
        /// </summary>
        public static void ChangeDesktop(Func<DesktopControlsSettings, DesktopControlsSettings> change)
        {
            SettingsStore.Data.DesktopControls = change(Desktop);
            SettingsStore.Save();
        }

        /// <summary>Desktop controls are set to be on in this game instead of its own controller map (DesktopControlsSettings.OnGames).</summary>
        public static bool DesktopInGame(Game game) => DesktopControls.OnInGame(Desktop, game.Key);

        /// <summary>
        /// Turn desktop controls on or off in a game. On while they are switched off in Settings switches them on there
        /// too, as the toggle does: the person asked for them.
        /// </summary>
        public static void SetDesktopInGame(Game game, bool on) => ChangeDesktop(settings =>
        {
            var next = DesktopMap.WithGame(settings, game.Key, on);
            if (on) next.Enabled = true;
            return next;
        });

        /// <summary>
        /// A button's Desktop map function can be changed here: the buttons the map covers, with the back paddles only
        /// where Scarlett writes the controller chip (elsewhere the device's own software decides what they send).
        /// </summary>
        public static bool DesktopChangeable(GamepadInputId id) =>
            Array.IndexOf(DesktopMap.Buttons, id) >= 0 && Exists(id) && (!SecondaryLayer.IsPaddle(id) || ChipRemapping);

        /// <summary>A button's function in the Desktop map: its own, or the default layout's.</summary>
        public static DesktopFunction GetDesktop(GamepadInputId id) => DesktopMap.Get(Desktop, id);

        /// <summary>The button does what the default layout says in the Desktop map.</summary>
        public static bool DesktopIsDefault(GamepadInputId id) => DesktopMap.IsDefault(Desktop, id);

        /// <summary>
        /// A button's line in the Desktop map: its function there, or "Secondary function" for a back paddle in that role
        /// (the role is the same in every map, and the paddle's own Desktop map function waits until it is removed).
        /// </summary>
        public static string DesktopText(GamepadInputId id) =>
            IsSecondaryPaddle(id) ? L10n.Get("SecondaryFunction") : DesktopMapNames.Function(GetDesktop(id));

        /// <summary>The button differs from the Desktop map's default layout as the picture marks it: also a paddle set to Secondary function.</summary>
        public static bool DesktopIsChanged(GamepadInputId id) => IsSecondaryPaddle(id) || !DesktopIsDefault(id);

        /// <summary>
        /// Set a button's Desktop map function (null: back to the default layout). False when it can't be changed here.
        /// Choosing what a back paddle itself does takes its Secondary-function role away, as in the other maps.
        /// </summary>
        public static bool SetDesktop(GamepadInputId id, DesktopFunction? function)
        {
            if (!DesktopChangeable(id)) return false;
            if (IsSecondaryPaddle(id)) SecondaryLayer.SetPaddle(SettingsStore.Data.SecondaryPaddles, id, false);
            ChangeDesktop(settings => DesktopMap.With(settings, id, function));
            return true;
        }

        /// <summary>X on a label of the Desktop map: these buttons back to the default layout, in one save.</summary>
        public static void ResetDesktop(IEnumerable<GamepadInputId> buttons)
        {
            var changed = buttons.Where(id => DesktopChangeable(id) && DesktopIsChanged(id)).ToList();
            if (changed.Count == 0) return;
            // A paddle set to Secondary function is back to its own function, as X does in the other maps.
            foreach (var id in changed.Where(IsSecondaryPaddle).ToList())
                SecondaryLayer.SetPaddle(SettingsStore.Data.SecondaryPaddles, id, false);
            ChangeDesktop(settings =>
            {
                foreach (var id in changed) settings = DesktopMap.With(settings, id, null);
                return settings;
            });
        }

        /// <summary>"Clear this map" on the Desktop map: every button back to the default layout. Speeds, sticks and the app lists stay.</summary>
        public static void ClearDesktopMap() => ChangeDesktop(DesktopMap.Reset);

        /// <summary>Buttons the Desktop map changes from the default layout.</summary>
        public static int DesktopChangeCount() => DesktopMap.ChangeCount(Desktop);

        /// <summary>"Desktop map", "Desktop map  ·  2 changed".</summary>
        public static string DesktopMapTitle()
        {
            int n = DesktopChangeCount();
            return n > 0 ? L10n.Format("0DotNChanged", L10n.Get("DesktopMap"), n) : L10n.Get("DesktopMap");
        }

        // ------------------------------------------------------------------ storage

        private static GamepadInputId Self(GamepadInputId id) => SecondaryLayer.IsPaddle(id) ? GamepadInputId.Nothing : id;

        /// <summary>The primary as stored (ignoring a Secondary-function role).</summary>
        private static (ButtonFunction Function, bool IsDefault, int Alongside) StoredPrimary(Game? map, GamepadInputId id)
        {
            var output = GameControllerMapping.OutputOf(map, id);
            int key = GameControllerMapping.KeyOf(map, id);
            if (KeyCombo.Key(key) == 0) key = 0;
            var self = Self(id);
            if (output != self) return output == GamepadInputId.Nothing
                ? (ButtonFunction.None, false, 0)
                : (ButtonFunction.Controller(output), false, key);
            if (key != 0) return (ButtonFunction.Keyboard(key), false, 0);
            return (SecondaryLayer.IsPaddle(id) ? ButtonFunction.None : ButtonFunction.Default, true, 0);
        }

        private static GamepadInputId? OwnPad(Game map, GamepadInputId id) =>
            SettingsStore.Data.GamePadRemaps.TryGetValue(map.Key, out var own) && own.TryGetValue(id, out var o) ? o : null;

        private static int? OwnKey(Game map, GamepadInputId id) =>
            SettingsStore.Data.GameControllerMaps.TryGetValue(map.Key, out var own) && own.TryGetValue(id, out var k) ? k : null;

        /// <summary>value: an output; null = remove (follow the default, or the button itself in the default map). Does not save.</summary>
        private static void WritePad(Game? map, GamepadInputId id, GamepadInputId? value)
        {
            var settings = SettingsStore.Data;
            Dictionary<GamepadInputId, GamepadInputId> pads;
            if (map == null) pads = settings.DefaultPadRemap;
            else if (!settings.GamePadRemaps.TryGetValue(map.Key, out pads!))
                settings.GamePadRemaps[map.Key] = pads = new Dictionary<GamepadInputId, GamepadInputId>();
            if (value is { } v && !(map == null && v == Self(id))) pads[id] = v;
            else pads.Remove(id);
            if (map != null && pads.Count == 0) settings.GamePadRemaps.Remove(map.Key);
        }

        private static Dictionary<GamepadInputId, SecondaryFunction>? OwnSecondaries(Game map) =>
            SettingsStore.Data.GameSecondaryFunctions.TryGetValue(map.Key, out var own) ? own : null;

        /// <summary>A game's own secondary for the button (a function, or SecondaryLayer.NothingHere), or null when it follows the Global map.</summary>
        private static SecondaryFunction? OwnSecondary(Game map, GamepadInputId id) =>
            OwnSecondaries(map) is { } own && own.TryGetValue(id, out var f) && (SecondaryLayer.IsSet(f) || SecondaryLayer.IsNothingHere(f)) ? f : null;

        /// <summary>value: a function or SecondaryLayer.NothingHere; null = remove (follow the Global map). Does not save.</summary>
        private static void WriteSecondary(Game map, GamepadInputId id, SecondaryFunction? value)
        {
            var settings = SettingsStore.Data;
            if (!settings.GameSecondaryFunctions.TryGetValue(map.Key, out var own))
                settings.GameSecondaryFunctions[map.Key] = own = new Dictionary<GamepadInputId, SecondaryFunction>();
            SecondaryLayer.Set(own, id, value, gameMap: true);
            if (own.Count == 0) settings.GameSecondaryFunctions.Remove(map.Key);
        }

        /// <summary>key: a KeyCombo value; 0 = nothing in this game's map; null = remove (follow the default). Does not save.</summary>
        private static void WriteKey(Game? map, GamepadInputId id, int? key)
        {
            var settings = SettingsStore.Data;
            var keys = settings.DefaultControllerMap;
            if (map != null && !settings.GameControllerMaps.TryGetValue(map.Key, out keys!))
                settings.GameControllerMaps[map.Key] = keys = new Dictionary<GamepadInputId, int>();
            if (key is int value && (value != 0 || map != null)) keys[id] = value;
            else keys.Remove(id);
            if (map != null && keys.Count == 0) settings.GameControllerMaps.Remove(map.Key);
        }
    }
}
