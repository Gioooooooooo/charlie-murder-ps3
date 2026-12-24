// test_set.js BUILD GAME CONTENT: the website's set with the real game in Node, from the player's folder to the last save.
//   BUILD, GAME, CONTENT   as for web/serve.py
'use strict';
const test = require('node:test'), assert = require('node:assert'), fs = require('fs'), path = require('path');
const { prepare, game, sleep, XMLHttpRequest } = require('./node.js'), { serve } = require('./server.js');
const made = prepare(...process.argv.slice(2)), { files } = made, start = o => game({ ...made, ...o });
const FAST = { CM_LOCKSTEP: '1', CM_NOVSYNC: '1' };                                  // one step a frame, as fast as it goes
// buttons at these frames; the logos last 1204
const NEW_GAME = '1250-1255:START;1300-1305:A;1400-1405:A;1500-1505:A;1600-1605:A;1700-1705:A';
const OPTIONS = '1250-1255:START;1300-1305:DOWN;1320-1325:DOWN;1340-1345:DOWN;1360-1365:DOWN;1400-1405:A;1500-1505:B';       // into that menu and out: the game writes its settings
const SETTINGS = 'Game_Data/settings.sav';

test('the set', () => assert.deepEqual(fs.readdirSync(made.set).sort(), ['files.js', 'loader.js', 'start.js', 'worker.js', 'worklet.js']));

const saves = new Map();
test('from the folder to a level, with saves', async () => {
  const g = start({ env: { ...FAST, CM_INPUT: NEW_GAME }, saves });
  await g.until('running');
  await g.until('log', m => m.text === 'audio: cue music/metal', 180000);              // the first level's
  await g.until('stats', s => s.frame > 2400, 180000);
  assert.equal((await g.stop()).type, 'ended', JSON.stringify(g.messages.at(-1)));
  assert.equal(g.messages.at(-1).type, 'ended', 'nothing comes after the end');
  assert.deepEqual([...saves.keys()].sort(), ['Game_Data/game.sav', SETTINGS]);
  assert.match(g.log().findLast(l => l.startsWith('audio: update')), /stream underruns 0, read errors 0,.* peak -?\d{1,2}\.\d dBFS/, 'music was read and mixed');
  assert.ok(g.messages.some(m => m.type === 'stats' && m.gcs), 'the collector has worked');
  console.log(g.log().filter(l => /^web:|error|throw/i.test(l)).join('\n'));
});

test('a second start finds the saves', async () => {
  saves.get(SETTINGS)[0] = 1;                                                         // another colour of blood: in a new file it is 0
  const g = start({ env: { ...FAST, CM_INPUT: OPTIONS }, saves });
  assert.equal((await g.until('save', m => m.name === SETTINGS)).bytes[0], 1, 'the game has read them');
  assert.equal((await g.stop()).type, 'ended');
});

test('from a server to a level: what the game wants is here before it does', async t => {
  const server = await serve(files);
  t.after(server.close);
  const g = start({ server, env: { CM_LOCKSTEP: '1', CM_INPUT: NEW_GAME } }), { asked } = server;      // not faster than a display: Node would leave the network no time
  await g.until('log', m => m.text === 'audio: cue music/metal', 180000);
  assert.equal((await g.stop()).type, 'ended', JSON.stringify(g.messages.at(-1)));
  const whole = asked.filter(a => !(a.from >= 0)).map(a => (a.sync ? 'waited: ' : '') + a.name);
  assert.deepEqual(whole.filter((n, i) => n.startsWith('waited') || whole.indexOf(n) < i), []);       // it waits for none, and nothing comes twice
  assert.ok(asked.filter(a => a.sync).length <= 3);                                   // but for the lists of the music and the first piece, which begins while their starts are still to come
  assert.equal(g.waits(), 0);                                                         // and says so no longer
  assert.ok(whole.includes('map/data/hell.zax'));                                    // the first level's
  console.log(`${whole.length} files of ${server.list.length}, ${asked.length - whole.length} parts of the music`);
});

test('from a server: where the maps lead to', async t => {
  const server = await serve(files), script = map => title.get(`map/data/${map}.zax`), bytes = name => new Uint8Array(fs.readFileSync(files[name]));
  t.after(server.close);
  const { openServer } = new Function('XMLHttpRequest', fs.readFileSync(path.join(made.set, 'files.js'), 'utf8') + '\nreturn { openServer };')(XMLHttpRequest);
  const title = await openServer(server.source, server.list, new Int32Array(new SharedArrayBuffer(12)), () => { });
  title.get('loading/loadgroup/master.zgx').read(bytes('loading/loadgroup/master.zgx'));
  // one for each command: endlevel, altlevel, altlevelseg, leftmidexit
  for (const [map, next, sheet] of [['mall9', 'mallout', 'billboard'], ['beach1', 'barnfront', 'barnring'], ['mallfront2', 'mallpets', 'convenience'], ['burnedin', 'burnedlot', 'park']]) {
    script(map).read(bytes(`map/data/${map}.zax`));
    for (const end = performance.now() + 10000; !(script(next).kept && title.get(`Content/gfx/${sheet}.rsxt`).kept); await sleep(20)) assert.ok(performance.now() < end, map);
  }
});

test('leaving a game whose server does not answer', async t => {
  for (const [name, line] of [['Content/gfx/sprites.rsxt', 0], ['Content/sfx/music.cmwb', 2]]) {       // before the game starts, and in its first picture
    const server = await serve(files);
    t.after(server.close);
    server.fault(name, line ? 503 : 'silent', 99);
    const g = start({ server });
    await g.until('progress', p => line || p.done > 100e6);
    for (const end = performance.now() + 60000; g.waits() !== line; await sleep(20)) assert.ok(performance.now() < end, JSON.stringify(g.messages.at(-1)));
    const began = performance.now();
    assert.equal((await g.stop()).type, 'ended', JSON.stringify(g.messages.at(-1)));
    assert.ok(performance.now() - began < 2000, name);
  }
});

test('stopping while it loads', async () => {
  const g = start({});
  await g.until('log', m => m.text === 'xna: Game.Run: Initialize');
  g.stop();
  assert.equal((await g.ended).type, 'ended');
});

test('a script that the website turns away is asked for once more', async () => {
  const g = start({ refused: 1 });
  await g.until('running');
  assert.equal((await g.stop()).type, 'ended');
  const { type, code, detail } = await start({ refused: 2 }).ended;
  assert.equal(type + ' ' + code, 'error game');
  assert.match(detail, /files\.js/);
});

test('a file that is missing, and one that is damaged', async () => {
  const name = 'Content/gfx/sprites.rsxt', { [name]: _, ...without } = files;
  for (const [folder, text] of [[without, /missing in the folder/], [{ ...files, [name]: __filename }, /damaged/]]) {
    const last = await start({ folder }).ended;
    assert.equal(last.type + ' ' + last.code, 'error folder');
    assert.match(last.text, text);
  }
});

test('a length for which there is no memory', async () => {
  const name = 'CharlieText.resources', bytes = fs.readFileSync(files[name]), copy = path.join(made.set, 'damaged');
  // the number of types, 4 bytes for each: 2^32 + 4 bytes are nonsense, not a small array; 400 MB are more than this PC has
  for (const [types, code] of [[0x40000001, 'game'], [100 << 20, 'memory']]) {
    bytes.writeUInt32LE(types, 12 + bytes.readUInt32LE(8) + 8);
    fs.writeFileSync(copy, bytes);
    const g = start({ folder: { ...files, [name]: copy }, full: true }), last = await g.ended;
    assert.equal(last.type + ' ' + last.code, 'error ' + code);
    assert.ok(g.log().some(l => l.includes('System.OutOfMemoryException')), g.log().slice(-5).join('\n'));
  }
});

for (const hz of [60, 120]) test(`on a display of ${hz} Hz the pictures come evenly`, async () => {
  const g = start({ hz, exact: true });
  await g.until('running');
  await g.until('stats', s => s.frame > 1500);
  assert.equal((await g.stop()).type, 'ended');
  const [, ...stats] = g.messages.filter(m => m.type === 'stats'), longest = Math.max(...stats.map(s => s.ms));       // in the first second the game starts
  assert.ok(longest < 17.5, `${longest} ms`);
});

for (const [where, hz, hide] of [['in a hidden tab', 60, true], ['on a display of 65 Hz', 65, false]]) test(where + ' the game keeps the time of the clock', async () => {
  // the game counts its updates in a line for every 300 of them
  const g = start({ hz }), line = n => g.until('log', m => m.text.startsWith(`audio: update ${n},`));
  await g.until('running');
  if (hide) g.hide(true);
  const at = [];
  for (const n of [300, 600, 900, 1200]) at.push((await line(n)).at);
  if (hide) g.hide(false);
  assert.equal((await g.stop()).type, 'ended');
  // on a busy PC the game leaves out what it can't keep up with, but it is never fast, and right when nothing disturbs it
  const rate = (a, b) => 300000 * (b - a) / (at[b] - at[a]), best = Math.max(rate(0, 1), rate(1, 2), rate(2, 3)), text = `${rate(0, 3).toFixed(2)} updates a second, at best ${best.toFixed(2)}`;
  assert.ok(rate(0, 3) < 60.6 && best > 59.4, text);
  console.log(text);
});
