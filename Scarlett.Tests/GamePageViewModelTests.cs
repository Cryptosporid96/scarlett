using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GamePageViewModelTests
    {
        private static Game Game(string name, GameSource source = GameSource.Steam, long lastPlayed = 0, bool app = false) => new()
        {
            Key = $"{source}:{name}".ToLowerInvariant(), Source = source, SourceId = name, Name = name, LastPlayed = lastPlayed, IsApp = app,
        };

        private static StoreItem Item(string title, GameSource source) => new() { Id = title, Title = title, Source = source };

        private static LibraryEntry Entry(string name, IEnumerable<Game>? games = null, IEnumerable<StoreItem>? owned = null)
        {
            var entry = new LibraryEntry { Key = name.ToLowerInvariant(), Name = name, MatchName = name };
            entry.Games.AddRange(games ?? Array.Empty<Game>());
            entry.Owned.AddRange(owned ?? Array.Empty<StoreItem>());
            return entry;
        }

        private static StoreGame Product(string title, params StoreOffer[] offers)
        {
            var product = new StoreGame { Key = title.ToLowerInvariant(), Title = title };
            product.Offers.AddRange(offers);
            return product;
        }

        private static StoreOffer ForSale(GameSource source, decimal price) =>
            new() { Source = source, Price = price, PriceText = $"${price}", CheckoutUri = $"{source}://buy" };

        private static StoreOffer GamePass(string title) =>
            new() { Source = GameSource.Xbox, GamePass = true, Item = Item(title, GameSource.Xbox), Price = 30, PriceText = "$30", CheckoutUri = "xbox://buy" };

        private sealed class Harness
        {
            public readonly List<LibraryEntry> Entries = new();
            public readonly HashSet<string> Suspended = new();
            public readonly HashSet<StoreItem> Downloading = new();
            public bool Launching;
            public readonly List<string> Pressed = new();
            public readonly ContributionRegistry Registry = new();
            /// <summary>The buttons' point; an element is the button's ID, as the page's would be its XAML element.</summary>
            public readonly ContributionPoint<GamePageAction<string>, GamePageState> Point = new(GamePageViewModel.PointId);
            public readonly GamePageViewModel Model;

            /// <summary>The page's model with the built-in buttons registered as the app registers them; pressing one notes its ID.</summary>
            public Harness()
            {
                GamePageViewModel.AddBuiltInButtons(Registry, Point, Button(GamePageViewModel.ChooseStore), Button(GamePageViewModel.Options),
                    Button(GamePageViewModel.PauseDownload), Button(GamePageViewModel.CancelDownload));
                Model = new GamePageViewModel(() => Entries, game => Suspended.Contains(game.Key), item => Downloading.Contains(item),
                    () => Launching, () => Pressed.Add(GamePageViewModel.Primary), GamePageViewModel.Buttons(Registry, Point),
                    GamePageLayoutTests.DefaultGamePage());
            }

            /// <summary>A button whose element is its ID and whose press is noted.</summary>
            public GamePageAction<string> Button(string id) => new(id, () => Pressed.Add(id));

            /// <summary>The copies as "store state" (state: Installed, Owned, GamePass, NotOwned).</summary>
            public string[] Copies() => Model.Copies.Select(c => $"{c.Source} {c.State}").ToArray();
        }

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "gamepage.action", "gamepage.actions", "gamepage.copies", "gamepage.copy", "gamepage.main-button", "gamepage.media",
                    "gamepage.media.selected", "gamepage.performance", "gamepage.performance.selected", "gamepage.title", "gamepage.zone" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "gamepage.activate", "gamepage.copy.select", "gamepage.down", "gamepage.download.cancel", "gamepage.download.pause",
                    "gamepage.media.next", "gamepage.media.previous", "gamepage.media.select", "gamepage.next", "gamepage.options",
                    "gamepage.previous", "gamepage.primary", "gamepage.store", "gamepage.up" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal("gamepage.about", GamePageViewModel.AboutFocusId);
            Assert.Equal("gamepage.media:", GamePageViewModel.MediaFocusPrefix);
            Assert.Equal("gamepage.performance:", GamePageViewModel.PerformanceFocusPrefix);
        }

        [Fact]
        public void AnInstalledGameIsPlayed()
        {
            var h = new Harness();
            var game = Game("Hades");
            h.Model.Open(Entry("Hades", new[] { game }), null, null);

            Assert.Equal(new[] { "Steam Installed" }, h.Copies());
            Assert.Equal(GamePageButton.Play, h.Model.MainButton);
            Assert.Equal(GamePageButton.Play, h.Model.Read(GamePageViewModel.MainButtonFeed));
            Assert.Same(game, h.Model.LaunchGame);
            Assert.Equal("Hades", h.Model.Read(GamePageViewModel.TitleFeed));
            Assert.Equal(new[] { "gamepage.primary", "gamepage.store", "gamepage.options" }, h.Model.Actions);
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);
            Assert.Equal("gamepage.primary", h.Model.FocusId);

            Assert.True(h.Model.Run(GamePageViewModel.Activate));
            Assert.Equal(new[] { "gamepage.primary" }, h.Pressed);
        }

        [Fact]
        public void ARunningGameIsStillPlayed()
        {
            // Play on a running game goes back to it: the shell's launch knows it's running, the button doesn't change.
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);
            Assert.Equal(GamePageButton.Play, h.Model.MainButton);
        }

        [Fact]
        public void ASuspendedGameIsResumed()
        {
            var h = new Harness();
            var game = Game("Hades");
            h.Suspended.Add(game.Key);
            h.Model.Open(Entry("Hades", new[] { game }), null, null);
            Assert.Equal(GamePageButton.Resume, h.Model.MainButton);
        }

        [Fact]
        public void AnAppIsOpened()
        {
            var h = new Harness();
            h.Model.Open(Entry("Notepad", new[] { Game("Notepad", GameSource.Manual, app: true) }), null, null);
            Assert.Equal(GamePageButton.Open, h.Model.MainButton);
        }

        [Fact]
        public void AnOwnedCopyIsInstalledAndTheStoreDoesNotSellIt()
        {
            var h = new Harness();
            var owned = Item("Celeste", GameSource.Epic);
            h.Model.Open(Entry("Celeste", owned: new[] { owned }), Product("Celeste", ForSale(GameSource.Steam, 20), GamePass("Celeste")), null);

            // Owning it anywhere: only your copies, plus Game Pass while nothing is installed; nothing for sale.
            Assert.Equal(new[] { "Epic Owned", "Xbox GamePass" }, h.Copies());
            Assert.Equal(GamePageButton.Install, h.Model.MainButton);
            Assert.Same(owned, h.Model.VersionItem);
            Assert.Null(h.Model.LaunchGame);
        }

        [Fact]
        public void InstalledCopiesComeFirstAndGamePassStepsAside()
        {
            var h = new Harness();
            var older = Game("Doom", GameSource.Steam, lastPlayed: 10);
            var newer = Game("Doom", GameSource.Gog, lastPlayed: 20);
            h.Model.Open(Entry("Doom", new[] { older, newer }, new[] { Item("Doom", GameSource.Epic) }), Product("Doom", GamePass("Doom")), null);

            // The installed copies, the one played last first, then the owned one; Game Pass isn't offered beside an installed copy.
            Assert.Equal(new[] { "Gog Installed", "Steam Installed", "Epic Owned" }, h.Copies());
            Assert.Same(newer, h.Model.LaunchGame);
        }

        [Fact]
        public void AGamePassGameIsInstalledWithGamePassBeforeItsPrices()
        {
            var h = new Harness();
            h.Model.Open(null, Product("Halo", ForSale(GameSource.Steam, 40), GamePass("Halo")), null);

            Assert.Equal(new[] { "Xbox GamePass", "Xbox NotOwned", "Steam NotOwned" }, h.Copies());
            Assert.Equal(GamePageButton.InstallWithGamePass, h.Model.MainButton);
            Assert.Equal("Halo", h.Model.Title);
        }

        [Fact]
        public void AStoreGameIsSoldCheapestFirst()
        {
            var h = new Harness();
            h.Model.Open(null, Product("Tunic", ForSale(GameSource.Steam, 30), ForSale(GameSource.Epic, 25), ForSale(GameSource.Gog, 0)), null);

            Assert.Equal(new[] { "Gog NotOwned", "Epic NotOwned", "Steam NotOwned" }, h.Copies());
            Assert.Equal(GamePageButton.GetForFree, h.Model.MainButton);
            Assert.True(h.Model.Run(GamePageViewModel.SelectCopy, 1));
            Assert.Equal(GamePageButton.Buy, h.Model.MainButton);
            Assert.Equal(1, h.Model.Read(GamePageViewModel.CopyFeed));
        }

        [Fact]
        public void NothingToHaveLeavesOnlyTheMainButtonAndOptions()
        {
            var h = new Harness();
            h.Model.Open(null, Product("Unknown"), null);

            Assert.Empty(h.Model.Copies);
            Assert.Null(h.Model.Current);
            Assert.Equal(GamePageButton.NotAvailable, h.Model.MainButton);
            Assert.Equal(new[] { "gamepage.primary", "gamepage.options" }, h.Model.Actions);
            Assert.False(h.Model.Run(GamePageViewModel.ChooseStore));
            Assert.False(h.Model.Run(GamePageViewModel.SelectCopy, 0));
            Assert.Empty(h.Pressed);
        }

        [Fact]
        public void ADownloadSwapsTheButtonsForPauseAndCancel()
        {
            var h = new Harness();
            var owned = Item("Celeste", GameSource.Epic);
            h.Model.Open(Entry("Celeste", owned: new[] { owned }), null, null);
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.Equal(2, h.Model.Column);

            h.Downloading.Add(owned);
            Assert.True(h.Model.Downloading);
            Assert.Equal(new[] { "gamepage.download.pause", "gamepage.download.cancel" }, h.Model.Actions);
            h.Model.KeepColumnInRange();
            Assert.Equal(1, h.Model.Column);
            Assert.False(h.Model.Run(GamePageViewModel.Primary));
            Assert.True(h.Model.Run(GamePageViewModel.Activate));
            Assert.Equal(new[] { "gamepage.download.cancel" }, h.Pressed);

            // The loading screen keeps the page's own buttons (it hides them).
            h.Launching = true;
            Assert.False(h.Model.Downloading);
            Assert.Equal(new[] { "gamepage.primary", "gamepage.store", "gamepage.options" }, h.Model.Actions);
        }

        [Fact]
        public void TheBuiltInButtonsAreRegisteredAHundredApart()
        {
            var h = new Harness();
            Assert.Equal("gamepage.action", GamePageViewModel.PointId);
            Assert.Equal(new[] { ("gamepage.store", 100), ("gamepage.options", 200), ("gamepage.download.pause", 300), ("gamepage.download.cancel", 400) },
                h.Registry.All(h.Point).Select(c => (c.Id, c.Order)));
        }

        [Fact]
        public void ARegisteredButtonShowsByItsOrderAndIsPressed()
        {
            var h = new Harness();
            h.Registry.Add(h.Point, "plugin.share", h.Button("plugin.share"), 150, owner: "plugin");
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);

            Assert.Equal(new[] { "gamepage.primary", "gamepage.store", "plugin.share", "gamepage.options" }, h.Model.Actions);
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.Equal("plugin.share", h.Model.FocusId);
            Assert.True(h.Model.Run(GamePageViewModel.Activate));
            Assert.Equal(new[] { "plugin.share" }, h.Pressed);
        }

        [Fact]
        public void AButtonWhosePredicateSaysNoIsLeftOut()
        {
            var h = new Harness();
            h.Registry.Add(h.Point, "plugin.never", h.Button("plugin.never"), 150, _ => false, owner: "plugin");
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);

            Assert.Equal(new[] { "gamepage.primary", "gamepage.store", "gamepage.options" }, h.Model.Actions);
        }

        [Fact]
        public void WhileItDownloadsOnlyPauseCancelAndButtonsShownThenShow()
        {
            var h = new Harness();
            h.Registry.Add(h.Point, "plugin.speed", h.Button("plugin.speed"), 350, state => state.Downloading, owner: "plugin");
            h.Registry.Add(h.Point, "plugin.share", h.Button("plugin.share"), 150, owner: "plugin");
            var owned = Item("Celeste", GameSource.Epic);
            h.Model.Open(Entry("Celeste", owned: new[] { owned }), null, null);
            Assert.Equal(new[] { "gamepage.primary", "gamepage.store", "plugin.share", "gamepage.options" }, h.Model.Actions);

            h.Downloading.Add(owned);
            Assert.Equal(new GamePageState(h.Model.Current, true), h.Model.State);
            Assert.Equal(new[] { "plugin.share", "gamepage.download.pause", "plugin.speed", "gamepage.download.cancel" }, h.Model.Actions);
            Assert.False(h.Model.Run(GamePageViewModel.Primary));
            Assert.False(h.Model.Run(GamePageViewModel.Options));
            Assert.True(h.Model.Run(GamePageViewModel.PauseDownload));
            Assert.Equal(new[] { "gamepage.download.pause" }, h.Pressed);
        }

        [Fact]
        public void PressingAButtonThatIsNotShowingIsRefused()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);

            Assert.False(h.Model.Run(GamePageViewModel.PauseDownload));
            Assert.False(h.Model.Run(GamePageViewModel.CancelDownload));
            Assert.True(h.Model.Run(GamePageViewModel.Options));
            Assert.Equal(new[] { "gamepage.options" }, h.Pressed);
        }

        [Fact]
        public void TheCopyPickedIsKeptAcrossARebuild()
        {
            var h = new Harness();
            var steam = Game("Doom", GameSource.Steam, lastPlayed: 20);
            var gog = Game("Doom", GameSource.Gog, lastPlayed: 10);
            var entry = Entry("Doom", new[] { steam, gog });
            h.Entries.Add(entry);

            // A preferred copy is picked when the page opens.
            h.Model.Open(entry, null, gog);
            Assert.Same(gog, h.Model.LaunchGame);

            // The library changed: the same game is still picked, though it's now the first one.
            gog.LastPlayed = 30;
            var fresh = Entry("Doom", new[] { steam, gog });
            h.Entries[0] = fresh;
            h.Model.RefreshEntry();
            Assert.Same(fresh, h.Model.Entry);
            Assert.Equal(0, h.Model.CopyIndex);
            Assert.Same(gog, h.Model.LaunchGame);

            // The game objects were replaced (a library refresh): the same store and state stays picked.
            var gogAgain = Game("Doom", GameSource.Gog, lastPlayed: 1);
            var steamAgain = Game("Doom", GameSource.Steam, lastPlayed: 40);
            h.Entries[0] = Entry("Doom", new[] { steamAgain, gogAgain });
            h.Model.RefreshEntry();
            Assert.Equal(new[] { "Steam Installed", "Gog Installed" }, h.Copies());
            Assert.Same(gogAgain, h.Model.LaunchGame);

            // Nothing changed: nothing is rebuilt.
            var copies = h.Model.Copies;
            h.Model.RefreshEntry();
            Assert.Same(copies, h.Model.Copies);
        }

        [Fact]
        public void TheCursorMovesWithinARowAndStopsAtItsEnds()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);

            Assert.False(h.Model.Run(GamePageViewModel.Previous));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.False(h.Model.Run(GamePageViewModel.Next));
            Assert.Equal("gamepage.options", h.Model.FocusId);
            Assert.Equal(2, h.Model.Read(GamePageViewModel.ActionFeed));
            Assert.False(h.Model.Run(GamePageViewModel.Up));

            // No media: Down goes straight to the description, and back up to the buttons.
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.About, h.Model.Zone);
            Assert.Equal("gamepage.about", h.Model.FocusId);
            Assert.False(h.Model.Run(GamePageViewModel.Down));
            Assert.False(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);
        }

        [Fact]
        public void MediaLiesBetweenTheButtonsAndTheDescription()
        {
            var h = new Harness();
            var product = Product("Hades");
            product.Videos.Add(new MetadataVideo("Trailer", "thumb.jpg", "trailer.mp4"));
            product.Screenshots.Add(new MetadataMedia("shot.600x338.jpg", "shot.1920x1080.jpg"));
            product.Screenshots.Add(new MetadataMedia("other.600x338.jpg", "other.1920x1080.jpg"));
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), product, null);
            h.Model.BuildMedia();

            Assert.Equal(new[] { new GamePageMedia(true, "thumb.jpg", "trailer.mp4"), new GamePageMedia(false, "shot.600x338.jpg", "shot.1920x1080.jpg"),
                new GamePageMedia(false, "other.600x338.jpg", "other.1920x1080.jpg") }, h.Model.Media);

            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.Media, h.Model.Zone);
            Assert.False(h.Model.Run(GamePageViewModel.Previous));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.False(h.Model.Run(GamePageViewModel.Next));
            Assert.Equal("gamepage.media:2", h.Model.FocusId);
            Assert.Equal(2, h.Model.Read(GamePageViewModel.MediaSelectedFeed));
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.About, h.Model.Zone);
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Media, h.Model.Zone);
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);

            // The viewer steps through the same pick, whatever row the cursor is on.
            Assert.False(h.Model.Run(GamePageViewModel.NextMedia));
            Assert.True(h.Model.Run(GamePageViewModel.PreviousMedia));
            Assert.Equal(1, h.Model.MediaIndex);
            Assert.False(h.Model.Run(GamePageViewModel.SelectMedia, 3));
            Assert.True(h.Model.Run(GamePageViewModel.SelectMedia, 2));

            // Another game's page with less media: the pick stays where it was, in range.
            var shorter = Product("Celeste");
            shorter.Screenshots.Add(new MetadataMedia("a.jpg", "a.jpg"));
            shorter.Screenshots.Add(new MetadataMedia("b.jpg", "b.jpg"));
            h.Model.Open(null, shorter, null);
            h.Model.BuildMedia();
            Assert.Equal(1, h.Model.MediaIndex);
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);
            Assert.Equal(0, h.Model.Column);
        }

        /// <summary>The strip's tiles as the view hands them over, each noting its ID when A presses it.</summary>
        private static (string Id, Action Press)[] Tiles(Harness h, params string[] ids) =>
            ids.Select(id => (id, (Action)(() => h.Pressed.Add("tile:" + id)))).ToArray();

        [Fact]
        public void ThePerformanceStripLiesBetweenTheButtonsAndTheMedia()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), WithMedia("Hades", 2), null);
            h.Model.BuildMedia();
            h.Model.ShowPerformance(Tiles(h, "preset", "battery", "plugged"));
            Assert.Equal(new[] { "preset", "battery", "plugged" }, h.Model.Performance);

            // Down from the buttons reaches the strip, ←/→ walk it, Down goes on to the media, Up comes back.
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.Performance, h.Model.Zone);
            Assert.Equal("gamepage.performance:preset", h.Model.FocusId);
            Assert.False(h.Model.Run(GamePageViewModel.Previous));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.True(h.Model.Run(GamePageViewModel.Next));
            Assert.False(h.Model.Run(GamePageViewModel.Next));
            Assert.Equal("plugged", h.Model.PerformanceTile);
            Assert.Equal(2, h.Model.Read(GamePageViewModel.PerformanceSelectedFeed));
            Assert.True(h.Model.Run(GamePageViewModel.Activate));
            Assert.Equal(new[] { "tile:plugged" }, h.Pressed);
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.Media, h.Model.Zone);
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Performance, h.Model.Zone);
            Assert.Equal("plugged", h.Model.PerformanceTile);
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);

            // Without media, Down from the strip goes to the description, and Up from there to the strip.
            h.Model.BuildMedia(empty: true);
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.About, h.Model.Zone);
            Assert.True(h.Model.Run(GamePageViewModel.Up));
            Assert.Equal(GamePageZone.Performance, h.Model.Zone);
        }

        [Fact]
        public void TheStripKeepsItsTileAndGoesAwayWithTheCursorOnIt()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);
            h.Model.ShowPerformance(Tiles(h, "preset", "battery", "plugged", "display"));
            h.Model.Run(GamePageViewModel.Down);
            h.Model.Run(GamePageViewModel.Next);
            h.Model.Run(GamePageViewModel.Next);
            Assert.Equal("plugged", h.Model.PerformanceTile);

            // The same tile after the list changed around it (a tile before it went): still picked.
            h.Model.ShowPerformance(Tiles(h, "preset", "plugged", "display"));
            Assert.Equal("plugged", h.Model.PerformanceTile);
            Assert.Equal(1, h.Model.PerformanceIndex);
            // The tile gone: the pick stays in range.
            h.Model.ShowPerformance(Tiles(h, "preset"));
            Assert.Equal("preset", h.Model.PerformanceTile);
            // No strip (a download in the buttons' place, the loading screen): the cursor goes back to the buttons, and
            // Down from them skips the row.
            h.Model.ShowPerformance(Array.Empty<(string, Action)>());
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);
            Assert.Null(h.Model.PerformanceTile);
            h.Model.Run(GamePageViewModel.Activate);
            Assert.Equal(new[] { GamePageViewModel.Primary }, h.Pressed);
            Assert.True(h.Model.Run(GamePageViewModel.Down));
            Assert.Equal(GamePageZone.About, h.Model.Zone);
        }

        [Fact]
        public void TheStripsChangesAreAnnouncedOnce()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);
            Assert.Equal(new[] { GamePageViewModel.PerformanceFeed }, Announced(h.Model, () => h.Model.ShowPerformance(Tiles(h, "preset", "battery"))));
            Assert.Empty(Announced(h.Model, () => h.Model.ShowPerformance(Tiles(h, "preset", "battery"))));
            Assert.Equal(new[] { GamePageViewModel.ZoneFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Down)));
            Assert.Equal(new[] { GamePageViewModel.PerformanceSelectedFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Next)));
        }

        [Fact]
        public void ClosingForgetsTheTitleButNotTheCursor()
        {
            var h = new Harness();
            var owned = Item("Celeste", GameSource.Epic);
            h.Model.Open(Entry("Celeste", new[] { Game("Celeste") }, new[] { owned }), Product("Celeste"), null);
            Assert.True(h.Model.IsOpen);
            Assert.True(h.Model.Run(GamePageViewModel.SelectCopy, 1));
            Assert.Same(owned, h.Model.VersionItem);

            h.Model.Close();
            Assert.False(h.Model.IsOpen);
            Assert.Null(h.Model.Entry);
            Assert.Null(h.Model.Product);
            Assert.Null(h.Model.LaunchGame);
            Assert.Null(h.Model.VersionItem);
            Assert.Null(h.Model.FocusId);
            Assert.Equal("", h.Model.Title);
        }

        [Fact]
        public void ARenamedTitleKeepsItsCopies()
        {
            var h = new Harness();
            var game = Game("Doom");
            h.Model.Open(Entry("Doom", new[] { game }), null, null);
            h.Model.Renamed(Entry("DOOM (1993)", new[] { game }));
            Assert.Equal("DOOM (1993)", h.Model.Title);
            Assert.Same(game, h.Model.LaunchGame);
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds announced while <paramref name="change"/> runs, in order.</summary>
        private static List<string> Announced(GamePageViewModel model, Action change)
        {
            var told = new List<string>();
            model.FeedChanged += told.Add;
            change();
            model.FeedChanged -= told.Add;
            return told;
        }

        private static StoreGame WithMedia(string title, int shots)
        {
            var product = Product(title);
            for (int i = 0; i < shots; i++) product.Screenshots.Add(new MetadataMedia($"{title}{i}.jpg", $"{title}{i}.big.jpg"));
            return product;
        }

        [Fact]
        public void OpeningAPageAnnouncesWhatItShowsOnce()
        {
            var h = new Harness();
            // Open rebuilds the copies inside it: still one notice per feed, after the page is consistent.
            var told = Announced(h.Model, () => h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null));
            Assert.Equal(new[] { GamePageViewModel.TitleFeed, GamePageViewModel.CopiesFeed, GamePageViewModel.MainButtonFeed, GamePageViewModel.ActionsFeed }, told);
            Assert.Equal(told.Distinct(), told);

            // Opening the same title again changes nothing that is shown.
            Assert.Empty(Announced(h.Model, () => h.Model.Open(Entry("Hades", new[] { h.Model.Copies[0].Game! }), null, null)));
        }

        [Fact]
        public void EachActionAnnouncesOnlyTheFeedsItChanged()
        {
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), WithMedia("Hades", 2), null);
            h.Model.BuildMedia();

            Assert.Equal(new[] { GamePageViewModel.ActionFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Next)));
            Assert.Equal(new[] { GamePageViewModel.ZoneFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Down)));
            Assert.Equal(new[] { GamePageViewModel.MediaSelectedFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Next)));
            Assert.Equal(new[] { GamePageViewModel.MediaSelectedFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.PreviousMedia)));
            // Nothing to do, nothing said.
            Assert.Empty(Announced(h.Model, () => h.Model.Run(GamePageViewModel.PreviousMedia)));
            Assert.Equal(new[] { GamePageViewModel.ZoneFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Up)));
            Assert.Equal(GamePageZone.Actions, h.Model.Zone);
            Assert.Empty(Announced(h.Model, () => h.Model.Run(GamePageViewModel.Up)));
            // Pressing a button is the view's to show: it changes no feed here.
            Assert.Empty(Announced(h.Model, () => h.Model.Run(GamePageViewModel.Options)));
            Assert.Empty(Announced(h.Model, () => h.Model.KeepColumnInRange()));
        }

        [Fact]
        public void TheMediaTheRenameAndClosingAreAnnounced()
        {
            var h = new Harness();
            var game = Game("Doom");
            h.Model.Open(Entry("Doom", new[] { game }), WithMedia("Doom", 3), null);
            h.Model.BuildMedia();
            h.Model.Run(GamePageViewModel.SelectMedia, 2);

            // Fewer shots: the list and, kept in range, the one picked.
            h.Model.Open(Entry("Doom", new[] { game }), WithMedia("Doom", 1), null);
            Assert.Equal(new[] { GamePageViewModel.MediaFeed, GamePageViewModel.MediaSelectedFeed }, Announced(h.Model, () => h.Model.BuildMedia()));
            Assert.Equal(new[] { GamePageViewModel.TitleFeed }, Announced(h.Model, () => h.Model.Renamed(Entry("DOOM (1993)", new[] { game }))));
            Assert.Equal(new[] { GamePageViewModel.TitleFeed }, Announced(h.Model, () => h.Model.Close()));
        }

        [Fact]
        public void NothingIsNotedWithoutAListener()
        {
            // With no listener a change notes nothing: a press costs what it did. Listening afterwards hears only what follows.
            var h = new Harness();
            h.Model.Open(Entry("Hades", new[] { Game("Hades") }), null, null);
            h.Model.Run(GamePageViewModel.Next);
            Assert.Equal(new[] { GamePageViewModel.ActionFeed }, Announced(h.Model, () => h.Model.Run(GamePageViewModel.Previous)));
        }
    }
}
