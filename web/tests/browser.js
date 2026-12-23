// browser.js: a browser without a window for the tests, over its debugging protocol.
//   open(dir) -> { page(url, before), close() }    an Edge of its own with its profile in DIR/profile; or, if CDP_PORT is set, the browser that listens there
//     before   a script that runs in the page before its own
//   page -> { send(method, params, session), js(expression), wait(expression, ms), shot(file), key(code, down), drop(folder), go(url), workers, errors, front(), close() }
//     workers  the sessions of its workers, the newest last        drop  a folder of this PC, as if somebody dropped it on the page
//     errors   what WebGL refused in them
'use strict';
const { spawn } = require('child_process'), fs = require('fs'), path = require('path'), sleep = ms => new Promise(ok => setTimeout(ok, ms));
const EDGE = process.env.EDGE || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
const CODES = { Enter: 13, Escape: 27, Space: 32, ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40 };

async function open(dir) {
  const own = !process.env.CDP_PORT, port = process.env.CDP_PORT || 9379, at = `http://127.0.0.1:${port}/json/version`, calls = new Map(), sessions = new Map();
  const edge = own && spawn(EDGE, ['--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${path.join(path.resolve(dir), 'profile')}`, '--no-first-run', '--disable-extensions',
    '--disable-component-update', '--disable-sync', '--disable-default-apps', '--disable-background-networking', '--mute-audio', '--window-size=1296,820', 'about:blank'], { stdio: 'ignore' });
  const answers = () => fetch(at).then(r => r.json(), () => null);
  let version = null, id = 0, said = 0;
  for (let i = 0; i < 100 && !version; i++) { version = await answers(); if (!version) await sleep(200); }
  if (!version) { if (own) edge.kill(); throw new Error('no browser answers'); }
  const ws = new WebSocket(version.webSocketDebuggerUrl);
  await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = () => no(new Error('the browser refuses the connection')); });
  const send = (method, params = {}, sessionId) => new Promise((ok, no) => { calls.set(++id, { ok, no }); ws.send(JSON.stringify({ id, method, params, sessionId })); });
  ws.onmessage = ({ data }) => {
    const d = JSON.parse(data), page = sessions.get(d.sessionId);
    if (d.id) { const c = calls.get(d.id); calls.delete(d.id); d.error ? c.no(new Error(d.error.message)) : c.ok(d.result); }
    else if (d.method === 'Target.attachedToTarget' && d.params.targetInfo.type === 'worker') { page.workers.push(d.params.sessionId); sessions.set(d.params.sessionId, page); send('Log.enable', {}, d.params.sessionId).catch(() => { }); }
    else if (d.method === 'Log.entryAdded' && d.params.entry.level !== 'info') {
      const { text, url } = d.params.entry;
      if (/INVALID_|CONTEXT_LOST/.test(text)) page.errors.push(text);
      if (said++ < 20) console.log(`browser: ${text} ${url || ''}`);
    }
  };

  async function page(url, before = '') {
    const { targetId } = await send('Target.createTarget', { url: 'about:blank' }), { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true });
    const p = {
      workers: [], errors: [], send: (method, params, session = sessionId) => send(method, params, session),
      async js(expression) {
        const r = await p.send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
        if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception.description);
        return r.result.value;
      },
      async wait(expression, ms = 60000) {
        for (const end = Date.now() + ms; ; await sleep(50)) {
          const value = await p.js(expression);
          if (value) return value;
          if (Date.now() > end) throw new Error(`not within ${ms} ms: ${expression}`);
        }
      },
      async shot(file) { fs.writeFileSync(file, Buffer.from((await p.send('Page.captureScreenshot', { format: 'jpeg', quality: 80 })).data, 'base64')); },
      key: (code, down) => p.send('Input.dispatchKeyEvent', { type: down ? 'keyDown' : 'keyUp', code, key: code, windowsVirtualKeyCode: CODES[code] || code.slice(-1).charCodeAt(0) }),
      async drop(folder) {
        for (const type of ['dragEnter', 'dragOver', 'drop']) await p.send('Input.dispatchDragEvent', { type, x: 100, y: 100, data: { items: [], files: [path.resolve(folder)], dragOperationsMask: 1 } });
      },
      go: address => p.send('Page.navigate', { url: address }),
      front: () => send('Target.activateTarget', { targetId }),
      close: () => send('Target.closeTarget', { targetId }),
    };
    sessions.set(sessionId, p);
    await p.send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true });
    await p.send('Page.enable');
    if (before) await p.send('Page.addScriptToEvaluateOnNewDocument', { source: before });
    await p.go(url);
    return p;
  }
  return {
    page,
    async close() {
      if (!own) return ws.close();
      await Promise.race([send('Browser.close').catch(() => { }), sleep(3000)]);
      edge.kill();
      for (let i = 0; i < 30 && await answers(); i++) await sleep(200);
      for (let i = 0; i < 20; i++) try { fs.rmSync(path.join(dir, 'profile'), { recursive: true, force: true }); break; } catch { await sleep(300); }       // it is big
    },
  };
}

module.exports = { open, sleep };
