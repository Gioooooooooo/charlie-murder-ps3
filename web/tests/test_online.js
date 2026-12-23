// test_online.js BUILD GAME CONTENT CELLLINK: two copies of the game in Node play together, through CellLink's net.js, box.js and relay.py and
// a stand-in for its website (celllink.py). It takes a minute and a half, because the network and the game's own countdowns go by the clock.
//   CELLLINK   the server folder of a CellLink checkout, which is not in this repository      the others   as for web/serve.py
'use strict';
const test = require('node:test'), assert = require('node:assert'), path = require('path'), { spawn } = require('child_process');
const { prepare, game, connection, sleep, PYTHON } = require('./node.js');
const [BUILD, GAME, CONTENT, CELLLINK] = process.argv.slice(2), made = prepare(BUILD, GAME, CONTENT);

const server = spawn(PYTHON, [path.join(__dirname, 'celllink.py'), CELLLINK], { stdio: ['pipe', 'pipe', 'inherit'], env: { ...process.env, PYTHONDONTWRITEBYTECODE: '1' } });
const SLOW = 180000;                                    // ms; on a PC that does other work too, one second of the game can take several
const said = [], heard = new Set();                     // what the games' statuses say, as the website reads them
require('readline').createInterface({ input: server.stdout }).on('line', l => { said.push(JSON.parse(l)); for (const f of heard) f(); });
const once = (what, test, ms = SLOW) => new Promise((ok, no) => {
  const look = () => { const m = said.find(test); if (m) { heard.delete(look); clearTimeout(timer); ok(m); } };
  const timer = setTimeout(() => { heard.delete(look); no(new Error(`${what}: not within ${ms} ms\n${said.map(m => JSON.stringify(m)).join('\n')}`)); }, ms);
  heard.add(look);
  look();
});

const TITLE = '1250-1255:START', ONLINE = TITLE + ';1300-1305:DOWN;1350-1355:A';                     // buttons at these frames: to Xbox LIVE
const key = n => new Uint8Array(32).fill(n);

/** A player's tab: net.js first, for the name, then the game. */
async function tab(uid, input) {
  const { http, relay } = await once('the server', m => m.http), box = new SharedArrayBuffer(0x8A100);
  new Int32Array(box)[0] = 0x314E4C43;
  const net = connection({ folder: path.join(CELLLINK, 'web', 'play'), server: `http://127.0.0.1:${http}`, relay, start: { game: 'cm', protocol: 'CMN3', uid } });
  const { handle } = await net.until('open'), g = game({ ...made, box, key: key(uid), env: { CM_PLAYER_NAME: handle, CM_INPUT: input } });
  net.send({ type: 'box', buffer: box, base: 0 });
  return Object.assign(g, {
    net, line: (text, ms = SLOW) => g.until('log', m => m.text.includes(text), ms),
    async leave() {
      const last = await g.stop();
      net.send({ type: 'leave' });
      await net.until('left');
      net.close();
      return last.type;
    },
  });
}

let host, guest;
test.after(() => { server.stdin.end(); for (const t of [host, guest]) if (t) { t.worker.terminate(); t.net.close(); } });

test('Quick Match finds nobody, so this copy hosts', async () => {
  [host, guest] = await Promise.all([tab(1, ONLINE + ';1450-1455:A'), tab(2, TITLE)]);
  await host.line('net: hosting session');
  await once('the open game', m => m.who === 1 && m.state === 'lobby' && m.role === 'host');
});

test('Join on the page: the other copy comes into the game by itself', async () => {
  await guest.line('at frame 1256');
  guest.net.send({ type: 'join', account: 1 });
  assert.ok((await guest.net.until('join')).ok);
  await guest.line('net: joined the session of Player 1');
  await host.line('net: Player 2 joined as machine 2');
  await once('two players', m => m.who === 1 && m.players === 2);
});

test('who stops says goodbye', async () => {
  const t0 = performance.now();
  assert.equal(await guest.leave(), 'ended');
  await host.line('net: Player 2 left', 3000);
  console.log(`gone after ${Math.round(performance.now() - t0)} ms`);
  assert.ok(!host.log().some(l => /timed out/.test(l)));
});

test('Quick Match finds the open game, both play, and a hidden host keeps it', async () => {
  const from = said.length, later = f => m => said.indexOf(m) >= from && f(m);
  guest = await tab(2, ONLINE + ';1450-1455:A');
  await guest.line('net: joined the session of Player 1');
  await sleep(2000);
  await guest.press('A DOWN A A A', 2000);              // this player, another character than the host's, its clothes, ready
  await host.press('A A A A', 2000);
  await Promise.all([1, 2].map(who => once('both play', later(m => m.who === who && m.state === 'playing' && m.players === 2))));
  await sleep(3000);
  const last = () => host.messages.findLast(m => m.type === 'stats'), goodbyes = () => host.log().filter(l => l === 'net: Player 2 left').length;
  const before = last();
  host.hide(true);
  await guest.press('X A X A X A X A X A X A');         // ten seconds of a fight
  const after = last(), rate = (after.frame - before.frame) * 1000 / (after.at - before.at);
  host.hide(false);
  await sleep(1000);
  assert.ok(rate > 30, `${rate} frames a second in the hidden tab`);
  for (const t of [host, guest]) assert.ok(!t.log().some(l => /^net:.*(timed out|connection|lost|acknowledges nothing|session ended|cannot be used)/i.test(l)), t.log().filter(l => l.startsWith('net:')).join('\n'));
  assert.equal(goodbyes(), 1);
  guest.worker.postMessage({});                         // breaks in its thread: the others hear a goodbye all the same
  assert.equal((await guest.ended).type, 'error');
  await guest.leave();
  await sleep(2000);
  assert.equal(goodbyes(), 2);
  assert.equal(await host.leave(), 'ended');
  await once('the end', m => m.who === 1 && m.state === 'closed');
  console.log(host.log().filter(l => /^(net|celllink):/.test(l)).join('\n'));
});
