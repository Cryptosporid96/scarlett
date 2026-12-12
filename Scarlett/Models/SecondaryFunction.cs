namespace Scarlett.Models
{
    /// <summary>
    /// What a button does while a back paddle set to "Secondary function" is held (saved per map, in
    /// <see cref="ScarlettSettingsData.SecondaryFunctions"/> and <see cref="ScarlettSettingsData.GameSecondaryFunctions"/>).
    /// Exactly one of the two is set: a keyboard key or combination (a KeyCombo value: virtual-key code with modifier
    /// flags above it), or a Windows action (a HoldShortcuts action id such as "taskview", run once when the button goes
    /// down). An entry with neither does nothing and is not kept, except in a game's map, where the action "none" says
    /// the button has nothing there, whatever the Global map gives it.
    /// </summary>
    public sealed class SecondaryFunction
    {
        /// <summary>KeyCombo value, 0 = none.</summary>
        public int Key { get; set; }
        /// <summary>HoldShortcuts action id ("taskview", "gamebar"…), null = none.</summary>
        public string? Action { get; set; }
    }
}
