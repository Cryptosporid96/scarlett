# Theme authoring reference

Status: **first draft, internal**. Written from the code as it is (`Scarlett/Layout/`, `Scarlett/Themes/`), not from
the design's intentions: where [layout-renderer.md](layout-renderer.md) (the design, why and how it was built) says
more than is built, this file says what is built. Nothing here is a public promise until phase 5 opens the format; IDs
and names can still change until then.

What is not covered because it isn't built yet, each coming in a later phase:

- Importing a theme and choosing one on a Themes page (phase 5).
- Pictures and fonts in a package (phase 5).

Scarlett draws every screen from the active theme, which players always have as Scarlett Default. In development
builds a bundled package can be the active theme in its place. At start-up every screen takes that package's own
layout when it has one that can be used, and Scarlett Default's otherwise, one screen at a time (section 5, "Which
screens take a package's own layout"). What a layout can draw on a screen still depends on what that screen's code
hands it: today Home, the Library, the Store, Game Pass and Friends hand over their feeds, so a node that reads a feed
is drawn only on those five (section 4, "Where each node type may be used").

## Contents

1. [What a theme package is](#1-what-a-theme-package-is)
2. [Tokens](#2-tokens)
3. [Layout files](#3-layout-files)
4. [Node types](#4-node-types)
5. [Surfaces](#5-surfaces)
6. [Templates](#6-templates)
7. [What Scarlett checks](#7-what-scarlett-checks)
8. [A complete small example](#8-a-complete-small-example)

## 1. What a theme package is

A theme package is a folder. Scarlett reads three kinds of file from it, all JSON:

```
example.bottom-header/
  manifest.json          what the package is
  theme.json             tokens, templates and layouts (the file manifest.json names)
  layouts/shell.json     one file per surface laid out (any path theme.json names)
  templates/row.json     one file per template drawn from JSON (any path theme.json names)
```

Only the files `manifest.json` and `theme.json` name are read; anything else in the folder is ignored. Every path a
package names is relative to its folder, written with forward slashes, at most 260 characters, with no empty, `.` or
`..` segment, no backslash, no `:` and no leading `/`. A file that is a link is refused. Each file may be at most
512 KiB (524,288 bytes) and nest at most 64 levels deep; a UTF-8 byte order mark at the start is allowed. A name that
appears twice in one JSON object is an error (the later one is used).

### `manifest.json`

| Key | Value | Rule |
| --- | --- | --- |
| `schemaVersion` | whole number | must be `1` |
| `kind` | text | must be `"theme"` |
| `apiVersion` | whole number | must be `1` |
| `id` | text | a lowercase reverse-DNS name: at least two parts joined by dots, each part lowercase letters and digits in groups joined by single hyphens (`example.midnight`, `scarlett.blades`) |
| `name` | text | not empty; the name shown for the theme |
| `version` | text | not empty, such as `"1.0.0"` (not checked further) |
| `theme` | text | the path of the theme definition, normally `"theme.json"` |

Any other key is a warning and is ignored. A manifest that breaks any rule above makes the package unusable.

### `theme.json`

| Key | Value | What it does |
| --- | --- | --- |
| `apiVersion` | whole number, required | must be `1` |
| `base` | package ID, optional | the theme this one builds on; `scarlett.default` when left out. Scarlett Default itself may not have one |
| `listCursor` | `"glide"` or `"snap"`, optional | how the cursor travels inside a `list` that doesn't say (section 4); `glide` when no package in the chain says |
| `colors`, `type`, `radii`, `durations`, `measures` | objects, optional | the token sections: token name to value (section 2) |
| `templates` | object, optional | template name to the path of its file, or to `"builtIn"` for one drawn by Scarlett's own controls (section 6) |
| `layouts` | object, optional | surface ID to the path of its layout file (section 5) |

Any other key whose value is an object is read as a token section and, not being one of the five, is a warning and
ignored; any other key with a value of another kind is a warning and ignored.

### What is inherited

A package is loaded with its chain of bases: itself, its `base`, that one's `base`, and so on to Scarlett Default,
at most four packages in all. The base must be a package Scarlett has (today, one bundled with it). Merging goes from
Scarlett Default up, so each package overrides what its base gives:

- **Layouts**, by surface: a package's layout for a surface replaces its base's. A surface a package doesn't name in
  `layouts` keeps its base's layout, so every surface ends up with Scarlett Default's unless something in the chain
  replaces it.
- **Templates**, by name: a template file replaces its base's template of the same name; `"builtIn"` replaces a base's
  template file with Scarlett's own control of that name.
- **Tokens**, by name within each section: a token a package doesn't set keeps its base's value, and in the end
  Scarlett Default's.
- **`listCursor`**: the nearest package in the chain that says.

In problems, a base's files are named with its ID in front (`scarlett.default/layouts/shell.json`); the package's
own files are named as written.

## 2. Tokens

A token is a named value Scarlett's screens are drawn with. A theme sets a token in the section for its kind. A
colour is `"#RRGGBB"` or `"#AARRGGBB"` (alpha first); every other kind is a number of zero or more: pixels for type
sizes, radii and most measures, milliseconds for durations. A name in the wrong section, or an unknown name, is an
error.

When they apply:

- `accent`, `accentMuted`, `accentDim` and `focusRing` (the accent family and the highlight) apply at once when Home
  is drawn from the theme, in place of the player's own choices in Settings → Appearance → Colors. When Home can't be
  drawn from the theme and falls back to Scarlett Default's layout, the player's own choices stay.
- The accent is one pick for every theme. When it is **Theme** (offered while your theme gives an accent), your accent
  family shows; any other pick shows over it, and applying your theme doesn't change the pick.
- The highlight and the background are picked for each theme on its own. Until the player picks one for yours,
  Settings → Appearance → Colors shows your theme's own wherever it gives that colour: the highlight, and the background
  family (`background`, `backgroundPlain`, `surfaceSunken`, `surface`, `surfaceRaised`, `surfaceFocused`,
  `artPlaceholder`, `divider`, `border`; setting any of them counts). A player who picks another background gets that
  one over all of those tokens, with the rest of your values kept.
- Every other token is applied once, when Scarlett starts, before anything is drawn. A theme's other values that
  differ from the ones in use wait for the next start.
- Values are applied from any package that isn't rejected as a whole (section 7). A value that can't be used (the
  wrong kind, a name that isn't a token, a negative number) is left out, and that token keeps the value of the theme
  the package builds on, in the end Scarlett Default's; the package's other values still apply.

Durations and speeds are scaled by `motionScale` when they play. While Windows' Animation effects is off (Settings →
Accessibility → Visual effects) there is no motion at all, whatever `motionScale` says: every animation is instant,
and words that would scroll on a focused row wrap instead.

Defaults below are Scarlett Default's `theme.json`. Scarlett Default leaves out the accent family and the highlight
(the player's choice) and `focusRingRadius` (worked out from other tokens), so a theme that sets any of those five
sets something Scarlett Default doesn't.

### `colors`

| Token | Default | What it colours |
| --- | --- | --- |
| `background` | `#0A0A0A` | the app background behind every screen, and the fades over hero art |
| `backgroundPlain` | `#1C1C1C` | Home's backdrop when the game has no hero art, and the Library's and Friends' background. Follows `background` when a theme sets that and not this |
| `artWash` | `#16181A` | laid over the blurred game art behind Game Pass and the Store. Follows `background` when a theme sets that and not this |
| `surfaceSunken` | `#131313` | Settings' preview pane, Quick Resume's panel |
| `surface` | `#1C1C1C` | side panels, Settings, cards, notifications (see-through), the welcome tour's card |
| `surfaceRaised` | `#282828` | dialogs and controls in the in-game menu, Friends' panel, the achievement pop-up's and a notification's well |
| `surfaceFocused` | `#3A3A3A` | the fill of a focused row in Settings and the controller editors |
| `artPlaceholder` | `#2C2C2C` | a game tile before its art loads; an `image` node's placeholder by default |
| `gameBarChrome` | `#25282C` | the Command Center widget's background in Game Bar |
| `divider` | `#2E2E2E` | dividers in Settings |
| `border` | `#4A4A4A` | card and window outlines |
| `text` | `#FFFFFF` | primary text and icons |
| `textStrong` | `#E6E6E6` | text on art and cards |
| `textBody` | `#DCDCDC` | long text: descriptions, the tour's body, the menu's status |
| `textSecondary` | `#C5C5C5` | secondary text |
| `textTertiary` | `#A9A9A9` | hints, button glyph labels, section labels |
| `textDim` | `#969696` | the in-game menu's section headings, steppers, Coming soon |
| `textOnLight` | `#111111` | text on light fills: selected rows, light buttons |
| `textOnAccent` | `#000000` | text and icons on accent fills |
| `overlayLight` | `#FFFFFF` | white used at low opacity: control fills, hairlines, progress tracks |
| `shade` | `#000000` | black used at partial opacity: scrims, pills on art, art gradients |
| `black` | `#000000` | opaque black: the sleep veil, the media viewer, shadows |
| `focusRing` | the player's (white unless changed) | the highlight: the ring around whatever has the cursor. Applied at once |
| `focusFill` | `#26FFFFFF` | the fill behind a focused list row |
| `accent` | the player's (Windows' accent unless changed) | running state, selection, toggles, progress, the update dot. Applied at once |
| `accentMuted` | the player's | the accent on a value that isn't focused; the sleep screen's accent. Applied at once |
| `accentDim` | the player's | the accent on a dim screen (sleep, download progress). Applied at once |
| `xboxGreen` | `#107C10` | Game Pass actions |
| `buttonPrimary` | `#F2F2F2` | the Play button's fill |
| `selection` | `#EDEDED` | the light fill of a selected tab, menu option, segment or switch knob |
| `danger` | `#C42B1C` | destructive actions: close game, force close; an error notification's edge and (see-through) well |
| `dangerText` | `#FF99A4` | failure messages, an error notification's words and icon |
| `warning` | `#FCE100` | warnings |
| `callout` | `#FACC15` | sale and achievement chips, the performance overlay's yellow |

### `type`

Font sizes in pixels.

| Token | Default | Used for, by Scarlett Default |
| --- | --- | --- |
| `caption` | 11 | the smallest labels |
| `label` | 12 | labels |
| `bodySmall` | 13 | small body text |
| `body` | 14 | body text |
| `bodyLarge` | 15 | large body text |
| `subtitle` | 16 | subtitles |
| `titleSmall` | 18 | small titles |
| `title` | 22 | titles |
| `titleLarge` | 24 | large titles |
| `headline` | 30 | headlines |
| `spotlight` | 40 | a game title that leads a screen but isn't Home's hero: the compact hero, the in-game menu |
| `display` | 34 | display text (the Store's feature card) |
| `hero` | 48 | Home's hero title, the Xbox sign-in code, the resume title |
| `heroLarge` | 56 | the game page's title |

### `radii`

Corner radii in pixels.

| Token | Default | Used for |
| --- | --- | --- |
| `radiusSmall` | 6 | badges, key caps, small thumbnails |
| `radiusMedium` | 8 | game tiles, list rows, Home's buttons; a `button` node's ring and a `list`'s gliding ring |
| `radiusLarge` | 10 | the game page's buttons, cards, Settings |
| `radiusXL` | 12 | prompt cards, the in-game menu's cards |
| `radiusXXL` | 16 | the welcome tour, the in-game menu's panels, notifications |
| `focusRingRadius` | `radiusMedium` + `ringGap` (11) | the focus ring around a tile; follows those two until a theme sets it |

### `durations`

Milliseconds, before scaling.

| Token | Default | Used for |
| --- | --- | --- |
| `durationQuick` | 90 | a slider's thumb |
| `durationFast` | 150 | the in-game menu's controls and fades, list highlights, card scale |
| `durationNormal` | 220 | tab fades, panels, the sidebar's slide, menu fades |
| `durationSlow` | 350 | the ambient backdrop, the achievement pop-up, the hero art's crossfade |
| `marqueeDelay` | 1000 | words that don't fit on a focused row or tile: how long they wait before they scroll |
| `marqueeHold` | 1500 | the same words: how long they hold at their end before they start again |

### `measures`

Plain numbers. Most are pixels; the speeds are per second (`marqueeSpeed` in pixels), `motionScale` and the effects
are factors, and `overlineSpacing`, `menuBlur` and `menuBlurRecorded` are rounded to whole numbers.

| Token | Default | What it changes |
| --- | --- | --- |
| `focusRingWidth` | 2 | the ring's width on rows and buttons |
| `focusRingWidthLarge` | 3 | the ring's width on tiles, the game page and the cartridge ring |
| `ringGap` | 3 | the gap between an element and the ring around it |
| `overlineSpacing` | 80 | letter spacing of the small uppercase section labels |
| `tileSpeed` | 13 | how fast a tile in Home's row grows |
| `ringSpeed` | 18 | how fast the ring glides on Home and in grids |
| `scrollSpeed` | 11 | how fast Home's row scrolls |
| `marqueeSpeed` | 40 | how fast words that don't fit on a focused row or tile scroll, in pixels per second |
| `motionScale` | 1 | multiplies every duration and divides every speed; 0 is no motion (Windows' Animation effects off is no motion too) |
| `menuBlur` | 3 | the blur behind the in-game menu |
| `menuBlurRecorded` | 1 | the same blur on a recorded frame |
| `heroFrost` | 0.5 | the frost on Home's hero art |
| `cardGlowResting` | 0.5 | a card's glow while it isn't focused |
| `cardGlowFocused` | 1 | a card's glow while focused |
| `homeRow.glow` | 1 | multiplier for the Home game's art-coloured glow; `0` disables it, `1` uses the normal card glow. Applies only to image-backed game tiles, not cartridges or the Library shortcut |
| `homeRow.focusHeight` | 210 | Home's row: the focused tile's height |
| `homeRow.wideTileHeight` | 126 | Home's row: a wide tile's height |
| `homeRow.tileSquare` | 150 | Home's row: a square tile's size |
| `homeRow.portraitTileHeight` | 180 | Home's row: a portrait tile's height |
| `homeRow.tileGap` | 14 | Home's row: the gap between tiles |
| `homeRow.rowLeft` | 64 | Home's row: where it starts from the left |
| `homeRow.ringPad` | 6 | Home's row: room for the ring around a tile |
| `homeRow.cartridgeLift` | 2 | Home's row: how far a cartridge tile lifts |
| `homeRow.groupGap` | 44 | Home's row: the gap between Quick Resume's group and the rest |
| `shelf.tileWidth`, `shelf.tileHeight` | 230, 129 | the Store's and Game Pass's shelves: a wide tile's size |
| `shelf.coverWidth`, `shelf.coverHeight` | 158, 237 | the shelves: a cover tile's size |
| `shelf.tileGap` | 7 | the shelves: the gap between tiles |
| `shelf.bleed` | 32 | the shelves: how far they run past their edges |
| `shelf.glowTop`, `shelf.glowBottom` | 14, 40 | the shelves: room for the glow above and below |
| `coverGrid.cardInsets` | 12 | the Library's grid: the room inside a card |
| `coverGrid.sideBleed`, `coverGrid.topBleed` | 28, 12 | the Library's grid: how far it runs past its sides and top |
| `coverGrid.tileMinWidth` | 150 | the Library's grid: the narrowest a cell gets |
| `coverGrid.iconSize` | 96 | the Library's grid: an icon tile's icon (Apps) |
| `coverGrid.iconTileHeight` | 160 | the Library's grid: an icon tile's cell |
| `list.rowHeight` | 52 | a side panel's row |
| `list.headerHeight` | 44 | a side panel's section header |
| `list.indentWidth` | 30 | a side panel's indented row |
| `settings.railPlainRow` | 52 | Settings' rail: a row without a summary |
| `settings.railSummaryRow` | 50 | Settings' rail: a row with a summary |
| `settings.railMinRow`, `settings.railMaxRow` | 36, 54 | Settings' rail: the least and most a row is fitted to |
| `settings.hubCompactRow` | 150 | Settings' hub: a compact row of tiles |
| `libraryRail.row` | 42 | the Library's rail: a row |
| `libraryRail.gap` | 6 | the Library's rail: the gap between rows |
| `libraryRail.header` | 34 | the Library's rail: its header |
| `gameMenu.pad` | 40 | the in-game menu: its padding |
| `gameMenu.railWidth` | 84 | the in-game menu: the side rail's width (side rail layout) |
| `gameMenu.topBarHeight` | 76 | the in-game menu: the top bar's height |
| `gameMenu.railTopLine` | 68 | the in-game menu: where the side rail's first line sits |
| `gameMenu.footerHeight` | 60 | the in-game menu: the hints' row |
| `gameMenu.sidebarMinWidth`, `gameMenu.sidebarMaxWidth` | 400, 520 | Quick access: the least and most the card is wide |
| `gameMenu.sidebarInset` | 18 | Quick access: the card's padding |
| `gameMenu.resumeHeight` | 64 | the Resume bar's height |
| `gameMenu.actionTileHeight` | 104 | an action tile's height |
| `gameMenu.quickTileGap` | 10 | the gap between quick tiles |
| `gameMenu.boardMinColumn`, `gameMenu.boardMaxColumn` | 340, 520 | Command Center's board: a column's least and most width |
| `gameMenu.boardColumnGap`, `gameMenu.boardCardGap` | 20, 16 | Command Center's board: the gaps between columns and cards |
| `gameMenu.cardPadX`, `gameMenu.cardPadY` | 16, 14 | a menu card's padding across and down |
| `gameMenu.settingsDetailHeight` | 82 | the in-game menu's settings tabs: a detail line's height |
| `gameMenu.settingsTopPad` | 8 | the in-game menu's settings tabs: the room above them |
| `gameMenu.quickAppIconSize` | 52 | Quick access: an app's icon |
| `gameMenu.quickAppTileWidth` | 76 | Quick access: an Apps row tile's width |
| `gameMenu.quickPowerTileHeight` | 140 | Command Center: the Wide Power tile's height |
| `gameMenu.quickSliderKnobSize` | 14 | Command Center: a Wide slider's thumb |
| `gameMenu.quickSliderBarHeight` | 6 | Command Center: a Wide slider's bar |
| `achievementPopup.edge`, `achievementPopup.side` | 28, 24 | the achievement pop-up: its distance from the screen's edges |
| `keyPicker.keySize`, `keyPicker.gap` | 58, 6 | the key picker: a key's size and the gap between keys |
| `shell.contentTop`, `shell.contentBottom` | 76, 52 | the room the shell's header and hints take above and below the Library, Game Pass, Store and Friends (the Library and Friends sit 4 lower). A theme that moves the header or the hints sets these: the four tabs' views keep this room whether or not the theme lays them out. Home places itself (its own layout's margins) |
| `shell.bladeWidth`, `shell.bladeCurve` | 64, 14 | with a `tabStrip` drawn as blades (section 4): each blade's width, and how far its edge facing the open tab's panel bows toward it at mid-height. The panel is the frame's width less one blade per other tab shown |

### Naming a token in a layout

A layout or template property that takes a colour, a type size, a radius, a duration or a number also takes a token
of that kind by name: `"color": "textStrong"`, `"size": "title"`, `"radius": "radiusLarge"`, `"duration":
"durationFast"`. A token of the wrong kind is an error that says which kind it is. Such a node reads the token's
value when it is drawn, and a node drawn with `accent`, `accentMuted`, `accentDim` or `focusRing` follows them when
they change.

A node's place in its parent (`margin`, `width`, `height` and their limits), a container's `spacing`, `rowSpacing`,
`columnSpacing` and `padding`, a list's and a carousel's `spacing`, and a grid's pixel lengths take a number of pixels
or a **measure** token by name: `"columnSpacing": "homeRow.tileGap"`, `"margin": ["homeRow.rowLeft", 0, 0, 24]`,
`"rows": ["auto", "list.rowHeight"]`. The value is read from the package, or the nearest theme it builds on that sets
it, when the layout is resolved, so from then on the layout holds pixels; changing a measure while Scarlett runs
doesn't move what is already drawn. A token of another kind there, a name that isn't a token, or a measure with no
value is an error when the layout is drawn (section 7).

## 3. Layout files

A layout file lays out one surface. Its shape:

```json
{
  "surface": "game-menu",
  "variants": {
    "default": {
      "type": "grid",
      "rows": ["auto", "*"],
      "focus": { "start": "page" },
      "children": [
        { "type": "part", "name": "gamemenu.tabs" },
        { "type": "part", "name": "gamemenu.page", "id": "page", "row": 1 }
      ]
    }
  }
}
```

- `surface`: the surface's ID (section 5), the same one `theme.json` names the file under.
- `variants`: the variants by name, each one root node. `default` is required. `tv` is optional: on a Living-room PC
  (the device profile for a TV with a controller) the `tv` variant is drawn when the layout has one, and
  `default` when it hasn't; on a handheld `default` is always drawn. The device is read once, at start-up, for every
  screen. Both variants are checked wherever Scarlett runs. Any other name is a warning and never used.

Any other top-level key is a warning and ignored.

### What every node has

| Key | Value | What it does |
| --- | --- | --- |
| `type` | text, required | the node type (section 4). A node without one is an error and left out with everything under it |
| `id` | text | names the node: moves and `focus` find regions by it, and a template's states find nodes by it. Unique within a variant (or a template) |
| `name` | text | for a `part`, the part's name; for a `template` node, the template's name. On any other node a warning |
| `children` | list of nodes | only on a node type that holds children |
| `when` | object | shows the node only while a comparison holds (below) |
| `up`, `down`, `left`, `right`, `back` | target, or list of targets | named moves (below) |
| `focus` | object | on a variant's root only: where the cursor starts and lands, and whether it moves spatially (below) |
| place keys | see below | the node's place in its parent |

Every other key is one of the node type's own properties (section 4). A key the type doesn't have is a warning and
ignored, so a newer optional property doesn't break an older Scarlett.

### Placement

| Key | Value | What it does |
| --- | --- | --- |
| `row`, `column` | whole number, 0 or more | the grid cell; only under a `grid` |
| `rowSpan`, `columnSpan` | whole number, 1 or more | how many rows or columns it spans; only under a `grid` |
| `align` | `topLeft`, `top`, `topRight`, `left`, `center`, `right`, `bottomLeft`, `bottom`, `bottomRight`, `stretch` | both axes at once. `top` and `bottom` are centred across, `left` and `right` centred down |
| `alignX` | `left`, `center`, `right`, `stretch` | across only |
| `alignY` | `top`, `center`, `bottom`, `stretch` | down only |
| `margin` | one value, `[sides, top and bottom]`, or `[left, top, right, bottom]` | room outside the node; each value pixels or a measure token |
| `width`, `height`, `minWidth`, `maxWidth`, `minHeight`, `maxHeight` | number or measure token | sizes in pixels |

`align` can't be given with `alignX` or `alignY`. What a node doesn't give keeps the element's own value: WinUI's
default (stretched both ways, no margin, sized by what it holds) or, for a part or a screen's own control, what Scarlett
gives it. Under a `layer`, children sit on top of each other in order, each placed by its own alignment and margin.

A root `layer` or `grid` with no place, padding or `when` of its own becomes the screen's own container, with no extra
level; any other root is placed inside it.

### `when`

```json
{ "type": "part", "name": "home.hero.friends", "when": { "feed": "home.hero" } }
```

| Key | Value | What it does |
| --- | --- | --- |
| `feed` | feed ID | the surface's feed compared |
| `field` | item field | in a template only, in place of `feed`: the item's field compared (a text or yes-or-no field) |
| `is` | text, number, `true` or `false` | the value it must equal. Left out, the feed or field must have a value that isn't empty, false or zero |
| `not` | `true` or `false` | turns the answer round |

A `when` names exactly one of `feed` and `field`. A feed whose value is one of a few words is compared by its word,
and only its words are accepted: `home.quick-resume.placement` is `row`, `strip` or `dock`. A node hidden by its
`when` takes no room. A part or a screen's own control keeps showing and hiding itself; a `when` on it hides a frame
around it instead. There are no other expressions, loops or scripts.

### Regions, moves and `focus`

A **region** is a node that takes the cursor: a `button`, a smart primitive that takes it, or a part that takes it
(sections 4 and 5). Inside a region the node handles the controller itself (along the row, along a list); when it
can't use a press, the press becomes a move and the layout's named moves decide where the cursor goes. A region needs
an `id` to be the target of a move. No region may be inside another, and no region may be inside a template.

A move is one target or a list of targets tried in order. A target is a region's `id`, or an object with the `id` and
a `when` of its own, which compares one of the surface's feeds:

```json
"up": ["strip", { "id": "buttons", "when": { "feed": "home.on-game" } }]
```

The cursor goes to the first target that is showing and whose `when` holds. `back` is the B button, on regions that
have no use of their own for it. A move a screen doesn't name (or none of whose targets can be taken) goes on as the
same move out of the frame's content region (`shell.content`), so with Scarlett Default's frame Up from the top of any
screen reaches the header. A move that names nothing the cursor can take leaves it where it is.

A variant's root says where the cursor starts and, optionally, where it lands coming in from the frame, by move:

```json
"focus": { "start": "row", "enter": {
  "down": [ { "id": "buttons", "when": { "feed": "home.hero" } }, "row" ],
  "back": [ { "id": "buttons", "when": { "feed": "home.hero" } }, "row" ] } }
```

A move `enter` doesn't name lands on `start`. Landing on a region by Left puts the cursor on its last place, any other
move on its first. `focus` on any node but the root, or in a template, is a warning and ignored; a key in `enter` that
isn't a move is a warning.

### Spatial moves

A variant can let the cursor find its own way where no move is named, by adding `"spatial": true` to its root's
`focus`:

```json
"focus": { "start": "content", "spatial": true }
```

In a spatial variant, a direction a region doesn't name goes to the nearest showing region on screen that way. A region
lies that way when it reaches further in that direction than the cursor's region and starts beyond its near edge (one
that surrounds the cursor's region lies in no direction). Of those, one that shares the cursor's row (for Left and
Right) or column (for Up and Down) comes first, then the one with the smallest gap, then the one whose middle is
closest across the move. A named move still wins, a region that names a move whose targets can't be taken isn't filled
in spatially, and `back` is never spatial. When nothing lies that way, the move goes on out of the frame's content as
above. A spatial frame steps between its own header buttons the same way.

Spatial moves are opt-in per variant; leave `spatial` out (or `false`) and only named moves move the cursor. Scarlett
Default names every move and is spatial nowhere. Today the frame (`shell`) and Home move spatially when their variant
asks, and so do the Library, the Store, Game Pass and Friends when their layout also draws a region of your own (a
`button`, a `list` or a drawn `carousel`). Any other screen, and one of those four tabs whose layout draws no such
region, accepts and checks `spatial` but moves by its named moves only.

## 4. Node types

Three kinds of node:

- **Basic primitives** (`grid`, `stack`, `layer`, `scroll`, `text`, `image`, `shape`, `spacer`, `button`, `template`):
  drawn by Scarlett from the layout's values. Allowed on every surface and, except `button`, in templates.
- **Smart primitives** (`carousel`, `coverGrid`, `shelves`, `list`, `padList`, `rail`, `searchBar`, `tabStrip`, `clock`,
  `statusArea`, `hints`, `tabPanel`): controls with their own motion and controller handling. `list`, and a `carousel` that isn't
  Home's own row, are drawn by Scarlett from a template of yours on any feed of items; the rest are, for now, one
  screen's own control placed where the layout puts it, with fixed values for their properties. Never in a template.
- **Parts** (`part`): pieces of one surface that Scarlett builds itself, named by `name` (section 5). Only on their own
  surface. Never in a template.

In the tables, "kind" is what a value must be: a **feed** or **action** ID of the layout's surface; a **template** name;
a **number** (or measure token); a **length** (`"auto"`, `"*"`, `"2*"`, `"1.5*"`, a number or a measure token); a
**colour** (`#RRGGBB`, `#AARRGGBB` or a colour token); a **type size** (a number or type token); a **radius** (a number
or radius token); **text**; a **field** (an item field, section 6); or one of the **words** listed. Numbers may not be
negative.

### Buttons a region binds

A region names the actions its buttons run with `activate` (A), `x` (X), `y` (Y) and `menu` (≡), and a smart
primitive that steps its own items names `previous` and `next`. Each is an action ID of the surface. LB / RB, View, B
and the Settings and power buttons stay global; a layout can't take them. ≡ opens Options, except where the region
the cursor is on is one you built that binds `menu` on a screen that runs it (below): it runs that instead.

Who presses them: a screen's own controls and parts run their own actions, as they always have. A region you build
(a `button`, a `list`, or a `carousel` drawn from your template) runs what it binds on Home, the Library, the Store,
Game Pass and Friends: A, X, Y and ≡ run its `activate`, `x`, `y` and `menu`, and a list or carousel steps along its
axis (Up and Down for a vertical list, Left and Right for a horizontal one or a carousel). At its ends, across its
axis, and on B where it names a `back` move, the cursor leaves it by the layout's moves; a press it binds nothing to
(LT, RT, B without `back`, an X or Y it leaves free) is the screen's own. On the game page, the media viewer, the
loading screen, Settings, the side panels and the menus nothing runs a region you build yet, and the checks don't
count its actions as reachable there (section 7).

### `grid`

Holds children; doesn't take the cursor.

| Property | Kind | Default |
| --- | --- | --- |
| `rows`, `columns` | list of lengths | one row, one column |
| `rowSpacing`, `columnSpacing` | number (pixels or measure token) | 0 |
| `padding` | margin (pixels or measure tokens) | none |

### `stack`

Holds children, one after another; doesn't take the cursor.

| Property | Kind | Default |
| --- | --- | --- |
| `orientation` | `vertical`, `horizontal` | `vertical` |
| `spacing` | number (pixels or measure token) | 0 |
| `padding` | margin (pixels or measure tokens) | none |

### `layer`

Holds children on top of each other, later ones in front; doesn't take the cursor.

| Property | Kind | Default |
| --- | --- | --- |
| `padding` | margin (pixels or measure tokens) | none |

### `scroll`

Holds one child, which it scrolls in one direction with no scroll bar; doesn't take the cursor. More than one child is
an error.

| Property | Kind | Default |
| --- | --- | --- |
| `orientation` | `vertical`, `horizontal` | `vertical` |

### `text`

Shows one line or block of text; no children; doesn't take the cursor. It shows exactly one of its own `text`, a
`feed`'s value, or an item's `field`; giving `text` with either of the others is an error.

| Property | Kind | Default |
| --- | --- | --- |
| `text` | text | none |
| `feed` | feed | none. A feed of a list or of one item can't be shown as it is: give a `field` too, which then reads that one item |
| `field` | field (a text field) | none. Reads the template's item, or the one item `feed` gives; outside a template it needs such a `feed` |
| `size` | type size | `body` |
| `weight` | `regular`, `medium`, `semiBold`, `bold`, `display` (extra bold) | regular |
| `color` | colour | `text` |
| `opacity` | number (0 to 1) | 1 |
| `textAlign` | `left`, `center`, `right` | `left` |
| `wrap` | `none`, `wrap` | no wrapping. `none` also ends a cut line in an ellipsis. Not read beside an `overflow` |
| `maxLines` | number | no limit; with one, a cut line ends in an ellipsis. Beside `overflow` `wrap`, the most lines it wraps onto |
| `overflow` | `trim`, `wrap`, `scroll` | none: the text is drawn as above. With one, see below |
| `focusOnly` | `"true"`, `"false"` (words in quotes, not `true` or `false`) | `"true"`. Read only beside an `overflow` |

A text with an `overflow` is drawn the way Scarlett's own menu rows draw their titles and descriptions, by the same
part, so the motion tokens change it with them. While its row doesn't have the cursor it shows one line ending in
"…". While it does, it shows its words whole: `wrap` wraps them at whole words (at most `maxLines` lines), `scroll`
keeps one line and, when the words don't fit, scrolls them sideways (it waits `marqueeDelay`, moves at
`marqueeSpeed`, holds at the end for `marqueeHold`, jumps back and goes again; with motion off it wraps instead), and
`trim` keeps the one line with "…". Its row is the `button` it is in, or the `list` or `carousel` item whose template
draws it (the item's `focused` state turns it on, whether or not your template changes anything in that state), or a
list's `trailing` node. A text that is in none of those never has the cursor: give it `"focusOnly": "false"` to keep
its overflow on all the time. A text with no `overflow` looks exactly as before.

### `image`

Shows an item's art; no children; doesn't take the cursor. `field` is required and must be an art field (`art.cover`,
`art.wide`, `art.square`, `art.logo`, `art.icon`, `art.avatar`) that the item has (section 6, "Item fields"). Outside
a template it needs a `feed` of one item (`home.hero`, `friends.selected`). A layout never names a file: `source` is
an error.

| Property | Kind | Default |
| --- | --- | --- |
| `field` | field (an art field) | required |
| `feed` | feed (one item) | the template's item |
| `stretch` | `none`, `fill`, `uniform`, `uniformToFill` | `uniform` for `art.logo` (shown whole), `uniformToFill` otherwise (fills its frame) |
| `radius` | radius | 0 |
| `opacity` | number | 1 |
| `placeholder` | colour | `artPlaceholder`: shown until the art is in |

The art is loaded off the UI thread, decoded at the size the node is drawn at, and let go when the node leaves the
screen.

### `shape`

A filled, outlined rectangle; no children; doesn't take the cursor.

| Property | Kind | Default |
| --- | --- | --- |
| `fill` | colour | none |
| `stroke` | colour | none |
| `strokeWidth` | number | 0 |
| `radius` | radius | 0 |
| `opacity` | number | 1 |

### `spacer`

An empty box that takes the room its place gives it. No properties, no children, doesn't take the cursor.

### `button`

A region: draws its children and its `text`, with the highlight's ring around them while it has the cursor. A
`template` node inside it is in its `focused` state while it has the cursor. Holds children; takes the cursor; not
allowed in a template.

| Property | Kind | Default |
| --- | --- | --- |
| `activate`, `x`, `y`, `menu` | action | none |
| `text` | text | none (centred over its children; `body` size and `text` colour) |
| `radius` | radius | `radiusMedium`: the ring's corners follow it |

On Home, the Library, the Store, Game Pass and Friends, A, X, Y and ≡ run the button's `activate`, `x`, `y` and
`menu` while it has the cursor. On any other screen its actions aren't run yet, so the checks don't count them as
reachable there ("Buttons a region binds" above).

### `template`

Places a template (section 6) for one item; no children; doesn't take the cursor. The template is its `name`, and must
be defined from a file in `theme.json`'s `templates`: a built-in one, or one that doesn't exist, is an error.

| Property | Kind | Default |
| --- | --- | --- |
| `data` | feed (one item) | required outside a template; inside one, left out, the template's own item |

It is drawn again for the new item whenever `data` changes, keeping its states.

### `carousel`

A row of tiles that scrolls across, with the ring sliding to the pick. No children; takes the cursor. A carousel is one
of two things, told apart by where it is and what it draws.

**Home's own row**: a carousel on Home whose `items` is `home.games` or left out. It is drawn by Home's own code, with
its motion, its growing tile and its Quick Resume group. The properties below take only their listed values; the others
(`focusScale`, `spacing`, `menu`) aren't available on it yet.

| Property | Kind | Values |
| --- | --- | --- |
| `items` | feed | `home.games` |
| `selected` | feed | `home.selected` |
| `tile` | template | `home-tile` |
| `tileAlign` | word | `bottom` (default), `top` |
| `previous`, `next` | action | `home.previous`, `home.next` |
| `activate` | action | `home.open` |
| `x` | action | `home.close` |
| `y` | action | `home.suspend` |

Each property may be left out and the row is drawn the same, but the reachability check (section 7) counts only the
actions a region names: leave out `previous`, `next`, `activate` or `x` and Home's Required actions must be carried by
another region the cursor reaches. The same holds for the other smart primitives below.
With `tileAlign: "bottom"` (or left out), tiles keep their bottom edge at the row's baseline and the focused tile grows
upward. `tileAlign: "top"` anchors both resting and focused built-in Home tiles to the row's top edge, so the focused
tile grows downward. Both modes keep the common vertical carousel anchor unchanged when Quick Resume running/suspended
badges appear or disappear. The Quick Resume badge has inset clearance, stays within the compact tile's width and
truncates an overlong localized status label; the focus ring and glow track the resting or expanded outline on the
selected side of the tile.

**A drawn carousel**: any other carousel, on any surface. Scarlett draws it from your template on a feed of items.

| Property | Kind | Default |
| --- | --- | --- |
| `items` | feed (a list of items) | required |
| `tile` | template (from a file) whose root gives its `width` | required |
| `selected` | feed (a place in a list) | none: the carousel keeps its own pick, as a list does |
| `spacing` | number (pixels or measure token) | 0 |
| `previous`, `next`, `activate`, `x`, `y`, `menu` | action | none |

- Every tile is as wide as the tile template's root says, which is how the carousel knows which tiles are in view; a
  root without `width` is an error. The root's `height`, when given, is the row's; otherwise the first tile laid out
  gives it.
- Only the tiles in view are built, and one more at each side; a tile that leaves them is taken down and its art let
  go. When the pick changes, the row scrolls as little as keeps the pick and its ring whole in view, with the same ease
  as Home's row (none with motion off).
- The picked tile is in its template's `selected` state, and `focused` too while the carousel has the cursor. The ring
  always slides; a carousel has no `trailing` node and no `cursor` setting. `focusScale` is Home's row's only: show the
  pick with the template's `focused` state instead.
- Its actions run as a list's do (below).

The development theme draws Quick Resume's games this way in the strip's place:

```json
{ "type": "carousel", "id": "strip", "spacing": 12, "items": "home.quick-resume", "selected": "home.quick-resume.selected",
  "tile": "game-carousel-tile", "previous": "home.quick-resume.previous", "next": "home.quick-resume.next",
  "activate": "home.quick-resume.open", "x": "home.quick-resume.close", "y": "home.quick-resume.suspend",
  "when": { "feed": "home.quick-resume" }, "up": "buttons", "left": "games", "back": "games" }
```

### `list`

A list of items drawn with a template each, which the cursor steps through. No children (but see `trailing`); takes the
cursor. Its `items` is any feed of items of its surface (section 5); today it is drawn on Home, the Library, the
Store, Game Pass and Friends ("Where each node type may be used" below).

| Property | Kind | Default |
| --- | --- | --- |
| `items` | feed (a list of items) | required |
| `itemTemplate` | template (from a file) | required |
| `selected` | feed (a place in a list) | none: the list keeps its own pick |
| `orientation` | `vertical`, `horizontal` | `vertical` |
| `spacing` | number (pixels or measure token) | 0 |
| `cursor` | `glide`, `snap` | the theme's `listCursor`, `glide` when none says |
| `previous`, `next`, `activate`, `x`, `y`, `menu` | action | none |
| `trailing` | node | none |

- The items are in a scroll that keeps the picked one in view. At most 30 items are drawn (lists aren't virtualised
  yet); past that, the rest aren't drawn and it is logged once.
- `trailing` is one node drawn after the items, picked when `selected` equals the number of items (Home's Full library
  place). A `trailing` on any other node type is a warning.
- The picked item's template is in its `selected` state, and in `focused` too while the list has the cursor. With
  `glide`, the list also draws one ring in the highlight's colour (`radiusMedium` corners, `focusRingWidth`) over the
  picked item, which slides to the next pick over `durationFast`; it covers the trailing node too. A template meant
  for a gliding list leaves the ring out of its `focused` state. With `snap`, only the template's `focused` state shows
  the cursor, and the trailing node gets a ring of its own.
- Between regions the cursor always snaps.
- With `selected`, the pick is the screen's: Up and Down along a vertical list (Left and Right along a horizontal one)
  run its `previous` and `next`, and the screen moves the pick. Without `selected`, the list keeps its own pick: it
  starts on the first item, steps one item at a time along its axis and stops at the ends, and when the items change
  it stays on the same item while that is still there, otherwise at the same place (the last item's, when the list got
  shorter). Its `previous` and `next` are then never run, and binding either is a warning. The Library, the Store and
  Game Pass have no place feed, so a list of their items keeps its own pick. On Home, give the games' list `selected`
  `home.selected`, so Home's hero follows it.
- A, X, Y and ≡ run its `activate`, `x`, `y` and `menu` (on the screens "Buttons a region binds" names). An action that
  acts on the screen's own pick (`home.open`, `friends.play`) is run with nothing. An action that takes the item it
  acts on (`library.open`, `store.open`, `gamepass.open`) is run with the list's pick, read when the button is pressed.
  An action that takes anything else, or an item of another kind, is an error on a list.

### `coverGrid`

The Library's grid of covers. No children; takes the cursor. **Library only**: `items` `library.tiles`, `activate`
`library.open`, `x` `library.sort.set`; `selected`, `tile`, `y` and `menu` aren't available yet.

### `shelves`

The rows of shelves with the featured block at their top. No children; takes the cursor. **Store and Game Pass only**:
on the Store `items` `store.sections` and `activate` `store.open`; on Game Pass `items` `gamepass.shelves`, `activate`
`gamepass.open` and `x` `gamepass.all`. `tile`, `y` and `menu` aren't available yet.

### `padList`

A side panel's list of rows. No children; takes the cursor. **Side panels only**, and only placed: none of its
properties (`items`, `selected`, `itemTemplate`, `previous`, `next`, `activate`, `x`, `y`, `menu`) is available yet.

### `rail`

The Library's rail of sections. No children; takes the cursor. **Library only**: `items` `library.sections`,
`selected` `library.section`, `previous` `library.section.previous`, `next` `library.section.next`; `activate` isn't
available yet.

### `searchBar`

A search box: A to type, with the on-screen keyboard. No children; takes the cursor. **Library, Store and Game Pass
only**: on the Library `typed` `library.search` (the grid follows every keystroke); on the Store `search` `store.search`
(Enter) and `typed` `store.search.typed` (once typing pauses); on Game Pass `typed` `gamepass.search`. `placeholder`
isn't available yet.

### `tabStrip`

LB, the tabs' icons with their dot, and RB. No children; doesn't take the cursor (LB and RB switch tabs wherever it
is). **Shell only**, placed, with three properties: `dot` puts the current tab's dot `below` the icons (the default) or
`above` them, for a tab bar along the bottom of the screen; `style` draws the tabs as `icons` in a row (the default) or
as `blades`; `order` lists the built-in tabs (`home`, `library`, `game-pass`, `store`, `friends`, each at most once) in
the order the frame shows them and LB and RB step through them. Tabs it leaves out follow in Scarlett's order, and Home
stays the tab Scarlett opens on wherever it is. `items` isn't available yet.

With `style: blades`, every tab the player shows but the open one is a tall blade the frame's height and
`shell.bladeWidth` wide (section 2), at the screen's edge: the tabs before the open one stack at the left in tab order,
the first outermost, and those after it at the right, the last outermost. Each blade shows its tab's icon near the top
and its name running up the blade, dimmed. The blades next to the open tab show LB and RB, their names at full
strength, and stroke their edge facing it in the accent; the others stroke it in `border`. That edge bows
`shell.bladeCurve` toward the open tab at mid-height. A blade's fill steps from `surface`, next to the open tab, toward
`surfaceRaised` a third of the way per blade further out. A tab the player hides has no blade. Tapping a blade opens
its tab; only the blades take touches. LB and RB switch tabs as ever, and the blades and the open tab's panel slide
to their new places. Place the tab strip stretched over the frame (no `align`, or `stretch`), after everything it
should cover. There's no dot: `dot` is ignored, with a warning. Put the open tab in a `tabPanel` (below) beside it.

### `tabPanel`

The open tab's panel: holds children on top of each other as a `layer` does, and doesn't take the cursor. **Shell
only**, at most once, with `padding`. Beside a `tabStrip` drawn as blades it is as wide as the frame less one blade per
other tab shown, starts after the blades at the left, and slides with them when the tab changes. Otherwise it fills
its place as a `layer` does. Put `shell.content` in it, with whatever should move with the open tab (a header, the
hints); parts and the shell's smart primitives may be inside it.

### `clock`, `statusArea`

The time, and the battery. No children; don't take the cursor. **Shell only**, only placed: `size` and `color` aren't
available yet.

### `hints`

The button hints along the foot. No children; doesn't take the cursor. **Shell, game page and media viewer**: on the
shell it takes `padding` (the room inside its edges, pixels or measure tokens); on the game page and the media viewer it
is only placed. `size` and `color` aren't available yet.

### `part`

A piece of a surface Scarlett builds itself, by its `name`. No children. Whether it takes the cursor, and which actions
its own buttons run, is the part's (section 5). No part has parameters yet: any other property is a warning. A part
may be placed at most once.

### Where each node type may be used

| Node | Holds children | Takes the cursor | Surfaces |
| --- | --- | --- | --- |
| `grid`, `stack`, `layer` | yes | no | all; templates |
| `scroll` | one | no | all; templates |
| `text`, `image`, `shape`, `spacer`, `template` | no | no | all; templates |
| `button` | yes | yes | all |
| `list` | no (`trailing`) | yes | all |
| `carousel` | no | yes | all (Home's own row: `home` only) |
| `coverGrid`, `rail` | no | yes | `library` |
| `shelves` | no | yes | `store`, `game-pass` |
| `searchBar` | no | yes | `library`, `store`, `game-pass` |
| `padList` | no | yes | `panel` |
| `tabStrip`, `clock`, `statusArea` | no | no | `shell` |
| `tabPanel` | yes | no | `shell` |
| `hints` | no | no | `shell`, `game-page`, `media-viewer` |
| `part` | no | per part | the part's own surface |

A node that reads a feed or an item's field (`text` or `image` with `feed` or `field`, `template`, `list`, a drawn
`carousel`, a `when` on a feed) needs the screen to hand its layout its view model and its items' fields. Today Home,
the Library, the Store, Game Pass and Friends do. On any other screen (the game page, the media viewer, the loading
screen, Settings, the side panels, the menus) the checks accept such a node, but it is refused when it is drawn, and the
screen falls back to its fixed arrangement (Scarlett Default's, written in code; section 7). Containers, `shape`,
`spacer`, a `text` with its own `text`, and a `button` draw on every screen.

## 5. Surfaces

Each surface below is laid out by one file, named in `theme.json`'s `layouts` under the surface's ID (Scarlett
Default's file names are given). For each: its parts, the smart primitives it supplies, its feeds and actions (from
[surface-contracts.md](surface-contracts.md), which says what each gives and does), and what its own code needs of a
layout beyond the general checks. A layout that fails any of these isn't used (section 7).

**Required** actions must be carried by a region the cursor can reach from where it starts. "With the strip or panel"
means only while one of those parts is in the layout. A condition on the game or the moment ("with more than one
copy", "while it downloads", "over a game") counts as always.

Feed shapes: a feed is a plain value (a `text` can show it, a `when` can compare it), a list of items, one item, or a
place in a list. The feeds of items are Home's games, the Library's tiles, the Store's and Game Pass's games and
Friends' people; each surface's table or feed list below gives their shapes, and section 6 the fields of each kind of
item. The checks hold a layout to these shapes on every surface, and Home, the Library, the Store, Game Pass and
Friends hand their feeds to a drawn layout (section 4, "Where each node type may be used").

**Which screens take a package's own layout.** Every screen, once, at start-up: the frame, Home, the Library, Game
Pass, the Store, Friends, the game page, the media viewer, the loading screen, Settings, the side panels, the in-game
menu and Quick access. Each takes the package's layout for its surface when the package (or a theme it builds on
other than Scarlett Default) has one that loads, passes the checks, can be drawn and meets that screen's own needs
below. Otherwise the screen takes Scarlett Default's layout, with a warning naming the package's file, and only that
screen is affected: the package's other layouts and its token values still apply. If even Scarlett Default's can't be
used, the screen is arranged by a fixed arrangement written in code, the same as Scarlett Default's. A screen keeps
the layout it was arranged with until Scarlett starts again, except that the frame and Home fall back to Scarlett
Default's when they fail the on-screen check (section 7).

### Shell (`shell`, `layouts/shell.json`)

The frame around every tab: backdrop, the place the showing tab goes, the header and the footer's hints. No feeds, no
actions.

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `shell.backdrop` | the plain backdrop, the ambient wash and Home's hero art behind every tab | no |
| `shell.content` | where the showing tab's view goes. A move into it lands in the tab; a move a tab doesn't name goes on from it | yes |
| `shell.profile` | the avatar and the name | no |
| `shell.downloads` | the Downloads button (shown while something downloads) | yes |
| `shell.settings` | the Settings button | yes |
| `shell.power` | the power button | yes |
| `shell.overlays`, `shell.toast` | named for later: placing them is an error | |

Smart primitives: `tabStrip`, `statusArea`, `clock`, `hints` (the shell's own), and the open tab's `tabPanel`, a
container (section 4).

What the shell's code needs: every part above (but the two for later) and each of the four smart primitives placed
exactly once, and `tabPanel` at most once. A `tabStrip` drawn as blades with no `tabPanel` is a warning: the blades
cover the open tab's edges. Parts and smart primitives may be inside the `tabPanel`. Give `shell.content` and the header's buttons IDs, so moves can reach them; a tab's own moves and
`focus.enter` decide where the cursor lands inside it.

### Home (`home`, `layouts/home.json`)

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `home.quickResume.dock` | Quick Resume's panel beside the hero (shows only when the player's setting puts it there) | yes | `home.quick-resume.previous`, `.next`, `.select`, `.open`, `.close` |
| `home.hero.source` | the store pill | no | |
| `home.hero.title` | the logo, or the name | no | |
| `home.hero.meta` | the state line | no | |
| `home.hero.friends` | friends who play it | no | |
| `home.hero.buttons` | Play (or Resume), Options, and Game preset while the game's preset is on | yes | `home.open`, `home.close`, `home.suspend`, `home.library` |
| `home.hero.stats` | time played and achievements | no | |
| `home.quickResume.strip` | Quick Resume's cards above the row (shows only when the setting puts it there) | yes | as the panel |
| `home.jumpLabel` | the label over the row | no | |
| `home.empty` | the text shown while there are no games | no | |

Smart primitives: `carousel` (Home's row). `list` can stand in for it.

| Feed | Shape | Gives |
| --- | --- | --- |
| `home.games` | list of items (games) | the row's games |
| `home.selected` | place in a list | the place picked (one past the last game is Full library) |
| `home.hero` | one item, or none | the game the hero shows |
| `home.on-game` | value (yes or no) | whether the place picked is a game |
| `home.quick-resume.in-row` | value (yes or no) | whether Quick Resume shares the row |
| `home.quick-resume.placement` | word: `row`, `strip`, `dock` | where Quick Resume goes |
| `home.quick-resume` | list of items (games) | the games in Quick Resume, when in the strip or panel |
| `home.quick-resume.selected` | place in a list | the card picked |

| Action | Argument | Required |
| --- | --- | --- |
| `home.previous`, `home.next` | | yes |
| `home.select` | place | no |
| `home.open` | | yes |
| `home.close` | | yes |
| `home.suspend` | | no |
| `home.library` | | yes |
| `home.quick-resume.previous`, `.next`, `.open`, `.close` | | with the strip or panel |
| `home.quick-resume.select` | place | no |
| `home.quick-resume.suspend` | | no |

What Home's code needs:

- **Scarlett Default's layout** (or a package that inherits it): a `stack` with the ID `hero` holding the hero's lines
  (Home fits it to the screen), and the `carousel` exactly once.
- **Any other layout:** exactly one place for the games, either the `carousel` or a `list` whose `items` is
  `home.games`, and it needs an `id`. No `hero` stack is needed. Home's code finds its regions by what they are, not by
  ID: the games, the part `home.hero.buttons`, and Quick Resume (its two parts, or a `list` or drawn `carousel` on
  `home.quick-resume`, which takes the strip's place). Every `list` and drawn `carousel` steps along its axis (with its
  `previous` and `next` when it has `selected`, otherwise its own pick), and every region you build runs its `activate`,
  `x`, `y` and `menu` on A, X, Y and ≡ (section 4, "Buttons a region binds").
- Home's parts that a layout leaves out simply aren't on screen.

**Home's shelves** (`home.shelf`). Which of Home's rows of games show is asked of Home's shelves, each of which names
the piece of the layout that draws it. A layout doesn't name a shelf; it places the piece, and the shelf decides when
that piece has something to show.

| Shelf | Order | Drawn by | Shows |
| --- | --- | --- | --- |
| `quickResumeDock` | 0 | `home.quickResume.dock` | Quick Resume in the panel, while the player's setting puts it there and it has games |
| `quickResumeStrip` | 100 | `home.quickResume.strip` | Quick Resume above the row, while the setting puts it there and it has games |
| `quickResumeRow` | 200 | `carousel` (Home's row) | Quick Resume's group at the start of the row, while the setting puts it there and it has games |
| `recent` | 300 | `carousel` (Home's row) | the games played last, always (the row shows its Full library tile even when empty) |

These four are Scarlett's own. Where a plugin's shelf would go in a layout isn't settled, so nothing else can add one
yet.

### Library (`library`, `layouts/library.json`)

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `library.count` | the count above the grid | no |
| `library.sort` | X Sort and filter | no |
| `library.downloads` | Downloads' list, shown in the grid's place while Downloads is picked (the cursor stays on the grid's region) | no |

Smart primitives: `rail`, `searchBar`, `coverGrid` (the Library's own). Feeds: `library.sections`, `library.section`,
`library.counts`, `library.tiles` (a list of items: games, one per tile the grid shows), `library.sort`,
`library.store`, `library.stores`. The Library has no place feed for its grid's pick, which the grid keeps itself.

| Action | Argument | Required |
| --- | --- | --- |
| `library.section.previous`, `library.section.next` | | yes |
| `library.section.select` | place | no |
| `library.open` | a tile (a game of `library.tiles`) | yes |
| `library.sort.set` | sort | yes |
| `library.store.set` | store, or none | no |
| `library.search` | text | no |

What its code needs: every part and smart primitive placed exactly once; the `coverGrid` with the ID `main`, the
`searchBar` `search` and the `rail` `rail`; and `"start": "main"`.

### Game Pass (`game-pass`, `layouts/game-pass.json`)

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `gamepass.title` | the heading | no |
| `gamepass.count` | the count beside it | no |
| `gamepass.allGames` | X All games | no |
| `gamepass.results` | the search results, in the shelves' place while something is searched (the cursor stays on the shelves' region) | no |
| `gamepass.loading` | the loading spinner | no |

Smart primitives: `searchBar`, `shelves` (Game Pass's own). Feeds: `gamepass.loading`, `gamepass.front` (a list of
items: the featured block's store games), `gamepass.shelves`, `gamepass.games` (a list of items: every store game the
rows show, in one list), `gamepass.search.results` (a list of items: store games). There is no place feed for a pick.

| Action | Argument | Required |
| --- | --- | --- |
| `gamepass.open` | a store game | yes |
| `gamepass.all` | | yes |
| `gamepass.search` | text | no |

What its code needs: every piece placed exactly once; the `shelves` with the ID `main` and the `searchBar` `search`;
and `"start": "main"`.

### Store (`store`, `layouts/store.json`)

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `store.title` | the heading | no |
| `store.status` | the status line: what the search is doing, or what the Store is | no |

Smart primitives: `searchBar`, `shelves` (the Store's own). Feeds: `store.loading`, `store.front` (a list of items:
the featured block's store games), `store.sections`, `store.games` (a list of items: every store game the rows show, in
one list), `store.search.status`. There is no place feed for a pick.

| Action | Argument | Required |
| --- | --- | --- |
| `store.open` | a store game | yes |
| `store.search` | text | no |
| `store.search.typed` | text | no |

What its code needs: every piece placed exactly once; the `shelves` with the ID `main` and the `searchBar` `search`;
and `"start": "main"`.

### Friends (`friends`, `layouts/friends.json`)

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `friends.filters` | LT, a chip per service, RT | no | |
| `friends.list` | the list with its sections, rows and scrolling | yes | `friends.select.previous`, `.next`, `friends.select`, `friends.play`, `friends.profile`, `friends.filter.previous`, `.next` |
| `friends.spotlight` | the picked friend's game and who they are, or the message while nobody is picked | no | |

Feeds: `friends.people`, `friends.playing`, `friends.online`, `friends.offline` (each a list of items: friends),
`friends.filters`, `friends.filter`, `friends.selected` (one item: the picked friend, or none) and
`friends.selected.place` (the picked friend's place in `friends.people`, for a list's `selected`).

| Action | Argument | Required |
| --- | --- | --- |
| `friends.select.previous`, `friends.select.next` | | yes |
| `friends.select` | place | no |
| `friends.play` | | yes |
| `friends.profile` | | no |
| `friends.filter.previous`, `friends.filter.next` | | no |
| `friends.filter.set` | service, or none | no |

What its code needs: every part placed exactly once; `friends.list` with the ID `main`; and `"start": "main"`.

### Game page (`game-page`, `layouts/game-page.json`)

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `gamepage.art` | the art behind everything, with its scrims | no | |
| `gamepage.back` | Back | no | |
| `gamepage.title` | the chips, the logo or name, the status line | no | |
| `gamepage.buttons` | Play and the other buttons | yes | `gamepage.primary`, `.store`, `.options`, `.download.pause`, `.download.cancel`, `.activate`, `.previous`, `.next`, `.up`, `.down` |
| `gamepage.download` | the download, with Pause and Cancel, in the buttons' place | no | |
| `gamepage.launch` | where the loading screen goes (its own surface, `launch`) | no | |
| `gamepage.performance` | the Performance strip: the game's preset as small tiles (optional) | yes | `gamepage.activate`, `.previous`, `.next`, `.up`, `.down` |
| `gamepage.media` | screenshots and trailers | yes | `gamepage.previous`, `.next`, `.up`, `.down`, `.media.select`, `.media.previous`, `.media.next` |
| `gamepage.description` | the description | yes | `gamepage.up`, `gamepage.down` |

Smart primitives: `hints` (the page's own hint bar). Feeds: `gamepage.title`, `gamepage.copies`, `gamepage.copy`,
`gamepage.main-button`, `gamepage.actions`, `gamepage.zone`, `gamepage.action`, `gamepage.performance`,
`gamepage.performance.selected`, `gamepage.media`, `gamepage.media.selected`.

| Action | Argument | Required |
| --- | --- | --- |
| `gamepage.primary`, `gamepage.options`, `gamepage.activate` | | yes |
| `gamepage.store` | | yes (with more than one copy) |
| `gamepage.download.pause`, `gamepage.download.cancel` | | yes (while it downloads) |
| `gamepage.previous`, `.next`, `.up`, `.down` | | yes |
| `gamepage.copy.select`, `gamepage.media.select` | place | no |
| `gamepage.media.previous`, `gamepage.media.next` | | yes (with media) |

What its code needs: every part and the `hints` placed exactly once, but `gamepage.performance`, which a layout may
leave out (then the page shows no strip) and otherwise places once; `gamepage.buttons` with the ID `buttons`,
`gamepage.performance` `performance`, `gamepage.media` `media` and `gamepage.description` `about`; and
`"start": "buttons"`. The page's own Up and Down between its rows follow the layout's named moves: Scarlett Default's
go from the buttons down to `performance`, then `media`, then `about`, each skipped while it doesn't show (the strip
shows only for a game of the library where game presets are in force). To add the strip to your own game page, place
it as a region with the ID `performance` and name it first in the buttons' `down` and last but one in the others' `up`.

### Media viewer (`media-viewer`, `layouts/media-viewer.json`)

Drawn from the game page's model: the same feeds and actions, of which only `gamepage.media.previous` and
`gamepage.media.next` are Required here.

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `mediaviewer.stage` | the screenshot, or the trailer's player | yes | `gamepage.media.previous`, `gamepage.media.next` |

Smart primitives: `hints`. What its code needs: the stage and the `hints` placed exactly once, and `"start"` naming the
stage's ID, `stage`.

### Loading screen (`launch`, `layouts/launch.json`)

Drawn inside the game page's `gamepage.launch`.

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `launch.stage` | the stage line | no | |
| `launch.progress` | the bar | no | |
| `launch.prompt` | a launcher's prompt relayed, with its buttons | yes | all six actions below |
| `launch.hint` | the line about a launcher's window | no | |

Feeds: `launch.stage`, `launch.progress`, `launch.prompt`, `launch.prompt.button`, `launch.window`. Actions, all
Required (each depends on the launch, not the layout): `launch.cancel`, `launch.prompt.previous`, `launch.prompt.next`,
`launch.prompt.answer`, `launch.window.show`, `launch.window.back`. What its code needs: every part placed exactly
once, and `"start"` naming the prompt's ID, `prompt`.

### Settings (`settings`, `layouts/settings.json`)

The frame below Settings' head. **Coarse for now:** the head ("Settings", the hub's device line, the page's Back,
breadcrumb and LB / RB) stays Settings' own and can't be placed.

| Part | What it is | Takes the cursor | Its own buttons run |
| --- | --- | --- | --- |
| `settings.rail` | the categories in a column (shown in the rail layout only) | yes | `settings.category.previous`, `.next`, `.select` |
| `settings.page` | the rows with the preview beside them | yes | `settings.category.previous`, `.next` |
| `settings.hub` | the categories as tiles (shown in the hub layout only) | yes | `settings.category.select` |

Feeds: `settings.layout`, `settings.categories`, `settings.category`. Actions: `settings.category.previous` and
`settings.category.next` (Required), `settings.category.select` (category ID, not Required). What its code needs: every
part placed exactly once, with the IDs `rail`, `page` and `hub`, and `"start": "rail"`.

### Side panels (`panel`, `layouts/panel.json`)

Settings, ≡ Options, Sort and filter, confirmations and pickers. No feeds, no actions. **Coarse for now:** a panel's
side, width, padding, background and slide are its own, given by whoever opens it; the layout arranges what is inside.

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `panel.title` | the eyebrow and title | no |
| `panel.extra` | extra content above the list (a text box, a code) | no |
| `panel.hints` | the button hints | no |

Smart primitives: `padList`. What a panel's code needs, strictly: the root is one `grid` with no place, padding or
`when`, holding exactly the three parts and the `padList` directly, each placed once, none with children, padding or a
`when`; the `padList` has the ID `list`; `panel.extra` and the `padList` each sit in a row of the grid's `rows`, not the
same one; and `"start": "list"`.

### In-game menu (`game-menu`, `layouts/gamemenu.json`)

**Coarse for now:** only the top bar layout is arranged by the layout; the side rail layout (a setting) is still
arranged by the menu's code. Everything inside the page is built per tab, in code.

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `gamemenu.tabs` | the whole top bar: the band, the pause chip, LB, the tabs' icons, RB, battery and time | no |
| `gamemenu.page` | the tab's contents with the hints along the foot | yes: carries every action below |
| `gamemenu.tileGrid` | named for later: placing it is an error | |

Feeds: `gamemenu.context`, `gamemenu.tabs`, `gamemenu.tab`, `gamemenu.cursor`, `gamemenu.actions`, `gamemenu.tiles`,
`gamemenu.switch-to`, `gamemenu.power-mode`, `gamemenu.game.sections`, `gamemenu.open-now`, `gamemenu.recent`,
`gamemenu.apps`.

| Action | Argument | Required |
| --- | --- | --- |
| `gamemenu.resume`, `gamemenu.home`, `gamemenu.suspend`, `gamemenu.close-game` | | yes (over a game) |
| `gamemenu.close`, `gamemenu.tab.previous`, `gamemenu.tab.next` | | yes |
| `gamemenu.tab.select` | tab | no |
| `gamemenu.select` | place | no |
| `gamemenu.switch-to.select` | game key | no |
| `gamemenu.power.previous`, `gamemenu.power.next` | | no |
| `gamemenu.back-to-scarlett`, `gamemenu.full-menu` | | no |
| `gamemenu.open-now.running.select`, `gamemenu.recent.start` | game or app key | no |

What its code needs: both parts placed exactly once; `gamemenu.page` with the ID `page`; nothing else in the layout
taking the cursor (the menu's cursor moves among the page's own items); and `"start": "page"`.

### Quick access (`quick-access`, `layouts/quickaccess.json`)

The card beside a game or app and over Home, drawn from the in-game menu's model: the same feeds and actions as
`game-menu`. **Coarse for now:** the card's panel (its width, corners, slide and padding) and the dim over Home stay the
card's code, as does everything inside the page.

| Part | What it is | Takes the cursor |
| --- | --- | --- |
| `quickaccess.tabs` | LB, the tabs' icons with their dot, RB | no |
| `quickaccess.page` | the tab's rows | yes: carries every action |
| `quickaccess.fullMenu` | the Full menu row (beside a game or app; an empty place over Home) | no |
| `quickaccess.foot` | the clock and battery beside the hints | no |

Named for later (placing any is an error): `quickaccess.homeDim`, `quickaccess.game.header`,
`quickaccess.game.actions`, `quickaccess.listHeading`, `quickaccess.openNow`, `quickaccess.recent`,
`quickaccess.listRow`, `quickaccess.appsRow`, `quickaccess.appTile`, `quickaccess.rowPicture`,
`quickaccess.listsEmpty`, `quickaccess.tileBoard`, `quickaccess.quickTile`, `quickaccess.sliderTile`,
`quickaccess.powerSliderTile`, `quickaccess.addTile`, `quickaccess.editRow`.

What its code needs: the four parts placed exactly once; `quickaccess.page` with the ID `page`; nothing else taking the
cursor; and `"start": "page"`.

### Surfaces with feeds but no layout drawn

`livingroom` and `tour` are known to the checks (their feeds and actions are in surface-contracts.md, none Required)
and have no parts, but nothing draws a layout for them: they take tokens only.

### Region IDs Scarlett's code reads

| Surface | IDs a layout must keep |
| --- | --- |
| `library` | `main` (cover grid, the start), `search`, `rail` |
| `game-pass`, `store` | `main` (shelves, the start), `search` |
| `friends` | `main` (the list, the start) |
| `game-page` | `buttons` (the start), `media`, `about`; `performance` when it places the Performance strip |
| `media-viewer` | `stage` (the start) |
| `launch` | `prompt` (the start) |
| `settings` | `rail` (the start), `page`, `hub` |
| `panel` | `list` (the start) |
| `game-menu`, `quick-access` | `page` (the start) |
| `home` (Scarlett Default's) | `hero` (a `stack`, not a region) |
| `home` (any other) | an `id` of your choosing on the games' place |

## 6. Templates

A template is a named tree of basic primitives drawn for one item, with visual states. It is defined in `theme.json`'s
`templates` and placed by a `template` node, a `list`'s `itemTemplate` or a drawn `carousel`'s `tile`.

### The template file

```json
{
  "name": "game-list-row",
  "root": { "type": "layer", "children": [
    { "type": "shape", "id": "back", "fill": "#00000000", "stroke": "#00000000", "strokeWidth": 2, "radius": "radiusMedium" },
    { "type": "grid", "margin": [8, 6, 12, 6], "columns": [40, "*"], "columnSpacing": 12, "children": [
      { "type": "image", "column": 0, "field": "art.cover", "width": 40, "height": 54, "radius": "radiusSmall" },
      { "type": "stack", "column": 1, "alignY": "center", "spacing": 2, "children": [
        { "type": "text", "id": "title", "field": "title", "size": "body", "weight": "semiBold", "color": "textSecondary", "wrap": "none" },
        { "type": "text", "id": "state", "field": "subtitle", "size": "label", "color": "textTertiary", "wrap": "none" },
        { "type": "text", "field": "badge", "size": "caption", "weight": "bold", "color": "accent", "when": { "field": "badge" } } ] } ] } ] },
  "states": {
    "selected": { "duration": "durationFast", "set": { "back": { "fill": "surfaceRaised" }, "title": { "color": "text" } } },
    "focused": { "duration": "durationFast", "set": { "title": { "color": "textStrong" }, "state": { "color": "textSecondary" } } }
  }
}
```

| Key | Value |
| --- | --- |
| `name` | required: the same name `theme.json` gives the file under |
| `root` | required: one node, built from basic primitives only (no `button`, no smart primitive, no part) |
| `states` | optional: state name to state |

At most 60 nodes and 12 levels deep. Inside a template, `text` and `image` read their `field` from the template's item,
a `when` may compare a `field`, and a `template` node may leave out `data` to draw another template for the same item.
A template that places itself, directly or through another, is an error.

### States

| State | On while |
| --- | --- |
| `selected` | the item is the one its list's or carousel's `selected` feed picks |
| `focused` | the item is picked and its list or carousel has the cursor; for a `template` node inside a `button`, while the button has it |
| `pressed`, `disabled` | accepted and checked, but nothing turns them on yet |

A state has `duration` (milliseconds or a duration token; left out, at once) and `set`: node `id` to the properties it
changes on that node. A state may change `opacity`, `color`, `size`, `weight`, `text`, `fill`, `stroke`, `strokeWidth`
and `radius`, each only on a node type that has that property. Only `opacity` animates, over the duration; everything
else switches at once. Several states can be on at once: each property follows the last of `selected`, `focused`,
`pressed`, `disabled` that is on and changes it, and with none on goes back to the value the template gave it.

### Built-in templates

Scarlett Default lists `home-tile`, `game-card`, `pad-row`, `panel`, `toast` and `empty-state` as `"builtIn"`: they are
drawn by Scarlett's own controls, not from JSON. A `template` node or a `list` can't draw a built-in template. A theme
may map one of these names to a file of its own; for now no control draws a theme's file in its place, so it can only
be used by the theme's own `template` nodes and lists. `"builtIn"` for any other name is an error.

### Item fields

Every feed of items, or of one item, holds one kind of item, and each kind has its own fields. A template reads them by
name, and is checked against the items of every feed a `list`, a drawn `carousel` or a `template` node draws it for:
a template that reads a field those items don't have is an error at that node, which names the fields they have. So
one template can serve games on Home and in the Library, but not games and friends. No field gives a path, a launch
target or an account ID.

| Kind | Feeds |
| --- | --- |
| Game | `home.games`, `home.quick-resume`, `home.hero` (one), `library.tiles` |
| Store game | `store.front`, `store.games`, `gamepass.front`, `gamepass.games`, `gamepass.search.results` |
| Friend | `friends.people`, `friends.playing`, `friends.online`, `friends.offline`, `friends.selected` (one) |

A game's fields:

| Field | Kind | For a game |
| --- | --- | --- |
| `title` | text | its name |
| `subtitle` | text | the hero's state line: running or suspended, otherwise when it was played last |
| `store` | text | the store, as Home's source pill names it |
| `lastPlayed` | text | "Last played …" or "Not played yet" |
| `playTime` | text | time played, as the hero's pill shows it; empty when nothing is recorded |
| `badge` | text | "Running" or "Suspended" while it is in Quick Resume; empty otherwise |
| `installed` | yes or no | true for every library game; for a Library title, whether it is installed (false for one only owned) |
| `art.cover`, `art.wide`, `art.square`, `art.logo` | art | the cover, landscape, square and logo art |
| `art.icon` | art | an app's own icon, alone on a clear square, as the Library's Apps show it; none for a game |

The Library's tiles are games too: a game's or an app's, a title's (the copy played last; a title only owned in a store
has its name, `installed` false and the store's cover and wide art), an achievements tile's game. The Recent unlocks
and Add tiles have only their `title`.

A store game's fields (a game in the Store's or Game Pass's rows, featured block or search results; a View all tile
isn't one):

| Field | Kind | For a store game |
| --- | --- | --- |
| `title` | text | its name |
| `price` | text | on the Store the cheapest copy's price, as the game page shows it ("Game Pass" when that is the way); on Game Pass the price the catalogue gives, often none |
| `badge` | text | what its shelf tile's badge says: on the Store the price, Installed, Owned or a download's state; on Game Pass Installed, Coming soon, Leaving soon or a download's state |
| `installed` | yes or no | a copy is installed |
| `art.cover`, `art.wide` | art | the store's cover and wide art |

A friend's fields:

| Field | Kind | For a friend |
| --- | --- | --- |
| `name` | text | their name |
| `status` | text | the line under it, as the Friends tab writes it (playing, online, last played, last online) |
| `game` | text | the game they play now, or played last |
| `service` | text | Steam, Epic or Xbox |
| `online` | yes or no | they are online |
| `art.avatar` | art | their picture from the service |

A text field goes in a `text`, an art field in an `image`, and a text or yes-or-no field in a `when`; any other
pairing is an error. Every text is one of Scarlett's own translated strings, or a name as the store or service gives
it. Every kind above is handed to a drawn layout on its own screen (section 4).

## 7. What Scarlett checks

A package is checked in stages: reading each file; the checks of everything it will use (every layout, template and
`theme.json` in its chain); resolving and drawing a screen's layout, with that screen's own needs (section 5); and,
for a layout that isn't Scarlett Default's, the on-screen check once it is laid out (below). A **warning** never stops
anything. An **error** costs only what it is in:

| Where the error is | What it costs |
| --- | --- |
| `manifest.json`; `theme.json` outside its `layouts`, `templates` and token sections (`apiVersion`, `base`, `listCursor`, the file as a whole); the chain of bases (a base that is missing, a circle, too long a chain) | the whole package: it is rejected, so no layout of it is drawn and none of its token values (the accent family included) are applied |
| a layout file, or its entry in `theme.json`'s `layouts` (a file that is missing, say) | that surface: it is drawn from Scarlett Default's layout |
| a template file, or its entry in `theme.json`'s `templates` | every surface whose layout draws that template: each is drawn from Scarlett Default's layout |
| a token value (the wrong kind, a name that isn't a token, a negative number) | that token: it keeps the value of the theme the package builds on, in the end Scarlett Default's |
| resolving or drawing a layout, or a screen's own needs | that surface: it is drawn from Scarlett Default's layout |
| the on-screen check | the frame and Home: drawn from Scarlett Default's layout. Any other screen: the error is logged and the layout stays until the next start |

The same holds for an error in a base package's files. Home drawn from Scarlett Default's layout drops the package's
accent family too (section 2); every other token value still applies.

Every problem is logged once with its file, its JSON path and a sentence saying what to change. And:

- If Scarlett Default's own layout for a screen can't be used, that screen is arranged by a fixed arrangement written
  in code (the same as Scarlett Default's), so Scarlett still works.

### The on-screen check

A layout that isn't Scarlett Default's is measured once, the first time it is laid out: the frame once it has a size,
Home once it is on screen, a tab the first time it is shown or made ready in the background, the game page, the media
viewer and the loading screen the first time they open. Every showing region that carries a Required action must take
room on the screen and lie inside it (half a pixel is allowed). In a spatial variant the cursor must also reach each
such region from `focus.start` and from every place `focus.enter` lands, by the named moves and the spatial rule over
the measured places. The walk uses the spatial rule wherever the variant says `spatial`, also on a screen that moves
by named moves only (the game page, the media viewer, the loading screen, or a tab whose layout draws no region of
your own; "Spatial moves" above), so there a pass doesn't show the cursor gets there: name the moves. It never runs
again, per frame or when a feed changes. Settings, the side panels, the in-game
menu and Quick access aren't measured, as they are drawn again each time they open; the reachability walk of their
named moves stands for it.

### Limits

| Limit | Value |
| --- | --- |
| Nodes in one variant (a list's `trailing` node counts) | 400 |
| Nodes in one template | 60 |
| Depth of the node tree (the root is depth 1) | 12 |
| Size of any file | 512 KiB |
| JSON nesting | 64 levels |
| Packages in a chain of bases | 4 |
| Items a `list` draws | 30 (the rest aren't drawn: logged, not an error) |
| `apiVersion`, `schemaVersion` | 1 |

### Messages by cause

The sentences below are the messages as Scarlett writes them, with the names it fills in shown as `…`.

**Reading files**

| | Message |
| --- | --- |
| error | The file is … bytes; a theme's files may be at most 524,288 bytes. Split it or make it smaller. |
| error | The file can't be read as JSON near line …, or it nests deeper than 64 levels. Fix the JSON and try again. |
| error | "…" appears twice here. Keep one; the later one is used. |
| error | … must be a JSON object, not … (a layout file, a template file, theme.json, manifest.json, a node, `when`, `focus`, `enter`, `variants`, `states`, a state, `set`) |
| error | This must be text, not … / This must be a whole number of at least …, not … |
| error | "…" isn't a path inside the package. Use a relative path with forward slashes and no "..", such as "layouts/home.json". |
| error | The package has no file "…". / "…" is larger than 524,288 bytes, the most a theme's file may be. / "…" can't be read from the package: it leads outside it or is a link. / "…" couldn't be read. |

**The manifest and the chain** (each makes the package unusable)

| | Message |
| --- | --- |
| error | This Scarlett reads manifests with "schemaVersion": 1. |
| error | This package isn't a theme. A theme's manifest has "kind": "theme". |
| error | This Scarlett reads themes written for API version 1. |
| error | The "id" must be a lowercase reverse-DNS name, such as "example.midnight". |
| error | The theme needs a "name" to show in Settings. / The theme needs a "version", such as "1.0.0". |
| error | The manifest doesn't name its theme definition. Add "theme": "theme.json". |
| error | The base theme "…" isn't installed. |
| error | The themes' bases go round in a circle back to "…". Make one of them build on "scarlett.default". |
| error | A theme may build on at most 3 others in a row. Build on "scarlett.default" or a theme closer to it. |
| error | Scarlett Default builds on nothing, so it can't have a "base". |
| error | theme.json names this file as the layout for "…", but it lays out "…". Make the two agree. |
| error | theme.json names this file as the template "…", but it calls itself "…". Make the two agree. |
| warning | "…" isn't a field of a theme's manifest.json, so it is ignored. |

**`theme.json`**

| | Message |
| --- | --- |
| error | theme.json doesn't say which theme API it is written for. Add "apiVersion": 1. / This Scarlett reads theme API version 1, not …. |
| error | "…" isn't one of "glide", "snap": how the cursor travels inside a list that doesn't say. |
| error | "…" isn't a … token. (It is a … token. / Did you mean "…"?) |
| error | A color token's value is "#RRGGBB" or "#AARRGGBB", not …. / A … token's value is a number of zero or more, not …. |
| error | Scarlett has no built-in template named "…". The built-in ones are …; give a file for any other. |
| error | "…" isn't a surface a theme can lay out. The surfaces are …. |
| warning | "…" isn't a token section this version of Scarlett reads, so it is ignored. The sections are …. |
| warning | "…" isn't something this version of Scarlett reads from theme.json, so it is ignored. |

**Layout and template files**

| | Message |
| --- | --- |
| error | The layout doesn't say which surface it lays out. Add "surface", for example "home". |
| error | The layout has no "variants". Add one named "default". / The layout has no "default" variant. Every layout needs one; "tv" is optional and used on a living-room PC. |
| error | The template has no "name". … / The template has no "root" node. … |
| warning | "…" isn't a field of a layout file (of a template file), so it is ignored. |
| warning | This Scarlett doesn't know the variant "…", so it is never used. The variants are "default", "tv". |

**Nodes**

| | Message |
| --- | --- |
| error | The node has no "type", so it and everything under it is left out. |
| error | "…" isn't a node type. (Did you mean "…"?) The types are …. |
| error | A "…" can't hold children. Put them in a "grid", "stack" or "layer" beside it, or in a template it draws. |
| error | A scroll holds one child, and this one has …. Put them in a "stack" inside it. |
| warning | A tab strip drawn as blades has no dot: the open tab's panel shows which tab is open. Leave "dot" out. |
| error | The id "…" is already used at …. Each id must be unique in a variant (a template). |
| error | A variant (a template) may have at most 400 (60) nodes; this one has more. … |
| error | Nodes may nest at most 12 deep; this one is … deep. Flatten the tree. |
| error | This must be … (a feed ID, an action ID, a template name, text, an item field, one of …), not …. |
| error | This can't be negative (…). / This must be a number or a … token, not …. |
| error | This is a list of lengths, such as ["*", "auto"], not …. |
| error | A margin is one value, or a list of two (sides, then top and bottom) or four (left, top, right, bottom). |
| error | "…" isn't one of …. (a word property) |
| warning | A "…" has no property "…", so it is ignored. It knows …. |
| warning | "name" is for a part or a template; a "…" ignores it. |
| warning | Only a "list" has a "trailing" node; a "…" ignores it. |

**Placement**

| | Message |
| --- | --- |
| error | "…" isn't an alignment (a horizontal alignment, a vertical alignment). Use …. |
| error | "align" sets both axes, so it can't be given with "alignX" or "alignY". … |
| error (when drawn) | "row", "column", "rowSpan" and "columnSpan" place a node in a grid, and this node's parent isn't one. Leave them out. |
| error (when drawn) | This must be a number of pixels or a measure token, not …. |
| error (when drawn) | "…" isn't a token. A place, a margin, a spacing or a padding is a number of pixels or a measure token (theme.json's "measures"). |
| error (when drawn) | "…" is a … token, so it can't give a place, a margin, a spacing or a padding. Use a measure token (theme.json's "measures") or a number of pixels. |
| error (when drawn) | The measure token "…" has no value in this theme or any theme it builds on. Give it one in theme.json's "measures", or write the number. |

**Feeds, actions, fields and templates**

| | Message |
| --- | --- |
| error | "…" isn't a feed (an action) of …. (Did you mean "…"?) |
| error | There's no template named "…". Define it in theme.json's "templates". |
| error | A text shows one thing: its own "text", a "feed"'s value, or an item's "field". Keep one. |
| error | "…" gives a list of items (one item), which a text can't show as it is. Show one of its fields with "field", such as "title". |
| error | "…" isn't an item field. The fields are …. |
| error | "…" isn't text, so a text can't show it. Test it in a "when" instead. / Show it with an "image". |
| error | "…" isn't art, so an image can't show it. The art fields are …. |
| error | A field is read from one item, and "…" gives …. Use a feed of one item, such as "home.hero", or draw the items with a "list". |
| error | "…" gives one of the …, which have no "…". The fields of … are …. |
| error | The items of "…" are …, and the template "…" reads …, which … don't have. The fields of … are …. |
| error | "field" reads the item a template is drawn for, and this node isn't in a template. Give it a "feed" of one item too, such as "home.hero". |
| error | A layout can't name a picture's file. Show an item's art with "field", such as "art.cover". |
| error | An image shows an item's art. Name which with "field": …. |
| error | A template is drawn for one item. Name a feed of one item with "data", such as "home.hero". / … and "…" gives …. |
| error | A "template" node needs the "name" of the template it places. |
| error | "…" is drawn by Scarlett's own control, so a template node (a list) can't place it (draw its items with it). Define a template of your own in theme.json's "templates". |
| error | A list draws a feed of items. Name it with "items", such as "home.games". / … and "…" gives …. |
| error | "selected" is the place picked in the list, and "…" gives …. |
| error | A list draws each item with a template. Name it with "itemTemplate". |
| error | A carousel draws a feed of items. Name it with "items". / … and "…" isn't one. The feeds of items on … are …. (… has no feed of items.) |
| error | "selected" is the place picked in the carousel, and "…" gives …. |
| error | A carousel draws each game with a template. Name it with "tile". |
| error | "…" is drawn by Scarlett's own control, so a carousel can't draw its tiles with it. Define a template of your own in theme.json's "templates". |
| error | Only Home's own row grows its picked tile for now. Leave "focusScale" out, or show the pick with the template's "focused" state. |
| error (when drawn) | The template "…" gives its root no "width". A carousel's tiles are all as wide as their template's root says, so it can tell which are in view without building the rest. |
| error | "…" takes …, and a list (a carousel) steps with an action that takes nothing. Bind one that moves the pick itself, or leave "…" out. |
| error | "…" takes …, and a list (a carousel) runs its buttons with nothing (the action acts on what the screen has picked) or with its picked item, one of the … of "…". Bind an action that takes one of those. |
| warning | The list (carousel) has no "selected" feed, so it keeps its own pick and steps it itself: "…" is never run. Bind "selected" to follow the screen's pick, or leave "…" out. |
| error (when drawn) | The template "…" places itself, so it would never end. Take the "template" node out of it. |

**`when`**

| | Message |
| --- | --- |
| error | A "when" compares one thing: give a "feed" or a "field", not both. |
| error | The "when" doesn't name a "feed" to compare, so the node always shows. |
| error | "is" compares with one value: text, a number, true or false. / "not" is true or false, not …. |
| error | A "when" compares an item's field only in a template, which is drawn for an item. Compare a "feed" here. |
| error | "…" is art, which isn't known until it is loaded, so a "when" can't compare it. … |
| error | "…" is one of "row", "strip", "dock", never "…". |
| warning | "…" isn't part of a "when", so it is ignored. … |

**Parts and smart primitives**

| | Message |
| --- | --- |
| error | A part needs a "name", such as "home.hero.buttons". |
| error | "…" isn't a part of …. (Did you mean "…"?) Its parts are …. |
| error | "…" is a part of …, and a part only works on its own surface. Build this region from primitives instead. |
| error | "…" isn't placed by a layout yet: it comes with a step of its own, and Scarlett keeps it where it is until then. Leave it out. |
| error | A "…" isn't available on … yet. For now it is only …'s own; using it anywhere comes later. |
| error | A "…" on … can't take "…" yet. For now it is …'s own and takes only … (none of its properties: it is only placed). |
| error | A "…" on … is …'s own for now, so its "…" can only be "…", not …. |
| error | A template is built from basic primitives, and "…" isn't one. Use …. |
| error (when drawn) | "…" is already placed at …. A part is one element, so it can be placed once. |
| error (when drawn) | This element is already placed elsewhere in the layout; an element can be placed once. |
| error (when drawn) | This surface hands its layout no view model (no item fields), so the "…" can't read its feed (show its item's field). Every screen but Home, the Library, the Store, Game Pass and Friends gives this for a node that reads a feed or a field. |

**Regions, moves and reachability**

| | Message |
| --- | --- |
| error | A "…" takes the cursor, and it is inside …, which takes it already. Place it beside that, not in it. |
| error | A template can't hold a "…" yet: the cursor moves between the layout's regions, not inside an item. Place it in the layout. |
| error | The move … (focus.start, focus.enter.…) names "…", but no node in this variant has that id. |
| error | … names "…", a "…" that doesn't take the cursor. Name a region: a button, a smart primitive like a carousel, or a part that takes the cursor. |
| error | The move's list is empty. … / The move's target doesn't name a node. Add its "id". / A move names a node by its "id" as text, or as { "id": ..., "when": ... }, … |
| error | The Required action "…" isn't on any region the cursor can reach from "…". Bind it on a region the moves lead to. |
| error | The Required action "…" is only on …, which no named move from "…" leads to. Name a move to it from a region the cursor reaches. |
| error | "spatial" is true or false, not …. |
| warning | No named move leads to … from "…", so the cursor can't reach it. Name a move to it from a region the cursor reaches, or let the variant move spatially ("focus": { "spatial": true }). |
| warning | The variant doesn't say where the cursor starts …, so whether its Required actions can be reached is left to the on-screen check. |
| warning | The variant names no moves, so whether its Required actions can be reached is left to the on-screen check. … |
| warning | Only a variant's root says where the cursor starts and lands, so this "focus" is ignored. |
| warning | A template doesn't choose where the cursor starts; the layout that places it does. "focus" is ignored here. |
| warning | "…" isn't a move, so where the cursor lands with it is never used. The moves are "up", "down", "left", "right", "back". |
| warning | "…" isn't part of a move's target (of "focus"), so it is ignored. … |

The reachability walk starts at `focus.start` and at every place `focus.enter` lands (every target of a list counts),
follows every named move (`back` too) to regions, and collects the actions the reached regions carry: a part's own,
those a screen's own control binds, and those a region you build binds with `activate`, `x`, `y`, `menu`, `previous` and
`next` where something runs them (on Home, the Library, the Store, Game Pass and Friends, today). A variant without a
start, or one that isn't spatial and has several regions and no named moves, passes here with a warning and is left to
the on-screen check. A spatial variant is checked here only for what it names (each target a region); what it reaches is
walked on screen.

**On screen** (the on-screen check, above)

| | Message |
| --- | --- |
| error | The region "…" (The "…") carries the Required action "…" but takes no room on the screen, so the player can't see or reach it. Give it a size, or room in its parent. |
| error | … carries the Required action "…" but lies partly outside the screen (… on a screen of …). Move it, or make it smaller. |
| error | … carries the Required action "…", but the cursor can't reach it from "…" by the named moves or the nearest region on screen in any direction. Name a move to it. |

**Choosing a screen's layout**

| | Message |
| --- | --- |
| error | The theme has no layout for …, and neither has any theme it builds on. |
| error | The layout draws the template "…", which has errors, so it can't be used. |
| warning | …'s layout for … can't be used (its errors are logged with it or with the package), so Scarlett Default's is used. |

**States**

| | Message |
| --- | --- |
| error | No node in this template has the id "…". A state changes the template's own nodes, by their "id". |
| warning | This Scarlett doesn't know the state "…", so it never applies. |
| warning | A "…" has no property "…", so the change is ignored. |
| warning | A state doesn't change "…" yet, so the change is ignored. A state changes …. |
| warning | "…" isn't part of a visual state, so it is ignored. A state has "duration" and "set". |

**A screen's own needs** (section 5)

| | Message |
| --- | --- |
| error | The shell's (The Library's, …) layout places "…": without it that piece wouldn't be on the screen. |
| error | The shell's (…) layout places the "…" … times. It is one element, so it can be placed once. |
| error | The shell's layout has a second "tabPanel". The open tab has one panel, so place it once. |
| warning | The tab strip is drawn as blades, but there's no "tabPanel" for the open tab, so the blades cover its edges. Put "shell.content" in a "tabPanel". |
| error | The Library's (Game Pass's, The Store's) code finds its "…" by the id "…". Give it that id. |
| error | The Friends tab's code finds its list by the id "main". / The game page's (Settings') code finds "…" by the id "…". / … code finds its page by the id "page". Give it that id. |
| error | The Library starts on its grid (… on its shelves, its list, its buttons, its stage, its prompt, its categories, its page): its "focus" needs "start": "…". |
| error | Home's layout needs a "stack" with the id "hero" for the hero's lines: Home fits it to the screen. |
| error | Home's layout places its row, the "carousel", exactly once. |
| error | Home's layout has exactly one place for its games: the "carousel" (Home's row) or a "list" on "home.games". |
| error | Home's place for its games needs an "id": the cursor finds the region it is on by its id. |
| error | The in-game menu's (Quick access's) cursor moves among its page's own items, so nothing else in its layout can take the cursor yet. |
| error | A panel is drawn again for every panel that opens, so for now its layout is one "grid", with no place, padding or "when" of its own: the panel itself. |
| error | For now a panel's grid holds its four pieces directly (…), each with no padding or "when" of its own. |
| error | A panel's code finds its list by the id "list". / … gives the extra content's row or the list's the room …, so each needs a row of the grid's "rows". / The extra content and the list each need a row of their own: … |

## 8. A complete small example

A theme that moves the header to the bottom of the screen, puts the footer's hints at the top right, and changes a few
token values. Its `shell.json` and tokens are the tests' list fixture's (`Scarlett.Tests/Fixtures/Themes/scarlett.dev.list-home/`);
the rest is inherited from Scarlett Default.

`manifest.json`:

```json
{
  "schemaVersion": 1,
  "kind": "theme",
  "apiVersion": 1,
  "id": "example.bottom-header",
  "name": "Bottom header",
  "version": "1.0.0",
  "theme": "theme.json"
}
```

`theme.json`:

```json
{
  "apiVersion": 1,
  "base": "scarlett.default",
  "colors": {
    "accent": "#FFB547",
    "accentMuted": "#E09A30",
    "accentDim": "#9A6414",
    "background": "#120E1A",
    "surfaceSunken": "#16111F",
    "surface": "#1E1828",
    "surfaceRaised": "#2C2438"
  },
  "type": { "body": 15, "title": 26 },
  "radii": { "radiusMedium": 14, "radiusLarge": 18 },
  "durations": { "durationFast": 400 },
  "measures": { "focusRingWidth": 4, "list.rowHeight": 60 },
  "layouts": { "shell": "layouts/shell.json" }
}
```

`layouts/shell.json`:

```json
{
  "surface": "shell",
  "variants": {
    "default": {
      "type": "layer",
      "focus": { "start": "content" },
      "children": [
        { "type": "part", "name": "shell.backdrop" },
        { "type": "part", "name": "shell.content", "id": "content", "down": "power" },
        { "type": "layer", "id": "header", "alignY": "bottom", "height": 72, "padding": [40, 0], "children": [
          { "type": "part", "name": "shell.profile", "align": "left" },
          { "type": "tabStrip", "align": "center" },
          { "type": "stack", "id": "status", "orientation": "horizontal", "spacing": 14, "align": "right", "children": [
            { "type": "part", "name": "shell.downloads", "id": "downloads", "right": "settings", "up": "content", "back": "content" },
            { "type": "statusArea", "alignY": "center" },
            { "type": "clock", "alignY": "center", "margin": [0, 0, 6, 0] },
            { "type": "part", "name": "shell.settings", "id": "settings", "left": "downloads", "right": "power", "up": "content", "back": "content" },
            { "type": "part", "name": "shell.power", "id": "power", "left": "settings", "up": "content", "back": "content" } ] } ] },
        { "type": "hints", "align": "topRight", "height": 48, "padding": [40, 0] }
      ]
    }
  }
}
```

What it does:

- The header is a `layer` 72 high at the bottom (`alignY` `bottom`), with 40 pixels of padding at each side: the
  profile at its left, the tab strip in its middle, and at its right a row of Downloads, the battery, the clock and the
  Settings and power buttons. Every part and smart primitive of the frame is placed once, as the shell needs.
- The cursor starts in the content. A move a tab doesn't name goes on from the content, whose only move is Down to
  Power, so Down past the bottom of a tab reaches the header and Up from the top of a tab goes nowhere. On the header,
  Left and Right step between the buttons, and Up and B go back into the showing tab.
- The shell has no Required actions, and the walk from `content` reaches all four regions, so the checks pass with no
  warnings.
- The amber accent family applies at once; the purple-tinted backgrounds, the larger `body` and `title`, the rounder
  corners, the slower `durationFast`, the wider ring and the taller panel rows apply from the next start.
- Home and the other screens are Scarlett Default's, made for a header at the top, so the header covers the bottom of
  their content. A package fixes that by laying out each screen it needs with room at the bottom; the development
  theme does so for Home with its own `layouts/home.json`.

On a living-room PC the same frame could be larger and find its own way along the header. A `tv` variant beside
`default` in the same file does that; the development theme's is the frame above, 96 high with 64 pixels of padding,
`20` between the buttons, and its header buttons naming only `up` and `back`:

```json
"tv": {
  "type": "layer",
  "focus": { "start": "content", "spatial": true },
  "children": [
    { "type": "part", "name": "shell.backdrop" },
    { "type": "part", "name": "shell.content", "id": "content", "down": "power" },
    { "type": "layer", "id": "header", "alignY": "bottom", "height": 96, "padding": [64, 0], "children": [
      { "type": "part", "name": "shell.profile", "align": "left" },
      { "type": "tabStrip", "align": "center" },
      { "type": "stack", "id": "status", "orientation": "horizontal", "spacing": 20, "align": "right", "children": [
        { "type": "part", "name": "shell.downloads", "id": "downloads", "up": "content", "back": "content" },
        { "type": "statusArea", "alignY": "center" },
        { "type": "clock", "alignY": "center", "margin": [0, 0, 6, 0] },
        { "type": "part", "name": "shell.settings", "id": "settings", "up": "content", "back": "content" },
        { "type": "part", "name": "shell.power", "id": "power", "up": "content", "back": "content" } ] } ] },
    { "type": "hints", "align": "topRight", "height": 64, "padding": [64, 0] }
  ]
}
```

Left and Right on the header aren't named, so the spatial rule steps between Downloads, Settings and Power by where
they are on screen. The checks can't walk that from the file, so the variant is measured on screen once it is drawn.
