"use strict";

// Dice and Coin, stage 3: the die, how many and the last throw are kept between runs.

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

scarlett.quickAccess.addTab({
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
