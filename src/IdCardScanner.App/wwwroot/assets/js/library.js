/* ============================================================
   SAVED JOBS, SETTINGS, MISC + BOOT
   ------------------------------------------------------------
   SAVED JOBS
     The local library lives in SQLite (database/jobs.sqlite under the data
     folder) with one folder per job holding scans/, cards/, thumbs/ and
     exports/. state.jobs is the list of JobListItem rows returned by the
     backend after every call. No client, customer or payment fields exist by
     design. job.save / job.open / job.delete / jobs.clear go through the host.
   SETTINGS
     state.settings is the validated AppSettings row persisted by the backend
     (SQLite settings key "app.settings"). Controls call updateSetting(key,
     value) -> settings.update; the returned state re-renders every control.
   BOOT
     boot() wires events, asks the host for app.bootstrap (current job, library,
     settings, scanner discovery) and renders the initial state.
   ============================================================ */

/* ---------- saved jobs table ----------
   renderJobs() reads state.jobs, filters by #job-search, updates the count
   text and sidebar badge, and renders either an empty-library row, a
   no-search-results row or one row per job. Each td carries data-label for the
   stacked narrow layout. */
function renderJobs(){
  const body = $('saved-jobs-body'); if (!body) return;
  const all = Array.isArray(state.jobs) ? state.jobs : [];
  const searchEl = $('job-search');
  const q = ((searchEl && searchEl.value) || '').trim().toLowerCase();
  const jobs = q ? all.filter(j => String(j.id).toLowerCase().includes(q)) : all;
  const countEl = $('jobs-count');
  if (countEl) countEl.textContent = q ? `${jobs.length} of ${plural(all.length, 'saved job')}` : plural(all.length, 'saved job');
  const jb = $('nav-jobs-badge'); if (jb){ jb.hidden = all.length === 0; jb.textContent = String(all.length); }
  if (!all.length){
    body.innerHTML = '<tr class="is-empty-row"><td colspan="6" class="empty-cell"><div class="empty" style="border:0;background:transparent"><div class="empty-ico"><i class="fa-regular fa-folder-open" aria-hidden="true"></i></div><b>No saved jobs yet</b><p>Use “Save job” on the Scan page — or simply scan cards — to keep a batch here and reopen it later. No client, customer or payment fields are stored.</p></div></td></tr>';
    return;
  }
  if (!jobs.length){
    body.innerHTML = `<tr class="is-empty-row"><td colspan="6" class="empty-cell"><div class="empty small" style="border:0;background:transparent"><div class="empty-ico"><i class="fa-solid fa-magnifying-glass" aria-hidden="true"></i></div><b>No jobs match “${esc(q)}”</b><p>Try another job ID, or clear the search.</p></div></td></tr>`;
    return;
  }
  body.innerHTML = jobs.map(j => {
    const safeId = esc(j.id);
    const demo = !!j.isDemo || String(j.id).startsWith('DEMO');
    const statusCls = j.approved ? 'tag' : 'tag warn';
    const statusText = j.approved ? 'Approved' : 'In progress';
    const printedTag = j.printed ? ' <span class="tag info" title="An A4 PDF was exported for this job"><i class="fa-solid fa-file-pdf" aria-hidden="true"></i> Exported</span>' : '';
    const pairsText = j.pairs ? `${plural(j.pairs, 'pair')} · ${j.lockedPairs} locked` : '0 pairs';
    const copiesText = j.totalCopies ? ` · ${plural(j.totalCopies, 'copy', 'copies')}` : '';
    const currentTag = j.id === state.id ? ' <span class="tag info">Open</span>' : '';
    return `<tr>
      <td data-label="Job ID"><span class="job-id">${safeId}${demo ? ' <span class="tag neutral"><i class="fa-solid fa-flask" aria-hidden="true"></i> Example</span>' : ''}${currentTag}</span></td>
      <td data-label="Cards">${j.fronts} front · ${j.backs} back</td>
      <td data-label="Pairs">${pairsText}${copiesText}</td>
      <td data-label="Status"><span class="${statusCls}">${statusText}</span>${printedTag}</td>
      <td data-label="Last updated" class="muted">${esc(fmtDate(j.updatedAt))}</td>
      <td data-label="Actions"><div class="row-actions"><button class="btn outline sm" type="button" onclick="loadJob('${safeId}')" aria-label="Reopen job ${safeId}"><i class="fa-solid fa-folder-open" aria-hidden="true"></i> Open</button><button class="iconbtn sm" type="button" title="Delete job" aria-label="Delete job ${safeId}" onclick="deleteJob('${safeId}')"><i class="fa-solid fa-trash" aria-hidden="true"></i></button></div></td>
    </tr>`;
  }).join('');
}
/* Save (upsert) the current job in the local library. */
async function saveJob(){
  if (state.scanning){ toast('Stop the running scan before saving.', 'warn'); return; }
  try {
    const r = await bridge.call('job.save');
    applyState(r.state);
    showResult(r.result);
  } catch (err){ toast(err.message || 'The job could not be saved.', 'error'); }
}
/* Reopen a saved job. The backend restores cards, pairs, quantities and layout
   and makes it the current job; the UI opens Pair when pairs exist, else Scan. */
async function loadJob(id){
  if (state.scanning){ toast('Stop the running scan before opening another job.', 'warn'); return; }
  try {
    state.selectedPair = null; state.selectedBack = null; state.printPage = 0; state.printSide = 'front';
    const r = await bridge.call('job.open', { id });
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.level || 'success');
    setScanMessage(jobScanMessage(), false);
    const hasPairs = state.pairs.length > 0 && state.backs.length > 0;
    go(hasPairs ? 'pair' : 'scan');
  } catch (err){
    toast(err.message || 'That saved job could not be opened.', 'error');
    renderJobs();
  }
}
/* Delete one saved job (database row + its folder) after confirmation. If it
   is the job on screen, it stays open in memory but leaves the library. */
async function deleteJob(id){
  const ok = await askConfirm({ title: 'Delete saved job?', message: `Remove ${id} from this PC’s local job library and delete its folder (scans, crops, exports)? This cannot be undone.`, confirmText: 'Delete job' });
  if (!ok) return;
  try {
    const wasCurrent = state.id === id;
    const r = await bridge.call('job.delete', { id });
    applyState(r.state);
    showResult(r.result);
    if (wasCurrent) setScanMessage('This job was removed from the saved library. It stays open here until you save it again.', false);
  } catch (err){ toast(err.message || 'The job could not be deleted.', 'error'); }
}
/* Clear the whole saved-job library (rows + job folders) after confirmation.
   The job currently open stays on screen but is no longer in the library. */
async function clearSavedJobs(){
  const n = state.jobs.length;
  if (!n){ toast('There are no saved jobs to clear.', 'info'); return; }
  const ok = await askConfirm({ title: 'Clear all saved jobs?', message: `Remove all ${plural(n, 'saved job')} and their folders from this PC? The job currently open stays on screen but is no longer in the library.`, confirmText: 'Clear library' });
  if (!ok) return;
  try {
    const r = await bridge.call('jobs.clear');
    applyState(r.state);
    showResult(r.result);
  } catch (err){ toast(err.message || 'The library could not be cleared.', 'error'); }
}

/* ---------- settings ----------
   updateSetting(key, value) sends a one-field AppSettingsPatch. The backend
   validates the value (theme, layout, 300|600, grayscale|color, booleans) and
   persists it immediately. Changing the scanner device re-checks discovery. */
async function updateSetting(key, value){
  const patch = {}; patch[key] = value;
  try {
    const r = await bridge.call('settings.update', patch);
    applyState(r.state);
    if (key === 'scannerDevice') refreshScanner(true);
  } catch (err){
    toast(err.message || 'The setting could not be saved.', 'error');
    syncSettingsUI();
  }
}
/* Keeps every Settings control in sync with state.settings / state.scanner. */
function syncSettingsUI(){
  const st = state.settings || {};
  const setVal = (id, v) => { const el = $(id); if (el && el.value !== String(v)) el.value = String(v); };
  setVal('default-layout', LAYOUTS.includes(st.defaultLayout) ? st.defaultLayout : 10);
  setVal('scan-res', st.scanResolution === 600 ? 600 : 300);
  setVal('color-mode', st.colorMode === 'color' ? 'color' : 'grayscale');
  const setChk = (id, v) => { const el = $(id); if (el) el.checked = !!v; };
  setChk('set-repeated', st.repeatedScanning);
  setChk('set-stop-empty', st.stopAfterEmpty);
  setChk('set-flag-ambiguous', st.flagAmbiguous);
  setChk('set-suggest-pairs', st.suggestPairs);
  setChk('set-cut-guides', st.cutGuides);
  const dp = $('default-paper'); if (dp && dp.options.length) dp.selectedIndex = 0;
  const dm = $('duplex-mode'); if (dm && dm.options.length) dm.selectedIndex = 0;
  const dr = $('data-root'); if (dr) dr.textContent = state.dataRoot || '—';
  const ls = $('layout-select'); if (ls) ls.value = String(LAYOUTS.includes(state.layout) ? state.layout : 10);
}
async function revealDataFolder(){
  try { await bridge.call('app.revealDataFolder'); }
  catch (err){ toast(err.message || 'The data folder could not be opened.', 'warn'); }
}

/* ---------- misc: clipboard + help ---------- */
async function copyJobId(){
  const id = state.id || '';
  if (!id) return;
  try { await navigator.clipboard.writeText(id); toast('Job ID ' + id + ' copied to the clipboard.', 'info'); return; } catch(e){}
  try {
    const ta = document.createElement('textarea');
    ta.value = id; ta.style.position = 'fixed'; ta.style.opacity = '0';
    document.body.appendChild(ta); ta.select();
    const ok = document.execCommand('copy'); ta.remove();
    toast(ok ? 'Job ID ' + id + ' copied to the clipboard.' : 'Job ID: ' + id, 'info');
  } catch(err){ toast('Job ID: ' + id, 'info'); }
}
function showHelp(){
  const d = $('help-dialog');
  if (d && !d.open) d.showModal();
}
function closeHelp(){
  const d = $('help-dialog');
  if (d && d.open) d.close();
}

/* ---------- one-time event wiring ----------
   - sidebar .navbtn -> go(data-page)
   - #card-count change / Enter -> setCardCount
   - #layout-select change -> applyLayout (#default-layout has an inline onchange)
   - #job-search input -> renderJobs
   - backdrop clicks close the help and confirm dialogs
   - resize above 950px closes the mobile drawer
   - global keys: Escape closes the drawer / clears a pending back pick when no
     modal is open; '?' opens Help unless typing or a modal is open; Ctrl+S saves. */
function bindEvents(){
  $$('.navbtn').forEach(btn => btn.addEventListener('click', () => go(btn.dataset.page)));
  const cardCount = $('card-count');
  if (cardCount){
    cardCount.addEventListener('change', e => setCardCount(e.target.value));
    cardCount.addEventListener('keydown', e => { if (e.key === 'Enter'){ e.preventDefault(); setCardCount(e.target.value); cardCount.blur(); } });
  }
  const layoutSelect = $('layout-select');
  if (layoutSelect) layoutSelect.addEventListener('change', e => applyLayout(e.target.value, { toast: false }));
  const search = $('job-search');
  if (search) search.addEventListener('input', renderJobs);
  const help = $('help-dialog');
  if (help) help.addEventListener('click', e => { if (e.target === help) closeHelp(); });
  const confirmDlg = $('confirm-dialog');
  if (confirmDlg) confirmDlg.addEventListener('click', e => { if (e.target === confirmDlg) confirmDlg.close(); });
  window.addEventListener('resize', () => { if (window.innerWidth > 950) closeSidebar(); });
  document.addEventListener('keydown', e => {
    const el = document.activeElement;
    const typing = /^(INPUT|TEXTAREA|SELECT)$/.test((el && el.tagName) || '') || !!(el && el.isContentEditable);
    const modalOpen = $$('dialog[open]').length > 0;
    if (e.key === 'Escape'){
      closeSidebar();
      if (!modalOpen && state.selectedBack){ state.selectedBack = null; if (state.activePage === 'pair') renderPairs(); }
      return;
    }
    if (e.key === '?' && !typing && !modalOpen){ e.preventDefault(); showHelp(); return; }
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's'){ e.preventDefault(); saveJob(); }
  });
}

/* ---------- app start ----------
   Renders the static shell immediately, then asks the .NET host for the real
   state (restored current job, saved-jobs library, settings, scanner status).
   The theme is applied from the persisted settings. */
async function boot(){
  bindEvents();
  bridge.on('scan', onScanEvent);
  applyTheme('system');
  state.activePage = 'scan'; state.outputTab = 'copies';
  $$('.page').forEach(p => p.classList.toggle('active', p.id === 'scan'));
  $$('.navbtn').forEach(b => {
    const on = b.dataset.page === 'scan';
    b.classList.toggle('active', on);
    if (on) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current');
  });
  const tt = $('top-title'), cr = $('crumb');
  if (tt) tt.textContent = TITLES.scan;
  if (cr) cr.textContent = TITLES.scan;
  renderScannerUI(); renderScan(); renderPairs(); renderQuantities(); renderPrint(); renderJobs(); syncSettingsUI();
  updateSummary(); updateTopStatus(); updateNavBadges(); renderSteppers();
  try {
    const bootData = await bridge.call('app.bootstrap');
    state.appInfo = bootData.app || null;
    if (bootData.app && bootData.app.dataRoot) state.dataRoot = bootData.app.dataRoot;
    applyState(bootData.state);
    const restored = state.fronts.length > 0 || state.backs.length > 0;
    setScanMessage(restored ? jobScanMessage() : freshScanMessage(), false);
    go('scan');
    booted = true;
  } catch (err){
    setScanMessage('The desktop host could not be reached: ' + (err && err.message ? err.message : 'unknown error'), false);
    toast('The desktop host could not be reached.', 'error');
  }
}
boot();
