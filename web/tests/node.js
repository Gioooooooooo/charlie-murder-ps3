// node.js: worker scripts of the browser in Node threads, for tests without a browser. The game's thread draws nothing and nobody listens.
//   prepare(BUILD, GAME, CONTENT) -> { set, module, files }: a set in a folder that is deleted at the end, and the rest of what game() needs
//   game({ set, module, files, folder, server, env, saves, key, box, hz, exact, refused, full }) -> the game, started as web/start.js does it, on a display with hz pictures a second
//     set    a folder made by web/site.py      files   { path in the title folder: file }: the folder's list, and the folder unless `folder` has other files
//     server  what serve() of server.js gives: the files come from there
//     saves  Map name -> bytes, kept up to date                refused   how often the website turns away each script that the game's thread asks for
//     exact  the display and the clock are made up: each picture is asked for on time or up to half a ms late, and nothing takes time
//     full   the PC has no more memory than what the game starts with
//     .messages (at: when they came), .ended (a promise: the last message), .until(type, test) (a promise), .log(), .waits() (for a server: LINE), .press(buttons), .hide(bool), .stop()
//   connection({ folder, server, relay, start }) -> CellLink's net.js: .messages, .until(type, test), .send(message), .close()
//     folder   of net.js and box.js      server   http://127.0.0.1:<port> for /api/play/      relay   the UDP port of relay.py
//   XMLHttpRequest     as a worker has it, as far as web/files.js needs it: send() waits for the answer
'use strict';
const { MessageChannel, Worker, isMainThread, parentPort, receiveMessageOnPort, workerData } = require('worker_threads'), dgram = require('dgram'), fs = require('fs'), os = require('os'), path = require('path'), vm = require('vm');
const { execFileSync } = require('child_process'), sleep = ms => new Promise(ok => setTimeout(ok, ms));
const WEB = path.join(__dirname, '..'), PYTHON = process.env.PYTHON || 'python';

function prepare(build, disc, content) {
  const set = fs.mkdtempSync(path.join(os.tmpdir(), 'charlie-set-'));
  process.on('exit', () => fs.rmSync(set, { recursive: true }));
  const python = (...args) => execFileSync(PYTHON, args, { cwd: WEB, encoding: 'utf8', env: { ...process.env, PYTHONDONTWRITEBYTECODE: '1' } });
  python('site.py', set, build);
  const files = JSON.parse(python('-c', 'import json, sys, serve; print(json.dumps(serve.title_files(*sys.argv[1:])))', disc, content));
  return { set, files, module: new WebAssembly.Module(fs.readFileSync(path.join(build, 'site', 'charlie.wasm'))) };
}

function thread(kind, options) {
  const worker = new Worker(__filename, { workerData: { kind, ...options } }), messages = [], waiting = new Set();
  const told = m => { m.at = performance.now(); messages.push(m); for (const w of waiting) if (w.test(m)) { waiting.delete(w); w.ok(m); } };
  worker.on('message', told);
  worker.on('error', e => told({ type: 'error', code: 'thread', detail: e.stack }));
  /** The first message of this kind, also one that came already; what: names, one or more. */
  const until = (what, test = () => true, ms = 60000) => new Promise((ok, no) => {
    const right = m => [].concat(what).includes(m.type) && test(m), had = messages.find(right);
    if (had) return ok(had);
    const w = { test: right, ok }, last = () => messages.filter(m => m.type !== 'stats').slice(-8).map(m => JSON.stringify(m).slice(0, 400)).join('\n');
    waiting.add(w);
    setTimeout(() => { if (waiting.delete(w)) no(new Error(`no ${what} within ${ms} ms, the last were\n${last()}`)); }, ms).unref();
  });
  return { worker, messages, until };
}

function game({ set, module, files, folder = files, server = null, env = {}, saves = new Map(), key = new Uint8Array(32).fill(7), box = null, hz = 60, exact = false, refused = 0, full = false }) {
  const ctl = new Int32Array(new SharedArrayBuffer(12)), pad = new Int32Array(new SharedArrayBuffer(28)), script = n => path.join(set, n + '.js');
  const ring = { ctl: new Int32Array(new SharedArrayBuffer(16)), data: new Float32Array(new SharedArrayBuffer(65536 * 8)), frames: 65536 };
  const g = thread('game', { script: script('worker'), folder, hz, exact, refused, full });
  g.worker.on('message', m => { if (m.type === 'save') saves.set(m.name, m.bytes); });
  g.worker.postMessage({ canvas: null, module, files: { files: script('files'), loader: script('loader') }, source: server ? server.source : { root: 'title' }, list: server ? server.list : Object.entries(files).map(([n, f]) => [n, fs.statSync(f).size]),
    saves: [...saves], key, env, ctl, pad, ring, box });
  g.ended = g.until(['ended', 'error'], undefined, 600000).finally(() => g.worker.terminate());
  const PAD = { UP: 1, DOWN: 2, LEFT: 4, RIGHT: 8, START: 0x10, BACK: 0x20, A: 0x1000, B: 0x2000, X: 0x4000, Y: 0x8000 };
  /** One after the other, each held for a tenth of a second, and time for the game to do it. */
  g.press = async (buttons, rest = 700) => {
    for (const b of buttons.split(' ')) { Atomics.store(pad, 0, PAD[b]); await sleep(100); Atomics.store(pad, 0, 0); await sleep(rest); }
  };
  g.hide = hidden => { Atomics.store(ctl, 1, hidden ? 1 : 0); if (hidden) g.worker.postMessage({ hidden: true }); };
  g.stop = () => {
    Atomics.store(ctl, 0, 1);
    Atomics.notify(ctl, 0);
    if (box) { const words = new Int32Array(box); Atomics.add(words, 1, 1); Atomics.notify(words, 1); }
    return g.ended;
  };
  g.waits = () => Atomics.load(ctl, 2);
  g.log = () => g.messages.filter(m => m.type === 'log').map(m => m.text);
  return g;
}

function connection({ folder, server, relay, start }) {
  const c = thread('connection', { script: path.join(folder, 'net.js'), server, relay });
  c.send = m => c.worker.postMessage(m);
  c.close = () => c.worker.terminate();
  c.send({ type: 'start', script: path.join(folder, 'box.js'), relay: 'udp', ...start });
  return c;
}

/** The player's folder: a handle like the browser's, over files that may be anywhere on the disk. */
function openFolder(files) {
  const missing = name => Object.assign(new Error(name), { name: 'NotFoundError' }), folders = new Set();
  for (const n of Object.keys(files)) for (let i = n.indexOf('/'); i >= 0; i = n.indexOf('/', i + 1)) folders.add(`title/${n.slice(0, i + 1)}`);
  folders.add('title/');
  const part = (file, from, to) => ({
    size: to - from, slice: (a, b) => part(file, from + a, Math.min(to, from + b)),
    now() { const b = new Uint8Array(to - from), f = fs.openSync(file, 'r'); try { for (let n = 0; n < b.length;) n += fs.readSync(f, b, n, b.length - n, from + n); } finally { fs.closeSync(f); } return b.buffer; },
    async arrayBuffer() { const b = new Uint8Array(to - from), f = await fs.promises.open(file); try { await f.read(b, 0, b.length, from); } finally { await f.close(); } return b.buffer; },
  });
  const open = at => ({
    async getDirectoryHandle(n) { if (!folders.has(`${at}${n}/`)) throw missing(n); return open(`${at}${n}/`); },
    async getFileHandle(n) { const f = files[`${at}${n}`.slice(6)]; if (!f) throw missing(n); return { getFile: async () => part(f, 0, fs.statSync(f).size) }; },
    async *keys() { yield 'title'; },                         // of the top: it can be read
  });
  return open('');
}

let line = null;                                              // to the thread that asks for XMLHttpRequest
class SyncRequest {
  open(method, url) { Object.assign(this, { url, headers: { 'X-Sync': '1' }, status: 0, response: null }); }
  setRequestHeader(name, value) { this.headers[name] = value; }
  send() {
    if (!line) {
      const { port1, port2 } = new MessageChannel(), words = new Int32Array(new SharedArrayBuffer(4));
      line = { port: port1, words };
      port1.unref();
      new Worker(`const { port, words } = require('worker_threads').workerData;
        port.on('message', async ({ url, headers, timeout }) => {
          let m = {};
          try { const r = await fetch(url, { headers, signal: AbortSignal.timeout(timeout) }); m = { status: r.status, response: await r.arrayBuffer() }; } catch (e) { }
          port.postMessage(m);
          Atomics.store(words, 0, 1);
          Atomics.notify(words, 0);
        });`, { eval: true, workerData: { port: port2, words }, transferList: [port2] }).unref();
    }
    line.port.postMessage({ url: this.url, headers: this.headers, timeout: Math.trunc(this.timeout) });
    Atomics.wait(line.words, 0, 0);
    Atomics.store(line.words, 0, 0);
    const { message } = receiveMessageOnPort(line.port);
    if (!message.status) throw new DOMException('no answer', 'NetworkError');
    Object.assign(this, message);
  }
}

if (!isMainThread && workerData && workerData.kind) {
  const run = n => vm.runInThisContext(fs.readFileSync(n, 'utf8'), { filename: n }), asked = {};
  let due = performance.now(), ctl;
  Object.assign(globalThis, {
    self: globalThis, onmessage: null, location: { href: 'http://127.0.0.1/' },
    postMessage: (m, moved) => parentPort.postMessage(m, moved),
    importScripts(n) {
      asked[n] = (asked[n] || 0) + 1;
      if (asked[n] <= workerData.refused) throw Object.assign(new Error(n), { name: 'NetworkError' });
      run(n);
    },
    requestAnimationFrame: f => {                             // none in a hidden tab
      const look = () => { if (ctl[1]) asked.timer = setTimeout(look, 5); else f(); };
      due = Math.max(due + 1000 / workerData.hz, performance.now() - 50);
      const asked = { timer: setTimeout(look, Math.max(0, due - performance.now())) };
      return asked;
    },
    cancelAnimationFrame: asked => clearTimeout(asked.timer),
    FileReaderSync: class { readAsArrayBuffer(blob) { return blob.now(); } }, XMLHttpRequest: SyncRequest,
    WebSocket: class {                                        // the relay itself, without the website's WebSocket in between
      constructor() {
        this.readyState = 0; this.bufferedAmount = 0;
        this.udp = dgram.createSocket('udp4').on('message', p => this.onmessage && this.onmessage({ data: new Uint8Array(p).buffer }));
        this.udp.connect(workerData.relay, '127.0.0.1', () => { this.readyState = 1; if (this.onopen) this.onopen(); });
      }
      send(p) { this.udp.send(p); }
      close() { this.readyState = 3; this.udp.close(); }
    },
  });
  if (workerData.exact) {
    let t = performance.now(), n = 0;
    const t0 = t;
    performance.now = () => t;
    globalThis.requestAnimationFrame = f => { setImmediate(() => { n++; t = t0 + n * 1000 / workerData.hz + (n * 0.618 % 1) / 2; f(); }); };
  }
  if (workerData.full) WebAssembly.Memory.prototype.grow = () => { throw new RangeError('no more memory'); };
  const { fetch } = globalThis;
  if (workerData.server) globalThis.fetch = (url, o) => fetch(workerData.server + url, o);
  run(workerData.script);
  parentPort.on('message', data => {
    if (workerData.kind === 'game' && data.source) { if (!data.source.http) data.source.folder = openFolder(workerData.folder); ({ ctl } = data); }
    self.onmessage({ data });
  });
}

module.exports = { prepare, game, connection, sleep, PYTHON, XMLHttpRequest: SyncRequest };
