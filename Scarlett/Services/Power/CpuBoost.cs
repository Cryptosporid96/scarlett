using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// CPU boost: the "Processor performance boost mode" setting of Windows' power plans, for both power sources.
    /// One choice for the whole device, not per game: it lives in the power plans, which Windows keeps, so following
    /// games around would rewrite plans at every game switch and leave them changed if Scarlett stopped mid-game.
    /// Scarlett moves between power plans as the power limit changes (<see cref="AllyPower"/>), so boost turned off
    /// is written to each plan before it becomes active (<see cref="Follow"/>), and each plan's own values are kept
    /// in settings to be put back when boost is turned on again or control is handed back (<see cref="Release"/>).
    /// Read and written through powrprof rather than powercfg: no process per read, and no parsing of its output,
    /// which Windows translates.
    /// </summary>
    internal static class CpuBoost
    {
        private static Guid _subgroup = new("54533251-82be-4824-96c1-47b60b740d00"); // processor power management
        private static Guid _setting = new("be337238-0d82-4146-a960-4f3749d470c7");  // processor performance boost mode
        private static readonly object Gate = new();

        /// <summary>Whether the active plan lets the processor boost on the current power source, or null when it can't be read.</summary>
        public static bool? Get()
        {
            try
            {
                if (ActivePlan() is not Guid plan || Read(plan) is not { } v) return null;
                return BoostIndex.IsOn(PowerService.Source == PowerSource.Plugged ? v.Ac : v.Dc);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Boost] read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Turn boost on or off in the active plan (both power sources). Returns an error, or null.</summary>
        public static string? Set(bool on)
        {
            try
            {
                lock (Gate)
                {
                    if (ActivePlan() is not Guid plan) return "Windows didn't say which power plan is active";
                    var d = SettingsStore.Data;
                    if (on)
                    {
                        d.CpuBoostOff = false;
                        var before = d.CpuBoostBefore.TryGetValue(Key(plan), out var text) ? BoostIndex.Decode(text) : null;
                        PutBack(asked: true);
                        // A plan Scarlett never changed, with boost off in Windows already: on means on.
                        if (before == null && Read(plan) is { } now && (!BoostIndex.IsOn(now.Ac) || !BoostIndex.IsOn(now.Dc)))
                        {
                            var (ac, dc) = BoostIndex.Restored(now);
                            Write(plan, ac, dc);
                        }
                    }
                    else
                    {
                        d.CpuBoostOff = true;
                        HoldOff(plan);
                    }
                    SettingsStore.Save();
                    // Windows applies a plan's changed values when the plan is made active again.
                    Activate(plan);
                }
                DebugLogger.Log($"[Boost] {(on ? "on" : "off")}");
                return Get() == on ? null : "Windows didn't accept the CPU boost change";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Boost] change failed: {ex.Message}");
                return "Windows didn't accept the CPU boost change";
            }
        }

        /// <summary>A plan is about to become active: with boost turned off, it gets boost off too (activating it applies that).</summary>
        public static void Follow(Guid plan)
        {
            try
            {
                lock (Gate)
                {
                    if (!SettingsStore.Data.CpuBoostOff) return;
                    HoldOff(plan);
                    SettingsStore.Save();
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] following the plan change failed: {ex.Message}"); }
        }

        /// <summary>
        /// A plan becomes active (AllyPower's mode switch, on a pool thread): <see cref="Follow"/>, then activating it, both
        /// under the lock <see cref="Set"/> takes. A game preset sets boost on its own worker, so without the lock boost
        /// turned off there could land on the plan just left while the new one became active with boost on.
        /// </summary>
        public static void FollowAndActivate(Guid plan)
        {
            lock (Gate)
            {
                Follow(plan);
                uint r = PowerSetActiveScheme(IntPtr.Zero, ref plan);
                if (r != 0) DebugLogger.Log($"[Power] activating plan {plan} failed ({r})");
            }
        }

        /// <summary>Control left Scarlett: put every plan's boost back the way it was and forget the choice.</summary>
        public static void Release()
        {
            try
            {
                lock (Gate)
                {
                    var d = SettingsStore.Data;
                    if (!d.CpuBoostOff && d.CpuBoostBefore.Count == 0) return;
                    d.CpuBoostOff = false;
                    PutBack(asked: false);
                    SettingsStore.Save();
                    if (ActivePlan() is Guid plan) Activate(plan);
                }
                DebugLogger.Log("[Boost] handed back: plans' own boost values restored");
            }
            catch (Exception ex) { DebugLogger.Log($"[Boost] restoring the plans failed: {ex.Message}"); }
        }

        /// <summary>Remember a plan's values (the first time only), then write boost off for both power sources.</summary>
        private static void HoldOff(Guid plan)
        {
            var before = SettingsStore.Data.CpuBoostBefore;
            if (!before.ContainsKey(Key(plan)) && Read(plan) is { } v)
                before[Key(plan)] = BoostIndex.Encode(v.Ac, v.Dc);
            Write(plan, BoostIndex.Disabled, BoostIndex.Disabled);
        }

        /// <summary>
        /// Write back each remembered plan's values. <paramref name="asked"/>: the user turned boost on, so a plan that
        /// had it off before gets it on (Aggressive); otherwise exactly what was there.
        /// </summary>
        private static void PutBack(bool asked)
        {
            var before = SettingsStore.Data.CpuBoostBefore;
            foreach (var (key, text) in before.ToList())
            {
                var saved = BoostIndex.Decode(text);
                if (Guid.TryParse(key, out var plan))
                {
                    var (ac, dc) = asked ? BoostIndex.Restored(saved) : saved ?? BoostIndex.Restored(null);
                    // A plan removed since (Armoury Crate reinstalled) can't be written: forget it all the same.
                    Write(plan, ac, dc);
                }
                before.Remove(key);
            }
        }

        private static string Key(Guid plan) => plan.ToString("D");

        private static (uint Ac, uint Dc)? Read(Guid plan)
        {
            uint ac, dc;
            if (PowerReadACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out ac) != 0) return null;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out dc) != 0) return null;
            return (ac, dc);
        }

        private static void Write(Guid plan, uint ac, uint dc)
        {
            uint a = PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, ac);
            uint b = PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, dc);
            DebugLogger.Log(a == 0 && b == 0
                ? $"[Boost] plan {plan}: plugged in {ac}, on battery {dc}"
                : $"[Boost] writing plan {plan} failed ({a}, {b})");
        }

        private static void Activate(Guid plan)
        {
            uint r = PowerSetActiveScheme(IntPtr.Zero, ref plan);
            if (r != 0) DebugLogger.Log($"[Boost] re-activating plan {plan} failed ({r})");
        }

        private static Guid? ActivePlan()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }

        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    }
}
