// Play Counter: counts how many times you start each game from Scarlett, and shows the count in a Quick access tab.
"use strict";

// Stored data, read once when the plugin starts. "counts" maps a game's id to { title, plays }.
const counts = scarlett.storage.get("counts") ?? {};
let announce = scarlett.storage.get("announce") ?? true;

// The game being played now, or null.
let current = null;

function plays(id) {
  return counts[id] === undefined ? 0 : counts[id].plays;
}

function total() {
  let sum = 0;
  for (const id of Object.keys(counts)) sum += counts[id].plays;
  return sum;
}

function mostPlayed() {
  return Object.keys(counts)
    .map((id) => counts[id])
    .sort((a, b) => b.plays - a.plays)
    .slice(0, 5);
}

// ── The tab ────────────────────────────────────────────────────────────────

const tab = scarlett.quickAccess.addTab({
  id: "plays",
  title: "Plays",
  icon: "",
  rows: () => {
    const rows = [
      { type: "heading", text: "Now" },
      { type: "value", label: "Game", value: current === null ? "None" : current.title },
      { type: "value", label: "Times started", value: current === null ? 0 : plays(current.id) },
      { type: "heading", text: "Started most" },
    ];
    const top = mostPlayed();
    if (top.length === 0) rows.push({ type: "text", text: "Start a game from Scarlett and it shows here." });
    for (const game of top) rows.push({ type: "value", label: game.title, value: game.plays });
    rows.push(
      { type: "heading", text: "Options" },
      { type: "toggle", id: "announce", label: "Notify me when a game starts", value: announce },
      { type: "button", id: "reset", label: "Start counting again", detail: "Forgets " + total() + " starts." }
    );
    return rows;
  },
  onChange: (id, value) => {
    if (id === "announce") {
      announce = value;
      scarlett.storage.set("announce", value);
    }
  },
  onAction: (id) => {
    if (id === "reset") {
      for (const key of Object.keys(counts)) delete counts[key];
      scarlett.storage.set("counts", counts);
      scarlett.log("Counts cleared");
    }
  },
});

// ── The games ──────────────────────────────────────────────────────────────

scarlett.events.on("game.started", ({ game }) => {
  const entry = counts[game.id] ?? { title: game.title, plays: 0 };
  entry.title = game.title;
  entry.plays += 1;
  counts[game.id] = entry;
  scarlett.storage.set("counts", counts);
  current = game;
  if (announce) scarlett.ui.toast(game.title + ": started " + entry.plays + (entry.plays === 1 ? " time" : " times"));
  tab.refresh();
});

scarlett.events.on("game.resumed", ({ game }) => {
  current = game;
  tab.refresh();
});

scarlett.events.on("game.exited", ({ game }) => {
  if (current !== null && game.id === current.id) {
    current = null;
    tab.refresh();
  }
});

scarlett.log("Started with " + Object.keys(counts).length + " games counted");
