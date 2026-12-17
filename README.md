<p align="center">
  <img src="Scarlett/Assets/Square150x150Logo.scale-200.png" alt="Scarlett" width="96">
</p>

<h1 align="center">Scarlett</h1>

<p align="center">
  <a href="https://discord.gg/aXgXAAMtWu"><img src="https://img.shields.io/badge/Discord-Join%20the%20server-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Join the Scarlett Discord server"></a>
  <a href="https://www.patreon.com/cw/buildscarlett"><img src="https://img.shields.io/badge/Patreon-Support%20Scarlett-FF424D?style=for-the-badge&logo=patreon&logoColor=white" alt="Support Scarlett on Patreon"></a>
</p>

<p align="center">
  A console-style launcher for Windows handhelds and living-room PCs.<br>
  Built for the ROG Ally family and the Lenovo Legion Go 2 (original Legion Go and Go S: experimental). Free and open source (MIT).
</p>

<p align="center">
  <a href="https://eltarras.github.io/scarlett/">Website</a> ·
  <a href="https://github.com/Eltarras/scarlett/releases/latest">Download</a> ·
  <a href="https://eltarras.github.io/scarlett/themes/">Themes</a> ·
  <a href="https://www.patreon.com/cw/buildscarlett">Support on Patreon</a>
</p>

---

Scarlett is a controller-first launcher for Windows 11. Use it as your **Xbox mode** home app or run it
full-screen on a living-room PC.
Install games from multiple stores in one place, switch between games without starting them over, put a
handheld to sleep with almost no battery drain, and change how it all looks with a theme.
[Visit the Scarlett website for ROG Ally setup and compatibility](https://eltarras.github.io/scarlett/).

> Scarlett is in early preview, developed and tested on a ROG Xbox Ally X and a Legion Go 2. The Legion Go 2 is fully
> supported; the original Legion Go and the Legion Go S are still experimental, not yet confirmed on a device.
> See the [changelog](CHANGELOG.md) for released and upcoming changes.

## Features

- **Library.** Browse installed games from Steam, Epic Games Store, Xbox / Microsoft Store (including Game Pass),
  and GOG. Add other games and apps manually, or uninstall games from any of the four stores.
- **Emulated games.** **Library → Emulated → Add emulated games** finds the emulators on the device (EmuDeck,
  RetroArch, Dolphin, PCSX2, DuckStation and others) and their games, and adds them with one press. Each one is
  drawn as its platform's cartridge or disc case and starts full-screen in its emulator. Scarlett doesn't
  include emulators or games.
- **Launch options.** Open a title's **Game options → Launch options** to enter extra arguments for Steam games,
  Windows executables and shortcuts, Xbox / Microsoft Store apps, or Epic games launched through Legendary.
  For example, add `Battle.net.exe` to the library and enter `--exec="launch WoWF"` for World of Warcraft Forever.
- **Built-in download manager.** Queue and install games from Steam, Epic Games Store and Xbox / Microsoft Store
  (including Game Pass) without bouncing between launchers. Track progress and reorder installs in **Library → Downloads**.
  Scarlett uses [Legendary](https://github.com/legendary-gl/legendary) for Epic games.
- **Game artwork.** Use store covers, banners and logos, choose per-game artwork, or add community artwork
  with an optional [SteamGridDB](https://www.steamgriddb.com) API key.
- **Quick Resume.** Switch between supported games and pick up where you left off without relaunching.
  Scarlett freezes the game and trims its working set, so Windows can move memory pages to its disk-backed page file
  and reclaim RAM for the game you're playing next. The game process stays alive, so Quick Resume cannot restore it after a restart.
  You can also suspend games automatically when switching and show short gameplay clips on their Home cards.
  Home offers a choice of background, clock format and where suspended games appear. **Minimal UI** hides the
  source pill and shows the **Jump back in** heading only when it separates games in the same row as Quick Resume.
- **Enhanced sleep and hibernate (ROG Ally; experimental on the Legion Go).** Windows standby keeps draining the
  battery while the device sleeps. Turn on **Settings → Sleep → Enhanced sleep** and the power button
  suspends your games before the device sleeps, or keeps running downloads going with the screen dark and sleeps
  when they finish. After a one-time set-up (**Turn the screen off** under **Download mode**, one administrator
  approval), download mode switches the screen off completely; without it, it shows a black screen at the lowest
  brightness.
  **Hibernate** (experimental) then saves everything in memory to the drive and cuts all power, so the device
  uses almost no battery however long it sleeps, with your suspended games still ready to resume.
  **Standard hibernate** cuts power about a minute after every sleep. **Adaptive hibernate** learns when and how
  long you put the device down: it stays in standby for an instant wake while you are likely to come back,
  within a battery budget you set (1% per sleep by default), and hibernates after five minutes when you are not.
  Waking from hibernation takes a little longer than waking from standby.
- **Friends.** See your Steam, Epic and Xbox friends in one list: who's playing what, who's online, and the
  last game each friend played, with that game ready to play or open. Steam needs the account linked in Scarlett,
  and Xbox the Xbox sign-in under **Settings → Accounts**, which Microsoft hasn't approved and which may stop working.
- **Achievements.** Steam, Epic and Xbox achievements on Home, on **Library → Achievements** and in an
  **Achievements** tab of the in-game menu and Quick access, with optional pop-ups over the game. Xbox achievements
  use the same Xbox sign-in as Xbox friends.
- **Store and Game Pass.** Browse the Game Pass catalog and compare PC game deals across stores. An optional
  [IsThereAnyDeal](https://isthereanydeal.com) API key enables local-currency prices for more offers.
- **In-game menu.** Use the Ally's Command Center button to open Scarlett's full-screen menu to resume,
  suspend or close a game and adjust performance, display and controller settings. The menu can pause the
  current game while it is open. Over other apps, and over games with the in-game menu off, Command Center opens
  Quick access, in place of Game Bar: a card beside the game, which keeps running, opening on the game's Resume, Home,
  Suspend and Close game, what else is open and what you played lately, with Command Center's tiles one tab along.
  In Scarlett, Command Center or View opens the same Quick access card over Home, on what is open and what you played
  lately, with Command Center's tiles, controller, sound, power and Settings one tab along. Command Center's tiles
  are a board you can edit: move them, make them wide or normal, remove them and add others, among them Wi-Fi,
  Bluetooth, Airplane mode, Microphone, Keyboard and Record. Quick access takes Game Bar's place only if you say so:
  Scarlett asks once, and the switch is **Settings → In game → Open Quick access instead of Game Bar**. The
  performance overlay offers four layouts and an FPS counter.
- **Ally controls.** Use Armoury Crate's performance modes or let Scarlett set separate per-game power limits
  for battery and plugged-in play. Under Scarlett's control, X on the Power tile switches to Dynamic (holds a frame
  rate target with the fewest watts) or Battery life (makes the battery last for a time you set); both are
  experimental and stay off until you choose one. Remap controller inputs, including the back buttons, in a Global
  map with In games and each game's own over it. **Settings → Performance → Video memory** changes the memory set
  aside for graphics without opening Armoury Crate, and **Settings → Updates and about → Drivers** lists newer
  drivers from ASUS and Windows Update, installing only the ones you choose. The **Scarlett Command Center** Game Bar widget offers power modes and quick
  controls for display resolution, refresh rate, the performance overlay, AMD Radeon Super Resolution and AMD Fluid
  Motion Frames.
- **Themes.** A theme gives Scarlett new colours and can move what is on every screen. Scarlett comes with two,
  Scarlett Default and Blades. **Settings → Appearance → Themes → Browse themes** lists the themes in
  [Scarlett's gallery](https://eltarras.github.io/scarlett/themes/); Preview shows one with your own games before
  you apply it, and a theme you can't use undoes itself. A theme is a few JSON files and runs no code:
  [make your own](https://eltarras.github.io/scarlett/make/themes/) and
  [upload it to the gallery](https://eltarras.github.io/scarlett/themes/upload.html).
- **Plugins.** A plugin is a small sandboxed JavaScript program that can add a tab to Quick access, a page to
  Settings, rows to a game's Options, a shelf to Home and collections to the Library. Nothing runs until you
  approve what it asks for. Import one from a `.scarlett-plugin` file under **Settings → Plugins**; there is no
  plugin browser yet. See the [plugin guide](https://eltarras.github.io/scarlett/make/plugins/).
- **Desktop controls.** Outside games the controller works the mouse and keyboard, and a game or app can use them
  too, so a browser added to the Library can be frozen and resumed like any game.
- **Controllers.** Xbox-compatible controllers, and initial support for the DualSense and DualSense Edge over USB
  or Bluetooth with their own button prompts (button remapping and desktop controls still read Xbox-compatible
  controllers only). With another controller connected, Scarlett can switch the built-in controls off so the other
  one is player 1.
- **Languages.** English, Spanish, Italian, Brazilian Portuguese, Indonesian and Simplified Chinese; the newest
  text can be in English first.

## Scarlett on the ROG Xbox Ally

[![Scarlett Home with Quick Resume and Jump back in](docs/screenshots/home-demoplayer.webp)](https://eltarras.github.io/scarlett/)

[See Scarlett Home on the ROG Xbox Ally and Xbox Ally X](https://eltarras.github.io/scarlett/).

## Requirements

- **Windows 11** build 26100.7019 or later, with an Xbox-compatible or DualSense (PlayStation 5) controller, or built-in controls.
- To use Scarlett as the Xbox mode home app, enable **Choose home app** in Windows Settings → Gaming → Xbox mode.
  The ROG Xbox Ally and ROG Xbox Ally X ship with this option. See [Microsoft's Xbox mode guide](https://support.microsoft.com/en-us/servicing/os/windows/docs/2025/10/windows-gaming-full-screen-experience).
  On a PC with standard Xbox mode, you can enable the handheld experience with the
  [Xbox Full Screen Experience Tool](https://github.com/8bit2qubit/XboxFullScreenExperienceTool).

> [!NOTE]
> **Developer Mode is only a manual setup step on older installers.** Builds newer than **0.1.3** install
> without Developer Mode. In **0.1.3**, setup handles it automatically: it turns Developer Mode on during
> installation and restores your previous setting afterward. If you’re installing a version **older than 0.1.3**,
> you may need to enable Developer Mode yourself.

See [Supported devices](#supported-devices) for what Scarlett does on each handheld.

## Supported devices

Scarlett runs as a launcher on any PC that meets the requirements above. Device-specific features depend on
the model.

### Full support

**ROG Ally**, **ROG Ally X**, **ROG Xbox Ally** and **ROG Xbox Ally X**: power modes and per-game power limits
(from 5 W on the ROG Xbox Ally X and X20, from 7 W on the others), the Command Center and Library buttons,
controller remapping, video memory, driver updates, Enhanced sleep with download mode and hibernate, and the
device's own picture in setup and Controller settings. Scarlett is developed and tested on a ROG Xbox Ally X; the
ROG Xbox Ally X20's buttons follow owners' reports, not a device.

**Lenovo Legion Go 2** (83N0, 83N1): Scarlett control, power levels and per-game limits, the fan's Automatic and
Full speed, the charge limit, Legion L, Legion R and the back buttons, Enhanced sleep and the controller settings,
all used on a Legion Go 2. The Legion Go line-up's features are listed below.

### Experimental support

**Lenovo Legion Go** (83E1) and **Legion Go S** (83L3, 83N6, 83Q2, 83Q3).

> [!WARNING]
> Legion Go support follows the firmware interface that open-source tools already use on these devices. It is
> developed on a **Legion Go 2**; everything on the **original Legion Go** and the **Legion Go S** has **not been
> confirmed on real hardware yet**. Legion Space stays in charge unless you choose Scarlett control, and you can
> switch back at any time in **Settings → Performance**. If you own one,
> [your test results are wanted](CONTRIBUTING.md#lenovo-legion-go-owners-what-we-need): reply on the
> [call for Legion Go testers](https://github.com/Eltarras/scarlett/issues/11).

What is there (each item says what has been tried):
What is there, untested:

- **Recognition.** Setup names the model, and marks the original Legion Go and the Legion Go S experimental. All three models are also in setup's
  device list and under **Settings → System → Device profile**, so you can pick yours if it isn't recognized. Picking a model
  only changes what Scarlett shows: power limits and the Legion buttons need the device to be recognized.
- **Per-game power limits**, with separate limits on battery and plugged in, from 7 W (5 W on a Legion Go 2
  whose firmware allows it) up to 30 W (Legion Go, Legion Go S) or 35 W (Legion Go 2). This needs Scarlett control,
  which stops Legion Space's background service and apps and asks for administrator approval when you switch.
  Silent, Performance and Turbo hold their watts with no boost above them, at Lenovo's values (7, 15 and 20 W on
  the Legion Go 2) or the Ally's (13, 17 and 25 W), and each can be set to its own. Scarlett says when the firmware
  isn't holding a limit, and on a Legion Go 2 tries to recover it. Dynamic and Battery life (experimental) work here
  too.
- **Legion L and Legion R**, while Scarlett is in control: Legion L opens Scarlett's menu (Quick access over
  anything that isn't a game with the in-game menu), Legion R opens the Library, over a game or in Scarlett.
  Both can be changed in Settings → Controller. The Legion Go 2's controller reports them differently from the
  original Legion Go's; Scarlett reads both, and each button was checked by pressing it on a Go 2.
- **Stick lighting**, as on the Ally. On the Legion Go 2 the controller is a Windows Dynamic Lighting device, so
  its lights are set through Windows by default, or on the controller with Lenovo's own commands if you pick that.
- **Vibration strength** on the Legion Go and Go 2: Off, Low, Medium or High, as a default and per game.
- **The back buttons** on the Legion Go and Go 2 (Y1 to Y3, M1 to M3, the wheel's click), while Scarlett is in
  control: each can run one of Scarlett's or Windows' actions or send a keyboard key or combination, held for as
  long as the button is, in the Global, In games and per-game maps. Nothing until you set them; not tried on a
  device yet.
- **Back buttons as controller buttons** on the Legion Go and Go 2: Y1, Y2, Y3, M2 and M3 can send a gamepad
  button (A, B, X, Y, the bumpers, triggers, D-pad, stick clicks, View, Menu), set inside the controller while
  Scarlett is in control. Scarlett leaves back buttons it didn't set alone, and clears its own when you hand control
  back to Legion Space. Experimental: tried on a Legion Go 2 for Y1 as A only.
- **Touchpad on or off** on the Legion Go and Go 2, in Controller settings and the in-game menu. Scarlett writes
  nothing until you switch it; not tried on a device yet.
- **Holds for Legion L and Legion R**: a hold of their own in every map, nothing until set. A button with a hold
  set presses on release and holds after half a second; not tried on a device yet.
- **A back button as the Secondary function button** on the Legion Go and Go 2: while it is held, Legion L and R,
  the other back buttons and the gamepad buttons run their secondary function. A gamepad button's own press still
  reaches the game. Experimental; not tried on a device yet.
- **A drawing of the device**, front and top, in setup and Controller settings.
- **Fan mode**, while Scarlett is in control: Automatic (the firmware decides) or Full speed on every model, and
  on the Legion Go S also Quiet, Balanced and Performance fan curves. Curves aren't offered on the Legion Go and
  Legion Go 2 yet: how their firmware reads a fan table is unknown.
- **Charge limit**, 80% or 100% (Lenovo's battery care), while Scarlett is in control.
- **Power button light** on or off, while Scarlett is in control; its colour still shows Lenovo's power mode.
  Tried on a Legion Go 2 only.
- **Video memory** on the Legion Go 2 (**Settings → Performance → Video memory**), from the BIOS's own sizes, while
  Scarlett is in control. Not tried on a device yet.
- **Driver updates** from Lenovo's own list and Windows Update (**Settings → Updates and about → Drivers**);
  nothing installs until you choose it.
- **AMD frame generation on the Legion Go 2**: where the driver only takes a change while AMD Software runs,
  Scarlett starts it in the background and tries again.
- **Readings**: the APU's temperature on every model, and fan speed on the Legion Go S and Legion Go 2.
- **Lenovo's mode button and sleep** don't undo Scarlett's limit and fan setting: they are put back at once.
- **Enhanced sleep**, with download mode, Sleep when idle and Hibernate. The power button is a plain ACPI button,
  as on the ROG Ally and Ally X, so Scarlett follows it through Windows' power events after one administrator
  approval (none if Scarlett control already gave it), and only takes it after it has heard one press that Windows
  still handled. On the Legion Go 2 the sleep screen's hint points at the power button on the left. Before a game
  is frozen for sleep, the controller's gamepad is switched off in Windows and back on once the game has resumed,
  which needs **Settings → Sleep → Controller reconnect after sleep → Gamepad only** (one more approval);
  without it the controller stays on, and a Steam game frozen through a sleep may not respond to it afterwards. Only the gamepad's own USB interface is switched: Legion L and R, the back
  buttons and the touchpad keep working. Known risks: the original Legion Go's BIOS N3CN42WW, since pulled, fixed a
  power button and Modern Standby problem, so units on N3CN40WW or older may still have it; and some Legion Go 2
  reviews report it not staying asleep. Not tried on a device yet.

Scarlett control installs a small helper in `C:\Program Files\Scarlett` that Windows starts elevated when
Scarlett needs it, because Lenovo's firmware only answers administrators. It answers only your account, takes a
fixed list of requests, checks every value against your model's range, and ends a minute after Scarlett closes.
Switching back to Legion Space removes it. The design follows [GoPilot](https://github.com/dlavia/GoPilot).

What is missing:

- **Controller remapping.** Scarlett can't change what the gamepad buttons send on a Legion Go, and M1 and the
  wheel's click can't send a controller button. Set that up in Legion Space before switching to Scarlett control.
  Settings → Controller only offers a keyboard key per gamepad button, and a secondary function once a back button
  has that role. The Legion Go S's back buttons aren't read.
- **Controller features**: FPS mode, stick dead zones and trigger ranges, and the Legion Go S's vibration and
  touchpad. Gyro aiming uses the tablet's own gyroscope where Windows lists one (it does on the Legion Go 2),
  not the controllers' own, so it follows the tablet even with a controller detached.
- **Detached controllers** on the Legion Go and Legion Go 2. Nothing is known yet about how Legion L and
  Legion R behave when the controllers are off the tablet.
- **Lenovo's thermal modes.** Scarlett's power levels are watt limits in Lenovo's Custom mode, not Lenovo's own
  Quiet, Balanced and Performance modes with their boosts, so the power button shows purple.
- **Fan curves on the Legion Go and Legion Go 2**, and a fan speed reading on the original Legion Go.
- **The Legion Go S's higher limits.** It is capped at 30 W until its real ceiling is confirmed.
- **The Command Center widget in Game Bar** still shows the Ally's power mode names.
- **Tour pointers.** The welcome tour doesn't point at where the buttons are on the device.
- **While Legion Space is in charge**, Scarlett leaves Legion L and Legion R to it and sets no power limits.

### Other devices

Every other Windows handheld, including MSI Claw and ONEXPLAYER models, uses the generic **Another handheld**
setup: Scarlett works as a launcher with standard gamepad input, and power and extra buttons stay with the
device's own software. Their own setups are planned for a future update.

## Install

1. Download **`ScarlettSetup-<version>-x64.exe`** from the [latest release](https://github.com/Eltarras/scarlett/releases/latest).
2. Run the installer and choose **Install**. Setup installs Scarlett, the Scarlett Command Center widget
   and any missing runtime dependencies. Windows may ask for administrator approval to trust Scarlett's
   package signing certificate. If SmartScreen shows **Windows protected your PC**, choose **More info → Run anyway**.
3. Open Scarlett and choose your device during setup. For a TV setup, choose **Living-room PC**.
4. To use Scarlett as your Xbox mode home app, select **Scarlett** in Windows Settings → **Gaming → Xbox mode → Choose home app**.
5. To keep the widget handy, open Game Bar and pin **Scarlett Command Center** from the widget menu. If you let
   Quick access take Game Bar's place, the same settings are on its Command Center tab.

### Living-room PC

- Choose **Living-room PC** in setup or under **Settings → System → Device profile**. If Scarlett opens its Xbox mode setup screen, choose **Use as living-room PC**. Scarlett then opens directly in full screen when started from the Windows desktop.
- Enable **Settings → System → Start Scarlett at sign-in** to open Scarlett automatically.
- Press **View + Menu** together to open the in-game menu for a recognized game or get back to Home from an external window. On a keyboard, use **Ctrl + Shift + M** for the same shortcut and **Ctrl + Shift + H** to go straight to Home.
- **Settings → In game → Menu button** switches that to a tap of the **Xbox button** instead. Holding the Xbox button is left to Windows.
- While Scarlett is running it turns off the Windows shortcut on the menu button you chose, both under **Windows Settings → Gaming → Game Bar**: *Use View + Menu as Guide button in apps*, or *Allow your controller to open Game Bar* (**Win + G** still opens it). Scarlett puts the Windows setting back when it closes or when you change the menu button.
- Scarlett sizes its screens to fit your display, including ultrawide monitors, whatever the resolution or Windows scaling. **Settings → Appearance → Interface size** makes everything larger or smaller.
- Press **View** in Scarlett to open its menu, then **System → Quick Settings** to choose audio output and the launcher display, connect to Wi-Fi, or pair a Bluetooth device. Windows may ask for location permission or pairing confirmation.
- The in-game **Performance** tab changes the resolution or refresh rate on the display where the game is running. Unconfirmed changes revert after 15 seconds.
- Windows manages the PC’s power settings. The in-game **Performance** tab provides the performance overlay controls.
- **System → Running games** lets you return to a game, ask it to close, or confirm a force close. **Settings → Accounts → Store setup** links to store sign-in and missing Xbox components. Supported checkout links can be scanned with a phone.

| Action | Keyboard |
|---|---|
| D-pad | Arrow keys |
| A / B | Enter or Space / Esc |
| X / Y | X / Y |
| LB / RB | Q / E |
| LT / RT | Page Up / Page Down |
| Menu / View | M / V |

On first launch, setup walks through device selection, power control, Quick Resume, Quick access or Game Bar, the
Home theme and layout, optional pages, automatic updates, artwork and account sign-in (Steam, Epic and Xbox). Then a short guided tour shows you around the launcher (hold B to skip it). Installed games appear automatically. Linking Steam adds public profile activity, signing in
to Epic adds your owned games, and Xbox uses the account signed in to the Xbox app.

### Update

Scarlett tells you when a new version is out (a message, and a dot on the Settings icon). Open **Settings → Updates and about**
and choose **Check for updates** to download and install it. To have Scarlett install new versions on its own, turn on
**Install updates automatically** there: it updates when you're back on Home with no game running.
Scarlett verifies the installer from GitHub and opens setup to update the app and widget in place.
You can also run the installer from a newer release directly.

**Update channel** (Settings → Updates and about): **Stable**, the default, gets new features once they've been
tried. **Experimental** gets new features early, which may break: it also installs experimental builds (GitHub
pre-releases, versions like 0.2.8.1) and turns on the features the [changelog](CHANGELOG.md) lists under
"Experimental channel". On Stable those features are hidden, with their settings kept. Windows can't install an
older version, so going back to Stable keeps your experimental build until a newer stable release is out.

### Uninstall

If download mode turns the screen off on your device, remove that set-up first: **Settings → Sleep →
Remove the screen-off set-up**. Windows can't run Scarlett's clean-up
when the app is uninstalled, so otherwise a disabled virtual display driver, two scheduled tasks, a folder in
Program Files and the driver signer's certificate among the trusted publishers stay behind. Then uninstall Scarlett
from Windows Settings → **Apps → Installed apps**.

## Build from source

Use Windows 11 and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). Enable Windows
Developer Mode to register the app and widget from their unpackaged build layouts. To build the widget,
install Visual Studio with the **Universal Windows Platform** workload.

```powershell
git clone https://github.com/Eltarras/scarlett.git C:\dev\scarlett-launcher
cd C:\dev\scarlett-launcher

dotnet build Scarlett\Scarlett.csproj -c Debug -p:Platform=x64
powershell -ExecutionPolicy Bypass -File scripts\deploy.ps1
```

If you clone to another location, update the source path in [scripts/deploy.ps1](scripts/deploy.ps1).

To deploy the widget, open `ScarlettWidget\ScarlettWidget.csproj` in Visual Studio and create a
sideloading package for x64 with **Publish → Create App Packages**. Then run
`powershell -ExecutionPolicy Bypass -File scripts\deploy-widget.ps1`.

For remote development, configure an SSH host named `ally` or set `ALLY_HOST`. Run
`scripts/ally.sh all` to sync, build, deploy and launch Scarlett on the handheld. Use
`scripts/ally.sh log` for logs and `scripts/ally.sh shot` for a screenshot.

### Making a release

1. Set the same version in `Scarlett\Package.appxmanifest` and `ScarlettWidget\Package.appxmanifest` (for example
   `0.2.0.0`), and add a `## 0.2.0 (date)` section to `CHANGELOG.md`.
2. Push an annotated tag: `git tag -a v0.2.0 -m "Scarlett 0.2.0" && git push origin v0.2.0`. With the signing
   secrets set, the [Release workflow](.github/workflows/release.yml) builds and signs
   `ScarlettSetup-<version>-x64.exe` on GitHub, then publishes the release as the latest, with that changelog
   section as its notes; without them it skips, and the release is published with `scripts\package.ps1` (below). Scarlett uses the tag,
   installer filename and SHA-256 digest reported by GitHub to deliver updates.
3. Every release must be signed with the same `CN=ScarlettDev` certificate so Windows can upgrade existing
   installations in place. The workflow reads it from the `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD`
   repository secrets. Never commit the `.pfx`.

**Experimental builds** go to the Experimental update channel only. They are numbered under the next stable release:
after 0.2.8 (package `0.2.8.0`, tag `v0.2.8`) come `0.2.8.1`, `0.2.8.2` and so on (package `0.2.8.N`, tag
`v0.2.8.N`), and 0.2.9 is higher than all of them, so it updates over them. Set the four-part version in both
manifests, then tag it (`git tag -a v0.2.8.1 -m "Scarlett 0.2.8.1 (experimental)"`): the Release workflow publishes it
as a GitHub **pre-release**, never marked latest, with the changelog's `## 0.2.8.1 (date)` section as its notes, or
`## Unreleased` without one. Publishing by hand, use `gh release create v0.2.8.1 <installer> --prerelease`. The
in-app check on Stable reads `releases/latest`, which never includes a pre-release; the Experimental channel reads
every release and takes the highest version. The Discord release notes workflow skips pre-releases, or posts them
to a separate channel when the `DISCORD_PRERELEASE_WEBHOOK` secret is set. Features that are only on in the
Experimental channel are listed in `Scarlett/Services/ExperimentalFeatures.cs`; one graduates to Stable by leaving
that list.

To build an installer locally instead, run `powershell -ExecutionPolicy Bypass -File scripts\package.ps1` on Windows.
It signs with the `CN=ScarlettDev` certificate from your user certificate store (and creates one on first run, so
import the release certificate first if you have it).

## Troubleshooting

- If an installer **older than 0.1.3** fails at the **Scarlett** step with "invalid catalog" or `0x80073CF6`,
  download the [latest release](https://github.com/Eltarras/scarlett/releases/latest). If you need the older
  installer, turn on Developer Mode (Settings → System → For developers) and run setup again.
- Use **Settings → Updates and about → Recent log** to read or copy the latest log entries. **Settings → Updates and about → Repair Scarlett** downloads the latest verified installer when a compatible release is available.
- To switch back to the Xbox home screen, go to **Gaming → Xbox mode → Choose home app** in Windows Settings
  and select **Xbox**.
- To leave Xbox mode, go to **Settings → System → Switch to desktop mode** in Scarlett (or the **System** tab of Quick
  access). Scarlett keeps running in the background with no window, so the device buttons and Quick access still open
  on the desktop; Quick access then offers **Back to Scarlett** (back to Xbox mode) and **Close Scarlett** (closes it
  completely; the buttons do nothing until it is opened again). On a living-room PC the row is **Close Scarlett**.

Found a bug? Please open an issue with the steps to reproduce it and your log.
For questions and help with setup, ask on the [Scarlett Discord](https://discord.gg/aXgXAAMtWu).

## Support Scarlett

Scarlett is free and open source, built by a single maintainer in their spare time. If you enjoy it, you can
[support its development on Patreon](https://www.patreon.com/cw/buildscarlett).

## Contributing

Issues and pull requests are welcome. Scarlett is a hobby project with a single maintainer, so please
open an issue to discuss larger changes before starting on them. For quick questions, join the
[Scarlett Discord](https://discord.gg/aXgXAAMtWu).

**Own a handheld other than a ROG Ally?** Scarlett needs people to add setup and onboarding for their devices.
See [CONTRIBUTING.md](CONTRIBUTING.md) for what that involves and other ways to help.

## License and credits

Scarlett is released under the [MIT License](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md)
for the licenses of bundled and downloaded components.

Scarlett started as a fork of [OmniConsole](https://github.com/8bit2qubit/OmniConsole) by 8bit2qubit and has
since been rewritten. Thanks to 8bit2qubit for OmniConsole and the Xbox Full Screen Experience Tool.

Legion Go device control is based on [GoPilot](https://github.com/dlavia/GoPilot) by dlavia. Thanks to the
contributors whose work is in Scarlett: [ibanezbass](https://github.com/ibanezbass) (PlayStation controllers and
game launch fixes), [hayahsc3](https://github.com/hayahsc3) (the Achievements tab, Epic achievements in your
language), [trubus155-bit](https://github.com/trubus155-bit) (Indonesian, LaunchBox details, Home's tile glow),
[TigerBeanst](https://github.com/TigerBeanst) (Simplified Chinese), [MontAle](https://github.com/MontAle) (Italian,
custom stick light colours) and [f3zz3h](https://github.com/f3zz3h) (launcher prompts during a launch), and to
everyone on the Scarlett Discord whose reports and ideas the [changelog](CHANGELOG.md) credits by name.

Scarlett is an independent project. Xbox, Windows and Game Bar are trademarks of Microsoft. ROG and
Armoury Crate are trademarks of ASUSTeK. Legion and Legion Space are trademarks of Lenovo.
