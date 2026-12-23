// worklet.js: plays what web/cmaudio_web.c mixes. ctl = [frames written, frames read, playing, times it ran dry]
class Ring extends AudioWorkletProcessor {
  constructor(o) { super(); Object.assign(this, o.processorOptions); this.dry = true; }
  process(_, outputs) {
    const [l, r] = outputs[0], n = l.length, { ctl, data, frames } = this;
    const rd = Atomics.load(ctl, 1), have = (Atomics.load(ctl, 0) - rd) | 0;
    Atomics.store(ctl, 2, 1);
    if (have < n) { if (!this.dry) Atomics.add(ctl, 3, 1); this.dry = true; return true; }   // silence, until there is a block
    this.dry = false;
    for (let i = 0, at = ((rd >>> 0) % frames) * 2; i < n; i++, at += 2) { if (at >= frames * 2) at = 0; l[i] = data[at]; r[i] = data[at + 1]; }
    Atomics.store(ctl, 1, (rd + n) | 0);
    return true;
  }
}
registerProcessor('ring', Ring);
