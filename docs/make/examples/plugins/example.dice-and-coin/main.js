"use strict";

// Dice and Coin: roll dice and flip a coin for couch games, and count the games
// started today. A sample plugin for Scarlett's plugin guide, "Your first plugin".

const SIDES = [4, 6, 8, 10, 12, 20];
const store = scarlett.storage;

// Stored values are read back as they were saved, but check them anyway: an older
// version of the plugin may have saved something else under the same key.
function saved(key, fallback, ok) {
  const value = store.get(key);
  return value !== undefined && ok(value) ? value : fallback;
}

let die = saved("die", 1, (v) => Number.isInteger(v) && v >= 0 && v < SIDES.length);
let count = saved("count", 2, (v) => Number.isInteger(v) && v >= 1 && v <= 6);
let last = saved("last", null, (v) => v !== null && typeof v.rolled === "string" && typeof v.result === "string");

// ── Rolling ────────────────────────────────────────────────────────────────

function roll() {
  const sides = SIDES[die];
  const faces = [];
  for (let i = 0; i < count; i++) faces.push(1 + Math.floor(Math.random() * sides));
  const total = faces.reduce((sum, face) => sum + face, 0);
  last = {
    rolled: count + "d" + sides,
    result: count === 1 ? String(total) : faces.join(" + ") + " = " + total,
  };
  store.set("last", last);
}

function flip() {
  last = { rolled: "A coin", result: Math.random() < 0.5 ? "Heads" : "Tails" };
  store.set("last", last);
}

// ── Today's games ──────────────────────────────────────────────────────────

// The date on this device's clock, such as "2026-12-13".
function today() {
  const d = new Date();
  const two = (n) => (n < 10 ? "0" + n : String(n));
  return d.getFullYear() + "-" + two(d.getMonth() + 1) + "-" + two(d.getDate());
}

let games = saved("games", { day: today(), started: 0, title: null },
  (v) => v !== null && typeof v.day === "string" && Number.isInteger(v.started));

// A new day starts the count again.
function todaysGames() {
  if (games.day !== today()) games = { day: today(), started: 0, title: null };
  return games;
}

// ── The tab ────────────────────────────────────────────────────────────────

const tab = scarlett.quickAccess.addTab({
  id: "dice",
  title: "Dice",
  icon: "",
  rows: () => [
    { type: "heading", text: "Dice and coin" },
    { type: "choice", id: "die", label: "Die", options: SIDES.map((s) => "d" + s), value: die },
    { type: "slider", id: "count", label: "How many", min: 1, max: 6, step: 1, value: count },
    { type: "button", id: "roll", label: "Roll the dice" },
    { type: "button", id: "flip", label: "Flip a coin" },
    { type: "heading", text: "Last throw" },
    { type: "value", label: "Rolled", value: last === null ? "Nothing yet" : last.rolled },
    { type: "value", label: "Result", value: last === null ? "Nothing rolled yet" : last.result },
    { type: "heading", text: "Today" },
    { type: "value", label: "Games started", value: String(todaysGames().started) },
    { type: "value", label: "Last one", value: todaysGames().title ?? "None yet" },
    { type: "text", text: "Counts the games Scarlett starts, from midnight on this device's clock." },
  ],
  onChange: (id, value) => {
    if (id === "die") {
      die = value;
      store.set("die", die);
    } else if (id === "count") {
      count = value;
      store.set("count", count);
    }
  },
  onAction: (id) => {
    if (id === "roll") roll();
    else if (id === "flip") flip();
  },
});

// ── The game event ─────────────────────────────────────────────────────────

scarlett.events.on("game.started", ({ game }) => {
  const now = todaysGames();
  now.started += 1;
  now.title = game.title;
  store.set("games", now);
  tab.refresh();
});
