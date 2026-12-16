using Microsoft.Win32;
using System;
using System.Threading;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>
    /// Whether Windows' Smart App Control is enforcing. It blocks libraries that are neither signed by a trusted
    /// authority nor known to Microsoft's cloud, and Scarlett's library is self-signed, so where it is on there is no
    /// limiter. Read from HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy, value VerifiedAndReputablePolicyState:
    /// 1 on, 2 evaluation, 0 off. That meaning comes from public write-ups, not from Microsoft's documentation, so only
    /// 1 counts as on: in evaluation mode Windows only watches. Read once per run, and only when the limiter's switch is
    /// on (the first decision asks).
    /// </summary>
    internal static class SmartAppControl
    {
        private const string Key = @"SYSTEM\CurrentControlSet\Control\CI\Policy";
        private const string Value = "VerifiedAndReputablePolicyState";

        // 0: not read yet, 1: on, 2: not on.
        private static int _state;

        /// <summary>Only "on" (1) enforces; evaluation (2), off (0) and an unreadable or missing value don't.</summary>
        public static bool IsEnforcing(object? value) => value is int state && state == 1;

        public static bool On
        {
            get
            {
                int state = Volatile.Read(ref _state);
                if (state != 0) return state == 1;
                object? value = null;
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(Key);
                    value = key?.GetValue(Value);
                }
                catch (Exception ex) { DebugLogger.Log($"[Limiter] Smart App Control's state not read: {ex.Message}"); }
                bool on = IsEnforcing(value);
                Volatile.Write(ref _state, on ? 1 : 2);
                DebugLogger.Log($"[Limiter] Smart App Control: {(on ? "on" : "not on")} ({value ?? "no value"})");
                return on;
            }
        }
    }
}
