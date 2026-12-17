# Phase 4 design: layout renderer and focus manager

Status: agreed 2026-12-10 (the five decisions below, as recommended). Every step of the order of work is built, and
so are the three parts that close the phase (see [Progress](#progress)): the frame and every screen are arranged from
the active theme's layouts, Scarlett Default's unless a development theme is named, with a last resort in code for
each; the cursor moves by the layouts' named moves through one focus manager, with nothing on screen or under the
controller changed; a variant can be chosen for a living-room PC (`tv`) and can move spatially; a theme's layout is
checked on screen; and in Debug builds a development theme draws Home as a list whose cursor glides, the frame with
the header at the bottom and its own Library and panels, and switches the frame and Home with Scarlett Default while
Scarlett runs. Screenshots against phase 3 and the timings on the Ally are still to be taken. It fills in phase 4 of
[modular-architecture.md](modular-architecture.md#phase-4-layout-renderer-and-focus-manager-zero-visual-change) and
keeps what that plan and [extension-design.md](extension-design.md) already decided: themes are data, the first theme
release supports full layout reskins, and Scarlett Default is a theme package like any other.

Phase 4 changes nothing a player sees. It ends when the launcher draws its screens from the Scarlett Default package,
screenshots match phase 3, and startup and Home scrolling on the Ally are no worse.

## Decisions

Five choices shape the rest. All five were agreed as recommended on 2026-12-10; the design below follows them.

| # | Choice | Agreed | The other way |
| --- | --- | --- | --- |
| 1 | How Scarlett's own look is carried | The package arranges **parts**: pieces of a screen that Scarlett builds with today's code (the Home row, the hero's buttons, the Library's rail). A theme moves, resizes, hides or replaces each one. | Rebuild every screen from generic primitives in JSON. Purest, but it rewrites the most polished code in Scarlett for no visible gain and puts motion and frame rate at risk. |
| 2 | How small the parts are | Medium: a part is something a theme author would name (hero title, hero buttons, Quick Resume, the row). The in-game menu and Settings start coarse. The list is [below](#parts-per-screen). | One part per screen (themes could only swap whole screens), or one per element (the 142 named elements in ShellPage.xaml, which freezes today's internals as a public contract). |
| 3 | Which screen goes first | Home. It is the hardest (the row's motion, the hero, Quick Resume), so it shows early whether the approach holds. | Friends, the simplest. Safer first step, but the real question stays open longer. |
| 4 | The second layout that proves the renderer | A small development-only theme: Home as a vertical list with a details pane, built from generic primitives and two templates. Not shipped to players. | Start designing the second official theme now. That is phase 5 work and needs a visual design of its own. |
| 5 | When to start | Step 1 (the file format, loader and validator, which touch no existing file) can start now. Step 2 onward waits until the open stack (#107 to #119) is tested and merged, because it rebuilds Home's view on top of it. | Stack everything on the untested PRs. Faster, but a problem found later in the stack would have to be fixed under a rebuilt Home. |

### Step 4: the shell and the focus manager

Six more choices, agreed as recommended on 2026-12-10. Step 4 is built in three parts, one pull request each: the
frame from `shell.json`, the focus manager, and the rest of a theme's token values.

| # | Choice | Agreed | The other way |
| --- | --- | --- | --- |
| 6 | Scarlett Default's Home cursor | It moves to the focus manager in step 4 and today's hand-written Home cursor code is deleted. The tests replay today's whole move table against it, and it is tried on the Ally before the next step. | Keep today's code for the default until later: two cursor systems side by side, and the default never proves the manager. |
| 7 | Moves that depend on what is picked | A region can say when it takes the cursor. Home's buttons take it only while a game is picked, so Up from the row or the strip falls through to the header while the Full library tile is picked. | A rule in code for Home, which a theme author couldn't use. |
| 8 | How the cursor travels inside a list | A setting on a `list`: `glide` (one ring that slides between items) or `snap` (each item lights up), with a theme-wide default in `theme.json`. The default is `glide`. Between regions it snaps, as it does today. | Snap only, as the development theme did in step 3. |
| 9 | When the other token values apply | At start-up only. They are read once when the shell is built, so changing them while Scarlett runs means rebuilding the whole shell, which waits for the theme picker in phase 5. Until then a development switch changes the layout and the accent at once and the rest on the next start. | Build the live shell rebuild now, with nothing player-facing that needs it yet. |
| 10 | How the development theme proves the frame | It gets a `shell.json` with the header at the bottom of the screen, so reaching the header from the content is Down instead of Up purely from the layout. | No second shell layout. |
| 11 | How fine the header's parts are | The tab strip is one part (LB, the icons and RB together). Profile, downloads, battery, clock, settings and power are one part each. | One part per tab icon, which would freeze today's tab internals as a contract. |

Also agreed: nothing on the controller reaches a development layout (the combination tried in step 3 was taken out).

## Where the code is today

| Area | State | What it means for phase 4 |
| --- | --- | --- |
| Views | Before phase 4, hand-built: `ShellPage.xaml` held the frame and most screens' elements (556 lines, 142 named elements), handed to each surface as a parts object (`HomeParts`, `GamePageParts`), and positions were fixed in XAML. Now the XAML still declares the pieces, but where each goes comes from a layout: every screen's pieces are parts or smart primitives the renderer places (sections 2 and 3). The surfaces still fill and update them in code. | A layout places every piece; inside a part nothing changed. |
| View models | Every screen has one, free of XAML and tested, with feeds and actions under stable IDs ([surface-contracts.md](surface-contracts.md)). Before phase 4 nothing read them by ID; now the validator checks a layout against them, and a drawn layout on Home or one of four tabs reads its feeds and runs its actions by ID. The views still use the typed properties. | The contract a layout binds to is read. Home, the Library, the Store, Game Pass and Friends hand their models to a drawn layout; the other screens don't yet (section 4). |
| Change notice | Before phase 4 none: a view ran an action on its model and then redrew what it knew changed. Now every model but the in-game menu's raises `FeedChanged` (section 4). | Generic nodes and templates redraw from the notice. |
| Motion | The Home row runs on the compositor (`HomeRowMotion`): a press starts an animation or two and no later frame needs the UI thread. Tab switching and the shelves were tuned recently. | This code must keep running as it is, inside whatever the renderer builds. |
| Focus | Before step 4, part B the shell kept one cursor as zones (`Content`, `Header`, `Hero`, `Rail`, `Strip`), with the moves between them written by hand. Now the focus manager holds the regions and the moves come from the layouts (section 7); each screen still keeps its own pick in its model. | A layout that moves a piece takes its moves with it. |
| Tokens | Static properties (`Palette`, `TypeRamp`, `Shape`, `Motion`), meant to be loaded before the shell is built. | A package's tokens can be applied at startup without touching the views. |
| Measuring | A frame probe with a fixed walk through the launcher (`dev-frame-probe`, `dev-perf-run`), and a frozen demo Home for repeatable screens (`dev-demo-home`). | Both checks phase 4 needs (frame times, identical screenshots) have their tools. |

## The design

### 1. What a layout is made of

A layout is a tree of nodes, one JSON file per surface. There are three kinds of node.

- **Basic primitives:** `grid`, `stack`, `layer`, `scroll`, `text`, `image`, `shape`, `spacer`, `button`, and `template`
  (places a component template). They take tokens for every color, size and duration.
- **Smart primitives:** `carousel`, `coverGrid`, `shelves`, `list`, `padList`, `rail`, `searchBar`, `tabStrip`, `clock`,
  `statusArea`, `hints`. Each wraps a control Scarlett already has, with its motion, virtualization and controller
  input, and binds to any feed of the right shape. `carousel` on Home's games is the Home row with `HomeRowMotion`, and
  on any other feed of items (games, store games or friends: section 4) a row of tiles drawn from a template that
  scrolls with the same motion (section "Drawing a layout"); `list` draws any feed of items too; `coverGrid` is
  `CoverGrid`; `shelves` is `ShelfView`; `padList` is `PadList`.
- **Parts:** pieces of one surface that Scarlett builds itself, named `surface.part` (`home.hero.buttons`,
  `gamepage.media`). A part is today's view code for that region, given the typed view model as now. It only works on
  its own surface. It has a small set of parameters, written down per part, and otherwise takes its look from tokens.

Scarlett Default's layouts are parts and smart primitives inside a few grids and layers, at exactly today's
positions. A theme that wants something a part doesn't offer leaves the part out and builds that region from basic
primitives and templates bound to the same feeds and actions.

Every node can have an `id`, a place in its parent (`row`, `column`, `rowSpan`, `columnSpan`, `align`, `alignX`,
`alignY`, `margin`, `width`, `height`, `minWidth`, `maxWidth`, `minHeight`, `maxHeight`), named moves (`up`, `down`,
`left`, `right` and `back`, section 7), and a `when` that shows it only while a feed has a value:

```json
{ "type": "part", "name": "home.hero.friends", "when": { "feed": "home.hero" } }
```

The place in the parent, as the renderer applies it:

- `row`, `column`, `rowSpan`, `columnSpan` place a node in a `grid`'s cells; under any other parent they are an
  error.
- `align` sets both axes: a corner (`topLeft`, `topRight`, `bottomLeft`, `bottomRight`), an edge's middle (`top` and
  `bottom` are centred across, `left` and `right` down), `center`, or `stretch`. `alignX` (`left`, `center`, `right`,
  `stretch`) and `alignY` (`top`, `center`, `bottom`, `stretch`) set one axis and leave the other at its default;
  they can't be given with `align`.
- `margin` is one number for every side, two (sides, then top and bottom) or four (left, top, right, bottom).
- `width`, `height` and their limits are pixels. Each of these numbers, a margin's sides included, can be a measure
  token instead (`"margin": ["homeRow.rowLeft", 0]`), and so can a container's spacing and padding and a grid's
  lengths: the resolver reads it from the theme's values (its own over its bases', ending in Scarlett Default's) once,
  when the plan is built. A token of another kind there is an error. Scarlett Default's layouts write numbers.
- Whatever a node doesn't give keeps the element's own value: WinUI's default (stretch, no margin, sized by its
  content) or, for a part, what its XAML says.

`when` is a comparison with one feed, nothing more: with `is`, the feed equals that value; without it, the feed has a
value that isn't empty, false or zero. `"not": true` turns the answer round (`{ "feed": "home.quick-resume", "not": true
}` shows a node while Quick Resume is empty). A word feed such as `home.quick-resume.placement` is compared by its word
(`row`, `strip`, `dock`), and the validator rejects any other word. Inside a template, `field` takes the place of `feed`
and compares a text or flag field of the template's item (`{ "field": "badge" }`: the item has a badge). A node hidden
by its `when` is collapsed, so it takes no room; a part or the row keeps its own visibility and is hidden by a frame
around it instead, so the two never fight. Layouts have no expressions, loops or scripts. A part or a `template` node
names what it places with `name`; every other property is the node type's own (the catalog below).

A layout has a `default` variant and may have a `tv` one, used when the device profile is Living-room PC. More
variants (by screen shape) can be added later without breaking a layout that has only these. As built in step 11:

- Every surface asks one question, `SurfaceLayout.VariantFor(layout, device)`: `tv` on a living-room PC when the layout
  has one, otherwise `default`. A layout inherited from Scarlett Default is asked the same way. The device travels with
  the load (`ThemeLoadResult.Device`, a `LayoutDevice`): the shell reads `DeviceProfile.IsLivingRoom` once, when it loads
  Scarlett Default in its constructor (`ShellArrangement.Arrange`), and every screen resolved from that load, a
  development package loaded later included, gets its variant for that device. A load without it is for a handheld, so
  the tests drive both. The last resorts are the `default` arrangement on either device.
- The profile is read once. Settings → System → Device profile and first-run setup change it while Scarlett runs, with
  no restart (Settings rebuilds its own rows), so a changed profile picks its variants at the next start. There is no
  live switch.
- Scarlett Default has no `tv` variant. What differs on a living-room PC today is behaviour or tokens, never placement a
  layout owns: the interface scale (`InterfaceScale`), the in-game menu's and Settings' rows (power, brightness, AMD,
  Quick settings, Running games), the welcome tour's words, the checkout code, the window and start-up handling. None of
  it is a margin, size or part a layout places, so nothing moved into a `tv` variant and a living-room PC is arranged
  exactly as a handheld. The development theme's frame has a small one (taller header, wider padding, and spatial moves
  along the header, section 7), so the path is exercised.

### 2. Scarlett Default's Home, as it is written

```json
{
  "surface": "home",
  "variants": {
    "default": {
      "type": "layer",
      "focus": { "start": "row", "enter": {
        "down": [ { "id": "buttons", "when": { "feed": "home.hero" } }, "row" ],
        "back": [ { "id": "buttons", "when": { "feed": "home.hero" } }, "row" ] } },
      "children": [
        { "type": "part", "name": "home.quickResume.dock", "id": "dock", "align": "topRight", "margin": [0, 92, 48, 0], "width": 360,
          "left": "buttons", "down": "row", "back": "row" },
        { "type": "stack", "id": "hero", "align": "topLeft", "margin": [64, 124, 0, 0], "width": 700, "spacing": 12, "children": [
          { "type": "part", "name": "home.hero.source", "alignX": "left" },
          { "type": "part", "name": "home.hero.title", "alignX": "left" },
          { "type": "part", "name": "home.hero.meta" },
          { "type": "part", "name": "home.hero.friends" },
          { "type": "stack", "orientation": "horizontal", "spacing": 12, "margin": [0, 6, 0, 0], "children": [
            { "type": "part", "name": "home.hero.buttons", "id": "buttons", "down": ["strip", "row"], "right": "dock", "back": "row" },
            { "type": "part", "name": "home.hero.stats", "alignY": "center", "margin": [6, 0, 0, 0] } ] } ] },
        { "type": "stack", "alignY": "bottom", "margin": [0, 0, 0, 52], "spacing": 10, "children": [
          { "type": "part", "name": "home.quickResume.strip", "id": "strip", "margin": [64, 0, 0, 6],
            "up": { "id": "buttons", "when": { "feed": "home.on-game" } }, "down": "row", "back": "row" },
          { "type": "part", "name": "home.jumpLabel", "margin": [64, 0, 0, 0] },
          { "type": "carousel", "id": "row", "height": 232, "items": "home.games", "selected": "home.selected",
            "previous": "home.previous", "next": "home.next", "activate": "home.open", "x": "home.close", "y": "home.suspend", "tile": "home-tile",
            "up": ["strip", { "id": "buttons", "when": { "feed": "home.on-game" } }] } ] },
        { "type": "part", "name": "home.empty", "align": "center" }
      ]
    }
  }
}
```

This is the package's `layouts/home.json` (`Scarlett/Themes/scarlett.default/`), and it holds exactly the numbers
ShellPage.xaml had: the `layer` is `HomeView`'s single cell, with the Quick Resume panel, the hero, the bottom stack
and the empty text back to front. Quick Resume is two parts, the strip and the panel (the dock); each shows itself
only when the player's Quick Resume setting picks it, so the layout places both and needs no `when`. The hero's
buttons carry `home.open`, `home.close`, `home.suspend` and `home.library` themselves (A on the Full library tile opens the
Library), and each Quick Resume part carries Quick Resume's actions. The parts keep their own look in the XAML (the
source pill's and the title box's heights among it: Home's code sizes the title box itself on a short screen); what
placed them is now the layout's.

The named moves are the ones Home and the shell made before the focus manager, for every placement. A move given as a
list goes to the first target in it that is showing and whose own `when` holds; a move Home doesn't name (Up from the
buttons, from the panel's first card, or from the row or the strip on the Full library tile) goes on from the frame's
content to the header's last button, Power (section 7):

| From | Strip placement | Dock placement | Row placement (Quick Resume in the row) |
| --- | --- | --- | --- |
| The row, Up | the strip | the buttons on a game, otherwise Power | the buttons on a game, otherwise Power |
| The hero's buttons, Down | the strip | the row | the row |
| The hero's buttons, Right (from the last button) | | the panel | |
| The hero's buttons, Up / B | Power / the row | Power / the row | Power / the row |
| The strip, Up | the buttons on a game, otherwise Power | | |
| The strip, Down / B | the row | | |
| The panel, Left | | the buttons (Options while it shows) | |
| The panel, Up past its first card / Down past its last / B | | Power / the row / the row | |
| The header, Down / B | the buttons while the hero shows a game, otherwise the row | the same | the same |

The strip and the panel show only with games in Quick Resume; without them every placement moves as the row placement
does. "On a game" is the row's pick being a game (`home.on-game`); "the hero shows a game" (`home.hero`) is also true on
the Full library tile when the hero shows a Quick Resume card, which it does once the cursor has been on the cards
until it is back on the row. The two differ only there, which is why the condition is on each move's target and not
on the buttons themselves (section 7). Inside a region Home moves itself: along the row and the strip with Left and
Right, along the panel with Up and Down, and between Play and Options. The tests hold every move to the ones written
down from the old code, in every Quick Resume position, with and without games in Quick Resume, on a game or the Full
library tile, and with the hero on a card or not.

The hero's art sits behind every tab, so it belongs to the shell's layout: it is inside the shell's backdrop part
(`shell.backdrop`), as it is in today's XAML.

### Scarlett Default's shell, as it is written

```json
{
  "surface": "shell",
  "variants": {
    "default": {
      "type": "layer",
      "focus": { "start": "content" },
      "children": [
        { "type": "part", "name": "shell.backdrop" },
        { "type": "part", "name": "shell.content", "id": "content", "up": "power" },
        { "type": "layer", "id": "header", "alignY": "top", "height": 72, "padding": [40, 0], "children": [
          { "type": "part", "name": "shell.profile", "align": "left" },
          { "type": "tabStrip", "align": "center" },
          { "type": "stack", "id": "status", "orientation": "horizontal", "spacing": 14, "align": "right", "children": [
            { "type": "part", "name": "shell.downloads", "id": "downloads", "right": "settings", "down": "content", "back": "content" },
            { "type": "statusArea", "alignY": "center" },
            { "type": "clock", "alignY": "center", "margin": [0, 0, 6, 0] },
            { "type": "part", "name": "shell.settings", "id": "settings", "left": "downloads", "right": "power", "down": "content", "back": "content" },
            { "type": "part", "name": "shell.power", "id": "power", "left": "settings", "down": "content", "back": "content" } ] } ] },
        { "type": "hints", "align": "bottomRight", "height": 48, "padding": [40, 0] }
      ]
    }
  }
}
```

This is the package's `layouts/shell.json`, with exactly the numbers ShellPage.xaml had. The root `layer` is
`ShellFrame`, a single-cell grid in the shell's root that holds the frame and sits under every overlay (the game page,
the media viewer, the panels, the tour, the toast and whatever code adds later), so everything is stacked as before:
the backdrop, the content, the header and the hints, back to front.

- `shell.backdrop` is one grid holding the three backdrops in today's order (Home's, with the hero's art and the dock's
  scrim; the plain one; the ambient wash). `shell.content` is one grid holding the five tabs' views and the shield
  over them that takes touches while tabs fade. Each view keeps its own margins; they are its screen's own step.
- The header is the old unnamed header grid: 72 high at the top, 40 of padding at each side, one cell. The profile (a
  horizontal stack of the avatar and the name, 10 apart) sits at the left, the tab strip (LB, the tabs' icons with
  their dot, and RB, 22 apart) in the middle, and the right-hand group at the right, each centred down it. The profile
  and the tab strip are one part each (choice 11), so their own spacings stay inside them in the XAML; the right-hand
  group is the layout's stack, 14 apart, of five parts: Downloads, the battery (`statusArea`, centred down the row),
  the clock (centred, 6 in from Settings), Settings and Power.
- The hints are the footer's row of button hints, 48 high at the bottom right with 40 of padding at each side; the
  row itself (horizontal, 22 apart, filled per tab by the shell's code) is the part's own.

The frame's regions are the content (`shell.content`, where the showing tab's own regions are) and the header's three
buttons. Their moves are the ones the shell made before: Left and Right step between Downloads (only while something
downloads), Settings and Power, and nothing past the ends; Down and B from any of them go into the showing tab, where
its `focus.enter` says for that move, otherwise where it starts (Home: the hero's buttons while the hero shows a game,
otherwise the row; every other tab: its content); Up goes nowhere. Up from the content is Power: a move a tab doesn't
name goes on from the content, so Up from the top of any tab reaches the header's last button. The cursor starts in
the content (`focus.start`), that is, where the showing tab starts.

**Blades.** A frame may draw the tabs as blades instead (`tabStrip` with `style: blades`; Blades, the second official
theme, does). The shell then hands the renderer its blades canvas (`TabBladesHost`, under the key `tabStrip.blades`) in
place of the header's tab strip, and the frame's `tabPanel` (a grid the renderer builds and hands back on
`RenderedLayout.TabPanel`) is the open tab's panel. Where everything goes is `Layout/TabBladeLayout.cs`, free of XAML
and held by the tests: blade X per tab, which blades are next to the panel, the panel's X and width. The blades
themselves are `Controls/TabBlades.cs`: one canvas per tab, made once, with a fill path, its curved edge as a second
path, the LB or RB keycap, the icon and the name turned to run up the blade. A tab change moves the panel and each
blade by a `TranslateTransform` set straight to where it ends, so layout, touches and the focus manager's geometry
(`TransformToVisual`) see the new place at once and nothing is laid out again; the compositor then slides each visual
from where it was over `Motion.Normal` (its `Translation`, as the tabs' views slide). The panel's width changes only
when a tab is hidden or shown, or the frame's size changes. The frame is drawn again on a development switch, so the
shell attaches or leaves out the blades each time it is drawn (`ShellPage.Blades.cs`). A frame without blades leaves
the canvas out of the tree, and its `tabPanel`, if it has one, fills its place as a layer does.

### Scarlett Default's Library, as it is written

```json
{
  "surface": "library",
  "variants": {
    "default": {
      "type": "grid", "columns": [190, "*"], "columnSpacing": 32,
      "focus": { "start": "main" },
      "children": [
        { "type": "rail", "id": "rail", "items": "library.sections", "selected": "library.section",
          "previous": "library.section.previous", "next": "library.section.next", "right": "main", "back": "main" },
        { "type": "grid", "column": 1, "rows": ["auto", "*"], "rowSpacing": 10, "children": [
          { "type": "grid", "columns": ["*", "2*", "auto"], "padding": [6, 0], "children": [
            { "type": "part", "name": "library.count" },
            { "type": "searchBar", "id": "search", "column": 1, "maxWidth": 420, "margin": [12, 0], "typed": "library.search",
              "down": "main", "back": "main" },
            { "type": "part", "name": "library.sort", "column": 2, "alignX": "right" } ] },
          { "type": "coverGrid", "id": "main", "row": 1, "items": "library.tiles", "activate": "library.open", "x": "library.sort.set",
            "up": "search", "left": "rail" },
          { "type": "part", "name": "library.downloads", "row": 1 } ] }
      ]
    }
  }
}
```

This is the package's `layouts/library.json`, with exactly the numbers ShellPage.xaml had. The root `grid` is
`LibraryView` itself (the tab's view, which keeps its own margins in the XAML, as every view does): the rail in a
190-pixel column, 32 from the rest. Above the grid, in a row as tall as it needs and 10 over the grid, are the count,
the search bar (at most 420 wide, 12 in at each side) and X Sort and filter at the right, in columns of one share, two
shares and what it needs, with 6 of padding at each side. The grid and Downloads' list share the cell below.

- `rail` is the Library's rail as a whole (`LibRailPanel`: the LT RT Section line, the sections and the indicator that
  glides to the picked one), `searchBar` its `CatalogSearchBar` and `coverGrid` its `CoverGrid`. For now each is only
  the Library's own control, drawn by its own code, and takes only the Library's own feeds and actions
  (`NodeTypeSpec.Availability`, as the carousel is Home's row). The Store and Game Pass, converted in step 6, kept
  `coverGrid` and `rail` the Library's and gave `searchBar` an entry of their own each (`LayoutCatalog.OwnControl`).
- Achievements and Downloads are fixed pages inside the Library, as before: Achievements lists its games in the grid,
  Downloads shows its own list (`library.downloads`) in the grid's place, and the Library's code switches between them.
  While Downloads shows, the cursor is on the grid's region (`main`), and the Library's code drives the list, as it did.
- The regions keep the IDs the shell's code reads (`ScreenRegions.Main`, `Search`, `Rail`): the grid is where the
  Library starts, the search bar is above it and hides in Downloads (Up from the grid then goes on to the header, as
  before), and the shell steps along the rail itself. `LibraryLayout.Check` holds a layout to these IDs and the start.

The moves are the ones the shell made before: Up from the grid's top row to the search bar while it shows, otherwise
Power; Left from its first column to the rail; Down and B from the search bar back to the grid, Up from it Power; Right,
A and B from the rail back to the grid (B then goes Home, as it did), Up from its top Power, nothing past its bottom;
Down and B from the header into the grid. Nothing else moves the cursor out of a region.

### Scarlett Default's Friends, as it is written

```json
{
  "surface": "friends",
  "variants": {
    "default": {
      "type": "grid",
      "columns": [430, "*"],
      "columnSpacing": 28,
      "focus": { "start": "main" },
      "children": [
        { "type": "grid", "rows": ["auto", "*"], "rowSpacing": 12, "children": [
          { "type": "part", "name": "friends.filters", "alignY": "center" },
          { "type": "part", "name": "friends.list", "id": "main", "row": 1 } ] },
        { "type": "part", "name": "friends.spotlight", "column": 1 }
      ]
    }
  }
}
```

This is the package's `layouts/friends.json`, with exactly the numbers `FriendsSurface` built its page with. The root
`grid` is `FriendsView` (the tab's view, which keeps its margins in the XAML): the list's column 430 wide, 28 from the
panel. In it, the chips in a row as tall as they need, centred down it, 12 over the list.

- The screen has more than the design's first table said, and no empty part of its own: `friends.filters` is LT, a
  chip per service with how many friends it shows, and RT (shown once there are friends); `friends.list` is the list
  as a whole, with its Playing now, Online and Offline sections, its rows and its scrolling; `friends.spotlight` is the
  panel beside it, with the picked friend's game, art and who they are, or, while nobody is picked, the message that
  stands in for an empty tab (checking, nobody yet, or link Steam, Epic or Xbox in Settings). There is no sign-in
  prompt or chat on the tab.
- The tab is built in code, not in ShellPage.xaml, and only when it is first shown or warmed, so it is arranged then:
  the first time its page is built, `FriendsSurface` makes the three parts (a horizontal stack for the chips, a grid
  that holds the list's scroll, and the panel with its corners and colour) and arranges them with
  `SurfaceArrangement.Draw`, logged once as `[Layout] friends: … ms`. Every build after that fills the same parts
  again: the chips and the panel's contents are made again, and so is the list's scroll, which starts at the top and
  scrolls to the pick as before. The layout is resolved when the tab is made (`LayoutSources.Resolve`, section 8),
  since the cursor needs its regions before the tab is first shown, so the log line's resolve shows as 0.
- Its one region is the list (`main`, `FriendsLayout.Focus`). It names no moves, as the tab made none: Up from the
  first friend goes on to the header's last button, Down past the last friend and Left and Right go nowhere, B goes
  Home by the tab's own code, and the header's Down and B come back to the list. The list carries every action the
  controller runs there (Up and Down, A, Y, LT and RT). `FriendsLayout.Check` holds a layout to the list's ID and the
  start.
- For the recipe below: a screen built in code gets its parts from its own code at the moment it builds its page, and
  keeps them; a piece that its code made again on every build (here the list's scroll) goes inside a part that is
  kept, so the layout is drawn once and nothing about the piece changes.

### Scarlett Default's Store, as it is written

```json
{
  "surface": "store",
  "variants": {
    "default": {
      "type": "grid",
      "rows": [44, "*"],
      "rowSpacing": 10,
      "focus": { "start": "main" },
      "children": [
        { "type": "grid", "columns": ["*", 360], "columnSpacing": 18, "children": [
          { "type": "grid", "columns": ["auto", "*"], "columnSpacing": 12, "alignY": "center", "children": [
            { "type": "part", "name": "store.title", "alignY": "top" },
            { "type": "part", "name": "store.status", "column": 1, "alignY": "top" } ] },
          { "type": "searchBar", "id": "search", "column": 1, "width": 360, "search": "store.search", "typed": "store.search.typed",
            "down": "main", "back": "main" } ] },
        { "type": "shelves", "id": "main", "row": 1, "items": "store.sections", "activate": "store.open", "up": "search" }
      ]
    }
  }
}
```

This is the package's `layouts/store.json`, with exactly the numbers ShellPage.xaml had. The root `grid` is `StoreView`
(the tab's view, which keeps its own margins in the XAML): a row 44 high over the shelves, 10 apart. In that row, in
columns of what is left and 360, 18 apart, are the title and the status line beside it (each at the top of its column,
the title's as wide as it needs, 12 apart, the two centred down the row; the Store's code moves the status line onto
the title's baseline itself) and the search box, 360 wide.

- `searchBar` is the Store's own search box: a frame (`StoreSearchFrame`, 44 high with its pill corners, its own look in
  the XAML) holding a text box, the search glyph and Y. Typing searches once it pauses (`store.search.typed`), Enter at
  once (`store.search`). `shelves` is its `ShelfView`, with the featured block at its top; the rows' motion and
  virtualisation are the control's own, untouched. Each is only the Store's own control for now (`Availability`).
- The parts are `store.title` and `store.status` (what the search is doing, or what the Store is).
- The XAML also had a rail of sections in a column 0 wide, collapsed and never filled, left from an earlier Store. Nothing
  showed it, so it is gone rather than placed: section 3's table named a `rail` for the Store because of it.
- The regions keep the IDs the shell's code reads (`ScreenRegions.Main`, `Search`): the shelves are where the Store
  starts, and the search box above them always shows. `StoreLayout.Check` holds a layout to these IDs and the start.

The moves are the ones the shell made before: Up from the top shelf to the search box; Down and B from the box back to
the shelves, Up from it Power; Down and B from the header into the shelves. Nothing else moves the cursor out of a
region: Left, Right and Down past the last shelf go nowhere, and B on the shelves is the Store's own (it clears a
search, or goes Home).

### Scarlett Default's game page, media viewer and loading screen, as written

```json
{
  "surface": "game-page",
  "variants": {
    "default": {
      "type": "layer",
      "focus": { "start": "buttons" },
      "children": [
        { "type": "part", "name": "gamepage.art" },
        { "type": "part", "name": "gamepage.back", "align": "topLeft", "margin": [56, 26, 0, 0] },
        { "type": "part", "name": "gamepage.title", "align": "topLeft", "margin": [72, 100, 0, 0], "width": 680 },
        { "type": "part", "name": "gamepage.buttons", "id": "buttons", "align": "topLeft", "margin": [72, 352, 0, 0],
          "down": ["performance", "media", "about"] },
        { "type": "part", "name": "gamepage.download", "align": "topLeft", "margin": [72, 340, 0, 0], "width": 580 },
        { "type": "part", "name": "gamepage.launch", "align": "bottomLeft", "margin": [72, 0, 72, 76], "width": 660 },
        { "type": "stack", "alignY": "bottom", "margin": [72, 0, 56, 56], "spacing": 14, "children": [
          { "type": "part", "name": "gamepage.performance", "id": "performance", "up": "buttons", "down": ["media", "about"] },
          { "type": "grid", "columns": [460, "*"], "columnSpacing": 40, "children": [
            { "type": "part", "name": "gamepage.description", "id": "about", "up": ["media", "performance", "buttons"] },
            { "type": "part", "name": "gamepage.media", "id": "media", "column": 1, "alignY": "bottom", "up": ["performance", "buttons"], "down": "about" } ] } ] },
        { "type": "hints", "align": "bottomRight", "margin": [0, 0, 56, 16] }
      ]
    }
  }
}
```

This is the package's `layouts/game-page.json`, with exactly the numbers ShellPage.xaml had. The root `layer` is
`GamePageOverlay` itself, so its fade, its hit testing and its trip into a window of its own over a starting game
(`LaunchSurface`) work on the same element. Back to front: the art with its two scrims (one part, `GpArtLayer`, as the
shell's backdrop is: the art's own code and sizing are untouched), Back, the title block (the chips, the logo or the
name, the status line: one part with its own spacing), the buttons, the download in their place, the loading screen's
place, at the bottom the Performance strip (`gamepage.performance`, added later: the game's preset as small tiles) over
the description and the media in the old `GpDetails` grid (a layout grid now), and the page's hint bar. The
buttons are one part whatever registers on `gamepage.action`; while the copy downloads its Pause and Cancel live in
`gamepage.download`, and the cursor is still on the buttons' region, as it was. The page's code shows and hides each
part as before; where it hid `GpDetails` for the loading screen it now hides the description and the media themselves,
which draws the same.

The game page isn't a tab: while it is open it has the controller, and the launcher's one cursor isn't asked. Its rows
are the layout's regions all the same (`GamePageLayout.Focus`, a small graph the page's model owns), and its model's
`gamepage.up` and `gamepage.down` go where the layout's named moves say (`GamePageLayout.Next`), in place of the old
hand-written jumps. The media's row counts as showing only while the game has media. Written down from the old code and
held by the tests:

| From | Up | Down |
| --- | --- | --- |
| The buttons | nothing | the media, or the description without media |
| The media | the buttons | the description |
| The description | the media, or the buttons without media | nothing (it scrolls) |

The Performance strip came after: its row counts as showing only while it has tiles (a game of the library that isn't
an app, where game presets are in force, while it neither downloads nor launches), and then it is the row under the
buttons: Down from the buttons, Up from the media (or the description without media) reach it, and Down from it goes on
to the media or the description. Without it the rows move as in the table. It is optional in the page's check
(`GamePageLayout.OptionalParts`): a theme's own game page that doesn't place it still passes, and the page has no strip.

Inside a row nothing changed: Left and Right along the buttons and the media, Up and Down scrolling the description, B
closing the page, ≡, X and Y as before. No move names Back or B: closing is the page's. The parts that take the cursor
carry what their buttons run (`gamepage.buttons` the page's buttons and their stepping, `gamepage.performance` the
strip's stepping and A, `gamepage.media` the media's).

The media viewer (`layouts/media-viewer.json`) is a `layer` that is `MediaViewer`: its stage (`mediaviewer.stage`, the
picture and the trailer's host, one region `stage` carrying the stepping through the media) filling it, and its hint
bar at the bottom right, 40 in at each side and 24 up, placed as `hints`. The loading screen (`layouts/launch.json`) is a
surface of its own, `launch`, drawn inside the game page's `gamepage.launch` (`GpLaunch`, a grid now): a `stack` 12
apart of `launch.stage` (the stage line), `launch.progress` (its bar), `launch.prompt` (a relayed prompt with its
buttons, 8 further down) and `launch.hint` (the line about a launcher's window). It has the controller as a whole, so
its one region is the prompt, which carries all six of its actions (B cancels and Y shows a launcher's window whether a
prompt shows or not; the model decides each press, as before). Its feeds and actions were the game page's in the catalog
before; they are `launch`'s now (surface-contracts.md).

`hints` is available on the game page and the media viewer as each one's own hint bar, only placed (no property). The
last resorts (`GamePageLayout.LastResort`, `MediaViewerLayout.LastResort`, `LaunchLayout.LastResort`) are the layouts'
arrangements exactly, as the Library's is. All three are arranged in the shell's constructor, before the game page is
made (`SurfaceArrangement.Arrange`), and log `[Layout] game-page`, `media-viewer` and `launch` lines. Each takes the
start's theme's own layout where it has a usable one (section 8); a development switch doesn't draw them again.

For the recipe below, a screen that isn't a tab: step 5 hands the plan to the screen's model or view instead of making
an `IFocusSurface`; step 6 has no `ScreenRegions` entry to delete, and the moves to write down are the screen's own
jumps between its areas; the screen asks its own graph (`FocusGraph.FromPlan` and the first showing target of the named
move) rather than the focus manager, and nothing goes on to the frame. A part that is also the host of another
surface's layout (`gamepage.launch`) must be a `Grid`, since a layout is drawn into a grid.

### Scarlett Default's Settings and side panels, as they are written

```json
{
  "surface": "settings",
  "variants": {
    "default": {
      "type": "grid",
      "columns": ["auto", "*"],
      "focus": { "start": "rail" },
      "children": [
        { "type": "part", "name": "settings.rail", "id": "rail", "width": 236, "margin": [0, 0, 18, 0], "right": "page" },
        { "type": "part", "name": "settings.page", "id": "page", "column": 1, "left": "rail", "back": ["rail", "hub"] },
        { "type": "part", "name": "settings.hub", "id": "hub", "column": 1 }
      ]
    }
  }
}
```

This is the package's `layouts/settings.json`: the frame around Settings' categories and their pages, below Settings'
own head ("Settings", the hub's device and its page head with Back, the breadcrumb and LB / RB, which stay
`SettingsView`'s, as a tab's margins stay its view's). The root `grid` is a grid of `SettingsView`'s second row. Before,
the rail was the first of three columns of one grid, 236 wide and 18 from the next; the rows and the preview had the
other two. The rows and the preview are one part now, the page (`settings.page`, its own grid of the same two columns
and spacing, the preview's column still set to nothing by the code for a wide page), so a column as wide as the rail
(236 and 18 of margin) gives the page exactly the room it had.

- Settings has two layouts chosen by a setting (Appearance → Settings layout), and a view is built for one of them: the
  rail (`settings.rail`, the categories in a column beside the page) or the hub (`settings.hub`, the categories as
  tiles, in the page's place and over it, shown until a category is opened). Like Quick Resume's strip and dock, each
  shows only in its own layout, so the layout places both and needs no `when`: in the other layout Settings hands the
  renderer an empty collapsed element for it, so the auto column is empty on the hub and the page and tiles have the
  width, as before. Living-room PCs arrange Settings no differently. Later a layout could arrange the two layouts
  differently with a `when` on `settings.layout` (`is` `hub`), which would need the feed's words and a part that
  exists in both layouts, or with a variant per layout.
- The regions are the rail, the page and the tiles (IDs `rail`, `page`, `hub`, which `SettingsLayout.Check` holds the
  layout to, with the start on the rail). Settings isn't a tab: while it is open it has the controller, as before, and
  owns a small graph of its own regions (`SettingsLayout.Focus`). Its moves are the ones `SettingsView` made: → and A
  from the rail into the page, unless the category has nothing the cursor can take (the page then counts as not
  showing); ← and B from a category's first page back to the rail, or on the hub B to the tiles (the rail isn't
  showing there) and ← nowhere. B on the rail or the tiles names no move, so it closes Settings, as it did. A on a
  tile opens its category, whose page then has the cursor: that is the tile's own action (`settings.category.select`),
  not a move. Inside a region nothing changed (the rail's and the tiles' own D-pad, a page's sub-pages and values).
- Each Settings view (one each time Settings opens, and one when the layout is switched) is drawn by the renderer from
  the plan resolved once at start-up (`SettingsArrangement`, logged as `[Layout] settings: … ms`). The plan binds no
  feed, so nothing subscribes and a press costs what it did.

```json
{
  "surface": "panel",
  "variants": {
    "default": {
      "type": "grid",
      "rows": ["auto", "auto", "*", "auto"],
      "focus": { "start": "list" },
      "children": [
        { "type": "part", "name": "panel.title", "margin": [16, 0, 0, 20] },
        { "type": "part", "name": "panel.extra", "row": 1 },
        { "type": "padList", "id": "list", "row": 2 },
        { "type": "part", "name": "panel.hints", "row": 3, "margin": [16, 12, 0, 0] }
      ]
    }
  }
}
```

This is the package's `layouts/panel.json`, with exactly the numbers `PadPanel` set: the root `grid` is the panel
itself, in rows as tall as they need but the list's; the title (eyebrow and title, 16 in and 20 over the next row), the
extra content some panels have above the list (a text box, a code), the list (`padList`, the panel's own `PadList`,
placed like a part with none of its properties available) and the hints (16 in, 12 under the list). A panel's side and
width are its own, given by whoever opens it, and so are its padding, background and slide, which follow the side; the
layout arranges what is inside. Settings is a panel too: its view is the panel's body.

- A panel has one region, its list, where the cursor starts; panels have no moves between regions.
- Panels open many times and stack, and Settings builds one per category on every build, so the plan is resolved once,
  when the shell is built (`PanelArrangement`, logged as `[Layout] panel: … ms`), and every panel draws itself from it
  as it is built, with the same calls it made before: rows from lengths worked out once, and each piece's place through
  its typed property. Nothing more is allocated per panel than before. That is why a panel isn't drawn by the
  renderer, whose bookkeeping (the drawn layout's tables, the parts' dictionaries) would be new on every panel, and why
  for now a panel's layout is one grid holding its four pieces directly (`PanelLayout.Check`): the panel's code puts a
  body in the list's place (with the list's placement) and, in an embedded page whose list is hidden, gives the extra
  content's row the room, so the two need rows of their own. A panel built before the shell (none is, today) gets the
  last resort, which is the same arrangement.

A recipe note from this step: a screen that is not a tab takes its regions as above, in a graph it owns, and a screen
drawn many times is resolved once at start-up and drawn from the plan each time, by its own code where the renderer's
bookkeeping would be new work on every opening.

### Scarlett Default's in-game menu and Quick access, as they are written

The menu builds its view each time it opens (over a game, beside one as Quick access, or over Home), so these layouts
are resolved once, when the shell is built, and drawn each time the menu builds its view, at the moment its code made
the same containers before, never while it is shown (`MenuArrangement`; `[Layout] game-menu: … ms` and
`[Layout] quick-access: … ms` are logged once). Neither binds a feed, so nothing is subscribed while the menu is open.
Quick access's card is a surface of its own, `quick-access`, drawn from the in-game menu's model as the media viewer is
from the game page's, because it is arranged differently and a part belongs to one surface only; its parts are named
`quickaccess.*`.

```json
{ "surface": "game-menu", "variants": { "default": {
  "type": "grid", "rows": ["auto", "*"], "focus": { "start": "page" },
  "children": [
    { "type": "part", "name": "gamemenu.tabs" },
    { "type": "part", "name": "gamemenu.page", "id": "page", "row": 1 } ] } } }
```

```json
{ "surface": "quick-access", "variants": { "default": {
  "type": "grid", "rows": ["auto", "*", "auto", "auto"], "focus": { "start": "page" },
  "children": [
    { "type": "part", "name": "quickaccess.tabs", "margin": [0, 0, 0, 10] },
    { "type": "part", "name": "quickaccess.page", "id": "page", "row": 1 },
    { "type": "part", "name": "quickaccess.fullMenu", "row": 2 },
    { "type": "part", "name": "quickaccess.foot", "row": 3, "margin": [0, 12, 0, 0] } ] } } }
```

- **The full menu** (`layouts/gamemenu.json`) is the top bar (layout A, the default of Settings → Appearance →
  Menu layout). `gamemenu.tabs` is the whole bar: the band, the pause chip, LB, the tabs' icons with their dot, RB, and the
  battery and time; `gamemenu.page` is the tab's contents with the hints in a footer row under them. The bar keeps the
  `gameMenu.topBarHeight` token as its own height and the page the `gameMenu.footerHeight` row, so the layout's rows are
  `auto` and `*` and the tokens go on working (a layout could name them as measure tokens now, but Scarlett Default's
  keeps the arrangement it was converted with). The side rail (layout C) is still arranged by the menu's code; with
  variants by setting (or a `when` on a word feed for the menu layout) it could be a second arrangement of the same two
  parts, the bar in a column as wide as the rail instead of a row.
- **The card** (`layouts/quickaccess.json`) is the inside of Quick access's panel, beside a game or app and over Home
  alike: the tab strip 10 over the page (the tab's rows), the Full menu row (beside a game or app when it is offered,
  an empty place otherwise) and the foot (the clock and battery beside the hints, under its hairline) 12 under what is
  above it. The panel itself (its width from the screen, its corners, its slide), its padding (the
  `gameMenu.sidebarInset` token) and the dim part over Home (`quickaccess.homeDim`) stay the card's code.
- **Regions.** The menu's cursor moves on screen among the page's items (Up, Down, Left and Right to the nearest one),
  and LB / RB, B, Y, LT / RT and View are the menu's own buttons wherever it is, so each layout has one region, the page
  (`page`), where the cursor starts, carrying every action. There is no move between regions to name, and the check
  (`GameMenuLayout.Check`, `QuickAccessLayout.Check`) refuses any other node that takes the cursor, since the menu's
  code would never give it one.
- **What stays in code.** Everything inside the page is built per tab, as the tab is shown: the Game tab's sections in
  the model's order (`GameMenuEntries.Sections`), Command Center's board, the settings tabs. The pieces the design names
  inside it (`gamemenu.tileGrid`; the card's header, actions, list headings, lists, rows, apps row and tiles, pictures,
  empty line, board, tiles and edit row) are in the catalog as `Later`: several are drawn once per item, which a part
  can't be, and placing the sections from a layout would draw it on every tab switch and repeat the order the model's
  entries already give.

### Scarlett Default's Game Pass, as it is written

```json
{
  "surface": "game-pass",
  "variants": {
    "default": {
      "type": "grid",
      "rows": [44, "*"],
      "rowSpacing": 10,
      "focus": { "start": "main" },
      "children": [
        { "type": "grid", "columns": ["*", "auto", 360], "columnSpacing": 18, "children": [
          { "type": "stack", "orientation": "horizontal", "spacing": 12, "children": [
            { "type": "part", "name": "gamepass.title", "alignY": "center" },
            { "type": "part", "name": "gamepass.count" } ] },
          { "type": "part", "name": "gamepass.allGames", "column": 1, "alignY": "center" },
          { "type": "searchBar", "id": "search", "column": 2, "width": 360, "typed": "gamepass.search", "down": "main", "back": "main" } ] },
        { "type": "shelves", "id": "main", "row": 1, "items": "gamepass.shelves", "activate": "gamepass.open", "x": "gamepass.all", "up": "search" },
        { "type": "part", "name": "gamepass.results", "row": 1 },
        { "type": "part", "name": "gamepass.loading", "rowSpan": 2, "align": "center" }
      ]
    }
  }
}
```

This is the package's `layouts/game-pass.json`, with exactly the numbers ShellPage.xaml had. The root `grid` is
`GamePassView` (the tab's view, which keeps its own margins in the XAML): a row 44 high over the shelves, 10 apart. In
that row, in columns of what is left, what it needs and 360, 18 apart, are the title and the count (in a row, 12 apart,
the title centred down it), X All games (centred down the row) and the search bar, 360 wide. The search results share
the shelves' cell, and the loading spinner sits in the middle of both rows. (The XAML also had the spinner span two
columns of a grid that has one, which changed nothing, so the layout doesn't say it.)

- `searchBar` is Game Pass's `CatalogSearchBar` (the catalog follows every keystroke, `gamepass.search`) and `shelves`
  its `ShelfView`, with the featured block at its top; the rows' motion and virtualisation are the control's own,
  untouched. Each is only Game Pass's own control for now (`Availability`), as the Store's are the Store's.
- The parts are `gamepass.title` (the heading, which section 3's table left out), `gamepass.count`,
  `gamepass.allGames` (X All games, which a touch opens too), `gamepass.results` and `gamepass.loading`.
- The search results are a part, not a `coverGrid` region as section 3's table had them. While something is searched
  they show in the shelves' place and the cursor stays on the shelves' region (`main`), as it always has: the shell's
  code counts the start region as the content (its ring, Home's hero, a pointer's pick), and a second region would move
  the cursor off it whenever a search starts or is cleared. So, like the Library's Downloads, the region stays the
  place's and Game Pass's code drives whichever of the two shows; `coverGrid` stays the Library's.
- The regions keep the IDs the shell's code reads (`ScreenRegions.Main`, `Search`): the shelves are where Game Pass
  starts, and the search bar above them always shows. `GamePassLayout.Check` holds a layout to these IDs and the start.

The moves are the Store's: Up from the top shelf (or the top row of results) to the search bar; Down and B from the bar
back, Up from it Power; Down and B from the header into the shelves. Nothing else moves the cursor out of a region: B
on the shelves or the results is Game Pass's own (it clears a search, or goes Home), and so is X (All games).

What the Store and Game Pass add to "Converting a screen" below:

- **XAML that never shows isn't a piece.** The Store's rail was collapsed in a column 0 wide; it went, with the code
  that set its letters and its transition, instead of becoming a part no layout should place.
- **Two controls in one place, one cursor.** When a screen swaps two controls in one place under one cursor (Game
  Pass's shelves and search results), the region is the place's: the control the shell's code treats as the content is
  the region, and the other is a part, as the Library's Downloads is.
- **Feeds that change outside the model** (a loading flag or a catalogue read from the feed object) can't be noted
  before the change. The model keeps the values it last announced while something listens, the surface tells it when
  its feed changed, and it announces what differs (step 7 of the recipe, "note the feeds' values before", covers only
  changes the model makes itself).
- **A smart primitive shared by two screens** keeps one entry per surface in `Availability`, each with that screen's own
  values (`LayoutCatalog.OwnControl`); each screen supplies its own control.

### 3. Parts per screen

Named from what is on screen today. Each row is one surface of the catalog (`LayoutCatalog.Surfaces`) with the parts
and smart primitives a layout can place on it. The catalog's other two surfaces, `livingroom` and `tour`, have feeds and
actions but no parts: they take tokens only.

| Surface | Parts and smart primitives |
| --- | --- |
| Shell | `shell.backdrop` (Home's backdrop with the hero's art, the plain backdrop, the ambient wash), `shell.content` (where the showing tab goes: the tabs' views), `shell.profile` (the avatar and the name), `tabStrip` (LB, the tabs' icons and RB, one piece), `shell.downloads`, `statusArea` (the battery), `clock`, `shell.settings`, `shell.power`, `hints` (the footer's). `shell.overlays` and `shell.toast` are named but come with steps of their own: no layout places them yet |
| Home | `home.quickResume.dock`, `home.hero.source`, `home.hero.title` (logo or name), `home.hero.meta`, `home.hero.friends`, `home.hero.buttons` (Play, Options, and Game preset while the game's preset is on), `home.hero.stats`, `home.quickResume.strip`, `home.jumpLabel`, `carousel` on `home.games`, `home.empty` |
| Library | `rail` on `library.sections`, `searchBar`, `library.sort`, `library.count`, `coverGrid` on `library.tiles`, `library.downloads` |
| Game Pass | `gamepass.title`, `gamepass.count`, `gamepass.allGames`, `searchBar`, `shelves`, `gamepass.results` (the search results in the shelves' place: a part, not a `coverGrid`, see "Scarlett Default's Game Pass"), `gamepass.loading` |
| Store | `store.title`, `store.status`, `searchBar`, `shelves` (the XAML's rail was never shown, so it isn't a piece: see "Scarlett Default's Store") |
| Friends | `friends.filters` (LT, the service chips, RT), `friends.list` (the sections and rows), `friends.spotlight` (the picked friend's game and who they are, or the message while nobody is picked; the design's `friends.empty` is this panel's own message) |
| Game page | `gamepage.art`, `gamepage.back`, `gamepage.title` (chips, logo or name, status), `gamepage.buttons`, `gamepage.download`, `gamepage.launch` (where the loading screen goes), `gamepage.performance` (the Performance strip, optional), `gamepage.media`, `gamepage.description`, `hints` |
| Media viewer | `mediaviewer.stage`, `hints` |
| Loading screen | `launch.stage`, `launch.progress`, `launch.prompt` (a relayed prompt and its buttons), `launch.hint` |
| Settings | `settings.rail` or `settings.hub` (each shows in its own Settings layout), `settings.page` (rows and preview) |
| Side panels | `panel.title` (eyebrow and title), `panel.extra` (the content some panels have above the list), `padList` (the panel's list), `panel.hints`; a panel's side, width, padding, background and slide are its own, given by whoever opens it, not parameters |
| In-game menu | `gamemenu.tabs` (the top bar), `gamemenu.page` (the tab's contents and the hints); `gamemenu.tileGrid` (the full menu's Game tab) named for later |
| Quick access | the card (`quick-access`: the `quick` context beside a game or app and the `home` context over Home, drawn alike): `quickaccess.tabs`, `quickaccess.page` (the tab's rows), `quickaccess.fullMenu` (`quick` only), `quickaccess.foot`; named for later: `quickaccess.homeDim` (`home` only), `quickaccess.game.header`, `quickaccess.game.actions`, `quickaccess.listHeading`, `quickaccess.openNow`, `quickaccess.recent`, `quickaccess.listRow` (both lists' rows, Recent's compact), `quickaccess.appsRow`, `quickaccess.appTile`, `quickaccess.rowPicture` (rows' and tiles' pictures), `quickaccess.listsEmpty` (over Home, while every list is empty), `quickaccess.tileBoard` (Command Center: `quickaccess.quickTile` by ID at Normal or Wide, `quickaccess.sliderTile` and `quickaccess.powerSliderTile` for Wide sliders and Power, `quickaccess.editPanel` beside the card while the board is edited, with the tiles to add under their headings and Reset to default) |

The in-game menu and Settings start with these few large parts. Their insides are the most hand-built code in
Scarlett (the menu's view is 3,900 lines), and cutting them finer can wait until an author asks for it: a part can be
split into smaller ones later without breaking layouts that use the large one.

**Row words.** One shared part draws every menu row's words: `FitText` (`Controls/FitText.cs`). A row's title and
description in the side panels and confirmation dialogs (`PadList`), Settings' rail and the hub's tiles are built with
it, and the in-game menu's rows will be. A row that doesn't have the cursor shows one line ending in "…". On the
focused row a title that doesn't fit scrolls sideways (it waits `marqueeDelay`, moves at `marqueeSpeed` pixels per
second, holds at its end for `marqueeHold`, jumps back and goes again), and the description wraps in full, the row
growing to hold it. Rows of a set height (Settings' rail) and the hub's tiles can't grow, so their words scroll
instead. With motion off (`Motion.Scale` 0: `motionScale` 0, or Windows' Animation effects off) nothing scrolls and the
words wrap. A layout's `text` that names an `overflow` is the same part ("Drawing a layout" below), so a theme's
tokens change Scarlett's own rows and its own texts alike.

### 4. Data: feeds, change notice and item fields

- **Feeds by ID.** A node binds to a feed with the IDs in [surface-contracts.md](surface-contracts.md), read through
  `SurfaceModel.Read`.
- **Change notice.** `SurfaceModel` has `FeedChanged(id)`. Each model raises it for the feeds an action or an
  outside change touched. Parts keep redrawing themselves as they do today; the notice is what generic primitives and
  templates redraw from. The tests hold each model to it (an action that changes a feed says so). Home's model raised
  it first (step 3, part A), and every other model got it in the step that converted its screen: the Library's, Game
  Pass's, the Store's, Friends', the game page's, the loading screen's and Settings' raise it now. The in-game menu's
  doesn't yet, as no layout of the menu or of Quick access binds a feed (step 10). Home's raises it synchronously,
  once per changed feed per call, for every action, `Refresh`, `ShowQuickResume` and the `HeroFromQuickResume`
  setter, after the call has changed everything. A list feed counts as changed when it holds other games, not when
  it was only built again. With no subscriber nothing is noted, so a press costs what it did. The placement feed
  gives the placement shown since the last `Refresh` (what Home draws), not the setting as it is now. The Library's
  model raises it the same way (step 5), for every action and `LayOut`; its counts, tiles and stores read the library
  as it is, so they are compared by value (the tiles by their keys, progress and shape) and announced when an action
  or a lay-out finds them changed. Since the library has already changed when `LayOut` is called, the comparison is
  with the values as last told, kept only while something listens (the rail, its counts, the picked entry's listing
  and the stores), not with the library as it is at the call. Game Pass's and the Store's models raise it too (step
  6), for every action that changes a feed, Game Pass's `Build`, the Store's `PickFront` and each step of a search
  (the status line as it goes, the rows when it finds). Their loading feeds and the feeds read from the catalog change
  in the feed objects, outside the models, so the shell's code tells each model when its feed changed
  (`CatalogChanged`, `ShelvesChanged`), and the model compares every feed with the value it last announced, kept only
  while something listens. When nothing was kept yet (something started listening since the last change), such a call
  announces every feed once. The front, the shelves, the rows and the results are compared by the games they show.
  Friends' model raises it for every action and `Refresh`, its lists compared by the friends in them (step 7); the
  game page's and the loading screen's (step 8, the loading screen's view bracketing its own changes to the prompt and
  the window) and Settings' (step 9) for theirs.
- **Item fields.** A template is drawn for one item of a feed. Every feed of items, or of one item, says what its
  items are (`LayoutCatalog.FeedItems`), and each kind of item has its own fields (`LayoutCatalog.FieldsOf`): a
  template binds to them by name. A name gives the same kind of value in every kind that has it (`title` is text,
  `installed` a yes or no), so a template is checked on its own against every field there is, and again against the
  items of each feed a `list`, a `carousel` or a `template` node draws it for. Images load through `ArtworkService` at
  the size the node is drawn at, into its cache, and are let go with the node.

  | Kind | Feeds |
  | --- | --- |
  | Game | `home.games`, `home.quick-resume`, `home.hero` (one), `library.tiles` |
  | Store game | `store.front`, `store.games`, `gamepass.front`, `gamepass.games`, `gamepass.search.results` |
  | Friend | `friends.people`, `friends.playing`, `friends.online`, `friends.offline`, `friends.selected` (one) |

  A game's fields (the names the plugins get in `GameInfo`):

  | Field | Kind | For a game |
  | --- | --- | --- |
  | `title` | text | its name (a Library title's name) |
  | `subtitle` | text | the hero's state line: Suspended or running in the background (and paused), otherwise the last-played line |
  | `store` | text | the store as Home's source pill names it |
  | `lastPlayed` | text | "Last played" and how long ago, or "Not played yet" |
  | `playTime` | text | time played as the hero's pill shows it; empty when nothing is recorded |
  | `badge` | text | "Running" or "Suspended" while the game is in Quick Resume; empty otherwise |
  | `installed` | flag | true for every library game, as `GameInfo` has it; a Library title's own (false for one only owned) |
  | `art.cover`, `art.wide`, `art.square`, `art.logo` | art | the cover, landscape, square and logo art |
  | `art.icon` | art | an app's own icon alone on a clear square (`ArtKind.Icon`, as the Library's Apps draw it); none for a game |

  Every text is one of Home's translated strings, made by the same helpers (`L10n`, `RelativeTime`, `PlayStats`,
  `HomeFeed`), so no new string needs translating. The Library's tiles are games: a game's or an app's, a title's (its
  copy played last; a title only owned in a store has its name, `installed` false and its store's cover and wide art),
  an achievements tile's game; Recent unlocks and the Add tiles have their `title` as the grid names them and nothing
  else (`LibraryTileProjection`, made in the app by `GameFields.ForLibrary`).

  A store game's fields (the Store's `StoreGame`, Game Pass's `StoreItem`; a View all tile isn't one):

  | Field | Kind | For a store game |
  | --- | --- | --- |
  | `title` | text | its name |
  | `price` | text | on the Store the cheapest copy's price as the game page shows it ("Game Pass" when that is the way); on Game Pass the price the catalog gives, often none |
  | `badge` | text | what its shelf tile's badge says: on the Store the price or Installed, Owned or a download's state; on Game Pass Installed, Coming soon, Leaving soon or a download's state |
  | `installed` | flag | a copy is installed |
  | `art.cover`, `art.wide` | art | the store's cover and wide art, under the shelves' own cache keys, found by name when the store gives none |

  A friend's fields (`Person`; never their ID or profile):

  | Field | Kind | For a friend |
  | --- | --- | --- |
  | `name` | text | their name |
  | `status` | text | the line under it as the Friends tab writes it (playing, online, last played, last online) |
  | `game` | text | the game they play now, or played last |
  | `service` | text | Steam, Epic or Xbox |
  | `online` | flag | they are online |
  | `art.avatar` | art | their picture from the service (cached as Scarlett's other art is) |

  The store games' price, badge and installed depend on the library and the downloads, so each tab makes its own
  projection (`StoreSurface.Items`, `GamePassSurface.Items`, `StoreProjection`); a friend's is `FriendsSurface.Items`
  (`FriendProjection`). Each field is read from the item the model already holds, only when a template asks for it:
  no list is copied and nothing is worked out ahead.

  A field of the wrong kind for its node is an error (an image needs an art field, a `when` a text or flag field), and
  a field needs an item: inside a template, or with a `feed` that gives one item (`home.hero`, `friends.selected`). A
  field the items haven't got is an error at the node that draws them, which names the fields they have. The
  projection is `IItemProjection` (`GameProjection` for games, made in the app by `GameFields.Create`); an art field gives
  an `ArtSource` (a library game's art by shape, or a picture by its address and cache key), never a path.
- **Which screens hand their items over.** Home, the Library, the Store, Game Pass and Friends hand a drawn layout
  their model and their items' fields (`SurfaceBinding.Model`, and `Items`, made only when a node first reads a field
  through `SurfaceBinding.ItemsFrom`: the Library's `GameFields.ForLibrary`, the Store's and Game Pass's own
  `StoreProjection`, Friends' `FriendProjection`). Closing part B left that wiring to later; the tabs got it when they
  handed over their drawing (Progress, last bullet). The other screens (the game page, the media viewer, the loading
  screen, Settings, the panels and the menus) still draw their layouts with no model and no projection, so a node that
  reads a feed or a field there is refused when it is drawn and the screen draws its last resort (section 8).
- **Actions on an item.** A `list` or a drawn `carousel` runs its buttons' actions with nothing, so the action acts on
  what the model has picked (Home's `home.open`, Friends' `friends.play`), or, for an action that takes the item it
  acts on (`library.open`, `store.open`, `gamepass.open`; `ActionSpec.Takes`), with its own pick: the item at its
  `selected` feed's place in its `items` feed, read when the button is pressed. An action that takes a place, text or
  anything else is an error on a list's button, and so is one that takes an item of another kind; `previous` and
  `next` take nothing. A list or carousel with no `selected` feed keeps its own pick (`ListPick`), since the Library,
  the Store and Game Pass keep their picks in their own controls and have no place feed: it starts on the first item,
  steps one item at a time along its axis and stops at the ends, stays on the same item (by its focus ID, `ItemKeys`)
  when the items change, otherwise at the same place moved back onto the last item, and hands that item to an action
  that takes one. A list picks among the 30 it draws. Its `previous` and `next` are then never run, so binding either
  without `selected` is a warning.
- **No paths or launch targets.** A field never gives a file path, a launch argument or an account ID. An action
  bound on an item runs on that item's own identity, held by Scarlett.

### 5. Templates

A template is a named tree of basic primitives for one item or one control, with visual states (`focused`,
`selected`, `pressed`, `disabled`) as property changes over a motion token's duration.

A template file has a `name`, a `root` node and `states`; a state has a `duration` (a duration token or
milliseconds) and `set`, the properties it changes by node `id`:

```json
{
  "name": "game-list-row",
  "root": { "type": "stack", "orientation": "horizontal", "children": [
    { "type": "image", "field": "art.cover", "width": 48 },
    { "type": "text", "id": "title", "field": "title", "size": "body", "color": "textSecondary" } ] },
  "states": { "focused": { "duration": "durationFast", "set": { "title": { "color": "accent" } } } }
}
```

States, as drawn:

- `selected` is on while the item is the one its list picks (at its `selected` feed's place, or its own pick); `focused`
  while it is picked and the list has the cursor (and, for a `template` inside a `button`, while the button has it).
  `pressed` and `disabled` are parsed and validated, but nothing turns them on yet.
- Several states can be on at once. Each property follows the last state in the order `selected`, `focused`,
  `pressed`, `disabled` that is on and sets it; with none on, it is back at the value the template gave it.
- A state may change `opacity`, `color`, `size`, `weight`, `text`, `fill`, `stroke`, `strokeWidth` and `radius` of
  its own nodes. Only `opacity` animates, over the state's duration on the compositor (scaled like every other motion,
  so reduced motion stops it); every other property switches at once. A change to any other property is a warning.
- A template is built from basic primitives only, and holds no `button` (a region inside an item) yet.
- A template is drawn for one kind of item: the fields it reads (and those of a template it places for the same item)
  must be fields of the items of the feed each `list`, `carousel` or `template` node draws it for (section 4). A
  template drawn for games on Home and for friends on another screen would be refused at the second.
- A template node or a list naming a template that is built in (`"builtIn"` in `theme.json`) is an error: a built-in
  template is drawn only by Scarlett's own control. So is one that is missing, or one that places itself.
- A carousel's `tile` is a template like a list's, and its root gives its `width` (an error otherwise): every tile is
  that wide, which is how the carousel knows which tiles are in view without building the others. Its root's `height`,
  when given, is the row's; otherwise the first tile laid out gives it.

Scarlett Default's templates (`home-tile`, `game-card`, `pad-row`, `panel`, `toast`, `empty-state`) are listed in
its package under their names but drawn by today's controls, not from JSON: `theme.json` maps each template name to
its file, or to `"builtIn"` for one of these. A theme replaces one by defining a template with the same name; the
control then draws its items from the theme's template. This keeps the default tiles and rows byte-for-byte what they
are, and still lets a theme redesign any of them. As built, the loader merges such a replacement (a file in place of
`"builtIn"`, and back), but no control draws a theme's template in place of its own yet: the template can only be drawn
by the theme's own `template` nodes, lists and carousels.

### 6. Actions and input

- A focusable node names the actions its buttons run: `activate` for A, and optionally `x`, `y`, `menu`.
  Smart primitives also name their moves (`previous`, `next`).
- Who presses them. A part and a control a screen supplies (Home's row, the Library's rail, grid and search bar, the
  shelves, a panel's list) run their own actions. A region the renderer draws itself (a `button`, a `list`, a `carousel`
  drawn from its tile: `LayoutCatalog.IsGeneric`) runs what it binds through the surface's model: with the cursor on it,
  A, X, Y and ≡ run its `activate`, `x`, `y` and `menu` from the shell (`RenderedLayout.Press`, before ≡ would open
  Options), and the presses along a list's or carousel's axis its `previous` and `next` from the screen
  (`DrawnRegions.Press`, from Home's `LayoutInput` and each tab's own input). A press it binds nothing to is the
  screen's, as before. This works on a surface whose cursor is the launcher's and that hands the shell its drawing
  (`ILayoutSurface`, listed in `LayoutCatalog.RunsGenericActions`): Home, the Library, the Store, Game Pass and Friends,
  under a theme's layout. Under Scarlett Default's no tab draws a generic region, so a tab's press costs a null check,
  and a press of A, X, Y or ≡ a type check and one getter call. The game page, Settings and the in-game menu have input
  of their own: each would need its input code to ask its drawn layout the same way (`Press` with the region it has the
  cursor on), which none does, so a generic region there runs nothing.
- LB / RB, ≡, View, B and the Settings and power buttons stay global. A layout can't unbind them. Where a region
  has no use of its own for B (Home's buttons and Quick Resume, the Library's rail, the header), it sends B on as the
  `back` move (section 7).
- The footer's hints come from the focused node's actions, as they come from the focused screen today.

### 7. Focus manager

As built in step 4, part B (`Scarlett/Layout/FocusManager.cs`, free of XAML and tested):

- **Regions.** Every node that takes the cursor and has an `id` is a region: a button, a `carousel`, a `list`, a part
  that takes the cursor. Inside a region the node handles the controller itself (Left and Right along the row, Up and
  Down along a list or the panel, Play and Options on the hero's buttons), and the region's pick stays in its model.
  When it can't use a press (the end of the row, the top of the grid, a direction across its axis, B), it asks the
  manager (`IShellHost.Leave`), which answers from the named moves; nothing else moves the cursor between regions.
- **Named moves.** A node can name its neighbour for each move: `up`, `down`, `left`, `right`, and `back` (the B
  button, where a region sends it on). A move is one target or a list tried in order, and a target is a node's `id`
  or an object with the `id` and a `when` of its own (one comparison with one of the surface's feeds, as a node's
  `when`):

  ```json
  "up": ["strip", { "id": "buttons", "when": { "feed": "home.on-game" } }]
  ```

  The cursor goes to the first target that is showing and whose `when` holds. The condition is the move's, not the
  region's: Home's buttons take the cursor from the header while the hero shows a game, but from the row and the strip
  only while the row's pick is a game, and those two differ on the Full library tile once the hero shows a Quick
  Resume card. Decision 7's "a region can say when it takes the cursor" couldn't give both, so it is built this way.
- **Where the cursor starts and lands.** A variant's root says where the cursor starts (`"focus": { "start": "row" }`)
  and, optionally, where it lands coming in from the frame, by move (`"enter": { "down": [...], "back": [...] }`,
  targets as a move's); a move it doesn't name lands on the start. Landing on a region by Left puts the cursor on its
  last place (Options, coming to the hero's buttons from the panel), any other move on its first.
- **One graph.** The frame's regions (from `shell.json`: the content and the header's buttons) and the showing tab's
  are one set. A move a tab doesn't name, or whose targets none can be taken, goes on as the same move out of the
  frame's content region (`shell.content`): its `up` is Power, so Up from the top of any tab reaches the header. A
  frame move to the content enters the showing tab. Scarlett Default's layouts name every move the old code made, so
  the cursor goes exactly where it went.
- **What a move does.** The shell puts the cursor where the manager answers and does what the old zones did on a
  move: the rings are drawn again, Home hears that the cursor went to the cards or back to where a tab starts (its hero
  follows), the footer's hints follow, and the move sounds. Showing a tab puts the cursor where the tab starts without
  a sound; showing the same tab again leaves it on its search bar. A search bar keeps its own path (A to type, the
  keyboard) and leaves by its moves.
- **A screen without a layout.** Before each tab had its layout, the tabs joined through regions written in code
  (`ScreenRegions`): the content (`main`) everywhere, and the search bar (`search`) above it on Game Pass and the Store
  (Up from the top onto it, Down and B back). Every tab of Scarlett's own takes its regions from its layout now, with
  the same IDs: the Library's since step 5 (`LibraryLayout.Focus`), Game Pass's and the Store's since step 6
  (`GamePassLayout.Focus`, `StoreLayout.Focus`) and Friends' since step 7 (`FriendsLayout.Focus`). A tab offers them as
  `IFocusSurface`; one that doesn't, a plugin's page or another plain tab, is one region, `main`
  (`ScreenRegions.Plain`).
- **Restoring.** The cursor is saved as a region ID, its place, and the item's focus ID (the IDs the view models
  already have), so it survives a rebuild and a theme change: a development switch puts it back on the same game in
  the region with the same ID when the new layout has it showing, otherwise where the layout starts.
- **Spatial moves** (step 11). Opt-in per variant: `"focus": { "start": "row", "spatial": true }`. In a spatial variant
  a direction a region doesn't name goes to the nearest showing region on screen that way (`SpatialMove`, on plain
  rectangles, `FocusRect`): a region lies that way when it reaches further in that direction than the cursor's region
  and starts beyond its near edge (one around the cursor, as the frame's content around the header, lies in no
  direction); one that overlaps the cursor's row (Left, Right) or column (Up, Down) comes first, then the smallest gap,
  then the middle closest across the move, then the first in the tree. A named move still wins, and a region that names
  a move whose targets can't be taken isn't filled spatially; `back` is never spatial. From a tab the order is the named
  move, the spatial rule inside the tab, then on to the frame by the frame's named moves. A spatial frame steps between
  its own regions the same way, and a pick of the content enters the showing tab as a move to it does. Without
  `spatial` a move that names nothing goes where it did, and no Scarlett Default layout sets it (a test holds that).
  The rectangles are asked for only when a spatial move is made: the graph's `bounds` answer (each region's element in
  window coordinates, `LayoutBounds.Of`) is called for the cursor's region and every other showing region once, which
  allocates one transform object per region on that press and nothing else; a press a named move answers asks nothing.
  As built, the frame and Home give their graphs the answer (`ShellPage.Focus`, `HomeSurface`), and so does a tab
  (the Library, the Store, Game Pass, Friends) whose layout draws a generic region (`DrawnRegions.Focus`, which also
  reads a move's `when` from the tab's feeds). A tab whose layout draws none, as every Scarlett Default tab layout,
  builds its graph with no `bounds` and no `when`, so its `spatial` is read and does nothing there. The screens that
  aren't tabs (the game page, Settings, the in-game menu) keep named moves only: they read their moves through their
  own code (`GamePageLayout.Next`, `SettingsLayout.Move`), so a spatial rule there would mean changing their input
  handling.
- **Reachability.** Before a layout is used, the validator walks the named moves and checks that every action the
  contract marks Required is on a region the cursor can reach, in each variant. It checks that each target and entry is
  a region and that a target's `when` compares one of the surface's feeds, then follows every move (`back` too) from
  `focus.start` and from every place `focus.enter` lands; every target of a list counts, as any of them may be the one
  taken. A Required action no reached region carries is an error at the variant, which names the regions that carry it
  if no move leads to them. A generic region's bound actions count only on a surface where something presses them
  (`LayoutCatalog.RunsBoundActions`, section 6): on Home and the four tabs they count; a button binding a game page
  action carries nothing yet, so the walk reports that action out of reach. Any other region no move leads to is a
  warning at its path. A variant with no start, or one that isn't spatial and has several regions and no named moves, is
  left to the on-screen check, with a warning when it has Required actions. A spatial variant is checked here only for
  what it names (each target a region); what the named moves don't reach is walked after drawing. The moves that go on
  from the frame aren't in a surface's file; the tests walk the frame and the tab together. Scarlett Default's shell and
  Home, and the development theme's Home, pass with no problems.
- **The on-screen check** (step 11, `LayoutGeometry`, rectangles in and problems out, tested). Once a theme's layout is
  drawn and laid out, it is measured (`LayoutBounds.Check`): every showing region that carries an action the contract
  marks Required must have a rectangle that isn't empty and lies inside the host
  (half a pixel allowed), and in a spatial variant the walk from the start and every entry, by every named move's
  showing targets and the spatial rule over the measured rectangles, must reach each of them. The walk takes the
  spatial rule from the variant, not from the screen, so on a screen that measures but doesn't move spatially (the game
  page, the media viewer, the loading screen, a tab whose layout draws no generic region) a spatial variant can pass
  with a region only the spatial rule reaches, which the cursor then can't. A failure is an error at
  the region's path, logged, and the package is drawn again with Scarlett Default's layout for that surface, as a
  switch to a package whose layout can't be used is: the frame keeps Scarlett Default's
  (`ShellArrangement.ArrangeTheme`, the log saying its shell.json failed the on-screen check) and Home draws Scarlett
  Default's (`HomeArrangement.ArrangeTheme`'s fallback). That holds for the frame and Home, which can be drawn again; a
  screen arranged once at start-up only logs a failure and keeps its layout until the next start (section 8, "A
  screen's on-screen check"). A theme is still drawn when it is applied, a development theme named at
  start in the shell's constructor, before the first frame; the check follows, once per arrangement, on the dispatcher:
  the frame's once the frame has a size, Home's once Home has come on screen and set its regions for the layout, so
  what Home's code shows and hides is measured as the player sees it. It never runs per frame or on a feed change, and
  never for Scarlett Default's own layouts, which the tests hold, so start-up without a theme pays nothing.

### 8. Loading and validating a package

Phase 4 loads bundled packages only: a folder of `theme.json`, `layouts/*.json` and `templates/*.json` shipped inside
Scarlett. Import, ZIP handling, the theme picker and recovery are phase 5 and follow extension-design.md.

- The parser, the node model and the validator are free of XAML and linked into the tests, so the Scarlett Default
  package is validated on every build and CI run.
- The validator reports by file and JSON path, with a sentence the author can act on. Errors: unknown node types,
  surfaces, feeds, actions, templates and tokens (a token of the wrong kind too), parts used on the wrong surface,
  children under a node that holds none, a duplicate `id` in a variant, a move or `focus.start` that points at no node
  or at one that doesn't take the cursor, a `when` on an unknown feed, a missing `default` variant, a Required action no
  region the cursor reaches carries, and the limits: depth 12, 400 nodes per variant, 60 per template (`LayoutLimits`).
  Warnings: a property the node type doesn't know (so a newer optional field doesn't break an older Scarlett), an
  unknown variant, state or token section. A variant that isn't spatial and has no named moves at all, or one without
  `focus.start`, is left to the on-screen check with a warning; a spatial variant is walked on screen (section 7, "The
  on-screen check"). `spatial` that isn't true or false is an error; `focus` anywhere but a variant's root is a warning.
- A Required action is one the contract marks Yes. Where the contract ties it to something a layout can leave out, it is
  required only while that is in the layout: Quick Resume's actions while `home.quickResume.strip` or
  `home.quickResume.dock` is. Conditions on the game or the moment ("with more than one copy", "while it downloads",
  "over a game") count as always. The media viewer is drawn from the game page's model and only stepping through the
  media is required there.
- The loader reads a package through a small file interface (relative path in, bytes out, at most 512 KiB a file;
  JSON nests at most 64 deep), so the tests load from memory or the repository's folder. The app reads Scarlett
  Default from its own assembly: the package's files are embedded resources named `Scarlett.Themes.scarlett.default/`
  and their path in the package (`EmbeddedPackageFiles`), so the package can't be missing or edited on disk and
  costs no file search at startup. It refuses paths that leave the package (`..`, `.`, empty segments, rooted paths,
  drive letters, backslashes) and links. A package inherits the
  layouts, templates and tokens it doesn't define from its `base`, `scarlett.default` when it names none; Scarlett
  Default has no base, and a chain is at most four packages long.
- A surface with no layout in the active package, or whose layout fails (on screen too, for a theme's frame and Home),
  uses Scarlett Default's. The loader decides the first: a package inherits every layout it doesn't define from its
  base, and every chain of bases ends at Scarlett Default, so a package without `shell.json` (the development theme,
  for one) gets Scarlett Default's `layouts/shell.json`, named `scarlett.default/layouts/shell.json` in its problems.
  If Scarlett Default's own can't be used (a load, validation or drawing error), each problem is logged once under
  `[Layout]` and the surface is arranged by a last-resort rule in code, so it still works: for Home, the panel at the
  top right, the hero's lines at the top left, the strip, label and row at the bottom and the empty text in the
  middle, with none of the layout's margins (`HomeLayout.LastResort`); for the shell and every other screen, exactly
  Scarlett Default's arrangement, numbers included, since a frame without its paddings and heights would overlap the
  tabs and a Library without its columns would put the rail over the grid (`ShellLayout.LastResort`,
  `LibraryLayout.LastResort` and each screen's own, held to the layouts by the tests). The shell's own check
  (`ShellLayout.Check`) needs every part and smart primitive of the frame placed exactly once: one left out would
  leave that piece off the screen; every other screen's `Check` holds its layout to the same, and to the region IDs
  and the start its code reads. The tests make this practically a build failure: Scarlett Default must load, validate
  and resolve with no problems, and its Home must place every Home part and the row once.
- The package's token sections are applied to the static tokens before the shell is built ("Token values" below).
  For Scarlett Default the values are the compiled ones, and a test holds the two equal.
- **An error costs only what it is in** (`ThemeLoadResult`, `ThemeLoader.ScopeOf`). An error in a layout file, or at
  `theme.json`'s `layouts` entry naming it (a file that is missing, say), costs that surface: it uses Scarlett Default's
  (`LayoutFails`). One in a template file, or at its `templates` entry, costs the surfaces whose layouts draw that
  template (`TemplateFails`; the resolver says which template stopped the layout). A token value that can't be used (the
  wrong kind, a name that isn't a token, a negative size) is left out when the chain is merged, so that token keeps the
  value of the theme the package builds on, in the end Scarlett Default's, and nothing else is lost. Every other error
  rejects the package (`Rejected`): one in a manifest, anywhere else in `theme.json` (`apiVersion`, `base`, `listCursor`),
  or in the chain of bases (one missing, a circle, too long). Each is logged once with its file and path, when the
  package is loaded. A rejected package applies no token value and draws no layout.
- **At start-up every screen follows the active theme** (`LayoutSources`, one path for all of them). The active theme is
  the one the frame and Home are drawn from at start: in phase 4 the package `dev-theme` names (Debug builds only), as
  `App.OnLaunched` loads it to apply its token values (`PackageTokens.LoadedAtStart`), so it is read once; the shell
  logs its problems once and gives it the device. For each screen arranged once at start-up (the Library, Game Pass,
  the Store, Friends, the game page, the media viewer, the loading screen, Settings, the side panels, the in-game menu
  and Quick access), `LayoutSources.Resolve` takes the theme's own layout for it when the theme has one (not inherited
  from Scarlett Default) that loads, validates, resolves and passes the screen's own `Check`; otherwise Scarlett
  Default's, from the shell's load, with a warning naming the theme's file when the theme's own failed; and the screen's
  arrangement draws its last resort when neither can be used. The log line says which: `[Layout] library from
  scarlett.blades: … ms`. Without a theme it is the screen's own resolve on Scarlett Default and nothing else, so
  the same files are read and the same work done as before: one embedded load of Scarlett Default at start-up, and no
  other package. With a theme the package is loaded once (it was loaded twice before, for the tokens and for the
  frame and Home) and each screen with a layout of its own resolves it once more than Scarlett Default's.
- **A screen's on-screen check.** A screen drawn by the renderer from a theme's own layout (the tabs, the game page, the
  media viewer and the loading screen) is measured once, the first time it is laid out (a tab when it is first shown
  or warmed, an overlay when it first opens), by the frame's and Home's check (`HomeArrangement.OnScreen`, one size
  handler hooked only then, `SurfaceArrangement.WhenLaidOut`). Such a screen can't be arranged again while Scarlett
  runs, so a failure is logged and its layout stays until the next start. Settings, the panels and the menus aren't
  measured: they are drawn again on every opening (the panels by their own code, not the renderer), and a check there
  would sit on that path; the validator's walk of their named moves stands for it.

A package is a folder with `manifest.json` (as [extension-design.md](extension-design.md#package-format-and-lifecycle)
has it, `kind` `theme`), the `theme.json` it names, and the files that names. `theme.json` has `apiVersion`, an optional
`base`, an optional `listCursor` (`glide` or `snap`: how the cursor travels inside the theme's lists that don't say;
inherited from the base, `glide` when no package in the chain says; any other value is an error), the token sections by
kind (`colors`, `type`, `radii`, `durations`, `measures`, each token name to its value), `templates` (name to file, or
`"builtIn"`) and `layouts` (surface to file). This replaces the draft in modular-architecture.md, whose sections
(`typography`, `shape`, `motion`) and list of template files came before the token names were settled:

```json
{
  "apiVersion": 1,
  "base": "scarlett.default",
  "colors": { "accent": "#E0313B", "surface": "#1C1C1C" },
  "type": { "body": 15 },
  "templates": { "game-card": "builtIn", "game-list-row": "templates/game-list-row.json" },
  "layouts": { "home": "layouts/home.json" }
}
```

Token names are design-tokens.md's and the Theming code's (`accent`, `titleLarge`, `radiusMedium`, `durationFast`);
the shared components' measurements are named by their group (`homeRow.focusHeight`, `shelf.tileWidth`). Where a
property takes a size or a color it takes either a literal (a number, `#RRGGBB`, `#AARRGGBB`) or a token of the right
kind; a grid length is also `auto`, `*` or `2*`.

The catalog (`Scarlett/Layout/LayoutCatalog.cs`) is the reference for what a layout may use; the authoring reference
written from it in step 11 is [theme-authoring.md](theme-authoring.md). In short:

| Node | Holds children | Takes the cursor | Its own properties |
| --- | --- | --- | --- |
| `grid` | yes | no | `rows`, `columns` (lists of lengths), `rowSpacing`, `columnSpacing`, `padding` |
| `stack` | yes | no | `orientation` (`vertical`, `horizontal`), `spacing`, `padding` |
| `layer` | yes | no | `padding` |
| `scroll` | yes | no | `orientation` |
| `text` | no | no | `text`, `feed`, `field`, `size`, `weight`, `color`, `opacity`, `textAlign`, `wrap`, `maxLines`, `overflow` (`trim`, `wrap`, `scroll`), `focusOnly` (`"true"`, `"false"`: words, not JSON booleans) |
| `image` | no | no | `feed`, `field` (required, an art field), `stretch`, `radius`, `opacity`, `placeholder` (the color shown until the art is in). `source` is an error: a layout never names a file |
| `shape` | no | no | `fill`, `stroke`, `strokeWidth`, `radius`, `opacity` |
| `spacer` | no | no | |
| `button` | yes (its content) | yes | `activate`, `x`, `y`, `menu`, `text`, `radius` (the highlight's ring follows it) |
| `template` | no | no | `data` (a feed); the template is its `name` |
| `carousel` | no | yes | `items`, `selected`, `tile`, `spacing`, `focusScale`, `previous`, `next`, `activate`, `x`, `y`, `menu`. On Home with `items` `home.games` (or none) it is Home's own row (`LayoutCatalog.IsHomeRow`), with only Home's values: `selected` `home.selected`, `previous` `home.previous`, `next` `home.next`, `activate` `home.open`, `x` `home.close`, `y` `home.suspend`, `tile` `home-tile`, and `tileAlign` (`bottom` by default, or `top`); `top` anchors built-in tiles at the carousel's top edge so focus growth is downward, while `bottom` keeps the existing bottom alignment and upward growth. The selected tile's ring and glow follow the aligned outline; Quick Resume running/suspended badges have a fixed inset, stay within the compact tile width and truncate overlong labels. Adding the grouped heading's row height does not shift the tile anchor. Anywhere else it is drawn from its `tile` (a template from JSON whose root gives its `width`) on a feed of items (`LayoutCatalog.FeedItems`: games, store games or friends, section 4), `spacing` apart, with the surface's own actions, which must take nothing or its item (section 4); `focusScale` is the row's only. A feed that isn't one of items is an error that names those of the surface, or says it has none |
| `coverGrid` | no | yes | `items`, `selected`, `tile`, `activate`, `x`, `y`, `menu`. For now only on the Library, as its grid: `items` `library.tiles`, `activate` `library.open`, `x` `library.sort.set`; anything else is an error |
| `shelves` | no | yes | `items`, `tile`, `activate`, `x`, `y`, `menu`. For now only the Store's and Game Pass's own, as their shelves: on the Store `items` `store.sections`, `activate` `store.open`; on Game Pass `items` `gamepass.shelves`, `activate` `gamepass.open`, `x` `gamepass.all` |
| `list` | no | yes | `items` (a feed of items, section 4), `selected` (a place), `itemTemplate` (a template from JSON), `orientation`, `spacing`, `cursor` (`glide` or `snap`: how the cursor travels along it; left out, the theme's `listCursor`), `previous`, `next`, `activate`, `x`, `y`, `menu`, and a `trailing` node drawn after the items and picked when `selected` equals the item count (Home's Full library place). At most `LayoutLimits.MaxListItems` (30) items are drawn; there is no virtualisation yet |
| `padList` | no | yes | `items`, `selected`, `itemTemplate`, `previous`, `next`, `activate`, `x`, `y`, `menu`. For now only a side panel's own list (`PadList`), placed like a part: none of its properties is available yet |
| `rail` | no | yes | `items`, `selected`, `previous`, `next`, `activate`. For now only on the Library, as its rail: `items` `library.sections`, `selected` `library.section`, `previous` `library.section.previous`, `next` `library.section.next` |
| `searchBar` | no | yes | `search`, `typed` (actions taking the text), `placeholder`. For now only the Library's, the Store's and Game Pass's own, as their search bars: on the Library `typed` `library.search` (the grid follows every keystroke); on the Store `search` `store.search` (Enter) and `typed` `store.search.typed` (once typing pauses); on Game Pass `typed` `gamepass.search` |
| `tabStrip` | no | no (LB / RB are global) | `items`, `dot` (`below` / `above`). For now only the shell's own (LB, the tabs' icons with their dot, and RB), placed like a part with its dot under or over the icons: `items` isn't available yet |
| `clock`, `statusArea`, `hints` | no | no | `size`, `color`; `hints` also `padding`. For now only the shell's own (the clock, the battery, the footer's hints), placed like a part: `size` and `color` aren't available yet, the hints' `padding` is. `hints` is also the game page's and the media viewer's own hint bar there, only placed |
| `part` | no | per part | the part's parameters (none yet); the part is its `name` |

Parts are filled for every surface but `livingroom` and `tour`, which take tokens only (section 3). Of the shell's,
the header's Downloads, Settings and Power take the cursor; of Home's, the hero's buttons and both Quick Resume parts
do; none of the Library's do (`library.count`, `library.sort`, `library.downloads`), nor the Store's or Game Pass's.
Elsewhere the parts that are a screen's regions take it (`friends.list`, `gamepage.buttons`, `gamepage.performance`, `gamepage.media`,
`gamepage.description`, `mediaviewer.stage`, `launch.prompt`, `settings.rail`, `settings.page`, `settings.hub`,
`gamemenu.page`, `quickaccess.page`). A part the design names but no layout places yet (`shell.overlays`,
`shell.toast`, `gamemenu.tileGrid` and the card's finer pieces) is marked `Later` in the catalog: a layout that places
it is told so, and nothing demands it. A node type limited to some surfaces for now
says so in the catalog (`NodeTypeSpec.Availability`: surface to the only value each property may have there, or any
value where it names none).

`padding` is the room a container (or the shell's hints) keeps inside its own edges, written as a margin is (one
number, two or four, each pixels or a measure token). The renderer sets it only when a node gives it.

### Drawing a layout

A layout is drawn in two steps, once, when its surface is built:

- **Resolving** (`LayoutResolver`, free of XAML and linked into the tests) turns a validated variant into a plan:
  every length, margin, size and alignment as a number or an enum, the stacks' orientation and spacing, the grids'
  rows, columns and spacings, each `when`, the feeds and actions each node binds, the generic nodes' own values
  (numbers, colors, token names, words, text), the templates it draws with their states in order, the regions with
  their moves and actions, and where the cursor starts. The tests hold Scarlett Default's Home to today's numbers
  through it. Every node type of the catalog is drawn now (`LayoutResolver.Drawn`). What can't be drawn is an error
  with the file and path, never skipped: a carousel drawn from a template whose root has no `width`, a token that
  isn't a measure (or has no value) where a place, a container's spacing or a padding goes, a grid place outside a
  grid, a part placed twice, a template that is missing, built in or places itself. A measure token there is read from
  the theme's values (`LoadedTheme.Values`, asked for only when a layout writes one), so the plan holds pixels. One
  more is found only while drawing: on a surface that hands the renderer no model or no item fields (every one but
  Home and the four tabs, section 4), a node that reads a feed or a field is an error, and the screen draws its last
  resort.
- **Rendering** (`Layout/Rendering/LayoutRenderer`, XAML) applies the plan: layers and grids become `Grid`s, stacks
  `StackPanel`s, spacers empty `Border`s; a part is the surface's own element, moved out of wherever ShellPage.xaml
  declared it; Home's row (a carousel on Home's games, `LayoutCatalog.IsHomeRow`) is the element the surface supplies
  (Home's `RowHost`, drawn by Home's row code as before), and so are the shell's tab strip, status area, clock and
  hints, the Library's rail, search bar and grid, the Store's and Game Pass's search bars and shelves, the game page's
  and the media viewer's hint bars and a panel's list (`LayoutResolver.Supplied`). It sets only what the plan gives,
  padding included. A root `layer` or `grid` with no place, padding or `when` of its own is the host itself
  (`HomeView`, `ShellFrame`, a tab's view), so the tree has no extra level. Code that needs a container gets it by its
  node `id` (Home's code fits the `hero` stack to the screen).

The generic nodes, as the renderer draws them:

- `text` is a `TextBlock` showing its literal, its feed's value, or its item's field; a line that doesn't wrap, or
  has `maxLines`, ends in an ellipsis. A text that gives no `size` or `color` takes the theme's `body` size and `text`
  color (`LayoutCatalog.TextSize`, `TextColor`), as a `button`'s own `text` does, so a theme's text follows the theme
  rather than WinUI's defaults. A text that names an `overflow` is built as the rows' own words part instead
  (`Controls/FitText.cs`, below), with its words styled the same way and its `opacity` on the part. Its `overflow` is
  what it does with words that don't fit while its row has the cursor: `trim` (one line with "…"), `wrap` (whole words,
  at most `maxLines` lines, no limit without it) or `scroll` (one line that scrolls sideways, by the `marqueeDelay`,
  `marqueeSpeed` and `marqueeHold` tokens; it wraps instead when motion is off). While its row doesn't have the
  cursor it is one line with "…".
  Its row is the `button` it is in, or the list or carousel item (or the list's trailing node) whose template draws it:
  the part follows that item's `focused` state, whether or not the template gives that state changes of its own.
  `focusOnly` `"false"` keeps the overflow on all the time, which is what a text outside any button or item needs, as
  nothing gives it the cursor. The part sets its own wrapping, so `wrap` isn't read beside an `overflow`. A text with
  no `overflow` is built exactly as before.
- `image` is a frame in the `placeholder` color (the art placeholder by default) holding the art, found through
  `ArtworkService` off the UI thread and decoded along the node's longer side at its size on screen (written, or as
  laid out). A logo is shown whole, other art fills its frame, unless `stretch` says otherwise. The picture is let go
  when the node leaves the tree.
- `shape` is a `Border` with its fill, stroke and corners. `scroll` scrolls its one child in one direction, with no
  scroll bar.
- `button` draws its children and its `text` with the highlight's ring around them while it has the cursor; its
  actions run through its region (section 6, "Who presses them").
- `template` draws its template for the item its `data` feed gives, again whenever that feed changes, keeping its
  states.
- `list` draws a template per item in a scroll, again when its items feed changes; when its selected feed changes it
  only moves the `selected` and `focused` states and brings the pick into view. How the cursor shows is its `cursor`
  (choice 8). With `snap`, the picked item's `focused` state shows it, and the trailing node has a ring of its own
  when picked with the cursor. With `glide` (the default), the `focused` state is still set, and the list also draws
  one ring in the highlight's colour on the picked item's bounds, which slides to the next pick as the settings lists'
  highlight does (a translation transition over `Motion.Fast`, run by the compositor) and covers the trailing node
  too. The ring is moved only when the pick or the items change, so it costs nothing while the cursor rests; it shows
  and hides at once, so between regions the cursor snaps. A template meant for a gliding list leaves the ring out of
  its `focused` state.
- A `carousel` other than Home's row (`LayoutCarousel`) is a clipped row whose tiles sit `spacing` apart on a canvas,
  each drawn from its `tile` for one item, with room for the ring at both ends and over and under them. Only the tiles
  in view are built, and one more at each side (`CarouselWindow`, free of XAML and tested); while the row scrolls,
  those shown anywhere on the way. A tile that leaves them is taken down, which lets its art go, as a list's items do
  when they are drawn again; nothing else is let go while the screen is hidden, as with a list. When the pick changes
  the row scrolls as little as keeps the pick and its ring whole in view (Home's row's rule) and the ring slides to it,
  both with the Home row's ease run by the compositor (`HomeRowMotion`, at `Motion.ScrollSpeed` and
  `Motion.RingSpeed`; at once under reduced motion). The pick takes the `selected` state, and `focused` while the
  carousel has the cursor; the ring shows and hides at once, as a list's does. A press allocates nothing unless a tile
  comes near the view and is built. A new items value builds the tiles in view again. It has no `trailing` node and
  no `cursor` setting: its ring always slides.

Each node reads its tokens when it is built: colors, type sizes, weights, radii, durations and measures come from
`Palette`, `TypeRamp`, `Shape`, `Motion`, `Effects` and `Metrics` (`LayoutTokens`). The accent family and the
highlight are the shared brushes that follow the player's choice, so a node drawn with them changes with it. A
rendered layout subscribes to its model's `FeedChanged` only when one of its nodes binds a feed, and redraws only what
showed that feed; a change raised off the UI thread is redrawn on it.

A surface hands the renderer a `SurfaceBinding`: its model (may be null when nothing binds a feed, as for Scarlett
Default's Home, drawn before Home's model exists), its parts by name, its smart primitives by node type, its item
projection and its dispatcher. `LayoutRenderer.Render` returns a `RenderedLayout`: the elements by node `id`, the
regions (`RenderedRegion`: element, named moves, the actions its buttons run, `Run(button)`, whether it is showing),
where the cursor starts, `Move(from, direction)` (the first showing target of a named move), `ShowCursor(region)`
(the highlight's ring on a button, the `focused` state on a list's pick; parts and the row draw their own) and
`Dispose`, which unsubscribes, lets images go, detaches the parts and smart elements and gives them back the place
properties their XAML had (alignment, margin, size, grid cell), so another layout can place them from scratch.

`ShellArrangement` does this for the frame first thing in the shell's constructor, right after the XAML is loaded and
before anything reads where the frame's pieces are, and logs `[Layout] shell: … ms (read …, parse …, validate …,
resolve …, draw …)`. It loads and validates Scarlett Default once (`ArrangedShell.ScarlettDefault`), and
`HomeArrangement` then resolves Home from that same load, before Home's code reads any size, logging `[Layout] home:
… ms` with its own resolve and draw (its read, parse and validate are the shell's, so they show as 0). Every other
screen is arranged once at start-up from the active theme (`LayoutSources`, section 8): the Library just before its
surface is made (`SurfaceArrangement.Arrange`, logging `[Layout] library: … ms`, or `[Layout] library from <theme>: …
ms` when the theme's own layout is used), and the others as section 2 says for each. A development switch draws the
frame and Home again, not the other screens. The load's problems are logged once, by the shell. Nothing in the layout
code runs per frame; generic nodes run only when a feed they show changes, and the frame binds none.

### Token values

`theme.json`'s token sections (`colors`, `type`, `radii`, `durations`, `measures`) give a theme's values
(`TokenValues`, free of XAML: a value of the wrong kind, or a name that isn't a token, is dropped). They reach the
screen two ways (choice 9, step 4, part C):

- **Live: the accent family and the highlight** (`accent`, `accentMuted`, `accentDim`, `focusRing`;
  `TokenValues.AppliedLive`), through `Appearance`, the path the player's own color choices take, so everything drawn
  with the shared brushes changes at once. `PackageTokens.Apply(theme)` applies a loaded theme's when Home is drawn
  from it; `PackageTokens.RestoreDefault` gives the player's own choices back.
- **At start-up: every other token.** Each token's value is kept in a static property (`Palette`, `TypeRamp`,
  `Shape`, `Motion`, `Effects`, `Metrics`), which the code and XAML's `x:Bind` read when they build, and
  `TokenResources` copies a few into the application's resources when it is installed. So a theme's values are
  written into those properties first thing in `App.OnLaunched` (`PackageTokens.ApplyAtStart`), before the resources
  are installed and any window is built, and everything is built with them. `LayoutTokens` holds the one table of
  where each token is kept, read when a generic node is built and written here; durations are kept in milliseconds and
  the speeds per second (the Home row's, and `marqueeSpeed` in pixels), both before `Motion.Scale`, and `focusRingRadius` follows `radiusMedium` and
  `ringGap` until a theme gives it a value of its own. A token that already has the value isn't written. The theme is
  the one `dev-theme` names (Debug builds only, a package that isn't rejected); for Scarlett Default, or with no
  file, nothing at all is done, as its values are the compiled ones, so its start-up does no more than before.
- **A switch while Scarlett runs** changes the layout and the accent family at once, as before, and logs once how
  many of the theme's other values differ from the ones in use: `[Layout] tokens: <id> gives N other token values
  than the ones in use; they apply on the next start`. There is no live rebuild of the shell (phase 5).

Scarlett Default's `theme.json` writes out every token but the accent family and the highlight (the player's) and
`focusRingRadius` (derived), with the values the Theming code compiles in; the tests read those from the code and hold
the two equal, and hold `LayoutTokens`' table to the catalog's tokens. A package inherits Scarlett Default's values
for the tokens it doesn't set.

**The overlay and the widget.** Neither takes layouts; each draws with a few tokens, as Scarlett applied them.

- The frame counter overlay (`OverlayService`, in Scarlett's process) draws with `accent` (the frame rate and
  battery), `text`, `shade` (the pill behind it, at `Opacity.Pill`), `overlayLight` (the dim labels, at
  `Opacity.Text`), `callout` (power) and `radiusMedium` (the pill's corners). They are kept in one small object
  (`OverlayService.Look`), made when the overlay starts (after a theme's start-up values are in place) and again on
  `Palette.Changed`, on the UI thread, and swapped in whole; a paint reads it once and does no token work of its own.
  The metric colours (`Palette.Hud`) are data colours and stay Scarlett's.
- The Command Center widget (its own process, an older or newer build than Scarlett) gets a `theme` block in
  `state.json`: `{"id", "rev", "colors": {name: "#AARRGGBB"}, "radii": {name: px}}`, for `background`, `surface`,
  `surfaceRaised`, `surfaceFocused`, `divider`, `text`, `textSecondary`, `textDim`, `accent`, `accentMuted`,
  `accentDim`, `focusRing` and `radiusSmall` to `radiusXXL` (`Theming/WidgetTheme.cs`, which the widget compiles too).
  It carries only what a theme gives: the start-up values of the theme applied at launch and the accent family and
  highlight of the theme applied now (`TokenValues.ForWidget`), so under Scarlett Default there is no block at all and
  the file is as before. `rev` is a hash of the values, the same in every run. The block is added to the writes that
  happen anyway (every second while the widget is open), never causing one. The widget (`ScarlettWidget/ThemeValues.cs`)
  reads the block again only when `id` or `rev` changes, checks each value, sets its own copy of the tokens (its
  compiled values back where the block gives none) and builds its page again; the accent family is worked out on every
  state from the player's choice IDs, which stay in the file, with the theme's own over them where it gives them.
  A widget older than Scarlett never reads `theme` and follows the choice IDs as before; a widget newer than Scarlett
  finds no block and keeps its compiled values and the player's choices.

### 9. Changing the theme while Scarlett runs

Applying a package rebuilds the shell's views from the new layouts; it doesn't patch them in place. Before the
rebuild Scarlett saves the tab showing, the overlays open and each one's cursor (by focus ID); after it, it restores
them. View models, feeds and the registry are untouched, so the game page stays on its game and Quick Resume is
unaffected. In phase 4 the only way to switch is a development file, for the proof below.

As built in step 3 (Debug builds only; `DevPreview`, `ShellPage.DevTheme.cs`):

- **`dev-theme`** in LocalState names a bundled package (`scarlett.blades`) to apply at start; empty or
  `scarlett.default` means Scarlett Default. A name that isn't a bundled package is logged and ignored. Without the
  file nothing below exists: no key and no watcher.
- **Two ways to switch** while Scarlett runs, both only while the file exists: F9 on a keyboard, which goes back and
  forth between Scarlett Default and the file's package (Blades when the file names Scarlett Default); and
  writing another name into the file, which is watched. There is no controller combination: one was tried in step 3
  (holding LT and RT and pressing X on Home) and taken out, so nothing on the controller reaches a development layout.
- **What a switch does.** While the cursor is on Home it saves the region the cursor is on (its ID) and the game it is
  on (its focus ID); disposes the drawn layout, which gives Home's parts back the place their XAML gave them; applies
  the package's token values or gives the player's own colours back; draws the other layout into HomeView; hands Home
  its new containers (the hero stack is a new element each time, and a layout that has none for Home to fit gets a
  stack out of the tree); and puts the cursor back on the same game in the region with the same ID, or where the new
  layout starts when it has no such region showing. It logs `[Layout] theme: <id> applied in X ms`, with each problem.
  A package whose Home can't be loaded, validated or drawn leaves Home on Scarlett Default, and says so in that line.
- **The frame too** (step 4, part B). The package is loaded once for the frame and Home. The frame is disposed and
  drawn again into `ShellFrame` from the package's `shell.json` (`ShellArrangement.ArrangeTheme`), at start when
  `dev-theme` names the package and on every switch, both ways; switching back draws Scarlett Default's from its
  start-up load. A package without a `shell.json` (it inherits Scarlett Default's), or one whose frame can't be
  resolved or drawn, gets Scarlett Default's, and the log line says so (`; frame: Scarlett Default's, as the package
  has no shell.json`); otherwise it ends `; frame: <id>'s`. The cursor gets the new frame's regions
  (`FocusManager.Reframe`): on the header it stays on the button with the same ID if the new frame shows it, otherwise
  it goes where the showing tab starts; on a tab it isn't moved. The showing tab and Home's state stay as they were.
  Moving the frame takes the tabs' views out of the tree and back in, so their own Loaded and Unloaded code runs.
- **What stays as it was.** Only the frame and Home are drawn again; the other tabs and the overlays aren't rebuilt.
  They keep the layouts they were arranged with at start-up (the start's theme's own where it has them, section 8) and
  take the new package's at the next start: a live re-arrangement of every screen is phase 5's. So after F9 from the
  development theme the Library keeps its rail on the right inside Scarlett Default's frame until Scarlett is started
  again. Of its tokens only the accent family and the highlight are applied; the others apply at the next start, which
  the log says once per switch.

### 10. The proof

From extension-design.md: the same Home view model drives today's Home and a second layout with a vertical list and a
details pane. The second layout is a development-only package (`scarlett.dev.list-home`): a `list` on `home.games`
with a `game-list-row` template, a `game-details-pane` template on `home.hero`, a different accent, and everything
else inherited from Scarlett Default. To pass, both layouts must:

- move the cursor and launch, resume and close games with a controller,
- show and use Quick Resume,
- survive switching between the two while a game is selected, with the cursor still on it,
- reach the header, Settings and every tab.

This is the first point where a reskin can be seen on the Ally.

The package as written (embedded in Debug builds until it was taken out of the app; it now lives with the tests only,
as `Scarlett.Tests/Fixtures/Themes/scarlett.dev.list-home/`, which no build carries or offers):

- `theme.json`: base `scarlett.default`, an amber accent family (`accent`, `accentMuted`, `accentDim`; the highlight
  stays the player's), the templates `game-list-row`, `game-details-pane`, `game-carousel-tile` and
  `store-game-tile`, `layouts/shell.json`, `layouts/home.json`, `layouts/library.json`, `layouts/store.json` and
  `layouts/panel.json`. No `listCursor`, so its list glides, the default. Everything else (the other screens' layouts,
  the other templates, the other tokens) is inherited. Its texts are plain English: a development package holds no
  translated strings.
- `layouts/shell.json` (choice 10): Scarlett Default's frame with the header at the bottom (`alignY` `bottom`, the same
  72 high and 40 of padding) and the footer's hints at the top right. Its moves: the content Down to Power (so a move a
  tab doesn't name goes on from the content to the header by Down, and Up from the top of a tab goes nowhere); the
  header's buttons Left and Right between them as Scarlett Default's, Up and B into the showing tab. Nothing in code
  knows where the header is. Only Home is laid out for it: the other tabs keep their own margins, made for a header at
  the top, so the header covers the bottom of their content.
- `layouts/home.json`: a `grid` with a 420-pixel column and a star column, inside margins of 48, 64, 48 and 96 (the
  footer's hints above, the header below, at the Ally's 1280 by 720). On the left, on a sunken panel, the `list`
  `games` on `home.games` and `home.selected` with `game-list-row`, `previous` / `next` / `activate` / `y` bound to
  Home's actions, a trailing "Full library" place, and `home.empty` over it. On the right, in rows: the
  `game-details-pane` template on `home.hero` while it has a game, otherwise a short "All your games" block (two
  `when`s, one with `not`); `home.hero.buttons` with `home.hero.stats` beside them; in the strip's place a `carousel`
  `strip` of Quick Resume's games (`home.quick-resume` and `home.quick-resume.selected`, Quick Resume's actions,
  `game-carousel-tile`, 12 apart), inside a stack shown only in the strip position and itself shown only while
  Quick Resume has games; and `home.quickResume.dock` in the last row, 420 wide, whose list fits the height that row
  leaves. The panel still shows only in its own position, so nothing overlaps in any of the three. Home counts the
  carousel as Quick Resume's strip (`HomeRegions` takes a carousel or list on `home.quick-resume` as the strip), so the
  hero follows the cards, and runs the carousel's own bindings: Left and Right its `previous` and `next`, A its
  `activate`, X and Y its `x` and `y` (both close the game, as the strip's X and Y did).
- Its moves, all named: the list Right to `buttons`; the buttons Left to `games` and Down to `strip`, `dock` or
  `games`, whichever shows first; the strip and the panel Up to `buttons` and Left to `games`. Up with no target
  (the list's first game, the buttons) goes on from the frame's content, which in the package's own frame has no Up;
  Down past the list's last place (Full library) goes on to the header. The cursor starts on `games`.
- `layouts/library.json`: Scarlett Default's Library turned round, the rail in a 190-pixel column at the right and the
  count, search bar, sort, grid and Downloads in the column before it. The regions keep their IDs (`main`, `search`,
  `rail`); Right from the grid's last column goes to the rail, and Left, B and Right from the rail back to the grid
  (A on the rail goes in as Right does, which is the shell's code). Down past the grid's bottom goes on to the header
  below; Left from its first column goes nowhere.
- `layouts/store.json`: Scarlett Default's Store with a row between the search bar and the shelves: a `carousel`
  `games` on `store.games` drawn with `store-game-tile`, 14 apart, shown only while there are games, with A bound to
  `store.open`. It binds no `selected`, so it keeps its own pick and A opens the picked game. The search bar's Down
  goes to the carousel when it shows, otherwise to the shelves; the carousel's Up goes to the search bar and Down to
  the shelves, and the shelves' Up to the carousel or the search bar.
- `layouts/panel.json`: every side panel (Settings' pages too) with its hints in a row of their own above the list,
  12 over it, instead of under it. The extra content and the list keep rows of their own, as `PanelLayout.Check` needs.
- `game-list-row`: a small cover, the game's name, its state line (`subtitle`) and its Quick Resume badge, over a
  rounded shape; `selected` fills the shape and brightens the name, `focused` brightens both lines (the list's gliding
  ring is the highlight).
- `game-details-pane`: the wide art (352 by 198), the name and the state line.
- `game-carousel-tile`: 176 by 99, the wide art under a shade with the name and the Quick Resume badge;
  `selected` lifts the shade and brightens the name, `focused` brightens it further (the carousel's ring is the
  highlight).
- `store-game-tile`: 240 by 135, a store game's wide art under a shade with its name and its price (shown while it has
  one); `selected` lifts the shade and brightens the name, `focused` brightens it further.

Under it Home's own code keeps the hero's art (behind everything, as now), the buttons' labels, the stats and Quick
Resume following the game picked, now also when the list moves the selection. The row's code does nothing while the
layout leaves the row out: no tiles are built, the dock fits its place in the layout instead of the row's top, the
hero's logo isn't decoded while the title isn't placed, and the welcome tour points at the list where it points at the
row. Writing text into the parts the layout leaves out (the hero's source, title, meta and friends, the jump label)
goes on as before, so they are current again the moment Scarlett Default is back.

### 11. Performance rules

- A layout is parsed and validated once, when its surface is first built (the shell and the first tab at startup, the
  rest as the tabs are warmed, as now). Each stage's time is logged (read, parse, validate, resolve, draw), so the
  device's numbers show where startup goes. The loader, validator and resolver use no regular expressions and build
  no table Home doesn't use.
- Bindings are resolved when the view is built: a node holds a delegate to its feed and its actions. Nothing looks
  an ID up while a frame is drawn or a button is held.
- Parts and smart primitives keep their compositor motion. The renderer places them; it never drives them per frame.
- Measured before and after each surface with the existing frame probe walk: in the VM to compare builds, on the Ally
  against the target (120 fps at 7 W). Startup is measured to the first frame of an interactive Home.
- A surface isn't switched to its layout until its numbers are within run-to-run noise of the build before.

### 12. Checking that nothing changed

For each surface, a list of states (Home with and without Quick Resume in each placement, an empty library, the
game page for each kind of copy, each Settings layout…) is captured in the VM with the frozen demo Home at a fixed
size, before and after, and compared pixel by pixel by a script. The cursor paths are walked by hand on the Ally.

## Converting a screen

The recipe the Library followed (step 5), in order, for every later screen. Nothing a player sees or does may change, so
start by reading the screen's XAML, where ShellPage makes its surface, how its code shows and hides its pieces, its
warm-up and its focus code, and the tests that hold its moves.

1. **The layout file.** Add `Scarlett/Themes/scarlett.default/layouts/<surface>.json` and name it in the package's
   `theme.json` under `layouts`; the project embeds every JSON file in the package already, and a package without the
   file (the development theme) inherits it. Write exactly the numbers the XAML has, and nothing the XAML didn't set
   (no `row` or `column` of 0). The root `grid` or `layer`, with no place, padding or `when`, is the tab's view itself,
   so the view stays the element the shell fades, shifts aside (`TabFar`) and warms up; the view keeps its own margins
   in the XAML.
2. **The XAML.** Declare each part and each control the layout places as a direct child of the view, with an
   `x:Name`, keeping its own look and its own visibility, and without what placed it (cell, alignment, margin, maximum
   size). Delete the containers that only placed things: the layout makes them. A part nested in a container of the
   XAML can't be taken out of it while the shell is being built (an element reports no parent until it is on screen),
   so the renderer would fail to place it; only the view's direct children are freed, by emptying the view.
3. **The catalog.** Add the screen's parts to its entry in `LayoutCatalog.Surfaces` (`Part(name, cursor, carries…)`).
   A smart primitive drawn by the screen's own control gets `Availability` for that surface only, with the one value
   each property may have there, and its type goes into `LayoutResolver.Drawn` and `Supplied` and the renderer's case
   for supplied elements (the Library did this for `rail`, `searchBar` and `coverGrid`; a later screen adds its surface
   to their `Availability`).
4. **What the screen's code needs, free of XAML.** A `<Screen>Layout` class like `LibraryLayout`: the surface, its
   parts and smart primitives, `Resolve` through `SurfaceLayout.ResolveChecked` with a `Check` that calls
   `SurfaceLayout.CheckPlacedOnce` and adds what the code reads by ID (regions, containers, the start), `Placed`, the
   last resort written with `LastResortPlan` (`Part`, `Supplied`, `Region`, `Plan`), equal to the layout, moves and the
   actions its regions bind included, and `Focus(plan, …)`, which gives `FocusGraph.FromPlan` the screen's own answers
   to whether a region is showing and whether a move's `when` holds. Link the file into the tests.
5. **Arranging it.** In the shell's constructor, before the surface is made and before anything reads a size, call
   `SurfaceArrangement.Arrange(surface, layouts, X.Resolve, X.LastResort, view, binding)` with the parts
   by name and the controls by node type in the `SurfaceBinding`. It resolves through `LayoutSources` (the start's
   theme's own layout, otherwise Scarlett Default's from the shell's load, section 8), falls back to the last resort,
   and logs the problems and `[Layout] <surface>: … ms`. Hand the surface
   `drawn?.Plan ?? X.LastResort()`, and make its `IFocusSurface.Focus` from it once (the shell keeps a search bar's
   cursor when the same graph is shown again, by reference). The frame and Home keep their own arrangements because a
   development switch draws them again from another package (`ArrangeTheme`), and Home's code fits the hero's stack.
   A screen drawn this way sits inside `ShellContent`, which the frame's redraw takes out of the tree and puts back:
   its own tree, parts and regions are left as they are, and `FocusManager.Reframe` changes only the frame's regions.
6. **Regions and moves.** Give the regions the IDs the shell's code reads (`ScreenRegions.Main`, `Search`, `Rail`),
   name every move the screen's `ScreenRegions` entry made, then delete that entry. A move the screen doesn't name goes
   on from the frame's content (Up reaches Power), so name only what the old code did. The tests that held the old
   entry read the layout's graph instead (`FocusManagerTests.LibraryGraph`, in `DevelopmentShellTests` too), with every
   assertion kept.
7. **`FeedChanged`.** In the screen's model, compare the feeds' values after each action and each outside call that
   changes it (`LayOut`, `Refresh`) with the values as last told, kept only while something listens
   (`HasFeedListeners`), and announce each feed that differs once, after the model is consistent again. A feed read
   live from the library is compared by value, and with what was told rather than what is read at the call: the
   library has changed by then.
8. **Tests.** The layout loads, validates and resolves with no problems and to the XAML's former numbers, in its order;
   every part and smart primitive is placed once; the last resort equals the layout, regions, moves, actions and start
   included, and passes the check; the check rejects a piece left out, placed twice, or a region under another ID; the
   moves the old tests held, through the layout; the walk through the frame and the screen reaches every header button
   and every Required action; a package without the file gets Scarlett Default's; the catalog's parts and
   `Availability`; the validator refuses the screen's controls elsewhere and with other values; `FeedChanged` names
   each changed feed once and nothing else, and nothing is noted without a listener.
9. **Traps met.** `LayoutCatalogTests` lists Scarlett Default's layouts and the supplied types, and
   `LayoutResolverTests` lists the types not drawn yet: update them. Fixed pages a screen shows in one place (the
   Library's Downloads in the grid's place) stay the screen's code's business: the region stays the place's, and the
   code keeps driving what shows there. Nothing is subscribed while no generic node binds a feed, so Scarlett Default's
   screens add no work to a press.

10. **A screen built each time it opens** (the in-game menu and Quick access). Its view isn't in ShellPage.xaml and
    is made anew on every opening, so its parts are the elements its code builds, handed to the arrangement right where
    the code made the containers that placed them (`MenuArrangement.Draw`), and the layout is resolved once when the
    shell is built (`MenuArrangement.Resolve`), not on the opening path. Every part must be handed over on every drawing,
    even where it shows nothing (the card's Full menu row over Home is an empty grid), or the drawing fails. A size or
    padding that is a token today stayed on the part or the host when the menu was converted, so the layout gives
    `auto` there and the token keeps working; a layout can now name a measure token in a place instead.

## Order of work

One pull request per step, each tested on the Ally before the next, as in phase 2. Every step below is built, and so
are the three parts that close the phase (item shapes for the other screens' feeds, small gaps between the design and
the code, and every screen following the active theme); [Progress](#progress) has each one, in the order they were
built.

1. **Format, loader and validator** (built). The node model, the parser, the validator's file checks and the Scarlett
   Default package's folder, with tests. No existing file changes and nothing on screen uses it yet.
2. **Home from its layout** (built). The resolver and the renderer for `layer`, `stack`, `grid`, `spacer`, parts and
   Home's `carousel`, Home's XAML cut into its parts, Scarlett Default embedded in the app. Home is drawn from Scarlett
   Default's `home.json`. Screenshots identical; frame times compared.
3. **The proof** (built), in two parts. **Part A** (generic, nothing a player sees changes): `FeedChanged` on Home's
   model, drawing `when`, the other basic primitives (`text`, `image`, `shape`, `scroll`, `button`, `template`), `list`,
   templates from JSON with states, item fields for games, token values from the package (the accent family and the
   highlight applied), the object a surface hands the renderer and what it returns, reachability by named moves, and the
   startup timings. **Part B**: the development theme, `dev-theme`, Home following a layout other than Scarlett Default,
   the live switch and driving the cursor through the rendered regions. This is the checkpoint: if fidelity or frame
   times fall short here, the approach is revisited before any other screen is converted. Moved to later steps:
   `FeedChanged` for the other models (each with its screen), the `carousel` on any feed (with the shelves of Store and
   Game Pass), the other token values (step 4), the focus manager and the shell's zones (step 4), spatial moves (step
   11).
4. **The shell** (built). Header, tabs, footer and backdrop from `shell.json`; the focus manager replaces the shell's
   zones.
5. **Library** (built). 6. **Store and Game Pass** (built). 7. **Friends** (built). 8. **Game page, media viewer and
   loading screen** (built). 9. **Settings frame and side panels** (built). 10. **In-game menu** (built).
11. **Finish** (built). The `tv` variants, the off-screen reachability check, `home.shelf` for the Home row and Quick
    Resume, and the first draft of the authoring reference (node types, parts and their parameters, fields). Built:
    the `tv` variant chosen per device, spatial moves, the on-screen check and `home.shelf` (the code); the authoring
    reference's first draft is [theme-authoring.md](theme-authoring.md).

## What phase 4 leaves out

- Importing themes, the theme picker, the Keep theme prompt, safe mode and Reset theme (phase 5).
- The second official theme and the authoring kit (phase 5).
- Tokens for the overlay and the Command Center widget (phase 5; built ahead, see "Token values").
- Layouts for onboarding, the sleep screen and the living-room menus (later; they take tokens only).
- Where a plugin's Home shelf shows in Scarlett Default (phase 6).

## Risks

| Risk | What limits it |
| --- | --- |
| Cutting Home's XAML into parts shifts something by a pixel or changes the row's motion | Parts keep their elements and code; only their parent changes. Pixel comparison per state, and Home goes first so this is found at once. |
| The renderer costs startup time or frames | Parse once, bind at build, no per-frame lookups; measured per surface with a rule that a surface isn't switched over until it matches. |
| Parts turn out too coarse for real themes, or too fine to keep stable | They are internal until phase 5 opens the format. The proof theme and the second official theme will show which parts need splitting before anything is promised to authors. |
| The focus manager moves the cursor differently from today somewhere | Scarlett Default names every move explicitly; the spatial rule only acts in themes that don't. |
| The step is large and sits on an untested stack | Step 1 is independent of the stack; the rest waits for it to merge (decision 5). The checkpoint after step 3 stops the work early if the approach is wrong. |

## Progress

- **Step 1: format, loader and validator** (branch `layout-renderer`). Adds `Scarlett/Layout/`, free of XAML and
  linked into the tests: the model (`LayoutModel`: layout, node, template, theme definition, manifest, the loaded
  theme, problems), the parser (`LayoutParser`, `System.Text.Json`'s `JsonDocument` read by hand, bounded in size and
  depth, never throwing), the catalog (`LayoutCatalog`: node types and their properties, every surface's feeds and
  actions with which are Required, Home's and the shell's parts, token names by kind, the built-in templates), the
  validator (`LayoutValidator`) and the loader (`ThemeLoader`, `IPackageFiles`, `FolderPackageFiles`), with the
  limits in `LayoutLimits`. Scarlett Default's package is `Scarlett/Themes/scarlett.default/` (manifest, `theme.json`
  with the built-in templates and no token values, `layouts/home.json`); it isn't in the app's project or package
  yet, as nothing loads it at runtime. The tests hold the catalog to the view models and to surface-contracts.md's
  Required column, and load and validate the repository's Scarlett Default with no problems. No existing app code
  changed and nothing on screen uses it.
- **Step 2: Home from its layout** (branch `home-layout`). Home's arrangement is built at startup from Scarlett
  Default's `layouts/home.json` instead of being fixed in ShellPage.xaml, with nothing a player sees or does changed.
  Home's parts stay named elements in ShellPage.xaml with their own look, without what placed them; the shell moves
  them into the tree the layout describes (`HomeArrangement`, `LayoutRenderer`), and Home's code gets the hero's
  stack from it by its `id`. The format gained `alignX` and `alignY` (one axis each); the catalog gained Home's
  parts as listed above (Quick Resume as a strip part and a dock part, its actions Required while either is in the
  layout) and the carousel's limit to Home's own row. `LayoutResolver` and `HomeLayout` (Home's parts, its checks and
  the last-resort arrangement) are free of XAML and tested: Scarlett Default's Home resolves to ShellPage.xaml's
  former numbers, places every part and the row once and has no problems. The package is embedded in the app
  (`EmbeddedPackageFiles`). The cursor still moves by `ShellPage.Focus.cs` and Home's own code; the layout's named
  moves describe today's moves for both Quick Resume placements and are validated only. Left for step 3:
  `FeedChanged`, `when`, the other primitives, token values from the package, theme switching and the focus manager.
- **Step 3, part A: the generic renderer** (branch `layout-proof`). Nothing a player sees or does changes under
  Scarlett Default. `SurfaceModel` has `FeedChanged`, raised by Home's model for every action, `Refresh`,
  `ShowQuickResume` and the hero setter (tested against every feed before and after each call). The format gained
  `when`'s `not` and `field`, `list`'s `trailing` and `spacing`, `image`'s `placeholder` and `button`'s `radius`;
  the catalog gained feed shapes (value, items, one item, place) and words, item field kinds and the state
  properties. The resolver plans every basic primitive, `list` and templates from JSON with their states, the
  regions and the start; the renderer draws them (`LayoutElements`, `LayoutTokens`) and returns a `RenderedLayout`
  from a `SurfaceBinding`. Game fields come from `GameProjection` with Home's own strings. `PackageTokens` applies a
  theme's accent family and highlight through `Appearance` and gives the player's back. The validator walks the
  named moves. Startup: the log line has each stage's time; regular expressions in the loader, validator and resolver
  are gone, as are LINQ and repeated tables on the load path. Part B (the development theme and the switch) is next.
- **Step 3, part B: the proof** (branch `layout-proof`). Nothing a player sees or does changes under Scarlett Default:
  without a `dev-theme` file Home's path is today's, with a null check per press (`HandleInput`, `RefreshFocus`) and one
  per rebuild, logo load and dock fit. The development package `scarlett.dev.list-home` (section 10) was embedded in
  Debug builds only (since taken out of the app: it is a test fixture now). `HomeArrangement` draws Home from any bundled package (`ArrangeTheme`, `HomeLayout.BuildTheme`,
  `HomeLayout.CheckOther`: a layout other than Scarlett Default's needs exactly one place for its games, and no hero
  stack), falling back to Scarlett Default. `HomeCursor` (replaced by the focus manager in step 4, part B) maps a
  layout's regions onto the shell's zones and decides each press a region can't use; `HomeSurface` uses it only under
  another layout (`LayoutInput`, `UseLayout`, `SaveCursor`, `RestoreCursor`). `dev-theme`, F9 and the watched file
  switch live (section 9). Part A's renderer now gives the surface's own elements back their XAML place on `Dispose`, as
  a second layout needs. Tests: the package loads, validates, resolves and passes the reachability walk with no
  problems; every Required action is in reach in each Quick Resume position; the walk through the list, the buttons,
  Quick Resume and the header gives the moves the layout names; Scarlett Default's moves fed to `HomeCursor` are today's
  except the two in section 2. Tried in the VM (screenshots, no input): the list layout draws in each Quick Resume
  position, applies in 10 to 16 ms in a Debug build, and Scarlett Default drawn again after it matches main's Home pixel
  for pixel apart from the clock and the "suspended ... ago" text. Two faults that only a screen showed were fixed on
  the way. An element reports no parent until the shell is on screen, so taking a layout down before then left its parts
  inside the old containers and the next layout couldn't be drawn; a drawn layout now empties the containers it made
  (`RenderedLayout.Containers`), also when drawing fails part-way. And `BuildStrip` settled the "Jump back in" heading
  before its cards were in, which showed the heading above the strip after a switch; it is settled after them now. The
  cursor and the switch by button or key are not tried yet, nor anything on a device.
- **Step 4, part A: the frame from `shell.json`** (branch `shell-layout`). Nothing a player sees or does changes. The
  frame around every screen is arranged at start-up from Scarlett Default's `layouts/shell.json` (as written in
  "Scarlett Default's shell" above) instead of being fixed in ShellPage.xaml. Its pieces stay named elements in the
  XAML with their own look, declared inside one new grid, `ShellFrame`, which takes the frame's old place in the root
  (before `GamePageOverlay`), so every overlay stays above it. Two single-cell grids group what is one part:
  `ShellBackdrop` (the three backdrops) and `ShellContent` (the five views and `TabShield`). `ShellArrangement` moves
  the pieces into the tree built from the layout; what placed them (the header grid and its three stacks, the
  alignments, the clock's margin, the hints' height, alignment and padding) is now the layout's. The format gained
  `padding` on `layer`, `grid`, `stack` and the hints; the catalog gained the shell's parts as listed above (`Later`
  for the overlays and the toast; `home.hero.art` is no longer a part, being inside the backdrop), `tabStrip`,
  `statusArea`, `clock` and `hints` as the shell's own for now, and `Availability` values that take any value. The
  resolver and renderer place the four as surface-supplied elements, as they place Home's row (`LayoutResolver.Supplied`),
  and set padding. `ShellLayout` (free of XAML, tested) holds the parts, the check and the last resort, which is the
  layout's arrangement exactly. Scarlett Default is read once at start-up for the shell and Home
  (`SurfaceLayout.Resolve`, `HomeLayout.Resolve`). The header buttons' moves are named as today's and read by nothing;
  the cursor still moves by `ShellPage.Focus.cs`. Tests: the frame resolves to the XAML's former numbers in its order,
  every piece is placed once, the last resort equals the layout, the moves, a package without `shell.json` (the
  development theme, a bare package) gets Scarlett Default's with no problems, and the catalog's shell entries.
  Tried in the VM (screenshots of Home, no input): Home is pixel for pixel main's in each Quick Resume position
  apart from the "suspended ... ago" text, the development list layout draws and switches as in step 3, and the
  frame and Home together take 26 to 32 ms at start-up in a Debug build (Home alone took 25 to 37 before). The
  header's right-hand corner was compared by eye only (another preview's overlay covers it in the VM), and the other
  tabs weren't captured. Not tried on a device; the tests weren't run here (CI runs them).
- **Step 4, part B: the focus manager** (branch `focus-manager`). Nothing a player sees or does changes under Scarlett
  Default: every press takes the cursor where it went before, with the same sound, hints and rings. The shell's zones
  (`Zone`, `SetZone`, `ZoneInput`, `LeaveContent`), `HomeCursor` and the `SelectHero`, `SelectStrip`, `SelectContent`,
  `SelectSearch`, `HeroCursor` and `StripHasCursor` members of `IShellHost` are gone; `FocusManager` (section 7) holds
  the frame's regions and the showing tab's and answers every move between them from the named moves, and the shell puts
  the cursor there (`ShellPage.Focus.cs`). Screens ask with `IShellHost.Leave`, move within or onto a region with
  `MoveCursor`, and read where the cursor is with `Cursor`. Scarlett Default's Home is driven by it, as is the
  development list, through `HomeRegions` (which regions are the games, the buttons and the cards, and each one's axis).
  The format gained `back`, a target with its own `when`, and `focus.enter`; `shell.content` takes the cursor; Home has
  a new feed, `home.on-game` (surface-contracts.md). The shell's and Home's last-resort plans carry the layouts'
  regions, moves, start and entries, held equal to them by the tests. The Library, Game Pass, the Store, Friends and the
  other tabs join through `ScreenRegions`. `RenderedLayout.Move` is gone. One thing is kept on purpose from the old
  code: when Downloads appears or goes with the cursor on the header, the cursor keeps its place along the buttons (so
  it is on the neighbouring button) and the rings aren't drawn again until the next move, as before; the old code could
  then also run past the last button, which can't happen now. Tests: every move from every region of Home in every state
  (Quick Resume position, games in it or not, on a game or the Full library tile, the hero on a card or not) against the
  moves written down from the old code; the header with and without Downloads; the Library's grid, rail and search bar;
  the search bars of Game Pass and the Store; a plain tab; tab switches; the development list's walk through the
  manager; and the walk through the frame and Home together, for both packages, reaching every header button and every
  Required action. Built in the VM with no errors or warnings; the tests weren't run here. Afterwards it was tried in
  the VM without sending a key: a developer walk (`dev-perf-run` holding `cursor`, with the frame probe on) presses the
  directions and B in a fixed order on every tab, with the row on a game and on the Full library tile, and logs where
  the cursor is after each press. 839 presses in each Quick Resume position land on the same region, place and pick as
  on part A's build, which still had the zones (the Store's and Game Pass's picks follow what their catalogues had
  loaded, and matched once both had). The walk never had Downloads showing in the header and reached the Library's rail
  only four times. Home is still pixel for pixel main's, and the development list layout draws and switches as before.
  Not tried on a device.
- **Step 4, part B, second half: cursor motion in lists and the development frame** (branch `focus-motion`). Nothing a
  player sees or does changes under Scarlett Default: its screens use no `list`, and its frame is drawn as part A
  draws it. The format gained `list`'s `cursor` and theme.json's `listCursor` (`glide` or `snap`, choice 8; glide by
  default, inherited from a base, any other word an error); the plan says whether a list glides (`PlanNode.Glides`),
  and a gliding list draws one ring that slides between its items on the compositor (`LayoutList`, section "Drawing a
  layout"). The development package glides (it says neither) and its row template no longer draws a ring of its own;
  snap is covered by the tests. It also gained `layouts/shell.json` (choice 10) with the header at the bottom and the
  hints at the top, and its Home's margins were turned round to fit. The frame is drawn from the applied package's
  `shell.json` at start and on every development switch, both ways (section 9: `ShellArrangement.ArrangeTheme`,
  `ShellLayout.IsScarlettDefaults`, `FocusManager.Reframe`; the package is loaded once for the frame and Home,
  `HomeLayout.ResolveTheme`). Tests: the setting's parsing, default, inheritance and errors; the development frame's
  arrangement and moves through the focus manager (content to header by Down, header back by Up and B, the buttons with
  and without Downloads, the Library's grid and search bar in it); its Home in it; the reachability walk of both
  packages' Home inside the development frame in each Quick Resume position; and a switch of frame there and back
  keeping the cursor on the header button or the tab. Built in the VM with no errors or new warnings; the tests weren't
  run here, nothing was tried on screen or on a device. Not yet seen: the ring's slide, the frame drawn at the bottom,
  and whether moving the tabs' views out of the tree and back on a switch leaves any of them (the Library's grid, the
  shelves) needing a tab switch to show again.
- **Step 4, part C: the other token values** (branch `shell-tokens`, on `focus-motion`). Nothing a player sees or does
  changes under Scarlett Default, and its start-up does nothing new: `PackageTokens.ApplyAtStart` returns at once
  without a `dev-theme` file (always, in a Release build). With one naming another package, every token that package
  sets (its own and those inherited from Scarlett Default) is written into the Theming code's static properties first
  thing in `App.OnLaunched`, before `TokenResources` is installed and any window is built; the accent family and the
  highlight stay live, as before (section "Token values"). To make every catalog token settable, the durations and the
  Home row's speeds got settable values before scaling (`Motion.QuickMs` … `SlowMs`, `TileRate`, `RingRate`,
  `ScrollRate`), `Shape.FocusRingRadius` an override, and `Palette.XboxGreen` a setter; what they give is unchanged.
  `LayoutTokens` reads and writes every token through one table (which also gave a layout the eight measures it
  couldn't read before: `coverGrid.tileMinWidth`, `iconSize`, `iconTileHeight` and five of `gameMenu`'s).
  `TokenValues.AppliedNow` and `NotAppliedYet` became `AppliedLive` and `AppliedAtStart`. Scarlett Default's
  `theme.json` writes out the compiled values (127 tokens). The development theme sets a purple-tinted `background`,
  `surface`, `surfaceSunken` and `surfaceRaised`, `type` `body` 15 and `title` 26, `radiusMedium` 14 and
  `radiusLarge` 18, `durationFast` 400 and the measures `focusRingWidth` 4 and `list.rowHeight` 60, so after a restart
  with `dev-theme` naming it the backgrounds, the list's type and corners, the ring's width and slide and Settings'
  rows show them. Tests: the app's table names exactly the catalog's tokens, each a settable property; Scarlett
  Default's values equal the compiled ones, read from the source; every token can be set from a package and reaches
  `TokenValues`; a wrong kind or an unknown name is dropped and is an error; the development theme's values differ from
  Scarlett Default's. Built in the VM with no errors or new warnings; the tests weren't run here, nothing was tried on
  screen or on a device.
- **Step 5: the Library from its layout** (branch `layout-library`). Nothing a player sees or does changes: the Library
  is arranged at start-up from Scarlett Default's `layouts/library.json` (as written in "Scarlett Default's Library"
  above) instead of being fixed in ShellPage.xaml. Its pieces stay named elements, now direct children of `LibraryView`
  with their own look (the rail as a whole is `LibRailPanel`); what placed them (the two columns, the row above the
  grid, the search bar's width and margins, Sort and filter's alignment, the grid's and Downloads' row) is the layout's.
  `LibraryView` stays the tab's view, so its fades, its shift aside, the warm-up and the grid making its tiles while the
  tab is hidden work on the same elements as before. The catalog gained the Library's parts (`library.count`,
  `library.sort`, `library.downloads`) and `rail`, `searchBar` and `coverGrid` as the Library's own controls
  (`Availability`); the resolver and renderer place them as supplied elements. The Library's regions and moves come from
  the layout (`LibraryLayout.Focus`) and `ScreenRegions.Library` is gone. The Library's model raises `FeedChanged`.
  Generalised from the shell and Home: `SurfaceLayout.ResolveChecked`, `Placed` and `CheckPlacedOnce`, `LastResortPlan`
  (the shell's last resort is written with it now) and `SurfaceArrangement` for screens drawn once from Scarlett Default
  (the frame and Home keep their own drawing, since a development switch draws them again); Home's own plumbing is
  unchanged. A development switch leaves the Library on Scarlett Default's layout. "Converting a screen" above is the
  recipe. Tests: the layout resolves to the XAML's former numbers, every piece is placed once, the last resort equals it
  and passes the check, the check's errors, the old Library and search bar move tests (and the development frame's) read
  through the layout, the walk through the frame and the Library reaches every header button and Required action, the
  development theme gets Scarlett Default's Library, the catalog and validator entries, and the model's change notice.
  Built in the VM with no errors or new warnings; the tests weren't run here, nothing was tried on screen or on a
  device.
- **Step 7: Friends from its layout** (branch `layout-friends`). Nothing a player sees or does changes: the Friends tab
  is arranged from Scarlett Default's `layouts/friends.json` (as written in "Scarlett Default's Friends" above) instead
  of `FriendsSurface` placing its pieces itself. Its parts are `friends.filters`, `friends.list` and `friends.spotlight`
  (the design's `friends.empty` is the panel's own message, so it isn't a part). They are made and arranged the first
  time the page is built, as the page was before, and filled again on every build; the two grids that placed them are
  the layout's. The catalog gained the three parts, the list taking the cursor and carrying the tab's actions. The tab's
  region comes from the layout (`FriendsLayout.Focus`); `ScreenRegions.Plain` stays for tabs without a layout. The
  model raises `FeedChanged` for every action and `Refresh`, its lists compared by the friends in them. Tests: the
  layout resolves to the page's former numbers, each part is placed once, the last resort equals it and passes the
  check, the check's errors, the moves through the layout and the plain graph's answers, the walk through the frame and
  the tab reaches every header button and Required action, the development theme gets Scarlett Default's, the catalog,
  and the model's change notice. Built in the VM with no errors or new warnings; the tests weren't run here, nothing
  was tried on screen or on a device.
- **Step 10: the in-game menu and Quick access from their layouts** (branch `layout-gamemenu`). Nothing a player sees or
  does changes: the full menu's top bar and Quick access's card are arranged from Scarlett Default's
  `layouts/gamemenu.json` and `layouts/quickaccess.json` (as written in "Scarlett Default's in-game menu and Quick
  access" above) instead of by the menu's code. The menu still builds its whole view on every opening, at the same
  moment and in the same order; the layouts are resolved once when the shell is built and drawn there
  (`MenuArrangement`), where the code made the same containers before, so nothing is created, measured, shown or
  focused at another time, and the focus hand-offs (`HoldQuickFocus`, `RetakeQuickFocus`, the focus checks), the
  see-through presentation and the card's slide are untouched. The tree gains two grids on the top bar (the bar and the
  page each in one) and an empty grid in the card's Full menu row over Home; sizes are the same. The catalog gained the
  menu's parts and a `quick-access` surface with the same feeds and actions as `game-menu` (its own because a part
  belongs to one surface); each layout has one region, the page. Left in code: the side rail (a setting), the panel
  and the dim part around the card, and everything built per tab or per item inside the page (`Later` in the catalog).
  The menu's model doesn't raise `FeedChanged` yet: no layout of the menu binds a feed. Tests: both layouts load,
  validate and resolve with no problems to the code's former arrangement, every part placed once, the page the one
  region carrying every Required action, the last resorts equal the layouts and pass the checks, the checks' errors,
  the development theme inherits both, and the catalog's entries. Built in the VM with no errors or new warnings; the
  tests weren't run here, nothing was tried on screen or on a device.
- **Step 6: the Store and Game Pass from their layouts** (branch `layout-store`, one commit each). Nothing a player
  sees or does changes: both tabs are arranged at start-up from Scarlett Default's `layouts/store.json` and
  `layouts/game-pass.json` (as written in "Scarlett Default's Store" and "Scarlett Default's Game Pass" above) instead
  of being fixed in ShellPage.xaml. Their pieces stay named elements, now direct children of `StoreView` and
  `GamePassView` with their own look; what placed them (the rows and columns, the spacings, the alignments, the search
  boxes' width, the spinner's place) is the layouts'. The views stay the tabs' views, so their fades, the shift aside,
  the warm-up, the catalogues loading late and the shelves letting their art go while hidden work on the same elements
  as before; the shelves' insides are untouched. The catalog gained the Store's parts (`store.title`, `store.status`)
  and Game Pass's (`gamepass.title`, `gamepass.count`, `gamepass.allGames`, `gamepass.results`, `gamepass.loading`),
  `shelves` as the Store's and Game Pass's own control and `searchBar` as theirs too (`OwnControl`), and the resolver
  and renderer place `shelves` as a supplied element. Section 3's table was corrected: the Store's rail was never on
  screen (it is deleted, with the three lines that set it up), Game Pass has a title, and its search results are a part
  in the shelves' place, not a cover grid region. Both tabs' regions and moves come from their layouts
  (`StoreLayout.Focus`, `GamePassLayout.Focus`) and `ScreenRegions.Searchable` is gone. Both models raise
  `FeedChanged`, comparing with the values last announced, and are told by their surfaces when their feeds change.
  Tests: each layout resolves to the XAML's former numbers, every piece is placed once, the last resort equals it and
  passes the check, the check's errors, the old search bar move tests read through the layouts, each tab's own moves
  from the old code, the walk through the frame and each tab reaches every header button and Required action, the
  development theme gets Scarlett Default's two layouts, the catalog and validator entries, and both models' change
  notice. Built in the VM with no errors or new warnings; the tests weren't run here, nothing was tried on screen or on
  a device.
- **Step 8: the game page, the media viewer and the loading screen from their layouts** (branch `layout-gamepage`).
  Nothing a player sees or does changes: each is arranged at start-up from Scarlett Default's `game-page.json`,
  `media-viewer.json` and `launch.json` (as written in "Scarlett Default's game page, media viewer and loading screen"
  above) instead of being fixed in ShellPage.xaml. Their pieces stay named elements, direct children of
  `GamePageOverlay`, `MediaViewer` and `GpLaunch` with their own look; three new grouping elements hold what is one part
  (`GpArtLayer`, the art and its scrims; `MediaStage`, the picture and the trailer's host; `GpLaunch` became a grid),
  `GpDetails` is the layout's grid, and its two columns are the parts `GpAbout` and `GpMediaBlock`. The catalog gained
  the three screens' parts, a `launch` surface (the loading screen's feeds and actions, moved from `game-page`) and
  `hints` on the game page and the media viewer. The page's rows are its layout's regions and its model moves between
  them by the layout's moves (`GamePageLayout.Focus`, `Next`); the game page's and the loading screen's models raise
  `FeedChanged`, the loading screen's view bracketing its own changes to the prompt and the window (`Note`, `Tell`).
  No shared plumbing changed. Tests: each layout resolves to the XAML's former numbers, places each piece once, equals
  its last resort and is refused when a piece is left out, a row renamed or the start moved; the rows' moves with and
  without media against the old code's table, also through the model; the development theme gets Scarlett Default's
  three; the catalog's parts and `hints`; each model's change notice. Built in the VM with no errors or new warnings;
  the tests weren't run here, nothing was tried on screen or on a device.
- **Step 9: the Settings frame and the side panels from their layouts** (branch `layout-settings`). Nothing a player
  sees or does changes: Settings' frame and every side panel are arranged from Scarlett Default's
  `layouts/settings.json` and `layouts/panel.json` (as written in "Scarlett Default's Settings and side panels" above)
  instead of by `SettingsView`'s and `PadPanel`'s own code. Settings' rail, page (rows and preview, now a grid of its
  own with the same columns) and hub tiles are parts drawn into a grid under its head, each layout handing an empty
  collapsed element for the other's piece; its moves between the rail, the page and the tiles come from the layout
  through a graph Settings owns (`SettingsLayout.Focus`, `Move`), and `SettingsViewModel` raises `FeedChanged`. A
  panel's title, extra content, list and hints are placed from the plan resolved once (`PanelArrangement`), with the
  calls `PadPanel` made before; its margins and rows moved to the layout, its side, width and padding stayed its own.
  The catalog gained Settings' parts, the `panel` surface with its parts, and `padList` as the panels' own
  (`Availability`); the resolver and renderer place `padList` as a supplied element. Tests: both layouts resolve to the
  old numbers in the old order, every piece is placed once, the last resorts equal the layouts and pass the checks, the
  checks' errors, Settings' moves against the ones written down from the old code in both layouts, the panel's rows and
  list place, the development theme inherits both, the catalog and validator entries, and the model's change notice.
  Built in the VM with no errors or new warnings; the tests weren't run here, nothing was tried on screen or on a
  device.
- **Phase 4: the `carousel` on any feed of games** (branch `layout-carousel`). Nothing a player sees or does changes
  under Scarlett Default: Home's row is the carousel on Home's games (`LayoutCatalog.IsHomeRow`: on Home, `items`
  `home.games` or none), supplied by Home and drawn by Home's row code exactly as before; the renderer's only new step
  on that path is one check when the layout is drawn. Home's row code wasn't lifted into a shared control: its motion,
  ring, cartridges, groups and touch are written around Home's own tiles, and sharing them would have changed Home's
  per-press path. Any other carousel is drawn by the renderer (`LayoutCarousel`, the second way the brief allowed): a
  row of tiles from a template, virtualised by `CarouselWindow` (free of XAML), scrolling and sliding its ring with
  the Home row's ease through two `HomeRowMotion` instances, unchanged. The format gained the carousel's `spacing`; the
  catalog gained `GameFeeds` (`home.games`, `home.quick-resume`: no other feed's items are games yet) and
  `IsHomeRow`; the validator holds a drawn carousel to a feed of games of its surface (naming those that would do, or
  where they are), a place for `selected`, a template from JSON for `tile`, no `focusScale`, and the surface's own
  actions; the resolver plans its tile and spacing and refuses a tile whose root has no `width`. `HomeLayout.IsGames`,
  `Check` and `Placed` count only Home's row, and `HomeRegions` takes a carousel or list on `home.quick-resume` as
  Quick Resume's strip. Home's `RefreshFocus`, under a layout other than Scarlett Default's only, shows the cursor on
  that region too. The development theme's Home draws Quick Resume's games with a carousel in the strip's place
  (section 10), the Library being drawn only from Scarlett Default's layout and its tiles not being games. Tests:
  the catalog's feeds of games and the row rule, the validator's acceptance and refusals, the resolver's plan, where
  the row scrolls and which tiles it builds, and the development Home's carousel, its region and its reach. Built in
  the VM with no errors or new warnings; the tests weren't run here, nothing was tried on screen or on a device. Not
  yet seen: the carousel drawn, its scroll and ring in motion, tiles being built and taken down as it scrolls, and
  Home's strip code running with its own strip out of the tree.
- **Step 11: the tv variant, spatial moves, the on-screen check and Home's shelves** (branch `layout-finish`, one
  commit each). Nothing a player sees or does changes under Scarlett Default, on a handheld or a living-room PC. Every
  surface resolves its layout's `tv` variant on a living-room PC when it has one (`SurfaceLayout.VariantFor`, the device
  carried by the shell's load of Scarlett Default, read once at start-up); Scarlett Default has none, as every
  living-room difference is behaviour or tokens (section 1), and the development theme's frame has a small one. The
  format gained `focus.spatial` (section 7): a spatial variant sends a move a region doesn't name to the nearest
  showing region on screen that way (`SpatialMove`, `FocusGraph.Nearest`), the frame and Home giving their regions'
  rectangles only when such a move is made; no Scarlett Default layout sets it. The validator checks a spatial variant
  only for what it names, and a theme's frame and Home are checked on screen once laid out (`LayoutGeometry`,
  `LayoutBounds.Check`), the frame once it has a size and Home once it is on screen with its regions set, falling back
  to Scarlett Default's on a failure; a development theme named at start is still drawn in the shell's constructor.
  `home.shelf` has Home's four built-in shelves (`HomeShelves`), which Home's model and surface ask instead of
  deciding inline (modular-architecture.md, surface-contracts.md). Tests: the variant per
  device and layout, Scarlett Default arranged alike on both devices with its last resorts, the development frame's
  `tv` variant, both variants validated; the spatial rule on rectangles, through the focus manager (named first, hidden
  regions passed over, `back` never, on to the frame, off without `spatial`), the development `tv` frame along its
  header, and no Scarlett Default layout spatial; the on-screen check's errors, walks and entries, and the development
  Home at 1280 by 720; the shelves' IDs, order, owner and visibility. Built in the VM with no errors or new warnings;
  the tests weren't run here, nothing was tried on screen or on a device. Not yet seen: the on-screen check on a real
  screen, its fallback redrawing a surface after the first frame, and the spatial header on a living-room PC.
- **Phase 4 closing, part B: item shapes for the other screens' feeds** (branch `layout-close-b`). Nothing a player sees
  or does changes: Scarlett Default's layouts still use each screen's own control, and nothing new runs unless a layout
  binds the new shapes. The catalog says what the items of every feed of items are (`FeedItems`: games, store games or
  friends) and each kind's fields (`FieldsOf`, section 4); `art.icon` is a game field with a reader (an app's icon,
  `ArtKind.Icon`), so the field list and the kinds can't disagree again (the catalog's old `ItemFields` list is gone).
  The Library's tiles are games (`LibraryListing` is the list of its tiles, so nothing is copied;
  `LibraryTileProjection`, `GameFields.ForLibrary`); the Store and Game Pass expose their featured block (`store.front`,
  `gamepass.front`, whose records are now the lists of their games) and one flat feed each of the games their rows show
  (`store.games`, `gamepass.games`, read from the rows as they are read), with Game Pass's search results, as store
  games (`StoreProjection`, made by each tab: `StoreSurface.Items`, `GamePassSurface.Items`); a feed per shelf doesn't
  fit the contract, whose IDs are fixed. Friends are a new kind (`FriendProjection`, `FriendsSurface.Items`), with a new
  place feed, `friends.selected.place`, for a list's pick. Art comes from an `ArtSource` (a game's art by shape, or a
  picture by address and cache key), loaded by the same `ArtSlot`. The validator checks a template's fields against the
  items each `list`, drawn `carousel` and `template` node draws it for, in one error naming the fields those items have,
  and a list's actions against what they take (`ActionSpec.Takes`); `store.open` takes a store game and `library.open` a
  tile too, and a list or carousel runs an action that takes its item with its pick (`RenderedRegion.Run`). The models
  announce their new feeds (`FeedChanged`) only while something listens. Wiring each tab's projection into the binding a
  non-default layout of that tab is drawn with is left to that work (done since: see "the tabs hand over their drawing"
  below). Tests: the catalog's kinds and fields, each new shape validated, resolved and read from a model's items, and
  the refusals with their messages. Built in the VM with no errors or new warnings; the tests weren't run here, nothing
  was tried on screen or on a device. Not yet seen: any of the new art loading (store art by address, avatars into the
  cache).
- **Phase 4 closing, part C: small gaps between the design and the code** (branch `layout-close-c`, one commit each).
  Nothing a player sees or does changes under Scarlett Default: its layouts write numbers, use no generic region, and
  Home hands the shell no drawing under it, so a press of A, X, Y or ≡ costs one type check more (on the tabs, since
  they hand over their drawing, also one getter call: see the last bullet). Of the five reported
  gaps, all were true. A measure token in a margin, a size, a spacing, a padding or a grid length, which the validator
  took and the resolver refused, is now read from the theme's values over its bases' when the plan is built
  (`LoadedTheme.Values`, asked for only when a layout writes one), with an error naming the kind of a token that isn't
  a measure. A generic region (`LayoutCatalog.IsGeneric`: a `button`, a `list`, a `carousel` drawn from its tile) runs
  what it binds: A, X, Y and ≡ from the shell (`RenderedLayout.Press`, `ILayoutSurface`), before ≡ would open Options,
  and the steps along a list or carousel from Home, for every one of them, a drawn Quick Resume strip included (it ran
  Home's own strip actions before; the development strip now binds X as that did). This is Home's under a theme's
  layout only (`LayoutCatalog.RunsGenericActions`); a tab joins when it is drawn from a theme's layout and hands its
  drawing over, and the game page, Settings and the in-game menu would need their own input code to ask their drawn
  layout. The reachability walk and the on-screen check count a generic region's actions only where they run. A `text`
  (and a button's own text) with no `size` or `color` takes `body` and `text` rather than WinUI's defaults (the
  development theme's texts all name both, so it draws as before). surface-contracts.md writes Quick Resume's
  placement words as a `when` compares them. Tests: measure tokens resolved in every place they go and from the package
  over its base, the errors for another kind, an unknown name and no value, Scarlett Default giving every measure; the
  text defaults' tokens; a generic region's press-to-button map, a part's none, which regions run their actions where,
  reachability refusing a Friends button's actions, every list and carousel on Home stepping along its axis, and the
  development strip binding every press Home's strip answered. Built in the VM with no errors or new warnings; the tests
  weren't run here, nothing was tried on screen or on a device. Not yet seen: a button's ring and its actions on Home
  under the development theme, and ≡ on a list that binds `menu`.
- **Phase 4 closing, part A: every screen follows the active theme** (branch `layout-close-a`). Nothing a player sees or
  does changes under Scarlett Default: without a `dev-theme` file (always, in a Release build) each screen resolves
  Scarlett Default's layout from the shell's one load, as before, through `LayoutSources` with no theme. With a
  development theme named at start, every screen arranged once at start-up takes the theme's own layout for it when it
  has a usable one, otherwise Scarlett Default's, then the last resort (section 8); the frame and Home keep their own
  arrangement and the live switch, which redraws only them (section 9). The theme's load from `App.OnLaunched` is
  reused, so the package is read once. A load's errors now cost only what they are in: a layout file its surface, a
  template file the surfaces that draw it, a token value that token (Scarlett Default's value stays); a manifest,
  `theme.json` or base error still rejects the package (`ThemeLoadResult.Rejected`, `LayoutFails`, `TemplateFails`,
  `ThemeLoader.ScopeOf`; the loader merges only token values that fit). A screen drawn by the renderer from a theme's own
  layout is checked on screen once, when first laid out, and only logs a failure. The development theme gained a
  Library with its rail on the right and panels with their hints above the list. Tests: both layouts load, validate,
  resolve and pass their screens' checks and walks (the Library inside the development frame, with and without
  Downloads); every screen takes the theme's own layout or Scarlett Default's, and with no theme exactly Scarlett
  Default's; a broken layout, one that fails its screen's check and a missing file cost only that screen; a broken
  template costs Home and not the panels; manifest, `theme.json` and base errors reject the package; a bad token value
  keeps Scarlett Default's for that token only. Built in the VM with no errors or new warnings; the tests weren't run
  here, nothing was tried on screen or on a device. Not yet seen: the Library with its rail on the right (its rail's
  indicator, touch and the tour's ring there), the panels' hints above the list, and the on-screen check of a tab
  measured while it is warmed up off to the side.
- **Phase 4 closing: the tabs hand over their drawing** (branch `layout-join`). Nothing a player sees or does changes
  under Scarlett Default: its tab layouts draw no generic region, so each tab's drawing stays null, its graph is built
  as before and a press costs one more null check; each tab's model is now made before its arrangement, which is handed
  the model and, made only when a node first reads an item's field (`SurfaceBinding.ItemsFrom`), its items' fields (the
  Store's and Game Pass's own projections, the Library's `GameFields.ForLibrary`, Friends' static one). The Library,
  the Store, Game Pass and Friends implement `ILayoutSurface` and join `RunsGenericActions`, so the reachability walk
  counts their generic regions' actions. A generic region with the cursor takes the presses along its axis and leaves
  at its ends, across its axis and on B with a named `back` by the layout's moves (and the spatial rule where asked);
  LT, RT, B, X and Y it doesn't bind stay the tab's (`DrawnRegions`, lifted out of `HomeSurface.LayoutInput`, which
  uses it for every generic region but its games). A `list` or drawn `carousel` without `selected` keeps its own pick
  (`ListPick`): it starts on the first item, steps along the axis and stops at the ends, scrolls the pick into view,
  stays on the same item by its focus ID (`ItemKeys`) when the items change, else at the same place clamped, and hands
  it to an action bound to A, X, Y or ≡ that takes one; a list picks among the 30 it draws. The validator's warning for
  an item action without `selected` is gone; binding `previous` or `next` on a list without `selected` is warned of
  instead, as they are never run. The development theme gained a Store with its games as a carousel of a JSON tile
  (title, price, wide art) between the search bar and the shelves, A opening the picked game. Tests: the pick's
  arithmetic, the warning, a list on `library.tiles` opening its picked tile through `library.open`, the development
  Store loading, validating, resolving, passing the Store's check, its moves with and without the carousel and its walk
  inside the development frame; the tabs running generic actions and a Friends button's actions counting. Built in the
  VM with no errors or new warnings; the tests weren't run here, nothing was tried on screen or on a device. Not yet
  seen: the development Store's carousel (its motion, the ring, the footer), ≡ on a generic region that binds no `menu`
  (the tab's own Options runs), and a Home games list without `selected` (its own pick and Home's hero would differ).
- **Phase 5 step 4: tokens for the overlay and the widget** (branch `theme-hud-tokens`, on `shell-tokens`). Nothing a
  player sees or does changes under Scarlett Default, and nothing more is written: without a theme in use the overlay
  draws the same values (now read from `OverlayService.Look`, made once at start and on `Palette.Changed` rather than
  converted at every paint) and `state.json` has no new field. The subset (section "Token values"): the overlay takes
  `accent`, `text`, `shade`, `overlayLight`, `callout` and `radiusMedium`, every token it draws with apart from its
  metric colours; `callout` and `overlayLight` were captured once, whenever the class was first touched, and could
  miss a theme's start-up values. The widget takes the twelve colours the phase 5 plan lists and the five radii: the
  text colours, `surfaceRaised` and the radii are what it visibly draws with (labels, the option sheet, tiles, chips);
  the accent family and `focusRing` its marks and rings; `background`, `surface`, `surfaceFocused` and `divider` cost
  nothing under Scarlett Default (no block is written) and let a later widget use them without a format change. The
  widget page's own background stays `gameBarChrome`, so it still reads as one panel with Game Bar. With the
  development theme the overlay's frame rate turns its amber on its next paint and its pill takes the rounder `radiusMedium`
  after a restart; the widget takes the amber, the purple option sheet and the rounder chips on its next state (within
  a second) and builds its page again. Tests (`WidgetThemeTests`): nothing goes under Scarlett Default or for a theme
  that gives none of the subset; the start-up values go without the accent family and the live accent family over the
  player's choice; the revision follows the values only; the block reads back the same; an old reader finds the choice
  IDs as before with the block as one key of its own; a new reader with an old state has no theme; bad values and
  unknown names are skipped. Scarlett and the tests built in the VM with no errors or new warnings; the widget
  project isn't built by the VM script and wasn't built here (its changes were checked by reading them against C# 8 and
  the widget's own helpers). Nothing was run: not the tests, not the overlay, not the widget with either an older or a
  newer Scarlett.
