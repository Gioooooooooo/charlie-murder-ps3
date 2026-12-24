// play.js OUT [options]: plays the web build in a browser without a window and records what it does. Needs serve.py running.
//   --from F           time 0 is when the game has drawn F frames (default 10: loaded)
//   --seconds N        how long after that (default 30)                   --url U        default http://127.0.0.1:8362/
//   --env K=V          a CM_ setting (repeat), e.g. --env CM_INPUT="700-705:START"
//   --folder PATH      a player's folder of this PC, dropped on the page, instead of serve.py's
//   --shots 5,10,20    pictures of the page at these seconds, or          --frames 600,900  when the game has drawn that many
//   --keys "3:Enter;5:KeyZ;6-9:ArrowRight"   real key events at these seconds (from-to holds the key)
//   --pad "3:0;6-9:15"  buttons of a made-up standard gamepad (0 A, 1 B, 2 X, 3 Y, 9 start, 12-15 up down left right)
//   --profile A,B      CPU profile of the game's thread between these seconds (busiest functions, and OUT/worker.cpuprofile)
// The browser: see browser.js. OUT gets log.txt, stats.json and frames.json: of every picture the ms since the one before, in the
// game, and there in WebGL, collecting, sound, uploads and files.
'use strict';
const fs = require('fs'), path = require('path'), { open, sleep } = require('./browser.js');
const args = process.argv.slice(2), out = path.resolve(args[0]), opt = {}, env = [];
for (let i = 1; i < args.length; i += 2) if (args[i] === '--env') env.push(args[i + 1]); else opt[args[i].slice(2)] = args[i + 1];
const seconds = +opt.seconds || 30, url = (opt.url || 'http://127.0.0.1:8362/') + '?' + env.map(e => e.split('=')[0] + '=' + encodeURIComponent(e.slice(e.indexOf('=') + 1))).join('&');
const FRAME = '(charlie.game && charlie.game.trace.stats.length ? charlie.game.trace.stats.at(-1).frame : 0)', list = text => (text || '').split(/[,;]/).filter(Boolean);
fs.mkdirSync(out, { recursive: true });

async function play(browser) {
  const p = await browser.page(url, opt.pad && `window.testPad = { connected: true, mapping: 'standard', axes: [0, 0, 0, 0], buttons: Array.from({ length: 17 }, () => ({ pressed: false, value: 0 })) };
    navigator.getGamepads = () => [testPad, null, null, null];`), { js } = p;
  if (opt.folder) {
    await p.wait('window.charlie && (charlie.game || charlie.ended)');
    await js('(async () => { if (charlie.game) await charlie.game.stop(); Object.assign(charlie, { game: null, running: false, ended: null }); })()');
    await p.drop(opt.folder);
  }
  const asked = Date.now();
  await p.wait('charlie.running || charlie.ended', 90000);
  await p.wait(`${FRAME} >= ${+opt.from || 10} || charlie.ended`, 120000);
  const t0 = Date.now(), jobs = [], at = (s, f) => jobs.push(sleep(s * 1000).then(f));
  console.log(`loaded after ${((t0 - asked) / 1000).toFixed(1)} s`);
  for (const s of list(opt.shots)) at(+s, () => p.shot(path.join(out, `t${s.padStart(3, '0')}.jpg`)));
  for (const f of list(opt.frames)) jobs.push(p.wait(`${FRAME} >= ${f}`, seconds * 1000).then(() => p.shot(path.join(out, `f${f.padStart(5, '0')}.jpg`))));
  for (const k of list(opt.keys)) { const [when, code] = k.split(':'), [a, b] = when.split('-').map(Number); at(a, () => p.key(code, true)); at(b || a + 0.03, () => p.key(code, false)); }
  for (const k of list(opt.pad)) {
    const [when, n] = k.split(':'), [a, b] = when.split('-').map(Number), set = v => js(`testPad.buttons[${+n}] = { pressed: ${!!v}, value: ${v} }; 0`);
    at(a, () => set(1)); at(b || a + 0.1, () => set(0));
  }
  if (opt.profile) {
    const [a, b] = opt.profile.split(',').map(Number), game = method => p.send(...method, p.workers.at(-1));
    at(a, async () => { await game(['Profiler.enable', {}]); await game(['Profiler.setSamplingInterval', { interval: 500 }]); await game(['Profiler.start', {}]); });
    at(b, async () => {
      const { profile } = await game(['Profiler.stop', {}]), names = new Map(profile.nodes.map(n => [n.id, n.callFrame.functionName || '?'])), self = new Map();
      let all = 0;
      profile.samples.forEach((n, i) => { const t = profile.timeDeltas[i] / 1000; all += t; self.set(names.get(n), (self.get(names.get(n)) || 0) + t); });
      console.log(`profile, ${(all / 1000).toFixed(1)} s:\n` + [...self].sort((x, y) => y[1] - x[1]).slice(0, 40).map(([k, t]) => `  ${(t / all * 100).toFixed(1).padStart(5)}%  ${k.slice(0, 120)}`).join('\n'));
      fs.writeFileSync(path.join(out, 'worker.cpuprofile'), JSON.stringify(profile));
    });
  }
  const from = await js('charlie.game ? charlie.game.trace.stats.length : 0');
  await p.wait('charlie.ended', seconds * 1000).catch(() => { });
  await Promise.race([Promise.allSettled(jobs), sleep(5000)]);
  await p.shot(path.join(out, 'last.jpg'));
  if (await js("charlie.reports.includes('error')")) process.exitCode = 1;
  if (await js('!charlie.game')) return console.log('did not start: ' + await js('charlie.ended'));
  const stats = await js('charlie.game.trace.stats.map(s => ({ ...s, frames: [...s.frames] }))'), frames = stats.slice(from).flatMap(s => s.frames);
  if (!frames.length) return console.log('did not play: ' + await js('charlie.ended'));
  const rows = Array.from({ length: frames.length / 7 }, (_, i) => frames.slice(i * 7, i * 7 + 7).map(v => +v.toFixed(3)));
  fs.writeFileSync(path.join(out, 'log.txt'), await js('charlie.game.trace.log.join("\\n")'));
  fs.writeFileSync(path.join(out, 'stats.json'), JSON.stringify(stats.map(({ frames, ...s }) => s)));
  fs.writeFileSync(path.join(out, 'frames.json'), JSON.stringify(rows));
  const { state, ring, peak } = await js(`(() => { const { gain, ring } = charlie.game.trace, a = new Float32Array(2048), m = new AnalyserNode(gain.context); gain.connect(m);
    return new Promise(ok => setTimeout(() => { m.getFloatTimeDomainData(a); ok({ state: gain.context.state, ring: [...ring.ctl], peak: Math.max(...a.map(Math.abs)) }); }, 200)); })()`);
  console.log(`sound ${state}, ${ring[0] - ring[1]} frames ahead besides the 40 to 200 ms that worklet.js keeps back, ${ring[3]} underruns, peak ${peak.toFixed(3)}`);
  const last = stats.at(-1), mb = v => (v / 1048576).toFixed(0);
  console.log(`${rows.length} pictures, ${last.draws.toFixed(0)} draws and ${last.sprites.toFixed(0)} sprites in the last second, textures ${mb(last.textures)} MB, heap ${mb(last.heap)} MB, memory ${mb(last.memory)} MB, ${last.reads} reads of ${mb(last.bytes)} MB`);
  ['since the one before', 'in the game', 'WebGL', 'collecting', 'sound', 'uploads', 'files'].forEach((name, i) => {
    const v = rows.map(r => r[i]).sort((a, b) => a - b), q = f => v[Math.min(v.length - 1, Math.floor(v.length * f))].toFixed(2).padStart(7);
    console.log(`  ms ${name.padEnd(21)} p50 ${q(0.5)}  p95 ${q(0.95)}  p99 ${q(0.99)}  longest ${q(1)}  over 20: ${v.filter(x => x > 20).length}`);
  });
  console.log('ended: ' + await js('charlie.ended'));
}

(async () => {
  const browser = await open(out), limit = sleep((seconds + 140) * 1000).then(() => { throw new Error('out of time'); });
  await Promise.race([play(browser), limit]).catch(e => { console.error('failed: ' + e.message); process.exitCode = 1; });
  await browser.close();
  process.exit();
})();
