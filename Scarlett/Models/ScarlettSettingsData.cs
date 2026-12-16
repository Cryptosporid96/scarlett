using Scarlett.Services;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    public sealed class ScarlettSettingsData
    {
        public bool OnboardingCompleted { get; set; }
        public bool WelcomeTourCompleted { get; set; }
        /// <summary>
        /// The version whose "Scarlett updated" screen was last finished, as "0.1.10" (UpdateFlow.Format); first-run setup
        /// sets it too. Null in settings written by 0.1.9 or older, which counts as 0.1.9.
        /// </summary>
        public string? LastSeenVersion { get; set; }
        /// <summary>The update screen's setup steps already offered on this install (FeatureSteps), so each is asked once.</summary>
        public List<string> SeenUpdateSteps { get; set; } = new();
        /// <summary>
        /// "Don't ask again" on the Discord invitation: it no longer ends every update screen (UpdateFlow.Offered). Set
        /// from that page, in first-run setup or after an update.
        /// </summary>
        public bool DiscordInviteOff { get; set; }
        public string? DeviceProfile { get; set; }
        public ulong LivingRoomDisplay { get; set; }
        /// <summary>Interface size in percent (see InterfaceScale): 100 fits a living-room PC's display, and follows Windows on a handheld.</summary>
        public int InterfaceSize { get; set; } = 100;
        /// <summary>How Settings presents its categories: "rail" (a sidebar beside the rows) or "hub" (a grid of tiles). Anything else = rail.</summary>
        public string SettingsLayout { get; set; } = "rail";
        /// <summary>
        /// The accent color (Settings → Appearance → Colors), one pick for every theme: "windows" follows the accent picked
        /// in Windows; otherwise an id from Theming.Palette.AccentSwatches, or "theme" (Theming.ThemeColorChoice.Id), the
        /// accent of the theme in use where it gives one. Anything else, and Theme under a theme without an accent, counts
        /// as "windows" (Palette.ApplyChoices). Applying or leaving a theme never changes it.
        /// </summary>
        public string? AccentColor { get; set; } = Theming.Palette.WindowsAccentChoice;
        /// <summary>
        /// The highlight and background picks of each theme (Settings → Appearance → Colors), by theme id (Scarlett Default's
        /// is "scarlett.default"): each theme shows its own, and one without picks its own colours (Theming.ThemeColorPicks).
        /// </summary>
        public Dictionary<string, Theming.ColorPicks> ThemeColors { get; set; } = new();
        /// <summary>
        /// Before each theme kept its own: the highlight ("white", "accent" or a swatch id) of every theme. Read only to
        /// move it into Scarlett Default's <see cref="ThemeColors"/> on load (SettingsStore,
        /// Theming.ThemeColorPicks.MigrateHighlight), then dropped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HighlightColor { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool X20DeviceProfileMigrated { get; set; }
        public bool AutoSuspendOnSwitch { get; set; } = true;
        /// <summary>Scarlett takes over the power button on a ROG Ally: freeze games before sleeping, download mode.</summary>
        public bool EnhancedSleep { get; set; }
        /// <summary>What the sleep and download mode screens play: lights-out / breathe / sundown / button / moon (see SleepAnimations).</summary>
        public string SleepAnimation { get; set; } = "lights-out";
        /// <summary>
        /// Enhanced sleep: whether working downloads keep the device up with the screen off ("on"), only while plugged in
        /// ("charger"), or never ("off"). Null or an unknown value counts as "on" (Sleep.SleepModeDecision.DownloadModeFor).
        /// </summary>
        public string? DownloadMode { get; set; } = "on";
        /// <summary>
        /// Enhanced sleep (experimental): what sleep is. "off": standby, as Windows has it. "standard": every sleep
        /// hibernates after a minute of standby. "adaptive": standby for as long as it is worth its battery, then
        /// hibernate. Null or an unknown value counts as "off" (Sleep.HibernatePlanner.ModeFor).
        /// </summary>
        public string? Hibernate { get; set; } = "off";
        /// <summary>
        /// Adaptive hibernate: the percent of battery standby may use per sleep before the device hibernates. One of
        /// Sleep.HibernatePlanner.Budgets; anything else counts as the nearest of them (BudgetFor).
        /// </summary>
        public double? HibernateBudget { get; set; } = 1;
        /// <summary>
        /// Enhanced sleep's Sleep when idle: minutes without input before the device sleeps by itself, on battery and
        /// plugged in; 0 is Off. One of Sleep.IdleSleepRules.Choices; null counts as the default (10 on battery, 30
        /// plugged in), anything else as the nearest choice (IdleSleepRules.MinutesFor).
        /// </summary>
        public int? IdleSleepBattery { get; set; } = 10;
        public int? IdleSleepPlugged { get; set; } = 30;
        public bool HideGamePass { get; set; }
        public bool HideStore { get; set; }
        public bool HideFriends { get; set; }
        /// <summary>Hide time played and achievements on Home and game pages.</summary>
        public bool HidePlayStats { get; set; }
        /// <summary>
        /// Scarlett's own pop-up over a game when an achievement unlocks: "off", "auto" (only where the store shows none:
        /// Epic games started through Legendary) or "always". Anything else counts as "auto" (AchievementPopupRule.ModeFor).
        /// </summary>
        public string? AchievementPopups { get; set; } = "auto";
        /// <summary>How the pop-up looks: "capsule", "card", "chip" or "tile" (AchievementPopupLook.StyleFor).</summary>
        public string? AchievementPopupStyle { get; set; } = "capsule";
        /// <summary>Where it shows over the game: "top-left", "top", "top-right", "bottom-left", "bottom" or "bottom-right".</summary>
        public string? AchievementPopupPosition { get; set; } = "bottom";
        /// <summary>Kept in the Credential Locker (SecretStore), not in the settings file.</summary>
        [JsonIgnore] public string? SteamGridDbApiKey { get => Scarlett.Services.SecretStore.Get("SteamGridDB"); set => Scarlett.Services.SecretStore.Set("SteamGridDB", value); }
        public string? LinkedSteamId { get; set; }
        public Dictionary<GamepadInputId, int> DefaultControllerMap { get; set; } = new();
        public Dictionary<string, Dictionary<GamepadInputId, int>> GameControllerMaps { get; set; } = new();
        /// <summary>Controller output for a button (written to the Ally's controller chip). Missing = the button itself.</summary>
        public Dictionary<GamepadInputId, GamepadInputId> DefaultPadRemap { get; set; } = new();
        public Dictionary<string, Dictionary<GamepadInputId, GamepadInputId>> GamePadRemaps { get; set; } = new();
        /// <summary>Trigger ranges written to the Ally's controller chip: the default, and games with their own.</summary>
        public TriggerRange DefaultTriggers { get; set; } = new();
        public Dictionary<string, TriggerRange> GameTriggers { get; set; } = new();
        /// <summary>
        /// Stick dead zones and vibration strength written to the Ally's controller chip: the default, and games with their
        /// own. Null default and no games: never changed here, so never written (see ControllerFeel.DeadZonesFor).
        /// </summary>
        public StickDeadZones? DefaultDeadZones { get; set; }
        public Dictionary<string, StickDeadZones> GameDeadZones { get; set; } = new();
        public int? DefaultVibration { get; set; }
        public Dictionary<string, int> GameVibration { get; set; } = new();
        /// <summary>The back buttons start as D-pad left / right, as Armoury Crate had them.</summary>
        public bool BackButtonsSeeded { get; set; }
        /// <summary>The Ally's stick lighting (AllyLighting). Null until the user changes it: Scarlett leaves the lights alone till then.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StickLighting? StickLighting { get; set; }
        /// <summary>The Xbox button's light on the ROG Xbox Ally X20 (XboxButtonLight). Null: on, as the device comes.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? XboxButtonLight { get; set; }
        /// <summary>
        /// Scarlett last sent the Ally's stick lights lit only while awake (dark asleep, at boot, shut down), for rings set
        /// to off (AllyAuraLights.SendLitStates). The chip can't be read, so this is how Scarlett knows to undo it once
        /// they are on again, and leaves the chip's own setting alone otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool StickLightsAwakeOnly { get; set; }
        /// <summary>
        /// On an Ally whose stick lights are a Windows Dynamic Lighting device: how Scarlett sets them, an id from
        /// StickLightingLamps (ModeController, ModeWindows). Null: the default, on the controller.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StickLightingWay { get; set; }
        /// <summary>Last exact stick colour chosen (e.g. "custom:12,240,100"), kept when switching to a palette colour.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastCustomStickColour { get; set; }
        /// <summary>
        /// The Windows Dynamic Lighting values Scarlett turned off to set the stick lights directly, put back when it
        /// stops (DynamicLightingSwitch). Null: Scarlett has nothing of Windows' to put back.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DynamicLightingRemembered? DynamicLightingRemembered { get; set; }
        /// <summary>A Legion's controller: where vibration was picked, and what was there before Scarlett's first write.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Scarlett.Services.Devices.LegionControllerSettings? LegionController { get; set; }
        /// <summary>
        /// Back paddles set to "Secondary function" (BackLeft / BackRight): while one is held, the other buttons perform
        /// their secondary function in the map in front (<see cref="SecondaryFunctions"/>, or a game's own in
        /// <see cref="GameSecondaryFunctions"/>). The role is one for every game and outside games. A paddle in the role
        /// keeps its own primary stored but paused. Empty: the secondary layer is off (secondaries are kept but do nothing).
        /// </summary>
        public List<GamepadInputId> SecondaryPaddles { get; set; } = new();
        /// <summary>
        /// A button's secondary function (see <see cref="SecondaryFunction"/>) in the Global map: what it does outside
        /// games and in every game without its own. Buttons without one have no entry. Values saved before secondaries
        /// were per map are these.
        /// </summary>
        public Dictionary<GamepadInputId, SecondaryFunction> SecondaryFunctions { get; set; } = new();
        /// <summary>
        /// While a Secondary-function paddle is held, the buttons with a secondary function in the map in front send
        /// nothing to the game (SecondarySilence). Experimental; on unless turned off, and settings saved before it
        /// existed read as on.
        /// </summary>
        public bool SecondaryHidesOwnPress { get; set; } = true;
        /// <summary>
        /// Games' own secondary functions, by game key, each over <see cref="SecondaryFunctions"/> per button (as
        /// <see cref="GameControllerMaps"/> is over <see cref="DefaultControllerMap"/>). An entry with the action "none"
        /// (SecondaryLayer.NothingHere) is the game's own nothing, which hides the Global map's; a button without an
        /// entry follows the Global map. A game with no entries has no map here.
        /// </summary>
        public Dictionary<string, Dictionary<GamepadInputId, SecondaryFunction>> GameSecondaryFunctions { get; set; } = new();
        /// <summary>
        /// Read-only: back button shortcuts as an unreleased build saved them (back → other button → key value). Moved
        /// into <see cref="SecondaryPaddles"/> / <see cref="SecondaryFunctions"/> on load (SecondaryLayer.Migrate) and
        /// then dropped, so it is never written again.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<GamepadInputId, Dictionary<GamepadInputId, int>>? BackButtonShortcuts { get; set; }
        /// <summary>
        /// The built-in controls go off while another controller is connected, and back on when it goes, so games that
        /// only listen to the first controller hear that one (ExternalControllerSwitch). On unless turned off; settings
        /// saved before it existed read as on.
        /// </summary>
        public bool BuiltInControlsOffForOtherController { get; set; } = true;
        /// <summary>Gyro aiming (see <see cref="GyroSettings"/>): the default, off until turned on, and games with their own.</summary>
        public GyroSettings DefaultGyro { get; set; } = new();
        public Dictionary<string, GyroSettings> GameGyro { get; set; } = new();
        /// <summary>
        /// Desktop controls (see <see cref="DesktopControlsSettings"/>): the controller as mouse and keyboard while an app
        /// that isn't a game is in front. Replaced, never changed in place: the output thread reads it.
        /// </summary>
        public DesktopControlsSettings DesktopControls { get; set; } = new();
        /// <summary>Optional: local-currency prices for Epic / GOG in the unified store.</summary>
        [JsonIgnore] public string? IsThereAnyDealKey { get => Scarlett.Services.SecretStore.Get("IsThereAnyDeal"); set => Scarlett.Services.SecretStore.Set("IsThereAnyDeal", value); }
        /// <summary>Keys saved in plain text by older versions; moved to the Credential Locker on load.</summary>
        [JsonPropertyName("SteamGridDbApiKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacySteamGridDbApiKey { get; set; }
        [JsonPropertyName("IsThereAnyDealKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacyIsThereAnyDealKey { get; set; }
        public bool Clock24h { get; set; }
        /// <summary>Name shown at the top of Home. Null = the Windows account name.</summary>
        public string? ProfileName { get; set; }
        /// <summary>Names you gave games (by game key), kept across library refreshes.</summary>
        public Dictionary<string, string> GameNames { get; set; } = new();
        /// <summary>Extra command-line arguments entered in Scarlett, keyed by game.</summary>
        public Dictionary<string, string> GameLaunchOptions { get; set; } = new();
        /// <summary>The Steam account (64-bit Steam ID) a Steam game starts with, keyed by game; none: whichever is signed in.</summary>
        public Dictionary<string, string> GameSteamAccounts { get; set; } = new();
        /// <summary>Games and apps you hid (by game key): not on Home or in the Library, only under Library → Hidden.</summary>
        public List<string> HiddenGames { get; set; } = new();
        /// <summary>Show a message and a dot on Settings when a new version is out.</summary>
        public bool UpdateNotify { get; set; } = true;
        /// <summary>Opt-in: install new versions without asking, once you're back on Home with no game running.</summary>
        public bool AutoUpdate { get; set; }
        /// <summary>
        /// The update channel: null for Stable (the default), "experimental" for Experimental, which also turns on the
        /// features in ExperimentalFeatures. Their own settings are kept either way.
        /// </summary>
        public string? UpdateChannel { get; set; }
        /// <summary>When Settings → Updates and about → Drivers last checked the maker's catalog and Windows Update (UTC); once a day.</summary>
        public System.DateTime? DriversCheckedAt { get; set; }
        /// <summary>Drivers already announced with a toast (DriverPackage.Key), so each is mentioned once.</summary>
        public List<string> DriversAnnounced { get; set; } = new();
        /// <summary>
        /// Theme catalogue notices already given ("id@version" for an update, "blocked:id" for a block of the theme in
        /// use), so each is said once; the latest 50 (CatalogueNotices.Remember).
        /// </summary>
        public List<string> ThemeNoticesAnnounced { get; set; } = new();
        public bool Sounds { get; set; } = true;
        public int RecentCount { get; set; } = 10;
        public List<string> DisabledSources { get; set; } = new();
        /// <summary>Use the locally downloaded LaunchBox database for game descriptions and artwork.</summary>
        public bool LaunchBoxMetadataEnabled { get; set; }
        /// <summary>Power limit (W) when no game with its own limit is in front. 0 = leave to Armoury Crate.</summary>
        public int DefaultWatts { get; set; }
        /// <summary>Where Epic games are installed by Scarlett (Legendary). Null = C:\Games\Epic.</summary>
        public string? EpicInstallPath { get; set; }
        /// <summary>
        /// GOG games start through GOG Galaxy (Settings → Library → GOG): Galaxy starts them, syncs their cloud saves
        /// and checks their updates first. Off (the default): the game's own program starts, as it always did. Needs
        /// Galaxy installed; without it games start directly either way (GogGalaxy).
        /// </summary>
        public bool LaunchGogViaGalaxy { get; set; }
        /// <summary>Battery charge limit (%) set from the Command Center widget.</summary>
        public int? ChargeLimit { get; set; }
        /// <summary>
        /// The power button light on or off, as last switched in Settings → System → Lights (a Legion Go's, LegionPowerLight).
        /// Null until then: Scarlett leaves the light alone. Written again at start and after sleep where the light reads
        /// otherwise.
        /// </summary>
        public bool? PowerButtonLight { get; set; }
        /// <summary>
        /// The handheld <see cref="PowerButtonLight"/> was switched on (IHandheld.Name): the light is only written where this
        /// is this device, so a settings file copied from another one writes nothing.
        /// </summary>
        public string? PowerButtonLightSetOn { get; set; }
        /// <summary>Per-game power limits (W) by game key. 0 = Armoury Crate; missing = use DefaultWatts.</summary>
        public Dictionary<string, int> GameWatts { get; set; } = new();
        /// <summary>
        /// Who controls performance: false = Armoury Crate (Scarlett only switches its modes, always in sync);
        /// true = Scarlett (custom watts; Armoury Crate's services are stopped so nothing fights it).
        /// </summary>
        public bool ScarlettPowerControl { get; set; }
        /// <summary>
        /// The device control app (a ControlSoftware id) Scarlett last handed the device to, or took it from: where
        /// handing back goes. Null = the maker's own. An app that is running counts over this.
        /// </summary>
        public string? DeviceControlApp { get; set; }
        /// <summary>
        /// Ids of the control apps (ControlSoftware) the user keeps running beside whatever is in control, G-Helper for
        /// fans or lighting say: switches leave them alone. Never the maker's own. Replaced, never changed in place.
        /// </summary>
        public List<string> DeviceControlKeep { get; set; } = new();
        /// <summary>Where G-Helper was last seen running: it is a portable program, started again from here.</summary>
        public string? GHelperPath { get; set; }
        /// <summary>The player chose to keep G-Helper's Auto controller mode: don't point it out again.</summary>
        public bool GHelperMouseModeNoticeDismissed { get; set; }
        /// <summary>Default limits (W) per power source. 0 = Armoury Crate.</summary>
        public int DefaultWattsBattery { get; set; }
        public int DefaultWattsPlugged { get; set; }
        /// <summary>
        /// The default profiles' way of control per power source (a Services.Power.PowerWays id: "manual", "dynamic",
        /// "battery"). Null is Manual, so settings from before the ways load unchanged.
        /// </summary>
        public string? DefaultPowerWayBattery { get; set; }
        public string? DefaultPowerWayPlugged { get; set; }
        /// <summary>Dynamic's frame rate target for the default profiles per power source (FPS); 0 = never chosen (the highest that makes sense).</summary>
        public int DefaultDynamicFpsBattery { get; set; }
        public int DefaultDynamicFpsPlugged { get; set; }
        /// <summary>
        /// Battery life's end time (UTC): when the battery should last until. One for the device, as it is about the battery,
        /// not a game. Null: none asked for; once it has passed, Battery life works as Dynamic.
        /// </summary>
        public System.DateTime? BatteryLifeUntilUtc { get; set; }
        /// <summary>Until Game preset: per-game limits (W) per power source, 0 = Armoury Crate. Moved into <see cref="GamePresets"/> as Scarlett starts.</summary>
        public Dictionary<string, int> GameWattsBattery { get; set; } = new();
        public Dictionary<string, int> GameWattsPlugged { get; set; } = new();
        /// <summary>
        /// The frame rate limit (FPS, 0 = off) outside games and for games without their own. Null until one is chosen in
        /// Scarlett: the graphics driver's own value is left alone until then (FrameLimit).
        /// </summary>
        public int? DefaultFrameLimit { get; set; }
        /// <summary>
        /// Scarlett's own frame limiter, on unless turned off (settings saved without it read as on): a library of
        /// Scarlett's loaded into the game in front, so the limit acts in any window mode, never into games with
        /// anti-cheat (Services.FrameLimiter.GameLimiter). A value the player saved is kept.
        /// </summary>
        public bool OwnFrameLimiter { get; set; } = Services.FrameLimiter.LimiterDecision.OnByDefault;
        /// <summary>
        /// Left by a development build of 0.2.6 in which Dynamic put its frame rate target over the driver's frame rate
        /// limit: whether the driver's limit was on before that, and its rate. Read to put the player's own limit back
        /// (FrameLimit.PutBackAfterOldCap) and cleared once the driver reads as that limit; nothing sets them any more.
        /// </summary>
        public bool? FrameLimitOnBeforeCap { get; set; }
        public int FrameLimitFpsBeforeCap { get; set; }
        /// <summary>
        /// The targets Dynamic had when the first build without that cap started: what the earlier build can have written.
        /// Recorded once, so a target changed since is not taken for the player's own limit; cleared with the two above.
        /// </summary>
        public List<int>? FrameLimitCapTargets { get; set; }
        /// <summary>
        /// Until Game preset: frame rate limits (FPS, 0 = off) of games with Game profile on, by game key. Read only to move
        /// them into <see cref="GamePresets"/> as Scarlett starts (Services.GamePresets.Migrate), then emptied, as are
        /// <see cref="GameWattsBattery"/> and <see cref="GameWattsPlugged"/>.
        /// </summary>
        public Dictionary<string, int> GameFrameLimit { get; set; } = new();
        /// <summary>Each game's own settings (Game preset), by game key: on or off, kept either way.</summary>
        public Dictionary<string, GamePreset> GamePresets { get; set; } = new();
        /// <summary>
        /// The game whose preset is in force now, by key, and the normal settings it replaced: put back when the game
        /// leaves, also after Scarlett closed while the preset was in force. Null while none is.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GamePresetApplied { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PresetValues? GamePresetNormal { get; set; }
        /// <summary>
        /// A switch to <see cref="GamePresetApplied"/> (a preset, or null: the normal settings back) was started and hasn't
        /// finished: set before the first setting is written, cleared after the last. Found set as Scarlett starts (it was
        /// closed or ended during the write), the switch is written once more rather than taken as done, and
        /// <see cref="GamePresetNormal"/> is kept until then either way. Missing in older settings: false.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool GamePresetUnfinished { get; set; }
        /// <summary>Performance overlay drawn over games: off / minimal / row / compact / full.</summary>
        public string OverlayStyle { get; set; } = "off";
        /// <summary>top-left / top / top-right / bottom-left / bottom-right.</summary>
        public string OverlayPos { get; set; } = "top-right";
        /// <summary>S / M / L.</summary>
        public string OverlaySize { get; set; } = "M";
        /// <summary>What the row and compact styles show (cpu, gpu, temp, apu, draw, ram, bat, fan).</summary>
        /// <summary>Older single item list (row and compact). New lists per style are in OverlayStyleItems.</summary>
        public List<string> OverlayItems { get; set; } = new() { "fps", "cpu", "gpu", "temp", "apu", "draw", "ram", "bat" };
        /// <summary>What each overlay style shows (minimal, row, compact, full), in order. Filled on first use.</summary>
        public Dictionary<string, List<string>> OverlayStyleItems { get; set; } = new();
        /// <summary>Set once "fps" has been added to an older OverlayItems list.</summary>
        public bool OverlayFpsAdded { get; set; }
        /// <summary>
        /// Set once the items added after 0.2.8 (frame rate limit, Game preset, clock speed, power limit, video memory,
        /// frozen games) have been put in the Full style's saved list (OverlayService.Start). Missing in older settings: false.
        /// </summary>
        public bool OverlayFullItemsAdded { get; set; }
        /// <summary>The frame counter's one-time admin setup has run (it applies after the next sign-in).</summary>
        public bool FpsSetupDone { get; set; }
        /// <summary>The Command Center button opens Scarlett's full-screen menu while a game is running.</summary>
        public bool InGameMenu { get; set; } = true;
        /// <summary>
        /// How the menu over a game shows its tabs: "top" (a bar along the top) or "rail" (down the left side). Anything
        /// else = top (ScarlettMenu.LayoutFor).
        /// </summary>
        public string GameMenuLayout { get; set; } = ScarlettMenu.TopBarValue;
        /// <summary>Press Esc when the menu opens (pauses most games) and again on Resume.</summary>
        public bool InGameMenuPause { get; set; } = true;
        /// <summary>
        /// Open Quick access instead of Game Bar: every button slot whose action opens Game Bar (Game Bar,
        /// the Command Center widget, the free Xbox button's press at Windows) opens Quick access instead. Read where an
        /// action runs or is named (DeviceButtons.EffectiveAction); the saved maps are never rewritten, so turning it off
        /// puts everything back.
        /// </summary>
        public bool QuickAccessReplacesGameBar { get; set; }
        /// <summary>
        /// The first press of a Discord mute, deafen or overlay tile has said which key it presses and that Discord reacts
        /// only once that key is set there (GameMenuSurface.MenuPressDiscordKey); presses after that go straight through.
        /// </summary>
        public bool DiscordKeysExplained { get; set; }
        /// <summary>
        /// The order of the menu's tabs as the player arranged it (Settings → In game → Arrange tabs), by key: a built-in
        /// tab's entry ID ("game", "system") or a plugin tab's ("pluginid/tabid"). A plugin tab's key stays while its
        /// plugin is off or removed, so it comes back in its place. Null: Scarlett's own order, plugin tabs after
        /// (QuickTabOrder.Arrange).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? QuickTabOrder { get; set; }
        /// <summary>The tabs the player hid, by key as <see cref="QuickTabOrder"/> has them (never Game or System). Null: none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? QuickTabsHidden { get; set; }
        /// <summary>
        /// What the device buttons do (the Ally's Command Center / Armoury Crate / Library, the Legion Go's Legion L and
        /// R): press, hold and secondary function per map (see <see cref="Scarlett.Services.DeviceButtons"/>).
        /// Null: everything at its default. Replaced as a whole, never changed in place.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DeviceButtonSettings? DeviceButtons { get; set; }
        /// <summary>
        /// Until 0.2.1: what holding the Ally's buttons did everywhere, per slot ("library", "commandCenter") → a hold
        /// action id. Read only to move it into <see cref="DeviceButtons"/> on load (DeviceButtons.Migrate), then dropped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? HoldShortcuts { get; set; }
        /// <summary>Until 0.2.1: what a press of those buttons did everywhere ("default", "none" or a hold action id). Moved like <see cref="HoldShortcuts"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? PressShortcuts { get; set; }
        /// <summary>Living-room PC: the Xbox button is the menu button instead of View + Menu.</summary>
        public bool XboxButtonMenu { get; set; }
        /// <summary>
        /// Windows' "controller opens Game Bar" value from before Scarlett turned it off (-1: it wasn't set): for the
        /// living-room menu button. Builds before Scarlett offered the Xbox button only while it is free turned it off for
        /// the Xbox Ally's Xbox button too; such a value is put back as Scarlett starts (WindowsControllerShortcuts.XboxButtonOff).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsXboxButtonBefore { get; set; }
        /// <summary>The same for Windows' "View + Menu as Guide button in apps".</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsViewAndMenuBefore { get; set; }
        /// <summary>The same for Windows' swipe in from the left screen edge, off while Scarlett's own opens Quick access (WindowsLeftEdgeSwipe).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsLeftEdgeBefore { get; set; }
        /// <summary>Games frozen by Quick Resume (kept so a restarted Scarlett can still resume them).</summary>
        public List<SuspendedGame> Suspended { get; set; } = new();
        /// <summary>Games the user marked as "can't suspend" (online / anti-cheat).</summary>
        public List<string> NoSuspend { get; set; } = new();
        /// <summary>Games (by key) for which Scarlett asks Lossless Scaling to scale once the game's window is in front (see LosslessScaling).</summary>
        public List<string> LosslessScalingGames { get; set; } = new();
        /// <summary>Lossless Scaling frame generation Scarlett last applied per game (by key): 0 off, 2-4 the multiplier; absent: never chosen in Scarlett.</summary>
        public Dictionary<string, int> LosslessFrameGen { get; set; } = new();
        /// <summary>Profiles set to Manual mode ("default|battery", "&lt;game key&gt;|plugged"…), so 13 W manual stays Manual.</summary>
        public List<string> ManualPower { get; set; } = new();
        /// <summary>The last Manual watts per profile (same keys as ManualPower): choosing Manual again goes back to it.</summary>
        public Dictionary<string, int> LastManualWatts { get; set; } = new();
        /// <summary>
        /// The power level each profile was set to (same keys as ManualPower; "silent", "perf" or "turbo"), on a device with
        /// power levels of its own (a Legion Go's, an Ally's): the profile follows the level's watts when the levels change. Null
        /// until the first start on such a device has recorded the levels already chosen (PowerService.MigrateLevels).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? PowerLevelOf { get; set; }
        /// <summary>A Legion Go's power levels: "lenovo" (the watts of Lenovo's own modes; also when missing) or "asus" (13 / 17 / 25 W).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PowerLevelPreset { get; set; }
        /// <summary>The device's power levels set apart from their preset (level id → watts; a Legion Go's, an Ally's); a level missing follows the preset.</summary>
        public Dictionary<string, int> PowerLevelWatts { get; set; } = new();
        /// <summary>CPU boost turned off from Scarlett: the power plans Scarlett switches to get boost off too, until it's turned on or control is handed back.</summary>
        public bool CpuBoostOff { get; set; }
        /// <summary>Each power plan's boost values ("ac,dc", by plan GUID) from before Scarlett turned boost off, put back afterwards.</summary>
        public Dictionary<string, string> CpuBoostBefore { get; set; } = new();
        /// <summary>Fan mode under Scarlett control: "auto" (or missing) leaves the fans to the power limit's mode; "silent", "performance" or "turbo" holds that profile.</summary>
        public string? FanMode { get; set; }
        /// <summary>
        /// Quick access's Command Center tab: its tiles in the player's order, each with its size (Wide: the card's whole
        /// width), every one placed, also those that only show beside a game or app (CommandCenterBoard). Null: the default
        /// board. One list: the settings are the device's own. IDs a later Scarlett doesn't know are skipped as it loads.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommandCenterTile>? CommandCenterTiles { get; set; }
        /// <summary>How Home shows Quick Resume: "strip" (above the row), "row" (grouped at the start of the row) or "dock" (panel beside the hero).</summary>
        public string HomeQuickResume { get; set; } = "row";
        /// <summary>The Home tile theme ID (see <see cref="HomeTheme"/>).</summary>
        public string HomeTileStyle { get; set; } = "square";
        public bool HideHomeGameLogos { get; set; }
        /// <summary>Show emulated games as ordinary covers instead of their platform's cartridge or case.</summary>
        public bool HideEmulatedCartridges { get; set; }
        /// <summary>Emulators you added yourself (Add emulated games → Add another emulator).</summary>
        public List<CustomEmulator>? CustomEmulators { get; set; }
        public bool MinimalHomeUi { get; set; }
        public bool XboxArtworkUpdateSeen { get; set; }
        /// <summary>Record the last seconds of play so Quick Resume cards can show a short clip.</summary>
        public bool QuickResumeClips { get; set; } = true;
        /// <summary>Where clips play: both / home / menu / off (off also stops recording).</summary>
        public string QuickResumeClipsWhere { get; set; } = "both";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsRecord => QuickResumeClipsWhere != "off";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsOnHome => QuickResumeClipsWhere is "both" or "home";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsInMenu => QuickResumeClipsWhere is "both" or "menu";
        /// <summary>The clip ends this many seconds before you left the game.</summary>
        public int QuickResumeClipOffset { get; set; } = 10;
        /// <summary>Home's hero shows a suspended game's frozen frame (blurred) instead of its art.</summary>
        public bool QuickResumeFrameHero { get; set; }
    }

    /// <summary>A tile placed on Quick access's Command Center board (ScarlettSettingsData.CommandCenterTiles).</summary>
    public sealed class CommandCenterTile
    {
        /// <summary>The tile's ID (GameMenuEntries.Tiles: "power", "bright", "vol"…).</summary>
        public string Id { get; set; } = "";
        /// <summary>Across both of the card's columns; otherwise one.</summary>
        public bool Wide { get; set; }
    }

    /// <summary>
    /// Each trigger's actuation point: how far you pull (in percent of its travel) before it counts as fully pressed.
    /// 0 = instant (the lightest touch is a full press), 100 = the whole pull (the trigger's normal behaviour).
    /// </summary>
    public sealed class TriggerRange
    {
        public int Left { get; set; } = 100;
        public int Right { get; set; } = 100;

        public TriggerRange Copy() => new() { Left = Left, Right = Right };
        public TriggerRange Clamped() => new() { Left = System.Math.Clamp(Left, 0, 100), Right = System.Math.Clamp(Right, 0, 100) };
        public override bool Equals(object? o) => o is TriggerRange t && t.Left == Left && t.Right == Right;
        public override int GetHashCode() => System.HashCode.Combine(Left, Right);

        /// <summary>
        /// Where the chip actually actuates. Instant is 5%: a trigger at rest reads a little above zero, so anything lower
        /// would count as pressed all the time.
        /// </summary>
        public const int InstantPoint = 5;
        public static int Effective(int point) => System.Math.Max(InstantPoint, point);

        /// <summary>"Instant", "35%", "Full press".</summary>
        public static string Describe(int point) => point <= 0 ? L10n.Get("Instant") : point >= 100 ? L10n.Get("FullPress") : $"{point}%";
    }
}
