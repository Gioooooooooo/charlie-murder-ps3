// files.js (in the worker): the game's files from the player's folder, and its saves.
//
// The page has checked the folder's list, and every file of it is opened before the game starts: looking for a file then asks
// nobody, and one that is missing is found out at once. The game reads synchronously, as on a console, which only a worker
// may do, and a read then holds up the picture. So all that is small enough is read once while the logos play, and kept: maps,
// characters, costumes and most sheets, 225 MB. Other files are read whole when the game first reads from them and dropped when it
// closes them; the music banks (up to 567 MB) are read in blocks, the next ones ahead of time, and the start of every wave is kept.
//
// An admin's own copy can lie on the website's server instead, and serve.py gives a test's folder out over HTTP. All of that comes over a line, so a
// file is asked for as a whole, which the server can compress, and from the website under an address with its sha256, so that the browser keeps it for the
// next visit. What the game reads before its logos is loaded before it starts, behind the page's progress bar, and in play only what the next area needs. What
// isn't here when the game wants it is asked for on the spot, for half a minute if the line is down, and for some minutes if it only says nothing; the picture
// stands so long. Music that isn't here in time is silent instead.
//
// web/start.js also runs this script as a worker of its own, which keeps the saves (keepSaves).
'use strict';
const KEPT = 3200 << 10, WHOLE = 32 << 20, BLOCK = 1 << 16, BLOCKS = 64, AHEAD = 3;
const fileStats = { reads: 0, bytes: 0, ms: 0 };

const folderError = text => Object.assign(new Error(text), { code: 'folder' });
const unreadable = (name, why) => Object.assign(folderError(`"${name}" can't be read any more. Choose the folder again.`), { why: String(why) });          // why: for the report

// a file: { size, now(from, to), later(from, to) }; both give a Uint8Array, later without holding up the game
function fromFolder(name, file) {
  const all = (bytes, from, to) => { if (bytes.byteLength !== to - from) throw unreadable(name, 'cut off'); return new Uint8Array(bytes); };       // Firefox reads what is left of a file that was cut off, and says nothing
  return {
    size: file.size,
    now(from, to) { try { return all(new FileReaderSync().readAsArrayBuffer(file.slice(from, to)), from, to); } catch (e) { throw unreadable(name, e.why || e); } },
    later: async (from, to) => all(await file.slice(from, to).arrayBuffer(), from, to),
  };
}
/** Opens every file of the list, [[path, size, ...], ...]: Map path -> file. */
async function openFiles({ folder, files: given, root }, list, progress) {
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

// ---- from a server

const LINES = 6, SILENT = 30000, HANGS = 5000, PAUSES = [0.1, 1, 2, 4, 8, 15];       // files at a time before the start; ms without a byte that end a try, and after which the game doesn't wait for a load that runs, nor for music; seconds before each next try
const STOP = 0, LINE = 2;                              // words of ctl (web/start.js): the player leaves; the game has waited for a file in this frame (1), or waits for the line to come back (2)
// What the game reads before its logos, 176 MB of 1.4 GB. A file that is missing here only comes later, when the game asks for it.
const FIRST = [/^CharlieText\.resources$|\/(master|world|city)\.z\w\w$/, /^Content\/(fonts\/.+|fx\/\w+\.(glsl|params)|sfx\/(sfxproj4\.cmgs|\w+\.cmsb|(fx|vox)\.cmwb))$/,
  /^Content\/gfx\/scenes\/(dots|ink|logo_\w+|moon|pavement|splotch|spotlight|stand\w+)\.rsxt$/,
  /^Content\/gfx\/((clothes|gloves|hat|tattoo)_\w+|1x1|attribs|blackbones|charlie|clouds|esrb|food|gamepad|gifsplode|glow|goliath|goobones|imp|items|kelly|lester|mslogo|punktroll|racks|rex)\.rsxt$/,
  /^Content\/gfx\/(skalogo|skulls|smashables|smashbits|sprites|stares|text|tommy|trrlogo|weapongore|weapons|worldback|worldmap)\.rsxt$/,
  /^character\/data\/(charlie|imp|kelly|lester|ogre|racks|rex|tommy|trolly|zombie)\.zsx$/];
const isFirst = name => FIRST.some(r => r.test(name));
const left = () => Object.assign(new Error('the player has left'), { code: 'left' });
/** Where a scene that the game's own code plays leads to: map -> the next one. The scripts of the maps don't say that. */
const SCENES = { apartment: 'street2', battle: 'internet', castle3: 'moat1', church2: 'groceryfront0', evilstreet: 'vamp6', fireclub: 'mallout', fortress: 'internet', hotel: 'beach', surf: 'ship0' };
/** What no list has and comes in the middle of play: the phone, and what is behind the maps. */
const ANY_TIME = ['squiddlus', ...[0, 1, 2, 3, 4, 5, 6].map(n => 'mapback/mapback' + n)].map(n => `Content/gfx/${n}.rsxt`);

/** The game's list of its areas, as C# wrote it: [{ name, maps, files }, ...]. It loads an area's files in one picture, when it enters the first of its maps. */
function readAreas(b) {
  const v = new DataView(b.buffer, b.byteOffset, b.length), text = new TextDecoder();
  let at = 0;
  const count = () => { const n = v.getInt32((at += 4) - 4, true); if (n < 0 || n > b.length) throw new RangeError('not a list of areas'); return n; };
  const word = () => { const n = v.getUint8(at++); return text.decode(b.subarray(at, at += n)); }, words = () => Array.from({ length: count() }, word);
  return Array.from({ length: count() }, () => ({ name: word(), maps: words(), files: [...words().map(n => `Content/gfx/${n}.rsxt`), ...words().map(n => `character/data/${n}.zsx`)].filter(n => !isFirst(n)) }));
}

/** The files of the list, [[path, size, sha256], ...], on a server, as openFiles gives them, once those of FIRST are here. progress(done, total): bytes.
    Of the Map: ahead(), which loads what the menu needs, between the frames. Of a file: read(bytes), called when the game has read it. */
async function openServer({ http, root }, list, ctl, progress) {
  const files = new Map(), script = map => `map/data/${map}.zax`;
  let want = new Set(), areas = [], lines = 0, here = 0;                 // want: what the game will read next, the first ones first; lines: how many load it
  const area = map => (areas.find(a => a.maps.includes(map)) || { files: [] }).files;

  /** Loads what is wanted, one file after the other. must: the game can't start without it. */
  const load = async must => {
    lines++;
    const got = must && (n => { here += n; if (n > 0) Atomics.store(ctl, LINE, 0); });
    for (let f; f = [...want].find(f => !f.kept && !f.stop);) {
      for (let n = 0; want.has(f) && !f.kept;) {
        f.stop = new AbortController();
        try {
          const bytes = await f.later(0, f.size, f.stop, got);
          if (want.has(f)) f.kept = bytes;
        } catch (e) {
          if (!want.has(f)) break;                     // given up
          if (e.code === 'folder' || n === PAUSES.length) { if (must) throw unreadable(f.name, e.why || e); want.delete(f); break; }        // the game's own read will tell
          if (must && (n || e.message === 'silent')) Atomics.store(ctl, LINE, 2);          // once is not worth a word, but a line that says nothing is
          f.stop = new AbortController();
          await new Promise(ok => { setTimeout(ok, PAUSES[n++] * 1000); f.stop.signal.addEventListener('abort', ok); });
        }
      }
      f.stop = null;
    }
    lines--;
  };
  /** Loads these files next, between the frames. What was wanted before and isn't among them is forgotten. */
  const next = async names => {
    const before = want;
    want = new Set([...names, ...ANY_TIME.filter(n => files.has(n) && !files.get(n).used)].map(n => files.get(n)).filter(f => f && f.size));
    for (const f of before) if (!want.has(f)) { f.kept = null; if (f.stop) f.stop.abort(); }
    await Promise.all(Array.from({ length: 2 - lines }, () => load()));
  };
  /** The game is on this map: next come the scripts of the maps it leads to, and what their areas have and this one hasn't. A command is its length and its text. */
  const enter = (map, bytes) => {
    const text = new TextDecoder('latin1').decode(bytes), maps = new Set([SCENES[map]].filter(m => files.has(script(m))));
    for (const { index } of text.matchAll(/(w?endlevel|altlevel|altlevelseg|leftmidexit) /g)) {
      for (const w of text.substr(index, text.charCodeAt(index - 1)).split(' ')) if (files.has(script(w))) maps.add(w);
    }
    maps.delete(map);
    next([...[...maps].map(script), ...[...maps].flatMap(area).filter(n => !area(map).includes(n))]);
  };

  for (const [name, size, sha256] of list) {
    const url = http + `${root}/${name}`.split('/').map(encodeURIComponent).join('/') + (sha256 ? `?v=${sha256}` : '');
    const whole = size <= WHOLE, right = whole ? 200 : 206, part = (from, to) => whole ? {} : { Range: `bytes=${from}-${to - 1}` };
    const never = status => status >= 400 && status < 500 && status !== 429;        // 404: this player may not have it, or not any more
    let wrong = false, heard = 0;                      // what came hasn't the size of the list: next time past the browser's cache, which would keep it for a year; when a byte came
    const file = {
      name, size, ahead: 8,                            // blocks of music: some seconds, for a line that stops for a moment
      /** once: one try, and not a long one. */
      now(from, to, once) {
        const hangs = file.stop && performance.now() - heard > HANGS;
        if (file.stop) file.stop.abort();              // it is on its way: Chromium hands that load over, as abort() waits for the end of this; Firefox would load it twice
        Atomics.store(ctl, LINE, 1);
        for (let n = 0; ; n++) {
          if (Atomics.load(ctl, STOP)) throw left();
          const x = new XMLHttpRequest(), began = performance.now();
          x.open('GET', url, false);
          x.responseType = 'arraybuffer';
          x.timeout = once ? HANGS : SILENT + (to - from) / 100;         // ms, all in all: a line with 100 KB a second is still one
          for (const [k, v] of Object.entries(part(from, to))) x.setRequestHeader(k, v);
          if (wrong || hangs || n) x.setRequestHeader('Cache-Control', 'no-cache');          // Chromium would hand over the load that hangs
          try { x.send(); } catch (e) { }              // status 0: no answer, or not all of it
          wrong = x.status >= 200 && x.status < 300 && !(x.status === right && x.response && x.response.byteLength === to - from);
          if (x.status === right && !wrong) { Atomics.store(ctl, LINE, 1); return new Uint8Array(x.response); }
          if (once || never(x.status) || n === PAUSES.length) throw unreadable(name, wrong ? 'not the size of the list' : x.status ? 'HTTP ' + x.status : 'no answer');
          if (n || performance.now() - began > SILENT / 2) Atomics.store(ctl, LINE, 2);
          Atomics.wait(ctl, STOP, 0, PAUSES[n] * 1000);
        }
      },
      /** One try. got(n): n more bytes are here; if it fails, they are taken back. */
      async later(from, to, stop = new AbortController(), got = null) {
        const bytes = new Uint8Array(to - from);
        let at = 0, timer = 0, silent = false;
        const hear = () => { heard = performance.now(); clearTimeout(timer); timer = setTimeout(() => { silent = true; stop.abort(); }, SILENT); };
        try {
          hear();
          const r = await fetch(url, { headers: part(from, to), signal: stop.signal, cache: wrong ? 'reload' : 'default' });
          wrong = r.ok && r.status !== right;          // somebody's page in between
          if (r.status !== right) throw never(r.status) ? unreadable(name, 'HTTP ' + r.status) : new Error('HTTP ' + r.status);
          for (const body = r.body.getReader(); ;) {
            const { done, value } = await body.read();
            wrong = done ? at < bytes.length : at + value.length > bytes.length;
            if (wrong) throw new Error('not the size of the list');
            if (done) return bytes;
            bytes.set(value, at);
            at += value.length;
            if (got) got(value.length);
            hear();
          }
        } catch (e) {
          if (got) got(-at);
          stop.abort();                                // an answer that nobody wants would go on
          throw silent ? new Error('silent') : e;
        } finally { clearTimeout(timer); }
      },
      read(bytes) {
        file.kept = null;                              // the browser has it if the game wants it again
        want.delete(file);
        try {                                          // what comes next is a guess: the game does without
          if (name === 'loading/loadgroup/master.zgx') areas = readAreas(bytes);
          else if (name.startsWith('map/data/')) enter(name.slice(9, -4), bytes);
        } catch (e) { }
      },
    };
    files.set(name, file);
  }
  files.ahead = () => next([...area('hell'), 'Content/gfx/cmlogo.rsxt', script('hell')].filter(n => files.has(n) && !files.get(n).used));     // the first level's, and behind the menu

  want = new Set([...files.values()].filter(f => f.size && isFirst(f.name)).sort((a, b) => b.size - a.size));
  const total = [...want].reduce((n, f) => n + f.size, 0);
  let timer = 0;
  try {
    const left = new Promise(ok => { timer = setInterval(() => Atomics.load(ctl, STOP) ? ok() : progress(here, total), 250); });
    await Promise.race([left, Promise.all(Array.from({ length: LINES }, () => load(true)))]);
  } finally { clearInterval(timer); }
  return files;
}

// ---- what the game reads

function readNow(file, from, to, once) {
  const t = performance.now(), b = file.now(from, to, once);
  fileStats.reads++; fileStats.bytes += b.length; fileStats.ms += performance.now() - t;
  return b;
}

const waves = [];                                      // what reads the starts of a bank's waves
function blockReader(file, spent) {
  const blocks = new Map(), starts = new Map(), asked = new Set();       // blocks: the oldest goes first; starts: kept
  const places = new Map();                            // from a server: the block that was read last of each wave that plays -> when
  const far = () => Math.min(file.ahead, BLOCKS / places.size - 1);      // how many come after each of those: as many as there is room for
  const needed = n => [...places.keys()].some(m => n >= m && n <= m + far());
  let busy = false, down = false;                      // whether the next ones are on their way, and whether the last request failed
  const range = n => [n * BLOCK, Math.min((n + 1) * BLOCK, file.size)];
  const keep = (n, b) => { blocks.delete(n); if (blocks.size >= BLOCKS) blocks.delete([...blocks.keys()].find(n => !needed(n))); blocks.set(n, b); return b; };
  /** Loads a block if it isn't here. False if that fails: then the read itself tells. */
  const ask = async (n, into) => {
    if (n * BLOCK >= file.size || blocks.has(n) || starts.has(n) || asked.has(n)) return true;
    asked.add(n);
    try { const b = await file.later(...range(n)); into ? into.set(n, b) : keep(n, b); down = false; } catch (e) { down = true; }
    asked.delete(n);
    return !down;
  };
  const second = () => new Promise(ok => setTimeout(ok, 1000));
  waves.push(async () => {                             // a CMWB bank (content/audio_banks.py): 64 bytes, then 32 for each wave; big-endian
    const start = async n => {
      for (let i = 0; !await ask(n, starts) && file.ahead && i < 30; i++) await second();
      const b = starts.get(n) || blocks.get(n);        // it plays right now
      if (b) starts.set(n, b);
      return b;
    };
    const b = await start(0), head = new DataView(b.buffer, b.byteOffset, b.length);
    if (head.getUint32(0) !== 0x434d5742) return;
    for (let i = 0, n = head.getUint32(12), data = head.getUint32(16); i < n && 96 + i * 32 <= head.byteLength; i++) {
      const at = Math.floor((data + head.getUint32(64 + i * 32 + 16)) / BLOCK);
      await start(at);
      await start(at + 1);
    }
  });
  if (file.ahead) return fromLine;
  return n => {
    for (let i = 1; i <= AHEAD; i++) ask(n + i);
    if (starts.has(n)) return starts.get(n);
    return keep(n, blocks.get(n) || readNow(file, ...range(n)));
  };

  /** From a server, whose website answers six requests at a time. What the game waits for shares the line with the others, so they come one after the
      other; and a wave that begins needs two blocks at once. The game waits for the bank's list, which is block 0, and a moment for a wave that begins, or
      in a frame that is so long that nothing has come before the next one. Otherwise a wave is silent until its block is here: zeros are silence in IMA ADPCM. */
  function fromLine(n) {
    let b = starts.get(n) || blocks.get(n);
    if (!b && (!n || !down && (spent() > 1000 || !places.has(n) && !places.has(n - 1)))) try {
      b = readNow(file, n * BLOCK, Math.min((n + 2) * BLOCK, file.size), n > 0);
      if (b.length > BLOCK) keep(n + 1, b.subarray(BLOCK));
      b = keep(n, b.subarray(0, BLOCK));
    } catch (e) { if (!n) throw e; down = true; }
    places.delete(n - 1);
    places.set(n, performance.now());
    follow();
    return b || new Uint8Array(BLOCK);
  }
  /** The nearest block that is missing from what plays on, or 0. The songs that the players play along to are six waves at once: first the next block of each. */
  function missing() {
    for (const [n, t] of places) if (performance.now() - t > 2000) places.delete(n);         // that wave has ended
    for (let i = 0; i <= far(); i++) for (const m of places.keys()) { const n = m + i; if (n * BLOCK < file.size && !starts.has(n) && !blocks.has(n)) return n; }
    return 0;
  }
  async function follow() {
    if (busy) return;
    busy = true;
    for (let n; n = missing();) if (!await ask(n) || !blocks.has(n)) await second();          // the line is down, and some seconds of sound are left
    busy = false;
  }
}
/** Between the frames: the starts of all waves, then every file up to KEPT that the game hasn't read yet, the smallest first. From a server: what the menu needs, then the starts. */
async function readAhead(files) {
  if (files.ahead) await files.ahead();
  for (const w of waves) await w().catch(() => { });
  if (files.ahead) return;
  const small = [...files.values()].filter(f => f.size <= KEPT && !f.used).sort((a, b) => a.size - b.size);
  for (const f of small) if (!f.used) f.kept = await f.later(0, f.size).catch(() => null);           // null: the read itself tells
}

/** The files as the read-only folder /title. fetched: called when the game begins to read a file; spent(): how many ms this frame has taken. */
function mountTitle(FS, files, fetched, spent) {
  const seen = new Set(['']);
  const dir = d => { if (!seen.has(d)) { dir(d.slice(0, Math.max(0, d.lastIndexOf('/')))); FS.mkdir('/title/' + d); seen.add(d); } };
  FS.mkdir('/title');
  for (const [name, file] of files) {
    if (name.startsWith('save/')) continue;            // the game has run in this folder once: the player's own saves are mounted there
    dir(name.slice(0, Math.max(0, name.lastIndexOf('/'))));
    const node = FS.create('/title/' + name, 0o444), { size } = file, block = size > WHOLE ? blockReader(file, spent) : null;
    Object.defineProperty(node, 'usedBytes', { get: () => size });
    node.stream_ops = Object.assign({}, node.stream_ops, {
      read(stream, buffer, offset, length, position) {
        length = Math.min(length, size - position);
        if (length <= 0) return 0;
        if (!block) {
          const first = !stream.whole;
          if (first) { file.used = true; stream.whole = file.kept || readNow(file, 0, size); if (file.read) file.read(stream.whole); }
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
      { saves: ['save', account, 'cm'] }                  -> { entries: [[path, { timestamp, contents }], ...], old: they are in the database, and in no copy yet }
      { saves, write: { entries } }, in the place of all  -> { }                                                    to both, if it fails: { refused: why }
    A file: MARK, the sum of all that follows, the copy's number, where it ends, where its list ends, as u32; the list as JSON, { seen, entries }, with lengths for the
    contents; the contents. Behind that may stand the rest of a longer copy. seen: what the database had when its saves were taken from there, stateOf() of it. The website's
    saves.js reads these files too, and writes them through this worker, then with a `seen` of its own. */
function keepSaves() {
  const MARK = 0x56534c43, HEAD = 20, DATABASE = 'celllink-saves', INSTALL_KEY = 'net_install.bin';
  let place, copies, last, seen, key;                          // copies: the two files; last: the good one of them that was written last, { file, number, seen, entries }; key: the install key's entry

  const sum = (b, h = 0x811c9dc5) => { for (let i = 0; i < b.length; i++) h = Math.imul(h ^ b[i], 0x01000193); return h >>> 0; };          // FNV-1a
  /** All that the database has, as one number: the sum of each path and its contents, one after the other. 0: nothing. */
  const stateOf = entries => entries.reduce((h, [name, e]) => sum(e.contents, sum(new TextEncoder().encode(name), h || undefined)), 0);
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
  async function first(path) {
    const files = [];
    let good = null;
    place = `/${path.join('/')}/`;
    try {
      await open(path, files);
      for (const file of files) { const c = await read(file); if (c && !(good && good.number > c.number)) good = c; }
      const before = await fromDatabase().catch(e => { if (good) return []; throw e; }), now = stateOf(before);
      // seen 0: a player who had nothing there. Then the scripts from before had nothing to go on from either, and what they wrote is a new beginning
      const old = !good || !!now && !!good.seen && now !== good.seen, entries = old ? before : good.entries;
      key = entries.find(([name]) => name === place + INSTALL_KEY);
      [copies, last, seen] = [files, good, old ? now : good.seen];
      return { entries, old: files.length > 0 && old && entries.length > 0 };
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
    found = found || await first(saves);
    if (!write) return found;
    await store(write);
    return {};
  };
  self.onmessage = ({ data }) => { turn = turn.then(() => answer(data)).catch(e => ({ refused: String(e) })).then(m => self.postMessage(m)); };
  self.postMessage({ tick: 0 });                               // it is here
}
if (!self.onmessage) keepSaves();                              // web/worker.js sets that before it loads this script
