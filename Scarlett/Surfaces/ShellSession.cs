using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Plugins;
using Scarlett.Services;
using System;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What outlives a shell page (docs/theme-packages.md, section 3): owned by MainWindow and handed to every
    /// <see cref="Pages.ShellPage"/> it builds, so a page built again for a new theme finds what is slow to get back
    /// where the last one left it. The five feeds (the library grouped into titles, the Store's and Game Pass's catalogues,
    /// friends), the contribution registry (whose plugin contributions stay; Scarlett's own are registered again by each
    /// page), the toast's window, and whether the services the first page starts have been started.
    /// <para>
    /// Nothing here holds the page: the feeds reach it only through the hooks below, which each page sets as it is made
    /// and its teardown clears, so a feed never calls into a page that is gone.
    /// </para>
    /// </summary>
    internal sealed class ShellSession
    {
        public ShellSession()
        {
            HomeFeed = new HomeFeed(text => ShowToast?.Invoke(text, NoticeKind.Error));
            FriendsFeed = new FriendsFeed(() => LoadSteamSession?.Invoke() ?? Task.CompletedTask);
            GamePassFeed = new GamePassFeed();
            StoreFeed = new StoreFeed(GamePassFeed.CatalogAsync, GamePassFeed.InstalledIds);
            LibraryFeed = new LibraryFeed();
            // Made with the session on the UI thread; it does nothing until the shell is up and a plugin is on.
            Plugins = new PluginHost(Contributions, DispatcherQueue.GetForCurrentThread(), () => ShowToast, () => CloseAllPanels);
        }

        /// <summary>Quick Resume as Home shows it.</summary>
        public HomeFeed HomeFeed { get; }

        /// <summary>The library as titles.</summary>
        public LibraryFeed LibraryFeed { get; }

        /// <summary>The Store's shelves and games.</summary>
        public StoreFeed StoreFeed { get; }

        /// <summary>Game Pass's catalog and lists.</summary>
        public GamePassFeed GamePassFeed { get; }

        /// <summary>Friends from every linked service.</summary>
        public FriendsFeed FriendsFeed { get; }

        /// <summary>What Scarlett's screens and plugins contribute. A page's teardown takes Scarlett's own out; the next page registers them again.</summary>
        public ContributionRegistry Contributions { get; } = new();

        /// <summary>
        /// The plugins: they and what they add (Quick access tabs, Settings pages, ≡ Options rows, Home shelves and Library
        /// collections, all on <see cref="Contributions"/>) outlive a rebuilt page.
        /// </summary>
        public PluginHost Plugins { get; }

        private ShellNotice? _notice;

        /// <summary>The toast and its window, made once with the first page and kept: a toast that says how a rebuild went outlives it.</summary>
        public ShellNotice Notice(DispatcherQueue dispatcher)
        {
            if (_notice != null) return _notice;
            _notice = new ShellNotice(dispatcher);
            // A toast waits while Sleep when idle's notice covers the top of the screen.
            IdleSleepNotice.CoverChanged += _notice.SetCovered;
            return _notice;
        }

        /// <summary>The page's toast, for the feeds; null between pages.</summary>
        public Action<string, NoticeKind>? ShowToast { get; set; }

        /// <summary>The page's reading of Steam's sign-in, for the friends feed; null between pages.</summary>
        public Func<Task>? LoadSteamSession { get; set; }

        /// <summary>Closes every panel on the page, for a plugin's ≡ Options row once it is chosen; null between pages.</summary>
        public Action? CloseAllPanels { get; set; }

        /// <summary>Whether the menu is over a game now, for Lossless Scaling, which the first page starts; false between pages.</summary>
        public Func<bool>? GameMenuOverGame { get; set; }

        /// <summary>The services the shell starts once (Quick Resume, downloads, power, the overlay, the widget's link) have been started by the first page.</summary>
        public bool ServicesStarted { get; set; }

        /// <summary>The first page has come to the front: the start marker's timer, the theme toast and safe mode's page happened.</summary>
        public bool ShellStarted { get; set; }

        /// <summary>Why the shell can't be built again now, or <see cref="ShellRebuildBlock.None"/> (MainWindow.CanRebuildShell). Set by MainWindow.</summary>
        public Func<ShellRebuildBlock>? CanRebuild { get; set; }

        /// <summary>
        /// Builds the shell again in the theme with this ID (MainWindow.RebuildShell), or says why it can't now. Set by
        /// MainWindow; null when there is no window to do it (never in practice).
        /// </summary>
        public Func<string, ShellRebuildBlock>? Rebuild { get; set; }

        /// <summary>Debug builds: builds the shell again this many times in a row, for the leak check (MainWindow.RebuildRepeatedlyAsync).</summary>
        public Func<int, Task>? RebuildRepeatedly { get; set; }

        /// <summary>A state to put back once the first page is up: read from shell-state.json after a rebuild fell back to a restart.</summary>
        public ShellState? RestoreAtStart { get; set; }
    }
}
