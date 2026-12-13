// Recently Played: a sample plugin for Scarlett (docs/plugins.md).
//
// A "Recently played" shelf on Home lists the games played in the last few days, played last first, with the games
// you pin ahead of them. A "Pinned" collection in the Library lists the pinned games. Pin or unpin a game from its
// ≡ Options. A page in Settings sets how many days count as recent and can unpin every game. It reads the library
// (library.read), adds one of each step 2 contribution (settings.page, game.action, home.shelf, library.collection),
// keeps its choices in storage, and uses nothing from the network.

"use strict";

const DAY = 24 * 60 * 60 * 1000;

const settings = {
  days: scarlett.storage.get("days") ?? 14,
  // Game IDs, the latest pinned first.
  pinned: scarlett.storage.get("pinned") ?? [],
};

function save() {
  scarlett.storage.set("days", settings.days);
  scarlett.storage.set("pinned", settings.pinned);
}

// The games played in the last `days` days, played last first.
function recent() {
  const since = Date.now() - settings.days * DAY;
  return scarlett.library.games()
    .filter((game) => game.lastPlayed !== null && Date.parse(game.lastPlayed) >= since)
    .sort((a, b) => Date.parse(b.lastPlayed) - Date.parse(a.lastPlayed))
    .map((game) => game.id);
}

// ── Home and the Library ───────────────────────────────────────────────────

// Scarlett asks for the games when Home comes on screen and on refresh(); Home shows the last list meanwhile.
// Pinned games come first; a game Scarlett doesn't know any more is left out by Scarlett.
const shelf = scarlett.home.addShelf({
  id: "recent",
  title: "Recently played",
  games: () => {
    const pinned = new Set(settings.pinned);
    return settings.pinned.concat(recent().filter((id) => !pinned.has(id)));
  },
});

const collection = scarlett.library.addCollection({
  id: "pinned",
  title: "Pinned",
  games: () => settings.pinned,
});

function changed() {
  save();
  shelf.refresh();
  collection.refresh();
  page.refresh();
}

// ── ≡ Options ──────────────────────────────────────────────────────────────

// Opening ≡ Options never calls the plugin: the row is the same for every game, and onRun gets the game it was
// chosen for.
scarlett.gameActions.add({
  id: "pin",
  label: "Pin or unpin",
  detail: "Pinned games come first on Home's Recently played shelf.",
  onRun: (game) => {
    const at = settings.pinned.indexOf(game.id);
    if (at >= 0) settings.pinned.splice(at, 1);
    else settings.pinned.unshift(game.id);
    changed();
    scarlett.ui.toast(at >= 0 ? `${game.title} is unpinned.` : `${game.title} is pinned.`);
  },
});

// ── Settings ───────────────────────────────────────────────────────────────

const page = scarlett.settings.addPage({
  title: "Shelf and pins",
  icon: "", // History
  rows: () => [
    { type: "heading", text: "Home shelf" },
    { type: "slider", id: "days", label: "Played in the last", min: 1, max: 60, step: 1, value: settings.days, unit: "days" },
    { type: "heading", text: "Pinned" },
    { type: "value", label: "Pinned games", value: String(settings.pinned.length) },
    { type: "button", id: "unpin", label: "Unpin all", detail: "The shelf goes back to the games played last." },
  ],
  onChange: (id, value) => {
    if (id === "days") {
      settings.days = value;
      changed();
    }
  },
  onAction: (id) => {
    if (id === "unpin") {
      settings.pinned = [];
      changed();
    }
  },
});
