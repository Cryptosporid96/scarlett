using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GameMenuViewModelTests
    {
        private static SuspendedGame Frozen(string key, int minutesAgo) =>
            new() { Key = key, Name = key, At = new DateTime(2026, 12, 8, 12, 0, 0).AddMinutes(-minutesAgo) };

        private sealed class Harness
        {
            public readonly List<SuspendedGame> Suspended = new();
            public JsonObject? State;
            public bool Power = true;
            public readonly List<(string Id, object? Argument)> Pressed = new();
            public readonly GameMenuViewModel Model;

            public Harness(params SuspendedGame[] suspended)
            {
                Suspended.AddRange(suspended);
                Model = new GameMenuViewModel(() => Suspended, () => State, () => Power, (id, argument) => Pressed.Add((id, argument)));
            }
        }

        private static JsonObject PowerState(int watts, bool manual = false) => new()
        {
            ["src"] = "battery",
            ["watts"] = new JsonObject
            {
                ["default"] = new JsonObject { ["battery"] = watts },
                ["manual"] = new JsonObject { ["default"] = new JsonObject { ["battery"] = manual } },
            },
        };

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "gamemenu.actions", "gamemenu.apps", "gamemenu.context", "gamemenu.cursor", "gamemenu.game.sections", "gamemenu.open-now",
                    "gamemenu.power-mode", "gamemenu.recent", "gamemenu.switch-to", "gamemenu.tab", "gamemenu.tabs", "gamemenu.tiles" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "gamemenu.back-to-scarlett", "gamemenu.close", "gamemenu.close-game", "gamemenu.full-menu", "gamemenu.home", "gamemenu.open-now.running.select",
                    "gamemenu.power.next", "gamemenu.power.previous", "gamemenu.recent.start", "gamemenu.resume", "gamemenu.select",
                    "gamemenu.suspend", "gamemenu.switch-to.select", "gamemenu.tab.next", "gamemenu.tab.previous", "gamemenu.tab.select" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf", "fps", "desk", "hz" },
                new[] { GameMenuViewModel.PowerTile, GameMenuViewModel.BrightnessTile, GameMenuViewModel.VolumeTile,
                    GameMenuViewModel.OverlayTile, GameMenuViewModel.RsrTile, GameMenuViewModel.Fsr4Tile, GameMenuViewModel.FrameGenTile,
                    GameMenuViewModel.FrameLimitTile, GameMenuViewModel.DesktopControlsTile,
                    GameMenuViewModel.RefreshRateTile });
            Assert.Equal(new[] { "game", "achievements", "performance", "controller", "system" }, GameMenuEntries.Tabs.Select(e => e.Id));
            Assert.Equal(new[] { "header", "actions", "open", "recent", "apps", "empty" }, GameMenuEntries.Sections.Select(e => e.Id));
            Assert.Equal(new[] { "game", "home", "quick" },
                new[] { GameMenuViewModel.OverGameContext, GameMenuViewModel.OverHomeContext, GameMenuViewModel.QuickContext });
        }

        [Fact]
        public void QuickAccessHasEveryTabAndOpensOnTheGameTab()
        {
            var model = new Harness().Model;
            model.OpenQuick("steam:a", fullMenu: true);
            Assert.True(model.Quick);
            Assert.False(model.OverHome);
            Assert.Equal("quick", model.Read(GameMenuViewModel.ContextFeed));
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Achievements, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, model.Tabs);
            Assert.Equal(QuickMenu.Opening, model.Tab);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(0, model.TabIndex);
            // The cursor starts on the tab's first thing, Resume.
            Assert.Equal("gamemenu.game:0", model.FocusId);
        }

        [Fact]
        public void QuickAccessOpensOnTheGameTabOverAnAppToo()
        {
            var model = new Harness().Model;
            model.OpenQuick("", fullMenu: false);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(0, model.Cursor);
        }

        [Fact]
        public void ATabTheContextLeavesOutOpensOnItsFirstTab()
        {
            // A context without the Game tab (a theme's or a plugin's tabs, later) opens on its first.
            var noGame = new[] { MenuTab.Performance, MenuTab.Controller, MenuTab.System };
            Assert.Equal(MenuTab.Performance, GameMenuViewModel.TabToOpen(noGame, MenuTab.Game));
            Assert.Equal(MenuTab.System, GameMenuViewModel.TabToOpen(noGame, MenuTab.System));
            Assert.Equal(MenuTab.Game, GameMenuViewModel.TabToOpen(GameMenuEntries.TabsIn(GameMenuViewModel.OverHomeContext), ScarlettMenu.Opening(home: true)));
            Assert.Equal(MenuTab.Game, GameMenuViewModel.TabToOpen(GameMenuEntries.TabsIn(GameMenuViewModel.QuickContext), QuickMenu.Opening));
            // No tabs at all: nothing to pick from, so the asked one stays.
            Assert.Equal(MenuTab.Controller, GameMenuViewModel.TabToOpen(Array.Empty<MenuTab>(), MenuTab.Controller));
        }

        [Fact]
        public void QuickAccessOverALibraryGameHasEveryGameButtonAndSwitchTo()
        {
            var h = new Harness(Frozen("steam:a", 1), Frozen("steam:b", 5));
            var model = h.Model;
            model.OpenQuick("steam:a", fullMenu: true);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.suspend", "gamemenu.close-game" },
                (IReadOnlyList<string>)model.Read(GameMenuViewModel.ActionsFeed)!);
            Assert.Equal(new[] { "steam:b" }, ((List<SuspendedGame>)model.Read(GameMenuViewModel.SwitchToFeed)!).Select(g => g.Key));
            foreach (var id in new[] { GameMenuViewModel.Resume, GameMenuViewModel.Home, GameMenuViewModel.Suspend, GameMenuViewModel.CloseGame })
                Assert.True(model.Run(id));
            Assert.True(model.Run(GameMenuViewModel.SwitchTo, "steam:b"));
            Assert.True(model.Run(GameMenuViewModel.FullMenu));
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.suspend", "gamemenu.close-game", "gamemenu.switch-to.select", "gamemenu.full-menu" },
                h.Pressed.Select(p => p.Id));
        }

        [Fact]
        public void QuickAccessOverAnAppOffersNeitherSuspendNorCloseGame()
        {
            var h = new Harness(Frozen("steam:b", 5), Frozen("steam:c", 1));
            var model = h.Model;
            model.OpenQuick("", fullMenu: false);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home" }, (IReadOnlyList<string>)model.Read(GameMenuViewModel.ActionsFeed)!);
            Assert.False(model.Run(GameMenuViewModel.Suspend));
            Assert.False(model.Run(GameMenuViewModel.CloseGame));
            // Every suspended game can be switched to: none of them is in front.
            Assert.Equal(new[] { "steam:c", "steam:b" }, ((List<SuspendedGame>)model.Read(GameMenuViewModel.SwitchToFeed)!).Select(g => g.Key));
            Assert.True(model.Run(GameMenuViewModel.Resume));
            Assert.True(model.Run(GameMenuViewModel.SwitchTo, "steam:b"));
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.switch-to.select" }, h.Pressed.Select(p => p.Id));
        }

        [Fact]
        public void TheQuickMenuOffersTheFullMenuOnlyWhenAsked()
        {
            var h = new Harness();
            h.Model.OpenQuick("", fullMenu: false);
            Assert.False(h.Model.Run(GameMenuViewModel.FullMenu));
            Assert.Empty(h.Pressed);
            h.Model.Closed();
            Assert.False(h.Model.Quick);
            Assert.False(h.Model.OffersFullMenu);
        }

        [Fact]
        public void TheTriggersStepPowerOnQuickAccessCommandCenterTab()
        {
            var model = new Harness().Model;
            model.OpenQuick("steam:a", fullMenu: false);
            // It opens on the Game tab, which has no Power tile in Quick access.
            Assert.False(model.TriggersStepPower);
            Assert.True(model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance));
            Assert.True(model.TriggersStepPower);
            model.Run(GameMenuViewModel.NextTab);
            Assert.False(model.TriggersStepPower);
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Game);
            Assert.False(model.TriggersStepPower);
        }

        [Fact]
        public void OverHomeTheTriggersStepTheDefaultPowerOnCommandCenter()
        {
            var h = new Harness();
            h.Model.OpenOverHome(null);
            // It opens on the Game tab, which has only the lists over Home.
            Assert.False(h.Model.Run(GameMenuViewModel.PowerUp));
            Assert.True(h.Model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance));
            Assert.True(h.Model.TriggersStepPower);
            Assert.True(h.Model.Run(GameMenuViewModel.PowerDown));
            Assert.Equal(new[] { "gamemenu.power.previous" }, h.Pressed.Select(p => p.Id));
            h.Power = false;
            Assert.False(h.Model.TriggersStepPower);
        }

        [Fact]
        public void CommandCenterHasTheWidgetsTilesInItsOrder()
        {
            var model = new Harness().Model;
            var device = new GameMenuDevice(Power: true, LivingRoom: false, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true,
                FrameLimit: true, GamePreset: true, DesktopControls: true);
            // Every tile the card can have, the ones only added to its board last (it draws its board, PickBoard).
            // Game preset is not among them: it is the switch above the board (GameMenuEntries.ShowsPresetSwitch).
            // The touch keyboard's tile comes last: beside a game or app there is always something to type into.
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf", "fps", "desk", "hz", "res", "sharp", "draw", "charge", "ovpos", "winset", "keyboard" },
                model.PickTiles(device, GameMenuViewModel.QuickContext));
            // With the radios: Wi-Fi, Bluetooth and airplane mode before Windows Settings.
            Assert.Equal(new[] { "ovpos", "wifi", "bt", "plane", "winset", "keyboard" },
                model.PickTiles(device with { Wifi = true, Bluetooth = true }, GameMenuViewModel.QuickContext).TakeLast(6));
            // With a recording device and Windows' captures on: Microphone before it and Record after.
            Assert.Equal(new[] { "winset", "mic", "keyboard", "record" },
                model.PickTiles(device with { Microphone = true, Capture = true }, GameMenuViewModel.QuickContext).TakeLast(4));
            // The full menu's Game tab keeps its own.
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf" }, model.PickTiles(device));
        }

        [Fact]
        public void CommandCenterLeavesOutWhatDoesNotApply()
        {
            // No power control (a PC): no power tiles, but the frame rate limit stays where the driver has one.
            Assert.Equal(new[] { "vol", "ov", "fps", "desk", "hz", "res", "ovpos", "winset", "keyboard" }, GameMenuViewModel.TilesFor(
                new GameMenuDevice(Power: false, LivingRoom: false, Brightness: false, Rsr: false, Fsr4: false, FrameGen: false,
                    FrameLimit: true, GamePreset: true, DesktopControls: true, CpuBoost: true, FanMode: true), GameMenuViewModel.QuickContext));
            // No game in front, no frame rate limit in the driver, nothing for desktop controls.
            Assert.Equal(new[] { "power", "vol", "ov", "hz", "res", "draw", "charge", "ovpos", "winset", "keyboard" }, GameMenuViewModel.TilesFor(
                new GameMenuDevice(Power: true, LivingRoom: false, Brightness: false, Rsr: false, Fsr4: false, FrameGen: false), GameMenuViewModel.QuickContext));
        }

        [Fact]
        public void OverHomeCommandCenterHasNoTilesAboutWhatIsInFront()
        {
            var model = new Harness().Model;
            var device = new GameMenuDevice(Power: true, LivingRoom: false, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true,
                FrameLimit: true, GamePreset: true, DesktopControls: true);
            // No desktop controls: nothing is in front. The frame rate limit and the refresh rate stay.
            var all = new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf", "fps", "hz", "res", "sharp", "draw", "charge", "ovpos", "winset" };
            Assert.Equal(all, model.PickTiles(device, GameMenuViewModel.OverHomeContext));
            Assert.Equal(all, (IReadOnlyList<string>)model.Read(GameMenuViewModel.TilesFeed)!);
            // No frame rate limit in the driver: no fps tile. Without power control it stays where the driver has one.
            Assert.Equal(new[] { "power", "vol", "ov", "hz", "res", "draw", "charge", "ovpos", "winset" }, GameMenuViewModel.TilesFor(
                new GameMenuDevice(Power: true, LivingRoom: false, Brightness: false, Rsr: false, Fsr4: false, FrameGen: false), GameMenuViewModel.OverHomeContext));
            Assert.Equal(new[] { "vol", "ov", "fps", "hz", "res", "ovpos", "winset" }, GameMenuViewModel.TilesFor(
                new GameMenuDevice(Power: false, LivingRoom: true, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true, FrameLimit: true), GameMenuViewModel.OverHomeContext));
            Assert.Equal(new[] { "vol", "ov", "hz", "res", "ovpos", "winset" }, GameMenuViewModel.TilesFor(
                new GameMenuDevice(Power: false, LivingRoom: true, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true), GameMenuViewModel.OverHomeContext));
        }

        [Fact]
        public void InDesktopModeBackToScarlettTakesHomesPlace()
        {
            var model = new Harness().Model;
            model.OpenQuick("steam:a", fullMenu: false, desktop: true);
            Assert.True(model.Desktop);
            Assert.True(model.Where.Desktop);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.back-to-scarlett", "gamemenu.suspend", "gamemenu.close-game" },
                (IReadOnlyList<string>)model.Read(GameMenuViewModel.ActionsFeed)!);
            // Over a library app, and over a program outside the library (the bare desktop), the same place.
            model.OpenQuick("app:edge", fullMenu: false, app: true, desktop: true);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.back-to-scarlett", "gamemenu.close-game" }, model.Actions);
            model.OpenQuick("", fullMenu: false, desktop: true);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.back-to-scarlett" }, model.Actions);
            // The button does something there, and Home does nothing.
            Assert.True(model.Run(GameMenuViewModel.BackToScarlett));
            Assert.False(model.Run(GameMenuViewModel.Home));
        }

        [Fact]
        public void OutsideDesktopModeThereIsNoBackToScarlett()
        {
            var h = new Harness();
            var model = h.Model;
            model.OpenQuick("steam:a", fullMenu: true);
            Assert.False(model.Desktop);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.suspend", "gamemenu.close-game" }, model.Actions);
            Assert.False(model.Run(GameMenuViewModel.BackToScarlett));
            model.OpenOverGame("steam:a");
            Assert.DoesNotContain(GameMenuViewModel.BackToScarlett, model.Actions);
            model.OpenOverHome(null);
            Assert.Empty(model.Actions);
            Assert.DoesNotContain(h.Pressed, p => p.Id == GameMenuViewModel.BackToScarlett);
        }

        [Fact]
        public void DesktopModeIsForgottenWhenTheCardClosesOrOpensElsewhere()
        {
            var model = new Harness().Model;
            model.OpenQuick("steam:a", fullMenu: false, desktop: true);
            model.Closed();
            Assert.False(model.Desktop);
            model.OpenQuick("steam:a", fullMenu: false, desktop: true);
            model.OpenOverGame("steam:a");
            Assert.False(model.Desktop);
            Assert.Contains(GameMenuViewModel.Home, model.Actions);
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.False(model.Desktop);
        }

        [Fact]
        public void EntriesGoByTheirOrderHintsThenAsListed()
        {
            var entries = new[]
            {
                new GameMenuEntry<string, bool>("b", "b", 100),
                new GameMenuEntry<string, bool>("a", "a", 0, on => on),
                new GameMenuEntry<string, bool>("c", "c", 100),
                new GameMenuEntry<string, bool>("between", "between", 50),
            };
            Assert.Equal(new[] { "a", "between", "b", "c" }, GameMenuEntries.Pick(entries, true));
            Assert.Equal(new[] { "between", "b", "c" }, GameMenuEntries.Pick(entries, false));
            // The built-ins are a hundred apart, so something can go between any two. Entries that stand in for each other
            // (Home and, in desktop mode, Back to Scarlett) share a place, and so its hint.
            foreach (var hints in new[] { GameMenuEntries.Tabs.Select(e => e.Order), GameMenuEntries.Actions.Select(e => e.Order).Distinct(), GameMenuEntries.Tiles.Select(e => e.Order) })
                Assert.All(hints.Zip(hints.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 100));
        }

        [Fact]
        public void OverAGameEveryTabShowsAndItOpensOnTheGame()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            Assert.False(model.OverHome);
            Assert.Equal("game", model.Read(GameMenuViewModel.ContextFeed));
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Achievements, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, model.Tabs);
            Assert.Equal(MenuTab.Game, model.Read(GameMenuViewModel.TabFeed));
            Assert.Equal(0, model.TabIndex);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.suspend", "gamemenu.close-game" },
                (IReadOnlyList<string>)model.Read(GameMenuViewModel.ActionsFeed)!);
            Assert.Equal("gamemenu.game:0", model.FocusId);
        }

        [Fact]
        public void OverHomeTheCardHasEveryTabAndOpensOnTheGameTab()
        {
            var model = new Harness().Model;
            model.OpenOverHome(null);
            Assert.True(model.OverHome);
            Assert.False(model.Quick);
            Assert.True(model.Card);
            Assert.Equal("home", model.Read(GameMenuViewModel.ContextFeed));
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Performance, MenuTab.Controller, MenuTab.System }, model.Tabs);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(0, model.TabIndex);
            // The cursor on the tab's first thing: the first row of the first list that has one.
            Assert.Equal("gamemenu.game:0", model.FocusId);
            Assert.Empty((IReadOnlyList<string>)model.Read(GameMenuViewModel.ActionsFeed)!);
        }

        [Fact]
        public void OverHomeTheAskedTabIsHonoured()
        {
            var model = new Harness().Model;
            // The header's power button and the tour's System stop ask for System.
            model.OpenOverHome(MenuTab.System);
            Assert.Equal(MenuTab.System, model.Tab);
            model.OpenOverHome(MenuTab.Controller);
            Assert.Equal(MenuTab.Controller, model.Tab);
            model.OpenOverHome(MenuTab.Game);
            Assert.Equal(MenuTab.Game, model.Tab);
            // A tab the menu doesn't have: where it opens.
            model.OpenOverHome((MenuTab)99);
            Assert.Equal(MenuTab.Game, model.Tab);
        }

        [Fact]
        public void TheCardIsQuickAccessBesideAGameAndOverHomeOnly()
        {
            var model = new Harness().Model;
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.True(model.Card);
            model.OpenOverGame("steam:a");
            Assert.False(model.Card);
            model.OpenOverHome(null);
            Assert.True(model.Card);
            model.Closed();
            Assert.False(model.Card);
        }

        [Fact]
        public void TheTourPreviewIsTheMenuOverAGameOnTheGameTab()
        {
            var model = new Harness().Model;
            model.Preview("steam:a");
            Assert.False(model.OverHome);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(5, model.Tabs.Count);
        }

        [Fact]
        public void LbAndRbGoRoundTheEnds()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            Assert.True(model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal(MenuTab.System, model.Tab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Achievements, model.Tab);

            model.OpenOverHome(null);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Performance, model.Tab);
            Assert.True(model.Run(GameMenuViewModel.SelectTab, MenuTab.Game));
            Assert.True(model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal(MenuTab.System, model.Tab);
        }

        [Fact]
        public void ChangingTabPutsTheCursorOnTheFirstThing()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            model.ItemsBuilt(6);
            Assert.True(model.Run(GameMenuViewModel.Select, 4));
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(0, model.Cursor);

            model.ItemsBuilt(6);
            Assert.True(model.Run(GameMenuViewModel.Select, 3));
            Assert.True(model.Run(GameMenuViewModel.SelectTab, MenuTab.System));
            Assert.Equal(MenuTab.System, model.Tab);
            Assert.Equal(0, model.Cursor);
        }

        [Fact]
        public void SelectingATabTheMenuDoesNotHaveDoesNothing()
        {
            var model = new Harness().Model;
            model.OpenOverHome(MenuTab.Controller);
            Assert.False(model.Run(GameMenuViewModel.SelectTab, (MenuTab)99));
            Assert.False(model.Run(GameMenuViewModel.SelectTab, "system"));
            Assert.Equal(MenuTab.Controller, model.Tab);
        }

        [Fact]
        public void TheCursorStaysAcrossARebuildAndWithinItsEnds()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            model.ItemsBuilt(5);
            Assert.True(model.Run(GameMenuViewModel.Select, 3));
            model.ItemsBuilt(5);
            Assert.Equal(3, model.Read(GameMenuViewModel.CursorFeed));
            Assert.Equal("gamemenu.game:3", model.FocusId);

            // Fewer things after a rebuild: the cursor goes to the last.
            model.ItemsBuilt(2);
            Assert.Equal(1, model.Cursor);

            Assert.True(model.Run(GameMenuViewModel.Select, 0));
            Assert.False(model.Run(GameMenuViewModel.Select, -1));
            Assert.False(model.Run(GameMenuViewModel.Select, 2));
            Assert.False(model.Run(GameMenuViewModel.Select, "1"));
            Assert.Equal(0, model.Cursor);
        }

        [Fact]
        public void ATabWithNothingOnItKeepsTheCursorAtTheStart()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            model.ItemsBuilt(0);
            Assert.Equal(0, model.Cursor);
            Assert.False(model.Run(GameMenuViewModel.Select, 0));
        }

        [Fact]
        public void OpeningAgainStartsAtTheFirstThing()
        {
            var model = new Harness().Model;
            model.OpenOverGame("steam:a");
            model.ItemsBuilt(4);
            model.Run(GameMenuViewModel.Select, 2);
            model.Closed();
            model.OpenOverGame("steam:a");
            Assert.Equal(0, model.Cursor);
        }

        [Fact]
        public void TheGameTabsButtonsPressTheirIds()
        {
            var harness = new Harness();
            harness.Model.OpenOverGame("steam:a");
            foreach (var id in new[] { GameMenuViewModel.Resume, GameMenuViewModel.Home, GameMenuViewModel.Suspend, GameMenuViewModel.CloseGame })
                Assert.True(harness.Model.Run(id));
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.suspend", "gamemenu.close-game" },
                harness.Pressed.Select(p => p.Id));
        }

        [Fact]
        public void OverHomeTheGameButtonsDoNothingButASuspendedGameResumes()
        {
            var harness = new Harness(Frozen("steam:b", 1));
            harness.Model.OpenOverHome(null);
            foreach (var id in new[] { GameMenuViewModel.Resume, GameMenuViewModel.Home, GameMenuViewModel.Suspend, GameMenuViewModel.CloseGame })
                Assert.False(harness.Model.Run(id));
            Assert.Empty(harness.Pressed);
            // There is no Switch to shelf over Home, but a suspended row of the Resume list resumes its game the same way.
            Assert.Empty((List<SuspendedGame>)harness.Model.Read(GameMenuViewModel.SwitchToFeed)!);
            Assert.True(harness.Model.Run(GameMenuViewModel.SwitchTo, "steam:b"));
            Assert.False(harness.Model.Run(GameMenuViewModel.SwitchTo, ""));
            Assert.Equal(new[] { ("gamemenu.switch-to.select", (object?)"steam:b") }, harness.Pressed);
        }

        [Fact]
        public void CloseIsPressedOverAGameAndOverHome()
        {
            var harness = new Harness();
            harness.Model.OpenOverGame("steam:a");
            Assert.True(harness.Model.Run(GameMenuViewModel.Close));
            harness.Model.OpenOverHome(null);
            Assert.True(harness.Model.Run(GameMenuViewModel.Close));
            Assert.Equal(new[] { "gamemenu.close", "gamemenu.close" }, harness.Pressed.Select(p => p.Id));
        }

        [Fact]
        public void SwitchToPressesWithTheGamesKey()
        {
            var harness = new Harness();
            harness.Model.OpenOverGame("steam:a");
            Assert.True(harness.Model.Run(GameMenuViewModel.SwitchTo, "steam:b"));
            Assert.False(harness.Model.Run(GameMenuViewModel.SwitchTo, ""));
            Assert.False(harness.Model.Run(GameMenuViewModel.SwitchTo));
            Assert.Equal(new[] { ("gamemenu.switch-to.select", (object?)"steam:b") }, harness.Pressed);
        }

        [Fact]
        public void SwitchTargetsLeaveOutTheGameAndRepeatsLatestFirst()
        {
            var harness = new Harness(Frozen("steam:a", 1), Frozen("steam:b", 30), Frozen("steam:c", 5), Frozen("steam:b", 60));
            harness.Model.OpenOverGame("steam:a");
            var targets = (List<SuspendedGame>)harness.Model.Read(GameMenuViewModel.SwitchToFeed)!;
            Assert.Equal(new[] { "steam:c", "steam:b" }, targets.Select(g => g.Key));
            Assert.Equal(new[] { "steam:c", "steam:b" }, harness.Model.SwitchTargets("steam:a").Select(g => g.Key));
            Assert.Empty(new Harness().Model.SwitchTargets("steam:a"));
        }

        [Fact]
        public void TheQuickTilesFollowTheDevice()
        {
            var model = new Harness().Model;
            Assert.Empty((IReadOnlyList<string>)model.Read(GameMenuViewModel.TilesFeed)!);

            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf" },
                model.PickTiles(new GameMenuDevice(Power: true, LivingRoom: false, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true)));
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf" },
                model.PickTiles(new GameMenuDevice(Power: true, LivingRoom: false, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true), GameMenuViewModel.OverGameContext));
            Assert.Equal(new[] { "vol", "ov", "fsr4" },
                model.PickTiles(new GameMenuDevice(Power: false, LivingRoom: false, Brightness: false, Rsr: false, Fsr4: true, FrameGen: false,
                    FrameLimit: true, GamePreset: true, DesktopControls: true)));
            Assert.Equal(new[] { "vol", "ov", "fsr4" }, (IReadOnlyList<string>)model.Read(GameMenuViewModel.TilesFeed)!);
        }

        [Fact]
        public void ALivingRoomPcHasNoBrightnessOrDriverTiles()
        {
            var model = new Harness().Model;
            Assert.Equal(new[] { "power", "vol", "ov" },
                model.PickTiles(new GameMenuDevice(Power: true, LivingRoom: true, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true)));
        }

        [Fact]
        public void TriggersStepThePowerOnlyOnTheGameTabOverAGame()
        {
            var harness = new Harness();
            harness.Model.OpenOverGame("steam:a");
            Assert.True(harness.Model.TriggersStepPower);
            Assert.True(harness.Model.Run(GameMenuViewModel.PowerDown));
            Assert.True(harness.Model.Run(GameMenuViewModel.PowerUp));
            Assert.Equal(new[] { "gamemenu.power.previous", "gamemenu.power.next" }, harness.Pressed.Select(p => p.Id));

            harness.Model.Run(GameMenuViewModel.NextTab);
            Assert.False(harness.Model.Run(GameMenuViewModel.PowerUp));

            harness.Model.OpenOverHome(null);
            Assert.False(harness.Model.Run(GameMenuViewModel.PowerUp));

            harness.Power = false;
            harness.Model.OpenOverGame("steam:a");
            Assert.False(harness.Model.TriggersStepPower);
            Assert.False(harness.Model.Run(GameMenuViewModel.PowerDown));
            Assert.Equal(2, harness.Pressed.Count);
        }

        [Fact]
        public void ThePowerModeComesFromCommandCentersState()
        {
            var harness = new Harness();
            Assert.Null(harness.Model.Read(GameMenuViewModel.PowerModeFeed));

            harness.State = PowerState(17);
            Assert.Equal("perf", harness.Model.Read(GameMenuViewModel.PowerModeFeed));
            harness.State = PowerState(17, manual: true);
            Assert.Equal("manual", harness.Model.Read(GameMenuViewModel.PowerModeFeed));

            // Scarlett's power control turned off in Command Center: no mode of Scarlett's.
            harness.State = PowerState(25);
            harness.State["scarlett"] = false;
            Assert.Null(harness.Model.Read(GameMenuViewModel.PowerModeFeed));
        }

        [Fact]
        public void TheModeReadsPresetsWindowsAndManual()
        {
            Assert.Equal("silent", GameMenuState.MenuMode(PowerState(13)));
            Assert.Equal("turbo", GameMenuState.MenuMode(PowerState(25)));
            Assert.Equal("windows", GameMenuState.MenuMode(PowerState(0)));
            Assert.Equal("manual", GameMenuState.MenuMode(PowerState(20)));
            Assert.Equal(20, GameMenuState.MenuWatts(PowerState(20)));
            Assert.Equal("battery", GameMenuState.MenuSource(new JsonObject()));
        }

        [Fact]
        public void TheModeFollowsTheDevicesOwnLevels()
        {
            // A Legion Go's state names its levels' watts (Lenovo's 7 / 15 / 20 W): the modes are read against those.
            JsonObject Legion(int watts)
            {
                var st = PowerState(watts);
                st["levels"] = new JsonObject { ["silent"] = 7, ["perf"] = 15, ["turbo"] = 20 };
                return st;
            }
            Assert.Equal("silent", GameMenuState.MenuMode(Legion(7)));
            Assert.Equal("perf", GameMenuState.MenuMode(Legion(15)));
            Assert.Equal("turbo", GameMenuState.MenuMode(Legion(20)));
            Assert.Equal("manual", GameMenuState.MenuMode(Legion(13)));
            Assert.Equal("windows", GameMenuState.MenuMode(Legion(0)));
            Assert.Equal(15, GameMenuState.ModeWatts(Legion(7), "perf"));
            // Without them (an Ally's state): Scarlett's own 13 / 17 / 25 W.
            Assert.Equal(13, GameMenuState.ModeWatts(PowerState(7), "silent"));
            Assert.Equal(25, GameMenuState.ModeWatts(null, "turbo"));
            Assert.Equal(-1, GameMenuState.ModeWatts(Legion(7), "manual"));
        }

        [Fact]
        public void AGamesProfileWinsOverTheDefault()
        {
            var st = PowerState(13);
            st["src"] = "plugged";
            ((JsonObject)st["watts"]!)["default"]!["plugged"] = 13;
            ((JsonObject)st["watts"]!)["game"] = new JsonObject { ["battery"] = -1, ["plugged"] = 25 };
            Assert.True(GameMenuState.MenuPresetOn(st));
            Assert.Equal(25, GameMenuState.MenuWatts(st));
            Assert.Equal("turbo", GameMenuState.MenuMode(st));
        }

        [Fact]
        public void TheStateSaysWhetherGamePresetIsOn()
        {
            // Scarlett's state names it: that wins over the game's power limits (a preset can keep the normal ones).
            var st = PowerState(13);
            ((JsonObject)st["watts"]!)["game"] = new JsonObject { ["battery"] = -1, ["plugged"] = -1 };
            st["preset"] = new JsonObject { ["on"] = true };
            Assert.True(GameMenuState.MenuPresetOn(st));
            Assert.Equal(13, GameMenuState.MenuWatts(st));
            ((JsonObject)st["watts"]!)["game"] = new JsonObject { ["battery"] = 20, ["plugged"] = 20 };
            st["preset"] = new JsonObject { ["on"] = false };
            Assert.False(GameMenuState.MenuPresetOn(st));
            Assert.Equal(13, GameMenuState.MenuWatts(st));
        }

        [Fact]
        public void TheStateReadersAreTyped()
        {
            var st = new JsonObject { ["n"] = 4, ["d"] = 2.5, ["b"] = true, ["s"] = "x", ["o"] = new JsonObject() };
            Assert.Equal(4, GameMenuState.Num(st, "n"));
            Assert.Equal(2.5, GameMenuState.Num(st, "d"));
            Assert.Null(GameMenuState.Num(st, "s"));
            Assert.True(GameMenuState.Bool(st, "b"));
            Assert.Null(GameMenuState.Bool(st, "n"));
            Assert.Equal("x", GameMenuState.Str(st, "s"));
            Assert.NotNull(GameMenuState.Obj(st, "o"));
            Assert.Null(GameMenuState.Obj(null, "o"));

            var made = GameMenuState.Sub(st, "new");
            Assert.Same(made, st["new"]);
        }

        [Fact]
        public void LtAndRtStepThroughTheModesAndStopAtTheEnds()
        {
            Assert.Equal(new[] { "silent", "perf", "turbo", "manual" }, GameMenuState.QuickModes);
            Assert.Equal("perf", GameMenuState.NextQuickMode("silent", +1));
            Assert.Equal("turbo", GameMenuState.NextQuickMode("manual", -1));
            Assert.Null(GameMenuState.NextQuickMode("silent", -1));
            Assert.Null(GameMenuState.NextQuickMode("manual", +1));
            Assert.Equal("silent", GameMenuState.NextQuickMode("windows", +1));
            Assert.Equal("silent", GameMenuState.NextQuickMode("windows", -1));
        }

        // ── Quick access's Resume and Recent lists ─────────────────────

        private static readonly DateTime Noon = new(2026, 12, 8, 12, 0, 0);

        private static QuickRow Running(string key, string name, bool app = false) =>
            new(key, name, app ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.Running, null);

        private static QuickRow Played(string key, int hoursAgo, bool app = false) =>
            new(key, key, app ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.None, Noon.AddHours(-hoursAgo));

        [Fact]
        public void OpenNowListsRunningByNameThenSuspendedLatestFirstWithoutTheOneInFront()
        {
            var running = new[] { Running("steam:front", "Front"), Running("app:zed", "Zed", app: true), Running("steam:alpha", "Alpha"), Running("steam:alpha", "Alpha") };
            var suspended = new[] { Frozen("steam:old", 60), Frozen("steam:new", 5), Frozen("steam:front", 1) };
            var rows = GameMenuViewModel.OpenNow(running, suspended, "steam:front");
            Assert.Equal(new[] { "steam:alpha", "app:zed", "steam:new", "steam:old" }, rows.Select(r => r.Id));
            Assert.Equal(new[] { QuickRowState.Running, QuickRowState.Running, QuickRowState.Suspended, QuickRowState.Suspended }, rows.Select(r => r.State));
            // Apps are listed, as apps.
            Assert.Equal(QuickRowKind.App, rows[1].Kind);
            // A suspended row carries when it was suspended.
            Assert.Equal(Frozen("steam:new", 5).At, rows[2].At);
        }

        [Fact]
        public void OpenNowShowsAGameBothRunningAndSuspendedOnceAsSuspended()
        {
            var rows = GameMenuViewModel.OpenNow(new[] { Running("steam:b", "B") }, new[] { Frozen("steam:b", 3) }, "");
            var row = Assert.Single(rows);
            Assert.Equal(QuickRowState.Suspended, row.State);
        }

        [Fact]
        public void OverAProgramOutsideTheLibraryEverythingOpenIsListed()
        {
            var rows = GameMenuViewModel.OpenNow(new[] { Running("steam:a", "A") }, new[] { Frozen("steam:b", 3) }, "");
            Assert.Equal(new[] { "steam:a", "steam:b" }, rows.Select(r => r.Id));
        }

        [Fact]
        public void RecentIsNewestFirstAndLeavesOutWhatIsOpenHiddenOrInFront()
        {
            var played = new[]
            {
                Played("steam:a", 1), Played("steam:front", 0), Played("app:b", 2, app: true), Played("steam:open", 3),
                Played("steam:hidden", 4), Played("steam:c", 5), new QuickRow("steam:never", "Never", QuickRowKind.Game, QuickRowState.None, null),
            };
            var rows = GameMenuViewModel.Recent(played, key => key == "steam:hidden", new[] { "steam:open", "steam:front" }, "steam:front");
            Assert.Equal(new[] { "steam:a", "app:b", "steam:c" }, rows.Select(r => r.Id));
            Assert.All(rows, r => Assert.Equal(QuickRowState.None, r.State));
            Assert.Equal(QuickRowKind.App, rows[1].Kind);
        }

        [Fact]
        public void RecentStopsAtItsCap()
        {
            var played = Enumerable.Range(0, GameMenuViewModel.RecentCap + 3).Select(i => Played("steam:" + i, i)).ToList();
            var rows = GameMenuViewModel.Recent(played, _ => false, Array.Empty<string>(), "");
            Assert.Equal(GameMenuViewModel.RecentCap, rows.Count);
            Assert.Equal(Enumerable.Range(0, GameMenuViewModel.RecentCap).Select(i => "steam:" + i), rows.Select(r => r.Id));
            Assert.Equal(2, GameMenuViewModel.Recent(played, _ => false, Array.Empty<string>(), "", cap: 2).Count);
        }

        [Fact]
        public void TheFeedsKeepOpenGamesOutOfRecentInQuickAccessOnly()
        {
            var suspended = new List<SuspendedGame> { Frozen("steam:frozen", 10) };
            var running = new List<QuickRow> { Running("steam:running", "Running"), Running("app:open", "Open", app: true) };
            var played = new List<QuickRow> { Played("steam:running", 1), Played("steam:frozen", 2), Played("app:open", 3, app: true), Played("steam:front", 4), Played("steam:idle", 5) };
            var model = new GameMenuViewModel(() => suspended, () => null, () => true, (_, _) => { }, () => running, () => played, _ => false);
            model.OpenQuick("steam:front", fullMenu: false);
            Assert.Equal(new[] { "app:open", "steam:running", "steam:frozen" }, ((List<QuickRow>)model.Read(GameMenuViewModel.OpenNowFeed)!).Select(r => r.Id));
            Assert.Equal(new[] { "steam:idle" }, ((List<QuickRow>)model.Read(GameMenuViewModel.RecentFeed)!).Select(r => r.Id));
            Assert.Equal(new[] { "header", "actions", "open", "recent", "apps" }, (IReadOnlyList<string>)model.Read(GameMenuViewModel.SectionsFeed)!);
            // Over a game (the full menu) there are no such lists or sections.
            model.OpenOverGame("steam:front");
            Assert.Empty((List<QuickRow>)model.Read(GameMenuViewModel.OpenNowFeed)!);
            Assert.Empty((List<QuickRow>)model.Read(GameMenuViewModel.RecentFeed)!);
            Assert.Empty((IReadOnlyList<string>)model.Read(GameMenuViewModel.SectionsFeed)!);
        }

        [Fact]
        public void AppsHaveTheirOwnRowAndStayOutOfRecent()
        {
            var suspended = new List<SuspendedGame>();
            var running = new List<QuickRow> { Running("app:open", "Open", app: true) };
            var played = new List<QuickRow>
            {
                Played("steam:late", 1), Played("app:late", 2, app: true), Played("app:open", 3, app: true), Played("steam:early", 4),
                Played("app:early", 5, app: true), Played("app:front", 6, app: true), Played("app:hidden", 7, app: true),
            };
            var model = new GameMenuViewModel(() => suspended, () => null, () => true, (_, _) => { }, () => running, () => played, key => key == "app:hidden");
            model.OpenQuick("app:front", fullMenu: false, app: true);
            // Recent is the games; the Apps row is the apps used lately, the latest first, without the open one, the one
            // in front and the hidden one.
            Assert.Equal(new[] { "steam:late", "steam:early" }, ((List<QuickRow>)model.Read(GameMenuViewModel.RecentFeed)!).Select(r => r.Id));
            Assert.Equal(new[] { "app:late", "app:early" }, ((List<QuickRow>)model.Read(GameMenuViewModel.AppsFeed)!).Select(r => r.Id));
            Assert.All(model.AppRows(), r => Assert.Equal(QuickRowKind.App, r.Kind));
            // No more than the row's cap.
            for (int i = 0; i < 20; i++) played.Add(Played($"app:more{i}", 100 + i, app: true));
            Assert.Equal(GameMenuViewModel.AppsCap, model.AppRows().Count);
            // Over a game (the full menu) there is no such row.
            model.OpenOverGame("steam:late");
            Assert.Empty((List<QuickRow>)model.Read(GameMenuViewModel.AppsFeed)!);
        }

        [Fact]
        public void TheListsAtOnceAreTheListsOneByOneWithTheLibraryReadOnce()
        {
            var suspended = new List<SuspendedGame> { Frozen("steam:frozen", 10) };
            var running = new List<QuickRow> { Running("steam:running", "Running"), Running("app:open", "Open", app: true) };
            var played = new List<QuickRow>
            {
                Played("steam:running", 1), Played("steam:frozen", 2), Played("app:open", 3, app: true), Played("steam:front", 4),
                Played("steam:idle", 5), Played("app:late", 6, app: true), Played("steam:hidden", 7), Played("app:early", 8, app: true),
            };
            int reads = 0;
            var model = new GameMenuViewModel(() => suspended, () => null, () => true, (_, _) => { }, () => running,
                () => { reads++; return played; }, key => key == "steam:hidden");
            foreach (var open in new Action[] { () => model.OpenOverHome(null), () => model.OpenQuick("steam:front", fullMenu: false) })
            {
                open();
                var openRows = model.OpenNowRows();
                var recent = model.RecentRows(openRows);
                var apps = model.AppRows(openRows);
                reads = 0;
                var lists = model.Lists();
                Assert.Equal(1, reads);
                Assert.Equal(openRows, lists.Open);
                Assert.Equal(recent, lists.Recent);
                Assert.Equal(apps, lists.Apps);
            }
        }

        [Fact]
        public void OverHomeTheGameTabIsTheListsWithEverythingOpen()
        {
            var suspended = new List<SuspendedGame> { Frozen("steam:frozen", 10) };
            var running = new List<QuickRow> { Running("steam:running", "Running"), Running("app:open", "Open", app: true) };
            var played = new List<QuickRow> { Played("steam:running", 1), Played("steam:frozen", 2), Played("steam:front", 4), Played("steam:idle", 5) };
            var model = new GameMenuViewModel(() => suspended, () => null, () => true, (_, _) => { }, () => running, () => played, _ => false);
            model.OpenOverHome(null);
            // No header and no actions: nothing is in front. Nothing left out of the Resume list either.
            Assert.Equal(new[] { "open", "recent", "apps" }, (IReadOnlyList<string>)model.Read(GameMenuViewModel.SectionsFeed)!);
            Assert.Equal(new[] { "app:open", "steam:running", "steam:frozen" }, ((List<QuickRow>)model.Read(GameMenuViewModel.OpenNowFeed)!).Select(r => r.Id));
            Assert.Equal(new[] { "steam:front", "steam:idle" }, ((List<QuickRow>)model.Read(GameMenuViewModel.RecentFeed)!).Select(r => r.Id));
            Assert.False(model.ListsEmpty);
        }

        [Fact]
        public void OverHomeTheEmptyLineShowsOnlyWhileEveryListIsEmpty()
        {
            var suspended = new List<SuspendedGame>();
            var running = new List<QuickRow>();
            var played = new List<QuickRow>();
            var model = new GameMenuViewModel(() => suspended, () => null, () => true, (_, _) => { }, () => running, () => played, _ => false);
            model.OpenOverHome(null);
            Assert.True(model.ListsEmpty);
            Assert.Equal(new[] { "open", "recent", "apps", "empty" }, (IReadOnlyList<string>)model.Read(GameMenuViewModel.SectionsFeed)!);
            // Something played once: the Recent list has it, and the line goes.
            played.Add(Played("steam:idle", 5));
            Assert.Equal(new[] { "open", "recent", "apps" }, model.Sections);
            played.Clear();
            // An app used once: the Apps row has it, and the line stays away.
            played.Add(Played("app:used", 6, app: true));
            Assert.False(model.ListsEmpty);
            Assert.Equal(new[] { "open", "recent", "apps" }, model.Sections);
            played.Clear();
            running.Add(Running("steam:running", "Running"));
            Assert.Equal(new[] { "open", "recent", "apps" }, model.Sections);
            // Beside a game the tab has its header and actions: never the line, even with both lists empty.
            running.Clear();
            model.OpenQuick("steam:front", fullMenu: false);
            Assert.Equal(new[] { "header", "actions", "open", "recent", "apps" }, model.Sections);
        }

        [Fact]
        public void QuickAccessOverALibraryAppOffersCloseButNotSuspend()
        {
            var h = new Harness();
            h.Model.OpenQuick("app:a", fullMenu: false, app: true);
            Assert.Equal(new[] { "gamemenu.resume", "gamemenu.home", "gamemenu.close-game" }, (IReadOnlyList<string>)h.Model.Read(GameMenuViewModel.ActionsFeed)!);
            Assert.False(h.Model.Run(GameMenuViewModel.Suspend));
            Assert.True(h.Model.Run(GameMenuViewModel.CloseGame));
            Assert.Equal(new[] { "gamemenu.close-game" }, h.Pressed.Select(p => p.Id));
        }

        [Fact]
        public void OverHomeTheListsRowsWorkWithNothingInFront()
        {
            var h = new Harness();
            h.Model.OpenOverHome(null);
            Assert.True(h.Model.Run(GameMenuViewModel.SwitchToRunning, "steam:b"));
            Assert.True(h.Model.Run(GameMenuViewModel.StartRecent, "app:c"));
            Assert.False(h.Model.Run(GameMenuViewModel.SwitchToRunning, ""));
            Assert.False(h.Model.Run(GameMenuViewModel.StartRecent));
            Assert.Equal(new[] { ("gamemenu.open-now.running.select", (object?)"steam:b"), ("gamemenu.recent.start", (object?)"app:c") }, h.Pressed);
        }

        [Fact]
        public void SwitchingToARunningOneAndStartingARecentOneAreTheCardsOnly()
        {
            var h = new Harness();
            h.Model.OpenOverGame("steam:a");
            Assert.False(h.Model.Run(GameMenuViewModel.SwitchToRunning, "steam:b"));
            Assert.False(h.Model.Run(GameMenuViewModel.StartRecent, "steam:b"));
            h.Model.OpenQuick("steam:a", fullMenu: false);
            Assert.True(h.Model.Run(GameMenuViewModel.SwitchToRunning, "steam:b"));
            Assert.True(h.Model.Run(GameMenuViewModel.StartRecent, "app:c"));
            // Not the one in front, and not without a key.
            Assert.False(h.Model.Run(GameMenuViewModel.SwitchToRunning, "steam:a"));
            Assert.False(h.Model.Run(GameMenuViewModel.StartRecent, ""));
            Assert.False(h.Model.Run(GameMenuViewModel.StartRecent));
            Assert.Equal(new[] { ("gamemenu.open-now.running.select", (object?)"steam:b"), ("gamemenu.recent.start", (object?)"app:c") }, h.Pressed);
        }

        [Fact]
        public void TheRowsEntriesAreTheFirstOfEachKeyAndNoOthers()
        {
            // Games before apps, as the card reads them: a key in both is the game's, as the dictionary of all of them had it.
            var library = new[] { ("steam:a", "game a"), ("steam:b", "game b"), ("app:c", "app c"), ("steam:a", "app with a game's key"), ("app:d", "app d") };
            var found = GameMenuViewModel.EntriesFor(library, e => e.Item1, new[] { "steam:a", "app:c", "steam:missing", "steam:a" });
            Assert.Equal(2, found.Count);
            Assert.Equal("game a", found["steam:a"].Item2);
            Assert.Equal("app c", found["app:c"].Item2);
            Assert.False(found.ContainsKey("steam:b"));
            Assert.False(found.ContainsKey("steam:missing"));
        }

        [Fact]
        public void TheRowsEntriesStopReadingOnceEveryOneIsFound()
        {
            int read = 0;
            IEnumerable<string> Library()
            {
                foreach (var key in new[] { "steam:a", "steam:b", "steam:c", "steam:d" }) { read++; yield return key; }
            }
            var found = GameMenuViewModel.EntriesFor(Library(), k => k, new[] { "steam:b", "steam:a" });
            Assert.Equal(2, found.Count);
            Assert.Equal(2, read);
            Assert.Empty(GameMenuViewModel.EntriesFor(Library(), k => k, Array.Empty<string>()));
        }

        [Fact]
        public void PluginTabsFollowTheBuiltInOnesAndTheBumpersGoRoundThemAll()
        {
            var plugin = new List<string> { "example.timer/session", "example.notes/notes" };
            var model = new GameMenuViewModel(() => Array.Empty<SuspendedGame>(), () => null, () => true, (_, _) => { },
                pluginTabs: _ => plugin.ToList());
            model.OpenOverGame("steam:a");
            Assert.Equal(7, model.StripCount); // Game, Achievements, Performance, Controller, System and the two plugin tabs
            Assert.True(model.Run(GameMenuViewModel.SelectTab, MenuTab.System));
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Plugin, model.Tab);
            Assert.Equal("example.timer/session", model.PluginTab);
            Assert.Equal(5, model.TabIndex);
            Assert.True(model.IsShowing(5));
            Assert.Equal("gamemenu.plugin.example.timer/session:0", model.FocusId);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal("example.notes/notes", model.PluginTab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Null(model.PluginTab);
            Assert.True(model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal("example.notes/notes", model.PluginTab);
            // By key, and a built-in one after it.
            Assert.True(model.Run(GameMenuViewModel.SelectTab, "example.timer/session"));
            Assert.Equal(5, model.TabIndex);
            Assert.False(model.Run(GameMenuViewModel.SelectTab, "example.other/tab"));
            Assert.False(model.Run(GameMenuViewModel.SelectTab, MenuTab.Plugin));
            Assert.True(model.Run(GameMenuViewModel.SelectTab, MenuTab.Controller));
            Assert.Null(model.PluginTab);
        }

        [Fact]
        public void APluginTabThatGoesWhileShowingGivesWayToTheLastBuiltInTab()
        {
            var plugin = new List<string> { "example.timer/session" };
            var model = new GameMenuViewModel(() => Array.Empty<SuspendedGame>(), () => null, () => true, (_, _) => { },
                pluginTabs: _ => plugin.ToList());
            model.OpenOverHome(null);
            Assert.True(model.Run(GameMenuViewModel.SelectTab, "example.timer/session"));
            Assert.False(model.RefreshPluginTabs()); // nothing changed
            plugin.Clear();
            Assert.True(model.RefreshPluginTabs());
            Assert.Equal(MenuTab.System, model.Tab);
            Assert.Null(model.PluginTab);
            Assert.Equal(4, model.StripCount);
        }

        private static GameMenuViewModel Arranged(List<string> plugins, QuickTabArrangement arrangement) =>
            new(() => Array.Empty<SuspendedGame>(), () => null, () => true, (_, _) => { },
                pluginTabs: _ => plugins.ToList(), arrangement: () => arrangement);

        [Fact]
        public void TheBumpersWalkThePlayersOrderWithPluginTabsAmongTheBuiltInOnes()
        {
            var plugins = new List<string> { "example.timer/session", "example.notes/notes" };
            var model = Arranged(plugins, new QuickTabArrangement(
                new[] { "example.timer/session", "game", "system", "performance" }, new[] { "controller" }));
            model.OpenOverGame("steam:a");
            // Achievements wasn't saved: it goes after Game, as by default. Controller is hidden; the new plugin tab is last.
            Assert.Equal(new[] { "example.timer/session", "game", "achievements", "system", "performance", "example.notes/notes" }, model.Strip);
            Assert.Equal(new[] { MenuTab.Game, MenuTab.Achievements, MenuTab.System, MenuTab.Performance }, model.Tabs);
            Assert.Equal(new[] { "example.timer/session", "example.notes/notes" }, model.PluginTabs);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(1, model.TabIndex);
            Assert.True(model.IsShowing(1));

            Assert.True(model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal("example.timer/session", model.PluginTab);
            Assert.Equal(0, model.TabIndex);
            Assert.True(model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal("example.notes/notes", model.PluginTab);
            Assert.Equal(5, model.TabIndex);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Achievements, model.Tab);
            Assert.Null(model.PluginTab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.System, model.Tab);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal(MenuTab.Performance, model.Tab);
            Assert.Equal(4, model.TabIndex);
            Assert.True(model.Run(GameMenuViewModel.NextTab));
            Assert.Equal("example.notes/notes", model.PluginTab);
            // A hidden tab can't be selected.
            Assert.False(model.Run(GameMenuViewModel.SelectTab, MenuTab.Controller));
        }

        [Fact]
        public void AHiddenTabIsntOpenedOnTheStripsFirstIsInstead()
        {
            var model = Arranged(new List<string>(), new QuickTabArrangement(null, new[] { "controller" }));
            model.OpenOverHome(MenuTab.Controller);
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(new[] { "game", "performance", "system" }, model.Strip);
            // By key: the asked one when the strip has it, else the strip's first, a plugin tab's too.
            Assert.Equal("example.timer/session", GameMenuViewModel.TabToOpen(new[] { "example.timer/session", "performance" }, "controller"));
            Assert.Equal("performance", GameMenuViewModel.TabToOpen(new[] { "example.timer/session", "performance" }, "performance"));
            Assert.Equal("game", GameMenuViewModel.TabToOpen(Array.Empty<string>(), "game"));
            // A plugin tab first in the order: the menu still opens on the Game tab it asks for.
            var first = Arranged(new List<string> { "example.timer/session" }, new QuickTabArrangement(new[] { "example.timer/session", "game" }, null));
            first.OpenQuick("steam:a", fullMenu: true);
            Assert.Equal(MenuTab.Game, first.Tab);
            Assert.Equal(1, first.TabIndex);
        }

        [Fact]
        public void APluginTabThatGoesWhileShowingGivesWayToTheTabBeforeIt()
        {
            var plugins = new List<string> { "example.timer/session", "example.notes/notes" };
            var model = Arranged(plugins, new QuickTabArrangement(
                new[] { "game", "example.timer/session", "performance", "example.notes/notes", "controller", "system" }, null));
            model.OpenOverHome(null);
            Assert.True(model.Run(GameMenuViewModel.SelectTab, "example.notes/notes"));
            Assert.Equal(3, model.TabIndex);
            plugins.Remove("example.notes/notes");
            Assert.True(model.RefreshPluginTabs());
            Assert.Equal(MenuTab.Performance, model.Tab);
            Assert.Null(model.PluginTab);
            Assert.True(model.Run(GameMenuViewModel.SelectTab, "example.timer/session"));
            plugins.Clear();
            Assert.True(model.RefreshPluginTabs());
            Assert.Equal(MenuTab.Game, model.Tab);
            Assert.Equal(new[] { "game", "performance", "controller", "system" }, model.Strip);
            // Back again: in its saved place.
            plugins.Add("example.notes/notes");
            Assert.True(model.RefreshPluginTabs());
            Assert.Equal(new[] { "game", "performance", "example.notes/notes", "controller", "system" }, model.Strip);
            Assert.Equal(MenuTab.Game, model.Tab);
        }

        [Fact]
        public void WithoutPluginsTheStripIsTheBuiltInTabs()
        {
            var h = new Harness();
            h.Model.OpenOverGame("steam:a");
            Assert.Empty(h.Model.PluginTabs);
            Assert.Equal(h.Model.Tabs.Count, h.Model.StripCount);
            Assert.Equal("gamemenu.game:0", h.Model.FocusId);
            Assert.True(h.Model.Run(GameMenuViewModel.PreviousTab));
            Assert.Equal(MenuTab.System, h.Model.Tab);
        }
    }
}
