using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Scarlett.Services
{
    /// <summary>
    /// Debug builds' check that a live rebuild of the shell gives back what the old page took (docs/theme-packages.md,
    /// Risks): how many handlers each static event the shell subscribes to has, and the session's feeds' events, read by
    /// reflection before the old page is torn down and after the new one is built. A count that grows from rebuild to
    /// rebuild is a subscription the teardown missed. Release builds count nothing.
    /// </summary>
    internal static class SubscriberCounts
    {
        // The classes whose static events the shell page and its screens subscribe to (the list grep finds in Pages,
        // Surfaces and Controls). Read only once they are in use: reading a static field can start a class.
        private static readonly string[] StaticSources =
        {
            "PadFace", "ControllerMap", "SettingsStore", "Palette", "ActiveTheme", "DesktopControlsService", "DownloadManager",
            "IdleSleepNotice", "LibraryService", "PlayStats", "PowerService", "QuickResume", "ForegroundMonitor",
            "GameSurfaceWindow", "GamePresets", "GameMetadataService", "PanelOffSetup", "PowerButtonAccessService",
            "StorageService", "OverlayService", "SteamCommunity", "DevPreview", "FrameProbe", "ThemePreview",
        };

        /// <summary>
        /// Handlers by "Class.field" for the static sources and for <paramref name="instances"/> (the session's feeds, by
        /// name), plus the event bus's subscribers. Empty in a Release build.
        /// </summary>
        public static Dictionary<string, int> Take(IEnumerable<(string Name, object Instance)> instances)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
#if DEBUG
            try
            {
                var names = new HashSet<string>(StaticSources, StringComparer.Ordinal);
                foreach (var type in typeof(SubscriberCounts).Assembly.GetTypes())
                    if (names.Contains(type.Name) && !type.IsGenericTypeDefinition)
                        Count(counts, type.Name, type, null, BindingFlags.Static);
                foreach (var (name, instance) in instances)
                    Count(counts, name, instance.GetType(), instance, BindingFlags.Instance);
                counts["EventBus"] = HostApi.HostEvents.Bus.SubscriberCount;
            }
            catch (Exception ex) { DebugLogger.Log($"[Shell] counting subscribers failed: {ex.Message}"); }
#endif
            return counts;
        }

        private static void Count(Dictionary<string, int> counts, string owner, Type type, object? target, BindingFlags kind)
        {
            foreach (var field in type.GetFields(kind | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (typeof(Delegate).IsAssignableFrom(field.FieldType) && field.GetValue(target) is Delegate handlers)
                    counts[owner + "." + field.Name.TrimStart('_')] = handlers.GetInvocationList().Length;
        }

        /// <summary>One log line: the counts that differ between <paramref name="before"/> and <paramref name="after"/>, or that none do.</summary>
        public static string Compare(Dictionary<string, int> before, Dictionary<string, int> after)
        {
            var changed = before.Keys.Union(after.Keys)
                .Select(key => (Key: key, Before: before.GetValueOrDefault(key), After: after.GetValueOrDefault(key)))
                .Where(c => c.Before != c.After)
                .OrderBy(c => c.Key, StringComparer.Ordinal)
                .Select(c => $"{c.Key} {c.Before}→{c.After}")
                .ToList();
            return changed.Count == 0 ? $"subscribers unchanged ({after.Values.Sum()} in {after.Count} places)" : "subscribers changed: " + string.Join(", ", changed);
        }
    }
}
