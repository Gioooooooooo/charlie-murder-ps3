// worklet.js: plays what web/cmaudio_web.c mixes. ctl = [frames written, frames read, playing, times it ran dry]
// The game mixes between two pictures, 60 ms ahead, and one that takes longer would be a hole. So this says that it has read `ahead` more than it has played: the game
// mixes on, and what waits is still in the ring, which is far longer. Twice as much waits as was missing at the worst moment so far, and while all is well it goes back
// slowly, because the sound comes that much later.
const MS = 48, GAME = 60 * MS;                                          // frames
const START = 60 * MS, LEAST = 40 * MS, MOST = 200 * MS;                // ahead
const AGAIN = 40 * MS;                                                  // after a hole it goes on when that many are here
class Ring extends AudioWorkletProcessor {
  constructor(o) {
    super();
    Object.assign(this, o.processorOptions, { at: Atomics.load(o.processorOptions.ctl, 1), ahead: START, top: 0, dip: 0, n: 0, dry: true, up: 0, left: 0, right: 0 });
  }
  process(_, outputs) {
    const [l, r] = outputs[0], n = l.length, { ctl, data, frames } = this;
    let have = (Atomics.load(ctl, 0) - this.at) | 0;
    Atomics.store(ctl, 2, 1);
    if (this.dry && have >= AGAIN) { this.dry = false; this.up = 0; }
    for (let i = 0; i < n; i++) {
      if (!this.dry && have <= 0) { this.dry = true; Atomics.add(ctl, 3, 1); }
      if (this.dry) { l[i] = this.left *= 0.97; r[i] = this.right *= 0.97; continue; }      // to silence within 3 ms: a jump would crack
      const k = (this.at >>> 0) % frames * 2;
      if (this.up < 1) this.up = Math.min(1, this.up + 1 / 240);
      l[i] = this.left = data[k] * this.up; r[i] = this.right = data[k + 1] * this.up;
      this.at = (this.at + 1) | 0; have--; this.n++;
    }
    this.top = Math.max(this.top, Math.min(have, GAME + this.ahead)); this.dip = Math.max(this.dip, this.top - have);
    if (this.n >= MS * 333) {
      this.ahead = Math.min(MOST, Math.max(LEAST, 2 * this.dip - GAME, this.ahead - 8));
      this.top = Math.min(this.top, GAME + this.ahead); this.dip = this.n = 0;
    }
    Atomics.store(ctl, 1, (this.at + Math.min(have, this.ahead)) | 0);
    return true;
  }
}
registerProcessor('ring', Ring);
