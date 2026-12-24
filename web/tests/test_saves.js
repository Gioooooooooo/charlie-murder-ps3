// test_saves.js: web/files.js as the worker that keeps the saves, with made-up private files and a made-up database: what it finds there, what it writes and how, and what
// it does on a full disk. It needs no game files.
'use strict';
const test = require('node:test'), assert = require('node:assert').strict, fs = require('fs'), path = require('path');
const SOURCE = fs.readFileSync(path.join(__dirname, '..', 'files.js'), 'utf8'), PLACE = '/save/7/cm/', KEY = PLACE + 'net_install.bin', GAME = PLACE + 'Game_Data/game.sav', SETTINGS = PLACE + 'Game_Data/settings.sav';
const problem = name => new DOMException('made up', name), bytes = (n, x = 1) => new Uint8Array(n).fill(x), save = (name, n, x, timestamp = 1e12) => [name, { timestamp, contents: bytes(n, x) }];

/** A browser of this PC. files: 'save/7/cm/a' -> its bytes; database: null or a Map, path -> bytes; bad: what goes wrong, { method: what happens there }; none: it has no private
    files, and this is how it says so; blind: nobody can ask which databases there are. opened: how often the database was. */
const browser = () => ({ files: new Map(), folders: new Set(['']), held: new Set(), waited: 0, database: null, opened: 0, bad: {}, none: null, blind: false });

/** The worker, as web/start.js or the website's saves.js starts it. ask(entries) has it write these and gives its answer; seen: only the website says that. */
function start(pc) {
  const mine = new Set(), heard = [], wrong = (method, ...a) => pc.bad[method] && pc.bad[method](...a);
  const folder = at => {
    const get = (there, open) => async (name, o = {}) => {
      if (wrong('list', o)) return null;
      const p = at + name;
      if (!there().has(p)) { if (!o.create) throw problem('NotFoundError'); if (there() === pc.files) pc.files.set(p, bytes(0)); else pc.folders.add(p); }
      return open(p);
    };
    return { getDirectoryHandle: get(() => pc.folders, p => folder(p + '/')), getFileHandle: get(() => pc.files, file) };
  };
  const file = p => ({ async createSyncAccessHandle() {
    if (pc.held.has(p)) throw problem('NoModificationAllowedError');
    pc.held.add(p); mine.add(p);
    return {
      getSize: async () => pc.files.get(p).length,                                  // Chromium before 108 gives a promise
      read(b, { at }) { const got = pc.files.get(p).subarray(at, at + b.length); b.set(got); return wrong('read', b, p) ?? got.length; },
      write(b, { at }) {
        const n = wrong('write', b) ?? b.length, old = pc.files.get(p), now = bytes(Math.max(old.length, at + n), 0);
        now.set(old); now.set(b.subarray(0, n), at); pc.files.set(p, now);
        return n;
      },
      async flush() { wrong('flush', p); }, close() { pc.held.delete(p); mine.delete(p); },
    };
  } });
  const later = f => { const r = {}; setTimeout(() => { try { r.result = f(r); r.onsuccess(); } catch (e) { r.error = e; r.onerror(); } }); return r; };
  const world = {
    self: { onmessage: null, postMessage: m => heard.push(structuredClone(m)) },
    FileSystemFileHandle: class { createSyncAccessHandle() { } },
    navigator: { storage: { async getDirectory() { if (pc.none) throw problem(pc.none); return folder(''); } } },
    indexedDB: {
      databases: async () => { wrong('databases'); return pc.database ? [{ name: 'celllink-saves' }] : []; },
      open: name => later(r => {
        assert.equal(name, 'celllink-saves'); pc.opened++; wrong('open');
        r.result = { createObjectStore() { }, close() { }, transaction: (store, mode) => {
          const t = {}, now = new Map(pc.database), all = f => [...now].filter(([n]) => f(n)).sort(([a], [b]) => a < b ? -1 : 1);
          setTimeout(() => { try { wrong(mode); if (mode === 'readwrite') pc.database = now; t.oncomplete(); } catch (e) { t.error = e; t.onabort(); } });
          return Object.assign(t, { objectStore: () => ({ getAllKeys: f => ({ result: all(f).map(([n]) => n) }), getAll: f => ({ result: all(f).map(([, b]) => b) }), delete(f) { for (const [n] of all(f)) now.delete(n); return {}; }, put(b, n) { now.set(n, b); return {}; } }) });
        } };
        if (!pc.database) { pc.database = new Map(); r.onupgradeneeded(); }
        return r.result;
      }),
    },
    IDBKeyRange: { bound: (from, to, after, before) => n => (after ? n > from : n >= from) && (before ? n < to : n <= to) },
    setTimeout: (f, ms) => { pc.waited += ms; if (pc.waited >= pc.free) pc.held.clear(); setImmediate(f); },
  };
  if (pc.blind) delete world.indexedDB.databases;
  if (pc.none === 'old') delete world.FileSystemFileHandle.prototype.createSyncAccessHandle; else world.self.FileSystemFileHandle = world.FileSystemFileHandle;
  new Function(...Object.keys(world), SOURCE)(...Object.values(world));
  assert.deepEqual(heard.splice(0), [{ tick: 0 }]);                                 // web/start.js waits for it, the website's saves.js looks past it
  const ask = async (entries, seen) => {
    world.self.onmessage({ data: structuredClone({ saves: ['save', '7', 'cm'], write: entries && { entries, ...(seen !== undefined && { seen }) } }) });
    for (const end = performance.now() + 60000; !heard.length; await new Promise(setImmediate)) if (performance.now() > end) throw new Error('no answer');
    return heard.shift();
  };
  return { ask, end() { for (const p of mine) pc.held.delete(p); } };
}
/** What a visit finds; it ends then. */
const find = async pc => { const w = start(pc), found = await w.ask(); w.end(); return found; };
const visit = async (pc, ...writes) => { const w = start(pc), answers = [await w.ask()]; for (const entries of writes) answers.push(await w.ask(entries)); w.end(); return answers; };

function sum(all) { let h = 2166136261; for (const b of all) h = Math.imul(h ^ b, 16777619); return h >>> 0; }
/** A file as the website's saves.js reads it: { number, seen, entries }, or null. */
function parse(b) {
  const word = at => new DataView(b.buffer, b.byteOffset).getUint32(at, true);
  if (b.length < 20 || word(0) !== 0x56534c43 || word(12) > b.length || sum(b.subarray(8, word(12))) !== word(4)) return null;
  const { seen, entries } = JSON.parse(new TextDecoder().decode(b.subarray(20, word(16))));
  let at = word(16);
  for (const [, e] of entries) if (e.contents !== undefined) e.contents = b.slice(at, at += e.contents);
  assert.equal(at, word(12));
  return { number: word(8), seen, entries };
}
/** The two files; seen: 0 in each if not said otherwise. */
const both = (pc, seen = 0) => ['a', 'b'].map(n => { const c = parse(pc.files.get('save/7/cm/' + n)); if (c) { assert.equal(c.seen, seen); delete c.seen; } return c; });
/** What the database has of this account's saves, as the website's saves.js counts it. */
const state = pc => { const mine = [...pc.database].filter(([n]) => n.startsWith(PLACE) && n !== KEY).sort(([a], [b]) => a < b ? -1 : 1); return mine.length ? sum(mine.flatMap(([n, b]) => [...Buffer.from(n), ...b])) : 0; };

test('a new player: two empty files, and no database is made', async () => {
  const pc = browser();
  assert.deepEqual(await visit(pc), [{ entries: [], old: false }]);
  assert.deepEqual([[...pc.files].map(([n, b]) => [n, b.length]), pc.opened, pc.database], [[['save/7/cm/a', 0], ['save/7/cm/b', 0]], 0, null]);
});

test('each write goes into the older file, whole, and the next visit finds the last one', async () => {
  const pc = browser(), one = [save(KEY, 32, 7), save(GAME, 300)], two = [save(KEY, 32, 7), save(GAME, 90, 2, 1e12 + 5)], three = [...two, save(SETTINGS, 0)];
  assert.deepEqual(await visit(pc, one), [{ entries: [], old: false }, {}]);
  assert.deepEqual(both(pc), [{ number: 1, entries: one }, null]);
  assert.deepEqual(await visit(pc, two, three), [{ entries: one, old: false }, {}, {}]);
  assert.deepEqual(both(pc), [{ number: 3, entries: three }, { number: 2, entries: two }]);          // the third is shorter than the first, whose rest still stands behind it
  assert.ok(pc.files.get('save/7/cm/a').length > 300);
  assert.deepEqual(await find(pc), { entries: three, old: false });
  assert.equal(pc.held.size, 0);
});

test('saves from before are in the database: found there until somebody writes them, and it stays as it is', async () => {
  const pc = browser(), old = [save(GAME, 5, 1, 0), save(KEY, 32, 7, 0)];
  pc.database = new Map([...old, save('/save/70/cm/x', 1), save('/save/7/other/x', 1), save('/save/guest/cm/x', 1)].map(([n, e]) => [n, e.contents]));
  const before = new Map(pc.database);
  assert.deepEqual(await find(pc), { entries: old, old: true });                    // nobody else's; and it isn't a copy before somebody writes it
  assert.deepEqual(await visit(pc, old), [{ entries: old, old: true }, {}]);
  const one = [save(GAME, 6, 2), old[1]];
  assert.deepEqual(await visit(pc, one), [{ entries: old, old: false }, {}]);
  assert.deepEqual(await find(pc), { entries: one, old: false });
  assert.deepEqual(both(pc, state(pc)).map(c => c.number), [1, 2]);
  assert.deepEqual(pc.database, before);                                            // an older script would still find them
});

test('the website was back at the scripts from before for a while: what was played with those counts, unless they had nothing to go on from', async () => {
  const pc = browser(), old = [save(GAME, 5, 1, 0), save(KEY, 32, 7, 0)], one = [save(GAME, 9, 9), old[1]], back = [save(GAME, 6, 2, 0), old[1]];
  pc.database = new Map(old.map(([n, e]) => [n, e.contents]));
  await visit(pc, old, one);
  pc.database.set(GAME, bytes(5));                                                  // the same again
  assert.deepEqual(await find(pc), { entries: one, old: false });
  pc.database.set(GAME, bytes(6, 2));
  assert.deepEqual(await find(pc), { entries: back, old: true });
  assert.deepEqual(await visit(pc, back), [{ entries: back, old: true }, {}]);
  assert.deepEqual(await find(pc), { entries: back, old: false });
  assert.equal(parse(pc.files.get('save/7/cm/a')).seen, state(pc));                  // the third copy; the second one still says what was there before
  const other = browser();                                                          // somebody new since then
  await visit(other, one);
  other.database = new Map([[GAME, bytes(9, 3)]]);
  assert.deepEqual(await visit(other, one), [{ entries: one, old: false }, {}]);
  assert.deepEqual(both(other).map(c => c.number), [1, 2]);                         // and it still says that, for the website, which keeps the other one too
});

test("this browser's own key is no save: it is stored before the game has saved anything", async () => {
  const key = save(KEY, 32, 7, 0), one = [save(GAME, 9, 9), key], beginning = [save(GAME, 5, 1, 0), key];
  const pc = browser();                                                             // with the scripts from before somebody once left while the game still loaded
  pc.database = new Map([[KEY, bytes(32, 7)]]);
  assert.deepEqual(await visit(pc, [key], one), [{ entries: [key], old: true }, {}, {}]);
  pc.database.set(GAME, bytes(5));                                                  // later they were back, found no saves, and the player began anew
  assert.deepEqual(await find(pc), { entries: one, old: false });
  const other = browser();                                                          // and somebody did that with these scripts, and has played with the others since
  await visit(other, [key]);
  other.database = new Map(beginning.map(([n, e]) => [n, e.contents]));
  assert.deepEqual(await visit(other, beginning), [{ entries: beginning, old: true }, {}]);
  assert.deepEqual(await find(other), { entries: beginning, old: false });
});

/** What can become of a file. */
const EMPTY = () => bytes(0), HARMS = [b => { b[60] ^= 1; return b; }, b => b.subarray(0, 60), b => b.subarray(0, 10), b => { b[0] = 0; return b; }, EMPTY];
test('a copy that is damaged or cut off: the one before it counts, and is not written over', async () => {
  const one = [save(GAME, 50, 1)], two = [save(GAME, 50, 2)], three = [save(GAME, 50, 3)];
  for (const harm of HARMS) {
    const pc = browser();
    await visit(pc, one, two);
    pc.files.set('save/7/cm/b', harm(pc.files.get('save/7/cm/b')));
    assert.deepEqual(await visit(pc, three), [{ entries: one, old: false }, {}]);
    assert.deepEqual(both(pc), [{ number: 1, entries: one }, { number: 2, entries: three }]);
  }
});

test('neither copy is good any more: the answer says so, and nothing is written over them until somebody writes', async () => {
  const one = [save(GAME, 50, 1)], two = [save(GAME, 50, 2)], three = [save(GAME, 50, 3)], A = 'save/7/cm/a', B = 'save/7/cm/b';
  for (const a of HARMS) for (const b of HARMS) for (const database of [null, new Map([[GAME, bytes(4)]])]) {
    const pc = browser(), damaged = b !== EMPTY && { damaged: true };               // the second file is empty: a full disk may have refused the very first store, or cut it off
    await visit(pc, one, two);
    Object.assign(pc, { database }).files.set(A, a(pc.files.get(A))).set(B, b(pc.files.get(B)));
    const was = structuredClone(pc.files), found = { entries: database ? [save(GAME, 4, 1, 0)] : [], old: !!database, ...damaged };          // an older save is better than nothing
    assert.deepEqual(await find(pc), found);
    assert.deepEqual(pc.files, was);
    const w = start(pc);                                                            // the website puts the save there that it has kept itself, and asks nothing before
    assert.deepEqual(await w.ask(three), {});
    w.end();
    assert.deepEqual(await find(pc), { entries: three, old: false });
    pc.files = structuredClone(was);
    assert.deepEqual(await visit(pc, three, two), [found, {}, {}]);                 // or the player goes on with what is left
    assert.deepEqual(both(pc, database ? state(pc) : 0), [{ number: 1, entries: three }, { number: 2, entries: two }]);
    assert.deepEqual(await find(pc), { entries: two, old: false });
  }
});

test('a write that a full disk refuses, in each way it does that: the last copy stays, and the next write works', async () => {
  const one = [save(GAME, 50, 1)], two = [save(GAME, 50, 2)], three = [save(GAME, 50, 3)];
  const ways = {
    'not all of it was written': pc => { pc.bad.write = () => 30; }, QuotaExceededError: pc => { pc.bad.write = () => { throw problem('QuotaExceededError'); }; },
    InvalidStateError: pc => { pc.bad.flush = p => { pc.files.set(p, pc.files.get(p).subarray(0, 30)); throw problem('InvalidStateError'); }; },
    'it reads back as something else': pc => { pc.bad.flush = p => { pc.files.get(p)[70] ^= 1; }; },
  };
  for (const [why, spoil] of Object.entries(ways)) {
    const fresh = browser();                                                        // the very first write: nobody hears at the next start that saves are damaged which never were there
    spoil(fresh);
    for (const { refused } of (await visit(fresh, one, one)).slice(1)) assert.match(refused, new RegExp(why));
    fresh.bad = {};
    assert.deepEqual(await find(fresh), { entries: [], old: false }, why);
    const pc = browser(), w = start(pc);
    await w.ask();
    assert.deepEqual(await w.ask(one), {});
    spoil(pc);
    for (let i = 0; i < 2; i++) assert.match((await w.ask(two)).refused, new RegExp(why));
    pc.held.clear();
    assert.deepEqual(await find(pc), { entries: one, old: false }, why);
    pc.bad = {};
    assert.deepEqual(await w.ask(three), {});
    w.end();
    assert.deepEqual(both(pc), [{ number: 1, entries: one }, { number: 2, entries: three }], why);
  }
});

test('files that the browser calls "not there" because it cannot open its list of them: no answer that says "nothing", and nothing is lost', async () => {
  const pc = browser(), one = [save(GAME, 50, 1)];
  await visit(pc, one);
  const was = structuredClone(pc.files);
  pc.bad.list = ({ create }) => { throw problem(create ? 'InvalidStateError' : 'NotFoundError'); };
  assert.match((await find(pc)).refused, /InvalidStateError/);
  assert.deepEqual(pc.files, was);
  pc.bad.list = ({ create }) => { if (!create) throw problem('NotFoundError'); };       // some room again: to make them opens the list, and they are there
  assert.deepEqual(await find(pc), { entries: one, old: false });
});

test('files that another tab still holds, and a file that is not read to its end', async () => {
  const pc = browser(), one = [save(GAME, 50, 1)], w = start(pc);
  await visit(pc, one);
  pc.held.add('save/7/cm/b');
  pc.free = 4000;
  assert.deepEqual(await w.ask(), { entries: one, old: false });
  w.end();
  Object.assign(pc, { waited: 0, free: undefined }).held.add('save/7/cm/b');
  const other = start(pc);
  assert.match((await other.ask()).refused, /NoModificationAllowedError/);
  assert.equal(pc.waited, 5000);
  assert.deepEqual([...pc.held], ['save/7/cm/b']);                                  // it lets go of the first one
  pc.held.clear();
  pc.bad.read = () => 10;
  assert.match((await other.ask()).refused, /not all of it could be read/);
  pc.bad = {};
  assert.deepEqual(await other.ask(), { entries: one, old: false });                // asked again, it begins anew
  assert.deepEqual(await other.ask([save(GAME, 50, 2)]), {});
  other.end();
  assert.deepEqual(both(pc).map(c => c.number), [1, 2]);
});

test('a browser without private files keeps them in the database, as before', async () => {
  for (const none of ['SecurityError', 'old']) {
    const pc = Object.assign(browser(), { none }), one = [save(GAME, 5, 1, 0), save(KEY, 32, 7, 0)];
    pc.database = new Map([[GAME, bytes(5)], [KEY, bytes(32, 7)], ['/save/70/cm/x', bytes(1)]]);
    assert.deepEqual(await visit(pc, [save(SETTINGS, 3, 3, 0), save(KEY, 32, 7, 0)]), [{ entries: one, old: false }, {}]);
    assert.deepEqual([...pc.database].sort(), [[SETTINGS, bytes(3, 3)], [KEY, bytes(32, 7)], ['/save/70/cm/x', bytes(1)]].sort());
    assert.equal(pc.files.size, 0);
    const w = start(pc);
    await w.ask();
    pc.bad.readwrite = () => { throw problem('QuotaExceededError'); };
    assert.match((await w.ask(one)).refused, /QuotaExceededError/);
    assert.equal(pc.database.has(SETTINGS), true);
    const fresh = Object.assign(browser(), { none });                                 // each private window of Firefox begins so
    assert.deepEqual(await visit(fresh, one), [{ entries: [], old: false }, {}]);
    assert.deepEqual(await find(fresh), { entries: one, old: false });
  }
  const only = Object.assign(browser(), { none: 'SecurityError', database: new Map([[KEY, bytes(32, 7)]]) }), w = start(only);          // here the database is the only place
  only.bad.readonly = () => { throw problem('UnknownError'); };
  assert.match((await w.ask([save(GAME, 5)], 0)).refused, /UnknownError/);
  assert.deepEqual(only.database, new Map([[KEY, bytes(32, 7)]]));
  const pc = Object.assign(browser(), { none: 'UnknownError', database: new Map([[GAME, bytes(5)]]) });          // it has them, and can't open them now
  assert.match((await find(pc)).refused, /UnknownError/);
  assert.equal(pc.opened, 0);
});

test('a database that cannot be read: no answer that says "nothing", but it does not matter once a copy has saves', async () => {
  for (const at of ['databases', 'open', 'readonly']) {
    const pc = browser(), one = [save(GAME, 5, 1, 0)];
    pc.database = new Map([[GAME, bytes(5)]]);
    pc.bad[at] = () => { throw problem('UnknownError'); };
    assert.match((await find(pc)).refused, /UnknownError/, at);
    let w = start(pc);
    assert.match((await w.ask(one, 0)).refused, /UnknownError/, at);                // the website would pass over them too
    w.end();
    pc.bad = {};
    await visit(pc, one);
    pc.database = new Map([[GAME, bytes(6, 2)]]);                                   // and the scripts from before have been here since
    pc.bad[at] = () => { throw problem('UnknownError'); };
    assert.deepEqual(await find(pc), { entries: one, old: false }, at);
    pc.bad = {};
    assert.deepEqual(await find(pc), { entries: [save(GAME, 6, 2, 0)], old: true }, at);
    const left = browser();                                                         // somebody left before the game had saved anything, and has played with the scripts from before since
    await visit(left, [save(KEY, 32, 7)]);
    left.database = new Map([[GAME, bytes(5)]]);
    left.bad[at] = () => { throw problem('UnknownError'); };
    assert.match((await find(left)).refused, /UnknownError/, at);                   // else the game would begin anew, and what it saves then would count for ever
    left.bad = {};
    assert.deepEqual(await find(left), { entries: one, old: true }, at);
    const hurt = browser();                                                         // nor may it when neither copy is good any more
    await visit(hurt, one, one);
    for (const n of 'ab') hurt.files.set('save/7/cm/' + n, bytes(30));
    hurt.database = new Map([[GAME, bytes(5)]]);
    hurt.bad[at] = () => { throw problem('UnknownError'); };
    assert.match((await find(hurt)).refused, /UnknownError/, at);
    w = start(hurt);
    assert.match((await w.ask(one)).refused, /UnknownError/, at);                   // or a game whose first thread hung would say that the database had nothing
    assert.deepEqual(await w.ask(one, 0), {}, at);                                  // but the website puts CellLink's save there all the same
    w.end();
    hurt.bad = {};
    assert.deepEqual(await find(hurt), { entries: one, old: false }, at);
  }
  const pc = Object.assign(browser(), { blind: true, database: new Map([[GAME, bytes(5)]]) });          // Firefox before 126 can't say which ones there are
  assert.deepEqual(await find(pc), { entries: [save(GAME, 5, 1, 0)], old: true });
});

test("the website puts other saves in their place while no game runs: this browser's own key stays", async () => {
  const pc = browser(), mode = 0o100666, theirs = [[PLACE + 'Game_Data', { mode: 0o40777, timestamp: 1e12 }], [GAME, { mode, timestamp: 1e12, contents: bytes(8, 8) }]];
  await visit(pc, [save(KEY, 32, 7), save(GAME, 5), save(SETTINGS, 5)]);
  pc.database = new Map([[GAME, bytes(4)]]);
  const w = start(pc);
  assert.deepEqual(await w.ask(theirs, state(pc)), {});                             // without a question before; and what the database has now doesn't count any more
  w.end();
  assert.deepEqual(await find(pc), { entries: [theirs[1], save(KEY, 32, 7)], old: false });
  assert.deepEqual([parse(pc.files.get('save/7/cm/b')).seen, parse(pc.files.get('save/7/cm/a')).seen], [state(pc), 0]);
  pc.database.set(GAME, bytes(4, 2));
  assert.equal((await find(pc)).old, true);
});

test('in the thread of the game this script leaves the messages alone', () => {
  const mine = () => { }, self = { onmessage: mine, postMessage() { throw new Error('it says something'); } };
  new Function('self', SOURCE)(self);
  assert.equal(self.onmessage, mine);
});
