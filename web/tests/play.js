// play.js OUT [options]: runs the web build in a headless Edge of its own and records what it does. Needs serve.py running.
//   --from F           time 0 is when the game has drawn F frames (default 10: loaded)
//   --seconds N        how long after that (default 30)                   --url U        default http://127.0.0.1:8362/
//   --env K=V          a CM_ setting (repeat), e.g. --env CM_INPUT="700-705:START"
//   --shots 5,10,20    pictures of the page at these seconds, or          --frames 600,900  when the game has drawn that many
//   --keys "3:Enter;5:KeyZ;6-9:ArrowRight"   real key events at these seconds (from-to holds the key)
//   --pad "3:0;6-9:15"  buttons of a made-up standard gamepad (0 A, 1 B, 2 X, 3 Y, 9 start, 12-15 up down left right)
//   --profile A,B      CPU profile of the game's thread between these seconds (busiest functions, and OUT/worker.cpuprofile)
//   --port P           browser debugging port (default 9379)
'use strict';
const { spawn } = require('child_process'), fs = require('fs'), path = require('path');
const args = process.argv.slice(2), out = path.resolve(args[0]), opt = {}, env = [];
for (let i = 1; i < args.length; i += 2) if (args[i] === '--env') env.push(args[i + 1]); else opt[args[i].slice(2)] = args[i + 1];
const PORT = +opt.port || 9379, seconds = +opt.seconds || 30, wait = ms => new Promise(r => setTimeout(r, ms));
const url = (opt.url || 'http://127.0.0.1:8362/') + '?' + env.map(e => e.split('=')[0] + '=' + encodeURIComponent(e.slice(e.indexOf('=') + 1))).join('&');
fs.mkdirSync(out, { recursive: true });
const edge = spawn(process.env.EDGE || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', ['--headless=new', `--remote-debugging-port=${PORT}`, `--user-data-dir=${path.join(out, 'profile')}`,
  '--no-first-run', '--disable-extensions', '--disable-component-update', '--disable-sync', '--disable-default-apps', '--disable-background-networking', '--disable-background-timer-throttling', '--disable-renderer-backgrounding', '--mute-audio', '--window-size=1296,820', 'about:blank'], { stdio: 'ignore' });
let ws, id = 0, said = 0;
const calls = new Map(), workers = [];
const send = (method, params = {}, sessionId) => new Promise((ok, no) => { calls.set(++id, { ok, no }); ws.send(JSON.stringify({ id, method, params, sessionId })); });

async function main() {
  let v;
  for (let i = 0; i < 60 && !v; i++) { await wait(200); v = await fetch(`http://127.0.0.1:${PORT}/json/version`).then(r => r.json()).catch(() => null); }
  if (!v) throw new Error('no browser');
  ws = new WebSocket(v.webSocketDebuggerUrl);
  await new Promise(r => ws.onopen = r);
  ws.onmessage = m => {
    const d = JSON.parse(m.data);
    if (d.id) { const c = calls.get(d.id); calls.delete(d.id); d.error ? c.no(new Error(d.error.message)) : c.ok(d.result); }
    else if (d.method === 'Target.attachedToTarget' && d.params.targetInfo.type === 'worker') { workers.push(d.params.sessionId); send('Log.enable', {}, d.params.sessionId).catch(() => { }); }
    else if (d.method === 'Log.entryAdded' && d.params.entry.level !== 'info' && said++ < 20) console.log(`browser: ${d.params.entry.text} ${d.params.entry.url || ''}`);
  };
  const { targetId } = await send('Target.createTarget', { url: 'about:blank' }), { sessionId: page } = await send('Target.attachToTarget', { targetId, flatten: true });
  await send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }, page);
  await send('Page.enable', {}, page);
  if (opt.pad) await send('Page.addScriptToEvaluateOnNewDocument', { source: `window.testPad = { connected: true, mapping: 'standard', axes: [0, 0, 0, 0], buttons: Array.from({ length: 17 }, () => ({ pressed: false, value: 0 })) };
    navigator.getGamepads = () => [testPad, null, null, null];` }, page);
  await send('Page.navigate', { url }, page);
  const js = async e => { const r = await send('Runtime.evaluate', { expression: e, returnByValue: true, awaitPromise: true }, page); if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception.description); return r.result.value; };
  const t00 = Date.now();
  while (!await js('window.charlie && (charlie.started || charlie.ended)').catch(() => false)) { if (Date.now() - t00 > 90000) throw new Error('did not start: ' + await js('charlie.log.slice(-5).join("\\n")')); await wait(100); }
  while (await js('charlie.stats.length ? charlie.stats.at(-1).frame : 0') < (+opt.from || 10) && !await js('charlie.ended')) { if (Date.now() - t00 > 120000) throw new Error('not loaded'); await wait(100); }
  const t0 = Date.now(), jobs = [];
  console.log(`loaded after ${((t0 - t00) / 1000).toFixed(1)} s`);
  const shot = async name => { const r = await send('Page.captureScreenshot', { format: 'jpeg', quality: 80 }, page); fs.writeFileSync(path.join(out, name + '.jpg'), Buffer.from(r.data, 'base64')); };
  const at = (s, f) => jobs.push(wait(s * 1000).then(f));
  for (const s of (opt.shots || '').split(',').filter(Boolean)) at(+s, () => shot('t' + s.padStart(3, '0')));
  for (const f of (opt.frames || '').split(',').filter(Boolean)) jobs.push((async () => { while (await js('charlie.stats.length ? charlie.stats.at(-1).frame : 0') < +f) { if (Date.now() - t0 > seconds * 1000) return; await wait(100); } await shot('f' + f.padStart(5, '0')); })());
  const CODE = { Enter: 13, Escape: 27, Space: 32, ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40 };
  for (const k of (opt.keys || '').split(';').filter(Boolean)) {
    const [when, code] = k.split(':'), [a, b] = when.split('-').map(Number), vk = CODE[code] || code.slice(-1).charCodeAt(0), key = type => send('Input.dispatchKeyEvent', { type, code, key: code, windowsVirtualKeyCode: vk }, page);
    at(a, () => key('keyDown')); at(b || a + 0.03, () => key('keyUp'));
  }
  for (const k of (opt.pad || '').split(';').filter(Boolean)) {
    const [when, n] = k.split(':'), [a, b] = when.split('-').map(Number), set = v => js(`testPad.buttons[${+n}] = { pressed: ${!!v}, value: ${v} }; 0`);
    at(a, () => set(1)); at(b || a + 0.1, () => set(0));
  }
  if (opt.profile) {
    const [a, b] = opt.profile.split(',').map(Number), w = () => workers[0];
    at(a, async () => { await send('Profiler.enable', {}, w()); await send('Profiler.setSamplingInterval', { interval: 500 }, w()); await send('Profiler.start', {}, w()); });
    at(b, async () => {
      const p = (await send('Profiler.stop', {}, w())).profile, by = new Map(p.nodes.map(n => [n.id, n])), self = new Map();
      let all = 0;
      p.samples.forEach((n, i) => { const f = by.get(n).callFrame, k = f.functionName || '?', t = p.timeDeltas[i] / 1000; all += t; self.set(k, (self.get(k) || 0) + t); });
      console.log(`profile, ${(all / 1000).toFixed(1)} s:\n` + [...self].sort((x, y) => y[1] - x[1]).slice(0, 40).map(([k, t]) => `  ${(t / all * 100).toFixed(1).padStart(5)}%  ${k.slice(0, 120)}`).join('\n'));
      fs.writeFileSync(path.join(out, 'worker.cpuprofile'), JSON.stringify(p));
    });
  }
  while (Date.now() - t0 < seconds * 1000 && !await js('charlie.ended')) await wait(250);
  await Promise.race([Promise.allSettled(jobs), wait(5000)]);
  await shot('last');
  const stats = await js('charlie.stats');
  fs.writeFileSync(path.join(out, 'log.txt'), await js('charlie.log.join("\\n")'));
  fs.writeFileSync(path.join(out, 'stats.json'), JSON.stringify(stats));
  console.log('sound ' + JSON.stringify(await js('charlie.audio ? { state: charlie.audio.state, ring: [...charlie.ring], peak: (() => { const a = new Float32Array(2048); charlie.meter.getFloatTimeDomainData(a); return Math.max(...a.map(Math.abs)); })() } : null')));
  for (const s of stats.filter((_, i) => i % Math.max(1, Math.ceil(stats.length / 30)) === 0))
    console.log(`frame ${s.frame}: ${s.fps.toFixed(0)} fps, ${s.ms.toFixed(2)} ms (95% ${s.p95.toFixed(1)}, worst ${s.worst.toFixed(0)}), gl ${s.glMs.toFixed(2)}, sound ${s.audioMs.toFixed(2)}, gc ${s.gcMs.toFixed(1)}/${s.gcs}, ${s.draws.toFixed(0)} draws, ${s.sprites.toFixed(0)} sprites, textures ${s.textureMB.toFixed(0)}, heap ${s.heapMB.toFixed(0)}, wasm ${s.memoryMB.toFixed(0)} MB, ${s.requests} requests (${s.retries} again) ${s.fetchMB.toFixed(0)} MB ${s.fetchMs.toFixed(0)} ms`);
  console.log('ended: ' + await js('charlie.ended'));
}
const limit = wait((seconds + 140) * 1000).then(() => { throw new Error('out of time'); });
Promise.race([main(), limit]).catch(e => { console.error('failed: ' + e.message); process.exitCode = 1; }).finally(async () => {
  try { await Promise.race([send('Browser.close'), wait(3000)]); } catch { }
  edge.kill();
  for (let i = 0; i < 30 && await fetch(`http://127.0.0.1:${PORT}/json/version`).then(() => 1, () => 0); i++) await wait(200);   // so that the next run finds the profile free
  await wait(500);
  process.exit();
});
