// files.js (in the worker): the game's files from the player's folder, and its saves.
//
// The page has checked the folder's list, and every file of it is opened before the game starts: looking for a file then asks
// nobody, and one that is missing is found out at once. The game reads synchronously, as on a console, which only a worker
// may do, and a read then holds up the picture. So all that is small enough is read once while the logos play, and kept: maps,
// characters, costumes and most sheets, 225 MB. Other files are read whole when the game first reads from them and dropped when it
// closes them; the music banks (up to 567 MB) are read in blocks, the next ones ahead of time, and the start of every wave is kept.
//
// On the player's own PC, for tests, the files can come over HTTP instead.
'use strict';
const KEPT = 3200 << 10, WHOLE = 32 << 20, BLOCK = 1 << 16, BLOCKS = 48, AHEAD = 3;
const fileStats = { reads: 0, bytes: 0, ms: 0 };

const folderError = text => Object.assign(new Error(text), { code: 'folder' });
const unreadable = name => folderError(`"${name}" can't be read any more. Choose the folder again.`);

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
  const range = (from, to) => `bytes=${from}-${to - 1}`;
  return {
    size,
    now(from, to) {
      for (let tries = 0; size; tries++) {             // now and then a kept connection has just been closed: ask again
        const x = new XMLHttpRequest();
        x.open('GET', url, false);
        x.responseType = 'arraybuffer';
        x.setRequestHeader('Range', range(from, to));
        try { x.send(); } catch (e) { if (tries === 3) throw unreadable(name); continue; }
        if (x.status !== 206) throw unreadable(name);
        return new Uint8Array(x.response);
      }
      return new Uint8Array(0);
    },
    async later(from, to) {
      const r = await fetch(url, { headers: { Range: range(from, to) } });
      if (r.status !== 206) throw unreadable(name);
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
