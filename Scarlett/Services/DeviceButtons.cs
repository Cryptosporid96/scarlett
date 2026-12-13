using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>The devices with extra front buttons Scarlett handles, as far as the buttons' names and limits differ.</summary>
    internal enum DeviceButtonFamily
    {
        /// <summary>ROG Xbox Ally and Xbox Ally X: Armoury Crate (left, code 166) and Library (right).</summary>
        XboxAlly,
        /// <summary>ROG Ally and Ally X, the ones without an Xbox button: Command Center (left, 166) and Armoury Crate (right).</summary>
        Ally,
        /// <summary>
        /// Legion Go and Go 2: Legion L (left, reported as the Command Center button) and Legion R (right, as Library),
        /// and the back buttons and the wheel's click (<see cref="DeviceButtons.ExtrasOn"/>).
        /// </summary>
        LegionGo,
        /// <summary>Legion Go S: Legion L and Legion R only (Scarlett doesn't read its back buttons).</summary>
        LegionGoS,
    }

    /// <summary>A device button's slots, each per map: Press, Hold, and Secondary (what a press does while the secondary layer is held).</summary>
    internal enum DeviceSlot { Press, Hold, Secondary }

    /// <summary>
    /// Where a device button is: on the front, left or right (a label on that side of the controller picture), or on
    /// the back (listed together under one "Back buttons" label, since the picture shows the front).
    /// </summary>
    internal enum DeviceButtonPlace { Left, Right, Back }

    /// <summary>
    /// A device button beyond the two chip slots every family has (<see cref="DeviceButtons.Buttons"/>) and the Xbox
    /// Allys' Xbox button: one entry of a family's list (<see cref="DeviceButtons.ExtrasOn"/>).
    /// </summary>
    /// <param name="Id">Its key in the maps: unique across families, never "library", "commandCenter" or "xbox".</param>
    /// <param name="NameKey">The resource key of its name.</param>
    /// <param name="Place">Where it is on the device.</param>
    /// <param name="Order">Its place among the family's extra buttons in lists, lowest first.</param>
    /// <param name="Hold">
    /// It has a hold slot, timed in software where its family's listener reads it (DevicePressOrHold). The back buttons
    /// have none: they are held as modifiers.
    /// </param>
    /// <param name="PressDefault">What its press does until changed (an action id).</param>
    /// <param name="HoldsKeys">
    /// A key or combination set on it is held down for as long as the button is held (back buttons are used as held
    /// modifiers in games), rather than tapped once per press.
    /// </param>
    /// <param name="RemapCode">
    /// The button's code in the controller's own remap command, where the controller can send it as a gamepad button
    /// (<see cref="DeviceFunction.Pad"/>, applied through Devices.IBackButtonRemap); null where it can't.
    /// </param>
    internal sealed record DeviceButtonInfo(string Id, string NameKey, DeviceButtonPlace Place, int Order,
        bool Hold = false, string PressDefault = HoldShortcuts.Nothing, bool HoldsKeys = true, byte? RemapCode = null);

    /// <summary>
    /// What a device button's slot offers in its picker (<see cref="DeviceButtons.ChoicesFor"/>): Windows (the Xbox
    /// button's own choice), the controller buttons the controller can send for it (empty where it can't), Scarlett's
    /// actions and the Windows actions, each in display order.
    /// </summary>
    internal sealed record DeviceChoices(bool Windows, IReadOnlyList<string> ScarlettActions, IReadOnlyList<string> WindowsActions)
    {
        public IReadOnlyList<GamepadInputId> ControllerButtons { get; init; } = Array.Empty<GamepadInputId>();
    }

    /// <summary>
    /// What a slot of a device button does: an action (<see cref="DeviceButtons.Nothing"/>, one of Scarlett's, or a
    /// Windows action by its HoldShortcuts id), a keyboard key or combination (a KeyCombo value), tapped once or, on
    /// a button that holds keys (<see cref="DeviceButtonInfo.HoldsKeys"/>), held with the button, or a controller
    /// button (<see cref="Pad"/>), which the controller itself sends for the button, so Scarlett runs nothing for it.
    /// </summary>
    internal readonly record struct DeviceFunction(string? Action, int Key = 0, GamepadInputId? Pad = null)
    {
        public static DeviceFunction None => new(DeviceButtons.Nothing);
        public static DeviceFunction Of(string action) => new(action);
        public static DeviceFunction Keyboard(int keyCombo) => new(null, keyCombo);
        /// <summary>A controller button the controller sends in place of the device button.</summary>
        public static DeviceFunction Controller(GamepadInputId button) => new(null, 0, button);
        /// <summary>The Xbox button's "Windows": what Windows does with the button (see <see cref="DeviceButtons.Windows"/>).</summary>
        public static DeviceFunction LeftToWindows => new(DeviceButtons.Windows);
        public bool IsKey => KeyCombo.Key(Key) != 0;
        public bool IsPad => !IsKey && Pad != null;
        public bool IsNothing => !IsKey && !IsPad && (Action == null || Action == DeviceButtons.Nothing);
        public bool IsWindows => !IsKey && !IsPad && Action == DeviceButtons.Windows;
    }

    /// <summary>
    /// The device buttons' maps: what a press and a hold of each button does everywhere (Global), in games and in one
    /// game or app, and, in the same maps, what a press does while a Secondary-function paddle (on a Legion Go, back
    /// button) is held. The buttons are the two
    /// HoldShortcuts slots: <see cref="CommandCenter"/> (press code 166: Command Center on the Ally and Ally X, Armoury
    /// Crate on the Xbox Allys, Legion L on a Legion Go) and <see cref="Library"/> (147 and 56: the Library button, the
    /// older Allys' Armoury Crate button, Legion R). The Xbox Allys add <see cref="Xbox"/>, the Xbox button, read from the
    /// controller's raw reports rather than the ASUS chip, while it is free: a press and a hold, both <see cref="Windows"/>
    /// until changed. A family can add buttons of its own (<see cref="ExtrasOn"/>: the Legion Go's back buttons and its
    /// wheel's click), each with a press. With a library game or app in front a slot's value comes from its own map, else from the In games
    /// map, else from the Global map, else the default; with nothing from the library in front, from the Global map, else
    /// the default. The secondary follows the same rule (its default is nothing) and replaces the press while the layer
    /// is held, since Scarlett handles the press in software.
    /// This is the part that decides; MainWindow listens and runs, ControllerMap edits. Free of Windows calls so it can
    /// be tested. Settings are never changed in place: every change returns a new <see cref="DeviceButtonSettings"/>.
    /// </summary>
    internal static class DeviceButtons
    {
        internal const string CommandCenter = HoldShortcuts.CommandCenterSlot, Library = HoldShortcuts.LibrarySlot;
        /// <summary>
        /// The two chip buttons every family has, the left one of the Allys first. Also what the settings from before
        /// the maps and the setup screens' holds are about (<see cref="Migrate"/>, <see cref="SetupHolds"/>), so the
        /// Xbox button is not one of them: <see cref="ButtonsOn"/> lists a device's buttons.
        /// </summary>
        internal static readonly string[] Buttons = { CommandCenter, Library };

        /// <summary>The Xbox Allys' Xbox button (top left). Only on <see cref="DeviceButtonFamily.XboxAlly"/>.</summary>
        internal const string Xbox = "xbox";
        private static readonly string[] XboxAllyButtons = { Xbox, CommandCenter, Library };

        /// <summary>
        /// A value only the Xbox button's slots can have, and their default: what Windows does with the button, a press
        /// opening Game Bar and a hold Task View. The button is offered only while it is free (Windows' shell can't hear
        /// it: ButtonsOn), so Scarlett runs those itself then (<see cref="Effective"/>).
        /// </summary>
        internal const string Windows = "windows";

        internal const string Nothing = HoldShortcuts.Nothing;
        /// <summary>Scarlett's own actions: the in-game menu, the Command Center widget in Game Bar, Scarlett's Library.</summary>
        internal const string Menu = "menu", Widget = "widget", OpenLibrary = "library";
        internal static readonly string[] ScarlettActions = { Menu, Widget, OpenLibrary };
        /// <summary>The Windows actions a slot can run (HoldShortcuts ids), in display order.</summary>
        internal static readonly string[] WindowsActions = HoldShortcuts.Actions.Where(a => a != HoldShortcuts.Nothing).ToArray();

        internal static bool IsKnownAction(string? action) =>
            action == Nothing || Array.IndexOf(ScarlettActions, action) >= 0 || Array.IndexOf(WindowsActions, action) >= 0;

        /// <summary>Whether a button's slots can have this action: the known ones, and <see cref="Windows"/> for the Xbox button only.</summary>
        internal static bool IsChoice(string button, string? action) => IsKnownAction(action) || (button == Xbox && action == Windows);

        // ------------------------------------------------------------------ extra buttons

        /// <summary>The Legion Go and Go 2's back buttons and the mouse wheel's click (ids of <see cref="DeviceButtonInfo"/>).</summary>
        internal const string Y1 = "y1", Y2 = "y2", Y3 = "y3", M1 = "m1", M2 = "m2", M3 = "m3", WheelClick = "wheelClick";

        /// <summary>
        /// The Legion Go and Go 2's buttons beyond Legion L and R, as LegionButtons decodes them from the controller's
        /// vendor reports: a press each, nothing until set, keys held with the button. The two further buttons on the
        /// front of the left controller are still to be identified in the reports; each will be one entry here with
        /// <see cref="DeviceButtonPlace.Left"/> and Hold set (the listener times holds by id), and one bit in LegionButtons. The remap codes are the button codes of
        /// the controller's remap command (LegionControllerReports.RemapCommand); M1 and the wheel's click have none.
        /// </summary>
        private static readonly DeviceButtonInfo[] LegionGoExtras =
        {
            new(Y1, "DeviceButtonY1", DeviceButtonPlace.Back, 10, RemapCode: 0x1C),
            new(Y2, "DeviceButtonY2", DeviceButtonPlace.Back, 20, RemapCode: 0x1D),
            new(Y3, "DeviceButtonY3", DeviceButtonPlace.Back, 30, RemapCode: 0x1E),
            new(M1, "DeviceButtonM1", DeviceButtonPlace.Back, 40),
            new(M2, "DeviceButtonM2", DeviceButtonPlace.Back, 50, RemapCode: 0x21),
            new(M3, "DeviceButtonM3", DeviceButtonPlace.Back, 60, RemapCode: 0x22),
            new(WheelClick, "DeviceButtonWheelClick", DeviceButtonPlace.Back, 70),
        };

        /// <summary>
        /// The controller buttons a device button can be (<see cref="DeviceFunction.Pad"/>), in display order. The stick
        /// directions the controller could also send are left out.
        /// </summary>
        internal static readonly GamepadInputId[] ControllerButtons =
        {
            GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y,
            GamepadInputId.LB, GamepadInputId.RB, GamepadInputId.LT, GamepadInputId.RT,
            GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft, GamepadInputId.DPadRight,
            GamepadInputId.LS, GamepadInputId.RS, GamepadInputId.View, GamepadInputId.Menu,
        };

        /// <summary>
        /// Whether the button can be a controller button: it has a remap code. Whether the device can apply it is the
        /// caller's to check (Devices.IControllerConfig.BackButtons).
        /// </summary>
        internal static bool CanBeController(string button) => Extra(button)?.RemapCode != null;

        /// <summary>A family's buttons that can be controller buttons, in their order.</summary>
        internal static IReadOnlyList<DeviceButtonInfo> RemappableOn(DeviceButtonFamily family) =>
            ExtrasOn(family).Where(e => e.RemapCode != null).OrderBy(e => e.Order).ToArray();

        private static readonly Dictionary<string, DeviceButtonInfo> ExtrasById = LegionGoExtras.ToDictionary(e => e.Id);

        /// <summary>A family's extra buttons, in their order; none on the Allys and the Go S.</summary>
        internal static IReadOnlyList<DeviceButtonInfo> ExtrasOn(DeviceButtonFamily family) =>
            family == DeviceButtonFamily.LegionGo ? LegionGoExtras : Array.Empty<DeviceButtonInfo>();

        /// <summary>An extra button by its id, on any family, or null for the chip slots, the Xbox button and unknown ids.</summary>
        internal static DeviceButtonInfo? Extra(string button) => ExtrasById.GetValueOrDefault(button);

        /// <summary>Whether a key or combination on this button is held down while the button is held (else tapped once per press).</summary>
        internal static bool HoldsKeys(string button) => Extra(button)?.HoldsKeys == true;

        /// <summary>Whether the button is on the back of the device.</summary>
        internal static bool IsBack(string button) => Extra(button)?.Place == DeviceButtonPlace.Back;

        /// <summary>
        /// Whether the family's back buttons can hold the secondary layer (the Secondary function role, kept in
        /// <see cref="DeviceButtonSettings.LayerButtons"/>): the Legion Go and Go 2. The Allys' layer is their chip's
        /// paddles (SecondaryLayer), not these.
        /// </summary>
        internal static bool HasLayerButtons(DeviceButtonFamily family) => ExtrasOn(family).Any(e => e.Place == DeviceButtonPlace.Back);

        /// <summary>Whether a button can have the Secondary function role on this family: one of its back buttons.</summary>
        internal static bool CanBeLayerButton(DeviceButtonFamily family, string button) =>
            Extra(button) is { Place: DeviceButtonPlace.Back } extra && ExtrasOn(family).Contains(extra);

        /// <summary>Whether a button has the Secondary function role on this family.</summary>
        internal static bool IsLayerButton(DeviceButtonSettings? settings, DeviceButtonFamily family, string button) =>
            settings?.LayerButtons != null && settings.LayerButtons.Contains(button) && CanBeLayerButton(family, button);

        /// <summary>The family's buttons with the Secondary function role, in their order.</summary>
        internal static IReadOnlyList<string> LayerButtonsOn(DeviceButtonSettings? settings, DeviceButtonFamily family) =>
            ExtrasOn(family).Where(e => IsLayerButton(settings, family, e.Id)).OrderBy(e => e.Order).Select(e => e.Id).ToArray();

        /// <summary>The Legion Go line-up, whose buttons are Scarlett's only while it controls the device.</summary>
        internal static bool IsLegion(DeviceButtonFamily family) => family is DeviceButtonFamily.LegionGo or DeviceButtonFamily.LegionGoS;

        // ------------------------------------------------------------------ devices

        /// <summary>
        /// A device's buttons, in the order the panel lists them: the Xbox Allys' Xbox button first, while it is free
        /// (<paramref name="systemButtonFree"/>: a driver keeps it from Windows' shell, so Windows no longer opens Game Bar
        /// on it and Scarlett can read it). While it isn't, Windows takes the press before any app and Scarlett neither
        /// lists nor watches the button, whatever an earlier build saved for it. The family's extra buttons follow the
        /// two chip slots.
        /// </summary>
        internal static IReadOnlyList<string> ButtonsOn(DeviceButtonFamily family, bool systemButtonFree = false)
        {
            var extras = ExtrasOn(family);
            var front = systemButtonFree && family == DeviceButtonFamily.XboxAlly ? XboxAllyButtons : Buttons;
            return extras.Count == 0 ? front : front.Concat(extras.OrderBy(e => e.Order).Select(e => e.Id)).ToArray();
        }

        /// <summary>The family for the hardware found, or null where Scarlett handles no device buttons (also a living-room PC).</summary>
        internal static DeviceButtonFamily? FamilyFor(bool ally, bool hasXboxButton, bool legion, bool livingRoom, bool legionGoS = false) =>
            livingRoom ? null
            : ally ? (hasXboxButton ? DeviceButtonFamily.XboxAlly : DeviceButtonFamily.Ally)
            : legion ? (legionGoS ? DeviceButtonFamily.LegionGoS : DeviceButtonFamily.LegionGo) : null;

        /// <summary>The resource key of a button's name on a device: each device's own name for it.</summary>
        internal static string NameKey(DeviceButtonFamily family, string button) =>
            button == Xbox ? "DeviceButtonXbox" : Extra(button) is { } extra ? extra.NameKey : (family, button == CommandCenter) switch
            {
                (DeviceButtonFamily.XboxAlly, true) => "DeviceButtonArmouryCrate",
                (DeviceButtonFamily.XboxAlly, false) => "DeviceButtonLibrary",
                (DeviceButtonFamily.Ally, true) => "DeviceButtonCommandCenter",
                (DeviceButtonFamily.Ally, false) => "DeviceButtonArmouryCrate",
                (_, true) => "DeviceButtonLegionL",
                _ => "DeviceButtonLegionR",
            };

        /// <summary>
        /// Whether the button is on the left of the device: the Command Center slot on every device (on a Legion Go,
        /// Legion L), the Xbox button (top left), and an extra button placed there.
        /// </summary>
        internal static bool IsLeft(DeviceButtonFamily family, string button) =>
            Extra(button) is { } extra ? extra.Place == DeviceButtonPlace.Left : button == Xbox || button == CommandCenter;

        /// <summary>
        /// Whether a button has the slot on a device at all. The Ally and Ally X have no Command Center hold: the device
        /// types Ctrl+Alt+Del itself (<see cref="HoldShortcuts.SlotCanHold"/>). Whether the secondary layer works on this
        /// Ally (chip remapping) is the caller's to check. The Xbox button is on the Xbox Allys only, with a press and a
        /// hold and no secondary: the layer belongs to the chip, which never sees that button. Legion L and R have a press
        /// and a hold on every Legion (the hold timed in software), and a secondary where the back buttons can hold the
        /// layer (<see cref="HasLayerButtons"/>). An extra button is on its own family only, with a press, the hold its
        /// entry says, and a secondary where the family's back buttons hold the layer. A button with the Secondary
        /// function role has none of its slots while it has it: the caller checks (<see cref="IsLayerButton"/>).
        /// </summary>
        internal static bool SlotExists(DeviceButtonFamily family, string button, DeviceSlot slot)
        {
            if (button == Xbox) return family == DeviceButtonFamily.XboxAlly && slot != DeviceSlot.Secondary;
            if (Extra(button) is { } extra)
                return ExtrasOn(family).Contains(extra) && slot switch
                {
                    DeviceSlot.Press => true,
                    DeviceSlot.Hold => extra.Hold,
                    _ => HasLayerButtons(family),
                };
            return slot switch
            {
                DeviceSlot.Press => true,
                DeviceSlot.Hold => IsLegion(family) || HoldShortcuts.SlotCanHold(button, family == DeviceButtonFamily.XboxAlly),
                _ => !IsLegion(family) || HasLayerButtons(family),
            };
        }

        /// <summary>
        /// Whether a button (by press code) obeys its map now; otherwise the press keeps what Scarlett does with it
        /// without any setting. On an Ally: the older Allys' Armoury Crate code (56) always, the others while Scarlett
        /// is in control (Armoury Crate acts on them otherwise). On a Legion Go: while Scarlett is in control (Legion
        /// Space opens itself on them otherwise). Never on a living-room PC, and a third-party app in control keeps
        /// the Library button. On the Xbox Ally X20 code 56 never gets here: there it is taken for a held Command Center
        /// button (AllyButtonGestures), which asks as that button (166) and so needs Scarlett in control.
        /// </summary>
        internal static bool Applies(byte code, DeviceButtonFamily? family, bool scarlettControl, bool thirdPartyHasButtons)
        {
            if (family == null || HoldShortcuts.SlotFor(code) is not { } button) return false;
            if (thirdPartyHasButtons && button == Library) return false;
            if (IsLegion(family.Value)) return scarlettControl;
            return code == AllyButtonGestures.ArmouryCratePress || scarlettControl;
        }

        /// <summary>
        /// The same for an extra button (by id; they have no press code): on its own family, under the same condition
        /// as Legion L and R, while Scarlett is in control.
        /// </summary>
        internal static bool ExtraApplies(string button, DeviceButtonFamily? family, bool scarlettControl) =>
            family is { } f && Extra(button) is { } extra && ExtrasOn(f).Contains(extra) && scarlettControl;

        /// <summary>
        /// The same for a button as Settings shows it: the Ally and Ally X's Armoury Crate button is the one that always
        /// counts. So does the Xbox button: Scarlett reads it from the controller's raw reports, not the chip Armoury
        /// Crate has.
        /// </summary>
        internal static bool NeedsScarlettControl(DeviceButtonFamily family, string button) =>
            button != Xbox && !(family == DeviceButtonFamily.Ally && button == Library);

        // ------------------------------------------------------------------ reading

        /// <summary>
        /// What a slot does until changed. Command Center opens Scarlett's menu, with the quick menu over anything that
        /// isn't a game with the in-game menu, and opens the quick menu on a hold. Library: Scarlett's Library, Task View
        /// on a hold. On a Legion (<paramref name="family"/>), Legion L and R do nothing on a hold: until one is set, their
        /// press goes at once rather than waiting to tell a press from a hold. The Xbox button: Windows, for both,
        /// so the button does what it does without Scarlett (<see cref="Effective"/>). An extra button: its entry's
        /// press, nothing on a hold. No secondary. Without a family, the Allys' defaults.
        /// </summary>
        internal static DeviceFunction Default(string button, DeviceSlot slot, DeviceButtonFamily? family = null) => slot switch
        {
            DeviceSlot.Secondary => DeviceFunction.None,
            _ when Extra(button) is { } extra => slot == DeviceSlot.Press ? DeviceFunction.Of(extra.PressDefault) : DeviceFunction.None,
            _ when button == Xbox => DeviceFunction.LeftToWindows,
            DeviceSlot.Press => DeviceFunction.Of(button == CommandCenter ? Menu : OpenLibrary),
            _ when family is { } f && IsLegion(f) => DeviceFunction.None,
            _ => DeviceFunction.Of(HoldShortcuts.Default(button)),
        };

        /// <summary>
        /// A button's saved value as a function, or null when there is none or this version doesn't know it. A controller
        /// button counts only on a button that can be one (<see cref="CanBeController"/>) and only for one of
        /// <see cref="ControllerButtons"/>.
        /// </summary>
        internal static DeviceFunction? Read(DeviceButtonFunction? saved, string button)
        {
            if (saved == null) return null;
            if (KeyCombo.Key(saved.Key) != 0) return DeviceFunction.Keyboard(saved.Key);
            if (saved.Pad != null) return ControllerButtonOf(button, saved.Pad) is { } pad ? DeviceFunction.Controller(pad) : null;
            return IsChoice(button, saved.Action) ? DeviceFunction.Of(saved.Action!) : null;
        }

        /// <summary>A saved controller button (its GamepadInputId name) as one this button can be, or null.</summary>
        private static GamepadInputId? ControllerButtonOf(string button, string pad) =>
            CanBeController(button) && Enum.TryParse<GamepadInputId>(pad, ignoreCase: false, out var id)
            && Array.IndexOf(ControllerButtons, id) >= 0 && pad == id.ToString() ? id : null;

        /// <summary>Whether a button's press can be this controller button: the button can be one and the target is offered.</summary>
        internal static bool IsControllerChoice(string button, GamepadInputId pad) =>
            CanBeController(button) && Array.IndexOf(ControllerButtons, pad) >= 0;

        /// <summary>
        /// A base map's own value for a slot (<paramref name="inGames"/>: the In games map, else the Global map), or null
        /// when it sets none.
        /// </summary>
        internal static DeviceFunction? BaseOwn(DeviceButtonSettings? settings, bool inGames, string button, DeviceSlot slot) =>
            SlotOf(inGames ? settings?.InGames : settings?.Global, button, slot);

        /// <summary>
        /// What a slot does in a base map: the Global map's own value, else the default (the family's:
        /// <see cref="Default"/>); the In games map's own value, else the Global map's.
        /// </summary>
        internal static DeviceFunction BaseValue(DeviceButtonSettings? settings, bool inGames, string button, DeviceSlot slot,
            DeviceButtonFamily? family = null) =>
            (inGames ? BaseOwn(settings, true, button, slot) : null) ?? BaseOwn(settings, false, button, slot) ?? Default(button, slot, family);

        /// <summary>A game's or app's own value for a slot, or null when it follows the In games map.</summary>
        internal static DeviceFunction? GameOwn(DeviceButtonSettings? settings, string gameKey, string button, DeviceSlot slot) =>
            settings != null && settings.Games.TryGetValue(gameKey, out var map) ? SlotOf(map, button, slot) : null;

        /// <summary>
        /// What a slot does in a context. gameKey: the library game or app in front (its own map, over the In games map,
        /// over the Global map); null: nothing from the library is in front (the Global map). The default is the
        /// family's (<see cref="Default"/>).
        /// </summary>
        internal static DeviceFunction Resolve(DeviceButtonSettings? settings, string button, DeviceSlot slot, string? gameKey,
            DeviceButtonFamily? family = null) =>
            gameKey != null && GameOwn(settings, gameKey, button, slot) is { } own ? own
            : BaseValue(settings, gameKey != null, button, slot, family);

        /// <summary>
        /// Whether a button's hold does something in any map (Global, In games, any game's or app's own), or by default.
        /// A button whose hold does nothing anywhere needs no telling a press from a hold, so its press goes at once,
        /// on the way down (DevicePressOrHold); one with a hold somewhere waits for the release or the hold time, in
        /// every context alike. False where the button has no hold on this device.
        /// </summary>
        internal static bool HoldSetAnywhere(DeviceButtonSettings? settings, DeviceButtonFamily family, string button)
        {
            if (!SlotExists(family, button, DeviceSlot.Hold)) return false;
            if (Does(Default(button, DeviceSlot.Hold, family))) return true;
            if (settings == null) return false;
            if (Does(BaseOwn(settings, false, button, DeviceSlot.Hold)) || Does(BaseOwn(settings, true, button, DeviceSlot.Hold))) return true;
            foreach (var gameKey in settings.Games.Keys)
                if (Does(GameOwn(settings, gameKey, button, DeviceSlot.Hold))) return true;
            return false;

            static bool Does(DeviceFunction? f) => f is { IsNothing: false, IsPad: false, IsWindows: false };
        }

        /// <summary>
        /// The map context the device buttons follow (the gameKey of <see cref="Resolve"/>): with Quick access open, the
        /// game or app beside it (<paramref name="foreground"/>: the library entry of the process in front, seen through
        /// the sidebar); with the in-game menu open, the game it is open over; with Scarlett itself in front, none (the
        /// Global map); otherwise the library game or app in front, if any.
        /// </summary>
        internal static string? ContextOf(bool quickMenuOpen, bool gameMenuOpen, string? gameMenuGame, bool scarlettInFront, Func<string?> foreground) =>
            quickMenuOpen ? foreground() : gameMenuOpen ? gameMenuGame : scarlettInFront ? null : foreground();

        /// <summary>
        /// A button's secondary function in a context (as <see cref="Resolve"/>: a game's or app's own, over the In games
        /// map, over the Global map; gameKey null: the Global map), <see cref="DeviceFunction.None"/> when it has none.
        /// </summary>
        internal static DeviceFunction SecondaryOf(DeviceButtonSettings? settings, string button, string? gameKey = null) =>
            Resolve(settings, button, DeviceSlot.Secondary, gameKey);

        /// <summary>Whether the game or app has any setting of its own.</summary>
        internal static bool HasGameMap(DeviceButtonSettings? settings, string gameKey) =>
            settings != null && settings.Games.TryGetValue(gameKey, out var map) && map.Count > 0;

        // ------------------------------------------------------------------ deciding

        /// <summary>
        /// What a press runs, or null for nothing (also the Xbox button's Windows while the button isn't free: Windows
        /// has the press then, and a controller button: the controller sends it, Scarlett runs nothing). While a
        /// Secondary-function paddle or back button is held (layerHeld) a button with a secondary in the same context
        /// (<paramref name="gameKey"/>, as for the press) runs that instead of its press; one without, or whose map sets
        /// it to nothing, keeps its press. A button with the Secondary function role itself runs nothing: it
        /// only holds the layer. What runs is the effective function (<see cref="Effective"/>):
        /// <paramref name="quickAccess"/> is "Open Quick access instead of Game Bar", <paramref name="systemButtonFree"/>
        /// whether the Xbox button is free.
        /// </summary>
        internal static DeviceFunction? ForPress(DeviceButtonSettings? settings, DeviceButtonFamily family, string button, string? gameKey, bool layerHeld,
            bool quickAccess = false, bool systemButtonFree = false)
        {
            if (IsLayerButton(settings, family, button)) return null;
            if (layerHeld && SlotExists(family, button, DeviceSlot.Secondary) && SecondaryOf(settings, button, gameKey) is { IsNothing: false, IsPad: false } secondary)
                return Effective(secondary, DeviceSlot.Secondary, quickAccess, systemButtonFree);
            var press = Effective(Resolve(settings, button, DeviceSlot.Press, gameKey, family), DeviceSlot.Press, quickAccess, systemButtonFree);
            return press.IsNothing || press.IsWindows || press.IsPad ? null : press;
        }

        /// <summary>
        /// What a hold runs, or null for nothing (also where the button has no hold on this device, and the Xbox
        /// button's Windows while the button isn't free: Windows keeps its long presses then). Effective, as for
        /// <see cref="ForPress"/>.
        /// </summary>
        internal static DeviceFunction? ForHold(DeviceButtonSettings? settings, DeviceButtonFamily family, string button, string? gameKey,
            bool quickAccess = false, bool systemButtonFree = false)
        {
            if (!SlotExists(family, button, DeviceSlot.Hold) || IsLayerButton(settings, family, button)) return null;
            var hold = Effective(Resolve(settings, button, DeviceSlot.Hold, gameKey, family), DeviceSlot.Hold, quickAccess, systemButtonFree);
            return hold.IsNothing || hold.IsWindows || hold.IsPad ? null : hold;
        }

        // ------------------------------------------------------------------ effective actions

        /// <summary>
        /// The action that runs for a saved Windows or Scarlett action. With "Open Quick access instead of Game Bar" on
        /// (<paramref name="quickAccess"/>) the actions that open Game Bar (Game Bar itself, and the Command Center widget
        /// inside it) open Quick access (<see cref="HoldShortcuts.QuickMenu"/>); every other action is itself. Nothing
        /// saved is rewritten: turning the setting off puts everything back.
        /// </summary>
        internal static string EffectiveAction(string action, bool quickAccess) =>
            quickAccess && (action == HoldShortcuts.GameBar || action == Widget) ? HoldShortcuts.QuickMenu : action;

        /// <summary>
        /// What a slot's saved function does (<see cref="EffectiveAction"/>), with the Xbox button's
        /// <see cref="Windows"/>: while the button is free (<paramref name="systemButtonFree"/>) Windows can't hear it, so
        /// Windows means what Windows would do, Game Bar on a press and Task View on a hold, and Scarlett runs that;
        /// otherwise it stays Windows (Windows keeps the button). A key and a controller button are themselves.
        /// </summary>
        internal static DeviceFunction Effective(DeviceFunction function, DeviceSlot slot, bool quickAccess, bool systemButtonFree)
        {
            if (function.IsKey || function.IsPad || function.Action is not { } action) return function;
            if (action == Windows)
            {
                if (!systemButtonFree) return function;
                action = slot == DeviceSlot.Hold ? HoldShortcuts.TaskView : HoldShortcuts.GameBar;
            }
            return DeviceFunction.Of(EffectiveAction(action, quickAccess));
        }

        /// <summary>
        /// A slot's function as the Controller panel names and ticks it: the effective one where that is Quick access
        /// standing in for Game Bar (a saved Game Bar, widget or Xbox press at Windows, with the setting on), otherwise
        /// the saved one, so the Xbox button's Windows keeps its own name and says what it does underneath.
        /// </summary>
        internal static DeviceFunction Displayed(DeviceFunction function, DeviceSlot slot, bool quickAccess, bool systemButtonFree)
        {
            var effective = Effective(function, slot, quickAccess, systemButtonFree);
            return function.IsWindows && effective.Action != HoldShortcuts.QuickMenu ? function : effective;
        }

        /// <summary>
        /// The choices a slot's picker offers: Windows (the Xbox button only, and not for its press while Quick access
        /// stands in for what Windows would open there), Scarlett's actions and the Windows actions, in display order.
        /// With <paramref name="quickAccess"/> on, Game Bar and the Command Center widget aren't offered: Quick access is
        /// what they open. The controller buttons (<see cref="ControllerButtons"/>) for the press of a button that can be
        /// one, on a device whose controller can apply them (<paramref name="controllerButtons"/>).
        /// </summary>
        internal static DeviceChoices ChoicesFor(string button, DeviceSlot slot, bool quickAccess, bool systemButtonFree,
            bool controllerButtons = false) => new(
            button == Xbox && slot != DeviceSlot.Secondary && !(quickAccess && systemButtonFree && slot == DeviceSlot.Press),
            Offered(ScarlettActions, quickAccess),
            WindowsActionChoices(quickAccess))
        {
            ControllerButtons = controllerButtons && slot == DeviceSlot.Press && CanBeController(button)
                ? DeviceButtons.ControllerButtons : Array.Empty<GamepadInputId>(),
        };

        /// <summary>The Windows actions (HoldShortcuts ids) a picker offers, in display order: without Game Bar while Quick access replaces it.</summary>
        internal static IReadOnlyList<string> WindowsActionChoices(bool quickAccess) => Offered(WindowsActions, quickAccess);

        /// <summary>
        /// The actions of a list a picker offers, in its order: those that are themselves when run
        /// (<see cref="EffectiveAction"/>), so no two choices do the same.
        /// </summary>
        internal static IReadOnlyList<string> Offered(IEnumerable<string> actions, bool quickAccess) =>
            actions.Where(a => EffectiveAction(a, quickAccess) == a).ToArray();

        /// <summary>
        /// Whether the Command Center button's press still opens the in-game menu in a context (as <see cref="Resolve"/>).
        /// That press is the only button for the menu on the device, so Settings warns when it is moved off it.
        /// </summary>
        internal static bool PressOpensMenu(DeviceButtonSettings? settings, string? gameKey) =>
            Resolve(settings, CommandCenter, DeviceSlot.Press, gameKey) is { IsKey: false, Action: Menu };

        // ------------------------------------------------------------------ changing

        /// <summary>
        /// A base map (<paramref name="inGames"/>: In games, else Global) with a slot set; value null: not set,
        /// so the Global map has the default and the In games map follows the Global map. The Global map doesn't keep a
        /// value equal to the default (the family's: <see cref="Default"/>), which is what not set means there; the In
        /// games map does, since there it stands against what the Global map says. Returns the new settings, null when no
        /// map sets anything any more.
        /// </summary>
        internal static DeviceButtonSettings? WithBase(DeviceButtonSettings? settings, bool inGames, string button, DeviceSlot slot, DeviceFunction? value,
            DeviceButtonFamily? family = null)
        {
            var next = Copy(settings);
            if (!inGames && value is { } v && v == Default(button, slot, family)) value = null;
            SetSlot(inGames ? next.InGames : next.Global, button, slot, value);
            return Trim(next);
        }

        /// <summary>
        /// A Global map slot set (or, value null, put back to its default) as Settings → Controller sets it from the
        /// Global page, which is where it opens outside a game: what is set there applies everywhere, so the In games
        /// map's own value for the same slot goes too and the In games map follows the Global map for it again. Without
        /// that, an In games value nobody can see from that page (one kept from before the Global map existed, when the
        /// panel opened on In games, or pinned by <see cref="Upgrade"/>) quietly wins over every Global change in games.
        /// A game's or app's own map keeps its value: that one is set over the game itself, where it shows.
        /// </summary>
        internal static DeviceButtonSettings? WithGlobal(DeviceButtonSettings? settings, string button, DeviceSlot slot, DeviceFunction? value,
            DeviceButtonFamily? family = null)
        {
            var next = WithBase(settings, false, button, slot, value, family);
            return BaseOwn(next, true, button, slot) == null ? next : WithBase(next, true, button, slot, null, family);
        }

        /// <summary>
        /// A game's or app's map with a slot set; value null: follow the In games map again. A value equal to the In
        /// games map's is kept: it stays when that map changes.
        /// </summary>
        internal static DeviceButtonSettings? WithGame(DeviceButtonSettings? settings, string gameKey, string button, DeviceSlot slot, DeviceFunction? value)
        {
            var next = Copy(settings);
            if (!next.Games.TryGetValue(gameKey, out var map)) next.Games[gameKey] = map = new();
            SetSlot(map, button, slot, value);
            return Trim(next);
        }

        /// <summary>
        /// A button's Secondary function role given (<paramref name="on"/>) or taken away. The role is the same in every
        /// map; whether the button can have it is the caller's to check (<see cref="CanBeLayerButton"/>).
        /// </summary>
        internal static DeviceButtonSettings? WithLayerButton(DeviceButtonSettings? settings, string button, bool on)
        {
            var next = Copy(settings);
            next.LayerButtons.Remove(button);
            if (on) next.LayerButtons.Add(button);
            next.LayerButtons.Sort(StringComparer.Ordinal);
            return Trim(next);
        }

        /// <summary>A base map with nothing set: the Global map back to the defaults, the In games map following the Global map.</summary>
        internal static DeviceButtonSettings? WithoutBase(DeviceButtonSettings? settings, bool inGames)
        {
            var next = Copy(settings);
            (inGames ? next.InGames : next.Global).Clear();
            return Trim(next);
        }

        /// <summary>A game's or app's own map removed: it follows the In games map again.</summary>
        internal static DeviceButtonSettings? WithoutGame(DeviceButtonSettings? settings, string gameKey)
        {
            var next = Copy(settings);
            next.Games.Remove(gameKey);
            return Trim(next);
        }

        /// <summary>How many slots a map sets itself: a base map (gameKey null; In games, or Global) or a game's or app's.</summary>
        internal static int ChangeCount(DeviceButtonSettings? settings, bool inGames, string? gameKey)
        {
            if (settings == null) return 0;
            var map = gameKey != null ? settings.Games.GetValueOrDefault(gameKey) : inGames ? settings.InGames : settings.Global;
            return map == null ? 0 : map.Sum(entry => (Read(entry.Value.Press, entry.Key) != null ? 1 : 0) + (Read(entry.Value.Hold, entry.Key) != null ? 1 : 0)
                + (Read(entry.Value.Secondary, entry.Key) != null ? 1 : 0));
        }

        // ------------------------------------------------------------------ settings from before the maps

        /// <summary>
        /// Settings saved before the maps existed (Settings → In game → Button shortcuts): one press choice and one hold
        /// choice per button, which applied everywhere, so each goes into both base maps. A choice equal to the default
        /// (a press left at "default": Scarlett's menu with its widget fallback, or Scarlett's Library) is what the maps'
        /// defaults do, so nothing is written for it; neither for a value this version doesn't know. A slot a map already
        /// sets is kept. Returns the settings to save (null: all defaults); the caller drops the old entries.
        /// </summary>
        internal static DeviceButtonSettings? Migrate(IReadOnlyDictionary<string, string>? press, IReadOnlyDictionary<string, string>? holds,
            DeviceButtonSettings? existing)
        {
            var next = existing;
            foreach (var button in Buttons)
            {
                Move(press, button, DeviceSlot.Press);
                Move(holds, button, DeviceSlot.Hold);
            }
            return next;

            void Move(IReadOnlyDictionary<string, string>? saved, string button, DeviceSlot slot)
            {
                if (saved == null || !saved.TryGetValue(button, out var action) || Array.IndexOf(HoldShortcuts.Actions, action) < 0) return;
                if (DeviceFunction.Of(action) == Default(button, slot)) return;
                foreach (bool inGames in new[] { true, false })
                    if (BaseOwn(next, inGames, button, slot) == null)
                        next = WithBase(next, inGames, button, slot, DeviceFunction.Of(action));
            }
        }

        // ------------------------------------------------------------------ maps from before the Global map

        /// <summary>
        /// How the maps are read now (<see cref="DeviceButtonSettings.Version"/>). 2: Global, In games and a game's own,
        /// each over the one before, for the secondary function as for the press and hold, and on a Legion Go, Legion L
        /// in the Command Center slot and Legion R in the Library slot. 1: the same, with one secondary per button beside
        /// the maps that applied in all of them (<see cref="DeviceButtonSettings.LegacySecondary"/>). 0: In games and
        /// Outside games side by side, each over the defaults, with Legion L and R the other way round.
        /// </summary>
        internal const int CurrentVersion = 2;

        /// <summary>
        /// Maps saved by an older build (version 0 or 1), read as they are now without any button doing something else.
        /// From version 0: the Outside games map became the Global map, which now applies in games too: where it sets a
        /// slot that the In games map doesn't, the In games map gets the default written into it, which is what it did
        /// there before. Then, on a Legion Go (<paramref name="legionGo"/>), Legion L and R have swapped slots, so every
        /// map's and the secondary's Library and Command Center entries swap too, and a choice made for a button stays
        /// with that button. From version 1 (and 0): the one secondary per button, which applied in every map, becomes
        /// the Global map's secondary. No map below Global set one then, so every context still gets the same; a game's
        /// own can be set from now on. Returns the settings stamped with <see cref="CurrentVersion"/>; settings already at
        /// it come back unchanged.
        /// </summary>
        internal static DeviceButtonSettings? Upgrade(DeviceButtonSettings? settings, bool legionGo)
        {
            if (settings == null || settings.Version >= CurrentVersion) return settings;
            var next = Copy(settings);
            var secondary = (settings.LegacySecondary ?? new()).Where(e => e.Value != null).ToDictionary(e => e.Key, e => e.Value);
            if (settings.Version < 1)
            {
                foreach (var button in settings.Global.Keys)
                    foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold })
                        if (BaseOwn(settings, false, button, slot) != null && BaseOwn(settings, true, button, slot) == null)
                            SetSlot(next.InGames, button, slot, Default(button, slot, legionGo ? DeviceButtonFamily.LegionGo : null));
                if (legionGo)
                {
                    SwapLegionSlots(next.InGames);
                    SwapLegionSlots(next.Global);
                    foreach (var map in next.Games.Values) SwapLegionSlots(map);
                    SwapLegionSlots(secondary);
                }
            }
            // A secondary that does nothing, or one this version doesn't know, was never run: nothing to keep.
            foreach (var (button, saved) in secondary)
                if (Read(saved, button) is { IsNothing: false } value && BaseOwn(next, false, button, DeviceSlot.Secondary) == null)
                    SetSlot(next.Global, button, DeviceSlot.Secondary, value);
            next.Version = CurrentVersion;
            return Trim(next);
        }

        /// <summary>A map's Library and Command Center entries swapped, as Legion L and R are between version 0 and 1.</summary>
        private static void SwapLegionSlots<T>(Dictionary<string, T> map)
        {
            bool library = map.Remove(Library, out var wasLibrary), commandCenter = map.Remove(CommandCenter, out var wasCommandCenter);
            if (library) map[CommandCenter] = wasLibrary!;
            if (commandCenter) map[Library] = wasCommandCenter!;
        }

        // ------------------------------------------------------------------ setup and update screens

        /// <summary>
        /// The holds as first-run setup and the update screen offer them: one choice per button that applies everywhere,
        /// stepped through the Windows actions (a HoldShortcuts slot → action map; null: all default). Read as the In
        /// games map has them (its own, else the Global map's); a hold set to something those screens can't show (one of
        /// Scarlett's actions, a key) reads as the default and is only replaced when the choice is changed on the screen.
        /// </summary>
        internal static Dictionary<string, string>? SetupHolds(DeviceButtonSettings? settings)
        {
            var holds = new Dictionary<string, string>();
            foreach (var button in Buttons)
                if (BaseValue(settings, true, button, DeviceSlot.Hold) is { IsKey: false, Action: { } action }
                    && Array.IndexOf(HoldShortcuts.Actions, action) >= 0 && action != HoldShortcuts.Default(button))
                    holds[button] = action;
            return holds.Count == 0 ? null : holds;
        }

        /// <summary>
        /// The settings after one of those screens: every hold whose choice changed on it (before → after, as
        /// <see cref="SetupHolds"/> gives them) goes into the Global map, and the In games map follows the Global map for
        /// it again; the others, and every game's own map, stay.
        /// </summary>
        internal static DeviceButtonSettings? WithSetupHolds(DeviceButtonSettings? settings,
            IReadOnlyDictionary<string, string>? before, IReadOnlyDictionary<string, string>? after)
        {
            var next = settings;
            foreach (var button in Buttons)
            {
                string now = HoldShortcuts.ActionFor(button, after);
                if (now == HoldShortcuts.ActionFor(button, before)) continue;
                next = WithGlobal(next, button, DeviceSlot.Hold, DeviceFunction.Of(now));
            }
            return next;
        }

        // ------------------------------------------------------------------ storage

        private static DeviceFunction? SlotOf(Dictionary<string, DeviceButtonSlots>? map, string button, DeviceSlot slot) =>
            map != null && map.TryGetValue(button, out var slots) && slots != null ? Read(slot switch
            {
                DeviceSlot.Hold => slots.Hold,
                DeviceSlot.Secondary => slots.Secondary,
                _ => slots.Press,
            }, button) : null;

        private static void SetSlot(Dictionary<string, DeviceButtonSlots> map, string button, DeviceSlot slot, DeviceFunction? value)
        {
            if (!map.TryGetValue(button, out var slots)) map[button] = slots = new();
            var saved = value is { } v ? Write(v) : null;
            switch (slot)
            {
                case DeviceSlot.Hold: slots.Hold = saved; break;
                case DeviceSlot.Secondary: slots.Secondary = saved; break;
                default: slots.Press = saved; break;
            }
        }

        private static DeviceButtonFunction Write(DeviceFunction f) =>
            f.IsKey ? new DeviceButtonFunction { Key = f.Key }
            : f.IsPad ? new DeviceButtonFunction { Pad = f.Pad!.Value.ToString() }
            : new DeviceButtonFunction { Action = f.Action ?? Nothing };

        private static DeviceButtonFunction? CopyOf(DeviceButtonFunction? f) =>
            f == null ? null : new DeviceButtonFunction { Key = f.Key, Action = f.Action, Pad = f.Pad };

        private static Dictionary<string, DeviceButtonSlots> CopyOf(Dictionary<string, DeviceButtonSlots>? map) =>
            (map ?? new()).ToDictionary(e => e.Key, e => new DeviceButtonSlots
            {
                Press = CopyOf(e.Value?.Press), Hold = CopyOf(e.Value?.Hold), Secondary = CopyOf(e.Value?.Secondary),
            });

        /// <summary>
        /// A copy to change; new settings are made at <see cref="CurrentVersion"/>. The old secondaries
        /// (<see cref="DeviceButtonSettings.LegacySecondary"/>) are not carried: <see cref="Upgrade"/> reads them from the
        /// settings it was given.
        /// </summary>
        private static DeviceButtonSettings Copy(DeviceButtonSettings? s) => new()
        {
            Version = s?.Version ?? CurrentVersion,
            InGames = CopyOf(s?.InGames),
            Global = CopyOf(s?.Global),
            Games = (s?.Games ?? new()).ToDictionary(e => e.Key, e => CopyOf(e.Value)),
            LayerButtons = (s?.LayerButtons ?? new()).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList(),
        };

        /// <summary>Drop what holds nothing; null when nothing is left.</summary>
        private static DeviceButtonSettings? Trim(DeviceButtonSettings s)
        {
            Prune(s.InGames);
            Prune(s.Global);
            foreach (var key in s.Games.Keys.ToList())
            {
                Prune(s.Games[key]);
                if (s.Games[key].Count == 0) s.Games.Remove(key);
            }
            return s.InGames.Count == 0 && s.Global.Count == 0 && s.Games.Count == 0 && s.LayerButtons.Count == 0 ? null : s;

            static void Prune(Dictionary<string, DeviceButtonSlots> map)
            {
                foreach (var key in map.Keys.ToList())
                    if (map[key].Press == null && map[key].Hold == null && map[key].Secondary == null) map.Remove(key);
            }
        }
    }
}
