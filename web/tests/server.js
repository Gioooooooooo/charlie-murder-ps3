// server.js: a game's files on a web server, for tests, as the website has an admin's own copy: whole files compressed, parts of them as they are,
// each under an address with its version. It runs in a thread of its own, so it also answers while the test waits for a file, or doesn't answer:
//   serve(files, { mbit, delay }) -> a promise of { source, list, asked, fault(name, what, times), close() }
//     files    { path: its bytes, or a file on this PC }       mbit, delay   the line's speed for all requests together, and ms until an answer begins
//     source   for openServer() and game()       list   [[path, size, version], ...]
//     asked    the requests so far: { name, version, from, to, sync, fresh, others, at }      sync: the game's thread waited; fresh: not from the browser's
//              cache; others: how many were being answered, with this one; at: ms
//     fault    what happens to the next `times` requests for this path: a status, 'drop' (no answer, the connection is closed), 'silent' (no answer),
//              'cut' (half of it, then the connection is closed), 'stall' (half of it, then nothing), 'short' (whole, but it is a byte less than the file),
//              'page' (200 and somebody else's page), { leave: ctl }: no answer, and the player leaves, or 'none': as without a fault
'use strict';
const { Worker, isMainThread, parentPort, workerData } = require('worker_threads'), crypto = require('crypto'), fs = require('fs'), http = require('http'), zlib = require('zlib');
const sleep = ms => new Promise(ok => setTimeout(ok, ms));

function serve(files, { mbit = 0, delay = 0 } = {}) {
  const versions = Object.fromEntries(Object.entries(files).map(([n, f]) => [n, crypto.createHash('sha256').update(typeof f === 'string' ? n : f).digest('hex')]));
  const worker = new Worker(__filename, { workerData: { files, versions, mbit, delay } }), asked = [];
  const list = Object.entries(files).map(([n, f]) => [n, typeof f === 'string' ? fs.statSync(f).size : f.length, versions[n]]);
  return new Promise((ok, no) => worker.on('error', no).on('message', m => {
    if (m.name) return asked.push(m);
    ok({ source: { http: `http://127.0.0.1:${m.port}/copy/`, root: 'title' }, list, asked, fault: (name, what, times = 1) => worker.postMessage({ name, what, times }), close: () => worker.terminate() });
  }));
}

if (!isMainThread && workerData && workerData.versions) {
  const { files, versions, mbit, delay } = workerData, faults = [], packed = new Map();
  let free = 0, others = 0;                            // when the line has sent all that it was given
  parentPort.on('message', f => faults.push(f));
  const part = (f, from, to) => {
    if (typeof f !== 'string') return Buffer.from(f.buffer, f.byteOffset + from, to - from);
    const b = Buffer.alloc(to - from), file = fs.openSync(f, 'r');
    try { fs.readSync(file, b, 0, b.length, from); } finally { fs.closeSync(file); }
    return b;
  };
  const answer = async (req, res) => {
    const { pathname, searchParams } = new URL(req.url, 'http://x'), name = decodeURIComponent(pathname).slice('/copy/title/'.length), f = files[name], version = searchParams.get('v');
    const [, from, to] = (/^bytes=(\d+)-(\d+)$/.exec(req.headers.range) || []).map(Number), fault = faults.find(f => f.times && f.name === name), { what } = fault || {};
    parentPort.postMessage({ name, version, from, to: to + 1, sync: 'x-sync' in req.headers, fresh: 'cache-control' in req.headers, others, at: Date.now() });
    if (fault) fault.times--;
    await sleep(delay);
    if (what && what.leave) { Atomics.store(what.leave, 0, 1); Atomics.notify(what.leave, 0); }
    if (what === 'drop' || what && what.leave) return req.socket.destroy();
    if (what === 'silent') return new Promise(ok => res.on('close', ok));
    if (what === 'page') { res.writeHead(200, { 'Content-Type': 'text/html' }); return res.end('<p>Please sign in to this network.'); }
    if (what > 0 || !f || version !== versions[name]) { res.writeHead(what > 0 ? what : 404); return res.end('{"error": "CellLink has no such call."}'); }
    const size = typeof f === 'string' ? fs.statSync(f).size : f.length;
    let bytes = to >= 0 ? part(f, from, Math.min(size, to + 1)) : packed.get(name);
    if (!bytes) packed.set(name, bytes = zlib.gzipSync(part(f, 0, size), { level: 1 }));
    if (what === 'short') bytes = to >= 0 ? bytes.subarray(1) : zlib.gzipSync(part(f, 1, size));
    res.writeHead(to >= 0 ? 206 : 200, { 'Content-Length': bytes.length, 'Cache-Control': 'private, max-age=31536000, immutable', ...(to >= 0 ? { 'Content-Range': `bytes ${from}-${from + bytes.length - 1}/${size}` } : { 'Content-Encoding': 'gzip' }) });
    if (what === 'cut' || what === 'stall') bytes = bytes.subarray(0, bytes.length >> 1);
    for (let at = 0; at < bytes.length && !res.destroyed; at += 16384) {
      const piece = bytes.subarray(at, at + 16384);
      if (mbit) { const now = performance.now(); free = Math.max(free, now - 100) + piece.length / mbit / 125; if (free > now) await sleep(free - now); }       // a timer that came late is made up for
      await new Promise(ok => res.write(piece, ok));
    }
    if (what === 'cut') return req.socket.destroy();
    if (what === 'stall') return new Promise(ok => res.on('close', ok));
    res.end();
  };
  const server = http.createServer((req, res) => { others++; answer(req, res).catch(() => req.socket.destroy()).finally(() => { others--; }); });
  server.listen(0, '127.0.0.1', () => parentPort.postMessage({ port: server.address().port }));
}

module.exports = { serve };
