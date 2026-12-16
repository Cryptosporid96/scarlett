# Contributing to Scarlett

Thanks for helping. Scarlett is a hobby project with a single maintainer, so outside help goes a long way,
especially with hardware the maintainer doesn't own.

- **Bugs:** open an issue with the steps to reproduce it and your log (Settings → Updates and about → Recent log → Copy recent log).
  Say which device and Windows build you're on.
- **Small fixes** (typos, clear bugs): open a pull request directly.
- **Anything larger:** open an issue first so we can agree on the approach before you spend time on it.

See [Build from source](README.md#build-from-source) in the README to get Scarlett running.

## Where to start in the code

| Area | Entry points |
|---|---|
| Launcher screens and controller navigation | [ShellPage.xaml.cs](Scarlett/Pages/ShellPage.xaml.cs) wires up the launcher. The `ShellPage.*.cs` partial files handle individual screens and input. |
| Library and store data | [LibraryService](Scarlett/Services/Library/LibraryService.cs) loads the cache and scans installations. [StoreCatalog](Scarlett/Services/Library/StoreCatalog.cs) fetches ownership and Game Pass data. [LibraryCatalog](Scarlett/Services/Library/LibraryCatalog.cs) groups, filters, and sorts the results for the Library. |
| Launch and Quick Resume | [LibraryService.LaunchAsync](Scarlett/Services/Library/LibraryService.cs) starts a game. [LaunchMonitor](Scarlett/Services/LaunchMonitor.cs) watches startup, [GameSession](Scarlett/Services/GameSession.cs) manages the running game's window, and [QuickResume](Scarlett/Services/QuickResume.cs) manages suspended processes. |
| Device controls and Command Center | [PowerService](Scarlett/Services/Power/PowerService.cs) applies device power settings. [CommandCenterBridge](Scarlett/Services/CommandCenterBridge.cs) connects the launcher and the [Game Bar widget](ScarlettWidget/). |
| Installer and releases | [Installer](Installer/) contains the setup app. [package.ps1](scripts/package.ps1) builds the signed packages and embeds them in the installer. |

## Verifying changes

From the repository root, run the tests on Windows, macOS, or Linux with the .NET 9 SDK.

```sh
dotnet test Scarlett.Tests/Scarlett.Tests.csproj --configuration Release
```

The test project compiles the launcher's platform-independent Library code directly from `Scarlett/`.
It covers cross-store grouping, renamed and hidden games, search, store filters, and sorting. The
[Build workflow](.github/workflows/build.yml) runs these tests and the translation checker, then
builds the launcher and widget on Windows.

In your pull request, explain the behavior affected, how you verified it, and any relevant cases
you couldn't test. Review the full diff and be ready to explain implementation choices, including
for AI-assisted changes. If you change navigation, Xbox mode integration, or device-specific behavior,
include the Windows build and hardware you tested on, or say where device verification is still needed.

## Translating Scarlett

1. Copy [the English resource file](Scarlett/Strings/en-US/Resources.resw) to
   `Scarlett/Strings/<language-tag>/Resources.resw`. Use a BCP 47 tag such as `nl-NL` or `fr-FR`.
2. Translate the `<value>` entries. Keep the resource names, comments, and numbered placeholders such as
   `{0}` and `{1:0.0}`. Move placeholders within the sentence as needed. Untranslated entries can be left
   out of your language file and Scarlett will show the English text for them.
3. Run `python3 scripts/check-translations.py` and build Scarlett. Your language appears in
   **Settings → System → Language** automatically; pick it there and restart Scarlett. Check longer labels,
   artwork dialogs, and controller navigation on the handheld before opening a pull request.

The launcher uses `x:Uid` in XAML with keys like `ShellPageOptions.Text`. In C#, use `L10n.Get` for plain
strings and `L10n.Format` for text with values. Add the English entry and a short comment when the
context or meaning of a placeholder could be unclear. The installer and Command Center widget have their
own interfaces. This catalog covers the launcher.

## Help wanted

### Setup and onboarding for your device

**If you own a handheld that Scarlett doesn't have a setup for yet, please add it.** It doesn't matter which
device it is: MSI Claw, Steam Deck running Windows, an AYANEO, a GPD, a OneXPlayer, or anything
else that runs Windows 11 with Xbox mode. If you have it in your hands and it isn't listed below, it's wanted.

Devices with a setup today:

| Device | Detected as |
|---|---|
| ROG Xbox Ally X | `RC73X` |
| ROG Xbox Ally | `RC73Y` |
| ROG Ally X | `RC72L` |
| ROG Ally | `RC71L` |

Scarlett also recognizes the Lenovo Legion Go, Go 2 and Go S as experimental, with power control and the
Legion L and Legion R buttons. None of it has been confirmed on a device yet: see
[Lenovo Legion Go owners: what we need](#lenovo-legion-go-owners-what-we-need). Other devices use the
generic "Another handheld" setup and can run Scarlett as a launcher.

You need the device itself: most of this work is measuring and testing on real hardware, and it can't be done
from photos or spec sheets.

#### What a device setup includes

Start with the first three. The rest are optional, and each is useful on its own.

1. **Detection.** Recognize the device reliably, for example from its BIOS manufacturer and product name
   (`HKLM\HARDWARE\DESCRIPTION\System\BIOS`), and name the model variants correctly. Lenovo detection
   lives in `Scarlett/Services/LegionHandheld.cs` and feeds the setup profile in
   `Scarlett/Models/DeviceProfile.cs`; a model whose support is still experimental is marked so there
   (`LegionModel.IsExperimental`). Include the source for any new firmware IDs and confirm the match
   on the device.
2. **The device in setup.** Setup's first step shows the device with its name and a short description.
   Device pictures are listed in `Scarlett/Assets/ControllerMapping/photo-highlights.json`: where to download
   the image, how to crop it, where the screen is, and where each button sits. `Scarlett/Services/DevicePhotos.cs`
   downloads them on the user's device at runtime.
   **Don't commit manufacturer photos or renders to the repo**: we have no license to redistribute them. Link to
   the manufacturer's own image server, as the Ally entries do, or contribute a drawing you made yourself, as
   the Legion Go models have (`Scarlett/Controls/LegionDrawing.cs`, drawn with the shared pen in
   `Scarlett/Controls/LineDrawing.cs`).
3. **Guided tour pointers.** The tour points at the physical Menu, View and Command Center (or equivalent)
   buttons when the device is recognized and Scarlett is on its built-in screen. These positions come from the
   same `photo-highlights.json` entry. Also add the device's wording for where its Command Center-style button is
   (`CommandCenterWhere()` in `Scarlett/Pages/ShellPage.Onboarding.cs`).
4. **Extra buttons.** Handhelds usually have buttons beyond a standard Xbox controller (Command Center, Library,
   Legion, Quick Access and so on). Map them to Scarlett's actions. For the Ally this is
   `Scarlett/Services/AllyButtons.cs`.
5. **Controller remapping** (optional). If the device's controller can be remapped in firmware, as the Ally's can
   (`Scarlett/Services/AllyController.cs`), Settings → Controller can offer it.
6. **Power control** (optional, and handled with care). Setting power limits writes to firmware. Only use
   documented or well-established interfaces, stay within the manufacturer's own limits for that exact model, and
   say in the pull request how you verified the limits. If in doubt, leave power control out: Scarlett works
   without it.

#### What to include in the pull request

- The device's exact name and model numbers, and the Windows build you tested on.
- A screenshot of each setup step and of the tour pointers on the device.
- What you tested and what you didn't. Partial support is welcome as long as it says what's missing.

### Lenovo Legion Go owners: what we need

Legion Go, Legion Go 2 and Legion Go S support was written without a device, from what
[Handheld Companion](https://github.com/Valkirie/HandheldCompanion) and
[Handheld Daemon](https://github.com/hhd-dev/hhd) do on them; the helper, the fan curves and the charge limit
follow [GoPilot](https://github.com/dlavia/GoPilot), which runs on the Legion Go S. The Legion Go 2's firmware
has been read (not written) by Scarlett's developers. The README lists
[what is there and what is missing](README.md#experimental-support). Before any of it can lose the
"experimental" label, someone with the device has to try it. You don't need to write code: an issue with the
answers below and your log is enough.

Your log is `LaunchTrace.log`, in `%LOCALAPPDATA%\Packages\` under Scarlett's package folder, in
`LocalCache\Local\Scarlett`. **Settings → Updates and about → Recent log** shows and copies its latest lines, but please
attach the whole file; the lines that matter start with `[Device]`, `[Power]`, `[Lenovo]` and `[AllyButtons] Legion`.

**The diagnostics script** answers most of the questions below at once. Download
[`scripts/legion-diagnostics.ps1`](scripts/legion-diagnostics.ps1), open PowerShell as administrator (it works
without, but answers less) and run `powershell -ExecutionPolicy Bypass -File .\legion-diagnostics.ps1`. It only
reads: it changes no setting, writes nothing to the firmware or the controller, and starts or stops nothing. It
asks you to press Legion L, Legion R and the back buttons one at a time, then saves one text file on your desktop.
Run it once on battery and once plugged in, and attach both files. Add `-NoCapture` to skip the button presses.

**About the device**

- Which model, and its machine type. In PowerShell: `(Get-CimInstance Win32_ComputerSystem).Model` (for
  example `83E1`).
- BIOS version (`(Get-CimInstance Win32_BIOS).SMBIOSBIOSVersion`), Windows build and Legion Space version.

**1. Recognition**

- Does setup's first step name your model correctly? The log line is `[Device] experimental match: …`.
- Does the drawing match your device? Say which buttons are in the wrong place, in the front or the top view.

**2. Switching to Scarlett control** (setup, or Settings → Performance)

- Did Windows ask for administrator approval, and did the switch finish?
- Is Legion Space really stopped afterwards, and does it stay stopped after a restart?
- Switch back to Legion Space: does it work again exactly as before, including after a restart?
- Did anything you rely on in Legion Space stop working while Scarlett was in control: your button remaps,
  gyro, lighting, fan behaviour, the touchpad?

**3. Power limits**

- The log says how Scarlett reaches the firmware. `[Lenovo] firmware interface reachable …` means directly;
  `[Lenovo] firmware reached through: Scarlett's helper (protocol 2)` means through its helper, and
  `[Lenovo] helper connected` follows once it runs. Which one do you get, and what follows it?
- If you switched to Scarlett control with an older version, does choosing Scarlett again under
  **Performance control** (one administrator prompt) update the helper? The log then says `protocol 2`.
- Set a low limit (10 W), a middle one (20 W) and the maximum, in a game that loads the device. Does the power
  draw follow each one? Scarlett's overlay shows the draw; a second tool's reading is even better.
- Does a limit still hold after a few minutes, after sleep and wake, and after plugging in or unplugging?
- The log line `[Lenovo] <n> W: mode was <m>, reads <n>/<n>/<n> W` should show the value you set.
- Press Legion L + Y to change Lenovo's mode while a game runs: the log should say
  `the firmware switched to mode <n> by itself: back to Custom`, and the draw should return to your limit.
- The firmware's own range, which decides each model's ceiling (the Legion Go S is capped at 30 W until this
  is known). In an administrator PowerShell:
  `Get-CimInstance -Namespace root\WMI -ClassName LENOVO_CAPABILITY_DATA_01 | Where-Object IDs -in 16973568,16908032,17039104,17235712 | Format-Table IDs,MinValue,MaxValue,Step,DefaultValue`
  Run it on battery and again plugged in.

**4. Fan, charge limit and readings**

- Full speed: does the fan go to full speed at once, and back to normal on Automatic?
- Legion Go S only: do Quiet, Balanced and Performance change how loud the fan gets under load? Does Automatic
  bring back the fan you had before?
- After sleep and wake, and after Legion L + Y, is the fan setting still in force?
- Charge limit 80%: does charging stop at 80% when plugged in? Does 100% charge fully again?
- Do the overlay and Command Center show a temperature and, on a Go S or Go 2, a fan speed that make sense?
- Switching back to Legion Space: does Legion Space's own fan setting work again?

**5. Legion L and Legion R**

- With Scarlett in control, does Legion L open the in-game menu and Legion R the Library, from the launcher
  and from inside a game?
- The log lists the controller devices it found (`[AllyButtons] Legion HID: …`) and every press it decoded
  (`[AllyButtons] Legion: LegionL`). If a button does nothing, those lines say why. The Legion Go S is the
  least certain here.
- Legion Go and Legion Go 2: what happens with one or both controllers detached, and in FPS mode?
- The back buttons (Y1 to Y3, M1 to M3) and the wheel's click don't do anything yet, but each press should show
  in the log as `[AllyButtons] Legion: Y1` and so on. Which line does each button give?
- For anything that shows no line, switch on the developer button log: create an empty file named
  `dev-button-log` (no extension) in
  `%LOCALAPPDATA%\Packages\Scarlett_yzt3y8c8yzts0\LocalState\`, then close Scarlett fully and start it again.
  Every change in the controller's button bytes is then logged as `[AllyButtons] raw legion …`, with what
  Scarlett made of it. Press each button once, slowly, and send the log. Delete the file to switch it off.

**5. Stick lighting and vibration**

- Settings → System → Lights: do the colour, brightness and effect change the lights, through
  Windows (the default on the Legion Go 2) and with **Set the lights → On the controller**?
- Adjust vibration (below the controller picture): do Off, Low, Medium and High feel different? Does going
  back to 100% give the strength you had before?
- The log lines start with `[Lighting]` and `[Legion]`: each command sent, and whether the controller took it.
- With Legion Space in control, do both buttons still open Legion Space as usual, with Scarlett staying out
  of the way?

**6. Enhanced sleep** (Settings → Sleep → Enhanced sleep)

- Turn it on and approve the one-time setup (none is asked if Scarlett control already gave it). Then press the
  power button: does Scarlett's sleep screen show, does the device sleep, and does it wake with the power button?
  The first press still sleeps the Windows way: Scarlett listens to that one before it takes the button. Is the
  hint on the sleep screen under your power button?
- Set **Controller reconnect after sleep** to **Gamepad only** (Settings → Sleep), start a Unity game such
  as Hollow Knight: Silksong, and sleep from inside it. After waking, does the game come back with the controller
  working, without crashing? The log lines start with `[Legion] switching the gamepad off` and `[Legion] gamepad on`.
- While the gamepad is off around sleep, do Legion L, Legion R, the back buttons and the touchpad still work?
- Download mode, Sleep when idle and Hibernate: do they behave as on the Ally?
- The diagnostics script lists the Kernel-Power events around a power button press (Sleep and power button), and
  the XInput gamepad's collection with the interface Scarlett switches (Controllers).

**7. Anything else**

- Anything that felt wrong, slow or risky, even if you can't explain it. Screenshots of setup on the device
  are welcome.

If you want to go further than testing, the missing features in the README are open: start from
`Scarlett/Services/Power/LegionModel.cs`, which lists what is assumed about each model and where it comes
from. Lenovo's product pictures can't be added to the repository; drawings can.

### Other things that would help

- **Square theme art for Xbox games.** The Square Home theme uses SteamGridDB's square art when a key is set, and
  otherwise builds a tile from the game's background and logo. Xbox and Game Pass games often have official
  square box art in Microsoft's store data that Scarlett could use instead (`ArtKind.Square` in
  `Scarlett/Services/Library/ArtworkService.cs`).
- **Square theme without a SteamGridDB key.** Screenshots of how the built tiles look on your library, and fixes
  where they look wrong.
- **Quick Resume reports.** If a game reliably crashes or closes while suspended, open an issue with the game,
  the store it's from, how long it was suspended, and your log.

## Code style

- Follow the style of the code around your change. Keep user-facing text short and plain.
- Every screen must work with a controller alone. Touch and mouse are extras.
