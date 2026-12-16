namespace Scarlett.Models
{
    /// <summary>Which turn of the device moves the view left and right (people hold handhelds differently).</summary>
    public enum GyroTurnAxis
    {
        /// <summary>Turning the device left and right, as if turning on the spot.</summary>
        Yaw,
        /// <summary>Tilting it sideways, like a steering wheel.</summary>
        Roll,
    }

    /// <summary>
    /// What gyro aiming does while the right stick is moving. Scarlett has no virtual controller, so gyro reaches the
    /// game as mouse movement while the stick stays a controller axis; many games swap between their controller and
    /// mouse controls on every input, and with both moving the view at once it jumps between the two.
    /// </summary>
    public enum GyroStickMode
    {
        /// <summary>The stick wins: gyro stops while it is pushed and comes back a moment after it is let go.</summary>
        Pause,
        /// <summary>Both move the view together (for games that mix mouse and controller without switching).</summary>
        Both,
    }

    /// <summary>What gyro aiming moves in the game.</summary>
    public enum GyroTarget
    {
        /// <summary>
        /// The right stick, by the controller itself, where the controller can (the Legion Go 2): the game sees one
        /// controller, so gyro and stick add up. Mouse elsewhere.
        /// </summary>
        RightStick,
        /// <summary>The mouse, sent by Scarlett (every device with a gyroscope Windows exposes).</summary>
        Mouse,
    }

    /// <summary>
    /// Gyro aiming for a map (saved in <see cref="ScarlettSettingsData.DefaultGyro"/> and, for a game with its own,
    /// <see cref="ScarlettSettingsData.GameGyro"/>): while a game is in front, device motion turns into mouse movement
    /// (Services/GyroAim.cs has the rules and the motion maths). Off until the user turns it on.
    /// </summary>
    public sealed class GyroSettings
    {
        public bool Enabled { get; set; }
        /// <summary>
        /// Motion moves the view only while this button is held (LT, RT, LB or RB). Nothing = always while the game is in
        /// front. Left trigger by default: it is "aim" in most shooters.
        /// </summary>
        public GamepadInputId HoldButton { get; set; } = GamepadInputId.LT;
        /// <summary>Percent: 100 = 10 mouse counts per degree the device turns (GyroMotion.CountsPerDegree).</summary>
        public int Sensitivity { get; set; } = 100;
        /// <summary>Up and down, in percent of left and right.</summary>
        public int VerticalScale { get; set; } = 100;
        public bool InvertHorizontal { get; set; }
        public bool InvertVertical { get; set; }
        public GyroTurnAxis TurnAxis { get; set; } = GyroTurnAxis.Yaw;
        /// <summary>While the right stick moves: pause gyro (the default, also for settings saved before this existed) or keep both.</summary>
        public GyroStickMode WithStick { get; set; } = GyroStickMode.Pause;
        /// <summary>
        /// Right stick (the default, also for settings saved before this existed) where the controller does it, else mouse.
        /// With right stick, only When, Sensitivity and Invert left and right apply: the controller does the rest.
        /// </summary>
        public GyroTarget Target { get; set; } = GyroTarget.RightStick;

        public GyroSettings Copy() => (GyroSettings)MemberwiseClone();
    }
}
