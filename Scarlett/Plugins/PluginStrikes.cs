using System;

namespace Scarlett.Plugins
{
    /// <summary>Which limit a call broke (docs/plugins.md, "Limits").</summary>
    internal enum PluginLimit { Time, Memory, Statements, Recursion }

    /// <summary>
    /// A running plugin's account (docs/plugins.md, "Limits"): its strikes, the last error, and the time its calls took
    /// this session. Each call stopped by a limit is a strike, and the strike that reaches <see cref="PluginLimits.Strikes"/>
    /// turns the plugin off; an error in the script is only noted, as it costs the player nothing. Strikes start again
    /// each time the plugin starts. Used on the plugin's own thread; read from others for the settings page, so each
    /// value is written whole. No XAML: linked into the tests.
    /// </summary>
    internal sealed class PluginStrikes
    {
        private long _ticks;

        public int Count { get; private set; }

        /// <summary>The last error or limit break, as the settings page shows it.</summary>
        public string? LastError { get; private set; }

        /// <summary>How long the plugin's calls ran this session.</summary>
        public TimeSpan TimeUsed => TimeSpan.FromTicks(System.Threading.Interlocked.Read(ref _ticks));

        public void AddTime(TimeSpan time) => System.Threading.Interlocked.Add(ref _ticks, time.Ticks);

        /// <summary>Notes an error in the script; never a strike.</summary>
        public void Error(string message) => LastError = message;

        /// <summary>Counts a limit break. True when it is the one that turns the plugin off.</summary>
        public bool Strike(PluginLimit limit, string where)
        {
            Count++;
            LastError = $"{Describe(limit)} in {where} (strike {Count} of {PluginLimits.Strikes}).";
            return Count == PluginLimits.Strikes;
        }

        public static string Describe(PluginLimit limit) => limit switch
        {
            PluginLimit.Time => "Took too long",
            PluginLimit.Memory => "Used too much memory",
            PluginLimit.Statements => "Ran too many statements",
            _ => "Nested calls too deeply",
        };
    }
}
