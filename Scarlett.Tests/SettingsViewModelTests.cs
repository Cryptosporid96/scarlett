using Scarlett.HostApi;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SettingsViewModelTests
    {
        // The built-in categories in each layout, as the shell registers them (ShellPage.RegisterSettingsCategories).
        private static readonly string[] Rail =
        {
            "home", "appearance", "connections", "performance", "inGame", "overlay", "quickResume", "sleep", "library",
            "storage", "accounts", "controller", "desktopControlsSettings", "system", "plugins", "updates",
        };
        private static readonly string[] Hub =
        {
            "home", "appearance", "connections", "quickResume", "sleep", "inGame", "overlay", "performance", "controller",
            "desktopControlsSettings", "library", "storage", "accounts", "system", "plugins", "updates",
        };

        private static readonly ContributionPoint<SettingsCategoryContribution<string>, bool> Categories = new(SettingsViewModel.PointId);

        private static string[] Ids(IEnumerable<Contribution<SettingsCategoryContribution<string>, bool>> categories) =>
            categories.Select(c => c.Id).ToArray();

        /// <summary>Holds no row anywhere: Settings opened at a category, or at the top.</summary>
        private static bool NoRows(int index, string row) => false;

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new SettingsViewModel();
            Assert.Equal(new[] { "settings.categories", "settings.category", "settings.layout" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(new[] { "settings.category.next", "settings.category.previous", "settings.category.select" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            // The categories' IDs: Settings opened at a place (Storage to free space, Controller on the Desktop map) and a
            // layout switch find their category by them.
            Assert.Equal(
                new[] { "home", "performance", "inGame", "overlay", "quickResume", "sleep", "library", "storage", "accounts",
                    "controller", "desktopControlsSettings", "system", "connections", "updates", "appearance", "plugins" },
                new[] { SettingsViewModel.HomeId, SettingsViewModel.PerformanceId, SettingsViewModel.InGameId, SettingsViewModel.OverlayId,
                    SettingsViewModel.QuickResumeId, SettingsViewModel.SleepId, SettingsViewModel.LibraryId, SettingsViewModel.StorageId,
                    SettingsViewModel.AccountsId, SettingsViewModel.ControllerId, SettingsViewModel.DesktopControlsId,
                    SettingsViewModel.SystemId, SettingsViewModel.ConnectionsId, SettingsViewModel.UpdatesId, SettingsViewModel.AppearanceId,
                    SettingsViewModel.PluginsId });
        }

        [Fact]
        public void TheRailGoesByTheOrderHintsAndTheHubByItsOwn()
        {
            var registry = new ContributionRegistry();
            void Add(string id, int rail, int? hub, Func<bool, bool>? visible = null) =>
                registry.Add(Categories, id, new SettingsCategoryContribution<string>(layout => id + (layout ? " tile" : " section")) { HubOrder = hub },
                    rail, visible);
            Add("system", 200, 100);
            Add("home", 0, 0);
            Add("example.tile", 150, 50, visible: hub => hub);
            Add("library", 100, 200);

            Assert.Equal(new[] { "home", "library", "system" }, Ids(SettingsViewModel.Order(registry, Categories, hub: false)));
            Assert.Equal(new[] { "home", "example.tile", "system", "library" }, Ids(SettingsViewModel.Order(registry, Categories, hub: true)));
            // Each is built for the layout asked for.
            Assert.Equal("example.tile tile", SettingsViewModel.Order(registry, Categories, hub: true)[1].Value.Build(true));
        }

        private static readonly ContributionPoint<SettingsRowGroup<string>, bool> RowGroups = new(SettingsViewModel.RowsPointId);

        [Fact]
        public void TheRowsPointsIdNeverChanges() => Assert.Equal("settings.rows", SettingsViewModel.RowsPointId);

        [Fact]
        public void ACategorysRowsAreItsGroupsOneAfterTheOtherByOrderHint()
        {
            var registry = new ContributionRegistry();
            void Add(string id, string category, int order, params string[] rows) =>
                registry.Add(RowGroups, id, new SettingsRowGroup<string>(category, _ => rows), order);
            Add("performance.graphics", "performance", 300, "AMD Radeon", "RSR");
            Add("home", "home", 0, "Look", "Theme");
            Add("performance.control", "performance", 0, "Performance control");
            Add("performance.power", "performance", 100, "Power", "On battery", "Plugged in");
            // A plugin's group between two of Scarlett's, and one with the same hint as the last: after it, as added later.
            Add("example.fan", "performance", 150, "Fan curve");
            Add("example.more", "performance", 300, "More");

            Assert.Equal(new[] { "Performance control", "Power", "On battery", "Plugged in", "Fan curve", "AMD Radeon", "RSR", "More" },
                SettingsViewModel.Rows(registry, RowGroups, "performance", hub: false));
            Assert.Equal(new[] { "Look", "Theme" }, SettingsViewModel.Rows(registry, RowGroups, "home", hub: true));
            // No group: no rows, and the view leaves the category out unless it has a page of its own.
            Assert.Empty(SettingsViewModel.Rows(registry, RowGroups, "controller", hub: false));
        }

        [Fact]
        public void AGroupShowsForTheLayoutAndIsBuiltForIt()
        {
            // A plugin's group that shows in the rail only, and one built differently for each layout.
            var registry = new ContributionRegistry();
            registry.Add(RowGroups, "quickResume", new SettingsRowGroup<string>("quickResume", hub => new[] { hub ? "Suspend (tile)" : "Suspend" }), 0);
            registry.Add(RowGroups, "example.railOnly", new SettingsRowGroup<string>("quickResume", _ => new[] { "Example", "Rail row" }), 100,
                visible: hub => !hub);
            registry.Add(RowGroups, "sleep", new SettingsRowGroup<string>("sleep", _ => new[] { "Enhanced sleep" }), 0);

            Assert.Equal(new[] { "Suspend", "Example", "Rail row" }, SettingsViewModel.Rows(registry, RowGroups, "quickResume", hub: false));
            Assert.Equal(new[] { "Suspend (tile)" }, SettingsViewModel.Rows(registry, RowGroups, "quickResume", hub: true));
            Assert.Equal(new[] { "Enhanced sleep" }, SettingsViewModel.Rows(registry, RowGroups, "sleep", hub: true));
            Assert.Equal(new[] { "Enhanced sleep" }, SettingsViewModel.Rows(registry, RowGroups, "sleep", hub: false));
        }

        [Fact]
        public void AGroupIsBuiltAgainEachTime()
        {
            // Rows that come and go with the device profile or power control follow a rebuild.
            var registry = new ContributionRegistry();
            bool livingRoom = false;
            registry.Add(RowGroups, "inGame", new SettingsRowGroup<string>("inGame",
                _ => livingRoom ? new[] { "Menu button", "In-game menu" } : new[] { "In-game menu" }), 0);

            Assert.Equal(new[] { "In-game menu" }, SettingsViewModel.Rows(registry, RowGroups, "inGame", hub: false));
            livingRoom = true;
            Assert.Equal(new[] { "Menu button", "In-game menu" }, SettingsViewModel.Rows(registry, RowGroups, "inGame", hub: false));
        }

        [Fact]
        public void AGroupThatFailsIsLeftOutAndTheOthersStay()
        {
            var registry = new ContributionRegistry();
            registry.Add(RowGroups, "system", new SettingsRowGroup<string>("system", _ => new[] { "Colors" }), 0);
            registry.Add(RowGroups, "example.broken", new SettingsRowGroup<string>("system", _ => throw new InvalidOperationException("no")), 50,
                owner: "example.plugin");
            registry.Add(RowGroups, "system.stickLighting", new SettingsRowGroup<string>("system", _ => new[] { "Stick lighting" }), 100);

            Assert.Equal(new[] { "Colors", "Stick lighting" }, SettingsViewModel.Rows(registry, RowGroups, "system", hub: false));
        }

        [Fact]
        public void AGroupOfATurnedOffPluginGoesWithIt()
        {
            var registry = new ContributionRegistry();
            registry.Add(RowGroups, "library", new SettingsRowGroup<string>("library", _ => new[] { "Sources" }), 0);
            registry.Add(RowGroups, "example.backlog", new SettingsRowGroup<string>("library", _ => new[] { "Backlog" }), 100, owner: "example.plugin");

            Assert.Equal(new[] { "Sources", "Backlog" }, SettingsViewModel.Rows(registry, RowGroups, "library", hub: false));
            registry.RemoveOwner("example.plugin");
            Assert.Equal(new[] { "Sources" }, SettingsViewModel.Rows(registry, RowGroups, "library", hub: false));
        }

        [Fact]
        public void WithoutAHubOrderACategoryGoesByItsOrderHintOnTheHubToo()
        {
            // A plugin's settings page gives one hint; equal hints keep the order they were added in.
            var registry = new ContributionRegistry();
            registry.Add(Categories, "home", new SettingsCategoryContribution<string>(_ => "") { HubOrder = 0 }, 0);
            registry.Add(Categories, "updates", new SettingsCategoryContribution<string>(_ => "") { HubOrder = 1200 }, 1100);
            registry.Add(Categories, "example.backlog", new SettingsCategoryContribution<string>(_ => ""), 1100, owner: "example.plugin");
            registry.Add(Categories, "example.other", new SettingsCategoryContribution<string>(_ => ""), 1000, owner: "example.other");

            Assert.Equal(new[] { "home", "example.other", "updates", "example.backlog" }, Ids(SettingsViewModel.Order(registry, Categories, hub: false)));
            Assert.Equal(new[] { "home", "example.other", "example.backlog", "updates" }, Ids(SettingsViewModel.Order(registry, Categories, hub: true)));
        }

        [Fact]
        public void BothLayoutsHaveTheSameCategories()
        {
            Assert.Equal("settings.category", SettingsViewModel.PointId);
            Assert.Equal(16, Rail.Length);
            Assert.Equal(16, Hub.Length);
            // Appearance is second in both, right after Home.
            Assert.Equal(SettingsViewModel.AppearanceId, Rail[1]);
            Assert.Equal(SettingsViewModel.AppearanceId, Hub[1]);
            Assert.Equal(Rail.OrderBy(id => id), Hub.OrderBy(id => id));
            // Sleep is a category of its own in both, right after Quick Resume.
            Assert.Equal(Array.IndexOf(Rail, SettingsViewModel.QuickResumeId) + 1, Array.IndexOf(Rail, SettingsViewModel.SleepId));
            Assert.Equal(Array.IndexOf(Hub, SettingsViewModel.QuickResumeId) + 1, Array.IndexOf(Hub, SettingsViewModel.SleepId));
        }

        [Fact]
        public void ItOpensAtTheTopWithNoPlaceAsked()
        {
            var model = new SettingsViewModel();
            Assert.Null(model.Selected);
            Assert.Null(model.FocusId);

            Assert.Equal(0, model.Open(hub: false, Rail, null, null, NoRows));
            Assert.Equal("home", model.Selected);
            Assert.Equal(0, model.SelectedIndex);
            Assert.Equal("settings.home", model.FocusId);
            Assert.Equal("rail", model.Read(SettingsViewModel.LayoutFeed));
            Assert.Equal(Rail, (IReadOnlyList<string>)model.Read(SettingsViewModel.CategoriesFeed)!);
            Assert.Equal("home", model.Read(SettingsViewModel.CategoryFeed));
        }

        [Fact]
        public void ItOpensAtTheCategoryAskedFor()
        {
            var model = new SettingsViewModel();
            Assert.Equal(Array.IndexOf(Hub, "storage"), model.Open(hub: true, Hub, "storage", null, NoRows));
            Assert.Equal("storage", model.Selected);
            Assert.True(model.Hub);
            Assert.Equal("hub", model.Read(SettingsViewModel.LayoutFeed));

            // One that isn't shown (nothing in it here): the top.
            Assert.Equal(0, model.Open(hub: false, Rail.Where(id => id != "sleep").ToArray(), "sleep", null, NoRows));
            Assert.Equal("home", model.Selected);
        }

        [Fact]
        public void ItOpensWhereTheRowAskedForIs()
        {
            // The other layout's place: the row's own category first, then any category holding it, then the ID alone.
            var rows = new Dictionary<string, string[]>
            {
                ["quickResume"] = new[] { "Position" },
                ["sleep"] = new[] { "Enhanced sleep", "Controller reconnect after sleep" },
                ["accounts"] = new[] { "SteamGridDB API key" },
                ["library"] = new[] { "LaunchBox metadata", "SteamGridDB API key" },
                ["system"] = new[] { "Language", "Restart in safe mode" },
                ["appearance"] = new[] { "Interface size", "Settings layout", "Menu layout", "Tile style" },
            };
            bool Holds(IReadOnlyList<string> shown, int index, string row) =>
                rows.TryGetValue(shown[index], out var labels) && labels.Contains(row);
            var model = new SettingsViewModel();

            Assert.Equal(Array.IndexOf(Hub, "sleep"), model.Open(hub: true, Hub, "sleep", "Enhanced sleep", (i, row) => Holds(Hub, i, row)));
            Assert.Equal("sleep", model.Selected);

            Assert.Equal(Array.IndexOf(Rail, "sleep"), model.Open(hub: false, Rail, "sleep", "Enhanced sleep", (i, row) => Holds(Rail, i, row)));
            // A place saved while Sleep's rows were in Quick Resume in the rail, or before Controller reconnect moved: Sleep.
            Assert.Equal(Array.IndexOf(Rail, "sleep"), model.Open(hub: false, Rail, "quickResume", "Enhanced sleep", (i, row) => Holds(Rail, i, row)));
            Assert.Equal(Array.IndexOf(Hub, "sleep"), model.Open(hub: true, Hub, "quickResume", "Controller reconnect after sleep", (i, row) => Holds(Hub, i, row)));
            // A label two categories have: the one asked for (Library's row that opens Accounts on the key, and the key's own).
            Assert.Equal(Array.IndexOf(Rail, "accounts"), model.Open(hub: false, Rail, "accounts", "SteamGridDB API key", (i, row) => Holds(Rail, i, row)));
            Assert.Equal(Array.IndexOf(Rail, "library"), model.Open(hub: false, Rail, "library", "SteamGridDB API key", (i, row) => Holds(Rail, i, row)));
            Assert.Equal(Array.IndexOf(Rail, "system"), model.Open(hub: false, Rail, "home", "Language", (i, row) => Holds(Rail, i, row)));
            // A row that moved to another category: the category holding it now.
            Assert.Equal(Array.IndexOf(Rail, "appearance"), model.Open(hub: false, Rail, "system", "Interface size", (i, row) => Holds(Rail, i, row)));
            Assert.Equal(Array.IndexOf(Hub, "appearance"), model.Open(hub: true, Hub, "home", "Tile style", (i, row) => Holds(Hub, i, row)));
            // A row no category holds: the category asked for.
            Assert.Equal(Array.IndexOf(Rail, "library"), model.Open(hub: false, Rail, "library", "Gone", (i, row) => Holds(Rail, i, row)));
        }

        [Fact]
        public void ARebuildKeepsTheCategoryOpenByItsId()
        {
            var model = new SettingsViewModel();
            model.Open(hub: false, Rail, "storage", null, NoRows);

            // A category before it became empty: Storage moves up a place, and stays open.
            var fewer = Rail.Where(id => id != "overlay").ToArray();
            var (index, kept) = model.Rebuilt(fewer);
            Assert.True(kept);
            Assert.Equal(Array.IndexOf(fewer, "storage"), index);
            Assert.Equal("storage", model.Selected);
            Assert.Equal(fewer, model.Categories);
        }

        [Fact]
        public void ARebuildWithoutTheCategoryOpensTheOneNowAtItsPlace()
        {
            var model = new SettingsViewModel();
            model.Open(hub: true, Hub, "sleep", null, NoRows);
            int place = model.SelectedIndex;

            // The Sleep rows stop applying (another device profile): the tile after it takes its place.
            var without = Hub.Where(id => id != "sleep").ToArray();
            var (index, kept) = model.Rebuilt(without);
            Assert.False(kept);
            Assert.Equal(place, index);
            Assert.Equal(without[place], model.Selected);

            // The last category gone: the one now last.
            model.Open(hub: false, Rail, "updates", null, NoRows);
            var shorter = Rail.Take(Rail.Length - 1).ToArray();
            (index, kept) = model.Rebuilt(shorter);
            Assert.False(kept);
            Assert.Equal(shorter.Length - 1, index);
            Assert.Equal("plugins", model.Selected);
        }

        [Fact]
        public void LbAndRbGoRoundFromTheEnds()
        {
            var moved = new List<int>();
            var model = new SettingsViewModel { Moved = moved.Add };
            model.Open(hub: false, Rail, null, null, NoRows);

            Assert.True(model.Run(SettingsViewModel.PreviousCategory));
            Assert.Equal("updates", model.Selected);
            Assert.True(model.Run(SettingsViewModel.NextCategory));
            Assert.Equal("home", model.Selected);
            Assert.True(model.Run(SettingsViewModel.NextCategory));
            Assert.Equal("appearance", model.Selected);
            Assert.Equal(new[] { Rail.Length - 1, 0, 1 }, moved);
        }

        [Fact]
        public void ACategoryIsPickedByItsId()
        {
            var moved = new List<int>();
            var model = new SettingsViewModel { Moved = moved.Add };
            model.Open(hub: true, Hub, null, null, NoRows);

            Assert.True(model.Run(SettingsViewModel.SelectCategory, "controller"));
            Assert.Equal("controller", model.Selected);
            Assert.Equal("settings.controller", model.FocusId);
            Assert.False(model.Run(SettingsViewModel.SelectCategory, "nowhere"));
            Assert.False(model.Run(SettingsViewModel.SelectCategory, 3));
            Assert.Equal("controller", model.Selected);
            Assert.Equal(new[] { Array.IndexOf(Hub, "controller") }, moved);
        }

        [Fact]
        public void TheViewSaysWhichCategoryItShows()
        {
            var model = new SettingsViewModel();
            model.Open(hub: false, Rail, null, null, NoRows);
            model.Show(Array.IndexOf(Rail, "accounts"));
            Assert.Equal("accounts", model.Selected);
            // A place outside the list changes nothing.
            model.Show(-1);
            model.Show(Rail.Length);
            Assert.Equal("accounts", model.Selected);
        }

        [Fact]
        public void WithNothingShownNothingMoves()
        {
            var moved = new List<int>();
            var model = new SettingsViewModel { Moved = moved.Add };
            Assert.Equal(0, model.Open(hub: false, Array.Empty<string>(), "home", null, NoRows));
            Assert.Null(model.Selected);
            Assert.False(model.Run(SettingsViewModel.NextCategory));
            Assert.False(model.Run(SettingsViewModel.PreviousCategory));
            Assert.Empty(moved);
        }
    }
}
