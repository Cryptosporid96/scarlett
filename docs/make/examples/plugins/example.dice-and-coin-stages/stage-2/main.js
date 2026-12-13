"use strict";

// Dice and Coin, stage 2: pick a die and how many, roll them, or flip a coin.

const SIDES = [4, 6, 8, 10, 12, 20];

let die = 1; // an index into SIDES: 1 is a six-sided die
let count = 2;
let rolled = "Nothing yet";
let result = "Nothing rolled yet";

function roll() {
  const sides = SIDES[die];
  const faces = [];
  for (let i = 0; i < count; i++) faces.push(1 + Math.floor(Math.random() * sides));
  const total = faces.reduce((sum, face) => sum + face, 0);
  rolled = count + "d" + sides;
  result = count === 1 ? String(total) : faces.join(" + ") + " = " + total;
}

function flip() {
  rolled = "A coin";
  result = Math.random() < 0.5 ? "Heads" : "Tails";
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
    { type: "value", label: "Rolled", value: rolled },
    { type: "value", label: "Result", value: result },
  ],
  onChange: (id, value) => {
    if (id === "die") die = value;
    else if (id === "count") count = value;
  },
  onAction: (id) => {
    if (id === "roll") roll();
    else if (id === "flip") flip();
  },
});
