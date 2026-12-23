// worker.js: runs the game. It owns the canvas, so WebGL is called from here, and it returns to the browser after every
// frame. The page sends one message to start and then writes pads into shared memory.
'use strict';
importScripts('/files.js');
const log = s => postMessage({ log: String(s) });

onmessage = async e => {
  const { canvas, audioRing, pads, env, files } = e.data;
  try {
    const manifest = await (await fetch('/title.txt')).text();
    const known = new Set(manifest.split('\n').map(l => '/title/' + l.slice(l.indexOf(' ') + 1).split('/').map(encodeURIComponent).join('/')));
    await fetchEarly((files || []).filter(f => known.has(f)), done => postMessage({ progress: done }));
    self.Module = {
      canvas: env.CM_NOGL ? null : canvas, audioRing, pads,
      print: log, printErr: log,
      locateFile: f => '/' + f,
      onAbort: what => postMessage({ ended: 'stopped: ' + what }),
      preRun: [() => Object.assign(self.Module.ENV, { CIL2C_ROOT: '/title' }, env)],       // before the C library copies it
      onRuntimeInitialized: () => start(manifest, env).catch(x => fail(x)),
    };
    importScripts('/charlie.js');
  } catch (x) { fail(x); }
};

function fail(x) {
  log(x && x.errno ? `file system error ${x.errno}: ${JSON.stringify(x)} ${x.stack}` : (x && x.stack) || x);
  postMessage({ ended: x && x.errno ? 'file system error ' + x.errno : String((x && x.message) || x) });
}

async function start(manifest, env) {
  const M = self.Module, FS = M.FS;
  mountTitle(FS, manifest, () => M._xna_web_fetched());
  await mountSaves(FS, M.IDBFS).catch(x => log('saves will not outlive the page: ' + x));
  const list = d => FS.readdir(d).filter(n => n[0] !== '.').flatMap(n => { const s = FS.stat(d + '/' + n); return FS.isDir(s.mode) ? list(d + '/' + n) : [`${d.slice(12)}/${n} ${s.size}`]; });
  log('web: saves: ' + (list('/title/save').join(', ') || 'none'));
  const t0 = performance.now();
  M.callMain([]);                        // Game.Run up to the first frame
  log(`web: main ${Math.round(performance.now() - t0)} ms`);

  const stats = M._malloc(9 * 8), names = ['glMs', 'gcMs', 'gcs', 'audioMs', 'draws', 'sprites', 'pictures', 'textureBytes', 'heapBytes'];
  let ended = false, told = false, busy = 0, worst = 0, calls = 0, since = performance.now(), before = {}, times = [];
  const turn = () => {
    const t = performance.now();
    let go = 0;
    try { go = M._xna_web_frame(); } catch (x) { ended = true; return fail(x); }
    const now = performance.now(), took = now - t;
    busy += took; calls++; worst = Math.max(worst, took); times.push(took);
    if (now - since >= 1000) {
      M._xna_web_stats(stats);
      const s = {};
      names.forEach((n, i) => s[n] = M.HEAPF64[(stats >> 3) + i]);
      const d = n => s[n] - (before[n] || 0), n = Math.max(1, d('pictures'));
      times.sort((a, b) => a - b);
      postMessage({ stats: { fps: d('pictures') * 1000 / (now - since), ms: busy / calls, p95: times[Math.floor(times.length * 0.95)], worst, glMs: s.glMs / n, gcMs: s.gcMs, gcs: s.gcs, audioMs: s.audioMs / n,
        draws: d('draws') / n, sprites: d('sprites') / n, frame: s.pictures, textureMB: s.textureBytes / 1048576, heapMB: s.heapBytes / 1048576, memoryMB: M.HEAPF64.byteLength / 1048576, requests: fileStats.requests, retries: fileStats.retries, fetchMB: fileStats.bytes / 1048576, fetchMs: fileStats.ms } });
      if (s.pictures > 20 && !told) { postMessage({ files: first }); early.clear(); told = true; }
      before = s; busy = 0; worst = 0; calls = 0; since = now; times = [];
    }
    if (!go) { ended = true; postMessage({ ended: 'The game has ended.' }); }
  };
  if (env.CM_NOVSYNC) {                  // as fast as it goes, for measuring
    const c = new MessageChannel();
    c.port1.onmessage = () => { turn(); if (!ended) c.port2.postMessage(0); };
    c.port2.postMessage(0);
  } else {
    const loop = () => { turn(); if (!ended) requestAnimationFrame(loop); };
    requestAnimationFrame(loop);
  }
  postMessage({ started: true });
  fetchStarts();
}
