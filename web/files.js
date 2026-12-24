// files.js (in the worker): the game's files from the player's folder, and its saves.
//
// The page has checked the folder's list, and every file of it is opened before the game starts: looking for a file then asks
// nobody, and one that is missing is found out at once. The game reads synchronously, as on a console, which only a worker
// may do, and a read then holds up the picture. So all that is small enough is read once while the logos play, and kept: maps,
// characters, costumes and most sheets, 225 MB. Other files are read whole when the game first reads from them and dropped when it
// closes them; the music banks (up to 567 MB) are read in blocks, the next ones ahead of time, and the start of every wave is kept.
//
// On the player's own PC, for tests, the files can come over HTTP instead.
//
// web/start.js also runs this script as a worker of its own, which keeps the saves (keepSaves).
'use strict';
const KEPT = 3200 << 10, WHOLE = 32 << 20, BLOCK = 1 << 16, BLOCKS = 48, AHEAD = 3;
const fileStats = { reads: 0, bytes: 0, ms: 0 };

const folderError = text => Object.assign(new Error(text), { code: 'folder' });
const unreadable = (name, what = 'Choose the folder again.') => folderError(`"${name}" can't be read any more. ${what}`);

// a file: { size, now(from, to), later(from, to) }; both give a Uint8Array, later without holding up the game
function fromFolder(name, file) {
  const all = (bytes, from, to) => { if (bytes.byteLength !== to - from) throw unreadable(name); return new Uint8Array(bytes); };       // Firefox reads what is left of a file that was cut off, and says nothing
  return {
    size: file.size,
    now(from, to) { try { return all(new FileReaderSync().readAsArrayBuffer(file.slice(from, to)), from, to); } catch (e) { throw unreadable(name); } },
    later: async (from, to) => all(await file.slice(from, to).arrayBuffer(), from, to),
  };
}
function fromServer(name, size, url) {
  const range = (from, to) => `bytes=${from}-${to - 1}`, gone = () => unreadable(name, 'Start web/serve.py again.');
  return {
    size,
    now(from, to) {
      for (let tries = 0; size; tries++) {             // now and then a kept connection has just been closed: ask again
        const x = new XMLHttpRequest();
        x.open('GET', url, false);
        x.responseType = 'arraybuffer';
        x.setRequestHeader('Range', range(from, to));
        try { x.send(); } catch (e) { if (tries === 3) throw gone(); continue; }
        if (x.status !== 206) throw gone();
        return new Uint8Array(x.response);
      }
      return new Uint8Array(0);
    },
    async later(from, to) {
      const r = await fetch(url, { headers: { Range: range(from, to) } });
      if (r.status !== 206) throw gone();
      return new Uint8Array(await r.arrayBuffer());
    },
  };
}

/** Opens every file of the list, [[path, size], ...]: Map path -> file. */
async function openFiles({ folder, files: given, http, root }, list, progress) {
  if (http) return new Map(list.map(([name, size]) => [name, fromServer(name, size, `${http}${root}/${name.split('/').map(encodeURIComponent).join('/')}`)]));
  const folders = new Map([['', folder]]), files = new Map();
  const open = path => {                               // a folder's handle, asked for once
    if (!folders.has(path)) folders.set(path, open(path.slice(0, Math.max(0, path.lastIndexOf('/')))).then(f => f.getDirectoryHandle(path.slice(path.lastIndexOf('/') + 1))));
    return Promise.resolve(folders.get(path));
  };
  let next = 0;
  await Promise.all(Array.from({ length: 32 }, async () => {
    while (next < list.length) {
      const [name, size] = list[next++], path = `${root}/${name}`, i = path.lastIndexOf('/');
      let file;
      try { file = given ? given.get(path.toLowerCase()) : await (await (await open(path.slice(0, i))).getFileHandle(path.slice(i + 1))).getFile(); } catch (e) {
        // it may not be read any more, or all of it is gone: on a stick that was pulled out
        if (e.name === 'NotAllowedError' || !await folder.keys().next().then(() => true, () => false)) throw folderError("Your browser can't read the game's folder any more. Choose the folder again.");
      }
      if (!file) throw folderError(`"${name}" is missing in the folder. Build it again.`);
      if (file.size !== size) throw folderError(`"${name}" in the folder is damaged. Build it again.`);
      files.set(name, fromFolder(name, file));
      progress(files.size, list.length);
    }
  }));
  return files;
}

function readNow(file, from, to) {
  const t = performance.now(), b = file.now(from, to);
  fileStats.reads++; fileStats.bytes += b.length; fileStats.ms += performance.now() - t;
  return b;
}

const waves = [];                                      // what reads the starts of a bank's waves
function blockReader(file) {
  const blocks = new Map(), starts = new Map(), asked = new Set();       // blocks: the oldest goes first; starts: kept
  const range = n => [n * BLOCK, Math.min((n + 1) * BLOCK, file.size)];
  const keep = (n, b) => { blocks.delete(n); if (blocks.size >= BLOCKS) blocks.delete(blocks.keys().next().value); blocks.set(n, b); return b; };
  const ask = async (n, into) => {
    if (n * BLOCK >= file.size || blocks.has(n) || starts.has(n) || asked.has(n)) return;
    asked.add(n);
    try { const b = await file.later(...range(n)); into ? into.set(n, b) : keep(n, b); } catch (e) { }      // then the read itself tells
    asked.delete(n);
  };
  waves.push(async () => {                             // a CMWB bank (content/audio_banks.py): 64 bytes, then 32 for each wave; big-endian
    const b = await file.later(0, Math.min(file.size, BLOCK)), head = new DataView(b.buffer, b.byteOffset, b.length);
    if (head.getUint32(0) !== 0x434d5742) return;
    for (let i = 0, n = head.getUint32(12), data = head.getUint32(16); i < n && 96 + i * 32 <= head.byteLength; i++) {
      const at = Math.floor((data + head.getUint32(64 + i * 32 + 16)) / BLOCK);
      await ask(at, starts);
      await ask(at + 1, starts);
    }
  });
  return n => {
    for (let i = 1; i <= AHEAD; i++) ask(n + i);
    if (starts.has(n)) return starts.get(n);
    return keep(n, blocks.get(n) || readNow(file, ...range(n)));
  };
}
/** Between the frames: the starts of all waves, then every file up to KEPT that the game hasn't read yet, the smallest first. */
async function readAhead(files) {
  for (const w of waves) await w().catch(() => { });
  const small = [...files.values()].filter(f => f.size <= KEPT && !f.used).sort((a, b) => a.size - b.size);
  for (const f of small) if (!f.used) f.kept = await f.later(0, f.size).catch(() => null);           // null: the read itself tells
}

/** The files as the read-only folder /title. fetched: called when the game begins to read a file. */
function mountTitle(FS, files, fetched) {
  const seen = new Set(['']);
  const dir = d => { if (!seen.has(d)) { dir(d.slice(0, Math.max(0, d.lastIndexOf('/')))); FS.mkdir('/title/' + d); seen.add(d); } };
  FS.mkdir('/title');
  for (const [name, file] of files) {
    if (name.startsWith('save/')) continue;            // the game has run in this folder once: the player's own saves are mounted there
    dir(name.slice(0, Math.max(0, name.lastIndexOf('/'))));
    const node = FS.create('/title/' + name, 0o444), { size } = file, block = size > WHOLE ? blockReader(file) : null;
    Object.defineProperty(node, 'usedBytes', { get: () => size });
    node.stream_ops = Object.assign({}, node.stream_ops, {
      read(stream, buffer, offset, length, position) {
        length = Math.min(length, size - position);
        if (length <= 0) return 0;
        if (!block) {
          const first = !stream.whole;
          if (first) { file.used = true; stream.whole = file.kept || readNow(file, 0, size); }
          buffer.set(stream.whole.subarray(position, position + length), offset);
          if (first) fetched();                        // after the copy: it runs the game's code, and buffer is gone if that makes the memory grow
        } else {
          for (let done = 0; done < length;) {
            const p = position + done, n = Math.floor(p / BLOCK), part = block(n).subarray(p - n * BLOCK, p - n * BLOCK + length - done);
            buffer.set(part, offset + done);
            done += part.length;
          }
        }
        return length;
      },
      write() { throw new FS.ErrnoError(63); },       // EPERM
      close(stream) { stream.whole = null; },
    });
  }
}

/** /title/save in memory, filled with [[name, bytes], ...]. save(name, bytes): whenever the game closes a file it could write to. */
function mountSaves(FS, saves, save) {
  const root = '/title/save', close = FS.close;
  FS.mkdir(root);
  for (const [name, bytes] of saves) {
    FS.mkdirTree(`${root}/${name}`.replace(/\/[^/]*$/, ''));
    FS.writeFile(`${root}/${name}`, bytes);
  }
  FS.close = stream => {
    close(stream);
    if (stream.flags & 3 && stream.path.startsWith(root + '/')) save(stream.path.slice(root.length + 1), FS.readFile(stream.path));
  };
}

// ---- the saves

/** What this script does as a worker of its own. All of an account's saves are in one file, in the browser's private file system: /save/<account>/cm/a and b,
    written in turn. So the last good copy stays until the new one has been read back, a write that a full disk refuses hurts nothing, and a copy that is no
    longer than an older one needs no room. In the browser's database such a write does harm: Chromium leaves half a record at the end of the log that all
    databases of a website share, writes on behind it, takes it for damage at the next opening and deletes them all. So the database, where the saves were
    before, is only read. It still counts when there is no copy, and when it has changed since: the website was back at the scripts from before for a while, and the
    player went on with those. A browser without files of its own, as Firefox in a private window, keeps the saves there as before.
      { saves: ['save', account, 'cm'] }                  -> { entries: [[path, { timestamp, contents }], ...], old: they are in the database, and in no copy yet,
                                                               damaged: true, if neither file is good and the second one isn't empty }
      { saves, write: { entries } }, in the place of all  -> { }                                                    to both, if it fails: { refused: why }
    A file: MARK, the sum of all that follows, the copy's number, where it ends, where its list ends, as u32; the list as JSON, { seen, entries }, with lengths for the
    contents; the contents. Behind that may stand the rest of a longer copy. seen: what the database had when its saves were taken from there, stateOf() of it. The website's
    saves.js reads these files too, and writes them through this worker, then with a `seen` of its own. */
function keepSaves() {
  const MARK = 0x56534c43, HEAD = 20, DATABASE = 'celllink-saves', INSTALL_KEY = 'net_install.bin';
  let place, copies, last, seen, key;                          // copies: the two files; last: the good one of them that was written last, { file, number, seen, entries }; key: the install key's entry

  const sum = (b, h = 0x811c9dc5) => { for (let i = 0; i < b.length; i++) h = Math.imul(h ^ b[i], 0x01000193); return h >>> 0; };          // FNV-1a
  /** Is this one of the game's saves? The install key is none: web/start.js stores it before the game has saved anything. */
  const isSave = ([name]) => name !== place + INSTALL_KEY;
  /** All saves that the database has, as one number: the sum of each path and its contents, one after the other. 0: none. */
  const stateOf = entries => entries.filter(isSave).reduce((h, [name, e]) => sum(e.contents, sum(new TextEncoder().encode(name), h || undefined)), 0);
  /** What is in this file, or null if it is nothing or damaged. */
  async function read(file) {
    const b = new Uint8Array(await file.getSize()), v = new DataView(b.buffer), word = at => v.getUint32(at, true);          // before Chromium 108 a promise, as from flush()
    if (file.read(b, { at: 0 }) !== b.length) throw new Error('not all of it could be read');
    if (b.length < HEAD || word(0) !== MARK || word(12) > b.length || sum(b.subarray(8, word(12))) !== word(4)) return null;
    const copy = JSON.parse(new TextDecoder().decode(b.subarray(HEAD, word(16))));
    let at = word(16);
    for (const [, e] of copy.entries) e.contents = b.slice(at, at += e.contents);
    return { file, number: word(8), ...copy };
  }
  async function write(file, number, entries) {
    const list = new TextEncoder().encode(JSON.stringify({ seen, entries }, (k, x) => k === 'contents' ? x.length : x));
    const b = new Uint8Array(entries.reduce((n, [, e]) => n + e.contents.length, HEAD + list.length)), v = new DataView(b.buffer);
    b.set(list, HEAD);
    entries.reduce((at, [, e]) => { b.set(e.contents, at); return at + e.contents.length; }, HEAD + list.length);
    [MARK, 0, number, b.length, HEAD + list.length].forEach((x, i) => v.setUint32(4 * i, x, true));
    v.setUint32(4, sum(b.subarray(8)), true);
    if (file.write(b, { at: 0 }) !== b.length) throw new Error('not all of it was written');
    await file.flush();
    const now = await read(file);
    if (!now || now.number !== number) throw new Error('it reads back as something else');
    return now;
  }

  /** Opens the two files and puts them into `files`; none in a browser that has no such files. */
  async function open(path, files) {
    if (!self.FileSystemFileHandle || !FileSystemFileHandle.prototype.createSyncAccessHandle) return;
    let folder;
    try { folder = await navigator.storage.getDirectory(); } catch (e) { if (e.name === 'SecurityError') return; throw e; }
    // "Not there" alone is no proof: with almost no room on the disk Chromium says it of files that are there, when it can't open its list of them. So what isn't there is
    // made, for which it needs that list: it was there after all, or it is new now, or the error is another one, and nobody takes these saves for none
    const sure = (get, name) => folder[get](name).catch(e => { if (e.name !== 'NotFoundError') throw e; return folder[get](name, { create: true }); });
    for (const name of path) folder = await sure('getDirectoryHandle', name);
    for (const name of ['a', 'b']) {
      const file = await sure('getFileHandle', name);
      for (let n = 0; ; n++) try { files.push(await file.createSyncAccessHandle()); break; } catch (e) {
        if (e.name !== 'NoModificationAllowedError' || n === 50) throw e;              // while the tab before this one closes, the browser still holds them for it
        await new Promise(ok => setTimeout(ok, 100));
      }
    }
  }

  /** The results of one transaction in the database, '/save/<account>/cm/<name>' -> the bytes, over a connection of its own: the browser may close one at any time. */
  async function transact(mode, work) {
    const db = await new Promise((ok, no) => {
      const r = indexedDB.open(DATABASE, 1);
      r.onupgradeneeded = () => r.result.createObjectStore('files');
      r.onsuccess = () => ok(r.result);
      r.onerror = () => no(r.error);
    });
    try {
      return await new Promise((ok, no) => {
        const t = db.transaction('files', mode, { durability: 'strict' });
        const requests = work(t.objectStore('files'), IDBKeyRange.bound(place, place.slice(0, -1) + '0', false, true));          // '0' follows '/'
        t.oncomplete = () => ok(requests.map(r => r.result));
        t.onabort = () => no(t.error);
      });
    } finally { db.close(); }
  }

  async function fromDatabase() {
    if (indexedDB.databases && !(await indexedDB.databases()).some(d => d.name === DATABASE)) return [];          // to open it would make it, and that is a write
    const [names, bytes] = await transact('readonly', (files, all) => [files.getAllKeys(all), files.getAll(all)]);
    return names.map((name, i) => [name, { timestamp: 0, contents: bytes[i] }]);                 // nobody knows when
  }
  /** Looks at everything there is, once. write: what the first question wants written: saves from the website, or the game's own after a thread that hung. */
  async function first(path, write) {
    const files = [];
    let good = null;
    place = `/${path.join('/')}/`;
    try {
      await open(path, files);
      for (const file of files) { const c = await read(file); if (c && !(good && good.number > c.number)) good = c; }
      // The second one is never written before the first one is good, so there were saves. The first one alone may be what a full disk has left of the very first write
      const damaged = !good && files.length > 0 && await files[1].getSize() > 0, some = !!good && good.entries.some(isSave);
      // While the database can't be read, nobody knows what it has. That doesn't matter when this copy has saves, or when both are damaged and the website puts
      // its own there (only those bring a `seen`)
      const before = await fromDatabase().catch(e => { if (some || damaged && write?.seen !== undefined) return []; throw e; }), now = stateOf(before);
      // seen 0: a player who had no saves there. Then the scripts from before had nothing to go on from either, and what they wrote is a new beginning. It doesn't
      // count, unless this copy has no saves at all. While the database can't be opened, a copy with saves counts; what those scripts wrote is found later, in place of it
      const old = !good || !!now && now !== good.seen && (!!good.seen || !some), entries = old ? before : good.entries;
      key = entries.find(e => !isSave(e));
      [copies, last, seen] = [files, good, old ? now : good.seen];
      return { entries, old: files.length > 0 && old && entries.length > 0, ...(damaged && { damaged }) };
    } catch (e) { for (const f of files) f.close(); throw e; }                                 // the next question begins anew
  }
  async function store(copy) {
    const entries = copy.entries.filter(([, e]) => e.contents);           // saves.js has folders too
    seen = copy.seen ?? seen;
    if (key && !entries.some(([name]) => name === key[0])) entries.push(key);                  // and never this browser's own key
    if (!copies.length) return transact('readwrite', (files, all) => [files.delete(all), ...entries.map(([name, e]) => files.put(e.contents, name))]);
    last = await write(copies.find(f => !last || f !== last.file), last ? last.number + 1 : 1, entries);
  }

  let found = null, turn = Promise.resolve();
  const answer = async ({ saves, write }) => {
    found = found || await first(saves, write);
    if (!write) return found;
    await store(write);
    return {};
  };
  self.onmessage = ({ data }) => { turn = turn.then(() => answer(data)).catch(e => ({ refused: String(e) })).then(m => self.postMessage(m)); };
  self.postMessage({ tick: 0 });                               // it is here
}
if (!self.onmessage) keepSaves();                              // web/worker.js sets that before it loads this script
