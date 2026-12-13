// The scarlett object (docs/plugins.md, "The scarlett API (version 1)"), built in each plugin's engine before its
// script runs. Scarlett evaluates this file to a function and calls it with `host`, its native functions, which stay in
// this closure: the plugin only ever sees what is put on globalThis here, frozen. Values cross to the host as JSON
// text, so nothing of the engine is held outside it. What comes back is the functions Scarlett calls into the plugin
// through, which the plugin can't reach either.
(function (host) {
  "use strict";

  const freeze = Object.freeze;
  const stringify = JSON.stringify;
  const parse = JSON.parse;

  function fail(message) {
    if (message !== null && message !== undefined) throw new Error(message);
  }

  function text(value) {
    if (typeof value === "string") return value;
    try {
      const json = stringify(value);
      return json === undefined ? String(value) : json;
    } catch (e) {
      return String(value);
    }
  }

  // ── Events ───────────────────────────────────────────────────────────────
  const listeners = new Map();

  function on(name, fn) {
    if (typeof name !== "string") throw new TypeError("events.on takes an event's name");
    if (typeof fn !== "function") throw new TypeError("events.on takes a function to call");
    fail(host.listen(name));
    let list = listeners.get(name);
    if (!list) listeners.set(name, (list = []));
    const entry = { fn };
    list.push(entry);
    return function off() {
      const at = list.indexOf(entry);
      if (at >= 0) list.splice(at, 1);
    };
  }

  // ── Storage ──────────────────────────────────────────────────────────────
  const storage = freeze({
    get(key) {
      const json = host.storageGet(String(key));
      return json === undefined || json === null ? undefined : parse(json);
    },
    set(key, value) {
      const json = stringify(value);
      if (json === undefined) throw new TypeError("storage.set takes a value JSON can hold");
      fail(host.storageSet(String(key), json));
    },
    remove(key) {
      host.storageRemove(String(key));
    },
    keys() {
      return parse(host.storageKeys());
    },
  });

  // ── fetch ────────────────────────────────────────────────────────────────
  function response(json) {
    const r = parse(json);
    const body = r.body;
    return freeze({
      ok: r.status >= 200 && r.status < 300,
      status: r.status,
      url: r.url,
      headers: freeze(r.headers),
      text: () => Promise.resolve(body),
      json: () => Promise.resolve().then(() => parse(body)),
    });
  }

  function fetch(url, options) {
    return new Promise((resolve, reject) => {
      const o = options || {};
      const request = {
        method: o.method === undefined ? "GET" : String(o.method),
        headers: o.headers || {},
        body: o.body === undefined || o.body === null ? null : String(o.body),
      };
      host.fetch(String(url), stringify(request), (error, json) => {
        if (error !== null) reject(new Error(error));
        else resolve(response(json));
      });
    });
  }

  // ── Rows: Quick access tabs and the Settings page ────────────────────────
  const tabs = new Map();
  // The Settings page's ID in Scarlett (PluginRuntime.PageId): its rows go the way a tab's do.
  const PAGE = "@page";
  let page = null;

  function rowsOf(id) {
    return id === PAGE ? page : tabs.get(id);
  }

  function checkRows(spec, what) {
    if (typeof spec.rows !== "function" && !Array.isArray(spec.rows)) throw new TypeError(`A ${what}'s rows are a function that returns them, or an array.`);
    for (const f of ["onAction", "onChange", "onShow", "onHide"])
      if (spec[f] !== undefined && typeof spec[f] !== "function") throw new TypeError(`A ${what}'s ${f} is a function.`);
  }

  function holder(spec) {
    return { rows: spec.rows, onAction: spec.onAction, onChange: spec.onChange, onShow: spec.onShow, onHide: spec.onHide };
  }

  function addTab(spec) {
    if (spec === null || typeof spec !== "object") throw new TypeError("quickAccess.addTab takes the tab: { id, title, icon, rows, ... }");
    const id = String(spec.id);
    if (tabs.has(id)) throw new Error(`The plugin has a tab "${id}" already.`);
    const content = spec.content === undefined ? "rows" : String(spec.content);
    checkRows(spec, "tab");
    fail(host.addTab(id, spec.title === undefined ? "" : String(spec.title), spec.icon === undefined ? "" : String(spec.icon), content));
    tabs.set(id, holder(spec));
    return freeze({
      id,
      refresh() {
        host.refresh(id);
      },
    });
  }

  function addPage(spec) {
    if (spec === null || typeof spec !== "object") throw new TypeError("settings.addPage takes the page: { title, rows, ... }");
    checkRows(spec, "page");
    fail(host.addPage(spec.title === undefined ? "" : String(spec.title), spec.icon === undefined ? "" : String(spec.icon)));
    page = holder(spec);
    return freeze({
      refresh() {
        host.refresh(PAGE);
      },
    });
  }

  // ── ≡ Options rows ───────────────────────────────────────────────────────
  const actions = new Map();

  function addAction(spec) {
    if (spec === null || typeof spec !== "object") throw new TypeError("gameActions.add takes the row: { id, label, onRun, ... }");
    const id = String(spec.id);
    if (typeof spec.onRun !== "function") throw new TypeError("A row's onRun is a function, given the game.");
    const sources = spec.sources === undefined || spec.sources === null ? [] : spec.sources;
    fail(host.addAction(id, spec.label === undefined ? "" : String(spec.label),
      spec.detail === undefined || spec.detail === null ? null : String(spec.detail), stringify(sources)));
    actions.set(id, spec.onRun);
    return freeze({ id });
  }

  // ── Shelves and collections ──────────────────────────────────────────────
  const lists = { shelf: new Map(), collection: new Map() };

  function addList(kind, spec, call) {
    if (spec === null || typeof spec !== "object") throw new TypeError(`${call} takes the list: { id, title, games }`);
    const id = String(spec.id);
    if (typeof spec.games !== "function" && !Array.isArray(spec.games)) throw new TypeError("A list's games are a function that returns game IDs, or an array of them.");
    fail(host.addList(kind, id, spec.title === undefined ? "" : String(spec.title)));
    lists[kind].set(id, spec.games);
    return freeze({
      id,
      refresh() {
        host.refreshList(kind, id);
      },
    });
  }

  // ── The library ──────────────────────────────────────────────────────────
  function reads(call) {
    if (!host.has("library.read")) throw new Error(`scarlett.library.${call} needs the "library.read" permission in the manifest.`);
  }

  const library = freeze({
    games() {
      reads("games()");
      return parse(host.libraryGames());
    },
    get(id) {
      reads("get()");
      const json = host.libraryGet(String(id));
      return json === null ? null : parse(json);
    },
    addCollection: (spec) => addList("collection", spec, "library.addCollection"),
  });

  // ── Timers ───────────────────────────────────────────────────────────────
  const timers = new Map();

  function timer(fn, ms, repeat) {
    if (typeof fn !== "function") throw new TypeError("A timer takes a function to call.");
    const id = host.timer(Number(ms) || 0, repeat);
    if (typeof id === "string") throw new Error(id);
    timers.set(id, { fn, repeat });
    return id;
  }

  function clear(id) {
    if (timers.delete(id)) host.clearTimer(id);
  }

  globalThis.setTimeout = (fn, ms) => timer(fn, ms, false);
  globalThis.setInterval = (fn, ms) => timer(fn, ms, true);
  globalThis.clearTimeout = clear;
  globalThis.clearInterval = clear;

  // ── The object ───────────────────────────────────────────────────────────
  const scarlett = freeze({
    apiVersion: 1,
    log(...values) {
      host.log(values.map(text).join(" "));
    },
    storage,
    events: freeze({ on }),
    fetch,
    ui: freeze({
      toast(message) {
        host.toast(String(message));
      },
    }),
    quickAccess: freeze({ addTab }),
    settings: freeze({ addPage }),
    gameActions: freeze({ add: addAction }),
    home: freeze({ addShelf: (spec) => addList("shelf", spec, "home.addShelf") }),
    library,
  });
  Object.defineProperty(globalThis, "scarlett", { value: scarlett, writable: false, enumerable: false, configurable: false });

  // ── Scarlett's way in ────────────────────────────────────────────────────
  return freeze({
    dispatch(name, json) {
      const list = listeners.get(name);
      if (!list) return;
      const payload = parse(json);
      for (const entry of list.slice()) entry.fn(payload);
    },
    fire(id) {
      const t = timers.get(id);
      if (!t) return;
      if (!t.repeat) timers.delete(id);
      t.fn();
    },
    rows(id) {
      const tab = rowsOf(id);
      if (!tab) return "[]";
      const rows = typeof tab.rows === "function" ? tab.rows() : tab.rows;
      return stringify(rows === undefined ? [] : rows);
    },
    action(id, row) {
      const tab = rowsOf(id);
      if (tab && tab.onAction) tab.onAction(row);
    },
    change(id, row, value) {
      const tab = rowsOf(id);
      if (tab && tab.onChange) tab.onChange(row, value);
    },
    shown(id, on) {
      const tab = rowsOf(id);
      const f = tab && (on ? tab.onShow : tab.onHide);
      if (f) f();
    },
    run(id, json) {
      const f = actions.get(id);
      if (f) f(parse(json));
    },
    games(kind, id) {
      const list = lists[kind] && lists[kind].get(id);
      if (list === undefined) return "[]";
      const games = typeof list === "function" ? list() : list;
      return stringify(games === undefined || games === null ? [] : games);
    },
  });
})
