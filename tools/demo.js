// Records docs\demo.gif: a tour of the launcher's pages, filmed through WebView2's debugging port.
//   start the launcher with WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333 (and LEONIDA_APP_FOLDER
//   for an instance of its own), then: node tools\demo.js      (needs ffmpeg on the PATH)
const fs = require('fs'), os = require('os'), path = require('path'), { spawnSync } = require('child_process');

// What the film must not show as it is: the user's own game folder, and a game that happens to be running.
const FILTER = `window.chrome?.webview?.addEventListener('message', e => {
  const d = e.data?.data;
  if (d && typeof d === 'object' && 'running' in d) { d.running = false; if (d.port?.gameDir) d.port.gameDir = 'D:\\\\Games\\\\GTA VI'; }
});`;
const CURSOR = `(() => {
  const c = document.createElement('div'); c.id = 'democursor';
  c.innerHTML = '<svg width="26" height="26" viewBox="0 0 24 24"><path d="M5 3l14 8.2-6.2 1.6L9.4 19z" fill="#fff" stroke="#0b0816" stroke-width="1.4" stroke-linejoin="round"/></svg>';
  c.style.cssText = 'position:fixed;left:55%;top:60%;z-index:99999;pointer-events:none;transition:left .6s cubic-bezier(.3,.1,.2,1),top .6s cubic-bezier(.3,.1,.2,1),transform .12s;filter:drop-shadow(0 3px 6px rgba(0,0,0,.6))';
  document.body.appendChild(c);
})()`;

(async () => {
  const targets = await (await fetch('http://127.0.0.1:9333/json')).json();
  const ws = new WebSocket(targets.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise(r => ws.onopen = r);
  let id = 0; const waiting = new Map();
  ws.onmessage = e => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m); waiting.delete(m.id); };
  const send = (method, params = {}) => new Promise(r => { waiting.set(++id, r); ws.send(JSON.stringify({ id, method, params })); });
  const run = js => send('Runtime.evaluate', { expression: js, awaitPromise: true, returnByValue: true }).then(r => r.result?.result?.value);
  const wait = ms => new Promise(r => setTimeout(r, ms));
  // The pointer glides to the element, presses, and the element is clicked.
  const click = async (selector, press = true) => {
    await run(`(() => { const r = document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect(), c = document.getElementById('democursor');
      c.style.left = (r.left + r.width / 2) + 'px'; c.style.top = (r.top + r.height / 2) + 'px'; })()`);
    await wait(750);
    if (!press) return;
    await run(`(() => { const c = document.getElementById('democursor'); c.style.transform = 'scale(.8)'; setTimeout(() => c.style.transform = '', 140);
      document.querySelector(${JSON.stringify(selector)}).click(); })()`);
  };
  const scroll = top => run(`document.querySelectorAll('.page').forEach(p => { if (p.offsetParent) p.scrollTo({ top: ${top}, behavior: 'smooth' }); })`);

  await send('Page.enable');
  await send('Page.addScriptToEvaluateOnNewDocument', { source: FILTER });
  await send('Page.reload');
  await wait(3000);
  await run(`(() => { const l = document.getElementById('lang'); l.value = 'en'; l.dispatchEvent(new Event('change', { bubbles: true })); })()`);
  await wait(1500);
  await run(CURSOR);

  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'leonida-demo-'));
  const frames = []; let filming = true;
  const camera = (async () => {
    while (filming) {
      const at = Date.now(), shot = await send('Page.captureScreenshot', { format: 'png' });
      const file = path.join(dir, `f${String(frames.length).padStart(4, '0')}.png`);
      fs.writeFileSync(file, Buffer.from(shot.result.data, 'base64'));
      frames.push({ file, at });
      await wait(Math.max(0, 100 - (Date.now() - at)));  // ten frames a second at most
    }
  })();

  await wait(2200);
  await click('.navbtn[data-page=library]'); await wait(1500); await scroll(380); await wait(1700);
  await click('.navbtn[data-page=settings]'); await wait(1300); await scroll(520); await wait(1900);
  await click('.navbtn[data-page=saves]'); await wait(2600);
  await click('.navbtn[data-page=controls]'); await wait(2200);
  await click('.navbtn[data-page=home]'); await wait(900);
  await click('[data-act=play]', false); await wait(1500);
  filming = false; await camera; ws.close();

  // Each frame lasts until the next one was taken: the film keeps the real pace whatever a capture cost.
  const list = frames.map((f, i) => `file '${f.file.replace(/\\/g, '/')}'\nduration ${(((frames[i + 1]?.at ?? f.at + 100) - f.at) / 1000).toFixed(3)}`).join('\n');
  fs.writeFileSync(path.join(dir, 'list.txt'), list + `\nfile '${frames.at(-1).file.replace(/\\/g, '/')}'\n`);
  const out = path.join(__dirname, '..', 'docs', 'demo.gif');
  const made = spawnSync('ffmpeg', ['-y', '-v', 'error', '-f', 'concat', '-safe', '0', '-i', path.join(dir, 'list.txt'), '-filter_complex',
    `fps=${process.env.DEMO_FPS || 10},scale=${process.env.DEMO_WIDTH || 960}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=${process.env.DEMO_COLORS || 160}:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle`, out], { stdio: 'inherit' });
  console.log(frames.length, 'frames', ((frames.at(-1).at - frames[0].at) / 1000).toFixed(1) + ' s', made.status === 0 ? (fs.statSync(out).size / 1048576).toFixed(1) + ' MB ' + out : 'ffmpeg failed', dir);
})().catch(e => { console.error('ERR', e.message); process.exit(1); });
