/* ============================================================
   SCANIFY — DESKTOP UI CORE
   ------------------------------------------------------------
   Real desktop frontend served from https://scanify.local inside WebView2.
   Classic scripts, no framework, no modules: every handler referenced by an
   inline onclick / onchange attribute is a top-level function declaration.

   SCRIPTS (loaded in this order from index.html)
     assets/js/bridge.js   window.idBridge: promise RPC + host events
     assets/js/app.js      state, rendering, theme, navigation, scan + cards (this file)
     assets/js/pair.js     pairing workspace, drag/drop, approve all, example
     assets/js/output.js   quantities, order summary, A4 preview, PDF export, layout
     assets/js/library.js  saved jobs, settings, help, event wiring, boot()

   ARCHITECTURE
     UI state  : `state` mirrors the current job returned by the .NET backend
                 (state.job) plus UI-only fields (selectedPair, selectedBack,
                 printSide, printPage, activePage, outputTab).
     Backend   : bridge.call(method, params) -> Promise (see bridge.js). Every
                 mutation is validated and persisted in C# (JobService,
                 JobWorkflow, SQLite). The UI never edits job rules locally; it
                 sends the intent and re-renders from the returned AppState.
     Images    : real crops / thumbnails are served by the host from
                 https://scanify-data.local/jobs/<jobId>/<relative path>.
     PDF       : print.exportPdf asks the host to write a real A4 PDF (the user
                 picks the path in a native Save dialog). Nothing is auto-printed.
     Scanner   : scan.start begins the repeated full-bed WIA loop in the host;
                 scan progress arrives as "scan" events and the final state is
                 fetched with app.state.

   DATA FLOW
     1. Handler calls bridge.call(...) (optionally after askConfirm).
     2. Response { state, result } -> applyState(state) -> renderAll().
     3. renderAll() redraws every region from state:
          renderScannerUI()   -> scanner notice, topbar pill, settings device
          renderScan()        -> captured crops, bed preview, buttons, stages
          renderPairs()       -> pairing board, review list, preview, status
          renderQuantities()  -> quantity rows + order summary
          renderPrint()       -> A4 sheet preview built from state.plan
          renderJobs()        -> saved jobs table
          syncSettingsUI()    -> settings controls from state.settings
          updateTopStatus(), updateNavBadges(), renderSteppers()
     4. Anything that invalidates the exported batch resets job.Printed in C#;
        the UI just renders state.summary.progress.

   GOTCHAS
     - Element ids are looked up with $('id'); keep ids stable in index.html.
     - The A4 preview and the PDF both come from PrintPlanner (C#): state.plan
       already contains mirrored back slots and gap-only cut guides.
     - Cards are real <img> crops inside .card-rot > .card-rot-inner; rotation
       is a CSS transform (quarter turns are scaled to 0.62 to stay in frame).
     - The example job (DEMO-4CARD) is always labelled as fictional.
   ============================================================ */
const bridge = window.idBridge;
const WORKFLOW = ['Scan fronts', 'Scan backs', 'Pair & review', 'Copies', 'Print'];
const TITLES = { scan: 'Scan', pair: 'Review & pair', output: 'Copies & print', jobs: 'Saved jobs', settings: 'Settings' };
const LAYOUTS = [10, 8, 6, 4, 2];
const MAX_COPIES = 999;
const THEME_MODES = ['system', 'light', 'dark'];
const DATA_HOST = 'https://scanify-data.local';

/* Single source of truth for the UI. Job fields are replaced from the backend
   AppState on every call; the UI-only fields (selections, preview page, active
   page/tab) survive those refreshes. */
const state = {
  id: '', count: 1, mode: 'single',
  fronts: [], backs: [], pairs: [], qty: {},
  selectedPair: null, selectedBack: null,
  layout: 10, printSide: 'front', printPage: 0,
  isDemo: false, scanning: false, scanSide: null, printed: false,
  activePage: 'scan', outputTab: 'copies',
  // backend-derived extras
  summary: null, plan: null, settings: null, scanner: null, jobs: [], dataRoot: '', exportedPdf: null, appInfo: null
};
let inspectRef = null;   // { side, uid } currently shown in the inspect dialog
let booted = false;      // true once app.bootstrap answered
const lastScan = { fronts: 0, backs: 0 };  // latest counters from host scan events

/* ---------- small utilities ---------- */
function $(id){ return document.getElementById(id); }
function $$(sel, root){ return Array.from((root || document).querySelectorAll(sel)); }
function clamp(n, min, max){ return Math.max(min, Math.min(max, n)); }
function range(n){ return Array.from({ length: n }, (_, i) => i); }
function pad2(n){ return String(n).padStart(2, '0'); }
function plural(n, word, pl){ return n + ' ' + (n === 1 ? word : (pl || word + 's')); }
function cap(s){ return String(s).charAt(0).toUpperCase() + String(s).slice(1); }
function esc(s){ return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function qtyOf(pairId){ const q = state.qty[pairId]; return Number.isFinite(q) ? clamp(Math.round(q), 0, MAX_COPIES) : 1; }
function fmtDate(iso){
  if (!iso) return '—';
  const d = new Date(iso);
  if (isNaN(d.getTime())) return String(iso);
  return d.toLocaleString([], { year: 'numeric', month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit' });
}
/* Shows an OperationResult from the backend as a toast. */
function showResult(result){
  if (result && result.message) toast(result.message, result.level || (result.ok ? 'success' : 'warn'));
  return !!(result && result.ok);
}

/* ---------- theme: System / Light / Dark ----------
   The chosen mode is persisted in SQLite by the backend (settings.update {theme}).
   applyTheme(mode) only reflects it in the DOM: data-theme ('light' | 'dark')
   switches the CSS token block, data-theme-mode keeps the user's choice. In
   'system' mode a matchMedia listener re-applies when Windows changes. */
const darkQuery = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
function applyTheme(mode){
  if (!THEME_MODES.includes(mode)) mode = 'system';
  const resolved = mode === 'system' ? (darkQuery && darkQuery.matches ? 'dark' : 'light') : mode;
  document.documentElement.dataset.theme = resolved;
  document.documentElement.dataset.themeMode = mode;
  THEME_MODES.forEach(m => { const b = $('theme-' + m + '-btn'); if (b) b.setAttribute('aria-pressed', String(m === mode)); });
  const icon = document.querySelector('#theme-toggle i');
  const toggle = $('theme-toggle');
  if (icon) icon.className = 'fa-solid ' + (mode === 'system' ? 'fa-circle-half-stroke' : (resolved === 'dark' ? 'fa-sun' : 'fa-moon'));
  if (toggle){
    toggle.title = 'Theme: ' + cap(mode) + (mode === 'system' ? ' (' + cap(resolved) + ')' : '');
    toggle.setAttribute('aria-label', 'Change interface theme. Current: ' + cap(mode));
  }
  const meta = document.querySelector('meta[name="theme-color"]');
  if (meta) meta.content = resolved === 'dark' ? '#12100E' : '#F3F1ED';
  const label = $('theme-resolved-note');
  if (label) label.textContent = mode === 'system' ? 'Following Windows — currently ' + resolved + '.' : 'Always ' + resolved + ', regardless of Windows.';
}
function persistTheme(mode){
  if (state.settings) state.settings.theme = mode;
  bridge.call('settings.update', { theme: mode }).then(r => { if (r && r.state) applyState(r.state); }).catch(() => { /* the UI already switched; next change retries */ });
}
function setTheme(mode){
  if (!THEME_MODES.includes(mode)) mode = 'system';
  applyTheme(mode);
  persistTheme(mode);
  toast('Theme set to ' + cap(mode) + (mode === 'system' ? ' (follows Windows)' : '') + '.', 'info');
}
function cycleTheme(){
  const cur = document.documentElement.dataset.themeMode || 'system';
  const next = THEME_MODES[(THEME_MODES.indexOf(cur) + 1) % THEME_MODES.length];
  applyTheme(next);
  persistTheme(next);
  toast('Theme: ' + cap(next) + (next === 'system' ? ' (follows Windows)' : ''), 'info');
}
if (darkQuery){
  const themeListener = () => { if ((document.documentElement.dataset.themeMode || 'system') === 'system') applyTheme('system'); };
  if (darkQuery.addEventListener) darkQuery.addEventListener('change', themeListener);
  else if (darkQuery.addListener) darkQuery.addListener(themeListener);
}

/* ---------- mobile drawer ---------- */
function openSidebar(){ $('sidebar').classList.add('open'); $('scrim').classList.add('show'); document.body.style.overflow = 'hidden'; }
function closeSidebar(){ $('sidebar').classList.remove('open'); $('scrim').classList.remove('show'); document.body.style.overflow = ''; }

/* ---------- toast ----------
   One message at a time in #toast (types: success | info | warn | error),
   auto-hidden after 3.6 s. A new toast resets the timer. */
let toastTimer;
function toast(message, type){
  type = type || 'success';
  const el = $('toast');
  if (!el) return;
  const icons = { success: 'fa-check', warn: 'fa-triangle-exclamation', error: 'fa-xmark', info: 'fa-circle-info' };
  el.className = 'toast show ' + type;
  el.innerHTML = `<span class="toast-ico"><i class="fa-solid ${icons[type] || icons.info}" aria-hidden="true"></i></span><span>${esc(message)}</span>`;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.remove('show'), 3600);
}

/* ---------- confirm dialog ----------
   askConfirm({ title, message, confirmText, danger }) -> Promise<boolean>.
   Opens the native #confirm-dialog modal; resolves true on Confirm and false
   on Cancel, Escape or a backdrop click. Listeners are cleared on every finish. */
function askConfirm(opts){
  opts = opts || {};
  const title = opts.title || 'Confirm', message = opts.message || '', confirmText = opts.confirmText || 'Confirm';
  const danger = opts.danger !== false;
  return new Promise(resolve => {
    const dialog = $('confirm-dialog');
    const ok = $('confirm-ok'), cancel = $('confirm-cancel');
    $('confirm-title').textContent = title;
    $('confirm-message').textContent = message;
    ok.textContent = confirmText;
    ok.className = 'btn ' + (danger ? 'danger' : '');
    const cleanup = () => { ok.onclick = null; cancel.onclick = null; dialog.onclose = null; };
    const finish = value => { cleanup(); if (dialog.open) dialog.close(); resolve(value); };
    ok.onclick = () => finish(true);
    cancel.onclick = () => finish(false);
    dialog.onclose = () => { cleanup(); resolve(false); };
    if (!dialog.open) dialog.showModal();
  });
}

/* ---------- navigation ----------
   go(pageId) switches the active .page section (scan | pair | output | jobs |
   settings), updates the sidebar + topbar and refreshes the shared chrome. */
function go(id){
  if (!TITLES[id]) return;
  state.activePage = id;
  $$('.page').forEach(p => p.classList.toggle('active', p.id === id));
  $$('.navbtn').forEach(b => {
    const on = b.dataset.page === id;
    b.classList.toggle('active', on);
    if (on) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current');
  });
  $('top-title').textContent = TITLES[id];
  $('crumb').textContent = TITLES[id];
  if (id === 'scan') renderScan();
  if (id === 'pair') renderPairs();
  if (id === 'output'){ setOutputTab('copies'); updateSummary(); }
  if (id === 'jobs') renderJobs();
  if (id === 'settings') syncSettingsUI();
  renderSteppers();
  updateTopStatus();
  updateNavBadges();
  closeSidebar();
  window.scrollTo(0, 0);
}
/* Topbar scanner pill + job id chips. Reflects the cached scanner status from
   the backend (connected / synthetic / unavailable) and the live scan flag. */
function updateTopStatus(){
  const pill = $('scanner-pill'), txt = $('scanner-pill-text');
  const sc = state.scanner || {};
  let cls = 'status-pill', text = 'Checking scanner…';
  if (state.scanning){ cls += ' scanning'; text = 'Scanning · ' + (state.scanSide || 'front') + ' bed'; }
  else if (sc.available && sc.synthetic){ cls += ' synthetic'; text = 'Synthetic test scanner'; }
  else if (sc.available){ cls += ' ok'; text = 'Scanner ready'; }
  else if (sc.state){ cls += ' warn'; text = 'No scanner found'; }
  if (pill){ pill.className = cls; pill.title = sc.message || ''; }
  if (txt) txt.textContent = text;
  const chip = $('job-chip-id'); if (chip) chip.textContent = state.id || '—';
  const jid = $('jobid'); if (jid) jid.textContent = state.id || '—';
}
/* Review badge = unlocked pairs + unpaired cards still needing attention.
   Jobs badge = number of jobs in the local SQLite library. */
function updateNavBadges(){
  let reviewItems = state.summary && typeof state.summary.reviewItems === 'number' ? state.summary.reviewItems : null;
  if (reviewItems == null){
    const pendingPairs = state.pairs.filter(p => !p.locked).length;
    const unpaired = (state.fronts.length + state.backs.length) - state.pairs.length * 2;
    reviewItems = pendingPairs + Math.max(0, unpaired);
  }
  const pb = $('nav-pair-badge');
  if (pb){ pb.hidden = reviewItems === 0; pb.textContent = String(reviewItems); }
  const jb = $('nav-jobs-badge');
  if (jb){ jb.hidden = state.jobs.length === 0; jb.textContent = String(state.jobs.length); }
}

/* ---------- workflow stepper ----------
   approvedPairs() / allLocked() / approvedTotal() are derived helpers; the
   five progress flags come from the backend summary ([fronts, backs, all
   locked, approved copies > 0, exported]). renderSteppers() draws every
   [data-stepper] list: done steps get a green check, the current step a blue
   number, later steps stay neutral. On the output page the visible tab decides
   whether Copies (3) or Print (4) is the current step while still incomplete. */
function approvedPairs(){ return state.pairs.filter(p => p.locked); }
function allLocked(){ return state.pairs.length > 0 && state.pairs.every(p => p.locked); }
function approvedTotal(){ return approvedPairs().reduce((sum, p) => sum + qtyOf(p.id), 0); }
function progressDone(){
  if (state.summary && Array.isArray(state.summary.progress) && state.summary.progress.length === 5)
    return state.summary.progress.map(Boolean);
  const locked = allLocked();
  return [ state.fronts.length > 0, state.backs.length > 0, locked, locked && approvedPairs().some(p => qtyOf(p.id) > 0), !!state.printed ];
}
function renderSteppers(){
  const done = progressDone();
  let current = done.indexOf(false);
  if (current === -1) current = WORKFLOW.length;
  if (state.activePage === 'output'){
    if (state.outputTab === 'print'){ if (!done[4]) current = 4; }
    else if (!done[3]) current = 3;
  } else if (state.activePage === 'pair' && state.fronts.length && state.backs.length && !allLocked()){
    current = 2;
  }
  $$('[data-stepper]').forEach(list => {
    list.innerHTML = WORKFLOW.map((label, i) => {
      const isDone = done[i] && i !== current;
      const status = isDone ? 'done' : (i === current ? 'current' : 'upcoming');
      const icon = isDone ? '<i class="fa-solid fa-check" aria-hidden="true"></i>' : String(i + 1);
      const line = i < WORKFLOW.length - 1 ? `<li class="step-line ${done[i] && i < current ? 'done' : ''}" aria-hidden="true"></li>` : '';
      return `<li class="step ${status}"${i === current ? ' aria-current="step"' : ''}><span class="step-icon">${icon}</span><span class="step-label">${esc(label)}</span></li>${line}`;
    }).join('');
  });
}

/* ============================================================
   CARDS — lookup helpers + real crop images
   ============================================================ */
function findCard(side, uid){ return (side === 'front' ? state.fronts : state.backs).find(c => c.uid === uid) || null; }
function findCardAny(uid){ return state.fronts.find(c => c.uid === uid) || state.backs.find(c => c.uid === uid) || null; }
function cardLabel(card){ return cap(card.side) + ' ' + pad2(card.num); }
/* Real cards have no label: "Front scan 03". Demo cards carry the fictional name. */
function cardName(card){
  if (card.label) return card.label;
  return cap(card.side) + ' scan ' + pad2(card.num);
}
function cardSub(card){
  if (card.sub) return card.sub;
  return card.side === 'front' ? 'Captured front · local file' : 'Captured back · local file';
}
/* URL of a card's crop/thumbnail served by the host's controlled resource
   handler (https://scanify-data.local/jobs/<jobId>/<relative path>). */
function jobFileUrl(jobId, relative){
  if (!relative) return '';
  const safe = String(relative).split('/').map(encodeURIComponent).join('/');
  return DATA_HOST + '/jobs/' + encodeURIComponent(jobId) + '/' + safe;
}
function cardImgUrl(card, full){
  const rel = full ? (card.image || card.thumb) : (card.thumb || card.image);
  return jobFileUrl(state.id, rel);
}
/* Wraps a card crop in the ID-1 frame (.card-rot) and rotates it. Quarter
   turns (90 / 270) are scaled to 0.62 so the rotated card still fits the frame.
   opts.full requests the full-resolution crop (inspect dialog); grids use the
   JPEG thumbnail. */
function cardArt(card, opts){
  if (!card) return '';
  const rot = (((card.rot || 0) % 360) + 360) % 360;
  const scale = rot % 180 === 0 ? 1 : 0.62;
  const url = cardImgUrl(card, !!(opts && opts.full));
  return `<div class="card-rot"><div class="card-rot-inner" style="transform:rotate(${rot}deg) scale(${scale})"><img class="card-img" src="${url}" alt="${esc(cardName(card))}" draggable="false"></div></div>`;
}
/* One card placed by the backend print plan (slot.Side, Rot, Thumb, Label...).
   The plan already mirrors back slots, so this is a direct rendering. */
function planSlotHTML(slot){
  const rot = (((slot.rot || 0) % 360) + 360) % 360;
  const scale = rot % 180 === 0 ? 1 : 0.62;
  const sideName = slot.side === 'front' ? 'Front' : 'Back';
  const name = slot.label || (cap(slot.side) + ' scan ' + pad2(slot.cardNum || 0));
  const url = jobFileUrl(state.id, slot.thumb || slot.image);
  return `<div class="print-slot" title="${sideName} · copy ${slot.copyNo} — ${esc(name)}" aria-label="${sideName}, copy ${slot.copyNo}, ${esc(name)}"><div class="slot-art"><div class="card-rot"><div class="card-rot-inner" style="transform:rotate(${rot}deg) scale(${scale})"><img class="card-img" src="${url}" alt="" draggable="false"></div></div></div></div>`;
}

/* ============================================================
   SCAN PAGE — setup, bed preview, captured crops
   ============================================================ */
/* Scanning mode is derived from the expected count: single = 1 card,
   batch = 2+. Clicking a segment adjusts the expected count through the
   backend (job.setCount) so both stay consistent. */
function syncModeUI(){
  $$('[data-mode]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.mode === state.mode)));
  const note = $('mode-note');
  if (note) note.textContent = state.mode === 'single'
    ? 'One card per pass. Each front has exactly one matching back.'
    : 'Two or more cards per pass. Every separate card is detected, cropped and normalised — you review all pairs.';
}
function syncScanInputs(){
  const ci = $('card-count'); if (ci) ci.value = state.count;
  syncModeUI();
}
function setMode(mode){
  const m = mode === 'batch' ? 'batch' : 'single';
  const target = m === 'single' ? 1 : Math.max(2, state.count === 1 ? 2 : state.count);
  if (target === state.count){ state.mode = m; syncModeUI(); if (!state.scanning) renderBed(); return; }
  setCardCount(target);
}
async function setCardCount(value){
  const count = clamp(parseInt(value, 10) || 1, 1, 20);
  const ci = $('card-count'); if (ci) ci.value = count;
  if (state.scanning){ syncScanInputs(); return; }
  try {
    const r = await bridge.call('job.setCount', { count });
    applyState(r.state);
  } catch (err){
    toast(err.message || 'The expected count could not be changed.', 'error');
    syncScanInputs();
  }
}
function stepCount(delta){ setCardCount(state.count + delta); }

/* Badge in the Scanner bed card header. */
function scanBadgeInfo(){
  if (state.scanning) return { text: 'Scanning…', cls: 'tag info' };
  if (!state.fronts.length && !state.backs.length) return { text: 'Idle', cls: 'tag neutral' };
  if (state.isDemo && state.fronts.length && state.backs.length) return { text: 'Example loaded', cls: 'tag info' };
  if (state.fronts.length && !state.backs.length) return { text: 'Fronts captured', cls: 'tag' };
  if (state.backs.length && state.fronts.length !== state.backs.length) return { text: 'Count mismatch', cls: 'tag danger' };
  return { text: 'Backs captured', cls: 'tag' };
}
function updateScanButtons(){
  const frontBtn = $('front-btn'), backBtn = $('back-btn'), stopBtn = $('stop-btn'), reviewBtn = $('review-btn');
  if (!frontBtn || !backBtn) return;
  frontBtn.disabled = state.scanning;
  backBtn.disabled = state.scanning || state.fronts.length === 0;
  if (stopBtn) stopBtn.hidden = !state.scanning;
  if (!state.scanning){
    frontBtn.innerHTML = state.fronts.length ? '<i class="fa-solid fa-rotate" aria-hidden="true"></i> Rescan fronts' : '<i class="fa-solid fa-expand" aria-hidden="true"></i> Scan fronts';
    backBtn.innerHTML = state.backs.length ? '<i class="fa-solid fa-rotate" aria-hidden="true"></i> Rescan backs' : '<i class="fa-solid fa-rotate" aria-hidden="true"></i> Scan backs';
  } else if (state.scanSide === 'back'){
    backBtn.innerHTML = '<i class="fa-solid fa-circle-notch fa-spin" aria-hidden="true"></i> Scanning…';
    frontBtn.innerHTML = '<i class="fa-solid fa-expand" aria-hidden="true"></i> Scan fronts';
  } else {
    frontBtn.innerHTML = '<i class="fa-solid fa-circle-notch fa-spin" aria-hidden="true"></i> Scanning…';
    backBtn.innerHTML = '<i class="fa-solid fa-rotate" aria-hidden="true"></i> Scan backs';
  }
  if (reviewBtn) reviewBtn.hidden = !(state.fronts.length && state.backs.length);
  const badge = $('scan-badge');
  if (badge){ const info = scanBadgeInfo(); badge.textContent = info.text; badge.className = info.cls; }
}

/* Scanner-glass preview (#paper). Priority: live scan placeholders, captured
   backs, captured fronts, or placeholders for the expected count. --bed-w
   scales the cards so up to 20 fit in the 2-column grid. #flip-callout shows
   only while fronts exist and backs do not. */
function renderBed(){
  const paper = $('paper'); if (!paper) return;
  let side, count, cards, placeholders = false;
  if (state.scanning){
    side = state.scanSide || 'front';
    count = state.count;
    cards = side === 'back' ? state.backs : state.fronts;
    if (cards.length !== count) cards = [];
  } else if (state.backs.length){
    side = 'back'; count = state.backs.length; cards = state.backs;
  } else if (state.fronts.length){
    side = 'front'; count = state.fronts.length; cards = state.fronts;
  } else {
    side = 'front'; count = state.count; cards = []; placeholders = true;
  }
  count = clamp(count || 1, 1, 20);
  const rows = count <= 2 ? 1 : Math.ceil(count / 2);
  let w = 100;
  if (count === 1) w = 62; else if (count === 2) w = 100; else if (count <= 4) w = 82; else if (count <= 6) w = 54; else if (count <= 8) w = 46; else if (count <= 10) w = 38; else if (count <= 14) w = 30; else w = 22;
  paper.dataset.count = String(count);
  paper.style.gridTemplateColumns = count === 1 ? '1fr' : 'repeat(2,minmax(0,1fr))';
  paper.style.gridTemplateRows = 'repeat(' + rows + ',minmax(0,1fr))';
  const slots = [];
  for (let i = 0; i < count; i++){
    const card = cards[i];
    if (card && !placeholders){
      slots.push(`<div class="bed-card" style="--bed-w:${w}%">${cardArt(card)}</div>`);
    } else {
      const ico = side === 'back' ? 'fa-rotate' : 'fa-id-card';
      slots.push(`<div class="bed-card" style="--bed-w:${w}%"><div class="bed-placeholder"><i class="fa-solid ${ico}" aria-hidden="true"></i>${side === 'back' ? 'Back' : 'Front'} ${pad2(i + 1)}</div></div>`);
    }
  }
  paper.innerHTML = slots.join('');
  const more = $('bed-more'); if (more) more.hidden = true;
  const flip = $('flip-callout'); if (flip) flip.hidden = !(state.fronts.length > 0 && state.backs.length === 0 && !state.scanning);
}

/* Three chips under the bed: Front bed -> Back bed -> Review pairs. */
function renderStageTrack(){
  const el = $('stage-track'); if (!el) return;
  const hasF = state.fronts.length > 0, hasB = state.backs.length > 0, locked = allLocked();
  const active = state.scanning ? (state.scanSide === 'back' ? 1 : 0) : (!hasF ? 0 : (!hasB ? 1 : 2));
  const stages = [{ label: 'Front bed', done: hasF }, { label: 'Back bed', done: hasB }, { label: 'Review pairs', done: locked }];
  el.innerHTML = stages.map((s, i) => {
    const isDone = s.done && i < active;
    const cls = isDone ? 'done' : (i === active ? 'current' : '');
    const ico = isDone ? '<i class="fa-solid fa-check" aria-hidden="true"></i>' : String(i + 1);
    const arrow = i < stages.length - 1 ? '<i class="fa-solid fa-chevron-right stage-arrow" aria-hidden="true"></i>' : '';
    return `<span class="stage-chip ${cls}"><span class="sc-dot">${ico}</span>${esc(s.label)}</span>${arrow}`;
  }).join('');
}

/* Thumbnails for every captured crop, grouped into Fronts and Backs. Each
   .thumb has: art button (opens inspect), label, optional "Check crop" flag
   for uncertain crops, and rotate -90 / 180 / +90 / delete buttons. */
function renderCaptured(){
  const el = $('captured'); if (!el) return;
  const total = state.fronts.length + state.backs.length;
  const cc = $('capture-count');
  if (cc) cc.textContent = total
    ? (state.isDemo ? 'Example data · ' : '') + `${plural(state.fronts.length, 'front')} · ${plural(state.backs.length, 'back')}`
    : 'No scans yet';
  if (!total){
    el.innerHTML = `<div class="empty"><div class="empty-ico"><i class="fa-regular fa-image" aria-hidden="true"></i></div><b>Nothing scanned yet</b><p>Detected front and back crops appear here with inspect, rotate and delete controls.</p></div>`;
    return;
  }
  const groups = [['front', state.fronts, 'Fronts'], ['back', state.backs, 'Backs']];
  let html = '';
  groups.forEach(([side, list, title]) => {
    if (!list.length) return;
    const note = (state.isDemo ? 'fictional example' : plural(list.length, 'card')) + (side === 'back' && state.fronts.length && state.fronts.length !== state.backs.length ? ' · count differs from fronts' : '');
    html += `<div class="capture-group"><div class="capture-head"><span>${title}</span><span>${esc(note)}</span></div><div class="thumb-grid">` + list.map(c => {
      const lab = cardLabel(c);
      const flag = c.uncertain
        ? '<span class="thumb-flag"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i> Check crop</span>'
        : '<span class="thumb-flag" style="visibility:hidden" aria-hidden="true">Detected</span>';
      return `<div class="thumb ${c.uncertain ? 'is-uncertain' : ''}">
        <button class="thumb-art" type="button" onclick="inspectCard('${side}','${c.uid}')" aria-label="Inspect ${esc(lab)}: ${esc(cardName(c))}" title="Inspect crop">${cardArt(c)}</button>
        <div class="thumb-meta"><b>${esc(lab)} · ${esc(cardName(c))}</b></div>
        <div class="thumb-foot">
          ${flag}
          <div class="thumb-actions">
            <button class="iconbtn sm rot" type="button" onclick="rotateCard('${side}','${c.uid}',-90)" title="Rotate left 90°" aria-label="Rotate ${esc(lab)} left 90 degrees"><i class="fa-solid fa-rotate-left" aria-hidden="true"></i></button>
            <button class="iconbtn sm rot" type="button" onclick="rotateCard('${side}','${c.uid}',180)" title="Rotate 180°" aria-label="Rotate ${esc(lab)} 180 degrees"><i class="fa-solid fa-rotate" aria-hidden="true"></i></button>
            <button class="iconbtn sm rot" type="button" onclick="rotateCard('${side}','${c.uid}',90)" title="Rotate right 90°" aria-label="Rotate ${esc(lab)} right 90 degrees"><i class="fa-solid fa-rotate-right" aria-hidden="true"></i></button>
            <button class="iconbtn sm del" type="button" onclick="deleteCaptured('${side}','${c.uid}')" title="Delete crop" aria-label="Delete ${esc(lab)}"><i class="fa-solid fa-trash" aria-hidden="true"></i></button>
          </div>
        </div>
      </div>`;
    }).join('') + '</div></div>';
  });
  el.innerHTML = html;
}

/* Full Scan page refresh (captured list, bed, buttons, stage chips). */
function renderScan(){
  const bed = $('scanner-bed'); if (bed) bed.classList.toggle('scanning', !!state.scanning);
  renderCaptured();
  renderBed();
  updateScanButtons();
  renderStageTrack();
}

/* ---------- scan message ---------- */
function setScanMessage(text, live){
  const el = $('scan-message');
  if (!el) return;
  el.textContent = text || '';
  el.classList.toggle('is-live', !!live);
}
function freshScanMessage(){
  return state.settings && state.settings.repeatedScanning === false
    ? 'Place the cards on the glass and scan the fronts. Each click scans the full bed once.'
    : 'Place the cards on the glass and scan the fronts. The full bed is scanned repeatedly and stops after the first confirmed empty bed.';
}
function jobScanMessage(){
  if (!state.fronts.length) return 'Start by scanning the fronts. Place the cards face-down on the glass and click Scan fronts.';
  if (!state.backs.length) return 'Fronts are captured. Flip the cards in place without rearranging them, then scan the backs.';
  if (state.isDemo) return 'Fictional example job reopened. Review the pairs, approve each one, then set quantities.';
  return 'Saved job reopened. Review the pairs, approve and lock each one, then set copy quantities.';
}

/* ---------- real scanning (WIA via the .NET host) ----------
   startScan(side):
     - refuses when no scanner is available or when scanning backs before fronts;
     - rescanning fronts (when backs/pairs exist) or backs asks for confirmation
       because the backend replaces those captures and pairings;
     - commits the expected count, then calls scan.start.
   The host runs the repeated full-bed loop and pushes "scan" events; the final
   event (done=true) triggers app.state so the UI re-renders from the database. */
async function startScan(side){
  side = side === 'back' ? 'back' : 'front';
  if (state.scanning) return;
  const sc = state.scanner || {};
  if (!sc.available){
    toast(sc.message || 'No scanner is available. Connect your scanner and check again, or load the example.', 'warn');
    return;
  }
  if (side === 'back' && !state.fronts.length){ toast('Scan the fronts first.', 'warn'); return; }
  const rescanFronts = side === 'front' && state.fronts.length > 0 && (state.backs.length > 0 || state.pairs.length > 0);
  const rescanBacks = side === 'back' && state.backs.length > 0;
  if (rescanFronts || rescanBacks){
    const locked = state.pairs.some(p => p.locked);
    const ok = await askConfirm({
      title: rescanFronts ? 'Rescan the fronts?' : 'Rescan the backs?',
      message: `${rescanFronts ? 'The current fronts, backs, pairings' : 'The current backs, pairings'}${locked ? ', locked approvals' : ''} and copy quantities for this job will be replaced. Saved jobs on this PC are not changed.`,
      confirmText: rescanFronts ? 'Rescan fronts' : 'Rescan backs',
      danger: false
    });
    if (!ok || state.scanning) return;
  }
  const count = clamp(parseInt($('card-count').value, 10) || 1, 1, 20);
  if (count !== state.count){
    try { const r = await bridge.call('job.setCount', { count }); applyState(r.state); }
    catch (err){ toast(err.message || 'The expected count could not be saved.', 'error'); return; }
  }
  state.selectedBack = null;
  try {
    const r = await bridge.call('scan.start', { side });
    state.scanSide = side;
    state.scanning = true;
    applyState(r.state);
    setScanMessage(`Pass 1 — scanning the full bed for the ${side === 'back' ? 'backs' : 'fronts'}…`, true);
    renderScan(); updateTopStatus(); updateNavBadges(); renderSteppers();
  } catch (err){
    if (err.code === 'NO_SCANNER'){ refreshScanner(false); }
    toast(err.message || 'The scan could not be started.', 'warn');
  }
}
/* index.html's Scan buttons call simulateScan('front' | 'back'); kept as an alias
   so the markup stays readable while the real implementation lives in startScan. */
function simulateScan(side){ return startScan(side); }

/* Manual Stop: asks the host to cancel the loop. Cards from passes that already
   completed are kept; the "stopped" scan event reports the result. */
async function stopScan(){
  if (!state.scanning) return;
  setScanMessage('Stopping the scan after the current step…', true);
  try { await bridge.call('scan.stop'); }
  catch (err){ toast(err.message || 'The scan could not be stopped.', 'warn'); }
}
/* Host scan events (ScanProgress). Non-final events update the live message,
   buttons and stage chips; the final event re-reads the authoritative state. */
function onScanEvent(p){
  if (!p) return;
  lastScan.fronts = p.fronts || 0;
  lastScan.backs = p.backs || 0;
  if (p.done){ finishScanFromBackend(p); return; }
  state.scanning = true;
  if (p.side) state.scanSide = p.side;
  if (p.message) setScanMessage(p.message, true);
  updateScanButtons(); renderStageTrack(); updateTopStatus();
}
async function finishScanFromBackend(p){
  state.scanning = false;
  state.scanSide = null;
  try {
    const r = await bridge.call('app.state');
    applyState(r.state);
  } catch (err){ /* keep the last known state if the host is busy */ }
  const bed = $('scanner-bed'); if (bed) bed.classList.remove('scanning');
  if (p.message) setScanMessage(p.message, false);
  if (p.phase === 'error') toast(p.message || 'The scan failed.', 'error');
  else if (p.phase === 'stopped') toast(p.message || 'Scan stopped manually.', 'info');
  else if (p.phase === 'done' && p.added > 0) toast(p.side === 'front'
    ? `${plural(p.added, 'front scan')} captured. Flip the cards in place and scan the backs.`
    : 'Backs captured. Review the suggested pairs.', 'success');
  else toast(p.message || 'No cards were detected on the bed.', 'warn');
  renderScan(); updateTopStatus(); updateNavBadges(); renderSteppers();
}

/* ---------- crop inspect / rotate / delete ---------- */
function ensureInspectDialog(){
  let d = $('inspect-dialog');
  if (d) return d;
  d = document.createElement('dialog');
  d.id = 'inspect-dialog';
  d.className = 'modal';
  d.setAttribute('aria-labelledby', 'inspect-title');
  d.innerHTML = `<div class="modal-head"><div><h3 id="inspect-title">Inspect crop</h3><p id="inspect-sub"></p></div><button class="iconbtn sm" type="button" onclick="closeInspect()" aria-label="Close inspect"><i class="fa-solid fa-xmark" aria-hidden="true"></i></button></div><div class="modal-body"><div class="inspect-card" id="inspect-body"></div></div><div class="modal-foot"><button class="btn outline" type="button" onclick="closeInspect()">Close</button></div>`;
  document.body.appendChild(d);
  d.addEventListener('click', e => { if (e.target === d) closeInspect(); });
  return d;
}
/* Fill and open the inspect dialog for one card: full-resolution crop, status
   tags (crop flag, demo flag, rotation, pair state) and rotate / delete actions. */
function openInspect(side, uid){
  const c = findCard(side, uid); if (!c) return;
  const d = ensureInspectDialog();
  inspectRef = { side, uid };
  $('inspect-title').textContent = cardLabel(c) + ' · inspect crop';
  $('inspect-sub').textContent = cardName(c) + ' — ' + cardSub(c);
  const pair = state.pairs.find(p => p.front === uid || p.back === uid);
  const flags = [];
  if (c.uncertain) flags.push('<span class="tag warn"><i class="fa-solid fa-triangle-exclamation"></i> Check crop edge</span>');
  else flags.push('<span class="tag"><i class="fa-solid fa-circle-check"></i> Crop detected</span>');
  if (c.demo) flags.push('<span class="tag neutral">Fictional example</span>');
  flags.push(`<span class="tag neutral">Rotation ${(((c.rot || 0) % 360) + 360) % 360}°</span>`);
  if (pair) flags.push(`<span class="tag ${pair.locked ? '' : 'info'}">${pair.locked ? '<i class="fa-solid fa-lock"></i> Pair locked' : '<i class="fa-solid fa-link"></i> Paired · awaiting approval'}</span>`);
  else flags.push('<span class="tag neutral">Unpaired</span>');
  $('inspect-body').innerHTML = `<div class="inspect-art">${cardArt(c, { full: true })}</div><div class="inspect-meta">${flags.join('')}</div><div class="inspect-actions"><button class="btn outline sm" type="button" onclick="rotateCard('${side}','${uid}',-90)"><i class="fa-solid fa-rotate-left"></i> Left 90°</button><button class="btn outline sm" type="button" onclick="rotateCard('${side}','${uid}',180)"><i class="fa-solid fa-rotate"></i> 180°</button><button class="btn outline sm" type="button" onclick="rotateCard('${side}','${uid}',90)"><i class="fa-solid fa-rotate-right"></i> Right 90°</button><button class="btn outline sm" type="button" onclick="deleteCaptured('${side}','${uid}')"><i class="fa-solid fa-trash"></i> Delete crop</button></div>`;
  if (!d.open) d.showModal();
}
function inspectCard(side, uid){ openInspect(side, uid); }
function closeInspect(){ const d = $('inspect-dialog'); if (d && d.open) d.close(); inspectRef = null; }

/* Rotate by -90, +90 or 180 degrees in the backend (which also clears the
   uncertain flag and unlocks a locked pair so it must be re-approved). */
async function rotateCard(side, uid, delta){
  if (state.scanning){ toast('Stop the running scan before editing cards.', 'warn'); return; }
  try {
    const r = await bridge.call('card.rotate', { side, uid, delta });
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.level || 'info');
    if (inspectRef && $('inspect-dialog') && $('inspect-dialog').open) openInspect(inspectRef.side, inspectRef.uid);
  } catch (err){ toast(err.message || 'The card could not be rotated.', 'error'); }
}
/* Delete one crop after confirmation. The backend removes any pair that used
   the card, relabels the remaining cards and deletes the crop/thumbnail files
   (the original full-bed scans are kept). */
async function deleteCaptured(side, uid){
  const c = findCard(side, uid); if (!c) return;
  if (state.scanning){ toast('Stop the running scan before editing cards.', 'warn'); return; }
  const pair = pairOfCard(uid);
  const message = `Remove ${cardLabel(c)} (${cardName(c)}) from this scan?` + (pair ? ' Its pair is removed and the other side becomes unpaired.' : '') + ' You can rescan that side to capture it again.';
  const ok = await askConfirm({ title: 'Delete captured card?', message, confirmText: 'Delete crop' });
  if (!ok) return;
  try {
    const r = await bridge.call('card.delete', { side, uid });
    if (inspectRef && inspectRef.uid === uid) closeInspect();
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.level || 'info');
  } catch (err){ toast(err.message || 'The card could not be deleted.', 'error'); }
}

/* ---------- new job / reset ----------
   resetScan() asks the backend for a fresh unpersisted job (random ID, default
   layout). Confirms first when anything is captured. Also used by "New job" on
   Scan and Saved Jobs. */
async function resetScan(){
  if (state.scanning){ toast('Stop the running scan before starting a new job.', 'warn'); return false; }
  if (state.fronts.length || state.backs.length){
    const ok = await askConfirm({ title: 'Start a new job?', message: 'This clears the current scans, pairs and copy quantities. Saved jobs are not affected.', confirmText: 'Start new job' });
    if (!ok) return false;
  }
  try {
    state.selectedPair = null; state.selectedBack = null; state.printPage = 0; state.printSide = 'front';
    const r = await bridge.call('job.new');
    applyState(r.state);
    setScanMessage('New job ready. Choose how many cards are on the glass, then scan the fronts.', false);
    showResult(r.result);
    renderAll();
    go('scan');
    return true;
  } catch (err){ toast(err.message || 'A new job could not be created.', 'error'); return false; }
}
function newJobFromLibrary(){ resetScan(); }

/* ---------- scanner status + notice ----------
   The backend caches the last discovery result in every AppState. The Scan
   page shows a notice when no scanner is available (with Check again + Load
   example) or when the synthetic QA scanner is active; the Settings page gets
   the device list and capability notes. */
async function refreshScanner(showToast){
  const btn = $('scanner-refresh-btn');
  if (btn) btn.disabled = true;
  try {
    const r = await bridge.call('scanner.status');
    applyState(r.state);
    if (showToast){
      const sc = state.scanner || {};
      if (sc.available) toast(sc.synthetic ? 'Synthetic test scanner active — no hardware is used.' : 'Scanner ready.', 'success');
      else toast(sc.message || 'No scanner found. Connect it and check again.', 'warn');
    }
  } catch (err){
    toast(err.message || 'The scanner check failed.', 'error');
  } finally { if (btn) btn.disabled = false; }
}
function renderScannerUI(){
  const sc = state.scanner || {};
  const notice = $('scanner-notice');
  if (notice){
    notice.hidden = false;
    if (!sc.state || !sc.available){
      const msg = sc.message || 'No scanner detected. Connect your scanner and check again.';
      notice.className = 'scanner-notice warn';
      notice.innerHTML = `<div class="sn-ico"><i class="fa-solid fa-plug-circle-xmark" aria-hidden="true"></i></div><div class="sn-body"><b>Scanner not available</b><span class="sn-text">${esc(msg)}</span></div><div class="sn-actions"><button class="btn outline sm" type="button" onclick="refreshScanner(true)"><i class="fa-solid fa-rotate" aria-hidden="true"></i> Check again</button><button class="btn outline sm" type="button" onclick="loadDemoCards()"><i class="fa-solid fa-flask" aria-hidden="true"></i> Load example</button></div>`;
    } else if (sc.synthetic){
      notice.className = 'scanner-notice';
      notice.innerHTML = `<div class="sn-ico"><i class="fa-solid fa-flask" aria-hidden="true"></i></div><div class="sn-body"><b>Synthetic test scanner active</b><span class="sn-text">${esc(sc.message || 'QA mode: scanning produces synthetic cards only. No hardware is used.')}</span></div><div class="sn-actions"><button class="btn outline sm" type="button" onclick="refreshScanner(true)"><i class="fa-solid fa-rotate" aria-hidden="true"></i> Check again</button></div>`;
    } else {
      notice.className = 'scanner-notice ok';
      notice.innerHTML = `<div class="sn-ico"><i class="fa-solid fa-plug-circle-check" aria-hidden="true"></i></div><div class="sn-body"><b>Scanner connected</b><span class="sn-text">${esc(sc.message || '')}${sc.pendingHardwareValidation ? ' Hardware validation on a real flatbed is still pending — check the first crops carefully.' : ''}</span></div>`;
    }
  }
  const tag = $('scanner-tag');
  if (tag){
    if (sc.available && sc.synthetic){ tag.className = 'tag info'; tag.innerHTML = '<i class="fa-solid fa-flask" aria-hidden="true"></i> Synthetic test scanner'; }
    else if (sc.available){ tag.className = 'tag'; tag.innerHTML = '<i class="fa-solid fa-plug" aria-hidden="true"></i> Connected'; }
    else if (sc.state){ tag.className = 'tag warn'; tag.innerHTML = '<i class="fa-solid fa-plug-circle-xmark" aria-hidden="true"></i> Not connected'; }
    else { tag.className = 'tag neutral'; tag.innerHTML = '<i class="fa-solid fa-plug" aria-hidden="true"></i> Not checked'; }
  }
  const note = $('scanner-settings-note');
  if (note){
    if (!sc.available) note.textContent = sc.message || 'No scanner detected yet. WIA device discovery runs on this PC only.';
    else if (sc.synthetic) note.textContent = 'Synthetic test scanner (QA / no-hardware mode). It produces four synthetic cards per pass and never touches hardware.';
    else note.textContent = 'WIA device discovery runs on this PC only.' + (sc.pendingHardwareValidation ? ' Validation on a real Canon PIXMA G2470 is still pending.' : '');
  }
  const sel = $('scanner-device');
  if (sel){
    const devices = Array.isArray(sc.devices) ? sc.devices : [];
    const want = sc.selectedDeviceId || (state.settings && state.settings.scannerDevice) || '';
    if (!devices.length){
      sel.innerHTML = '<option value="">No scanner detected</option>';
      sel.value = '';
      sel.disabled = true;
    } else {
      sel.disabled = false;
      sel.innerHTML = devices.map(d => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join('');
      if (want && devices.some(d => d.id === want)) sel.value = want;
    }
  }
}

/* ============================================================
   STATE APPLICATION + FULL RENDER
   ============================================================ */
/* Replaces the job fields in `state` from a backend AppState, fixes up UI-only
   selections, applies the persisted theme and redraws everything. */
function applyState(s){
  if (!s || !s.job) return;
  const job = s.job;
  state.id = job.id || '';
  state.count = clamp(job.count || 1, 1, 20);
  state.mode = job.mode === 'batch' ? 'batch' : 'single';
  state.fronts = Array.isArray(job.fronts) ? job.fronts : [];
  state.backs = Array.isArray(job.backs) ? job.backs : [];
  state.pairs = Array.isArray(job.pairs) ? job.pairs : [];
  state.qty = Object.assign({}, job.qty || {});
  state.isDemo = !!job.isDemo;
  state.layout = LAYOUTS.includes(job.layout) ? job.layout : 10;
  state.printed = !!job.printed;
  state.exportedPdf = job.exportedPdf || null;
  if (s.summary) state.summary = s.summary;
  if (s.plan) state.plan = s.plan;
  if (s.settings) state.settings = s.settings;
  if (s.scanner) state.scanner = s.scanner;
  if (Array.isArray(s.jobs)) state.jobs = s.jobs;
  if (s.dataRoot) state.dataRoot = s.dataRoot;

  state.scanning = !!(state.scanner && state.scanner.state === 'scanning');
  if (!state.scanning) state.scanSide = null;

  // Keep UI-only selections valid for the new job data.
  if (state.selectedPair && !findPair(state.selectedPair)) state.selectedPair = null;
  if (state.selectedBack && !findCard('back', state.selectedBack)) state.selectedBack = null;
  if (!state.selectedPair && !state.selectedBack && state.pairs.length) state.selectedPair = state.pairs[0].id;
  const pages = Math.max(1, (state.plan && state.plan.pagesPerSide) || 1);
  state.printPage = clamp(state.printPage, 0, pages - 1);

  if (!state.printed || !state.exportedPdf) renderExportResult(null);
  else {
    const bar = $('export-result');
    if (!bar || bar.dataset.path !== state.exportedPdf) renderExportResult(state.exportedPdf);
  }
  if (state.settings) applyTheme(state.settings.theme || 'system');
  renderAll();
}
function renderAll(){
  syncScanInputs();
  renderScannerUI();
  renderScan();
  renderPairs();
  renderQuantities();
  renderPrint();
  renderJobs();
  syncSettingsUI();
  updateTopStatus();
  updateNavBadges();
  renderSteppers();
}
