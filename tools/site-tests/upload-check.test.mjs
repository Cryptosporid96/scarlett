// Tests for docs/assets/upload-check.js, the upload page's quick check. Run: node --test tools/site-tests/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { deflateRawSync, crc32 } from 'node:zlib';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const docs = new URL('../../docs/', import.meta.url);
await import(new URL('assets/upload-check.js', docs));
const C = globalThis.ScarlettUploadCheck;
const schemas = {
  manifest: JSON.parse(readFileSync(fileURLToPath(new URL('theme-schema/manifest.schema.json', docs)))),
  theme: JSON.parse(readFileSync(fileURLToPath(new URL('theme-schema/theme.schema.json', docs)))),
};

/**
 * A ZIP built by hand. Each entry: {name, data (string or bytes), method: 0|8, flags, size (declared unpacked size),
 * unix (mode bits)}.
 */
function zip(entries) {
  const locals = [], centrals = [];
  let offset = 0;
  for (const e of entries) {
    const data = typeof e.data === 'string' ? Buffer.from(e.data) : Buffer.from(e.data ?? []);
    const method = e.method ?? 8;
    const packed = method === 8 ? deflateRawSync(data) : data;
    const name = Buffer.from(e.name);
    const crc = e.crc ?? crc32(data);
    const size = e.size ?? data.length;
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0); local.writeUInt16LE(20, 4); local.writeUInt16LE(e.flags ?? 0, 6);
    local.writeUInt16LE(method, 8); local.writeUInt32LE(crc, 14); local.writeUInt32LE(packed.length, 18);
    local.writeUInt32LE(size, 22); local.writeUInt16LE(name.length, 26);
    const central = Buffer.alloc(46);
    central.writeUInt32LE(0x02014b50, 0); central.writeUInt16LE(e.unix ? 0x0314 : 20, 4); central.writeUInt16LE(20, 6);
    central.writeUInt16LE(e.flags ?? 0, 8); central.writeUInt16LE(method, 10); central.writeUInt32LE(crc, 16);
    central.writeUInt32LE(packed.length, 20); central.writeUInt32LE(size, 24); central.writeUInt16LE(name.length, 28);
    central.writeUInt32LE(e.unix ? (e.unix << 16) >>> 0 : 0, 38); central.writeUInt32LE(offset, 42);
    locals.push(local, name, packed);
    centrals.push(central, name);
    offset += 30 + name.length + packed.length;
  }
  const cd = Buffer.concat(centrals);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(entries.length, 8); end.writeUInt16LE(entries.length, 10);
  end.writeUInt32LE(cd.length, 12); end.writeUInt32LE(offset, 16);
  return new Uint8Array(Buffer.concat([...locals, cd, end]));
}

const manifest = over => JSON.stringify({ schemaVersion: 1, kind: 'theme', apiVersion: 1, id: 'maker.midnight', name: 'Midnight', version: '1.2.0', theme: 'theme.json', ...over });
const theme = JSON.stringify({ apiVersion: 1, colors: { background: '#101010' } });
const good = (over, method = 8) => zip([{ name: 'manifest.json', data: manifest(over), method }, { name: 'theme.json', data: theme, method }]);
const check = (bytes, options = {}) => C.checkTheme(bytes, { schemas, ...options });

test('a stored theme passes', async () => {
  const r = await check(good({}, 0));
  assert.deepEqual(r.problems, []);
  assert.equal(r.manifest.id, 'maker.midnight');
});

test('a deflated theme passes and its files read back', async () => {
  const r = await C.readZip(good({}));
  assert.equal(r.folder, null);
  assert.equal(new TextDecoder().decode(r.files.get('theme.json')), theme);
  assert.deepEqual((await check(good({}))).problems, []);
});

test('one wrapping folder is dropped, with folder entries and __MACOSX ignored', async () => {
  const bytes = zip([
    { name: 'Midnight/', data: '', method: 0 },
    { name: 'Midnight/manifest.json', data: manifest() },
    { name: 'Midnight/theme.json', data: theme },
    { name: '__MACOSX/Midnight/._theme.json', data: 'x' },
  ]);
  const r = await C.readZip(bytes);
  assert.equal(r.folder, 'Midnight');
  assert.deepEqual([...r.files.keys()].sort(), ['manifest.json', 'theme.json']);
  assert.deepEqual((await check(bytes)).problems, []);
});

test('two top folders are not unwrapped', async () => {
  const bytes = zip([{ name: 'a/manifest.json', data: manifest() }, { name: 'b/theme.json', data: theme }]);
  const r = await check(bytes);
  assert.match(r.problems[0], /no manifest\.json/);
});

test('a missing manifest is named', async () => {
  const r = await check(zip([{ name: 'theme.json', data: theme }]));
  assert.equal(r.problems.length, 1);
  assert.match(r.problems[0], /no manifest\.json/);
});

test('bad JSON is named', async () => {
  const r = await check(zip([{ name: 'manifest.json', data: '{"id": ' }, { name: 'theme.json', data: theme }]));
  assert.match(r.problems[0], /manifest\.json isn’t valid JSON/);
});

test('a bad id, a missing name and a bad version each get the catalogue’s sentence', async () => {
  const r = await check(good({ id: 'Midnight', name: ' ', version: 'v1' }));
  assert.equal(r.problems.length, 3);
  assert.match(r.problems[0], /must be at most 64 characters/);
  assert.match(r.problems[1], /needs a name/);
  assert.match(r.problems[2], /two to four numbers/);
  assert.match((await check(good({ id: 'a.' + 'b'.repeat(63) }))).problems[0], /at most 64/);
});

test('reserved ids are refused', async () => {
  assert.match((await check(good({ id: 'scarlett.night' }))).problems[0], /belong to Scarlett’s own themes/);
  assert.match((await check(good({ id: 'example.night' }))).problems[0], /IDs starting example\./);
  assert.match((await check(good({ id: 'scarlett-samples.night' }))).problems[0], /IDs starting scarlett-samples\./);
});

test('the version must be above the listed one', async () => {
  const index = { entries: [{ kind: 'theme', id: 'maker.midnight', version: '1.2' }] };
  assert.match((await check(good({ version: '1.2.0' }), { index })).problems[0], /already lists maker\.midnight at version 1\.2/);
  assert.match((await check(good({ version: '1.1.9' }), { index })).problems[0], /raise the version/);
  assert.deepEqual((await check(good({ version: '1.10' }), { index })).problems, []);
  assert.deepEqual((await check(good({}), { index: { entries: [{ kind: 'plugin', id: 'maker.midnight', version: '9.0' }] } })).problems, []);
  assert.equal(C.compareVersions('1.10.0', '1.9.9'), 1);
  assert.equal(C.compareVersions('2.0', '2.0.0.0'), 0);
  assert.equal(C.compareVersions('0.9', '1.0'), -1);
});

test('an entry whose header lies about its size is stopped while it is unpacked', async () => {
  const big = 'x'.repeat(600 * 1024);
  const bytes = zip([{ name: 'manifest.json', data: manifest() }, { name: 'theme.json', data: big, size: 100 }]);
  await assert.rejects(C.readZip(bytes), e => e instanceof C.Refused && /theme\.json is larger than 512 KiB/.test(e.message));
  assert.match((await check(bytes)).problems[0], /larger than 512 KiB/);
});

test('an honest oversized entry and an oversized total are refused', async () => {
  await assert.rejects(C.readZip(zip([{ name: 'a.json', data: 'x'.repeat(513 * 1024) }])), /larger than 512 KiB/);
  const many = Array.from({ length: 9 }, (_, i) => ({ name: `f${i}.json`, data: 'y'.repeat(500 * 1024) }));
  await assert.rejects(C.readZip(zip(many)), /add up to more than 4 MiB/);
});

test('an encrypted entry is refused', async () => {
  await assert.rejects(C.readZip(zip([{ name: 'manifest.json', data: manifest(), flags: 1 }])), /encrypted/);
});

test('names leaving the folder, absolute names and backslashes are refused', async () => {
  await assert.rejects(C.readZip(zip([{ name: '../manifest.json', data: manifest() }])), /leads outside/);
  await assert.rejects(C.readZip(zip([{ name: 'a/../../x.json', data: '{}' }])), /leads outside/);
  await assert.rejects(C.readZip(zip([{ name: '/manifest.json', data: manifest() }])), /absolute path/);
  await assert.rejects(C.readZip(zip([{ name: 'C:/manifest.json', data: manifest() }])), /absolute path/);
  await assert.rejects(C.readZip(zip([{ name: 'a\\manifest.json', data: manifest() }])), /backslashes/);
});

test('a link is refused', async () => {
  await assert.rejects(C.readZip(zip([{ name: 'manifest.json', data: 'theme.json', unix: 0o120777 }])), /holds a link/);
});

test('a truncated or damaged file is refused', async () => {
  const bytes = good({});
  await assert.rejects(C.readZip(bytes.subarray(0, bytes.length - 10)), /isn’t a ZIP archive, or it is damaged/);
  await assert.rejects(C.readZip(bytes.subarray(0, 40)), /damaged/);
  await assert.rejects(C.readZip(new Uint8Array(5)), /damaged/);
  const wrongCrc = zip([{ name: 'manifest.json', data: manifest(), crc: 1234 }]);
  await assert.rejects(C.readZip(wrongCrc), /damaged/);
  // Deflated bytes spoiled: the central directory is intact, the data isn’t.
  const cut = zip([{ name: 'manifest.json', data: manifest() }]);
  cut[45] ^= 0xff; cut[46] ^= 0xff;
  await assert.rejects(C.readZip(cut), /damaged/);
});

test('ZIP64 is refused', async () => {
  const bytes = good({});
  const view = new DataView(bytes.buffer);
  view.setUint32(bytes.length - 22 + 16, 0xffffffff, true);
  await assert.rejects(C.readZip(bytes), /ZIP64/);
});

test('the schemas catch unknown keys and bad colours', async () => {
  const r = await check(zip([
    { name: 'manifest.json', data: manifest({ colour: 'red', kind: 'plugin' }) },
    { name: 'theme.json', data: JSON.stringify({ apiVersion: 1, colors: { background: 'red' } }) },
  ]));
  assert.ok(r.problems.some(p => /manifest\.json has colour, which Scarlett doesn’t know/.test(p)), r.problems.join('\n'));
  assert.ok(r.problems.some(p => /kind must be "theme"/.test(p)));
  assert.ok(r.problems.some(p => /In theme\.json, colors\.background isn’t written the way Scarlett expects/.test(p)));
});

test('the theme file the manifest names must be there', async () => {
  const r = await check(zip([{ name: 'manifest.json', data: manifest({ theme: 'look.json' }) }, { name: 'theme.json', data: theme }]));
  assert.match(r.problems[0], /names look\.json as the theme definition/);
});

test('a file over the cap is refused before it is read', async () => {
  assert.match((await check(good({}), { cap: 100 })).problems[0], /larger than 0 MiB/);
});

const png = width => {
  const b = Buffer.alloc(33);
  Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]).copy(b);
  b.writeUInt32BE(13, 8); b.write('IHDR', 12); b.writeUInt32BE(width, 16); b.writeUInt32BE(360, 20);
  return new Uint8Array(b);
};
const jpeg = width => {
  // SOI, an APP0 segment, then SOF0 with height 400 and the width.
  const app0 = [0xff, 0xe0, 0x00, 0x10, ...Buffer.from('JFIF\0'), 1, 1, 0, 0, 1, 0, 1, 0, 0];
  const sof = [0xff, 0xc0, 0x00, 0x11, 8, 0x01, 0x90, width >> 8, width & 0xff, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];
  return new Uint8Array([0xff, 0xd8, ...app0, ...sof, 0xff, 0xd9]);
};

test('pictures are told apart by their first bytes', () => {
  assert.equal(C.sniffPicture(png(800)), 'image/png');
  assert.equal(C.sniffPicture(jpeg(800)), 'image/jpeg');
  assert.equal(C.sniffPicture(new TextEncoder().encode('GIF89a......')), null);
  assert.equal(C.sniffPicture(new Uint8Array([0xff, 0xd8])), null);
  assert.equal(C.pictureWidth(png(1280)), 1280);
  assert.equal(C.pictureWidth(jpeg(1920)), 1920);
});

test('screenshots: kind, size and width', () => {
  assert.deepEqual(C.checkShot(png(1280), 1).problems, []);
  assert.equal(C.checkShot(png(1280), 1).type, 'image/png');
  assert.match(C.checkShot(new TextEncoder().encode('RIFF....WEBP'), 2).problems[0], /Screenshot 2 isn’t a PNG or JPEG/);
  assert.match(C.checkShot(jpeg(320), 3).problems[0], /320 pixels wide/);
  assert.match(C.checkShot(png(1280), 1, 10).problems[0], /larger than 0 MiB/);
});

test('the Creator role: only the two things the service can say are read', () => {
  assert.equal(C.readCreator('given'), 'given');
  assert.equal(C.readCreator('join'), 'join');
  for (const other of [null, undefined, '', 'GIVEN', 'failed', 'misconfigured', true, 1, {}, ['given']]) assert.equal(C.readCreator(other), null);
});

test('every state of an upload has its words and its card on the page', () => {
  const page = readFileSync(fileURLToPath(new URL('assets/upload.js', docs)), 'utf8');
  const from = page.indexOf('const WORDS = {');
  const words = page.slice(from, page.indexOf('};', from));
  assert.ok(C.STATES.includes('declined'));
  for (const state of C.STATES) {
    assert.match(words, new RegExp(`\\b${state}: '`), `no words for ${state}`);
    // A state with no card of its own would show a bare heading and nothing to do next.
    assert.match(page, new RegExp(`case '${state}':`), `no card for ${state}`);
  }
});

test('the stand-in service plays every state the page knows', () => {
  const mock = readFileSync(fileURLToPath(new URL('../tools/site-tests/mock-service.mjs', docs)), 'utf8');
  for (const state of C.STATES) assert.match(mock, new RegExp(`status\\('${state}'`), `the stand-in has no ${state} upload`);
});
