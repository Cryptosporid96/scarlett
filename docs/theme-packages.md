# Phase 5 design: theme packages

Status: written 2026-12-11 as a plan for discussion; the owner agreed with every recommendation on 2026-12-12. Steps 1 to 7 are built (see Progress). It fills in phase 5 of
[modular-architecture.md](modular-architecture.md#phase-5-theme-packages) and follows what
[extension-design.md](extension-design.md) and [layout-renderer.md](layout-renderer.md) already decided: themes are
data only and run no code, the first theme release supports full layout reskins of every screen, extensions were
local imports only (no in-app catalog; since then themes can also come from Scarlett's online catalogue, see
[Browse themes](#browse-themes), and every one is checked as a hand import is), Scarlett Default is a theme package like
any other, and nothing on the controller reaches a development layout. Plans carry no version or date targets.

Phase 5 is the first phase players see. It ends when a player can import a `.scarlett-theme`, look at it, apply it,
get back from a broken one with only a controller, and choose between Scarlett Default and a second official theme
that visibly rearranges the launcher; and when an author has the schemas, a validator that names the file and field,
**Export a copy** and a reload that shows each save.

## What exists today

From reading the code on main (1086e10) and the phase 4 progress in layout-renderer.md.

| Area | State | What phase 5 builds on |
| --- | --- | --- |
| Package format | `manifest.json` (`schemaVersion` 1, `kind` `theme`, `apiVersion` 1, `id`, `name`, `version`, `theme`) and `theme.json` (`apiVersion`, `base`, token sections `colors`, `type`, `radii`, `durations`, `measures`, `templates`, `layouts`), parsed by `LayoutParser` without throwing. | The format is the one phase 5 publishes. It has no assets yet: `image` takes art fields only and `source` is an error. |
| Loader | `ThemeLoader.Load` / `LoadAndValidate` read a package through `IPackageFiles` (relative path in, bytes out, 512 KiB a file), follow `base` up to four packages, and merge layouts, templates and tokens. `IsPackageId` checks lowercase reverse-DNS IDs by hand. Problems carry file and JSON path. | Import validates a ZIP by handing the loader a ZIP-backed `IPackageFiles`, so nothing is unpacked before it passes. |
| File access | `PackagePaths.IsSafe` (no `..`, `.`, empty segments, rooted paths, drive letters, backslashes, control characters, 260 characters at most); `EmbeddedPackageFiles` (Scarlett Default from the assembly); `FolderPackageFiles` (refuses links). | Installed themes are read with `FolderPackageFiles`; the ZIP reader adds the checks a folder doesn't need. |
| Limits | `LayoutLimits`: depth 12, 400 nodes a variant, 60 a template, 30 list items, 512 KiB a file, JSON depth 64, base chain 4, `ApiVersion` and `SchemaVersion` both exactly 1. | Archive limits are new. The loader accepts exactly one API version; phase 5 has to say how a newer Scarlett reads an older theme. |
| Validator | `LayoutValidator`: unknown nodes, surfaces, feeds, actions, templates and tokens, parts on the wrong surface, duplicate IDs, moves to nothing, Required actions out of reach, the limits. Reports by file and JSON path with a sentence the author can act on. | Shared by import, start-up, the CLI and author mode. Phase 5 adds contrast, asset and reserved-ID checks. |
| Tokens | `TokenValues.From` reads a theme's sections into numbers. `PackageTokens.Apply` (in `Layout/Rendering/LayoutTokens.cs`) applies only the accent family and the highlight, through `Appearance.UseThemeColors`, which wins over the player's own choices while set; every other token is logged as not applied. The statics (`Palette`, `TypeRamp`, `Shape`, `Motion`, `Metrics`) have `internal set`, and about 300 places in code and every `x:Bind` read them once, when an element is built. `TokenResources` puts a few values into the application's resources at start; only its four shared brushes follow changes. | Changing anything but the accent family means building the views again. Phase 4 step 4 part C (not started) applies every token at start-up. |
| Bundled packages | `Scarlett/Themes/scarlett.default/` (manifest, `theme.json` with six built-in templates and no token values, `layouts/shell.json`, `layouts/home.json`), embedded as `Scarlett.Themes.scarlett.default/…`; Blades (`Scarlett/Themes/scarlett.blades/`, its frame only) as `Scarlett.Themes.scarlett.blades/…`. No development package ships, Debug builds included: the list Home (`scarlett.dev.list-home`) is a test fixture in `Scarlett.Tests/Fixtures/Themes/`. | The official catalog is these resources. |
| Drawing | `ShellArrangement.Arrange` draws the frame once in `ShellPage`'s constructor and loads Scarlett Default once (`ArrangedShell.ScarlettDefault`); `HomeArrangement.Arrange` draws Home from the same load; `RenderedLayout.Dispose` gives parts back their XAML places. Phase 4 steps 5 to 10 add the other screens. | Every arrangement has to take the active theme from one place instead of the embedded Scarlett Default. |
| Development switch | Debug only: `DevPreview` reads `dev-theme` in LocalState and watches it; `ShellPage.DevTheme.cs` applies it at start and on F9 or a change to the file. Only Home is redrawn, the cursor is saved by region and focus ID and put back; the frame is always Scarlett Default's. | The proof that a layout can be swapped live. It stays a developer tool; nothing on the controller reaches it. |
| Settings | A category is a `settings.category` contribution and its rows `settings.rows` groups, registered by a class under `Scarlett/Surfaces/Settings/Rows/` (`SettingsRowsBase.AddCategory(id, rail, hub, head)` and `AddRows`). Rail order today: Home 0 … System 1000, Updates and about 1100; hub: Home 0 … System 1100, Updates 1200. A row is a `PadRow` (label, value, detail, `Preview` drawn beside it, `OpensPage`, `Invoke`). `Saved(name)` saves and publishes `setting.changed`. | The Themes page is one more rows class. |
| Settings storage | `SettingsStore`: `LocalState\scarlett-settings.json`, one `ScarlettSettingsData` (`AccentColor`, `HighlightColor`, `HomeTileStyle`, `SettingsLayout`, Quick Resume's suspended games …). | extension-design.md keeps the theme selection out of this file, in an extension index with its own commit point. |
| Start-up | `Program.Main` handles the power button daemon, `DevPreview.Load`, single instance by `AppInstance.FindOrRegisterForKey`, redirecting a second launch, and protocol links (`scarlett:`, `windows.gaming:`). No command-line switches. `App.RestartApp` restarts through `AppInstance.Restart("")` (the language change uses it). | `--safe-mode` and opening a `.scarlett-theme` file go here. |
| Overlay (HUD) | `OverlayService` is Scarlett's own Win32 window drawn with GDI+: `Palette.Accent` read at every paint, the rest (`callout`, `overlayLight`, `shade`, `text`, the HUD's metric colours) captured once in static fields. | In-process, so it can read the tokens directly once those fields are read per paint. |
| Command Center widget | A UWP app in Game Bar that compiles `Theming/Palette.cs` and `Theming/SharedTokens.cs` itself. `CommandCenterBridge` writes `state.json` to the publisher cache folder `ScarlettShared`; it carries the player's accent and highlight **choice IDs**, which the widget resolves with `Palette.ApplyChoices`. | The widget never sees a theme today, not even the development theme's accent. Phase 5 sends it resolved values. |
| Home tile presets | `HomeTheme` presets picked by `HomeTileStyle` in Settings → Appearance (the Tile style row). Scarlett Default's `home-tile` template is `builtIn` and drawn by the row's code. | Kept as they are; a theme that replaces `home-tile` takes the row over (below). |

## The design

### 1. The `.scarlett-theme` file

A `.scarlett-theme` is a ZIP with `manifest.json` at its root, `theme.json` where the manifest says, and the
layouts, templates and assets `theme.json` names. It is the folder format the loader already reads, zipped.

**Manifest.** As today, plus three optional fields shown in Settings as plain text: `author` (at most 60
characters), `description` (at most 300) and `preview` (a picture in the package, shown beside the theme's row).
Control characters and bidirectional overrides are removed before display. A field Scarlett doesn't know is a
warning, as for layouts.

**Assets** (decision 4). With images and fonts allowed: `theme.json` gains `assets` (a name to a file: `"wallpaper":
"art/wall.jpg"`), `image` gains `asset` (an image asset by name, beside `feed` and `field`), and a `fonts` section
maps a font token (`fontBody`, `fontDisplay`) to a font asset. A layout still never names a file directly, so every
file a theme uses is listed once in `theme.json` and checked there. Sounds wait: Scarlett plays Windows' own control
sounds today and has no playback path for files (design-tokens.md, "Effects and sounds").

**Limits**, checked while reading, never trusting the ZIP's own sizes:

| What | Limit |
| --- | --- |
| The `.scarlett-theme` file | 32 MiB |
| Entries | 512 files, folders at most 8 deep, names at most 200 characters |
| Unpacked total | 64 MiB, and no entry more than 100 times its packed size |
| JSON files | 512 KiB each (`LayoutLimits.MaxFileBytes`), nesting 64 deep |
| Images | PNG or JPEG, 8 MiB each, at most 4096 by 4096 pixels (read from the header, nothing decoded) |
| Fonts | TrueType or OpenType, 4 MiB each, at most 4 fonts |
| Other files | `.txt` and `.md` (a licence, a readme) only; anything else is an error |

**Checks before anything is unpacked.** The import reads the ZIP's central directory and refuses the whole file on
the first of these: an entry whose name fails `PackagePaths.IsSafe`; a Windows device name (`CON`, `NUL`, `COM1` …)
or a segment ending in a dot or space; two entries that are the same name under Windows' case rules or Unicode
normalisation; an entry marked as a link in its external attributes; encryption or a method other than stored and
deflate; an extension outside the list above; any limit above. It then hands `ThemeLoader.LoadAndValidate` a
`ZipPackageFiles` (an `IPackageFiles` that inflates one entry at a time into memory, counting the bytes it really
gets), so the manifest, `theme.json`, every layout and template, the base chain, reachability and the new checks
below all run before a byte reaches the disk. Every asset `theme.json` names must exist and pass its type check;
a file nothing names is a warning.

**New validator checks.** Reserved IDs (below). Contrast between the colour tokens as merged with the base: `text`
on `background`, `surface` and `surfaceRaised` at least 4.5:1, `textSecondary` 3:1, `focusRing` on `background` 3:1;
below that is an error, because the Themes page, the Keep theme prompt's surroundings and every Settings row are drawn
with those tokens. A `when`, layout or template that names something a newer Scarlett defines is reported as "needs a
newer Scarlett" rather than "unknown".

**Reserved IDs.** `scarlett.*` belongs to the official themes. An imported package with such an ID, or whose `base`
names a `scarlett.dev.*` package, is refused. `scarlett.dev.*` packages are never listed, never selected from the
index and exist only in Debug builds. An imported theme's `base` must be an official theme: themes building on other
imported themes would break when that one is removed or updated, and an Export copies everything it needs (section 8).

**API versions.** The loader today accepts exactly `apiVersion` 1. From phase 5 a Scarlett reads every API version
from 1 to its own; an optional addition stays inside a version, a new required piece of contract raises it, and a
theme written for a newer version than this Scarlett reads is shown as "needs a newer Scarlett" and can't be applied.

**Where an imported theme is kept.** Under `LocalState\Extensions\` as extension-design.md has it:

- `staging\<random>\`: the import is unpacked here, read back through `FolderPackageFiles` and validated again, then
  moved. Staging folders left by a crash are deleted at start.
- `themes\<id>\<version>-<hash>\`: the installed files, read-only to Scarlett once written; `<hash>` is the first
  eight hex digits of the archive's SHA-256. The current and the previous version of each theme are kept, nothing
  older.
- `index.json`: the one commit point, written to a temporary file and moved over the old one (as `state.json` is
  for the widget): for each installed theme its current and previous folders and when it was imported; the selected
  theme, the previous selection, and a pending selection while the Keep theme prompt is up. An empty or missing index
  means Scarlett Default. It is separate from `scarlett-settings.json`.
- `start.json`: the start marker (section 6), the theme a start began with and how many starts in a row did so
  without finishing. Kept apart from the index so a start doesn't rewrite the commit point.

One service (`ThemeStore`, free of XAML and tested) does every import, update, rollback and removal, one at a time.
Importing the same archive again (same ID and hash) says it is already installed. Importing another version of an
installed ID asks first, naming both versions, and says so when the new one is older.

**Official themes** are embedded in the app as Scarlett Default is (their assets as package content), listed first
with an Official mark, can't be removed, and update with Scarlett. Imported themes say "Publisher not verified". There
are two, listed in this order (`Extensions/OfficialThemes.cs`):

- **Scarlett Default** (`scarlett.default`): every screen's layout and every token's value; every other theme builds
  on it.
- **Blades** (`scarlett.blades`): builds on Scarlett Default and changes only the frame. Every tab but the open one
  folds into a tall blade at the screen's edge, and the open tab's panel sits between them (`tabStrip` with
  `style: blades` and a `tabPanel`, theme-authoring.md, section 4). It keeps Scarlett's accent, so the player's colour
  picks and Background choice apply as with Scarlett Default.

An imported theme may build on either. theme-check bundles both, as the app does.

### 2. The Themes page in Settings

The docs put it at **Settings → Extensions → Themes** in both Settings layouts. In phase 5 Extensions was a category
of its own (`ExtensionsSettingsRows`, ID `extensions`) after System, with one group of rows, `extensions.themes`; phase 6
added its Plugins group below it. Since then the themes are **Settings → Appearance → Themes**: the first group,
`appearance.theme`, of the Appearance category (ID `appearance`, second in both layouts, rail and hub order 25), which
also holds the colours, Home's look and the layouts (`AppearanceSettingsRows`); the plugins are a category of their own,
Settings → Plugins (ID `plugins`, rail 1050, hub 1150), and Restart in safe mode is at the end of Settings → System.
`ExtensionsSettingsRows` still registers the themes' group and the Plugins category.

| Row | Shows | A |
| --- | --- | --- |
| Section: Themes | | |
| One per theme, official first, then imported by name | Name; value "In use" or the version; detail: author, Official or Publisher not verified, and "Needs a newer Scarlett" or "Can't be used: N problems" when so. Beside it (`Preview`): the theme's `preview` picture, otherwise a schematic of where its shell layout puts the navigation, content and hints, drawn like `SettingsHub.Schematic`. | Opens the theme's page |
| Browse themes | "Themes from the Scarlett catalogue" | Opens the catalogue's grid ([Browse themes](#browse-themes)) |
| Import a theme | "From a .scarlett-theme file" | Opens the file browser |
| Reset theme | Only while a theme other than Scarlett Default is in use | Applies Scarlett Default, with the Keep theme prompt |
| Theme authoring | A switch, decision 7 | |

**A theme's page** (a page inside Settings, as the Language page is): its name, author, version, description, the
problems the validator found (errors first, each as file, field and sentence), and these rows: **Preview**, **Apply**
(not shown for the theme in use), **Export a copy**, **Go back to version X** (when a previous version is kept; asks
first), **Remove** (imported themes only; asks first, says it can't be undone; removing the theme in use applies
Scarlett Default first; a theme that comes with Scarlett says "Comes with Scarlett, so it can't be removed." in its
place).

**Import by file.** The controller-friendly file browser that adding games and Change program already use
(`AddGamePanels`), filtered to `.scarlett-theme` and opening in Downloads; touch and mouse work as on every page. Opening
a `.scarlett-theme` from File Explorer starts the same import through a file type association (handled in
`Program.Main` beside the protocol links). The import shows progress, then either the problems (the first 20, with a
count of the rest) and "This theme can't be imported", or a summary (name, author, version, Publisher not verified,
which screens it lays out, how many templates, tokens and assets) and **Install**. After installing it offers
**Preview**, **Apply** and **Later**.

The page is reached from Settings in the launcher. Opened from Settings over a game (through the in-game menu), the
theme rows still show, but Preview, Apply and Import say "Go back to Scarlett to change the theme", because a rebuild
over a running game's menu is not worth the risk.

**Home's tile style.** While the theme in use replaces the `home-tile` template, Settings → Appearance's Tile style row says
"Set by the theme" and is disabled; the saved `HomeTileStyle` is kept for when a theme without one returns.
Theme-supplied presets for that picker (extension-design.md) wait for a theme that needs them.

#### Browse themes

**Where and how it looks.** Settings → Appearance → Themes → **Browse themes**, above Import a theme. A full page inside
Settings (B goes back to the Themes rows) with the catalogue's themes as picture tiles, three across at the handheld size,
drawn by the Library's grid (`CoverGrid`, its captioned tile): each a 16:10 picture (the entry's thumb, or its first
screenshot) with the name under it, "By …" below that, and one mark at the right: Installed, Update, or the Scarlett
version it needs ("Needs 0.2.8"); a theme this Scarlett can't use is drawn dimmed. A opens a theme's page. Its first row,
with the cursor on it, is the one main action: **Install and preview**, **Update to X**, **Installed** (the theme's own
page) or, for a theme that needs a newer Scarlett, the same row blocked with that reason. The row has no line under it
but what it is doing ("Downloading Midnight · 40%") or why it can't. The facts follow: version, maker, "From the Scarlett
catalogue", and what it changes, in words on one line ("Colors and sizes", "Screens · Colors and sizes"; no counts,
nothing for what it leaves alone). The description and the screenshots show in the side pane; Y steps through the
pictures. The grid fills at once from the copy saved on the device, then asks the
catalogue and fills again only when what it shows changed. With nothing saved and the catalogue out of reach it says so,
and Y (or a button, by touch) asks again. The decisions are `CataloguePage` (tested); the rows are
`ExtensionsSettingsRows.Browse.cs`; the catalogue itself is `ThemeCatalogue` under `Scarlett/Extensions/Catalogue/`.

**Samples.** The catalogue's sample themes (the theme guide's examples) are listed only until the first real theme is
listed; while they are, each is marked "Sample" on its tile and on its page.

**What is checked.** Only HTTPS to the one origin, `https://eltarras.github.io/scarlett-catalogue/`, with no redirects
followed and no address the index gives that leaves it. A theme's file must have the size and SHA-256 the index lists
for it; then it goes through the same check as a hand-imported file (`ThemeStore.Check`, which treats every archive as
hostile), and its ID and version must be the entry's. Only then is it installed, as an import is, and the preview starts.
Pictures are kept in the catalogue's cache only when their SHA-256 matches the index and their header says they are a
still WebP no larger than 4096 pixels a side (read from the header, before anything decodes them). Text from the index
is capped in length and shown as plain text.

The origin is fixed in the build (`CatalogueRules.Origin`). Because redirects are refused, moving the catalogue's site
to another address (a custom domain on the Pages site, which makes the old address answer with a redirect) takes Browse
themes offline for every Scarlett already installed: the index address has to change in a Scarlett release that is out
before any such move.

**While it downloads.** The toast says the theme is downloading and how far it is, in steps of ten percent. B stops the
download and nothing is installed. Once the unpacking has begun it finishes (it can't be half done), the theme is
installed, and the preview starts only if the theme's page is still open. Choosing Install or Update while another is
still going says so. Nothing in Browse reads a file, hashes or parses on the UI thread: the saved index, the pictures'
cache and the downloads are all handled away from it (`ThemeCatalogue`).

**Updates.** An update is offered only for an installed copy that came from the catalogue (its file's hash is one the
index lists for that ID, now or earlier): an **Update to X** row on the theme's page, "Update to X available" under its
row in the list, a notice once per version ("Midnight 2.0.0 is available in Settings → Appearance", while update messages
are on) and the dot on Settings. Nothing updates by itself. A theme from the catalogue says "From the Scarlett catalogue"
in place of "Publisher not verified".

Updating the theme in use is a change of what is on screen, so it goes the way Apply does: the shell is built again in
the new version and the Keep theme prompt asks, with its countdown. The new version is installed *on trial*
(`ThemeStore.Install` with `onTrial`, noted as `trial` in the store's index) only once the shell can be built again and
just before it is, so when it can't be built now (a game starting, the menu over a game) nothing is installed and the
toast says why. Keep makes it the theme's version for good. Go back, the countdown reaching 0, Reset theme, or Scarlett
closing before an answer make the version before current again (`ThemeStore.GoBack`, `Select` and `BeginStart` roll a
trial back), so a version the player never kept can't take over at the next start. The version not kept stays on the
device as the theme's other version, and the update is offered again.

**Blocks.** The index can block a theme by ID or by file hash, as broken, malicious or withdrawn. A broken or malicious
one isn't listed, can't be imported by hand (the import page says "Blocked by the Scarlett catalogue" and has no Install
row; a hand import asks the catalogue for its index first when none was fetched lately, waiting four seconds at most,
and goes on with what the device holds when the catalogue is out of reach), and when installed its page says so, with **Reset theme** under it while it is in use, and its row in the list says
it is blocked. A notice says it once when the theme in use is blocked, whatever the update messages. Scarlett never
switches the theme by itself. A withdrawn theme is only said to be "No longer in the catalogue".

**Privacy.** Requests carry no identifier of the device or the player (a plain "Scarlett" user agent, no cookies) and
nothing about what is installed. The catalogue is asked when Browse themes is opened (at most every six hours unless the
player asks again), when a theme file is imported by hand (the same public index, by the same six-hour rule; nothing
about the file is sent), and, in the background beside the update check, only while an imported theme is installed: a
device with only the official themes never contacts it unless the player opens Browse themes or imports a theme.

**For development.** Debug builds only: a file named `dev-catalogue` in LocalState holding `offline` makes every request
fail; holding the full path of a folder, it serves the catalogue from there (`<folder>\v1\index.json` for the index, and
any other allowed address from the same relative path under the folder, never outside it). The catalogue's folder is
then `Catalogue-dev`, so a pretended index never mixes with a real one. Release builds have no such switch.

### 3. Applying a theme while Scarlett runs

This is the live rebuild that layout-renderer.md's choice 9 left to this phase (decision 1). Because tokens are read
when each element is built, applying a theme builds a new shell rather than redrawing the old one.

**When.** Only with the launcher in front and nothing in flight: no game starting (the loading screen), no control
switch running, no sign-in open, no in-game menu over a game. Games in Quick Resume stay frozen and untouched,
downloads go on (their services aren't the shell's), and the HUD and widget follow on their next paint or state write.

**What is saved** (`ShellState`, a plain record that can also be written to a file): the tab showing; for every tab
its cursor as the focus manager saves it (region ID, place, item focus ID) and its own pick (Home's game, the
Library's section, sort, filter and search text, the shelf and item on the Store and Game Pass, the friend picked);
the overlays open from the bottom up, each by ID (the game page by title and copy, the media viewer by index); and
Settings, by category ID and the page open in it (the theme's page, by theme ID). Other panels, the welcome tour and
the toast are closed first.

**What is kept and what is built again.** The feeds (`HomeFeed`, `LibraryFeed`, `StoreFeed`, `GamePassFeed`,
`FriendsFeed`), the contribution registry and the event bus's other subscribers are kept: they hold what is slow to
get back (the library grouped into titles, the catalogues, friends). They move out of `ShellPage` into a
`ShellSession` that `MainWindow` owns. The view models are built again with their views and restored by ID. This
differs from choice 9's "view models are untouched": today each surface makes its view model and is handed its XAML
parts in its constructor, so keeping the models would mean splitting every surface again for nothing a player sees,
and restoring by ID already covers it.

**The steps**, logged as `[Theme] <id> applied in … ms (save, tokens, build, restore)`:

1. Save the `ShellState`. Cover the window with a picture of the current screen, so nothing flashes.
2. Set every token static back to its compiled value, then apply the theme's values (so nothing a previous theme set
   lingers), resolve the accent family against the player's choices (decision 3), and install `TokenResources`
   again.
3. Tear the old `ShellPage` down: controller input stopped first (two pages listening would double every press),
   every subscription to a static event, timer and watcher it holds released, every rendered layout disposed,
   pictures let go. Every subscription the page and its surfaces make goes through one lifetime object the page
   owns, so the teardown can't miss one; a Debug build counts subscribers before and after.
4. Build a new `ShellPage` with the session and the theme, exactly as start-up does, and restore the `ShellState`:
   the same tab, overlays and cursors by ID, or where the new layout starts when it has no such region.
5. Fade the picture out over `durationNormal`.

If any step throws, Scarlett writes the `ShellState` and the previous theme to `LocalState\shell-state.json` and
restarts through `App.RestartApp`, which reads them back: the same path the language change uses, so a failed rebuild
still ends on a working screen.

### 4. Preview

Decision 2. **Preview** draws the whole launcher in the theme through the real renderer, with the player's own
library, and lets them move everywhere: tabs, the game page, the media viewer, the Library's sections, search,
Settings. Anything that would leave Scarlett or change something is held back by Scarlett: launching, resuming or
closing a game, installing, buying, uninstalling, signing in, power and performance changes, the control switch, the
in-game menu, and saving any setting. A held-back press shows a toast, "Not while previewing". The gate sits at the
few places these all pass (the shell's `IShellHost` launch, resume, close and install calls, `SettingsRowsBase.Saved`,
the power service's setters, opening the in-game menu), and the step's tests list each one.

Preview is the live rebuild of section 3 with the gate on and nothing written to the index. A bar along the top edge,
drawn by Scarlett above every overlay and never by the theme, says "Previewing <name>" and "View: Apply or leave".
View opens Scarlett's own dialog: **Apply** (goes on to the Keep theme prompt), **Keep looking**, **Leave** (rebuilds
the previous theme and returns to the theme's page). Two minutes without a press leaves the preview.

As built (step 8): the preview starts on Home. While the bar shows, the shell is drawn a little smaller below it,
laid out at its full size (`ThemePreview.BelowBar`), so the theme's own spacing shows as it is; Scarlett's background
fills the strips beside it, and toasts sit below the bar. View opens the dialog when it is let go having been pressed on its own (so View
held with ≡ for the recovery panel never opens it); V on a keyboard or a tap on the bar opens it too. A wake from sleep
counts as a press, and sleep pauses the Keep prompt's countdown. Quick access over Home opens, but its rows' changes
are held back; its Game tab and lists run actions that ask the gate one by one, so Home and Resume go on. A theme's
Preview rows change nothing, so another theme can be previewed from a preview. Apply from the dialog proposes the
theme without a second rebuild (the preview already shows it) and goes straight to the Keep prompt. The automatic
update waits while a preview or the prompt is on, and neither a preview nor a theme change begins while Scarlett's
update is downloading ("Wait for Scarlett's update"). Touch, mouse and keyboard are read from Windows' last-input
time at each look and counted by the time moving on, as it comes up to a second late and dated when it happened.
Preview on the theme being previewed opens its dialog. Input counts toward the two minutes only while Scarlett is in
front: any of its own windows, Quick access over Home included. When a library game comes to the front during a
preview, the preview ends as soon as Scarlett is in front again ("Went back to <name>"), leaving the player where they
came back to (the dialog's Leave and the two minutes go back to the theme's page); another program for a while
(Quick Settings, Game Bar, a maker's overlay, a pop-up) doesn't end it. The menu button over a game brings Scarlett to
the front instead of opening the menu, and Task View, Game Bar and Task Manager go on while Scarlett is behind. The gate is
`ThemePreview.Holds(PreviewGate)` (`Surfaces/Themes/ThemePreview.cs`), called where each action begins;
`ThemePreviewGateTests` lists every entry point and fails if one stops asking. Not held back: what Scarlett does on its
own (the automatic per-game power profile, the charge limit, lighting, background settings writes, plugin timers and
events) and device shortcuts that stay inside Scarlett (a screenshot, a recording, the touch keyboard, sleep, Quick
access); desktop controls are always held back, Task View, Game Bar (the shortcut and the Command Center button) and
Task Manager while Scarlett is in front. A theme for the store starts a preview with `ThemePreview.Start(id)` once
`ImportFile(path)` has installed it.

### 5. The Keep theme prompt

After Apply (from the theme's page, from the preview, after import, or Reset theme) the shell is rebuilt in the new
theme, the selection is written to the index as pending, and Scarlett's own dialog shows above everything: "Keep
<name>?", **Keep** and **Go back**, and "Going back in 15 s" counting down (decision 8). Keep makes the selection
final. Go back, B, Esc and the countdown rebuild the previous theme and clear the pending entry. If Scarlett ends
while the prompt is up, the next start uses the previous theme, as extension-design.md asks ("keep the previous
selection committed until the user confirms").

The prompt, the preview bar and its dialog, safe mode's page and the recovery panel are drawn from a small set of
compiled values (`RecoveryLook`, held equal to Scarlett Default's compiled tokens by a test), never from the token
statics, so no theme can make them unreadable.

### 6. Getting back from a broken theme

**At start.** `App` reads the index and loads the selected theme before the shell is built: an imported one through
`FolderPackageFiles`, an official one from the assembly, validated again (milliseconds, logged with the other
start-up stages). A theme that is missing, unreadable, fails validation or needs a newer Scarlett gives Scarlett
Default for this start, keeps the selection (an update of Scarlett or of the theme may fix it), and says so in a
toast and on the theme's row. Before building the shell Scarlett writes a start marker naming the theme; it is
cleared once the shell has been interactive for ten seconds. A start that finds the marker from two starts in a row
uses the previous theme, or Scarlett Default, and tells the player why. A start whose shell comes up behind another
window (Scarlett started again while a game kept the screen) doesn't count until Scarlett comes to the front.

**`--safe-mode`.** `Program.Main` reads it before anything else that depends on the theme. Safe mode starts with
Scarlett Default whatever the index says, loads no imported theme, and opens a compiled page: "Scarlett started in
safe mode" with **Reset theme** (select Scarlett Default; the theme stays installed), **Remove the theme**, **Continue
in safe mode** (this session only) and **Restart normally**. A second launch with `--safe-mode` while Scarlett runs is
redirected as now; the running instance restarts itself in safe mode. `App.RestartApp` gains the arguments to pass,
and Settings → Extensions gets **Restart in safe mode** (phase 6 renames it **Restart with extensions disabled**). The
row is now at the end of Settings → System.

**With only a controller** (decision 5): holding View and ≡ together for three seconds anywhere in the launcher opens
the compiled recovery panel, with **Reset theme** and **Cancel**. Both buttons stay global under every layout (a
layout can't unbind them), the panel is Scarlett's own, and it needs no restart. Together with the Keep theme
prompt, the contrast check and the start marker, a player whose theme draws badly can always get back.

### 7. Tokens for the overlay and the widget

Neither takes layouts. Each gets a subset of tokens, resolved by Scarlett, as data.

- **HUD** (`OverlayService`, in Scarlett's process): `accent`, `text`, `shade` (the pill behind the text),
  `overlayLight` (dim labels) and `callout`, read at every paint, as `accent` already is. The HUD's metric colours
  (`Palette.Hud`) and the store colours stay Scarlett's: they are data colours, as design-tokens.md keeps store colours
  out of themes.
- **Command Center widget** (UWP, its own process): `state.json` gains `theme`: the theme's ID and a revision, and the
  values as applied, already resolved against the player's choices: colours as `#AARRGGBB` (`background`,
  `surface`, `surfaceRaised`, `surfaceFocused`, `divider`, `text`, `textSecondary`, `textDim`, `accent`,
  `accentMuted`, `accentDim`, `focusRing`) and the radii in pixels. The widget checks each value, applies the good
  ones to its own compiled `Palette` and `Shape` (it compiles the same files, so the setters are its own), and builds
  again when the revision changes. The old `accent` and `highlight` choice IDs stay in the file for older widgets; a
  newer widget beside an older Scarlett finds no `theme` and keeps its defaults. No layouts, templates, fonts or
  pictures go to the widget in phase 5, so the "dedicated subfolder for referenced assets" of extension-design.md
  isn't needed yet.

This also mends a gap today: under the development theme the widget shows the player's accent, not the theme's.

### 8. The authoring kit

- **Schemas.** JSON Schemas (draft-07) for `manifest.json`, `theme.json`, a layout and a template, in
  `docs/theme-schema/` (`manifest.schema.json`, `theme.schema.json`, `layout.schema.json`, `template.schema.json`),
  generated by `tools/theme-check/ThemeSchemas.cs` from `LayoutCatalog` (node types and properties, surfaces with their
  feeds, actions and parts, token names by kind, item fields, states) and the fields the parser reads.
  `theme-check schemas docs/theme-schema` writes them, and a test fails when the files in the repository differ from
  what the catalog gives, as the translations check does. A schema says what one file can be checked for on its own:
  feeds, actions and parts are listed for every surface together, each with the surfaces it belongs to, and the
  validator still decides which surface's a layout may use, what the cursor can reach and which templates a theme has.
  Editors then complete names and flag unknown ones as the author types. Every file may name its schema in a
  top-level `"$schema"` field, which the parser skips without a word.
- **Validator.** `tools/theme-check`, a .NET console program with no WinUI that links the same XAML-free files the
  tests link (`Scarlett/Layout/…`, the archive reader included) and embeds Scarlett Default as the app does.
  `theme-check <folder>` prints each problem as `file: $.path: error|warning: sentence` and exits 1 on an error (0 with
  warnings only, 2 when it can't do what was asked). A folder is going to be imported, so it is held to an import's
  rules too (`ThemeImport.Validate`: no `scarlett.*` ID, an official base, a warning for a file nothing names); an
  official or development theme checked as itself is checked as Scarlett loads it. `theme-check <file.scarlett-theme>`
  runs `ThemeImport.Check`, the import's own checks, and an archive the reader refuses is that one line
  (`entry: $: error: why`, or `.scarlett-theme: $: …` for the file as a whole). `theme-check pack <folder> [--out
  <file>]` checks the folder and writes a `.scarlett-theme` with the manifest, theme.json, every layout and template
  theme.json names and any text file, only of the types and under the names the archive reader accepts (a named file
  it wouldn't is an error and nothing is written; pictures and fonts go in once theme.json can name them), in path
  order with one fixed time on every entry, so the same files always give the same archive. Any other file is named as
  left out. The archive is then opened again through `ThemeImport.Check` and kept only when that finds no error. An
  author runs it from a checkout with `dotnet run --project tools/theme-check -- <folder>`. The tests check the
  official themes through the same code, so CI does.
- **Reference.** Phase 4's finishing step writes the first draft of the authoring reference (node types, parts and
  their parameters, item fields). Phase 5 publishes it with the surface contracts and the schemas, and both official
  themes as sample sources.
- **Export a copy**, on every theme's page: asks for a name (`TextEntry`), makes the ID `user.<name>` (letters and
  digits, a number added if taken), and writes the theme's own files with everything it inherits from any base
  other than Scarlett Default copied in, `base` set to `scarlett.default`, `version` 1.0.0 and the new ID and name, to
  `Documents\Scarlett Themes\<id>\` as a folder and as `<id>.scarlett-theme` beside it. Exporting Scarlett Default
  gives the starting point: its layouts as written, with every part.
- **Hot reload for authors** (decision 7): with **Theme authoring** on, folders in `Documents\Scarlett Themes\` are
  listed on the Themes page with a Folder mark and can be applied as they are, without importing. The folder in use
  is watched; on each save Scarlett validates it and, when it has no errors, rebuilds the shell in it at once (no Keep
  theme prompt); when it has, the last good build stays and a compiled panel lists the problems by file and field
  until the next save. The Debug-only `dev-theme` switch stays as it is for Scarlett's own development.

### 9. The second official theme, as a requirement on the format

Its look is the owner's to design. To prove the format, it must:

- **Move the navigation** off the top header, for example to a rail down one side, so moving between the navigation
  and the content is Left and Right, purely from `shell.json`. Today `tabStrip` is the shell's own horizontal strip
  placed like a part; the format needs an `orientation` for it, and the header's buttons need to work along either
  axis.
- **Rearrange Home** without the carousel or with it somewhere else, with a template of its own in place of a
  built-in one (`home-tile` or `game-card`).
- **Rearrange the Library** (the rail and the grid somewhere else, a different number of columns), **the game page**
  (art, title, buttons and media in another arrangement) and **Settings** (the frame and its parts in another
  arrangement in both Settings layouts).
- Have a `tv` variant for at least the shell and Home.
- Set values in every token section, and use a picture and a font if decision 4 allows them.
- Pass the validator with no warnings, reach every Required action on every surface, and keep frame times on the Ally
  within run-to-run noise of Scarlett Default.
- Render the same, pixel for pixel in the VM, when exported, imported under a new ID and applied.

Whatever it needs that a part doesn't offer is a format addition made before it ships, so the format it proves is the
one authors get.

## Order of work

One pull request per step, each tried on the Ally before the next player-facing one, as in phases 2 and 4.

| # | Step | Files and areas | Needs from phase 4 | Before phase 4 finishes? |
| --- | --- | --- | --- | --- |
| 1 | **Archive reader and import checks.** `ZipPackageFiles`, the central-directory checks, the archive limits, reserved IDs, the API version range, the contrast check. Tests with crafted archives (traversal, links, bombs, duplicates under case folding, device names). | New `Scarlett/Layout/PackageArchive.cs` and `PackageLimits.cs`; `ThemeLoader.CheckManifest` and `LayoutValidator` (small additions); `Scarlett.Tests` | Step 1 (done) | Yes |
| 2 | **Theme store.** `ThemeStore`, `index.json`, staging, install, replace, roll back, remove, the official catalog, the start marker's logic. Free of XAML, tested. | New `Scarlett/Extensions/` (`ThemeStore.cs`, `ThemeIndex.cs`, `OfficialThemes.cs`); `Scarlett.Tests` | Step 1 | Yes, beside step 1 against its `IPackageFiles` |
| 3 | **Schemas and the validator program.** | New `tools/theme-check/`, `docs/theme-schema/`; a test in `Scarlett.Tests`; `Scarlett.sln` | The catalog as it stands; the schemas regenerate as steps 5 to 10 add parts | Yes |
| 4 | **HUD and widget tokens.** | `Services/OverlayService.cs`, `Services/CommandCenterBridge.cs`, `ScarlettWidget/MainPage.xaml.cs` | The accent family works now; the rest of the subset follows step 4 part C | Yes |
| 5 | **The Themes page, import and remove.** Extensions category, theme rows and page, import through the file browser, problems shown, Remove, Go back to version. Apply restarts Scarlett (`App.RestartApp`) until step 8 replaces it. | New `Surfaces/Settings/Rows/ExtensionsSettingsRows.cs`; `SettingsViewModel` (the ID); one registration in `ShellPage.xaml.cs`; `Strings/*/Resources.resw` | None (rows are contributions; step 9 converts the frame, not rows) | Yes, after 1 and 2 |
| 6 | **Start-up, safe mode and recovery.** `App` loads the selected theme for every arrangement from one place (`ActiveTheme`), the start marker, `--safe-mode`, `RestartApp` arguments, the compiled safe-mode page and recovery panel with the View and ≡ hold, `RecoveryLook`, the file type association. | `Program.cs`, `App.xaml.cs`, `Package.appxmanifest`, `Layout/Rendering/ShellArrangement.cs` and `HomeArrangement.cs`, new `Surfaces/Recovery/` | Step 4 part C (every token applied at start) | Yes, after part C; landing it early lets steps 5 to 10 read the theme from `ActiveTheme` as they convert each screen |
| 7 | **Live shell rebuild.** `ShellSession` (feeds, registry), `ShellState`, the lifetime object and teardown of `ShellPage` and every surface, the page made in code by `MainWindow`, the covering picture, the restart fallback. | `Pages/ShellPage*.cs`, `MainWindow.xaml(.cs)`, every surface's constructor and a `Dispose`, new `Surfaces/ShellSession.cs` | Steps 4 to 10: every screen drawn from its layout | No |
| 8 | **Preview and the Keep theme prompt.** The gate, the preview bar and dialog, the prompt, the pending selection; Apply moves from restart to the rebuild. | New `Surfaces/Themes/ThemePreview.cs` and `KeepThemePrompt.cs`; the shell's `IShellHost` calls; `SettingsRowsBase.Saved`; `ExtensionsSettingsRows.cs` | Through step 7 above | No |
| 9 | **Assets** (if decision 4 allows): `assets`, `fonts`, `image`'s `asset`, the picture and font checks, drawing them. | `LayoutParser`, `LayoutValidator`, `LayoutCatalog`, `Layout/Rendering/LayoutElements.cs`, `PackageArchive.cs` | Step 11, when the renderer's files stop moving | No |
| 10 | **The second official theme.** Its package, the format additions it needs (the vertical `tabStrip` first), its screenshots and frame times. | New `Scarlett/Themes/scarlett.<name>/`, `Scarlett.csproj`; catalog and renderer for the additions | Steps 4, 5, 8 and 9 converted (shell, Home, Library, game page, Settings) and step 11; the owner's visual design | The visual design can start now; the package after |
| 11 | **Author mode.** Export a copy, folder themes, the watcher, the problems panel. | `ExtensionsSettingsRows.cs`, `ThemeStore` (folder source), new `Surfaces/Themes/ThemeAuthoring.cs` | Through step 7 above | No |
| 12 | **Finish.** An exported and imported copy of the second theme against the bundled one, pixel for pixel; offline first start; an upgrade keeping the selection; both Settings layouts; a living-room PC; a mixed old and new widget; the published reference; the changelog. | Docs, tests, scripts | All of phase 4 | No |

**In parallel:** steps 1, 2, 3 and 4 touch no file in common and can be built at once now. Step 5 follows 1 and 2 and
can run beside 3 and 4. Step 6 shares `Program.cs` with nothing else in phase 5 but touches the arrangements phase 4
is changing, so it waits for step 4 part C and is best merged before steps 5 to 10 of phase 4 add more arrangements.
After phase 4: step 9 (format and renderer files) runs beside step 7 (shell, `MainWindow`, surfaces); step 8 and step
11 follow 7 and touch different files, so they can run together; step 10 follows 9.

## Decisions for the owner

**Agreed 2026-12-12: all eight as recommended** ("Agree with all eight"). One detail for decision 5, my choice: on a
living-room PC, pressing View and ≡ together already opens the menu. There the menu opens as before, and holding both
for three seconds still opens the recovery panel, which closes the menu. Before the hold is built it is checked
against the device buttons' holds, as the risks table says.

| # | Choice | Recommended | The other way |
| --- | --- | --- | --- |
| 1 | How Apply takes effect | A new shell in the same window, feeds kept, everything else rebuilt and restored by ID (section 3), about as long as the shell takes to build at start-up, with a restart as the fallback. Preview and author reload need this. | Restart Scarlett, as the language change does: proven and simple, but a few seconds each time, the Store and Game Pass catalogues fetched again, and Preview and hot reload would each cost a restart. |
| 2 | What Preview shows | The player's own library, with every action that leaves Scarlett or changes something held back (section 4). It shows how their games look in the theme. | A made-up demo library, as extension-design.md describes: nothing of the player's on screen, but a demo source is needed behind every feed (the Store and Game Pass are live catalogues) and demo artwork must ship. |
| 3 | A theme's colours and the player's colour choices | A theme that sets an accent adds a **Theme** entry to Settings → Appearance → Accent colour and selects it when applied; the player can pick another and that wins. The highlight stays the player's unless they pick Theme there too. Later revised: each theme keeps its own highlight and background picks (`Theming/ThemeColorPicks.cs`, saved by theme id; the old single highlight became Scarlett Default's), and a theme the player picked nothing for shows its own colour wherever it gives one (Theme for the highlight and the background family alike), Scarlett's defaults elsewhere. The accent stays one pick for every theme (`AccentColor`), and applying, resetting or going back to a theme no longer changes it: picked as Theme, each theme that gives an accent shows its own, and one that doesn't shows Scarlett's. (A build in between kept an accent for each theme too; its picks become the one pick on load, the selected theme's first, then Scarlett Default's.) The background is a choice of its own: Theme, Scarlett's dark greys or one of five dark tints (`Theming/BackgroundChoice.cs`; a tint's divider and border sit on brighter steps than Scarlett's own, so outlines stay easy to see), set over the theme's values when the shell is built, so choosing one builds the shell again. | The theme's colours always win while it is in use (how the development switch behaves today), or the player's always win and themes can't set the accent family. |
| 4 | Assets in the first release | Pictures (PNG, JPEG) and fonts (TTF, OTF), with the limits in section 1. Sounds later, with a playback path of their own. | JSON only: the smallest import surface, but no wallpaper, frame art or typeface, so themes differ less. Or sounds too now. |
| 5 | The controller route to Reset theme | Hold View and ≡ together for three seconds anywhere in the launcher: Scarlett's own recovery panel, no restart. Checked against the device button maps' holds first. | Only at start-up (hold a button while Scarlett starts), or only the automatic fallback and the Keep theme prompt. |
| 6 | How the Themes page looks | Drawn in the active theme like every Settings page, protected by the contrast check, the Keep theme prompt and the recovery panel. | Always in Scarlett Default's look, as modular-architecture.md's surface table says ("Scarlett-only"): safer, but a second copy of the Settings rows' drawing kept apart from the tokens. |
| 7 | Tools for theme authors in release builds | A **Theme authoring** switch on the Themes page: folder themes in Documents, reload on save, problems on screen. | Only the validator program and re-importing; hot reload stays in DevPreview (Debug builds), as modular-architecture.md has it, which community authors don't run. |
| 8 | The Keep theme prompt's timing | 15 seconds, cursor on **Keep**. The prompt is Scarlett's own, so the cursor always works there. | 30 seconds with the cursor on **Go back**, so a player who looks away is never left with a theme they didn't confirm. |

Not listed because the docs decide them: data only, full reskins, local imports only (since joined by
[Browse themes](#browse-themes)), the index apart from the
settings file, reserved `scarlett.*` IDs, Scarlett Default always available, rollback to the previous version, the
category being Settings → Extensions (since moved: the themes are under Settings → Appearance, the plugins under
Settings → Plugins).

## Where the docs disagree with each other or with the code

The design above follows the code where they differ.

- **Example IDs and the theme.json draft.** extension-design.md's examples use `root`, `home.recentGames`,
  `home.focusedGame` and `game.open`; the code has `variants`, `home.games`, `home.hero` and `home.open`.
  modular-architecture.md's `theme.json` draft (`typography`, `shape`, `motion`, `sounds`, `wallpaper`, `homeTiles`, a
  list of template files) was replaced by layout-renderer.md section 8 and the parser; phase 5's assets follow the
  parser's shape.
- **`hero` smart primitive.** modular-architecture.md lists one; the code has the hero as Home's parts.
- **Navigation.** extension-design.md makes spatial navigation primary with directional overrides; the code moves by
  named moves, with spatial moves left for phase 4's finishing step.
- **Onboarding.** extension-design.md lets themes lay out onboarding; modular-architecture.md and surface-contracts.md
  give it tokens only, as does this plan.
- **The theme picker's look.** modular-architecture.md calls it Scarlett-only with tokens ignored; extension-design.md
  puts it in Settings → Extensions with the usual rows. Decision 6.
- **Hot reload.** modular-architecture.md puts it in DevPreview, which only Debug builds read. Decision 7.
- **Choice 9's "view models untouched".** The code makes each view model inside its surface's constructor with its
  XAML parts, so the rebuild keeps the feeds and rebuilds the models (section 3).
- **The widget.** extension-design.md sends it validated theme descriptors and assets in a subfolder; the code sends
  `state.json` with the player's colour choice IDs, so the widget doesn't follow even the development theme's accent.
  Phase 5 sends resolved values in `state.json` (section 7).
- **API versions.** extension-design.md lets optional additions stay within an API version; the loader accepts
  exactly version 1. Section 1 gives the range.
- **A code comment.** `TokenValues` (`Layout/ThemeTokens.cs`) says `PackageTokens` is in
  `Layout/Rendering/PackageTokens.cs`; it is in `Layout/Rendering/LayoutTokens.cs`.

## Risks

| Risk | What limits it |
| --- | --- |
| Tearing `ShellPage` down leaves a subscription, a timer or controller input behind (double presses, leaks) | One lifetime object owns every subscription; Debug builds count subscribers before and after; twenty rebuilds in a row in the VM with memory and handles back to where they started; the restart fallback. |
| Preview lets an action through (a part's own code that launches or saves without passing the gate) | The gate sits where launching, saving and power changes already pass; the step's tests list each one; a part that bypasses them is found by walking every screen in preview. |
| A crafted archive escapes the checks (paths, links, sizes) | Everything is checked from the central directory and while inflating, before anything is written; validation runs again from the unpacked folder; tests with crafted archives; the loader's own path checks and refusal of links stay. |
| A theme is unreadable or hides something | The contrast check, reachability of Required actions, the Keep theme prompt, the compiled recovery panel and safe mode. |
| The parts and feeds freeze as a public contract before the second theme has tested them | Nothing is published until the second theme has used the parts it needs; additions stay inside an API version; a removal raises it. |
| An imported theme is slow (heavy templates, long lists without virtualisation) | The node, list and asset limits; frame times measured for the official themes; virtualised lists stay a later addition. |
| Fonts and pictures from LocalState don't load in the packaged app as they do in a Debug build | Step 9 is tried from the signed package on the Ally before the second theme depends on it (extension-design.md asks for this). |
| The View and ≡ hold clashes with a device's button map or a game's own use | It acts only in the launcher, never over a game, and is checked against the device buttons' holds before it is built. |
| The second theme waits on its visual design | The design can start now; steps 1 to 6 don't need it. |

## Progress

- **Step 1, archive reader and import checks** (branch `theme-archive`). `Layout/PackageLimits.cs` holds the limits
  table and the list of file types (extension, kind, largest size, most of a kind), so leaving pictures or fonts out of
  the first release is removing their lines. `Layout/PackageArchive.cs` reads a `.scarlett-theme` held in memory (at
  most 32 MiB, however long the stream says it is) and parses the ZIP's end record and central directory by hand rather
  than through `ZipArchive`, so every field is checked: no ZIP64, no split archive, nothing between the directory and
  the end record; per entry a name that is strict UTF-8 (or plain ASCII when the entry doesn't say UTF-8), passes
  `PackagePaths.IsSafe`, has none of `< > " | ? *`, no segment that is a device name (with any extension) or ends in a
  dot or space, at most 200 characters and 8 folders deep; not encrypted, stored or deflate only, not a link (a Unix
  mode other than file or folder, or the reparse-point attribute), a local header that agrees with the directory, data
  inside the file and not shared with another entry; no two names alike under upper-casing and composed Unicode, no
  name both a file and a folder; an allowed extension, its kind's size and count limits, at most 100 times its packed
  size, 64 MiB in all. The first failure refuses the whole file. `ZipPackageFiles` then inflates one entry at a time,
  into a buffer of the stated size (already within the limits), refuses an entry that gives more or fewer bytes than
  stated or a wrong CRC-32, counts what it really gets against the 64 MiB, and finds names as Windows would (ignoring
  case), so the archive reads as its unpacked folder does. `ThemeImport.Check` runs that, then
  `ThemeLoader.LoadAndValidate` over the archive with only official themes as bases (never a `scarlett.dev.*` one, even
  in Debug builds), then the import-only checks: no `scarlett.*` ID, an ID that can name a folder (64 characters at most, no device name
  as its first part), a base that is official (one message in place of
  the loader's "isn't installed"), and a warning for a JSON file, picture or font nothing in theme.json names.
  `ThemeImport.Validate` is the same over any `IPackageFiles`, for the unpacked folder. The loader reads API versions
  `LayoutLimits.MinApiVersion` to `ApiVersion` (both 1); a manifest or theme.json above that, or a manifest format
  above this Scarlett's, is reported with `LayoutProblem.NeedsNewerScarlett` (`ThemeLoadResult.NeedsNewerScarlett`)
  and nothing more of that package is read, so nothing in it is called unknown. `LayoutValidator` checks the contrast
  pairs on the colors as merged with the bases, falling back to Palette's compiled values for any the chain doesn't
  set, and reports a pair at the nearest theme.json that sets one of the two. An archive that needs a newer Scarlett
  can't be installed (it has an error); it is told apart for the page. Not done here: the manifest's `author`,
  `description` and `preview` (still warnings as unknown fields; they come with the Themes page), the picture and font
  header checks (step 9). Nothing in the app calls the new code, and Scarlett Default and the development package load
  exactly as before (both pass the contrast check). Verified: the app and tests compile; tests written for each crafted
  archive and a good one read from a folder and from the archive alike; not run here.
- **Step 2, theme store** (branch `theme-store`, on `theme-archive`). New `Scarlett/Extensions/`: `ThemeIndex`
  (`index.json` read and written by hand with `Utf8JsonWriter` and `JsonDocument`, a `format` number, entries whose ID
  isn't a package ID or is reserved, or whose folder isn't one the store makes, left out; damaged or missing means
  Scarlett Default), `OfficialThemes` (the official IDs in order, and a finder over the app's embedded packages that
  never returns a `scarlett.dev.*` one) and `ThemeStore`, which takes its folder and the official finder as
  parameters. `Check(stream)` gives an `ImportPlan` (new, the same archive, or another version with both versions and
  whether the new one is older); `Install(plan)` unpacks into `staging\<random>\` (each file read through
  `ZipPackageFiles`, written with `CreateNew` and flushed), validates the folder again with `ThemeImport.Validate`, moves
  it to `themes\<id>\<version>-<hash8>\`, then writes the index to `index.json.tmp`, flushes it and moves it over
  `index.json`; the replaced version becomes the previous one and the one before that is deleted after the write.
  Importing the kept previous version again swaps the two without unpacking. `RollBack`, `Remove` (official themes
  refused; the theme in use gives way to Scarlett Default in the same write), `Select`, `Propose` / `Keep` / `GoBack`
  (the pending selection), `List` (official first, then imported by name), `Open`, `Load`. Every operation holds one
  lock. A failure the store sees (an `IOException` or refused access while unpacking, moving or writing the index)
  deletes what it made and leaves the index as it was; Scarlett ending half-way leaves at most a staging folder, a
  version folder the index doesn't name or `index.json.tmp`, which `CleanUp` (for start-up) deletes; with a damaged
  index it deletes no installed folder. `BeginStart` drops a pending selection, keeps a count of unfinished starts in
  `start.json`, and on the third start after two unfinished ones selects the previous selection (or Scarlett Default)
  with no previous kept, so a failing fallback goes to Scarlett Default rather than back; `ShellInteractive` clears the
  marker. An archive that needs a newer Scarlett is not installed. Nothing in the app constructs the store yet.
  Verified: the app and tests compile; tests written for each operation, each way one stops half-way, a damaged or
  missing index and the official themes; not run here.
- **Step 3, schemas and the validator program** (branch `theme-check`). `tools/theme-check/` is a .NET 9 console
  program (`theme-check.csproj`, `Program.cs`, `ThemeCheck.cs`, `ThemeSchemas.cs`) linking the loader, parser,
  catalog, validator and package files from `Scarlett/Layout/`, with Scarlett Default embedded under the app's resource
  names; it is in `Scarlett.sln` as an Any CPU project, and CI, which builds the app, the widget and the tests by their
  own project files, doesn't build it. The four schemas in `docs/theme-schema/` are generated, not written: nodes
  check their type's own properties (a type available only on some surfaces takes only what they allow, and the
  carousel only Home's values), every common field the parser reads, `when` (with a feed's words), moves and `focus`;
  theme.json checks token names by section and their values, built-in template names and surfaces. The tests
  (`ThemeSchemaTests`, `ThemeCheckTests`) hold the committed schemas to the generator, validate both bundled packages
  against them with JsonSchema.Net (a test-only package), hold every field the schemas give to the parser and the ID,
  color and star patterns to the code, check that theme-check reports the bundled themes exactly as the loader does
  and a folder of known mistakes by file, field and the validator's sentence, and that packing is selective and
  reproducible. Nothing in the app changed and nothing a player sees changed. Verified: the app, the tests and the tool
  build with no new warnings, `theme-check --help` and the check of both bundled themes run in the VM (no problems),
  and the schemas were written by the tool itself. Not verified: the unit tests were not run, and the schemas were not
  tried in an editor.
- **Step 3, the archive side** (branch `theme-check`, rebased on `theme-store`). theme-check links `PackageLimits.cs`
  and `PackageArchive.cs`: it checks a `.scarlett-theme` with `ThemeImport.Check`, reporting the reader's refusal in
  the same one-line form; a folder that isn't one of Scarlett's own is held to the import-only rules; `pack` takes only
  the file types and names the reader accepts, reopens what it wrote through `ThemeImport.Check`, and deletes it and
  exits 1 on any error, so an official theme (whose ID an import refuses) can't be packed as itself. The parser skips a
  top-level `"$schema"` field in manifest, theme, layout and template files, and every schema lists it; theme.json's and
  the manifest's `apiVersion` is the range `MinApiVersion` to `ApiVersion`. The schemas were written again by the tool.
  Nothing a player sees changed. Verified: the app, the tests and the tool build with no new warnings; in the VM both
  bundled themes check with no problems, a copy of Scarlett Default under another ID packs and the archive checks with
  no problems, and packing a bundled theme as itself is refused at its ID. Not verified: the unit tests were not run.
- **Step 5, the Themes page, import and remove** (branch `themes-page`). Settings → Extensions (`extensions`, rail 1050,
  hub 1150) has one group, `extensions.themes` (`Surfaces/Settings/Rows/ExtensionsSettingsRows.cs`): every theme, official
  first and then imported by name, with "In use" or its version, "By <author>" and Official or Publisher not verified,
  and "Needs a newer Scarlett" or "Can't be used: N problems" under it; Import a theme; Reset theme while another theme
  is in use. A theme's page lists its version, maker, publisher and status, then Apply (asks, selects the theme with
  `ThemeStore.Select` and restarts through `App.RestartApp`), Go back to version X (asks; the theme in use restarts),
  Remove (imported only; asks and says it can't be undone; the theme in use gives way to Scarlett Default and Scarlett
  restarts), and its problems, errors first, each as the checks' sentence with the file and field. Import opens the
  add-game file browser (`AddGamePanels.BrowseForFile`, now able to start in a folder) in Downloads, filtered to
  `.scarlett-theme`; the archive is checked off the UI thread and its page says whether it is new, already installed,
  another or an older version (both versions named), or can't be imported (the first 20 problems and a count of the
  rest), with what it changes and Install, then Apply or Later. The page's rules are `Extensions/ThemePage.cs`, free of
  XAML. The manifest's `author` (60 characters) and `description` (300) are read, cleaned of control characters and
  bidirectional overrides, and cut with a warning when longer; the schema lists them. Decision 3:
  `Theming/ThemeColorChoice.cs` adds a Theme entry, saved as `theme`, first among Settings → System's accent choices
  while the theme in use sets an accent (and among the highlight's while it sets `focusRing`); Apply selects it for a
  theme with an accent; `Appearance` shows the theme's accent family and highlight only where the player picked Theme,
  and the widget is sent only those. Left for later steps: the preview picture and schematic beside a theme's row,
  Preview, the Keep theme prompt, Export a copy, Theme authoring, "Go back to Scarlett" over a game, the file type
  association. Verified: the app and tests compile; tests written for the page's rules and the colour entry; not run
  here.
- **Step 6, start-up, safe mode and recovery** (branch `themes-startup`). `Extensions/ThemeStart.cs` (free of WinUI)
  decides a start's theme once: safe mode gives Scarlett Default and touches nothing; a Debug build's `dev-theme` wins
  over the store as before; a store with no index, or Scarlett Default selected with nothing pending, gives Scarlett
  Default with no file written (so a start with nothing imported does what it did); otherwise `BeginStart` picks the
  theme and writes the marker, and `ThemeStore.Load` validates it again, a theme that can't be used giving Scarlett
  Default for that start with the selection kept. `ActiveTheme` (`ActiveTheme.Start.cs`) runs it in `App.OnLaunched`
  before the token values, keeps the load (`Loaded`, `Start`, `NotUsedAtStart` for the theme's row) and loads Scarlett
  Default once for every arrangement (`ScarlettDefault(timings)`, which `ShellArrangement` and Home's fallback use in
  place of their own loads); `PackageTokens.ApplyAtStart` takes the load. The shell draws the frame and Home from the
  start's theme as the development switch did. The marker is cleared ten seconds after the shell first comes to the
  front, with `CleanUp` off the UI thread; a theme not drawn is named in a toast. `--safe-mode` (`StartArguments`) is
  read in `Program.Main`; a redirected launch carrying it restarts the running Scarlett in safe mode;
  `App.RestartApp(arguments)` passes it; `ActiveTheme.RestartInSafeMode()` is for Settings. Safe mode's page and the
  recovery panel are `Surfaces/Recovery/RecoveryCard.cs`, drawn in code from `RecoveryLook` (held to the compiled
  tokens by a test). The hold (`RecoveryHold`) is counted in `ControllerInput`'s poll, only while the shell says the
  launcher is in front and nothing is over a game, starting, switching or asleep; the presses keep their own actions
  and the panel closes the menu and panels they opened. `.scarlett-theme` is associated with Scarlett; an opened file
  goes to `ActiveTheme.ImportRequested`. Not done: an app execution alias for typing `scarlett --safe-mode` (the
  manifest validator in the build tools crashes on one). Verified: the app and tests build; tests written; not run, and
  nothing tried in the VM or on a device.
- **Step 7, applying a theme without a restart** (branch `themes-live`). `Surfaces/ShellSession.cs` is owned by
  MainWindow and outlives a page: the five feeds, the contribution registry and the toast, with hooks the feeds call
  through (cleared by the page that set them, so no feed holds an old page). `Surfaces/ShellLifetime.cs` (free of WinUI)
  is the page's one lifetime object: every static event subscription, timer, watcher and static callback of the page
  and its screens goes through `On`, `Add` or `Defer`, released last first, each release on its own. Controls that
  subscribe themselves keep doing so with Loaded/Unloaded; `CatalogSearchBar` gained `Release`. MainWindow makes the
  page in code (`ShellPageControl` is a property, `CreateShell` subscribes MainWindow's handlers on each page); the
  constructor starts the app-wide services only for the first page. `MainWindow.Rebuild.cs` runs the five steps:
  `ShellPage.SaveState` (`Surfaces/ShellState.cs`, a JSON record), the controller held, a `RenderTargetBitmap` picture
  of the window over everything (the background colour when it can't be taken); `ActiveTheme.UseForRebuild`
  (`ThemeStart.ForRebuild` loads and validates again, Scarlett Default with the reason when the theme can't be used, no
  marker), `PackageTokens.ApplyLive` (every token back to the compiled values snapshotted in `LayoutTokens`, then the
  theme's; the accent family is re-applied by the new page as at start, decision 3), `TokenResources.Install` again
  (now safe to repeat: the shared accent brushes are kept); `ShellPage.TearDown` (controller first, then panels, tour,
  toast, recovery card, menus, loading window, the lifetime, rendered layouts, and Scarlett's own contributions out of
  the registry); a new page and `RestoreState`; the picture fades over durationNormal; `[Theme] <id> applied in … ms
  (save, tokens, build, restore)`. When: `ShellRebuildRules` (free of WinUI) allows it only with the launcher in front
  and no game starting, control switch, sign-in (`SignInPanels.Busy`), menu over a game, sleep or rebuild in flight;
  otherwise Apply's toast says why and nothing is selected. A step that throws: `LocalState\shell-state.json` gets the
  state and the previous theme and Scarlett restarts (`App.RestartApp`); the next start takes the file once, deletes
  it, puts the player back and says so. With a game running or frozen it first tries the previous theme again live,
  since there may be no screen to ask on. Apply, Reset (recovery panel), Go back and Remove of the theme in use are
  live; Restart in safe mode, Restart normally (safe mode's page) and Restart now after installing a new version of the
  theme in use still restart and, with a game running or frozen, ask first and say the game isn't closed. Debug builds
  log the page's subscriptions and every static event's handler count (`SubscriberCounts`) around each rebuild; F10 on
  the launcher rebuilds twenty times in a row and logs memory, handles and counts before and after. Restored by ID:
  the tab (Home when it is hidden now), the cursor's region and place (on Home the same game), the Library's section,
  sort, store filter and search, the game page (a library game by key or a Store product), the menu over Home, Settings
  at its category and row, and the theme's page by theme ID. Not restored: the media viewer (closed), the menu over
  Home's own tab (it opens on its first), the picks inside the Store, Game Pass and Friends and the Library's focused
  tile (each tab's pick is saved, but the new tabs start where their layout starts), panels, the tour and the toast
  (closed first by design), anything a theme's layout no longer has (falls back to where it starts; logged). Unverified:
  nothing has been seen on screen; the build and tests pass (tests for the state round trip, the state file, the rule
  and the lifetime), but no rebuild has run in the VM or on a device, so the picture, the fade, focus after a rebuild,
  the leak check's numbers and the fallback restart are untried.
- **Step 8, Preview and the Keep theme prompt** (branch `theme-preview`). `Surfaces/Themes/ThemePreview.cs` is the
  gate (`PreviewGate`, `Holds`, `Start`, `RowChanges`). `Surfaces/Themes/ThemeTrialFlow.cs` (free of WinUI, tested)
  holds the decisions: which stage follows which event (none, previewing, asking), what each way out draws and where it
  lands, the two minutes (`PreviewIdle`) and the 15 s countdown (`KeepPromptClock`), and what the restart after a failed
  rebuild says. `MainWindow.Preview.cs` carries them out on the rebuild of step 7 (the rebuild calls, the store's
  writes, a 250 ms clock). `Surfaces/Themes/PreviewScreens.cs` holds the page's `PreviewBar`, `PreviewDialog` and
  `KeepThemePrompt`, drawn from `RecoveryLook` on layers 90000 and 95000, below the recovery panel;
  `ShellPage.Preview.cs` only wires them to the page's root, controller reader and input chain. Apply, Reset theme and
  import's Apply go through `ThemeChange.Propose`: the theme is selected as pending (`ThemeStore.Propose`), this start
  is set aside (`ThemeStore.SetStartAside`: the marker keeps the unfinished starts before it, and a crash meanwhile
  counts against no theme; it is set aside once the pending entry is written), and the next start after a crash takes
  the previous theme. A preview's or a prompt's
  rebuild that fails and restarts Scarlett says so at the next start (`ShellStateFile` keeps the purpose; Leave's and
  Go back's rebuilds have the plain text). Verified in
  the VM (Debug, ARM64): Scarlett Default ↔ Blades, both Settings layouts — the bar, the dialog, Apply, the prompt
  counting down and going back on its own, each rebuild about 250 ms. Not tried: a device, a game coming to the front
  during a preview, a theme that draws badly, the recovery hold during a preview, sleep during the prompt, a crash with
  the prompt up.