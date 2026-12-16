# Modular Scarlett: plugins and themes

Status: written 2026-12-07 as a draft for discussion. Phases 1 and 2 are built and shipped (0.2.2, 0.2.3); phase 3 is
done apart from what its Progress notes leave for later (`gamemenu.tile`, `hud.metric` and the registry's change
notice; `home.shelf` came with phase 4's last step). Phase 4 has started: its design is agreed, its first three steps are built (Home is drawn from its layout, and
in Debug builds a development theme draws Home as a list and switches with Scarlett Default while it runs) and so is
the first two parts of step 4 (the frame around every screen is drawn from its layout, and the cursor moves by the
layouts' named moves through one focus manager; [layout-renderer.md](layout-renderer.md)). Phase 5 has started ([theme-packages.md](theme-packages.md)), and so has phase 6 ([plugins.md](plugins.md)).

This document covers the refactor that has to come first, the layers it creates, what themes and plugins can
change at each stage, and the order to ship it in. [extension-design.md](extension-design.md) covers package
format, install/rollback, consent and safe mode in detail. This plan keeps those parts and changes the order and
the plugin runtime (see [Where this differs from extension-design.md](#where-this-differs-from-extension-designmd)).

## Where the code is today

| Area | State | What it means for modularity |
| --- | --- | --- |
| Launcher | `ShellPage` is one partial class across 24 files, about 10,200 lines and 200 fields. | Every screen can reach every other screen's state, so nothing can be swapped or added from outside. |
| Navigation | Tabs are a fixed `enum Tab { Home, Library, GamePass, Store, Friends }` with 18 `switch`/`case` sites. Visibility comes from `HideGamePass`, `HideStore` and `HideFriends`. | A new tab means editing the enum and every switch. |
| Input | `OnPad` checks a chain of flags in order: sleep, tour, panels, `_menuOpen`, `_mediaOpen`, `_pageOpen`, search, then the tab. | Overlays can't be added without editing that chain. |
| Look | 122 `FromArgb` calls in C#, about 70 hex colors in XAML, literal font sizes (`FontSize = 13` alone appears 28 times) and geometry constants such as `FocusH` and `TileGap`. `App.xaml` defines no app resources. | Nothing can be reskinned without editing code. |
| Home look | `HomeTheme` is a record with presets picked through `HomeTileStyle`. | This is already the right shape for theme-provided presets. |
| Lists and settings | `PadRow`, `PadList`, `PadPanel` and `SettingsView.Category` are already data-driven: a row is a label, a value and some callbacks. | Plugins can describe settings and menus as data and Scarlett renders them, keeping controller navigation consistent. |
| Services | About 97 static service classes. | They're fine internally, but they aren't an API. Plugins must never call them directly. |
| Other surfaces | The HUD is a raw Win32 window in `OverlayService`. The Command Center widget is a separate UWP app reached through `CommandCenterBridge`. | Each one can only take a subset of a theme, sent to it as data. |

## Principles

1. **Built-ins use the same seams as extensions.** Home, Library, Store and the rest register through the
   contribution registry, and Scarlett Default is a theme package. If a built-in feature can't be expressed
   through the API, the API isn't finished.
2. **Plugins provide data and actions, and Scarlett renders them.** Plugins never ship XAML or draw pixels in the
   launcher. They return rows, game lists, cards and toasts that Scarlett renders with its own controls. Controller
   focus, theming, scaling, localization and accessibility then work everywhere without plugins having to get them
   right.
3. **The public API uses stable IDs.** It refers to surfaces, actions, fields and tokens as strings like
   `home.recentGames`, `game.launch` and `color.accent`. It never exposes CLR types, XAML names or service classes,
   so Scarlett's internals can keep changing.
4. **Every stage ships something useful and visually changes nothing by accident.** The refactor phases are
   zero-diff on screen.
5. **Scarlett keeps control of safety.** Consent, theme recovery, launch confirmation, power controls and
   Quick Resume stay host-only.

## Target architecture

```
┌────────────────────────────────────────────────────────────────────┐
│ Extensions     theme packages (.scarlett-theme)  plugins (.scarlett-plugin) │
├────────────────────────────────────────────────────────────────────┤
│ Presentation   tokens → component styles → surface layouts          │
├────────────────────────────────────────────────────────────────────┤
│ Contributions  registry: tabs, shelves, game actions, settings,     │
│                in-game menu tiles, HUD metrics, collections, events │
├────────────────────────────────────────────────────────────────────┤
│ Host API       stable IDs + DTOs: GameInfo, actions, event bus      │
├────────────────────────────────────────────────────────────────────┤
│ Core           LibraryService, PowerService, QuickResume, … (internal)│
└────────────────────────────────────────────────────────────────────┘
```

### 1. Surfaces and the surface stack (internal)

Each screen becomes a class with its own state, replacing a region of `ShellPage`:

```csharp
internal interface ISurface
{
    string Id { get; }                       // "home", "library", "game-page", "game-menu", "settings", …
    FrameworkElement View { get; }
    void Activate(SurfaceContext context);   // navigation args, the focused game, the restored focus ID
    void Deactivate();
    bool HandleInput(PadButton button);      // true = handled
    string? FocusId { get; }                 // logical focus, so theme swaps and resume can restore it
}
```

`ShellHost` (what remains of `ShellPage`) owns the frame, the clock, the tab strip and a `SurfaceStack`. Input goes
to the top of the stack and falls through if not handled. Panels, the game page, media and the game menu become
pushed surfaces. That replaces the flag chain in `OnPad`, and any number of overlays can then be added, including
plugin pages.

Shared state that currently lives in `ShellPage` fields (focused game, recent list, Quick Resume entries) moves
into small observable stores such as `HomeFeed` and `SelectionState`. Surfaces read those stores and don't read
each other.

Because themes replace layouts from the first release, every surface is split into two parts:

- **A view model** that exposes everything the screen shows as data feeds with stable IDs (`home.recentGames`,
  `home.focusedGame`, `library.games`, `game.title`, `game.coverArt`, `game.playTime`, `device.battery`, …) and
  everything the screen does as actions with stable IDs (`game.open`, `game.launch`, `game.options`, `nav.next`,
  `system.open`, …). The view model holds no XAML.
- **A view** that the layout renderer builds from the active theme's layout for that surface. Scarlett Default's
  layout for each surface reproduces today's screen exactly.

The surface ID, its data feeds and its actions form that surface's contract ([reference](surface-contracts.md)). A
theme can use any of them and can leave out anything optional, but it can't add new data or actions.

### 2. Contribution registry

There's one registry that built-ins fill at startup and plugins fill once they're enabled. Each contribution has
an ID, an owner (`scarlett` or a plugin ID), an order hint and a visibility predicate.

| Contribution point | Built-ins that move onto it | Open to plugins | Permission needed |
| --- | --- | --- | --- |
| `nav.tab` | Home, Library, Game Pass, Store, Friends. The `Hide*` settings become tab visibility. | Later, as declarative pages | `ui.page` |
| `home.shelf` | Recent games row, Quick Resume, living-room rows | v1 | `library.read` |
| `library.collection` | The Library rail's game lists (Installed, All games, Emulated, Apps, Hidden); the store filter stays a filter inside them | v1 | `library.read` |
| `game.action` | Options menu (≡) | v1 | `library.read`, plus `game.launch` if it launches |
| `gamepage.action` | The game page's buttons after the main one: the store picker, ≡ Options, Pause and Cancel | Later, once the layout renderer can draw a plugin's button | `library.read` |
| `gamepage.performance.tile` | The game page's Performance strip: Game preset, the power on battery and plugged in, the frame rate limit, the display, graphics, fan and CPU | Later, once the layout renderer can draw a plugin's tile | `library.read` |
| `settings.category` / `settings.rows` | Every Settings category | v1, a plugin's own settings page | none |
| `gamemenu.tile` | In-game menu entries (More, Game Bar, Task View, …) | v1.1 | `ingame.menu` |
| `hud.metric` | FPS, power, temperature and other HUD lines | v1.1 | `ingame.hud` |
| `events` | `game.started`, `game.exited`, `game.suspended`, `game.resumed`, `library.changed`, `device.sleep`, `device.wake` ([reference](host-events.md)) | v1 | `library.read` for game events |
| `library.source`, `artwork.provider` | Steam, Epic, Xbox, manual; SteamGridDB | Later, after a separate data review | separate |

Plugin UI uses the same schema the built-ins use. Scarlett already renders that schema:

```json
{ "type": "rows", "rows": [
  { "section": "Backlog" },
  { "label": "Pick for me", "detail": "A random unplayed game", "action": "pick" },
  { "label": "Include demos", "toggle": "includeDemos" },
  { "label": "Session length", "choice": "length", "options": ["Short", "Medium", "Long"] }
]}
```

A plugin can also return `{ "type": "games", "ids": [...] }`, which `CoverGrid` renders, or a `card` with text and
one image, or a `toast`.

### 3. Themes: tokens, components and layouts

**Decided 2026-12-07: the first theme release supports full layout reskins.** A theme has three layers, and it can
override any one of them, any mix, or all three. Anything it leaves out comes from its `base` theme.

| Layer | What a theme supplies | How Scarlett applies it |
| --- | --- | --- |
| **Tokens and assets** | Color roles (background, surface, accent, focus ring, text levels, dividers, success/warning), type ramp and font files, spacing scale, corner radii, focus ring style, motion durations and easing, UI sounds, wallpapers, Home tile presets (`HomeTheme` entries) | One `Tokens` object replaces every hard-coded color, size and duration. |
| **Component templates** | Named templates such as `game-card`, `game-list-row`, `pad-row`, `panel`, `tab-strip`, `toast`, `empty-state` and `focus-visual`, built from primitives, with visual states for focused, selected, pressed and disabled | Scarlett Default supplies every template under the same names. A theme replaces one by defining a template with that name. |
| **Surface layouts** | One layout per surface, built from primitives and templates and bound to that surface's data and action IDs, with optional handheld and TV variants | The layout renderer builds the surface's view from it. |

#### Primitives

The renderer offers two kinds of building blocks:

- **Basic primitives:** `grid`, `stack`, `layer`, `scroll`, `text`, `image`, `shape`, `spacer`, and `template`
  (which places a component template).
- **Smart primitives:** `carousel`, `coverGrid`, `list`, `padList`, `tabStrip`, `hero`, `clock` and `statusArea`.
  Each wraps an existing Scarlett control with its motion, virtualization and controller input. For example,
  `carousel` is today's Home row with `HomeRowMotion`, `coverGrid` is `CoverGrid`, and `padList` is `PadList`.
  Themes set their parameters (orientation, tile template, spacing, focus scale, motion speed) and where they sit.

Scarlett Default's layouts are made mostly of smart primitives wrapping today's controls. That way the default look
and feel stay exactly as they are, and an author can still move, resize, regroup, replace or drop each piece.
Authors who want something completely different build it from basic primitives and templates.

#### Focus and input

Smart primitives handle controller input inside themselves, for example left and right within a carousel. A
spatial focus manager moves focus between focusable regions from the real on-screen layout, and layouts can add
explicit up, down, left and right targets. LB/RB, ≡, View and B stay global. Before a theme is applied, the
validator checks that each surface's required actions can be reached with a controller, including Settings, Back
and launching a game.

#### Surfaces themes can lay out in the first release

| Surface | First release |
| --- | --- |
| App shell (navigation position and order, header, status area, controller hints, backgrounds, transitions) | Layout |
| Home, Library, game page and media, Game Pass, Store, Friends | Layout |
| Settings frame, side panels (options, system, pickers), in-game menu | Layout |
| Onboarding, sleep screen, living-room overlays | Tokens only |
| Performance HUD (`OverlayService`), Command Center widget | Token subset sent as data |
| Theme picker, Keep theme prompt, consent, safe mode, error recovery | Scarlett-only. Tokens are ignored, so these always work. |

Tokens-only surfaces can get layouts in later API versions without breaking existing themes.

#### Theme files

`theme.json` defines tokens and points to template and layout files:

```json
{
  "apiVersion": 1,
  "base": "scarlett.default",
  "colors": { "background": "#0E100F", "surface": "#1A1D1B", "accent": "#E0313B", "focusRing": "#FFFFFF",
              "text": "#FFFFFF", "textSecondary": "#B3FFFFFF", "divider": "#2C312D" },
  "typography": { "family": "fonts/Inter.ttf#Inter", "scale": { "caption": 12, "body": 14, "subtitle": 16, "title": 21, "display": 28 } },
  "shape": { "radiusSmall": 6, "radiusMedium": 8, "radiusLarge": 12, "focusRingWidth": 2 },
  "motion": { "speed": 1.0, "tileEase": 13, "ringEase": 18 },
  "sounds": { "move": "sounds/move.wav", "select": "sounds/select.wav" },
  "wallpaper": { "home": "art/home.jpg", "dim": 0.45 },
  "homeTiles": [ { "id": "example.poster", "title": "Poster", "restingArt": "portrait", "focusedArt": "wide" } ],
  "templates": ["templates/game-list-row.json", "templates/game-details-pane.json"],
  "layouts": { "shell": "layouts/shell.json", "home": "layouts/home.json", "library": "layouts/library.json" }
}
```

A Home layout that replaces the horizontal row with a vertical list and a details pane:

```json
{
  "surface": "home",
  "variants": {
    "default": {
      "type": "grid", "columns": ["2*", "3*"],
      "children": [
        { "type": "list", "id": "recent", "column": 0, "items": "home.recentGames",
          "itemTemplate": "game-list-row", "activate": "game.open" },
        { "type": "template", "column": 1, "name": "game-details-pane", "data": "home.focusedGame" }
      ]
    },
    "tv": { "type": "carousel", "id": "recent", "items": "home.recentGames", "tileTemplate": "game-card",
            "activate": "game.open", "focusScale": 1.4 }
  }
}
```

Windows contrast themes, reduced motion and the sound setting take precedence over the theme. Before applying a
theme, Scarlett validates the whole package: references, required actions, controller reachability, and limits on
layout depth, node count, asset size, decode cost, font and sound size, and motion duration. Applying a theme
rebuilds the shell from the new theme instead of updating it in place. That keeps the per-frame Home animation
free of lookups, and route, selection, focus and scroll are restored by logical ID. Themes contain only data and
assets. They can't run code, supply launch targets or replace Scarlett-only screens.

### 4. Plugin runtime

**Decided 2026-12-07: sandboxed JavaScript ([Jint](https://github.com/sebastienros/jint), BSD-2) running on a
worker thread, with the API above as its only way out.**

| Option | Upside | Downside |
| --- | --- | --- |
| **Sandboxed JS (Jint)** *(chosen)* | One file works on x64, ARM64 and x86. Easy to write. No CLR access unless Scarlett exposes it. Has built-in limits on time, statement count, memory and recursion. No AppContainer work. | Slower than native code, which doesn't matter for collections, actions and shelves. In-process, so the limits and a watchdog are the isolation. |
| Per-architecture executables in an AppContainer (extension-design.md) | Strongest isolation. Any language. | Authors build and ship up to three binaries. Running an AppContainer from inside the MSIX is unproven. Biggest engineering cost before the first plugin works. |
| In-process .NET assemblies | Fastest, full power | No isolation at all: a plugin can crash Scarlett or read anything. Not acceptable for community code. |

The message contract (JSON requests and replies, opaque request-scoped game IDs) is the same either way, so
out-of-process executables can be added later for heavy plugins without changing the API.

The host gives a plugin:
- `scarlett.library.visibleGames()`: projected rows (opaque ID, title, source, installed, played, last played, play time). It needs `library.read`.
- `scarlett.storage`: a private key-value store with a size cap.
- `scarlett.fetch(url)`: only to domains declared in the manifest (`"network": ["howlongtobeat.com"]`). The user sees those domains when enabling the plugin.
- `scarlett.ui.*`: register contributions and return rows, games, cards and toasts.
- `scarlett.events.on(...)`.
- `scarlett.actions.run("game.open", id)`. `game.launch` needs its permission and always goes through Scarlett's own launch path.

There's no file system access, no process launch, and no access to Quick Resume, accounts or tokens. Power (TDP and
performance mode within the device's safe range) is reachable only through the `hook.power` hook, approved on its own
(decided 2026-12-12; [plugins.md](plugins.md)).

Limits per call: time budget (for example 250 ms for UI callbacks and 10 s for background work), memory cap,
reply size cap. A plugin that breaks a limit three times is disabled with a toast and stays disabled until the user
turns it back on. Plugins load only when they're enabled and their contribution is first used.

## Phased plan

The phases run in order because each one changes the files the next one depends on. Inside a phase, the work
splits by file and can be handed to parallel subagents. Phases have no dates or version targets. Each one ships
in whatever release it's ready for.

### Phase 1: design tokens (zero visual change)
Branch `design-tokens`.
- Add `Scarlett/Theming/Tokens.cs` (colors, type ramp, spacing, radii, motion, sounds) holding Scarlett Default's values as they are today. Add cached brush accessors.
- Replace every `FromArgb` and hex color, literal `FontSize`, `CornerRadius` and motion constant with a token, file by file. Name new roles only where two values really differ in meaning.
- Move `HomeTheme.All` presets into the default token set.
- Done when no color, font size or radius literal is left outside `Theming/`, a script check enforces that (like `check-translations.py`), and DevPreview screenshots match the current build in the VM.

### Phase 2: surfaces, view models and the surface stack (zero behavior change)
Branch `surface-modules`.
- Add `ISurface`, `SurfaceStack`, `ShellHost` and the shared stores (`HomeFeed`, `SelectionState`).
- Move tabs out of `ShellPage` one at a time, from least to most coupled: Friends → Store → Game Pass → Library → Home. Then move the overlays: panels/settings, game page and media, game menu. Living room, sleep and onboarding last.
- Split each moved surface into a view model (data feeds and actions under stable IDs) and its current view, so phase 4 can swap the view for a rendered layout without touching behavior.
- Replace the `Tab` enum and the `OnPad` flag chain with the stack. Focus restore uses logical IDs.
- Done when `ShellPage.*.cs` holds only the frame, every screen is its own class with a view model, and Home row animation, Quick Resume, resume transitions and controller paths behave as they do now on the Ally.

Progress (one PR per screen, each tested on the Ally before the next):
- **Friends** (branch `surface-friends`), the pilot. Adds `Scarlett/Surfaces/`: `ISurface`, `IShellHost` (what the
  shell offers a screen; ShellPage implements it explicitly), `SurfaceStack` (tab level only so far: OnPad routes the
  tab's input through it after the overlay checks, which move in as each overlay does) and `SurfaceModel` (feeds and
  actions by ID). Tabs not moved yet are `LegacyTab` adapters over ShellPage's methods, so OnPad, UpdateFooter and
  ShowTab no longer switch on the tab. Friends is `FriendsFeed` (the shared store: refresh, history, Home's "is
  playing" line), `FriendsViewModel` (no XAML; linked into the tests) and `FriendsSurface` (the view). The `Tab` enum
  stays until every tab has moved.
- **Store** (branch `surface-store`). `StoreFeed` is the shared store: the shelves and their loading, and every game
  the Store knows by key, which the game page and Game Pass read and add to; other screens ask it to refresh the tiles'
  prices. `StoreViewModel` (no XAML; linked into the tests) has the featured picks, what each shelf previews, the search
  and its status line, and opening a tile; moving along the shelves stays `ShelfView`'s. `StoreSurface` is the view.
  Its search box is `ISearchable`: the shell keeps the search-bar cursor the Library and Game Pass share. The game page
  and View all grid stay overlays in ShellPage, reached through `IShellHost`. The ambient wash and artwork release
  still read the Store's shelves from ShellPage, next to Game Pass's, until Game Pass moves.
- **Game Pass** (branch `surface-gamepass`). `GamePassFeed` is the shared store: the catalog, the curated lists' IDs and
  the list games not in the catalog yet, and their loading; the Store's Game Pass shelf takes the catalog from it, and
  downloads ask it to refresh the badges. `GamePassViewModel` (no XAML; linked into the tests) builds the shelves
  (recommended from the games you play, "Because you played", the lists, the biggest genres, every game) and the
  featured block, matches the search, and opens a tile or every game. `GamePassSurface` is the view, and `ISearchable`
  like the Store's. Both are `IShelfSurface`s: the shell asks the showing one for the ambient wash's art and tells
  each when its art is on screen, so ShellPage no longer names either's shelves. The game page and View all grid stay
  overlays in ShellPage.
- **Library** (branch `surface-library`). `LibraryFeed` is the shared store: the library grouped into titles, with the
  games you own on other stores (loaded at startup); the game page, ≡ Options, Friends and the Store find a game's title
  there, and Home and Storage share its tile art. LibraryService stays the source of the games. `LibraryViewModel` (no
  XAML; linked into the tests) has the rail's sections and the one picked (or asked for by something just added), the
  sort, the store filter and the search, and what each section lists; opening a tile goes through it. `LibrarySurface` is
  the view, Downloads included, and `ISearchable`, so the shell's search code no longer names the Library. It's an
  `IRailSurface`: the shell keeps the rail's cursor as it keeps the header's. `IArtSurface` is split out of
  `IShelfSurface` so the shell tells the Library's grid when its art is on screen as it tells the shelves. Sort and filter,
  the game page, achievements and adding games open over it as the shell's panels and overlays, through `IShellHost`.
- **Home** (branch `surface-home`). `HomeFeed` is what Home shares with the game page, the game menu and the living-room
  menus: the games in Quick Resume, a game's state (running, suspended, closed), the game Scarlett paused before going
  Home, Return to game, and suspending the game in the background before another starts. QuickResume and PowerService
  stay the source of truth. `HomeViewModel` (no XAML; linked into the tests) has the row (Quick Resume first when it
  shares the row, then the games played last, then Full library) with the tile picked kept by game across a rebuild,
  where Quick Resume goes and the card picked in the strip or panel, which game the hero shows, and what A and Y do.
  `HomeSurface` is the view, with the row's motion, the hero and Quick Resume's strip and panel moved unchanged. The
  shell still keeps the one cursor: the hero's buttons and the Quick Resume cards stay its zones, and Home handles the
  presses there and is told when the cursor moves. Home's elements stay in ShellPage.xaml, handed over as `HomeParts`.
  The game page, the resume screen, ≡ Options and the panels stay the shell's, reached through `IShellHost`. Every tab
  is a surface now, so `LegacyTab` is gone.
- **Game page** (branch `surface-gamepage`), the first overlay. `SurfaceStack` (now its own file, over `IStackedSurface`,
  the part of `ISurface` without the view, so it's tested without WinUI) pushes overlays above the tab: OnPad routes to
  the top one when something is open there, in place of the game page's and media viewer's flags, and removing the top
  one tells the screen below to redraw its ring. Panels and the game menu keep their checks ahead of the stack until
  they move. `GamePageViewModel` (no XAML; linked into the tests) has the title, its copies in order (installed, owned,
  Game Pass, for sale cheapest first) with the copy picked kept across a rebuild, the main button for it, the buttons
  in their order (Pause and Cancel while it downloads), the cursor, and the screenshots and trailers. `GamePageSurface`
  is the view and `MediaViewerSurface` the viewer, an overlay of its own above the page that moves the page's pick. No
  feed: only the shell reads the page's state (≡ Options, renames, refreshes). The page covers the frame's footer and
  draws its own hints from its `AddHints`; the frame's footer keeps the tab's, which show through as the page fades.
  The loading screen and the hand-over to the game, the resume screen, ≡ Options, the panels and the View all grid stay
  the shell's, reached through `IShellHost`.
- **Living room** (branch `surface-livingroom`). The living room has no screen of its own: its menus are panels (Quick
  settings and its pages, Running games, a checkout as a code for the phone), opened from the game menu's living-room Home
  menu, Settings and the game page. `LivingRoomViewModel` (no XAML; linked into the tests) has Quick settings' pages in
  their order, the running games and what can be done to one, the display Scarlett opens on and the number it's named by,
  the link a checkout opens as on a phone, and the order Wi-Fi networks are listed in (Bluetooth devices: `ConnectionRules`).
  `LivingRoomPanels` is the view, the old panel code unchanged. It opens them through `IShellHost` on the shell's panel
  stack (as a page of Settings when Settings is open), whose code drives them until the panels move onto the surface
  stack. No feed: no other screen reads its state, and the `DeviceProfile.IsLivingRoom` checks elsewhere stay where they
  are. The Settings pages that shared its file (Store setup, Repair Scarlett, Recent log, the Discord invitation) stay in
  ShellPage for the Settings step; the QR code they and the checkout draw is `PhoneCode`, in Controls. The sleep screen
  stays off the stack: it isn't ShellPage's but SleepCoordinator's own window over the game, its one input (B leaving
  download mode) is OnPad's first check, ahead of everything else, and the flow's timing stays in the coordinator.
  ShellPage.Sleep.cs is Settings → Sleep, which moves with Settings (it has since: `SleepSettingsRows`).
- **Game menu** (branch `surface-gamemenu`). The menu over a game and over Home is `GameMenuSurface`, pushed on the
  surface stack while it is open, so OnPad routes to it in place of its flag (panels still come first, and nothing opens
  over it). `GameMenuViewModel` (no XAML; linked into the tests) has where it is open (over a game or Home), its tabs in
  order and the one showing, the cursor on the tab kept across a rebuild, the Game tab's buttons, the quick tiles for the
  device, the suspended games to switch to, and the power mode LT / RT step through; `GameMenuState` reads Command
  Center's state for it. The settings tabs' cards moved unchanged with the view, gates included, as whole methods, so
  their own changes carry over. The window over the game, focus, freezing and their timing are unchanged in the view.
  No feed: MainWindow (the menu button) and the shell read whether it is open through ShellPage. The tour's guards, the resume
  screen, the trigger settings, the Lossless Scaling card and the panels the menu opens stay the shell's, reached
  through `IShellHost`.
- **Panels and Settings** (branch `surface-panels`). The shell's panels (Settings and its pages, ≡ Options, Sort and filter,
  confirmations, pickers, the controller map, the living room's menus) are `PanelStack`, the surface stack's panel layer
  while one is open: above every screen whatever opens after them, so OnPad routes to them through the stack in place of
  its panel check, one opened from the game menu sits over the menu, and B goes back to it. The one exception is a screen
  opened over the panels (`SurfaceStack.PushOverPanels`, `IShellHost.OpenOverPanels`: Quick access's card over Settings):
  it has the presses ahead of the panels open under it, a panel opened after it goes over it again, and closing it closes
  only those (`IShellHost.ClosePanelsOver`), leaving the ones it was opened over as they were. Closing the last gives the
  keyboard focus back to the screen on top (the menu's own overlay, or the page) without redrawing it: a panel never moves
  a screen's cursor. ShellPage keeps `_panels` (the stack, read as a list) and its Push / Pop, so the code that builds
  panels is unchanged. `SettingsViewModel` (no XAML; linked into the tests) has the categories by stable ID in each
  layout's order (Sleep a tile of its own on the hub, a section of Quick Resume in the rail), the ones shown and the one
  open, which a rebuild keeps by ID (or the one now at its place), a layout switch and opening at a place find, and LB / RB
  move round from the ends. `SettingsSurface` is the view: the Settings panel and its `SettingsView`, the layout switch and
  the pages opened inside it. It's a panel on the panel layer, not a screen of its own on the stack. The shell builds a
  category by ID (`ShellPage.SettingsCategory`), in the model's order, the seam phase 3's `settings.category` and
  `settings.rows` contributions replace. The row builders (ShellPage's Settings partials) stay
  in ShellPage, as do the panels' contents (≡ Options, the pickers, the control switch), until their own steps: they read
  and write shell state throughout.
- **Shell** (branch `surface-shell`). The `Tab` enum is gone: the tab showing is the surface stack's base, and the
  shell asks the surface itself (`IOptionsSurface` for what ≡ Options is for, `IRailSurface`, `ISearchable`,
  `IShelfSurface`) or compares against it. `ShellTabs` (no XAML; linked into the tests) has the tabs by their screens' IDs
  in the header's order, which the `Hide*` settings hide (by the same settings as before), and LB / RB's step round from
  the ends; the header, the views and the tab names go by a tab's place in that order, so the strip, the slide and the
  sounds are unchanged. Game Bar's "home" and "library" are the tabs' IDs. The welcome tour is the stack's guide while
  it runs: it sees each press first (after the sleep screen, the idle-sleep notice and the control switch's window, as
  before) and holds back what its stop doesn't allow, letting the rest through to the panels, the screens and the
  shell's own buttons; it covers nothing. `WelcomeTourViewModel` (no XAML; linked into the tests) has the stops in order,
  the ones passed over without a game, the count, what each stop points at and the button it asks for, and the presses
  that go through, under `tour.*` IDs. `WelcomeTourSurface` is the view, the old file moved with its code unchanged; the
  shell forwards to it under the old names. Focus restore already goes by identity in each screen (Home's tile by game,
  Settings by category ID, the screens keeping their own cursor across a tab switch, an overlay or a rebuild); the
  shell's own cursor (the header's icons, the rail, the hero) has no logical ID to restore by yet, so it is unchanged.
- **Launch, Quick Resume and the control switch** (branch `surface-launch`), the last flows. `LaunchSurface` is the loading
  screen and the hand-over to the game, its code moved unchanged and in the same order (the loading window over the game,
  the foreground lock, the launchers pushed behind, the polls and their timing, the return to Home when the game closes).
  It sits behind the game page rather than on the stack: the page is the loading screen and hands it its presses, so
  input reaches it as before. `LaunchViewModel` (no XAML; linked into the tests) has the stage and how far along it is
  (never going back), the prompt relayed with the button picked on it, whether a launcher's window is offered or shown,
  and what each button does meanwhile, under `launch.*` IDs; the windows themselves are known by their handles, so they
  stay the view's. MainWindow still asks ShellPage whether a game is starting and closes the loading window through it.
  The Quick Resume screen is `ResumeTransition`, with its timing unchanged: a picture over everything with no input of
  its own, so it stays off the stack (presses go where they did while it shows) and has no model. The control switch's
  progress window is `ControlSwitchSurface`, the stack's modal layer: above the guide, so it has each press after the sleep
  screen and the idle-sleep notice and before the tour, and keeps every one while it is up; like the guide it covers
  nothing. What a switch does and the prompts that start one are `ControlSwitchFlow`'s (phase 3, below).

Phase 2 is done. Every screen and flow is its own class on or behind the surface stack: the five tabs, the game page and
its media viewer, the loading screen, the game menu, the panels and Settings, the living room's menus, the welcome tour,
the Quick Resume screen and the control switch's window. Each has a XAML-free view model with stable IDs, held to its
contract by the tests, except the Quick Resume screen, which shows one game and takes no input. What ShellPage.*.cs still
holds is the frame (header, footer, tab strip, the ambient wash, the stack's wiring, the update check and install the
header's dot and Settings share, the developer frame-time walk), the shell's own cursor zones and search-bar cursor,
which wait for phase 4's focus manager, and the Settings rows and panel contents that phase 3 moves out as
contributions and panels of their own.

### Phase 3: contribution registry and events
Branch `contributions`.
- Built-ins register tabs, Home shelves, game actions, Settings categories, in-game menu tiles and HUD metrics. Tab order and visibility come from the registry, and the `Hide*` settings stay compatible.
- Add an event bus fed by `LaunchMonitor`, `QuickResume`, `LibraryService.Changed` and the sleep coordinator.
- Add the projected `GameInfo` DTO and opaque request IDs.
- Write the surface contracts down as a reference: per surface, its data feed IDs, action IDs and which actions are required ([surface-contracts.md](surface-contracts.md)).
- Done when adding a built-in tab or game action is one registration call with no switch edits.
- Move what's left in ShellPage out as contributions and panels of their own. Settings rows (`settings.rows`, built per
  category by its `settings.category` registration): ShellPage's Settings partials (Settings, SettingsRows,
  Sleep, Storage, StickLighting, OverlaySettings, PerformanceControls, LosslessScaling's rows, DesktopControls'
  settings rows, the Living room's Settings pages). The controller map editor (ControllerPanel, ControllerMaps,
  ControllerFeel, GyroAim, DesktopControls' pages), a page of its own that Settings → Controller and the in-game menu
  both open. What ≡ Options' rows (`game.action`) open (rename, art, hide, uninstall,
  launch options, power, achievements) in ShellPage.Panels.cs. Panels of their own: adding games and apps (the pickers and the file
  browser), emulated games (ShellPage.Emulation.cs), the Epic, Steam and Xbox sign-ins, and the control switch with the
  Armoury Crate, G-Helper and unfinished-switch checks. Each needs the shell state it reads behind `IShellHost` or a
  store first (the panel stack, `ActiveSettings`, the game page, the library feed).

Progress:
- **Registry and built-ins** (branch `contributions`). Adds `ContributionRegistry` to `Scarlett/HostApi/`, beside the event
  bus: typed contribution points (`ContributionPoint<TValue, TContext>`), each contribution with an ID, an owner, an order
  hint and a visibility predicate asked about the point's context. Lookups go by order hint and then by when each was
  added, so they're stable; a second contribution with an ID already on its point is refused and logged; `RemoveOwner`
  takes everything a plugin added off every point. It's linked into the tests. The shell owns one registry and registers
  Scarlett's own at startup, one call each and a hundred apart so a plugin's can go between two (`ShellContributions` has
  the points): the five tabs (`nav.tab`, visible for the settings, so the `Hide*` settings are the Game Pass, Store and
  Friends tabs' predicates; the header's names, the views and LB / RB go by the registry's order), the thirteen Settings
  categories (`settings.category`, visible for the layout; the order hint places a category in the rail and a hub order
  among the tiles, Sleep shows on the hub only, and the category switch and the two order lists are gone) and the rows of
  ≡ Options (`game.action`, visible for what the menu is open for: a library game, or a store game with its installed copy
  and its download; the details under the rows aren't contributions). Adding a built-in tab, Settings category or
  ≡ Options row is one registration call, with no switch to edit; a new tab's view still needs its place in the frame's
  XAML. The surface contracts and the built-in contributions' IDs are written down in
  [surface-contracts.md](surface-contracts.md). Still to come: `gamemenu.tile` and `hud.metric` (`home.shelf` is below), and a notice from the registry so the shell
  rebuilds what's showing when a plugin's contributions come or go (phase 6).
- **Settings rows** (branch `settings-rows`). `settings.rows` is a group of rows of one Settings category, by the
  category's ID: an order hint among the category's groups, visible for the layout, built afresh on every build of
  Settings. A `settings.category` now carries what a category shows apart from its rows (`SettingsCategoryHead`: name,
  icon, summary line, its own page for Controller, what Storage does when opened), and `SettingsSurface` gives each
  category the rows of its groups, one after the other (`SettingsViewModel.Rows`, linked into the tests; a group that
  fails is logged and left out). The shell registers its builders as groups, by the methods they already were:
  Performance is four (control, graphics, Lossless Scaling, power), Sleep's rows are a rail-only group of Quick Resume
  and the Sleep tile's own on the hub, stick lighting is a group of System. The builders then
  moved out of ShellPage per category, to classes of their own under `Scarlett/Surfaces/Settings/Rows/`
  (`SettingsRowsBase` has what they share: the category and group registrations, and saving a changed setting).
  Moved (branches `settings-rows-home`, `-performance`, `-library`, `-system`): Home and In game (`HomeSettingsRows`, three groups, one per section;
  `InGameSettingsRows`), Quick Resume and Sleep (`QuickResumeSettingsRows`, `SleepSettingsRows`): Quick Resume's rows are
  three groups, one per section, and the Sleep class registers the Sleep tile and both its groups, the rail's after Quick
  Resume's own. Performance and Overlay (`PerformanceSettingsRows`, its four groups as they were, with the Performance
  control row's following of control apps while Settings is open; `OverlaySettingsRows`, three groups: the style, the
  frame counter's setup while it is needed, what each style shows). Library, Storage and Accounts
  (`LibrarySettingsRows`, four groups, one per section; `StorageSettingsRows`, the drives and the installed games, with
  the order and drive filter it keeps for the session, which Downloads' Free up space resets through the shell;
  `AccountsSettingsRows`, the accounts and the API keys), refreshing the store lists staying the shell's (Storage
  uninstalls through ≡ Options' panels, and Accounts opens the sign-ins and text entry, below). System and Updates and about
  (`SystemSettingsRows`, the colours and the device, with the Language page and the living-room startup task, which it
  looks up when Settings opens; `StickLightingSettingsRows`, its group after them; `UpdatesSettingsRows`, the updates
  and about, with the recent log page), the update check, repair and the tour staying the shell's. What their rows still reach in the shell beyond
  `IShellHost` goes through `ISettingsHost` (the in-game menu's Performance tab, the store lists, the update check, repair
  and the tour), which shrinks as the shell's remaining panels move out. Controller and Desktop controls (`ControllerSettingsRows`, the category with the picture page as its own;
  `DesktopControlsSettingsRows`, its one group and the rebuild when its rows come or go) are given the controller map
  editor, whose pages share their rows, so no Settings category is registered in ShellPage any more.
- **Library collections** (branch `library-collections`). `library.collection` is a list of games or apps in the
  Library's rail (`LibraryCollection`: its name, what it lists for a `LibraryQuery` of the search, the sort and the
  store filter, the count the rail shows, whether Sort and filter applies to it, and its tiles' shape, covers or icons,
  which the grid draws: Apps is the built-in drawn as icons), visible for the rail
  (`LibraryRailContext`: how many games and apps are hidden). The section enum is gone: a rail entry is its ID. The
  built-ins, Installed, All games, Emulated, Apps and Hidden (only while something is hidden), are registered by
  `LibraryCollections` (linked into the tests, as is the point), with the lists, searches, sorts and Add tiles they had.
  Achievements and Downloads aren't lists of games and stay the model's own fixed pages, put in among the collections
  by their order hints (a collection with the same hint comes first). `LibraryViewModel` lays the rail out from the
  registry; `LibrarySurface` registers the built-ins, takes a collection's name from it, and keeps what it draws
  specially for a built-in (the headings, Emulated's square cells, the status line, the empty text, how hidden and
  emulated tiles look) by its ID, drawing a collection it doesn't know as Installed. The Library's feeds give IDs.
- **The game page's buttons** (branch `gamepage-actions`). `gamepage.action` is a button in the game page's row after
  the main one (`GamePageAction`: its element on the page and what pressing it does, generic over the element so the
  model stays free of XAML), visible for `GamePageState` (the copy picked and whether it downloads). It is a point of
  its own rather than `game.action`: ≡ Options' rows are actions on a game drawn as rows from data, while the page's
  row has its own elements, and two of its entries (the store picker and ≡ itself) aren't actions on a game. The main
  button (Play, Open, Resume, Install, Buy, Get) stays Scarlett's own. The built-ins, the store picker, ≡ Options,
  Pause and Cancel, are registered by `GamePageViewModel.AddBuiltInButtons` with the IDs they had and their rules as
  static methods of the model, which the tests register through as well. The three fixed button lists are gone:
  `GamePageViewModel.Actions` is the main button (unless the copy picked downloads) and then the registered buttons
  that show, asked of the registry again only when the state changes or the page is built; a registered button's
  press is its own. `GamePageSurface` registers the built-ins with their elements, finds a button's element through
  the registry and clears the focus ring on every registered one.
- **A changed setting, by event** (branch `settings-changed`). The Settings rows no longer call into Home, the Library
  and the frame. A row saves its setting and publishes `setting.changed` with the setting's name (`artwork.cleared`
  for Re-download all artwork); Home and the Library subscribe as they are made and draw their own part again, and the
  shell subscribes twice, before them to apply the settings and after them for the frame's parts and for laying
  everything out again, so each change does what it did, in the same order. Both events are between Scarlett's own
  screens, not offered to plugins ([host-events.md](host-events.md#between-scarletts-own-screens)). It's the bus's
  first subscriber. Settings rebuilding itself after a change is still the row's own call.
- **Controller map editor** (branch `controller-pages`). The picture page, the label menus, the assign pages and key
  pickers, the map chooser, triggers, sticks and vibration, gyro aiming and the Desktop map's pages moved out of
  ShellPage into `ControllerPages` (`Scarlett/Surfaces/Controller/`, one file per part), which Settings → Controller,
  Settings → Desktop controls and the in-game menu share. It opens its pages in Settings through `SettingsSurface` and
  reaches the shell through `IShellHost`, which gained whether the in-game menu is open, opening a panel on it, and
  whether a page is the one the controller drives (the panel stack, the sleep screen and the control switch are the
  shell's); the trigger values the in-game menu shows are static on `ControllerPages` and left `IShellHost`. The way
  in from desktop controls' layout card (`GoTo` with the Desktop map place, `OpenDesktopMapSettings`) stays the shell's.
- **≡ Options** (branch `game-options`). ≡ Options and what its rows open (power limits, artwork and its pickers, game
  details, launch options, rename, hide, uninstall, achievements and the newest unlocks, refreshing art and the one-time
  Xbox tile art offer) moved out of ShellPage into `GameOptionsPanels` (`Scarlett/Surfaces/GameOptions/`, one file per
  part), which registers the built-in `game.action` rows with their IDs, order hints and predicates as they were.
  It is given the registry, `SettingsSurface`, the game page, Home, the library feed, the loading screen and the tour, and
  reaches the shell through `IShellHost`, which gained whether a panel is on the stack, the tab showing and the control
  switch's toggle (text entry and Change program's picker it is given, below); Settings → Storage is given it and
  uninstalls through it, so `ISettingsHost.UninstallGame` is gone. The panel stack, launching, getting a store game and
  the achievement toast stay the shell's; the control switch is a class of its own (below).
- **Adding games and the sign-ins** (branch `add-and-sign-in`). Adding games and apps by hand (the installed programs,
  File Explorer's picker and the folder browser, which ≡ Options' Change program uses too) and emulated games moved out
  of ShellPage into `AddGamePanels` (`Scarlett/Surfaces/AddGame/`), and the Epic, Steam and Xbox sign-ins with Store
  setup into `SignInPanels` (`Scarlett/Surfaces/Accounts/`), which keeps whether an Epic account is signed in and reads
  Steam's sign-in from Scarlett's browser for the friends feed and Steam's renewal. Text entry is `TextEntry`
  (`Scarlett/Surfaces/Panels/`), given to ≡ Options' panels, adding games and the Accounts rows; the recent log page is
  `UpdatesSettingsRows`' own, and the Discord invitation page, which nothing opened, is gone. Their pages open through
  `SettingsSurface`, and they reach the shell through `IShellHost`, which gained hiding the toast and lost text entry
  and Change program's picker; `ISettingsHost` lost Epic's status, text entry, the three sign-ins, Store setup and the
  recent log, as Settings → Accounts is given the classes instead. The Library and Settings → Library still add games
  through `IShellHost` and MainWindow through ShellPage; Repair Scarlett stays the shell's, with the update check and
  install it shares.
- **The control switch** (branch `control-switch-flow`). Handing the device's power and buttons to Scarlett or a control
  app, with its admin prompt and steps behind the progress window, and the prompts that start one (other control apps
  back on beside Scarlett, G-Helper's Auto controller mode, a switch that didn't finish, handing power back on a
  living-room PC after the device profile settles) moved out of ShellPage into `ControlSwitchFlow`
  (`Scarlett/Surfaces/ControlSwitch/`, beside the window's `ControlSwitchSurface`), with the text helpers Settings →
  Performance words its notes with. It is given `SettingsSurface`, the window, the game menu, the game page and the tour,
  and reaches the panel stack, the toast and the focus through `IShellHost`; ≡ Options' panels and Settings →
  Performance are given it, so `IShellHost` lost the toggle and `ISettingsHost` the switch and whether one runs. The
  shell still calls its checks when Scarlett comes to the front and its hand-back when the device profile changes, and
  MainWindow reaches it through ShellPage.
- **Home's shelves** (branch `layout-finish`, with phase 4's last step). `home.shelf` is a shelf of Home (`HomeShelf`:
  the piece of Home's layout that draws it, a part's name or `carousel` for the row), visible for `HomeShelfContext`
  (where Quick Resume goes and how many games are in it). The built-ins are registered by `HomeShelves` (linked into the
  tests): Quick Resume's panel, its strip and its group at the start of the row, each only in its own placement and with
  games in Quick Resume, and the games played last in the row, always. `HomeViewModel` asks the registry whether Quick
  Resume leads the row and whether the games played last show, and `HomeSurface` asks it whether the panel or the strip
  shows, where both decided it inline before; each answer is what the code gave, asked when the row or Quick Resume is
  built again, never on a press. Nothing is drawn differently. There are no living-room rows on Home today (a
  living-room PC's own pages are its menus), so none is registered. No plugin can add a shelf yet: where a plugin's shelf
  goes in a layout is phase 6.

Progress:
- **Events and GameInfo** (branch `phase3-events`, alongside the phase 2 moves since it doesn't touch ShellPage or
  surfaces). Adds `Scarlett/HostApi/`, the "Host API" layer above. `EventBus` is typed and in-process. Subscriptions are
  disposable, handlers run in subscription order, and a handler that throws is logged without affecting the others. A
  `post` delegate is the explicit way to run a handler on another thread. `GameInfo` is the projected game, with an
  opaque stable ID (a hash of the library key) and no paths, launch arguments or account IDs. `HostEvents` is the
  launcher's bus and is fed by one call at each source: `LaunchMonitor` (`game.started`, `game.exited`), `QuickResume`
  (`game.suspended`, `game.resumed`, and exits of frozen games), `LibraryService.Changed` (`library.changed`) and the
  Enhanced sleep flow (`device.sleep`, `device.wake`). Nothing subscribes yet, and no existing subscriber moved to the
  bus. The bus, the projection and the duplicate filter (`GameLifecycle`) are linked into the tests. Opaque
  request-scoped IDs wait for the plugin message contract in phase 6. Reference, threads and gaps:
  [host-events.md](host-events.md).

### Phase 4: layout renderer and focus manager (zero visual change)
Branch `layout-renderer`. The phase's design, its order of work and its progress: [layout-renderer.md](layout-renderer.md).
- Build the renderer: parse and validate layout and template files, instantiate basic and smart primitives, bind data feeds and actions, and switch handheld and TV variants.
- Wrap the existing controls as smart primitives (`carousel` around the Home row and `HomeRowMotion`, `coverGrid`, `padList`, `tabStrip`, `hero`, `statusArea`) without changing their motion or input code.
- Build the spatial focus manager, explicit directional targets and the controller-reachability check.
- Re-express every layout surface of Scarlett Default as a bundled theme package, and switch the launcher to render from it.
- Prove it the way extension-design.md describes: from the same view models, run today's Home and a second layout with a vertical list and details pane, and verify controller focus, launching, Quick Resume and switching themes while a game is selected.
- Done when the launcher renders entirely from the Scarlett Default package, DevPreview screenshots match phase 3, and startup time and Home scrolling on the Ally are no worse.

### Phase 5: theme packages
Branch `themes-v1`. The first phase users see.
- Add **Settings → Extensions → Themes** in both Settings layouts, import of `.scarlett-theme`, live preview through the real renderer with demo data, the timed **Keep theme** prompt, `--safe-mode` and **Reset theme**, and reserved `scarlett.*` IDs. This follows extension-design.md.
- Bundle Scarlett Default and a second official theme that visibly rearranges navigation, Home, Library, the game page and Settings. Build both from source in the repository with the same validator, and verify that an imported copy of the second theme under a new ID renders the same.
- Send a token subset to the HUD (`OverlayService`) and to the widget through `CommandCenterBridge`.
- Publish the authoring kit: JSON schemas, the surface contract reference, a validator that reports errors by file and field, both official themes as sample sources, **Export a copy** under a new ID, and hot reload in DevPreview.

### Phase 6: plugin runtime v1
Branch `plugins-v1`. The agreed design, its API, permissions, hooks and the order of its steps are in
[plugins.md](plugins.md); its step 1 (the runtime and a Quick access tab) is built.
- Add the Jint host, manifest validation, the permission prompt, enable/disable/update/rollback, and payload hash bound to approval.
- Open these contribution points: `library.collection`, `home.shelf`, `game.action`, the plugin's own settings page, `events`, `storage`, and `fetch` restricted to declared domains. Plugin content is rendered with the active theme's templates.
- Sample plugins: Backlog Sampler (collection), "Finish next" (shelf using play time), "Open on SteamDB" (game action that opens a URL through the host).
- Add a **Plugins** page that shows each plugin's permissions, errors and time used.

### Later
- Layouts for onboarding, the sleep screen and living-room overlays.
- `gamemenu.tile` and `hud.metric` for plugins.
- Plugin pages as tabs (`nav.tab`), then library source and artwork provider contracts after their own data review.
- An in-app catalog of reviewed extensions, if there's demand. Until then extensions are local imports only.

## Risks

| Risk | Mitigation |
| --- | --- |
| Phase 2 regresses controller focus or Home animation, the most polished part of Scarlett | Move one surface per commit, keep geometry and motion code unchanged inside the new class, and test on the device after each tab. |
| The token pass quietly changes colors | Make the default token values exact copies of today's literals, and compare screenshots before and after. |
| Rendering Scarlett Default from a package changes how it looks or feels | Default layouts use smart primitives that wrap today's controls unchanged. Compare screenshots and test controller paths before switching the launcher over. |
| The renderer is slower than hand-built XAML on a handheld | Build views on demand, virtualize lists, enforce node and asset limits, and measure startup and scrolling on the Ally against phase 3 before shipping. |
| A theme makes Settings or Back unreachable with a controller | The validator refuses such themes. Global buttons stay global, the Keep theme prompt times out, and safe mode resets the theme. |
| Theme swaps in WinUI leak brushes or lose state | Rebuild the shell on apply instead of mutating it, and restore focus by logical ID. |
| The surface contracts freeze in a shape that's hard to keep | Phases 1–4 expose nothing publicly, so the contracts can change until phase 5. After that, optional additions stay within an API version and a new required contract bumps `apiVersion`. |
| A JS plugin blocks the UI thread | Plugins run only on a worker thread, Scarlett posts results to the dispatcher, and limits and the watchdog are enforced. |
| Widget and HUD can't render full themes | Keep them on a documented token subset. |

## Where this differs from extension-design.md

- **Order:** tokens, surfaces with view models, and the registry come first. The layout renderer and full reskins follow and ship in the first theme release, as extension-design.md intends.
- **Renderer:** smart primitives wrap Scarlett's existing controls, so Scarlett Default can be expressed as a package without rewriting the Home row, cover grid or lists.
- **Plugin runtime:** sandboxed JS first instead of per-architecture executables in an AppContainer. The JSON contract stays the same, so executables can be added later.
- **First plugin features:** collections plus shelves, game actions, settings pages, events and domain-restricted network, not collections alone. Those are what community plugins will ask for first.
- Package format, staging, install/rollback, hash-bound approval, safe mode, reserved IDs and the official-theme pipeline stay as written there.

## Open decisions

1. ~~Plugin runtime~~: decided 2026-12-07, sandboxed JS (Jint). Per-architecture executables may come later for heavy plugins over the same JSON contract.
2. ~~Theme scope~~: decided 2026-12-07, full layout reskins in the first theme release.
3. ~~Network access for plugins in v1~~: decided 2026-12-12, domain-restricted `fetch`: https only, to the domains the
   manifest declares, shown when the plugin is turned on ([plugins.md](plugins.md)).
4. ~~Power for plugins~~: decided 2026-12-12, allowed through the `hook.power` hook (TDP and performance mode within the
   device's safe range), approved on its own. This reverses principle 5's "power controls stay host-only" for that hook.
