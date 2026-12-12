using Scarlett.Models;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// A device button as the panel shows it: its id (a <see cref="DeviceButtons"/> button), this device's name for it,
    /// its side, and whether it is on the back (listed together rather than beside the picture).
    /// </summary>
    internal sealed record DeviceMapButton(string Id, string Name, bool Left, bool Back = false);

    /// <summary>A device button's slot in the map being edited.</summary>
    /// <param name="Function">What it does there now.</param>
    /// <param name="IsDefault">Untouched: does what it does without any setting.</param>
    /// <param name="Inherited">A game's or app's map, or the In games map: it follows the map before it for this slot (no own setting).</param>
    internal sealed record DeviceSlotState(DeviceFunction Function, bool IsDefault, bool Inherited);

    // The device buttons in the Controller panel (the Ally's Command Center / Armoury Crate / Library, the Xbox Allys'
    // Xbox button, the Legion Go's Legion L and R and its back buttons), and the map scopes they add. The maps the panel edits are: Global
    // (Editing == null, the map the gamepad buttons always called the default map), In games (EditingInGames), and a
    // game's or app's own map. The gamepad side has one base map, Global's, which only acts in games: in the In games
    // map its buttons are shown as Global has them and can't be changed there, and in an app's map they are fixed as
    // themselves (PadLockedReasonKey); the pages for them read and write PadMap. What the buttons do is decided in
    // DeviceButtons; this is the editing side.
    internal static partial class ControllerMap
    {
        // ------------------------------------------------------------------ map scopes

        private static bool _editingInGames;

        /// <summary>The In games map is being edited (<see cref="Editing"/> is null then; otherwise null is the Global map).</summary>
        public static bool EditingInGames => _editing == null && _editingInGames;

        /// <summary>Choose the map to edit: a game's or app's own, or a base map (Global, or In games).</summary>
        public static void Edit(Game? game, bool inGames = false)
        {
            inGames &= game == null;
            if (ReferenceEquals(game, _editing) && inGames == _editingInGames && !_desktop) return;
            _editing = game;
            _editingInGames = inGames;
            _desktop = false;
            Changed?.Invoke();
        }

        /// <summary>
        /// The map the gamepad buttons, triggers, dead zones and vibration are read and written in while the map being
        /// edited is shown: a game's own, otherwise the Global map (null), which is also what they do in the In games
        /// map and in apps as far as it applies there.
        /// </summary>
        public static Game? PadMap => _editing is { IsApp: false } game ? game : null;

        /// <summary>
        /// Why the gamepad buttons' primaries can't be changed in the map being edited (a resource key), or null when
        /// they can: in the In games map they follow the Global map (or a game's own), and in apps every button is
        /// itself and the back paddles do what the Global map says.
        /// </summary>
        public static string? PadLockedReasonKey =>
            EditingInGames ? "PadFixedInGamesMap" : _editing is { IsApp: true } ? "PadFixedInApps" : null;

        /// <summary>
        /// The gamepad buttons are themselves in the map being edited, whatever the Global map says (an app's map). In
        /// the In games map they are fixed too, but as the Global map has them.
        /// </summary>
        public static bool PadIsItself => _editing is { IsApp: true };

        /// <summary>The title of the map being edited, including the Desktop map when selected.</summary>
        public static string EditingTitle => _desktop ? DesktopMapTitle() : EditingInGames ? L10n.Get("MapInGames") : MapTitle(_editing);

        /// <summary>How many buttons and slots the map being edited changes.</summary>
        public static int EditingChangeCount => EditingInGames ? InGamesChangeCount() : ChangeCount(_editing);

        /// <summary>Slots the In games map sets itself (it holds only device buttons).</summary>
        public static int InGamesChangeCount() =>
            DeviceFamily == null ? 0 : DeviceButtons.ChangeCount(SettingsStore.Data.DeviceButtons, true, null);

        /// <summary>Clear the map being edited (see <see cref="ClearMap"/>; the In games map only holds device buttons).</summary>
        public static void ClearEditing()
        {
            if (!EditingInGames) { ClearMap(_editing); return; }
            SettingsStore.Data.DeviceButtons = DeviceButtons.WithoutBase(SettingsStore.Data.DeviceButtons, inGames: true);
            SettingsStore.Save();
        }

        // ------------------------------------------------------------------ device and buttons

        /// <summary>The device's family as far as its extra buttons go, or null where Scarlett handles none (also a living-room PC).</summary>
        public static DeviceButtonFamily? DeviceFamily => DeviceProfile.IsLivingRoom ? null : Handheld.Current.DeviceButtons?.Family;

        /// <summary>
        /// The device's system button (the Xbox Allys' Xbox button) where Scarlett handles device buttons, or null: not
        /// on a living-room PC, nor on a device without one.
        /// </summary>
        public static ISystemButton? SystemButton => DeviceFamily == null ? null : Handheld.Current.DeviceButtons?.SystemButton;

        /// <summary>The system button is free for Scarlett: Windows' shell can't hear it (<see cref="ISystemButton.Free"/>).</summary>
        public static bool SystemButtonFree => SystemButton?.Free == true;

        /// <summary>"Open Quick access instead of Game Bar" (Settings → In game).</summary>
        public static bool QuickAccessReplacesGameBar => SettingsStore.Data.QuickAccessReplacesGameBar;

        /// <summary>
        /// The device buttons, the left ones first (on the Xbox Allys the Xbox button, then Armoury Crate), named as this
        /// device names them. Empty where there are none.
        /// </summary>
        public static IReadOnlyList<DeviceMapButton> DeviceButtonList() => DeviceFamily is not { } family
            ? Array.Empty<DeviceMapButton>()
            : DeviceButtons.ButtonsOn(family, SystemButtonFree)
                .Select(button => new DeviceMapButton(button, L10n.Get(DeviceButtons.NameKey(family, button)), DeviceButtons.IsLeft(family, button),
                    DeviceButtons.IsBack(button)))
                .OrderByDescending(button => button.Left).ToList();

        /// <summary>A key or combination on this button is held down while the button is held, rather than tapped once.</summary>
        public static bool DeviceKeyHeld(string button) => DeviceButtons.HoldsKeys(button);

        /// <summary>"Armoury Crate", "Library", "Command Center", "Legion L", "Y1"… for a button on this device.</summary>
        public static string DeviceButtonName(string button) =>
            L10n.Get(DeviceButtons.NameKey(DeviceFamily ?? DeviceButtonFamily.XboxAlly, button));

        // ------------------------------------------------------------------ slots

        /// <summary>
        /// The controller's own back button mappings, where the device can set them (a Legion Go or Go 2) and Scarlett
        /// handles device buttons; null otherwise, and no controller button is offered.
        /// </summary>
        public static IBackButtonRemap? BackButtonRemap => DeviceFamily == null ? null : Handheld.Current.ControllerConfig?.BackButtons;

        /// <summary>
        /// What a slot's picker offers (DeviceButtons.ChoicesFor): Windows, the controller buttons (where the controller
        /// can send them for this button), Scarlett's own actions (name them with <see cref="DeviceFunctionName"/>) and
        /// the Windows actions, as the settings now have them.
        /// </summary>
        public static DeviceChoices DeviceChoicesFor(string button, DeviceSlot slot) =>
            DeviceButtons.ChoicesFor(button, slot, QuickAccessReplacesGameBar, SystemButtonFree, controllerButtons: BackButtonRemap != null);

        /// <summary>Whether any button of this device can be a controller button (the back buttons page says how that works).</summary>
        public static bool DeviceHasControllerButtons =>
            BackButtonRemap != null && DeviceFamily is { } family && DeviceButtons.RemappableOn(family).Count > 0;

        /// <summary>A slot's function as the panel names and ticks it (DeviceButtons.Displayed): Quick access where it stands in for Game Bar.</summary>
        public static DeviceFunction DisplayedDeviceFunction(DeviceFunction function, DeviceSlot slot) =>
            DeviceButtons.Displayed(function, slot, QuickAccessReplacesGameBar, SystemButtonFree);

        /// <summary>
        /// Whether the panel shows the slot for a button on this device at all. The Xbox button has a press and a hold,
        /// an extra button what its entry has. The Ally and Ally X's Command Center hold is shown, as a fact that can't
        /// be changed (<see cref="DeviceSlotAvailable"/>). On a Legion, what the button has (DeviceButtons.SlotExists),
        /// the secondary only while the secondary functions are shown (<see cref="SecondaryRowsShown"/>) and never on a
        /// back button with the Secondary function role.
        /// </summary>
        public static bool DeviceSlotShown(string button, DeviceSlot slot) =>
            DeviceFamily is { } family && (DeviceButtons.IsLegion(family)
                ? DeviceButtons.SlotExists(family, button, slot) && (slot != DeviceSlot.Secondary || (SecondaryRowsShown && !DeviceButtonIsLayer(button)))
                : button == DeviceButtons.Xbox || DeviceButtons.Extra(button) != null ? DeviceButtons.SlotExists(family, button, slot) : true);

        /// <summary>
        /// The button's hold is the device's own and can't be changed: the Ally and Ally X type Ctrl+Alt+Del on a held
        /// Command Center themselves. Shown as a fact, not as a choice.
        /// </summary>
        public static bool DeviceHoldIsFixed(string button) =>
            DeviceFamily is { } family && DeviceSlotShown(button, DeviceSlot.Hold) && !DeviceButtons.SlotExists(family, button, DeviceSlot.Hold);

        /// <summary>Whether a slot can be edited here, with the reason when it can't.</summary>
        public static Availability DeviceSlotAvailable(string button, DeviceSlot slot)
        {
            if (DeviceFamily is not { } family || !DeviceSlotShown(button, slot)) return Availability.No("ButtonNotOnThisDevice");
            // The device types Ctrl+Alt+Del on that hold itself.
            if (!DeviceButtons.SlotExists(family, button, slot)) return Availability.No("HoldCommandCenterCtrlAltDel");
            if (slot == DeviceSlot.Secondary && !SecondaryLayerAvailable) return Availability.No("SecondaryNeedsChipRemapping");
            // Armoury Crate (or Legion Space) acts on the button otherwise.
            if (DeviceButtons.NeedsScarlettControl(family, button) && !PowerService.ScarlettControl)
                return Availability.No("NeedsScarlettPerformanceControl");
            return Availability.Yes;
        }

        /// <summary>A secondary while no paddle is set to Secondary function: kept, does nothing; show greyed with this reason.</summary>
        public static string? DeviceSlotInactiveReasonKey(DeviceSlot slot) =>
            slot == DeviceSlot.Secondary && ChipRemapping && !SecondaryLayerActive ? "SecondaryInactive" : null;

        /// <summary>
        /// A slot of a button in the map being edited (the secondary is the same in every map). A game's or app's map
        /// without its own value follows the In games map, and the In games map without its own follows the Global map.
        /// </summary>
        public static DeviceSlotState GetDeviceSlot(string button, DeviceSlot slot)
        {
            var settings = SettingsStore.Data.DeviceButtons;
            if (slot == DeviceSlot.Secondary)
            {
                var secondary = DeviceButtons.SecondaryOf(settings, button);
                return new DeviceSlotState(secondary, secondary.IsNothing, false);
            }
            bool globalDefault = DeviceButtons.BaseOwn(settings, false, button, slot) == null;
            if (_editing is { } game)
            {
                var own = DeviceButtons.GameOwn(settings, game.Key, button, slot);
                bool inGamesDefault = globalDefault && DeviceButtons.BaseOwn(settings, true, button, slot) == null;
                return new DeviceSlotState(own ?? DeviceButtons.BaseValue(settings, true, button, slot, DeviceFamily), own == null && inGamesDefault, own == null);
            }
            if (EditingInGames)
            {
                var own = DeviceButtons.BaseOwn(settings, true, button, slot);
                return new DeviceSlotState(own ?? DeviceButtons.BaseValue(settings, false, button, slot, DeviceFamily), own == null && globalDefault, own == null);
            }
            return new DeviceSlotState(DeviceButtons.BaseValue(settings, false, button, slot, DeviceFamily), globalDefault, false);
        }

        /// <summary>
        /// Set a slot in the map being edited: nothing, one of Scarlett's or Windows' actions, a key or combination, or
        /// (a press, where the picker offers it) a controller button. False when the slot can't be edited here or the
        /// function isn't one this button can have.
        /// </summary>
        public static bool SetDeviceSlot(string button, DeviceSlot slot, DeviceFunction function)
        {
            if (!DeviceSlotAvailable(button, slot).Available) return false;
            if (function.IsPad)
            {
                if (!DeviceChoicesFor(button, slot).ControllerButtons.Contains(function.Pad!.Value)) return false;
            }
            else if (!function.IsKey && !DeviceButtons.IsChoice(button, function.Action)) return false;
            WriteDeviceSlot(button, slot, function);
            return true;
        }

        /// <summary>
        /// X on a slot: the Global map's slot goes back to its default (the In games map's own value with it, as for any
        /// change made on the Global page: <see cref="DeviceButtons.WithGlobal"/>), the In games map's follows the Global map again,
        /// a game's or app's follows the In games map again, a secondary is removed.
        /// </summary>
        public static bool ResetDeviceSlot(string button, DeviceSlot slot)
        {
            if (!DeviceSlotAvailable(button, slot).Available) return false;
            WriteDeviceSlot(button, slot, null);
            return true;
        }

        /// <summary>
        /// A button back to default in the map being edited: its press and hold. The secondary and the Secondary function
        /// role are the same in every map, so they are cleared only while a base map is edited (as for the gamepad
        /// buttons and the paddles' role).
        /// </summary>
        public static void ResetDeviceButton(string button)
        {
            var data = SettingsStore.Data;
            var before = data.DeviceButtons;
            foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold })
                data.DeviceButtons = _editing is { } game
                    ? DeviceButtons.WithGame(data.DeviceButtons, game.Key, button, slot, null)
                    : EditingInGames ? DeviceButtons.WithBase(data.DeviceButtons, true, button, slot, null, DeviceFamily)
                    : DeviceButtons.WithGlobal(data.DeviceButtons, button, slot, null, DeviceFamily);
            if (_editing == null)
            {
                data.DeviceButtons = DeviceButtons.WithSecondary(data.DeviceButtons, button, null);
                if (DeviceButtonIsLayer(button)) data.DeviceButtons = DeviceButtons.WithLayerButton(data.DeviceButtons, button, false);
            }
            if (!ReferenceEquals(before, data.DeviceButtons)) SettingsStore.Save();
        }

        /// <summary>A slot written; a press chosen for a back button with the Secondary function role takes the role away (as a paddle's primary does).</summary>
        private static void WriteDeviceSlot(string button, DeviceSlot slot, DeviceFunction? value)
        {
            var data = SettingsStore.Data;
            data.DeviceButtons = slot == DeviceSlot.Secondary ? DeviceButtons.WithSecondary(data.DeviceButtons, button, value)
                : _editing is { } game ? DeviceButtons.WithGame(data.DeviceButtons, game.Key, button, slot, value)
                : EditingInGames ? DeviceButtons.WithBase(data.DeviceButtons, true, button, slot, value, DeviceFamily)
                // From the Global page an edit applies in games too: the In games map's own value for the slot goes.
                : DeviceButtons.WithGlobal(data.DeviceButtons, button, slot, value, DeviceFamily);
            if (slot == DeviceSlot.Press && DeviceButtonIsLayer(button))
                data.DeviceButtons = DeviceButtons.WithLayerButton(data.DeviceButtons, button, false);
            SettingsStore.Save();
        }

        // ------------------------------------------------------------------ Secondary function role (back buttons)

        /// <summary>
        /// The device's back buttons can hold the secondary layer (a Legion Go or Go 2, experimental): one or more set to
        /// Secondary function make the other buttons run their secondary function while held.
        /// </summary>
        public static bool DeviceLayerAvailable => GameControllerMapping.DeviceLayerAvailable;

        /// <summary>The button can be given the Secondary function role here: a back button of a device whose back buttons hold the layer.</summary>
        public static bool DeviceButtonCanBeLayer(string button) =>
            DeviceLayerAvailable && DeviceFamily is { } family && DeviceButtons.CanBeLayerButton(family, button);

        /// <summary>The button has the Secondary function role: it only holds the layer, its press and secondary wait.</summary>
        public static bool DeviceButtonIsLayer(string button) =>
            DeviceLayerAvailable && DeviceFamily is { } family && DeviceButtons.IsLayerButton(SettingsStore.Data.DeviceButtons, family, button);

        /// <summary>The back buttons with the role, in their order (empty where back buttons don't hold the layer).</summary>
        public static IReadOnlyList<string> DeviceLayerButtons =>
            DeviceLayerAvailable && DeviceFamily is { } family ? DeviceButtons.LayerButtonsOn(SettingsStore.Data.DeviceButtons, family) : Array.Empty<string>();

        /// <summary>
        /// Give a back button the Secondary function role (the same in every map), or take it away. Its press in each map
        /// is kept for when the role goes. False where it can't have the role, or its press can't be changed now.
        /// </summary>
        public static bool SetDeviceLayerButton(string button, bool on)
        {
            if (!DeviceButtonCanBeLayer(button) || !DeviceSlotAvailable(button, DeviceSlot.Press).Available) return false;
            var data = SettingsStore.Data;
            data.DeviceButtons = DeviceButtons.WithLayerButton(data.DeviceButtons, button, on);
            SettingsStore.Save();
            return true;
        }

        /// <summary>
        /// Whether to warn under a button's press in the map being edited: it is the button for the in-game menu
        /// (Command Center, by whatever name) and in games its press, as this map leaves it (a game's own, else the In
        /// games map's, else the Global map's), does something else, which leaves no button for the menu.
        /// </summary>
        public static bool DevicePressLeavesNoMenu(string button) =>
            button == DeviceButtons.CommandCenter && SettingsStore.Data.InGameMenu
            && !DeviceButtons.PressOpensMenu(SettingsStore.Data.DeviceButtons, _editing?.Key ?? "")
            // The Xbox Allys' Xbox button set to the menu still opens it.
            && !(SystemButtonFree && DeviceFamily == DeviceButtonFamily.XboxAlly
                && DeviceButtons.Resolve(SettingsStore.Data.DeviceButtons, DeviceButtons.Xbox, DeviceSlot.Press, _editing?.Key ?? "") is { IsKey: false, Action: DeviceButtons.Menu });

        /// <summary>
        /// A note under a slot in a device button's menu, as a resource key, or null: the press that leaves no button
        /// for the in-game menu (<see cref="DevicePressLeavesNoMenu"/>).
        /// </summary>
        public static string? DeviceSlotNoteKey(string button, DeviceSlot slot) =>
            slot == DeviceSlot.Press && DevicePressLeavesNoMenu(button) ? "DevicePressLeavesNoMenu" : null;

        // ------------------------------------------------------------------ names

        /// <summary>
        /// "Nothing", "Windows", "In-game menu", "Command Center widget", "Scarlett's Library", "Task View", "Ctrl + Shift + S",
        /// "A" (a controller button, named as the gamepad side names it) for a slot's saved function, named as it is
        /// displayed (<see cref="DisplayedDeviceFunction"/>): with "Open Quick access instead of Game Bar" on, what opens
        /// Game Bar is named Quick access.
        /// </summary>
        public static string DeviceFunctionName(DeviceFunction saved, DeviceSlot slot = DeviceSlot.Press) =>
            DisplayedDeviceFunction(saved, slot) is var function && function.IsKey ? KeyName(function.Key)
            : function.IsPad ? DesktopMapNames.Button(function.Pad!.Value)
            : function.Action switch
            {
                DeviceButtons.Menu => L10n.Get("DeviceActionMenu"),
                DeviceButtons.Widget => L10n.Get("DeviceActionWidget"),
                DeviceButtons.OpenLibrary => L10n.Get("DeviceActionLibrary"),
                DeviceButtons.Windows => L10n.Get("DeviceActionWindows"),
                { } action when action != DeviceButtons.Nothing => ActionName(action),
                _ => L10n.Get("Nothing"),
            };

        /// <summary>
        /// What a press or hold does in the map a slot left unset follows, as its "Use …" choice names it: in a game's or
        /// app's map the In games map (which may have it from the Global map), in the In games map the Global map.
        /// </summary>
        public static string DeviceInheritedText(string button, DeviceSlot slot) =>
            DeviceFunctionName(DeviceButtons.BaseValue(SettingsStore.Data.DeviceButtons, _editing != null, button, slot, DeviceFamily), slot);

        /// <summary>A slot in the map being edited can follow the map before it: in a game's or app's map, and in the In games map.</summary>
        public static bool DeviceSlotCanInherit(DeviceSlot slot) => slot != DeviceSlot.Secondary && (_editing != null || EditingInGames);

        /// <summary>
        /// A slot as one line in the map being edited: "In-game menu", "Task View  ·  default" (following a changed map
        /// before it). The press of a back button with the Secondary function role: "Secondary function".
        /// </summary>
        public static string DeviceSlotText(string button, DeviceSlot slot)
        {
            if (slot == DeviceSlot.Press && DeviceButtonIsLayer(button)) return L10n.Get("SecondaryFunction");
            var state = GetDeviceSlot(button, slot);
            string text = DeviceFunctionName(state.Function, slot);
            if (state.Inherited && !state.IsDefault) return text + L10n.Get("DefaultSuffixMid");
            // On the Global page: an In games value for the slot wins in games until the slot is changed here (which
            // clears it), so say what it is rather than show a Global value that games don't get.
            if (_editing == null && !EditingInGames && slot != DeviceSlot.Secondary
                && DeviceButtons.BaseOwn(SettingsStore.Data.DeviceButtons, true, button, slot) is { } inGames && inGames != state.Function)
                return text + L10n.Format("InGamesDiffersSuffix", DeviceFunctionName(inGames, slot));
            return text;
        }
    }
}
