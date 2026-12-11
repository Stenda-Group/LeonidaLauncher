import { LANGUAGES, setLanguage, systemLanguage, language, t, has } from './i18n.js';

const $ = s => document.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const svg = d => `<svg viewBox="0 0 24 24">${d}</svg>`;
const ICON = {
  home: svg('<path d="M7 4.5v15l12-7.500z"/>'),
  library: svg('<rect x="3.5" y="4" width="7" height="7" rx="1.500"/><rect x="13.500" y="4" width="7" height="7" rx="1.500"/><rect x="3.500" y="13" width="7" height="7" rx="1.500"/><path d="M17 13.500v6M14 16.500h6"/>'),
  settings: svg('<path d="M4 7h10M18 7h2M4 12h2M10 12h10M4 17h8M16 17h4"/><circle cx="16" cy="7" r="2"/><circle cx="8" cy="12" r="2"/><circle cx="14" cy="17" r="2"/>'),
  saves: svg('<path d="M5 4h11l3 3v13H5z"/><path d="M8 4v5h7V4M8 20v-6h8v6"/>'),
  controls: svg('<rect x="2.500" y="7" width="19" height="11" rx="3"/><path d="M7 11v3M5.500 12.500h3M15.500 11.500h.01M18 13.500h.01"/>'),
  play: '<svg viewBox="0 0 24 24"><path d="M7 4.500v15l12.500-7.500z"/></svg>',
  folder: svg('<path d="M3.500 7a2 2 0 0 1 2-2h4l2 2.500h7a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z"/>'),
  down: svg('<path d="M12 4v11M7.500 11l4.500 4.500 4.500-4.500M5 19.500h14"/>'),
  refresh: svg('<path d="M19.500 12a7.500 7.500 0 1 1-2.200-5.300M19.500 4.500v4h-4"/>'),
  star: svg('<path d="M12 3.500l2.600 5.400 5.900.8-4.300 4.100 1 5.800L12 16.900l-5.200 2.700 1-5.800L3.500 9.700l5.900-.8z"/>'),
  check: svg('<path d="M5 12.500l4.500 4.500L19 7"/>'),
  chip: svg('<rect x="6.500" y="6.500" width="11" height="11" rx="2"/><path d="M9.500 3v3.500M14.500 3v3.500M9.500 17.500V21M14.500 17.500V21M3 9.500h3.500M3 14.500h3.500M17.500 9.500H21M17.500 14.500H21"/>'),
  plus: svg('<path d="M12 5v14M5 12h14"/>'),
  trash: svg('<path d="M4.500 7h15M9.500 7V4.500h5V7M6.500 7l1 12.500h9l1-12.500M10 10.500v6M14 10.500v6"/>'),
  box: svg('<path d="M3.500 8l8.500-4.500L20.500 8v8L12 20.500 3.500 16zM3.500 8l8.500 4.500L20.500 8M12 12.500v8"/>'),
  link: svg('<path d="M13.500 5h5.500v5.500M19 5l-8.500 8.500M10 6.500H6a1.500 1.500 0 0 0-1.500 1.500v10A1.500 1.500 0 0 0 6 19.500h10a1.500 1.500 0 0 0 1.500-1.500v-4"/>'),
  mods: svg('<path d="M9 4.500h3a2 2 0 1 1 4 0h3.500V9a2 2 0 1 0 0 4v6.500H15a2 2 0 1 0-4 0H4.500V14a2 2 0 1 0 0-4V4.500z"/>'),
};
const PAGES = ['home', 'library', 'settings', 'saves', 'controls', 'mods'];

// ---------- Bridge to the app (WebView2): { rid, action, ... } out, { rid, ok, data | code, detail } back ----------
const view = window.chrome?.webview;
const waiting = new Map();
let nextId = 1;
view?.addEventListener('message', e => {
  const m = e.data, w = waiting.get(m?.rid);
  if (m?.event === 'window') document.body.classList.toggle('maxed', m.maximized);
  if (!w) return;
  waiting.delete(m.rid);
  m.ok ? w.resolve(m.data) : w.reject(m);
});
const call = (action, params = {}) => new Promise((resolve, reject) => {
  if (!view) return reject({ code: 'unexpected', detail: 'WebView2' });
  const rid = nextId++;
  waiting.set(rid, { resolve, reject });
  view.postMessage({ ...params, rid, action });
});

// ---------- State ----------
let S = null;               // what the app says: ports, selected port, update, task, log, graphics card
let page = 'home';
let scanning = true;
let catalog = null;         // { offers, error }, null while it loads
let cfg = null;             // the selected port's settings and controls
let pending = new Map();    // "file|key" -> new value, not saved yet
let filter = '';
let saves = null;
let mods = null;            // the selected port's mods folder
let signature = '';

function toast(text, kind = '') {
  const el = document.createElement('div');
  el.className = 'toast ' + kind;
  el.textContent = text;
  $('#toasts').append(el);
  setTimeout(() => { el.classList.add('out'); setTimeout(() => el.remove(), 400); }, kind === 'bad' ? 7000 : 3200);
}
const errorText = e => has('err.' + e?.code) ? t('err.' + e.code, e.detail ?? '') : (e?.detail || e?.code || e?.message || String(e));
window.addEventListener('error', e => toast(e.message, 'bad'));
window.addEventListener('unhandledrejection', e => toast(errorText(e.reason), 'bad'));

// Asks the app, takes the state it answers with, redraws. Says what went wrong, in the user's language.
async function act(action, params = {}, done = '') {
  try {
    const r = await call(action, params);
    if (r && 'ports' in r) S = r;
    if (done) toast(done, 'ok');
    render(false);
    return r;
  } catch (e) {
    toast(errorText(e), 'bad');
    try { S = await call('state'); } catch { }
    render(false);
    return null;
  }
}

// A question in the middle of the window; answers true or false.
function ask({ title, text, ok }) {
  return new Promise(resolve => {
    const el = document.createElement('div');
    el.className = 'modal';
    el.innerHTML = `<div class="box"><h3>${esc(title)}</h3><p>${text}</p><div class="row"><span class="grow"></span><button class="btn" data-x="">${t('set.cancel')}</button><button class="btn danger" data-x="1">${esc(ok)}</button></div></div>`;
    const done = yes => { el.remove(); document.removeEventListener('keydown', key, true); resolve(yes); };
    const key = e => { if (e.key === 'Escape') { e.preventDefault(); done(false); } };
    el.addEventListener('click', e => { const b = e.target.closest('[data-x]'); if (b) done(!!b.dataset.x); else if (e.target === el) done(false); });
    document.addEventListener('keydown', key, true);
    document.body.append(el);
    el.querySelector('.danger').focus();
  });
}
const fmtSize = b => b >= 1073741824 ? t('size.gb', (b / 1073741824).toLocaleString(language(), { maximumFractionDigits: 1 })) : b >= 1048576 ? t('lib.size', Math.round(b / 1048576)) : t('size.kb', Math.max(1, Math.round(b / 1024)));

// ---------- Small pieces ----------
const kindClass = k => ({ VODKA: 'vodka', CNF: 'cnf', larp: 'larp' }[k] || '');
const kindBadge = p => `<span class="kind ${kindClass(p.kind)}">${esc(p.kind === 'LarpCity' ? 'LC' : p.kind.slice(0, 2).toUpperCase())}</span>`;
const sw = (on, act, extra = '', disabled = false) => `<button class="switch ${on ? 'on' : ''}" data-act="${act}" ${extra} ${disabled ? 'disabled' : ''} aria-pressed="${on}"></button>`;
const fmtDate = d => { const x = new Date(d); return isNaN(x) ? '' : x.toLocaleDateString(language(), { day: '2-digit', month: '2-digit', year: 'numeric' }) + ' · ' + x.toLocaleTimeString(language(), { hour: '2-digit', minute: '2-digit' }); };
const vram = () => S.gpu.vramMb ? t('gpu.vram', Math.round(S.gpu.vramMb / 1024)) : '';
// A data profile is a folder of the port (data, data-leonida): shown by a name, not by the folder's.
const profileName = n => n.toLowerCase() === 'data' ? t('profile.main') : n.replace(/^data[-_ ]?/i, '').replace(/^./, c => c.toUpperCase());
const shown = v => !v || v === 'default' ? t('stat.default') : v;

function gpuCard(withPreset) {
  const g = S.gpu, a = S.advice, p = S.port;
  const preset = withPreset && p && p.canSeriesS && p.seriesS !== a.seriesS ? `<button class="btn small" data-act="preset">${t('adv.use')}</button>` : '';
  return `<div class="card">
    <h3>${t('gpu.title')}</h3>
    <div class="gpu"><div class="chip">${ICON.chip}</div><div class="grow"><b style="font-size:16px">${esc(g.name || t('gpu.unknown'))}</b><div class="muted small">${vram()}</div></div>${preset}</div>
    <ul class="advice">
      <li>${t('adv.port.' + a.variant)}</li>
      <li>${t(g.rtx ? 'adv.vodka.yes' : 'adv.vodka.no')}</li>
      <li>${t(a.seriesS ? 'adv.console.s' : 'adv.console.x')}</li>
      <li>${t('adv.fg.' + a.frameGeneration)}</li>
    </ul></div>`;
}

// ---------- Pages ----------
function homePage() {
  if (scanning && !S.port) return `<div class="welcome rise"><div class="kicker">${t('welcome.kicker')}</div><h1><span class="grad">Leonida</span> Launcher</h1><p class="lead">${t('scan.title')}<br><span class="small">${t('scan.hint')}</span></p><div class="scanline"><i></i></div></div>`;
  if (!S.port) return welcomePage();
  const p = S.port, busy = !!S.task;
  const why = S.running ? '' : !p.gameDirOk ? t('why.nogame') : S.update?.recovery ? t('why.recovery') : busy ? t('why.busy') : '';
  const canPlay = !S.running && !why;
  const up = S.update?.available && !busy ? `<div class="card row" style="border-color:rgba(255,209,102,.5)"><span class="tag gold">${ICON.down}${esc(S.update.available)}</span><span class="grow">${t('upd.s.available', esc(p.kind + ' ' + S.update.available))}</span><button class="btn primary small" data-act="installUpdate">${t('lib.install')}</button></div>` : '';
  return `<div class="home">
    <div class="hero rise">
      <div class="kicker">${t('home.kicker')}</div>
      <h1><span class="grad">${esc(p.kind)}</span><span class="ver">${esc(p.version ? 'v' + p.version.replace(/^v/, '') : '')}</span></h1>
      <div class="playrow">
        <button class="play ${S.running ? 'running' : ''}" data-act="play" ${canPlay ? '' : 'disabled'}>${ICON.play}${t(S.running ? 'play.running' : 'play')}</button>
        <span class="why">${esc(why)}</span>
      </div>
      <div class="opts">
        ${p.canSeriesS ? `<div class="opt"><label>${t('opt.console')}</label><div class="seg"><button class="${p.seriesS ? '' : 'on'}" data-act="console" data-v="x">Series X</button><button class="${p.seriesS ? 'on' : ''}" data-act="console" data-v="s">Series S</button></div></div>` : ''}
        ${p.profiles.length > 1 ? `<div class="opt"><label>${t('opt.profile')}</label><select class="field" data-pref="profile">${p.profiles.map(x => `<option value="${esc(x)}" ${x === p.profile ? 'selected' : ''}>${esc(profileName(x))}</option>`).join('')}</select></div>` : ''}
        ${p.canIntro ? `<div class="opt"><label>${t('opt.intro')}</label><div class="row" style="min-height:38px">${sw(p.intro, 'intro')}</div></div>` : ''}
        <div class="opt" title="${t(p.ultrawideBuiltIn ? 'opt.ultrawideIn' : 'opt.ultrawideMod')}"><label>${t('opt.ultrawide')}</label><div class="row" style="min-height:38px">${sw(p.ultrawide, 'ultrawide')}</div></div>
        <div class="opt"><label>${t('opt.mods', p.modCount)}</label><div class="row" style="min-height:38px">${sw(p.mods, 'modsOn')}</div></div>
        <div class="opt grow" style="min-width:240px"><label>${t('home.gamedir')}</label><div class="row"><span class="grow ellipsis ${p.gameDirOk ? '' : 'why'}" title="${esc(p.gameDir)}">${esc(p.gameDir || t('home.missing'))}</span><button class="btn small" data-act="gameDir">${t('home.choose')}</button></div></div>
      </div>
      <div class="stats">
        <div class="stat"><b>${esc(shown(p.resolution))}</b><span>${t('stat.resolution')}</span></div>
        <div class="stat"><b>${esc(shown(p.upscaler))}</b><span>${t('stat.upscaler')}</span></div>
        <div class="stat"><b>${esc(shown(p.frameGeneration))}</b><span>${t('stat.fg')}</span></div>
      </div>
      <p class="muted small" style="margin-top:18px">${t('home.keys')}</p>
    </div>
    <div class="side rise">
      ${up}
      ${fgCard()}
      ${gpuCard(true)}
      <div class="card"><div class="row"><h3 class="grow" style="margin:0">${t('log.title')}</h3><button class="btn small ghost" data-act="open" data-what="gamelog">${t('log.game')}</button><button class="btn small ghost" data-act="open" data-what="log">${t('log.launcher')}</button></div>
        <div class="mono muted" style="margin-top:8px;user-select:text">${esc(p.line)}</div>
        <div class="log mono" id="log" data-empty="${t('log.empty')}">${esc(S.log.join('\n'))}</div></div>
    </div></div>`;
}

function fgCard() {
  const p = S.port, off = !p.canFg || S.running || !!S.task;
  const one = (id, name, text, note) => `<button class="${p.fgBackend === id ? 'on' : ''}" data-act="fg" data-v="${id}" ${off ? 'disabled' : ''}><b>${name}</b><span>${text}</span>${note}</button>`;
  return `<div class="card"><h3>${t('fg.title')}</h3>
    <div class="choice">
      ${one('ngx', 'NGX', t('fg.ngx'), '')}
      ${one('streamline', 'Streamline', t('fg.sl'), `<span class="tag ${p.streamline ? 'ok' : 'cyan'}" style="justify-self:start;margin-top:4px">${p.streamline ? ICON.check + t('fg.ready') : ICON.down + t('fg.get')}</span>`)}
    </div>${p.canFg ? '' : `<p class="muted small" style="margin:10px 0 0">${t('fg.nodata')}</p>`}
    ${extrasHtml(p, S.running || !!S.task)}</div>`;
}

// MFG Unlocker and Intel XeSS: optional files no port ships, fetched from their publisher on request.
function extrasHtml(p, off) {
  const get = (id, label) => `<button class="btn small" data-act="extra" data-id="${id}" ${off ? 'disabled' : ''}>${ICON.down}${label}</button>`;
  const ready = label => `<span class="tag ok">${ICON.check}${label}</span>`;
  // LarpCity turns its own unlocker on with or without the file; VODKA is given the file's path.
  const canSwitch = p.script ? p.canFg : p.mfg.file;
  const mfgNote = p.mfg.builtIn ? t('mfg.builtin') : p.script && S.gpu.rtx ? t('mfg.opti') : '';
  return `<div class="extras"><div class="extras-title">${t('extras.title')}</div>
    <div class="extra"><div class="grow"><b>MFG Unlocker</b><div class="muted small">${t('mfg.hint')}${mfgNote ? ' ' + mfgNote : ''}</div>
      <div class="row" style="margin-top:6px">${p.mfg.file ? ready(t('mfg.ready')) : p.mfg.builtIn ? '' : get('mfg', t('mfg.get'))}</div></div>
      ${sw(p.mfg.on, 'mfg', '', off || !canSwitch)}</div>
    <div class="extra"><div class="grow"><b>Intel XeSS</b><div class="muted small">${p.xess.reads ? t('xess.hint') : t('xess.no', esc(p.kind))}</div>
      ${p.xess.reads ? `<div class="row" style="margin-top:6px">${p.xess.file ? ready(t('xess.ready')) : get('xess', t('xess.get'))}</div>` : ''}</div></div>
  </div>`;
}

function offerCard(o, big) {
  const have = S.ports.some(p => p.kind.toLowerCase() === o.name.toLowerCase());
  const variant = o.id === 'larpcity' ? { nvidia: 'NVIDIA', amd: 'AMD Radeon', arc: 'Intel Arc' }[o.variant] : 'NVIDIA RTX';
  return `<div class="card portcard offer lift ${o.supported ? '' : 'off'}">${o.recommended ? '<div class="glow"></div>' : ''}
    <div class="name"><span class="kind ${kindClass(o.name)}">${o.id === 'larpcity' ? 'LC' : 'VO'}</span>${esc(o.name)} <span class="muted" style="font-size:14px;font-weight:600">${esc(o.tag)}</span></div>
    <div class="row">${o.recommended ? `<span class="tag gold">${ICON.star}${t('lib.recommended')}</span>` : ''}<span class="tag">${esc(variant)}</span><span class="tag ${o.prerelease ? 'warn' : 'ok'}">${t(o.prerelease ? 'lib.prerelease' : 'lib.stable')}</span><span class="tag">${t('lib.size', Math.round(o.size / 1048576))}</span></div>
    <div class="muted small">${t('lib.d.' + o.id)}</div>
    <div class="row">${!o.supported ? `<span class="tag bad">${t('lib.unsupported')}</span>` : have ? `<button class="btn" disabled>${ICON.check}${t('lib.installedTag')}</button>`
      : `<button class="btn ${o.recommended || big ? 'primary' : ''}" data-act="install" data-id="${o.id}" ${S.task ? 'disabled' : ''}>${ICON.down}${big ? t('welcome.install', esc(o.name + ' ' + o.tag)) : t('lib.install')}</button>`}</div>
  </div>`;
}

const offersHtml = big => catalog == null ? `<div class="note">${t('lib.loading')}</div>`
  : (catalog.error ? `<div class="note" style="color:var(--bad)">${t('lib.feedError', esc(catalog.error))}</div>` : '')
    + `<div class="cards rise">${catalog.offers.filter(o => !big || o.recommended).map(o => offerCard(o, big)).join('')}</div>`;

function welcomePage() {
  return `<div class="welcome rise"><div class="kicker">${t('welcome.kicker')}</div><h1>${t('welcome.title').replace(/(\S+\s\S+)$/, '<span class="grad">$1</span>')}</h1>
    <p class="lead">${t('welcome.text')}</p>
    <div style="display:grid;grid-template-columns:minmax(0,1fr) minmax(0,1fr);gap:16px;margin-top:26px;align-items:start">
      <div>${offersHtml(true)}<div class="row" style="margin-top:14px"><button class="btn" data-act="addFolder">${ICON.folder}${t('welcome.have')}</button><button class="btn ghost" data-act="go" data-page="library">${t('nav.library')}</button></div></div>
      ${gpuCard(false)}
    </div></div>`;
}

// A failed update says "code: detail": shown in the user's language when the code is a known one.
const failText = d => { const [code, ...rest] = d.split(': '); return has('err.' + code) ? t('err.' + code, rest.join(': ')) : t('upd.s.failed', d); };

// One installed port: what it is, where, its updates and what can be done with it.
function portCard(x) {
  const sel = x.folder === S.port?.folder, u = x.update, busy = !!S.task, f = `data-folder="${esc(x.folder)}"`;
  const tone = u?.status === 'failed' ? 'bad' : u?.available ? 'gold' : '';
  const icon = (act, ic, label, extra = '', off = false) => `<button class="btn small icon" data-act="${act}" ${f} ${extra} title="${label}" aria-label="${label}" ${off ? 'disabled' : ''}>${ic}</button>`;
  return `<div class="card portcard lift ${sel ? 'sel' : ''}">
      <div class="name">${kindBadge(x)}${esc(x.kind)} <span class="muted" style="font-size:14px;font-weight:600">${esc(x.version)}</span><span class="grow"></span>${sel ? `<span class="tag ok">${ICON.check}${t('lib.selected')}</span>` : ''}</div>
      <div class="path ellipsis" title="${esc(x.folder)}">${esc(x.folder)}</div>
      <div class="upd ${tone}">${!u ? t('upd.none') : u.status === 'failed' ? esc(failText(u.detail)) : t('upd.s.' + u.status, esc(u.detail))}</div>
      <div class="row">
        ${sel ? '' : `<button class="btn small primary" data-act="select" ${f}>${t('lib.select')}</button>`}
        ${u?.available ? `<button class="btn small ${sel ? 'primary' : ''}" data-act="installUpdate" ${f} ${busy || S.running ? 'disabled' : ''}>${ICON.down}${t('upd.install', esc(u.available))}</button>` : ''}
        ${u?.canRollback ? `<button class="btn small" data-act="rollback" ${f} ${busy || S.running ? 'disabled' : ''}>${t('upd.rollback')}</button>` : ''}
        ${x.canRuntimes ? `<button class="btn small" data-act="runtimes" ${f} ${busy ? 'disabled' : ''}>${ICON.down}${t('upd.runtimes')}</button>` : ''}
        <span class="grow"></span>
        ${u ? icon('checkUpdate', ICON.refresh, t('upd.check'), '', busy) : ''}
        ${icon('open', ICON.folder, t('lib.folder'), 'data-what="folder"')}
        ${icon('open', ICON.box, t('upd.backups'), 'data-what="backups"')}
        ${u ? icon('open', ICON.link, t('upd.releases'), 'data-what="releases"') : ''}
        ${icon('removePort', ICON.trash, t('lib.remove'), '', busy || S.running)}
      </div></div>`;
}

function libraryPage() {
  const ports = S.ports.length ? `<div class="cards rise">${S.ports.map(portCard).join('')}</div>` : `<div class="note">${scanning ? t('scan.title') : t('lib.none')}</div>`;
  return `<h2 style="margin-top:6px">${t('lib.installed')}<span class="grow"></span><button class="btn small" data-act="scan" ${scanning ? 'disabled' : ''}>${ICON.refresh}${t('lib.rescan')}</button><button class="btn small" data-act="addFolder">${ICON.plus}${t('lib.add')}</button></h2>
    ${ports}
    <h2>${t('lib.available')} <small>${t('lib.availableD')}</small></h2>${offersHtml(false)}
    <div class="note" style="margin-top:14px">${t('lib.cnf')}</div>`;
}

const SECTIONS = ['launch', 'picture', 'untested', 'layer'];
function settingRows() {
  const q = filter.trim().toLowerCase();
  const list = cfg.options.filter(o => o.key !== 'fg_backend' && (!q || (o.key + ' ' + o.label + ' ' + o.description).toLowerCase().includes(q)));
  const sections = [...new Set([...SECTIONS, ...list.map(o => o.section)])];
  return sections.map(sec => {
    const rows = list.filter(o => o.section === sec);
    if (!rows.length) return '';
    return `<h2>${has('sec.' + sec) ? t('sec.' + sec) : esc(sec)} <small>${rows.length}</small></h2><div class="card group">${rows.map(o => {
      const id = o.file + '|' + o.key, value = pending.get(id) ?? o.value;
      const label = o.section === 'launch' && has('o.' + o.key) ? t('o.' + o.key) : o.label;
      const control = o.free || o.number
        ? `<input class="field" data-opt="${esc(id)}" value="${esc(value)}" list="dl-${esc(o.key)}"><datalist id="dl-${esc(o.key)}">${o.values.map(v => `<option value="${esc(v)}">`).join('')}</datalist>`
        : `<select class="field" data-opt="${esc(id)}">${o.values.map(v => `<option ${v.toLowerCase() === String(value).toLowerCase() ? 'selected' : ''}>${esc(v)}</option>`).join('')}</select>`;
      return `<div class="set ${pending.has(id) ? 'changed' : ''}"><div><div class="t">${esc(label)}<span class="key mono">${esc(o.key)}</span></div>${o.description ? `<div class="d">${esc(o.description)}</div>` : ''}${o.note ? `<div class="n">${esc(o.note)}</div>` : ''}</div>${control}</div>`;
    }).join('')}</div>`;
  }).join('');
}

// What belongs to the launcher itself, shown with or without a port.
const launcherRows = () => `<h2>${t('set.launcher')}</h2><div class="card group">
    <div class="set"><div><div class="t">${t('set.auto')}</div><div class="d">${t('set.autoD')}</div></div>${sw(S.autoUpdate, 'autoUpdate')}</div>
    <div class="set"><div style="min-width:0"><div class="t">${t('set.installFolder')}</div><div class="d ellipsis" title="${esc(S.installFolder)}">${esc(S.installFolder || t('set.installAsk'))}</div></div><button class="btn small" data-act="installFolder">${ICON.folder}${t('home.choose')}</button></div>
  </div>`;

function settingsPage() {
  if (!S.port) return launcherRows() + `<div class="note">${t('err.no_port')}</div>`;
  if (!cfg) return launcherRows() + `<div class="note">…</div>`;
  const bar = pending.size ? `<div class="applybar"><b class="grow">${t('set.changes', pending.size)}</b>${S.running ? `<span class="why">${t('set.running')}</span>` : ''}<button class="btn" data-act="cancelSettings">${t('set.cancel')}</button><button class="btn primary" data-act="applySettings" ${S.running ? 'disabled' : ''}>${ICON.check}${t('set.apply')}</button></div>` : '';
  return `<div class="toolbar"><input class="field grow" id="search" placeholder="${t('set.search')}" value="${esc(filter)}"><button class="btn" data-act="reloadSettings">${ICON.refresh}${t('set.reload')}</button><button class="btn" data-act="open" data-what="data">${ICON.folder}${t('set.file')}</button></div>
    ${launcherRows()}
    <div class="muted small">${t('set.english')}</div>${S.port.script ? '' : `<h2>${t('sec.launch')}</h2><div class="card group"><div class="set"><div><div class="t">${t('o.stream_budget')}<span class="key mono">--stream-budget</span></div><div class="n">default, 2000, 3000…</div></div><input class="field" data-pref="streamBudget" value="${esc(S.port.streamBudget)}"></div></div>`}
    <div id="setlist">${cfg.options.length ? settingRows() : `<div class="note" style="margin-top:14px">${t('set.none')}</div>`}</div>${bar}`;
}

function savesPage() {
  if (!S.port) return `<div class="note">${t('err.no_port')}</div>`;
  if (!saves) return `<div class="note">…</div>`;
  const C = 2 * Math.PI * 31;
  const card = (profile, s) => {
    const pct = s.story ?? 0;
    const played = s.playedMs != null ? t('sav.played', Math.floor(s.playedMs / 3600000), Math.floor(s.playedMs / 60000) % 60) : '';
    return `<div class="card save lift ${s.active ? '' : 'off'}">
      <div class="ring"><svg viewBox="0 0 76 76"><circle class="bg" cx="38" cy="38" r="31"/><circle class="fg" cx="38" cy="38" r="31" stroke-dasharray="${C}" stroke-dashoffset="${C * (1 - Math.min(pct, 100) / 100)}"/></svg><b>${s.story == null ? '–' : Math.round(pct) + '%'}</b></div>
      <div class="grow" style="min-width:0;display:grid;gap:5px">
        <div class="row"><span class="title grow ellipsis" title="${esc(s.title)}">${esc(s.title || t('sav.untitled'))}</span>${sw(s.active, 'saveToggle', `data-profile="${esc(profile)}" data-id="${esc(s.id)}"`, saves.running)}</div>
        <div class="row"><span class="tag">${esc(s.slot)}</span>${s.auto ? `<span class="tag cyan">${t('sav.auto')}</span>` : ''}<span class="tag ${s.active ? 'ok' : ''}">${t(s.active ? 'sav.active' : 'sav.aside')}</span>${s.error ? `<span class="tag bad" title="${esc(s.error)}">${t('sav.unreadable')}</span>` : ''}</div>
        <div class="muted small">${esc(fmtDate(s.date))}${played ? ' · ' + played : ''}</div>
        ${s.total == null ? '' : `<div class="small muted">${t('sav.total')} · ${s.total.toLocaleString(language(), { maximumFractionDigits: 1 })} %<div class="bar"><i style="width:${Math.min(s.total, 100)}%"></i></div></div>`}
      </div></div>`;
  };
  return `<svg width="0" height="0" style="position:absolute"><defs><linearGradient id="ringgrad" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#ffb347"/><stop offset=".55" stop-color="#ff5f8f"/><stop offset="1" stop-color="#a24bff"/></linearGradient></defs></svg>
    <div class="set" style="margin-top:6px"><div><div class="t">${t('sav.sync')}</div><div class="d">${t('sav.syncD')}</div></div>${sw(S.syncSaves, 'syncSaves')}</div>
    <div class="note" style="margin-top:6px">${t('sav.hint')}${saves.running ? ` <b class="why">${t('err.game_running')}</b>` : ''}</div>
    ${saves.profiles.map(pr => `<h2>${esc(profileName(pr.name))} <small>${pr.saves.length}</small>${pr.name === saves.active ? `<span class="tag ok">${ICON.check}${t('sav.used')}</span>` : `<button class="btn small" data-act="useProfile" data-profile="${esc(pr.name)}">${t('sav.use')}</button>`}<span class="grow"></span>
      ${pr.folder ? `<button class="btn small" data-act="saveImport" data-profile="${esc(pr.name)}" ${saves.running ? 'disabled' : ''}>${ICON.plus}${t('sav.import')}</button>` : ''}
      ${pr.folder ? saves.sources.map(x => `<button class="btn small" data-act="saveCopy" data-profile="${esc(pr.name)}" data-from="${esc(x.folder)}" data-fromprofile="${esc(x.profile)}" title="${esc(x.folder)}" ${saves.running ? 'disabled' : ''}>${ICON.down}${t('sav.copy', esc(`${x.kind} ${x.version} · ${profileName(x.profile)}`), x.count)}</button>`).join('') : ''}</h2>
      ${!pr.folder ? `<div class="note">${t('sav.nodata')}</div>` : pr.saves.length ? `<div class="savegrid rise">${pr.saves.map(s => card(pr.name, s)).join('')}</div>` : `<div class="note">${t('sav.empty')}</div>`}`).join('')}`;
}

// ---------- Keys ----------
// The actions of controls.ini, in the order they are shown; an action the list does not know goes last.
const KEYGROUPS = {
  foot: ['move_up', 'move_down', 'move_left', 'move_right', 'walk', 'sprint', 'jump', 'crouch', 'cover', 'interact', 'enter_vehicle'],
  combat: ['aim_key', 'shoot_key', 'reload', 'weapon_wheel', 'focus', 'look_behind'],
  vehicle: ['handbrake', 'horn', 'radio_wheel', 'headlights'],
  menus: ['confirm', 'cancel', 'view', 'menu', 'pause', 'map', 'dpad_up', 'dpad_down', 'dpad_left', 'dpad_right', 'right_stick_mouse', 'left_stick_drag', 'right_stick_drag'],
  flight: [],
  other: [],
};
const groupOf = a => a.startsWith('flight_') ? 'flight' : Object.keys(KEYGROUPS).find(g => KEYGROUPS[g].includes(a)) || 'other';
const actionName = a => has('k.' + a) ? t('k.' + a) : a.replace(/_/g, ' ').replace(/^./, c => c.toUpperCase());
const KEYCAPS = { UP: '↑', DOWN: '↓', LEFT: '←', RIGHT: '→', NUMADD: 'Num +', NUMSUBTRACT: 'Num −', NUMMULTIPLY: 'Num ×', NUMDIVIDE: 'Num ÷', NUMDECIMAL: 'Num .' };
const keyCap = k => KEYCAPS[k] || k.replace(/^MOUSE(\d)$/, 'Mouse $1').replace(/^NUM(\d)$/, 'Num $1');

// The port's name for a pressed key. Letters follow the keyboard's layout, as the port's names do (Z goes forward on
// an AZERTY keyboard).
// shortcut: punctuation keys are not offered, their names depend on the layout; a line of the file that has one is kept.
const KEYCODES = {
  Space: 'SPACE', Enter: 'ENTER', NumpadEnter: 'ENTER', Tab: 'TAB', Escape: 'ESC', Backspace: 'BACKSPACE', CapsLock: 'CAPSLOCK',
  ShiftLeft: 'SHIFT', ShiftRight: 'SHIFT', ControlLeft: 'CTRL', ControlRight: 'CTRL', AltLeft: 'ALT', AltRight: 'ALT',
  ArrowUp: 'UP', ArrowDown: 'DOWN', ArrowLeft: 'LEFT', ArrowRight: 'RIGHT', Home: 'HOME', End: 'END', Insert: 'INSERT', Delete: 'DELETE',
  PageUp: 'PGUP', PageDown: 'PGDN', NumpadAdd: 'NUMADD', NumpadSubtract: 'NUMSUBTRACT', NumpadMultiply: 'NUMMULTIPLY', NumpadDivide: 'NUMDIVIDE', NumpadDecimal: 'NUMDECIMAL',
};
function keyName(e) {
  if (KEYCODES[e.code]) return KEYCODES[e.code];
  const pad = /^Numpad(\d)$/.exec(e.code), digit = /^Digit(\d)$/.exec(e.code);
  if (pad) return 'NUM' + pad[1];
  if (digit) return digit[1];
  if (/^F([1-9]|1[0-2])$/.test(e.code)) return e.code;
  return /^[a-z]$/i.test(e.key) ? e.key.toUpperCase() : null;
}

// Waits for a key or a mouse button; answers its name, or null when given up.
function capture(label) {
  return new Promise(resolve => {
    const el = document.createElement('div');
    el.className = 'modal';
    el.innerHTML = `<div class="box"><h3>${esc(label)}</h3><div class="zone"><b>${t('ctl.press')}</b><span>${t('ctl.pressD')}</span></div><div class="row"><span class="grow"></span><button class="btn" data-x="">${t('set.cancel')}</button></div></div>`;
    const zone = el.querySelector('.zone');
    const done = k => { el.remove(); document.removeEventListener('keydown', key, true); resolve(k); };
    const key = e => {
      e.preventDefault(); e.stopPropagation();
      if (e.repeat) return;
      const k = keyName(e);
      if (k) return done(k);
      zone.classList.remove('no'); void zone.offsetWidth; zone.classList.add('no');
      zone.lastElementChild.textContent = t('ctl.unknown');
    };
    zone.addEventListener('mousedown', e => { e.preventDefault(); done('MOUSE' + ([1, 3, 2, 4, 5][e.button] ?? 1)); });
    el.addEventListener('mouseup', e => e.preventDefault());
    el.addEventListener('auxclick', e => e.preventDefault());
    el.addEventListener('click', e => { if (e.target.closest('[data-x]')) done(null); });
    document.addEventListener('keydown', key, true);
    document.body.append(el);
  });
}

function controlsPage() {
  if (!S.port) return `<div class="note">${t('err.no_port')}</div>`;
  if (!cfg) return `<div class="note">…</div>`;
  if (cfg.controls == null) return `<div class="note" style="margin-top:10px">${t('ctl.none')}${cfg.hasExample ? `<div class="row" style="margin-top:10px"><button class="btn primary" data-act="createControls" ${S.running ? 'disabled' : ''}>${ICON.plus}${t('ctl.create')}</button></div>` : ''}</div>`;
  const off = S.running ? 'disabled' : '';
  const row = b => `<div class="set"><div><div class="t">${esc(actionName(b.action))}<span class="key mono">${esc(b.action)}</span></div></div><div class="keys">
      ${b.keys.map(k => `<span class="cap"><button data-act="rebind" data-action="${esc(b.action)}" data-key="${esc(k)}" ${off}>${esc(keyCap(k))}</button><button class="x" data-act="unbind" data-action="${esc(b.action)}" data-key="${esc(k)}" ${off} aria-label="×">×</button></span>`).join('') || `<span class="muted small">${t('ctl.nokey')}</span>`}
      <span class="cap add"><button data-act="bind" data-action="${esc(b.action)}" ${off} aria-label="+">+</button></span></div></div>`;
  const groups = Object.keys(KEYGROUPS).map(g => {
    const rows = cfg.bindings.filter(b => groupOf(b.action) === g).sort((a, b) => KEYGROUPS[g].indexOf(a.action) - KEYGROUPS[g].indexOf(b.action));
    return rows.length ? `<h2>${t('ctl.g.' + g)} <small>${rows.length}</small></h2><div class="card group">${rows.map(row).join('')}</div>` : '';
  }).join('');
  return `<div class="toolbar"><span class="muted grow">${t('ctl.hint')}${S.running ? ` <b class="why">${t('err.game_running')}</b>` : ''}</span><button class="btn" data-act="open" data-what="controls">${ICON.folder}${t('ctl.file')}</button>${cfg.hasExample ? `<button class="btn" data-act="open" data-what="example">${t('ctl.example')}</button>` : ''}</div>${groups}`;
}

function modsPage() {
  if (!S.port) return `<div class="note">${t('err.no_port')}</div>`;
  if (!mods) return `<div class="note">…</div>`;
  const off = mods.running ? 'disabled' : '';
  return `<div class="toolbar"><div class="grow"><b>${t('mods.use')}</b><div class="muted small">${t('mods.hint')}${mods.running ? ` <b class="why">${t('err.game_running')}</b>` : ''}</div></div>${sw(S.port.mods, 'modsOn')}
      <button class="btn" data-act="modAdd" ${off}>${ICON.plus}${t('mods.add')}</button><button class="btn" data-act="open" data-what="mods">${ICON.folder}${t('lib.folder')}</button></div>
    ${mods.files.length ? `<div class="card group">${mods.files.map(f => `<div class="set ${f.on && S.port.mods ? '' : 'dimmed'}"><div><div class="t">${esc(f.name)}</div><div class="n">${fmtSize(f.size)} · ${esc(fmtDate(f.date))}</div></div>
      <div class="row">${sw(f.on, 'modToggle', `data-name="${esc(f.name)}"`, mods.running)}<button class="btn small icon" data-act="modRemove" data-name="${esc(f.name)}" title="${t('lib.remove')}" aria-label="${t('lib.remove')}" ${off}>${ICON.trash}</button></div></div>`).join('')}</div>`
      : `<div class="note">${t('mods.empty')}</div>`}
    <div class="muted small mono" style="margin-top:10px;user-select:text">${esc(mods.folder)}</div>`;
}

const RENDER = { home: homePage, library: libraryPage, settings: settingsPage, saves: savesPage, controls: controlsPage, mods: modsPage };

// ---------- Drawing ----------
function chrome() {
  $('#nav').innerHTML = PAGES.map(p => `<button class="navbtn ${p === page ? 'on' : ''}" data-act="go" data-page="${p}">${ICON[p]}<span>${t('nav.' + p)}</span>${p === 'library' && S.ports.some(x => x.update?.available) ? '<i class="dot"></i>' : ''}</button>`).join('');
  $('#crumb').textContent = 'Leonida Launcher · ' + t('nav.' + page);
  $('#version').textContent = 'v' + S.version;
  $('#gamepill').className = 'pill ' + (S.running ? 'live' : '');
  $('#gamepill').textContent = t(S.running ? 'pill.game' : 'pill.nogame');
  $('#portpick').innerHTML = S.port ? `${kindBadge(S.port)}<span>${esc(S.port.kind)} ${esc(S.port.version)}</span>` : '';
  $('#lang').innerHTML = Object.entries(LANGUAGES).map(([k, v]) => `<option value="${k}" ${k === language() ? 'selected' : ''} title="${v}">${k.toUpperCase()}</option>`).join('');
  document.body.classList.toggle('dim', page !== 'home');
  const task = S.task;
  $('#taskbar').hidden = !task;
  if (task) {
    $('#task-title').textContent = t('task.' + task.kind);
    $('#task-detail').textContent = task.detail + (task.percent >= 0 ? ' · ' + task.percent + ' %' : '');
    $('#task-fill').style.width = Math.max(task.percent, 0) + '%';
    $('#task-fill').parentElement.classList.toggle('unknown', task.percent < 0);
  }
}

// What the current page shows of the state: redrawn by the timer only when this changes.
const sign = () => JSON.stringify({ ...S, log: 0, task: S.task && { ...S.task, percent: 0 }, scanning, page, catalog });

function render(animate = true) {
  if (!S) return;
  chrome();
  const html = `<div class="page on ${animate ? '' : 'still'}">${RENDER[page]()}</div>`;
  const pages = $('#pages'), scroll = pages.firstElementChild?.scrollTop ?? 0;
  pages.innerHTML = html;
  if (!animate) pages.firstElementChild.scrollTop = scroll;
  signature = sign();
  const log = $('#log');
  if (log) log.scrollTop = log.scrollHeight;
}

async function go(to) {
  page = to;
  render();
  if (!S.port) { if (!catalog) loadCatalog(); return; }
  if (to === 'mods') { try { mods = await call('mods'); } catch (e) { toast(errorText(e), 'bad'); } render(false); }
  if (to === 'library' && !catalog) loadCatalog();
  if (to === 'settings' || to === 'controls') { pending.clear(); try { cfg = await call('config'); } catch (e) { cfg = { options: [], controls: null }; toast(errorText(e), 'bad'); } render(false); }
  if (to === 'saves') { try { saves = await call('saves'); } catch (e) { toast(errorText(e), 'bad'); } render(false); }
}

async function loadCatalog() {
  try { catalog = await call('catalog'); } catch (e) { catalog = { offers: [], error: errorText(e) }; }
  if (page === 'library' || !S.port) render(false);
}

// The app is asked for its state every two seconds (faster during a job); typing is never interrupted.
async function tick() {
  try {
    S = await call('state');
    chrome();
    const typing = ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName) && document.activeElement.id !== 'lang';
    if (sign() !== signature && !typing && !(page === 'settings' && pending.size)) render(false);
    const log = $('#log'), text = S.log.join('\n');
    if (log && log.textContent !== text) { log.textContent = text; log.scrollTop = log.scrollHeight; }
  } catch { }
  setTimeout(tick, S?.task ? 500 : 2000);
}

const checkQuietly = () => { if (S?.ports.some(p => p.update) && !S.task) call('checkUpdate').then(r => { S = r; render(false); }).catch(() => { }); };
const keysOf = action => cfg.bindings.find(b => b.action === action).keys;
async function rebind(action, keys) {
  try { cfg = await call('saveBindings', { previous: cfg.controls, bindings: { [action]: keys } }); }
  catch (e) { toast(errorText(e), 'bad'); }
  render(false);
}
async function modsDo(action, params = {}) {
  try { mods = await call(action, params); S = await call('state'); }
  catch (e) { toast(errorText(e), 'bad'); }
  render(false);
}

// ---------- Actions ----------
const ACTIONS = {
  go: d => go(d.page),
  play: () => act('play'),
  console: d => act('prefs', { seriesS: d.v === 's' }),
  intro: () => act('prefs', { intro: !S.port.intro }),
  preset: () => act('prefs', { seriesS: S.advice.seriesS }),
  win: d => { call('window', { do: d.do }).catch(() => { }); },
  autoUpdate: async () => { await act('prefs', { autoUpdate: !S.autoUpdate }); if (S.autoUpdate) checkQuietly(); },
  syncSaves: () => act('prefs', { syncSaves: !S.syncSaves }),
  installFolder: () => act('installFolder', { title: t('pick.install') }),
  gameDir: () => act('gameDir', { title: t('home.gamedir') }),
  fg: d => act('fg', { backend: d.v }),
  modsOn: () => act('prefs', { mods: !S.port.mods }),
  ultrawide: () => act('ultrawide', { on: !S.port.ultrawide }),
  modToggle: (d, el) => modsDo('modToggle', { name: d.name, on: !el.classList.contains('on') }),
  modAdd: () => modsDo('modAdd', { title: t('mods.add') }),
  modRemove: async d => { if (await ask({ title: t('rm.title', d.name), text: t('mods.rmText'), ok: t('rm.ok') })) modsDo('modRemove', { name: d.name }); },
  removePort: async d => {
    let info;
    try { info = await call('portInfo', { folder: d.folder }); } catch (e) { return toast(errorText(e), 'bad'); }
    const text = t('rm.text', esc(info.folder), fmtSize(info.bytes)) + (info.saves ? ` <b class="why">${t('rm.saves', info.saves)}</b>` : '');
    if (await ask({ title: t('rm.title', `${info.kind} ${info.version}`), text, ok: t('rm.ok') })) act('removePort', { folder: d.folder });
  },
  bind: async d => { const k = await capture(actionName(d.action)); if (k && !keysOf(d.action).includes(k)) rebind(d.action, [...keysOf(d.action), k]); },
  rebind: async d => { const k = await capture(actionName(d.action)); if (k && k !== d.key) rebind(d.action, keysOf(d.action).map(x => x === d.key ? k : x)); },
  unbind: d => rebind(d.action, keysOf(d.action).filter(x => x !== d.key)),
  createControls: async () => { try { cfg = await call('createControls'); } catch (e) { toast(errorText(e), 'bad'); } render(false); },
  mfg: () => act('mfg', { on: !S.port.mfg.on }),
  extra: d => act('extra', { id: d.id }),
  scan: async () => { scanning = true; render(false); await act('scan'); scanning = false; render(false); },
  addFolder: () => act('addFolder', { title: t('lib.add') }).then(() => { catalog = null; }),
  select: d => act('select', { folder: d.folder }).then(checkQuietly),
  install: async d => { const before = S.port?.folder; const r = await act('install', { id: d.id, title: t('pick.install') }); if (r && r.port?.folder !== before) { toast(t('done.install'), 'ok'); page = 'home'; render(); } },
  checkUpdate: d => act('checkUpdate', d.folder ? { folder: d.folder } : {}),
  installUpdate: d => act('installUpdate', { folder: d.folder }),
  rollback: d => act('rollback', { folder: d.folder }),
  runtimes: d => act('runtimes', { folder: d.folder }),
  open: d => call('open', { what: d.what, folder: d.folder }).catch(e => toast(errorText(e), 'bad')),
  cancelSettings: () => { pending.clear(); render(false); },
  reloadSettings: () => go('settings'),
  applySettings: async () => {
    const changes = [...pending].map(([id, value]) => { const [file, key] = id.split('|'); return { file, key, value, original: cfg.options.find(o => o.file === file && o.key === key).value }; });
    try { cfg = await call('saveOptions', { changes }); pending.clear(); S = await call('state'); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  saveToggle: async (d, el) => {
    try { saves = await call('saveToggle', { profile: d.profile, id: d.id, active: !el.classList.contains('on') }); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  saveImport: async d => {
    try { saves = await call('saveImport', { profile: d.profile, title: t('sav.import') }); toast(t('sav.done'), 'ok'); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  saveCopy: async d => {
    try { saves = await call('saveCopy', { profile: d.profile, from: d.from, fromProfile: d.fromprofile }); toast(t('sav.done'), 'ok'); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  useProfile: async d => { await act('prefs', { profile: d.profile }); saves = await call('saves'); render(false); },
};

document.addEventListener('click', e => {
  const el = e.target.closest('[data-act]');
  if (el && !el.disabled) ACTIONS[el.dataset.act]?.(el.dataset, el);
});
document.addEventListener('change', async e => {
  const el = e.target;
  if (el.id === 'lang') { setLanguage(el.value); await act('prefs', { language: el.value }); return; }
  if (el.dataset.pref) { await act('prefs', { [el.dataset.pref]: el.value.trim() || 'default' }); if (el.dataset.pref === 'profile') { cfg = null; saves = null; } return; }
  if (el.dataset.opt) {
    const [file, key] = el.dataset.opt.split('|'), original = cfg.options.find(o => o.file === file && o.key === key).value;
    el.value.trim().toLowerCase() === original.toLowerCase() || !el.value.trim() ? pending.delete(el.dataset.opt) : pending.set(el.dataset.opt, el.value.trim());
    render(false);
  }
});
document.addEventListener('input', e => {
  if (e.target.id !== 'search') return;
  filter = e.target.value;
  $('#setlist').innerHTML = settingRows();
});

// ---------- Start ----------
(async () => {
  setLanguage(systemLanguage());
  try {
    S = await call('state');
    setLanguage(S.language || systemLanguage());
    render();
    S = await call('scan');
  } catch (e) { toast(errorText(e), 'bad'); }
  scanning = false;
  render();
  if (!S?.port) loadCatalog();
  checkQuietly();
  setInterval(checkQuietly, 30 * 60 * 1000);
  tick();
})();
