using Scarlett.Models;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>When desktop controls are on (DesktopControls.Decide, in the order of its rules), the keyboard rule, and View / Menu presses.</summary>
    public sealed class DesktopControlsTests
    {
        private static readonly DesktopFacts Edge = new()
        {
            ProcessId = 1234, ProgramPath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", WindowClass = "Chrome_WidgetWin_1",
        };

        private static DesktopDecision Decide(DesktopFacts facts, DesktopControlsSettings? settings = null) =>
            DesktopControls.Decide(settings ?? new DesktopControlsSettings(), facts);

        [Fact]
        public void OnForAnOrdinaryApp()
        {
            var d = Decide(Edge);
            Assert.True(d.On);
            Assert.Equal("msedge.exe", d.App);
            Assert.True(d.CanToggle);
            Assert.False(d.CountsAsGame);
        }

        [Fact]
        public void TurnedOffInSettingsComesFirst()
        {
            var d = Decide(Edge with { Sleeping = true }, new DesktopControlsSettings { Enabled = false });
            Assert.False(d.On);
            Assert.Equal("turned off in Settings", d.Reason);
        }

        [Fact]
        public void SleepSetupAndAnotherAppWithTheControllerTurnItOff()
        {
            Assert.Equal("sleep", Decide(Edge with { Sleeping = true }).Reason);
            Assert.Equal("setup isn't finished", Decide(Edge with { OnboardingDone = false }).Reason);
            Assert.Equal("Armoury Crate has the controller", Decide(Edge with { ControllerHolder = "Armoury Crate" }).Reason);
            Assert.False(Decide(Edge with { ControllerHolder = "Armoury Crate" }).On);
        }

        [Fact]
        public void ScarlettInFrontOrItsMenuTurnItOff()
        {
            var scarlett = Decide(Edge with { ScarlettInFront = true, ProgramPath = @"C:\Apps\Scarlett.exe" });
            Assert.Equal("Scarlett is in front", scarlett.Reason);
            Assert.False(scarlett.CanToggle);
            Assert.Equal("menu open", Decide(Edge with { MenuOpen = true }).Reason);
        }

        [Fact]
        public void OnForADialogScarlettOpened()
        {
            // File Explorer's program picker (Add game) is Scarlett's process but not one of its screens: driven as an app.
            var picker = Decide(new DesktopFacts { ProcessId = 4321, ProgramPath = @"C:\Apps\Scarlett.exe", WindowClass = "#32770" });
            Assert.True(picker.On);
            Assert.Equal("scarlett.exe", picker.App);
            Assert.True(picker.CanToggle);
        }

        [Fact]
        public void AKnownGameWithoutAKeyIsAlwaysOffEvenOnTheOnList()
        {
            var settings = new DesktopControlsSettings();
            settings.OnApps.Add("msedge.exe");
            var d = Decide(Edge with { KnownGame = "Hades" }, settings);
            Assert.False(d.On);
            Assert.Equal("Hades is a game", d.Reason);
            Assert.False(d.CanToggle);
            Assert.Null(d.App);
        }

        [Fact]
        public void AKnownGameIsOffUntilTurnedOnByItsKey()
        {
            var chrome = Edge with { ProgramPath = @"C:\Program Files\Google\Chrome\Application\chrome.exe", KnownGame = "Chrome", KnownGameKey = "manual:chrome" };
            var settings = new DesktopControlsSettings();
            settings.OnApps.Add("chrome.exe"); // the app lists don't count for a game
            var off = Decide(chrome, settings);
            Assert.False(off.On);
            Assert.Equal("Chrome is a game", off.Reason);
            Assert.True(off.CanToggle);
            Assert.True(off.CountsAsGame);
            Assert.Equal("chrome.exe", off.App);
            Assert.Equal("manual:chrome", off.GameKey);

            settings.OnGames.Add("manual:chrome");
            settings.OffApps.Add("chrome.exe");
            var on = Decide(chrome, settings);
            Assert.True(on.On);
            Assert.Equal("turned on in Chrome", on.Reason);
            Assert.Equal("manual:chrome", on.GameKey);
            // The earlier rules still come first.
            Assert.Equal("menu open", Decide(chrome with { MenuOpen = true }, settings).Reason);
            Assert.Equal("manual:chrome", Decide(chrome with { MenuOpen = true }, settings).GameKey);
            Assert.Equal("sleep", Decide(chrome with { Sleeping = true }, settings).Reason);
            Assert.True(DesktopControls.OnInGame(settings, "manual:chrome"));
            Assert.False(DesktopControls.OnInGame(settings, "steam:1145360"));
            settings.Enabled = false;
            Assert.False(DesktopControls.OnInGame(settings, "manual:chrome"));
        }

        [Fact]
        public void NothingReadableTheLockScreenAndGameBarAreOff()
        {
            Assert.Equal("nothing readable in front", Decide(new DesktopFacts { ProcessId = 0 }).Reason);
            Assert.Equal("nothing readable in front", Decide(new DesktopFacts { ProcessId = 4, ProgramPath = "System" }).Reason);
            Assert.Equal("nothing readable in front", Decide(Edge with { ProgramPath = null }).Reason);
            Assert.Equal("lock screen", Decide(Edge with { ProgramPath = @"C:\Windows\SystemApps\LockApp.exe" }).Reason);
            var gameBar = Decide(Edge with { ProgramPath = @"C:\Program Files\WindowsApps\Microsoft.XboxGamingOverlay\GameBar.exe" });
            Assert.Equal("Game Bar", gameBar.Reason);
            Assert.False(gameBar.CanToggle);
            Assert.Equal("Game Bar", Decide(Edge with { ProgramPath = @"C:\x\ScarlettWidget.exe" }).Reason);
        }

        [Fact]
        public void TheOffListWinsOverTheOnList()
        {
            var settings = new DesktopControlsSettings();
            settings.OffApps.Add("msedge.exe");
            settings.OnApps.Add("msedge.exe");
            var d = Decide(Edge, settings);
            Assert.False(d.On);
            Assert.Equal("turned off in msedge.exe", d.Reason);
            Assert.True(d.CanToggle);
        }

        [Fact]
        public void TheOnListWinsOverTheRules()
        {
            var settings = new DesktopControlsSettings();
            settings.OnApps.Add("kodi.exe");
            var d = Decide(Edge with { ProgramPath = @"C:\Kodi\kodi.exe" }, settings);
            Assert.True(d.On);
            Assert.Equal("turned on in kodi.exe", d.Reason);
            Assert.True(d.CountsAsGame);
        }

        [Fact]
        public void TaskViewKeepsTheControllerEvenWhenFileExplorerIsTurnedOn()
        {
            var taskView = Edge with { ProgramPath = @"C:\Windows\explorer.exe", WindowClass = "XamlExplorerHostIslandWindow", FullScreen = true };
            var d = Decide(taskView);
            Assert.False(d.On);
            Assert.Equal("Task View", d.Reason);
            // Still File Explorer for the toggle, and not a game: the desktop behind it keeps desktop controls.
            Assert.Equal("explorer.exe", d.App);
            Assert.False(d.CountsAsGame);
            Assert.True(Decide(taskView with { WindowClass = "CabinetWClass", FullScreen = false }).On);

            var s = new DesktopControlsSettings();
            s.OnApps.Add("explorer.exe");
            Assert.False(DesktopControls.Decide(s, taskView).On);
        }

        private static readonly DesktopFacts XboxTaskView = new()
        {
            ProcessId = 12012, ProgramPath = @"C:\Windows\System32\ShellHost.exe", WindowClass = "ShellUXFrameWindowClass", FullScreen = true,
            OpenedTaskView = true,
        };

        [Fact]
        public void XboxModeTaskViewKeepsFullDesktopControls()
        {
            // Full screen, but not a game: Windows doesn't drive this Task View with the controller, desktop controls do.
            var d = Decide(XboxTaskView);
            Assert.True(d.On);
            Assert.False(d.PointerOnly);
            Assert.Equal("Task View in Xbox mode", d.Reason);
            Assert.Equal("shellhost.exe", d.App);
            Assert.False(d.CountsAsGame);
            Assert.True(d.CanToggle);
        }

        [Fact]
        public void XboxModeTaskViewNeedsShellHostAndItsClass()
        {
            // The class alone, in another full-screen program, is still taken for a game.
            var other = Decide(XboxTaskView with { ProgramPath = @"C:\Games\Some\game.exe" });
            Assert.False(other.On);
            Assert.Equal("game.exe is full screen, probably a game", other.Reason);
            // Another full-screen ShellHost window is not Task View.
            Assert.Equal("shellhost.exe is full screen, probably a game", Decide(XboxTaskView with { WindowClass = "SomethingElse" }).Reason);
            // The desktop's Task View keeps its own rule.
            Assert.Equal("Task View", Decide(XboxTaskView with { ProgramPath = @"C:\Windows\explorer.exe", WindowClass = "XamlExplorerHostIslandWindow" }).Reason);
        }

        [Fact]
        public void TheSameShellHostFrameShowingAnotherScreenKeepsWindowsNavigation()
        {
            // Quick settings and ShellHost's other Xbox mode screens come in the same frame: Windows drives them with the
            // controller, so desktop controls stay off as before (the touch keyboard over them too).
            var quickSettings = Decide(XboxTaskView with { OpenedTaskView = false });
            Assert.False(quickSettings.On);
            Assert.Equal("shellhost.exe is full screen, probably a game", quickSettings.Reason);
        }

        [Fact]
        public void XboxModeTaskViewFollowsTheOffList()
        {
            var s = new DesktopControlsSettings();
            s.OffApps.Add("shellhost.exe");
            var d = DesktopControls.Decide(s, XboxTaskView);
            Assert.False(d.On);
            Assert.Equal("turned off in shellhost.exe", d.Reason);
        }

        [Fact]
        public void AppsThatTakeTheControllerThemselvesAreOff()
        {
            foreach (var cls in new[] { "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "WinUIDesktopWin32WindowClass" })
            {
                var d = Decide(Edge with { ProgramPath = @"C:\Windows\ImmersiveControlPanel\SystemSettings.exe", WindowClass = cls });
                Assert.False(d.On);
                Assert.Equal("systemsettings.exe takes the controller itself", d.Reason);
                Assert.True(d.CountsAsGame);
                Assert.True(d.CanToggle);
            }
            Assert.False(Decide(Edge with { ProgramPath = @"C:\x\XboxPcApp.exe" }).On);
            Assert.False(Decide(Edge with { ProgramPath = @"C:\Playnite\Playnite.FullscreenApp.exe" }).On);
            Assert.False(Decide(Edge with { ProgramPath = @"C:\Moonlight\Moonlight.exe" }).On);
        }

        private static readonly DesktopFacts Start = new()
        {
            ProcessId = 4321, ProgramPath = @"C:\Windows\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe",
            WindowClass = "Windows.UI.Core.CoreWindow",
        };

        [Fact]
        public void WindowsOwnSurfacesKeepOnlyThePointer()
        {
            foreach (var path in new[]
            {
                Start.ProgramPath!,
                @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe",
                @"C:\Windows\SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe",
            })
            {
                var d = Decide(Start with { ProgramPath = path });
                Assert.True(d.On);
                Assert.True(d.PointerOnly);
                Assert.False(d.CountsAsGame);
                Assert.True(d.CanToggle);
            }
        }

        [Fact]
        public void QuickSettingsKeepsFullDesktopControls()
        {
            var d = Decide(Start with { ProgramPath = @"C:\Windows\System32\ShellHost.exe", WindowClass = "ControlCenterWindow" });
            Assert.True(d.On);
            Assert.False(d.PointerOnly);
        }

        [Fact]
        public void PointerOnlyNeedsTheirWindowClass()
        {
            // Another window of the same programs is not one of the surfaces.
            Assert.False(Decide(Start with { WindowClass = "SomethingElse" }).PointerOnly);
        }

        [Fact]
        public void TheOffAndOnListsStillDecideOverStart()
        {
            var off = new DesktopControlsSettings();
            off.OffApps.Add("startmenuexperiencehost.exe");
            Assert.False(Decide(Start, off).On);
            var on = new DesktopControlsSettings();
            on.OnApps.Add("startmenuexperiencehost.exe");
            var d = Decide(Start, on);
            Assert.True(d.On);
            Assert.False(d.PointerOnly);
        }

        [Fact]
        public void PointerOnlyKeepsTheMouseAndDropsTheRest()
        {
            var settings = new DesktopControlsSettings();
            var only = DesktopControls.PointerOnlySettings(settings);
            foreach (var id in DesktopMap.Buttons)
            {
                var kind = DesktopMap.KindOf(DesktopMap.Get(only, id));
                if (DesktopMap.KindOf(DesktopMap.Get(settings, id)) == DesktopFunctionKind.Mouse) Assert.Equal(DesktopFunctionKind.Mouse, kind);
                else Assert.Equal(DesktopFunctionKind.Nothing, kind);
            }
            Assert.Equal(DesktopFunctionKind.Mouse, DesktopMap.KindOf(DesktopMap.Get(only, GamepadInputId.RT)));
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Get(only, GamepadInputId.DPadUp)));
            Assert.Equal(DesktopMap.StickNothing, DesktopMap.StickMode(only, left: true));
            Assert.Equal(DesktopMap.StickPointer, DesktopMap.StickMode(only, left: false));
            // The saved settings are left as they are.
            Assert.Equal(DesktopFunctionKind.Key, DesktopMap.KindOf(DesktopMap.Get(settings, GamepadInputId.DPadUp)));
        }

        [Fact]
        public void SteamIsADesktopAppUntilBigPictureFillsTheScreen()
        {
            var steam = Edge with { ProgramPath = @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe" };
            Assert.True(Decide(steam).On);
            var bigPicture = Decide(steam with { FullScreen = true });
            Assert.False(bigPicture.On);
            Assert.Equal("steamwebhelper.exe takes the controller itself", bigPicture.Reason);
        }

        [Fact]
        public void AnUnknownProgramFullScreenIsProbablyAGame()
        {
            var d = Decide(Edge with { ProgramPath = @"D:\Games\Indie\indie.exe", FullScreen = true });
            Assert.False(d.On);
            Assert.Equal("indie.exe is full screen, probably a game", d.Reason);
            Assert.True(d.CountsAsGame);
            // Not full screen: an ordinary app.
            Assert.True(Decide(Edge with { ProgramPath = @"D:\Games\Indie\indie.exe" }).On);
        }

        [Fact]
        public void KnownDesktopProgramsStayOnFullScreen()
        {
            foreach (var program in new[] { "msedge.exe", "chrome.exe", "firefox.exe", "vlc.exe", "mpv.exe", "explorer.exe" })
            {
                var d = Decide(Edge with { ProgramPath = @"C:\x\" + program, FullScreen = true });
                Assert.True(d.On, program);
                Assert.False(d.CountsAsGame, program);
            }
        }

        [Fact]
        public void OnForFollowsTheListsAndTheRules()
        {
            var s = new DesktopControlsSettings();
            Assert.True(DesktopControls.OnFor(s, "msedge.exe", countsAsGame: false));
            Assert.False(DesktopControls.OnFor(s, "indie.exe", countsAsGame: true));
            s.OnApps.Add("indie.exe");
            Assert.True(DesktopControls.OnFor(s, "indie.exe", countsAsGame: true));
            s.OffApps.Add("msedge.exe");
            Assert.False(DesktopControls.OnFor(s, "msedge.exe", countsAsGame: false));
            Assert.False(DesktopControls.OnFor(new DesktopControlsSettings { Enabled = false }, "notepad.exe", countsAsGame: false));
        }

        [Fact]
        public void FullScreenMeansTheWholeMonitorWithoutACaption()
        {
            Assert.True(DesktopControls.CoversMonitor(0, 0, 1920, 1080, 0, 0, 1920, 1080, hasCaption: false));
            Assert.False(DesktopControls.CoversMonitor(0, 0, 1920, 1080, 0, 0, 1920, 1080, hasCaption: true));
            Assert.False(DesktopControls.CoversMonitor(-8, -8, 1928, 1088, 0, 0, 1920, 1080, hasCaption: false));
            Assert.True(DesktopControls.CoversMonitor(1920, 0, 5760, 2160, 1920, 0, 5760, 2160, hasCaption: false));
        }

        [Fact]
        public void TheTouchKeyboardHoldsBackKeysAndActionsOnly()
        {
            Assert.True(DesktopControls.HeldBackByKeyboard(DesktopFunctionKind.Key));
            Assert.True(DesktopControls.HeldBackByKeyboard(DesktopFunctionKind.Action));
            Assert.False(DesktopControls.HeldBackByKeyboard(DesktopFunctionKind.Mouse));
            Assert.False(DesktopControls.HeldBackByKeyboard(DesktopFunctionKind.Nothing));
        }

        [Fact]
        public void TriggersArePressedPastHalfTravel()
        {
            Assert.Equal(0u, DesktopControls.PressedMask(0, 0.49, 0.2));
            Assert.Equal(1u << 16, DesktopControls.PressedMask(0, 0.5, 0));
            Assert.Equal(0x1000u | (1u << 17), DesktopControls.PressedMask(0x1000, 0, 1));
        }

        // ── View and Menu ──

        [Fact]
        public void AShortPressIsATapWhenLetGo()
        {
            var p = new ViewMenuPresses();
            Assert.Equal(ViewMenuEvents.None, p.Update(view: true, menu: false, 0));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: true, menu: false, 0.1));
            Assert.Equal(ViewMenuEvents.TapView, p.Update(view: false, menu: false, 0.2));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, 0.3));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: true, 1));
            Assert.Equal(ViewMenuEvents.TapMenu, p.Update(view: false, menu: false, 1.2));
        }

        [Fact]
        public void ALongPressIsNotATap()
        {
            var p = new ViewMenuPresses();
            p.Update(view: true, menu: false, 0);
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, ViewMenuPresses.LongPress));
            p.Update(view: false, menu: true, 1);
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, 1.55));
        }

        [Fact]
        public void HoldingMenuOpensTheCardOnceAndNoTapFollows()
        {
            var p = new ViewMenuPresses();
            p.Update(view: false, menu: true, 0);
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: true, 0.5));
            Assert.Equal(ViewMenuEvents.HoldMenu, p.Update(view: false, menu: true, 0.61));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: true, 1.5));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, 1.6));
            // The next press starts afresh.
            p.Update(view: false, menu: true, 2);
            Assert.Equal(ViewMenuEvents.HoldMenu, p.Update(view: false, menu: true, 2.7));
        }

        [Fact]
        public void ViewAndMenuTogetherAreTheMenuShortcutNotTaps()
        {
            var p = new ViewMenuPresses();
            p.Update(view: true, menu: false, 0);
            p.Update(view: true, menu: true, 0.05);
            // Letting go of one first doesn't make the other one a tap, and holding doesn't open the card.
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: true, 0.1));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: true, 0.9));
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, 1));
            // Afterwards taps work again.
            p.Update(view: true, menu: false, 2);
            Assert.Equal(ViewMenuEvents.TapView, p.Update(view: false, menu: false, 2.1));
        }

        [Fact]
        public void ResetForgetsAPressUnderWay()
        {
            var p = new ViewMenuPresses();
            p.Update(view: true, menu: false, 0);
            p.Reset();
            Assert.Equal(ViewMenuEvents.None, p.Update(view: false, menu: false, 0.1));
        }

        [Fact]
        public void OffWhileGameBarIsOnScreenOverAnApp()
        {
            // In Xbox mode the app stays the window in front while Game Bar is up.
            var d = Decide(Edge with { GameBarOnScreen = true });
            Assert.False(d.On);
            Assert.Equal("Game Bar is on screen", d.Reason);
            // The toggle acts on the app behind Game Bar.
            Assert.True(d.CanToggle);
            Assert.Equal("msedge.exe", d.App);
        }

        [Fact]
        public void OffWhileGameBarIsOnScreenOverAGameTheyWereTurnedOnFor()
        {
            var settings = new DesktopControlsSettings { OnGames = new() { "manual:chrome" } };
            var facts = Edge with { KnownGame = "Chrome", KnownGameKey = "manual:chrome" };
            Assert.True(Decide(facts, settings).On);
            var d = Decide(facts with { GameBarOnScreen = true }, settings);
            Assert.False(d.On);
            Assert.Equal("manual:chrome", d.GameKey);
        }

        [Fact]
        public void WindowsControllerKeysAreTheButtonsTheDPadAndTheSticks()
        {
            Assert.True(GamepadKeyBlock.IsGamepadKey(0xC3));  // A
            Assert.True(GamepadKeyBlock.IsGamepadKey(0xCB));  // D-pad up
            Assert.True(GamepadKeyBlock.IsGamepadKey(0xDA));  // right stick left
            Assert.False(GamepadKeyBlock.IsGamepadKey(0xC2)); // the key before
            Assert.False(GamepadKeyBlock.IsGamepadKey(0xDB)); // [ on a keyboard
            Assert.False(GamepadKeyBlock.IsGamepadKey(0x26)); // the up arrow the Desktop map sends
            Assert.False(GamepadKeyBlock.IsGamepadKey(0x0D)); // Enter
        }

        [Fact]
        public void AControllerKeyIsHeldBackWhileTheWindowIsInFront()
        {
            var block = new GamepadKeyBlock();
            Assert.True(block.Swallows(0xCB, down: true, inFront: true));
            Assert.True(block.Swallows(0xCB, down: true, inFront: true)); // its repeat
            Assert.True(block.Swallows(0xCB, down: false, inFront: true));
        }

        [Fact]
        public void AControllerKeyPassesWhileAnotherWindowIsInFront()
        {
            var block = new GamepadKeyBlock();
            Assert.False(block.Swallows(0xC3, down: true, inFront: false));
            Assert.False(block.Swallows(0xC3, down: false, inFront: false));
        }

        [Fact]
        public void OtherKeysAlwaysPass()
        {
            var block = new GamepadKeyBlock();
            Assert.False(block.Swallows(0x26, down: true, inFront: true));
            Assert.False(block.Swallows(0x26, down: false, inFront: true));
            Assert.False(block.Swallows(0x1B, down: true, inFront: true));
        }

        [Fact]
        public void AReleaseIsHeldBackWhenItsPressWasEvenAfterTheFocusMoved()
        {
            var block = new GamepadKeyBlock();
            Assert.True(block.Swallows(0xC4, down: true, inFront: true));
            Assert.True(block.Swallows(0xC4, down: false, inFront: false));
            // Only that one release: the next press belongs to the new window.
            Assert.False(block.Swallows(0xC4, down: true, inFront: false));
            Assert.False(block.Swallows(0xC4, down: false, inFront: false));
        }

        [Fact]
        public void AReleasePassesWhenItsPressDidEvenOnceTheWindowIsInFront()
        {
            var block = new GamepadKeyBlock();
            Assert.False(block.Swallows(0xCF, down: true, inFront: false));
            Assert.False(block.Swallows(0xCF, down: false, inFront: true));
        }

        [Fact]
        public void EachControllerKeyIsFollowedOnItsOwn()
        {
            var block = new GamepadKeyBlock();
            Assert.True(block.Swallows(0xC3, down: true, inFront: true));
            Assert.False(block.Swallows(0xDA, down: true, inFront: false));
            Assert.True(block.Swallows(0xC3, down: false, inFront: false));
            Assert.False(block.Swallows(0xDA, down: false, inFront: true));
        }

        [Fact]
        public void ResetForgetsControllerKeysHeldBack()
        {
            var block = new GamepadKeyBlock();
            block.Swallows(0xCB, down: true, inFront: true);
            block.Reset();
            Assert.False(block.Swallows(0xCB, down: false, inFront: false));
        }
    }
}
