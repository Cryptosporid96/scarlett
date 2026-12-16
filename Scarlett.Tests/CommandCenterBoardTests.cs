using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class CommandCenterBoardTests
    {
        private static readonly GameMenuDevice Ally = new(Power: true, LivingRoom: false, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true,
            FrameLimit: true, GamePreset: true, DesktopControls: true, CpuBoost: true, FanMode: true, Wifi: true, Bluetooth: true);

        private static BoardTile N(string id) => new(id, TileSize.Normal);
        private static BoardTile W(string id) => new(id, TileSize.Wide);
        private static string[] Ids(IEnumerable<BoardTile> tiles) => tiles.Select(t => t.Id).ToArray();

        private static GameMenuViewModel Model() =>
            new(() => Array.Empty<SuspendedGame>(), () => null, () => true, (_, _) => { });

        [Fact]
        public void TheDefaultBoardHasEachSettingOnceWithPowerWide()
        {
            var board = CommandCenterBoard.Default;
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "fps", "hz", "rsr", "fsr4", "afmf", "lossless", "wifi", "bt", "desk" }, Ids(board));
            Assert.Equal(board.Count, board.Select(t => t.Id).Distinct().Count());
            // Power and Lossless Scaling wide, each a row of its own; the rest one column each.
            Assert.Equal(new[] { "power", "lossless" }, Ids(board.Where(t => t.Wide)));
            // Every tile on it is one the catalogue has, and none of the tiles only added later.
            Assert.All(board, t => Assert.NotNull(CommandCenterBoard.Find(t.Id)));
            Assert.DoesNotContain("res", Ids(board));
            Assert.DoesNotContain("plane", Ids(board));
            Assert.DoesNotContain("winset", Ids(board));
        }

        [Fact]
        public void TheCatalogueSaysWhichTilesAreSliders()
        {
            var sliders = GameMenuEntries.Tiles.Where(e => e.Value.Slider).Select(e => e.Id);
            Assert.Equal(new[] { "bright", "vol", "sharp" }, sliders);
            Assert.Equal(TileSize.Wide, CommandCenterBoard.Find("power")!.Size);
            Assert.Equal(TileSize.Wide, CommandCenterBoard.Find("lossless")!.Size);
            Assert.Null(CommandCenterBoard.Find("gone"));
            // The new tiles come after the old ones, a hundred apart, and never show on the full menu's Game tab.
            Assert.Equal(new[] { 1100, 1200, 1300, 1400, 1500, 1600, 1700, 1800, 1900, 2000, 2100, 2200, 2300, 2400, 2500, 2600, 2700, 2800, 2900 }, GameMenuEntries.Tiles.Skip(11).Select(e => e.Order));
            Assert.Equal(new[] { "power", "bright", "vol", "ov", "rsr", "fsr4", "afmf" }, GameMenuViewModel.TilesFor(Ally, GameMenuViewModel.OverGameContext));
        }

        [Fact]
        public void NothingSavedIsTheDefaultAndTheDefaultIsNotSaved()
        {
            Assert.Same(CommandCenterBoard.Default, CommandCenterBoard.Load(null));
            Assert.Null(CommandCenterBoard.ToSaved(CommandCenterBoard.Default));
            Assert.Null(CommandCenterBoard.ToSaved(CommandCenterBoard.Default.ToList()));
            var mine = new[] { N("vol"), W("power") };
            Assert.Same(mine, CommandCenterBoard.ToSaved(mine));
        }

        [Fact]
        public void ASavedBoardDropsUnknownAndRepeatedTilesAndGetsNoNewOnes()
        {
            var board = CommandCenterBoard.Load(new[] { W("vol"), N("gone"), N("power"), N("vol"), N(""), N("res") });
            Assert.Equal(new[] { W("vol"), N("power"), N("res") }, board);
            // Emptied by the player, it stays empty.
            Assert.Empty(CommandCenterBoard.Load(Array.Empty<BoardTile>()));
        }

        [Fact]
        public void ABoardSavedWithGameProfilesTileLoadsWithoutIt()
        {
            // Game profile's tile became the Game preset switch above the board: a board saved with it loads, the rest in place.
            var board = CommandCenterBoard.Load(new[] { W("power"), N("profile"), N("vol"), N("desk") });
            Assert.Equal(new[] { "power", "vol", "desk" }, Ids(board));
            Assert.Null(CommandCenterBoard.Find("profile"));
            Assert.Equal(new[] { "power", "vol", "desk" }, Ids(CommandCenterBoard.Shown(board, Ally, GameMenuViewModel.QuickContext)));
        }

        [Fact]
        public void TheGamePresetSwitchShowsBesideAGameWherePresetsAreInForce()
        {
            Assert.True(GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(Ally, GameMenuViewModel.QuickContext)));
            // Over Home nothing is in front; over a game the full menu has its row instead.
            Assert.False(GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(Ally, GameMenuViewModel.OverHomeContext)));
            Assert.False(GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(Ally, GameMenuViewModel.OverGameContext)));
            // No library game in front, or another app controls performance (GamePreset is false then).
            Assert.False(GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(Ally with { GamePreset = false }, GameMenuViewModel.QuickContext)));
            // A PC without power control: the preset holds its display mode and frame rate limit (Muted-Green-2880).
            Assert.True(GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(Ally with { Power = false, LivingRoom = true }, GameMenuViewModel.QuickContext)));
        }

        [Fact]
        public void TilesHiddenWhereTheCardIsKeepTheirPlace()
        {
            var board = new[] { N("lossless"), N("vol"), N("desk"), N("ov") };
            var beside = Ally with { Lossless = true, LibraryGame = true };
            // Over Home nothing is in front: Lossless Scaling and Desktop controls hide.
            var home = CommandCenterBoard.Shown(board, beside, GameMenuViewModel.OverHomeContext);
            Assert.Equal(new[] { "vol", "ov" }, Ids(home));
            Assert.Equal(new[] { "lossless", "vol", "desk", "ov" }, Ids(CommandCenterBoard.Shown(board, beside, GameMenuViewModel.QuickContext)));
            // Moving Overlay before Volume over Home leaves the hidden tiles where they were.
            var moved = CommandCenterBoard.MoveBy(board, home, "ov", -1);
            Assert.Equal(new[] { "lossless", "ov", "desk", "vol" }, Ids(moved));
            // A tile the device lacks hides everywhere, but stays on the board.
            var noPower = Ally with { Power = false };
            Assert.Equal(new[] { "vol" }, Ids(CommandCenterBoard.Shown(new[] { W("power"), N("vol") }, noPower, GameMenuViewModel.QuickContext)));
        }

        [Fact]
        public void TilesFlowIntoRowsTwoAcross()
        {
            var cells = CommandCenterBoard.Layout(new[] { W("power"), N("bright"), N("vol"), N("ov"), W("sharp"), N("fps") });
            Assert.Equal(new[] { (0, 0, 2), (1, 0, 1), (1, 1, 1), (2, 0, 1), (3, 0, 2), (4, 0, 1) }, cells.Select(c => (c.Row, c.Column, c.Span)));
            Assert.Equal(5, CommandCenterBoard.Rows(cells));
            Assert.Equal(0, CommandCenterBoard.Rows(CommandCenterBoard.Layout(Array.Empty<BoardTile>())));
            // The default board: Power on its own row, then two by two, Lossless Scaling on its own row after AFMF, Wi-Fi
            // and Bluetooth side by side under it, and Desktop controls last, alone since Game profile's tile left the
            // board (Game preset is the switch above it).
            var standard = CommandCenterBoard.Layout(CommandCenterBoard.Default);
            Assert.Equal(8, CommandCenterBoard.Rows(standard));
            Assert.Equal(("desk", 7, 0), (standard[^1].Tile.Id, standard[^1].Row, standard[^1].Column));
            Assert.Equal((5, 0, 2), standard.Where(c => c.Tile.Id == "lossless").Select(c => (c.Row, c.Column, c.Span)).Single());
            Assert.Equal(new[] { ("wifi", 6, 0), ("bt", 6, 1) }, standard.Where(c => c.Row == 6).Select(c => (c.Tile.Id, c.Row, c.Column)));
            Assert.DoesNotContain(standard.SkipLast(1), c => c.Span == 1 && !standard.Any(o => o != c && o.Row == c.Row));
        }

        [Fact]
        public void LeftAndRightSwapWithTheNeighbour()
        {
            var board = new[] { W("power"), N("bright"), N("vol") };
            Assert.Equal(new[] { "bright", "power", "vol" }, Ids(CommandCenterBoard.MoveBy(board, board, "power", +1)));
            Assert.Equal(new[] { "power", "vol", "bright" }, Ids(CommandCenterBoard.MoveBy(board, board, "vol", -1)));
            // At an end, or not shown: the same board.
            Assert.Same(board, CommandCenterBoard.MoveBy(board, board, "power", -1));
            Assert.Same(board, CommandCenterBoard.MoveBy(board, board, "vol", +1));
            Assert.Same(board, CommandCenterBoard.MoveBy(board, board, "ov", +1));
            // The size goes with the tile.
            Assert.True(CommandCenterBoard.MoveBy(board, board, "power", +1)[1].Wide);
        }

        [Fact]
        public void UpAndDownMoveByRow()
        {
            var grid = new[] { N("a"), N("b"), N("c"), N("d") }.Select(t => t with { Id = Real(t.Id) }).ToArray();
            // bright vol / ov fps: down from bright trades places with ov, below it; nothing else moves.
            Assert.Equal(new[] { "ov", "vol", "bright", "fps" }, Ids(CommandCenterBoard.MoveByRow(grid, grid, "bright", +1)));
            Assert.Equal(new[] { "bright", "fps", "ov", "vol" }, Ids(CommandCenterBoard.MoveByRow(grid, grid, "fps", -1)));
            // No row that way: the same board.
            Assert.Same(grid, CommandCenterBoard.MoveByRow(grid, grid, "bright", -1));
            Assert.Same(grid, CommandCenterBoard.MoveByRow(grid, grid, "fps", +1));

            // A Wide tile trades places with the whole row below or above, which keeps its order.
            var mixed = new[] { W("power"), N("bright"), N("vol"), N("ov") };
            Assert.Equal(new[] { "bright", "vol", "power", "ov" }, Ids(CommandCenterBoard.MoveByRow(mixed, mixed, "power", +1)));
            var low = new[] { N("bright"), N("vol"), W("power") };
            Assert.Equal(new[] { "power", "bright", "vol" }, Ids(CommandCenterBoard.MoveByRow(low, low, "power", -1)));
            // A Normal tile over a Wide one: the two rows trade places.
            var over = new[] { N("bright"), N("vol"), W("power"), N("ov") };
            Assert.Equal(new[] { "power", "bright", "vol", "ov" }, Ids(CommandCenterBoard.MoveByRow(over, over, "bright", +1)));
            // Up under a Wide one (vol alone before it): the rows trade places, then lay out again from the top.
            var lone = new[] { N("vol"), W("power"), N("ov"), N("fps") };
            Assert.Equal(new[] { "vol", "ov", "fps", "power" }, Ids(CommandCenterBoard.MoveByRow(lone, lone, "fps", -1)));
            // Down over an empty cell (the last row has only ov): trades places with the nearest tile there.
            var last = new[] { N("bright"), N("vol"), N("ov") };
            Assert.Equal(new[] { "bright", "ov", "vol" }, Ids(CommandCenterBoard.MoveByRow(last, last, "vol", +1)));
        }

        private static string Real(string letter) => letter switch { "a" => "bright", "b" => "vol", "c" => "ov", _ => "fps" };

        [Fact]
        public void ResizeRemoveAddAndReset()
        {
            var board = new[] { W("power"), N("vol") };
            Assert.Equal(new[] { N("power"), N("vol") }, CommandCenterBoard.ToggleSize(board, "power"));
            Assert.Equal(new[] { W("power"), W("vol") }, CommandCenterBoard.ToggleSize(board, "vol"));
            Assert.Equal(new[] { N("vol") }, CommandCenterBoard.Remove(board, "power"));
            Assert.Equal(new[] { W("power"), N("vol"), N("res") }, CommandCenterBoard.Add(board, "res"));
            // Added at its catalogue size; never twice; never one the catalogue lacks.
            Assert.Equal(W("power"), CommandCenterBoard.Add(new[] { N("vol") }, "power")[^1]);
            Assert.Same(board, CommandCenterBoard.Add(board, "vol"));
            Assert.Same(board, CommandCenterBoard.Add(board, "gone"));
            Assert.Same(CommandCenterBoard.Default, CommandCenterBoard.Reset());
        }

        [Fact]
        public void TheConnectionsTilesShowOnTheCardWhereTheDeviceHasTheRadio()
        {
            var board = CommandCenterBoard.Default.Concat(new[] { N("plane"), N("winset") }).ToList();
            // Beside a game and over Home alike: they are about the device, not what is in front.
            foreach (var context in new[] { GameMenuViewModel.QuickContext, GameMenuViewModel.OverHomeContext })
                Assert.Equal(new[] { "wifi", "bt", "plane", "winset" },
                    Ids(CommandCenterBoard.Shown(board, Ally, context)).Where(id => id is "wifi" or "bt" or "plane" or "winset"));
            // No Wi-Fi radio: its tile hides and keeps its place; no radio at all: airplane mode hides too.
            Assert.DoesNotContain("wifi", Ids(CommandCenterBoard.Shown(board, Ally with { Wifi = false }, GameMenuViewModel.QuickContext)));
            Assert.Contains("plane", Ids(CommandCenterBoard.Shown(board, Ally with { Wifi = false }, GameMenuViewModel.QuickContext)));
            var none = Ids(CommandCenterBoard.Shown(board, Ally with { Wifi = false, Bluetooth = false }, GameMenuViewModel.QuickContext));
            Assert.DoesNotContain("bt", none);
            Assert.DoesNotContain("plane", none);
            Assert.Contains("winset", none);
            // Never on the full menu's Game tab.
            Assert.DoesNotContain(GameMenuViewModel.TilesFor(Ally, GameMenuViewModel.OverGameContext), id => id is "wifi" or "bt" or "plane" or "winset");
            // A board the player saved before the tiles came keeps what it had: they are offered in the edit panel.
            var saved = CommandCenterBoard.Load(new[] { W("power"), N("vol") });
            Assert.Equal(new[] { "power", "vol" }, Ids(saved));
            Assert.Contains("Connections: wifi bt plane winset", Groups(CommandCenterBoard.PanelGroups(saved, Ally, GameMenuViewModel.QuickContext)));
        }

        [Fact]
        public void LosslessScalingShowsBesideALibraryGameWhereItIsInstalled()
        {
            var board = CommandCenterBoard.Default;
            var withLs = Ally with { Lossless = true, LibraryGame = true };
            Assert.Contains("lossless", Ids(CommandCenterBoard.Shown(board, withLs, GameMenuViewModel.QuickContext)));
            // Not installed, no library game in front, over Home, or on the full menu's Game tab: hidden, its place kept.
            Assert.DoesNotContain("lossless", Ids(CommandCenterBoard.Shown(board, Ally with { LibraryGame = true }, GameMenuViewModel.QuickContext)));
            Assert.DoesNotContain("lossless", Ids(CommandCenterBoard.Shown(board, Ally with { Lossless = true }, GameMenuViewModel.QuickContext)));
            Assert.DoesNotContain("lossless", Ids(CommandCenterBoard.Shown(board, withLs, GameMenuViewModel.OverHomeContext)));
            Assert.DoesNotContain("lossless", GameMenuViewModel.TilesFor(withLs, GameMenuViewModel.OverGameContext));
            // Offered by the edit panel where it shows (beside a library game, once installed), Wide as it comes; Y makes
            // it Normal.
            var mine = new[] { N("vol") };
            Assert.Contains(W("lossless"), PanelTiles(mine, withLs, GameMenuViewModel.QuickContext));
            Assert.DoesNotContain("lossless", Ids(PanelTiles(mine, withLs, GameMenuViewModel.OverHomeContext)));
            Assert.DoesNotContain("lossless", Ids(PanelTiles(mine, Ally with { LibraryGame = true }, GameMenuViewModel.QuickContext)));
            var added = CommandCenterBoard.Add(mine, "lossless");
            Assert.True(added[^1].Wide);
            Assert.False(CommandCenterBoard.ToggleSize(added, "lossless")[^1].Wide);
        }

        [Fact]
        public void MicrophoneKeyboardAndRecordAreOfferedToAddNotOnTheBoardAsItComes()
        {
            var board = CommandCenterBoard.Default;
            Assert.DoesNotContain(Ids(board), id => id is "mic" or "keyboard" or "record");
            // Each Normal when added, after the older tiles under System.
            var all = Ally with { Microphone = true, Capture = true };
            Assert.Contains("System: charge mic keyboard record", Groups(CommandCenterBoard.PanelGroups(board, all, GameMenuViewModel.QuickContext)));
            Assert.Equal(new[] { N("mic"), N("keyboard"), N("record") },
                PanelTiles(board, all, GameMenuViewModel.QuickContext).Where(t => t.Id is "mic" or "keyboard" or "record"));

            var mine = new[] { N("vol"), N("mic"), N("keyboard"), N("record") };
            // Beside a game or app: all three.
            Assert.Equal(new[] { "vol", "mic", "keyboard", "record" }, Ids(CommandCenterBoard.Shown(mine, all, GameMenuViewModel.QuickContext)));
            // Over Home nothing is in front to type into or to record: only the microphone, which is the device's.
            Assert.Equal(new[] { "vol", "mic" }, Ids(CommandCenterBoard.Shown(mine, all, GameMenuViewModel.OverHomeContext)));
            Assert.Equal(new[] { "mic" }, Ids(PanelTiles(new[] { N("vol") }, all, GameMenuViewModel.OverHomeContext)).Where(id => id is "mic" or "keyboard" or "record"));
            // No recording device: no Microphone tile. Windows' captures turned off: no Record tile. Each keeps its place.
            Assert.Equal(new[] { "vol", "keyboard", "record" }, Ids(CommandCenterBoard.Shown(mine, all with { Microphone = false }, GameMenuViewModel.QuickContext)));
            Assert.Equal(new[] { "vol", "mic", "keyboard" }, Ids(CommandCenterBoard.Shown(mine, all with { Capture = false }, GameMenuViewModel.QuickContext)));
            Assert.Equal(new[] { "vol" }, Ids(CommandCenterBoard.Shown(mine, all with { Microphone = false }, GameMenuViewModel.OverHomeContext)));
            // A living-room PC has them like any other.
            Assert.Equal(new[] { "vol", "mic", "keyboard", "record" },
                Ids(CommandCenterBoard.Shown(mine, all with { Power = false, LivingRoom = true }, GameMenuViewModel.QuickContext)));
            // Never on the full menu's Game tab.
            Assert.DoesNotContain(GameMenuViewModel.TilesFor(all, GameMenuViewModel.OverGameContext), id => id is "mic" or "keyboard" or "record");
        }

        [Fact]
        public void TheMicrophoneIsOnlyReadWhileItsTileIsOnTheCardsBoardOrOfferedInTheEdit()
        {
            // The board as it comes has no Microphone tile: nothing reads the microphone, wherever the menu is open.
            var model = Model();
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.False(model.ReadsMicrophone);
            model.OpenOverHome(MenuTab.Performance);
            Assert.False(model.ReadsMicrophone);
            model.OpenOverGame("steam:a");
            Assert.False(model.ReadsMicrophone);

            // While the board is edited the panel offers the tile (with a recording device), and one added must work at once.
            model.OpenOverHome(MenuTab.Performance);
            Assert.True(model.StartEditing());
            Assert.True(model.ReadsMicrophone);
            model.StopEditing();
            Assert.False(model.ReadsMicrophone); // nothing added: nothing read from here on

            // Added: read on the card, beside a game or app and over Home, on any of its tabs; not in the full menu.
            Assert.True(model.StartEditing());
            Assert.True(model.EditBoard(b => CommandCenterBoard.Add(b, "mic")));
            model.StopEditing();
            Assert.True(model.ReadsMicrophone);
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.True(model.ReadsMicrophone);
            model.OpenOverGame("steam:a");
            Assert.False(model.ReadsMicrophone);

            // Removed again: not read.
            model.OpenQuick("steam:a", fullMenu: false);
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance);
            Assert.True(model.StartEditing());
            Assert.True(model.EditBoard(b => CommandCenterBoard.Remove(b, "mic")));
            model.StopEditing();
            Assert.False(model.ReadsMicrophone);
        }

        [Fact]
        public void WindowsCapturesAreOnlyAskedAboutWhereTheRecordTileCanShow()
        {
            // Not on the board: never, but while the board is edited beside a game or app (the panel offers the tile there).
            var model = Model();
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.False(model.ReadsCapture);
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance);
            Assert.True(model.StartEditing());
            Assert.True(model.ReadsCapture);
            model.StopEditing();
            Assert.False(model.ReadsCapture);

            // On the board: beside a game or app only. Over Home and in the full menu the tile never shows.
            model.LoadBoard(CommandCenterBoard.Add(CommandCenterBoard.Default, "record"));
            Assert.True(model.ReadsCapture);
            model.OpenOverHome(MenuTab.Performance);
            Assert.False(model.ReadsCapture);
            Assert.True(model.StartEditing()); // nor is it offered over Home
            Assert.False(model.ReadsCapture);
            model.OpenOverGame("steam:a");
            Assert.False(model.ReadsCapture);
        }

        [Fact]
        public void ARefusedCommandLeavesASwitchTilesValueAlone()
        {
            // Done (the command's sender says nothing): the tile shows the other value, the one that was sent.
            bool? sent = null;
            Assert.Equal(true, GameMenuState.Toggled(false, on => { sent = on; return null; }));
            Assert.Equal(true, sent);
            Assert.Equal(false, GameMenuState.Toggled(true, on => { sent = on; return null; }));
            Assert.Equal(false, sent);
            // Refused (a theme preview holds every change back) or failed: no value to show, so the tile keeps its own.
            Assert.Null(GameMenuState.Toggled(false, _ => "Not while previewing a theme"));
            Assert.Null(GameMenuState.Toggled(true, _ => "Not while previewing a theme"));
        }

        [Fact]
        public void WindowsCapturesAreOnUnlessTheUserOrThePolicyTurnedThemOff()
        {
            // Windows leaves both values out until something sets them.
            Assert.True(GameCaptureRules.Available(null, null));
            Assert.True(GameCaptureRules.Available(1, null));
            Assert.True(GameCaptureRules.Available(1, 1));
            Assert.False(GameCaptureRules.Available(0, null));
            Assert.False(GameCaptureRules.Available(null, 0));
            Assert.False(GameCaptureRules.Available(1, 0));
            Assert.False(GameCaptureRules.Available(0, 1));
        }

        private static BoardTile[] PanelTiles(IReadOnlyList<BoardTile> board, GameMenuDevice device, string context) =>
            CommandCenterBoard.PanelGroups(board, device, context).SelectMany(g => g.Tiles).ToArray();

        // A heading and its tiles as one line ("Display: hz res"), so groups compare by value.
        private static string[] Groups(IReadOnlyList<TileGroup> groups) =>
            groups.Select(g => $"{g.Category}: {string.Join(" ", Ids(g.Tiles))}").ToArray();

        [Fact]
        public void TheDiscordTilesAreOfferedUnderTheirOwnHeadingWhileDiscordIsInstalled()
        {
            var board = CommandCenterBoard.Default;
            Assert.DoesNotContain(Ids(board), id => id.StartsWith("discord", StringComparison.Ordinal));
            var discord = Ally with { Discord = true };
            // Their own heading, last; each Normal when added. Beside a game or app all four, the overlay last.
            Assert.EndsWith("Discord: discord discordmute discorddeaf discordov", string.Join(" | ", Groups(CommandCenterBoard.PanelGroups(board, discord, GameMenuViewModel.QuickContext))));
            Assert.Equal(new[] { N("discord"), N("discordmute"), N("discorddeaf"), N("discordov") },
                PanelTiles(board, discord, GameMenuViewModel.QuickContext).Where(t => t.Id.StartsWith("discord", StringComparison.Ordinal)));
            // Not installed: none is offered, and one on the board doesn't show (it keeps its place for when it is).
            Assert.DoesNotContain(Groups(CommandCenterBoard.PanelGroups(board, Ally, GameMenuViewModel.QuickContext)), g => g.StartsWith("Discord", StringComparison.Ordinal));
            var mine = new[] { N("vol"), N("discord"), N("discordmute"), N("discorddeaf"), N("discordov") };
            Assert.Equal(new[] { "vol" }, Ids(CommandCenterBoard.Shown(mine, Ally, GameMenuViewModel.QuickContext)));
            Assert.Equal(new[] { "vol", "discord", "discordmute", "discorddeaf", "discordov" }, Ids(CommandCenterBoard.Shown(mine, discord, GameMenuViewModel.QuickContext)));
            // Over Home there is no game for the overlay to be drawn over; Discord itself, mute and deafen work there too.
            Assert.Equal(new[] { "vol", "discord", "discordmute", "discorddeaf" }, Ids(CommandCenterBoard.Shown(mine, discord, GameMenuViewModel.OverHomeContext)));
            // A living-room PC has them like any other.
            Assert.Equal(new[] { "vol", "discord", "discordmute", "discorddeaf", "discordov" },
                Ids(CommandCenterBoard.Shown(mine, discord with { Power = false, LivingRoom = true }, GameMenuViewModel.QuickContext)));
            // Never on the full menu's Game tab.
            Assert.DoesNotContain(GameMenuViewModel.TilesFor(discord, GameMenuViewModel.OverGameContext), id => id.StartsWith("discord", StringComparison.Ordinal));
        }

        [Fact]
        public void DiscordsInstallIsOnlyLookedAtWhileOneOfItsTilesIsOnTheCardsBoardOrOffered()
        {
            // The board as it comes has none: nothing looks, wherever the menu is open.
            var model = Model();
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.False(model.ReadsDiscord);
            model.OpenOverHome(MenuTab.Performance);
            Assert.False(model.ReadsDiscord);

            // While the board is edited the panel may offer them, and one added must show at once.
            Assert.True(model.StartEditing());
            Assert.True(model.ReadsDiscord);
            model.StopEditing();
            Assert.False(model.ReadsDiscord);

            // Any of the four on the board: looked at on the card, beside a game or app and over Home; never in the full menu.
            foreach (var id in new[] { "discord", "discordmute", "discorddeaf", "discordov" })
            {
                model.LoadBoard(CommandCenterBoard.Add(CommandCenterBoard.Default, id));
                model.OpenQuick("steam:a", fullMenu: false);
                Assert.True(model.ReadsDiscord);
                model.OpenOverHome(MenuTab.Performance);
                Assert.True(model.ReadsDiscord);
                model.OpenOverGame("steam:a");
                Assert.False(model.ReadsDiscord);
            }
        }

        [Fact]
        public void EachTileHasItsHeading()
        {
            var expected = new Dictionary<string, TileCategory>
            {
                ["power"] = TileCategory.Performance, ["draw"] = TileCategory.Performance, ["boost"] = TileCategory.Performance,
                ["fan"] = TileCategory.Performance, ["fps"] = TileCategory.Performance,
                ["bright"] = TileCategory.Display, ["hz"] = TileCategory.Display, ["res"] = TileCategory.Display,
                ["rsr"] = TileCategory.Graphics, ["sharp"] = TileCategory.Graphics, ["fsr4"] = TileCategory.Graphics,
                ["afmf"] = TileCategory.Graphics, ["lossless"] = TileCategory.Graphics,
                ["ov"] = TileCategory.Overlay, ["ovpos"] = TileCategory.Overlay,
                ["vol"] = TileCategory.System, ["charge"] = TileCategory.System, ["desk"] = TileCategory.System,
                ["builtin"] = TileCategory.System, ["mic"] = TileCategory.System, ["keyboard"] = TileCategory.System,
                ["record"] = TileCategory.System,
                ["wifi"] = TileCategory.Connections, ["bt"] = TileCategory.Connections, ["plane"] = TileCategory.Connections,
                ["winset"] = TileCategory.Connections,
                ["discord"] = TileCategory.Discord, ["discordmute"] = TileCategory.Discord, ["discorddeaf"] = TileCategory.Discord,
                ["discordov"] = TileCategory.Discord,
            };
            Assert.Equal(expected.Keys.OrderBy(k => k), GameMenuEntries.Tiles.Select(e => e.Id).OrderBy(k => k));
            Assert.All(GameMenuEntries.Tiles, e => Assert.Equal(expected[e.Id], e.Value.Category));
        }

        [Fact]
        public void TheEditPanelGroupsWhatIsNotOnTheBoardUnderItsHeadings()
        {
            // The default board on an Ally beside a game: what is left, by heading, in the catalogue's order under each.
            Assert.Equal(new[]
            {
                "Performance: draw boost fan",
                "Display: res",
                "Graphics: sharp",
                "Overlay: ovpos",
                "Connections: plane winset",
                "System: charge keyboard",
            }, Groups(CommandCenterBoard.PanelGroups(CommandCenterBoard.Default, Ally, GameMenuViewModel.QuickContext)));

            // Nearly empty: every tile the device has here, each at the size it takes when added (Power Wide).
            var board = new[] { N("vol") };
            Assert.Equal(new[]
            {
                "Performance: power fps draw boost fan",
                "Display: bright hz res",
                "Graphics: rsr fsr4 afmf sharp",
                "Overlay: ov ovpos",
                "Connections: wifi bt plane winset",
                "System: desk charge keyboard",
            }, Groups(CommandCenterBoard.PanelGroups(board, Ally, GameMenuViewModel.QuickContext)));
            Assert.Equal(W("power"), PanelTiles(board, Ally, GameMenuViewModel.QuickContext)[0]);

            // Only what works where the card is: over Home nothing is in front for Desktop controls. Game preset is never a tile.
            var overHome = PanelTiles(board, Ally, GameMenuViewModel.OverHomeContext);
            Assert.DoesNotContain("desk", Ids(overHome));
            Assert.DoesNotContain("profile", Ids(PanelTiles(board, Ally, GameMenuViewModel.QuickContext)));

            // A living-room PC without Scarlett's power control or radios: none of the driver's, power, device or radio
            // tiles (Windows Settings and the touch keyboard stay), and a heading with nothing under it is left out.
            var tv = new GameMenuDevice(Power: false, LivingRoom: true, Brightness: true, Rsr: true, Fsr4: true, FrameGen: true);
            Assert.Equal(new[]
            {
                "Display: hz res",
                "Overlay: ov ovpos",
                "Connections: winset",
                "System: keyboard",
            }, Groups(CommandCenterBoard.PanelGroups(board, tv, GameMenuViewModel.QuickContext)));

            // Everything on the board: no headings at all.
            var full = CommandCenterBoard.PanelGroups(board, tv, GameMenuViewModel.QuickContext).SelectMany(g => g.Tiles).Aggregate(
                (IReadOnlyList<BoardTile>)board, (b, t) => CommandCenterBoard.Add(b, t.Id));
            Assert.Empty(CommandCenterBoard.PanelGroups(full, tv, GameMenuViewModel.QuickContext));
        }

        [Fact]
        public void AfterAnAddTheCursorGoesToThePanelsNextTile()
        {
            // draw boost fan | res | sharp | ovpos | plane winset | charge keyboard
            var panel = CommandCenterBoard.PanelGroups(CommandCenterBoard.Default, Ally, GameMenuViewModel.QuickContext);
            Assert.Equal("boost", CommandCenterBoard.NextInPanel(panel, "draw"));
            Assert.Equal("res", CommandCenterBoard.NextInPanel(panel, "fan")); // across headings
            Assert.Equal("charge", CommandCenterBoard.NextInPanel(panel, "winset")); // across headings again
            Assert.Equal("charge", CommandCenterBoard.NextInPanel(panel, "keyboard")); // the last: the one before it
            Assert.Null(CommandCenterBoard.NextInPanel(panel, "vol")); // not in the panel
            // The panel's only tile: back to the board.
            var one = new[] { new TileGroup(TileCategory.Display, new[] { N("res") }) };
            Assert.Null(CommandCenterBoard.NextInPanel(one, "res"));
        }

        [Fact]
        public void TheModelsPanelFollowsTheBoardWhileEditing()
        {
            var model = Model();
            model.OpenQuick("steam:a", fullMenu: false);
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance);
            Assert.Empty(model.BoardPanel(Ally, model.Context)); // not editing
            Assert.True(model.StartEditing());
            Assert.Contains("res", Ids(model.BoardPanel(Ally, model.Context).SelectMany(g => g.Tiles)));
            // Added: it leaves the panel for the board's end. Removed: back under its heading.
            Assert.True(model.EditBoard(b => CommandCenterBoard.Add(b, "res")));
            Assert.Equal("res", model.Board[^1].Id);
            Assert.DoesNotContain("res", Ids(model.BoardPanel(Ally, model.Context).SelectMany(g => g.Tiles)));
            Assert.True(model.EditBoard(b => CommandCenterBoard.Remove(b, "vol")));
            Assert.Contains("System: vol charge keyboard", Groups(model.BoardPanel(Ally, model.Context)));
            model.StopEditing();
            Assert.Empty(model.BoardPanel(Ally, model.Context));
        }

        [Fact]
        public void TheModelEditsTheBoardOnlyWhileEditingOnCommandCenter()
        {
            var model = Model();
            model.OpenQuick("steam:a", fullMenu: false);
            Assert.False(model.StartEditing()); // the Game tab
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance);
            Assert.False(model.EditBoard(b => CommandCenterBoard.Remove(b, "vol")));
            Assert.True(model.StartEditing());
            Assert.True(model.Editing);
            Assert.True(model.Carry("vol"));
            Assert.False(model.Carry("res")); // not on the board
            Assert.Equal("vol", model.Carried);
            Assert.True(model.EditBoard(b => CommandCenterBoard.Remove(b, "vol")));
            Assert.Null(model.Carried); // let go: it is gone
            Assert.False(model.EditBoard(b => b)); // nothing changed
            Assert.Equal(CommandCenterBoard.Remove(CommandCenterBoard.Default, "vol"), model.Board);
            Assert.Equal(model.Board, model.TakeBoardChange());
            Assert.Null(model.TakeBoardChange());
            // Another tab ends the edit.
            model.Run(GameMenuViewModel.NextTab);
            Assert.False(model.Editing);
            // The full menu has no board to edit.
            model.OpenOverGame("steam:a");
            model.Run(GameMenuViewModel.SelectTab, MenuTab.Performance);
            Assert.False(model.StartEditing());
        }

        [Fact]
        public void TheTriggersStepPowerOnlyWithThePowerTileAndNotWhileEditing()
        {
            var model = Model();
            model.OpenOverHome(MenuTab.Performance);
            Assert.True(model.TriggersStepPower);
            model.StartEditing();
            Assert.False(model.TriggersStepPower);
            Assert.False(model.Run(GameMenuViewModel.PowerUp));
            model.EditBoard(b => CommandCenterBoard.Remove(b, "power"));
            model.StopEditing();
            Assert.False(model.TriggersStepPower);
            model.LoadBoard(CommandCenterBoard.Default);
            Assert.True(model.TriggersStepPower);
            Assert.Null(model.TakeBoardChange()); // loaded, not edited
            model.Closed();
            Assert.False(model.Editing);
        }

        [Fact]
        public void TheCardsTilesAreTheBoardsThatShow()
        {
            var model = Model();
            model.LoadBoard(new[] { N("desk"), W("vol"), N("res") });
            var shown = model.PickBoard(Ally, GameMenuViewModel.OverHomeContext);
            Assert.Equal(new[] { W("vol"), N("res") }, shown);
            Assert.Equal(new[] { "vol", "res" }, model.Tiles);
            Assert.Equal(new[] { "desk", "vol", "res" }, Ids(model.PickBoard(Ally, GameMenuViewModel.QuickContext)));
        }
    }
}
