// files.js (in the worker): the game's folder as a read-only file system over HTTP, and saves in IndexedDB.
//
// The manifest gives every file's name and size, so looking for a file asks nobody. A small file is fetched whole when
// it is first read and dropped when it is closed; the music banks (up to 567 MB) are read in blocks. The requests are
// synchronous, as the game's own reads are: only a worker may do that. In the music, where a wait would be seen as a
// hitch, the next blocks are asked for early, and the start of every wave is fetched once the game runs.
'use strict';
const WHOLE = 32 << 20, BLOCK = 1 << 16, BLOCKS = 48, AHEAD = 3;
const fileStats = { requests: 0, bytes: 0, ms: 0, retries: 0 };

function fetchNow(url, from, to) {
  const t = performance.now();
  let x;
  for (let tries = 0; ; tries++) {           // now and then a kept connection has just been closed: ask again
    x = new XMLHttpRequest();
    x.open('GET', url, false);
    x.responseType = 'arraybuffer';
    if (to !== undefined) x.setRequestHeader('Range', `bytes=${from}-${to - 1}`);
    try { x.send(); break; } catch (e) { if (tries === 3) throw e; fileStats.retries++; }
  }
  if (x.status !== (to === undefined ? 200 : 206)) throw new Error(`${url}: HTTP ${x.status}`);
  fileStats.requests++; fileStats.bytes += x.response.byteLength; fileStats.ms += performance.now() - t;
  return new Uint8Array(x.response);
}

const readers = [];
function blockReader(url, size) {
  const blocks = new Map(), starts = new Map(), asked = new Set();       // blocks: the oldest goes first; starts: kept
  const range = n => [n * BLOCK, Math.min((n + 1) * BLOCK, size)];
  const keep = (n, b) => { blocks.delete(n); if (blocks.size >= BLOCKS) blocks.delete(blocks.keys().next().value); blocks.set(n, b); return b; };
  const ask = async (n, into) => {
    if (n * BLOCK >= size || blocks.has(n) || starts.has(n) || asked.has(n)) return;
    asked.add(n);
    try {
      const [from, to] = range(n), r = await fetch(url, { headers: { Range: `bytes=${from}-${to - 1}` } });
      if (r.status === 206) { const b = new Uint8Array(await r.arrayBuffer()); into ? into.set(n, b) : keep(n, b); }
    } catch (e) { }                          // then the read itself fetches it
    asked.delete(n);
  };
  readers.push(async () => {                 // a CMWB bank (content/audio_banks.py): 64 bytes, then 32 for each wave; big-endian
    const head = new DataView((await (await fetch(url, { headers: { Range: 'bytes=0-65535' } })).arrayBuffer()));
    if (head.getUint32(0) !== 0x434d5742) return;
    for (let i = 0, n = head.getUint32(12), data = head.getUint32(16); i < n && 96 + i * 32 <= head.byteLength; i++) {
      const b = Math.floor((data + head.getUint32(64 + i * 32 + 16)) / BLOCK);
      await ask(b, starts);
      await ask(b + 1, starts);
    }
  });
  return n => {
    for (let i = 1; i <= AHEAD; i++) ask(n + i);
    const b = starts.get(n) || blocks.get(n);
    return b && !starts.has(n) ? keep(n, b) : b || keep(n, fetchNow(url, ...range(n)));
  };
}
const fetchStarts = async () => { for (const r of readers) await r().catch(() => { }); };

// What the game reads before its first pictures (about 170 MB, one file after the other) is known from the last visit:
// fetched side by side and ahead of time it takes a fraction of the wait.
const early = new Map(), first = [];
async function fetchEarly(names, progress) {
  let next = 0, done = 0;
  await Promise.all(Array.from({ length: 6 }, async () => {
    while (next < names.length) {
      const url = names[next++];
      try { const r = await fetch(url); if (r.ok) early.set(url, new Uint8Array(await r.arrayBuffer())); } catch (e) { }
      progress(++done / names.length);
    }
  }));
}
function fetchWhole(url) {
  if (first.length < 1000) first.push(url);
  const b = early.get(url);
  early.delete(url);
  return b || fetchNow(url);
}

function mountTitle(FS, manifest, fetched) {
  const seen = new Set();
  const dir = d => { if (d && !seen.has(d)) { const i = d.lastIndexOf('/'); dir(i < 0 ? '' : d.slice(0, i)); FS.mkdir('/title/' + d); seen.add(d); } };
  FS.mkdir('/title');
  for (const line of manifest.split('\n')) {
    if (!line) continue;
    const sp = line.indexOf(' '), size = +line.slice(0, sp), name = line.slice(sp + 1), i = name.lastIndexOf('/');
    dir(i < 0 ? '' : name.slice(0, i));
    const node = FS.create('/title/' + name, 0o444), url = '/title/' + name.split('/').map(encodeURIComponent).join('/');
    const block = size > WHOLE ? blockReader(url, size) : null;
    Object.defineProperty(node, 'usedBytes', { get: () => size });
    node.stream_ops = Object.assign({}, node.stream_ops, {
      read(stream, buffer, offset, length, position) {
        length = Math.min(length, size - position);
        if (length <= 0) return 0;
        if (!block) {
          if (!stream.whole) { stream.whole = fetchWhole(url); fetched(); }
          buffer.set(stream.whole.subarray(position, position + length), offset);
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

// /title/save is written to IndexedDB whenever the game closes a file it wrote
function mountSaves(FS, IDBFS) {
  FS.mkdir('/title/save');
  FS.mount(IDBFS, { autoPersist: true }, '/title/save');
  return new Promise((ok, no) => FS.syncfs(true, e => e ? no(e) : ok()));
}
