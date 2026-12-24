// test_sound.js: web/worklet.js with a made-up browser around it and a copy of cma_web_pump (web/cmaudio_web.c) in the place of the game, in made-up time. What the
// game mixes must be played once and in its order, however late the game is, and a game that is a little late must not be heard. It needs no game files.
'use strict';
const test = require('node:test'), assert = require('node:assert').strict, fs = require('fs'), path = require('path');
const SOURCE = fs.readFileSync(path.join(__dirname, '..', 'worklet.js'), 'utf8'), MS = 48, FRAMES = 65536, BLOCK = 256;
let Ring;
new Function('registerProcessor', 'AudioWorkletProcessor', SOURCE)((name, c) => { Ring = c; }, class { });

/** Plays `seconds`. picture(ms): how long the game takes until its next picture; ahead(ms): how far it mixes then; burst: frames that the browser wants at once; from: what the
    counters start with. sample(n): what the game mixes, frame n's number if it isn't given. Gives played: how many frames came in full voice, and wrong: how many of them were
    not the ones they should be. */
function play({ seconds = 60, picture = () => 1000 / 60, ahead = () => 60, burst = 480, from = 0, sample }) {
  const ctl = new Int32Array(new SharedArrayBuffer(16)).fill(from, 0, 2), data = new Float32Array(new SharedArrayBuffer(FRAMES * 8));
  const node = new Ring({ processorOptions: { ctl, data, frames: FRAMES } }), out = [new Float32Array(128), new Float32Array(128)];
  let game = 0, device = 0, owed = 0, mixed = 0, last = 0;
  const r = { node, holes: () => ctl[3], played: 0, wrong: 0, jump: 0, least: Infinity, most: 0, ahead: [] };
  const mix = want => {
    assert.ok(((ctl[0] - ctl[1]) | 0) >= 0, 'the game takes this for a browser without sound');
    for (; ((ctl[0] - ctl[1]) | 0) < want * MS; ctl[0] = (ctl[0] + BLOCK) | 0) {
      for (let i = 0, at = (ctl[0] >>> 0) % FRAMES * 2; i < BLOCK; i++, at += 2) { data[at] = sample ? sample(mixed) : mixed + 1; data[at + 1] = -data[at]; mixed++; }
    }
  };
  while (device < seconds * 1000) {
    if (game <= device) { mix(ahead(game)); game += picture(game); continue; }
    for (owed += burst, device += burst / MS; owed >= 128; owed -= 128) {
      const full = !node.dry && node.up === 1, first = (node.at - from) | 0;
      assert.equal(node.process(null, [out]), true);                                     // or the browser throws it away
      for (let i = 0; i < 128; i++) { r.jump = Math.max(r.jump, Math.abs(out[0][i] - last)); last = out[0][i]; }
      const n = ((node.at - from) | 0) - first;
      if (full && !sample) for (let i = 0; i < n; i++, r.played++) if (out[0][i] !== first + i + 1 || out[1][i] !== -out[0][i]) r.wrong++;
      if (!node.dry) { r.least = Math.min(r.least, (ctl[0] - node.at | 0) / MS); r.most = Math.max(r.most, (ctl[0] - node.at | 0) / MS); }
    }
    r.ahead.push(node.ahead / MS);
  }
  assert.ok(((node.at - from) | 0) <= mixed, 'nothing is played that was not mixed');
  return r;
}
/** Every `n`th picture takes `ms`. */
const slow = (n, ms) => { let k = 0; return () => ++k % n ? 1000 / 60 : ms; };

test('every frame once and in its order, also when the counters turn over and when the game is far too late', () => {
  for (const o of [{}, { from: 2 ** 31 - BLOCK * 1000 }, { from: -BLOCK * 1000 }, { picture: slow(100, 90) }, { picture: slow(300, 700) }, { picture: slow(200, 250), ahead: t => t % 9000 < 400 ? 400 : 60 }, { burst: 2048 }]) {
    const r = play(o);
    assert.equal(r.wrong, 0); assert.ok(r.played > 40 * 48000, `${r.played} frames in full voice`);
  }
});
test('a picture of 80 ms is not heard, not even in a game that has run well for long', () => {
  const r = play({ seconds: 180, picture: slow(1800, 80) });
  assert.equal(r.holes(), 0); assert.ok(r.least > 0);
});
test('the sound comes 100 ms after it was mixed while all is well', () => {
  const r = play({ seconds: 60 });
  assert.equal(r.holes(), 0); assert.equal(r.ahead.at(-1), 40); assert.ok(r.most <= 60 + 60 + BLOCK / MS, `${r.most} ms wait`);
  assert.equal(Math.max(...play({ ahead: t => t % 9000 < 400 ? 400 : 60 }).ahead), 60);           // nor later after a level has loaded
});
test('after its first hole a game that is late again and again gets the time it needs, 200 ms at most, and loses it when it is well', () => {
  const r = play({ seconds: 60, picture: slow(30, 170) });
  assert.equal(r.holes(), 1); assert.ok(Math.max(...r.ahead) > 100 && Math.max(...r.ahead) <= 200, `${Math.max(...r.ahead)} ms`);
  let k = 0;
  const well = play({ seconds: 400, picture: () => ++k < 300 && k % 10 === 0 ? 300 : 1000 / 60 });
  assert.equal(Math.max(...well.ahead), 200); assert.equal(well.ahead.at(-1), 40);
});
test('a hole begins and ends without a crack', () => {
  const r = play({ picture: slow(60, 400), sample: () => 1 });
  assert.ok(r.holes() > 5); assert.ok(r.jump < 0.031, `a step of ${r.jump}`);
});
test('a browser that has no sound yet, or none any more: the game must not wait for it', () => {
  const { node } = play({ seconds: 1 }), { ctl } = node;
  assert.equal(ctl[2], 1);
  ctl[2] = 0;                                                                           // as its page does when the browser stops the sound (web/start.js)
  node.process(null, [[new Float32Array(128), new Float32Array(128)]]);
  assert.equal(ctl[2], 1);
});
