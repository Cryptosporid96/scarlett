// Session Timer: a sample plugin for Scarlett (docs/plugins.md).
//
// A "Session" tab in Quick access shows the game being played and how long it has been played this session, and can
// remind you once you have played for as long as you choose. The time stops while the game is suspended or the
// device sleeps. It uses game events (library.read), storage, a toast and a Quick access tab (quickaccess.tab), and
// nothing from the network.

"use strict";

const settings = {
  remind: scarlett.storage.get("remind") ?? true,
  minutes: scarlett.storage.get("minutes") ?? 60,
};

// The session: the game, the time played before the current stretch, when the current stretch began (null while
// stopped), and whether the game is suspended (so waking the device doesn't start the time again).
let game = null;
let played = 0;
let since = null;
let suspended = false;
let reminded = false;

function now() {
  return Date.now();
}

function playedMs() {
  return played + (since === null ? 0 : now() - since);
}

function run() {
  if (game !== null && !suspended && since === null) since = now();
}

function stop() {
  if (since !== null) {
    played += now() - since;
    since = null;
  }
}

function clock(ms) {
  const total = Math.floor(ms / 1000);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const two = (n) => (n < 10 ? "0" + n : String(n));
  return h > 0 ? `${h}:${two(m)}:${two(s)}` : `${m}:${two(s)}`;
}

// ── The tab ────────────────────────────────────────────────────────────────

let ticking = null;

const tab = scarlett.quickAccess.addTab({
  id: "session",
  title: "Session",
  icon: "", // Stopwatch
  rows: () => [
    { type: "heading", text: "This session" },
    { type: "value", label: "Game", value: game === null ? "None" : game.title },
    { type: "value", label: "Played", value: clock(playedMs()) },
    { type: "button", id: "restart", label: "Start over", detail: "Count this session from zero." },
    { type: "heading", text: "Reminder" },
    { type: "toggle", id: "remind", label: "Remind me", value: settings.remind, detail: "A notification once you have played for as long as you choose." },
    { type: "slider", id: "minutes", label: "Remind me after", min: 15, max: 240, step: 15, value: settings.minutes, unit: "min" },
  ],
  onAction: (id) => {
    if (id === "restart") {
      played = 0;
      since = null;
      reminded = false;
      run();
    }
  },
  onChange: (id, value) => {
    if (id === "remind") {
      settings.remind = value;
      scarlett.storage.set("remind", value);
      reminded = false;
    } else if (id === "minutes") {
      settings.minutes = value;
      scarlett.storage.set("minutes", value);
      reminded = playedMs() >= value * 60000;
    }
  },
  // The time ticks on screen only while the tab is there to see it.
  onShow: () => {
    if (ticking === null) ticking = setInterval(() => tab.refresh(), 1000);
  },
  onHide: () => {
    if (ticking !== null) clearInterval(ticking);
    ticking = null;
  },
});

// ── The game ───────────────────────────────────────────────────────────────

scarlett.events.on("game.started", ({ game: started }) => {
  game = started;
  played = 0;
  since = null;
  suspended = false;
  reminded = false;
  run();
  tab.refresh();
});

scarlett.events.on("game.exited", ({ game: exited }) => {
  if (game !== null && exited.id !== game.id) return;
  stop();
  game = null;
  played = 0;
  suspended = false;
  tab.refresh();
});

scarlett.events.on("game.suspended", ({ game: frozen }) => {
  if (game === null || frozen.id !== game.id) return;
  stop();
  suspended = true;
  tab.refresh();
});

scarlett.events.on("game.resumed", ({ game: resumed }) => {
  // Resuming another game starts its own session.
  if (game === null || resumed.id !== game.id) {
    game = resumed;
    played = 0;
    reminded = false;
  }
  suspended = false;
  run();
  tab.refresh();
});

scarlett.events.on("device.sleep", () => stop());
scarlett.events.on("device.wake", () => run());

// ── The reminder ───────────────────────────────────────────────────────────

setInterval(() => {
  if (!settings.remind || reminded || game === null) return;
  if (playedMs() >= settings.minutes * 60000) {
    reminded = true;
    scarlett.ui.toast(`You've played ${game.title} for ${clock(playedMs())}.`);
  }
}, 30000);
