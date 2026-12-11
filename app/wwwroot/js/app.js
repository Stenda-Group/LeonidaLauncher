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
};
const PAGES = ['home', 'library', 'settings', 'saves', 'controls'];

// ---------- Bridge to the app (WebView2): { rid, action, ... } out, { rid, ok, data | code, detail } back ----------
const view = window.chrome?.webview;
const waiting = new Map();
let nextId = 1;
view?.addEventListener('message', e => {
  const m = e.data, w = waiting.get(m?.rid);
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
    render();
    return r;
  } catch (e) {
    toast(errorText(e), 'bad');
    try { S = await call('state'); } catch { }
    render();
    return null;
  }
}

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
  const have = S.ports.some(p => p.kind.toLowerCase() === o.name.toLowerCase() && p.version.replace(/^v/, '') === o.tag.replace(/^v/, '').replace(/-(amd|arc)$/, ''));
  const variant = o.id === 'larpcity' ? { nvidia: 'NVIDIA', amd: 'AMD Radeon', arc: 'Intel Arc' }[o.variant] : 'NVIDIA RTX';
  return `<div class="card portcard offer lift ${o.supported ? '' : 'off'}">${o.recommended ? '<div class="glow"></div>' : ''}
    <div class="name"><span class="kind ${kindClass(o.name)}">${o.id === 'larpcity' ? 'LC' : 'VO'}</span>${esc(o.name)} <span class="muted" style="font-size:14px;font-weight:600">${esc(o.tag)}</span></div>
    <div class="row">${o.recommended ? `<span class="tag gold">${ICON.star}${t('lib.recommended')}</span>` : ''}<span class="tag">${esc(variant)}</span><span class="tag ${o.prerelease ? 'warn' : 'ok'}">${t(o.prerelease ? 'lib.prerelease' : 'lib.stable')}</span><span class="tag">${t('lib.size', Math.round(o.size / 1048576))}</span>${have ? `<span class="tag cyan">${t('lib.installedTag')}</span>` : ''}</div>
    <div class="muted small">${t('lib.d.' + o.id)}</div>
    <div class="row">${o.supported ? `<button class="btn ${o.recommended || big ? 'primary' : ''}" data-act="install" data-id="${o.id}" ${S.task ? 'disabled' : ''}>${ICON.down}${big ? t('welcome.install', esc(o.name + ' ' + o.tag)) : t('lib.install')}</button>` : `<span class="tag bad">${t('lib.unsupported')}</span>`}</div>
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

function libraryPage() {
  const sel = S.port?.folder, u = S.update, p = S.port;
  const ports = S.ports.length ? `<div class="cards rise">${S.ports.map(x => `<div class="card portcard lift ${x.folder === sel ? 'sel' : ''}">
      <div class="name">${kindBadge(x)}${esc(x.kind)} <span class="muted" style="font-size:14px;font-weight:600">${esc(x.version)}</span><span class="grow"></span>${x.folder === sel ? `<span class="tag ok">${ICON.check}${t('lib.selected')}</span>` : ''}</div>
      <div class="path ellipsis" title="${esc(x.folder)}">${esc(x.folder)}</div>
      <div class="row">${x.folder === sel ? `<button class="btn small" data-act="open" data-what="folder">${ICON.folder}${t('lib.folder')}</button>` : `<button class="btn small primary" data-act="select" data-folder="${esc(x.folder)}">${t('lib.select')}</button>`}</div>
    </div>`).join('')}</div>` : `<div class="note">${scanning ? t('scan.title') : t('lib.none')}</div>`;
  let update = '';
  if (p) {
    const status = u ? t('upd.s.' + u.status, esc(u.detail)) : t('upd.none');
    update = `<h2>${t('upd.title')} <small>${esc(p.kind + ' ' + p.version)}</small></h2><div class="card updcard">
      <div class="row"><span class="grow" style="font-weight:600;${u?.status === 'failed' ? 'color:var(--bad)' : ''}">${status}</span>
        ${u ? `<span class="muted small">${t('upd.auto')}</span>${sw(p.autoUpdate, 'autoUpdate')}` : ''}</div>
      <div class="row">${u ? `<button class="btn" data-act="checkUpdate" ${S.task ? 'disabled' : ''}>${ICON.refresh}${t('upd.check')}</button>` : ''}
        ${u?.available ? `<button class="btn primary" data-act="installUpdate" ${S.task || S.running ? 'disabled' : ''}>${ICON.down}${t('upd.install', esc(u.available))}</button>` : ''}
        ${u?.canRollback ? `<button class="btn" data-act="rollback" ${S.task || S.running ? 'disabled' : ''}>${t('upd.rollback')}</button>` : ''}
        ${p.canRuntimes ? `<button class="btn" data-act="runtimes" ${S.task ? 'disabled' : ''}>${ICON.down}${t('upd.runtimes')}</button>` : ''}
        <span class="grow"></span>
        ${u ? `<button class="btn ghost small" data-act="open" data-what="releases">${t('upd.releases')}</button>` : ''}<button class="btn ghost small" data-act="open" data-what="backups">${t('upd.backups')}</button></div></div>`;
  }
  return `<h2 style="margin-top:6px">${t('lib.installed')}<span class="grow"></span><button class="btn small" data-act="scan" ${scanning ? 'disabled' : ''}>${ICON.refresh}${t('lib.rescan')}</button><button class="btn small" data-act="addFolder">${ICON.plus}${t('lib.add')}</button></h2>
    ${ports}${update}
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

function settingsPage() {
  if (!S.port) return `<div class="note">${t('err.no_port')}</div>`;
  if (!cfg) return `<div class="note">…</div>`;
  const bar = pending.size ? `<div class="applybar"><b class="grow">${t('set.changes', pending.size)}</b>${S.running ? `<span class="why">${t('set.running')}</span>` : ''}<button class="btn" data-act="cancelSettings">${t('set.cancel')}</button><button class="btn primary" data-act="applySettings" ${S.running ? 'disabled' : ''}>${ICON.check}${t('set.apply')}</button></div>` : '';
  return `<div class="toolbar"><input class="field grow" id="search" placeholder="${t('set.search')}" value="${esc(filter)}"><button class="btn" data-act="reloadSettings">${ICON.refresh}${t('set.reload')}</button><button class="btn" data-act="open" data-what="data">${ICON.folder}${t('set.file')}</button></div>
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
    <div class="note" style="margin-top:6px">${t('sav.hint')}${saves.running ? ` <b class="why">${t('err.game_running')}</b>` : ''}</div>
    ${saves.profiles.map(pr => `<h2>${esc(profileName(pr.name))} <small>${pr.saves.length}</small>${pr.name === saves.active ? `<span class="tag ok">${ICON.check}${t('sav.used')}</span>` : `<button class="btn small" data-act="useProfile" data-profile="${esc(pr.name)}">${t('sav.use')}</button>`}<span class="grow"></span>
      ${pr.folder ? `<button class="btn small" data-act="saveImport" data-profile="${esc(pr.name)}" ${saves.running ? 'disabled' : ''}>${ICON.plus}${t('sav.import')}</button>` : ''}</h2>
      ${!pr.folder ? `<div class="note">${t('sav.nodata')}</div>` : pr.saves.length ? `<div class="savegrid rise">${pr.saves.map(s => card(pr.name, s)).join('')}</div>` : `<div class="note">${t('sav.empty')}</div>`}`).join('')}`;
}

function controlsPage() {
  if (!S.port) return `<div class="note">${t('err.no_port')}</div>`;
  if (!cfg) return `<div class="note">…</div>`;
  if (cfg.controls == null) return `<div class="note" style="margin-top:10px">${t('ctl.none')}</div>`;
  return `<div class="toolbar"><span class="muted grow">${t('ctl.hint')}</span>${cfg.hasExample ? `<button class="btn" data-act="open" data-what="example">${t('ctl.example')}</button>` : ''}<button class="btn primary" data-act="saveControls" ${S.running ? 'disabled' : ''}>${ICON.check}${t('ctl.save')}</button></div>
    <textarea class="editor" id="controls" spellcheck="false">${esc(cfg.controls)}</textarea>`;
}

const RENDER = { home: homePage, library: libraryPage, settings: settingsPage, saves: savesPage, controls: controlsPage };

// ---------- Drawing ----------
function chrome() {
  $('#nav').innerHTML = PAGES.map(p => `<button class="navbtn ${p === page ? 'on' : ''}" data-act="go" data-page="${p}">${ICON[p]}<span>${t('nav.' + p)}</span>${p === 'library' && S.update?.available ? '<i class="dot"></i>' : ''}</button>`).join('');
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

const checkQuietly = () => { if (S?.port?.updatable && !S.task) call('checkUpdate').then(r => { S = r; render(false); }).catch(() => { }); };

// ---------- Actions ----------
const ACTIONS = {
  go: d => go(d.page),
  play: () => act('play'),
  console: d => act('prefs', { seriesS: d.v === 's' }),
  intro: () => act('prefs', { intro: !S.port.intro }),
  preset: () => act('prefs', { seriesS: S.advice.seriesS }),
  autoUpdate: async () => { await act('prefs', { autoUpdate: !S.port.autoUpdate }); if (S.port.autoUpdate) checkQuietly(); },
  gameDir: () => act('gameDir'),
  fg: d => act('fg', { backend: d.v }).then(r => r && toast(t('fg.set', d.v === 'ngx' ? 'NGX' : 'Streamline'), 'ok')),
  mfg: () => act('mfg', { on: !S.port.mfg.on }),
  extra: d => act('extra', { id: d.id }),
  scan: async () => { scanning = true; render(false); await act('scan'); scanning = false; render(false); },
  addFolder: () => act('addFolder').then(() => { catalog = null; }),
  select: d => act('select', { folder: d.folder }).then(checkQuietly),
  install: async d => { const before = S.port?.folder; const r = await act('install', { id: d.id }); if (r && r.port?.folder !== before) { toast(t('done.install'), 'ok'); page = 'home'; render(); } },
  checkUpdate: () => act('checkUpdate'),
  installUpdate: () => act('installUpdate'),
  rollback: () => act('rollback'),
  runtimes: () => act('runtimes'),
  open: d => call('open', { what: d.what }).catch(e => toast(errorText(e), 'bad')),
  cancelSettings: () => { pending.clear(); render(false); },
  reloadSettings: () => go('settings'),
  applySettings: async () => {
    const changes = [...pending].map(([id, value]) => { const [file, key] = id.split('|'); return { file, key, value, original: cfg.options.find(o => o.file === file && o.key === key).value }; });
    try { cfg = await call('saveOptions', { changes }); pending.clear(); toast(t('set.saved'), 'ok'); S = await call('state'); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  saveControls: async () => {
    try { cfg = await call('saveControls', { previous: cfg.controls, text: $('#controls').value }); toast(t('ctl.saved'), 'ok'); }
    catch (e) { toast(errorText(e), 'bad'); }
  },
  saveToggle: async (d, el) => {
    try { saves = await call('saveToggle', { profile: d.profile, id: d.id, active: !el.classList.contains('on') }); }
    catch (e) { toast(errorText(e), 'bad'); }
    render(false);
  },
  saveImport: async d => {
    try { saves = await call('saveImport', { profile: d.profile }); toast(t('sav.done'), 'ok'); }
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
