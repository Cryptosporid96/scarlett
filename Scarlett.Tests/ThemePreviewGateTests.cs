using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The tests that turn a theme preview on run one at a time: the preview is static, and the plugin runtime's tests,
    /// which ask the same gate, must never see one on.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ThemePreviewCollection
    {
        /// <summary>The collection's name.</summary>
        public const string Name = "ThemePreview";
    }

    /// <summary>
    /// The theme preview's gate (docs/theme-packages.md, section 4): what <see cref="ThemePreview"/> says with a preview on
    /// and off, and every place in the app that must ask it before an action leaves Scarlett or changes something.
    /// </summary>
    [Collection(ThemePreviewCollection.Name)]
    public sealed class ThemePreviewGateTests
    {
        /// <summary>
        /// Every held-back entry point: the gate it asks, the source file, and the method's declaration as the file has it.
        /// A new kind of held-back action is added to <see cref="PreviewGate"/> and to this table together.
        /// </summary>
        private static readonly (PreviewGate Gate, string File, string Method)[] Gates =
        [
            // Starting a game: Home, the Library, the game page and search all start through the launch screen.
            (PreviewGate.Launch, "Scarlett/Surfaces/Launch/LaunchSurface.cs", "public async void Launch()"),
            (PreviewGate.Launch, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),
            (PreviewGate.Launch, "Scarlett/Surfaces/GameMenu/GameMenuSurface.QuickGameTab.cs", "private void QuickStartRecent(string key)"),

            // Waking a game: from Home, the game menu, Quick access, the living-room panel, and from outside Scarlett
            // (the Xbox button, a notification, the Quick Resume strip), which all end in ResumeSuspendedAsync.
            (PreviewGate.Resume, "Scarlett/Surfaces/Resume/ResumeTransition.cs", "public async Task ResumeSuspendedAsync(Game g)"),
            (PreviewGate.Resume, "Scarlett/Surfaces/Launch/LaunchSurface.cs", "public async void Launch()"),
            (PreviewGate.Resume, "Scarlett/Surfaces/Home/HomeSurface.cs", "private async Task PlayByStateAsync(Game g)"),
            (PreviewGate.Resume, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),
            (PreviewGate.Resume, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private async void MenuSwitchTo(string key)"),
            (PreviewGate.Resume, "Scarlett/Surfaces/GameMenu/GameMenuSurface.QuickGameTab.cs", "private void QuickSwitchToRunning(string key)"),
            (PreviewGate.Resume, "Scarlett/Surfaces/LivingRoom/LivingRoomPanels.cs", "private void Open(string id, object? argument)"),

            (PreviewGate.Suspend, "Scarlett/Surfaces/Home/HomeSurface.cs", "private void SuspendFromHome(Game g)"),
            (PreviewGate.Suspend, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),

            (PreviewGate.Close, "Scarlett/Surfaces/Home/HomeSurface.cs", "private void CloseGameWithWarning(Game g)"),
            (PreviewGate.Close, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),
            (PreviewGate.Close, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void AskKillSuspended(SuspendedGame entry)"),
            (PreviewGate.Close, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void GameMenuInput(PadButton b)"),
            (PreviewGate.Close, "Scarlett/Surfaces/LivingRoom/LivingRoomPanels.cs", "private void Open(string id, object? argument)"),

            // Installing: a store's game, a download's controls, drivers, Scarlett's own update and repair, the frame counter.
            (PreviewGate.Install, "Scarlett/Pages/ShellPage.Search.cs", "private async Task GetStoreItemAsync(StoreItem s)"),
            (PreviewGate.Install, "Scarlett/Surfaces/Library/LibrarySurface.cs", "private bool DownloadInput(PadButton b)"),
            (PreviewGate.Install, "Scarlett/Surfaces/GamePage/GamePageSurface.cs", "private void TogglePageDownload()"),
            (PreviewGate.Install, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.cs", "internal void RegisterGameActions()"),
            (PreviewGate.Install, "Scarlett/Surfaces/Settings/Rows/UpdatesSettingsRows.Drivers.cs", "private void StartInstall(IReadOnlyList<DriverOffer> offers)"),
            (PreviewGate.Install, "Scarlett/Surfaces/Settings/Rows/UpdatesSettingsRows.Drivers.cs", "private void ConfirmRollBack(KeptDriver kept)"),
            (PreviewGate.Install, "Scarlett/Pages/ShellPage.Settings.cs", "void ISettingsHost.CheckForUpdate()"),
            (PreviewGate.Install, "Scarlett/Pages/ShellPage.Settings.cs", "void ISettingsHost.RepairScarlett()"),
            (PreviewGate.Install, "Scarlett/Pages/ShellPage.Surfaces.cs", "void IShellHost.RunFpsSetup()"),

            (PreviewGate.Uninstall, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Game.cs", "internal async void UninstallGame(Game g)"),

            (PreviewGate.Buy, "Scarlett/Surfaces/GamePage/GamePageSurface.cs", "private async Task PagePrimaryAsync()"),
            (PreviewGate.Buy, "Scarlett/Pages/ShellPage.Surfaces.cs", "void IShellHost.OpenPhoneCheckout(string checkout)"),

            (PreviewGate.SignIn, "Scarlett/Surfaces/Accounts/SignInPanels.Xbox.cs", "internal void OpenXboxSignIn()"),
            (PreviewGate.SignIn, "Scarlett/Surfaces/Accounts/SignInPanels.Steam.cs", "internal void OpenSteamSignIn()"),
            (PreviewGate.SignIn, "Scarlett/Surfaces/Accounts/SignInPanels.cs", "internal async void OpenEpicSignIn(Action? after)"),

            (PreviewGate.Power, "Scarlett/Services/Power/PowerService.cs", "public static void SetGameWatts(Game g, PowerSource s, int watts, bool apply = true)"),
            // A game's preset edited from Home (≡ Options → Game preset).
            (PreviewGate.Power, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetPowerWay(Game g, PowerSource s, PowerWay way)"),
            (PreviewGate.Power, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetPowerWatts(Game g, PowerSource s, int watts)"),
            (PreviewGate.Power, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetDynamicTarget(Game g, PowerSource s, int fps)"),
            (PreviewGate.Power, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetPlayTime(Game g, int minutes)"),
            (PreviewGate.Performance, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetFrameLimitFromHome(Game g, int fps)"),
            (PreviewGate.SaveSetting, "Scarlett/Services/GamePresets.cs", "public static PresetChange SetOnFromHome(Game g, bool on)"),
            (PreviewGate.SaveSetting, "Scarlett/Services/GamePresets.cs", "private static PresetChange Edit(Game g, string what, Action<GamePreset> change, Reach reach)"),
            (PreviewGate.SaveSetting, "Scarlett/Services/GamePresets.cs", "public static void Reset(Game g)"),
            (PreviewGate.SaveSetting, "Scarlett/Services/GamePresets.cs", "public static PresetChange CopyFrom(Game g, Game from)"),
            (PreviewGate.Power, "Scarlett/Services/Power/PowerService.cs", "public static void SetDefaultWatts(PowerSource s, int watts)"),
            (PreviewGate.Power, "Scarlett/Services/CommandCenterBridge.cs", "private static void Execute(JsonObject c)"),
            (PreviewGate.Power, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),

            (PreviewGate.Performance, "Scarlett/Surfaces/Settings/Rows/PerformanceSettingsRows.cs", "private async void ChooseVideoMemory(Services.Devices.IGraphicsMemory memory, long megabytes)"),
            (PreviewGate.Performance, "Scarlett/Surfaces/Settings/Rows/PerformanceSettingsRows.cs", "private IReadOnlyList<PadRow> LosslessScalingSettingsRows()"),
            (PreviewGate.Performance, "Scarlett/Services/CommandCenterBridge.cs", "private static void Execute(JsonObject c)"),

            (PreviewGate.ControlSwitch, "Scarlett/Surfaces/ControlSwitch/ControlSwitchFlow.cs", "internal async void SwitchControl(string? target)"),
            (PreviewGate.ControlSwitch, "Scarlett/Surfaces/ControlSwitch/ControlSwitchFlow.cs", "private async void RetakeArmouryCrate()"),
            (PreviewGate.ControlSwitch, "Scarlett/Surfaces/ControlSwitch/ControlSwitchFlow.cs", "private async void FinishScarlettControl()"),
            (PreviewGate.ControlSwitch, "Scarlett/Surfaces/ControlSwitch/ControlSwitchFlow.cs", "private async void TurnArmouryCrateBackOn()"),

            // The full in-game menu: before the game is paused or its picture taken.
            (PreviewGate.GameMenu, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void Press(string id, object? argument)"),

            // Settings: every list's change (switch, segment, stepper, choice, move, a row that does something), the
            // questions and text boxes that come before a change, and the save itself as the backstop.
            (PreviewGate.SaveSetting, "Scarlett/Controls/PadList.cs", "private void AddSettingsRow(PadRow r)"),
            (PreviewGate.SaveSetting, "Scarlett/Controls/PadList.cs", "private void OpenChoices(PadRow r)"),
            (PreviewGate.SaveSetting, "Scarlett/Controls/PadList.cs", "private bool Step(int dir)"),
            (PreviewGate.SaveSetting, "Scarlett/Controls/PadList.cs", "private void PickUp()"),
            (PreviewGate.SaveSetting, "Scarlett/Controls/PadList.cs", "private void InvokeCurrent()"),
            (PreviewGate.SaveSetting, "Scarlett/Controls/SettingsView.cs", "private void RunExtra()"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/Settings/Rows/SettingsRowsBase.cs", "internal static void Saved(string setting)"),
            (PreviewGate.SaveSetting, "Scarlett/Pages/ShellPage.Panels.cs", "private void Confirm(PanelSide side, string question, string yes, Action action)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/Panels/TextEntry.cs", "internal void Edit(string title, string hint, string? current, Action<string?> save, bool multiline = false)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/Controller/ControllerPages.cs", "private void ResetLabel(ControllerMapEditor.Label label)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/Controller/ControllerPages.cs", "private void OpenKeyPicker("),
            (PreviewGate.SaveSetting, "Scarlett/Plugins/PluginRuntime.cs", "public void TabAction(string tabId, string rowId)"),
            (PreviewGate.SaveSetting, "Scarlett/Plugins/PluginRuntime.cs", "public void TabChange(string tabId, string rowId, object value)"),
            // The library: hiding, renaming, art, details, adding a game or a program.
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Game.cs", "private void SetHidden(Game g, bool hidden)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Game.cs", "private void OpenRename(Game g)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Artwork.cs", "private void OpenArtMenu(Game g)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Artwork.cs", "private void RefreshArt(Game game)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.Details.cs", "private void OpenDetailsMenu(Game g)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/AddGame/AddGamePanels.cs", "private void AddProgram(string name, LaunchKind kind, string target, bool isApp, Game? replace = null)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/AddGame/AddGamePanels.Emulation.cs", "private void AddEmulated(IReadOnlyCollection<FoundRom> games)"),
            (PreviewGate.SaveSetting, "Scarlett/Surfaces/AddGame/AddGamePanels.Emulation.cs", "private void OpenAddByHand("),

            // Quick access over Home: it opens, but none of its rows (plugin tabs' included) changes anything.
            (PreviewGate.QuickAccessChange, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void ActivateMenuItem(MenuItem item)"),
            (PreviewGate.QuickAccessChange, "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void GameMenuInput(PadButton b)"),
            (PreviewGate.QuickAccessChange, "Scarlett/Surfaces/GameMenu/GameMenuSurface.CommandCenter.cs", "private void StartBoardEdit()"),
            (PreviewGate.QuickAccessChange, "Scarlett/Plugins/PluginRuntime.cs", "public void TabAction(string tabId, string rowId)"),
            (PreviewGate.QuickAccessChange, "Scarlett/Plugins/PluginRuntime.cs", "public void TabChange(string tabId, string rowId, object value)"),

            (PreviewGate.PluginAction, "Scarlett/Plugins/PluginRuntime.cs", "public void RunAction(string actionId, GameInfo game)"),
            (PreviewGate.PluginAction, "Scarlett/Plugins/PluginHost.cs", "private void AddGameAction(PluginRuntime runtime, PluginActionHead head)"),

            (PreviewGate.LeaveScarlett, "Scarlett/Pages/ShellPage.Surfaces.cs", "void IShellHost.OpenUri(string uri)"),
            (PreviewGate.LeaveScarlett, "Scarlett/Pages/ShellPage.Surfaces.cs", "void IShellHost.ExitToDesktop()"),
            (PreviewGate.LeaveScarlett, "Scarlett/Pages/ShellPage.Surfaces.cs", "void IShellHost.CloseScarlett()"),
            (PreviewGate.LeaveScarlett, "Scarlett/Surfaces/GameOptions/GameOptionsPanels.cs", "internal void RegisterGameActions()"),
            (PreviewGate.LeaveScarlett, "Scarlett/MainWindow.xaml.cs", "private void RunHoldAction(string action)"),
            (PreviewGate.LeaveScarlett, "Scarlett/MainWindow.xaml.cs", "private void OpenWidget()"),
        ];

        /// <summary>Each entry point's method asks the gate it is listed with.</summary>
        [Fact]
        public void EveryEntryPointAsksItsGate()
        {
            var missing = new List<string>();
            foreach (var (gate, file, method) in Gates)
            {
                string body = MethodBody(file, method);
                if (!body.Contains("ThemePreview.Holds(") || !body.Contains("PreviewGate." + gate))
                    missing.Add($"{file}: {method} does not ask ThemePreview.Holds(PreviewGate.{gate})");
            }
            Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
        }

        /// <summary>
        /// Over a game, the menu button never meets a held-back press with nothing to show: it brings Scarlett to the front,
        /// where the preview ends (ThemeTrialFlow.BackToScarlett). Quick access's Game tab and lists run model actions, which
        /// ask the gate for each action themselves, so its Home and Resume go on.
        /// </summary>
        [Fact]
        public void OverAGameTheMenuButtonAndQuickAccessHomeLeadBackToScarlett()
        {
            Assert.Contains("BackToScarlettFromPreview()", MethodBody("Scarlett/MainWindow.xaml.cs", "private async void OpenGameMenu(Game game, IntPtr hwnd, bool preferKeyboard)"));
            Assert.Contains("!item.AsksItself && ThemePreview.Holds(", MethodBody("Scarlett/Surfaces/GameMenu/GameMenuSurface.cs", "private void ActivateMenuItem(MenuItem item)"));
            string tab = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Surfaces", "GameMenu", "GameMenuSurface.QuickGameTab.cs"));
            Assert.Contains("ByPress(AddItem(tile, 1, i, () => _model.Run(id)))", tab);
            Assert.Contains("ByPress(AddItem(resume, 0, 0, () => _model.Run(GameMenuViewModel.Resume)))", tab);
        }

        /// <summary>
        /// A settings row's press is held back unless it opens a page or changes nothing: a theme's Preview rows (its page,
        /// and the page after an import) say so, so another theme can be previewed from a preview.
        /// </summary>
        [Fact]
        public void PreviewRowsPassAndOtherSettingsRowsAreHeld()
        {
            Assert.True(ThemePreview.RowChanges(invoke: true, adjust: false, settingsRows: true, opensPage: false, changesNothing: false));
            Assert.False(ThemePreview.RowChanges(invoke: true, adjust: false, settingsRows: true, opensPage: true, changesNothing: false));
            Assert.False(ThemePreview.RowChanges(invoke: true, adjust: false, settingsRows: true, opensPage: false, changesNothing: true));
            Assert.False(ThemePreview.RowChanges(invoke: true, adjust: false, settingsRows: false, opensPage: false, changesNothing: false));
            Assert.True(ThemePreview.RowChanges(invoke: false, adjust: true, settingsRows: true, opensPage: false, changesNothing: false));
            Assert.False(ThemePreview.RowChanges(invoke: false, adjust: false, settingsRows: true, opensPage: false, changesNothing: false));

            Assert.Contains("ThemePreview.RowChanges(", MethodBody("Scarlett/Controls/PadList.cs", "private void InvokeCurrent()"));
            string rows = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Surfaces", "Settings", "Rows", "ExtensionsSettingsRows.cs"));
            int previews = 0, passing = 0;
            foreach (var block in rows.Split("rows.Add(new()"))
            {
                if (!block.Contains("L10n.Get(\"PreviewTheme\")")) continue;
                previews++;
                if (block.Contains("ChangesNothing = true")) passing++;
            }
            Assert.Equal(2, previews);
            Assert.Equal(previews, passing);
        }

        /// <summary>The automatic update closes Scarlett: it waits while a preview or the Keep theme prompt is on.</summary>
        [Fact]
        public void TheAutomaticUpdateWaitsForATrial()
        {
            string page = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Pages", "ShellPage.xaml.cs"));
            int at = page.IndexOf("private bool GoodMomentToUpdate() =>", StringComparison.Ordinal);
            Assert.True(at >= 0, "GoodMomentToUpdate is gone");
            string rule = page[at..page.IndexOf(';', at)];
            Assert.Contains("ThemeChange.TrialOn", rule);
        }

        /// <summary>
        /// What a preview holds only while Scarlett is in front reads any of Scarlett's own windows as in front (Quick
        /// access over Home included), not the main window alone.
        /// </summary>
        [Fact]
        public void HeldWhileScarlettIsInFrontMeansAnyOfItsWindows()
        {
            Assert.Contains("ScarlettInFront && action is HoldShortcuts.TaskView", MethodBody("Scarlett/MainWindow.xaml.cs", "private void RunHoldAction(string action)"));
            Assert.Contains("if (ScarlettInFront && Surfaces.Themes.ThemePreview.Holds(", MethodBody("Scarlett/MainWindow.xaml.cs", "private void OpenWidget()"));
            string preview = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "MainWindow.Preview.cs"));
            Assert.Contains("ScarlettInFront => GameSession.ForegroundProcessId == Environment.ProcessId", preview);
        }

        /// <summary>No preview or theme change begins while Scarlett's update is downloading: its Setup would close Scarlett.</summary>
        [Fact]
        public void NoTrialBeginsDuringAnUpdate()
        {
            Assert.Contains("_installingUpdate = true;", MethodBody("Scarlett/Pages/ShellPage.xaml.cs", "private async void InstallUpdate(UpdateCheck.Release release)"));
            string page = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Pages", "ShellPage.Rebuild.cs"));
            Assert.Contains("Updating: _installingUpdate", page);
            Assert.Contains("ShellRebuildBlock.Updating => L10n.Get(", page);
            Assert.Contains("var block = CanRebuildShell();", MethodBody("Scarlett/MainWindow.Preview.cs", "private string? StartPreview(string themeId)"));
            string propose = MethodBody("Scarlett/MainWindow.Preview.cs", "private string? ProposeTheme(string themeId, Func<string?>? beforeBuild = null)");
            Assert.Contains("var block = CanRebuildShell();", propose);
            // An update of the theme in use is installed (beforeBuild) only once the shell can be built again: a refusal installs nothing.
            int canRebuild = propose.IndexOf("var block = CanRebuildShell();", StringComparison.Ordinal);
            int install = propose.IndexOf("beforeBuild?.Invoke()", StringComparison.Ordinal);
            Assert.True(install > canRebuild, "ProposeTheme runs beforeBuild before it knows the shell can be built again.");
        }

        /// <summary>Every kind of held-back action has at least one entry point in the table.</summary>
        [Fact]
        public void EveryGateHasAnEntryPoint()
        {
            var listed = Gates.Select(g => g.Gate).ToHashSet();
            var unlisted = Enum.GetValues<PreviewGate>().Where(g => !listed.Contains(g)).ToList();
            Assert.True(unlisted.Count == 0, "No entry point for " + string.Join(", ", unlisted));
        }

        /// <summary>With no preview on, the gate lets everything through and tells the player nothing.</summary>
        [Fact]
        public void HoldsNothingWithoutAPreview()
        {
            var told = new List<PreviewGate>();
            ThemePreview.HeldBack = told.Add;
            try
            {
                ThemePreview.End();
                Assert.False(ThemePreview.Active);
                foreach (var gate in Enum.GetValues<PreviewGate>()) Assert.False(ThemePreview.Holds(gate));
                Assert.Empty(told);
            }
            finally
            {
                ThemePreview.HeldBack = null;
            }
        }

        /// <summary>A preview holds every kind of action back and tells the player which, each time.</summary>
        [Fact]
        public void APreviewHoldsEveryGateBack()
        {
            var told = new List<PreviewGate>();
            int changes = 0;
            void Changed() => changes++;
            ThemePreview.HeldBack = told.Add;
            ThemePreview.Changed += Changed;
            try
            {
                ThemePreview.Begin("blades", "Blades");
                Assert.True(ThemePreview.Active);
                Assert.Equal("blades", ThemePreview.PreviewingId);
                Assert.Equal("Blades", ThemePreview.PreviewingName);
                Assert.Equal(1, changes);

                var gates = Enum.GetValues<PreviewGate>();
                foreach (var gate in gates) Assert.True(ThemePreview.Holds(gate));
                Assert.Equal(gates, told);
            }
            finally
            {
                ThemePreview.End();
                ThemePreview.Changed -= Changed;
                ThemePreview.HeldBack = null;
            }
        }

        /// <summary>Ending a preview lets everything through again; ending none changes nothing and announces nothing.</summary>
        [Fact]
        public void EndLetsEverythingThroughAndTwiceIsNothing()
        {
            int changes = 0;
            void Changed() => changes++;
            ThemePreview.Changed += Changed;
            try
            {
                ThemePreview.Begin("blades", "Blades");
                ThemePreview.End();
                Assert.False(ThemePreview.Active);
                Assert.Null(ThemePreview.PreviewingId);
                Assert.Equal("", ThemePreview.PreviewingName);
                Assert.False(ThemePreview.Holds(PreviewGate.Launch));
                Assert.Equal(2, changes);

                ThemePreview.End();
                Assert.Equal(2, changes);
            }
            finally
            {
                ThemePreview.End();
                ThemePreview.Changed -= Changed;
            }
        }

        /// <summary>A preview asked for with no shell to show it in is refused with a reason; with one, the shell answers.</summary>
        [Fact]
        public void StartGoesToTheShell()
        {
            var before = ThemePreview.Starter;
            try
            {
                ThemePreview.Starter = null;
                Assert.NotNull(ThemePreview.Start("blades"));

                string? asked = null;
                ThemePreview.Starter = id => { asked = id; return null; };
                Assert.Null(ThemePreview.Start("blades"));
                Assert.Equal("blades", asked);
            }
            finally
            {
                ThemePreview.Starter = before;
            }
        }

        /// <summary>
        /// The body of the method declared as <paramref name="declaration"/> in <paramref name="file"/> (relative to the
        /// repository), from its opening brace to the one that closes it.
        /// </summary>
        private static string MethodBody(string file, string declaration)
        {
            string path = Path.Combine(ThemeSchemaTests.RepoRoot(), file);
            Assert.True(File.Exists(path), $"{file} is missing");
            string text = File.ReadAllText(path);
            int at = text.IndexOf(declaration, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{file}: no {declaration}");
            int open = text.IndexOf('{', at);
            Assert.True(open >= 0, $"{file}: {declaration} has no body");
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) return text[open..(i + 1)];
            }
            Assert.Fail($"{file}: {declaration} never closes");
            return "";
        }
    }
}
