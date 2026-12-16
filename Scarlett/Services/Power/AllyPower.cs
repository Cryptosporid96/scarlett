using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Power control on the ROG Ally models: Armoury Crate is first switched to the mode whose ceiling is high enough
    /// (Silent / Performance / Turbo, "PD" variants when charging; low modes cap power in firmware regardless of
    /// what's written), then the exact limits are written through ASUS's ACPI interface and re-applied every few
    /// seconds so Armoury Crate can't drift them back.
    /// </summary>
    internal sealed class AllyPower : IPowerBackend
    {
        private readonly AllyModel _model;
        private volatile bool _switchingPlan;
        private Guid? _planBeforeScarlett;
        private static Dictionary<string, Guid>? _plans;
        /// <summary>Development preview on a PC that isn't an Ally: say what would be done, do nothing.</summary>
        private readonly bool _preview = AllyModel.PreviewBoard != null;

        /// <summary>The firmware value of the fan profile this session wrote last (<see cref="FanProfiles"/>), or null.</summary>
        private int? _fanWritten;
        /// <summary>Power was handed back or control changed hands since <see cref="_fanWritten"/>: a chosen profile is written again.</summary>
        private bool _fanStale;
        private readonly Lazy<bool> _fanProfiles;

        private AllyPower(AllyModel model)
        {
            _model = model;
            // The same presence check the Linux asus-wmi driver makes before it offers platform profiles.
            _fanProfiles = new(() =>
            {
                if (_preview) { DebugLogger.Log("[Power] fan profiles: available (preview)"); return true; }
                bool present = AsusAcpi.IsPresent(AsusAcpi.PerformanceMode);
                // The raw status too: whether the firmware has the setting at all, and what it reports.
                var status = AsusAcpi.Get(AsusAcpi.PerformanceMode);
                DebugLogger.Log($"[Power] fan profiles: {(present ? "available" : "not offered by this device")} (mode setting 0x{AsusAcpi.PerformanceMode:X8} status {(status is int s ? "0x" + s.ToString("X8") : "no answer")})");
                return present;
            });
        }

        /// <summary>
        /// The Ally this device is: a recognized one, or a newer one Scarlett doesn't know yet, with safe limits
        /// (<see cref="AllyModel.UnrecognizedMaxWatts"/>). Null on anything else: other ASUS machines expose the
        /// same interface with different safe ranges.
        /// </summary>
        internal static AllyPower? Detect() => (AllyModel.Current ?? AllyModel.Unrecognized) is { } model ? new AllyPower(model) : null;

        public string DeviceName => _model.Name;
        public string OemSoftware => "Armoury Crate";
        public int MaxWatts => _model.MaxWatts;
        public int MinWatts => _model.MinWatts;
        /// <summary>
        /// Armoury Crate's modes at this model's own watts (the original Ally's Silent is 10 W, not the Ally X's 13 W): the
        /// plan a limit runs in is the lowest whose cap covers it (<see cref="PowerService.ModeFor(int)"/>).
        /// </summary>
        public (string Name, int Watts)[] Presets => _model.Presets;
        public TimeSpan Enforce => TimeSpan.FromSeconds(5);
        public bool Busy => _switchingPlan;

        // ASUS's ATKACPI driver ships with every Ally; it's only missing when ASUS's software was removed.
        public string? Unavailable() => _preview || AsusAcpi.Available ? null : L10n.Get("PowerUnavailableNoAsusDriver");

        /// <summary>
        /// Other tools write 5 W through the same interface on Ally handhelds; whether the firmware takes it shows in the
        /// write's answer, and a rejection falls back to 7 W (<see cref="PowerService.LimitWritten"/>).
        /// </summary>
        public bool LowerDarkLimit => true;

        public void Apply(int watts, PowerSource source, bool changed, int floor)
        {
            if (_preview) { if (changed) DebugLogger.Log($"[Power] preview: would switch Armoury Crate's mode and write {watts} W"); }
            else if (changed)
            {
                // Off the UI thread from the start: finding the plan runs powercfg the first time (up to 3 s), and the
                // switch is a call into Windows' power service, both at every change of game, a resume's too. Busy from
                // here on, so PowerService.Tick neither starts a second switch nor queues a limit write meanwhile.
                _switchingPlan = true;
                _pending = Task.Run(() => SwitchModeThenApplyAsync(watts, source, floor, watts));
            }
            else _pending = QueueWriteLimits(watts, floor); // enforce exact limits
        }

        /// <summary>
        /// A limit chosen by Dynamic or Battery life, which move it every few seconds. Entering, the full path once, in the
        /// Armoury Crate plan and fan mode for the model's maximum (<see cref="AllyModel.MaxWatts"/>): low modes cap power in
        /// firmware whatever is written, so the ways run in the plan whose ceiling covers the whole range, and every limit
        /// in it can then be reached by writing the three limits alone, with no plan switch, no 1.5 s wait and no fan mode
        /// write per move. Whether that plan's fan behaviour is acceptable at low limits is unverified on a device.
        /// </summary>
        public void ApplyDynamic(int watts, PowerSource source, bool entering, bool changed, int floor)
        {
            if (entering)
            {
                if (_preview) { DebugLogger.Log($"[Power] preview: would switch Armoury Crate's mode for {_model.MaxWatts} W and write {watts} W (a way of control)"); return; }
                _switchingPlan = true;
                _pending = Task.Run(() => SwitchModeThenApplyAsync(watts, source, floor, _model.MaxWatts));
            }
            // Every write a way starts is the pending one too, so closing waits for it (PendingWrite).
            else if (!_preview) _pending = QueueWriteLimits(watts, floor);
        }

        // The last Apply's work: the mode switch with its limit write after it, or the limit write alone.
        private volatile Task _pending = Task.CompletedTask;

        public Task PendingWrite => _pending;

        private Task _writes = Task.CompletedTask;

        /// <summary>
        /// The driver calls take a few milliseconds and the limits are re-applied every few seconds: write them in order
        /// on a pool thread, so the UI thread doesn't drop frames each time.
        /// </summary>
        private Task QueueWriteLimits(int watts, int floor) =>
            _writes = _writes.ContinueWith(_ =>
            {
                try { WriteLimits(watts, floor); }
                catch (Exception ex) { DebugLogger.Log($"[Power] writing limits failed: {ex.Message}"); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        public void ControlChanged()
        {
            _planBeforeScarlett = null;
            // The software that had the device in between may have set its own mode: a chosen profile is written again.
            // What was written is kept, so going back to Automatic still puts the limit's mode back.
            _fanStale = true;
        }

        /// <summary>Whether this device offers the firmware's fan profiles (an Ally whose firmware has the mode setting).</summary>
        internal static bool FanProfilesAvailable => PowerService.Backend is AllyPower ally && ally._fanProfiles.Value;

        /// <summary>
        /// Choose the fan mode (a <see cref="FanProfiles"/> id). Saved, then written with the power limits the next time
        /// Scarlett applies them, which is straight away. Returns an error, or null.
        /// </summary>
        internal static string? SetFanMode(string? id)
        {
            if (!FanProfilesAvailable) return "This device doesn't offer fan profiles";
            if (!PowerService.ScarlettControl) return "Fan mode needs Scarlett to control performance";
            string choice = FanProfiles.Normalize(id);
            if (FanProfiles.Normalize(SettingsStore.Data.FanMode) == choice) return null;
            SettingsStore.Data.FanMode = choice;
            SettingsStore.Save();
            DebugLogger.Log($"[Power] fan mode → {choice}");
            PowerService.Reapply();
            return null;
        }

        // Scarlett's widget stays in Game Bar's device slot unless Armoury Crate itself gets the device (ChangeScript).
        public Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            if (!_preview) return ArmouryCrateServices.SetEnabledAsync(enabled, scarlettWidget: !enabled, others, onStep);
            DebugLogger.Log($"[Power] preview: would switch Armoury Crate {(enabled ? "back on" : "off")} (admin prompt)");
            return Task.FromResult(true);
        }

        public string? TakenBackReason() => _preview ? null : ArmouryCrateServices.TakenBackReason();

        public bool OemSoftwareSwitchedOff() => ArmouryCrateServices.SwitchedOff();

        /// <summary>
        /// The fan profile, written before the limits that follow it: writing the firmware's mode can load that mode's own
        /// limits, which the limits written next replace. Nothing is written under Automatic unless a chosen profile was
        /// (<see cref="FanProfiles.ToWrite"/>).
        /// </summary>
        private void WriteFanMode(int watts)
        {
            if (!_fanProfiles.Value) return;
            string choice = FanProfiles.Normalize(SettingsStore.Data.FanMode);
            string mode = PowerService.ModeFor(watts);
            if (FanProfiles.ToWrite(choice, mode, _fanWritten, _fanStale) is not int policy)
            {
                _fanWritten = FanProfiles.PolicyFor(choice);
                _fanStale = false;
                return;
            }
            var answer = AsusAcpi.Write(AsusAcpi.PerformanceMode, policy);
            string what = choice == FanProfiles.Automatic ? $"automatic, following {mode}" : choice;
            // Not taken: leave what was remembered, so the next change asks again.
            if (answer == 1)
            {
                _fanWritten = FanProfiles.PolicyFor(choice);
                _fanStale = false;
                DebugLogger.Log($"[Power] fan mode {what}: wrote policy {policy}, firmware took it");
            }
            else DebugLogger.Log($"[Power] fan mode {what}: wrote policy {policy}, not taken ({answer?.ToString() ?? "no answer"})");
        }

        private void WriteLimits(int watts, int floor)
        {
            var model = _model;
            // Keep boost limits at the sustained target unless the firmware requires a higher minimum.
            var (sustained, slowBoost, fastBoost) = model.PowerLimits(watts, floor);
            var a = AsusAcpi.Write(AsusAcpi.SustainedLimit, sustained);
            var b = AsusAcpi.Write(AsusAcpi.SlowBoostLimit, slowBoost);
            var c = AsusAcpi.Write(AsusAcpi.FastBoostLimit, fastBoost);
            PowerService.LimitWritten(new Sleep.LimitWrite(watts, sustained, slowBoost, fastBoost, a, b, c));
        }

        /// <summary>
        /// Low Armoury Crate modes cap power in firmware, so first pick the mode whose ceiling covers the target,
        /// give Armoury Crate a moment to apply it, then write our exact limits on top. On a pool thread, with
        /// <see cref="Busy"/> set by <see cref="Apply"/> and cleared once the writes are queued. The plan and the fan
        /// mode follow <paramref name="planWatts"/>: the target itself, or the model's maximum for a way of control
        /// (<see cref="ApplyDynamic"/>).
        /// </summary>
        private async Task SwitchModeThenApplyAsync(int watts, PowerSource source, int floor, int planWatts)
        {
            Task limits;
            try
            {
                var mode = PowerService.ModeFor(planWatts);
                var found = PlanFor(mode, source);
                if (found is { } plan && ActivePlan() is Guid current && current != plan.Plan)
                {
                    _planBeforeScarlett ??= current;
                    // CPU boost turned off stays off in the plan that becomes active (under CPU boost's own lock, as a
                    // game preset may be changing boost on its worker at the same moment).
                    CpuBoost.FollowAndActivate(plan.Plan);
                    DebugLogger.Log($"[Power] Armoury Crate mode → {plan.Name}");
                    await Task.Delay(1500);
                }
                // The fan profile first (it can reset the limits), then the exact limits on top of that mode's headroom.
                _writes = _writes.ContinueWith(_ =>
                {
                    try { WriteFanMode(planWatts); }
                    catch (Exception ex) { DebugLogger.Log($"[Power] writing the fan mode failed: {ex.Message}"); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                limits = QueueWriteLimits(watts, floor);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching Armoury Crate's mode failed: {ex.Message}");
                return;
            }
            finally { _switchingPlan = false; }
            await limits;
            PowerService.MarkApplied();
        }

        public void Restore()
        {
            // A limit write still queued must not land after the plan that hands power back (rare, and a few ms at most).
            try { _writes.Wait(250); } catch { }
            // Whatever takes the power back may set its own mode: a chosen fan profile is written again next time, and
            // Automatic after a chosen profile still writes the limit's mode (nothing may have reset the chosen one).
            _fanStale = true;
            if (_preview) DebugLogger.Log("[Power] preview: would give power back to Armoury Crate");
            else if (_planBeforeScarlett is Guid g)
            {
                PowerSetActiveScheme(IntPtr.Zero, ref g);
                _planBeforeScarlett = null;
            }
            else ReassertArmouryCratePlan();
        }

        /// <summary>Power plans by name (Armoury Crate creates Silent / Performance / Turbo and "PD" variants).</summary>
        private static Dictionary<string, Guid> Plans()
        {
            if (_plans != null) return _plans;
            var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("powercfg.exe", "/list") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = System.Diagnostics.Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(output, @"([0-9a-fA-F\-]{36})\s+\(([^)]+)\)"))
                    if (Guid.TryParse(m.Groups[1].Value, out var guid)) result[m.Groups[2].Value.Trim()] = guid;
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] can't list power plans: {ex.Message}"); }
            DebugLogger.Log($"[Power] power plans: {string.Join(", ", result.Keys)}");
            return _plans = result;
        }

        // Windows' own plans: "High performance" and "Ultimate Performance" must never stand in for Armoury Crate's Performance.
        private static readonly HashSet<Guid> WindowsPlans = new()
        {
            new("381b4222-f694-41f0-9685-ff5bb260df2e"), // Balanced
            new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), // High performance
            new("a1841308-3541-4fab-bc81-f71556f20b4a"), // Power saver
            new("e9a42b02-d5df-448d-aa00-03f14749eb61"), // Ultimate Performance
        };

        private static readonly HashSet<string> _missingPlans = new();

        /// <summary>
        /// The Armoury Crate plan for a mode. Exact names first ("PD Turbo" plugged in, then "Turbo"); otherwise any
        /// non-Windows plan with the mode as a whole word (e.g. "ROG Turbo"), so a model that names them a little
        /// differently still gets its mode switched. Logged once per mode when none fits.
        /// </summary>
        internal static (string Name, Guid Plan)? PlanFor(string mode, PowerSource source)
        {
            var plans = Plans();
            bool plugged = source == PowerSource.Plugged;
            if (plugged && plans.TryGetValue("PD " + mode, out var pd)) return ("PD " + mode, pd);
            if (plans.TryGetValue(mode, out var exact)) return (mode, exact);

            bool HasWord(string name, string word) =>
                System.Text.RegularExpressions.Regex.IsMatch(name, $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var candidates = plans.Where(p => !WindowsPlans.Contains(p.Value) && HasWord(p.Key, mode)).ToList();
            foreach (var (name, guid) in candidates)
                if (plugged && HasWord(name, "PD")) return (name, guid);
            foreach (var (name, guid) in candidates)
                if (!HasWord(name, "PD")) return (name, guid);

            if (_missingPlans.Add(mode + "/" + source))
                DebugLogger.Log($"[Power] no Armoury Crate plan for {mode} {PowerService.SourceName(source)}; mode not switched (plans: {string.Join(", ", plans.Keys)})");
            return null;
        }

        internal static bool SetActivePlan(Guid plan) => PowerSetActiveScheme(IntPtr.Zero, ref plan) == 0;

        internal static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            var g = Marshal.PtrToStructure<Guid>(ptr);
            LocalFree(ptr);
            return g;
        }

        /// <summary>Re-activating the current power plan makes Armoury Crate re-apply its own mode limits.</summary>
        private static void ReassertArmouryCratePlan()
        {
            try
            {
                if (ActivePlan() is Guid g) PowerSetActiveScheme(IntPtr.Zero, ref g);
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] reassert plan failed: {ex.Message}"); }
        }

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    }
}
