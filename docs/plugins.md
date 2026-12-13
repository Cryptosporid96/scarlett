# Phase 6 design: plugins

Status: agreed with the owner on 2026-12-12. Step 1 (the runtime and the Quick access tab) is built on branch
`plugins-v1`; see [Progress](#progress). This fills in phase 6 of
[modular-architecture.md](modular-architecture.md#phase-6-plugin-runtime-v1) and keeps what
[extension-design.md](extension-design.md) decided about packages, staging, rollback, approval bound to a hash and safe
mode. Plans carry no version or date targets.

A plugin is a small JavaScript program in a `.scarlett-plugin` file. It runs sandboxed in Scarlett, on a thread of its
own, and reaches nothing but the `scarlett` API below. Plugins can **add** to Scarlett (a Quick access tab now; Settings
pages, ≡ Options rows, Home shelves and Library collections next) and, later, **change** what Scarlett does through
named hooks, each approved by the player on its own.

## Decisions

Made by the owner on 2026-12-12; not reopened here.

- Plugins can add and change functionality. Changing goes through named hooks, each approved separately: library
  (hide, the name shown, sort orders, tags), launch (options, steps before and after; launching stays Scarlett's),
  settings and built-ins (a declared set of settings; hide or replace built-in tabs, Quick access tabs and ≡ actions,
  always switchable back) and power (TDP and performance mode within the device's safe range). This reverses the
  earlier "no power for plugins". Hooks come later; the API and the permissions are shaped for them now.
- Network: declared sites only. The manifest lists domains, `fetch` is https only and only to those, and the domains
  are shown when the plugin is turned on.
- Quick access tabs are rows drawn by Scarlett now. Tabs with their own layout, drawn by the layout renderer, come
  later: a tab says what its content is (`content: "rows"`) so another kind can be added.
- The runtime is sandboxed JavaScript in [Jint](https://github.com/sebastienros/jint) (BSD-2) on a worker thread. No
  file system, no process launch, no accounts and no tokens.

## The package

A `.scarlett-plugin` is a ZIP read with the same hostile-input checks as a theme (`PackageArchive`: names, links,
encryption, packing, sizes, overlapping entries), with its own limits: at most 4 MiB packed, 64 entries and 8 MiB
unpacked. It may hold `.js` (512 KiB each), `.json` and `.png` (256 KiB each), and `.txt` and `.md` files.

`manifest.json` at its root:

```json
{
  "schemaVersion": 1,
  "kind": "plugin",
  "apiVersion": 1,
  "id": "example.session-timer",
  "name": "Session Timer",
  "version": "1.0.0",
  "author": "Ada",
  "description": "How long you've played this session, with a reminder.",
  "main": "main.js",
  "permissions": ["library.read", "quickaccess.tab"],
  "network": [],
  "icon": "icon.png"
}
```

| Field | Rule |
| --- | --- |
| `schemaVersion` | 1. A higher one needs a newer Scarlett. |
| `kind` | `"plugin"`. |
| `apiVersion` | The `scarlett` API it is written for: 1. A higher one needs a newer Scarlett. |
| `id` | Lowercase reverse-DNS, as a theme's (`example.session-timer`), at most 64 characters. `scarlett.*` is reserved. |
| `name` | 1 to 64 characters. |
| `version` | 1 to 32 characters; compared part by part between the dots, as a theme's. |
| `author`, `description` | Optional, at most 64 and 300 characters. Shown as plain text. |
| `main` | The script to run, a `.js` file in the package. Defaults to `main.js`. |
| `permissions` | What it may do (below). Each at most once. One Scarlett doesn't know, or one that isn't open yet, is an error. |
| `network` | The sites `fetch` may reach, at most 16: a host name (`api.example.com`), or `*.` and a domain for its subdomains (`*.example.com`). No schemes, paths, ports, IP addresses or `localhost`. Empty or missing: no network. |
| `icon` | Optional: a `.png` in the package, shown beside its name in Settings. |

Anything else at the top level is a warning, so a newer manifest still reads.

## Install, update, roll back, remove

The same steps as a theme (docs/theme-packages.md, section 1), through `PluginStore` under
`LocalState\Extensions\plugins\`: an archive is checked in memory, unpacked into `staging\<random>\`, checked again,
moved whole into `<id>\<version>-<hash>\`, and only then named in `index.json`, the one commit point. The current and
the previous version of each plugin are kept, nothing older. `PackageFolders` holds the folder steps both stores share.

A plugin's **hash** is a SHA-256 over its files (each file's name and bytes, in name order), not over the ZIP, so the
same files packed again are the same plugin. It names the version's folder, and it is checked again against the files
on disk every time the plugin is loaded: a folder changed behind Scarlett's back doesn't run.

A plugin is **off after import**. Turning it on shows the **approval panel**: its name, the publisher (not verified),
each permission in words, and the sites it can reach (or "No network access"). Approving records the approval
against the hash of the version it was given for. An update is a new hash, so it needs approval again before it runs,
whether or not its permissions or sites changed (a plugin that was on stays on, waiting for approval). Rolling back
makes the previous version current with the approval it had. Removing deletes the plugin, its folders and its stored
data.

Each plugin's private storage lives outside its version folders (`data\<id>.json`), so it survives updates and
rollbacks.

**Safe mode** starts with every plugin off, without changing what is turned on.

## Permissions

| Permission | Now | What it allows |
| --- | --- | --- |
| `library.read` | Step 1 | The game events (`game.started`, `game.exited`, `game.suspended`, `game.resumed`) with the game as `GameInfo` (docs/host-events.md). Later also reading the library. |
| `quickaccess.tab` | Step 1 | Adding tabs to Quick access (the menu over a game and over Home). |
| `settings.page` | Step 2 | A page of its own in Settings → Plugins. |
| `game.action` | Step 2 | Rows in ≡ Options. |
| `home.shelf` | Step 2 | A shelf on Home. |
| `library.collection` | Step 2 | A collection in the Library. |
| `hook.library` | Step 3 | Hiding games, the name shown, sort orders and tags. |
| `hook.launch` | Step 3 | Launch options and steps before and after a launch. |
| `hook.settings` | Step 3 | A declared set of Scarlett's settings; hiding or replacing built-in tabs, Quick access tabs and ≡ actions. |
| `hook.power` | Step 3 | TDP and performance mode, within the device's safe range. |

`log`, `storage`, `ui.toast`, `device.sleep`, `device.wake` and `library.changed` need no permission. Network is
not a permission: it is the `network` list, shown on the approval panel either way. A permission listed in a manifest
that this Scarlett doesn't open yet is refused at import ("needs a newer Scarlett"), so a plugin never runs with less
than it asked for.

**Hooks** (step 3) are named points where Scarlett asks the plugins that hold the hook's permission, in a fixed order,
and uses their answers within bounds it sets: a hidden game can always be shown again from Settings, a replaced
built-in can always be switched back, a power hook can only pick within the device's safe range and Scarlett's own
controls still win, and launching itself stays Scarlett's. Each hook has a time budget, like a UI callback; a hook that
breaks it is skipped for that call and counts a strike. The approval panel lists each hook on its own line, and
Settings can turn a single hook off without turning the plugin off.

## The runtime

Each plugin that is on and approved runs in its own Jint engine on its own background thread (below normal priority),
created when the plugin starts. Nothing a plugin does runs on the UI thread: Scarlett queues work to the plugin's
thread and posts results back to the dispatcher. With no plugin on, nothing plugin-related runs at all: no thread, no
engine, no subscriptions; the menu asks the registry for plugin tabs and gets none.

Plugins that are on start a few seconds after the shell is up (never on the way to the first frame), or at once when
turned on. A plugin is stopped when it is turned off, removed or updated, and when Scarlett closes; a live rebuild of
the shell keeps it running and its tabs where they are (they are on the session's registry, which outlives the page).

The engine has no CLR access, no `eval` or `Function` from strings, strict mode, and no `require`, modules, file
system or process. Its only way out is the `scarlett` object and the timer functions.

### Limits

| Limit | Value |
| --- | --- |
| Time for a UI callback (`rows`, `onAction`, `onChange`, `onShow`, `onHide`) | 250 ms |
| Time for other work (loading `main`, events, timers, `fetch` results) | 10 s |
| Memory allocated during one call | 32 MiB |
| Statements in one call | 10 million |
| Recursion depth | 128 |
| Array length | 100,000 |
| Storage | 256 KiB of JSON per plugin, keys of 1 to 128 characters |
| `fetch` | https only, declared sites only, 4 at a time, request body 64 KiB, response 1 MiB, 15 s, up to 3 redirects (each to a declared site) |
| Timers | 16 at a time, at least 250 ms apart |
| Toasts | 200 characters, one per 2 s |
| Quick access | 2 tabs per plugin, 64 rows a tab, `refresh` at most 4 times a second |
| Log | 500 characters a line, 100 lines a minute |

Breaking a time, memory, statement or recursion limit stops that call and is a **strike**. A plugin with three
strikes is turned off, with a toast saying so, until the player turns it on again (which clears its strikes). An
error thrown by the script stops that call too, and is shown as the plugin's last error, but isn't a strike.

Settings shows, for each plugin, its last error and the time its calls have taken this session.

## The `scarlett` API (version 1)

Everything is under the global `scarlett`, frozen. Values cross as JSON: what a plugin passes is copied, never shared.

```js
scarlett.log(...values)                      // to Scarlett's log, prefixed with the plugin's ID

scarlett.storage.get(key)                    // the stored value, or undefined
scarlett.storage.set(key, value)             // any JSON value; throws when the store would pass its cap
scarlett.storage.remove(key)
scarlett.storage.keys()                      // every key

const off = scarlett.events.on(name, (payload) => { ... })   // returns a function that stops listening
// "game.started", "game.exited", "game.suspended", "game.resumed" (need library.read): payload { game }
// "library.changed", "device.sleep", "device.wake" (payload { slept })

const response = await scarlett.fetch(url, { method, headers, body })
// response: { ok, status, url, headers, text(), json() }; rejects for an undeclared site, a limit or a failure

scarlett.ui.toast(text)

const tab = scarlett.quickAccess.addTab({     // needs quickaccess.tab
  id: "session",                             // 1–32 of a–z, 0–9 and hyphens; unique in the plugin
  title: "Session",
  icon: "",                            // a Segoe Fluent Icons glyph, or a .png in the package
  content: "rows",                           // the only kind now; the default
  rows: () => [ ... ],                       // the rows, called on the plugin's thread whenever Scarlett needs them
  onAction: (id) => { },                     // a button pressed
  onChange: (id, value) => { },              // a toggle, choice or slider changed
  onShow: () => { }, onHide: () => { },      // the tab came on screen, or left it
})
tab.refresh()                                // ask for rows() again (at most 4 times a second; extra calls are merged)

setTimeout(fn, ms) / setInterval(fn, ms) / clearTimeout(id) / clearInterval(id)
```

`GameInfo` (docs/host-events.md) is `{ id, title, source, installed, lastPlayed, playtime, played, artwork }`, with
`id` the opaque, stable `g-…` ID, `lastPlayed` an ISO time or null and `playtime` seconds or null.

### Quick access rows

`rows()` returns an array. Scarlett checks it and draws it with its own row controls, the ones its built-in tabs use, so
a plugin tab follows the theme, the layout (top bar, side rail, the card) and controller navigation by itself.

| `type` | Fields | Drawn as |
| --- | --- | --- |
| `heading` | `text` | A section heading (on the full menu, a new card). |
| `text` | `text` | A line of smaller text. Not focusable. |
| `value` | `label`, `value` | A label and its live text. Not focusable. |
| `toggle` | `id`, `label`, `value` (bool), `detail`? | A switch. A changes it: `onChange(id, true|false)`. |
| `choice` | `id`, `label`, `options` (2–8 texts), `value` (index), `detail`? | Choices side by side, or ‹ › on the card. `onChange(id, index)`. |
| `slider` | `id`, `label`, `min`, `max`, `step`, `value`, `unit`?, `detail`? | A slider held with A, ‹ › to change. `onChange(id, number)`. |
| `button` | `id`, `label`, `detail`? | An action row. `onAction(id)`. |

Texts are cut to 120 characters (`text` to 300), `id`s are 1–32 of letters, digits, `-` and `_`, unique in the tab. A
row that doesn't fit the schema is dropped and its reason is the plugin's last error; the others are drawn.

Opening Quick access never waits on a plugin: a tab shows the rows it last had, or a short "Loading" line the first
time, and Scarlett asks the plugin for fresh rows when the tab comes on screen. After `onAction` or `onChange` it asks
again. A change is drawn at once (the switch moves), and the plugin's answer replaces it. Live values come from
`tab.refresh()`: when the new rows have the same shape (types, ids and labels), only their values are updated in
place; otherwise the tab is built again.

## The contribution point

`quickaccess.tab` is a point on the session's contribution registry (`QuickAccessTabs.Point`). A plugin tab is a
contribution owned by the plugin's ID, carrying its head (title, icon) and its content. The menu's own four tabs stay
the menu's built-in entries (`GameMenuEntries.Tabs`); plugin tabs follow them in the strip, by plugin ID and then in
the order each plugin added them, six at most. They show wherever the menu does: over a game (top bar and side
rail), and on the card beside a game and over Home. The card shows four tabs at a time: with more, the strip moves
along as LB and RB go past its edge, and a chevron on each side shows there are more tabs that way.

That is the order until the player arranges it: **Settings → In game → Arrange tabs** (also at the foot of the
menu's System tab) puts every tab, built-in and plugin, in any order, and hides any but Game and System, with at least
four shown. The order is saved by key (a built-in tab's entry ID, a plugin tab's `pluginid/tabid`) and is the same
everywhere the tabs show; `QuickTabOrder.Arrange` works it out as the menu opens (`GameMenuViewModel.Strip`). A plugin
tab the saved order doesn't have yet goes at the end, shown. A hidden plugin tab doesn't count against the six. A
plugin turned off or removed keeps its tabs' places in the saved order, so they come back where they were. A plugin
can't choose or read its tab's place. `MenuTab.Plugin` is the menu's tab while one of them shows, and
`GameMenuViewModel.PluginTab` says which, so a built-in tab added to the enum later (an Achievements tab) needs no
change here. A plugin turned off takes its tabs with it (`RemoveOwner`).

## Steps

1. **The runtime and the Quick access tab.** Package, store, approval, Settings → Plugins (then Extensions → Plugins), the Jint
   runtime with its limits and strikes, the v1 API, `quickaccess.tab`, the sample `session-timer`, and
   `theme-check` checking and packing plugins.
2. **More places to add to:** a plugin's own Settings page (`settings.page`), `game.action`, `home.shelf` and
   `library.collection`, each drawn by Scarlett from rows or games, and the library read API.
3. **Hooks:** `hook.library`, `hook.launch`, `hook.settings`, `hook.power`, each with its own approval line and
   switch.
4. **Samples, docs and the checker:** a sample per contribution and hook, the authoring guide, JSON Schema for the
   manifest and rows, and the checker covering all of it.

## Progress

**Step 1, built (2026-12-12), unverified on a device.**

- Package and manifest: `Scarlett/Plugins/PluginManifest.cs`, `PluginPackage.cs` (archive rules, payload hash).
  `PackageArchive` takes the kind's rules (`PackageRules`), so themes read exactly as before.
- Store: `PluginStore.cs` and `PluginIndex.cs`, with the folder steps shared with `ThemeStore` in
  `Scarlett/Extensions/PackageFolders.cs`.
- Runtime: `PluginHost.cs` (every plugin, the strikes, starting and stopping), `PluginRuntime.cs` (one engine on one
  thread, the API), `PluginLimits.cs`, `PluginStrikes.cs`, `PluginDomains.cs`, `PluginStorage.cs`, `PluginFetch.cs`,
  `PluginApi.js` (the `scarlett` object, built in the engine before `main` runs).
- Quick access: `Scarlett/Plugins/PluginRows.cs` (the rows schema), `QuickAccessTabs.cs` (the point and a tab's
  state), `GameMenuSurface.PluginTab.cs` (drawing), with the model's `PluginTabs` / `PluginTab`. LB / RB step through
  the whole strip by place (`ScarlettMenu.Next(count, at, dir)`), and `MenuTab.Plugin` is 100, so a built-in tab added
  to the enum goes before it with no other change.
- Settings → Plugins (a category of its own, ID `plugins`): `ExtensionsSettingsRows.Plugins.cs`. `ImportFile` routes `.scarlett-plugin` files
  to it, and Windows opens `.scarlett-plugin` files with Scarlett.
- Sample: `samples/plugins/session-timer/`. Checker: `theme-check plugin <folder|file>` and
  `theme-check pack-plugin <folder> [--out <file>]` (`tools/theme-check/PluginTool.cs`), which pack the files a plugin
  may hold, leave out the rest, and keep the archive only when an import's checks pass on it.

Not yet checked on a device: drawing in both menu layouts and on the card, the timing of the first rows, and the cost
on the Ally and the Go 2.
