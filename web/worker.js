// worker.js: runs the game. It owns the canvas, so WebGL is called from here, and it returns to the browser after every
// frame. It says that it is here, then web/start.js sends one message to start it. Pads, sound and two words, STOP and HIDDEN,
// are in shared memory, because no message arrives here while a level loads; a third one, LINE, goes the other way.
'use strict';

(() => {                                // the loader has names of its own in the same worker

const STOP = 0, HIDDEN = 1, LINE = 2, STEP = 1000 / 60;          // LINE: the game waits for files from a server (web/files.js)
// the numbers of xna_web_stats; the first four are ms, all but the last two go on rising
const [GL, GC, SOUND, UPLOAD, GCS, DRAWS, SPRITES, PICTURES, TEXTURES, HEAP, READ] = Array(11).keys();     // READ: added here, ms in files.js
const log = text => { full ||= /out of memory/i.test(text); postMessage({ type: 'log', text: String(text).trimEnd() }); };
let over = false;                        // the last message is on its way: no more frames, and no second one
let gl = null;
let full = false;                        // the program got no more memory in this frame: its C code says so in these words
let leave = () => {};                    // tells the others in an online game that this copy is gone; without that they wait for 30 s

async function fail(x) {
  if (over) return;
  over = true;
  try { leave(); } catch { }             // the game is broken already: as far as it still can
  if (x && x.code === 'left') return end();          // in the middle of a wait for a file
  let code = x && typeof x.code === 'string' && x.code;
  if (!code) {                           // when the graphics card is gone the game can fail before the browser says why
    await new Promise(ok => setTimeout(ok, 100));
    code = gl && gl.isContextLost() ? 'gpu-lost' : full ? 'memory' : 'game';
  }
  const why = String(x && (x.stack || x.message) || x), more = (x && x.why ? `${x.why}\n` : '') + (x && x.message && !why.includes(x.message) ? `${x}\n` : '');          // Firefox's stack leaves out what the error says
  postMessage({ type: 'error', code, text: code === 'folder' ? x.message : undefined, detail: x && x.errno ? `file system error ${x.errno}` : more + why });
}
const failure = (code, text) => Object.assign(new Error(text), { code });

/** A script of this folder, once more if it can't be loaded, as in start.js. */
async function load(address) {
  try { importScripts(address); } catch (x) {
    if (x.name !== 'NetworkError') throw x;
    await new Promise(ok => setTimeout(ok, 2000));
    importScripts(address);
  }
}

let hidden = () => {};                   // called when the tab has been hidden
onmessage = ({ data }) => data.hidden ? hidden() : start(data).catch(fail);
postMessage({ type: 'here' });

async function start(o) {
  const { canvas, ctl, files } = o;
  await load(files.files);
  if (canvas) {
    gl = canvas.getContext('webgl2', { alpha: false, depth: false, stencil: false, antialias: false, powerPreference: 'high-performance' });
    if (!gl || !gl.getExtension('WEBGL_compressed_texture_s3tc')) throw failure('gpu-none', gl ? 'no S3TC textures' : 'no WebGL 2');
    const names = gl.getExtension('WEBGL_debug_renderer_info');
    log('web: ' + gl.getParameter(names ? names.UNMASKED_RENDERER_WEBGL : gl.RENDERER));
    canvas.addEventListener('webglcontextlost', () => fail(failure('gpu-lost', 'the WebGL context was lost')));
  }
  const step = (done, total, text) => postMessage({ type: 'progress', step: 'read', done, total, text }), MB = n => Math.round(n / 1e6);
  const title = await (o.source.http ? openServer(o.source, o.list, ctl, (done, total) => step(done, total, `Loading the game's files: ${MB(done)} of ${MB(total)} MB`))
    : openFiles(o.source, o.list, (done, total) => { if (done % 50 === 0 || done === total) step(done, total, "Opening the game's files…"); }));
  if (over) return;
  if (Atomics.load(ctl, STOP)) return end();
  postMessage({ type: 'progress', step: 'start', done: 0, total: 0, text: 'Starting the game…' });
  self.Module = {
    canvas, ctl, pad: o.pad, audioRing: o.ring, box: o.box && { words: new Int32Array(o.box), bytes: new Uint8Array(o.box) }, installKey: o.key,
    print: log, printErr: log,
    // before the C library copies it. The collector works in the frame that has loaded a level (web/charlie_web.c). It takes most of a picture's time,
    // so it stays out of the fights: until 64 MB more are used, which the host of four players needs seven minutes in one level for
    preRun: [() => Object.assign(self.Module.ENV, { CIL2C_ROOT: '/title', CIL2C_GC_THRESHOLD: 64 << 20 }, o.env)],
    instantiateWasm(imports, done) { WebAssembly.instantiate(o.module, imports).then(done).catch(x => fail(x instanceof RangeError ? failure('memory', x.message) : x)); return {}; },
    onRuntimeInitialized() { try { run(o, title); } catch (x) { fail(x); } },
  };
  await load(files.loader);
}

const end = () => { over = true; postMessage({ type: 'ended' }); };

function run({ ctl, env, saves }, title) {
  const M = self.Module, FS = M.FS;
  let began = performance.now();                               // this frame
  const spent = () => performance.now() - began;
  mountTitle(FS, title, () => { if (spent() > 20) M._xna_web_fetched(); }, spent);         // a level loads: the sound must not run dry
  mountSaves(FS, saves, (name, bytes) => postMessage({ type: 'save', name, bytes }, [bytes.buffer]));
  const t0 = performance.now(), code = M.callMain([]);         // Game.Run up to the first frame
  if (code) throw new Error('the game ended with ' + code);
  log(`web: main ${Math.round(performance.now() - t0)} ms, ${(fileStats.bytes / 1048576).toFixed(0)} MB read in ${Math.round(fileStats.ms)} ms`);
  leave = () => { Atomics.store(ctl, STOP, 1); M._xna_web_frame(); };

  // Every frame's times go to start.js once a second: since the frame before, in the game, and there in WebGL, collecting, sound, uploads, files.
  const now = new Float64Array(11), was = new Float64Array(11), before = new Float64Array(11), frames = [];
  const numbers = () => { const at = M._xna_web_stats() >> 3; for (let i = 0; i < READ; i++) now[i] = M.HEAPF64[at + i]; now[READ] = fileStats.ms; };
  numbers();
  before.set(now);
  const first = now[PICTURES];
  let running = false, ahead = false, since = began = performance.now();
  let shown = began, pictures = 0, longest = 0;                 // the last picture; since the last report: how many, and the longest time without a new one
  const tell = M.waited = () => {                               // once a second, also while the game waits for the other players inside a frame
    if (Atomics.load(ctl, LINE)) Atomics.store(ctl, LINE, 0);   // it has its files
    const t = performance.now();
    if (t - since < 1000) return;
    numbers();
    const each = i => (now[i] - before[i]) / Math.max(1, now[PICTURES] - before[PICTURES]);
    postMessage({ type: 'stats', fps: pictures * 1000 / (t - since), ms: Math.max(longest, t - shown), frame: now[PICTURES], frames: new Float32Array(frames.flat()),
      draws: each(DRAWS), sprites: each(SPRITES), gcs: now[GCS] - before[GCS], textures: now[TEXTURES], heap: now[HEAP], memory: M.HEAPF64.byteLength, reads: fileStats.reads, bytes: fileStats.bytes });
    before.set(now);
    since = t;
    frames.length = pictures = longest = 0;
  };
  const turn = () => {
    const t = performance.now(), gap = t - began;
    let go = 0;
    began = t;
    was.set(now);
    try { go = M._xna_web_frame(); } catch (x) { return fail(x); }
    full = false;                                             // the game went on without
    const done = performance.now();
    numbers();
    frames.push([gap, done - t, ...[GL, GC, SOUND, UPLOAD, READ].map(i => now[i] - was[i])]);
    if (now[PICTURES] > was[PICTURES]) { pictures++; longest = Math.max(longest, t - shown); shown = t; }
    if (!running && now[PICTURES] > first) { running = true; postMessage({ type: 'running' }); }
    if (!ahead && now[PICTURES] > first + 60) { ahead = true; readAhead(title); }       // the title has read its own files by then
    tell();
    if (!go && !over) end();
  };

  // The pace is the display's. In a hidden tab, where the browser asks for no pictures, it is the clock's: 60 turns a second, so that the
  // others in an online game don't lose this player. The thread waits in shared memory, as a hidden tab's timers are slowed down.
  const clock = new MessageChannel(), free = +env.CM_NOVSYNC > 0;     // CM_NOVSYNC: as fast as it goes, for measuring
  let due = 0, asked = 0;
  const next = () => {
    if (over) return;
    asked = 0;
    if (free || Atomics.load(ctl, HIDDEN)) clock.port2.postMessage(0);
    else asked = requestAnimationFrame(() => { turn(); next(); });
  };
  clock.port1.onmessage = () => {
    const early = due - performance.now();
    if (early > 0 && !free) Atomics.wait(ctl, HIDDEN, 1, early);
    else { due = Math.max(due + STEP, performance.now() - 3 * STEP); turn(); }
    next();
  };
  hidden = () => { if (asked) { cancelAnimationFrame(asked); next(); } };
  next();
}

})();
