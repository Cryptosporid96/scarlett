// The upload page (docs/themes/upload.html): sign-in with Discord, the quick check in the browser, sending, and the
// list of a maker's uploads, all through the upload service named on <body data-service="https://…">.
// The page is written as open. With data-service empty, or when the service says uploading is closed, it reads
// "paused" instead.
//
// Everything from the service, the catalogue's index or a picked file reaches the page through textContent and
// checked addresses only, never as HTML. The sign-in is kept in this tab's sessionStorage and sent only to the service.
(() => {
  const CATALOGUE = 'https://eltarras.github.io/scarlett-catalogue/';
  const DISCORD = 'https://discord.gg/aXgXAAMtWu';
  const PULLS = 'https://github.com/Eltarras/scarlett-catalogue/';
  const C = globalThis.ScarlettUploadCheck;
  const $ = id => document.getElementById(id);
  const MiB = 1024 * 1024;

  // On a developer's own machine the service and the index can come from elsewhere (?service=…, ?index=…).
  const local = ['localhost', '127.0.0.1'].includes(location.hostname);
  const query = new URLSearchParams(location.search);
  const origin = value => {
    try {
      const url = new URL(value);
      return url.protocol === 'https:' || (local && url.protocol === 'http:') ? url.origin : '';
    } catch { return ''; }
  };
  const service = origin((local && query.get('service')) || document.body.dataset.service || '');
  /** What is written for an open page gives way to the "paused" text. */
  const paused = on => {
    $('soon').hidden = $('until').hidden = !on;
    $('lede').hidden = on;
    for (const e of document.querySelectorAll('.when-open')) e.hidden = on;
  };
  if (!service || !C) { paused(true); return; }
  const indexUrl = (local && query.get('index')) || CATALOGUE + 'v1/index.json';
  const KEY = 'scarlett-upload ' + service;

  const el = (tag, cls, text) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  };
  const link = (text, href) => { const a = el('a', null, text); a.href = href; return a; };
  const text = (value, max = 400) => typeof value === 'string' ? value.replace(/[\u0000-\u0008\u000b-\u001f\u007f‪-‮⁦-⁩]/g, ' ').trim().slice(0, max) : '';
  const count = (n, one, many) => `${n} ${n === 1 ? one : many}`;

  // ---- Sign-in ----
  const token = () => sessionStorage.getItem(KEY);
  const payload = t => {
    try { return JSON.parse(atob(t.split('.')[0].replace(/-/g, '+').replace(/_/g, '/'))); } catch { return null; }
  };
  const ERRORS = {
    denied: ['Signing in was cancelled, so nothing was shared. Sign in again when you’re ready.'],
    failed: ['Signing in didn’t work this time. Try again in a moment.'],
  };
  const note = parts => {
    const box = $('note');
    if (!parts) { box.hidden = true; box.replaceChildren(); return; }
    box.replaceChildren(...[].concat(parts).map(p => Array.isArray(p) ? link(p[0], p[1]) : document.createTextNode(p)));
    box.hidden = false;
  };
  {
    const hash = new URLSearchParams(location.hash.slice(1));
    const session = hash.get('session'), error = hash.get('error');
    if (session !== null || error !== null) {
      history.replaceState(null, '', location.pathname + location.search);
      if (session && session.length < 4096 && /^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$/.test(session)) sessionStorage.setItem(KEY, session);
      if (error) note(ERRORS[error] || ERRORS.failed);
    }
    const p = token() && payload(token());
    if (p && typeof p.exp === 'number' && p.exp * 1000 < Date.now()) {
      sessionStorage.removeItem(KEY);
      note('Your sign-in has ended. Sign in again to carry on.');
    }
  }

  // ---- The service ----
  class Failure extends Error {
    constructor(status, code, message) { super(message); this.status = status; this.code = code; }
  }
  const SAYS = {
    0: 'The upload service couldn’t be reached. Check your connection and try again.',
    413: 'A file is larger than the service takes.',
    429: 'You have sent as many uploads as you can today. Try again tomorrow.',
  };
  async function api(method, path, { json, data, type, timeout = 20000, auth = true } = {}) {
    const headers = {};
    if (auth && token()) headers.Authorization = 'Bearer ' + token();
    let body;
    if (json) { headers['Content-Type'] = 'application/json'; body = JSON.stringify(json); }
    else if (data) { headers['Content-Type'] = type; body = data; }
    const stop = new AbortController();
    const timer = setTimeout(() => stop.abort(), timeout);
    let response, answer = null;
    try {
      response = await fetch(service + path, { method, headers, body, credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: stop.signal });
      if (response.status !== 204) answer = await response.json().catch(() => null);
    } catch {
      throw new Failure(0, 'network', SAYS[0]);
    } finally { clearTimeout(timer); }
    if (!response.ok) {
      const failure = new Failure(response.status, answer && text(answer.error, 40),
        (answer && text(answer.message, 400)) || SAYS[response.status] || `The upload service answered with an error (${response.status}). Try again in a moment.`);
      if (response.status === 401 && auth) { signedOut('Your sign-in has ended. Sign in again to carry on.'); failure.handled = true; }
      throw failure;
    }
    return answer;
  }

  // ---- What the page shows ----
  let config = null, me = null, subs = [], creator = null;
  const views = ['loading', 'unavailable', 'signed-out', 'signed-in'];
  /** mode: "soon" (uploading is paused), "loading", "unavailable", "signed-out" or "signed-in". */
  function show(mode) {
    const soon = mode === 'soon';
    paused(soon);
    $('testers').hidden = !(soon && config && config.open === false);
    $('upload').hidden = soon;
    for (const v of views) $(v).hidden = v !== mode;
  }

  function signedOut(message) {
    sessionStorage.removeItem(KEY);
    stopPolling();
    me = null; subs = []; creator = null;
    drawCreator();
    note(message || null);
    show(config && config.open ? 'signed-out' : 'soon');
  }

  const readConfig = raw => {
    const caps = raw && raw.caps || {};
    const size = (v, d) => Number.isInteger(v) && v > 0 ? v : d;
    return {
      open: !!(raw && raw.open === true),
      caps: { theme: size(caps.theme, 1 * MiB), shot: size(caps.shot, 2 * MiB), shots: Math.min(size(caps.shots, 5), 5) },
      // Whether the service gives the Creator role in the Scarlett Discord: the page mentions the role only then.
      creatorRole: !!(raw && raw.creator_role === true),
    };
  };

  /**
   * A call the page makes as it starts, tried once more after a moment when the service couldn't be reached or failed
   * on its own side: one slow answer shouldn't read as "unavailable". What failed in the end is named in the console.
   */
  async function steady(step, call) {
    const says = failure => console.warn(`[upload] ${step}: ${failure.status ? 'the service answered ' + failure.status : 'no answer'}${failure.code ? ' (' + failure.code + ')' : ''}`);
    try { return await call(); }
    catch (failure) {
      if (failure.handled) throw failure;
      if (failure.status !== 0 && failure.status < 500) { says(failure); throw failure; }
      await new Promise(done => setTimeout(done, 1200));
    }
    try { return await call(); }
    catch (failure) {
      if (!failure.handled) says(failure);
      throw failure;
    }
  }

  async function start() {
    show('loading');
    try { config = readConfig(await steady('/config', () => api('GET', '/config', { timeout: 5000, auth: false }))); }
    catch { show('unavailable'); return; }
    $('sign-in').href = $('tester-sign-in').href = service + '/login';
    $('shares').textContent = 'Discord tells Scarlett your account’s name and ID' +
      ', and nothing else. You stay signed in for an hour, in this tab only.' +
      (config.creatorRole ? ' Sending a theme gives that account the Creator role in the Scarlett Discord, a public mark that shows other members you make themes.' : '');
    $('role-hint').hidden = !config.creatorRole;
    if (!token()) { show(config.open ? 'signed-out' : 'soon'); return; }

    const p = payload(token());
    $('who').textContent = p ? text(p.name, 64) : '';
    show('signed-in');
    $('form').hidden = true;
    try {
      const answer = await steady('/me', () => api('GET', '/me'));
      me = {
        name: text(answer && answer.name, 64), left: Number.isInteger(answer && answer.left) ? answer.left : null,
        allowed: !!(answer && answer.allowed), reason: text(answer && answer.reason, 20), why: text(answer && answer.message, 200),
      };
    } catch (failure) {
      if (!failure.handled) show('unavailable');
      return;
    }
    if (!me.allowed) {
      // The service says why when it is the account's age; that sentence is shown as it is.
      note(me.reason === 'too-new' && me.why ? me.why
        : config.open ? 'This Discord account can’t upload themes here.' : 'Uploading is paused right now, and this account isn’t one of its testers.');
      sessionStorage.removeItem(KEY);
      show(config.open ? 'signed-out' : 'soon');
      return;
    }
    $('who').textContent = me.name || 'your Discord account';
    showLeft();
    $('form').hidden = false;
    try {
      const answer = await steady('/submissions', () => api('GET', '/submissions'));
      subs = (answer && Array.isArray(answer.submissions) ? answer.submissions : []).map(readStatus).filter(Boolean).slice(0, 10);
      creator = C.readCreator(answer && answer.creator);
    } catch (failure) {
      if (failure.handled) return;
      subs = [];
    }
    drawCreator();
    drawSubs();
    startPolling();
  }

  function showLeft() {
    const left = me && me.left;
    // What is left is themes sent for review. Having one checked only doesn't use any up.
    $('left').textContent = left == null ? '' : left > 0 ? count(left, 'theme', 'themes') + ' left to send today'
      : 'No themes left to send today. You can still have one checked.';
  }

  $('retry').addEventListener('click', start);
  $('sign-out').addEventListener('click', () => signedOut('You are signed out.'));

  // ---- The form ----
  const form = $('form'), themeInput = $('theme-file'), shotsInput = $('shots'), only = $('only');
  const tagBoxes = [...form.querySelectorAll('input[name=tag]')];
  const confirms = ['c-own', 'c-names', 'c-rules'].map($);
  const label = () => { $('go').textContent = only.checked ? 'Check' : 'Check and send'; };
  only.addEventListener('change', label);
  const limitTags = () => {
    const full = tagBoxes.filter(b => b.checked).length >= 4;
    for (const b of tagBoxes) b.disabled = full && !b.checked;
  };
  for (const b of tagBoxes) b.addEventListener('change', limitTags);
  label();

  let indexPromise = null, schemaPromise = null;
  const getJson = (url, ms) => {
    const stop = new AbortController();
    const timer = setTimeout(() => stop.abort(), ms);
    return fetch(url, { cache: 'no-cache', credentials: 'omit', signal: stop.signal })
      .then(r => r.ok ? r.json() : null).catch(() => null).finally(() => clearTimeout(timer));
  };
  const getIndex = () => indexPromise || (indexPromise = getJson(indexUrl, 8000));
  const getSchemas = () => schemaPromise || (schemaPromise = Promise.all(['manifest', 'theme'].map(n => getJson(new URL(`../theme-schema/${n}.schema.json`, location.href).href, 8000)))
    .then(([manifest, theme]) => ({ manifest, theme })));

  const decodedWidth = (bytes, type) => {
    const blob = new Blob([bytes], { type });
    if (window.createImageBitmap) return createImageBitmap(blob).then(b => { const w = b.width; b.close(); return w; }, () => 0);
    return new Promise(done => {
      const img = new Image(), url = URL.createObjectURL(blob);
      img.onload = () => { URL.revokeObjectURL(url); done(img.naturalWidth); };
      img.onerror = () => { URL.revokeObjectURL(url); done(0); };
      img.src = url;
    });
  };

  /** Reads and checks everything picked. Gives {problems, theme, shots, manifest}. */
  async function quickCheck() {
    const caps = config.caps, problems = [];
    const checkOnly = only.checked;
    let theme = null, manifest = null;
    const file = themeInput.files[0];
    if (!file) problems.push('Pick your theme file.');
    else if (!/\.(scarlett-theme|zip)$/i.test(file.name)) problems.push('The theme file must be a .scarlett-theme file or a .zip.');
    else if (file.size > caps.theme) problems.push(`The theme file is larger than ${Math.floor(caps.theme / MiB)} MiB. A theme is a few KiB of JSON; zip only the theme’s own folder.`);
    else {
      const bytes = new Uint8Array(await file.arrayBuffer());
      const [index, schemas] = await Promise.all([getIndex(), getSchemas()]);
      const result = await C.checkTheme(bytes, { cap: caps.theme, index, schemas });
      problems.push(...result.problems);
      manifest = result.manifest;
      theme = { name: text(file.name, 200) || 'theme.zip', bytes };
    }

    const picked = [...shotsInput.files], shots = [];
    if (picked.length > caps.shots) problems.push(`Pick at most ${caps.shots} screenshots; you picked ${picked.length}.`);
    else {
      if (!picked.length && !checkOnly) problems.push('Pick at least one screenshot of Scarlett with your theme on.');
      for (const [i, f] of picked.entries()) {
        const n = i + 1;
        if (f.size > caps.shot) { problems.push(`Screenshot ${n} is larger than ${Math.floor(caps.shot / MiB)} MiB. Send a smaller picture, or save it as JPEG.`); continue; }
        const bytes = new Uint8Array(await f.arrayBuffer());
        const result = C.checkShot(bytes, n, caps.shot);
        if (result.problems.length) { problems.push(...result.problems); continue; }
        const width = await decodedWidth(bytes, result.type);
        if (!width) problems.push(`Screenshot ${n} couldn’t be opened as a picture. It may be damaged.`);
        else if (width < C.MIN_WIDTH) problems.push(`Screenshot ${n} is ${width} pixels wide; a screenshot must be at least ${C.MIN_WIDTH} wide.`);
        else shots.push({ type: result.type, bytes });
      }
    }

    const tags = tagBoxes.filter(b => b.checked).map(b => b.value);
    if (tags.length > 4) problems.push('Pick at most four tags.');
    const source = $('source').value.trim();
    if (source && (!/^https:\/\/[^\s<>"']+$/.test(source) || source.length > 200)) problems.push('The source link must start with https:// and be at most 200 characters.');
    if (!checkOnly && me && me.left === 0) problems.push('You have sent as many themes as one account can today. Tick Only check it to have this one checked, or send it tomorrow.');
    if (!checkOnly && !confirms.every(c => c.checked)) problems.push('Tick the three boxes under Confirm to send it, or tick Only check it to have it checked only.');
    return { problems, theme, shots, manifest, tags, source, checkOnly };
  }

  function result(title, ok, ...content) {
    const box = $('result');
    box.classList.toggle('ok', ok);
    $('result-title').textContent = title;
    $('result-body').replaceChildren(...content);
    box.hidden = false;
    $('result-title').focus();
  }
  const progress = words => { $('progress').textContent = words; };

  let busy = false;
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (busy) return;
    busy = true;
    $('go').disabled = true;
    $('result').hidden = true;
    progress('Checking your files…');
    try {
      let checked;
      try { checked = await quickCheck(); }
      catch { checked = { problems: ['The files couldn’t be read. Pick them again and try once more.'] }; }
      if (checked.problems.length) {
        progress('');
        const list = el('ul');
        for (const p of checked.problems) list.append(el('li', null, p));
        result('The quick check found something to fix', false, list);
        return;
      }
      result('Quick check passed', true, el('p', null, 'Quick check passed; the full check runs after you send it.'));
      await send(checked);
    } finally {
      busy = false;
      progress('');
      showLeft();
      $('go').disabled = false;
    }
  });

  async function send(checked) {
    const { theme, shots, manifest } = checked;
    let id;
    try {
      progress('Getting ready to send…');
      const created = await api('POST', '/submissions', { json: {
        kind: 'theme',
        file: { name: theme.name, size: theme.bytes.length },
        shots: shots.map(s => ({ type: s.type, size: s.bytes.length })),
        tags: checked.tags,
        source: checked.source,
        check_only: checked.checkOnly,
        confirm: { own: confirms[0].checked, names: confirms[1].checked, rules: confirms[2].checked },
      } });
      id = created && typeof created.id === 'string' && /^[0-9a-f]{32}$/.test(created.id) ? created.id : null;
      if (!id) throw new Failure(502, 'bad-answer', 'The upload service gave an answer this page doesn’t understand. Try again in a moment.');
      progress('Sending the theme…');
      await api('PUT', `/submissions/${id}/theme`, { data: theme.bytes, type: 'application/octet-stream', timeout: 180000 });
      for (const [i, shot] of shots.entries()) {
        progress(`Sending screenshot ${i + 1} of ${shots.length}…`);
        await api('PUT', `/submissions/${id}/shots/${i + 1}`, { data: shot.bytes, type: shot.type, timeout: 120000 });
      }
      progress('Starting the checks…');
      await api('POST', `/submissions/${id}/send`);
    } catch (failure) {
      if (failure.handled) return;
      const said = [el('p', null, failure.message || SAYS[0])];
      if (failure.status !== 429) said.push(el('p', null, 'Your choices are still filled in. Send it again when you are ready.'));
      result('Sending stopped', false, ...said);
      return;
    }
    const sent = readStatus({ id, state: 'checking', check_only: checked.checkOnly, entry: manifest && manifest.id, version: manifest && manifest.version, updated: Math.floor(Date.now() / 1000) });
    subs = [sent, ...subs.filter(s => s.id !== id)].slice(0, 10);
    $('result').hidden = true;
    form.hidden = true;
    $('another-row').hidden = false;
    drawSubs();
    $('status-title').focus();
    startPolling(true);
    api('GET', '/me').then(answer => {
      if (me && answer && Number.isInteger(answer.left)) { me.left = answer.left; showLeft(); }
    }).catch(() => {});
  }

  function openForm({ forReview = false, corrected = false } = {}) {
    form.hidden = false;
    $('another-row').hidden = true;
    $('result').hidden = true;
    const again = $('again');
    again.hidden = true;
    if (forReview) {
      only.checked = false;
      label();
      themeInput.value = '';
      shotsInput.value = '';
      again.textContent = 'Pick the theme file and the screenshots again: a check keeps no files. Then tick the three boxes under Confirm and choose Check and send.';
      again.hidden = false;
    } else if (corrected) {
      again.textContent = 'Pick the corrected theme file, then send it again.';
      again.hidden = false;
    }
    // The form is under the list of uploads, often below the window's edge: bring it up (the note first, when there
    // is one, so it is read before the field), and put the keyboard on the Theme file field.
    const calm = window.matchMedia && matchMedia('(prefers-reduced-motion: reduce)').matches;
    (again.hidden ? form : again).scrollIntoView({ behavior: calm ? 'auto' : 'smooth', block: 'start' });
    themeInput.focus({ preventScroll: true });
  }
  $('another').addEventListener('click', () => openForm());

  // ---- The uploads and their state ----
  function readStatus(raw) {
    if (!raw || typeof raw.id !== 'string' || !/^[0-9a-f]{32}$/.test(raw.id) || !C.STATES.includes(raw.state)) return null;
    const entry = typeof raw.entry === 'string' && raw.entry.length <= 64 && C.ID_RE.test(raw.entry) ? raw.entry : null;
    return {
      id: raw.id, state: raw.state, checkOnly: raw.check_only === true, entry,
      version: typeof raw.version === 'string' && C.VERSION_RE.test(raw.version) ? raw.version : null,
      report: typeof raw.report === 'string' ? raw.report.replace(/[\u0000-\u0008\u000b-\u001f\u007f]/g, '').slice(0, 20000) : '',
      pull: typeof raw.pull === 'string' && raw.pull.startsWith(PULLS) && /^[^\s<>"']+$/.test(raw.pull) ? raw.pull : null,
      updated: Number.isFinite(raw.updated) ? raw.updated : null,
    };
  }

  const WORDS = {
    draft: 'Not sent',
    checking: 'Checking…',
    problems: 'The checks found problems',
    passed: 'The check passed',
    review: 'Waiting for review',
    listed: 'Listed',
    declined: 'Not accepted',
    failed: 'The checks couldn’t run',
  };
  let gaveUp = false;

  function item(s) {
    const li = el('li', ['passed', 'review', 'listed'].includes(s.state) ? 'is-ok' : null);
    li.append(el('h4', null, s.entry ? `${s.entry}${s.version ? ' ' + s.version : ''}` : 'A theme'));
    const line = el('p', 'state-line');
    line.append(el('strong', null, WORDS[s.state]), document.createTextNode(s.state === 'passed' ? ' (not sent yet)' : s.checkOnly ? ' (only checked)' : ''));
    li.append(line);
    const button = (words, action) => {
      const b = el('button', 'btn', words);
      b.type = 'button';
      b.addEventListener('click', action);
      const row = el('div', 'acts');
      row.append(b);
      return row;
    };
    const report = () => { if (s.report) li.append(el('pre', null, s.report)); };
    switch (s.state) {
      case 'draft':
        li.append(el('p', null, 'Its files didn’t all arrive. Send it again from the form.'));
        break;
      case 'checking':
        li.append(el('p', null, gaveUp ? 'Still checking. Come back to this page later to see the result.' : 'The full check takes a few minutes. This page updates by itself.'));
        break;
      case 'problems':
        report();
        li.append(button('Send a corrected file', () => openForm({ corrected: true })));
        break;
      case 'passed':
        // Only a check ends here (a sent theme that passes goes on to review), and a check keeps no files.
        report();
        li.append(el('p', null, 'This was only a check: nothing has been sent for review. A check keeps no files, so to send the theme you pick its file and the screenshots once more.'));
        li.append(button('Pick the files again to send it', () => openForm({ forReview: true })));
        break;
      case 'review': {
        if (s.pull) {
          const p = el('p');
          const a = link('See it being reviewed', s.pull);
          a.rel = 'noopener';
          p.append(a, document.createTextNode('. You don’t need an account to read it.'));
          li.append(p);
        } else li.append(el('p', null, 'A person looks at it next.'));
        break;
      }
      case 'listed':
        if (s.entry) {
          const p = el('p');
          p.append(link('See it in the gallery', 'view.html?id=' + encodeURIComponent(s.entry)));
          li.append(p);
        }
        break;
      case 'declined': {
        // Its pull request was closed without a merge. The page has no reason to give: a reviewer says that in person.
        const p = el('p');
        p.append(document.createTextNode('It was looked at and closed without being listed. If you don’t know why, ask on the '),
          link('Scarlett Discord', DISCORD), document.createTextNode('.'));
        li.append(p);
        if (s.pull) {
          const where = el('p');
          const a = link('See where it was reviewed', s.pull);
          a.rel = 'noopener';
          where.append(a, document.createTextNode('. The reviewer may have left a note there.'));
          li.append(where);
        }
        li.append(button('Send a corrected file', () => openForm({ corrected: true })));
        break;
      }
      case 'failed':
        li.append(el('p', null, 'That is a fault on the catalogue’s side, not in your theme. Send it again in a little while.'));
        break;
    }
    if (s.updated) li.append(el('p', 'when', 'Last change ' + new Date(s.updated * 1000).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })));
    return li;
  }

  /** The line under "Signed in as": the Creator role in the Scarlett Discord, once the service has something to say. */
  function drawCreator() {
    const line = $('creator');
    line.hidden = !creator;
    line.classList.toggle('is-given', creator === 'given');
    if (creator === 'given') line.replaceChildren(document.createTextNode('You have the Creator role in the Scarlett Discord.'));
    else if (creator === 'join') {
      line.replaceChildren(document.createTextNode('The Creator role is yours once this account is in the '),
        link('Scarlett Discord', DISCORD), document.createTextNode(': join, then open this page again.'));
    }
  }
  /** Asked again when a theme has just gone on to review: that is the moment the service gives the role. */
  function refreshCreator() {
    if (!config.creatorRole || creator === 'given') return;
    api('GET', '/submissions').then(answer => { creator = C.readCreator(answer && answer.creator); drawCreator(); }).catch(() => {});
  }

  function drawSubs() {
    $('status').hidden = !subs.length;
    $('subs').replaceChildren(...subs.map(item));
  }

  // While anything is checking, ask every 10 seconds; not while the tab is hidden, and not for more than 30 minutes.
  let timer = null, pollStart = 0;
  const checking = () => subs.some(s => s.state === 'checking');
  function stopPolling() { clearTimeout(timer); timer = null; }
  function startPolling(fresh) {
    if (fresh) { pollStart = 0; gaveUp = false; }
    stopPolling();
    if (!checking() || gaveUp || document.hidden || !token()) return;
    if (!pollStart) pollStart = Date.now();
    timer = setTimeout(poll, 10000);
  }
  async function poll() {
    if (Date.now() - pollStart > 30 * 60 * 1000) { gaveUp = true; drawSubs(); return; }
    const news = [];
    let sentOn = false;
    for (const s of subs.filter(x => x.state === 'checking')) {
      let fresh;
      try { fresh = readStatus(await api('GET', `/submissions/${s.id}`)); }
      catch (failure) { if (failure.handled) return; continue; }
      if (!fresh) continue;
      if (!fresh.entry) fresh.entry = s.entry;
      if (!fresh.version) fresh.version = s.version;
      subs = subs.map(x => x.id === s.id ? fresh : x);
      if (fresh.state !== 'checking') news.push(`${fresh.entry || 'Your theme'}: ${WORDS[fresh.state].replace('…', '')}.`);
      if (fresh.state === 'review' || fresh.state === 'listed') sentOn = true;
    }
    drawSubs();
    if (sentOn) refreshCreator();
    if (news.length) $('news').textContent = news.join(' ');
    startPolling();
  }
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) stopPolling();
    else if (checking() && !gaveUp && token()) { if (!pollStart) pollStart = Date.now(); stopPolling(); poll(); }
  });

  start();
})();
