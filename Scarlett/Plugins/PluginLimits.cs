using System;

namespace Scarlett.Plugins
{
    /// <summary>
    /// What a plugin is held to while it runs (docs/plugins.md, "Limits"). The engine's limits stop a call that breaks
    /// them; each such break is a strike (<see cref="PluginStrikes"/>). The others are checked where the API takes the
    /// value. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginLimits
    {
        /// <summary>A UI callback's time (rows, games, onAction, onChange, onShow, onHide, onRun): a screen must never wait long on a plugin.</summary>
        public static readonly TimeSpan UiBudget = TimeSpan.FromMilliseconds(250);

        /// <summary>Everything else's time: loading the script, events, timers, fetch results.</summary>
        public static readonly TimeSpan BackgroundBudget = TimeSpan.FromSeconds(10);

        /// <summary>The memory one call may allocate.</summary>
        public const long MemoryBytes = 32L * 1024 * 1024;

        /// <summary>The statements one call may run.</summary>
        public const int Statements = 10_000_000;

        /// <summary>How deep calls may nest.</summary>
        public const int RecursionDepth = 128;

        /// <summary>The longest array a script may make.</summary>
        public const uint MaxArrayLength = 100_000;

        /// <summary>How long a regular expression may run.</summary>
        public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        /// <summary>The strikes that turn a plugin off.</summary>
        public const int Strikes = 3;

        /// <summary>A plugin's stored data, as the JSON of its keys and values.</summary>
        public const int StorageBytes = 256 * 1024;

        public const int MaxKeyLength = 128;

        /// <summary>fetch: requests at once, the request's body, the response's body, the time one may take, redirects followed.</summary>
        public const int FetchesAtOnce = 4, FetchBodyBytes = 64 * 1024, FetchResponseBytes = 1024 * 1024, Redirects = 3;

        public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

        /// <summary>Timers at once, and the shortest delay or interval.</summary>
        public const int Timers = 16;

        public static readonly TimeSpan TimerMinimum = TimeSpan.FromMilliseconds(250);

        /// <summary>A toast's length, and the least time between two.</summary>
        public const int ToastLength = 200;

        public static readonly TimeSpan ToastGap = TimeSpan.FromSeconds(2);

        /// <summary>A log line's length, and the lines a minute.</summary>
        public const int LogLength = 500, LogLinesPerMinute = 100;

        /// <summary>Quick access tabs per plugin, rows a tab, and the least time between two pulls of a tab's rows.</summary>
        public const int TabsPerPlugin = 2, RowsPerTab = 64;

        public static readonly TimeSpan RefreshGap = TimeSpan.FromMilliseconds(250);

        /// <summary>A plugin's Settings pages (rows a page as a tab's), and the ≡ Options rows it adds.</summary>
        public const int PagesPerPlugin = 1, ActionsPerPlugin = 4;

        /// <summary>Home shelves per plugin and the games a shelf shows; Library collections per plugin and the games one lists.</summary>
        public const int ShelvesPerPlugin = 1, ShelfGames = 24, CollectionsPerPlugin = 2, CollectionGames = 500;

        /// <summary>The largest script, and the largest file of any other kind a plugin may hold.</summary>
        public const int ScriptBytes = 512 * 1024, FileBytes = 256 * 1024;
    }
}
