using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// How one family of handhelds sets its power limits, and how its maker's own software is switched off so the
    /// two don't fight. <see cref="PowerService"/> decides the limit; the backend writes it.
    /// </summary>
    internal interface IPowerBackend
    {
        string DeviceName { get; }
        /// <summary>The maker's control software, as shown to the user ("Armoury Crate", "Legion Space").</summary>
        string OemSoftware { get; }
        /// <summary>Highest limit (W) this model supports.</summary>
        int MaxWatts { get; }
        /// <summary>Lowest limit (W) this model takes in normal use, on the power source in use now.</summary>
        int MinWatts { get; }
        /// <summary>The maker's own modes and the limit each stands for, lowest first.</summary>
        (string Name, int Watts)[] Presets { get; }
        /// <summary>How often an unchanged limit is checked or written again.</summary>
        TimeSpan Enforce { get; }
        /// <summary>True while a change is still being applied: nothing new is started meanwhile.</summary>
        bool Busy { get; }

        /// <summary>Why limits can't be written on this device (shown to the user), or null when they can. Asked once, at start.</summary>
        string? Unavailable();

        /// <summary>
        /// Whether download mode's dark override may go below <see cref="PowerService.StandardMinWatts"/> here (down to
        /// Sleep.DarkLimit.Lowest). Only where Scarlett writes the firmware's limits itself and lower values are known to be taken.
        /// </summary>
        bool LowerDarkLimit { get; }

        /// <summary>
        /// Make the device run at this limit. <paramref name="changed"/> is false for the periodic re-check of the same limit.
        /// <paramref name="floor"/> is the lowest limit that may be written: this model's <see cref="MinWatts"/>, lower only
        /// for the dark override on a backend with <see cref="LowerDarkLimit"/>.
        /// </summary>
        void Apply(int watts, PowerSource source, bool changed, int floor);

        /// <summary>
        /// <see cref="Apply(int, PowerSource, bool, int)"/> for a limit that stands for a power level (<paramref name="level"/>:
        /// "silent", "perf" or "turbo"; null for Manual, a limit of its own, the idle limit or download mode's). Only a
        /// device with power levels of its own (Devices.IPowerLevels) runs a level differently; the others write the watts.
        /// </summary>
        void Apply(int watts, PowerSource source, bool changed, int floor, string? level) => Apply(watts, source, changed, floor);

        /// <summary>
        /// A limit chosen by a way of control (Dynamic, Battery life: DynamicPowerControl), which moves it every few seconds.
        /// <paramref name="entering"/> is true for the first write in a way (or after a change of power source or a
        /// Reapply), when whatever the backend needs once can be done; after that only the limit moves. By default the
        /// same as <see cref="Apply(int, PowerSource, bool, int)"/>.
        /// </summary>
        void ApplyDynamic(int watts, PowerSource source, bool entering, bool changed, int floor) => Apply(watts, source, changed, floor);

        /// <summary>
        /// The shortest time between two writes of a way's moving limit; a move asked for sooner waits for a later tick,
        /// which writes the latest limit. Zero by default: every move is written at once.
        /// </summary>
        TimeSpan DynamicWriteGap => TimeSpan.Zero;

        /// <summary>Give the limits back to the firmware or the maker's software.</summary>
        void Restore();

        /// <summary>Control just moved between Scarlett and the maker's software: forget what was remembered for the old owner.</summary>
        void ControlChanged();

        /// <summary>
        /// The handoff, one admin prompt: switch the maker's software off or back on. <paramref name="scarlett"/>: the
        /// device goes to Scarlett; when both are false it goes to a third-party app. <paramref name="others"/> is the
        /// PowerShell that switches the third-party apps (<see cref="ControlSoftware"/>), run in the same prompt.
        /// <paramref name="onStep"/> gets the handoff's progress markers as they are written (ArmouryCrateServices.RunElevatedAsync).
        /// </summary>
        Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null);

        /// <summary>With Scarlett in control: why the maker's software is no longer switched off, or null when it still is.</summary>
        string? TakenBackReason();

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: true when the maker's software is switched off the way
        /// Scarlett's handoff leaves it, whatever the setting says. False when unsure. Needs no admin rights, never throws.
        /// </summary>
        bool OemSoftwareSwitchedOff();

        /// <summary>
        /// Scarlett controls the device, but the elevated helper the handoff installs is an older version (or gone):
        /// choosing Scarlett again runs the handoff again, which renews it. Only the Legion Go has such a helper.
        /// </summary>
        bool HelperOutdated => false;
    }
}
