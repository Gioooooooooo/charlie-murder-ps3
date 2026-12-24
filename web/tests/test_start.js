// test_start.js: web/start.js with a made-up browser around it and made-up threads in the place of the game's and of the one that keeps the saves, so it needs no
// game files. It has what the website relies on: one last report, after the last save; the name, the saves and the shared memory of a player who is signed in; and
// what is pressed. And web/files.js's way into the player's folder; test_saves.js has the saves in it.
'use strict';
const test = require('node:test'), assert = require('node:assert'), fs = require('fs'), path = require('path');
const SOURCE = fs.readFileSync(path.join(__dirname, '..', 'start.js'), 'utf8'), KEY = '/save/7/cm/net_install.bin', GAME = '/save/7/cm/Game_Data/game.sav';
const sleep = ms => new Promise(ok => setTimeout(ok, ms)), save = (n = 3, name = 'Game_Data/game.sav') => ({ type: 'save', name, bytes: new Uint8Array(n) });
/** Waits until something is so; not for ever, which would keep the whole run open. */
const until = async test => { for (const end = performance.now() + 20000; !test(); await sleep(1)) if (performance.now() > end) throw new Error('it never came to ' + test); };
const FULL = "Your game can't save: this PC may have too little free disk space.", MANY = "Your game can't save. Remove your saves from this browser to make room.", STOPPED = 'The game stopped because of an error.';

/** Account 7 starts the game, as far as `ready`. stored: { path: bytes }, its saves; old: they are in no copy yet; taken: another tab has them; unreadable, full: they
    can't be read or written; damaged: neither copy is good any more; tab: this tab's sessionStorage, or null; dumb: web/files.js says nothing about them; late: another
    tab gives them back when this promise says so; refused: { worker, files, worklet }, how often the website turns that script away; broken: an error in place of the
    canvas's picture. */
async function start({ ready = 'given', stored = {}, old = false, damaged = false, tab = new Map(), names = null, taken = false, unreadable = false, full = false, dumb = false, late = null, pads = [], focus = true, refused = {}, broken = null } = {}) {
  const events = new EventTarget(), reports = [], limits = [], asked = { worker: 0, files: 0, worklet: 0 }, entries = Object.entries(stored).map(([n, contents]) => [n, { timestamp: 1, contents }]);
  // stored: what the last write left, with the number of writes; keeper: the thread that keeps the saves, busy while it answers
  const g = { events, reports, limits, asked, full, dumb, stored: new Map(entries), writes: 0, failures: 0, waits: false, lock: null, worker: null, keeper: null, busy: false, given: null, sound: false, say: data => g.worker.onmessage({ data }) };
  const here = script => ++asked[script] > (refused[script] || 0), failed = new Set();        // failed: sound scripts that a browser doesn't ask for again
  const answer = ({ saves, write }) => {
    assert.deepEqual(saves, ['save', '7', 'cm']);
    assert.equal(g.lock, 'celllink-save-7-cm');                                     // or another tab reads what is here before the last save
    if (write ? g.full : unreadable) { g.failures++; return { refused: 'QuotaExceededError' }; }
    if (!write) return { entries: [...g.stored], old, ...(damaged && { damaged }) };
    g.stored = new Map(write.entries); g.writes++;
    return {};
  };
  const browser = {
    location: { hostname: 'example.org' }, top: { document: { hasFocus: () => focus }, location: { search: '?CM_PLAYER_NAME=Eve&CM_INPUT=1-2:A' } },
    sessionStorage: tab && { getItem: name => tab.get(name) ?? null, setItem: (name, value) => { tab.set(name, `${value}`); }, removeItem: name => { tab.delete(name); } },
    document: Object.assign(new EventTarget(), { hidden: false }), addEventListener: events.addEventListener.bind(events),
    navigator: { getGamepads: () => pads, storage: { persist: async () => { throw new TypeError('no lasting storage here'); } },          // the game does without
      locks: { async request(name, options, held) { if (taken) throw new Error('TimeoutError'); g.waits = true; await late; g.lock = name; await held(); g.lock = null; } } },
    AudioContext: class { audioWorklet = { addModule: async a => { if (failed.has(a) || !here('worklet')) { failed.add(a); throw new Error('AbortError'); } } }; createGain() { return { gain: {}, context: this, connect: x => x }; } close() { } },
    AudioWorkletNode: class { constructor() { g.sound = true; } connect(x) { return x; } },
    Worker: class {
      constructor(address) {
        const [name] = address.split('#');
        this.is = name === 'files' ? 'keeper' : 'worker'; g[this.is] = this;
        setTimeout(() => { if (here(name)) return this.onmessage({ data: { tick: 0 } }); this.terminate(); this.onerror(new Event('error')); });
      }
      postMessage(m) {
        if (this.is === 'worker') { g.given = g.given || m; return; }
        assert.equal(g.busy, false);                                                // one question at a time
        g.busy = true;
        m = structuredClone(m);
        setTimeout(() => { if (g.keeper === this && !g.dumb) { const data = answer(m); g.busy = false; this.onmessage({ data }); } }, 5);
      }
      terminate() { if (g[this.is] === this) g[this.is] = null; if (this.is === 'keeper') g.busy = false; }
    },
    setInterval: (f, ms) => setInterval(f, ms).unref(),
    setTimeout: (f, ms, ...a) => { if (ms === 2000) setTimeout(f); else limits.push({ ms, end: () => f(...a) }); },      // the end of a longer wait is the test's to choose
  };
  new Function(...Object.keys(browser), SOURCE)(...Object.values(browser));
  g.game = await globalThis.CellLinkGames.cm.start({ canvas: { transferControlToOffscreen() { if (broken) throw broken; return {}; } }, module: {}, manifest: { files: [] }, source: {}, names, account: 7, volume: 1,
    files: { 'charlie-1/worker': 'worker', 'charlie-1/files': 'files', 'charlie-1/worklet': 'worklet' }, report: (type, fields) => reports.push({ type, ...fields, writes: g.writes }) });
  await until(() => g[ready] || reports.some(r => r.type === 'error'));
  return g;
}

/** The end of the wait that is this long. */
const end = (g, ms) => g.limits.findLast(l => l.ms === ms).end();

test('a player who is signed in', async () => {
  const bytes = new Uint8Array([1, 2, 3]), g = await start({ names: { handle: 'Ada.Byron_of_London' }, stored: { [GAME]: bytes } }), { saves, key, env, box } = g.given, [{ type, buffer, base }] = g.reports;
  assert.deepEqual([type, base, buffer.byteLength, new Int32Array(buffer)[0]], ['box', 0, 0x8A100, 0x314E4C43]);           // as web/net_web.c has it
  assert.equal(box, buffer);
  assert.deepEqual(saves, [['Game_Data/game.sav', bytes]]);
  assert.equal(g.lock, 'celllink-save-7-cm');
  assert.deepEqual(env, { CM_PLAYER_NAME: 'AdaByron_of_Lond' });                    // and nothing from the address
  await until(() => g.writes);
  assert.deepEqual([key.length, g.stored.get(KEY).contents, g.stored.get(GAME)], [32, key, { timestamp: 1, contents: bytes }]);
  const words = new Int32Array(buffer), bell = words[1], woken = Atomics.waitAsync(words, 1, bell).value, stopped = g.game.stop();
  assert.deepEqual([g.given.ctl[0], words[1]], [1, bell + 1]);
  assert.equal(await Promise.race([woken, sleep(1000)]), 'ok');                     // it may be waiting for the others
  g.say({ type: 'ended' });
  await stopped;
});

test('the key that tells the others which copy this is', async () => {
  const g = await start({ stored: { [KEY]: new Uint8Array(1000) } }), { key } = g.given;
  assert.equal(key.length, 32);
  g.say({ type: 'save', name: 'net_install.bin', bytes: new Uint8Array(1000) });    // a module can't choose what the next one gets
  g.say({ type: 'ended' });
  await g.game.stop();
  assert.deepEqual([...g.stored.keys(), g.stored.get(KEY).contents], [KEY, key]);
  for (const old of [false, true]) {
    const next = await start({ stored: { [KEY]: key }, old });
    assert.deepEqual([next.given.key, next.given.saves], [key, []]);
    next.say({ type: 'ended' });
    await next.game.stop();
    assert.equal(next.writes, +old);                                                // nothing is new, but what is in no copy yet gets one
  }
});

test('one last report, after the last save', async () => {
  const g = await start(), t = Date.now();
  await until(() => g.writes);
  g.say({ type: 'running' });
  g.say(save());
  await until(() => g.busy);                                                        // it is being stored when the next one comes
  for (const m of [save(4), save(5, 'b'), { type: 'ended' }, { type: 'error', code: 'game' }]) g.say(m);
  await g.game.stop();
  assert.deepEqual(g.reports.map(r => [r.type, r.writes]), [['running', 1], ['ended', 3]]);
  assert.deepEqual([...g.stored].map(([n, e]) => [n, e.contents.length]), [[KEY, 32], [GAME, 4], ['/save/7/cm/b', 5]]);             // all of them each time
  assert.ok(g.stored.get(GAME).timestamp >= t);                                     // the website tells the player from when a save is
  assert.deepEqual([g.lock, g.keeper, g.worker], [null, null, null]);
});

test('a save that finds no room', async () => {
  const g = await start({ full: true });
  for (let i = 0; i < 3; i++) g.say(save());
  g.say({ type: 'error', code: 'game', detail: 'x' });
  await g.game.stop();
  assert.deepEqual(g.reports.map(r => r.text), [FULL, `${STOPPED} ${FULL}`]);       // and not that they are kept
  for (const [full, end] of [[true, FULL], [false, 'Your saves are kept.']]) {
    const g = await start({ full });
    g.say(save());
    g.say({ type: 'error', code: 'gpu-lost' });
    await g.game.stop();
    assert.equal(g.reports.at(-1).text, 'The graphics card stopped answering, so the game had to stop. ' + end);
  }
});

test('a save that found no room is stored later, when the player has made some', async () => {
  const g = await start(), B = '/save/7/cm/b', heard = [];
  await until(() => g.writes);
  const refused = async m => { const before = g.failures; g.full = true; g.say(m); await until(() => g.failures > before && !g.busy); await until(() => g.reports.at(-1).text === FULL); };
  const stored = async (name, n) => { await until(() => g.stored.has(name) && g.stored.get(name).contents.length === n); await until(() => g.reports.at(-1).text === ''); heard.push(...g.reports.splice(0).map(r => r.text)); };
  await refused(save(1));
  end(g, 5000);                                                                     // the next try finds it as full as before, and says nothing new
  await until(() => g.failures === 2);
  assert.equal(g.game.trace.log.filter(l => /^saves: /.test(l)).length, 1);          // for the details of an error: 30 lines, and not all of them this one
  g.full = false;
  end(g, 5000);
  await stored(GAME, 1);
  await refused(save(2));
  g.full = false;
  g.say(save(2, 'b'));                                                              // with the next one
  await stored(GAME, 2);
  await refused(save(3, 'b'));
  g.full = false;
  g.say({ type: 'ended' });                                                         // or at the end
  await g.game.stop();
  assert.equal(g.stored.get(B).contents.length, 3);
  assert.deepEqual([heard, g.reports.map(r => r.text ?? r.type)], [[FULL, '', FULL, ''], [FULL, '', 'ended']]);
});

test('web/files.js says nothing about the saves', async () => {
  const none = await start({ ready: 'busy', dumb: true });
  end(none, 20000);
  await until(() => none.reports.length);
  assert.deepEqual([none.given, none.keeper, none.lock, none.reports.map(r => [r.code, r.detail])], [null, null, null, [['saves', 'files.js says nothing about the saves']]]);
  const g = await start(), first = g.keeper;
  await until(() => g.writes);
  g.dumb = true;
  g.say(save());
  await until(() => g.busy);
  end(g, 20000);
  await until(() => g.reports.length);
  assert.deepEqual([g.keeper, g.reports.map(r => r.text)], [null, [FULL]]);
  g.dumb = false;
  end(g, 5000);                                                                     // another one is asked
  await until(() => g.reports.length === 2);
  assert.ok(g.keeper && g.keeper !== first);
  assert.deepEqual([g.stored.has(GAME), g.reports[1].text], [true, '']);
  g.dumb = true;                                                                    // and while the game ends there is no time to wait for that
  g.say(save(9));
  const stopped = g.game.stop();
  g.say({ type: 'ended' });
  await until(() => g.busy && !g.worker);
  end(g, 9000);
  await stopped;
  assert.deepEqual([g.keeper, g.lock, g.reports.slice(2).map(r => r.text ?? r.type)], [null, null, [FULL, 'ended']]);
});

test('a module that somebody else has built stores no more than 16 MB', async () => {
  const MB = 1 << 20, g = await start({ stored: { [GAME]: new Uint8Array(6 * MB) } });
  for (const m of [save(6 * MB, '\uffffa'), save(6 * MB, 'b'), save(0, 'c'.repeat(5 * MB)), save(5 * MB), save(4 * MB, 'd'), save(MB - 5200, 'e'), { type: 'ended' }]) g.say(m);
  await g.game.stop();
  assert.deepEqual([...g.stored].map(([n, e]) => [n, Math.ceil(e.contents.length / MB)]).filter(([n]) => n !== KEY), [[GAME, 5], ['/save/7/cm/\uffffa', 6], ['/save/7/cm/d', 4], ['/save/7/cm/e', 1]]);
  assert.deepEqual(g.reports.map(r => r.text || r.type), [MANY, 'ended']);
  const next = await start({ stored: Object.fromEntries([...g.stored].map(([n, e]) => [n, e.contents])) });                    // they count from the start
  next.say(save(1, 'f'));
  await until(() => next.reports.length);
  next.say(save(0, 'e'));                                                           // smaller than the one that is there: so there is room now
  next.say(save(1, 'f'));
  await until(() => next.reports.length === 2);
  next.say({ type: 'ended' });
  await next.game.stop();
  assert.deepEqual([next.given.saves.length, next.stored.has('/save/7/cm/f'), next.reports.map(r => r.text ?? r.type)], [4, true, [MANY, '', 'ended']]);
});

test('leaving while the game still starts', async () => {
  for (const ready of ['waits', 'lock', 'keeper', 'busy', 'worker']) for (const stored of [{}, { [KEY]: new Uint8Array(32) }]) {
    let give;
    const g = await start({ ready, stored, late: ready === 'waits' && new Promise(ok => { give = ok; }) });
    await g.game.stop();
    if (give) give();
    await sleep(100);
    assert.deepEqual([g.given, g.worker, g.keeper, g.lock, g.reports.map(r => r.type)], [null, null, null, null, ['ended']], `${ready} ${Object.keys(stored)}`);
  }
});

test('a game that does not answer', async () => {
  const g = await start(), stopped = g.game.stop();
  assert.ok(g.limits.every(l => l.ms < 10000 || l.ms === 20000));                   // after 10 s the website takes the frame away
  assert.ok(g.limits.some(l => l.ms === 9000));                                     // and the last save's time counts from now, not from the end of the wait for the game
  end(g, 8000);
  await stopped;
  assert.deepEqual(g.reports.map(r => r.type), ['ended']);
});

test('a script that the website turns away is asked for once more', async () => {
  const g = await start({ refused: { worker: 1, files: 1, worklet: 1 } });
  await until(() => g.sound || g.reports.length);
  assert.deepEqual([g.asked, g.reports], [{ worker: 2, files: 2, worklet: 2 }, []]);
  g.say({ type: 'ended' });
  const quiet = await start({ refused: { worklet: 2 } });
  await until(() => quiet.reports.length);
  quiet.say({ type: 'ended' });
  await quiet.game.stop();
  assert.deepEqual([quiet.asked.worklet, quiet.reports.map(r => r.text ?? r.type)], [2, ['The game has no sound. Leave it and start it again.', '', 'ended']]);
  for (const name of ['worker', 'files']) {
    const none = await start({ refused: { [name]: 2 } });
    assert.deepEqual([none.asked[name], none.given, none.keeper, none.reports.map(r => [r.type, r.code, r.detail])], [2, null, null, [['error', 'game', `${name}#2 can't be loaded`]]]);
  }
});

test("the browser stops the sound: the game must not wait for it, and goes on when the sound can't come back", async () => {
  const g = await start(), { ring, gain: { context } } = g.game.trace;
  let asked = 0;
  await until(() => g.sound);
  ring.ctl[2] = 1;                                                                  // as web/worklet.js does when it plays
  context.state = 'suspended';
  context.onstatechange();
  assert.equal(ring.ctl[2], 0);
  context.resume = async () => { asked++; throw new Error('InvalidStateError'); };
  for (const type of ['keydown', 'keyup']) g.events.dispatchEvent(Object.assign(new Event(type), { code: 'KeyX' }));
  await sleep(100);                                                                 // a refusal that nobody catches ends the game on the website, and this test
  assert.ok(asked);
  g.say({ type: 'ended' });
});

test('no memory for the game', async () => {                                       // Chromium's error, and what Firefox throws
  const source = fs.readFileSync(path.join(__dirname, '..', 'worker.js'), 'utf8') + '\nreturn onmessage;';
  for (const why of [new RangeError('Cannot allocate Wasm memory for new instance'), 'out of memory']) {
    const said = [], self = {}, begin = new Function('self', 'onmessage', 'postMessage', 'importScripts', 'openFiles', 'WebAssembly', source)(
      self, null, m => said.push(m), () => { if (self.Module) self.Module.instantiateWasm({}); }, async () => new Map(), { instantiate: async () => { throw why; } });
    begin({ data: { ctl: new Int32Array(2), files: {} } });
    await until(() => said.at(-1).type === 'error');
    assert.equal(said.at(-1).code, 'memory');
  }
});

test('the details of an error say what it was, once', async () => {
  const chrome = 'Error: no canvas\n    at start (start.js:1:2)', firefox = 'start@https://example.org/start.js:1:2\n';           // each browser's stack
  for (const [stack, detail] of [[chrome, chrome], [firefox, 'Error: no canvas\n' + firefox], [undefined, 'Error: no canvas']]) {
    const g = await start({ broken: Object.assign(new Error('no canvas'), { stack }) });
    assert.deepEqual(g.reports.map(r => [r.code, r.detail]), [['game', detail]]);
  }
});

test('without the saves the game does not start', async () => {                      // it would write over them
  for (const why of [{ taken: true }, { unreadable: true }]) {
    const g = await start(why);
    assert.deepEqual([g.given, g.reports.map(r => r.code)], [null, ['saves']]);
  }
});

test('neither copy of the saves is good any more: the player hears so before anything is written, and the next start in this tab goes on with what is left', async () => {
  const key = new Uint8Array(32), bytes = new Uint8Array([1, 2]), tab = new Map(), damaged = "in this browser are damaged and can't be read any more. If you try again, the game";
  const none = `Your saves ${damaged} starts from the beginning.`, older = `Your last saves ${damaged} goes on from an older save.`;
  for (const [stored, text, saves] of [[{}, none, []], [{ [KEY]: key }, none, []], [{ [KEY]: key, [GAME]: bytes }, older, [['Game_Data/game.sav', bytes]]]]) {
    const o = { stored, old: KEY in stored, damaged: true, tab };
    const hears = async more => {
      const g = await start({ ...o, ...more });
      assert.deepEqual([g.given, g.writes, g.lock, g.keeper, g.reports.map(r => [r.type, r.code, r.text])], [null, 0, null, null, [['error', 'saves', text]]]);
    };
    const goesOn = async more => {
      const g = await start({ ...o, ...more });
      assert.deepEqual(g.given.saves, saves);
      await until(() => g.writes);
      g.say({ type: 'ended' });
      await g.game.stop();
      assert.deepEqual([new Set(g.stored.keys()), g.reports.map(r => r.type)], [new Set([...Object.keys(stored), KEY]), ['ended']]);
    };
    await hears();                                                                  // each time that it happens, also when the player has gone on once before
    await hears({ tab: new Map() });                                                // another tab, and the saves of somebody else: nobody has told this player
    await hears({ tab: new Map([...tab].map(([name, value]) => [name.replace('7', 'guest'), value])) });
    const later = ms => { for (const [name, value] of tab) tab.set(name, `${value - ms}`); };
    later(600000);
    await hears();                                                                  // a tab that was left open: others may be damaged now
    await goesOn({ damaged: false });                                               // good ones meanwhile, as when CellLink has sent its copy: that was another time
    await hears();
    later(590000);
    await goesOn();
    await goesOn({ tab: new Map([['celllink.damaged/save/7/cm/', `${Date.now() + 600000}`]]) });          // the website has said so before, and has written that down itself
    for (const damaged of [false, true]) await goesOn({ damaged, tab: null });       // it must not stop anybody for ever
    await goesOn({ tab: Object.assign(new Map(), { set() { throw new Error('QuotaExceededError'); } }) });          // nor when it is full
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

test('the folder: its handle, or in Firefox the list of its files', async () => {
  const { openFiles } = new Function('self', fs.readFileSync(path.join(__dirname, '..', 'files.js'), 'utf8') + '\nreturn { openFiles };')({ onmessage() { } });
  const a = new Blob(['abc']), b = new Blob(['12345']), list = [['a.bin', 3], ['Content/B.xnb', 5]], open = (source, list) => openFiles({ ...source, root: 'title' }, list, () => { });
  const get = (at, n) => { if (!at[n]) throw Object.assign(new Error(n), { name: at.error || 'NotFoundError' }); return at[n]; };
  const handle = at => ({ async *keys() { if (at.away) throw new DOMException('', 'NotFoundError'); }, getDirectoryHandle: async n => handle(get(at, n)), getFileHandle: async n => ({ getFile: async () => get(at, n) }) });
  for (const source of [{ folder: handle({ title: { 'a.bin': a, Content: { 'B.xnb': b } } }) }, { files: new Map([['title/a.bin', a], ['title/content/b.xnb', b]]) }]) {
    const files = await open(source, list);
    assert.deepEqual(list.map(([n]) => files.get(n).size), [3, 5]);
    assert.equal(new TextDecoder().decode(await files.get('Content/B.xnb').later(1, 3)), '23');
    await assert.rejects(open(source, [['c.bin', 1]]), { code: 'folder', message: '"c.bin" is missing in the folder. Build it again.' });
    await assert.rejects(open(source, [['a.bin', 4]]), { code: 'folder', message: '"a.bin" in the folder is damaged. Build it again.' });
  }
  for (const at of [{ title: { error: 'NotAllowedError' } }, { away: true }]) await assert.rejects(open({ folder: handle(at) }, list), { code: 'folder', message: "Your browser can't read the game's folder any more. Choose the folder again." });
  // the folder was made again while the game runs, and this file has become shorter
  const cut = { size: 3, slice: () => new Blob(['a']) }, file = (await open({ files: new Map([['title/a.bin', cut]]) }, [['a.bin', 3]])).get('a.bin'), gone = { code: 'folder', message: '"a.bin" can\'t be read any more. Choose the folder again.' };
  globalThis.FileReaderSync = class { readAsArrayBuffer() { return new ArrayBuffer(1); } };
  await assert.rejects(file.later(0, 3), gone);
  assert.throws(() => file.now(0, 3), gone);
  delete globalThis.FileReaderSync;
});

test('a file of more than 32 MB is read in blocks, and every byte comes from its place', async () => {
  const all = new Uint8Array((32 << 20) + 5000).map((_, i) => Math.imul(i, 2654435761) >>> 24), node = { stream_ops: {} };
  const get = (from, to) => all.slice(from, to).buffer, part = (from, to) => ({ size: to - from, bytes: () => get(from, to), arrayBuffer: async () => get(from, to),
    slice: (a, b) => { assert.ok(b - a <= 65536, `${b - a} bytes at once`); return part(from + a, from + b); } });
  const { openFiles, mountTitle } = new Function('self', 'FileReaderSync', fs.readFileSync(path.join(__dirname, '..', 'files.js'), 'utf8') + '\nreturn { openFiles, mountTitle };')({ onmessage() { } }, class { readAsArrayBuffer(p) { return p.bytes(); } });
  mountTitle({ mkdir() { }, create: () => node }, await openFiles({ files: new Map([['title/a.cmwb', part(0, all.length)]]), root: 'title' }, [['a.cmwb', all.length]], () => { }), () => { });
  for (const [at, n] of [[0, 100], [65530, 20], [200000, 150000], [65536 * 9, 65536], [65536 * 10, 9000], [all.length - 10, 50]]) {
    await sleep(5);                                                                 // the next blocks come meanwhile
    const heap = Buffer.alloc(n + 7), got = node.stream_ops.read({}, heap, 7, n, at);
    assert.equal(got, Math.min(n, all.length - at));
    assert.ok(heap.subarray(7, 7 + got).equals(Buffer.from(all.subarray(at, at + n))), `${n} bytes at ${at}`);
  }
});
