// A stand-in for the upload service, to click through docs/themes/upload.html: node tools/site-tests/mock-service.mjs [port=8790] [site=http://localhost:8780]
// Serve docs/ on the site's port (python3 -m http.server 8780 -d docs), open <site>/themes/upload.html?service=http://localhost:8790, switch cases at <mock>/_mode.
import { createServer } from 'node:http';
import { randomBytes } from 'node:crypto';

const port = Number(process.argv[2] || 8790);
const site = new URL(process.argv[3] || 'http://localhost:8780').origin;
const page = `${site}/themes/upload.html?service=${encodeURIComponent(`http://localhost:${port}`)}`;
const mode = { config: 'open', login: 'ok', post: 'ok', list: 'all', creator: 'off' };
const MODES = {
  config: ['open', 'closed', 'down', 'slow', 'down-once'], login: ['ok', 'denied', 'failed', 'not-allowed', 'too-new'],
  post: ['ok', 'limit', 'too-large', 'put-fails'], list: ['all', 'none'], creator: ['off', 'given', 'join'],
};
const tokens = new Set();
let left = 3;
const now = () => Math.floor(Date.now() / 1000);
const b64 = s => Buffer.from(s).toString('base64url');
const PULL = 'https://github.com/Eltarras/scarlett-catalogue/pull/42';
const REPORT = 'Problems\n- theme.json: colors.accent "#ff00" is not a colour. Write it as #RRGGBB or #AARRGGBB.\n- Screenshot 1 is 600 pixels wide; a screenshot must be at least 640 wide.\n\n<b>this stays text</b>';
const id = () => randomBytes(16).toString('hex');
const status = (state, over = {}) => ({ id: id(), state, check_only: false, entry: 'maker.midnight', version: '1.0.0', report: null, pull: null, run: null, updated: now() - 3600, ...over });
const canned = () => [
  status('checking', { entry: null, version: null, updated: now() - 60 }),
  status('problems', { report: REPORT }),
  status('passed', { check_only: true, report: 'Passed. Notes for the reviewer: none.' }),
  status('review', { pull: PULL }),
  status('review', { entry: 'maker.dusk', pull: 'https://evil.example/pull/1' }),
  status('listed', { entry: 'scarlett-samples.bottom-header' }),
  status('declined', { entry: 'maker.ember', pull: PULL }),
  status('failed', { run: 'https://github.com/Eltarras/scarlett-catalogue/actions/runs/1' }),
  status('draft', { entry: null, version: null }),
];
let subs = canned();
const sent = new Map();

const send = (res, code, body, headers = {}) => {
  res.writeHead(code, { 'Access-Control-Allow-Origin': site, 'Content-Type': 'application/json', ...headers });
  res.end(body === undefined ? '' : JSON.stringify(body));
};
const fail = (res, code, error, message) => send(res, code, { error, message });
const read = req => new Promise(done => { const parts = []; req.on('data', c => parts.push(c)); req.on('end', () => done(Buffer.concat(parts))); });

createServer(async (req, res) => {
  const url = new URL(req.url, `http://localhost:${port}`);
  const path = url.pathname;
  console.log(req.method, path, req.headers.authorization ? '(signed in)' : '');
  if (req.method === 'OPTIONS') {
    res.writeHead(204, { 'Access-Control-Allow-Origin': site, 'Access-Control-Allow-Headers': 'authorization, content-type', 'Access-Control-Allow-Methods': 'GET, POST, PUT, OPTIONS', 'Access-Control-Max-Age': '600' });
    return res.end();
  }
  if (path === '/_mode') {
    for (const [k, v] of url.searchParams) if (MODES[k] && MODES[k].includes(v)) mode[k] = v;
    if (url.searchParams.has('reset')) { subs = mode.list === 'all' ? canned() : []; left = 3; }
    if (url.searchParams.has('expire')) tokens.clear();
    res.writeHead(200, { 'Content-Type': 'text/plain' });
    return res.end(`mode ${JSON.stringify(mode)}\nset: ${Object.entries(MODES).map(([k, v]) => `${k}=${v.join('|')}`).join('  ')}  reset=1  expire=1\npage: ${page}\n`);
  }
  if (path === '/config') {
    if (mode.config === 'down') return fail(res, 502, 'down', 'Down for the mock.');
    // The first ask fails and the next one answers: the page's one more try at start-up.
    if (mode.config === 'down-once') { mode.config = 'open'; return fail(res, 502, 'down', 'Down once for the mock.'); }
    if (mode.config === 'slow') return setTimeout(() => send(res, 200, {}), 8000);
    return send(res, 200, { open: mode.config === 'open', limits: { account: 3, total: 50 }, caps: { theme: 1048576, shot: 2097152, shots: 5 }, creator_role: mode.creator !== 'off' });
  }
  if (path === '/login') {
    if (mode.login !== 'ok' && mode.login !== 'not-allowed' && mode.login !== 'too-new') { res.writeHead(302, { Location: `${page}#error=${mode.login}` }); return res.end(); }
    const first = b64(JSON.stringify({ v: 1, sub: '1234', name: 'Test maker', exp: now() + 3600 }));
    const token = `${first}.${b64('mock-signature')}`;
    tokens.add(token);
    res.writeHead(302, { Location: `${page}#session=${token}` });
    return res.end();
  }
  const auth = (req.headers.authorization || '').replace(/^Bearer /, '');
  if (!tokens.has(auth)) return fail(res, 401, 'signed-out', 'Sign in again.');
  if (path === '/me' && mode.login === 'too-new') return send(res, 200, { name: 'Test maker', left: 0, allowed: false, reason: 'too-new', message: 'Your Discord account is too new to upload here. It can once it is 7 days old.' });
  if (path === '/me') return send(res, 200, { name: 'Test maker', left, allowed: mode.login !== 'not-allowed' });
  if (path === '/submissions' && req.method === 'GET') return send(res, 200, { submissions: subs, creator: mode.creator === 'off' ? null : mode.creator });
  if (path === '/submissions' && req.method === 'POST') {
    const body = JSON.parse((await read(req)).toString() || '{}');
    if (mode.post === 'limit') return fail(res, 429, 'limit', 'You have started as many uploads as one account can today. Try again tomorrow.');
    if (!body.check_only && !(body.confirm && body.confirm.own && body.confirm.names && body.confirm.rules)) return fail(res, 400, 'confirm', 'Tick the three boxes.');
    const s = status('draft', { entry: null, version: null, check_only: !!body.check_only, updated: now() });
    s.fileName = body.file && body.file.name;
    subs.unshift(s);
    return send(res, 201, { id: s.id });
  }
  const m = path.match(/^\/submissions\/([0-9a-f]{32})(\/theme|\/shots\/(\d)|\/send)?$/);
  const s = m && subs.find(x => x.id === m[1]);
  if (!s) return fail(res, 404, 'not-found', 'No such upload.');
  if (req.method === 'PUT') {
    if (mode.post === 'too-large') return fail(res, 413, 'too-large', 'That file is larger than the service takes.');
    if (mode.post === 'put-fails') return fail(res, 502, 'storage', 'The file couldn’t be stored. Try again in a moment.');
    const bytes = await read(req);
    console.log('  got', bytes.length, 'bytes', req.headers['content-type']);
    return send(res, 204);
  }
  if (m[2] === '/send') {
    // As the service does: a theme sent for review counts against the day, a check-only one doesn't.
    if (!s.check_only) {
      if (left <= 0) return fail(res, 429, 'limit', 'You have sent as many themes as one account can today. You can send more tomorrow.');
      left--;
    }
    s.state = 'checking'; s.updated = now();
    sent.set(s.id, Date.now());
    // Twenty seconds later the checks "finish": a file named *bad* finds problems, a check-only run passes, the rest go to review.
    setTimeout(() => {
      s.updated = now();
      if (/bad/i.test(s.fileName || '')) Object.assign(s, { state: 'problems', report: REPORT });
      else if (s.check_only) Object.assign(s, { state: 'passed', report: 'Passed.' });
      else Object.assign(s, { state: 'review', pull: PULL });
    }, 20000);
    return send(res, 202, { id: s.id, state: 'checking' });
  }
  const { fileName, ...shown } = s;
  return send(res, 200, shown);
}).listen(port, () => console.log(`mock upload service on http://localhost:${port}\nopen ${page}\nswitch cases at http://localhost:${port}/_mode`));
