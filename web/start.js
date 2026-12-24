// start.js: Charlie Murder in a page. The page (the website's, or web/page.js here) has checked the player's folder and compiled the
// module in it; this script does the rest: the saves (web/files.js keeps them), the thread that runs the game (web/worker.js), sound, keys and gamepads.
//
//   CellLinkGames.cm.needs = { imports, exports }    what web/build.py's loader offers a module, and what it expects of it
//   CellLinkGames.cm.start({ canvas, module, manifest, source, names, account, volume, files, report }) -> a promise of { stop(), volume(v), trace }
//     manifest  the folder's list; files: [[path, size, ...], ...]     source   { folder, root }, { files, root } or, for tests, { http, root }
//     names     { handle, ... } of a player who is signed in, or null: no network        account  whose saves; 'guest' without one
//     files     the addresses of this folder's other scripts, by 'charlie-1/<name>'
//     report(type, fields)   box { buffer, base }, progress { step, done, total, text }, running, stats { fps, ms }, message { text, keep }: until
//                            another one or an empty text. One that still holds when the game has ended says that the saves are not kept, and an error's
//                            text then says it too. And at the end, after the last try to save, error { code, text, detail } or ended
//               When both copies of the saves are damaged, that is an error too. The next start in this tab, within ten minutes, goes on with what is left
//     stop()    ends the game as a console's system menu does: the others hear a goodbye, and what the game hasn't saved by itself is lost.
//               Resolves after the last report        trace  { log, stats, ring, gain } for tests
//
// An online game talks to the website's connection through the block of shared memory in `box` (web/net_web.c).
'use strict';
(globalThis.CellLinkGames = globalThis.CellLinkGames || {}).cm = (() => {

// WebGL and the C library from Emscripten, the rest from the EM_JS functions of web/*.c: none takes an address or a script, and paths only reach
// the file system in the worker's memory
const list = (module, names) => names.split(' ').map(n => `${module}.${n}`);
const needs = {
  imports: [
    ...list('env', 'ActiveTexture AttachShader BindBuffer BindFramebuffer BindSampler BindTexture BindVertexArray BlendColor BlendEquationSeparate BlendFuncSeparate BlitFramebuffer '
      + 'BufferData CheckFramebufferStatus Clear ClearColor ColorMask CompileShader CompressedTexSubImage2D CreateProgram CreateShader DeleteFramebuffers DeleteProgram DeleteShader '
      + 'DeleteTextures Disable DrawElements Enable EnableVertexAttribArray FramebufferTexture2D GenBuffers GenFramebuffers GenSamplers GenTextures GenVertexArrays GetError GetFloatv '
      + 'GetProgramInfoLog GetProgramiv GetShaderInfoLog GetShaderiv GetUniformLocation LinkProgram PixelStorei SamplerParameterf SamplerParameteri Scissor '
      + 'ShaderSource TexStorage2D TexSubImage2D Uniform1i Uniform4fv UseProgram VertexAttribPointer Viewport').map(n => n.replace('.', '.gl')),
    ...list('env', 'web_gl_open web_word pad_word ring_put ring_queued ring_underruns box_add box_get box_put box_read box_take box_wait box_write install_key'),
    ...list('env', '__assert_fail __syscall_fcntl64 __syscall_ioctl __syscall_mkdirat __syscall_openat _abort_js emscripten_get_now emscripten_resize_heap exit'),
    ...list('wasi_snapshot_preview1', 'environ_get environ_sizes_get fd_close fd_read fd_seek fd_write random_get'),
  ],
  exports: '__indirect_function_table __main_argc_argv __wasm_call_ctors _emscripten_stack_alloc memory xna_web_fetched xna_web_frame xna_web_stats'.split(' '),
};

const INSTALL_KEY = 'net_install.bin';
const LOCK_WAIT = 10000, STOP_WAIT = 8000, LAST = 9000, AGAIN = 2000;         // ms; the page takes the frame away after 10 s
const SILENT = 20000, REFUSED = 5000;                         // ms: so long web/files.js may say nothing about the saves; until the next try to store them
const MOST = 16 << 20;                                        // bytes of saves for an account; the game's own take 26 KB
const STOP = 0, HIDDEN = 1;                                   // the words of ctl (web/worker.js)
const TEXTS = {
  'gpu-none': "This PC's graphics card or driver can't run this game in the browser. Update the driver and switch on graphics acceleration in the browser's settings.",
  'gpu-lost': 'The graphics card stopped answering, so the game had to stop. Your saves are kept.',
  memory: "There isn't enough free memory for the game. Close other programs and try again.",
  saves: "Your saves couldn't be read. Close other tabs with this game, make sure that this PC has free disk space, and try again.",
  damaged: "Your saves in this browser are damaged and can't be read any more. If you try again, the game starts from the beginning.",
  older: "Your last saves in this browser are damaged and can't be read any more. If you try again, the game goes on from an older save.",
  game: 'The game stopped because of an error. Your saves are kept.',
};
const TOLD = 'celllink.damaged';                              // in sessionStorage, with the place of the saves: until when this tab's player counts as having read that the saves are damaged. A website that has said so writes it itself
const FULL = "Your game can't save: this PC may have too little free disk space.", MANY = "Your game can't save. Remove your saves from this browser to make room.";
const shared = (Type, n) => new Type(new SharedArrayBuffer(n * 4)), wait = ms => new Promise(ok => setTimeout(ok, ms));
/** Loads a script, and once more if that fails: while the website is asked for too much, it turns some requests away. The browser remembers
    which sound script failed and doesn't ask for that address again, so the second one differs in what no server sees. */
const twice = (load, address) => load(address).catch(() => wait(AGAIN).then(() => load(address + '#2')));
/** Holds the lock until the function it gives is called. */
const lock = name => new Promise((ok, no) => navigator.locks.request(name, { signal: AbortSignal.timeout(LOCK_WAIT) }, () => new Promise(free => ok(free))).catch(no));

// ---- sound

/** Plays the ring that the game's thread fills. The browser may want a key or a click first: resume() asks again. */
async function sound(address, ring, gain) {
  const { context } = gain;
  context.onstatechange = () => { if (context.state !== 'running') Atomics.store(ring.ctl, 2, 0); };      // nobody listens: the game mixes by the clock
  await twice(a => context.audioWorklet.addModule(a), address);
  new AudioWorkletNode(context, 'ring', { numberOfInputs: 0, outputChannelCount: [2], processorOptions: ring }).connect(gain).connect(context.destination);
}

// ---- keyboard and gamepads, as XNA's button bits

const B = { UP: 1, DOWN: 2, LEFT: 4, RIGHT: 8, START: 0x10, BACK: 0x20, LS: 0x40, RS: 0x80, LB: 0x100, RB: 0x200, A: 0x1000, B: 0x2000, X: 0x4000, Y: 0x8000 };
const KEYS = { Enter: 'START', Escape: 'BACK', Backspace: 'BACK', KeyZ: 'A', Space: 'A', KeyX: 'B', KeyC: 'X', KeyV: 'Y', KeyQ: 'LB', KeyE: 'RB', Digit1: 'LT', Digit3: 'RT',
  ArrowUp: 'UP', ArrowDown: 'DOWN', ArrowLeft: 'LEFT', ArrowRight: 'RIGHT', KeyW: 'LU', KeyS: 'LD', KeyA: 'LL', KeyD: 'LR', KeyI: 'RU', KeyK: 'RD', KeyJ: 'RL', KeyL: 'RR' };
const PAD = ['A', 'B', 'X', 'Y', 'LB', 'RB', , , 'BACK', 'START', 'LS', 'RS', 'UP', 'DOWN', 'LEFT', 'RIGHT'];
const AXES = { LL: [0, -1], LR: [0, 1], LD: [1, -1], LU: [1, 1], RL: [2, -1], RR: [2, 1], RD: [3, -1], RU: [3, 1], LT: [4, 1], RT: [5, 1], LEFT: [0, -1], RIGHT: [0, 1], DOWN: [1, -1], UP: [1, 1] };
const TAP = 50;                                               // ms: the game looks once a frame, so a shorter tap is held until it has seen it

/** Writes what is pressed into `pad` until signal ends it. Whatever is pressed is player 1's: the game has a profile for nobody else.
    touched(): something is pressed. */
function input(pad, touched, signal) {
  const held = new Map();                                     // key -> time it went down; negative: time to let go
  const update = () => {
    const now = performance.now(), a = [0, 0, 0, 0, 0, 0];
    let bits = 0;
    for (const g of top.document.hasFocus() ? navigator.getGamepads() : []) {
      if (!g || !g.connected || g.mapping !== 'standard') continue;
      PAD.forEach((n, j) => { if (g.buttons[j] && g.buttons[j].pressed) bits |= B[n]; });
      [g.axes[0], -g.axes[1], g.axes[2], -g.axes[3], g.buttons[6].value, g.buttons[7].value].forEach((v, j) => { if (Math.abs(v) > Math.abs(a[j])) a[j] = v; });
    }
    for (const [k, t] of held) if (t < 0 && now >= -t) held.delete(k);
    for (const k of held.keys()) { const n = KEYS[k]; bits |= B[n] || 0; if (AXES[n]) a[AXES[n][0]] = AXES[n][1]; }
    if (bits) touched();
    Atomics.store(pad, 0, bits);
    a.forEach((v, j) => Atomics.store(pad, 1 + j, Math.round(Math.max(-1, Math.min(1, v)) * 32767)));
  };
  addEventListener('keydown', e => {
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    if (KEYS[e.code]) { e.preventDefault(); if (!e.repeat) { held.set(e.code, performance.now()); update(); } }
    touched();
  }, { signal });
  addEventListener('keyup', e => {
    const t = held.get(e.code);
    if (t === undefined || t < 0) return;
    if (performance.now() - t < TAP) held.set(e.code, -(t + TAP)); else held.delete(e.code);
    update();
  }, { signal });
  addEventListener('blur', () => { held.clear(); update(); }, { signal });
  addEventListener('contextmenu', e => e.preventDefault(), { signal });        // a key let go while the menu is open would stay pressed
  addEventListener('pointerdown', touched, { signal });
  const timer = setInterval(update, 4);
  signal.addEventListener('abort', () => clearInterval(timer));
}

// ---- the game

/** A thread, as soon as its script is there. */
const thread = address => new Promise((ok, no) => {
  const worker = new Worker(address);
  worker.onmessage = () => ok(worker);
  worker.onerror = e => no(e.message || `${address} can't be loaded`);
});

async function start({ canvas, module, manifest, source, names, account, volume, files, report }) {
  const place = `/save/${account}/cm/`, address = name => files['charlie-1/' + name];
  const ctl = shared(Int32Array, 2), pad = shared(Int32Array, 7), ring = { ctl: shared(Int32Array, 4), data: shared(Float32Array, 65536 * 2), frames: 65536 };
  const closed = new AbortController(), gain = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' }).createGain();
  const trace = { log: [], stats: [], ring, gain };
  let worker = null, keeper = null, unlock = () => {};        // the game's thread; a promise of the one that keeps the saves
  let finished = null, late = null, over = false;             // the end, once it has begun; when it can't wait any longer; nothing is stored any more
  gain.gain.value = volume;

  const notes = { saves: '', sound: '' };                     // what the player has to know as long as it is so; the first of them is shown
  let shown = '';
  const note = (what, text) => {
    notes[what] = text;
    const first = notes.saves || notes.sound;
    if (first !== shown) report('message', { text: shown = first, keep: true });
  };

  /** The one way out: no more input, the last saves are stored, then the page is told. */
  const finish = (type, fields = {}) => finished = finished || Promise.resolve().then(async () => {       // not at once: abort() makes stop() call this again
    closed.abort();
    if (worker) worker.terminate();
    gain.context.close();
    await Promise.race([storeAll(), late = late || wait(LAST)]);
    over = true;                                              // another tab may have the saves now
    if (keeper) keeper.then(w => w.terminate(), () => { });
    unlock();
    notes.sound = '';                                         // that is over
    note('saves', stored === changed ? notes.saves : FULL);
    if (type === 'error' && notes.saves) fields.text = `${fields.text.replace(' Your saves are kept.', '')} ${notes.saves}`;
    report(type, fields);
  });
  const fail = (code, detail, text) => finish('error', { code, text: text || TEXTS[code], detail: [detail, ...trace.log.slice(-30)].join('\n') });

  /** Asks web/files.js for the saves, or has it store these. */
  const ask = async write => {
    const mine = keeper = keeper || twice(thread, address('files'));
    let timer = 0, answer;
    try {
      const w = await mine;
      answer = await new Promise((ok, no) => {
        timer = setTimeout(no, SILENT, 'files.js says nothing about the saves');
        w.onmessage = ({ data }) => ok(data);
        w.onerror = e => no('files.js: ' + e.message);
        w.postMessage({ saves: ['save', `${account}`, 'cm'], write });
      });
    } catch (e) {                                             // the next question goes to another one
      keeper = null;
      mine.then(w => w.terminate(), () => { });
      throw e;
    } finally { clearTimeout(timer); }
    if (answer.refused) throw answer.refused;
    return answer;
  };

  const all = new Map();                                      // name -> { timestamp, contents }: this account's saves
  const size = (name, bytes) => 2 * name.length + bytes.length + 1000, lost = new Set();          // lost: the names of those that there is no room for
  let changed = 0, stored = 0, writing = Promise.resolve(), again = 0;         // how often one of them has changed; how many of these changes are stored
  /** Stores them all, if one has changed, and says what keeps it from that. What is refused gets another try 5 s later, with the next save and at the end: the player
      may have made room. */
  const storeAll = () => writing = writing.then(async () => {
    if (over) return;
    clearTimeout(again);
    const now = changed;
    let text = lost.size ? MANY : '';
    if (now !== stored) try {
      await ask({ entries: [...all].map(([name, e]) => [place + name, e]) });
      stored = now;
    } catch (e) {                                             // a full disk isn't always named: the browser may only say that it gave up
      if (notes.saves !== FULL) trace.log.push('saves: ' + e);          // not each try: an error's details are the last 30 lines
      text = FULL;
      if (!finished) again = setTimeout(storeAll, REFUSED);
    }
    if (!over) note('saves', text);
  });
  const store = (name, contents) => {
    if (name === INSTALL_KEY) return;                         // only this script writes it: the next module that plays here copies it into its memory
    // a module that somebody else has built must not fill the space that all accounts and games share
    if ([...all].reduce((sum, [n, e]) => n === name ? sum : sum + size(n, e.contents), size(name, contents)) > MOST) lost.add(name); else {
      lost.delete(name);
      all.set(name, { timestamp: Date.now(), contents });
      changed++;
    }
    storeAll();
  };

  let box = null;
  if (names) {
    box = new SharedArrayBuffer(0x8A100);
    new Int32Array(box)[0] = 0x314E4C43;
    report('box', { buffer: box, base: 0 });
  }
  const env = { CM_PLAYER_NAME: names ? names.handle.replace(/[^0-9A-Za-z_ ]/g, '').slice(0, 16).trimEnd() : '' };        // what the game's fonts have
  if (/^(localhost|127\.0\.0\.1|.+\.localhost)$/.test(location.hostname)) for (const [k, v] of new URLSearchParams(top.location.search)) if (k.startsWith('CM_')) env[k] = v;

  (async () => {
    await (keeper = twice(thread, address('files')));         // not below: the saves are all right if this script can't be loaded
    try {
      unlock = await lock(`celllink-save-${account}-cm`);
      if (finished) return unlock();
      const { entries, old, damaged } = await ask();
      if (finished) return;
      for (const [name, e] of entries) all.set(name.slice(place.length), e);
      const told = TOLD + place;
      let news;                                                 // both are damaged, and the player doesn't know it yet: nothing is written over them before
      try {
        news = damaged && !(Date.now() < +sessionStorage.getItem(told));
        if (news) sessionStorage.setItem(told, Date.now() + 600000); else sessionStorage.removeItem(told);          // for one start and for ten minutes: later it may be about others
      } catch { news = false; }                                 // Firefox can be set to have no sessionStorage: it would stop here each time
      if (news) return fail('saves', 'both files are damaged', [...all.keys()].some(name => name !== INSTALL_KEY) ? TEXTS.older : TEXTS.damaged);
      if (old) changed++;
    } catch (e) { return fail('saves', String(e)); }
    navigator.storage.persist().catch(() => { });              // the saves are stored either way
    let { contents: key } = all.get(INSTALL_KEY) || {};
    if (!key || key.length !== 32) {                          // tells the others in a game that this is the same copy after a restart
      key = crypto.getRandomValues(new Uint8Array(32));
      all.set(INSTALL_KEY, { timestamp: Date.now(), contents: key });
      changed++;
    }
    storeAll();

    worker = await twice(thread, address('worker'));
    if (finished) return worker.terminate();
    worker.onerror = e => fail('game', `${e.message} (${e.filename}:${e.lineno})`);
    worker.onmessage = ({ data: { type, ...d } }) => {
      if (type === 'log') { trace.log.push(d.text); if (trace.log.length > 20000) trace.log.splice(0, 5000); }
      else if (type === 'stats') { trace.stats.push(d); if (trace.stats.length > 600) trace.stats.shift(); report('stats', { fps: d.fps, ms: d.ms }); }
      else if (type === 'save') store(d.name, d.bytes);
      else if (type === 'error') fail(d.code, d.detail, d.text);
      else if (type === 'ended') finish('ended');
      else report(type, d);
    };
    const screen = canvas.transferControlToOffscreen();
    worker.postMessage({ canvas: screen, module, files: { files: address('files'), loader: address('loader') }, source, list: manifest.files.map(([name, size]) => [name, size]),
      saves: [...all].filter(([name]) => name !== INSTALL_KEY).map(([name, e]) => [name, e.contents]), key, env, ctl, pad, ring, box }, [screen]);

    const hidden = () => { Atomics.store(ctl, HIDDEN, document.hidden ? 1 : 0); if (document.hidden) worker.postMessage({ hidden: true }); };
    document.addEventListener('visibilitychange', hidden, { signal: closed.signal });
    hidden();
    input(pad, () => { if (gain.context.state === 'suspended') gain.context.resume().catch(() => { }); }, closed.signal);          // no sound device: the next key asks again
    sound(address('worklet'), ring, gain).catch(e => { trace.log.push('no sound: ' + e); if (!finished) note('sound', 'The game has no sound. Leave it and start it again.'); });
  })().catch(e => {
    const why = String(e && e.stack || e);
    fail('game', e && e.message && !why.includes(e.message) ? `${e}\n${why}` : why);          // Firefox's stack leaves out what the error says
  });

  return {
    trace,
    volume(v) { gain.gain.value = v; },
    stop() {
      late = late || wait(LAST);
      Atomics.store(ctl, STOP, 1);
      if (box) { const words = new Int32Array(box); Atomics.add(words, 1, 1); Atomics.notify(words, 1); }       // it may be waiting for the others
      return new Promise(ok => {
        const end = () => finish('ended').then(ok);
        if (finished || !worker) return end();
        closed.signal.addEventListener('abort', end);
        setTimeout(end, STOP_WAIT);                           // it doesn't answer: a level loads. What it saved is here already.
      });
    },
  };
}

return { needs, start };

})();
