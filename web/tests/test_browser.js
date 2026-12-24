// test_browser.js OUT [FOLDER]: the web build in a real browser (browser.js): a level, sound, stopping, starting again, the saves on the
// next visit, a save that the browser refuses, a hidden tab, a second tab, a key, a lost graphics card and an overloaded website. Needs serve.py
// running. OUT gets pictures.
//   FOLDER   a player's folder of this PC, which is dropped on the page: the way of the website, without a server in between.
//            Not one below AppData or ~/.cache: the browser gives a page nothing from there
'use strict';
const test = require('node:test'), assert = require('node:assert'), fs = require('fs'), http = require('http'), path = require('path'), { open, sleep } = require('./browser.js');
const [OUT, FOLDER] = process.argv.slice(2), HOME = 'http://127.0.0.1:8362/?', FAST = 'CM_LOCKSTEP=1&CM_NOVSYNC=1&';           // one step a frame, as fast as it goes
// buttons at these frames; the logos last 1204. OPTIONS: into that menu and out, where the game writes its settings
const START = 'CM_INPUT=1250-1255:START', NEW_GAME = START + [13, 14, 15, 16, 17].map(n => `;${n}00-${n}05:A`).join('');
const OPTIONS = START + [1300, 1320, 1340, 1360].map(n => `;${n}-${n + 5}:DOWN`).join('') + ';1400-1405:A;1500-1505:B';
const FRAME = 'charlie.game.trace.stats.at(-1)?.frame', LOG = 'charlie.game.trace.log.join("\\n")';
const GAME = '/save/guest/cm/Game_Data/game.sav', SETTINGS = '/save/guest/cm/Game_Data/settings.sav', KEY = '/save/guest/cm/net_install.bin';
fs.mkdirSync(OUT, { recursive: true });

/** In the page: what web/files.js has of this account's saves while no game runs, { path: bytes as text }, asked as the website's saves.js asks it. change(all): what is to be
    stored in their place. */
const ask = async (account, change) => {
  const w = new Worker('/play/charlie-1/files.js'), saves = ['save', account, 'cm'];
  const answer = write => new Promise((ok, no) => { w.onerror = no; w.onmessage = ({ data }) => { if ('tick' in data) return; if (data.refused) no(new Error(data.refused)); else ok(data); }; w.postMessage({ saves, write }); });
  try {
    const all = Object.fromEntries((await answer()).entries.map(([name, e]) => [name, e.contents]));
    if (change) { change(all); await answer({ entries: Object.entries(all).map(([name, contents]) => [name, { timestamp: 1, contents }]) }); }
    return Object.fromEntries(Object.entries(all).map(([name, b]) => [name, b.join()]));
  } finally { w.terminate(); }
};
/** In the page: puts the guest's saves where they were before web/files.js kept them in files, in the browser's database. */
const before = async all => {
  const db = await new Promise((ok, no) => { const r = indexedDB.open('celllink-saves', 1); r.onupgradeneeded = () => r.result.createObjectStore('files'); r.onsuccess = () => ok(r.result); r.onerror = no; });
  const t = db.transaction('files', 'readwrite');
  for (const name in all) t.objectStore('files').put(Uint8Array.from(all[name].split(',')), name);
  await new Promise((ok, no) => { t.oncomplete = ok; t.onabort = no; });
  db.close();
};
/** In the page: deletes the files with the saves. The browser may still hold them for a moment after their worker has ended. */
const drop = async () => {
  for (let n = 0; ; n++) try { return await (await navigator.storage.getDirectory()).removeEntry('save', { recursive: true }); } catch (e) {
    if (e.name !== 'NoModificationAllowedError' || n === 50) throw e;
    await new Promise(ok => setTimeout(ok, 100));
  }
};
const FULL = "Your game can't save: this PC may have too little free disk space.", STATE = "document.getElementById('state').textContent";

let browser, page;
const saves = (account, change) => page.js(`(${ask})('${account}', ${change})`);
test.before(async () => { browser = await open(OUT); });
test.after(() => browser.close());

const running = async () => {
  await page.wait('window.charlie && (charlie.running || charlie.ended)');
  assert.equal(await page.js('charlie.ended'), null);
};
const stop = async () => {
  const [ends, last, ms] = await page.js(`(async () => { const t = performance.now(), n = charlie.reports.length; await charlie.game.stop();
    return [charlie.reports.slice(n).filter(r => r === 'ended' || r === 'error').join(), charlie.reports.at(-1), performance.now() - t]; })()`);
  assert.equal(ends, 'ended', await page.js('charlie.ended'));             // once
  assert.equal(last, 'ended');
  assert.deepEqual(page.errors, []);
  return `stopped in ${Math.round(ms)} ms`;
};

test('to a level, with sound', async () => {
  page = await browser.page(HOME + FAST + NEW_GAME);
  await running();
  await page.key('KeyR', true);                                 // no key of the game: the browser lets a page play sound after the first one
  await page.key('KeyR', false);
  await page.wait("charlie.game.trace.log.includes('audio: cue music/metal')", 120000);           // the first level's
  await page.wait(FRAME + ' > 2600', 120000);
  await page.shot(path.join(OUT, 'level.jpg'));
  assert.ok(fs.statSync(path.join(OUT, 'level.jpg')).size > 40000, 'not one colour');
  assert.ok(await page.js('charlie.game.trace.ring.ctl[1]') > 48000, 'a second of sound was played');
  const log = (await page.js(LOG)).split('\n');
  assert.match(log.findLast(l => l.startsWith('audio: update')), /stream underruns 0, read errors 0,.* peak -?\d{1,2}\.\d dBFS/, 'music was read and mixed');
  assert.deepEqual(log.filter(l => /GL error|aborted|not supported|failed|not found|no translated program|cmgfx error/i.test(l)), []);
  console.log(log.filter(l => /^(web|cmgfx-web):/.test(l)).join('\n'));
});

test('the saves are stored, and a second start and a second visit find them', async () => {
  console.log(await stop());
  // another colour of blood, in a new file it is 0; and a 0 where the game always writes a 1
  const all = await saves('guest', all => { const b = all['/save/guest/cm/Game_Data/settings.sav']; b[0] = 1; b[4] = 0; });
  assert.deepEqual(Object.keys(all).sort(), [GAME, SETTINGS, KEY]);
  await page.js("charlie.play({ http: '/folder/' })");
  await running();
  console.log(await stop());
  await page.js("charlie.play({ http: '/folder/' }, { names: { handle: 'Ada' }, account: 7 })");        // who is signed in has saves and a connection
  await running();
  assert.ok(await page.js("charlie.reports.includes('box')"));
  console.log(await stop());
  assert.deepEqual([await saves('guest'), Object.keys(await saves('7'))], [all, ['/save/7/cm/net_install.bin']]);
  await page.js(`(${before})(${JSON.stringify(all)})`);         // and this is a player from before
  await page.js(`(${drop})()`);
  await page.go(HOME + FAST + OPTIONS);
  await sleep(500);
  await running();
  await page.wait(FRAME + ' > 1600', 120000);
  console.log(await stop());
  all[SETTINGS] = all[SETTINGS].replace(/^1,0,0,0,0,/, '1,0,0,0,1,');           // read, and written again
  assert.deepEqual(await saves('guest'), all);
});

test('a save that the browser refuses is stored later', async () => {
  const origin = HOME.slice(0, -2), room = limit => page.send('Storage.overrideQuotaForOrigin', { origin, ...limit });
  await page.js(`(${drop})()`);
  await page.send('Storage.clearDataForOrigin', { origin, storageTypes: 'indexeddb' });
  await page.go(HOME + FAST + OPTIONS);
  await sleep(500);
  await running();
  await room({ quotaSize: 1 });
  await page.wait(`${STATE} === "${FULL}"`);
  await room();
  await page.wait(`${STATE} !== "${FULL}"`, 10000);             // it tries again by itself
  console.log(await stop());
  assert.deepEqual(Object.keys(await saves('guest')).sort(), [GAME, SETTINGS, KEY]);
});

test('a hidden tab keeps the time of the clock, and its saves', async () => {
  await page.go(HOME);
  await sleep(500);
  await running();
  const line = n => page.wait(`charlie.game.trace.log.some(l => l.startsWith('audio: update ${n},')) && performance.now()`);     // one for every 300 updates
  const other = await browser.page(HOME), at = [];                // the same game in a second tab
  await other.front();
  assert.equal(await page.js('document.visibilityState'), 'hidden');
  for (const n of [300, 600, 900, 1200]) at.push(await line(n));
  assert.match(await other.wait('window.charlie && charlie.ended'), /^Your saves couldn't be read/);
  await other.close();
  await page.front();
  await page.wait('!document.hidden');
  await sleep(3000);
  const fps = await page.js('charlie.game.trace.stats.at(-1).fps');
  const rate = (a, b) => 300000 * (b - a) / (at[b] - at[a]), best = Math.max(rate(0, 1), rate(1, 2), rate(2, 3));
  console.log(`${rate(0, 3).toFixed(2)} updates a second in the hidden tab, at best ${best.toFixed(2)}, then ${fps.toFixed(1)} pictures a second`);
  assert.ok(rate(0, 3) < 60.6 && best > 59.4);                  // on a busy PC the game leaves out what it can't keep up with
  assert.ok(fps > 50);
  await page.key('Enter', true);
  await page.key('Enter', false);
  await page.wait(LOG + ".includes('xna: pad 0 buttons 0x0010')", 5000);
  console.log(await stop());
});

test('a lost graphics card ends the game', async () => {
  await page.js("charlie.play({ http: '/folder/' })");
  await running();
  await page.send('Runtime.evaluate', { expression: "Module.canvas.getContext('webgl2').getExtension('WEBGL_lose_context').loseContext()" }, page.workers.at(-1));
  assert.match(await page.wait('charlie.ended', 10000), /^The graphics card stopped answering/);
  page.errors.length = 0;
});

test('a folder whose module is damaged', async () => {
  const folder = `{ getFileHandle: async name => ({ getFile: async () => new Blob([name === 'celllink-web.json' ? '{"game":"cm","wasm":{"path":"charlie.wasm"}}' : 'cut off']) }) }`;
  await page.js(`charlie.play({ folder: ${folder} })`);
  assert.match(await page.js(STATE), /^The game's code can't be loaded\./);
});

test('each script that an overloaded website turns away is asked for once more', async () => {
  const asked = {}, website = http.createServer((q, r) => {
    const [, script] = q.url.match(/charlie-1\/(worker|files|loader|worklet)/) || [];
    if (script && (asked[script] = (asked[script] || 0) + 1) === 1) return r.writeHead(429).end();
    http.get({ port: 8362, path: q.url, headers: q.headers }, a => { r.writeHead(a.statusCode, a.headers); a.pipe(r); });
  }).listen(8364, '127.0.0.1');
  const other = await browser.page('http://127.0.0.1:8364/?');
  await other.wait('window.charlie && (charlie.running || charlie.ended)');
  assert.equal(await other.js('charlie.ended'), null);
  await other.key('KeyR', true);
  await other.key('KeyR', false);
  await other.wait('charlie.game.trace.ring.ctl[2]', 10000);     // it plays
  assert.deepEqual(asked, { files: 3, worker: 2, loader: 2, worklet: 2 });         // files.js keeps the saves too, in a worker of its own
  await other.close();
  await page.front();
  website.close();
  website.closeAllConnections();
});

test('from a folder dropped on the page', { skip: !FOLDER }, async () => {
  await page.drop(FOLDER);
  await page.wait('charlie.game && !charlie.ended');
  await running();
  await page.drop(path.join(FOLDER, 'title'));                   // the folder inside it, a wrong one: the game goes on
  await page.wait("document.getElementById('state').textContent.startsWith(\"This isn't a folder\")");
  await page.wait(FRAME + ' > 300', 120000);
  assert.equal(await page.js('charlie.ended'), null);
  await page.shot(path.join(OUT, 'folder.jpg'));
  console.log((await page.js(LOG)).split('\n').filter(l => l.startsWith('web:')).join('\n'), await stop());
  assert.match(await page.js(STATE), /^The game has ended\. \nDrop the folder on the page again to start it again\./);
});
