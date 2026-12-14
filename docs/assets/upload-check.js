// The upload page's quick check (docs/themes/upload.html): reads a theme file and its screenshots in the browser
// before anything is sent, with the catalogue's own limits, and says in plain sentences what it found.
// No page, no DOM: upload.js uses it in the browser, tools/site-tests/ loads it in Node. Everything here treats the
// files as hostile: the ZIP is read entry by entry with its sizes checked while it is unpacked, never trusted.
(() => {
  const KiB = 1024, MiB = 1024 * KiB;
  const MAX_ENTRY = 512 * KiB, MAX_TOTAL = 4 * MiB, MAX_ENTRIES = 512, MAX_NAME = 200;
  // The catalogue's rules (tools/cat/common.py in scarlett-catalogue).
  const ID_RE = /^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+(-[a-z0-9]+)*)+$/;
  const VERSION_RE = /^[0-9]+(\.[0-9]+){1,3}$/;
  const RESERVED = 'scarlett.', OWNER_ONLY = ['example.', 'scarlett-samples.'];
  const MIN_WIDTH = 640;

  /** A problem that stops the reading of a file; the message is a sentence for the maker. */
  class Refused extends Error {}

  const CRC = new Uint32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    CRC[n] = c >>> 0;
  }
  const crc32 = bytes => {
    let c = 0xffffffff;
    for (let i = 0; i < bytes.length; i++) c = CRC[(c ^ bytes[i]) & 0xff] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  };

  const plain = name => [...name].map(ch => ch >= ' ' && ch <= '~' ? ch : '?').join('').slice(0, 80);
  const damaged = 'The file isn’t a ZIP archive, or it is damaged. Zip your theme’s folder again, or export it from Scarlett again.';
  const zip64 = 'The ZIP is in the ZIP64 format, which a theme doesn’t need. Zip the theme again as a plain ZIP.';

  /** Unpacks deflated bytes a little at a time, refusing as soon as the output passes `limit`. */
  async function inflate(data, limit, path) {
    const stream = new DecompressionStream('deflate-raw');
    const writer = stream.writable.getWriter(), reader = stream.readable.getReader();
    let stop = false;
    const feed = (async () => {
      for (let i = 0; i < data.length && !stop; i += 4096) await writer.write(data.subarray(i, i + 4096));
      if (!stop) await writer.close();
    })().catch(() => {});
    const chunks = [];
    let size = 0;
    try {
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        size += value.length;
        if (size > limit) throw new Refused(`${path} is larger than ${limit / KiB} KiB, the most one file may be.`);
        chunks.push(value);
      }
    } catch (error) {
      stop = true;
      reader.cancel().catch(() => {});
      writer.abort().catch(() => {});
      if (error instanceof Refused) throw error;
      throw new Refused(`${path} couldn’t be read from the ZIP: it is damaged or packed in an unusual way. Zip the theme again as a plain ZIP.`);
    }
    await feed;
    const out = new Uint8Array(size);
    let at = 0;
    for (const c of chunks) { out.set(c, at); at += c.length; }
    return out;
  }

  /**
   * Reads a ZIP held in memory. Gives {files: Map(path → bytes), folder: the one wrapping folder dropped, or null}.
   * Throws Refused. Stored and deflated entries only; no encryption, no ZIP64, no links, no paths leaving the folder.
   */
  async function readZip(input, limits = {}) {
    const bytes = input instanceof Uint8Array ? input : new Uint8Array(input);
    const maxEntry = limits.entry || MAX_ENTRY, maxTotal = limits.total || MAX_TOTAL;
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    const u16 = at => view.getUint16(at, true), u32 = at => view.getUint32(at, true);

    // The end of the central directory: the last signature whose comment runs exactly to the end.
    let eocd = -1;
    for (let at = bytes.length - 22; at >= Math.max(0, bytes.length - 22 - 0xffff); at--) {
      if (u32(at) === 0x06054b50 && at + 22 + u16(at + 20) === bytes.length) { eocd = at; break; }
    }
    if (eocd < 0) throw new Refused(damaged);
    const count = u16(eocd + 10), cdSize = u32(eocd + 12), cdOffset = u32(eocd + 16);
    if ((eocd >= 20 && u32(eocd - 20) === 0x07064b50) || count === 0xffff || cdSize === 0xffffffff || cdOffset === 0xffffffff)
      throw new Refused(zip64);
    if (u16(eocd + 4) !== 0 || u16(eocd + 6) !== 0 || u16(eocd + 8) !== count) throw new Refused('The ZIP is split over several files. Zip the theme as one file.');
    if (cdOffset + cdSize > eocd) throw new Refused(damaged);
    if (count > MAX_ENTRIES) throw new Refused(`The ZIP holds ${count} entries; at most ${MAX_ENTRIES} are read.`);

    const decoder = new TextDecoder('utf-8');
    const kept = [], seen = new Set();
    let at = cdOffset, total = 0;
    for (let i = 0; i < count; i++) {
      if (at + 46 > cdOffset + cdSize || u32(at) !== 0x02014b50) throw new Refused(damaged);
      const made = u16(at + 4) >> 8, flags = u16(at + 8), method = u16(at + 10), crc = u32(at + 16);
      const packed = u32(at + 20), unpacked = u32(at + 24), nameLength = u16(at + 28);
      const extraLength = u16(at + 30), commentLength = u16(at + 32), external = u32(at + 38), local = u32(at + 42);
      if (at + 46 + nameLength > cdOffset + cdSize) throw new Refused(damaged);
      const raw = decoder.decode(bytes.subarray(at + 46, at + 46 + nameLength));
      at += 46 + nameLength + extraLength + commentLength;

      if (flags & 0x41 || method === 99) throw new Refused('The ZIP has an encrypted file. Zip the theme without a password.');
      if (packed === 0xffffffff || unpacked === 0xffffffff || local === 0xffffffff) throw new Refused(zip64);
      const mode = (external >>> 16) & 0xf000;
      if (((made === 3 || made === 19) && mode !== 0 && mode !== 0x8000 && mode !== 0x4000) || external & 0x400)
        throw new Refused('The ZIP holds a link. Zip the theme’s files themselves.');
      if (/[\u0000-\u001f\u007f]/.test(raw)) throw new Refused('A file in the ZIP has a control character in its name. Rename it.');
      if (raw.includes('\\')) throw new Refused(`The file name “${plain(raw)}” uses backslashes. Pack the theme with forward slashes.`);
      if (raw.length > MAX_NAME) throw new Refused(`A file name in the ZIP is longer than ${MAX_NAME} characters. Shorten it.`);
      if (raw.startsWith('/') || /^[A-Za-z]:/.test(raw)) throw new Refused(`The file name “${plain(raw)}” is an absolute path. Zip the theme’s files with relative names.`);
      const folder = raw.endsWith('/');
      const path = raw.replace(/\/+$/, '');
      const segments = path.split('/');
      if (path && segments.some(s => s === '' || s === '..'))
        throw new Refused(`The file name “${plain(raw)}” leads outside the theme’s folder. Use relative names without “..”.`);
      if (folder || !path) continue;
      // What the catalogue leaves out of an upload anyway.
      if (segments[0] === '__MACOSX' || segments.some(s => s.startsWith('.'))) continue;
      if (seen.has(path.toLowerCase())) throw new Refused(`Two files in the ZIP are both named ${plain(path)} once letter case is set aside. Give each its own name.`);
      seen.add(path.toLowerCase());
      if (method !== 0 && method !== 8) throw new Refused(`${plain(path)} is packed in a way the catalogue doesn’t read. Zip the theme again as a plain ZIP.`);
      if (unpacked > maxEntry || (method === 0 && packed > maxEntry))
        throw new Refused(`${plain(path)} is larger than ${maxEntry / KiB} KiB, the most one file may be.`);

      if (local + 30 > bytes.length || u32(local) !== 0x04034b50) throw new Refused(damaged);
      const start = local + 30 + u16(local + 26) + u16(local + 28);
      if (start + packed > bytes.length) throw new Refused(damaged);
      const data = bytes.subarray(start, start + packed);
      const content = method === 0 ? data.slice() : await inflate(data, maxEntry, plain(path));
      if (crc32(content) !== crc || content.length !== unpacked)
        throw new Refused(`${plain(path)} couldn’t be read from the ZIP: it is damaged. Zip the theme again.`);
      total += content.length;
      if (total > maxTotal) throw new Refused(`The theme’s files add up to more than ${maxTotal / MiB} MiB.`);
      kept.push([path, content]);
    }

    // One folder around everything is dropped, as the catalogue does when it repacks a theme.
    let wrapped = null;
    if (kept.length && !kept.some(([p]) => p === 'manifest.json')) {
      const firsts = new Set(kept.map(([p]) => p.split('/')[0]));
      const only = [...firsts][0];
      if (firsts.size === 1 && kept.every(([p]) => p.includes('/')) && kept.some(([p]) => p === only + '/manifest.json')) {
        wrapped = only;
        for (const item of kept) item[0] = item[0].slice(only.length + 1);
      }
    }
    return { files: new Map(kept), folder: wrapped };
  }

  /** -1, 0 or 1, comparing dotted versions number by number, missing parts as 0. */
  function compareVersions(a, b) {
    const pa = String(a).split('.').map(Number), pb = String(b).split('.').map(Number);
    for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
      const x = pa[i] || 0, y = pb[i] || 0;
      if (x !== y) return x < y ? -1 : 1;
    }
    return 0;
  }

  const parseJson = (bytes, name) => {
    let source;
    try { source = new TextDecoder('utf-8', { fatal: true }).decode(bytes).replace(/^﻿/, ''); }
    catch { throw new Refused(`${name} isn’t UTF-8 text.`); }
    try { return JSON.parse(source); }
    catch (error) { throw new Refused(`${name} isn’t valid JSON: ${String(error.message).slice(0, 120)}`); }
  };

  /** The catalogue's sentences for the manifest's id, name and version. Gives a list of problems. */
  function checkIdentity(manifest) {
    const problems = [];
    const id = manifest.id, version = manifest.version;
    if (typeof id !== 'string' || id.length > 64 || !ID_RE.test(id))
      problems.push('The id in manifest.json must be at most 64 characters: lower-case letters, digits and dashes, in two or more parts joined by dots, such as yourname.midnight.');
    else if (id.startsWith(RESERVED))
      problems.push('IDs starting scarlett. belong to Scarlett’s own themes. Choose an id of your own in manifest.json, such as yourname.midnight.');
    else if (OWNER_ONLY.some(p => id.startsWith(p)))
      problems.push(`IDs starting ${id.split('.')[0]}. are kept for the guides’ examples and Scarlett’s samples. Choose an id of your own in manifest.json, such as yourname.midnight.`);
    if (typeof manifest.name !== 'string' || !/\S/.test(manifest.name)) problems.push('manifest.json needs a name: the theme’s name as players see it.');
    if (typeof version !== 'string' || version.length > 40 || !VERSION_RE.test(version))
      problems.push('The version in manifest.json must be two to four numbers joined by dots, such as 1.0.0.');
    return problems;
  }

  /** A problem when the public index already lists this id at the same or a higher version, else null. */
  function checkAgainstIndex(manifest, index) {
    if (!index || !Array.isArray(index.entries) || typeof manifest.id !== 'string' || typeof manifest.version !== 'string' || !VERSION_RE.test(manifest.version)) return null;
    const listed = index.entries.find(e => e && e.kind === 'theme' && e.id === manifest.id);
    if (!listed || typeof listed.version !== 'string' || !VERSION_RE.test(listed.version)) return null;
    return compareVersions(manifest.version, listed.version) > 0 ? null
      : `The catalogue already lists ${manifest.id} at version ${listed.version}. To send a new version, raise the version in manifest.json above ${listed.version}.`;
  }

  // ---- JSON Schema, only the keywords the site's manifest and theme schemas use (draft-07, no $ref) ----
  const TYPES = { object: 'an object', array: 'a list', string: 'text', integer: 'a whole number', number: 'a number', boolean: 'true or false', null: 'null' };
  const isType = (v, t) => t === 'object' ? v !== null && typeof v === 'object' && !Array.isArray(v)
    : t === 'array' ? Array.isArray(v) : t === 'integer' ? Number.isInteger(v) : t === 'null' ? v === null : typeof v === t;
  const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
  const show = v => JSON.stringify(v).slice(0, 40);

  /** Sentences for each way `value` breaks `schema`; `file` names the file, `path` the place inside it. */
  function validate(schema, value, file, path = '', out = []) {
    if (schema === true || schema == null) return out;
    const at = path ? `In ${file}, ${path}` : file;
    if (schema === false) { out.push(`${at} isn’t allowed.`); return out; }
    if (schema.type) {
      const types = [].concat(schema.type);
      if (!types.some(t => isType(value, t))) { out.push(`${at} must be ${types.map(t => TYPES[t] || t).join(' or ')}.`); return out; }
    }
    if ('const' in schema && !same(schema.const, value)) out.push(`${at} must be ${show(schema.const)}.`);
    if (schema.enum && !schema.enum.some(e => same(e, value))) out.push(`${at} must be one of ${schema.enum.map(show).join(', ')}.`);
    if (typeof value === 'string') {
      const length = [...value].length;
      if (schema.minLength != null && length < schema.minLength) out.push(schema.minLength === 1 ? `${at} must not be empty.` : `${at} must be at least ${schema.minLength} characters.`);
      if (schema.maxLength != null && length > schema.maxLength) out.push(`${at} must be at most ${schema.maxLength} characters.`);
      if (schema.pattern && !new RegExp(schema.pattern, 'u').test(value)) out.push(`${at} isn’t written the way Scarlett expects (${show(value)}).`);
    }
    if (typeof value === 'number') {
      if (schema.minimum != null && value < schema.minimum) out.push(`${at} must be at least ${schema.minimum}.`);
      if (schema.maximum != null && value > schema.maximum) out.push(`${at} must be at most ${schema.maximum}.`);
    }
    if (isType(value, 'object')) {
      for (const key of schema.required || []) if (!(key in value)) out.push(`${path ? `In ${file}, ${path}` : file} needs ${key}.`);
      const props = schema.properties || {};
      for (const [key, v] of Object.entries(value)) {
        const sub = path ? `${path}.${key}` : key;
        if (Object.prototype.hasOwnProperty.call(props, key)) validate(props[key], v, file, sub, out);
        else if (schema.additionalProperties === false) out.push(`${at} has ${key}, which Scarlett doesn’t know.`);
        else if (schema.additionalProperties) validate(schema.additionalProperties, v, file, sub, out);
      }
    }
    if (Array.isArray(value) && schema.items) value.forEach((v, i) => validate(schema.items, v, file, `${path}[${i}]`, out));
    if (schema.allOf) for (const s of schema.allOf) validate(s, value, file, path, out);
    if (schema.anyOf && !schema.anyOf.some(s => validate(s, value, file, path).length === 0)) out.push(`${at} isn’t one of the forms allowed there.`);
    if (schema.oneOf && schema.oneOf.filter(s => validate(s, value, file, path).length === 0).length !== 1) out.push(`${at} isn’t one of the forms allowed there.`);
    if (schema.not && validate(schema.not, value, file, path).length === 0) out.push(`${at} has a value that isn’t allowed there.`);
    return out;
  }

  const atMost = (list, n = 8) => list.length > n ? [...list.slice(0, n), `…and ${list.length - n} more like these.`] : list;

  /**
   * The whole quick check of a theme file. options: {cap: largest file in bytes, index: the public index or null,
   * schemas: {manifest, theme} or null}. Gives {problems: [sentences], manifest: the parsed manifest or null}.
   */
  async function checkTheme(input, options = {}) {
    const bytes = input instanceof Uint8Array ? input : new Uint8Array(input);
    const cap = options.cap || 1 * MiB;
    if (bytes.length > cap) return { problems: [`The theme file is larger than ${Math.floor(cap / MiB)} MiB. A theme is a few KiB of JSON; zip only the theme’s own folder.`], manifest: null };
    let zip;
    try { zip = await readZip(bytes); }
    catch (error) {
      if (error instanceof Refused) return { problems: [error.message], manifest: null };
      throw error;
    }
    const manifestBytes = zip.files.get('manifest.json');
    if (!manifestBytes) return { problems: ['There is no manifest.json at the top of the ZIP, or inside one folder at its top. Zip the theme’s own folder, the one that holds manifest.json.'], manifest: null };
    let manifest;
    try { manifest = parseJson(manifestBytes, 'manifest.json'); }
    catch (error) { return { problems: [error.message], manifest: null }; }
    if (!isType(manifest, 'object')) return { problems: ['manifest.json must hold one JSON object.'], manifest: null };
    const problems = checkIdentity(manifest);
    const listed = checkAgainstIndex(manifest, options.index);
    if (listed) problems.push(listed);
    const schemas = options.schemas || {};
    // id, name and version already have the catalogue's own sentences above.
    if (schemas.manifest) problems.push(...atMost(validate(schemas.manifest, manifest, 'manifest.json').filter(p => !/^In manifest\.json, (id|name|version) /.test(p))));

    const themePath = typeof manifest.theme === 'string' && manifest.theme ? manifest.theme.replace(/^\.\//, '') : 'theme.json';
    const themeBytes = zip.files.get(themePath);
    if (!themeBytes) problems.push(`manifest.json names ${plain(themePath)} as the theme definition, but the ZIP has no such file next to manifest.json.`);
    else {
      try {
        const theme = parseJson(themeBytes, plain(themePath));
        if (schemas.theme) problems.push(...atMost(validate(schemas.theme, theme, plain(themePath))));
      } catch (error) { problems.push(error.message); }
    }
    return { problems, manifest };
  }

  /** "image/png", "image/jpeg" or null, from the first bytes. */
  function sniffPicture(bytes) {
    if (bytes.length >= 8 && [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a].every((b, i) => bytes[i] === b)) return 'image/png';
    if (bytes.length >= 3 && bytes[0] === 0xff && bytes[1] === 0xd8 && bytes[2] === 0xff) return 'image/jpeg';
    return null;
  }

  /** The width written in a PNG's or JPEG's header, or 0 when it can't be found. */
  function pictureWidth(bytes) {
    const type = sniffPicture(bytes);
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    if (type === 'image/png') return bytes.length >= 24 ? view.getUint32(16) : 0;
    if (type !== 'image/jpeg') return 0;
    let at = 2;
    while (at + 9 < bytes.length) {
      if (bytes[at] !== 0xff) return 0;
      const marker = bytes[at + 1];
      if (marker === 0xff) { at++; continue; }
      if (marker === 0x01 || (marker >= 0xd0 && marker <= 0xd8)) { at += 2; continue; }
      if (marker >= 0xc0 && marker <= 0xcf && ![0xc4, 0xc8, 0xcc].includes(marker)) return view.getUint16(at + 7);
      at += 2 + view.getUint16(at + 2);
    }
    return 0;
  }

  /** Problems with screenshot `n` (its bytes) that show before it is decoded. Gives {problems, type}. */
  function checkShot(bytes, n, cap = 2 * MiB) {
    const name = `Screenshot ${n}`;
    const type = sniffPicture(bytes);
    if (!type) return { problems: [`${name} isn’t a PNG or JPEG picture.`], type: null };
    if (bytes.length > cap) return { problems: [`${name} is larger than ${Math.floor(cap / MiB)} MiB. Send a smaller picture, or save it as JPEG.`], type };
    const width = pictureWidth(bytes);
    if (width && width < MIN_WIDTH) return { problems: [`${name} is ${width} pixels wide; a screenshot must be at least ${MIN_WIDTH} wide.`], type };
    return { problems: [], type };
  }

  // ---- What the upload service says ----
  /** The states an upload can be in. One the page doesn't know is left out of the list of uploads. */
  const STATES = ['draft', 'checking', 'problems', 'passed', 'review', 'listed', 'declined', 'failed'];
  /**
   * The service's word on the Creator role in the Scarlett Discord: "given", "join" (it is the maker's once they are
   * a member of the server) or nothing to say.
   */
  const readCreator = value => (value === 'given' || value === 'join' ? value : null);

  globalThis.ScarlettUploadCheck = {
    Refused, readZip, checkTheme, checkIdentity, checkAgainstIndex, compareVersions, validate,
    sniffPicture, pictureWidth, checkShot, crc32, MIN_WIDTH, ID_RE, VERSION_RE, STATES, readCreator,
  };
})();
