using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    /// <summary>
    /// What one slot of a device button does (see <see cref="Scarlett.Services.DeviceButtons"/>). Exactly one of the three
    /// is set: a keyboard key or combination (a KeyCombo value), a controller button (a back button the controller
    /// itself sends as a gamepad button), or an action id ("none", "menu", "widget", "library", or a HoldShortcuts
    /// action such as "taskview"). A value this version doesn't know, or a controller button on a button that can't
    /// send one, counts as not set.
    /// </summary>
    public sealed class DeviceButtonFunction
    {
        /// <summary>KeyCombo value, 0 = none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Key { get; set; }
        /// <summary>Action id, null = none ("none" = the slot does nothing).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Action { get; set; }
        /// <summary>A gamepad button by its GamepadInputId name ("A", "LB", "DPadUp", "View"), null = none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Pad { get; set; }
    }

    /// <summary>
    /// One device button's press, hold and secondary function in one map. Null: not set in this map (the level before
    /// it, or the default, applies).
    /// </summary>
    public sealed class DeviceButtonSlots
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DeviceButtonFunction? Press { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DeviceButtonFunction? Hold { get; set; }
        /// <summary>What a press does while a Secondary-function paddle or back button is held.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DeviceButtonFunction? Secondary { get; set; }
    }

    /// <summary>
    /// The device buttons' maps (the Ally's Command Center / Armoury Crate / Library buttons, the Legion Go's Legion L
    /// and R), keyed by button ("library", "commandCenter": the HoldShortcuts slot ids; "xbox": the Xbox Allys' Xbox
    /// button). Three levels, each overriding the one before per button and per slot: Global (used everywhere), In games
    /// (a game or app from the library is in front) and a game's or app's own map (by its key). Each map holds a press,
    /// a hold and a secondary function per button; the secondary is performed while a back paddle (or, on a Legion Go, a
    /// back button in <see cref="LayerButtons"/>) set to Secondary function is held. Global keeps only what differs from
    /// the defaults; In games and a game's map keep every value set in them, since "not set" there means "use the level
    /// before". Replaced as a whole, never changed in place.
    /// </summary>
    public sealed class DeviceButtonSettings
    {
        /// <summary>
        /// How these maps are to be read (DeviceButtons.CurrentVersion). 0, or absent: saved by a build with an Outside
        /// games map instead of Global; 1: with one secondary per button beside the maps (<see cref="LegacySecondary"/>).
        /// DeviceButtons.Upgrade turns both into the current one on load.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Version { get; set; }
        public Dictionary<string, DeviceButtonSlots> InGames { get; set; } = new();
        /// <summary>The Global map, saved under the name the Outside games map had, which it replaces.</summary>
        [JsonPropertyName("OutsideGames")]
        public Dictionary<string, DeviceButtonSlots> Global { get; set; } = new();
        public Dictionary<string, Dictionary<string, DeviceButtonSlots>> Games { get; set; } = new();
        /// <summary>
        /// Read-only: the one secondary function per button, the same in every map, as versions 0 and 1 saved it. Moved
        /// into the Global map's slots on load (DeviceButtons.Upgrade), so it is never written again.
        /// </summary>
        [JsonPropertyName("Secondary"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, DeviceButtonFunction>? LegacySecondary { get; set; }
        /// <summary>
        /// The back buttons (by id: "y1", "m3"…) that hold the secondary layer, the Secondary function role of a Legion
        /// Go's back buttons. One list for every map; such a button does nothing else while it has the role, and its
        /// own presses in the maps are kept for when the role is removed.
        /// </summary>
        public List<string> LayerButtons { get; set; } = new();
    }
}
