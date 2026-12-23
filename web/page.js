// page.js: keyboard, gamepads and sound for the game in worker.js.
// Options in the address: any CM_... setting of xna_native.h and cmaudio.h (?CM_LOCKSTEP=1&CM_INPUT=...), CM_NOGL=1 (draws nothing).
'use strict';
const charlie = window.charlie = { log: [], stats: [], ended: null, started: false };
const $ = id => document.getElementById(id);
if (!self.crossOriginIsolated) $('state').textContent = 'This page must be served by web/serve.py (shared memory needs its headers).';
else {
  const shared = (T, n) => new T(new SharedArrayBuffer(n * 4));
  const pads = shared(Int32Array, 32), audioRing = { ctl: shared(Int32Array, 4), data: shared(Float32Array, 65536 * 2), frames: 65536 };
  const env = {};
  for (const [k, v] of new URLSearchParams(location.search)) if (k.startsWith('CM_')) env[k] = v;

  const worker = charlie.worker = new Worker('/worker.js'), canvas = $('screen').transferControlToOffscreen();
  worker.onmessage = ({ data: d }) => {
    if (d.log !== undefined) { charlie.log.push(d.log.trimEnd()); if (charlie.log.length > 20000) charlie.log.splice(0, 5000); if (!charlie.started) $('state').textContent = 'Loading…'; }
    if (d.progress) $('state').textContent = `Loading… ${Math.round(d.progress * 100)}%`;
    if (d.started) charlie.started = true;
    if (d.stats && d.stats.frame > 5 && $('state').textContent.startsWith('Loading')) $('state').textContent = '';
    if (d.files) localStorage.setItem('firstFiles', JSON.stringify(d.files));
    if (d.stats) { charlie.stats.push(d.stats); if (charlie.stats.length > 3600) charlie.stats.shift(); $('fps').textContent = `${d.stats.fps.toFixed(0)} fps, ${d.stats.ms.toFixed(1)} ms`; }
    if (d.ended) { charlie.ended = d.ended; $('state').textContent = d.ended; }
  };
  worker.onerror = e => { charlie.ended = $('state').textContent = 'Error: ' + e.message; };
  let files = [];
  try { files = JSON.parse(localStorage.getItem('firstFiles')) || []; } catch (e) { }
  worker.postMessage({ canvas, audioRing, pads, env, files }, [canvas]);

  // ---- sound: a browser lets it start only after a key, a click or a button
  let context = null;
  const sound = async () => {
    if (context) { if (context.state === 'suspended') context.resume(); return; }
    context = charlie.audio = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' });
    await context.audioWorklet.addModule('/worklet.js');
    const node = new AudioWorkletNode(context, 'ring', { numberOfInputs: 0, outputChannelCount: [2], processorOptions: audioRing });
    const hint = 'Press a key or click for sound';      // a gamepad button does not always count for the browser
    context.onstatechange = () => { if (context.state !== 'running') Atomics.store(audioRing.ctl, 2, 0); else if ($('state').textContent === hint) $('state').textContent = ''; };
    setTimeout(() => { if (context.state === 'suspended' && !charlie.ended) $('state').textContent = hint; }, 1000);
    charlie.meter = context.createAnalyser();
    node.connect(charlie.meter).connect(context.destination);
    context.resume();
  };
  charlie.ring = audioRing.ctl;

  // ---- keyboard (pad 1, with the first gamepad) and gamepads, as XNA's button bits
  const B = { UP: 1, DOWN: 2, LEFT: 4, RIGHT: 8, START: 0x10, BACK: 0x20, LS: 0x40, RS: 0x80, LB: 0x100, RB: 0x200, A: 0x1000, B: 0x2000, X: 0x4000, Y: 0x8000 };
  const KEYS = { Enter: 'START', Escape: 'BACK', Backspace: 'BACK', KeyZ: 'A', Space: 'A', KeyX: 'B', KeyC: 'X', KeyV: 'Y', KeyQ: 'LB', KeyE: 'RB', Digit1: 'LT', Digit3: 'RT',
    ArrowUp: 'UP', ArrowDown: 'DOWN', ArrowLeft: 'LEFT', ArrowRight: 'RIGHT', KeyW: 'LU', KeyS: 'LD', KeyA: 'LL', KeyD: 'LR', KeyI: 'RU', KeyK: 'RD', KeyJ: 'RL', KeyL: 'RR' };
  const PAD = ['A', 'B', 'X', 'Y', 'LB', 'RB', , , 'BACK', 'START', 'LS', 'RS', 'UP', 'DOWN', 'LEFT', 'RIGHT'];
  const AXES = { LL: [0, -1], LR: [0, 1], LD: [1, -1], LU: [1, 1], RL: [2, -1], RR: [2, 1], RD: [3, -1], RU: [3, 1], LT: [4, 1], RT: [5, 1], LEFT: [0, -1], RIGHT: [0, 1], DOWN: [1, -1], UP: [1, 1] };
  const TAP = 50;                         // ms: the game looks once a frame, so a shorter tap is held until it has seen it
  const held = new Map();                 // key -> time it went down; negative: time to let go
  const write = () => {
    const now = performance.now(), list = navigator.getGamepads ? [...navigator.getGamepads()].filter(p => p && p.connected && p.mapping === 'standard') : [];
    for (const [k, t] of held) if (t < 0 && now >= -t) held.delete(k);
    for (let i = 0; i < 4; i++) {
      const g = list[i], a = [0, 0, 0, 0, 0, 0];
      let bits = 0;
      if (g) {
        PAD.forEach((n, j) => { if (g.buttons[j] && g.buttons[j].pressed) bits |= B[n]; });
        a[0] = g.axes[0]; a[1] = -g.axes[1]; a[2] = g.axes[2]; a[3] = -g.axes[3]; a[4] = g.buttons[6].value; a[5] = g.buttons[7].value;
      }
      if (i === 0) for (const k of held.keys()) { const n = KEYS[k]; bits |= B[n] || 0; if (AXES[n]) a[AXES[n][0]] = AXES[n][1]; }
      if (bits) sound();
      Atomics.store(pads, i * 8, g || i === 0 ? 1 : 0);
      Atomics.store(pads, i * 8 + 1, bits);
      a.forEach((v, j) => Atomics.store(pads, i * 8 + 2 + j, Math.round(Math.max(-1, Math.min(1, v)) * 32767)));
    }
  };
  addEventListener('keydown', e => {
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    if (KEYS[e.code]) { e.preventDefault(); if (!e.repeat) { held.set(e.code, performance.now()); write(); } }
    if (e.code === 'KeyF' && !e.repeat) toggle();
    sound();
  });
  addEventListener('keyup', e => {
    const t = held.get(e.code);
    if (t === undefined || t < 0) return;
    if (performance.now() - t < TAP) held.set(e.code, -(t + TAP)); else held.delete(e.code);
    write();
  });
  addEventListener('blur', () => { held.clear(); write(); });
  addEventListener('pointerdown', sound);
  const toggle = () => document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen();
  $('screen').addEventListener('dblclick', toggle);
  setInterval(write, 4);
}
