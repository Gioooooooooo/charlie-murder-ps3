// test_start.js: web/start.js with a made-up browser around it and a made-up thread in the place of the game's, so it needs no game files. It has what
// the website relies on: one last report, after the last save; the name, the saves and the shared memory of a player who is signed in; and what is pressed.
'use strict';
const test = require('node:test'), assert = require('node:assert'), fs = require('fs'), path = require('path');
const SOURCE = fs.readFileSync(path.join(__dirname, '..', 'start.js'), 'utf8'), KEY = '/save/7/cm/net_install.bin', GAME = '/save/7/cm/Game_Data/game.sav';
const sleep = ms => new Promise(ok => setTimeout(ok, ms)), save = (n = 3, name = 'Game_Data/game.sav') => ({ type: 'save', name, bytes: new Uint8Array(n) });
/** Waits until something is so; not for ever, which would keep the whole run open. */
const until = async test => { for (const end = performance.now() + 20000; !test(); await sleep(1)) if (performance.now() > end) throw new Error('it never came to ' + test); };

/** Account 7 starts the game, as far as `ready`. stored: { name: bytes } of everybody; taken: another tab has the saves; unreadable: the browser can't
    read them; full: there is no room for a save; late: another tab gives the saves back when this promise says so; refused: { worker, worklet }, how
    often the website turns that script away. */
async function start({ ready = 'given', stored = {}, names = null, taken = false, unreadable = false, full = false, late = null, pads = [], focus = true, refused = {} } = {}) {
  const files = new Map(Object.entries(stored)), events = new EventTarget(), reports = [], limits = [], asked = { worker: 0, worklet: 0 };
  const g = { files, events, reports, limits, asked, full, failures: 0, waits: false, lock: null, get open() { return connections.size; }, worker: null, given: null, sound: false, say: data => g.worker.onmessage({ data }) };
  const here = script => ++asked[script] > (refused[script] || 0), failed = new Set();        // failed: sound scripts that a browser doesn't ask for again
  const inside = range => [...files].filter(([n]) => range(n)), connections = new Set();
  const connect = () => ({
    close() { connections.delete(this); },
    transaction() {
      if (!connections.has(this)) throw Object.assign(new Error('closing'), { name: 'InvalidStateError' });
      const puts = [], t = { objectStore: () => ({
        put: (bytes, name) => puts.push([name, bytes]), getAllKeys: range => ({ result: inside(range).map(([n]) => n) }), getAll: range => ({ result: inside(range).map(([, b]) => b) }),
      }) };
      setTimeout(() => {
        if (puts.length ? g.full : unreadable) { g.failures++; connections.clear(); t.error = Object.assign(new Error('full'), { name: 'QuotaExceededError' }); return t.onabort(); }
        for (const [name, bytes] of puts) files.set(name, bytes);
        t.oncomplete();
      }, 5);
      return t;
    },
  });
  const browser = {
    location: { hostname: 'example.org' }, top: { document: { hasFocus: () => focus }, location: { search: '?CM_PLAYER_NAME=Eve&CM_INPUT=1-2:A' } },
    document: Object.assign(new EventTarget(), { hidden: false }), addEventListener: events.addEventListener.bind(events),
    navigator: { getGamepads: () => pads, storage: { persist() { } },
      locks: { async request(name, options, held) { if (taken) throw new Error('TimeoutError'); g.waits = true; await late; g.lock = name; await held(); g.lock = null; } } },
    IDBKeyRange: { bound: (from, to, after, before) => n => (after ? n > from : n >= from) && (before ? n < to : n <= to) }, indexedDB: { open() { const r = { result: connect() }; connections.add(r.result); setTimeout(() => r.onsuccess(), 5); return r; } },
    AudioContext: class { audioWorklet = { addModule: async a => { if (failed.has(a) || !here('worklet')) { failed.add(a); throw new Error('AbortError'); } } }; createGain() { return { gain: {}, context: this, connect: x => x }; } close() { } },
    AudioWorkletNode: class { constructor() { g.sound = true; } connect(x) { return x; } },
    Worker: class {
      constructor() { g.worker = this; setTimeout(() => here('worker') ? this.onmessage({ data: { type: 'here' } }) : this.onerror(new Event('error'))); }
      postMessage(m) { g.given = g.given || m; }
      terminate() { g.worker = null; }
    },
    setInterval: (f, ms) => setInterval(f, ms).unref(), setTimeout: (f, ms) => { if (ms === 2000) setTimeout(f); else limits.push({ f, ms }); },      // the end of a longer wait is the test's to choose
  };
  new Function(...Object.keys(browser), SOURCE)(...Object.values(browser));
  g.game = await globalThis.CellLinkGames.cm.start({ canvas: { transferControlToOffscreen: () => ({}) }, module: {}, manifest: { files: [] }, source: {}, names, account: 7, volume: 1, files: {},
    report: (type, fields) => reports.push({ type, ...fields, stored: files.size }) });
  await until(() => g[ready] || reports.some(r => r.type === 'error'));
  return g;
}

test('a player who is signed in', async () => {
  const bytes = new Uint8Array([1, 2, 3]), stored = Object.fromEntries([GAME, '/save/70/cm/Game_Data/game.sav', '/save/7/other/game.sav', '/save/guest/cm/Game_Data/game.sav'].map(n => [n, bytes]));
  const g = await start({ names: { handle: 'Ada.Byron_of_London' }, stored }), { saves, key, env, box } = g.given, [{ type, buffer, base }] = g.reports;
  assert.deepEqual([type, base, buffer.byteLength, new Int32Array(buffer)[0]], ['box', 0, 0x8A100, 0x314E4C43]);           // as web/net_web.c has it
  assert.equal(box, buffer);
  assert.deepEqual(saves, [['Game_Data/game.sav', bytes]]);                         // nobody else's
  assert.equal(g.lock, 'celllink-save-7-cm');
  assert.deepEqual(env, { CM_PLAYER_NAME: 'AdaByron_of_Lond' });                    // and nothing from the address
  assert.deepEqual([key.length, g.files.get(KEY)], [32, key]);
  const words = new Int32Array(buffer), bell = words[1], stopped = g.game.stop();
  assert.deepEqual([g.given.ctl[0], words[1]], [1, bell + 1]);                      // it may be waiting for the others
  g.say({ type: 'ended' });
  await stopped;
});

test('the key that tells the others which copy this is', async () => {
  const g = await start({ stored: { [KEY]: new Uint8Array(1000) } }), { key } = g.given;
  assert.equal(key.length, 32);
  g.say({ type: 'save', name: 'net_install.bin', bytes: new Uint8Array(1000) });    // a module can't choose what the next one gets
  g.say({ type: 'ended' });
  await g.game.stop();
  assert.equal(g.files.get(KEY), key);
  const next = await start({ stored: Object.fromEntries(g.files) });
  assert.equal(next.given.key, key);
  assert.deepEqual(next.given.saves, []);
  next.say({ type: 'ended' });
});

test('one last report, after the last save', async () => {
  const g = await start();
  g.say({ type: 'running' });
  g.say(save());
  await until(() => g.open);                                                        // it is being stored when the next one comes
  for (const m of [save(4), { type: 'ended' }, { type: 'error', code: 'game' }]) g.say(m);
  await g.game.stop();
  assert.deepEqual(g.reports.map(r => [r.type, r.stored]), [['running', 1], ['ended', 2]]);
  assert.equal(g.files.get(GAME).length, 4);
  assert.deepEqual([g.lock, g.open, g.worker], [null, 0, null]);
});

test('a save that finds no room', async () => {
  const g = await start({ full: true });
  for (let i = 0; i < 3; i++) g.say(save());
  g.say({ type: 'error', code: 'game', detail: 'x' });
  await g.game.stop();
  assert.deepEqual(g.reports.map(r => r.text), ["Your game can't save. Free some space on this PC.", 'The game stopped because of an error.']);        // and not that they are kept
});

test('a save that found no room is stored later, when the player has made some', async () => {
  const g = await start(), B = '/save/7/cm/b';
  const refused = async m => { const before = g.failures; g.full = true; g.say(m); await until(() => g.failures > before); g.full = false; };
  await refused(save(1));
  g.say(save(2, 'b'));
  await until(() => g.files.has(B));
  assert.equal(g.files.get(GAME).length, 1);                                        // with the next one
  await refused(save(3, 'b'));
  g.say({ type: 'ended' });
  await g.game.stop();
  assert.equal(g.files.get(B).length, 3);                                           // or at the end
  assert.deepEqual(g.reports.map(r => r.type), ['message', 'ended']);
});

test('a module that somebody else has built stores no more than 16 MB', async () => {
  const MB = 1 << 20, g = await start({ stored: { [GAME]: new Uint8Array(6 * MB) } });
  for (const m of [save(6 * MB, '\uffffa'), save(6 * MB, 'b'), save(0, 'c'.repeat(5 * MB)), save(5 * MB), save(4 * MB, 'd'), save(MB - 4100, 'e'), { type: 'ended' }]) g.say(m);
  await g.game.stop();
  assert.deepEqual([...g.files].map(([n, b]) => [n, Math.ceil(b.length / MB)]).filter(([n]) => n !== KEY), [[GAME, 5], ['/save/7/cm/\uffffa', 6], ['/save/7/cm/d', 4], ['/save/7/cm/e', 1]]);
  assert.deepEqual(g.reports.map(r => r.text || r.type), ["Your game can't save. Remove your saves from this browser to make room.", 'ended']);
  const next = await start({ stored: Object.fromEntries(g.files) });                // with the install key they are over the limit now, and all of them count
  next.say(save(MB - 6000, 'f'));
  next.say({ type: 'ended' });
  await next.game.stop();
  assert.deepEqual([next.given.saves.length, next.files.has('/save/7/cm/f')], [4, false]);
});

test('leaving while the game still starts', async () => {
  for (const ready of ['waits', 'lock', 'open', 'worker']) for (const stored of [{}, { [KEY]: new Uint8Array(32) }]) {
    let give;
    const g = await start({ ready, stored, late: ready === 'waits' && new Promise(ok => { give = ok; }) });
    await g.game.stop();
    if (give) give();
    await sleep(100);
    assert.deepEqual([g.given, g.worker, g.lock, g.open, g.reports.map(r => r.type)], [null, null, null, 0, ['ended']], `${ready} ${Object.keys(stored)}`);
  }
});

test('a game that does not answer', async () => {
  const g = await start(), stopped = g.game.stop(), [{ f, ms }] = g.limits;
  assert.ok(ms < 10000);                                                            // then the website takes the frame away
  f();
  await stopped;
  assert.deepEqual(g.reports.map(r => r.type), ['ended']);
});

test('a script that the website turns away is asked for once more', async () => {
  const g = await start({ refused: { worker: 1, worklet: 1 } });
  await until(() => g.sound || g.reports.length);
  assert.deepEqual([g.asked, g.reports], [{ worker: 2, worklet: 2 }, []]);
  g.say({ type: 'ended' });
  const quiet = await start({ refused: { worklet: 2 } });
  await until(() => quiet.reports.length);
  assert.deepEqual([quiet.asked.worklet, quiet.reports.map(r => r.text)], [2, ['The game has no sound. Leave it and start it again.']]);
  quiet.say({ type: 'ended' });
  const none = await start({ refused: { worker: 2 } });
  assert.deepEqual([none.asked.worker, none.given, none.reports.map(r => r.type + ' ' + r.code)], [2, null, ['error game']]);
});

test('without the saves the game does not start', async () => {                      // it would write over them
  for (const why of [{ taken: true }, { unreadable: true }]) {
    const g = await start(why);
    assert.deepEqual([g.given, g.reports.map(r => r.code)], [null, ['saves']]);
  }
});

test('whatever is pressed is player 1', async () => {
  const pad = (axes, ...down) => ({ connected: true, mapping: 'standard', axes, buttons: Array.from({ length: 17 }, (_, i) => ({ pressed: down.includes(i), value: +down.includes(i) })) });
  const g = await start({ pads: [pad([0.1, 0, 0, 0]), pad([-1, 0, 0, 1], 0, 7), null, pad([0, 0, 0, 0])] }), words = g.given.pad;
  const key = (type, code) => g.events.dispatchEvent(Object.assign(new Event(type), { code }));
  key('keydown', 'KeyX');
  assert.deepEqual([...words], [0x3000, -32767, 0, 0, -32767, 0, 32767]);           // one gamepad's A, sticks and right trigger, the keyboard's B
  key('keyup', 'KeyX');
  assert.equal(words[0], 0x3000);                                                   // a short tap waits for the game to look
  await until(() => words[0] !== 0x3000);
  assert.equal(words[0], 0x1000);
  g.say({ type: 'ended' });
});

test('keys, and what is not for the game', async () => {
  const g = await start({ pads: [{ connected: true, mapping: 'standard', axes: [1, 0, 0, 0], buttons: Array(17).fill({ pressed: true, value: 1 }) }], focus: false });
  const words = g.given.pad, none = Array(7).fill(0), M = 32767;
  await sleep(20);
  assert.deepEqual([...words], none);                                               // a gamepad, while the player writes to somebody on the page
  for (const [code, ...pressed] of [['Enter', 0x10], ['Escape', 0x20], ['Backspace', 0x20], ['Space', 0x1000], ['KeyZ', 0x1000], ['KeyX', 0x2000], ['KeyC', 0x4000], ['KeyV', 0x8000], ['KeyQ', 0x100], ['KeyE', 0x200],
    ['ArrowUp', 1, 0, M], ['ArrowDown', 2, 0, -M], ['ArrowLeft', 4, -M], ['ArrowRight', 8, M], ['KeyW', 0, 0, M], ['KeyS', 0, 0, -M], ['KeyA', 0, -M], ['KeyD', 0, M],
    ['KeyI', 0, 0, 0, 0, M], ['KeyK', 0, 0, 0, 0, -M], ['KeyJ', 0, 0, 0, -M], ['KeyL', 0, 0, 0, M], ['Digit1', 0, 0, 0, 0, 0, M], ['Digit3', 0, 0, 0, 0, 0, 0, M], ['KeyB', 0]]) {
    g.events.dispatchEvent(Object.assign(new Event('keydown'), { code }));
    assert.deepEqual([...words], [...pressed, ...none].slice(0, 7), code);
    g.events.dispatchEvent(new Event('blur'));                                      // the player looks at another window and lets the key go there
    assert.deepEqual([...words], none, code);
  }
  const copy = Object.assign(new Event('keydown', { cancelable: true }), { code: 'KeyC', ctrlKey: true });
  g.events.dispatchEvent(copy);
  assert.deepEqual([[...words], copy.defaultPrevented], [none, false]);             // the browser's own
  g.game.volume(0.3);
  assert.equal(g.game.trace.gain.gain.value, 0.3);
  g.say({ type: 'ended' });
});
