// page.js: plays a finished build on this PC. It does for web/start.js what the website's page does: reads the folder's list, compiles
// the module and starts the game. /folder/ is the player's folder as web/serve.py puts it together; a real one can be dropped on the page.
// Settings of xna_native.h and cmaudio.h work in the address (?CM_LOCKSTEP=1&CM_INPUT=...), but not CM_SHOTS, CM_VRAM_LIMIT, CM_AUDIO_DEVICE and CM_AUDIO_DUMP.
'use strict';
const charlie = window.charlie = { game: null, running: false, ended: null, kept: '', dropped: false, reports: [] };
// kept: what stays wrong while the game runs (it can't save)      dropped: the folder is one that was dropped on the page
const $ = id => document.getElementById(id);
let timer = 0;
const say = (text, ms) => { $('state').textContent = text; clearTimeout(timer); timer = ms ? setTimeout(() => say(charlie.running ? charlie.kept : ''), ms) : 0; };
const mention = text => { if (!timer) say(text); };            // not over a message that is still being read
const HINT = 'Press a key or click for sound';
const files = Object.fromEntries(['start', 'loader', 'worker', 'files', 'worklet'].map(n => [`charlie-1/${n}`, `/play/charlie-1/${n}.js`]));

const report = (type, fields) => {
  charlie.reports.push(type);
  if (type === 'progress') mention(fields.text + (fields.total > 1 ? ` ${Math.round(fields.done / fields.total * 100)}%` : ''));
  if (type === 'running') { charlie.running = true; mention(charlie.kept || (charlie.game.trace.gain.context.state === 'running' ? '' : HINT)); }
  if (type === 'stats') { $('fps').textContent = `${fields.fps.toFixed(0)} fps, longest ${fields.ms.toFixed(1)} ms`; if ($('state').textContent === HINT && charlie.game.trace.gain.context.state === 'running') say(''); }
  if (type === 'message') { if (fields.keep) charlie.kept = fields.text; say(fields.text, fields.keep && charlie.running ? 0 : 8000); }
  if (type === 'error' || type === 'ended') {
    const { text = `The game has ended. ${charlie.kept}`, detail = '' } = fields;
    charlie.ended = `${text}\n${detail}`;
    say(`${text}\n${charlie.dropped ? 'Drop the folder on the page again' : 'Reload the page'} to start it again.\n\n${detail}`);
  }
};

/** A game in a new canvas, in the place of the one before; a second call waits for the first. player: names and account as start() takes them. */
let last = Promise.resolve();
charlie.play = (source, player) => last = last.then(() => play(source, player)).catch(e => report('error', { text: "The game can't be started.", detail: String(e && e.stack || e) }));
async function play(source, player = { names: null, account: 'guest' }) {
  const read = async name => source.http ? fetch(source.http + name) : new Response(await (await source.folder.getFileHandle(name)).getFile());
  const { needs, start } = CellLinkGames.cm;
  let manifest, module, text = "This isn't a folder with Charlie Murder for the web.";
  try {
    manifest = await (await read('celllink-web.json')).json();
    if (manifest.game !== 'cm') throw new Error('it is for ' + manifest.game);
    text = "The game's code can't be loaded. Update the browser. If that doesn't help: Build it again.";
    module = await WebAssembly.compile(await (await read(manifest.wasm.path)).arrayBuffer());
    const wrong = WebAssembly.Module.imports(module).map(i => `${i.module}.${i.name}`).filter(n => !needs.imports.includes(n));
    if (wrong.length) { text = 'This copy was made for another version of the player. Build it again.'; throw new Error('the module wants ' + wrong); }
  } catch (e) {                                                 // a game that is running goes on
    return report(charlie.game && !charlie.ended ? 'message' : 'error', { text, detail: String(e) });
  }
  if (charlie.game) await charlie.game.stop();
  for (const old of document.querySelectorAll('canvas')) old.remove();
  const canvas = document.body.appendChild(document.createElement('canvas'));
  Object.assign(charlie, { game: null, running: false, ended: null, kept: '', dropped: !!source.folder });
  charlie.game = await start({ canvas, module, memory: null, manifest, source: { ...source, root: manifest.root }, ...player, volume: 1, files, report });
}

const toggle = () => document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen();
addEventListener('keydown', e => { if (e.code === 'KeyF' && !e.repeat && !e.ctrlKey && !e.altKey && !e.metaKey) toggle(); });
addEventListener('dblclick', toggle);
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', async e => {
  e.preventDefault();
  const folder = await e.dataTransfer.items[0].getAsFileSystemHandle();
  if (folder && folder.kind === 'directory') charlie.play({ folder });
});

if (self.crossOriginIsolated) charlie.play({ http: '/folder/' });
else say('This page must be served by web/serve.py (shared memory needs its headers).');
