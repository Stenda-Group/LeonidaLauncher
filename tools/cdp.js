// Drives the launcher's page through WebView2's debugging port: node cdp.js <step> ...
// Steps: eval:<js> | evalfile:<file.js> | click:<selector> | select:<selector>=<value> | text:<selector> | wait:<ms> | shot:<file.png> | inject:<js> | reload:
const fs = require('fs');
(async () => {
  const targets = await (await fetch('http://127.0.0.1:9333/json')).json();
  const ws = new WebSocket(targets.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise(r => ws.onopen = r);
  let id = 0; const waiting = new Map();
  ws.onmessage = e => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m); waiting.delete(m.id); };
  const send = (method, params = {}) => new Promise(r => { waiting.set(++id, r); ws.send(JSON.stringify({ id, method, params })); });
  const evaluate = async js => { const r = await send('Runtime.evaluate', { expression: js, awaitPromise: true, returnByValue: true }); return r.result?.exceptionDetails ? 'EXC ' + JSON.stringify(r.result.exceptionDetails.exception?.description || r.result.exceptionDetails.text) : r.result?.result?.value; };
  for (const step of process.argv.slice(2)) {
    const i = step.indexOf(':'), kind = step.slice(0, i), arg = step.slice(i + 1);
    if (kind === 'eval') console.log(await evaluate(arg));
    else if (kind === 'evalfile') console.log(await evaluate(fs.readFileSync(arg, 'utf8')));
    else if (kind === 'click') console.log('click', arg, await evaluate(`(()=>{const e=document.querySelector(${JSON.stringify(arg)});if(!e)return 'ABSENT';e.click();return 'ok'})()`));
    else if (kind === 'text') console.log(await evaluate(`document.querySelector(${JSON.stringify(arg)})?.innerText`));
    else if (kind === 'wait') await new Promise(r => setTimeout(r, +arg));
    else if (kind === 'inject') { await send('Page.enable'); await send('Page.addScriptToEvaluateOnNewDocument', { source: arg }); }
    else if (kind === 'reload') { await send('Page.reload'); }
    else if (kind === 'select') console.log('select', await evaluate(`(()=>{const e=document.querySelector(${JSON.stringify(arg.slice(0, arg.lastIndexOf('=')))});if(!e)return 'ABSENT';e.value=${JSON.stringify(arg.slice(arg.lastIndexOf('=') + 1))};e.dispatchEvent(new Event('change',{bubbles:true}));return 'ok'})()`));
    else if (kind === 'shot') { const r = await send('Page.captureScreenshot', { format: 'png' }); fs.writeFileSync(arg, Buffer.from(r.result.data, 'base64')); console.log('shot', arg); }
  }
  ws.close();
})().catch(e => { console.error('ERR', e.message); process.exit(1); });
