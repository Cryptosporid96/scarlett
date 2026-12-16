# Surface contracts reference

Status: **internal, phase 3**. Gathered from the view models' constants (`Scarlett/Surfaces/*/*ViewModel.cs`), which the
tests hold to these IDs. Nothing here is public until phase 5, so IDs can still change until then. Once themes can use
them, an ID is never renamed, an optional addition stays within an API version, and a new required action bumps
`apiVersion` (see [modular-architecture.md](modular-architecture.md#1-surfaces-and-the-surface-stack-internal)).

Each surface's contract is its ID, its data feeds (what it shows) and its actions (what it does). A theme's layout for a
surface binds to these and can leave out anything optional. **Required** actions are the ones a layout must keep
reachable with a controller; the validator checks them before a theme is applied (phase 4). Actions whose argument
column is empty take none. An action returns false when it had nothing to do (the first tile and Previous, an index out
of range), so a layout can bind it to a button without checking first.

A feed of items (or of one item) gives items of one kind, which a layout's templates read by field: games, store games
or friends (docs/layout-renderer.md, "Item fields"). The kind is in each feed's row below. An action whose argument is
an item takes it from a layout's list or carousel of that kind: its pick.

Feed IDs, action IDs and contribution point IDs are separate namespaces: `settings.category` is both Settings' feed of
the category open and the contribution point for categories.

## Which surfaces themes lay out

| Surface | ID | View model | First theme release |
| --- | --- | --- | --- |
| Home | `home` | `HomeViewModel` | Layout |
| Library | `library` | `LibraryViewModel` | Layout |
| Game Pass | `game-pass` | `GamePassViewModel` | Layout |
| Store | `store` | `StoreViewModel` | Layout |
| Friends | `friends` | `FriendsViewModel` | Layout |
| Game page, its media viewer and loading screen | `game-page`, `media-viewer`, `launch` | `GamePageViewModel`, `LaunchViewModel` | Layout |
| Settings frame | `settings` (a panel, no surface ID) | `SettingsViewModel` | Layout |
| Side panels | `panel` (no surface ID) | none | Layout |
| In-game menu | `game-menu` | `GameMenuViewModel` | Layout |
| Living-room menus | `livingroom` (panels, no surface ID) | `LivingRoomViewModel` | Tokens only |
| Welcome tour | `tour` | `WelcomeTourViewModel` | Tokens only |
| Quick Resume screen, control switch window, sleep screen | none | none (no input of their own, or Scarlett-only) | Tokens only |

The app shell (header, tabs, footer, status area) has no view model yet. Its tabs are `nav.tab` contributions (below), and
LB / RB, ≡, View and B stay global whatever the layout.

## Home (`home`)

Feeds:

| ID | Gives |
| --- | --- |
| `home.games` | The row: the games in Quick Resume first when they share the row, then the games played last. The Full library tile follows them. Games. |
| `home.selected` | The tile picked: its place in the row (the Full library tile is the place after the last game). |
| `home.hero` | The game the hero shows, or none on the Full library tile. One game. |
| `home.on-game` | Whether the tile picked is a game (not the Full library tile). Scarlett Default's Home reads it in its moves: Up from the row and the strip reaches the hero's buttons only on a game. |
| `home.quick-resume.in-row` | Whether Quick Resume shares the row. |
| `home.quick-resume` | The games in Quick Resume, when they're in the strip or the panel. Games. |
| `home.quick-resume.placement` | Where Quick Resume goes: `row`, `strip` (small cards above the row) or `dock` (a panel beside the hero), the words a `when`'s `is` compares. |
| `home.quick-resume.selected` | The card picked there. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `home.previous`, `home.next` | | Move along the row. | Yes |
| `home.select` | place (int) | Pick a tile (pointer, touch). | No |
| `home.open` | | Play or resume the game picked, or open the Library from Full library. | Yes |
| `home.close` | | Close the game picked, running or in Quick Resume, after a warning about unsaved progress (X). | Yes |
| `home.suspend` | | Suspend the game picked into Quick Resume while it runs in the background (Y); nothing for any other. | No |
| `home.library` | | Open the Library. | Yes |
| `home.quick-resume.previous`, `home.quick-resume.next` | | Move along the strip or panel. | Yes, with the strip or panel |
| `home.quick-resume.select` | place (int) | Pick a card. | No |
| `home.quick-resume.open` | | Resume the card's game. | Yes, with the strip or panel |
| `home.quick-resume.close` | | Close the card's game. | Yes, with the strip or panel |
| `home.quick-resume.suspend` | | Suspend the card's game while it runs in the background; nothing once it is suspended. | No |

Focus IDs: a game's key, or `home:library` for the Full library tile.

## Library (`library`)

Feeds:

| ID | Gives |
| --- | --- |
| `library.sections` | The rail's entries' IDs in order: the `library.collection` collections that show, with the fixed pages `achievements` (while time played shows) and `downloads` among them by their order. Built in: `installed`, `allGames`, `emulated`, `achievements`, `apps`, `downloads`, `hidden` (when something is hidden). |
| `library.section` | The ID of the entry picked. |
| `library.counts` | How many games or apps each entry lists, by ID. |
| `library.tiles` | What the picked section lists, in order, with the Recent unlocks and Add tiles where they go, and the shape its tiles are drawn in: `cover` (art in a cover's shape; the game lists, Hidden, Achievements) or `icon` (each one's own icon alone with its name under it; Apps). The shape is the collection's (`library.collection`, covers unless it says icons). Downloads lists the downloads instead (the view's). Games: each tile is a game, app or title (Recent unlocks and the Add tiles have only a title). |
| `library.sort` | The sort: Recent, Alphabetical or Most played. |
| `library.store` | The store the list is filtered to, or none. |
| `library.stores` | The stores the filter offers. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `library.section.previous`, `library.section.next` | | Move along the rail. | Yes |
| `library.section.select` | place (int) | Pick an entry of the rail by its place. | No |
| `library.open` | tile (a `library.tiles` item, or its tag) | Open a tile: the game's page, its achievements, Recent unlocks, or adding a game, app or emulated game. | Yes |
| `library.sort.set` | sort | Sort the list. | Yes |
| `library.store.set` | store, or none | Filter the list by store. | No |
| `library.search` | text | Search the library. | No |

Tags of the extra tiles: `achievements:recent`, `add:game`, `add:app`, `add:emulated`.

## Game Pass (`game-pass`)

Feeds:

| ID | Gives |
| --- | --- |
| `gamepass.loading` | The catalog is loading. |
| `gamepass.front` | The featured block: what's leaving and coming. Store games: the feature, then leaving, then coming. |
| `gamepass.shelves` | The shelves: recommended from the games you play, "Because you played", the curated lists, the biggest genres, every game. |
| `gamepass.games` | The games the shelves show, shelf by shelf, in one list. Store games. |
| `gamepass.search.results` | The games matching the search, or none while nothing is searched. Store games. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `gamepass.open` | tile (a store game) | Open a game's page, or a shelf's View all grid. | Yes |
| `gamepass.all` | | Open every game in a grid. | Yes |
| `gamepass.search` | text | Filter the catalog. | No |

Moving along and between shelves is the `shelves` primitive's own, so actions take the tile they act on.

## Store (`store`)

Feeds:

| ID | Gives |
| --- | --- |
| `store.loading` | The shelves are loading. |
| `store.front` | The featured block, picked from the shelves. Store games: the feature, the two spots, then the deals. |
| `store.sections` | The shelves (each previewing a few games and ending with View all), with the search results above them while there are any. |
| `store.games` | The games the shelves show (the search results' first), shelf by shelf, in one list. Store games. |
| `store.search.status` | What the search last did: searching, found how many, or failed. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `store.open` | tile, or a store game | Open a game's page, or a shelf's View all grid. | Yes |
| `store.search` | text | Search every store now. | No |
| `store.search.typed` | text | Search once typing pauses. | No |

## Friends (`friends`)

Feeds:

| ID | Gives |
| --- | --- |
| `friends.people` | Everyone in the list, in order: playing, online, then offline (those with a known last game first). Friends. |
| `friends.playing`, `friends.online`, `friends.offline` | The three groups. Friends. |
| `friends.filters` | The services the filter offers. |
| `friends.filter` | The service the list is filtered to, or none. |
| `friends.selected` | The friend picked. One friend. |
| `friends.selected.place` | The friend picked: their place in `friends.people`. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `friends.select.previous`, `friends.select.next` | | Move through the list. | Yes |
| `friends.select` | place (int) | Pick a friend. | No |
| `friends.play` | | Open the game the friend plays or played last. | Yes |
| `friends.profile` | | Open the friend's profile. | No |
| `friends.filter.previous`, `friends.filter.next` | | Step the filter. | No |
| `friends.filter.set` | service, or none | Set the filter. | No |

## Game page (`game-page`) and media viewer (`media-viewer`)

Feeds:

| ID | Gives |
| --- | --- |
| `gamepage.title` | The title shown. |
| `gamepage.copies` | Every way to have it: installed, owned, Game Pass, then for sale, cheapest first. |
| `gamepage.copy` | The copy picked. |
| `gamepage.main-button` | What the main button does for that copy: Play, Open, Resume, Install, Install with Game Pass, Buy, Get for free, or not available. |
| `gamepage.actions` | The buttons in order (their IDs below): the main button unless the copy picked downloads, then the buttons registered on the `gamepage.action` contribution point that show for the copy picked and whether it downloads, in the registry's order. Built in: the store picker (when there's a copy) and Options; Pause and Cancel instead while it downloads. |
| `gamepage.zone` | The row the cursor is on: the buttons, the Performance strip, the media, the description. |
| `gamepage.action` | The button the cursor is on. |
| `gamepage.performance` | The Performance strip's tiles in order, by their IDs: those registered on the `gamepage.performance.tile` contribution point that show for the game, its preset and what the device can set. None for a store game, an app, while it downloads or launches, where presets aren't in force, or with a layout that doesn't place `gamepage.performance`. |
| `gamepage.performance.selected` | The strip's tile picked, from the left. |
| `gamepage.media` | The screenshots and trailers. |
| `gamepage.media.selected` | The one picked, which the media viewer shows. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `gamepage.primary` | | The main button: launch, resume, install or buy. | Yes |
| `gamepage.options` | | Open ≡ Options for the game. | Yes |
| `gamepage.store` | | Choose another copy. | Yes, with more than one copy |
| `gamepage.download.pause`, `gamepage.download.cancel` | | Pause or cancel its download. | Yes, while it downloads |
| `gamepage.activate` | | Press the button or the strip's tile the cursor is on. | Yes |
| `gamepage.previous`, `gamepage.next`, `gamepage.up`, `gamepage.down` | | Move the cursor. | Yes |
| `gamepage.copy.select` | place (int) | Pick a copy. | No |
| `gamepage.media.select` | place (int) | Pick a screenshot or trailer. | No |
| `gamepage.media.previous`, `gamepage.media.next` | | Step through the media (the viewer uses these). | Yes, with media |

Focus IDs: `gamepage.about` for the description, `gamepage.media:` and a place for a screenshot or trailer,
`gamepage.performance:` and a tile's ID for a tile of the Performance strip.

### Loading screen (`launch`, `LaunchViewModel`, inside the game page)

A surface of its own since the game page was drawn from its layout: the page places it (`gamepage.launch`) and it is
arranged inside that place from its own layout.

Feeds:

| ID | Gives |
| --- | --- |
| `launch.stage` | The stage the launch is at. |
| `launch.progress` | How far along it is (never going back). |
| `launch.prompt` | A launcher's prompt relayed on the loading screen, or none. |
| `launch.prompt.button` | The prompt's button picked. |
| `launch.window` | Whether a launcher's window is `offered` or `shown`, or neither. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `launch.cancel` | | Stop the launch. | Yes |
| `launch.prompt.previous`, `launch.prompt.next` | | Move between the prompt's buttons. | Yes, with a prompt |
| `launch.prompt.answer` | | Press the prompt's button picked. | Yes, with a prompt |
| `launch.window.show` | | Show the launcher's own window. | Yes, when offered |
| `launch.window.back` | | Back to the loading screen from that window. | Yes, while it shows |

## Settings (`settings`)

Feeds:

| ID | Gives |
| --- | --- |
| `settings.layout` | `rail` (a sidebar beside the rows) or `hub` (tiles). |
| `settings.categories` | The categories shown, in the layout's order (`settings.category` contributions, below). |
| `settings.category` | The category open. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `settings.category.previous`, `settings.category.next` | | LB / RB: the category before or after, round from the ends. | Yes |
| `settings.category.select` | category ID | Open a category. | No |

Focus ID: `settings.` and the category's ID. The rows inside a category are the `padList` primitive's. A category's rows are
its `settings.rows` groups, one after the other (below).

## Side panels (`panel`)

No feeds or actions: the panels (Settings, ≡ Options, Sort and filter, confirmations, pickers) have no view model. A
layout arranges a panel's title, the extra content above its list, its list (the `padList` primitive) and its hints;
each panel's rows and what they do are its opener's.

## In-game menu (`game-menu`)

Feeds:

| ID | Gives |
| --- | --- |
| `gamemenu.context` | Where it's open: `game` (over a game, full screen, every tab), `quick` (Quick access, the card, in a window of its own beside a game or app that keeps running, every tab, opening on the Game tab with the cursor on Resume) or `home` (the same card over Home, in Scarlett's window, every tab, opening on the Game tab with the cursor on the first row of its lists; a caller may ask for another tab, as the header's power button and the tour's System stop ask for `system`). `quick` and `home` are the card: the same look, tabs and lists. |
| `gamemenu.tabs` | Its tabs in order, in every context: `game`, `performance` (named Command Center on the card, `quick` and `home`), `controller`, `system`. |
| `gamemenu.tab` | The tab showing. |
| `gamemenu.cursor` | The cursor on that tab. |
| `gamemenu.actions` | The Game tab's buttons (their IDs below): over a game all four; in Quick access beside a game or app `gamemenu.resume` and `gamemenu.home` (`gamemenu.back-to-scarlett` in its place in desktop mode), and `gamemenu.suspend` and `gamemenu.close-game` over a library game (`gamemenu.close-game` alone over a library app: Quick Resume holds games only); none over Home, where nothing is in front. |
| `gamemenu.tiles` | The quick tiles for this device, as the tab showing them was last built: `power`, `bright`, `vol`, `ov`, `rsr`, `fsr4`, `afmf` beside the full menu's Game tab buttons; on the card's Command Center tab, the tiles of its board (below) that show where the card is, in the board's order. Over Home every tile acts on the defaults (the power tile on the default for the power source in use, `fps` on the default limit). |
| `gamemenu.switch-to` | The suspended games the full menu's Switch to shelf offers, latest first, without the game in front; none over Home (the card's Resume lists them there). |
| `gamemenu.power-mode` | The power mode LT / RT step through, when Scarlett controls power (over a game on the Game tab; on the card on Command Center, over Home the default's). Under Dynamic or Battery life it is still the level of the profile's own saved limit, the one LT / RT step from. |
| `gamemenu.game.sections` | The card's Game tab sections in order: `header`, `actions`, `open` (headed "Resume"), `recent`, `apps` beside a game or app (`quick`); `open`, `recent`, `apps` over Home, and `empty` (one muted line, "Games and apps you open show up here.") while every list is empty; none over a game. |
| `gamemenu.open-now` | The card only (`quick`, `home`): the library games and apps open now besides the one in front (every one over Home), each a row (key, name, kind `game` / `app`, state `Running` / `Suspended`, when suspended): running ones by name, then suspended ones, latest first. |
| `gamemenu.recent` | The card only (`quick`, `home`): library games played lately that are not open (not running, not suspended, not in front) and not hidden, newest first by last played, at most four (`GameMenuViewModel.RecentCap`). Home's Jump back in is unchanged. |
| `gamemenu.apps` | The card only (`quick`, `home`): library apps used lately that are not open, not in front and not hidden, newest first, at most eight (`GameMenuViewModel.AppsCap`): the Apps row, side by side. Rows as `gamemenu.recent`'s, kind `app`. |

Actions:

| ID | Argument | Does | Required |
| --- | --- | --- | --- |
| `gamemenu.resume` | | Back to the game (from Quick access: the sidebar closes). | Yes, over a game |
| `gamemenu.home` | | Go Home (from Quick access, the game keeps running). | Yes, over a game |
| `gamemenu.back-to-scarlett` | | Quick access in desktop mode only, in Home's place: the card closes and Scarlett asks Windows to enter Xbox mode again, then shows at Home (nothing happens if the user stays on the desktop). | No |
| `gamemenu.suspend` | | Freeze the game into Quick Resume. | Yes, over a game |
| `gamemenu.close-game` | | Ask to close the game. | Yes, over a game |
| `gamemenu.close` | | Close the menu. | Yes |
| `gamemenu.tab.previous`, `gamemenu.tab.next` | | Move between tabs. | Yes |
| `gamemenu.tab.select` | tab | Show a tab. | No |
| `gamemenu.select` | place (int) | Move the cursor. | No |
| `gamemenu.switch-to.select` | game key | Switch to a suspended game behind the resume screen (suspending the one in front first when Settings say so; over Home, the one running behind Home, as Home's Resume does). The full menu's shelf and the card's suspended Resume list rows. | No |
| `gamemenu.open-now.running.select` | game or app key | The card (`quick`, `home`): bring a running game or app to the front as Home's Return to game does, the menu closing first (suspending the game in front first when Settings say so). | No |
| `gamemenu.recent.start` | game or app key | The card (`quick`, `home`), a Recent row or an Apps tile: start a game or app at once with the normal launch flow, the menu closed and Scarlett's loading screen in front (suspending the game in front, or running behind Home, first when Settings say so). | No |
| `gamemenu.power.previous`, `gamemenu.power.next` | | LT / RT: step the power mode. | No |
| `gamemenu.full-menu` | | Y in Quick access over a library game with the in-game menu on: close it and open the full in-game menu. | No |

Focus ID: `gamemenu.` and the tab's ID, then `:` and the cursor's place (`gamemenu.performance:0`).

Quick access's card is laid out as a surface of its own, `quick-access` (docs/layout-renderer.md), drawn from this
model with the same feeds and actions, as the media viewer is drawn from the game page's.

The tabs, the Game tab's buttons and the quick tiles are the menu's built-in entries (`GameMenuEntries`, in
`GameMenuViewModel.cs`): each has the ID above, an order hint a hundred apart (tabs `game` 0, `performance` 100,
`controller` 200, `system` 300; buttons `gamemenu.resume` 0, `gamemenu.home` 100 (`gamemenu.back-to-scarlett` shares
100: it stands in Home's place, and the two never show together), `gamemenu.suspend` 200, `gamemenu.close-game` 300; tiles `power` 0, `bright` 100, `vol` 200, `ov` 300, `rsr` 400, `fsr4` 500, `afmf` 600, `fps`
700, `profile` 800, `desk` 900, `hz` 1000, and the card's board only `res` 1100, `sharp` 1200, `draw` 1300, `boost` 1400,
`fan` 1500, `charge` 1600, `ovpos` 1700, `wifi` 1800, `bt` 1900, `plane` 2000, `winset` 2100, and `builtin` 2200, the
built-in controls on or off, only while another controller is connected) and a visibility predicate, shaped as registry contributions are. A tile entry
also says what the tile is (`GameMenuTile`: whether it is a slider, its size when added to the card's board). They aren't
a contribution point yet: `gamemenu.tile` is left for later, and would take them over as they are. The card's Game tab
sections are entries in the same shape (`GameMenuEntries.Sections`: `header` 0 and `actions` 100 in the `quick` context,
`open` 200, `recent` 300 and `apps` 400 in `quick` and `home`, `empty` 500 in `home`), drawn by ID; they are not a contribution point.

What the entries' visibility is asked about (`GameMenuWhere`) is the context and three facts: whether a library game is
in front (`HasGame`), whether a library app is (`HasApp`, Quick access only), and whether Scarlett is in desktop mode
(`Desktop`, Quick access only; the surface reads it from the shell, `IShellHost.InDesktopMode`). There is no fourth
context: desktop mode is the `quick` context with `Desktop` set.

Desktop mode: "Switch to desktop mode" leaves Xbox mode (Windows asks first) and Scarlett keeps running with no window
(`Services/DesktopMode.cs`; its decisions, free of Windows calls and tested, are `DesktopModeRules`), so the device
buttons, the Xbox button and Quick access still work on the desktop. Xbox mode turned off by any other route while
Scarlett is up does the same; turned back on, Scarlett shows again. Quick access opens over the window in front, or
over the desktop itself when nothing is (its header then says "Desktop"). On the card, `gamemenu.back-to-scarlett`
takes `gamemenu.home`'s place, there is no Full menu row, and the System tab's Power card has Back to Scarlett and Close
Scarlett (after a question) in place of Switch to desktop mode. Switching to a running game or app, or closing one,
stays on the desktop; anything that needs Scarlett's window (resuming a suspended game, starting a Recent one,
Suspend, Settings, a controller map) goes Back to Scarlett first with that action waiting, and does nothing if the
user stays on the desktop. Menu requests open the card rather than the full in-game menu. Starting Scarlett again
(Start, a link, the Library button) goes Back to Scarlett. Never on a living-room PC (where the row says Close
Scarlett, which is all it ever did), before first-run setup is done, on the update or Xbox mode setup screens, or in
the development modes that skip Xbox mode: there it closes Scarlett, as before.

Quick access is the card, and two contexts of this surface draw it the same: `quick`, in a window of its own beside a
game or app, and `home`, in Scarlett's own window over Home's light dim (a tap on the dim closes it). Either way it opens
over whatever Scarlett shows (Settings or another panel, a page, any tab) and leaves it as it is: it is opened over the
panels (`IShellHost.OpenOverPanels`), has the presses ahead of them while it is open, closes only the panels opened from
it, and gives the focus back to what is under it. A page of Scarlett's opened from it beside a game or app (Settings, a
controller map, the living room's quick settings) brings Scarlett to the front with that page open, and backing out of
the page puts the game or app back in front while it is still there (otherwise Scarlett stays at Home). What it lists as
open is checked as the Game tab is built and as a row is pressed, not on a timer: a game or app that has closed since is
left out, and pressed, starts as a Recent row does. What is true of the
card (its frame and foot, the tab names, the Game tab's lists, the Command Center tiles, what a list row's press does) is
shared; only the `quick` window takes the foreground, closes when the focus goes elsewhere, slides its picture away as it
closes, moves the performance overlay clear of it and offers the Full menu row. Its parts, each built on its own: the
tab strip, the Game tab's header (the name and status line of the game or library app in front, over its art; over
another program, that program's name), its actions (the Resume bar, then a tile for each other button), a list heading
(with an optional "X  …" hint), the Resume list (what is open now, with the memory the suspended games hold) and the
Recent list (games only), both made of one row part (Recent's compact), the Apps row (apps used lately on tiles side by
side, scrolling sideways, each a picture and a name with no "Last played" line), the empty line (over Home, while every
list is empty), the tile board (Command Center: each tile a part by its ID, Normal or Wide), the edit panel beside the
card while the board is edited (the tiles to add under their headings, and the Reset to default row), the Full menu row
(`quick` only) and the foot (clock, battery and hints).
Rows, tiles and the header share one picture part. Beside a game the Game tab's cursor starts on Resume and Down goes
through the action tiles, the Resume list's rows, Recent's rows, the Apps row (Left / Right along it), then the Full menu
row; over Home it starts on the first row of the first list that has one. X on a Resume list row closes it after a question (a
suspended game: the full menu's force close question; a running game or app: Close game's); Recent's rows have no X.
The Command Center tab is a board of quick tiles and nothing else, the same over Home, beside a game or app and on the
desktop (`CommandCenterBoard`, in `CommandCenterBoard.cs`, XAML-free and tested). The board is two columns across; each
tile is on it once, at a size: Normal (one column) or Wide (both). Tiles flow into rows in order; a Normal tile alone
before a Wide one leaves the cell beside it empty. As it comes (`CommandCenterBoard.Default`): `power` Wide, then
`bright`, `vol`, `ov`, `fps`, `hz`, `rsr`, `fsr4`, `afmf`, `profile`, `desk`. A tile shows only where it applies (its
entry's visibility: the device has it; `profile` and `desk` beside a game or app only), and one that doesn't hides while
the others flow up; it keeps its place on the board. A Wide slider tile (`bright`, `vol`, `sharp`) has its name and
value over a track with a thumb; A holds it and Left / Right change it, as a Normal one (its value over a thin bar). The
Wide Power tile has the mode (LT / RT step it, with its marks) over the power limit's watts and slider: held, Left /
Right change the watts a watt at a time and switch the mode to Manual, as the Manual power limit row does; Normal, it is
the mode alone, Left / Right stepping it. On either size X switches the way of control of the profile in use: Manual →
Dynamic (with the frame counter set up) → Battery life (on battery) → Manual; in Dynamic or Battery life the tile shows
the way with its frame rate target or time left, Left / Right step those, and "now N W" (the limit in force) takes the
marks' row, or in its place why the limit stands still: no frames from the game, a frame rate target more watts don't
reach, or a time the battery can't last. Setting a level or watts goes back to Manual. The tiles only ever added (not on the board as it comes) are `res` (resolution, its
list), `sharp` (RSR's sharpness), `draw` (the power drawn now, a readout), `boost` (CPU boost), `fan` (fan mode, A to
the next), `charge` (the charge limit, A to the next) and `ovpos` (the overlay's position, its list), each where the
device has it. LT / RT step
the power mode on this tab only while `power` is on the board, and not while it is edited.

Menu on the tab edits the board (the foot's hints say so: A Select, Menu Edit, B Close): the D-pad moves the cursor over
the tiles, A picks one up and the D-pad then moves it (Left / Right a place, Up / Down a row), A drops it; Y makes the
tile Wide or Normal, X removes it, Menu or B drops what is held and is done. Meanwhile tiles don't change their
settings, and a second panel opens beside the card, as wide and as tall, a card's margin to its right (Quick access's
window widens for it and narrows again after): every tile not on the board that shows where the card is
(`CommandCenterBoard.PanelGroups`, the catalogue's own visibility), each drawn as on the board with its live value at
the size it takes when added, grouped under Performance, Display, Graphics, Overlay, Connections and System (`TileCategory`, in the
catalogue; a heading with nothing under it is left out, a line says so when nothing is left), then Reset to default,
which asks first. Up and Down stay on the side the cursor is on; Right off the board's right-hand column goes into the
panel, Left off the panel's left-hand column back. A (or a tap) on a panel tile adds it at the board's end, and the
cursor goes to the panel's next tile (`CommandCenterBoard.NextInPanel`), or to the board when none is left; a tile
removed from the board is back in the panel under its heading. The foot's hints say A Move, Y Size, X Remove, Menu / B
Done on the board, A Add, Menu / B Done in the panel. A tap on a board tile picks it up or drops it. The tab isn't
built again from Command Center's state while the board is edited or a tile is held. The board is saved when the edit
ends (Menu, B, another tab, the menu closing) in `ScarlettSettingsData.CommandCenterTiles`: an ordered list of
`{ Id, Wide }`, every placed tile (also those hidden where the card is), one list for the device; none (null) is the
default board, and the default is saved as none. IDs a later Scarlett doesn't know are skipped as it loads; tiles added
to the catalogue later stay off a saved board until the player adds them. The Controller and System tabs are the menu's settings
rows (over Home with the brightness row and, on a living-room PC, Running games). It opens on the Game tab
(`QuickMenu.Opening`, `ScarlettMenu.Opening`; a context without the tab it opens on opens on its first tab). Its panel is
the surface colour, slightly see-through, a card set in from the screen's edges with rounded corners and a hairline edge
(Metrics.GameMenu.QuickCardMargin), about a third of the screen wide; it slides in from the left (in its own window
fading in too; over Home the menu fades in with Home's dim) by the same `Motion` tokens. Closing, the `quick` window's
menu lets go at once and only its picture slides away; over Home the card slides out as the menu fades.

## Living-room menus (`livingroom`)

Tokens only in the first theme release, so a layout has nothing required of it yet.

Feeds: `livingroom.quick-settings` (Quick settings' pages in order), `livingroom.running-games`,
`livingroom.running-game.actions` (what can be done to a running game), `livingroom.display` (the display Scarlett
opens on).

Actions: `livingroom.quick-settings.open`, `livingroom.running-games.open`, `livingroom.running-game.open` (a game),
the Quick settings pages `livingroom.audio-output`, `livingroom.launcher-display`, `livingroom.wifi`,
`livingroom.bluetooth`, `livingroom.controllers`, the running game's `livingroom.game.return`,
`livingroom.game.ask-close`, `livingroom.game.force-close` (a game), `livingroom.display.select` (a display) and
`livingroom.checkout.open` (a checkout link, shown as a code for the phone).

## Welcome tour (`tour`)

Tokens only in the first theme release. Feeds: `tour.stops`, `tour.stop`, `tour.progress`, `tour.target` (what the stop
points at: `home.row`, `home.options`, `panel`, `header.system`, `gamemenu.sidebar`, `header.tabs`, `library`,
`home.quick-resume`) and `tour.button` (the button it asks for). Actions: `tour.next`, `tour.open-menu`, `tour.skip`.

## Built-in contributions

What Scarlett registers on the contribution registry at startup (`Scarlett/HostApi/ContributionRegistry.cs`), owner
`scarlett`. Order hints are a hundred apart, so a plugin's contribution can go between two.

| Point | Context its visibility is asked about | IDs in order (hint) |
| --- | --- | --- |
| `nav.tab` | The settings | `home` (0), `library` (100), `game-pass` (200, unless Hide Game Pass), `store` (300, unless Hide Store), `friends` (400, unless Hide Friends) |
| `settings.category` | The layout | Rail by order hint: `home` (0), `appearance` (25), `connections` (50), `performance` (100), `inGame` (200), `overlay` (300), `quickResume` (400), `sleep` (450), `library` (500), `storage` (600), `accounts` (700), `controller` (800), `desktopControlsSettings` (900), `system` (1000), `plugins` (1050), `updates` (1100). Hub by its own order: `home` (0), `appearance` (25), `connections` (50), `quickResume` (100), `sleep` (200), `inGame` (300), `overlay` (400), `performance` (500), `controller` (600), `desktopControlsSettings` (700), `library` (800), `storage` (900), `accounts` (1000), `system` (1100), `plugins` (1150), `updates` (1200). |
| `settings.rows` | The layout | A group of rows of one category, by the category's ID, in order within it: `home.achievements` (0), `home.tabs` (100), `home.jumpBackIn` (200) in `home`; `appearance.theme` (0), `appearance.colors` (100), `appearance.home` (200), `appearance.layout` (300) in `appearance`; `performance.control` (0), `performance.power` (100), `performance.presets` (150, Game presets), `performance.videoMemory` (200), `performance.graphics` (300), `performance.losslessScaling` (400) in `performance`; `inGame` (0), `inGame.quickAccess` (100) in `inGame`; `overlay` (0), `overlay.frameCounter` (100), `overlay.whatEachStyleShows` (200) in `overlay`; `quickResume` (0), `quickResume.onHome` (100), `quickResume.clips` (200) in `quickResume`; `sleep` (0), `sleep.controllerReconnect` (100) in `sleep`; `library.add` (0), `library.sources` (100), `library.display` (200), `library.metadata` (250, Game details and art), `library.maintenance` (300) in `library`; `storage.drives` (0), `storage.installedGames` (100) in `storage`; `accounts` (0), `accounts.apiKeys` (100) in `accounts`; `desktopControls` (0) in `desktopControlsSettings`; `system.device` (100), `system.languageAndSound` (200), `system.startUp` (300), `system.stickLighting` (400, under the Lights heading), `system.powerLight` (450), `system.windows` (500), `system.end` (600) in `system`; `plugins.list` (0) in `plugins`; `updates` (0), `updates.troubleshooting` (50), `updates.about` (100) in `updates`. `controller` has none: its page is its own. |
| `home.shelf` | Where Quick Resume goes and how many games are in it | `quickResumeDock` (0, the panel, with the panel placement), `quickResumeStrip` (100, the strip, with the strip placement), `quickResumeRow` (200, Quick Resume's group at the start of the row, with the row placement), each only with games in Quick Resume; `recent` (300, the games played last in the row, always). Each names the piece of Home's layout that draws it. No plugin can add one yet (where its shelf goes in a layout is phase 6). |
| `library.collection` | The rail (how many games and apps are hidden) | `installed` (0), `allGames` (100), `emulated` (200), `apps` (400, its tiles shaped `icon`), `hidden` (600, while something is hidden). The fixed pages aren't contributions and go among them by their own places: `achievements` (300, while time played shows) and `downloads` (500); a collection with the same hint comes before a fixed page. |
| `gamepage.action` | The copy picked and whether it downloads | The game page's buttons after the main one (which isn't a contribution): `gamepage.store` (100, when there's a copy and it isn't downloading), `gamepage.options` (200, unless it downloads), `gamepage.download.pause` (300) and `gamepage.download.cancel` (400, both while it downloads). The point shares its ID with the feed of the button the cursor is on; the two don't meet. |
| `gamepage.performance.tile` | The game the page shows, whether presets are in force here, its preset (on; saved at all) and what the device can set | The game page's Performance strip, left to right: `preset` (100, Game preset: on or off, or "Make one" for a game without one), `battery` (200) and `plugged` (300, with Scarlett's power control), `frameLimit` (400, where the graphics driver has a frame rate limit), `display` (500, where its modes can be read), `graphics` (600, with RSR, FSR 4 or AFMF), `fanCpu` (700, with CPU boost or the fan mode). None without a game of the library that isn't an app, or where presets aren't in force. A opens the Game preset editor at the tile's row; X switches a power tile's way. |
| `game.action` | What ≡ Options is open for | A library game: `play` (0), `power` (100, the Game preset), `desktopControls` (200), `artwork` (300), `details` (350), `launchOptions` (400), `rename` (500), `changeProgram` (550, added by hand), `hide` (600), `achievements` (700), `refreshArtwork` (800), `installFolder` (900), `remove` (1000), `uninstall` (1100). A store game: `playInstalled` (0), `downloadStatus` (100), `pauseDownload` (200), `cancelDownload` (300), `install` (400). The details under them aren't contributions. |

A Settings category without rows or a page of its own is left out, so Sleep shows (in both layouts) only where its rows
apply. A group builds its rows afresh on every build of Settings and returns none where they don't apply (stick lighting
without the lights, the power rows where Scarlett can't set power, AMD Radeon where the graphics driver offers none of
its features); a group that fails is logged and left out. The group IDs are unique across categories. A
category's groups follow its section headers, each starting with its header.
