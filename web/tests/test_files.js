// test_files.js: web/files.js with a made-up game that lies on a server (server.js), as an admin's own copy does: what is here before the game starts, what
// comes between its frames, and what the game waits for, on a line that breaks. The player's own folder is in test_start.js.
'use strict';
const test = require('node:test'), assert = require('node:assert'), fs = require('fs'), path = require('path');
const { serve } = require('./server.js'), { XMLHttpRequest } = require('./node.js');
const sleep = ms => new Promise(ok => setTimeout(ok, ms)), until = async f => { for (const end = performance.now() + 10000; !f(); await sleep(2)) if (performance.now() > end) throw new Error('it never came to ' + f); };
const some = (length, seed) => Uint8Array.from({ length }, (_, i) => (i * i + seed * 7 + (i >> 8)) % 251), text = s => [s.length, ...Buffer.from(s)];
const count = n => [n, 0, 0, 0], words = ns => [...count(ns.length), ...ns.flatMap(text)];        // as C#'s BinaryWriter has them
const areas = list => Uint8Array.from([...count(list.length), ...list.flatMap(([name, ...lists]) => [...text(name), ...lists.flatMap(words)])]);
const script = (...commands) => Uint8Array.from([7, 200, 0, 0, ...commands.flatMap(c => [1, 0, ...text(c), 0]), 255]);

const START = Object.fromEntries(['CharlieText.resources', 'gfx/master.zcm', 'worldmap/data/world.zwm', 'Content/fonts/Arial.rsxt', 'Content/fx/main.glsl', 'Content/gfx/hat_star.rsxt', 'Content/gfx/weapons.rsxt',
  'Content/gfx/scenes/standfire.rsxt', 'Content/sfx/vox.cmwb', 'character/data/imp.zsx'].map((n, i) => [n, some(20000 + 30000 * (i % 4), i)]));
const LIST = 'loading/loadgroup/master.zgx', BANK = 'Content/sfx/music.cmwb', gfx = n => `Content/gfx/${n}.rsxt`, zsx = n => `character/data/${n}.zsx`, map = n => `map/data/${n}.zax`;
START[LIST] = areas([['Street', ['hell', 'street'], ['weapons', 'thug', 'car'], ['imp', 'thug']], ['Bar', ['bar', 'cellar'], ['car', 'stool', 'keg'], ['drunk']], ['Pier', ['pier'], ['boat'], []], ['Moat', ['moat1'], ['boat'], []]]);
const FILES = { ...START, ...Object.fromEntries([gfx('thug'), gfx('car'), zsx('thug'), gfx('stool'), gfx('keg'), zsx('drunk'), gfx('boat'), gfx('cmlogo'), gfx('squiddlus')].map((n, i) => [n, some(40000 + i * 9000, 50 + i)])), [gfx('menu')]: some(5000, 70),
  [map('hell')]: script('music pier', 'endlevel street 3'), [map('street')]: script('prevlevel hell', 'altlevelseg 2 cellar', 'wendlevel bar'), [map('bar')]: script('leftmidexit street', 'endlevel nowhere', 'endlevel bar'),
  [map('cellar')]: script('altlevel pier'), [map('pier')]: some(500, 3), [map('castle3')]: script('trapdoor'), [map('moat1')]: script(), [BANK]: some(6 << 20, 99) };

const servers = [];
test.after(() => servers.forEach(s => s.close()));
/** web/files.js with short waits and small limits, and the game on a server, as far as it can be read. pause: s, between two tries; silent: ms; blocks: how many of music it keeps. */
async function open({ files = FILES, faults = [], pause = 0.03, silent = 600, blocks = 64, ...line } = {}) {
  let source = fs.readFileSync(path.join(__dirname, '..', 'files.js'), 'utf8');
  for (const [a, b] of [['PAUSES = [0.1, 1, 2, 4, 8, 15]', `PAUSES = [0.01, ${Array(4).fill(pause)}, 0.2]`], ['SILENT = 30000', `SILENT = ${silent}`], ['HANGS = 5000', 'HANGS = 100'], ['WHOLE = 32 << 20', 'WHOLE = 1 << 20'],
    ['BLOCKS = 64', `BLOCKS = ${blocks}`]]) {
    assert.equal(source.split(a).length, 2, a);
    source = source.replace(a, b);
  }
  const told = [0], store = (words, i, n) => { if (i === 2 && told.at(-1) !== n) told.push(n); return Atomics.store(words, i, n); };          // told: what the player hears of the line, one after the other: the word LINE
  const g = { ctl: new Int32Array(new SharedArrayBuffer(12)), told, progress: [], spent: 0, server: await serve(files, line), nodes: {},
    ...new Function('XMLHttpRequest', 'Atomics', 'self', source + '\nreturn { openServer, readAhead, mountTitle };')(XMLHttpRequest, Object.assign(Object.create(Atomics), { store }), { onmessage() { } }) };
  const { server } = g, { asked } = server;
  servers.push(server);
  for (const f of faults) server.fault(...f);
  g.start = async () => {
    g.files = await g.openServer(server.source, server.list, g.ctl, (...p) => g.progress.push(p));
    g.mountTitle({ mkdir() { }, create: name => g.nodes[name.slice(7)] = { stream_ops: {} } }, g.files, () => { }, () => g.spent);
  };
  g.read = (name, from = 0, length = files[name].length + 9) => {        // as the game does, all at once
    const { read, close } = g.nodes[name].stream_ops, stream = {}, b = new Uint8Array(length), n = read(stream, b, 0, length, from);
    close(stream);
    return b.subarray(0, n);
  };
  g.right = name => assert.ok(Buffer.from(g.read(name)).equals(Buffer.from(files[name])), name);
  g.kept = () => [...g.files].filter(([, f]) => f.kept).map(([n]) => n).sort();
  /** The names asked for since the last time, in order. The test's thread hears of them when it is free. */
  g.new = async () => { await sleep(30); return asked.splice(0).map(a => (a.sync ? '!' : '') + a.name); };
  return g;
}
const FAULTS = [502, 503, 429, 'drop', 'silent', 'cut', 'stall', 'short', 'page'];

test('what the game reads before its logos is here when it starts', async () => {
  const g = await open({ delay: 20, mbit: 8 }), { server } = g;
  await g.start();
  await sleep(30);
  const { asked } = server, versions = new Map(server.list.map(([n, , v]) => [n, v]));
  assert.deepEqual(asked.map(a => a.name).sort(), Object.keys(START).sort());
  assert.ok(asked.every(a => a.version === versions.get(a.name) && !(a.from >= 0) && !a.sync));          // whole, so that they come compressed
  assert.equal(Math.max(...asked.map(a => a.others)), 6);                           // the website answers no more at a time
  const total = Object.values(START).reduce((n, b) => n + b.length, 0), { progress } = g;
  assert.ok(progress.length && progress.every(([done, all], i) => all === total && done <= total && done >= (i && progress[i - 1][0])), JSON.stringify(progress));
  asked.length = 0;
  for (const n of Object.keys(START)) g.right(n);
  assert.deepEqual([await g.new(), g.kept(), g.ctl[2]], [[], [], 0]);
  g.right('gfx/master.zcm');
  assert.deepEqual([await g.new(), g.ctl[2]], [['!gfx/master.zcm'], 1]);            // the browser has kept it; here it is asked for again
});

test('a line that breaks while the first files come', async () => {
  const start = async how => { const g = await open(how); await g.start(); await sleep(30); return g; };
  for (const what of FAULTS) {                                                      // the smallest, which is the last
    const g = await start({ faults: [[LIST, what, 2]] }), past = ['short', 'page'].includes(what);       // a browser keeps an answer that is whole, also a wrong one
    assert.deepEqual([g.server.asked.filter(a => a.name === LIST).map(a => a.fresh), g.told], [[false, past, past], what === 'stall' ? [0, 2, 0, 2, 0] : [0, 2, 0]], what);
    g.right(LIST);
  }
  assert.deepEqual((await start({ faults: [[LIST, 503, 1]] })).told, [0]);          // once is not worth a word
  assert.deepEqual((await start({ faults: [[LIST, 'silent', 1]] })).told, [0, 2, 0]);         // but nothing for half a minute is
  const { told, progress } = await start({ faults: [[gfx('weapons'), 'cut', 6]], mbit: 4 });
  assert.ok(told.length > 4 && !told.at(-1), `${told}`);                            // while other files arrive the line isn't down
  assert.ok(progress.every(([done, all]) => done <= all), JSON.stringify(progress));          // what was lost doesn't count
});

test('a line that breaks while the game waits for a file', async () => {
  const g = await open(), name = gfx('menu');
  await g.start();
  await g.new();
  for (const what of FAULTS) for (const times of [1, 2]) {
    g.server.fault(name, what, times);
    await sleep(20);
    g.told.splice(0, 9, 0);
    g.right(name);
    await sleep(30);
    const down = times > 1 || ['silent', 'stall'].includes(what);                    // the first time it is only worth a word if the line says nothing
    assert.deepEqual([g.server.asked.splice(0).map(a => [a.name, a.sync, a.fresh]), g.told], [Array.from({ length: times + 1 }, (_, i) => [name, true, i > 0]), down ? [0, 1, 2, 1] : [0, 1]], `${what} ${times}`);         // past the cache: a browser may hand over the load that hangs
  }
  const big = await open({ files: { [LIST]: START[LIST], [name]: Uint8Array.from({ length: 100000 }, () => Math.random() * 256) }, mbit: 1 });
  await big.start();
  await big.new();
  big.right(name);                                                                  // this takes longer than the line may be silent
  assert.deepEqual(await big.new(), ['!' + name]);
});

test('a file that the player may not have, and a line that stays down', async () => {
  for (const [what, times, why, whyThen] of [[404, 1, 'HTTP 404', 'HTTP 404'], [502, 7, 'Error: HTTP 502', 'HTTP 502'], ['drop', 7, 'TypeError: fetch failed', 'no answer'], ['short', 7, 'Error: not the size of the list', 'not the size of the list']]) {
    const name = gfx('weapons'), g = await open({ faults: [[name, what, 7]] });
    const says = (name, why) => ({ code: 'folder', message: `"${name}" can't be read any more. Choose the folder again.`, why });
    const tries = async (g, name) => { await sleep(30); const at = g.server.asked.splice(0).filter(a => a.name === name).map(a => a.at); assert.ok(at.length === times && (times < 7 || at[6] - at[5] > 190), `${what} ${at}`); };          // the last pause
    await assert.rejects(g.start(), says(name, why));
    await tries(g, name);
    const h = await open();
    await h.start();
    h.server.fault(gfx('menu'), what, 7);
    await sleep(20);
    assert.throws(() => h.read(gfx('menu')), says(gfx('menu'), whyThen));
    await tries(h, gfx('menu'));
  }
});

test('the player leaves while a file is awaited', async () => {
  const g = await open({ faults: [[gfx('weapons'), 'stall', 99]] }), t = performance.now();
  setTimeout(() => { g.ctl[0] = 1; }, 50);
  await g.start();                                                                  // web/worker.js looks at ctl then
  assert.ok(performance.now() - t < 600);
  const h = await open();
  await h.start();
  h.server.fault(gfx('menu'), { leave: h.ctl }, 99);
  await sleep(20);
  await h.new();
  assert.throws(() => h.read(gfx('menu')), { code: 'left' });
  assert.equal((await h.new()).length, 1);
  assert.throws(() => h.read(gfx('thug')), { code: 'left' });                       // a level reads many in one frame: also when they would come
  assert.deepEqual(await h.new(), []);
});

test('between the frames comes what is next, and no more', async () => {
  const g = await open();
  await g.start();
  for (const n of Object.keys(START)) g.right(n);
  await g.new();
  const street = [gfx('thug'), gfx('car'), zsx('thug')], menu = [...street, gfx('cmlogo'), map('hell'), gfx('squiddlus')], bar = [map('cellar'), map('bar'), gfx('stool'), gfx('keg'), zsx('drunk')];
  await g.readAhead(g.files);
  assert.deepEqual([await g.new(), g.kept()], [[...menu, BANK], [...menu].sort()]);        // and the list of the pieces of music, whose starts are kept
  for (const n of menu) g.right(n);                                                 // hell is entered: its area is that of the next map
  await until(() => g.kept().length === 1);
  assert.deepEqual([await g.new(), g.kept()], [[map('street')], [map('street')]]);
  g.right(map('street'));
  await until(() => g.kept().length === bar.length);
  assert.deepEqual([(await g.new()).sort(), g.kept()], [[...bar].sort(), [...bar].sort()]);        // not the car, which is on the street too, nor the way back
  g.right(map('cellar'));
  await until(() => g.kept().length === 2);
  assert.deepEqual([(await g.new()).sort(), g.kept()], [[gfx('boat'), map('pier')], [gfx('boat'), map('pier')]]);
  g.right(map('moat1'));                                                            // the player has gone somewhere else, and nobody knows what comes after that
  assert.deepEqual([await g.new(), g.kept()], [['!' + map('moat1')], []]);
  g.right(map('castle3'));                                                          // the game's own code leads on from here, and no script says so
  await until(() => g.kept().length === 2);
  assert.deepEqual(g.kept(), [gfx('boat'), map('moat1')]);
});

test('a player who is faster than the line', async () => {
  const g = await open({ mbit: 2, delay: 10, silent: 5000 });
  await g.start();
  for (const n of Object.keys(START)) g.right(n);
  await g.new();
  const ahead = g.files.ahead();
  await until(() => g.server.asked.length > 1);                                     // two are on their way
  g.right(gfx('menu'));
  g.right(gfx('thug'));                                                             // one of them itself
  assert.deepEqual(g.kept(), []);
  await ahead;
  assert.deepEqual(g.kept(), [gfx('car'), gfx('cmlogo'), map('hell'), gfx('squiddlus'), zsx('thug')].sort());
  const names = await g.new();
  assert.deepEqual(names.filter(n => n[0] === '!'), ['!' + gfx('menu'), '!' + gfx('thug')]);
  assert.equal(new Set(names).size, names.length);                                  // the other one went on meanwhile
  for (const [rest, fresh] of [[0, false], [150, true]]) {                          // it is on its way, or it hangs: then the game doesn't wait for it
    const g = await open({ faults: [[gfx('thug'), 'stall', 1]] });
    await g.start();
    for (const n of Object.keys(START)) g.right(n);
    await g.new();
    g.files.ahead();
    await until(() => g.server.asked.length > 4);
    await sleep(rest);
    const { stop } = g.files.get(gfx('thug'));
    g.right(gfx('thug'));
    assert.ok(stop.signal.aborted);
    await sleep(30);
    assert.deepEqual(g.server.asked.filter(a => a.sync).map(a => [a.name, a.fresh]), [[gfx('thug'), fresh]]);
  }
  g.right(map('street'));                                                           // straight on, with the bar half loaded: its first map
  await until(() => g.kept().includes(map('bar')));
  const running = [...g.files.values()].filter(f => f.stop).map(f => f.stop), back = [map('street'), zsx('thug'), gfx('thug'), gfx('squiddlus')].sort();
  g.right(map('bar'));
  assert.ok(running.length && running.every(stop => stop.signal.aborted));          // of the bar's files nobody needs any more
  await until(() => g.kept().length === back.length);
  assert.deepEqual(g.kept(), back);                                                 // the way back leads into the other area; and the phone may come at any time
  g.server.asked.length = 0;
  for (const n of ['street', 'cellar', 'castle3', 'bar', 'street', 'bar']) { g.right(map(n)); await sleep(20); }
  assert.ok(Math.max(...g.server.asked.map(a => a.others)) <= 6);                   // from door to door: the website answers no more at a time
});

test('a player who goes somewhere else while the line is down', async () => {
  const g = await open({ pause: 20 });
  await g.start();
  for (const n of Object.keys(START)) g.right(n);
  for (const n of [gfx('thug'), gfx('car')]) g.server.fault(n, 502, 2);
  await g.new();
  g.files.ahead();
  await until(() => g.server.asked.length === 4);
  await sleep(50);                                                                  // both loads rest now, for 20 s
  g.right(map('castle3'));
  await until(() => g.kept().includes(gfx('boat')));
  assert.deepEqual((await g.new()).sort(), [...[gfx('thug'), gfx('car')].flatMap(n => [n, n]), '!' + map('castle3'), map('moat1'), gfx('boat'), gfx('squiddlus')].sort());
});

test('a line that stays down does not end a game that waits for nothing', async () => {
  const g = await open();
  await g.start();
  for (const n of Object.keys(START)) g.right(n);
  g.server.fault(gfx('car'), 502, 99);
  g.server.fault(gfx('thug'), 404, 1);
  await g.new();
  await g.files.ahead();
  const names = await g.new();
  assert.deepEqual([names.filter(n => n === gfx('car')).length, names.filter(n => n === gfx('thug')).length, g.kept(), g.ctl[2]], [7, 1, [gfx('cmlogo'), map('hell'), gfx('squiddlus'), zsx('thug')].sort(), 0]);
  g.right(gfx('thug'));                                                             // its own read has the last word
});

test('lists that are not what they should be', async () => {
  for (const list of [some(3000, 1), new Uint8Array(3), Uint8Array.from([255, 255, 255, 127])]) {
    const g = await open({ files: { ...FILES, [LIST]: list, [map('hell')]: some(5000, 8) } });
    await g.start();
    g.right(LIST);
    await g.files.ahead();
    assert.deepEqual(g.kept(), [gfx('cmlogo'), map('hell'), gfx('squiddlus')].sort());
    g.right(map('hell'));
  }
});

const K = 65536;                                                                     // a block of music
/** Reads this one: 'music', 'silence', or something else. */
const hear = (g, n, bank = FILES[BANK]) => { const b = Buffer.from(g.read(BANK, n * K, K)); return b.equals(Buffer.from(bank.subarray(n * K, (n + 1) * K))) ? 'music' : b.every(x => !x) ? 'silence' : `wrong, ${b.length} bytes`; };
const blocks = asked => asked.map(p => [p.from / K, p.to / K, p.sync]);

test('music comes in parts, some seconds ahead', async () => {
  const g = await open(), bank = FILES[BANK];
  await g.start();
  await g.new();
  const play = (from, length) => assert.ok(Buffer.from(g.read(BANK, from, length)).equals(Buffer.from(bank.subarray(from, from + length))));
  const parts = async n => { await until(() => g.server.asked.length >= n); await sleep(30); return g.server.asked.splice(0); };
  const first = play(5, 100) || await parts(8);
  assert.deepEqual([blocks(first), first.every(p => p.others === 1)], [[[0, 2, true], ...[2, 3, 4, 5, 6, 7, 8].map(n => [n, n + 1, false])], true]);        // one after the other
  play(K - 10, 5 * K);
  assert.deepEqual(blocks(await parts(5)), [9, 10, 11, 12, 13].map(n => [n, n + 1, false]));             // nothing to wait for
  play(20 * K + 7, 9);                                                              // another piece begins
  play(95 * K + 7, 9);                                                              // the last block
  play(21 * K, K);
  assert.deepEqual(blocks(await parts(10)).sort((a, b) => a[0] - b[0]), [[20, 22, true], ...[22, 23, 24, 25, 26, 27, 28, 29].map(n => [n, n + 1, false]), [95, 96, true]]);
});

test('music that is not here in time is silent, and the game goes on', async () => {
  const g = await open(), { asked } = g.server;
  await g.start();
  g.server.fault(BANK, 502, 7);
  await sleep(20);
  assert.throws(() => hear(g, 0), { code: 'folder' });                              // the list of the pieces: without it there is no music at all
  assert.equal(hear(g, 0), 'music');
  await until(() => asked.at(-1).from === 8 * K);
  g.server.fault(BANK, 'page', 2);
  await sleep(50);
  asked.length = 0;
  g.told.length = 0;
  assert.deepEqual([1, 2, 3, 4, 5, 6, 7, 8, 9, 9].map(n => hear(g, n)), [...Array(8).fill('music'), 'silence', 'silence']);
  await until(() => hear(g, 9) === 'music');                                        // the line is back, and so is the rest of this block
  const at = asked.map(a => a.at);
  assert.deepEqual([blocks(asked).slice(0, 3), asked.slice(0, 3).map(a => a.fresh), g.told], [Array(3).fill([9, 10, false]), [false, true, true], []]);
  assert.ok(at[1] - at[0] > 900 && at[2] - at[1] > 900, `${at}`);                   // once a second, not each time the game reads

  await until(() => asked.at(-1).from === 17 * K);
  await sleep(50);
  asked.length = 0;
  g.server.fault(BANK, 'silent', 2);
  await sleep(20);
  const began = performance.now();
  assert.deepEqual([hear(g, 40), hear(g, 60)], ['silence', 'silence']);             // two pieces begin: the game waits a moment, but not for the second one
  assert.ok(performance.now() - began < 250);
  await until(() => hear(g, 40) === 'music');
  assert.deepEqual(blocks(asked.filter(a => a.sync)), [[40, 42, true]]);

  for (const [what, n] of [['short', 70], ['page', 80]]) {
    for (let n = -1; n < asked.length; await sleep(300)) n = asked.length;          // until all is here
    g.server.fault(BANK, what, 2);
    await sleep(50);
    asked.length = 0;
    assert.equal(hear(g, n), 'silence');
    await until(() => hear(g, n) === 'music');
    assert.deepEqual(asked.filter(a => a.from === n * K).map(a => [a.sync, a.fresh]), [[true, false], [false, true], [false, true]], what);        // past the cache, which may have kept it
  }
});

test('in a frame that takes long nothing comes by itself: the music is waited for', async () => {
  const g = await open(), { asked } = g.server;
  await g.start();
  await g.new();
  g.spent = 1001;
  assert.deepEqual([0, 1, 2, 3, 4, 5].map(n => hear(g, n)), Array(6).fill('music'));
  g.spent = 1000;
  assert.equal(hear(g, 6), 'silence');
  await sleep(30);
  assert.deepEqual(blocks(asked.filter(a => a.sync)), [[0, 2, true], [2, 4, true], [4, 6, true]]);
});

test('the start of every piece of music is kept, also when requests fail', async () => {
  const bank = some(3 << 20, 5), head = new DataView(bank.buffer), starts = [0, 10, 20, 30], files = { ...FILES, [BANK]: bank };        // as content/audio_banks.py writes it
  for (const [at, n] of [[0, 0x434d5742], [12, starts.length], [16, 4096], ...starts.map((s, i) => [64 + i * 32 + 16, s * K])]) head.setUint32(at, n);
  const g = await open({ files });
  await g.start();
  for (const f of [[503, 1], ['none', 3], ['drop', 2]]) g.server.fault(BANK, ...f);
  await g.new();
  await g.readAhead(g.files);
  assert.deepEqual(g.server.asked.splice(0).filter(a => a.name === BANK).map(a => a.from / K), [0, 0, 1, 10, 11, 11, 11, 20, 21, 30, 31]);
  for (const s of starts) for (const n of [s, s + 1]) assert.equal(hear(g, n, bank), 'music');
  assert.deepEqual((await g.new()).filter(n => n[0] === '!'), []);
  const h = await open({ files, blocks: 12 });
  await h.start();
  assert.equal(hear(h, 10, bank), 'music');                                         // it plays already
  await h.readAhead(h.files);
  for (let n = 11; n < 20; n++) { hear(h, n, bank); await sleep(30); }              // to its end, and there is no room for all of it
  await h.new();
  assert.deepEqual([hear(h, 10, bank), hear(h, 11, bank)], ['music', 'music']);
  assert.deepEqual((await h.new()).filter(n => n[0] === '!'), []);
});

test('a song that the players play along to: six pieces at once', async () => {
  const bank = FILES[BANK];
  for (const [pieces, blocks, ahead] of [[6, 7, 8], [12, 2, 4]]) {                  // of more at once there is less ahead, or they would push each other out for ever
    const g = await open({ delay: 5 }), starts = Array.from({ length: pieces }, (_, i) => i * 96 / pieces);
    await g.start();
    await g.new();
    for (let at = 0; at < blocks * K; at += K / 4) {                                // a quarter of a block of each in turn, as the mixer reads them
      for (const s of starts) { const from = s * K + at; assert.ok(Buffer.from(g.read(BANK, from, K / 4)).equals(Buffer.from(bank.subarray(from, from + K / 4)))); }
      await sleep(at ? 40 : 1000);
    }
    await sleep(300);
    const { asked } = g.server, came = asked.flatMap(p => Array.from({ length: (p.to - p.from) / K }, (_, i) => p.from / K + i));
    assert.deepEqual(asked.filter(p => p.sync).map(p => [p.from / K, p.to / K]), starts.map(s => [s, s + 2]));         // the game waits for the start of each, and never again
    assert.deepEqual(came.sort((a, b) => a - b), starts.flatMap(s => Array.from({ length: blocks + ahead }, (_, i) => s + i)));          // and nothing comes twice
  }
});
