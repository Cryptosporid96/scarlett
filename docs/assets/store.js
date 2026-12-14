// The galleries (docs/themes/, docs/plugins/): draws the list of themes or plugins, or one entry's page, from the
// Scarlett catalogue's index. There is no build step: the pages are plain HTML and this one file does the drawing.
// A page says what it is on <body>: data-page="list" or "view", and data-kind="theme" or "plugin".
//
// Everything in the index is treated as text from outside: it reaches the page through textContent and checked
// addresses only, never as HTML.
(() => {
  const CATALOGUE = 'https://eltarras.github.io/scarlett-catalogue/';
  const REPOSITORY = 'https://github.com/Eltarras/scarlett-catalogue';
  const ID = /^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+(-[a-z0-9]+)*)+$/;
  const BASES = { 'scarlett.default': 'Scarlett Default', 'scarlett.blades': 'Blades' };
  const LICENCES = {
    'CC-BY-4.0': ['CC BY 4.0', 'https://creativecommons.org/licenses/by/4.0/'],
    'MIT': ['MIT', 'https://opensource.org/license/mit'],
  };

  const page = document.body.dataset.page, kind = document.body.dataset.kind;
  if (!page || !kind) return;
  const noun = kind === 'plugin' ? 'plugin' : 'theme';
  const $ = id => document.getElementById(id);

  // On a developer's own machine the index can come from elsewhere (?index=…), to try the pages without the catalogue.
  const local = ['localhost', '127.0.0.1'].includes(location.hostname);
  const override = local ? new URLSearchParams(location.search).get('index') : null;
  const indexUrl = override || CATALOGUE + 'v1/index.json';

  const el = (tag, cls, text) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  };
  const text = (value, max = 400) => typeof value === 'string' ? value.replace(/[\u0000-\u001f\u007f‪-‮⁦-⁩]/g, ' ').trim().slice(0, max) : '';
  // Files and pictures are only ever taken from the catalogue itself.
  const ours = url => {
    if (typeof url !== 'string') return null;
    if (url.startsWith(CATALOGUE)) return url;
    try { return override && ['localhost', '127.0.0.1'].includes(new URL(url).hostname) ? url : null; } catch { return null; }
  };
  const web = url => typeof url === 'string' && /^https:\/\/[^\s<>"']+$/.test(url) && url.length <= 200 ? url : null;
  // A token is #RRGGBB or #AARRGGBB; CSS wants the alpha last.
  const color = value => {
    if (typeof value !== 'string') return null;
    if (/^#[0-9a-f]{6}$/i.test(value)) return value;
    return /^#[0-9a-f]{8}$/i.test(value) ? '#' + value.slice(3) + value.slice(1, 3) : null;
  };
  const day = iso => {
    const d = new Date(iso);
    return isNaN(d) ? '' : d.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });
  };
  const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;
  const viewLink = id => 'view.html?id=' + encodeURIComponent(id) + (override ? '&index=' + encodeURIComponent(override) : '');

  const state = (title, more, link) => {
    const box = $('state');
    if (!box) return;
    box.replaceChildren(el('strong', null, title));
    if (more) box.append(el('span', null, more));
    if (link) {
      const a = el('a', null, link[0]);
      a.href = link[1];
      box.append(document.createTextNode(' '), a);
    }
    box.hidden = false;
  };

  /** An entry of the index with everything checked, or null when it isn't one this page can show. */
  const read = raw => {
    if (!raw || raw.kind !== kind || typeof raw.id !== 'string' || !ID.test(raw.id) || raw.id.length > 64) return null;
    const file = raw.file && ours(raw.file.url) ? { url: ours(raw.file.url), size: Number(raw.file.size) || 0 } : null;
    if (!file) return null;
    const picture = p => p && ours(p.url) ? { url: ours(p.url), width: Number(p.width) || 0, height: Number(p.height) || 0 } : null;
    const colors = {};
    for (const key of ['background', 'surface', 'accent', 'text']) colors[key] = raw.colors ? color(raw.colors[key]) : null;
    const changes = raw.changes && [raw.changes.screens, raw.changes.templates, raw.changes.values].every(Number.isInteger) ? raw.changes : null;
    return {
      id: raw.id,
      name: text(raw.name, 80) || raw.id,
      author: text(raw.author, 80),
      description: text(raw.description),
      version: text(raw.version, 32),
      added: raw.added, published: raw.published,
      file,
      requires: raw.requires && /^\d+(\.\d+){1,3}$/.test(raw.requires.scarlett || '') ? raw.requires.scarlett : null,
      base: BASES[raw.base] || null,
      changes, colors,
      thumb: picture(raw.thumb),
      screenshots: (Array.isArray(raw.screenshots) ? raw.screenshots : []).map(picture).filter(Boolean).slice(0, 5),
      tags: (Array.isArray(raw.tags) ? raw.tags : []).filter(t => typeof t === 'string' && /^[a-z0-9-]{1,24}$/.test(t)).slice(0, 4),
      licence: LICENCES[raw.licence] || null,
      source: web(raw.source),
      sample: raw.sample === true,
      permissions: (Array.isArray(raw.permissions) ? raw.permissions : []).map(p => text(p, 40)).filter(Boolean),
      network: (Array.isArray(raw.network) ? raw.network : []).map(p => text(p, 80)).filter(Boolean),
    };
  };

  /** A picture's place: the picture, or for a theme without one a small screen drawn in its own colours. */
  const picture = (entry, shot) => {
    if (shot) {
      const img = el('img');
      img.src = shot.url;
      img.alt = '';
      img.loading = 'lazy';
      img.decoding = 'async';
      if (shot.width && shot.height) { img.width = shot.width; img.height = shot.height; }
      return img;
    }
    const drawn = el('div', 'swatch-pic');
    drawn.setAttribute('role', 'img');
    drawn.setAttribute('aria-label', 'No picture yet');
    const c = entry.colors;
    if (c.background) drawn.style.setProperty('--b', c.background);
    if (c.surface) drawn.style.setProperty('--s', c.surface);
    if (c.accent) drawn.style.setProperty('--a', c.accent);
    if (c.text) drawn.style.setProperty('--t', c.text);
    for (const [cls, n] of [['top', 3], ['row', 5]]) {
      const part = el('div', cls);
      for (let i = 0; i < n; i++) part.append(el('i'));
      drawn.append(part);
    }
    return drawn;
  };

  // ---- The list ----
  const list = entries => {
    const grid = $('grid'), search = $('search'), order = $('order'), chips = $('tags'), counted = $('count');
    if (!entries.length) {
      $('tools').hidden = true;
      if (noun === 'plugin') state('No plugins are listed yet.', ' Plugins come to the catalogue after themes. Until then, makers share them on the Scarlett Discord.');
      else state('No themes are listed yet.', ' Yours could be the first.', ['Upload your theme', 'upload.html']);
      return;
    }
    const tags = [...new Set(entries.flatMap(e => e.tags))].sort();
    let tag = null;
    const chip = (label, value) => {
      const b = el('button', 'chip', label);
      b.type = 'button';
      b.setAttribute('aria-pressed', String(tag === value));
      b.addEventListener('click', () => { tag = value; draw(); });
      const li = el('li');
      li.append(b);
      return li;
    };

    const tile = e => {
      const a = el('a', 'tile');
      a.href = viewLink(e.id);
      const pic = el('div', 'pic');
      pic.append(picture(e, e.thumb || e.screenshots[0]));
      const body = el('div', 'body');
      body.append(el('h2', null, e.name), el('p', 'by', e.author ? 'by ' + e.author : 'Maker not named'));
      if (e.description) body.append(el('p', 'what', e.description));
      const marks = el('div', 'marks');
      if (e.sample) marks.append(el('span', 'mark sample', 'Sample'));
      for (const t of e.tags) marks.append(el('span', 'mark', t));
      if (e.requires) marks.append(el('span', 'mark', 'Scarlett ' + e.requires + '+'));
      body.append(marks);
      a.append(pic, body);
      const li = el('li');
      li.append(a);
      return li;
    };

    const draw = () => {
      const words = search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
      const shown = entries
        .filter(e => !tag || e.tags.includes(tag))
        .filter(e => words.every(w => (e.name + ' ' + e.author + ' ' + e.description + ' ' + e.tags.join(' ')).toLowerCase().includes(w)));
      const by = order.value;
      shown.sort((a, b) => by === 'name' ? a.name.localeCompare(b.name)
        : String(b[by === 'added' ? 'added' : 'published'] || '').localeCompare(String(a[by === 'added' ? 'added' : 'published'] || '')) || a.name.localeCompare(b.name));
      chips.replaceChildren(...(tags.length ? [chip('All', null), ...tags.map(t => chip(t, t))] : []));
      grid.replaceChildren(...shown.map(tile));
      counted.textContent = shown.length === entries.length ? count(entries.length, noun, noun + 's') : `${shown.length} of ${count(entries.length, noun, noun + 's')}`;
      if (shown.length) $('state').hidden = true;
      else state('Nothing matches.', ' Try another word or tag.');
    };
    search.addEventListener('input', draw);
    order.addEventListener('change', draw);
    $('tools').hidden = false;
    draw();
  };

  // ---- One entry ----
  const view = entries => {
    const id = new URLSearchParams(location.search).get('id') || '';
    const e = ID.test(id) ? entries.find(x => x.id === id) : null;
    if (!e) {
      state(`This ${noun} isn't in the catalogue.`, ' It may have been withdrawn, or the link is wrong.', [`See every ${noun}`, './']);
      return;
    }
    document.title = `${e.name} | Scarlett ${noun}s`;
    $('name').textContent = e.name;
    $('crumb-name').textContent = e.name;
    $('by').textContent = e.author ? 'by ' + e.author : 'Maker not named';
    $('what').textContent = e.description;

    // Pictures: the large one, and a strip to pick from when there are several.
    const big = $('big'), strip = $('strip');
    const show = i => {
      big.replaceChildren(picture(e, e.screenshots[i]));
      big.firstChild.loading = 'eager';
      [...strip.children].forEach((li, j) => li.firstChild.setAttribute('aria-current', String(i === j)));
    };
    if (e.screenshots.length > 1) {
      e.screenshots.forEach((s, i) => {
        const b = el('button');
        b.type = 'button';
        b.setAttribute('aria-label', `Picture ${i + 1} of ${e.screenshots.length}`);
        const img = el('img');
        img.src = s.url; img.alt = ''; img.loading = 'lazy';
        b.append(img);
        b.addEventListener('click', () => show(i));
        const li = el('li');
        li.append(b);
        strip.append(li);
      });
    } else strip.hidden = true;
    if (e.screenshots.length) show(0); else big.replaceChildren(picture(e, null));

    const marks = $('marks');
    if (e.sample) marks.append(el('span', 'mark sample', 'Sample'));
    for (const t of e.tags) marks.append(el('span', 'mark', t));

    const get = $('download');
    get.href = e.file.url;
    get.setAttribute('download', '');
    const report = $('report');
    report.href = `${REPOSITORY}/issues/new?template=report.yml&title=${encodeURIComponent('Report: ' + e.id)}`;

    const facts = $('facts');
    const fact = (name, value, href) => {
      if (!value) return;
      const row = el('div'), dd = el('dd');
      if (href) {
        const a = el('a', null, value);
        a.href = href;
        a.rel = 'noopener nofollow';
        dd.append(a);
      } else dd.textContent = value;
      row.append(el('dt', null, name), dd);
      facts.append(row);
    };
    fact('Version', e.version);
    fact('Updated', day(e.published));
    fact('Works with', e.requires ? `Scarlett ${e.requires} and later` : '');
    fact('Builds on', e.base);
    if (e.changes) fact('Changes', [[e.changes.screens, 'screen', 'screens'], [e.changes.templates, 'template', 'templates'], [e.changes.values, 'color or size', 'colors and sizes']]
      .filter(c => c[0] > 0).map(c => count(...c)).join(', '));
    if (kind === 'plugin') {
      fact('May', e.permissions.join(', ') || 'Nothing that needs a permission');
      fact('Reaches', e.network.join(', ') || 'No sites');
    }
    if (kind === 'theme') fact('Checked', 'By Scarlett’s checker and a person');
    if (e.licence) fact('Licence', e.licence[0], e.licence[1]);
    if (e.source) fact('Source', new URL(e.source).hostname, e.source);
    fact('ID', e.id);

    for (const spot of document.querySelectorAll('[data-name]')) spot.textContent = e.name;
    $('entry').hidden = false;
  };

  fetch(indexUrl, { cache: 'no-cache' })
    .then(r => r.ok ? r.json() : Promise.reject(new Error(r.status)))
    .then(index => {
      const entries = (index && Array.isArray(index.entries) ? index.entries : []).map(read).filter(Boolean);
      $('state').hidden = true;
      (page === 'view' ? view : list)(entries);
    })
    .catch(() => state('The catalogue couldn’t be reached.', ' Try again in a moment, or look at it', ['on GitHub.', REPOSITORY]));
})();
