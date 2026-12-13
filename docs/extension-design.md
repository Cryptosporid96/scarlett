# Custom plugins and themes for Scarlett

Themes can reskin Scarlett from the navigation and page layouts down to the typography, controls, motion, and sounds. Official and imported themes use the same public theme API. Ship the official themes with Scarlett and make them available offline on first launch. Plugins start with **Library collections**, which lets a plugin pick games from the user's installed library. Manage both under **Settings → Extensions**. Scarlett owns application state, controller input, and actions such as launching games. Plugins run in isolated workers when their collections open.

## Settings and controller flow

- **Themes.** Choose an official theme or import a `.scarlett-theme` from the same picker. Preview the actual shell, pages, and controller navigation using sample data and inert demo actions. Apply with a timed **Keep theme** prompt rendered by Scarlett. Esc, B, or a timeout restores the previous theme. **Scarlett Default** is always available. Keep the saved `HomeTileStyle` IDs for built-in presets and let a theme expose its own presets through the same **Tile style** picker.
- **Plugins.** Import a `.scarlett-plugin` and show its name, version and requested access. A new plugin is disabled. Enabling it requires approval of **Read visible installed games**. The user can disable, update, roll back, or remove it from the same page.
- **Library collections.** Open **Library → Collections** and choose an enabled plugin. Use the existing cover grid, Library search and sort, and game details and launch actions. Keep the focused game when it still appears after a refresh. On disable or removal, return an open collection to the Collections list. Show distinct loading, empty and failed states in the host UI.

Add the same Extensions category to both Settings layouts. Use existing `PadRow`, `PadPanel` and `SettingsView` controls with the usual confirm and back actions and equivalent touch and mouse controls. Localize host labels and messages through existing Scarlett resources. Treat package names and descriptions as plain text.

## Package format and lifecycle

A package is a ZIP with `manifest.json` at its root. The extension determines which manifest kind is accepted. `id` is a lowercase reverse-DNS identifier, `version` is a semantic version, `schemaVersion` versions the manifest, and `apiVersion` versions the theme contract or plugin protocol independently. `kind` and `id` together identify an installation. The name and ID are supplied by the author. Scarlett displays the publisher as unverified for local imports.

The theme manifest points to the theme definition inside the archive. `theme.json` defines defaults and references the screen layouts, component templates, and assets that the theme provides.

```json
{
  "schemaVersion": 1,
  "kind": "theme",
  "apiVersion": 1,
  "id": "example.midnight",
  "name": "Midnight",
  "version": "1.0.0",
  "theme": "theme.json"
}
```

The plugin manifest declares its access and executable for each supported architecture.

```json
{
  "schemaVersion": 1,
  "kind": "plugin",
  "apiVersion": 1,
  "id": "example.backlog-sampler",
  "name": "Backlog Sampler",
  "version": "1.0.0",
  "capabilities": ["library.readInstalled"],
  "entryPoints": { "win-x64": "win-x64/BacklogSampler.exe" }
}
```

1. **Validate.** Stage imports under `ApplicationData.Current.LocalFolder/Extensions/`. Allow only regular files and directories below the staging root. Reject traversal, rooted or ambiguous Windows paths, links, duplicate paths under Windows case rules, invalid manifests, and unsupported versions. Bound archive bytes, extracted bytes, file count and JSON depth during reads. Check that the selected entry point exists and matches the current process architecture. Show unsupported architectures before enablement.
2. **Install.** Publish a finalized payload directory and atomically replace a small extension index that points to it. Keep the prior validated version for rollback. Serialize changes in one service, and ignore abandoned staging directories on restart. Keep this index separate from `scarlett-settings.json` so package activation, grants and theme selection have one commit point. An empty index means the default theme and no plugins.
3. **Update.** Import manually by package ID. Ask before replacing an installed version and verify all compatibility constraints before touching the current selection. Require explicit approval for each new executable payload, including updates with identical capabilities. Bind that approval to the imported payload's content hash, check the hash before execution, and invalidate cached results when the active payload changes. Rollback uses the prior payload and its recorded approval.
4. **Recover.** A missing or unreadable active theme falls back to **Scarlett Default**. Keep the previous selection committed until the user confirms a new theme. If normal startup ends before the theme renders an interactive shell, retry with the previous theme or **Scarlett Default**. A bad plugin launch, timeout or protocol violation stops that worker and marks the collection unavailable until the user retries or rolls back. Route **Restart with extensions disabled** and `--safe-mode` through `Program.Main` and the existing restart and single-instance path. Safe mode uses the compiled recovery UI and offers **Reset theme** directly.

## What theme authors can replace

| Area | Theme API |
| --- | --- |
| App shell | Place the navigation on any edge, reorder its destinations, and define the header, status area, controller hints, backgrounds, and transitions. |
| Screens | Compose Home, Library, game details, Store, Game Pass, Friends, Settings, and onboarding from supported layout primitives and data-bound sections. A theme can move, resize, group, or omit optional sections and offer different layouts for handheld and TV. |
| Components | Redesign game cards, menus, filters, settings rows, ordinary dialogs, loading and empty states, toasts, and other shared controls. Define visual states for focus, selection, press, and disabled controls. |
| Media and style | Supply artwork frames and placeholders, wallpapers, icons, fonts, gradients, spacing, shapes, motion recipes, and UI sound cues. Themes can control how live game artwork is cropped, layered, and displayed. Windows contrast, reduced-motion, and Scarlett's sound preferences take precedence where applicable. |
| In-game surfaces | Theme the launcher-owned game menu and performance HUD. Support the separate Game Bar Command Center widget through a compatible subset for its own window size and rendering stack. |

A theme may override one component, redesign the entire shell, or replace every supported screen. Missing surfaces and styles inherit **Scarlett Default**. Scarlett supplies protected confirmation content, consent, and theme recovery through its own UI, and Windows supplies Game Bar chrome and system dialogs. The standalone installer runs before any theme is selected.

## Theme API and renderer

Use a versioned declarative format. A theme describes layout with grids, stacks, layers, scroll containers, and virtualized lists. It can build custom templates from text, shapes, actions, and images. Stable bindings such as `home.recentGames`, `game.title`, and `game.coverArt` supply read-only view data from typed Scarlett models. Stable actions such as `game.open` and `game.launch` enter existing command handlers. The renderer binds each list item's action to its host-supplied game identity. A theme cannot supply a launch target. Package files contain typed layout data and local assets. Executable code belongs to the plugin API.

For example, a Home layout can replace the horizontal carousel with a vertical list and a details pane. The app shell can independently define a left navigation rail. Component templates such as `game-list-row` live in the same package and can be reused across pages.

```json
{
  "surface": "home",
  "root": {
    "type": "grid",
    "columns": ["2*", "3*"],
    "children": [
      {
        "type": "list",
        "id": "recent-games",
        "column": 0,
        "items": "home.recentGames",
        "itemTemplate": "game-list-row",
        "activate": "game.open"
      },
      {
        "type": "template",
        "column": 1,
        "name": "game-details-pane",
        "data": "home.focusedGame"
      }
    ]
  }
}
```

Build the contract around stable surface, action, field, and component IDs. Each surface declares what data and actions it exposes and which controls are required for an accessible route through the app. Resolve references and validate required components, focus targets, default fallbacks, and size variants before activation. Add optional fields and components compatibly within an API version. A new required contract needs a new API version and an explicit compatibility check before activation. Bound layout depth, node count, asset dimensions and decode budgets, font and sound sizes, and motion duration. Build views on demand and virtualize large collections. Load package assets by validated relative path. Keep the theme API independent of internal XAML names, property paths, and CLR types.

The renderer creates a new surface tree for the chosen variant and swaps it on the UI dispatcher after validation. Preserve route, selection, focus by logical ID, and scroll when the new view has matching items. Use spatial navigation from the actual layout, with optional directional overrides from the theme. Verify that Settings, Back, and core actions can be reached with a controller. Use semantic roles and accessible names from the view model. The host can supply a focus indicator and system contrast colors when needed. [Microsoft guidance on controller focus](https://learn.microsoft.com/en-us/windows/apps/develop/input/gamepad-and-remote-interactions) and [Windows contrast themes](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/high-contrast-themes).

## Official themes and authoring

Keep official theme sources in the repository with the same `manifest.json`, layout files, templates, and assets a community author would package. Build and validate them with the same CLI and schema used for imports. Bundle their outputs as read-only Scarlett MSIX content. Discover them from an app-owned catalog in the same picker, alongside imports from `LocalState`. The official badge comes from that catalog. Reserve `scarlett.*` IDs and reject an external package claiming one so it cannot impersonate or replace a bundled theme.

Select **Scarlett Default** on a fresh install and preserve the selected theme ID across upgrades. Official themes update with Scarlett and have the same capabilities as imported themes. Use the same renderer for both. Ship official themes that demonstrate both token-based restyling and layouts that rearrange navigation, Home, the Library, game details, and Settings. Use them as reference packages and let authors export a copy under a new ID to get started. Keep the compiled recovery UI small and independent of the theme renderer.

Publish the schemas, available data and action IDs, and a local validator that reports errors by file and field. Add a development reload that validates the theme before applying it using the same renderer and preview path. Package sample themes with source so authors can see how layouts, templates, and assets fit together.

## Plugin host and Library contract

Start a worker when its collection opens. Run it in a per-plugin Windows AppContainer, preferably a Less Privileged AppContainer, with access to its read-only payload and private host IPC. The initial capability grants no network or data-directory access. Apply a job object for process lifetime and resource limits, restrict child processes, and close the worker on completion, failure, disable, or app exit. Make successful isolation and IPC from the signed MSIX on supported Windows builds a release requirement. If containment fails, keep executable plugins disabled. [Microsoft AppContainer documentation](https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer)

Use private inherited pipes with an explicit handle list and bounded, length-prefixed UTF-8 JSON messages. A v1 handshake confirms `apiVersion` before Scarlett sends library data. The initial `collectLibrary` call receives a snapshot of visible installed games projected from `LibraryService`. Each row contains an opaque request-scoped ID, display title, source and a `played` boolean. Scarlett sends only the fields needed for collection rules. The reply returns `gameIds` from that request. The sample **Backlog Sampler** selects a subset of unplayed games.

```json
{
  "id": 1,
  "method": "collectLibrary",
  "params": {
    "games": [{ "id": "g1", "title": "Trailbound", "source": "steam", "played": false }]
  }
}
```

```json
{ "id": 1, "result": { "gameIds": ["g1"] } }
```

Scarlett resolves returned IDs to its own game keys, deduplicates entries, and rechecks visibility and installation before rendering. It uses `LibraryCatalog` grouping and normal sort on the result. A game with multiple store copies appears once. The broker bounds request and response bytes, result count and elapsed time. It discards stale results after a library refresh or plugin change, cancels work when the collection closes, and keeps game titles and IPC payloads out of diagnostics. Remote calls, launcher commands, file paths, account credentials, and power and Quick Resume controls are outside the v1 contract.

## Scarlett integration points

| Area | Integration |
| --- | --- |
| Startup and shutdown | Use `Program.Main` for safe mode, resolve the selected theme before showing the shell in `App`, and dispose plugin work through the existing app-exit path. Load surface files and assets as needed. |
| Settings | Add the Extensions category in `ShellPage.Settings.cs`. Route preview through the actual theme renderer with demo data. Map `HomeTheme` and `ScarlettSettingsData.HomeTileStyle` to the corresponding stock tile presets. |
| Launcher rendering | Extract surface view models and command handlers from `ShellPage.xaml.cs` and its partials. Reuse existing controls where they fit the public components. Move layout and presentation choices out of `ShellPage.xaml`, including focus rules tied to the current Home row and tabs. Adapt `OnboardingPage` to its own theme surface. |
| In-game rendering | Map `ShellPage.GameMenu.cs` to its themed surface and give `OverlayService` a drawing adapter for the HUD subset. Send only validated Command Center theme descriptors and referenced assets through a dedicated subfolder of the existing same-publisher cache via `CommandCenterBridge`. The UWP widget validates and renders that subset locally. |
| Collections | Add the Collections section in `Scarlett/Surfaces/Library/` (`LibraryViewModel` lists it, `LibrarySurface` shows it). Read from `LibraryService`, invalidate on `LibraryService.Changed`, and use the existing `LibraryCatalog` and `CoverGrid` paths to show results. Keep worker calls off the UI dispatcher and outside the library scan lock. |
| Build and authoring | Build both official themes into the MSIX using the same schema validation as external packages. The plugin protocol is language-neutral. Plugin authors package a self-contained executable for each architecture they support. |

## Delivery order and acceptance

1. **Prove the renderer.** Recreate the current Home in a theme package and build a second layout with a vertical list and details pane. Drive both from the same view model with the same actions. Verify controller focus, launching, Quick Resume, and switching themes while a game is selected. Verify bundled asset loading, including custom fonts, from a packaged build.
2. **Ship full launcher reskins.** Extend the surface contracts across the launcher and in-app overlays. Bundle **Scarlett Default** and a visually distinct second official theme. Make that second theme run from an imported copy under a new ID with the same rendering and capabilities. Verify offline first launch, upgrades, import and rollback, timed recovery, both Settings layouts, the packaged widget, and controller paths on handhelds and living-room PCs. Exercise the HUD and widget adapters in their own windows, including mixed or older widget versions.
3. **Release Library collections after the plugin prototype passes isolation tests.** Verify private IPC, denied access to user files and the network, process-tree cleanup, architecture handling, and safe-mode launch in desktop use and Xbox mode. Exercise hidden games, duplicate copies, disable during a request, malformed replies, timeout, rollback, and launching a returned game. Measure startup and library refresh with and without installed plugins. Keep validators testable in `Scarlett.Tests` and run Windows-specific checks against the signed packaged app.

Library providers, artwork providers and custom settings forms can each get a separate contract once the collection API is stable. They need their own data and permissions review before Scarlett exposes them to packages.
