using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class DeviceButtonsTests
    {
        private const string CC = DeviceButtons.CommandCenter, Lib = DeviceButtons.Library;
        private const string Game = "steam:620", OtherGame = "steam:400";
        private const byte ArmouryCrateCode = 56, LibraryCode = 147, CommandCenterCode = 166, OtherCode = 165;
        private static readonly int CtrlA = KeyCombo.Pack(0x41, ctrl: true);

        private static DeviceFunction Of(string action) => DeviceFunction.Of(action);

        private static DeviceFunction Resolve(DeviceButtonSettings? s, string button, DeviceSlot slot, string? gameKey) =>
            DeviceButtons.Resolve(s, button, slot, gameKey);

        private static DeviceButtonFunction Unknown() => new() { Action = "teleport", Key = 0 };

        private static Dictionary<string, string> Saved(params (string Slot, string Action)[] entries)
        {
            var saved = new Dictionary<string, string>();
            foreach (var (slot, action) in entries) saved[slot] = action;
            return saved;
        }

        // ------------------------------------------------------------------ defaults

        [Fact]
        public void CommandCenterPressDefaultsToScarlettsMenu()
        {
            Assert.Equal(Of(DeviceButtons.Menu), DeviceButtons.Default(CC, DeviceSlot.Press));
        }

        [Fact]
        public void CommandCenterHoldIsTheQuickMenuEverywhere()
        {
            Assert.Equal(Of(HoldShortcuts.QuickMenu), DeviceButtons.Default(CC, DeviceSlot.Hold));
        }

        [Fact]
        public void LibraryPressOpensScarlettsLibraryEverywhere()
        {
            Assert.Equal(Of(DeviceButtons.OpenLibrary), DeviceButtons.Default(Lib, DeviceSlot.Press));
        }

        [Fact]
        public void LibraryHoldIsTaskViewEverywhere()
        {
            Assert.Equal(Of(HoldShortcuts.TaskView), DeviceButtons.Default(Lib, DeviceSlot.Hold));
        }

        [Fact]
        public void NoButtonHasASecondaryByDefault()
        {
            Assert.Equal(DeviceFunction.None, DeviceButtons.Default(CC, DeviceSlot.Secondary));
            Assert.Equal(DeviceFunction.None, DeviceButtons.Default(Lib, DeviceSlot.Secondary));
            Assert.Equal(DeviceFunction.None, DeviceButtons.SecondaryOf(null, CC));
            Assert.Equal(DeviceFunction.None, DeviceButtons.SecondaryOf(null, Lib));
        }

        // ------------------------------------------------------------------ resolving

        [Fact]
        public void NoSettingsResolveToTheDefaultsOfTheContext()
        {
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(null, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(null, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(DeviceButtons.OpenLibrary), Resolve(null, Lib, DeviceSlot.Press, Game));
            Assert.Equal(Of(DeviceButtons.OpenLibrary), Resolve(null, Lib, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.QuickMenu), Resolve(null, CC, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.QuickMenu), Resolve(null, CC, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(null, Lib, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(null, Lib, DeviceSlot.Hold, null));
        }

        [Fact]
        public void AnInGamesValueAppliesOnlyInGames()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, OtherGame));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, null));
        }

        [Fact]
        public void AGlobalValueAppliesEverywhere()
        {
            var s = DeviceButtons.WithBase(null, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, Lib, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, Lib, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, Lib, DeviceSlot.Hold, OtherGame));
        }

        [Fact]
        public void EachLevelOverridesTheOneBeforeIt()
        {
            // Global → In games → a game's own, per button and per slot.
            var s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, false, Lib, DeviceSlot.Press, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.TaskManager));

            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Press, OtherGame));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(s, CC, DeviceSlot.Press, Game));
            // In games and the game set nothing for the Library press: Global's, in every context.
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, Lib, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, Lib, DeviceSlot.Press, Game));
            // Nothing sets the holds: the defaults.
            Assert.Equal(Of(HoldShortcuts.QuickMenu), Resolve(s, CC, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(s, Lib, DeviceSlot.Hold, null));
        }

        [Fact]
        public void AGlobalPageChangeClearsTheInGamesValueForThatSlotOnly()
        {
            // An In games hold (kept from before the Global map) used to win in games over every later Global change.
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, Of(HoldShortcuts.TaskManager));

            s = DeviceButtons.WithGlobal(s, CC, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));

            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Hold, OtherGame));
            Assert.Null(DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Hold));
            // A game's own value stays, and so does the In games value of another slot.
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(s, CC, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, Lib, DeviceSlot.Hold, OtherGame));
        }

        [Fact]
        public void PuttingAGlobalSlotBackToDefaultAlsoClearsInGames()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithGlobal(s, CC, DeviceSlot.Press, null);
            Assert.Null(s);
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, OtherGame));
        }

        [Fact]
        public void AGameWithoutItsOwnValueFollowsInGamesAndThenGlobal()
        {
            var s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, Lib, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, Game));

            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Keyboard));
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Keyboard), DeviceButtons.BaseValue(s, true, CC, DeviceSlot.Press));
            Assert.Equal(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseValue(s, false, CC, DeviceSlot.Press));
        }

        [Fact]
        public void AnInGamesValueEqualToTheDefaultIsKeptAndStandsAgainstGlobal()
        {
            var s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));

            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, null));

            // Not set again: In games follows Global.
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, null);
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, Game));
        }

        [Fact]
        public void AGamesOwnValueOverridesOnlyThatButtonAndSlot()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));

            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Press, Game));
            // The other slot and the other button still follow the In games map.
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, CC, DeviceSlot.Hold, Game));
            Assert.Equal(Of(DeviceButtons.OpenLibrary), Resolve(s, Lib, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(s, Lib, DeviceSlot.Hold, Game));
        }

        [Fact]
        public void AnotherGameDoesNotGetAGamesOwnValue()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, OtherGame));
        }

        [Fact]
        public void AGamesMapNeverAppliesOutsideGames()
        {
            var s = DeviceButtons.WithGame(null, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(s, Lib, DeviceSlot.Hold, null));
        }

        [Fact]
        public void UnknownSavedValuesCountAsNotSet()
        {
            var s = new DeviceButtonSettings
            {
                InGames = new()
                {
                    [CC] = new DeviceButtonSlots { Press = Unknown(), Hold = new DeviceButtonFunction { Action = HoldShortcuts.Record } },
                },
                Global = new() { [CC] = new DeviceButtonSlots { Press = Unknown(), Secondary = Unknown() } },
                Games = new() { [Game] = new() { [CC] = new DeviceButtonSlots { Press = Unknown(), Hold = Unknown(), Secondary = Unknown() } } },
            };

            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Hold, Game));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Null(DeviceButtons.GameOwn(s, Game, CC, DeviceSlot.Press));
            Assert.Null(DeviceButtons.BaseOwn(s, false, CC, DeviceSlot.Press));
            Assert.Equal(DeviceFunction.None, DeviceButtons.SecondaryOf(s, CC));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: true));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            Assert.Equal(0, DeviceButtons.ChangeCount(s, false, null));
            Assert.Equal(0, DeviceButtons.ChangeCount(s, true, Game));
        }

        [Fact]
        public void AKeyboardValueRoundTripsThroughEveryMap()
        {
            var key = DeviceFunction.Keyboard(CtrlA);
            Assert.True(key.IsKey);
            Assert.False(key.IsNothing);

            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, key);
            Assert.Equal(CtrlA, s!.InGames[CC].Press!.Key);
            Assert.Null(s.InGames[CC].Press!.Action);
            s = DeviceButtons.WithGame(s, Game, Lib, DeviceSlot.Hold, key);
            s = DeviceButtons.WithGlobal(s, Lib, DeviceSlot.Secondary, key);

            Assert.Equal(key, Resolve(s, CC, DeviceSlot.Press, OtherGame));
            Assert.True(Resolve(s, CC, DeviceSlot.Press, OtherGame).IsKey);
            Assert.Equal(key, Resolve(s, Lib, DeviceSlot.Hold, Game));
            Assert.True(Resolve(s, Lib, DeviceSlot.Hold, Game).IsKey);
            Assert.Equal(key, DeviceButtons.SecondaryOf(s, Lib));
            Assert.True(DeviceButtons.SecondaryOf(s, Lib).IsKey);
            Assert.Equal<DeviceFunction?>(key, DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: false));
        }

        // ------------------------------------------------------------------ press

        [Fact]
        public void APressWithNothingSetRunsItsDefault()
        {
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(null, DeviceButtonFamily.XboxAlly, CC, Game, false));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(null, DeviceButtonFamily.Ally, CC, null, false));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.OpenLibrary), DeviceButtons.ForPress(null, DeviceButtonFamily.LegionGo, Lib, Game, false));
        }

        [Fact]
        public void APressSetToNothingRunsNothing()
        {
            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Press, DeviceFunction.None);
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, Game, false));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.OpenLibrary), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, null, false));
        }

        [Fact]
        public void WhileTheLayerIsHeldASecondaryReplacesThePress()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.Ally, CC, null, layerHeld: true));
        }

        [Fact]
        public void WhileTheLayerIsHeldAButtonWithoutASecondaryKeepsItsPress()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.OpenLibrary), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, Game, layerHeld: true));
        }

        [Fact]
        public void WithoutTheLayerTheSecondaryIsIgnored()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: false));
        }

        [Fact]
        public void TheLegionGoRunsAStoredSecondaryAndTheGoSHasNone()
        {
            // The Go has buttons that can hold the layer (Secondary function role); the Go S has none, so its press runs.
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGo, CC, Game, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGoS, CC, Game, layerHeld: true));
        }

        // ------------------------------------------------------------------ secondary per map

        [Fact]
        public void ASecondaryResolvesThroughTheMapsAsAPressDoes()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Secondary, DeviceFunction.Keyboard(CtrlA));

            // A game's own, over In games, over Global; outside games the Global map's.
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, CC, DeviceSlot.Secondary, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Secondary, OtherGame));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Secondary, null));
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), DeviceButtons.SecondaryOf(s, CC, Game));
            // The press runs the one of the context it is pressed in.
            Assert.Equal<DeviceFunction?>(DeviceFunction.Keyboard(CtrlA), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Record), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, OtherGame, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, null, layerHeld: true));
            // Each map counts its own.
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, null));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, Game));
        }

        [Fact]
        public void AGamesOwnNothingSecondaryKeepsItsPressInThatGameOnly()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Secondary, DeviceFunction.None);

            Assert.Equal<DeviceFunction?>(DeviceFunction.None, DeviceButtons.GameOwn(s, Game, CC, DeviceSlot.Secondary));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, OtherGame, layerHeld: true));
            Assert.True(DeviceButtons.HasGameMap(s, Game));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, Game));
            // Following the In games map again: the Global map's secondary is back in that game.
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Secondary, null);
            Assert.False(DeviceButtons.HasGameMap(s, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, layerHeld: true));
        }

        [Fact]
        public void AGlobalPageSecondaryClearsTheInGamesOneAndKeepsGames()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, Of(HoldShortcuts.TaskView));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Secondary, Of(HoldShortcuts.TaskManager));

            s = DeviceButtons.WithGlobal(s, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));

            Assert.Null(DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Secondary));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Secondary, OtherGame));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(s, CC, DeviceSlot.Secondary, Game));
            // The In games map's press is another slot: it stays.
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            // Put back to its default (nothing) from the Global page: no secondary anywhere but the game's own.
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGlobal(s, CC, DeviceSlot.Secondary, null);
            Assert.Equal(DeviceFunction.None, Resolve(s, CC, DeviceSlot.Secondary, OtherGame));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(s, CC, DeviceSlot.Secondary, Game));
        }

        [Fact]
        public void AnInGamesNothingSecondaryStandsAgainstGlobal()
        {
            var s = DeviceButtons.WithGlobal(null, Lib, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Secondary, DeviceFunction.None);
            Assert.Equal<DeviceFunction?>(DeviceFunction.None, DeviceButtons.BaseOwn(s, true, Lib, DeviceSlot.Secondary));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.OpenLibrary), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, Game, layerHeld: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, null, layerHeld: true));
        }

        [Fact]
        public void RemovingAGamesMapTakesItsSecondariesWithIt()
        {
            var s = DeviceButtons.WithGame(null, Game, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.True(DeviceButtons.HasGameMap(s, Game));
            Assert.Null(DeviceButtons.WithoutGame(s, Game));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Record));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(DeviceButtons.WithoutBase(s, inGames: true), CC, DeviceSlot.Secondary, Game));
            Assert.Equal(DeviceFunction.None, Resolve(DeviceButtons.WithoutBase(s, inGames: true), CC, DeviceSlot.Secondary, OtherGame));
        }

        // ------------------------------------------------------------------ hold

        [Fact]
        public void AHoldWithNothingSetRunsItsDefault()
        {
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, CC, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, CC, null));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, Lib, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForHold(null, DeviceButtonFamily.Ally, Lib, null));
        }

        [Fact]
        public void TheLegionGoHoldsNothingUntilAHoldIsSet()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.LegionGo, CC, Game));
            Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.LegionGo, Lib, null));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForHold(s, DeviceButtonFamily.LegionGo, CC, Game));
        }

        [Fact]
        public void TheAllyHasNoCommandCenterHoldButKeepsTheLibraryHold()
        {
            // The Ally and Ally X type Ctrl+Alt+Del on that hold themselves.
            Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.Ally, CC, Game));
            Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.Ally, CC, null));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForHold(null, DeviceButtonFamily.Ally, Lib, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, CC, Game));
        }

        [Fact]
        public void AHoldSetToNothingRunsNothing()
        {
            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, DeviceFunction.None);
            Assert.Null(DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, Lib, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, Lib, null));
        }

        [Fact]
        public void AGamesOwnHoldOverridesTheInGamesMap()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, CC, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Keyboard), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, CC, OtherGame));
        }

        // ------------------------------------------------------------------ devices

        [Fact]
        public void LegionLAndRHaveAPressAHoldAndOnTheGoASecondary()
        {
            foreach (var button in DeviceButtons.Buttons)
            {
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Press));
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Hold));
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Secondary));
                // The Go S: no back buttons read, so no layer to hold.
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGoS, button, DeviceSlot.Hold));
                Assert.False(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGoS, button, DeviceSlot.Secondary));
            }
        }

        [Fact]
        public void LegionLAndRHoldNothingUntilSetAndTheAllysKeepTheirDefaults()
        {
            foreach (var family in new[] { DeviceButtonFamily.LegionGo, DeviceButtonFamily.LegionGoS })
                foreach (var button in DeviceButtons.Buttons)
                {
                    Assert.Equal(DeviceFunction.None, DeviceButtons.Default(button, DeviceSlot.Hold, family));
                    Assert.Null(DeviceButtons.ForHold(null, family, button, Game));
                    Assert.Null(DeviceButtons.ForHold(null, family, button, null));
                    Assert.Equal(DeviceButtons.Default(button, DeviceSlot.Press), DeviceButtons.Default(button, DeviceSlot.Press, family));
                }
            // The Allys: as without a family.
            foreach (var family in new[] { DeviceButtonFamily.Ally, DeviceButtonFamily.XboxAlly })
                foreach (var button in DeviceButtons.Buttons)
                    foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold, DeviceSlot.Secondary })
                        Assert.Equal(DeviceButtons.Default(button, slot), DeviceButtons.Default(button, slot, family));
            Assert.Equal(Of(HoldShortcuts.QuickMenu), DeviceButtons.Default(CC, DeviceSlot.Hold));
            Assert.Equal(Of(HoldShortcuts.TaskView), DeviceButtons.Default(Lib, DeviceSlot.Hold));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForHold(null, DeviceButtonFamily.Ally, Lib, Game));
        }

        [Fact]
        public void ALegionHoldResolvesThroughTheThreeMaps()
        {
            const DeviceButtonFamily go = DeviceButtonFamily.LegionGo;
            // Nothing is what not set means in the Global map on a Legion: not kept there.
            var s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Hold, DeviceFunction.None, go);
            Assert.Null(s);
            s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Hold, Of(HoldShortcuts.QuickMenu), go);
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(s, go, CC, null));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(s, go, CC, Game));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot), go);
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForHold(s, go, CC, Game));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, DeviceFunction.None);
            Assert.Null(DeviceButtons.ForHold(s, go, CC, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForHold(s, go, CC, OtherGame));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(s, go, CC, null));
            // Legion R's hold is untouched.
            Assert.Null(DeviceButtons.ForHold(s, go, Lib, Game));
        }

        [Fact]
        public void AHoldIsSetAnywhereWhenAnyMapGivesItSomethingToDo()
        {
            const DeviceButtonFamily go = DeviceButtonFamily.LegionGo;
            Assert.False(DeviceButtons.HoldSetAnywhere(null, go, CC));
            // Nothing set to nothing, and a press, don't count.
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Hold, DeviceFunction.None, go);
            s = DeviceButtons.WithBase(s, false, CC, DeviceSlot.Press, Of(HoldShortcuts.TaskView), go);
            Assert.False(DeviceButtons.HoldSetAnywhere(s, go, CC));
            // One game's own map is enough, for every context alike.
            var game = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, DeviceFunction.Keyboard(CtrlA));
            Assert.True(DeviceButtons.HoldSetAnywhere(game, go, CC));
            Assert.False(DeviceButtons.HoldSetAnywhere(game, go, Lib));
            Assert.True(DeviceButtons.HoldSetAnywhere(DeviceButtons.WithBase(s, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot), go), go, Lib));
            Assert.True(DeviceButtons.HoldSetAnywhere(DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Hold, Of(DeviceButtons.Menu), go), DeviceButtonFamily.LegionGoS, Lib));
            // The back buttons have no hold to set.
            Assert.False(DeviceButtons.HoldSetAnywhere(DeviceButtons.WithBase(null, false, DeviceButtons.Y1, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot)), go, DeviceButtons.Y1));
        }

        [Fact]
        public void TheAllyHasEverySlotButTheCommandCenterHold()
        {
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, CC, DeviceSlot.Press));
            Assert.False(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, CC, DeviceSlot.Hold));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, CC, DeviceSlot.Secondary));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, Lib, DeviceSlot.Press));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, Lib, DeviceSlot.Hold));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.Ally, Lib, DeviceSlot.Secondary));
        }

        [Fact]
        public void TheXboxAllyHasEverySlot()
        {
            foreach (var button in DeviceButtons.Buttons)
            {
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, button, DeviceSlot.Press));
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, button, DeviceSlot.Hold));
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, button, DeviceSlot.Secondary));
            }
        }

        [Fact]
        public void NoFamilyMeansNoButtonApplies()
        {
            foreach (var code in new[] { ArmouryCrateCode, LibraryCode, CommandCenterCode })
                Assert.False(DeviceButtons.Applies(code, null, scarlettControl: true, thirdPartyHasButtons: false));
        }

        [Fact]
        public void TheXboxAllyButtonsApplyOnlyWhileScarlettIsInControl()
        {
            Assert.False(DeviceButtons.Applies(LibraryCode, DeviceButtonFamily.XboxAlly, false, false));
            Assert.False(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.XboxAlly, false, false));
            Assert.True(DeviceButtons.Applies(LibraryCode, DeviceButtonFamily.XboxAlly, true, false));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.XboxAlly, true, false));
        }

        [Fact]
        public void TheArmouryCrateCodeAppliesWithoutScarlettsControl()
        {
            Assert.True(DeviceButtons.Applies(ArmouryCrateCode, DeviceButtonFamily.Ally, false, false));
            Assert.True(DeviceButtons.Applies(ArmouryCrateCode, DeviceButtonFamily.XboxAlly, false, false));
            Assert.False(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.Ally, false, false));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.Ally, true, false));
        }

        [Fact]
        public void AThirdPartyAppInControlKeepsTheLibrarySlotButNotCommandCenter()
        {
            Assert.False(DeviceButtons.Applies(ArmouryCrateCode, DeviceButtonFamily.Ally, true, thirdPartyHasButtons: true));
            Assert.False(DeviceButtons.Applies(LibraryCode, DeviceButtonFamily.XboxAlly, true, thirdPartyHasButtons: true));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.XboxAlly, true, thirdPartyHasButtons: true));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.Ally, true, thirdPartyHasButtons: true));
        }

        [Fact]
        public void TheLegionGoButtonsApplyOnlyWhileScarlettIsInControl()
        {
            Assert.False(DeviceButtons.Applies(LibraryCode, DeviceButtonFamily.LegionGo, false, false));
            Assert.False(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.LegionGo, false, false));
            Assert.False(DeviceButtons.Applies(ArmouryCrateCode, DeviceButtonFamily.LegionGo, false, false));
            Assert.True(DeviceButtons.Applies(LibraryCode, DeviceButtonFamily.LegionGo, true, false));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.LegionGo, true, false));
        }

        [Fact]
        public void AnUnrelatedCodeNeverApplies()
        {
            Assert.False(DeviceButtons.Applies(OtherCode, DeviceButtonFamily.XboxAlly, true, false));
            Assert.False(DeviceButtons.Applies(OtherCode, DeviceButtonFamily.Ally, true, false));
            Assert.False(DeviceButtons.Applies(OtherCode, DeviceButtonFamily.LegionGo, true, false));
        }

        [Fact]
        public void TheFamilyFollowsTheHardware()
        {
            Assert.Equal<DeviceButtonFamily?>(DeviceButtonFamily.XboxAlly, DeviceButtons.FamilyFor(ally: true, hasXboxButton: true, legion: false, livingRoom: false));
            Assert.Equal<DeviceButtonFamily?>(DeviceButtonFamily.Ally, DeviceButtons.FamilyFor(ally: true, hasXboxButton: false, legion: false, livingRoom: false));
            Assert.Equal<DeviceButtonFamily?>(DeviceButtonFamily.LegionGo, DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: true, livingRoom: false));
            Assert.Null(DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: false, livingRoom: false));
        }

        [Fact]
        public void ALivingRoomPcHasNoFamily()
        {
            Assert.Null(DeviceButtons.FamilyFor(ally: true, hasXboxButton: true, legion: false, livingRoom: true));
            Assert.Null(DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: true, livingRoom: true));
        }

        [Fact]
        public void TheXboxAllyNamesArmouryCrateOnTheLeftAndLibraryOnTheRight()
        {
            Assert.Equal("DeviceButtonArmouryCrate", DeviceButtons.NameKey(DeviceButtonFamily.XboxAlly, CC));
            Assert.Equal("DeviceButtonLibrary", DeviceButtons.NameKey(DeviceButtonFamily.XboxAlly, Lib));
            Assert.True(DeviceButtons.IsLeft(DeviceButtonFamily.XboxAlly, CC));
            Assert.False(DeviceButtons.IsLeft(DeviceButtonFamily.XboxAlly, Lib));
        }

        [Fact]
        public void TheAllyNamesCommandCenterOnTheLeftAndArmouryCrateOnTheRight()
        {
            Assert.Equal("DeviceButtonCommandCenter", DeviceButtons.NameKey(DeviceButtonFamily.Ally, CC));
            Assert.Equal("DeviceButtonArmouryCrate", DeviceButtons.NameKey(DeviceButtonFamily.Ally, Lib));
            Assert.True(DeviceButtons.IsLeft(DeviceButtonFamily.Ally, CC));
            Assert.False(DeviceButtons.IsLeft(DeviceButtonFamily.Ally, Lib));
        }

        [Fact]
        public void TheLegionGoNamesLegionLOnTheLeftAndLegionROnTheRight()
        {
            // Legion L is the Command Center slot (Scarlett's menu by default), Legion R the Library slot.
            Assert.Equal("DeviceButtonLegionL", DeviceButtons.NameKey(DeviceButtonFamily.LegionGo, CC));
            Assert.Equal("DeviceButtonLegionR", DeviceButtons.NameKey(DeviceButtonFamily.LegionGo, Lib));
            Assert.True(DeviceButtons.IsLeft(DeviceButtonFamily.LegionGo, CC));
            Assert.False(DeviceButtons.IsLeft(DeviceButtonFamily.LegionGo, Lib));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(null, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(DeviceButtons.OpenLibrary), Resolve(null, Lib, DeviceSlot.Press, null));
        }

        // ------------------------------------------------------------------ the menu warning

        [Fact]
        public void TheDefaultPressRunsTheMenuActionInBothMaps()
        {
            Assert.True(DeviceButtons.PressOpensMenu(null, Game));
            Assert.True(DeviceButtons.PressOpensMenu(null, null));
        }

        [Fact]
        public void AGlobalWidgetShortcutTakesTheMenuPressEverywhereUnlessInGamesKeepsIt()
        {
            var settings = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(DeviceButtons.Widget));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Widget),
                DeviceButtons.ForPress(settings, DeviceButtonFamily.XboxAlly, CC, null, false));
            Assert.False(DeviceButtons.PressOpensMenu(settings, Game));

            settings = DeviceButtons.WithBase(settings, true, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));
            Assert.True(DeviceButtons.PressOpensMenu(settings, Game));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Widget),
                DeviceButtons.ForPress(settings, DeviceButtonFamily.XboxAlly, CC, null, false));
        }

        [Fact]
        public void ThePressNoLongerOpensTheMenuOnceTheInGamesPressChanges()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.False(DeviceButtons.PressOpensMenu(s, Game));
            s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, DeviceFunction.Keyboard(CtrlA));
            Assert.False(DeviceButtons.PressOpensMenu(s, Game));
        }

        [Fact]
        public void AGameWhosePressIsTheMenuStillOpensIt()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));
            Assert.True(DeviceButtons.PressOpensMenu(s, Game));
            Assert.False(DeviceButtons.PressOpensMenu(s, OtherGame));
        }

        // ------------------------------------------------------------------ changing

        [Fact]
        public void AGlobalValueEqualToTheDefaultIsNotStored()
        {
            Assert.Null(DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(DeviceButtons.Menu)));
            Assert.Null(DeviceButtons.WithBase(null, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.TaskView)));

            var s = DeviceButtons.WithBase(null, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithBase(s, false, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));
            Assert.NotNull(s);
            Assert.False(s!.Global.ContainsKey(CC));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, null));
        }

        [Fact]
        public void AnInGamesValueEqualToTheDefaultIsStored()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));
            Assert.NotNull(s);
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            Assert.Equal(0, DeviceButtons.ChangeCount(s, false, null));
        }

        [Fact]
        public void ANullBaseValueReturnsToTheDefault()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.Null(DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, null));

            s = DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, null);
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Null(DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
        }

        [Fact]
        public void AGameValueEqualToTheInGamesMapsIsKeptThroughALaterChange()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.True(DeviceButtons.HasGameMap(s, Game));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.GameOwn(s, Game, CC, DeviceSlot.Press));

            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Press, OtherGame));
        }

        [Fact]
        public void ANullGameValueInheritsAgainAndDropsTheEmptyGame()
        {
            var s = DeviceButtons.WithGame(null, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.Null(DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, null));

            s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, null);
            Assert.NotNull(s);
            Assert.False(s!.Games.ContainsKey(Game));
            Assert.False(DeviceButtons.HasGameMap(s, Game));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
        }

        [Fact]
        public void AGlobalSecondaryOfNothingOrNullIsRemoved()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            Assert.NotNull(s);
            Assert.Null(DeviceButtons.WithGlobal(s, CC, DeviceSlot.Secondary, DeviceFunction.None));
            Assert.Null(DeviceButtons.WithGlobal(s, CC, DeviceSlot.Secondary, null));
            Assert.Null(DeviceButtons.WithGlobal(null, Lib, DeviceSlot.Secondary, DeviceFunction.None));
        }

        [Fact]
        public void WithoutBaseClearsOnlyThatMap()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, false, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));

            var cleared = DeviceButtons.WithoutBase(s, true);
            // In games cleared follows Global again.
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(cleared, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(cleared, CC, DeviceSlot.Press, null));
            Assert.Null(DeviceButtons.WithoutBase(cleared, false));
        }

        [Fact]
        public void WithoutGameRemovesOnlyThatGamesMap()
        {
            var s = DeviceButtons.WithGame(null, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithGame(s, OtherGame, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));

            var removed = DeviceButtons.WithoutGame(s, Game);
            Assert.False(DeviceButtons.HasGameMap(removed, Game));
            Assert.True(DeviceButtons.HasGameMap(removed, OtherGame));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(removed, CC, DeviceSlot.Press, Game));
            Assert.Null(DeviceButtons.WithoutGame(removed, OtherGame));
        }

        [Fact]
        public void ChangeCountCountsTheSlotsAMapSets()
        {
            Assert.Equal(0, DeviceButtons.ChangeCount(null, true, null));

            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Press, DeviceFunction.None);
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Press, Of(DeviceButtons.Menu));
            s = DeviceButtons.WithGame(s, Game, Lib, DeviceSlot.Hold, DeviceFunction.Keyboard(CtrlA));

            Assert.Equal(3, DeviceButtons.ChangeCount(s, true, null));
            Assert.Equal(0, DeviceButtons.ChangeCount(s, false, null));
            Assert.Equal(2, DeviceButtons.ChangeCount(s, false, Game));
            Assert.Equal(0, DeviceButtons.ChangeCount(s, true, OtherGame));
        }

        [Fact]
        public void HasGameMapIsTrueOnlyForAGameWithItsOwnSetting()
        {
            Assert.False(DeviceButtons.HasGameMap(null, Game));
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.False(DeviceButtons.HasGameMap(s, Game));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            Assert.True(DeviceButtons.HasGameMap(s, Game));
            Assert.False(DeviceButtons.HasGameMap(s, OtherGame));
        }

        // ------------------------------------------------------------------ immutability

        [Fact]
        public void WithBaseLeavesTheSettingsPassedInUnchanged()
        {
            var original = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot))!;

            var next = DeviceButtons.WithBase(original, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.NotSame(original, next);
            Assert.Equal(HoldShortcuts.Screenshot, original.InGames[CC].Press!.Action);

            // Changing another slot still copies the untouched entries rather than sharing them.
            next = DeviceButtons.WithBase(original, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            Assert.NotSame(original, next);
            Assert.NotSame(original.InGames[CC], next!.InGames[CC]);
            Assert.NotSame(original.InGames[CC].Press, next.InGames[CC].Press);
            Assert.False(original.InGames.ContainsKey(Lib));

            Assert.Null(DeviceButtons.WithBase(original, true, CC, DeviceSlot.Press, null));
            Assert.Equal(HoldShortcuts.Screenshot, original.InGames[CC].Press!.Action);
        }

        [Fact]
        public void WithGameLeavesTheSettingsPassedInUnchanged()
        {
            var original = DeviceButtons.WithGame(null, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot))!;

            var next = DeviceButtons.WithGame(original, Game, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.NotSame(original, next);
            Assert.NotSame(original.Games[Game], next!.Games[Game]);
            Assert.Equal(HoldShortcuts.Screenshot, original.Games[Game][CC].Press!.Action);

            next = DeviceButtons.WithGame(original, OtherGame, CC, DeviceSlot.Press, Of(HoldShortcuts.Record));
            Assert.NotSame(original, next);
            Assert.False(original.Games.ContainsKey(OtherGame));

            Assert.Null(DeviceButtons.WithGame(original, Game, CC, DeviceSlot.Press, null));
            Assert.True(original.Games.ContainsKey(Game));
        }

        [Fact]
        public void SettingASecondaryLeavesTheSettingsPassedInUnchanged()
        {
            var original = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot))!;

            var next = DeviceButtons.WithGlobal(original, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Record));
            Assert.NotSame(original, next);
            Assert.NotSame(original.Global[CC].Secondary, next!.Global[CC].Secondary);
            Assert.Equal(HoldShortcuts.Screenshot, original.Global[CC].Secondary!.Action);

            next = DeviceButtons.WithGlobal(original, Lib, DeviceSlot.Secondary, DeviceFunction.Keyboard(CtrlA));
            Assert.NotSame(original, next);
            Assert.False(original.Global.ContainsKey(Lib));

            next = DeviceButtons.WithGame(original, Game, CC, DeviceSlot.Secondary, DeviceFunction.None);
            Assert.False(original.Games.ContainsKey(Game));

            Assert.Null(DeviceButtons.WithGlobal(original, CC, DeviceSlot.Secondary, null));
            Assert.NotNull(original.Global[CC].Secondary);
        }

        [Fact]
        public void WithoutBaseAndWithoutGameLeaveTheSettingsPassedInUnchanged()
        {
            var original = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            original = DeviceButtons.WithGame(original, Game, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record))!;

            var next = DeviceButtons.WithoutBase(original, true);
            Assert.NotSame(original, next);
            Assert.True(original.InGames.ContainsKey(CC));

            next = DeviceButtons.WithoutGame(original, Game);
            Assert.NotSame(original, next);
            Assert.True(original.Games.ContainsKey(Game));
        }

        // ------------------------------------------------------------------ migrating

        [Fact]
        public void MigratingNothingGivesNothing()
        {
            Assert.Null(DeviceButtons.Migrate(null, null, null));
            Assert.Null(DeviceButtons.Migrate(new Dictionary<string, string>(), new Dictionary<string, string>(), null));
        }

        [Fact]
        public void AnOldHoldLandsInBothBaseMaps()
        {
            var s = DeviceButtons.Migrate(null, Saved((Lib, HoldShortcuts.Screenshot)), null);
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseOwn(s, true, Lib, DeviceSlot.Hold));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseOwn(s, false, Lib, DeviceSlot.Hold));
            Assert.Null(DeviceButtons.BaseOwn(s, true, Lib, DeviceSlot.Press));
            Assert.Null(DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Hold));
        }

        [Fact]
        public void AnOldPressLandsInBothBaseMaps()
        {
            var s = DeviceButtons.Migrate(Saved((CC, HoldShortcuts.GameBar)), null, null);
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar), DeviceButtons.BaseOwn(s, false, CC, DeviceSlot.Press));
            Assert.False(DeviceButtons.PressOpensMenu(s, Game));
        }

        [Fact]
        public void AnOldPressOfNothingLandsInBothBaseMaps()
        {
            var s = DeviceButtons.Migrate(Saved((CC, HoldShortcuts.Nothing)), null, null);
            Assert.Equal<DeviceFunction?>(DeviceFunction.None, DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            Assert.Equal<DeviceFunction?>(DeviceFunction.None, DeviceButtons.BaseOwn(s, false, CC, DeviceSlot.Press));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, false));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, null, false));
        }

        [Fact]
        public void AnOldDefaultPressWritesNothingAndKeepsTheContextDefaults()
        {
            var s = DeviceButtons.Migrate(Saved((CC, "default"), (Lib, "default")), null, null);
            Assert.Null(s);
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(DeviceButtons.OpenLibrary), Resolve(s, Lib, DeviceSlot.Press, Game));
        }

        [Fact]
        public void AnUnknownOldValueWritesNothing()
        {
            Assert.Null(DeviceButtons.Migrate(Saved((CC, "teleport")), Saved((Lib, "teleport")), null));
        }

        [Fact]
        public void AnOldHoldEqualToTheDefaultWritesNothing()
        {
            Assert.Null(DeviceButtons.Migrate(null, Saved((CC, HoldShortcuts.QuickMenu), (Lib, HoldShortcuts.TaskView)), null));
        }

        [Fact]
        public void AnExistingMapValueIsNotOverwritten()
        {
            var existing = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            var s = DeviceButtons.Migrate(null, Saved((Lib, HoldShortcuts.Screenshot)), existing);

            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Record), DeviceButtons.BaseOwn(s, true, Lib, DeviceSlot.Hold));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseOwn(s, false, Lib, DeviceSlot.Hold));
            Assert.Null(DeviceButtons.BaseOwn(existing, false, Lib, DeviceSlot.Hold));
        }

        [Fact]
        public void BothPressesAndHoldsMigrateAtOnce()
        {
            var s = DeviceButtons.Migrate(
                Saved((CC, HoldShortcuts.Screenshot), (Lib, HoldShortcuts.Nothing)),
                Saved((CC, HoldShortcuts.Keyboard), (Lib, HoldShortcuts.TaskManager)),
                null);

            foreach (bool inGames in new[] { true, false })
            {
                Assert.Equal(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseValue(s, inGames, CC, DeviceSlot.Press));
                Assert.Equal(DeviceFunction.None, DeviceButtons.BaseValue(s, inGames, Lib, DeviceSlot.Press));
                Assert.Equal(Of(HoldShortcuts.Keyboard), DeviceButtons.BaseValue(s, inGames, CC, DeviceSlot.Hold));
                Assert.Equal(Of(HoldShortcuts.TaskManager), DeviceButtons.BaseValue(s, inGames, Lib, DeviceSlot.Hold));
                Assert.Equal(4, DeviceButtons.ChangeCount(s, inGames, null));
            }
        }

        [Fact]
        public void MigratedSettingsResolveTheSameInEveryContext()
        {
            var s = DeviceButtons.Migrate(
                Saved((CC, HoldShortcuts.Record), (Lib, HoldShortcuts.GameBar)),
                Saved((CC, HoldShortcuts.Screenshot), (Lib, HoldShortcuts.Nothing)),
                null);

            foreach (var button in DeviceButtons.Buttons)
                foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold })
                {
                    var inGames = Resolve(s, button, slot, Game);
                    Assert.Equal(inGames, Resolve(s, button, slot, null));
                    Assert.Equal(inGames, Resolve(s, button, slot, OtherGame));
                }
            Assert.False(DeviceButtons.HasGameMap(s, Game));
        }

        // ── Maps from before the Global map (version 0) ──

        /// <summary>Settings as a build with In games and Outside games side by side saved them.</summary>
        private static DeviceButtonSettings Version0(Dictionary<string, DeviceButtonSlots>? inGames = null, Dictionary<string, DeviceButtonSlots>? outside = null,
            Dictionary<string, Dictionary<string, DeviceButtonSlots>>? games = null, Dictionary<string, DeviceButtonFunction>? secondary = null) => new()
        {
            InGames = inGames ?? new(),
            Global = outside ?? new(),
            Games = games ?? new(),
            LegacySecondary = secondary ?? new(),
        };

        private static DeviceButtonSlots Slots(string? press = null, string? hold = null) => new()
        {
            Press = press == null ? null : new DeviceButtonFunction { Action = press },
            Hold = hold == null ? null : new DeviceButtonFunction { Action = hold },
        };

        /// <summary>What a press or hold did in a context under version 0: a game's own, else the base map for the context, else the default.</summary>
        private static DeviceFunction OldResolve(DeviceButtonSettings s, string button, DeviceSlot slot, string? gameKey)
        {
            if (gameKey != null && DeviceButtons.GameOwn(s, gameKey, button, slot) is { } own) return own;
            return DeviceButtons.BaseOwn(s, gameKey != null, button, slot) ?? DeviceButtons.Default(button, slot);
        }

        [Fact]
        public void NewSettingsAreMadeAtTheCurrentVersion()
        {
            var s = DeviceButtons.WithBase(null, false, CC, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.Equal(DeviceButtons.CurrentVersion, s!.Version);
            Assert.Same(s, DeviceButtons.Upgrade(s, legionGo: true));
            Assert.Null(DeviceButtons.Upgrade(null, legionGo: false));
        }

        [Fact]
        public void UpgradingKeepsWhatEveryButtonDoesInEveryContext()
        {
            var old = Version0(
                inGames: new() { [Lib] = Slots(press: HoldShortcuts.Screenshot) },
                outside: new() { [CC] = Slots(press: HoldShortcuts.Record, hold: HoldShortcuts.Keyboard), [Lib] = Slots(press: HoldShortcuts.TaskManager) },
                games: new() { [Game] = new() { [CC] = Slots(hold: HoldShortcuts.Screenshot) } });

            var s = DeviceButtons.Upgrade(old, legionGo: false);

            Assert.Equal(DeviceButtons.CurrentVersion, s!.Version);
            foreach (var button in DeviceButtons.Buttons)
                foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold })
                    foreach (var context in new[] { Game, OtherGame, null })
                        Assert.Equal(OldResolve(old, button, slot, context), Resolve(s, button, slot, context));
            // The Outside games values in games went to their defaults, now written into In games.
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Press));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Hold));
            // The In games value of its own stays as it was.
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseOwn(s, true, Lib, DeviceSlot.Press));
            // The old settings are left as they were.
            Assert.Equal(0, old.Version);
            Assert.False(old.InGames.ContainsKey(CC));
        }

        [Fact]
        public void UpgradingOnlyStampsSettingsWithoutAnOutsideGamesValue()
        {
            var old = Version0(inGames: new() { [CC] = Slots(press: HoldShortcuts.Screenshot) }, secondary: new() { [Lib] = new DeviceButtonFunction { Action = HoldShortcuts.Record } });
            var s = DeviceButtons.Upgrade(old, legionGo: false);

            Assert.Equal(DeviceButtons.CurrentVersion, s!.Version);
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            // The one old secondary is the Global map's now: its only change.
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, null));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Record), DeviceButtons.BaseOwn(s, false, Lib, DeviceSlot.Secondary));
            Assert.Equal(Of(HoldShortcuts.Record), DeviceButtons.SecondaryOf(s, Lib));
        }

        [Fact]
        public void UpgradingOnALegionGoKeepsEachChoiceWithItsButton()
        {
            // Version 0 on a Legion Go: Legion L was the Library slot, Legion R the Command Center slot.
            var old = Version0(
                inGames: new() { [Lib] = Slots(press: HoldShortcuts.Screenshot) },
                outside: new() { [CC] = Slots(press: HoldShortcuts.Record) },
                games: new() { [Game] = new() { [CC] = Slots(press: HoldShortcuts.TaskManager), [Lib] = Slots(press: DeviceButtons.Nothing) } });

            var s = DeviceButtons.Upgrade(old, legionGo: true);

            // Each choice made for Legion L (then the Library slot) is now in the Command Center slot, and Legion R's
            // the other way round, in every map. Where nothing was chosen for a button it gets its new default.
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Press, OtherGame));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, null)); // Legion L's new default
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, Lib, DeviceSlot.Press, OtherGame)); // Legion R still opens the menu in games
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, Lib, DeviceSlot.Press, null));
            Assert.Equal(DeviceFunction.None, Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(s, Lib, DeviceSlot.Press, Game));
        }

        [Fact]
        public void UpgradingOnALegionGoMovesTheSecondaryWithItsButton()
        {
            var old = Version0(secondary: new() { [CC] = new DeviceButtonFunction { Action = HoldShortcuts.Screenshot } });
            var s = DeviceButtons.Upgrade(old, legionGo: true);

            Assert.Equal(Of(HoldShortcuts.Screenshot), DeviceButtons.SecondaryOf(s, Lib));
            Assert.Equal(DeviceFunction.None, DeviceButtons.SecondaryOf(s, CC));
        }

        [Fact]
        public void UpgradingFromVersion1MovesTheSecondariesIntoTheGlobalMap()
        {
            var old = new DeviceButtonSettings
            {
                Version = 1,
                Global = new() { [CC] = Slots(press: HoldShortcuts.Record) },
                InGames = new() { [CC] = Slots(hold: HoldShortcuts.TaskView) },
                Games = new() { [Game] = new() { [Lib] = Slots(press: HoldShortcuts.Keyboard) } },
                LegacySecondary = new()
                {
                    [CC] = new DeviceButtonFunction { Action = HoldShortcuts.Screenshot },
                    [Lib] = new DeviceButtonFunction { Key = CtrlA },
                    [DeviceButtons.Y1] = new DeviceButtonFunction { Action = DeviceButtons.Nothing },
                    [DeviceButtons.Y2] = Unknown(),
                },
            };

            // Version 1 already had Legion L and R in their slots: nothing is swapped, on a Legion Go either.
            var s = DeviceButtons.Upgrade(old, legionGo: true);

            Assert.Equal(DeviceButtons.CurrentVersion, s!.Version);
            Assert.Null(s.LegacySecondary);
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.BaseOwn(s, false, CC, DeviceSlot.Secondary));
            Assert.Equal<DeviceFunction?>(DeviceFunction.Keyboard(CtrlA), DeviceButtons.BaseOwn(s, false, Lib, DeviceSlot.Secondary));
            // Nothing and an unknown value were never run: not kept.
            Assert.Null(DeviceButtons.BaseOwn(s, false, DeviceButtons.Y1, DeviceSlot.Secondary));
            Assert.Null(DeviceButtons.BaseOwn(s, false, DeviceButtons.Y2, DeviceSlot.Secondary));
            // Every context gets the same secondary as before, and the presses and holds are untouched.
            foreach (var context in new[] { Game, OtherGame, null })
            {
                Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, CC, DeviceSlot.Secondary, context));
                Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, Lib, DeviceSlot.Secondary, context));
            }
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(s, CC, DeviceSlot.Hold, OtherGame));
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, Lib, DeviceSlot.Press, Game));
            Assert.Null(DeviceButtons.BaseOwn(s, true, CC, DeviceSlot.Secondary));
            Assert.Equal(3, DeviceButtons.ChangeCount(s, false, null));
            // The old settings are left as they were, and a second upgrade changes nothing.
            Assert.Equal(1, old.Version);
            Assert.Equal(4, old.LegacySecondary!.Count);
            Assert.Null(old.Global[CC].Secondary);
            Assert.Same(s, DeviceButtons.Upgrade(s, legionGo: true));
        }

        [Fact]
        public void UpgradingKeepsASecondaryTheGlobalMapAlreadyHas()
        {
            var old = new DeviceButtonSettings
            {
                Version = 1,
                Global = new() { [CC] = new DeviceButtonSlots { Secondary = new DeviceButtonFunction { Action = HoldShortcuts.Record } } },
                LegacySecondary = new() { [CC] = new DeviceButtonFunction { Action = HoldShortcuts.Screenshot } },
            };
            var s = DeviceButtons.Upgrade(old, legionGo: false);
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Secondary, null));
        }

        [Fact]
        public void UpgradingOnlySecondariesThatDoNothingGivesNothing()
        {
            var old = new DeviceButtonSettings { Version = 1, LegacySecondary = new() { [CC] = new DeviceButtonFunction { Action = DeviceButtons.Nothing } } };
            Assert.Null(DeviceButtons.Upgrade(old, legionGo: false));
        }

        [Fact]
        public void UpgradingTwiceChangesNothingMore()
        {
            var old = Version0(
                inGames: new() { [Lib] = Slots(press: HoldShortcuts.Screenshot) },
                outside: new() { [CC] = Slots(press: HoldShortcuts.Record) });

            var once = DeviceButtons.Upgrade(old, legionGo: true);
            var twice = DeviceButtons.Upgrade(once, legionGo: true);

            Assert.Same(once, twice);
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(twice, CC, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(twice, Lib, DeviceSlot.Press, null));
        }

        [Fact]
        public void UpgradingSettingsWithNothingLeftGivesNothing()
        {
            Assert.Null(DeviceButtons.Upgrade(Version0(), legionGo: true));
        }

        // ── Setup and update screens (one hold per button, everywhere) ──

        [Fact]
        public void TheSetupScreenReadsItsHoldsAsTheInGamesMapHasThem()
        {
            Assert.Null(DeviceButtons.SetupHolds(null));

            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            s = DeviceButtons.WithBase(s, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Keyboard)); // In games stands against it
            s = DeviceButtons.WithBase(s, false, CC, DeviceSlot.Hold, Of(HoldShortcuts.Record)); // In games follows it
            var holds = DeviceButtons.SetupHolds(s);

            Assert.NotNull(holds);
            Assert.Equal(HoldShortcuts.Screenshot, HoldShortcuts.ActionFor(Lib, holds));
            Assert.Equal(HoldShortcuts.Record, HoldShortcuts.ActionFor(CC, holds));
        }

        [Fact]
        public void AHoldTheSetupScreenCannotShowReadsAsTheDefault()
        {
            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, DeviceFunction.Keyboard(CtrlA));
            s = DeviceButtons.WithBase(s, true, CC, DeviceSlot.Hold, Of(DeviceButtons.Widget));

            Assert.Null(DeviceButtons.SetupHolds(s));
        }

        [Fact]
        public void AHoldChangedOnTheSetupScreenGoesIntoGlobalAndInGamesFollowsIt()
        {
            var before = DeviceButtons.SetupHolds(null);
            var after = HoldShortcuts.With(before, Lib, HoldShortcuts.Keyboard);
            var s = DeviceButtons.WithSetupHolds(null, before, after);

            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, Lib, DeviceSlot.Hold, Game));
            Assert.Equal(Of(HoldShortcuts.Keyboard), Resolve(s, Lib, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.QuickMenu), Resolve(s, CC, DeviceSlot.Hold, Game));

            // An In games hold of its own gives way too: the screen's choice applies everywhere.
            var own = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            var next = DeviceButtons.WithSetupHolds(own, DeviceButtons.SetupHolds(own), HoldShortcuts.With(DeviceButtons.SetupHolds(own), Lib, HoldShortcuts.Screenshot));
            Assert.Null(DeviceButtons.BaseOwn(next, true, Lib, DeviceSlot.Hold));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(next, Lib, DeviceSlot.Hold, Game));
        }

        [Fact]
        public void AHoldLeftAloneOnTheSetupScreenKeepsWhatTheMapsSay()
        {
            // A key in games, something else outside, a game of its own: none of it is the screen's to change.
            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, DeviceFunction.Keyboard(CtrlA));
            s = DeviceButtons.WithBase(s, false, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Record));
            s = DeviceButtons.WithGame(s, Game, CC, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            var before = DeviceButtons.SetupHolds(s);
            var after = HoldShortcuts.With(before, CC, HoldShortcuts.TaskManager);
            var next = DeviceButtons.WithSetupHolds(s, before, after);

            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(next, Lib, DeviceSlot.Hold, OtherGame));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(next, Lib, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(next, CC, DeviceSlot.Hold, OtherGame));
            Assert.Equal(Of(HoldShortcuts.TaskManager), Resolve(next, CC, DeviceSlot.Hold, null));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(next, CC, DeviceSlot.Hold, Game)); // the game's own stays
        }

        [Fact]
        public void TheSetupScreenWithNothingChangedChangesNothing()
        {
            var s = DeviceButtons.WithBase(null, true, Lib, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            var holds = DeviceButtons.SetupHolds(s);

            Assert.Same(s, DeviceButtons.WithSetupHolds(s, holds, holds));
            Assert.Null(DeviceButtons.WithSetupHolds(null, null, null));
        }

        // ── The Xbox Allys' Xbox button ──

        private const string Xbox = DeviceButtons.Xbox;
        private static DeviceFunction Windows => DeviceFunction.LeftToWindows;

        [Fact]
        public void TheXboxButtonIsLeftToWindowsByDefault()
        {
            Assert.Equal(Windows, DeviceButtons.Default(Xbox, DeviceSlot.Press));
            Assert.Equal(Windows, DeviceButtons.Default(Xbox, DeviceSlot.Hold));
            Assert.Equal(DeviceFunction.None, DeviceButtons.Default(Xbox, DeviceSlot.Secondary));
            Assert.Equal(Windows, Resolve(null, Xbox, DeviceSlot.Press, Game));
            Assert.Equal(Windows, Resolve(null, Xbox, DeviceSlot.Hold, null));
        }

        [Fact]
        public void WhileTheXboxButtonIsNotFreeItsWindowsRunsNothing()
        {
            Assert.Null(DeviceButtons.ForPress(null, DeviceButtonFamily.XboxAlly, Xbox, Game, false));
            Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, Xbox, null));
            Assert.Null(DeviceButtons.ForPress(null, DeviceButtonFamily.XboxAlly, Xbox, Game, false, quickAccess: true));
        }

        [Fact]
        public void WhileTheXboxButtonIsFreeItsWindowsDoesWhatWindowsWould()
        {
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar),
                DeviceButtons.ForPress(null, DeviceButtonFamily.XboxAlly, Xbox, Game, false, quickAccess: false, systemButtonFree: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView),
                DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, Xbox, null, quickAccess: false, systemButtonFree: true));
            // With Quick access in place of Game Bar the press opens Quick access; the hold stays Task View.
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu),
                DeviceButtons.ForPress(null, DeviceButtonFamily.XboxAlly, Xbox, null, false, quickAccess: true, systemButtonFree: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView),
                DeviceButtons.ForHold(null, DeviceButtonFamily.XboxAlly, Xbox, Game, quickAccess: true, systemButtonFree: true));
        }

        [Fact]
        public void OnlyTheXboxButtonOffersWindows()
        {
            Assert.True(DeviceButtons.IsChoice(Xbox, DeviceButtons.Windows));
            Assert.False(DeviceButtons.IsChoice(CC, DeviceButtons.Windows));
            Assert.False(DeviceButtons.IsChoice(Lib, DeviceButtons.Windows));
            Assert.False(DeviceButtons.IsKnownAction(DeviceButtons.Windows));
            // The Xbox button has every other choice too.
            Assert.True(DeviceButtons.IsChoice(Xbox, DeviceButtons.Widget));
            Assert.True(DeviceButtons.IsChoice(Xbox, HoldShortcuts.TaskView));
            Assert.True(DeviceButtons.IsChoice(Xbox, DeviceButtons.Nothing));
        }

        [Fact]
        public void ASavedWindowsOnAnotherButtonReadsAsTheDefault()
        {
            var s = new DeviceButtonSettings
            {
                InGames = new()
                {
                    [CC] = new DeviceButtonSlots { Press = new DeviceButtonFunction { Action = DeviceButtons.Windows } },
                    [Xbox] = new DeviceButtonSlots { Press = new DeviceButtonFunction { Action = DeviceButtons.Windows } },
                },
            };
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, CC, DeviceSlot.Press, Game));
            Assert.Equal(Windows, Resolve(s, Xbox, DeviceSlot.Press, Game));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
        }

        [Fact]
        public void TheXboxButtonIsOnTheXboxAllyOnlyWithAPressAndAHold()
        {
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, Xbox, DeviceSlot.Press));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, Xbox, DeviceSlot.Hold));
            Assert.False(DeviceButtons.SlotExists(DeviceButtonFamily.XboxAlly, Xbox, DeviceSlot.Secondary));
            foreach (var family in new[] { DeviceButtonFamily.Ally, DeviceButtonFamily.LegionGo })
            {
                foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold, DeviceSlot.Secondary })
                    Assert.False(DeviceButtons.SlotExists(family, Xbox, slot));
                Assert.DoesNotContain(Xbox, DeviceButtons.ButtonsOn(family));
            }
            // The Xbox button is listed only while it is free (a driver keeps it from Windows' shell).
            Assert.Equal<string>(new[] { CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.XboxAlly));
            Assert.Equal<string>(new[] { CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.XboxAlly, systemButtonFree: false));
            Assert.Equal<string>(new[] { Xbox, CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.XboxAlly, systemButtonFree: true));
            Assert.Equal<string>(new[] { CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.Ally, systemButtonFree: true));
            Assert.DoesNotContain(Xbox, DeviceButtons.Buttons);
        }

        [Fact]
        public void TheXboxButtonIsNamedAndOnTheLeftAndNeedsNoScarlettControl()
        {
            Assert.Equal("DeviceButtonXbox", DeviceButtons.NameKey(DeviceButtonFamily.XboxAlly, Xbox));
            Assert.True(DeviceButtons.IsLeft(DeviceButtonFamily.XboxAlly, Xbox));
            Assert.False(DeviceButtons.NeedsScarlettControl(DeviceButtonFamily.XboxAlly, Xbox));
        }

        [Fact]
        public void TheXboxButtonsPressFollowsTheMapInFront()
        {
            var s = DeviceButtons.WithBase(null, true, Xbox, DeviceSlot.Press, Of(DeviceButtons.Widget));

            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Widget), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, Game, false));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, null, false));
            // The secondary layer never touches it.
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Widget), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, Game, true));
        }

        [Fact]
        public void AGameCanGiveTheXboxButtonBackToWindows()
        {
            var s = DeviceButtons.WithBase(null, true, Xbox, DeviceSlot.Press, Of(DeviceButtons.Menu));
            s = DeviceButtons.WithGame(s, Game, Xbox, DeviceSlot.Press, Windows);

            Assert.Equal(Windows, Resolve(s, Xbox, DeviceSlot.Press, Game));
            Assert.Equal(Of(DeviceButtons.Menu), Resolve(s, Xbox, DeviceSlot.Press, OtherGame));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar),
                DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, Game, false, systemButtonFree: true));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, Game));
        }

        [Fact]
        public void NothingOnTheXboxButtonsPressRunsNothing()
        {
            var s = DeviceButtons.WithBase(null, false, Xbox, DeviceSlot.Press, DeviceFunction.None);

            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, null, false));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, null, false, quickAccess: true, systemButtonFree: true));
        }

        [Fact]
        public void AnXboxButtonHoldRunsWhateverThePress()
        {
            var s = DeviceButtons.WithBase(null, false, Xbox, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));

            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, Xbox, null));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Xbox, null, false));
        }

        [Fact]
        public void WindowsInTheGlobalMapIsTheDefaultAndNotKept()
        {
            var s = DeviceButtons.WithBase(null, false, Xbox, DeviceSlot.Press, Of(DeviceButtons.Widget));
            Assert.Null(DeviceButtons.WithBase(s, false, Xbox, DeviceSlot.Press, Windows));
        }

        [Fact]
        public void TheOldSettingsAndTheSetupScreensIgnoreTheXboxButton()
        {
            Assert.Null(DeviceButtons.Migrate(Saved((Xbox, HoldShortcuts.Screenshot)), Saved((Xbox, HoldShortcuts.Record)), null));

            var s = DeviceButtons.WithBase(null, true, Xbox, DeviceSlot.Hold, Of(HoldShortcuts.Screenshot));
            Assert.Null(DeviceButtons.SetupHolds(s));
            Assert.Same(s, DeviceButtons.WithSetupHolds(s, null, Saved((Xbox, HoldShortcuts.Record))));
        }

        // ── Quick access instead of Game Bar ──

        [Fact]
        public void QuickAccessStandsInForWhatOpensGameBar()
        {
            Assert.Equal(HoldShortcuts.QuickMenu, DeviceButtons.EffectiveAction(HoldShortcuts.GameBar, quickAccess: true));
            Assert.Equal(HoldShortcuts.QuickMenu, DeviceButtons.EffectiveAction(DeviceButtons.Widget, quickAccess: true));
            Assert.Equal(HoldShortcuts.QuickMenu, DeviceButtons.EffectiveAction(HoldShortcuts.QuickMenu, quickAccess: true));
            // Everything else is itself, and with the setting off nothing changes.
            foreach (var action in new[] { DeviceButtons.Menu, DeviceButtons.OpenLibrary, HoldShortcuts.TaskView, HoldShortcuts.Screenshot, DeviceButtons.Nothing })
                Assert.Equal(action, DeviceButtons.EffectiveAction(action, quickAccess: true));
            Assert.Equal(HoldShortcuts.GameBar, DeviceButtons.EffectiveAction(HoldShortcuts.GameBar, quickAccess: false));
            Assert.Equal(DeviceButtons.Widget, DeviceButtons.EffectiveAction(DeviceButtons.Widget, quickAccess: false));
        }

        [Fact]
        public void EffectiveLeavesKeysAndNothingAlone()
        {
            var key = DeviceFunction.Keyboard(CtrlA);
            Assert.Equal(key, DeviceButtons.Effective(key, DeviceSlot.Press, true, true));
            Assert.Equal(DeviceFunction.None, DeviceButtons.Effective(DeviceFunction.None, DeviceSlot.Press, true, true));
            // Windows stays Windows while the button isn't free: Windows keeps it.
            Assert.Equal(Windows, DeviceButtons.Effective(Windows, DeviceSlot.Press, true, false));
            Assert.Equal(Windows, DeviceButtons.Effective(Windows, DeviceSlot.Hold, false, false));
        }

        [Fact]
        public void TheSettingRunsQuickAccessWithoutRewritingTheMaps()
        {
            var s = DeviceButtons.WithBase(null, true, CC, DeviceSlot.Hold, Of(HoldShortcuts.GameBar));
            s = DeviceButtons.WithBase(s, true, Lib, DeviceSlot.Press, Of(DeviceButtons.Widget));
            var before = DeviceButtons.ChangeCount(s, true, null);

            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, CC, Game, quickAccess: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, Game, false, quickAccess: true));
            // Off again: as saved.
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar), DeviceButtons.ForHold(s, DeviceButtonFamily.XboxAlly, CC, Game));
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Widget), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, Lib, Game, false));
            Assert.Equal(Of(HoldShortcuts.GameBar), Resolve(s, CC, DeviceSlot.Hold, Game));
            Assert.Equal(before, DeviceButtons.ChangeCount(s, true, null));
            // Other actions stay as they are.
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, false, quickAccess: true));
        }

        [Fact]
        public void ASecondaryThatOpensGameBarOpensQuickAccess()
        {
            var s = DeviceButtons.WithGlobal(null, CC, DeviceSlot.Secondary, Of(HoldShortcuts.GameBar));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.QuickMenu), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, true, quickAccess: true));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.GameBar), DeviceButtons.ForPress(s, DeviceButtonFamily.XboxAlly, CC, Game, true));
        }

        [Fact]
        public void TheXboxButtonsWindowsIsShownAsQuickAccessOnlyWhereItOpensIt()
        {
            Assert.Equal(Of(HoldShortcuts.QuickMenu), DeviceButtons.Displayed(Windows, DeviceSlot.Press, quickAccess: true, systemButtonFree: true));
            Assert.Equal(Windows, DeviceButtons.Displayed(Windows, DeviceSlot.Press, quickAccess: false, systemButtonFree: true));
            Assert.Equal(Windows, DeviceButtons.Displayed(Windows, DeviceSlot.Hold, quickAccess: true, systemButtonFree: true));
            Assert.Equal(Windows, DeviceButtons.Displayed(Windows, DeviceSlot.Press, quickAccess: true, systemButtonFree: false));
            Assert.Equal(Of(HoldShortcuts.QuickMenu), DeviceButtons.Displayed(Of(DeviceButtons.Widget), DeviceSlot.Press, true, false));
            Assert.Equal(Of(HoldShortcuts.GameBar), DeviceButtons.Displayed(Of(HoldShortcuts.GameBar), DeviceSlot.Hold, false, true));
        }

        [Fact]
        public void ThePickersDropGameBarAndTheWidgetWhileQuickAccessReplacesThem()
        {
            var on = DeviceButtons.ChoicesFor(CC, DeviceSlot.Press, quickAccess: true, systemButtonFree: true);
            Assert.False(on.Windows);
            Assert.DoesNotContain(DeviceButtons.Widget, on.ScarlettActions);
            Assert.DoesNotContain(HoldShortcuts.GameBar, on.WindowsActions);
            Assert.Contains(HoldShortcuts.QuickMenu, on.WindowsActions);
            Assert.Contains(DeviceButtons.Menu, on.ScarlettActions);

            var off = DeviceButtons.ChoicesFor(CC, DeviceSlot.Press, quickAccess: false, systemButtonFree: true);
            Assert.Equal<string>(DeviceButtons.ScarlettActions, off.ScarlettActions);
            Assert.Equal<string>(DeviceButtons.WindowsActions, off.WindowsActions);

            Assert.Equal<string>(DeviceButtons.WindowsActions, DeviceButtons.WindowsActionChoices(false));
            Assert.DoesNotContain(HoldShortcuts.GameBar, DeviceButtons.WindowsActionChoices(true));
        }

        [Fact]
        public void TheXboxButtonOffersWindowsExceptWherePressingItOpensQuickAccess()
        {
            Assert.True(DeviceButtons.ChoicesFor(Xbox, DeviceSlot.Press, quickAccess: false, systemButtonFree: true).Windows);
            Assert.True(DeviceButtons.ChoicesFor(Xbox, DeviceSlot.Hold, quickAccess: true, systemButtonFree: true).Windows);
            Assert.False(DeviceButtons.ChoicesFor(Xbox, DeviceSlot.Press, quickAccess: true, systemButtonFree: true).Windows);
            Assert.False(DeviceButtons.ChoicesFor(CC, DeviceSlot.Hold, quickAccess: false, systemButtonFree: true).Windows);
        }
    
        // ------------------------------------------------------------------ the Legion Go's back buttons

        private static readonly string[] LegionBack =
            { DeviceButtons.Y1, DeviceButtons.Y2, DeviceButtons.Y3, DeviceButtons.M1, DeviceButtons.M2, DeviceButtons.M3, DeviceButtons.WheelClick };

        [Fact]
        public void TheLegionGoListsItsBackButtonsAfterLegionLAndR()
        {
            var expected = new List<string> { CC, Lib };
            expected.AddRange(LegionBack);
            Assert.Equal<string>(expected, DeviceButtons.ButtonsOn(DeviceButtonFamily.LegionGo));
            // The Go S's back buttons aren't read; the Allys have none.
            Assert.Equal<string>(new[] { CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.LegionGoS));
            Assert.Equal<string>(new[] { CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.Ally));
            Assert.Equal<string>(new[] { Xbox, CC, Lib }, DeviceButtons.ButtonsOn(DeviceButtonFamily.XboxAlly, systemButtonFree: true));
            Assert.Empty(DeviceButtons.ExtrasOn(DeviceButtonFamily.LegionGoS));
        }

        [Fact]
        public void TheBackButtonIdsNeverMeetTheOtherButtons()
        {
            foreach (var button in LegionBack)
            {
                Assert.DoesNotContain(button, DeviceButtons.Buttons);
                Assert.NotEqual(Xbox, button);
            }
            Assert.Equal(LegionBack.Length, new HashSet<string>(LegionBack).Count);
        }

        [Fact]
        public void TheBackButtonsAreNamedAndOnTheBack()
        {
            Assert.Equal("DeviceButtonY1", DeviceButtons.NameKey(DeviceButtonFamily.LegionGo, DeviceButtons.Y1));
            Assert.Equal("DeviceButtonM3", DeviceButtons.NameKey(DeviceButtonFamily.LegionGo, DeviceButtons.M3));
            Assert.Equal("DeviceButtonWheelClick", DeviceButtons.NameKey(DeviceButtonFamily.LegionGo, DeviceButtons.WheelClick));
            foreach (var button in LegionBack)
            {
                Assert.True(DeviceButtons.IsBack(button));
                Assert.False(DeviceButtons.IsLeft(DeviceButtonFamily.LegionGo, button));
                Assert.True(DeviceButtons.HoldsKeys(button));
                Assert.True(DeviceButtons.NeedsScarlettControl(DeviceButtonFamily.LegionGo, button));
            }
            // Legion L and R keep tapping a key once.
            Assert.False(DeviceButtons.HoldsKeys(CC));
            Assert.False(DeviceButtons.HoldsKeys(Lib));
            Assert.False(DeviceButtons.IsBack(CC));
        }

        [Fact]
        public void TheBackButtonsHaveAPressOnlyAndOnlyOnTheLegionGo()
        {
            foreach (var button in LegionBack)
            {
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Press));
                Assert.False(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Hold));
                Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGo, button, DeviceSlot.Secondary));
                foreach (var family in new[] { DeviceButtonFamily.LegionGoS, DeviceButtonFamily.Ally, DeviceButtonFamily.XboxAlly })
                    foreach (var slot in new[] { DeviceSlot.Press, DeviceSlot.Hold, DeviceSlot.Secondary })
                        Assert.False(DeviceButtons.SlotExists(family, button, slot));
                Assert.Null(DeviceButtons.ForHold(null, DeviceButtonFamily.LegionGo, button, Game));
            }
        }

        [Fact]
        public void TheGoSKeepsLegionLAndRAsTheGoHasThem()
        {
            Assert.Equal<DeviceButtonFamily?>(DeviceButtonFamily.LegionGoS,
                DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: true, livingRoom: false, legionGoS: true));
            Assert.Null(DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: true, livingRoom: true, legionGoS: true));
            Assert.Equal("DeviceButtonLegionL", DeviceButtons.NameKey(DeviceButtonFamily.LegionGoS, CC));
            Assert.Equal("DeviceButtonLegionR", DeviceButtons.NameKey(DeviceButtonFamily.LegionGoS, Lib));
            Assert.True(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGoS, CC, DeviceSlot.Hold));
            Assert.False(DeviceButtons.SlotExists(DeviceButtonFamily.LegionGoS, Lib, DeviceSlot.Secondary));
            Assert.False(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.LegionGoS, false, false));
            Assert.True(DeviceButtons.Applies(CommandCenterCode, DeviceButtonFamily.LegionGoS, true, false));
        }

        [Fact]
        public void TheBackButtonsDoNothingUntilSet()
        {
            foreach (var button in LegionBack)
            {
                Assert.Equal(DeviceFunction.None, DeviceButtons.Default(button, DeviceSlot.Press));
                Assert.Equal(DeviceFunction.None, DeviceButtons.Default(button, DeviceSlot.Hold));
                Assert.Equal(DeviceFunction.None, Resolve(null, button, DeviceSlot.Press, null));
                Assert.Equal(DeviceFunction.None, Resolve(null, button, DeviceSlot.Press, Game));
                Assert.Null(DeviceButtons.ForPress(null, DeviceButtonFamily.LegionGo, button, Game, layerHeld: false));
            }
        }

        [Fact]
        public void TheBackButtonsObeyTheirMapsWhileScarlettIsInControl()
        {
            Assert.True(DeviceButtons.ExtraApplies(DeviceButtons.Y1, DeviceButtonFamily.LegionGo, scarlettControl: true));
            Assert.False(DeviceButtons.ExtraApplies(DeviceButtons.Y1, DeviceButtonFamily.LegionGo, scarlettControl: false));
            Assert.False(DeviceButtons.ExtraApplies(DeviceButtons.Y1, DeviceButtonFamily.LegionGoS, scarlettControl: true));
            Assert.False(DeviceButtons.ExtraApplies(DeviceButtons.Y1, null, scarlettControl: true));
            Assert.False(DeviceButtons.ExtraApplies(CC, DeviceButtonFamily.LegionGo, scarlettControl: true));
        }

        [Fact]
        public void ABackButtonResolvesThroughGlobalInGamesAndTheGamesOwnMap()
        {
            string y2 = DeviceButtons.Y2;
            var s = DeviceButtons.WithBase(null, false, y2, DeviceSlot.Press, DeviceFunction.Keyboard(CtrlA));
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, y2, DeviceSlot.Press, null));
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, y2, DeviceSlot.Press, Game));

            s = DeviceButtons.WithBase(s, true, y2, DeviceSlot.Press, Of(HoldShortcuts.Screenshot));
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, y2, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, y2, DeviceSlot.Press, Game));

            s = DeviceButtons.WithGame(s, Game, y2, DeviceSlot.Press, DeviceFunction.None);
            Assert.Equal(DeviceFunction.None, Resolve(s, y2, DeviceSlot.Press, Game));
            Assert.Equal(Of(HoldShortcuts.Screenshot), Resolve(s, y2, DeviceSlot.Press, OtherGame));
            Assert.Null(DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGo, y2, Game, layerHeld: false));
            Assert.Equal<DeviceFunction?>(DeviceFunction.Keyboard(CtrlA), DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGo, y2, null, layerHeld: false));

            // Back to following the map before it, then to the default; nothing else is touched.
            s = DeviceButtons.WithGame(s, Game, y2, DeviceSlot.Press, null);
            s = DeviceButtons.WithBase(s, true, y2, DeviceSlot.Press, null);
            s = DeviceButtons.WithBase(s, false, y2, DeviceSlot.Press, null);
            Assert.Null(s);
        }

        [Fact]
        public void SettingABackButtonToNothingInTheGlobalMapKeepsNothing()
        {
            // Nothing is its default: the Global map doesn't keep it.
            Assert.Null(DeviceButtons.WithBase(null, false, DeviceButtons.M1, DeviceSlot.Press, DeviceFunction.None));
            // The In games map does, against a Global value.
            var s = DeviceButtons.WithBase(null, false, DeviceButtons.M1, DeviceSlot.Press, Of(HoldShortcuts.TaskView));
            s = DeviceButtons.WithBase(s, true, DeviceButtons.M1, DeviceSlot.Press, DeviceFunction.None);
            Assert.Equal(DeviceFunction.None, Resolve(s, DeviceButtons.M1, DeviceSlot.Press, Game));
            Assert.Equal(2, DeviceButtons.ChangeCount(s, true, null) + DeviceButtons.ChangeCount(s, false, null));
        }

        [Fact]
        public void UpgradingOnALegionGoLeavesTheBackButtonsWhereTheyAre()
        {
            var old = Version0(
                inGames: new() { [DeviceButtons.Y1] = new DeviceButtonSlots { Press = new DeviceButtonFunction { Key = CtrlA } } },
                outside: new() { [Lib] = Slots(press: HoldShortcuts.Record) });
            var s = DeviceButtons.Upgrade(old, legionGo: true);
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, Game));
            Assert.Equal(DeviceFunction.None, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, null));
            Assert.Equal(Of(HoldShortcuts.Record), Resolve(s, CC, DeviceSlot.Press, null)); // Legion R's choice moved with it
        }

        // ------------------------------------------------------------------ keys held by back buttons

        private static readonly int Shift = KeyCombo.Pack(0xA0), ShiftA = KeyCombo.Pack(0x41, shift: true), CtrlShiftB = KeyCombo.Pack(0x42, ctrl: true, shift: true);

        [Fact]
        public void AHeldKeyGoesDownOnPressAndUpOnRelease()
        {
            var holds = new DeviceKeyHolds();
            Assert.Equal(new ushort[] { 0xA0 }, holds.Press(DeviceButtons.Y1, DeviceFunction.Keyboard(Shift), Game));
            Assert.True(holds.Holds(DeviceButtons.Y1));
            // A second down without an up sends nothing more.
            Assert.Empty(holds.Press(DeviceButtons.Y1, DeviceFunction.Keyboard(Shift), Game));
            Assert.Equal(new ushort[] { 0xA0 }, holds.Release(DeviceButtons.Y1));
            Assert.False(holds.Any);
            // An up without a down sends nothing.
            Assert.Empty(holds.Release(DeviceButtons.Y1));
        }

        [Fact]
        public void ACombinationGoesDownModifiersFirstAndUpInReverse()
        {
            var holds = new DeviceKeyHolds();
            var down = holds.Press(DeviceButtons.M1, DeviceFunction.Keyboard(CtrlShiftB), null);
            Assert.Equal(KeyCombo.Keys(CtrlShiftB), down);
            Assert.Equal(KeyCombo.Keys(CtrlShiftB).Reverse(), holds.Release(DeviceButtons.M1));
        }

        [Fact]
        public void AnActionHoldsNoKeys()
        {
            var holds = new DeviceKeyHolds();
            Assert.Empty(holds.Press(DeviceButtons.Y1, Of(HoldShortcuts.Screenshot), Game));
            Assert.Empty(holds.Press(DeviceButtons.Y2, DeviceFunction.None, Game));
            Assert.False(holds.Any);
        }

        [Fact]
        public void AKeyTwoButtonsHoldStaysDownUntilBothLetGo()
        {
            var holds = new DeviceKeyHolds();
            Assert.Equal(new ushort[] { 0xA0 }, holds.Press(DeviceButtons.Y1, DeviceFunction.Keyboard(Shift), Game));
            // Left Shift is already down: only A goes down.
            Assert.Equal(new ushort[] { 0x41 }, holds.Press(DeviceButtons.Y2, DeviceFunction.Keyboard(ShiftA), Game));
            // Y1 let go: Shift stays down for Y2.
            Assert.Empty(holds.Release(DeviceButtons.Y1));
            Assert.Equal(new ushort[] { 0x41, 0xA0 }, holds.Release(DeviceButtons.Y2));
        }

        [Fact]
        public void LettingEverythingGoSendsEveryHeldKeyUpOnce()
        {
            var holds = new DeviceKeyHolds();
            holds.Press(DeviceButtons.Y1, DeviceFunction.Keyboard(Shift), Game);
            holds.Press(DeviceButtons.Y2, DeviceFunction.Keyboard(ShiftA), Game);
            Assert.Equal(new ushort[] { 0x41, 0xA0 }, holds.ReleaseAll());
            Assert.False(holds.Any);
            Assert.Empty(holds.ReleaseAll());
        }

        [Fact]
        public void AHeldButtonWhoseMapChangedIsStale()
        {
            var holds = new DeviceKeyHolds();
            var s = DeviceButtons.WithBase(null, true, DeviceButtons.Y3, DeviceSlot.Press, DeviceFunction.Keyboard(Shift));
            var held = DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGo, DeviceButtons.Y3, Game, layerHeld: false)!.Value;
            holds.Press(DeviceButtons.Y3, held, Game);
            DeviceFunction? Now(DeviceButtonSettings? settings, string button, string? context) =>
                DeviceButtons.ForPress(settings, DeviceButtonFamily.LegionGo, button, context, layerHeld: false);

            // A save that changes nothing for it: still held.
            Assert.Empty(holds.Stale((button, context) => Now(s, button, context)));
            // Its own game map now says something else, in the context it was pressed in: let go.
            var changed = DeviceButtons.WithGame(s, Game, DeviceButtons.Y3, DeviceSlot.Press, DeviceFunction.Keyboard(ShiftA));
            Assert.Equal<string>(new[] { DeviceButtons.Y3 }, holds.Stale((button, context) => Now(changed, button, context)));
            // Cleared: nothing to hold any more.
            Assert.Equal<string>(new[] { DeviceButtons.Y3 }, holds.Stale((button, context) => Now(null, button, context)));
        }

        // ------------------------------------------------------------------ back buttons as controller buttons

        private static readonly DeviceFunction PadA = DeviceFunction.Controller(GamepadInputId.A), PadB = DeviceFunction.Controller(GamepadInputId.B);
        private const DeviceButtonFamily Go = DeviceButtonFamily.LegionGo;

        private static DeviceButtonSettings? WithPress(DeviceButtonSettings? s, string? map, string button, DeviceFunction? value) => map switch
        {
            "global" => DeviceButtons.WithBase(s, false, button, DeviceSlot.Press, value),
            "inGames" => DeviceButtons.WithBase(s, true, button, DeviceSlot.Press, value),
            _ => DeviceButtons.WithGame(s, map!, button, DeviceSlot.Press, value),
        };

        [Fact]
        public void OnlyY1ToY3M2AndM3CanBeControllerButtons()
        {
            Assert.Equal(new[] { DeviceButtons.Y1, DeviceButtons.Y2, DeviceButtons.Y3, DeviceButtons.M2, DeviceButtons.M3 },
                DeviceButtons.RemappableOn(Go).Select(e => e.Id));
            Assert.False(DeviceButtons.CanBeController(DeviceButtons.M1));
            Assert.False(DeviceButtons.CanBeController(DeviceButtons.WheelClick));
            Assert.False(DeviceButtons.CanBeController(CC));
            Assert.False(DeviceButtons.CanBeController(Lib));
            Assert.False(DeviceButtons.CanBeController(DeviceButtons.Xbox));
            Assert.Empty(DeviceButtons.RemappableOn(DeviceButtonFamily.LegionGoS));
            Assert.Empty(DeviceButtons.RemappableOn(DeviceButtonFamily.XboxAlly));
            Assert.Empty(DeviceButtons.RemappableOn(DeviceButtonFamily.Ally));
        }

        [Fact]
        public void AControllerButtonResolvesThroughTheThreeMaps()
        {
            var s = WithPress(null, "global", DeviceButtons.Y1, PadA);
            Assert.Equal(PadA, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, null));
            Assert.Equal(PadA, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, Game));
            s = WithPress(s, "inGames", DeviceButtons.Y1, PadB);
            Assert.Equal(PadA, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, null));
            Assert.Equal(PadB, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, Game));
            s = WithPress(s, Game, DeviceButtons.Y1, DeviceFunction.Keyboard(CtrlA));
            Assert.Equal(DeviceFunction.Keyboard(CtrlA), Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, Game));
            Assert.Equal(PadB, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, OtherGame));
            // Saved as the button's name, and read back the same.
            Assert.Equal("A", s!.Global[DeviceButtons.Y1].Press!.Pad);
            Assert.Null(s.Global[DeviceButtons.Y1].Press!.Action);
            Assert.Equal(1, DeviceButtons.ChangeCount(s, false, null));
            Assert.Equal(1, DeviceButtons.ChangeCount(s, true, null));
            // Back to following the map before.
            s = WithPress(s, Game, DeviceButtons.Y1, null);
            Assert.Equal(PadB, Resolve(s, DeviceButtons.Y1, DeviceSlot.Press, Game));
        }

        [Fact]
        public void AControllerButtonRunsNothingInSoftware()
        {
            var s = WithPress(null, "global", DeviceButtons.Y2, PadA);
            Assert.Null(DeviceButtons.ForPress(s, Go, DeviceButtons.Y2, null, layerHeld: false));
            Assert.Null(DeviceButtons.ForPress(s, Go, DeviceButtons.Y2, Game, layerHeld: false, quickAccess: true));
            Assert.Equal(PadA, DeviceButtons.Effective(PadA, DeviceSlot.Press, quickAccess: true, systemButtonFree: true));
            Assert.True(PadA.IsPad);
            Assert.False(PadA.IsNothing);
            Assert.False(PadA.IsKey);
            Assert.False(PadA.IsWindows);
            // A key held by the button lets go when its press becomes a controller button.
            var holds = new DeviceKeyHolds();
            var keyed = WithPress(null, "global", DeviceButtons.Y2, DeviceFunction.Keyboard(Shift));
            holds.Press(DeviceButtons.Y2, DeviceButtons.ForPress(keyed, Go, DeviceButtons.Y2, null, layerHeld: false)!.Value, null);
            Assert.Equal<string>(new[] { DeviceButtons.Y2 },
                holds.Stale((button, context) => DeviceButtons.ForPress(s, Go, button, context, layerHeld: false)));
            // And holds nothing for one.
            Assert.Empty(new DeviceKeyHolds().Press(DeviceButtons.Y2, PadA, null));
        }

        [Fact]
        public void UnknownOrUnsupportedControllerButtonsCountAsNotSet()
        {
            DeviceButtonSettings PadSaved(string button, string pad) => new()
            {
                Version = DeviceButtons.CurrentVersion,
                InGames = new() { [button] = new DeviceButtonSlots { Press = new DeviceButtonFunction { Pad = pad } } },
                Global = new() { [button] = new DeviceButtonSlots { Press = new DeviceButtonFunction { Action = HoldShortcuts.TaskView } } },
            };
            // Not a controller button Scarlett offers, or not one at all: the Global map's value shows through.
            foreach (var pad in new[] { "LStick", "BackLeft", "Nothing", "Teleport", "0", "a", "" })
                Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(PadSaved(DeviceButtons.Y1, pad), DeviceButtons.Y1, DeviceSlot.Press, Game));
            // A button that can't be one: M1, the wheel's click, Legion L and R.
            foreach (var button in new[] { DeviceButtons.M1, DeviceButtons.WheelClick, CC, Lib })
            {
                Assert.Equal(Of(HoldShortcuts.TaskView), Resolve(PadSaved(button, "A"), button, DeviceSlot.Press, Game));
                Assert.Equal(0, DeviceButtons.ChangeCount(PadSaved(button, "A"), true, null));
            }
            // Offered ones read as themselves.
            foreach (var pad in DeviceButtons.ControllerButtons)
                Assert.Equal(DeviceFunction.Controller(pad), Resolve(PadSaved(DeviceButtons.M3, pad.ToString()), DeviceButtons.M3, DeviceSlot.Press, Game));
        }

        [Fact]
        public void ControllerButtonsAreOfferedForTheRemappablePressesOnly()
        {
            Assert.Equal(DeviceButtons.ControllerButtons,
                DeviceButtons.ChoicesFor(DeviceButtons.Y1, DeviceSlot.Press, false, false, controllerButtons: true).ControllerButtons);
            Assert.Empty(DeviceButtons.ChoicesFor(DeviceButtons.Y1, DeviceSlot.Press, false, false, controllerButtons: false).ControllerButtons);
            Assert.Empty(DeviceButtons.ChoicesFor(DeviceButtons.M1, DeviceSlot.Press, false, false, controllerButtons: true).ControllerButtons);
            Assert.Empty(DeviceButtons.ChoicesFor(DeviceButtons.WheelClick, DeviceSlot.Press, false, false, controllerButtons: true).ControllerButtons);
            Assert.Empty(DeviceButtons.ChoicesFor(CC, DeviceSlot.Press, false, false, controllerButtons: true).ControllerButtons);
            Assert.Empty(DeviceButtons.ChoicesFor(DeviceButtons.Y1, DeviceSlot.Secondary, false, false, controllerButtons: true).ControllerButtons);
            // The stick directions aren't offered.
            Assert.DoesNotContain(GamepadInputId.LStick, DeviceButtons.ControllerButtons);
            Assert.DoesNotContain(GamepadInputId.RStick, DeviceButtons.ControllerButtons);
            Assert.True(DeviceButtons.IsControllerChoice(DeviceButtons.M2, GamepadInputId.Menu));
            Assert.False(DeviceButtons.IsControllerChoice(DeviceButtons.M1, GamepadInputId.Menu));
        }

        [Fact]
        public void TheContextIsTheGameBesideQuickAccessTheMenusGameOrTheOneInFront()
        {
            string? Front() => Game;
            Assert.Equal(Game, DeviceButtons.ContextOf(quickMenuOpen: true, gameMenuOpen: true, OtherGame, scarlettInFront: true, Front));
            Assert.Equal(OtherGame, DeviceButtons.ContextOf(false, true, OtherGame, true, Front));
            Assert.Null(DeviceButtons.ContextOf(false, false, OtherGame, true, Front));
            Assert.Equal(Game, DeviceButtons.ContextOf(false, false, null, false, Front));
        }

        // ------------------------------------------------------------------ keeping the controller in step

        private static readonly IReadOnlyDictionary<string, GamepadInputId?> NothingSent = new Dictionary<string, GamepadInputId?>();

        [Fact]
        public void TheWantedStateFollowsTheMapsPerContext()
        {
            var s = WithPress(null, "global", DeviceButtons.Y1, PadA);
            s = WithPress(s, "inGames", DeviceButtons.M3, PadB);
            s = WithPress(s, Game, DeviceButtons.Y1, Of(HoldShortcuts.Screenshot));
            s = WithPress(s, "global", DeviceButtons.M1, PadA); // can't be one: not in the wanted state

            var outside = BackButtonRemap.Wanted(s, Go, null);
            Assert.Equal(new[] { DeviceButtons.Y1, DeviceButtons.Y2, DeviceButtons.Y3, DeviceButtons.M2, DeviceButtons.M3 }, outside.Keys);
            Assert.Equal(GamepadInputId.A, outside[DeviceButtons.Y1]);
            Assert.Null(outside[DeviceButtons.M3]);
            Assert.Null(outside[DeviceButtons.Y2]);

            var inGame = BackButtonRemap.Wanted(s, Go, Game);
            Assert.Null(inGame[DeviceButtons.Y1]);                 // its own map: an action
            Assert.Equal(GamepadInputId.B, inGame[DeviceButtons.M3]);

            var other = BackButtonRemap.Wanted(s, Go, OtherGame);
            Assert.Equal(GamepadInputId.A, other[DeviceButtons.Y1]); // In games follows Global
            Assert.Equal(GamepadInputId.B, other[DeviceButtons.M3]);

            Assert.Empty(BackButtonRemap.Wanted(s, DeviceButtonFamily.LegionGoS, Game));
            Assert.Empty(BackButtonRemap.Wanted(s, DeviceButtonFamily.XboxAlly, Game));
        }

        [Fact]
        public void OnlyWhatDiffersFromWhatWasSentIsWritten()
        {
            var wanted = new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y1] = GamepadInputId.A, [DeviceButtons.Y2] = null, [DeviceButtons.M3] = GamepadInputId.B };
            var sent = new Dictionary<string, GamepadInputId?>();
            var mapped = new List<string>();

            // Nothing sent yet: the two controller buttons; Y2 was never mapped by Scarlett, so it isn't written.
            var steps = BackButtonRemap.Plan(wanted, sent, mapped);
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.Y1, GamepadInputId.A), new BackButtonStep(DeviceButtons.M3, GamepadInputId.B) }, steps);
            foreach (var step in steps) BackButtonRemap.Record(step, sent, mapped);
            Assert.Equal(new[] { DeviceButtons.Y1, DeviceButtons.M3 }, mapped);

            // The same again: nothing.
            Assert.Empty(BackButtonRemap.Plan(wanted, sent, mapped));

            // Y1 changes to B: only Y1.
            wanted[DeviceButtons.Y1] = GamepadInputId.B;
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.Y1, GamepadInputId.B) }, BackButtonRemap.Plan(wanted, sent, mapped));

            // M3 no longer a controller button: disabled, since Scarlett mapped it; then off the list.
            wanted[DeviceButtons.Y1] = GamepadInputId.A;
            wanted[DeviceButtons.M3] = null;
            var off = BackButtonRemap.Plan(wanted, sent, mapped);
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.M3, null) }, off);
            BackButtonRemap.Record(off[0], sent, mapped);
            Assert.Equal(new[] { DeviceButtons.Y1 }, mapped);
            Assert.Empty(BackButtonRemap.Plan(wanted, sent, mapped));
        }

        [Fact]
        public void AButtonScarlettNeverMappedIsNeverWritten()
        {
            // Legion Space may have mapped Y3: with nothing set in Scarlett, nothing is ever sent to it, in any run.
            var wanted = new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y3] = null, [DeviceButtons.M2] = null };
            Assert.Empty(BackButtonRemap.Plan(wanted, NothingSent, new List<string>()));
            Assert.Empty(BackButtonRemap.Plan(wanted, new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y3] = GamepadInputId.A }, new List<string>()));
            Assert.Empty(BackButtonRemap.HandBack(new List<string>()));
        }

        [Fact]
        public void ForgettingWhatWasSentWritesEverythingScarlettSetAgain()
        {
            // The controller came back, or Scarlett took control: the run's record is gone, the saved list stays.
            var wanted = new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y1] = GamepadInputId.A, [DeviceButtons.Y2] = null, [DeviceButtons.M2] = null };
            var mapped = new List<string> { DeviceButtons.Y1, DeviceButtons.M2 }; // M2 from an earlier run, no longer wanted
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.Y1, GamepadInputId.A), new BackButtonStep(DeviceButtons.M2, null) },
                BackButtonRemap.Plan(wanted, NothingSent, mapped));
        }

        [Fact]
        public void HandingBackDisablesEveryButtonScarlettMappedAndEmptiesTheList()
        {
            var mapped = new List<string> { DeviceButtons.M3, DeviceButtons.Y1 };
            var sent = new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y1] = GamepadInputId.A, [DeviceButtons.M3] = GamepadInputId.X };
            var steps = BackButtonRemap.HandBack(mapped);
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.Y1, null), new BackButtonStep(DeviceButtons.M3, null) }, steps);
            foreach (var step in steps) BackButtonRemap.Record(step, sent, mapped);
            Assert.Empty(mapped);
            Assert.Empty(BackButtonRemap.HandBack(mapped));
        }

        // ------------------------------------------------------------------ back buttons as the Secondary function button

        private static DeviceButtonSettings? Role(DeviceButtonSettings? s, string button, bool on = true) => DeviceButtons.WithLayerButton(s, button, on);

        [Fact]
        public void OnlyTheGosBackButtonsCanHoldTheLayer()
        {
            Assert.True(DeviceButtons.HasLayerButtons(Go));
            foreach (var family in new[] { DeviceButtonFamily.LegionGoS, DeviceButtonFamily.Ally, DeviceButtonFamily.XboxAlly })
                Assert.False(DeviceButtons.HasLayerButtons(family));
            foreach (var button in LegionBack)
            {
                Assert.True(DeviceButtons.CanBeLayerButton(Go, button));
                Assert.False(DeviceButtons.CanBeLayerButton(DeviceButtonFamily.LegionGoS, button));
            }
            foreach (var button in new[] { CC, Lib, DeviceButtons.Xbox })
                Assert.False(DeviceButtons.CanBeLayerButton(Go, button));
            // A role saved for a button that can't have it counts for nothing.
            var s = Role(Role(null, CC), DeviceButtons.Y3);
            Assert.False(DeviceButtons.IsLayerButton(s, Go, CC));
            Assert.False(DeviceButtons.IsLayerButton(s, DeviceButtonFamily.LegionGoS, DeviceButtons.Y3));
            Assert.Equal(new[] { DeviceButtons.Y3 }, DeviceButtons.LayerButtonsOn(s, Go));
        }

        [Fact]
        public void TheRoleIsKeptThroughCopyTrimAndUpgrade()
        {
            var s = Role(null, DeviceButtons.M3);
            Assert.NotNull(s); // the role alone is a setting
            Assert.Equal(new[] { DeviceButtons.M3 }, s!.LayerButtons);
            s = Role(s, DeviceButtons.Y1);
            s = Role(s, DeviceButtons.Y1); // given twice: once
            Assert.Equal(new[] { DeviceButtons.Y1, DeviceButtons.M3 }, DeviceButtons.LayerButtonsOn(s, Go));
            // Other changes copy it.
            s = DeviceButtons.WithBase(s, false, DeviceButtons.Y2, DeviceSlot.Press, DeviceFunction.Keyboard(CtrlA));
            s = DeviceButtons.WithBase(s, false, DeviceButtons.Y2, DeviceSlot.Press, null);
            Assert.NotNull(s);
            Assert.Equal(new[] { DeviceButtons.Y1, DeviceButtons.M3 }, DeviceButtons.LayerButtonsOn(s, Go));
            // Maps from an older build: carried through the upgrade, on a Legion Go too.
            var old = new DeviceButtonSettings { Version = 0, LayerButtons = new() { DeviceButtons.Y2, DeviceButtons.Y2 } };
            var upgraded = DeviceButtons.Upgrade(old, legionGo: true);
            Assert.Equal(new[] { DeviceButtons.Y2 }, DeviceButtons.LayerButtonsOn(upgraded, Go));
            Assert.Equal(DeviceButtons.CurrentVersion, upgraded!.Version);
            // Taken away: nothing left.
            Assert.Null(Role(Role(s, DeviceButtons.M3, false), DeviceButtons.Y1, false));
        }

        [Fact]
        public void ARoleButtonRunsNothingAndKeepsItsPress()
        {
            var s = WithPress(null, "global", DeviceButtons.Y3, DeviceFunction.Keyboard(Shift));
            s = DeviceButtons.WithGlobal(s, DeviceButtons.Y3, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            s = Role(s, DeviceButtons.Y3);
            Assert.Null(DeviceButtons.ForPress(s, Go, DeviceButtons.Y3, null, layerHeld: false));
            Assert.Null(DeviceButtons.ForPress(s, Go, DeviceButtons.Y3, Game, layerHeld: true));
            // The press is still saved, for when the role goes.
            Assert.Equal(DeviceFunction.Keyboard(Shift), Resolve(s, DeviceButtons.Y3, DeviceSlot.Press, Game));
            Assert.Equal<DeviceFunction?>(DeviceFunction.Keyboard(Shift),
                DeviceButtons.ForPress(Role(s, DeviceButtons.Y3, false), Go, DeviceButtons.Y3, null, layerHeld: false));
            // Elsewhere the role means nothing (no back buttons there).
            Assert.False(DeviceButtons.IsLayerButton(s, DeviceButtonFamily.LegionGoS, DeviceButtons.Y3));
        }

        [Fact]
        public void ARoleButtonIsNeverAControllerButton()
        {
            var s = WithPress(null, "global", DeviceButtons.Y1, PadA);
            s = WithPress(s, "global", DeviceButtons.M2, PadB);
            Assert.Equal(GamepadInputId.A, BackButtonRemap.Wanted(s, Go, null)[DeviceButtons.Y1]);
            s = Role(s, DeviceButtons.Y1);
            var wanted = BackButtonRemap.Wanted(s, Go, Game);
            Assert.Null(wanted[DeviceButtons.Y1]);
            Assert.Equal(GamepadInputId.B, wanted[DeviceButtons.M2]);
            // So a mapping Scarlett left on it is taken off.
            Assert.Equal(new[] { new BackButtonStep(DeviceButtons.Y1, null) },
                BackButtonRemap.Plan(wanted, new Dictionary<string, GamepadInputId?> { [DeviceButtons.Y1] = GamepadInputId.A, [DeviceButtons.M2] = GamepadInputId.B },
                    new List<string> { DeviceButtons.Y1, DeviceButtons.M2 }));
        }

        [Fact]
        public void WhileTheLayerIsHeldTheOtherButtonsRunTheirSecondary()
        {
            var s = Role(null, DeviceButtons.M3);
            s = WithPress(s, "global", DeviceButtons.Y1, DeviceFunction.Keyboard(Shift));
            s = WithPress(s, "inGames", CC, Of(HoldShortcuts.TaskView));
            s = WithPress(s, Game, CC, Of(HoldShortcuts.Keyboard));
            s = DeviceButtons.WithGlobal(s, DeviceButtons.Y1, DeviceSlot.Secondary, DeviceFunction.Keyboard(CtrlA));
            s = DeviceButtons.WithGlobal(s, CC, DeviceSlot.Secondary, Of(HoldShortcuts.Screenshot));
            // Set on the Global map, the secondary applies in every context that doesn't set its own.
            foreach (var context in new[] { null, Game, OtherGame })
            {
                Assert.Equal<DeviceFunction?>(DeviceFunction.Keyboard(CtrlA), DeviceButtons.ForPress(s, Go, DeviceButtons.Y1, context, layerHeld: true));
                Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Screenshot), DeviceButtons.ForPress(s, Go, CC, context, layerHeld: true));
            }
            // Without the layer, each map's press.
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.Menu), DeviceButtons.ForPress(s, Go, CC, null, layerHeld: false));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.TaskView), DeviceButtons.ForPress(s, Go, CC, OtherGame, layerHeld: false));
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Keyboard), DeviceButtons.ForPress(s, Go, CC, Game, layerHeld: false));
            // A button without one keeps its press with the layer held.
            Assert.Equal<DeviceFunction?>(Of(DeviceButtons.OpenLibrary), DeviceButtons.ForPress(s, Go, Lib, Game, layerHeld: true));
            // The Go S has no layer: its press.
            Assert.Equal<DeviceFunction?>(Of(HoldShortcuts.Keyboard), DeviceButtons.ForPress(s, DeviceButtonFamily.LegionGoS, CC, Game, layerHeld: true));
        }

        [Fact]
        public void ABackButtonsSecondaryKeyStaysHeldWhileTheMapsDontChangeIt()
        {
            var s = Role(null, DeviceButtons.M3);
            s = DeviceButtons.WithGlobal(s, DeviceButtons.Y1, DeviceSlot.Secondary, DeviceFunction.Keyboard(Shift));
            var holds = new DeviceKeyHolds();
            var run = DeviceButtons.ForPress(s, Go, DeviceButtons.Y1, Game, layerHeld: true)!.Value;
            Assert.Equal(new ushort[] { 0xA0 }, holds.Press(DeviceButtons.Y1, run, Game, layer: true));
            Assert.Empty(holds.Stale((button, context, layer) => DeviceButtons.ForPress(s, Go, button, context, layer)));
            var changed = DeviceButtons.WithGlobal(s, DeviceButtons.Y1, DeviceSlot.Secondary, DeviceFunction.Keyboard(ShiftA));
            Assert.Equal<string>(new[] { DeviceButtons.Y1 }, holds.Stale((button, context, layer) => DeviceButtons.ForPress(changed, Go, button, context, layer)));
        }
    }
}
