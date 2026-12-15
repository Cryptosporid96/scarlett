# Design tokens: inventory and proposal

Status: **agreed 2026-12-07: tidy, with the proposed names and component-only spacing**. This is the first step
of phase 1 in [modular-architecture.md](modular-architecture.md). No app code has changed yet.

This inventory covers every hardcoded color, font size, font weight, corner radius and animation timing in the
launcher (`Scarlett/`, including the HUD and the desktop-controls overlay), as of origin/main `5fbc9b8`: 0.2.1 plus everything under **Unreleased** in the changelog, which is the next update. It
groups them into tokens. These names become the first part of the public theme API.

To compare colors by eye, open the swatch sheet at [design/design-tokens.html](../design/design-tokens.html).

## What's in the code today

| Kind | Uses | Distinct values | Tokens |
| --- | --- | --- | --- |
| Colors | 519 | 185 | 29 tokens + 6 palettes + sample art |
| Font sizes | 317 | 27 | 14 type steps |
| Font weights | 183 | 5 | 5 weights |
| Corner radii | 173 | 23 + 11 computed or per-corner | 5 radii, pill, derived focus-ring radius |
| Animations | about 35 transitions, 3 Home row speeds | 14 durations | 4 durations, 3 speeds, 1 scale |
| Margins and padding | about 413 | many | Not tokenized; see [Spacing and geometry](#spacing-and-geometry) |

Colors are defined in eight different ways: `Color.FromArgb`, `ColorHelper.FromArgb`, local helpers named `Brush`,
`C`, `Color`, `Paint` and `Solid` with different argument orders, `Colors.*`, XAML hex values, and two XAML
resources (`Muted`, `GlyphStroke`). Phase 1 replaces all of them with one `Tokens` class.

## Exact or tidy

- **Exact:** every distinct value today becomes its own token. Nothing on screen changes, but the theme API has
  about 180 colors and 27 font sizes, many of them differing by an amount nobody can see.
- **Tidy (chosen 2026-12-07):** near-duplicates merge into one token, as below. The cost is a few small visible
  shifts, all listed in [Merges you might notice](#merges-you-might-notice). Everything else changes by 9 or less
  out of 255 per color channel, or by up to 2 pixels in font size.

Phase 1 is "zero visual change except the listed merges", and the before-and-after screenshots should only
differ in those places.

## Colors

All Scarlett greys have a slight green tint. Opacity is not part of a token: a token is a color, and each use
says how opaque it is. For example, the fades over hero art are all `background` at different opacities.

### Backgrounds and surfaces

| Token | Value | Uses | Merged in (uses) | What it's for |
| --- | --- | --- | --- | --- |
| `background` | `#0D0F0E` | 41 | #080909 (6), #090F0D (3), #060807 (1), #0C0E0D (2), #0A0C0B (1), #1A1B1E (2) | App background behind every screen; also the fades over hero art (same color at different opacity). |
| `backgroundPlain` | `#16181A` | 1 | — | Home backdrop when the game has no hero art. |
| `surfaceSunken` | `#111412` | 5 | — | Settings preview pane; Quick Resume dock and game-menu toast (translucent). |
| `surface` | `#1A1D1B` | 18 | #171A19 (3), #1D211E (4), #1B221D (2), #18211E (1), #161C19 (1), #141917 (2), #141716 (2), #181B1A (1), #181A19 (1) | Side panels, Settings, cards, toasts, the welcome tour card. |
| `surfaceRaised` | `#232625` | 6 | #1D2320 (1), #252A28 (1), #2A2E2B (1) | Dialogs and controls in the in-game menu, Friends detail, the achievement pop-up well. |
| `surfaceFocused` | `#3A3F3B` | 3 | — | Solid fill of a focused row in Settings and the controller editors. |
| `artPlaceholder` | `#2A2E31` | 7 | — | Game tile before its artwork loads. |

### Lines

| Token | Value | Uses | Merged in (uses) | What it's for |
| --- | --- | --- | --- | --- |
| `divider` | `#2C312D` | 1 | — | Settings dividers. |
| `border` | `#4A524D` | 3 | #5A665F (2) | Card outlines (Friends, welcome tour). |

### Text

| Token | Value | Uses | Merged in (uses) | What it's for |
| --- | --- | --- | --- | --- |
| `text` | `#FFFFFF` | 60 | — | Primary text and icons (opaque white). |
| `textStrong` | `#E6E6E6` | 6 | #E7E7E7 (2), #E4E4E4 (1), #EDEDED (1), #F5F7F5 (1) | Text on artwork and cards. |
| `textBody` | `#DCDCDC` | 5 | #DEE5DF (1), #D4D9D6 (3) | Long text: descriptions, tour body, game menu status. |
| `textSecondary` | `#C9CFCB` | 21 | #C4CAC6 (9), #C0C9C3 (1), #C3CCC6 (2), #CCD3CE (2), #C4D1C9 (1), #B6BDB9 (1) | Secondary text (the existing Muted resource). |
| `textTertiary` | `#A3ABA6` | 18 | #A9B7AE (5), #9AA39D (3), #A4ACA7 (1) | Hints, button glyph labels, section labels. |
| `textDim` | `#8F9892` | 1 | — | Section headings in the in-game menu, steppers, Coming soon. |
| `textOnLight` | `#111111` | 9 | #0E1210 (2), #151B17 (2), #101412 (2) | Text on light buttons and selected rows (the Play button uses background). |
| `textOnAccent` | `#0B1A0C` | 6 | #0C1B0F (1), #0B1A0E (1) | Text and icons on accent fills. |

### Overlays

| Token | Value | Uses | Merged in (uses) | What it's for |
| --- | --- | --- | --- | --- |
| `overlayLight` | `#FFFFFF at partial opacity` | 99 | #DEF5E7 (2), #CBE0D5 (1) | White at low opacity: control fills, hover and focus fills, hairlines, progress tracks. |
| `shade` | `#000000 at partial opacity` | 31 | — | Black at partial opacity: modal scrim, badges and pills on art, art gradients. |
| `black` | `#000000` | 5 | — | Opaque black: sleep veil, media viewer, shadows. |

### Accent and states

| Token | Value | Uses | Merged in (uses) | What it's for |
| --- | --- | --- | --- | --- |
| `accent` | `#84E08C` | 37 | — | Scarlett green: running state, selection, toggles, progress, update dot. |
| `accentMuted` | `#73BD83` | 1 | — | Accent on a value that is not focused. |
| `xboxGreen` | `#107C10` | 2 | — | Play button focus ring in the Home hero; Game Pass actions. |
| `buttonPrimary` | `#F2F2F2` | 5 | — | Play button fill. |
| `selection` | `#ECEEED` | 5 | #E6E9E7 (2), #F2F4F3 (1) | Light fill of a selected tab, menu option, segment or switch knob. |
| `danger` | `#EF4444` | 4 | — | Close game, force close. |
| `dangerText` | `#F08A7E` | 1 | — | Failure message text (performance control switch). |
| `warning` | `#F59E0B` | 1 | — | Warnings in the in-game menu. |
| `callout` (was `highlight`) | `#FACC15` | 4 | — | Sale and achievement chips. |

### Palettes

These are sets of colors rather than single roles. A theme can replace a whole set.

| Palette | Colors | What it's for |
| --- | --- | --- |
| `source` (Store colors) | `#66C0F4`, `#3CB043`, `#B388FF`, `#E5E5E5` | Steam, Xbox, GOG, Epic labels on the game page. Other stores use textTertiary. |
| `avatars` (Friend avatars) | `#6F5BD6`, `#3E8E5E`, `#B0563E`, `#2F6F8F`, `#8F6A2F`, `#7A3E6E` | Initials background for friends without a picture. |
| `hud` (Performance HUD) | `#60A5FA`, `#F472B6`, `#FB923C`, `#C084FC`, `#94A3B8` | HUD metric colors (also uses accent green, highlight yellow, white at B0 and black at 96). |
| `sleep` (Sleep screen) | `#DDE4DF`, `#D5DBD7`, `#B4BDB7`, `#9AA49E`, `#869089`, `#8A948D`, `#747F78`, `#6B756E`, `#555F58`, `#4E9F5A`, `#3C9A4A` | Deliberately dim palette for the sleep and download screen. |
| `illustration` (Controller drawings) | `#0A0D0B`, `#1A201D`, `#323D38`, `#E6EBE8`, `#B8C4BD`, `#6F7B75`, `#121714`, `#8A948E` | Line drawings of controllers and devices. |
| `onboarding` (Onboarding) | `#111414`, `#171D1A`, `#25312A` | Onboarding background gradient. |
| `sample` (Not tokens) | `#385342`, `#3A5A48`, `#3A3C6D`, `#6F3F35`, `#463A64`, `#749082` | Made-up game art in the Settings and onboarding previews: sample data, not theme colors. |

#### Opacity steps for `overlayLight` and `shade`

These are the opacity levels controls use. Gradient stops over artwork keep their own opacity values, which move
into layouts in phase 4.

| Step | `overlayLight` (white) | Today | `shade` (black) | Today |
| --- | --- | --- | --- | --- |
| subtle | `14` | 0F, 10, 12, 14, 16 | | |
| hairline | `1A` | 1A | | |
| fill | `24` | 1F, 22, 24, 26 | | |
| strong | `33` | 30, 33, 38 | | |
| stronger | `40` | 40, 46 | | |
| focus dim | `60` | 50, 55, 59, 60, 66, 70 | | |
| half | `80` | 80, 90, 99 | | |
| pill | | | `8C` | 59, 73, 8C, 96 |
| scrim | | | `99` | 99 |
| badge | | | `D9` | CC, D9, DC, E0, E6 |
| text | `B0` | B0, B3, CC | | |
| glyph outline | `E6` | E0, E1, E6 | | |

### Merges you might notice

These are the merges where a color channel moves by 12 or more out of 255.

| Where | Today | Becomes | Difference |
| --- | --- | --- | --- |
| Onboarding cards and outlines | green-tinted white `#DEF5E7` at 24 and 47 | `overlayLight` (pure white) at the same opacity | Loses a faint green tint |
| Settings preview outline | `#CBE0D5` at 64 | `overlayLight` | Loses a faint green tint |
| In-game menu muted text (`MenuMuted`) | `#B6BDB9` | `textSecondary` `#C9CFCB` | Slightly brighter |
| Welcome tour and control-switch window borders | `#5A665F` | `border` `#4A524D` | Slightly darker |
| Onboarding white text | `#F5F7F5` | `textStrong` `#E6E6E6` | Slightly less bright |
| Window background (shows before the launcher draws) | `#1A1B1E` (blue-grey) | `background` `#0D0F0E` | Startup flash matches the launcher |
| Welcome tour, achievement pop-up and control-switch labels | `#A9B7AE` | `textTertiary` `#A3ABA6` | Slightly less green |

### Colors that stay out of themes

- **Store colors** (`source`): Steam, Xbox, GOG and Epic brand colors stay fixed so a store is always
  recognizable.
- **Sample art** in the Settings and onboarding previews: made-up game artwork, which is data, not theme colors.
  It moves next to the preview's sample games.
- **`Colors.Transparent`** (48 uses) stays as it is. It means "no color".
- **Controller and device drawings** use `illustration`, which themes can change as a set but which isn't part of
  the core palette.

## One look with Windows (2026-12-08)

Scarlett, Game Bar and the Xbox full screen experience should read as one interface. The color values above were
Scarlett's own: greys with a green tint, and four different greens. They now follow Windows' dark theme, taken from
WinUI's theme resources (`Microsoft.UI/Themes/generic.xaml` in Windows App SDK 1.8), which Game Bar and the Xbox app are
built on. These are first values: they get checked against screenshots of the full screen experience and Game Bar on
the Ally, and tuned where those differ.

The colors moved to `Scarlett/Theming/Palette.cs`, which uses only `Windows.UI` types and C# 8, so the Command Center
widget compiles the same file. `scripts/check-tokens.py` checks the widget's colors too.

| Token | Was | Now | From Windows |
| --- | --- | --- | --- |
| `background` | `#0D0F0E` | `#0A0A0A` | SolidBackgroundFillColorBaseAlt |
| `backgroundPlain` | `#16181A` | `#1C1C1C` | SolidBackgroundFillColorSecondary |
| `surfaceSunken` | `#111412` | `#131313` | same brightness, neutral |
| `surface` | `#1A1D1B` | `#1C1C1C` | SolidBackgroundFillColorSecondary |
| `surfaceRaised` | `#232625` | `#282828` | SolidBackgroundFillColorTertiary |
| `surfaceFocused` | `#3A3F3B` | `#3A3A3A` | LayerFillColorDefault's color |
| `artPlaceholder` | `#2A2E31` | `#2C2C2C` | SolidBackgroundFillColorQuarternary |
| `divider` | `#2C312D` | `#2E2E2E` | DividerStrokeColorDefault (white at 0x15) over surface |
| `border` | `#4A524D` | `#4A4A4A` | neutral |
| `textSecondary` | `#C9CFCB` | `#C5C5C5` | TextFillColorSecondary (white at 0xC5) |
| `textTertiary` | `#A3ABA6` | `#A9A9A9` | same brightness, neutral |
| `textDim` | `#8F9892` | `#969696` | near TextFillColorTertiary |
| `textOnAccent` | `#0B1A0C` | `#000000` | TextOnAccentFillColorPrimary |
| `selection` | `#ECEEED` | `#EDEDED` | neutral |
| `accent` | `#84E08C` | Windows accent, Light 2 shade | AccentFillColorDefault (SystemAccentColorLight2) |
| `accentMuted` | `#73BD83` | Windows accent, Light 1 shade | SystemAccentColorLight1 |
| `accentDim` (new) | sleep `#3C9A4A` | Windows accent, Dark 1 shade | SystemAccentColorDark1 |
| `danger` | `#EF4444` | `#C42B1C` | the title bar close button's red |
| `dangerText` | `#F08A7E` | `#FF99A4` | SystemFillColorCritical |
| `warning` | `#F59E0B` | `#FCE100` | SystemFillColorCaution |

- **Accent.** The accent is the color the user picked in Windows (Settings → Personalization → Colors), read once when
  Scarlett starts, like Game Bar does. If Windows can't give it, Scarlett's old greens are the fallback. The Play
  button's focus ring in the Home hero uses it too (it was Xbox green). Xbox green stays only for Game Pass actions,
  as a brand color like the store colors.
- **Separate palettes folded in.** The sleep screen's greys and the controller drawings are neutral greys of the same
  brightness, and the sleep screen's two greens are `accentMuted` and `accentDim`. The onboarding gradient is neutral,
  with a trace of `accentDim` at the bottom.
- **Kept apart on purpose.** Store colors, friend avatar colors and the HUD's graph colors: each tells things apart.
  `callout` (sale and achievement chips, named `highlight` before 2026-12-08) stays as it is for now.
- **Command Center widget.** Its 14 brushes and the page's colors come from the palette. A theme's values reach it
  through `state.json` (layout-renderer.md, "Token values"); the player's accent and highlight still go as choice IDs.
- **GDI+ font.** The HUD, the desktop-controls overlay and the cartridge art use Segoe UI Variable, like WinUI text,
  with Segoe UI where it isn't installed.
- **Waiting for the Ally screenshots.** Corner radii and focus rings (Windows uses 4 px on controls and 8 px on panels,
  and a white outer ring with a dark inner one), and translucent panels, where Game Bar and Windows use acrylic. These
  depend on how the full screen experience itself looks, so they come after the comparison.

## Typography

| Token | Size | Today (uses) |
| --- | --- | --- |
| `caption` | 11 | 10 (6), 11 (13) |
| `label` | 12 | 12 (29), 12.5 (8) |
| `bodySmall` | 13 | 13 (51), 13.5 (3) |
| `body` | 14 | 14 (47), 14.5 (1) |
| `bodyLarge` | 15 | 15 (46), 15.5 (2) |
| `subtitle` | 16 | 16 (36), 17 (5) |
| `titleSmall` | 18 | 18 (18), 19 (5), 20 (7) |
| `title` | 22 | 21 (1), 22 (10), 23 (3) |
| `titleLarge` | 24 | 24 (10), 25 (1), 26 (2) |
| `headline` | 30 | 30 (4), 31 (1, Settings preview), 32 (1) |
| `spotlight` | 40 | 38, 40, 42: the compact Home hero and the in-game menu's game title |
| `display` | 34 | 34 (2), 36 (1, store feature card) |
| `hero` | 48 | 48 (3): Home hero title, Xbox sign-in code, resume title |
| `heroLarge` | 56 | 56 (1): game page title |

The two 120-pixel icons in onboarding are illustration sizes and stay local. The largest changes are 2 pixels:
20 → 18, 21 and 23 → 22, 26 → 24, 32 → 30, 36 → 34, and 38 and 42 → 40. Half sizes move by half a pixel.

Other type tokens:

- **Weights:** `regular`, `medium`, `semiBold`, `bold` and `display` (ExtraBold, used on large titles). Uses
  today: SemiBold 101, Bold 55, Normal 14, ExtraBold 7, Medium 6.
- **`overlineSpacing`:** letter spacing for the small uppercase section labels, 80. Today it's 60, 80, 90, 100
  or 200.
- **`fontFamily`:** Segoe UI Variable, the WinUI default. A theme can supply its own font file.
- **`iconFont`:** Segoe Fluent Icons. Themes can't replace it in the first release, because every icon is chosen
  by its code point in that font. Replacing icons needs an icon map, which is later work.
- **GDI+ surfaces:** the HUD (Segoe UI 9.5, 12.5 and 26), the desktop-controls overlay (11, 12, 13.5, 14 and 18)
  and generated cartridge art draw with GDI+. They get a font-family token and keep their own sizes.

## Shape

| Token | Value | Today (uses) |
| --- | --- | --- |
| `radiusSmall` | 6 | 6 (8), 7 (11): badges, key caps, small thumbnails |
| `radiusMedium` | 8 | 8 (25), 9 (4): game tiles, list rows, Home buttons |
| `radiusLarge` | 10 | 10 (24): game page buttons, cards, Settings |
| `radiusXL` | 12 | 12 (20), 14 (7): toasts, prompt cards, in-game menu cards |
| `radiusXXL` | 16 | 16 (10): welcome tour, in-game menu panels |
| `radiusPill` | half the height | 1, 1.5, 2, 3, 3.5, 4, 13, 15, 17, 18, 20, 22, 39 and the computed `height / 2`, `size / 2` and `badgeSize / 2`: progress bars, dots, chips, search box, round buttons, avatars |
| `focusRingRadius` | element radius + ring gap | 11 (5): the focus ring around a tile, derived instead of set separately. `RingAround(radius)` gives the same for other radii (13 and 15 around store cards) |

Three places round only some corners (`0,0,0,4`, `0,0,0,6` and `0,0,9,9`, the bottom corners of a card footer
and two corner brackets). They use the same tokens on those corners. Helpers that take a `radius` argument get a
token from their caller. I'll confirm each pill case during the replacement, because a few may be fixed radii
that only happen to equal half the height. The controller drawing's `height * 0.18` stays local.

Focus ring tokens: `focusRing` (color, white today), `focusRingWidth` 2 on rows and buttons,
`focusRingWidthLarge` 3 on tiles, the game page and the cartridge ring, and `focusFill` (white at `26` behind a
focused list row).

## Motion

| Token | Value | Today |
| --- | --- | --- |
| `durationQuick` | 90 ms | Slider thumb (90) |
| `durationFast` | 150 ms | Trigger meter scale, in-game menu controls, onboarding (140); in-game menu fades (150); list highlight, menu details, card scale (160) |
| `durationNormal` | 220 ms | Tab fade and translations (180); menu fade, cover ring, control switch (200); panels, sidebar slide, lighting (220); achievement pop-up close (240); fades (250, 260) |
| `durationSlow` | 350 ms | Ambient backdrop (300), achievement pop-up open (320), trigger meter fade (350), hero art crossfade (400) |
| `tileSpeed` | 13 | Home row tile growth (exponential ease, per second) |
| `ringSpeed` | 18 | Focus ring glide on Home and in grids |
| `scrollSpeed` | 11 | Home row scroll |
| `marqueeDelay` | 1000 ms | Words that don't fit on a focused row or tile: the wait before they scroll |
| `marqueeHold` | 1500 ms | The same words: the hold at their end before they jump back |
| `marqueeSpeed` | 40 px/s | The same words: how fast they scroll |
| `motionScale` | 1.0 | The theme's factor: multiplies every duration and divides every speed; 0 is no motion. |

`Motion.Scale` is what motion plays with: the theme's `motionScale`, or 0 while Windows' Settings → Accessibility →
Visual effects → Animation effects is off, whatever the theme sets. Scarlett reads that setting at start and follows
it while it runs. At 0 every animation is instant, and words that would scroll on a focused row wrap instead.
`marqueeDelay` and `marqueeHold` are durations (theme.json's `durations`), scaled like the others; `marqueeSpeed` is
in pixels per second (`measures`), divided like the other speeds.

Three choreographed sequences keep their own timings, scaled by `Motion.Scale`. Rounding them would break the
relationship between their steps:
- the in-game menu tab indicator (lead 260, trail 300 after 55)
- the sleep screen (450, 1400, 1600)
- the resume transition (1100)

Timers that aren't motion stay where they are: controller repeat, polling and timeouts.

## Effects and sounds

- **Effects:** `menuBlur` (blur radius 3 behind the in-game menu, 1 on a recorded frame), `heroFrost` (0.5, on the Home hero art), and `cardGlow`
  (resting 0.5, focused 1). `homeRow.glow` is a multiplier for the Home row's art-coloured tile glow; it defaults
  to 1 and can be set to 0 by a theme that wants it disabled.
- **Sounds:** `UiSound` plays Windows' own control sounds (`ElementSoundKind`), so there are no sound files to
  replace today. The tokens are one per sound kind (`focus`, `invoke`, `show`, `hide`, `moveNext`,
  `movePrevious`, `goBack`), defaulting to the Windows sounds. Playing theme-supplied files needs a small
  playback path, which belongs with theme packages in phase 5.

## Spacing and geometry

About 413 margins and paddings are spread through the code. They aren't tokenized one by one. In phase 4 they
move into layout and template files, which is where a theme changes them. Phase 1 tokenizes only the
measurements of shared components, because the smart primitives in phase 4 expose these as parameters:

| Component | Measurements |
| --- | --- |
| Home row | `FocusH` 210, `WideTileH` 126, `TileSquare` 150, `PortraitTileH` 180, `TileGap` 14, `RowLeft` 64, `RingPad` 6, `CartridgeLift` 2; Quick Resume `GroupGap` 44 |
| Shelves | `TileW` 230, `TileH` 129, `CoverW` 158, `CoverH` 237, `TileGap` 7, `Bleed` 32, glow 14 and 40 |
| Cover grid | `CardInsets` 12, `SideBleed` 28, `TopBleed` 12 |
| List rows (`PadList`) | `RowHeight` 52, `HeaderHeight` 44, `IndentWidth` 30, `IconSize` 32 (a program's own icon; not a theme token) |
| Settings rail and hub | rail rows 52, 50, 36 to 54; hub `CompactRow` 150 |
| Library rail | `RailRow` 42, `RailGap` 6, `RailHeader` 34 |
| In-game menu | `MenuPad` 40, `RailWidth` 84, top bar 76, footer 60, sidebar 400 to 520, quick tiles 64 and 104 (Command Center's Wide Power tile 140, a Wide slider's thumb 14 on a bar 6), board columns 340 to 520 with gaps 20 and 16, card padding 16 × 14 |
| Achievement pop-up | edge 28, side 24, and its four layout sizes |
| Key picker | key size 58, gap 6 |
| Panel hints | `Hint.ChipPadding` 8: the room around a clickable hint (a panel's B hint) for its click and hover, as `ChipInset` (8 × 4) and the matching negative `ChipOutset`, so the hint row doesn't move |

Fixed drawing sizes stay local: controller drawings, the Settings preview at 540 × 304, the sleep screen's
column, orb and sky, and the controller map picture.

## How phase 1 continues

1. Cut `design-tokens` in `.worktrees` from origin/main.
2. Add `Scarlett/Theming/Tokens.cs` with these tokens and Scarlett Default's values, plus cached brushes.
3. Add `scripts/check-tokens.py`, which fails on any color, font size or radius literal outside `Theming/`, with a
   short allowlist for the controller drawings, sample art and `Transparent`.
4. Replace literals file by file. The files split cleanly between parallel subagents.
5. Compare DevPreview screenshots before and after in the VM. Only the merges listed above should differ.

## Decisions

1. Exact or tidy: tidy, with all the listed merges (2026-12-07).
2. Token names: as proposed. Rename before phase 5, when the API goes public, if any read wrong in use.
3. Spacing: component measurements only in phase 1. Margins and padding move into layouts in phase 4.
