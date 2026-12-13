using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Lenovo's firmware interface for its gaming devices, reached through WMI (namespace root\WMI): the channel
    /// Legion Space, Handheld Companion, Lenovo Legion Toolkit and GoPilot use. The classes Scarlett calls:
    ///   LENOVO_GAMEZONE_DATA      GetSmartFanMode / SetSmartFanMode: Quiet, Balanced, Performance or Custom
    ///   LENOVO_OTHER_METHOD       GetFeatureValue / SetFeatureValue: one value per feature id, e.g. a power limit
    ///   LENOVO_CAPABILITY_DATA_01 the range and default of each feature, per mode
    ///   LENOVO_FAN_METHOD         Fan_Get_Table / Fan_Set_Table: the fan curve (LegionFanTable)
    ///   LENOVO_LIGHTING_METHOD    Get_ / Set_Lighting_Current_Status: the power button light (LegionLight)
    ///   LENOVO_REPORT_DIRECT_BIOS_DATA  the sizes the BIOS offers for video memory (LegionVideoMemory)
    /// The firmware only honours written power limits while the mode is Custom; any other mode puts its own back.
    /// Class and method definitions: https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html and
    /// https://docs.kernel.org/wmi/devices/lenovo-wmi-other.html
    /// Windows normally refuses these calls from a process that isn't elevated (the tools above all run as
    /// administrator), which is what <see cref="Outcome.Denied"/> reports; Scarlett's elevated helper makes the same calls
    /// then (LegionScripts.HelperScript). These are for when Scarlett may call the firmware itself (LegionDirect).
    /// </summary>
    internal static class LenovoWmi
    {
        /// <summary>Missing: this firmware has no such interface. Denied and Failed: it may still work for an elevated caller.</summary>
        internal enum Outcome { Ok, Denied, Missing, Failed }

        private const string Scope = @"root\WMI";
        private const string GameZone = "LENOVO_GAMEZONE_DATA", Other = "LENOVO_OTHER_METHOD", Capabilities = "LENOVO_CAPABILITY_DATA_01";
        private const string Fan = "LENOVO_FAN_METHOD";

        internal static Outcome GetMode(out uint mode) => Call(GameZone, "GetSmartFanMode", null, "Data", out mode);

        internal static Outcome SetMode(uint mode) => Call(GameZone, "SetSmartFanMode", new[] { ("Data", mode) }, null, out _);

        internal static Outcome GetFeature(uint id, out uint value) => Call(Other, "GetFeatureValue", new[] { ("IDs", id) }, "value", out value);

        internal static Outcome SetFeature(uint id, uint value) => Call(Other, "SetFeatureValue", new[] { ("IDs", id), ("value", value) }, null, out _);

        /// <summary>Every row of the capability table: id → (min, max, default). Null when it can't be read.</summary>
        internal static Dictionary<uint, (uint Min, uint Max, uint Default)>? CapabilityRows()
        {
            try
            {
                var rows = new Dictionary<uint, (uint, uint, uint)>();
                using var searcher = new ManagementObjectSearcher(Scope, $"SELECT IDs, MinValue, MaxValue, DefaultValue FROM {Capabilities}");
                using var found = searcher.Get();
                foreach (ManagementBaseObject row in found)
                    using (row)
                        rows[Convert.ToUInt32(row["IDs"])] = (Convert.ToUInt32(row["MinValue"]), Convert.ToUInt32(row["MaxValue"]), Convert.ToUInt32(row["DefaultValue"]));
                return rows;
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidCastException or FormatException)
            {
                DebugLogger.Log($"[Lenovo] capability table not readable: {ex.Message}");
                return null;
            }
        }

        /// <summary>The fan table in force: Fan_Get_Table for fan 0, sensor 0, as GoPilot asks for it (its FanTable values).</summary>
        internal static Outcome GetFanTable(out uint[]? table)
        {
            var outcome = Invoke(Fan, "Fan_Get_Table", new (string, object)[] { ("FanID", (byte)0), ("SensorID", (byte)0) },
                result => result["FanTable"] is Array values ? values.Cast<object>().Select(v => Convert.ToUInt32(v)).ToArray() : null, out object? read);
            table = read as uint[];
            return outcome;
        }

        /// <summary>Write a fan table: the bytes LegionFanTable.Bytes builds.</summary>
        internal static Outcome SetFanTable(byte[] table) => Invoke(Fan, "Fan_Set_Table", new (string, object)[] { ("FanTable", table) }, null, out _);

        /// <summary>A light's brightness and state (Get_Lighting_Current_Status), as Legion Space reads them.</summary>
        internal static Outcome GetLight(byte id, out uint brightness, out uint state)
        {
            var outcome = Invoke(Devices.LegionLight.Class, "Get_Lighting_Current_Status", new (string, object)[] { ("Lighting_ID", id) },
                result => (Convert.ToUInt32(result["Current_Brightness_Level"]), Convert.ToUInt32(result["Current_State_Type"])), out object? read);
            (brightness, state) = read is ValueTuple<uint, uint> pair ? pair : (0u, 0u);
            return outcome;
        }

        /// <summary>Set a light's brightness and state (Set_Lighting_Current_Status).</summary>
        internal static Outcome SetLight(byte id, uint brightness, uint state) =>
            Invoke(Devices.LegionLight.Class, "Set_Lighting_Current_Status",
                new (string, object)[] { ("Current_Brightness_Level", (byte)brightness), ("Current_State_Type", (byte)state), ("Lighting_ID", id) },
                null, out _);

        /// <summary>
        /// A BIOS setting's row in LENOVO_REPORT_DIRECT_BIOS_DATA (Setup_ID = <paramref name="setupId"/>): its index range and
        /// its option values, as Legion Space reads them (LNGetDirectBiosData). Null when there is no such row or it can't be read.
        /// </summary>
        internal static (uint Min, uint Max, long[] Values)? DirectBiosRow(uint setupId)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, $"SELECT * FROM {Devices.LegionVideoMemory.ListClass} WHERE Setup_ID = {setupId}");
                using var found = searcher.Get();
                foreach (ManagementBaseObject row in found)
                    using (row)
                    {
                        if (row["Option_value"] is not Array values || values.Length == 0) return null;
                        return (Convert.ToUInt32(row["Min_Value"]), Convert.ToUInt32(row["Max_Value"]), values.Cast<object>().Select(v => Convert.ToInt64(v)).ToArray());
                    }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidCastException or FormatException or OverflowException)
            {
                DebugLogger.Log($"[Lenovo] direct BIOS setting {setupId} not readable: {ex.Message}");
            }
            return null;
        }

        /// <summary>The range the firmware itself gives for a feature (its capability table), or null when it can't be read.</summary>
        internal static (uint Min, uint Max, uint Step)? Range(uint id)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, $"SELECT * FROM {Capabilities} WHERE IDs = {id}");
                using var found = searcher.Get();
                foreach (ManagementBaseObject row in found)
                    using (row)
                        return (Convert.ToUInt32(row["MinValue"]), Convert.ToUInt32(row["MaxValue"]), Convert.ToUInt32(row["Step"]));
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidCastException or FormatException)
            {
                DebugLogger.Log($"[Lenovo] capability 0x{id:X8} not readable: {ex.Message}");
            }
            return null;
        }

        private static Outcome Call(string className, string method, (string Name, uint Value)[]? input, string? output, out uint value)
        {
            var outcome = Invoke(className, method, input?.Select(p => (p.Name, (object)p.Value)).ToArray(),
                output == null ? null : result => Convert.ToUInt32(result[output]), out object? read);
            value = read is uint v ? v : 0;
            return outcome;
        }

        private static Outcome Invoke(string className, string method, (string Name, object Value)[]? input,
            Func<ManagementBaseObject, object?>? output, out object? value)
        {
            value = null;
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, $"SELECT * FROM {className}");
                using var found = searcher.Get();
                foreach (ManagementObject instance in found)
                {
                    using (instance)
                    {
                        using var arguments = input == null ? null : instance.GetMethodParameters(method);
                        if (arguments != null)
                            foreach (var (name, argument) in input!) arguments[name] = argument;
                        using var result = instance.InvokeMethod(method, arguments, null);
                        if (output != null) value = output(result);
                        return Outcome.Ok;
                    }
                }
                // The class exists but shows no instance: what a process without admin rights sees.
                DebugLogger.Log($"[Lenovo] {className} has no instance for this process");
                return Outcome.Denied;
            }
            catch (ManagementException ex)
            {
                var outcome = ex.ErrorCode switch
                {
                    ManagementStatus.AccessDenied or ManagementStatus.PrivilegeNotHeld => Outcome.Denied,
                    ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace => Outcome.Missing,
                    _ => Outcome.Failed,
                };
                DebugLogger.Log($"[Lenovo] {className}.{method} {outcome}: {ex.ErrorCode} {ex.Message}");
                return outcome;
            }
            catch (UnauthorizedAccessException ex)
            {
                DebugLogger.Log($"[Lenovo] {className}.{method} denied: {ex.Message}");
                return Outcome.Denied;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lenovo] {className}.{method} failed: {ex.GetType().Name} {ex.Message}");
                return Outcome.Failed;
            }
        }
    }
}
