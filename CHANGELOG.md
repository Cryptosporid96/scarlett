# Changelog

All notable changes to Scarlett are listed here. Versions follow [Semantic Versioning](https://semver.org);
release tags are `v<version>` (for example `v0.1.0`), which the in-app update check reads.

## Unreleased

- **The Game Bar widget in Spanish.** Scarlett's Game Bar widget shows its text in Spanish when Spanish is Windows'
  first language. Contributed by [Cryptosporid96](https://github.com/Cryptosporid96)
  ([#291](https://github.com/Eltarras/scarlett/pull/291)).

- **Quick Resume no longer sends Scarlett into a crash loop on resume.** Coming back to Scarlett rebuilds Home, and
  each tile's art fades in a moment after it is made. That reveal could still be pending from the Home before and
  changed the art's visibility away from Scarlett's own window thread, which crashed the compositor: Scarlett closed,
  started again, rebuilt Home and crashed again. The reveal now runs on Scarlett's window thread and shows and hides
  the tile itself, never the compositor's layer under it. Found by bisecting and fixed by
  [MontAle](https://github.com/MontAle) ([#326](https://github.com/Eltarras/scarlett/pull/326)).

- **Update channels: Stable and Experimental.** Settings → Updates and about → **Update channel**. **Stable**, the
  default, gets new features once they've been tried. **Experimental** gets new features early, which may break:
  experimental builds are published as GitHub pre-releases, numbered under the next stable release (after 0.2.8 come
  0.2.8.1, 0.2.8.2 and so on, and 0.2.9 updates over all of them), and the update check offers the newest release,
  pre-release or not. The features listed under **Experimental channel** below are only on in the Experimental
  channel; on Stable they are hidden and do nothing, but their settings are kept, so they come back as they were when
  they graduate to Stable or you switch channel. Nothing that was in 0.2.7 or earlier is held back. Windows can't
  install an older version, so going back to Stable keeps the version you have until a newer stable release is out.
  What's new opens every release, pre-releases included, on the Experimental channel. Experimental builds are not
  posted to the Discord announcements.

- **The Legion Go 2 is fully supported.** It is no longer marked experimental: setup names it without
  "(experimental)" or "Experimental support", and Scarlett control, the power levels and limits, the fan's Automatic
  and Full speed, the charge limit, the device buttons, Enhanced sleep and the controller settings no longer say
  they are experimental on it. The original Legion Go and the Legion Go S stay experimental. Settings that have
  "(experimental)" in their own name, such as Hibernate, Gyro aiming and Aim assist, keep it for now.

- **Scarlett speaks Arabic (text only, for now).** Every launcher string has a Modern Standard Arabic translation;
  pick العربية in Settings → System → Language. The layout still runs left to right, and the Command Center widget
  and the installer stay in English. The translation was made with AI and is being reviewed by a native speaker
  ([docs/translation-review/ar.md](docs/translation-review/ar.md)). Suggested by King26 on Discord, who offered to
  review it.

- **Fan presets are Silent, Balanced and Turbo on every device.** The ROG Ally's middle fan profile is now called
  Balanced (it was Performance), and the Legion Go S's fan curves are Silent, Balanced and Turbo (they were Quiet,
  Balanced and Performance). Only the names changed: what each one does, and a choice already saved in Settings or a
  game's preset, stay the same. The Legion helper also learned to send a fan table the way the Legion Go 2's
  firmware takes it (padded to 64 bytes); the Go 2 still offers Automatic and Full speed until its fan curves are
  worked out.

- **ROG Ally back buttons set to a controller button.** Scarlett now puts the Ally's controller in its gamepad
  mode before it writes the button mapping, and writes every button again after that, the way G-Helper, Handheld
  Daemon and the Linux driver do. Before, a controller left in another mode could take Scarlett's mapping into that
  mode: back buttons set to a keyboard key worked, but set to A or B they did nothing. The mode is set again after a
  wake or when the controller comes back. Not tried on an Ally yet. Reported by King26 on Discord.

- **Fixed: Scarlett stuck at 30 FPS after a game preset with a lower refresh rate.** When a game's preset put the
  screen at a lower refresh rate (30 Hz, say) and the game was then frozen or closed, Scarlett's own screens could stay
  at that frame rate with the normal refresh rate back, and choppy until Scarlett restarted. Now, after a preset has
  changed the refresh rate under a game, Scarlett minimises and restores its own window once when you're back, which
  you may see as one blink. Games whose preset doesn't change the refresh rate are not affected. Found on the Legion
  Go 2; the fix is not yet tried on a device.

- **Gyro aiming on the Legion Go 2 can move the right stick.** Gyro aiming has a new Gyro output choice on the Go 2:
  Use gyro as right stick (the default) or Use gyro as mouse. With the right stick, the right controller itself adds
  its motion to the right stick while the hold button is held (or always), so the game sees one controller and gyro
  and stick add up instead of taking turns. Scarlett turns it on only while the game is in front and off on Home, in
  the menu, for sleep and when it closes, and puts back what the controller had before. The stick moves only while the
  device turns and is back at the centre when it is held still. When, Sensitivity and Invert left and right apply.
  Other devices keep the mouse. Not tried in a game yet.

- **Game presets from Home.** A game's preset can now be seen and changed without starting the game. The game page
  has a Performance strip under its buttons: the preset's power on battery and plugged in, frame rate limit, display,
  graphics, and fan and CPU boost, each opening the Game preset editor at its row (X on a power tile switches its way).
  The same editor is the Game preset row in a game's ≡ Options. The first change to a game without a preset turns its
  preset on, with a notice. While a game's preset is on, Home's hero shows a third button with the preset's power. A
  preset can hold Battery life with a play time: the end time is set when the game starts. Settings → Performance
  now shows the normal settings (each power source's way: Manual, Dynamic or Battery life, the Dynamic target, and the
  frame rate limit) and lists every game's preset, with edit, on/off (off keeps it) and copy to another game. Each
  preset row can follow the normal setting (Y, Use normal). The controller map stays out of presets. Not tried on a
  device.

- **Battery life holds its limit on a Legion Go 2, and the total draw follows the game.** Windows reads the whole
  device's draw from the battery, and a Go 2's battery updates that reading only every 30 to 60 seconds, while the
  APU's reading follows each limit change at once. Battery life worked out the rest of the device (screen, memory,
  fan) as battery minus APU twice a second, so after the limit dropped the old battery figure made the rest look
  bigger, which dropped the limit again: on a Go 2 the ceiling ran between 5 and 15 W within four minutes with a fixed
  time to last. Battery life now learns the rest of the device only when the battery's reading changes, against what
  the APU drew over the time that reading stands for, a third of the way each time; a jump seen in two readings in a
  row (a brighter screen) is taken at once. The total draw in the overlay, Quick access and the in-game menu is now
  the APU's reading plus that learned rest, marked "≈" (for example "≈14.2 W"), so it moves as quickly as the APU
  figure; until the rest has been learned, and without an APU reading, it is the battery's own reading as before. The
  log keeps the battery's reading and says once how often it changes on the device. Tried only in replays of a Go
  2-like battery and of one that updates every second (as an Ally's may), not on a device yet.

- **Full overlay: the new power and frame readings.** The Full overlay now shows what the last updates added. A
  Game group: whether the game's Game preset is on, the frame rate limit in force, and "Not limiting this game" when
  the game presents over it. Under Power: Dynamic's frame rate target or Battery life's time left, the power limit in
  force as it moves, the line the in-game menu's Power tile has under it ("Can't reach 45 FPS · the game gives ~30",
  no frames from the game, can't last that long), and under Battery life Windows' battery estimate beside it. The
  CPU's clock speed under CPU, video memory in use (of what the graphics has), the fan mode in force (the Game preset's while it is on) beside its speed, and how
  many games Quick Resume holds frozen. Rows that don't apply are left out (the power rows show only while Scarlett
  controls performance). Each is its own item under Settings → Overlay → What each style shows, so Row and Compact
  can show them too (as CAP, PRESET, TDP, VRAM and FROZEN); an existing Full list gets them once. The GPU's clock
  speed, Scarlett's own frame limiter and fan curves come later. Not tried on a device.

- **Dynamic stops climbing when watts don't buy frames (experimental, like Dynamic).** In a game held back by the
  CPU or the game itself, not the GPU, Dynamic kept raising the limit on the frame rate's swings: on a Legion Go 2 in
  Schedule I with a 45 fps target the game gave about 32 fps from 10 W to 31 W, and the limit wandered between 8 and
  31 W, with minutes at 25–31 W for nothing. Now, while the GPU is less than 40 % busy, one raise that buys nothing is
  enough to stop climbing, the frame rate's swings alone don't start the climb again, and raises go two watts at a
  time. A GPU at 60 % or more, or at 40 % or more for 20 seconds, ends that hold and gives the watts back at once. Under
  the knee raises still go through: from 6 W the limit still climbs to where the frames stop coming. Tried in replays
  of the Go 2's log (median limit 20 → 12 W, time at 20 W or more 49 % → 1.5 %, about 1–2 fps given up); not tried on
  a device.
- **Dynamic holds the frame rate closer to its target (experimental, like Dynamic).** On a Legion Go 2 the frame rate
  strayed about 10 fps from the target: Dynamic judged each limit before the device's frame rate had moved (a write is
  in force about a second after it is asked for, and the frame rate follows over about two more), and sized its steps
  as if a watt bought a third of the frames it does at low limits, so a step down overshot and the step back up did
  too. Now it waits for the device's answer (3.5 seconds on the Legion Go; the Ally keeps its old pace), sizes steps on
  frames per watt above a 4 W floor (a step down takes the whole surplus at once, never past the target), and goes a
  watt at a time near the target. In replays of Haste on the Go 2 at a 40 fps target the median miss went from 8.3 to
  4.4 fps, time under the target from 62 % to 22 %, and limit changes from 6.4 to 2.4 a minute, for about 0.8 W more;
  at 60 fps from 5.3 to 4.2 fps. A watt is worth about 10 fps near 40 fps on the Go 2, so about ±4 fps is as close as
  whole watts allow. Not tried on a device.

- **Dynamic power: "Can't reach" stays put and says what the game gives.** When more watts don't bring a game to
  Dynamic's frame rate target, the Power tile now reads "Can't reach 45 fps here · the game gives about 30 · holding
  12 W", with the frame rate and watts live. It comes on once Dynamic has found the target out of reach for ten
  seconds, as before, and now stays until a ten-second average reaches the target, or the target, the game or the
  power source changes. Before, it came and went with each of Dynamic's retries and each swing of the scene: 43
  times in an hour in Schedule I on a Legion Go 2, where the game gives about 30 fps at any limit from 10 to 31 W.
- **Scarlett's own frame limiter (experimental, off until you turn it on).** The Frame rate limit setting only set
  AMD's driver limit, which acts in exclusive full screen and nowhere else, so most games ran past it ("Not limiting
  this game"). With **Settings → Performance → Scarlett's frame limiter** on, Scarlett limits the game itself: a small
  library of Scarlett's own is loaded into the game in front and holds each frame until its time, in any window mode,
  for 64-bit games that draw with DirectX 10, 11 or 12. Nothing to install. The limit is the one you already choose
  (Command Center tile, in-game menu, per game); AMD's limit is switched off while Scarlett's is at work in a game and
  comes back when it isn't. Dynamic power never sets it.


- **Scarlett's own frame limiter, on by default.** The Frame rate limit setting only set AMD's driver limit, which
  acts in exclusive full screen and nowhere else, so most games ran past it ("Not limiting this game"). Now Scarlett
  limits the game itself: a small library of Scarlett's own is loaded into the game in front and holds each frame
  until its time, in any window mode, for 64-bit games that draw with DirectX 10, 11 or 12. Nothing to install. It is
  on unless you turn off **Settings → Performance → Scarlett's frame limiter**, and does nothing until a frame rate
  limit is on. The limit is the one you already choose (Command Center tile, in-game menu, per game); AMD's limit is
  switched off while Scarlett's is at work in a game and comes back when it isn't. Dynamic power never sets it.
  **Games with anti-cheat are left alone:** Scarlett looks for EasyAntiCheat, BattlEye, Vanguard, Ricochet, EA
  anticheat, nProtect GameGuard, XIGNCODE3, Anti-Cheat Expert, HoYoverse's protection, PunkBuster and a list of
  protected online games before it touches anything, and when in doubt it doesn't. Those games say **"Can't limit this
  game: anti-cheat"** under the tile and keep the driver's limit. There is no way to override it. **The risk that
  remains:** a game whose anti-cheat Scarlett doesn't recognise could refuse to start, kick you or ban your account,
  as with any tool that works inside a game (RivaTuner, Special K). Turn the switch off if a game misbehaves.
  Not in this version: 32-bit games, DirectX 9, Vulkan and OpenGL (they keep the driver's limit and say "Can't limit
  this game", as do games that run as administrator, games whose folder Scarlett can't read to check it, and games
  that already have RivaTuner's or Special K's limiter in them), and PCs with Windows' Smart App Control on, where
  the library can't be loaded ("Can't limit games: Smart App Control is on"). Tried on a Legion Go 2.
  Quick Resume now goes by the same list of anti-cheat files, so it also leaves alone games with EA anticheat,
  GameGuard, XIGNCODE3, Anti-Cheat Expert, HoYoverse's protection or PunkBuster in their folder, where it only
  looked for EasyAntiCheat and BattlEye folders before.
- **The controller works in Task View in Xbox mode.** Task View opened in Xbox mode is a full-screen Windows window
  that the controller can't move around, and desktop controls took it for a game and stayed off, so only touch worked
  there. When Scarlett opens Task View (with a hold shortcut, or the View button with desktop controls on), desktop
  controls now stay on over it: the right stick moves the pointer, A clicks and B (Escape) closes it. Quick settings
  and Windows' other Xbox mode screens come up in the same window and keep Windows' own controller navigation, as does
  Task View opened some other way. Task View on the desktop keeps Windows' own controller navigation as before. Read
  from a Legion Go 2; not tried on a device yet.
- **Themes: Home's carousel can line its tiles up at the top.** A layout can set `"tileAlign": "top"` on the Home
  carousel so tiles hang from the top edge and the focused tile grows downward; `"bottom"` (the default) keeps
  today's look. The theme checker knows the option. Contributed by [trubus155-bit](https://github.com/trubus155-bit)
  in [#283](https://github.com/Eltarras/scarlett/pull/283).


- **Game preset on PCs: a game keeps its own resolution, refresh rate and frame rate limit.** Game preset was only
  offered where Scarlett controls performance (ROG Ally and Legion Go models). Now it is offered on a living-room PC
  or a handheld Scarlett doesn't know too, holding only what that PC has: the display mode and, with an AMD
  graphics driver that has one, the frame rate limit. There are no power rows there. Turn it on from Quick access
  (above the tiles) or the in-game menu's Performance tab (in the Screen card), and the game gets its settings each
  time it runs, with your normal ones back when it closes. On a living-room PC, a display mode you keep after the
  menu's confirm prompt is saved into the preset, and the preset writes it to the display Scarlett is on. The frame
  rate limit tile is now offered wherever the driver has a limit. Not tried on a PC. Suggested by Muted-Green-2880
  (Reddit).

- **Steam games can start with an account of their own.** With two or more Steam accounts saved on the PC, a Steam
  game's Options has a Steam account row: Any account (as before), or one of the accounts Steam remembers. Pressing
  Play then closes Steam, sets it to sign in to that account the way account switchers do (Steam's AutoLoginUser and
  the account's entry in loginusers.vdf), starts Steam quietly and starts the game once Steam is signed in. If
  another Steam game is running or in Quick Resume, Scarlett asks before closing it. Settings → Library → Steam has a
  Steam signs in as row to switch by hand. No password is asked for or kept: only accounts saved in Steam with
  Remember me can be used, and the others say so. A game is only started once Steam is confirmed signed in to its
  account: when Steam waits at its sign-in (the account's saved sign-in has expired) or signs in to another account,
  nothing starts, a message says what to do, and Steam's sign-in window is brought up over Scarlett instead of staying
  hidden behind the loading screen. Not tried with two real accounts yet. Requested by Danndares on Discord; the
  stalled switch and the game opening on the wrong account were reported by King26 on Discord.
- **Quick access: Discord tiles.** While Discord is installed, four tiles can be added to the Command Center board,
  under their own Discord heading. Discord brings Discord's window up beside the game (starting it, or bringing it
  out of the tray). Discord mute, Discord deafen and Discord overlay close Quick access and press the keys you set
  once for Discord's Toggle Mute, Toggle Deafen and Toggle Overlay keybinds: F18, F19 and F20 (Settings → In game →
  Discord keys says how, including how to set them without a keyboard). Scarlett can't see whether Discord has you
  muted or deafened, or whether the keys are set, so each tile names the key it presses, and the first press of one
  says which key to set in Discord instead of pressing it. Over a game running as administrator, which Windows doesn't
  let Scarlett press keys into, the tile says so instead of doing nothing. Scarlett doesn't sign in to Discord or read
  anything of it. Suggested by JuJoAr and riiivvaaas on Discord; the tiles doing nothing until their keys are set was
  reported by King26 on Discord.
- **The in-game menu says why there is no frame rate limit, instead of leaving it out.** Scarlett's frame rate limit
  is AMD Software's own, kept with Scarlett's performance controls. On a PC without AMD graphics, or where Scarlett
  doesn't control performance (a living-room PC, a handheld it doesn't know yet), the row was simply missing. Now the
  Performance tab shows it dimmed as Not available, with the reason (in the sidebar, under it). A game's own frame
  rate setting still works there. Not tried on a PC. Suggested by Muted-Green-2880 (Reddit).
- **Change artwork says when SteamGridDB isn't part of the results.** SteamGridDB's covers, banners, logos and icons
  are in the artwork picker and its search only with your own SteamGridDB API key (Settings → Accounts → API keys);
  Scarlett doesn't ship one. Without a key, the picker only said so when it found nothing at all, so with LaunchBox
  turned on the results looked like everything there is. Now a line under "Search by game name" says when SteamGridDB
  wasn't searched for want of a key, when it turned your key down, or when it couldn't be reached. Not tried on a
  device. Reported by ofirlik (Discord).
- **Original ROG Ally: Silent, Performance and Turbo are ASUS's 10 / 15 / 25 W, not the Ally X's.** Every Ally
  took Scarlett's one set of levels, 13 / 17 / 25 W, which are the Ally X's, so on an original Ally (Z1 or Z1
  Extreme) Silent ran at 13 W and Performance at 17 W, above what Armoury Crate gives them. Now the original Ally has
  its own levels: Silent 10 W, Performance 15 W, Turbo 25 W, in the in-game menu, Command Center and its widget, and
  Armoury Crate's plan is chosen by the same values. Settings → Performance → Power levels shows them, and each can be
  set to other watts there. Defaults and games that were on Silent, Performance or Turbo move to the new values on the
  first start; limits set in Manual, and any other watts, stay as they were. The other Allys keep 13 / 17 / 25 W. Not
  tried on an original Ally. Reported by Naoya (Discord).
- **Quick Resume: "Suspend when switching games" also suspends when you resume a game from its page or Library, and
  says so when it can't.** Resuming a suspended game from Home suspended the game running behind Scarlett first, but
  resuming it from the game's page (Library, search, Play on the page) didn't, so the other game kept running. Now
  every way of waking a game goes through the same step. And when the running game can't be suspended (it uses
  anti-cheat, or Windows refused), the switch still goes on but a notification says why; before, that was only
  written in the log. Not tried on a device. Reported by Muted-Green-2880 (Reddit).

- **Game preset on PCs: a game keeps its own resolution, refresh rate and frame rate limit.** Game preset was only
  offered where Scarlett controls performance (ROG Ally and Legion Go models). Now it is offered on a living-room PC
  or a handheld Scarlett doesn't know too, holding only what that PC has: the display mode and, with an AMD
  graphics driver that has one, the frame rate limit. There are no power rows there. Turn it on from Quick access
  (above the tiles) or the in-game menu's Performance tab (in the Screen card), and the game gets its settings each
  time it runs, with your normal ones back when it closes. On a living-room PC, a display mode you keep after the
  menu's confirm prompt is saved into the preset, and the preset writes it to the display Scarlett is on. The frame
  rate limit tile is now offered wherever the driver has a limit. Not tried on a PC. Suggested by Muted-Green-2880
  (Reddit).
- **Every ROG Ally: Silent, Performance and Turbo can be set in Settings.** Settings → Performance → Power levels,
  which the original Ally got for ASUS's 10 / 15 / 25 W, is now on the Ally X, the Xbox Ally X, the X20 and the Xbox
  Ally too. Each starts from its model's watts as before: 13 / 17 / 25 W, Turbo 20 W on the Xbox Ally (its maximum).
  Change a level there and the in-game menu, Command Center and its widget, and every default or game set to that
  level follow it; limits set in Manual stay as they are. Nothing changes on the first start: the levels keep the
  watts they had. Not tried on a device.

### Experimental channel

Only on with Settings → Updates and about → Update channel set to Experimental.

- **Steam games can start with an account of their own.** With two or more Steam accounts saved on the PC, a Steam
  game's Options has a Steam account row: Any account (as before), or one of the accounts Steam remembers. Pressing
  Play then closes Steam, sets it to sign in to that account the way account switchers do (Steam's AutoLoginUser and
  the account's entry in loginusers.vdf), starts Steam quietly and starts the game once Steam is signed in. If
  another Steam game is running or in Quick Resume, Scarlett asks before closing it. Settings → Library → Steam has a
  Steam signs in as row to switch by hand. No password is asked for or kept: only accounts saved in Steam with
  Remember me can be used, and the others say so. Not tried with two real accounts yet. Requested by Danndares on
  Discord.
- **Quick access: Discord tiles.** While Discord is installed, four tiles can be added to the Command Center board,
  under their own Discord heading. Discord brings Discord's window up beside the game (starting it, or bringing it
  out of the tray). Discord mute, Discord deafen and Discord overlay close Quick access and press the keys you set
  once for Discord's Toggle Mute, Toggle Deafen and Toggle Overlay keybinds: F18, F19 and F20 (Settings → In game →
  Discord keys says how, including how to set them without a keyboard). Scarlett can't see whether Discord has you
  muted or deafened, so these tiles say what they do rather than show a state. Scarlett doesn't sign in to Discord or
  read anything of it. Suggested by JuJoAr and riiivvaaas on Discord.
- **Overlay: a frame time graph.** A new overlay item, Frame time, draws the game's frame times of the last two
  seconds as a small line under the Compact style's values and under the Full style's frame rate, with the graph's top
  ("17 ms") at its corner, so a stutter shows as a spike that an average frame rate hides. Choose it like the other
  items in Settings → Overlay (Compact and Full only; it's off until chosen). It is drawn at the overlay's own four
  updates a second, from the frames the frame counter already reads. Not tried on a device. Requested by
  Muted-Green-2880 (Reddit).
- **ROG Xbox Ally X20: the Action button works.** Armoury Crate's Action button (the right-hand button, Scarlett's
  Library button) sends codes of its own on the X20, which Scarlett didn't know, so pressing or holding it did nothing.
  Now its press does what the Library button's press is set to (opening the Library until changed), and its hold what
  the Library hold is set to. With Armoury Crate in control, the button stays Armoury Crate's. The codes come from
  the Linux projects that support the X20; not tried on an X20 by us. Reported by KingMonke90 on Discord.
- **Living-room PC: "Open Quick access instead of Game Bar" now takes the controller's Xbox button.** On a PC, the
  Xbox button is what opens Game Bar, but the switch only acted on a handheld's own buttons, so the Xbox button kept
  opening Game Bar with the switch on. Now, with the switch on, a tap of the Xbox button opens Quick access (Home's
  menu over Home, as on a handheld), and Windows' "open Game Bar with the controller" shortcut is off while Scarlett
  runs, and comes back when the switch is turned off. If Settings → In game → Menu button is set to the Xbox button,
  that comes first: the button keeps opening the in-game menu, and a line under the switch says so. Not tried on a
  PC, and not in Windows' Xbox mode, where Windows was seen opening its overlay on an Xbox Ally's button with that
  shortcut off. Reported by Muted-Green-2880 (Reddit) with an 8BitDo Ultimate 2.

## 0.2.8 (2026-12-15)

- **Legion Go 2: a limit the firmware's own range doesn't reach is held at the nearest it allows, and Lenovo's mode no
  longer follows the limit while it isn't applied.** On a Go 2 at about 20 % battery, the firmware was seen to read
  25/25/30 W whatever limit was written. Scarlett took it for the fault it recovers from after hibernate, showed the
  error, and then switched Lenovo's mode with every limit the player picked. Now Scarlett reads the firmware's range
  again before it judges a read-back, and again at every 5-point battery step and after a wake. A limit that a
  range narrower than the firmware's usual one doesn't reach is held at the nearest it allows, and the Power card and
  one notification say so, with no recovery and no mode change. While a limit is not applied, Lenovo's mode stays
  the one set at first, and a limit you change is tried at once instead (at most three times between the timed
  retries). A retry also runs when the battery level crosses a 5-point step. The card and the notification say what
  the firmware reads. Not tried on a device: the state has to come back first, and why the firmware does it is not
  known.

- **Legion Go 2: Switch controller mode, for games that lose the controller after sleep (experimental, off by
  default).** Settings → Sleep; it needs Enhanced sleep and Quick Resume's "Suspend when switching games". Some games,
  Schedule I for one, never get the controller back if it disappears while they are frozen, and the Legion's
  controller leaves at every standby. With this on, just before Scarlett freezes the game in front for sleep, it
  switches the controller to DirectInput mode, once, and waits at most 8 seconds. The game then sees its Xbox gamepad
  leave while it still runs, and Windows can't refuse that, unlike Gamepad only. Once the game is running again, the
  controller switches back to Xbox mode. Wake with Legion L or R, the screen or the keyboard. Download mode doesn't
  switch it: there the game is frozen first, so the controller drops at standby as before. If the controller isn't
  back in Xbox mode, Scarlett keeps trying when devices change and at its next start, and stops counting it as off as
  soon as it is back, including after the controller's own mode switch. It writes a setting in the controller each
  way, only for sleeps with a frozen game. Not on the original Legion Go or the Go S yet. Tried by hand on a Go 2 (the
  gamepad left in 0.2 s and came back by command), not yet with a game; waking with Legion L or R in DirectInput mode
  is untried.
- **ROG Xbox Ally X20: the Xbox button light also sets the button's brightness.** The button has a brightness of its
  own, apart from the stick lights. Scarlett only switched the light on, so a button whose brightness was at its lowest
  (set that way in Armoury Crate, for example) stayed dark however often the switch was turned. Now Scarlett sends it at
  full brightness each time it turns the light on, as Armoury Crate does. Not tried on an X20. Reported by Syphex on
  Discord.
- **Xbox sign-in says why it didn't finish, and offers Retry, instead of leaving the code on screen.** A sign-in check
  that timed out (the handheld asleep or offline while you approve on your phone) was taken as the page being closed:
  the sign-in stopped without a word, with the QR code and the code still showing. Checks that don't reach Microsoft
  are now tried again while the code is good, and a sign-in that ends any other way says why: the code ran out, it
  was declined, or Xbox Live turned the account away (no Xbox profile yet, Xbox terms not accepted, a country Xbox
  Live doesn't serve, a child account that needs a Microsoft family), with Microsoft's own words below and Retry for
  a new code. The page also says that approving in Authenticator isn't the last step: Scarlett's request has to be
  accepted on the phone too. An account Xbox Live turns away is no longer kept as signed in. Each step of the sign-in
  is written to the log (Settings → Updates and about → Recent log), never a code or a token. Reported by MontAle
  (Discord). Not tried on a device yet.

- **Legion Go: Gamepad only is no longer offered, as it could leave the controller switched off after sleep.** To
  switch the gamepad off for sleep, Scarlett asks Windows to turn it off. On a Legion Go, Windows refuses while a
  program has the gamepad open (Scarlett itself, File Explorer, a game), but keeps the request and turns the gamepad
  off later, when the controller next comes back after standby. By then Scarlett had already switched it on again, so
  the controller stayed dead, even at Home, until the next sign-in. The update screen no longer offers the set-up, and
  Settings → Sleep no longer offers Gamepad only on a Legion Go. If you set it up in 0.2.7, Settings → Sleep shows
  "Switch back to Whole controller": press it and approve the admin prompt once. Until you do, Scarlett checks the
  gamepad when devices change, after every wake and after a switch-off. If Windows has left it off with nothing of
  Scarlett's holding it off, Scarlett switches it on again (three tries at most until it is seen on). The same check
  covers Gamepad only on an Ally, which is still offered there. The Gamepad only switch in Settings also now moves as
  soon as its setup is done; before, it went on working but still showed Whole controller. Seen on the Legion Go 2.
  Not tried on a device yet.
- **A theme's own Home layout shows the game row again.** A theme with its own `layouts/home.json` that kept Home's
  row (`"items": "home.games"`, built-in `home-tile`) showed empty slots, with nothing in the log: Home decided the
  row wasn't there before it was on screen, so it never made the tiles. Home now asks the layout, so such themes get
  the built-in tiles with Tile Style, the focus ring, the glow and Quick Resume badges. Fix by iqzir.adhi (Discord),
  contributed on GitHub.
- **Ally: the controller and the X20's Xbox button light are checked again once the controller is back after a
  wake.** The Xbox button light was only sent again 3 seconds after a wake, which a controller still coming back
  misses, and the button then stayed dark. Now it is sent (with any stick lights Scarlett set) once Windows has the
  built-in gamepad again, after a wake or any time the controller drops and returns. And if the controller is there
  but its gamepad stays switched off for 8 seconds with nothing of Scarlett's holding it off, Scarlett switches it on,
  as it already did at every start (twice at most, until the gamepad is seen again). A game frozen for sleep that
  waits for a press after the wake, with the controller held off for it, comes back with a device button (Command
  Center, Library or Action, a Legion's L or R) as it does with touch or the keyboard; that press only brings the game
  back and doesn't also open its menu. Not tried on an X20. Reported by Callum on Discord.
- **The desktop controls pointer no longer vanishes around file pickers and windowed games in Xbox mode.** In Xbox
  full-screen mode Scarlett's own screen stays behind every app, and Scarlett hides the mouse pointer over its own
  screen while you use the controller. So when desktop controls moved the pointer off a window that doesn't fill the
  screen, such as an app's file picker or a windowed game, the arrow disappeared, as if it had gone behind that
  window. Now the pointer shows over Scarlett's screen as well while desktop controls are on, and is hidden there
  again as soon as they switch off (Scarlett in front, the in-game menu, a game). Scarlett's own program picker
  (File Explorer's picker in Add game, Add app and Change program) is now driven by desktop controls like any app:
  before, it counted as Scarlett's own screen, so desktop controls stayed off, the pointer was hidden and moved to a
  corner over it, and presses went to the screen behind it. A message box Scarlett shows is treated the same way.
  Reported on Discord by xyn. Not yet tried on a device.
- **Settings and other panels can be closed with the mouse.** On a PC with a mouse and keyboard, Settings had nothing
  to click to leave it: it covers the screen, so there is no shade around it to click as there is around a side
  panel, and its "Back" and "Close settings" hints were only pictures of the B button. The hint for B at the bottom of
  a panel, Settings and its pages included ("B", "← / B", "A / B"), can now be clicked or touched, and does what B
  does there. Esc already closed Settings and still does. Reported on Discord by Sean. Not yet tried on a device.
- **Search boxes no longer show a box inside the box under the mouse.** Hovering over the Library's, Game Pass's or
  the Store's search bar with a mouse drew a grey rectangle inside it, and clicking into it a dark one with a coloured
  line underneath: Windows' own text box frame, drawn inside Scarlett's rounded bar. The bar is now the only frame.
  This is likely the search bar glitch reported, which came without details. Library and Game Pass search no longer
  underline game names as misspelt either. Reported on Discord by Sean. Not yet tried on a device.
- **A game's page shows artwork you picked at once.** After **Change artwork** (or Reset to default, or Refresh
  artwork) from a game's page, Home and the Library showed the new art but the page itself kept its old banner and
  logo until it was opened again. Reported on Discord by Sean. Not yet tried on a device.
- **Ally stick lights set to off stay dark while asleep.** The Ally's controller has its own setting for when the stick
  lights are lit (at boot, awake, asleep, shut down), apart from what they show. Scarlett didn't change it for the
  rings (on the ROG Xbox Ally X20 it sent it with the Xbox button's light, rings lit in every state), so with the
  lights off in Scarlett they still blinked while the Ally slept, until sleep lighting was switched off in Armoury
  Crate. Now, while Scarlett has the lights, setting them to off also keeps them dark asleep, at boot and when shut
  down. Turned back on, they are lit in every state again, as ASUS has them by default; while they stay on, the
  setting is left as you or Armoury Crate set it, except on the X20, where the Xbox button's light is sent with the
  rings lit in every state, as before. Reported on Discord by huuuman. Not yet tried on a device.
- **Sleep puts desktop PCs to sleep.** Scarlett's Sleep turned the screen off, which is how a handheld sleeps
  (Modern Standby). Many desktop PCs sleep the older way (S3) instead, and there turning the screen off is all it did:
  the PC stayed awake and came back to Home at the first touch of the mouse or controller. Scarlett now asks Windows
  which sleep it has and, on an S3 PC, asks Windows to sleep the way the Start menu's Sleep does. Handhelds and other
  Modern Standby PCs sleep as before. Reported by RΛHUL on Discord. Not tried on a device.
- **A game running with more rights than Scarlett shows as running.** Some games start with administrator rights:
  through an anti-cheat, a launcher run that way, or "Run as administrator" set on the game. Scarlett could see such a
  game's program but couldn't keep a watch on it, so it never listed the game as running. Home said "Last played"
  while the game was open, and per-game power settings and Quick access didn't follow it. Scarlett now watches such a
  game through the lighter access Windows does allow, and drops it when it ends like any other game. Freezing such a
  game for Quick Resume still isn't possible: Windows doesn't let Scarlett pause it. Reported by Oye.5ive (Avatar:
  Frontiers of Pandora through Ubisoft Connect) and C (Silver Palace) on Discord; fix by Y2KSurvivor. Not yet tried
  on a device.
- **Menu rows show their whole title and description when they have the cursor.** Side panels (a game's Options,
  Change artwork, Game details, the living room panels, the Armoury Crate and G-Helper hand-over, confirmations) cut
  every title and description to one line ending in "…", also in English, and longer translations lost more. Rows
  that don't have the cursor still show one line. On the row that has it, a title that doesn't fit scrolls sideways
  after a second, holds at its end and starts again, and the description wraps onto as many lines as it needs; the row
  grows to hold it. A value on the right (such as "Use default") no longer squeezes the description, which now runs
  under the title and the value across the whole row. In Settings, the sidebar's category names and summaries and the
  hub tiles' names scroll the same way on the focused one (those rows keep their height), and a row's note now wraps
  instead of running past the card's edge. In the game menu, Quick access and Command Center, a name cut on a tile or
  card that can't grow (action and quick tiles, Switch to cards, apps, the rail's tabs, achievements) scrolls on the lit
  one, a full-screen row's name wraps in full on the lit row, and the status line and the detail panel's title end in
  "…" instead of running past their edge. With Windows' Animation effects off (Settings → Accessibility → Visual
  effects), Scarlett now turns its own motion off too, and scrolling words wrap instead. Themes can set the scroll's
  wait, speed and hold (`marqueeDelay`, `marqueeSpeed`, `marqueeHold`), and a theme's text can scroll or wrap on focus
  the same way (`overflow`, `focusOnly`). Reported by Cryptosporidium96 on Discord.
- **The list of programs to add shows each program's icon, and Windows' own apps are in it.** Add a game, Add an app
  and Change program listed every program with one of two symbols, so a long list was hard to read. Each row now has
  the program's own icon, and so do the files when you browse for one. Settings was missing from the list, with
  Windows' other built-in apps such as Windows Backup: Scarlett left out everything that is part of Windows. They are
  listed now. Reported by Oye.5ive on Discord. Not yet tried on a device.
- **The Store's Deals shelf has more deals, from every store.** Deals were one list of 30 from CheapShark with Steam,
  GOG and Epic ranked together, and GOG's bundles and Epic's deals could take every place: on 2026-12-15 it held 19
  from GOG, 11 from Epic and none from Steam. Now each store's best deals are asked for apart, 20 from each, and the
  shelf takes them in turn. Bundles are left out: a deal named "Bundle" or "Franchise Pack" on any store, and on GOG
  a "Collection" or "Complete the Set" that isn't one Steam app. Xbox deals aren't listed yet: CheapShark doesn't
  cover the Microsoft Store. The shelves are also fetched again when you come back to the Store more than 6 hours after
  they loaded, as deals end and start while Scarlett stays open. That happens behind the shelves you see: they change
  only if the new ones differ, games keep their prices until they are read again, and the featured games stay where
  they are while they are still on their shelves. Reported on Discord, relayed by King26. Not yet tried
  on a device.
- **The Store tries again when part of it didn't load.** When one of the Store's sources failed on the first visit
  (no connection yet after waking, or a deals service limiting requests), its shelf stayed missing, Deals included,
  until Settings' store refresh or a restart. If Game Pass's catalog failed, the whole Store said it couldn't load.
  Now a source that fails only leaves out its own shelf, and the Store loads again, behind what it shows, when you come
  back to it a minute or more later, keeping what it already shows unless the new load has more. Not yet tried on a device.
- **More GOG games show in the Library.** Scarlett lists a GOG game from the record GOG Galaxy or GOG's installer
  writes for it. A game was left out when that record named its program only in a launch command with quotes, or
  named a program that wasn't there any more (after an update renamed it, say); Scarlett now also takes the program
  from the launch command, and from the goggame file in the game's folder, which is what Galaxy itself starts. It
  also reads records a 64-bit installer wrote, reads each game on its own so one broken record no longer leaves
  every GOG game out, and no longer lists a GOG DLC as a game of its own. GOG games installed through Heroic show
  too; they start through their own program, also with Launch via GOG on, since GOG Galaxy doesn't know them. Only
  games installed on the PC are listed, as before, and Store setup now says so: its GOG Galaxy row shows whether
  Galaxy is installed and opens it when it is (the download page when it isn't). Reported by mmmmSteamedHam on
  Discord. Not tried on a device.
- **Dynamic no longer stays low after deciding the game "can't reach" a target it can.** Dynamic (experimental) holds
  the limit where more watts stopped raising the frame rate. That decision could be wrong, or could come back after
  the game had just shown it reaches the target, and the limit then stayed low until the scene or the target changed.
  Now, while the frame rate stays under the target there, Dynamic tries two watts more after 30 seconds, then after a
  minute, then every two minutes; a try that reaches the target ends the hold, and one that doesn't goes back down.
  Where a target really is out of reach this costs about half a watt on average. Tried in replays only, not on a
  device.
- **Spanish: Quick Resume keeps its name, and the in-game menu's labels fit.** The Spanish translation now says
  "Quick Resume" everywhere instead of "Reanudación rápida", and shortens the longer labels in the in-game menu
  (refresh rate, frame rate limit, performance overlay and its position, manual power limit, trigger actuation,
  overlay corners and "Close suspended game") so they fit. Contributed by
  [Cryptosporid96](https://github.com/Cryptosporid96) in [#267](https://github.com/Eltarras/scarlett/pull/267).

## 0.2.7 (2026-12-14)

- **Frozen Steam games get the controller back after sleep on a Legion Go.** After a sleep, a Steam game that Quick
  Resume had frozen stopped responding to the controller on a Legion Go 2 until the controller was switched to FPS
  mode and back. There were two causes. Scarlett misread Steam's controller log: Steam writes the same line every time
  a game takes the focus, and Scarlett took that line as the controller having come back while the game ran, so it
  skipped the reconnect. It now goes by the line that says Steam opened the controller, and doesn't trust that one
  either when it saw the controller arrive up to 3 seconds before the game was unfrozen. This check is shared, so it
  changes on the ROG Ally as well. And on a Legion Go the only way to reconnect the controller is the Gamepad only
  set-up (Settings → Sleep → Controller reconnect after sleep), which was only offered in Settings and only ran with
  Enhanced sleep on. The update screen now offers it on a Legion Go (one admin approval), the reconnect no longer
  needs Enhanced sleep, a gamepad that didn't switch back on is tried again when the controller returns instead of at
  the next start, and the setting's note says that Whole controller switches nothing on this device. Not yet tried on
  a device.
- **Themes can be browsed and installed from Scarlett's catalogue.** Settings → Appearance → Themes has a Browse themes
  page: the catalogue's themes as picture tiles, three across, each with its name, its maker and a mark for one that is
  installed, has an update, or needs a newer Scarlett. A theme's page shows its screenshots and one row, Install and
  preview, which downloads the theme, checks it against the catalogue's size and SHA-256 and then as a hand-imported
  file is checked, installs it and goes straight into its preview. A theme installed from the catalogue says "From the
  Scarlett catalogue", gets an Update row when a newer version is listed, and is mentioned once in a notice; nothing
  updates by itself. Updating the theme in use asks to keep it, as Apply does, and goes back to the version before
  unless it is kept. B stops a download. A theme the catalogue blocks as broken or harmful isn't listed, can't be
  imported by hand, and says so on its page, with Reset theme there while it is in use. Requests carry nothing that
  identifies the device or the player, and the catalogue is asked in the background only while an imported theme is
  installed. Until the first theme is published there, the catalogue's two sample themes are listed, each marked
  Sample. Not yet tried on a device.
- **Dynamic and Battery life: two new ways to set the power limit (experimental).** Both stay off until you choose one,
  and a notice says so when you do. X on the Power tile (in the in-game menu and on Quick access's Command Center)
  switches the profile in use between Manual (the levels and watts as before), Dynamic and Battery life, for each power
  source and for a game with its Game preset on. Dynamic holds a frame rate target with the fewest watts while a game is
  in front, moving the limit between the device's lowest and highest: it reads the game's frame rate twice a second and
  moves the limit down when the game has frames to spare and up when it falls short, by as much as the gap calls for. It
  targets the frame rate and doesn't cap it: your own frame rate limit is left alone, and a game whose load swings from
  one second to the next still swings around the target. Held, Left / Right set the target, which takes effect at once;
  it starts at the frame rate limit in force (60 fps without one, or with one at the screen's refresh rate) and goes
  from 30 fps up to that limit or the screen's refresh rate. Where more watts don't raise the frame rate (a game that
  can't reach the target), it holds the lowest limit that gives what the game can do and the tile says so ("Can't reach
  60 fps · holding 29 W"), trying again now and then. Battery life, on battery only, makes the battery last for a time
  you set (held, Left / Right in 15 minute steps): it sets the chip's limit from the energy left, that time and what the
  rest of the device draws now, and follows that within a few seconds as it changes (brightness, downloads); a changed
  time applies at once. The longest time offered is what the device's lowest limit gives with what the rest of the
  device draws right now; when a time chosen earlier can no longer be reached the tile says so and the limit stays at
  the lowest. With the frame counter set up it also saves power as Dynamic does, under that limit. The tile shows the
  way, its target or time left and the limit in force now, which keeps moving while Quick access is open beside the
  game. Both need Scarlett's power control, and Dynamic needs the frame counter's one-time setup (Settings → Overlay);
  Battery life does not. Choosing a level or watts (LT / RT, the slider, the Performance tab) goes back to Manual. The
  Game Bar widget shows Dynamic or Battery life and the limit in force but doesn't switch them. Earlier forms were tried
  on a ROG Xbox Ally X and a Legion Go 2; the rule as it is now is not yet tried on a device.
- **Scarlett no longer crashes as Windows closes it.** When Windows closed Scarlett (an update installing over it,
  signing out, restarting or shutting down), Scarlett stopped its services and then went on running for a moment
  with its window already gone. Timers and queued work that ran in that moment could fail, and Windows recorded a
  crash (`CoreMessagingXP.dll`, `0xc000027b`); in Xbox mode Scarlett was then started again as after any crash.
  Scarlett now cleans up and ends there and then, so nothing runs after the clean-up. Enhanced sleep's power button
  helper could also be started again half a second after it was told to stop while closing; it now stays stopped. A power
  limit being written as Scarlett closes is waited for briefly, so download mode's low limit isn't left behind, and when
  Windows is signing out or shutting down the clean-up is cut short after 3 seconds.
  Checked in a virtual machine; not yet tried on a device.
- **A button set to Record what happened records the game, not Scarlett's menu.** A device button (a hold, a press, a
  secondary function or a Desktop map button) set to Record what happened, pressed with Scarlett's menu or Quick
  access open, closed the menu and asked Windows to record in the same moment, while the menu was still in front, so
  Windows recorded the wrong window or nothing. It now waits until the game is back in front, as the Record tile in
  Quick access already did, for at most 1.5 seconds. Only the game's own window counts: if it isn't back by then, if
  another window came to the front instead, or if a menu was opened again meanwhile, nothing is sent. With Home in
  front and no game, nothing is sent. Not yet tried on a device.
- **Blades: Quick Resume's strip no longer lies over Play and Options.** In the Blades theme, with a game frozen by
  Quick Resume and Quick Resume shown as a strip above the row (Settings → Home), the strip was drawn over the Play
  and Options buttons under the game's art. The art card kept room for the row's "Jump back in" label, and the strip,
  which takes that label's place, is taller. The card now leaves room up to where the strip is, so it is a little
  shorter while a game is frozen and the line and buttons under it stay clear of the strip. Where that would leave the
  card very small (Interface size 125 % on a 16:9 screen), the "Last played" line under it is hidden so the card gets
  its room, and the source label on the card is hidden when it no longer fits there. Scarlett Default and the other
  Quick Resume placements are unchanged. Checked in a virtual machine; not yet tried on a device.
- **The frame rate limit says when it isn't limiting a game.** The limit is the graphics driver's, and AMD's driver
  only applies it to games running in exclusive full screen: in a borderless or windowed game it stayed "30 FPS" while
  the game ran at 39, and nothing said so. Now, while the frame counter is on, a game that runs more than 5 % over the
  limit for 10 seconds gets a "Not limiting this game" line on the Frame rate limit tile, and the same line beside the
  Frame rate limit setting in the in-game menu. It goes once the game has stayed at the limit for 3 seconds, or the
  limit changes, and it belongs to the game it was seen in: another game starts over. The setting's description now
  says it works in exclusive full screen, and that other games need their own frame rate limit. With the frame counter
  off, or no limit on, nothing changes and nothing extra runs. Not yet tried on a device.
- **The manual power limit goes down to 5 W on the ROG Xbox Ally X and X20.** Their Z2 Extreme chip runs at 5 W, so
  the manual limit there now starts at 5 W instead of 7 W; every other Ally stays at 7 W. On a Legion Go 2 it goes down
  to 5 W as well where the firmware's own range for the power source in use goes that low. A Legion Go needs device
  control switched to Scarlett once more, which renews its helper, before 5 W is offered. Silent, Performance and
  Turbo, the limit over Home while games are frozen and download mode are unchanged. Not yet tried on a device.
- **Choosing Scarlett under Performance control works again on a Legion Go.** On a Legion Go, choosing Scarlett under
  Settings → Performance → Performance control could do nothing: no admin prompt came and Legion Space kept the device.
  The handoff to Scarlett carries the power helper, and with it the command Windows was asked to run came to more than
  the 32,767 characters Windows starts a program with, even compressed. The handoff now goes to PowerShell in a form
  that takes about 2.7 times less room, so it fits with more than half the room to spare; it still goes on the command
  line, never through a file. The same applies to every other step that asks for an admin prompt (the frame counter's
  setup, Enhanced sleep's setup, driver installs).
- **Legion Go 2: the power limit is checked and recovered when the firmware stops taking it.** After the first resume
  from hibernate (which Scarlett's own experimental setting brings about: Enhanced sleep → Hibernate, Standard or
  Adaptive), a Go 2's firmware kept saying it was in Custom mode but ignored every limit Scarlett wrote: on battery
  the chip ran at 35 W sustained with 37 / 45 W boosts while Scarlett showed 7 W, until Performance control was handed
  to Legion Space. Scarlett wrote the same limit again every 15 seconds without effect and said nothing. Now a limit
  that reads back higher than asked is read again, written once more, and if it still isn't taken Scarlett leaves
  Custom mode for Lenovo's mode nearest at or below the limit and enters Custom again (what clears the same fault on
  Linux, in panel-de-control), then once starts its helper again. If none of that works Lenovo's mode stays in force
  (Quiet's 7 W sustained with its own boosts, not 35 W), a notification and the Power card say so, and Scarlett tries
  again after 1 minute, then 5, then every 15, and at once after a wake, a charger change or a mode change. A limit
  that reads back lower than asked twice is taken as the most the firmware allows for it, not as a fault (the firmware
  fits limits to ranges Scarlett can't read), and where the firmware's range can't be read at all the recovery doesn't
  run: the limit is only written again. A limit that keeps moving (as the Dynamic and Battery life ways move it)
  neither restarts nor repeats the recovery: each step of it writes the newest limit. Meanwhile Lenovo's mode follows
  a moving limit down at once and up only after it has stayed higher for 30 seconds, so a limit moving across a mode's
  edge doesn't switch modes back and forth. The first check after a wake now waits 3 seconds for the firmware, and the
  "limit isn't holding" check no longer misses this fault (a rewrite that wasn't confirmed used to restart its timer).
  The helper is unchanged, so there is nothing to approve. Not tried on a device: the fault was found on one Go 2
  running a dev build, and the fix is built from its log and the code.
- **Quick access: Microphone, Keyboard and Record tiles.** Three more tiles can be added to the Command Center board
  (Menu on Command Center, then pick them under System). Microphone shows On or Muted for Windows' default recording
  device, and A mutes it or turns it back on. Keyboard closes Quick access and opens the touch keyboard for the game or
  app in front (or closes a keyboard that is up). Record closes Quick access and starts recording the game or app with
  Windows' own recorder, or stops the recording that is running: it is Game Bar's start / stop recording (Win+Alt+R),
  so Windows shows its recording timer and saves the clip where it always does. Keyboard and Record are for what is
  in front, so they aren't offered over Home; Record is left out while Windows' captures are turned off, and
  Microphone while the PC has no recording device. Suggested by King26 on Discord.
- **Holding Command Center on the ROG Xbox Ally X20 runs its own hold.** Holding the button ran whatever the Library
  button's press was set to, and its own hold was never run: the X20 appears to report that hold with the code the
  older Allys use for their Armoury Crate button, which Scarlett counts as the Library button. On the X20 that code is
  now the Command Center button's hold, in whichever map applies, with Scarlett in control like the button's press.
  This rests on the report, not on a measurement: nobody on the team has an X20. The Library button's hold on the X20
  is still not fixed (what the device sends for it isn't known), and Scarlett's log now marks any button code it has
  no meaning for, with the report that carried it. Reported by KingMonke90 on Discord.
- **Resuming a game with a Game preset no longer holds Scarlett up.** A preset's settings (the display mode, the AMD
  graphics features, CPU boost and the fan mode) were written on the same thread that brings the game forward and
  answers the buttons, so a write that took long left Scarlett not responding, the Command Center button with it, and
  the game behind Scarlett. They are now written in the background, one switch after another, the newest one winning:
  resuming a game and freezing it again a moment later always ends on the normal settings. Switching Armoury Crate's
  mode for a new power limit is done in the background too. Scarlett also brings the game forward without waiting on
  a window that isn't answering yet, and a preset switch cut short by Scarlett closing is written again at the next
  start. Reported by MontAle and Andoo1564 on Discord.
- **Preview a theme before you use it.** A theme's page in Settings → Appearance has Preview: the whole launcher in
  that theme, with your own games, to look around in. Nothing changes while you look: launching, installing, signing
  in, power changes and saving settings wait, with a "Not while previewing" note. A bar along the top says which theme
  you're seeing; press View on its own to Apply, keep looking or leave. Two minutes without a press leaves the preview.
- **Keep this theme?** After Apply, Scarlett asks whether to keep the theme and goes back to the one before if you
  don't answer in 15 seconds, so a theme you can't read or move around in undoes itself. If Scarlett closes while it
  asks, it starts with the previous theme.
- **Background colour's Theme entry.** Settings → Appearance → Background colour offered a Theme entry for every theme
  but Scarlett Default, Blades included, though Blades' background is Scarlett's own, so picking it looked just like
  Scarlett's. The entry now shows only for a theme that gives the background colours of its own.
- **Focus ring corners after switching themes.** Switching themes without restarting could leave the focus ring's
  corners at Scarlett Default's size: a theme that changed the corner radius or the ring's gap, after another theme
  had changed either, drew its rings with the wrong corners until Scarlett restarted. The two themes that come with
  Scarlett change neither, so only imported themes showed it.
- **A plugin's slow regular expression.** A regular expression that ran past its 250 ms limit ended the plugin's work
  without a word: no strike, no error on its page, and the plugin stayed On but did nothing until Scarlett restarted.
  It is now a strike ("Took too long"), shown like any other, and the plugin goes on; anything else that ends one of a
  plugin's calls is noted as its last error and no longer stops it.
- **Importing a plugin's previous version again.** Importing the version Scarlett had kept from before an update left
  the plugin On but not running until Scarlett restarted. It starts straight away now, as Go back to version does.
- **The theme check finds a Required action no region carries.** In a layout that names no moves, or doesn't say where
  the cursor starts, a Required action (one the player must be able to reach) that no region carried at all passed
  both the theme check and the on-screen check. It is now an error.
- **`theme-check describe` for authors.** `theme-check describe <file>` gives a packed theme's or plugin's facts as
  one JSON object, for a store or a script to read: whether it passes an import's checks (the same answer as
  `theme-check` and `theme-check plugin`), the file's SHA-256 and size, what its manifest says, its files and every
  problem.
- **Indonesian, brought up to 0.2.6.** The strings 0.2.6 added now have Indonesian translations, and many earlier
  ones read better. Contributed by [trubus155-bit](https://github.com/trubus155-bit).
- **Settings, rearranged.** A new Appearance category, second after Home, gathers how Scarlett looks:
  the themes, the accent, highlight and background colours (from System), Home's tile style, game logos, minimal UI
  and clock (from Home; the tile style row, called Theme before, is now Tile style), and the interface size, Settings
  layout and menu layout (from System). Plugins is now a category of its own in Extensions' place, and Restart in safe
  mode is at the end of System. Every setting keeps its value. A theme that comes with Scarlett now says on its page
  why it can't be removed.
  Sleep is a category of its own in the sidebar too, after Quick Resume, so it is Settings → Sleep in both layouts,
  and Controller reconnect after sleep moved there from Quick Resume. System is in sections: Device, Language and
  sound, Start-up, Lights (stick lighting, the Xbox button light and the power button light, which were in two places)
  and Windows, with Windows Settings (from Wi-Fi and Bluetooth); Restart in safe mode and Switch to desktop mode come
  last.
  Performance goes Performance control, Power, Video memory (a section of its own), AMD Radeon, then Lossless Scaling;
  AMD Radeon is left out on a PC whose graphics driver offers none of its features, where every row of it was blocked.
  Library starts with Add, then Sources, Display, Game details and art (called Metadata before) and Maintenance; Game
  details and art has a SteamGridDB API key row that opens the key in Accounts, and the Epic install folder moved to
  Storage, under Drives. Updates and about has an Updates section (Version, Check for updates, Drivers, moved up, the
  update switches and What's new), a Troubleshooting section with Recent log and Repair Scarlett, each now saying what
  it does, then About. In game's note on a system button Windows keeps no longer says that setting up its driver
  from Scarlett is coming. Notes and docs that pointed at old places (Settings → Device, Settings → About, Controller →
  Stick lighting) point at the new ones.
- **Home fills in after Scarlett restarts behind a game.** When Scarlett was restarted while a game was in front (after
  it closed unexpectedly, or was ended in Task Manager), it started behind the game, and when the game closed Windows
  could give Scarlett's window the screen without telling it. Home then stayed half built, with no game art, no tiles
  and no clock, and the Library empty, until something else brought Scarlett forward. While Scarlett is behind another
  window it now also checks once a second whether it has the screen after all, and when its window is activated. It
  never takes the screen from a game. Reported by MontAle on Discord.

- **Plugins can add more.** A plugin can now add a page of its own to Settings (opened from its entry in Settings →
  Plugins), rows to a game's ≡ Options, a shelf of games to Home, and collections to the Library, and
  can read the library. Scarlett draws each one itself, and Home, the Library and ≡ Options never wait on a plugin. A
  new sample, Recently Played, shows each.
- **A theme is no longer dropped after Scarlett restarts behind a game.** A theme that doesn't finish two starts in a
  row is put aside for the previous one, or Scarlett Default, in case it is what stops Scarlett starting. When Scarlett
  started again behind a running game (after it closed, or when ended in Task Manager) and ended again before it came
  to the front, those starts counted too, so a theme that worked could be put aside. A start now only counts once
  Scarlett has been in front during it. A theme that keeps Scarlett from starting while it is on screen is still put
  aside after two starts. Reported by MontAle on Discord.
- **Scarlett pauses optional in-game features after restarting twice behind the same game.** When Scarlett closes
  without meaning to, Enhanced sleep or Xbox mode starts it again behind the game you're playing. If that happens
  twice within five minutes with the same game in front, Scarlett now starts with the extras it runs for that game
  paused: the frame counter and performance overlay, game presets, the AMD graphics settings (RSR, FSR 4.1, AFMF and
  the driver's frame rate limit), the switch that turns the built-in controls off for another controller (they're
  switched back on if they were off), live achievement pop-ups, and the controller's button mapping and lighting
  updates. Power limits, Quick Resume, the in-game menu and the device buttons work as usual, and a notice says
  what happened. Everything comes back once you close the game, without restarting Scarlett; if Scarlett closes
  behind that game again within those five minutes, they're paused again. This is a safeguard that keeps you in the
  game; it doesn't fix whatever made Scarlett close. Reported by MontAle on Discord.
- **The network icon is right with a VPN on.** While a VPN carried the connection, Home's top bar and Quick access's
  status corner showed a globe in place of the Wi-Fi icon: Windows names the VPN as its internet connection, and
  Scarlett took anything that was neither Wi-Fi nor a cable for "online another way". Scarlett now looks for the
  connection the VPN rides on and shows that one, the Wi-Fi with its real signal bars or the cable, with a small
  "VPN" beside it, as a phone's status bar has it. A screen reader says it too ("Wi-Fi, VPN"). The globe stays for a
  connection that really is another way, such as mobile data, with the mark when a VPN is on over it. A VPN that
  only carries some addresses, leaving the rest to the Wi-Fi or cable, isn't marked. Suggested by Zpectre on Discord.
- **Video memory on the Legion Go 2 (experimental).** **Settings → Performance → Video memory**, which the ROG Ally
  got in 0.2.6, now comes to the Legion Go 2 too: it lists the BIOS's own sizes (512 MB to 24 GB), with what is in
  use now, and changes the memory set aside for the graphics without opening Legion Space. It needs Scarlett in
  control of performance and Scarlett's updated helper: if Scarlett already had control before this update, choose
  Scarlett again under **Performance control** once (one admin prompt) to renew it, and until then the row says so.
  If the firmware is asked but gives no sizes, the row stays greyed and says Scarlett couldn't read the setting,
  rather than being left out. A new size applies after a restart, so Scarlett offers to restart the device right
  away and says which running or Quick Resume games would close. Not yet tried on a device. Requested by King26 on
  Discord.
- **Home's game tiles glow in the colours of their art.** Each game tile in Home's row has the soft glow the
  Library's covers have, in the colour of the art the tile shows and brighter under the tile you're on. Cartridge
  tiles and the Library tile have none. It is on in Scarlett Default and in Blades; a theme can soften it or turn it
  off with the new `homeRow.glow` measure (1 as it comes, 0 for none). Contributed by
  [trubus155-bit](https://github.com/trubus155-bit). Seen in a virtual machine; not yet tried on a device.

## 0.2.6 (2026-12-13)

- **Uninstalling an Epic game no longer says it worked when it didn't.** A game installed by Epic's new launcher
  can't be uninstalled through Scarlett's Epic downloader (Legendary), which doesn't know that launcher's games: it
  answered "not installed" as if all was well, so **Settings → Storage** and the game's options said the game was
  uninstalled while it stayed on the device and in the library. Scarlett now says it couldn't, and to uninstall it
  from the Epic Games Launcher. Games from the old launcher, or installed through Scarlett, uninstall as before. The
  Italian message for a failed uninstall also said "install". Reported by MontAle on Discord.
- **AMD frame generation on the Legion Go 2.** Its graphics driver only changes AFMF (and may only change the other
  AMD settings) while AMD Software runs in the background, which it doesn't after a restart. When the driver turns
  a change down and AMD Software isn't running, Scarlett now starts it in the background, with no window and without
  taking focus from the game, and tries the change once more. A notice says when it's starting and how it went.
  Devices where the driver takes the change straight away, such as the ROG Ally, are unchanged.
- **Turning on a plugin just installed.** After installing a plugin, Turn on did turn it on, but the page stayed as it
  was until you went back. The plugin's own page now opens straight after Install, and Turn on, Turn off, Go back to
  version and Remove each show their result on it at once, with the focus kept on Turn on / Turn off.
- **Home's game art is centred.** Where a game's art is wider than the space behind Home, Scarlett Default kept its
  left side and cut off the right, so on a 16:10 or 16:9 screen the figure in the middle of the art often ended at the
  screen's edge. The art is now cut evenly from both sides, so its middle stays in view. Its top still lines up with the
  top of the screen.
- **X closes a game on Home, Y suspends it.** Y used to close a game on Home; it now suspends it. On a game running in
  the background, in the row, on its Play and Options buttons or in the Quick Resume strip or panel, X closes it, with
  the same warning as before, and Y suspends it into Quick Resume, as Quick access's Suspend does. A game already
  suspended can only be closed. The hints at the bottom show X Close game and Y Suspend only while each one applies.
  Themes that draw Home's row bind X to `home.close` and Y to the new `home.suspend` (and `home.quick-resume.suspend`
  for Quick Resume's cards); a theme that still binds Y to `home.close` on the row no longer passes the theme check.

- **Quick access on the loading screen.** Pressing the Quick access button while a game was loading did nothing
  until the game's window was up. Quick access now opens over the loading screen, with Home's tabs; the game goes on
  starting underneath, and the card gets out of the way when the game takes over. The full in-game menu still waits
  for the game's window.
- **Quicker Quick access.** The card slides in and fades in faster (150 ms rather than 220 ms), and so do LB and
  RB: the next tab's rows fade in over 150 ms and the tab indicator moves faster. Beside a game, the card's slide and a
  new tab's rows no longer wait behind Scarlett's other queued work, which made them late at low power limits. Over
  Home, the Game tab stops trying to reuse its last build after one failure; before, it retried and failed at every
  opening. Quick access's log now says where each opening and tab switch spends its time.
- **Quick access shows four tabs at a time.** With more tabs than that (plugin tabs after the built-in ones), the tab
  bar moves along as LB and RB go past its edge, and a chevron on each side shows there are more tabs that way; a tap
  on a chevron moves one tab. Plugins can now add up to six tabs in all.
- **Arrange Quick access's tabs.** **Settings → In game → Arrange tabs** (or the row at the foot of the System tab)
  lists every tab, Scarlett's and the plugins': A picks one up, Up and Down move it, A puts it down; X hides or shows a
  tab, and Y resets the order. Game and System always stay, and at least four tabs stay shown. Quick access and the
  full menu's top bar and side rail all follow the same order.

- **Faster tab switches and Library.** A tab switch now only touches the two tabs involved, and Scarlett gets the
  other tabs ready ahead in small steps, so a press no longer lands behind one long one. The Library keeps its rows
  and covers between visits and moves its cursor without laying the page out again. Friends, Game Pass, the Store and
  game pages keep what they have built between visits, and Game Pass works out its first page away from the screen.
- **Docked to an ultrawide or other external display.** A handheld docked to an external display now fits Scarlett
  to that display, as a living-room PC does. Before, at 3440×1440 every page but Home came out at half size and the
  Library's covers were cut to strips. The Library's and Game Pass's grids gain columns on a wider screen (nine
  covers a row at 21:9). On the device's own screen nothing changes.

- **Scrolling under the search bar.** Scrolled, Game Pass's and the Store's shelves drew the games' names a little
  way into the search bar above them, and the Library's covers stopped at the right line while their glow went on up
  to the search bar. Names, covers and glows now all stop at the same line, in every theme; at the top of the page the
  first row's glow still shows above it.
- **Blades' game art cross-fades.** Moving to another game in Blades flickered: the last game's art went at once and
  Home's background showed until the new picture opened. The last game's art now stays until the new one has faded in
  over it, with its tint, and the card keeps its size until the new picture is open.
- **List Home removed.** The list-style Home theme, offered only in development builds, is gone. It survives only as
  a test fixture, so the tests that use it keep their coverage.
- **Switching themes back leaves no old colours behind.** Settings' tiles, the game page's buttons, the controller
  pages and a few others kept the colours of the theme in use when they were first drawn (a theme's purple stayed after
  going back to Scarlett Default); they now take the colours in use each time a screen is built.

- **SteamGridDB banners for games without an official one.** With a SteamGridDB key (**Settings → Accounts**), a
  game with no official banner (from Steam or the Microsoft Store) now gets the most popular SteamGridDB hero, on
  Home and on its game page. Animated heroes, blurred ones, ones smaller than 1920 pixels wide, and ones marked
  adult, joke or flashing are left out. A game from another store or added by hand is matched by its title, and only
  when exactly one SteamGridDB game has that name. Scarlett looks for every game's banner in the background a minute
  after it starts, one game at a time, and pauses while a game is in front. A banner never changes by itself: once a
  game has one, it only changes when you pick new art for it or use **Re-download artwork**.
- **The Library in Blades.** Between Blades' blades the Library is narrower than its six columns of covers need, so
  it drew fewer columns than the cursor counted: Down went to the wrong cover, and after a few rows the Library could
  stop answering. Its grid now shows the columns that fit (five on a 16:10 handheld), with a little room to spare so
  the layout can't drop one, and the cursor moves by the columns drawn. Game Pass's grid gets the same fix.
- **Video memory on the ROG Ally.** The memory set aside for the graphics can now be changed without opening Armoury
  Crate: **Settings → Performance → Video memory** lists Auto and the sizes the device itself offers, with what is in
  use now. A new size applies after a restart, so Scarlett offers to restart the device right away and says which
  running or Quick Resume games would close. Requested by King26 on Discord.
- **Driver updates on the ROG Ally and Legion Go.** Settings → Updates and about → Drivers replaces the "Coming soon"
  row. Once a day Scarlett compares the handheld's drivers with its maker's own list (ASUS for an Ally, Lenovo for a
  Legion Go: graphics, chipset, Wi-Fi, Bluetooth and audio) and with the drivers Windows Update offers, and tells you
  about each newer one with a message and the dot on Settings. Nothing installs until you choose it: **Install** on one
  driver or **Install all**, with one administrator approval either way, and only while no game is running or frozen
  in Quick Resume and the handheld is on the charger with at least 30% battery. Installs run in the background, so you
  can leave the page and keep using Scarlett: each driver's row shows its progress, and a message says when they're
  done. If a game starts meanwhile, the driver installing finishes and the rest wait. Each driver must come from the maker's own site, match the maker's checksum and
  carry its signature, checked once when it downloads and again just before it runs. Before installing, Scarlett makes
  a restore point and keeps the driver it replaces, which **Put back** reinstalls. Scarlett never restarts by itself:
  it asks, and you can restart later. A newer BIOS is listed with a link to the maker's site, never installed.
- **Desktop controls in the Start menu.** Desktop controls switched fully off the moment Start opened (Windows drives
  Start with the controller itself), so the pointer froze. Over Start, Search and the notification centre the
  pointer and the mouse buttons now keep working, while the D-pad, A, B and the left stick are left to Windows, so
  nothing acts twice. Quick settings keeps full desktop controls. Reported by Don_Mystery [LOFT] on Discord.
- **Opening Armoury Crate while Scarlett controls performance.** Scarlett switches Armoury Crate's services off when
  it takes over, so Armoury Crate kept asking for administrator approval and asking again each time it was reopened.
  Now, when Armoury Crate opens, Scarlett offers to hand performance control to it (one approval, which turns its
  services back on) or to keep control and close Armoury Crate. In desktop mode a Windows notification says where to
  switch. Reported by Don_Mystery [LOFT] on Discord.
- **The Xbox button lights up on the ROG Xbox Ally X20 with Scarlett in control.** Its light is switched on by
  Armoury Crate each time the handheld starts or wakes, so with Scarlett in control of the device it stayed dark.
  Scarlett now switches it on at those moments itself, and turns it off with the screen in download mode. To keep it
  off, turn off **Settings → System → Xbox button light**. Reported by Callum on Discord.
- **Typing in search with the controller.** Docked with a controller, the touch keyboard came up on a search bar
  but went away as soon as you started typing. While the keyboard is up, Scarlett now leaves the controller to it
  (B finishes the search), keeps the search box from losing its place, and, docked, brings the keyboard back if
  Windows closes it while you type. On the device's own screen, Scarlett now also opens the keyboard itself when
  Windows says it will show it and then doesn't. If the keyboard is closed while you're still in the search box, A
  brings it back. Reported by JuJoAr on Discord.
- **Themes, first part: Settings → Extensions.** A Themes page lists Scarlett Default and any theme you import from a
  `.scarlett-theme` file (through Scarlett's own file browser, so it works with a controller, or by opening the file).
  Each theme shows its version, who made it and any problems it has, with **Apply**,
  **Go back to version** and **Remove**. A theme that sets its own accent adds a **Theme** choice to Settings → System →
  Accent colour; your own pick still wins.
  - **Getting back from a broken theme.** If Scarlett fails to start properly twice in a row with a theme, it goes back
    to Scarlett Default and says so. **Restart in safe mode** starts with Scarlett Default to reset or remove a theme,
    and holding View and ≡ for three seconds anywhere in Scarlett opens a recovery panel with **Reset theme**.
  - **Apply** and **Reset theme** now take effect without restarting Scarlett: the screen changes in place and you stay
    where you were. Going back to a version of the theme in use, or removing it, works the same way.
  - **Each theme keeps its own colours.** Highlight colour and a new **Background** choice in Settings → System are
    saved for the theme in use, and a theme shows its own until you pick others. Accent colour is one pick for every
    theme, and applying a theme no longer changes it: set it to **Theme** and each theme that has an accent of its own
    shows it. Background offers Scarlett's own dark greys and five dark tints: Slate, Midnight, Plum, Forest and Cocoa.
  - **Blades, a second official theme.** Every tab but the open one folds into a tall blade at the edge of the
    screen, those before it at the left and those after it at the right; LB and RB slide the next one open, and
    tapping a blade opens its tab. Home sits in the middle (Friends, Library, Home, Game Pass, Store) and is still
    where Scarlett opens. Its Home shows each game's art whole, as a rounded card across the top with the game's
    logo on it, over a background tinted with the art's colour, so no part of the art is lost under the blades. It
    keeps your accent, highlight and Background choice. Like Scarlett Default, it can't be removed and updates with
    Scarlett.
  - Themes can't be previewed yet.
- **Plugins, first part: Settings → Extensions → Plugins.** Import a `.scarlett-plugin` the same way as a theme; a
  plugin comes in off and runs only once you approve exactly what it asks for (its permissions and the sites it may
  reach). Plugins run sandboxed, each on its own thread with time and memory limits, and are turned off after three
  limit breaks. The first thing they can add is a tab in Quick access, drawn by Scarlett with its own rows; a sample
  Session Timer plugin and `theme-check plugin` / `pack-plugin` for authors come with it.
- **Themes can move the tab bar.** Two new measures, `shell.contentTop` and `shell.contentBottom`, set the room the
  Library, Game Pass, Store and Friends leave for the shell's header and hints, so a theme with its tab bar at the bottom
  no longer has those tabs running under it. Nothing changes with Scarlett Default.
- **A tab bar at the bottom can have its dot on top.** The `tabStrip` takes `dot: above` to put the current tab's dot
  over its icons.
- **Themes can fold the tabs into blades.** The `tabStrip` takes `style: blades`, a new `tabPanel` holds the open tab
  and moves beside the blades, and two new measures, `shell.bladeWidth` and `shell.bladeCurve`, set a blade's width and
  how far its edge bows. Its `order` sets the order of the tabs, which LB and RB follow. Nothing changes with Scarlett
  Default.
- **A theme's background reaches every tab.** The wash over Game Pass and the Store's game art is a colour token,
  `artWash`, and with `backgroundPlain` (the Library and Friends) it follows a theme's `background` when the theme
  doesn't set it, so a theme that only gives its background no longer leaves those tabs grey.
- **Search results stay under the search bar.** Scrolled a little, the top row of Game Pass search results or of
  the Library could reach up into the search bar; the covers now stop at the top of the grid.
- **The installer calls the driver upscaler RSR too.** Its tip about pinning the Command Center still said "FSR" for
  Radeon Super Resolution, which the app has called RSR since 0.2.5.
- **Xbox games start even when Xbox sends them to the Xbox app.** On some setups (seen on an Xbox Ally X with the newer
  Xbox app), starting an Xbox game opens its page in the Xbox app, behind Scarlett, instead of the game, and Scarlett
  waited on "Starting the game…" forever. Scarlett now notices, presses **Play** on that page for you, and hands over
  to the game when it comes up. If it can't, the loading screen says the Xbox app opened the game's page and offers to
  show it. Scarlett also recognises the newer Xbox app, which runs under a new program name. Reported by Justin on
  Discord.
- **Device button changes made in Settings → Controller now reach games.** A Command Center or Library press or
  hold set in the **In games** map before 0.2.5 (where the Controller page used to open) kept winning in games
  over anything set later on the Global page, which is where the page opens now, so a new choice there seemed to be
  ignored. A change on the Global page now applies in games too, and until then the Global page shows what In games
  does differently. A game's own map still comes first. Reported by KingMonke90 on Discord.
- **The ROG Xbox Ally X20's buttons, if laid out differently.** On an Ally whose controller doesn't list its
  buttons where the Xbox Ally X does, Scarlett still listens for their presses and holds, and its log now shows what
  each press and hold did and which map it followed.
- **Built-in controls no longer keep switching off on their own.** On some Allys, Windows shows the built-in gamepad
  as an Xbox 360 controller, and Scarlett took it for another controller: it switched the built-in controls off, they
  came back, and went off again, and the **Built-in controls** tile vanished when pressed. A pad shown as an Xbox 360
  controller now counts only when it is plugged in from outside, and if a "controller" ever disappears together with
  the built-in controls, Scarlett switches them back on at once and doesn't count it again. The "Built-in controls
  off" message now waits a few seconds, until the switch has held. Reported by King26 on Discord.
- **Setup works with a controller.** Scarlett Setup took only touch, mouse and keyboard, so with the handheld docked
  nothing could press **Open Scarlett** once an update had installed. The D-pad or left stick now moves between
  setup's buttons, A presses the highlighted one and B goes back. This already works on the update that brings it,
  since each update runs the new version's setup. Reported by JuJoAr on Discord.
- **An Achievements tab in Quick access.** Beside a game, the card has a new tab after Game with the game's
  achievements: how many are unlocked, then the unlocked ones (newest first) and the locked ones, with their
  icons, dates and progress. In Xbox mode Scarlett isn't in front when one is unlocked, so there is no pop-up;
  now you can look at the list from the card. The full-screen in-game menu has the tab too, filling the screen in
  as many columns as fit. Hidden achievements stay hidden until you unlock them. Contributed by
  [hayahsc3](https://github.com/hayahsc3).
- **Quick access opens at every press in Scarlett.** Over Home and a game's page, it often failed to open and
  only came up after pressing again.
- **Quick access opens over everything, as Game Bar does.** The full in-game menu is only for games in your library;
  anything else gets Quick access:
  - **Over windows that won't give up the focus** (a program running as administrator, or one that takes the focus
    back), Quick access now stays open beside it instead of closing and opening Game Bar. The controller and touch
    work on it as usual, and it closes when you move on to another window.
  - **It opens over what you see.** With Game Bar's closed frame, Start, Search or the taskbar in front, it opens
    over the app or game showing under them, and a library game there gets the full menu. Before, Scarlett's Home
    came to the front, even over a running game.
  - **With "Open Quick access instead of Game Bar" on**, a press while Game Bar is on screen closes Game Bar and
    opens Quick access, and Scarlett never opens Game Bar as a fallback.
  - **Nothing opens on the lock screen or behind a UAC prompt**, where Quick access used to open hidden under the
    lock screen or Game Bar opened behind the prompt.
  - **An emulator opened on its own gets Quick access**, not the full menu named after the last game you played in
    it.
  - Windows keeps a few windows above anything Scarlett can show: Task Manager set to Always on top, the
    On-Screen Keyboard and Magnifier.
- **Epic achievements in your language.** Their names and descriptions follow Scarlett's language, where Epic
  has the game in it. Contributed by [hayahsc3](https://github.com/hayahsc3).
- **The power line follows your language.** "on battery", "plugged in" and the Silent / Performance / Turbo
  names on Home and the game page were always English. Contributed by [hayahsc3](https://github.com/hayahsc3).
- **GOG games can start through GOG Galaxy.** The GOG switch under **Settings → Library → Sources** has a new
  **Launch via GOG** option: when it's on, GOG games start through GOG Galaxy, which syncs their cloud saves and
  checks their updates first. Games start through their own program, as before, when GOG Galaxy isn't installed;
  options set under **Game options** don't apply when a game starts through Galaxy. Contributed by
  [ibanezbass](https://github.com/ibanezbass).
- **A game that minimizes itself while it starts comes back to the front.** Cyberpunk 2077 minimizes its own window
  while it switches to full screen; the loading screen then waited for a window it could never see, and covering the
  window it did restore sent the game back to the taskbar in a loop. Scarlett now restores the window and steps the
  loading screen out from over the game, so the switch finishes and the hand-over comes as usual. Contributed by
  [ibanezbass](https://github.com/ibanezbass).
- **Games that hand over to their own launcher no longer sit at Starting.** When a game's launcher in its folder
  (REDprelauncher) waits for Play, the loading screen brings it to the front, and a launcher it hands over to outside
  the game's folder (REDlauncher, also when GOG Galaxy starts it) is followed and named on the loading screen until
  the game itself starts. Contributed by [ibanezbass](https://github.com/ibanezbass).
- **Scarlett is fully in Simplified Chinese.** Every remaining string now has a Simplified Chinese translation, and
  some earlier ones read better. Contributed by [TigerBeanst](https://github.com/tigerbeanst).
- **Scarlett is fully in Italian.** Every remaining string now has an Italian translation, and some earlier ones
  read better. Contributed by [MontAle](https://github.com/MontAle).
- **The touch keyboard opens from a controller wherever you type.** Choosing **Type a name** when renaming a game,
  or **Type with the keyboard** in other text boxes (such as launch options), now brings up the touch keyboard, and
  it goes away again on Save or Cancel. Contributed by [trubus155-bit](https://github.com/trubus155-bit).
- **The on-screen keyboard stays open when a back paddle shortcut opens it.** Windows closes the touch keyboard the
  moment a key on a real keyboard is let go, and a back paddle set to Secondary function is such a key to Windows, so
  a shortcut like M1 + D-pad up (or a paddle + Armoury Crate / Library) opened the keyboard and letting the paddle go
  closed it again. The keyboard now opens once the paddle is released. Scarlett also tells more reliably whether the
  keyboard is up, which desktop controls use to keep their own keys out of the way while you type. Reported by
  KingMonke90 and Oye.5ive on Discord.
- **A back paddle + a device button is no longer missed.** The Armoury Crate, Command Center and Library buttons
  report a press when they are let go, so their secondary function only ran if the paddle was still held at that
  instant; let go together, the button's ordinary press ran instead. The paddle now counts for a moment after it is
  released. Reported by KingMonke90 on Discord.
- **Secondary function can be set from the Desktop map.** A back paddle's page in the Desktop map now offers
  **Secondary function**, as the other maps do, and the picture shows a paddle that has the role. Suggested by
  Oye.5ive on Discord.
- **Secondary functions are per map, like the buttons' own functions.** Changing a button's secondary function in a
  game's map changed it in the Global map and in every other game. Now a secondary function set in a game's map
  applies to that game only, and can also be set to nothing there; the Global map's applies everywhere else. The
  device buttons' secondary functions follow Global, In games and a game's or app's map, as their press and hold do.
  Which back button holds the secondary layer is still one setting for every map. Secondary functions set before
  this version are kept as the Global map's. Reported by TigerBeanst on Discord.
- **A button's own press no longer reaches the game while the secondary layer is held (experimental).** On the ROG
  Ally, Ally X, ROG Xbox Ally and ROG Xbox Ally X, pressing a button with a secondary function while a paddle set to
  **Secondary function** is held also sent the button itself to the game. Now Scarlett changes those buttons on the
  controller while the paddle is held and changes them back when it is let go, so only the secondary function runs.
  The triggers, View and Menu still reach the game. It can be turned off with **Hide the buttons' own press from
  the game** on the paddle's page. On a Legion Go the button still reaches the game as well, which the Controller
  panel now says more plainly. Reported by TigerBeanst on Discord.
- **Scarlett says when the power limit isn't holding.** On the ROG Allys, while Scarlett controls performance and a
  game runs, it now checks that the device stays near the limit it sets: when the APU (or, on battery without an APU
  reading, the whole device) stays well above it for 30 seconds, the Power card in the game menu says so and the log
  records the firmware's answers. The power draw rows are now named **Whole device draw** and show the limit beside
  it, so the device's draw is no longer read as the limit. Reported by Callum on Discord.
- **Legion Go: power levels hold their watts.** Silent, Performance and Turbo ran in Lenovo's own Quiet, Balanced and
  Performance modes, which let the APU boost well past the watts shown: "Silent 7 W" could draw 15 W, with spikes to
  20 W, on a Legion Go 2. Every level now runs in Lenovo's Custom mode with its watts as the limit and no boost above
  it, as on the ROG Ally; the Lenovo preset keeps the watts of Lenovo's modes (7, 15 and 20 W on the Legion Go 2).
  Your fan mode now applies at every level, and the power button shows purple (its colour can't be set directly).
  The check that says when the limit isn't holding now runs on the Legion Go line-up too, and plugged in as well as
  on battery wherever Windows reads the APU's power. Reported by Callum on Discord.

## 0.2.5 (2026-12-11)

- **Scarlett speaks Indonesian.** The rest of the interface is now translated into Indonesian. Contributed by
  [trubus155-bit](https://github.com/trubus155-bit).
- **Button prompts follow a PlayStation controller everywhere.** Some prompts, such as the search bar's, stayed as
  Xbox buttons with a DualSense in use, and some icons were missing or drawn wrong. Contributed by
  [ibanezbass](https://github.com/ibanezbass).
- **The update screen walks Legion Go owners through what is new.** After updating on a Legion Go, the update
  screen offers Scarlett control (or the helper update it needs), Lenovo or ASUS power levels, and Enhanced sleep,
  walking through its set-up up to the first power button press, then Hibernate with Adaptive suggested.
- **First-run setup catches up.** Setup's account page can now sign in to Xbox, for your Xbox friends and
  achievements, the same way as **Settings → Accounts**. Its emulated games page offers **Details from LaunchBox**,
  which downloads LaunchBox's games database once setup is done. On a Legion Go 2, the device page says Scarlett control
  is ready there. Setup's pages are now fully translated in Italian and Chinese.
- **The frame counter counts each frame once.** Some games check before every frame whether the screen would take
  it, and the counter counted that check as a frame of its own, showing up to twice the real frame rate. It now
  skips those checks, and the overlay updates four times a second instead of once, redrawing only when what it
  shows has changed. Contributed by [ibanezbass](https://github.com/ibanezbass), who also reported it.
- **Notifications at the top of the screen.** Scarlett's messages ("Added to Games", "Connected to …",
  "Couldn't …") no longer appear as a block of text in the middle of the screen. They use the card that Sleep when
  idle shows before the device sleeps, at the top centre, over a game or Scarlett. Errors are drawn red. Messages go
  sooner: 3 seconds for information and 5 for errors, a little longer when the text runs to a second line, and
  work in progress (with a spinner) stays only until its result shows.
- **Home shows the game's logo without its name first.** Home briefly showed games' names in plain text before
  their logos: above the row until the background had loaded, and on each tile until its art was drawn (with the
  square tiles, the art could also show a moment before its logo). The logo is now looked up at once, a tile's
  background and logo appear together, and a name only shows when there is no art or logo, or while it is still
  being downloaded. Reported by Callum on Discord.
- **Descriptions, screenshots and artwork from LaunchBox's games database.** Turn on **LaunchBox metadata** under
  **Settings → Library → Metadata**, then **Update LaunchBox database** to download it (a few hundred MB, once, then
  kept on the device as a compact index). Games no store describes, emulated games above all, then get LaunchBox's
  description and screenshots when their page opens, if LaunchBox has a game of exactly that name (on the emulated
  game's own system first). LaunchBox's games also appear in **Look up details**, and their boxes, banners,
  backgrounds and logos among the artwork choices. Contributed by [trubus155-bit](https://github.com/trubus155-bit).
- **A Global controller map, with In games and each game's own over it.** Settings → Controller's Outside games
  map is now the **Global** map: what it sets applies everywhere. While a game or app from your library is in
  front, the **In games** map changes only what it sets itself, and a game's or app's own map does the same over
  In games. A device button left unset follows the map before it (**Use Global** in the In games map, **Use In
  games** in a game's), and each map counts only its own changes. Your buttons do what they did before the
  update. The gamepad buttons, triggers, dead zones and vibration are set in the Global map or a game's own; the
  In games map shows them as Global has them, and outside games they stay as they are.
  - **Which map opens.** Settings → Controller, opened from Scarlett, starts on the Global map. Over a game or app,
    the Controller tab of the in-game menu and of Quick access offers its own map (by name), In games and Global.
    **Change map** (Y) still lists every map.
- **Legion Go: fan, charge limit and readings, experimental.** With Scarlett in control of performance, the Legion
  Go line-up gets a fan setting (Automatic or Full speed; the Legion Go S also gets Quiet, Balanced and Performance
  fan curves), a charge limit (80% or 100%), and the APU's temperature and fan speed in the overlay and Command
  Center. None of it has been tried on a device with Scarlett making the changes yet.
  - **A helper that stays running.** Scarlett talks to Lenovo's firmware through a small helper that the switch to
    Scarlett control installs in Program Files and Windows starts elevated. It now stays running while Scarlett
    does and answers on a pipe only you can open, so a change takes milliseconds instead of a few seconds. It
    takes a fixed list of requests and checks every value against your model's range. If your Legion Go was
    switched to Scarlett control by an older version, power limits keep working the old, slower way, and
    **Settings → Performance → Performance control** offers to choose Scarlett again, which updates the helper
    (one administrator prompt).
  - **Power limits follow the firmware's own tables**: Quiet, Balanced and Performance use the watts Lenovo's
    firmware states for its modes where it can be read (7, 15 and 20 W on the Legion Go 2), and limits are
    written in an order that never puts a lower limit above a higher one, then read back.
  - **Lenovo's mode button and sleep no longer undo your limit.** Changing the mode with Legion L + Y, or waking
    from sleep, puts Scarlett's limit and fan setting back at once instead of up to 15 seconds later.
  - Handing control back to Legion Space turns Full speed off, and Legion Space's settings menu
    (LegionSettingMenu), which kept running, is now closed with the rest.
  - **The power limit could get stuck under load** (at 7 W with a game running, changing it did nothing): the
    helper now runs at normal priority so a game can't starve it, stops getting a pile of readings queued behind
    it, and the limit you chose is written again as soon as it answers. Experimental.

  Based on [GoPilot](https://github.com/dlavia/GoPilot) by [dlavia](https://github.com/dlavia).
- **Legion Go: the power button light on or off, experimental.** **Settings → System → Power button light** turns
  the light around the power button off and on, as Legion Space's switch does; its colour still shows Lenovo's
  power mode. The switch shows what the light reads, and once you have used it Scarlett sets it again at start and
  after sleep if the light reads otherwise. It needs Scarlett control of performance and the helper this version
  installs: on a Legion Go switched to Scarlett control by an older version, choose Scarlett again under
  **Settings → Performance → Performance control** (one administrator prompt). Tried on a Legion Go 2 only.
- **Legion Go: power levels, experimental.** Silent, Performance and Turbo now use Lenovo's own Quiet, Balanced and
  Performance modes by default, at the watts the firmware states for them (7, 15 and 20 W on the Legion Go 2), so
  Lenovo's fan behaviour and the power button's colour follow (ASUS and changed levels show purple: the colour can't
  be set directly). **Settings → Performance → Power levels** switches to **ASUS**
  (13, 17 and 25 W, as on the ROG Ally), and each level can be set to its own watts under it; the preset then
  reads "(changed)", and **Reset** puts its values back. A level away from Lenovo's own value, Manual and other
  limits run in Lenovo's Custom mode, as before, and the fan setting only applies there. The in-game menu, Command
  Center and LT / RT use the levels' watts, and a profile set to a level follows it when the levels change.
- **Legion Go: Enhanced sleep, experimental.** Settings → Sleep now appears on the Legion Go, Go 2 and Go S, with
  everything under it: Enhanced sleep, download mode, Hibernate and its budget, the sleep animation and Sleep when
  idle. The power button is followed through Windows' power events, as on the ROG Ally and Ally X, after the same
  one-time administrator approval (already given if you switched to Scarlett control), and Scarlett takes it only
  after it has heard one press. On the Legion Go 2 the sleep screen's hint points at the power button on the left
  edge. With **Controller reconnect after sleep** set to **Gamepad only**, the controller's gamepad is switched off
  in Windows before a game is frozen for sleep and on again once it has resumed, as on the Ally; only the gamepad's
  own USB interface is switched, so Legion L and R, the back buttons and the touchpad stay on. Not tried on a
  device yet. Known risks: Legion Go units on BIOS N3CN40WW or older may have a power button / Modern Standby
  problem that the pulled N3CN42WW fixed, and some Legion Go 2 reviews report it not staying asleep.
- **Legion Go controller (experimental).** Settings → Controller and the Command Center lighting tiles now work on
  the Legion Go, Go 2 and Go S where the controller's protocol is known. Only the Legion Go 2's buttons are confirmed
  on a device so far: a Go 2 answered Scarlett's read-only checks, but its lights and vibration were not changed.
  - **Stick lighting**, with the same rows as on the Ally. The Legion Go 2's controller is a Windows Dynamic
    Lighting device, so by default its lights are set through Windows; **Set the lights → On the controller**
    turns Dynamic Lighting off and sends Lenovo's own lighting commands instead.
  - **Vibration strength** (Off, Low, Medium, High) on the Legion Go and Go 2, as a default and per game, under
    **Adjust vibration** below the controller picture. Scarlett writes nothing until you change it, and puts the
    controller's own strength back when you return to 100%.
  - **Legion L and Legion R on the Legion Go 2.** Its controller sends a different report from the original Legion
    Go's, which Scarlett didn't read, so the two buttons did nothing. Scarlett now reads both layouts, and each
    button was checked by pressing it on a Go 2.
  - **The back buttons can be mapped on the Legion Go and Go 2**: Y1 to Y3, M1 to M3 and the wheel's click, under
    **Back buttons** on the controller picture, in the Global, In games and per-game maps like Legion L and R. Each
    can run one of Scarlett's or Windows' actions, or send a keyboard key or combination, which is held down for as
    long as you hold the button, so a back button can be a held modifier in a game. They do nothing until set, and
    only while Scarlett is in control. A held key is let go when you let go of the button, and also when the
    controllers detach or stop reporting, the screen turns off, Scarlett loses control or closes, or the button's
    map changes. Not tried on a device yet.
  - **Y1, Y2, Y3, M2 and M3 can be controller buttons** on the Legion Go and Go 2: A, B, X, Y, the bumpers, the
    triggers, the D-pad, the stick clicks, View or Menu, chosen like any other value in the Global, In games and
    per-game maps (M1 and the wheel's click can't). This is set inside the controller with its own remap command,
    so it works in every game, and only while Scarlett is in control. Scarlett only ever changes back buttons it
    set: one you mapped in Legion Space stays as it is unless you give it a controller button in Scarlett, and
    handing control back to Legion Space clears the ones Scarlett set. Experimental: tried on a Legion Go 2 for Y1
    as A only.
  - **Legion L now opens Scarlett's menu** (Quick access over anything that isn't a game with the in-game menu)
    **and Legion R the Library**. A choice you made for either button in an earlier build stays with that button.
  - **Touchpad on or off** on the Legion Go and Go 2, under **Adjust vibration and touchpad** below the controller
    picture and on the Controller card of the in-game menu and Quick access. One setting for the device, the same
    in every game. Scarlett writes nothing until you switch it, then sends your choice again whenever the controller
    comes back (start, wake, reattach). Not tried on a device yet.
  - **Legion L and Legion R can be held**, on the whole Legion Go line-up: each has a **Hold** beside its press, in
    the Global, In games and per-game maps, which does nothing until you set it. Once a hold is set for a button in
    any map, its press runs when you let go within half a second, and holding it longer runs the hold instead; a
    button with no hold anywhere still acts the moment you press it. Not tried on a device yet.
  - **A back button can be the Secondary function button** on the Legion Go and Go 2, as a back paddle can on the
    Ally: choose **Secondary function** on its page under **Back buttons**. While you hold it, Legion L and R, the
    other back buttons and the gamepad buttons run their **secondary function** (an action, or a key or
    combination) instead of their press, the same in every game. The role button does nothing else, and is never
    sent as a controller button; choosing anything else for it, or resetting it in the Global or In games map,
    removes the role. On a Legion Go a gamepad button keeps its own press: the game still sees it beside the
    secondary function, since Scarlett runs that in software. Experimental, not tried on a device yet.
  - The developer button log (`dev-button-log`) now works on a Legion Go.
- **Edit Command Center with the Menu button.** On Quick access's Command Center tab, press Menu to arrange the
  tiles, and Menu again or B to finish; the board is saved as before. The Edit, Done and Reset rows under the board
  and the Add tile are gone. While you edit, a second panel opens beside the card with every tile that isn't on the
  board, drawn as it looks there and grouped under Performance, Display, Graphics, Overlay and System; only tiles
  that work on your device and where the card is open are listed. Press Right from the board's right-hand column to
  go into it, and A on a tile (or tap it) to add it to the end of the board. A tile you remove shows up there again,
  and **Reset to default** is the panel's last row.
- **Wi-Fi, Bluetooth and airplane mode without Windows' quick settings.** Xbox mode has no Game Bar quick settings,
  so Scarlett now has its own. Quick access's Command Center has Wi-Fi and Bluetooth tiles (on the board as it comes,
  where your device has the radio; a board you have edited keeps what it had, and the new tiles are under
  **Wi-Fi and Bluetooth** in the edit panel), plus Airplane mode and Windows Settings tiles to add.
  - **Wi-Fi** shows the network you are on. A opens a list: Wi-Fi on or off, then the networks nearby with their
    signal. A saved or open network joins straight away; one that needs a password opens Settings → Wi-Fi and Bluetooth →
    Wi-Fi, where you type it with the on-screen keyboard.
  - **Bluetooth** shows On, Off or the device connected. A lists Bluetooth on or off, your paired devices (the
    connected ones ticked) and **Pair a new device**.
  - **Airplane mode** turns Wi-Fi and Bluetooth off, and turning it off brings back the ones that were on.
    **Windows Settings** opens the Settings app over Scarlett; close it to come back.
  - **Settings → Wi-Fi and Bluetooth**, right after Home, has the same switches and the Wi-Fi networks page. Under
    the Bluetooth switch it lists your paired devices as Windows Settings does: each with an icon for what it is
    (controller, headphones, speaker, keyboard, mouse, phone, computer, pen) and whether it is connected, kept up to
    date while you look. A on a device offers **Re-pair**, which forgets it and pairs it again the moment it shows up in
    pairing mode (for a device that won't connect), and **Remove**. **Pair a new device** searches nearby and lists
    each device the moment it is found, with a searching line while it looks; the search stops after 30 seconds and
    **Search again** starts it over. The living-room Quick settings use the same Wi-Fi and Bluetooth pages, which now
    have their switch at the top and join saved networks without asking for the password again.
- **Network, battery and time at the top right while Quick access is open.** Beside a game or app, a small strip in
  the card's look shows how you are online (Wi-Fi with its signal, Ethernet, or offline), the battery with its
  charge (left out on a PC without one) and the time, at the top right of the game's screen. It comes and goes with
  the card, keeps up while it is open, and moves a performance overlay in that corner down out of its way. The
  card no longer has a clock and battery at its foot; over Home the top bar shows them.
- **Wi-Fi on Home's top bar.** Beside the battery, the Wi-Fi signal's bars (or Ethernet, or offline), kept up to date.
- **B that closes Quick access no longer reaches the game.** The game got its focus back while the button that
  closed the card (B, A on Resume, or the button that opens it) was still held, so it read that button too. The card
  still slides away at once, but the game gets the focus back only once the buttons are let go (or after a second).
- **Download mode can turn the screen off.** After a one-time set-up with one administrator approval, download mode
  switches the screen off completely while your downloads continue. Until now it showed a black screen at the lowest
  brightness, and it still does without the set-up. The set-up installs a virtual display driver (the open-source
  [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver)), which Scarlett keeps switched
  off except while download mode has the screen dark; your screen may flicker once while it runs. If you already use
  download mode, the update screen offers it (**Set up now** or **Not now**). It is also **Turn the screen off**
  under **Download mode** in Settings, with **Remove the screen-off set-up** beside it: remove it there before
  uninstalling Scarlett, which Windows can't clean up after.
- **A game's background looks the same on its page as on Home.** The game page, the loading screen and the Quick
  Resume screen stretched the background over the whole screen, which showed only its middle, zoomed in. It now sits
  across the top at the size Home shows it. On a 16:10 screen (Legion Go) Home's background also reaches as far down
  the screen as it does on 16:9, instead of ending higher up. Reported by ElOso on Discord.
- **Another controller can be player 1.** With an Xbox-compatible controller connected, many games only listened to
  the built-in controls, which Windows counts as player 1. Scarlett now switches the built-in controls off while
  another controller is connected, and back on when it disconnects or its battery runs out, so you are never left
  without controls. It is **Turn off built-in controls while another controller is connected** under **Other
  controllers**, on the page under the controller picture in **Settings → Controller** (on by default). While a
  controller is connected, the **Built-in controls** tile, which you can add to Command Center, turns them back on (or
  off) for that connection. On Home with a game frozen in Quick Resume, switching off waits until a game runs. On a
  Legion Go the switch is the one Enhanced sleep uses, so it needs Enhanced sleep on and **Controller reconnect after
  sleep** set to **Gamepad only**. Wired Xbox 360-style pads and USB receivers count (an 8BitDo 2.4 GHz adapter), but
  not the virtual pads tools like Handheld Companion make. A controller Windows sees only as a generic game controller
  (an 8BitDo paired over Bluetooth in its plain mode) leaves the built-in controls on, as most games and Scarlett can't
  use it, and Scarlett says how to connect it instead. A DualSense doesn't count as another controller yet. Suggested by
  King26 on Discord.

## 0.2.4 (2026-12-11)

- **Quick access, in place of Game Bar.** Over other apps, and over games with the in-game menu off, Command Center
  (or the button you set as the menu button) opens Scarlett's own card beside the game, which keeps running:
  **Game** (resume, suspend, close, and what else is open), **Command Center**, **Controller** and **System**. The
  same card opens over Home on Command Center or View, in place of the side menu, and over the desktop in desktop
  mode.
  - **Resume, Recent and Apps.** The Game tab lists the games and apps that are open or suspended, the four games
    you played last, and your apps in a row of their own. Apps show as their own icons, here and in Library → Apps.
  - **Command Center is a board of tiles you can edit.** Each setting is there once. Every tile comes in two sizes,
    half the card or the whole width; a wide Brightness or Volume tile has a slider, and the Power tile has the mode
    on top and the watt slider under it. **Edit** at the bottom moves tiles, changes their size, removes them and
    adds others (resolution, RSR sharpness, power draw, CPU boost, fan mode, charge limit, overlay position);
    **Reset to default** puts the board back.
  - **Desktop mode keeps Scarlett running in the background**, with no window, so the device buttons and Quick
    access still work on the desktop; the card offers **Back to Scarlett** and **Close Scarlett**.
  - Quick access opens over Settings without closing it, and Settings opened from the card beside a game goes back
    to the game when you leave it.
  - **Scarlett asks once whether Quick access should take Game Bar's place.** After this update, and in first-run
    setup, a page offers **Use Quick access** (recommended) or **Keep Game Bar**: with the first, buttons set to
    open Game Bar or the Command Center widget open Quick access instead. It is the **Open Quick access instead of
    Game Bar** switch in **Settings → In game**, no longer marked experimental, and off until you choose. The page
    shows on handhelds with device buttons.
  - A Quick access press no longer opens Game Bar when no window is in front at that moment (a game still coming
    back from Quick Resume): it looks once more shortly, and with the switch on nothing opens. Game Bar opened there
    kept the focus after it was closed, and every press after that flashed Quick access and opened Game Bar again.
    With Game Bar on screen the press closes it, and where its closed frame still holds the focus the menu opens
    over Home.
  - **A swipe in from the left edge of the screen opens Quick access**, where Windows opens Game Bar in Xbox mode,
    while **Open Quick access instead of Game Bar** is on; a swipe back to the left closes it. Scarlett turns
    Windows' own left edge swipe (**Settings → Bluetooth & devices → Touch**) off meanwhile, so only one of the two
    opens, and puts it back when the switch goes off or Scarlett closes. With the switch off the swipe is Windows'
    and opens Game Bar as before. On handhelds whose touch screen Scarlett can read; not yet on displays that are
    turned from the panel's own orientation.
- **Scarlett speaks Brazilian Portuguese.** The launcher is translated; choose it in Settings → System →
  Language, or it is used by itself when Windows is in Portuguese (Brazil). Translated by
  [hayahsc3](https://github.com/hayahsc3) in [#135](https://github.com/Eltarras/scarlett/pull/135).
- **Steam achievements in your language.** Their names and descriptions follow Scarlett's language when the game
  has them, and stay in English when it doesn't. By [hayahsc3](https://github.com/hayahsc3) in
  [#135](https://github.com/Eltarras/scarlett/pull/135).
- **A game or app closed outside Scarlett is no longer shown as open.** Scarlett checks that it is still there when
  it lists or starts it, and starting one that was gone no longer waits half a minute first.
- **The Xbox app's icon is white on green again** in Scarlett, as its tiles used to be.
- **Scarlett speaks Spanish.** Every string of the launcher is translated; choose it in Settings → System →
  Language, or it is used by itself when Windows is in Spanish. Translated by
  [Sergititob96](https://github.com/Sergititob96).
- **More of Scarlett is in Italian.** The first-run setup is now fully translated, along with some four hundred
  more strings across the launcher. Translated by [MontAle](https://github.com/MontAle).
- **An exact colour for the stick lights.** Settings → System → Stick lighting → Colour has a Custom option: red,
  green and blue from 0 to 255, with the rings on screen and the real ones following as you change them. Choosing
  Custom again opens it with the colour you last set, and the Command Center widget has a Custom choice that uses
  that colour too. A custom colour of black turns the rings off. Contributed by
  [MontAle](https://github.com/MontAle).
- **With desktop controls on, a press does one thing.** In File Explorer and some other apps a press of the D-pad
  moved the selection twice, A and B could act twice and the left stick scrolled and moved the selection at once:
  Windows turns the controller into key presses of its own, and those arrived on top of what desktop controls sent.
  Scarlett now holds Windows' controller keys back for the window desktop controls are on for, so only your Desktop
  map applies there. Where desktop controls step aside (Game Bar, Start, games, Scarlett itself, or an app you
  turned them off in) the controller works as before. Desktop controls now also step aside while Game Bar is open
  over an app: until now the pointer and keys kept going to the app behind it. Reported by Oye.5ive on Discord.
- **Scarlett no longer closes by itself shortly after starting, now and then.** With a Steam account linked,
  Scarlett reads Steam's sign-in from a hidden browser at start and every six hours. It closed that browser at a
  moment the browser was still using it, which ended Scarlett about once in twenty times; Windows then started it
  again. The browser is now closed a moment later.
- **Each game keeps its own frame rate limit.** The frame rate limit in the in-game menu was one setting for the
  whole device, so a limit set in one game carried over to every other game and outside games. It now follows
  **Game profile** like the power limit: with Game profile on, the limit you set is kept for that game and comes back
  when the game does; with it off, and in the menu over Home, you are setting the default for everything else. The
  Command Center widget's FPS limit tile does the same. The row sits with the power limits now, under Game profile.
  A limit set in AMD's own software is left alone until you choose one in Scarlett. Reported by C on Discord.
- **Epic games show up again after moving to the new Epic Games Launcher.** The new launcher, the one Fortnite now
  asks for, removes the old one and the list of installed games Scarlett read from it, so every Epic game left the
  Library and the Store offered to install games that were already there. Scarlett now also reads the new launcher's
  own list, and notices when it installs or removes a game. A game the launcher is still downloading or updating
  appears once that is done, as before. Reported by huuuman on Discord.
- **The Library no longer opens empty.** Opened a little while after Scarlett started, the Library could show no
  games at all, or only a few, until you changed its section or left the tab and came back. Scarlett lays the
  tabs out ahead of time so that the first switch is quick, and the Library's grid made no tiles while it was
  hidden. It now does, and a grid that comes back without its tiles makes them at once.
- **Covers no longer wait on each other.** Owned Epic games you haven't installed came without a cover, so each
  was searched for by name on every start, and every other cover on screen waited behind those searches. They now
  get Epic's own cover, covers already downloaded wait for nothing, a name that finds nothing is remembered for
  three days rather than searched for again, and the Store's and Game Pass's "View all" tiles no longer search
  for a cover.
- **Epic sign-in no longer offers a choice that cannot work.** "Use the Epic Games Launcher" takes over the sign-in
  the old launcher remembered. The new Epic Games Launcher has none to take over, so in the first-run setup and in
  Settings that choice always ended in "No Epic Games Launcher sign-in found". It is now only offered when there is
  such a sign-in on the device; otherwise signing in on Epic's website, inside Scarlett, comes first.
- **PlayStation controllers.** A DualSense or DualSense Edge — over USB or Bluetooth — now works with Scarlett.
  It drives the interface like any other controller (Cross is A, Circle is B, Square is X, Triangle is Y, L1 and
  R1 the bumpers, Create and Options stand in for View and Menu, the D-pad and sticks navigate), on every device
  profile. On a living-room PC a tap of the **PS button** opens the in-game menu or the menu over Home, the same
  as a tap of the Xbox button, and **Create + Options** stands in for View + Menu; Windows takes no shortcut of
  its own on the PS button, so nothing is given back when Scarlett closes. Windows delivers a DualSense's input
  to no app — it is not an Xbox controller and Windows does not list it — so Scarlett reads the pad's own HID
  reports directly, whether Scarlett is in front or a game is. The prompts on screen show the pad's own buttons
  (the cross, circle, square and triangle, L1 and R1) and follow whichever pad was touched last. Button remapping
  and desktop controls still read Xbox-compatible pads only. Contributed by
  [ibanezbass](https://github.com/ibanezbass).

## 0.2.3 (2026-12-09)

- **The tabs at the top are icons, and switching between them is much quicker.** Home, Library, Store and Friends are
  now icons, and Game Pass is its name in two lines of small capitals, with a dot under the current one that glides
  to the next, like the tabs of the in-game menu.
  Switching tabs stuttered and answered late on a handheld at low power: the tab you came back to was drawn again
  from nothing, and Windows went through the whole tab to switch its touch input. A tab now stays drawn while another
  is up, so the frame after a press takes a tenth of what it did. The tabs are also laid out in the background a
  few seconds after Scarlett starts, so the first time you open the Library is as quick as any other, and Friends is
  no longer built again every time the clock's minute changes. The tab sound plays the moment you press.
- **The cursor keeps up when you scroll Home with a finger.** Dragging the Home row on the touchscreen moved the
  tiles with your finger, but the cursor around the selected game trailed far behind and only caught up once the row
  stopped. It now moves with the row, like the tile it belongs to.
- **Apps you add show their icon, and it is larger.** An app added to the Library from the list of installed
  programs had an empty tile: Windows refused Scarlett the shortcut's icon. A Store app had its icon, but tiny, in the
  middle of the tile. Scarlett now takes both the way the Start menu does and draws the icon larger. Tiles drawn by an
  older version are drawn again the first time this one starts. Reported by Oye.5ive on Discord.
- **Apps from your Steam library have a picture, and any app's artwork can be changed.** Software you own on Steam,
  like Lossless Scaling, showed as a blank tile: Scarlett only knew how to draw a tile from a program or a Store app,
  and a Steam entry is neither. It now gets the art Steam shows for it, or its own icon when Steam has none. Options
  (≡) on an app also has **Change artwork** and **Refresh artwork** now, as games do. Reported by
  [kyleconrad](https://github.com/kyleconrad) in [#100](https://github.com/Eltarras/scarlett/issues/100).
- **The Store and Game Pass shelves list games only.** DLC, expansions, season passes, soundtracks, artbooks and demos
  no longer fill the shelves, the featured block or View all. Search still finds them. Steam's store says what each
  of its apps is, Epic and the Microsoft Store mark their add-ons, and a deal from another store goes by its title.
- **Scrolling up to the featured block is smooth.** On the Store and Game Pass, moving up from the first shelf to the
  big featured game at the top now scrolls there like every other move between shelves, instead of jumping.
- **Moving along the Home row is smoother at low power.** Growing and sliding the row's tiles used to go through a
  full layout pass on every frame, and each press left more work for the frame after it. The row now moves without
  that pass and a press only redraws what changed, and it looks the same. On a ROG Xbox Ally at 7 W, the share of
  frames that arrive late while a direction is held fell from about 4% to about 1.5%. The Store and Game Pass shelves
  also do less work while they load and scroll.
- **Y on a search bar keeps the touch keyboard up.** On the Library, Game Pass and Store, the keyboard came up and
  closed again a moment later, so searching only worked by tapping the box. On the device's own screen Scarlett now
  leaves the keyboard Windows showed alone. Docked, it still opens the keyboard when Windows doesn't, and now also
  listens to Windows saying the keyboard is up before it does.
- **Legion Go: Legion L and Legion R should now work** (experimental, untested on Legion hardware). Scarlett looked
  for the buttons one byte too early in the controller's reports on the Legion Go and Go 2, and read the wrong byte
  on the Legion Go S, so the buttons most likely did nothing. The layouts now follow open-source projects' documented
  protocols.
- **Legion Go: power limits follow what the firmware allows on battery and plugged in** (experimental, untested on
  Legion hardware). Scarlett reads the firmware's own range again whenever the charger is plugged in or out, and
  never writes outside it. Performance on the original Legion Go is now 20 W, as in Lenovo's own Performance mode.
- **A diagnostics script for Legion Go owners.** `scripts/legion-diagnostics.ps1` only reads: it collects the device's
  firmware, sleep and controller details and a short button capture into one text file to attach to the
  [call for Legion Go testers](https://github.com/Eltarras/scarlett/issues/11). See CONTRIBUTING.md.
- **Going back to the game from the in-game menu is smooth again.** Since 0.2.2, closing the menu in many games
  took the game from windowed back to full screen, which was slow and juddery. The fix for games in exclusive full
  screen (0.2.2) also caught games that only look that way to Windows and show the overlay fine. Only games that
  really hold the screen to themselves now get the menu in Scarlett's window; the rest get the overlay again.
  Reported by Callum on Discord.
- **Back paddle mapping on the original ROG Ally.** The paddles can now be set in Settings → Controller on the
  original ROG Ally too, to a controller button, a key or Secondary function, with a map per game, as on the ROG Ally
  X and the Xbox Allys. They start as D-pad left / right, like Armoury Crate's default: if you set them in Armoury
  Crate before, set them again in Scarlett.
- **Change the program of a game or app you added.** Options (≡) on a game or app added by hand has a new **Change
  program** row: pick another program, shortcut or installed app and the entry starts that instead. It stays the same
  entry, so its name, artwork, play time, launch options and power limits are kept. Suggested by C on Discord.
- **Brightness on the first tab of the menu over Home.** The menu that opens over Home starts on System, which now
  begins with a **Screen** card holding the brightness slider, above Volume. It is still under Performance → Screen
  too. Suggested by Oye.5ive on Discord.
- **Fixed the D-pad and A acting twice in Task View.** Desktop controls stayed on in Task View and Alt + Tab, which
  read the controller themselves, so a D-pad press also typed an arrow key and A also clicked. They now turn off
  there and come back with the window you pick. Reported by Oye.5ive on Discord.
- **The in-game menu opens faster, over the game as it was when it stopped.** The menu used to copy the game's
  picture when you pressed the button and freeze the game a moment later, so the blurred background was a split
  second older than the game behind it and seemed to jump back. The game is now frozen first and copied after, so
  the background is the exact frame it stopped on. The menu also shows as soon as it is ready, without the short
  wait it had before, and fades in quicker. Going back, the game starts again while the menu fades out, once you
  have let go of the button, so the menu dissolves into a game that is already moving and not into a still picture
  that then jumps ahead.
- **Changing a game's artwork keeps your place in the Library.** After picking new art, renaming a game or refreshing
  its artwork, the Library jumped back to the first tile at the top of the page. The cursor now stays on the same game.
  Reported by [kyleconrad](https://github.com/kyleconrad) in [#89](https://github.com/Eltarras/scarlett/issues/89).
- **A game's own launcher comes up while it starts.** The Witcher 3 opens CD Projekt Red's launcher before the
  game, but Scarlett kept it hidden behind the loading screen and pulled focus back when you switched to it. A
  launcher in the game's folder now gets the same treatment as a store launcher: after a few seconds the loading
  screen says it may need you, and Y shows it. Reported by Callum on Discord.
- **A launcher's question during a launch can be answered.** Pressing Y on the loading screen to show a launcher
  window (a Steam cloud save conflict, an Epic save sync, an offline prompt) often put the loading screen back a
  second later, so the launch sat waiting on a question you couldn't reach. The loading screen now stays away until
  the window has really been in front, switching to that window yourself counts as pressing Y, and the window offered
  is the newest one the launcher opened and not its main window. Contributed by
  [f3zz3h](https://github.com/f3zz3h) in [#92](https://github.com/Eltarras/scarlett/pull/92).
- **Descriptions, screenshots and trailers for games that aren't from Steam.** A game from Epic, GOG or Xbox, or one
  you added yourself, now gets the same About text and media on its page as a Steam game. Scarlett finds the game by
  its exact name on Steam, and uses the Xbox or GOG store's own page when it isn't there. If it finds nothing or the
  wrong game, Options (≡) → **Game details** → **Look up details** lets you search and pick the right one, and
  **Write your own description** shows your text instead. Details are kept on the device, so a game's page fills in
  at once and works offline. Emulated games are not matched automatically; look them up by hand. Suggested by C on
  Discord.

## 0.2.2 (2026-12-08)

- **The Command Center opens straight away and fits in Game Bar.** It shows your last settings the moment it opens
  and has fresh ones within half a second, instead of "Connecting…" for a few seconds, and nothing pops in or moves
  while it loads. It now matches Game Bar's own title bar colour. Power leads as one tile: LT / RT change the mode and
  the watts slider sits right in it (hold A, then Left / Right), so power is set in one place. Below it are two-column
  tiles for Brightness and Volume (hold A to slide), Overlay, RSR, FSR 4.1, AFMF, FPS limit, Game profile and Desktop
  controls, and **More settings** holds resolution, refresh rate, fan, CPU boost, Lossless Scaling, stick lighting,
  charge limit and the tools.
- **FSR 4.1 (AMD drivers with FSR 4, such as the ROG Xbox Ally X preview driver).** A new switch in the Command
  Center, the in-game menu and Settings → Graphics upgrades games made with FSR 3.1 or newer to FSR 4.1. Turn on FSR
  in the game's own settings too.
- **"FSR" is now called RSR.** The switch was always Radeon Super Resolution, the driver's upscaler for any full-screen
  game, which AMD calls RSR. Only the name changed.
- **Games no longer crash or lose the controller when they resume after sleep.** Haste and Hollow Knight: Silksong
  could crash a few seconds after waking: the controller dropped at sleep and came back at wake while the game was
  frozen, and the game got those changes all at once right after it was unfrozen. Scarlett now disconnects the
  controller just before it freezes the game for sleep, and connects it again once the game has resumed, so the game
  sees both while it runs. That reconnect is also what Steam Input needs to work in the game again.
- **Controller reconnect after sleep (Settings → Quick Resume, ROG Ally).** **Whole controller** switches the
  controller off and on, which needs nothing set up but can make it connect twice. **Gamepad only** disconnects just
  the gamepad in Windows, so your mapping and lights stay and it connects once; it asks for admin approval once.
- **Quick Resume reconnects the controller only for Steam games, and only when needed.** If Steam already found the
  controller again after the game was unfrozen, nothing is reset. Otherwise Scarlett reconnects it once, and once
  more only if Steam gave it to another app. Xbox and other games are left alone.
- **Quick Resume fixes.**
  - Old games closed to make room for a new one now get time to save first, and the new game doesn't start if you
    back out meanwhile. A game that doesn't close in time goes back into Quick Resume instead of being lost.
  - Two games on the same emulator no longer take each other's frozen process.
  - When Windows doesn't let Scarlett force close a suspended game, Scarlett says so, and the game stays in Quick
    Resume.
  - When the part of a game that holds its window can't be frozen, the rest is unfrozen again rather than left
    half-frozen.
  - Resuming waits properly for a game to answer again before bringing its window to the front.
- **Xbox achievements and Xbox friends.** Sign in to Xbox in **Settings → Xbox account** (a code to enter at
  microsoft.com/link, or scan the QR code with your phone) and your Xbox games show their achievements beside Steam's
  and Epic's: on Home, on the **Achievements** page, with progress and pictures. While an Xbox game runs Scarlett checks
  for new unlocks every minute. Xbox Game Bar shows its own unlock notification, so Scarlett's pop-up only shows for
  Xbox games when **Achievement pop-ups** is set to Always. The same sign-in fills the **Friends** page with your Xbox
  friends and what they're playing. This sign-in isn't approved by Microsoft and may stop working; Xbox games still
  use the Xbox app's account.
- **Sleep when idle.** Enhanced sleep can now put the device to sleep by itself after a while without input, with
  separate times on battery and plugged in (Off, 5, 10, 15 or 30 min, or 1 h; 10 min on battery and 30 min plugged in
  to start with), in **Settings → Enhanced sleep**. Before it sleeps, a notice counts down 30 seconds over Scarlett or
  the game, and any button, stick, touch or key keeps the device awake. It is Scarlett's own sleep: games are frozen
  with Quick Resume, download mode starts when downloads are running, and the Hibernate setting applies. A video or
  stream that asks Windows to keep the screen on keeps the device awake; in a game only input counts. Windows' own
  screen-off and sleep timers are left as they are, and the setting says when one of them comes first.
- **A sleep keeps its plan until you use the device.** After a sleep Scarlett started, a wake nobody asked for, such
  as plugging in the charger, no longer ends it: the game stays frozen until a button is pressed, and when Windows
  sleeps the device again the Hibernate setting's timeout still applies. A sleep that began on battery now keeps its
  hibernate timeout after the charger goes in.
- Fixed the power button sometimes sleeping the device twice after Scarlett had once been slow to answer a press.
- Fixed a way the power button could stop working on the ROG Ally and Ally X: a press Scarlett can't read now gives
  the button back to Windows instead of being dropped.
- Fixed turning Enhanced sleep off right after Scarlett started leaving the power button with the background helper.
- Fixed a game frozen for sleep that could put the device back to sleep when it was resumed.
- Fixed a rare mix-up in Quick Resume when several games were frozen for sleep at once.
- Fixed a sleep that couldn't start leaving its short hibernate timeout in the power plans.
- Fixed the Hibernate setting's backup of Windows' own timeouts: a power plan copied while Scarlett runs, or one that
  can't be read for a moment, now gets its own timeout back when Scarlett closes.
- **A new look, in your colors.** Scarlett now uses the same colors as Windows, Game Bar and the Xbox full screen
  experience: neutral greys instead of slightly green ones. Choose the **accent color** (what's on, running or chosen)
  and the **highlight color** (the ring around whatever the controller is on) on the first page after this update, or
  any time in **Settings → System → Colors**. The accent follows the color picked in Windows unless you choose one of
  Scarlett's: Scarlett green, Xbox green, blue, teal, purple, pink, red or orange. The highlight is white, the accent,
  or one of the same colors. Both change at once everywhere, including the sleep screen, and the Command Center widget
  in Game Bar takes the highlight. The performance overlay now uses Windows 11's Segoe UI Variable font.
- **One set of design tokens, the groundwork for themes.** Scarlett's colours, text sizes, corners and animation
  speeds now come from one place instead of being set screen by screen. Near-identical values were merged, so a few
  corners and text sizes move by a pixel or two, onboarding's white is a touch softer, and the window behind
  Scarlett while it starts is now the same dark as Home.
- **Desktop controls in a game.** A game can use desktop controls instead of its own controls, so a browser added
  to the Games tab can be frozen and switched to with Quick Resume like any game and still be driven with the
  controller. Turn it on with **Desktop controls in this game** in the game's options or below its map in
  **Settings → Controller**, or from the Command Center widget or the desktop controls hold shortcut while it is in
  front; games stay off by default, and the ones turned on are listed in **Settings → Desktop controls**. Scarlett
  doesn't press Esc to pause such a game when its menu opens, since in a browser Esc leaves full screen. Freezing
  Chrome freezes every Chrome window, not just one tab. Suggested by C on Discord.
- **The in-game menu shows over games in exclusive full screen.** In a game running in exclusive full screen (such
  as Batman: Arkham Knight), pressing the menu button froze the picture and the menu never appeared, though it
  still took presses. Scarlett now notices exclusive full screen and opens the menu in its own window instead,
  which brings the game out of exclusive full screen while the menu is up. Reported by fool on Discord.
- **The touch keyboard comes up when docked.** Pressing Y (or A) on a search bar while docked with an external
  controller focused the box but left the keyboard closed: Windows agreed to show it and then didn't. Scarlett now
  checks a moment later and opens the keyboard itself when it isn't there. Reported by JuJoAr on Discord.
- **Updates clean up after themselves.** Each update from inside Scarlett left its downloaded setup file (about
  110 MB) behind, so Scarlett grew with every update. Scarlett now deletes those files when it starts, including the
  ones earlier updates left. Reported by C on Discord.
- Fixed the charge limit staying at a limit set in Armoury Crate. The device can't tell Scarlett its limit, so
  until you set one in Scarlett, **Settings → Performance → Charge limit** shows 100%, and choosing 100% there
  changed nothing because it was already shown as current. Choosing an option now always sends it to the device.
  Reported by OFgeo on Discord.
- Fixed switching performance control to Scarlett on the ROG Ally and Ally X (the models without an Xbox button):
  Scarlett asked you to approve the Windows prompt, but none came. Since 0.2.1 the switch also sets up the frame
  counter and Enhanced sleep, and on these models that made the admin command too long for Windows to start.
  Scarlett now sends it compressed, and the frame counter's setup the same way. Reported by Reba on Discord.

## 0.2.1 (2026-12-07)

- **Achievements for Steam and Epic games.** Library has an **Achievements** page: the games you've unlocked
  achievements in, the latest first, with how far along each is, and a **Recent unlocks** list across them. A game's
  achievement list now shows each achievement's picture, and progress on locked ones where Steam keeps it; hidden
  achievements keep their name and picture to themselves until unlocked. Scarlett keeps its own record of unlocks
  per store account, so the page shows without asking the store. While a game runs Scarlett notices new unlocks as
  they happen (from Steam's stats file at once, from Epic every minute). Suggested by [u/surdas13b](https://www.reddit.com/user/surdas13b) on Reddit.
- **Achievement pop-ups over games.** When you unlock an achievement Scarlett can show its own pop-up over the game.
  By default it only does where the store shows none (Epic games started without the Epic launcher), or set it to
  Always or Off in **Settings → Home → Achievement pop-ups**. Pick from four styles (Capsule, Card, Chip and Tile) and
  six positions; bottom centre is the default. Several unlocks at once queue up, with a count of those waiting.
- **Desktop controls: the controller as mouse and keyboard outside games.** In apps that aren't games (a browser,
  File Explorer, the Windows desktop) the right stick moves the pointer, the left stick scrolls, the triggers click,
  A is Enter, B is Escape, X opens the touch keyboard, the bumpers go back and forward and the D-pad is the arrow
  keys. Desktop controls switch on by themselves outside games and off in games, in Scarlett and in apps that take
  the controller themselves. Holding Menu shows the layout, and each app can be turned on or off from there, from
  the Command Center widget, or with a hold shortcut. Every button can be changed on the new **Desktop map**, and
  speeds, stick modes and the per-app lists are in **Settings → Desktop controls**. Suggested by C on Discord and
  [u/Eminenze2](https://www.reddit.com/user/Eminenze2) on Reddit.
- **Aim assist for desktop controls (experimental, off by default).** A strength slider in **Settings → Desktop
  controls** makes small things easier to hit: the pointer slows over things you can click, leans toward the one it
  is heading for, and when the stick comes to rest just short of or just past one, glides into it. Things packed
  close together each have a capture zone around their border, and the one you were heading for wins; the pointer
  is never pulled back into something it was leaving, only slowed a little on the way out (a quick overshoot that
  stops right after still settles back in), and things that overlap (a list row and the button in it) count as
  one. An outline can show what a click would land on.
- **Key combinations are easier to build.** On the on-screen keyboard for a button's keyboard key, **A** on Ctrl,
  Shift, Alt or Win now holds that key instead of picking it, and **A** on any other key saves it with everything
  held, so Ctrl + Shift + I is three presses of **A**. A strip beside the tabs shows the combination as you build
  it, and the hints say what **A** will do. To send a modifier by itself, such as Left Shift, hold it and press
  **X**. The **More keys** tab has its own Ctrl, Shift, Alt and Win, and the keys can be tapped. Suggested by
  TigerBeanst on Discord.
- **Settings has a Storage page.** It shows how much space is free on the internal SSD and on the microSD card (or
  any other drive), with how much of each drive your games take, and lists your installed Steam, Xbox, Epic and GOG
  games by size, by when you last played them (the ones you haven't played for longest first) or by name. Pick a
  game and press A to uninstall it, right there with the controller. When a download fails because the drive is
  full, press Y on it in **Library → Downloads**, or tap **Free up space**, to go straight to Storage with the
  biggest games first. Suggested and prototyped by Ziryaj on Discord.
- **The frame counter turns on right after the administrator approval.** No sign-out or restart any more: Scarlett
  now reads Windows' graphics events itself, and the one-time approval lets your account read them at once. Scarlett
  no longer bundles Intel's PresentMon. If an earlier setup is still waiting for you to sign out, **Set up frame
  counter** in **Settings → Overlay** and on the in-game menu's **Performance overlay** card finishes it now. The
  counter also follows the game in front, rather than whichever app draws the most frames. Frame counter trouble
  reported by C and fool on Discord and [u/d4rk_m4n](https://www.reddit.com/user/d4rk_m4n) on Reddit.
- With Lossless Scaling's frame generation on, the overlay shows the game's frame rate and the one on screen as
  **60/120** instead of **60 → 120**.
- **The device buttons are now part of the button map in Settings → Controller.** The two extra front buttons
  (Armoury Crate and Library on the ROG Xbox Ally models, Command Center and Armoury Crate on the ROG Ally and Ally
  X, Legion L and Legion R on the Legion Go) each have a label under the back paddles, and **Settings → In game →
  Button shortcuts** is gone. Each button has a **Press** and a **Hold**, and each can do nothing, open the in-game
  menu, the Command Center widget or Scarlett's Library, run a Windows action (Task View, Game Bar, Screenshot,
  Record what happened, On-screen keyboard, Task Manager), or type a keyboard key or combination.
- **The device buttons can do different things in and outside games.** There are two base maps: **In games**, used
  while a game or app from your library is in front, and **Outside games**, used at Scarlett's home, on the desktop
  and everywhere else. A game or an app can also have its own map, which overrides the In games map for the slots
  it sets. By default, Command Center opens Scarlett's menu at Home and over games, with the Command Center
  widget as a fallback. Holding it opens Game Bar. Library opens Scarlett's Library, and Task View on a hold. Shortcuts you had already
  set under Button shortcuts are kept: they applied everywhere, so they are now in both base maps.
- **The device buttons have a secondary function**, like the other buttons: while a back paddle set to Secondary
  function is held, a press runs the secondary function instead. It is the same in and outside games, and it needs
  a controller Scarlett can remap (ROG Ally X, ROG Xbox Ally, ROG Xbox Ally X).
- The map that Settings → Controller called **Default map** is now **In games**, which is where it has always
  applied. In the new Outside games map and in an app's map only the device buttons can be changed: outside games
  the other buttons are themselves, as before.
- On the Legion Go the Legion buttons have a press only for now, no hold or secondary function. On the ROG Ally and
  Ally X, holding Command Center is still the device's own Ctrl+Alt+Del and can't be changed.
- **The Command Center button opens Scarlett's menu in Scarlett too.** Until now it only opened the menu over a
  game, and in Scarlett it opened the Command Center widget in Game Bar. Now it opens the same menu over Home as a
  sidebar on the left, with Home still in view beside it, and so do the View button and the power button at the
  top of Home, in place of the System panel. Its System tab has the panel's Sleep, Restart, Shut down and Switch to
  desktop mode, each asking first where it should, and Scarlett's Settings; over a game they are there too. Over
  Home the menu shows only the tabs that apply outside games (Performance, Controller and System), and the
  Performance tab sets the default power limits, on battery and plugged in, rather than a game's. On the Legion Go,
  Legion R does the same. Suggested by Oye.5ive on Discord.
- **A new look for the in-game menu, with a choice of two layouts.** The tabs are Game, Performance, Controller
  and System, with power at the far end; the Display tab's screen and graphics settings are now on Performance.
  Along the top bar the tabs are icons, and a marker glides to the current one, as in the menu over Home. The Game
  tab leads with a wide Resume button, with Home, Suspend and Close game as tiles under it; the More button is gone.
  Beside them are quick tiles for brightness, volume, the performance overlay, FSR and AFMF, led by a wide power
  tile showing the mode, its watts and where it sits among Silent, Performance, Turbo and Manual (LT and RT
  change it while the Game tab is open; the menu no longer offers Windows). A switches a toggle, or takes hold of a slider so
  Left and Right adjust it until A or B lets go. On the other tabs each section is a card, in up to
  three columns that page sideways when they don't all fit: switches for settings that are on or off, a row of
  buttons for a short list of choices, sliders that A takes hold of, dropdowns for longer lists, action buttons, and
  tiles for sleep, restart and shut down. The focused setting's description shows along the bottom, and the power
  draw shows on the power card. **Settings → System → Menu layout**, or the menu's own System tab, switches between
  the top bar and a side rail with the tabs down the left edge.
- **The in-game menu is easier to read over bright games.** The game behind it is now blurred and evenly darkened,
  from a sharper copy of the screen taken as the menu opens, and the menu's cards, tiles, top bar, description and
  button hints sit on dark panels of their own, so their text reads whatever the game shows while the game stays
  in view around them.
- **FSR and frame generation in the menu's Performance tab.** The AMD card no longer says "Coming soon": it switches
  FSR (Radeon Super Resolution) and its sharpness, and AMD Fluid Motion Frames, as Settings and the Command Center
  widget already could. Rows the graphics driver doesn't offer are left out.
- **Keyboard keys and secondary functions on controller buttons now work.** Scarlett read the buttons through
  XInput, which gave it nothing on the devices tested, in games and on Home alike, so a button's keyboard key or a
  secondary function never fired. It now also reads the controller the way the in-game menu and gyro aim do, which
  works whatever is in front. When another app (G-Helper, Handheld Companion) is in control of the controller, the
  Controller map now says that secondary functions can't work while it runs. Reported by TigerBeanst on Discord.
- **Enhanced sleep no longer leaves the power button dead on the ROG Ally and Ally X.** On these models, the ones without an Xbox button, Enhanced
  sleep in 0.2.0 left the power button doing nothing. Fixed: Scarlett now only takes over the power button once it
  has confirmed it can follow it, on every device, and until then the button sleeps the normal Windows way. Reported
  by C and SpaceAgeSanta on Discord, and confirmed by mirotaro.
- **On the ROG Ally and Ally X, Enhanced sleep needs one administrator approval.** Scarlett can only follow these
  models' power button through Windows' power events, so it asks once: **Set up Enhanced sleep**, under Enhanced
  sleep in Settings, and the **Enhanced sleep compatibility update** page after this update offer it, and turning
  Enhanced sleep on asks right away. Turning it on from that page then asks for a sleep animation and the Hibernate
  setting, if you didn't have Enhanced sleep on before. The
  approval lets accounts in Windows' Performance Log Users group read Windows' power events, and adds your account
  to that group; it is the same approval the frame counter needs, so one approval sets up both, and it is included
  when Scarlett takes device control. Sign out and back in, or restart, to finish. The first power button press
  after that still sleeps the normal Windows way; after that sleep or wake, Enhanced sleep takes over.
- **The frame counter can be set up from Scarlett.** The in-game frame counter needs a one-time administrator
  approval, and until now only the Command Center widget offered it, so if the widget didn't open there was no way to
  set it up. **Set up frame counter** is now in **Settings → Overlay** and on the in-game menu's **Performance
  overlay** card while it is needed. The setup now checks that it worked and says so when it didn't, or when the
  admin prompt was declined, instead of always reporting success; it covers your own account even when the prompt is
  approved with another administrator's password. If an earlier setup never took, Scarlett offers it again.
  Reported by C on Discord.
- Holding **Command Center** on the ROG Ally and Ally X, which have no Xbox button, is the device's own Ctrl+Alt+Del
  and can't be remapped. 0.2.0 said that holding it opens Game Bar while Scarlett controls performance; it doesn't,
  so Scarlett no longer offers a hold for that button. The device buttons in **Settings → Controller** and the setup
  screens say so, and the button's press can still be set to anything. Reported by SpaceAgeSanta on Discord.
- Fixed a **Command Center** press not opening Scarlett's widget, most often outside a game. The press asked Game
  Bar for the widget, and Game Bar started it without coming on screen, so nothing appeared until Game Bar was opened
  some other way. A press now opens Game Bar itself, on Scarlett's widget, and pressing again closes it, the way a
  second press closes the in-game menu. Reported by C on Discord.
- Pressing **Command Center** when Scarlett's widget doesn't open no longer does nothing: Scarlett notices after a
  few seconds and opens Scarlett's menu instead, unless Game Bar or a game is in front, and its log says whether the
  widget opened, whether it is installed and what is in Game Bar's device slot. Reported by C and Reba on Discord.
- Fixed **Command Center** opening Armoury Crate's widget instead of Scarlett's. Scarlett was meant to notice when
  Armoury Crate's widget is back in Game Bar's device slot and offer to switch it off again, but the check for its
  own widget never passed on current Windows 11, so it never did. It does now, and when Scarlett's widget isn't
  installed at all the button opens Scarlett's menu straight away. Reported by Reba on Discord.
- Fixed Scarlett's widget not taking Game Bar's device slot when the admin prompt for switching performance control
  was approved with a different administrator account.
- The screen after an update now only asks about what is new in it: here the Enhanced sleep compatibility update on
  the ROG Ally and Ally X, and how achievement pop-ups should look. The Discord invitation at its end has a **Don't
  ask again** button, on the setup screens too.
- **Scarlett speaks Italian and Indonesian.** Italian translated by MontAle, Indonesian by trubus155-bit.

## 0.2.0 (2026-12-06)

- **Featured games in Store and Game Pass.** The Store highlights a top seller with prices side by side, plus free
  games, new releases and deals. Game Pass highlights a game to try, shows what's leaving and coming soon, and
  gives its most popular games a ranked row of covers. Larger cards make both tabs easier to browse. Open a
  game from a full list and press **B** to return to the same selection and scroll position.
- **Colour behind your games.** Store and Game Pass sit on a soft, blurred wash of the focused game's artwork
  that changes as you move, and each game's card glows in the colours of its art, brightest under the one you're
  on. Covers in the Library and in full lists glow the same way.
- **Enhanced sleep on the ROG Ally.** Turn on **Settings → Quick Resume → Enhanced sleep** (the **Sleep** tile in the
  tile layout) and the power button goes through Scarlett: it suspends your games, shows "Going to sleep", then
  sleeps the device. Games are suspended while **Settings → Quick Resume → Suspend when switching games** is on, as
  it is by default. Scarlett changes the Windows power button setting while it runs and puts it back when it closes;
  if Scarlett stops answering, the button still puts the device to sleep. Off by default.
- **Download mode.** With Enhanced sleep on, pressing the power button while downloads are running can keep them
  going with the screen off instead of sleeping. Scarlett shows the download queue for a few seconds, then turns the
  screen and the controls off and holds the device at 7 W until the downloads finish, and then sleeps. Press the
  power button again to come back, or press it while the queue is showing to pause the downloads and sleep right
  away; **B** cancels. **Download mode**, under Enhanced sleep, is **On** (the default), **Only on charger**, checked
  when you press the button, or **Off**. When download mode doesn't apply, the downloads are paused for the sleep and
  carry on when the device wakes.
- **Hibernate (experimental).** **Hibernate**, under Enhanced sleep, lets the device hibernate when it goes to
  sleep: everything in memory is saved to the drive and all power is cut. Suspended games are still ready to resume,
  and starting up from hibernation takes a little longer. **Standard hibernate** always hibernates as soon as
  possible, after about a minute of standby, so sleep uses almost no battery. **Adaptive hibernate** learns from
  when and how long the device sleeps: when you are likely to come back soon it stays in standby for longer, and
  when you are not it hibernates after five minutes. **Standby battery budget** is the most standby may use per
  sleep before hibernating: 1% by default, from 0.5% to 5%. **Off** (the default) keeps Windows standby.
- **Sleep animations.** **Sleep animation**, under Enhanced sleep, chooses what plays when the device goes to sleep
  or enters download mode: Lights out (the default), Breathe, Sundown, From the button or Moon, with a preview of
  each. **Y** switches the preview between going to sleep and download mode.
- **Settings, regrouped.** Settings now has ten categories, each with a line saying how it is set: Home,
  Performance, In game, Overlay, Quick Resume, Library, Accounts, Controller, System, and Updates and about. Every
  setting that was there before is still there. Settings can be a sidebar (the default) or a page of tiles, where
  Sleep has a tile of its own on a ROG Ally: choose in **Settings → System → Settings layout**, when Scarlett
  asks after this update, or in first-run setup. Switches look like switches, choices open a list, numbers step with ‹ ›,
  and lists such as the Home theme and the sleep animation preview the option in focus.
- **A new Controller panel.** **Settings → Controller** is now a picture of your device with a label for every
  button, and each label opens what that button does: its **Primary function** and **Secondary function**.
  **A B X Y** share one label and so does the D-pad, each opening a table of all four buttons. **Y** picks the map
  you're editing, the default one or a game's, and **X** resets the label in focus. **Adjust triggers** sits under
  the picture, and the **LT** and **RT** menus have their own actuation setting. The back paddles are called **M1**
  (right) and **M2** (left); they're behind the device, so their lines run under the picture. The in-game menu's
  **Controller** tab opens the same panel.
- **Secondary functions for the back paddles.** Set either back paddle, or both, to **Secondary function**, and while
  you hold it the other buttons do their secondary function: a key, a key combination, or a Windows action such as
  Task View or Game Bar. Choose them in **Settings → Controller**; until a paddle has the role they are greyed out,
  with a one-press shortcut to give it to one. The button's own press still reaches the game while the paddle is
  held, a secondary function can't be another controller button, and secondary functions are the same in every game
  and work only while Scarlett is running. Works on the ROG Ally X, ROG Xbox Ally and ROG Xbox Ally X, where
  Scarlett can remap the controller. Suggested by TigerBeanst on Discord.
- **Key combinations in controller mapping.** A button can now send a key combination such as **Ctrl + Shift + H**
  or **Win + Tab**, not just one key. In **Settings → Controller** (or the in-game menu's **Controller** tab), open a
  button's function, choose **Keyboard key or combination**, press **≡** on Ctrl, Shift, Alt or Win to hold it with
  the next key, then pick the key with **A**. On the ROG Ally X, ROG Xbox Ally and ROG Xbox Ally X, a back paddle
  sends its key or combination everywhere, on the desktop and in Scarlett as well as in games; other buttons type
  theirs only in games. Suggested by Oye.5ive and TigerBeanst on Discord.
- **Button shortcuts on the ROG Ally handhelds.** Holding one of the Ally's extra buttons for a second runs a
  shortcut such as Game Bar or Task View, and what a short press does can be changed too. On the Xbox Allys, while
  Scarlett controls performance, holding the **Armoury Crate** button opens Game Bar and holding the **Library**
  button opens Task View. On the Ally and Ally X, which have no Xbox button, holding the **Armoury Crate** button
  opens Task View and, while Scarlett controls performance, holding the **Command Center** button opens Game Bar. A
  short rumble tells you the hold registered. **Settings → In game → Button shortcuts** has a **Press** setting above
  each **Hold** setting, and each can be Task View, Game Bar, a screenshot, a recording of what just happened, the
  on-screen keyboard, Task Manager or nothing; a press can also keep doing what it does now, opening Scarlett's
  Library or the in-game menu. On a handheld the press that opens the in-game menu is the only way into it, and
  that setting says so. Suggested by Oye.5ive on Discord.
- **Game Bar and Task View in the in-game menu.** **More** in the in-game menu opens either one on any device.
- **Device control with G-Helper and other tools.** Scarlett now recognizes which software controls your handheld
  instead of assuming Armoury Crate (or Legion Space): **G-Helper** on the ROG Allys, and **Handheld Companion**
  while it runs. **Settings → Performance → Performance control** names what has the device and is now a list you
  pick from: Scarlett and each control app installed that Scarlett can switch on and off. Picking one takes one
  Windows prompt however many apps there are, never one for each app on the way, and switches the others off, so
  only one app sets power limits and the built-in controls. A progress window shows each step of the switch as it
  happens, starting with the Windows prompt, which names Windows PowerShell rather than Scarlett. Taking control
  from G-Helper also puts the controls back in gamepad mode, and handing control back starts G-Helper again.
  Handheld Companion has to be closed by hand before switching. If G-Helper's controller mode is **Auto**, which
  turns the Ally's controls into a mouse outside games and so stops the gamepad from working in Scarlett, Scarlett
  says so and offers to take control. Scarlett also recognizes when several control apps run at once, for example
  G-Helper started for its fans beside Armoury Crate or beside Scarlett, names each of them and what they both act
  on (power limits, the controller, the hardware buttons), and keeps its own widget in Game Bar's device slot unless
  Armoury Crate is the one in control. An app such as G-Helper can be kept running beside Scarlett or Armoury
  Crate, from the "is back on" message or with **Keep G-Helper running** under Performance control: Scarlett then
  stops asking about it and leaves it alone when control is switched. While G-Helper or Handheld Companion is in
  control, Scarlett leaves the Library button and the controller's button mapping to it, and the Command Center
  button still opens Scarlett's widget, which says who is in control. Reported by fool on Discord.
- **Emulated games.** The Library has an **Emulated** section for games you play through an emulator.
  **Add emulated games** there (also under **Settings → Library**) finds the emulators on the device and their
  games: EmuDeck's folders, RetroArch playlists and cores, and the game folders set up in Dolphin, PCSX2,
  DuckStation, PPSSPP, RPCS3, Cemu, xemu, Ryujinx and others. Games are listed by platform; press **A** on one
  to add it, or add everything at once. An added game is drawn as its platform's cartridge or disc case with the
  game's art, starts full-screen in its emulator, and shows up on Home and in the in-game menu like any other
  game. In the Library it has its own place under **Emulated**, apart from **Installed** and **All games**.
  **Settings → Library → Cartridges and cases** switches them to ordinary cover art. Scarlett doesn't
  install emulators or download games.
  Suggested by [u/MusicianOutside810](https://www.reddit.com/user/MusicianOutside810) on Reddit.
- **Steam downloads start right away.** Scarlett now asks the running Steam client to install a game, so a
  download no longer waits for the game you're playing, or one held in Quick Resume, to close. When that isn't
  possible it waits as before and says which game it is waiting for.
- **More of Scarlett in Simplified Chinese.** Screens and messages from earlier versions that were still in English
  are translated, including the loading screen's launch progress. Steam games show their name, art and store
  description in the language in use when Steam has them, and English when it doesn't. What is new in this version,
  such as emulated games, Enhanced sleep, the regrouped Settings and the Controller panel, is still in English for
  now. Contributed by [TigerBeanst](https://github.com/TigerBeanst).
- **Smoother at handheld power limits.** Moving along Home, switching tabs and browsing the Store and Game Pass
  drop fewer frames: logging, power limit writes and achievement reads no longer hold up the screen, and Scarlett
  stops rebuilding what didn't change. On a ROG Xbox Ally X, missed frames over a walk through the launcher fell
  from 4.2 % to 2.5 % at 13 W and from 4.6 % to 3.8 % at 7 W.
- **What's new after an update.** The first time Scarlett starts after an update, it shows what changed since
  the version you had, then offers to set up the new features that need a choice, such as Enhanced sleep and
  button shortcuts. Each is asked once; everything stays changeable in Settings. First-run setup asks the same
  things, so a new install gets them too.
- **An invitation to the Discord.** First-run setup and the update screen end with a one-time invitation to the
  [Scarlett Discord](https://discord.gg/aXgXAAMtWu), as a code to scan with a phone or a link to open on the
  device. It stays in **Settings → Updates and about → Scarlett on Discord**.
- **CPU boost, fan mode and a frame rate limit.** Three more performance controls, in the in-game menu's
  Performance tab and among the Command Center widget's quick settings. **CPU boost** lets the processor run above its base clock; off
  runs cooler and quieter and saves battery. **Fan mode**, on the ROG Allys, keeps the fans on Silent, Performance
  or Turbo at any power limit, or leaves them on Automatic to follow the limit. **Frame rate limit** is set in the
  AMD graphics driver, so it holds for every game. CPU boost and fan mode are also under **Settings →
  Performance**, and like the power limits they are Scarlett's to set only while it has performance control.
  Scarlett puts each power plan's boost setting back as it found it when it hands control over.
- **Stick dead zones and vibration strength on the ROG Allys.** **Adjust triggers, sticks and vibration** in the
  controller map sets an inner and an outer dead zone for each stick, and how strongly the controller rumbles.
  Dead zones are set on a page of their own (from Adjust, or a stick's own menu), with a live picture of both
  sticks showing where games see them. The sticks only move the picture there, so you can test them while the
  D-pad picks and changes the values, and the controller gives a short pulse in that stick's grip as the stick
  leaves the inner dead zone and as it reaches full tilt, so you can feel where each ring is. Each vibration
  change gives a short rumble at the new strength. Both are
  saved with the map, so a game can have its own, and a game's map can go back to the default's. While another
  app controls the device, that app sets them.
- **Stick lighting on the ROG Allys.** **Settings → System → Stick lighting** sets the light rings around the
  sticks: brightness, a colour, and a Static, Breathing, Colour cycle or Rainbow effect. Low, Medium and High dim
  a static or breathing colour; Colour cycle and Rainbow are dimmed by the controller itself, which some models
  may not do. On the ROG Xbox Allys, whose stick lights Windows Dynamic Lighting runs, Scarlett sets them on the
  controller itself: it turns Windows Dynamic Lighting off, so the lights stay as set during games with no step
  in Windows Settings, and turns it back on when it stops setting the lights, for example when Armoury Crate
  takes the device back. Other Dynamic Lighting devices plugged into the handheld lose it while it is off. If you'd
  rather keep Dynamic Lighting on, choose **Set the lights → Through Windows Dynamic Lighting**: Windows then
  gives the lights to one app at a time, and Scarlett keeps them during games only if it is first under Windows'
  **Background light control**. Scarlett leaves the lights as they are until you change something, puts your
  choice back after sleep, and turns them off while the device sleeps in download mode. It needs Scarlett
  performance control; while Armoury Crate or G-Helper has the device, the rows name the app that sets the
  lights. The Command Center widget has a **Stick lighting** quick setting as well: **A** turns the lights on or
  off, and its sheet has brightness, colour and effect.
- **Gyro aiming (experimental).** Aim by moving the device: Scarlett turns the motion into mouse movement, so it
  works in games that accept mouse and controller together. **Gyro aiming** in the Controller panel turns it on
  always in game or only while a button is held (LT is aim in most shooters), with sensitivity, vertical speed, a
  choice of turning or tilting the device to look left and right, and inverts. Movement is sent on a steady
  clock, faster than the screen refreshes, so it stays smooth. While the right stick moves, gyro pauses and comes
  back a moment after you let go, so a game that switches between controller and mouse controls doesn't flicker
  between the two; **While the right stick moves** can keep both instead. Some games still switch their button
  prompts while you aim. A game can have its own gyro settings or follow the default. It stops while the in-game
  menu is open and while another app has the controller. It is marked experimental because of what Windows lets
  Scarlett read during a game: on some handhelds, the ROG Ally among them, only the game in front gets the
  controller, and there pulling the other trigger while you aim on a held one stops gyro until you let it go,
  and the right stick doesn't pause it. The mouse pointer no longer lingers over Scarlett afterwards: when
  Scarlett is back in front it is hidden and moved out of the way to a corner while you use the controller, and
  it comes back as soon as you move a mouse.
- **Lossless Scaling frame generation.** If [Lossless Scaling](https://store.steampowered.com/app/993090) is
  installed, Scarlett can run its frame generation on the game you are playing: **Off**, **2×**, **3×** or
  **4×**, remembered per game. The Command Center widget has a **Lossless Scaling** quick setting (**A** switches
  between Off and 2×; its sheet has every choice), and the in-game menu's Performance tab has a
  **Frame generation** row. A change takes a few seconds: Lossless Scaling only reads its settings when it
  starts, so Scarlett closes it, sets frame generation in its settings file (keeping a copy of the file as it was
  the first time, `Settings.xml.scarlett-backup`), starts it again and presses its scale shortcut on the game.
  Nothing else in Lossless Scaling's settings is changed, so upscaling you set up there stays as it is. While it
  generates frames, Scarlett's overlay shows both frame rates, the game's and the one on screen (**60 → 120**),
  and Lossless Scaling's own counter is turned off. **Scale when the game starts** brings a game's frame
  generation back by itself, **Scale this game** presses the shortcut alone for upscaling, and **Open Lossless
  Scaling** brings up its window over the game. Lossless Scaling is a separate app, sold on Steam, and not
  included; if it runs as administrator Scarlett can't close it and says so. **Settings → Performance** shows
  whether it was found and which shortcut is used.
- A download that fails because the drive is full now says so, with how much space is needed and how much is
  free when the store reports it, instead of "couldn't be installed".
- Opening an app from the Library (the Xbox app, a Store app or a Start menu program) hands over to it as soon
  as it appears, instead of leaving Scarlett's loading screen in front. Reported by
  [owend1223-arch](https://github.com/owend1223-arch) in [#18](https://github.com/Eltarras/scarlett/issues/18).
- The in-game frame counter no longer goes blank for about 30 seconds after it restarts.
- Fixed a crash that could close Scarlett without a trace when a button press made it wait, such as starting an
  install while a store was slow to answer.
- Fixed a thin white border that could stay around Scarlett after the display changed (a monitor connected or
  removed, a game changing the display mode) until Scarlett was restarted.
- Fixed **B** and **Y** doing nothing on the loading screen once the game, Xbox's launch screen or a launcher had
  taken the focus. **B** cancels the launch again and **Y** switches between the loading screen and the
  launcher's window.
- Fixed Scarlett sometimes coming up with an empty Home and Library and a stopped clock after a launch where it
  couldn't come to the front straight away.
- Fixed Scarlett closing when you approve the Windows PowerShell prompt after switching performance control with the
  controller. A switch interrupted this way could leave Armoury Crate off while Scarlett wasn't in control, so
  nothing managed performance and the **Command Center** button did nothing. If a switch was left half done,
  Scarlett now notices when it opens and offers to finish it or to turn Armoury Crate back on. Reported by OFgeo
  on Discord.
- Fixed switching performance control waiting for minutes when Armoury Crate's service ignored the request to stop.
  Scarlett now gives the service a few seconds and then ends it, on the ROG Allys and the Legion Go alike, and the
  progress window says when a step is taking longer than usual.
- Fixed the Command Center widget closing when it was opened a second time.
- Fixed the ROG Ally's built-in controller sometimes staying off after a game was resumed from Quick Resume.
- Fixed the in-game menu not opening in some games you added yourself. Scarlett only recognised such a game while
  the exact program you added was in front, so the **Command Center** button (and the menu button on a living-room
  PC) did nothing when you had added a shortcut or a launcher, or when the game runs as a different program than
  the one that starts it, as Unreal Engine games do. Scarlett now follows a shortcut to its program and, when it
  starts the game, remembers which program the game really runs as. Start the game from Scarlett once for it to
  be recognised. Reported by fool on Discord and
  [u/Bitter-Hospital7746](https://www.reddit.com/user/Bitter-Hospital7746) on Reddit.
- Fixed games you added yourself being treated as closed while they were still running. When the program you added
  starts the game and then exits, Scarlett returned to Home on top of the game, or said the game had closed before
  it finished starting, and stopped counting time played. It now follows everything that program starts, so the
  loading screen waits for the real game, Home returns only when the game closes, and time played, **Close game**
  and Quick Resume apply to the game itself. Steam shortcuts and Store apps added as games are recognised too.
  Reported by [u/Bitter-Hospital7746](https://www.reddit.com/user/Bitter-Hospital7746) on Reddit.

## 0.1.9 (2026-12-05)

- **Living-room PCs.** Scarlett runs full-screen on a TV or monitor with an Xbox-compatible controller or a
  keyboard. Choose **Living-room PC** in setup, under **Settings → Device → Device profile**, or with
  **Use as living-room PC** on the Xbox mode setup screen. **Settings → System → Start Scarlett at sign-in**
  opens it automatically.
- **A menu button for living-room PCs.** Press **View + Menu** together to open the in-game menu or get back
  to Home. **Settings → In game → Menu button** switches that to a tap of the Xbox button. On a keyboard,
  **Ctrl + Shift + M** does the same and **Ctrl + Shift + H** goes straight to Home. While Scarlett is running
  it turns off the Windows Game Bar shortcut on that button, and puts it back when it closes.
- **Interface size.** On a living-room PC Scarlett sizes its screens to fit the display, including ultrawide
  monitors, whatever the resolution or Windows scaling. **Settings → System → Interface size** makes everything
  larger or smaller on any device.
- **Keyboard navigation.** Arrow keys, Enter or Space, Esc, Q / E, Page Up / Page Down, M and V stand in for
  the controller.
- **Quick Settings and running games on a living-room PC.** **System → Quick Settings** chooses the audio
  output and the launcher's display, connects to Wi-Fi and pairs Bluetooth devices. **System → Running games**
  returns to a game, asks it to close, or force closes it. Supported store checkout links can be scanned with
  a phone.
- **Display and power on a living-room PC.** The in-game **Display** tab changes the resolution or refresh
  rate on the display the game is running on, and an unconfirmed change reverts after 15 seconds. The Command
  Center widget no longer changes the display there. Windows manages power: an Ally switched to the
  Living-room PC profile hands power control back to Armoury Crate.
- **Language.** **Settings → System → Language** picks Scarlett's language, or follows Windows. Scarlett is now
  available in Simplified Chinese, translated by [TigerBeanst](https://github.com/TigerBeanst).
- **Experimental support for the Lenovo Legion Go, Legion Go 2 and Legion Go S.** With Scarlett control on,
  Scarlett sets per-game power limits in place of Legion Space and uses Legion L for the Library and Legion R
  for the in-game menu. Setup and Settings → Controller show a drawing of the device. Not yet confirmed on a
  Legion Go: Legion Space stays in charge unless you choose Scarlett control. If you own one, see the
  [call for testers](https://github.com/Eltarras/scarlett/issues/11).
- Setup's device list puts **Living-room PC** and **Another handheld** on top, followed by every ROG Ally and
  Legion Go model, so a handheld that isn't recognized can still be picked. Other handhelds, including
  ONEXPLAYER and MSI Claw models, use **Another handheld**; their own setups are planned for a future update.
- A controller that isn't part of the device is shown as a line drawing of the Xbox Wireless Controller in
  setup and Settings → Controller.
- In-game menu fixes: the game picker fits short screens, the settings list fits the window, the performance
  overlay hides behind the menu, and game cards fall back to downloaded artwork.
- **Settings → About → Recent log** shows and copies the latest log entries. **Settings → Updates → Repair
  Scarlett** downloads the latest verified installer again.

## 0.1.8 (2026-12-04)

- Fix ROG Xbox Ally X20 performance control. Scarlett now recognizes the X20 and any later revision, including
  when Windows reports the maker only on the motherboard. X20 power limits now apply exactly as set, like on
  the Xbox Ally X: 0.1.7 kept the boost limits at 13 W and 19 W or higher, so lower settings had little effect.
- A newer ROG Ally that Scarlett doesn't know yet (any ASUS `RC7x` model) gets performance control with safe
  limits, up to 20 W, until it's added with its full range.
- Armoury Crate plans with slightly different names are found when switching performance modes.
- Scarlett no longer turns off Armoury Crate's power control on a device where it can't set power limits itself.
  The setting explains why it's unavailable: the device isn't a recognized ROG Ally, or ASUS's system driver is missing.

## 0.1.7 (2026-12-04)

- Reduce idle CPU/GPU work by pausing hidden launcher views, loading artwork on demand, deferring library work until it is visible, and checking running games in the background. Home animations retain their original Square and Portrait transitions.
- New installs have gameplay clip recording turned off by default; existing clip settings are preserved.
- Add ROG Xbox Ally X20 detection and firmware-compatible performance limits. The X20 appears in device setup, and existing X20 installs are moved to its profile unless they were set to Living-room PC.
- Set per-game command-line arguments in **Game options → Launch options**. Scarlett saves them across library refreshes.
- **Settings → Home → Minimal UI** hides the source pill and the standalone **Jump back in** heading.
- Quick Resume restores Steam Input during the resume screen after sleep, before unpausing the game. It
  skips the controller reset when Windows has already reconnected the controller with the game in focus.

## 0.1.6 (2026-12-03)

- The launcher is ready for community translations. Its English strings live in a WinUI resource catalog,
  and the contributing guide explains how to add and test a language.
- Home's wide tiles use Steam's 460 × 215 proportions. Steam games keep their headers, and Microsoft Store games
  look for an exact Steam match, then matching SteamGridDB art, then crop the Microsoft Store image as a fallback.
  The update prompt offers to replace only Xbox tile artwork that doesn't fit. Xbox artwork fills the tile and
  can crop at the edges when matching art is unavailable. Artwork you picked is kept.
- The artwork picker uses the correct proportions for wide tiles, square tiles and covers. Applying rectangle
  artwork updates the Home tile right away.
- **Portrait** uses Library covers on Home and opens into wide artwork when selected. **Fixed portrait** grows
  while staying vertical. **Fixed square** grows while staying square.
- **Game logos** in Settings → Home switches between artwork and plain text for game titles on Home.
- **Change artwork** can search by another game name and offers matching Microsoft Store, Steam and SteamGridDB
  images where available. Official store results are available without a SteamGridDB key.
- **Steam Input works in games resumed after sleep.** The Ally's controller disconnects in standby and reconnects on
  wake. A game frozen in Quick Resume missed that, and with Steam Input it then ignored the controller until the
  device slept and woke again with the game open. When such a game is resumed, Scarlett now switches the built-in
  controller off and on once the game is back in front (about a second without input), so Steam Input picks it up
  again.

## 0.1.5 (2026-12-03)

- **Your whole Steam library in Library → All games**, installed or not, with no SteamGridDB key needed:
  - Signed in to Steam in Scarlett, the list comes from your Steam account itself, so every game you own shows up.
    Without the sign-in, Scarlett lists the games Steam keeps on this PC.
  - Names come from Steam's own data on this PC (SteamGridDB is only a last resort), so uninstalled games are no longer
    left out when there's no SteamGridDB key.
  - Only games: software, tools, DLC, soundtracks and videos are left out. Steam software you've installed (such as
    Wallpaper Engine) moves to Library → Apps, so you can still open it.
- **Quick Resume notices games that end while suspended** (for example while the device sleeps) within a few seconds,
  instead of keeping them on Home and waiting on a window that's gone when you resume. Scarlett's log notes how the
  game ended, to help track down why.

## 0.1.4 (2026-12-03)

- **Rename games** from Game options (≡ → Rename, next to Change artwork). Your name stays after library refreshes,
  and Reset to default brings back the store's name. Renaming a store game keeps its artwork, because Scarlett finds
  that art by the store's name or ID. A game you added yourself looks for art under its new name, so renaming
  something like "Setup" to the game's real title can find its art. Art you picked yourself is always kept.
- **Xbox artwork from the Microsoft Store:** Xbox and Game Pass games now use their official store art (cover,
  tile, banner and square tile) by product ID, before looking anything up by name. Lookups by name must now match the
  title exactly. If Scarlett can't find a confident match, it shows a plain tile instead of another game's art. Art
  found the old way is fetched once more after updating (art you picked is kept).
- **Apps get no game art.** Apps you add (Library → Apps) used to get game art found by their name, so an app called
  "Terminal" could show a game's cover. Only games get artwork now, and apps don't offer Change artwork.
- **Installing Microsoft Store bundles works.** Bundles such as *Minecraft: Java & Bedrock Edition for PC* failed straight
  away (error `0x803FB104`): Windows can't install a bundle's own ID. Scarlett now installs the games in it one by one
  (for Minecraft: the Minecraft Launcher, Minecraft for Windows and Minecraft: Java Edition).
- An Xbox install that's stuck waiting because a Windows component it needs failed to download now stops with a
  message saying so, instead of showing "Starting…" forever. Store errors such as "Microsoft's download service isn't
  answering" are explained instead of showing only a code.
- **The loading screen follows updates and tells you when a game needs you**, instead of loading forever:
  - Updates are loading steps with progress: an Xbox game updating before it starts ("Updating Minecraft for Windows…
    42%"), a launcher's updater dialog, and Xbox's own launch screen. Press Y to see the window.
  - A window from the game that isn't the game itself and isn't making progress (an error, or a stub like Minecraft:
    Java Edition's "click here to use the launcher to play") shows a "needs you" card: A shows the window, Y comes back.
  - The loading screen ends with the reason when an update fails, or when the game or Xbox's launch screen closes
    before the game's window appears.
  - Windows that Xbox mode hides because they aren't in front are no longer mistaken for hidden ones.
  - After showing a window with Y, coming back to Scarlett any way (Y, the app switcher, the Xbox button) brings the
    loading screen back with the controller working, instead of leaving Scarlett unresponsive.
- **Hide games and apps** from Game options (≡ → Hide). They leave Home and the Library and wait under Library → Hidden,
  where ≡ → Show in library brings them back.
- **Add a game or app with File Explorer:** Browse for a program opens File Explorer's file picker (programs, shortcuts
  and Steam shortcuts) instead of stepping through folders with the controller.
- **Apps show their own icon** as their art. Games you added yourself that have no art anywhere also use their icon.
- **Trigger actuation** (Settings → Controller → Triggers, per game in a game's map, and in the in-game menu's
  Controller tab): choose how far each trigger is pulled before it counts as fully pressed, from Instant (the lightest
  touch, 5% in so a trigger at rest never counts as pressed) to Full press (the trigger's normal pull). A live meter shows how far you're pulling each
  trigger against a line at the actuation point, with the number games see (100% at the line). Crossing the line
  clicks that trigger's motor and its side of the grip, and the bar flashes green. The meter redraws every display
  frame. Over a game (the in-game menu) Windows only gives Scarlett one combined trigger reading, so the meter there
  shows one trigger at a time; Settings → Controller shows both at once. The controller's own chip applies
  it, so it works in every game. Scarlett asks the chip whether it supports this, so any ROG Ally model whose
  controller firmware does gets the option.
- **Time played and achievements on Home:** the selected game shows how long you've played, achievement progress with a
  bar, and your latest unlock, under its title. Game pages show them too, and Options lists every achievement. Turn
  them off in Settings → Home or during setup.
  - Steam and Epic times come from the launchers themselves (Steam's own records; Epic's, through your Epic sign-in), so
    they match what the launcher shows. Scarlett times the rest: Xbox and other games, and Epic games started through
    Legendary, which Epic doesn't see. Time a launcher already counts is never added twice.
  - Achievements come from Steam (what Steam keeps on this PC) and Epic (Epic's achievement service, through your Epic
    sign-in). Hidden ones stay hidden until you unlock them.
- **Smoother sliders** in Settings, the in-game menu and Command Center: values glide to where they're going and keep
  up with a held button, holding left or right speeds up after a second, and pushing past either end knocks against
  it (with a light rumble in Scarlett). The in-game menu shows each change straight away instead of after Command
  Center reports back.
- Command Center: the brightness and volume bars can be selected with the controller (moving down from the quick
  settings no longer skips them), moved with left / right, and tapped or dragged; − and + still step them.
- Command Center: choosing something in an options sheet (≡ on a tile) keeps the controller in the sheet instead of
  jumping to the tiles behind it. Only B (or Done) leaves the sheet, back to the tile you opened it from.
- Xbox games whose install data names them with a resource reference (`ms-resource:`) now show the name Windows uses.
- **Steam shortcuts in Add game:** Steam's desktop shortcuts (and Steam shortcuts in the Start menu) are listed first
  under Add a game. They start through Steam, so your Steam Input setup carries over. Shortcuts to Steam games that
  are already installed show as already in your library.
- **Search works the same on the Library, Game Pass and the Store**, with one cursor:
  - Moving up from the top row puts the cursor on the search bar. A starts typing and brings up the keyboard; Down
    or B goes back to the game you were on. Y does both at once: it jumps to the search bar and starts typing.
  - The touch keyboard now actually comes up when you start a search.
  - Leaving the Library's search no longer leaves the controller stuck in the search bar.
  - The Store's search bar can now be reached by moving up, not only with Y.
- **Library: X opens Sort and filter.** Sort by Recently played, A–Z or the new **Most played** (by time played), and
  filter by store, from one panel. (Y used to switch the sort; it's search now.)
- **Game Pass: X opens All games** (it was Y, which is search now).

### Known issues
- In the in-game menu, the trigger meter can't show both triggers pressed at once: with a game in front, Windows only
  gives Scarlett one combined trigger reading (XInput and GameInput don't reach it there), so pressing both reads as
  neither. Each trigger alone is accurate, and Settings → Controller shows both together.
- Time played for Xbox games starts with this version: Scarlett times them itself, so earlier play isn't counted.
- Epic achievements come from the store API the Epic Games Launcher uses, which isn't documented and may change.

### Coming later
- Xbox achievements and time played, through an Xbox sign-in (waiting on Microsoft's approval for Xbox services).

## 0.1.3 (2026-12-02)

- **No more Developer Mode step.** Setup turns Developer Mode on just while Scarlett installs and puts it back
  straight after, so installing works on PCs where it's off. Windows asks for approval once.
- Setup checks for Windows 11 build 26100.7019 or later by its full build number, and explains error `0x80073CFD`
  (Windows too old) instead of a generic failure.
- New **Friends** page next to Game Pass and Store (turn it off in Settings → Home or during setup). It lists your
  Steam and Epic friends with their pictures, grouped into playing, online and offline, and shows the selected
  friend's current or last game as square art, ready to play or open. LT/RT filters by service. With Steam linked,
  Scarlett reads your friends' recently played games the way Steam shows them to you as a friend. Epic only shares
  when friends were last online. Xbox friends are coming soon. Friends is no longer in the System menu.
- **Update messages:** Scarlett tells you when a new version is out (a message, and a dot on the Settings icon) and
  checks while it stays open. Updates have their own section in Settings, with an option to install updates
  automatically when you're on Home with no game running. Setup asks whether to install updates automatically, just
  tell you, or do neither.
- Change the name shown at the top of Home in Settings → Accounts → Your name.
- **Square** is now the default Home theme for new setups, and the first option in setup.
- Game Pass: removed the "Installed from Game Pass" row and the installed count, which missed games installed outside
  the Xbox app's usual folders.

## 0.1.2 (2026-12-02)

- New Home theme, **Square**: games in the row show square tiles, and the selected game opens into its wide art as
  it grows. Square art comes from SteamGridDB when you've added a key (or pick your own under Change artwork →
  Square tile); otherwise Scarlett builds a tile from the game's background art and logo. Choose it during setup or
  in Settings → Home → Theme.
- The **Wide** theme (the default in this version) keeps every tile in its art's 16:9 shape: the selected game just grows,
  instead of switching from a cropped square to a wide card.
- Home settings are split in two: **Theme** (how tiles look) and Quick Resume **Position** (Row, Strip or Panel,
  formerly "Layout"). Setup asks for each separately.
- Button legends (A, B, LB, RB and the rest) are centered vertically in their outlines throughout Scarlett and the
  in-game menu.

## 0.1.1 (2026-12-02)

- In-game menu: the controller works again while the menu is over a game. Windows doesn't always pass controller
  input to apps in the background, and the menu leaves the game in front; Scarlett now reads the controller directly
  (left stick, d-pad, buttons and triggers), the same way it already read the Command Center button.
- Quick Resume: a game that closes while suspended (Windows or the game ended it) leaves Quick Resume within a few
  seconds, instead of staying there until Scarlett restarted.
- If another app switches Armoury Crate back on while Scarlett controls performance (uninstalling another handheld
  tool can do this), Scarlett notices when it comes to the front and offers to switch Armoury Crate off again or hand
  performance back to it. Before, both ran at once: they fought over power limits and the Command Center button
  could open Armoury Crate.
- Switching performance control to Scarlett no longer fails when Armoury Crate's service is slow to stop (for
  example right after switching to Armoury Crate and back).

## 0.1.0 (2026-12-02)

First public preview. Tested on the ROG Xbox Ally X.

### First run
- First-run setup recognizes your ROG Ally model and walks through device control, Quick Resume, the Home layout,
  optional pages, SteamGridDB artwork and accounts.
- A guided tour of the launcher: it highlights each part of the screen and asks you to press the button that uses
  it. On a recognized Ally, an arrow at the edge of the screen points to the Menu, View and Command Center buttons.
  Hold B to skip; Settings → About → Take the tour starts it again.
- Steam sign-in inside Scarlett. Epic: use the Epic Games Launcher's sign-in (recommended), Epic's own sign-in page
  inside Scarlett, or a code from your browser for Google and Apple sign-in.
- Pictures of your Ally in setup and Controller settings are ASUS's product images, downloaded on your device the
  first time they're needed (not included in Scarlett).

### Library
- Steam, Epic Games Store, Xbox / Microsoft Store and Game Pass games in one library, plus games and apps you add yourself.
- Install and uninstall Steam, Epic (through Legendary) and Xbox games from Scarlett.
- Cover art from each store, with optional SteamGridDB artwork and per-game art overrides; without a SteamGridDB key,
  exact Steam title matches still get art.

### Home
- Your last game up front with a "Jump back in" row.
- Quick Resume: suspend several games and resume where you left off, with an optional short clip of each.
- Layout, background and clock options. The default Row layout puts suspended games first in the row, in their own
  Quick Resume group.

### Store and Game Pass
- Browse Game Pass and the stores in one place, with prices compared across stores (CheapShark, optional IsThereAnyDeal key).

### In game
- Performance overlay in four styles (minimal, row, compact, full), each showing the items you choose
  (Settings → Overlay, or Menu on the Overlay tile).
- Full-screen in-game menu on the Command Center button, which can pause the game while it's open.
- FPS counter.

### ROG Xbox Ally
- Power limits per game, or Armoury Crate's performance modes. Only enabled on recognized Ally models
  (ROG Ally, Ally X, Xbox Ally, Xbox Ally X), each with its own maximum.
- Scarlett Command Center, a Game Bar widget: a power limit slider with a dot for each
  mode (A, then left / right adjusts it 1 W at a time and switches to Manual; the Manual dot follows your last Manual
  watts for the open game), a button per mode with LT / RT to step between them, and quick-setting tiles where A steps to the next value (resolution 720p ↔ 1080p and
  higher on an external display, refresh rate, overlay style, FSR, frame generation) and Menu opens the tile's options.
- AMD graphics: FSR (Radeon Super Resolution) with sharpness, frame generation (AMD Fluid Motion Frames) and
  Radeon Image Sharpening, from the Command Center or Settings → Graphics.
- Controller remapping, including the back buttons, with a picture of your model showing which button you're changing.
- Scarlett device control can lower the power limit while games are suspended and Scarlett is in front.

### Setup and updates
- One-file installer (`ScarlettSetup-0.1.0-x64.exe`): checks your PC, trusts the signing certificate and installs
  the framework packages, Scarlett and the widget. Developer Mode isn't needed. "Open Scarlett" keeps setup on
  screen until Scarlett has started.
- A setup screen explains what's missing when Xbox mode can't start (unsupported Windows, limited edition,
  Scarlett not chosen as the home app).
- In-app updates: Settings → About → Updates downloads and verifies the latest GitHub installer and runs it
  to update Scarlett and Command Center in place.

### Privacy and diagnostics
- API keys (SteamGridDB, IsThereAnyDeal) are kept in the Windows Credential Locker, not in the settings file.
- A trace log (`LaunchTrace.log`, capped at about 2 MB) for bug reports: Settings → About → Open log folder.

Scarlett started as a fork of [OmniConsole](https://github.com/8bit2qubit/OmniConsole) by 8bit2qubit and has since been rewritten.
