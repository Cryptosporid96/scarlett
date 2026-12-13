"use strict";

// Dice and Coin, stage 1: one Quick access tab with a heading and a value.

scarlett.quickAccess.addTab({
  id: "dice",
  title: "Dice",
  icon: "",
  rows: () => [
    { type: "heading", text: "Dice and coin" },
    { type: "value", label: "Result", value: "Nothing rolled yet" },
  ],
});

scarlett.log("Dice and Coin is running.");
