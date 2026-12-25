/* ============================================================
   COPIES, ORDER SUMMARY, A4 PREVIEW + PDF EXPORT
   ------------------------------------------------------------
   QUANTITIES
     Only approved (locked) pairs can have a quantity. Each pair has its own
     whole number 0..MAX_COPIES (default 1). Setting a pair to 0 asks for
     confirmation first; the backend (qty.set -> JobWorkflow.SetQty) validates,
     clamps and resets job.Printed. qtyOf() is the safe reader used everywhere.
   PRINT PREVIEW
     state.plan comes from PrintPlanner.Build in C# — the SAME plan PdfExporter
     writes to the PDF. It already contains:
       - paper A4 portrait 210 x 297 mm, ID-1 card 85.60 x 53.98 mm, 4 mm gaps,
         2 columns, padX 17.4 mm, padY 5.55 / 34.54 / 63.53 / 92.52 / 121.51 mm;
       - pages in order front 1, back 1, front 2, back 2 ...;
       - mirrored back slots (i ^ 1) for long-edge duplex alignment;
       - null slots where the last sheet stays empty;
       - cut-guide segments in millimetres, strictly inside the gaps.
     renderPrint() therefore only maps the plan to HTML/CSS: preview == PDF.
   EXPORT
     exportPdf() -> bridge.call('print.exportPdf'). The .NET host opens a native
     Save dialog (or uses the job exports folder in automated tests), writes the
     PDF with PDFsharp and returns { state, result, export }. Nothing is ever
     sent to a printer automatically.
   ============================================================ */

/* #summary-warn is created on demand and inserted before the divider above the
   Continue button in the order summary card. Returns the element (or null). */
function ensureSummaryWarn(){
  let el = $('summary-warn'); if (el) return el;
  const card = document.querySelector('.summary-card'); if (!card) return null;
  const btn = card.querySelector('button.btn'); if (!btn) return null;
  el = document.createElement('div'); el.id = 'summary-warn';
  const prev = btn.previousElementSibling;
  card.insertBefore(el, prev && prev.classList.contains('divider') ? prev : btn);
  return el;
}
/* Refreshes the order summary card from state.summary (backend counts) and the
   local layout geometry text: total copies, approved pairs, excluded (0 copy)
   pairs, layout, page counts, pending/unpaired warnings and "Sheet fit". */
function updateSummary(){
  const s = state.summary || {};
  const locked = typeof s.approvedPairs === 'number' ? s.approvedPairs : approvedPairs().length;
  const total = typeof s.approvedTotal === 'number' ? s.approvedTotal : approvedTotal();
  const perSheet = LAYOUTS.includes(state.layout) ? state.layout : 10;
  const pages = typeof s.pagesPerSide === 'number' ? s.pagesPerSide : (total > 0 ? Math.ceil(total / perSheet) : 0);
  const excluded = typeof s.excluded === 'number' ? s.excluded : approvedPairs().filter(p => qtyOf(p.id) === 0).length;
  const set = (id, val) => { const el = $(id); if (el) el.textContent = val; };
  set('total-copies', total);
  set('summary-pairs', locked);
  set('summary-excluded', excluded);
  set('summary-layout', perSheet + ' per sheet');
  set('summary-front', pages);
  set('summary-back', pages);
  set('summary-sheets', pages);
  const pending = typeof s.pendingPairs === 'number' ? s.pendingPairs : state.pairs.length - locked;
  const uf = typeof s.unpairedFronts === 'number' ? s.unpairedFronts : unpairedFronts().length;
  const ub = typeof s.unpairedBacks === 'number' ? s.unpairedBacks : unpairedBacks().length;
  const warn = ensureSummaryWarn();
  if (warn){
    const lines = [];
    if (pending && state.pairs.length) lines.push(`${plural(pending, 'pair')} not yet approved — excluded until locked.`);
    if (uf || ub) lines.push(`${plural(uf, 'front')} and ${plural(ub, 'back')} unpaired — left out of this batch.`);
    warn.innerHTML = lines.length ? `<div class="summary-warn"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i><span>${esc(lines.join(' '))}</span></div>` : '';
  }
  const fit = $('sheet-fit-info');
  if (fit) fit.textContent = layoutFitText(perSheet);
  const ls = $('layout-select'); if (ls && ls.value !== String(perSheet)) ls.value = String(perSheet);
  const dl = $('default-layout'); if (dl && state.settings) dl.value = String(state.settings.defaultLayout || perSheet);
}
/* Rebuilds the quantity rows.
   - No pairs at all -> empty state with a link to Pairing.
   - Unapproved pairs -> dashed .is-pending row with a "Review pair" button.
   - Approved pairs -> .qty-stepper (minus / number input / plus), subtotal and
     status badges. qty 0 rows get .is-zero and an "Excluded" badge.
   Example pairs show a "fictional example" note and a mismatch hint. */
function renderQuantities(){
  const el = $('quantity-list'); if (!el) return;
  const tag = $('quantity-count');
  const lockedN = approvedPairs().length, pendingN = state.pairs.filter(p => !p.locked).length;
  if (!state.pairs.length){
    if (tag) tag.textContent = '0 approved cards';
    el.innerHTML = `<div class="empty"><div class="empty-ico"><i class="fa-solid fa-link" aria-hidden="true"></i></div><b>No card pairs yet</b><p>Scan fronts and backs, then pair and approve them before setting copy quantities.</p><button class="btn secondary" type="button" onclick="go('pair')">Open pairing</button></div>`;
    updateSummary(); return;
  }
  if (tag) tag.textContent = `${lockedN} approved` + (pendingN ? ` · ${pendingN} awaiting approval` : '') + ` of ${plural(state.pairs.length, 'pair')}`;
  el.innerHTML = state.pairs.map((pair, idx) => {
    const f = findCard('front', pair.front), b = findCard('back', pair.back);
    if (!f || !b) return '';
    const name = (f.demo && f.label) ? f.label : 'Card pair ' + (idx + 1);
    const mismatch = demoMismatch(f, b);
    const sub = `${cardLabel(f)} ↔ ${cardLabel(b)}` + (f.demo ? ' · fictional example' : '') + (mismatch ? ' · demo names differ' : '');
    const q = qtyOf(pair.id);
    if (!pair.locked){
      return `<div class="qty-row is-pending">
        <div class="qty-card">${cardArt(f)}<div class="qty-meta"><b>${esc(name)}</b><small>${esc(sub)}</small><span class="qty-state pending"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i> Needs approval before copies can be set</span></div></div>
        <button class="btn outline sm" type="button" onclick="go('pair')"><i class="fa-solid fa-arrow-left" aria-hidden="true"></i> Review pair</button>
        <div class="qty-sub"><b>—</b><small>copies</small></div>
      </div>`;
    }
    const stateBadge = q === 0
      ? '<span class="qty-state excluded"><i class="fa-solid fa-ban" aria-hidden="true"></i> Excluded · 0 copies</span>'
      : '<span class="qty-state ok"><i class="fa-solid fa-check" aria-hidden="true"></i> Approved &amp; locked</span>';
    const mismatchBadge = mismatch ? '<span class="qty-state pending" style="margin-left:4px"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i> Demo names differ — check pair</span>' : '';
    return `<div class="qty-row ${q === 0 ? 'is-zero' : ''}">
      <div class="qty-card">${cardArt(f)}<div class="qty-meta"><b>${esc(name)}</b><small>${esc(sub)}</small><div>${stateBadge}${mismatchBadge}</div></div></div>
      <div class="qty-stepper">
        <button type="button" onclick="bumpQty('${pair.id}',-1)" aria-label="Decrease copies for ${esc(name)}" ${q <= 0 ? 'disabled' : ''}><i class="fa-solid fa-minus" aria-hidden="true"></i></button>
        <input id="qty-${pair.id}" type="number" min="0" max="${MAX_COPIES}" step="1" value="${q}" inputmode="numeric" onchange="setQty('${pair.id}', this.value)" aria-label="Number of copies for ${esc(name)}">
        <button type="button" onclick="bumpQty('${pair.id}',1)" aria-label="Increase copies for ${esc(name)}" ${q >= MAX_COPIES ? 'disabled' : ''}><i class="fa-solid fa-plus" aria-hidden="true"></i></button>
      </div>
      <div class="qty-sub"><b>${q}</b><small>copies</small></div>
    </div>`;
  }).join('');
  updateSummary();
}
/* Validate one pair's quantity and send it to the backend.
   - Refuses unlocked pairs.
   - Rounds and clamps to 0..MAX_COPIES; non-numeric input reverts to prev.
   - Going from >0 to 0 requires askConfirm(); cancelling restores the old row.
   - The backend resets job.Printed and returns the new state. */
async function setQty(pairId, value){
  const pair = findPair(pairId); if (!pair) return;
  if (!pair.locked){ toast('Approve & lock the pair before setting copies.', 'warn'); renderQuantities(); return; }
  const prev = qtyOf(pairId);
  // An empty field (cleared box, or letters in a number input) is not "0 copies":
  // revert to the previous quantity instead of popping the exclude confirmation.
  const raw = (value === null || value === undefined) ? '' : String(value).trim();
  let next = raw === '' ? NaN : Math.round(Number(raw));
  if (!Number.isFinite(next)) next = prev;
  next = clamp(next, 0, MAX_COPIES);
  if (next === prev){ renderQuantities(); return; }
  if (next === 0 && prev > 0){
    const f = findCard('front', pair.front), b = findCard('back', pair.back);
    const ok = await askConfirm({
      title: 'Exclude this card from printing?',
      message: `Set copies to 0 for ${pairDisplayName(pair)}${f && b ? ` (${cardLabel(f)} ↔ ${cardLabel(b)})` : ''}? Both the front and the back will be left out of the batch. You can raise the quantity again later.`,
      confirmText: 'Set to 0 copies'
    });
    if (!ok){ renderQuantities(); return; }
  }
  try {
    const r = await bridge.call('qty.set', { pairId, value: next });
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.level || 'success');
  } catch (err){
    toast(err.message || 'The quantity could not be saved.', 'error');
    renderQuantities();
  }
}
/* Minus / plus buttons delegate to setQty so all rules apply. */
function bumpQty(pairId, delta){
  const pair = findPair(pairId); if (!pair || !pair.locked) return;
  setQty(pairId, qtyOf(pairId) + delta);
}
/* Switches the two tabs on the Copies & Print page: 'copies' or 'print'.
   Updates aria-selected, .output-pane.active, the header buttons and the
   stepper (the current step depends on the tab), and renders the active pane. */
function setOutputTab(tab){
  tab = tab === 'print' ? 'print' : 'copies';
  state.outputTab = tab;
  const tc = $('tab-copies'), tp = $('tab-print'), pc = $('pane-copies'), pp = $('pane-print');
  if (!tc || !tp || !pc || !pp) return;
  tc.setAttribute('aria-selected', String(tab === 'copies'));
  tp.setAttribute('aria-selected', String(tab === 'print'));
  pc.classList.toggle('active', tab === 'copies');
  pp.classList.toggle('active', tab === 'print');
  const nextBtn = $('output-next-btn'), expBtn = $('output-export-btn');
  if (nextBtn) nextBtn.hidden = tab !== 'copies';
  if (expBtn) expBtn.hidden = tab !== 'print';
  if (tab === 'copies') renderQuantities();
  else renderPrint();
  renderSteppers();
}
/* "Continue to print": requires at least one approved pair with copies > 0,
   then resets the preview to page 1 / front side and opens the print tab. */
function continueFromQuantities(){
  const locked = approvedPairs();
  if (!locked.length){ toast('Approve at least one pair before continuing.', 'warn'); go('pair'); return; }
  if (approvedTotal() <= 0){
    toast('All approved cards are set to 0 copies — nothing to print. Raise a quantity to continue.', 'warn');
    return;
  }
  state.printPage = 0;
  setOutputTab('print');
}

/* ---------- A4 sheet geometry (millimetres) ----------
   Mirrors PrintPlanner in C# for the text labels and the CSS variables; the
   slots and guides actually rendered come from state.plan. */
const PAPER_MM = { w: 210, h: 297 };
const CARD_MM = { w: 85.6, h: 53.98 };
const PRINT_GAP_MM = 4;
function layoutGeom(layout){
  const n = LAYOUTS.includes(Number(layout)) ? Number(layout) : 10;
  const rows = Math.ceil(n / 2);
  const padX = (PAPER_MM.w - 2 * CARD_MM.w - PRINT_GAP_MM) / 2;
  const padY = (PAPER_MM.h - rows * CARD_MM.h - (rows - 1) * PRINT_GAP_MM) / 2;
  return { n, cols: 2, rows, padX, padY, gx: PRINT_GAP_MM, gy: PRINT_GAP_MM, cw: CARD_MM.w, ch: CARD_MM.h, fits: padX >= 0 && padY >= 0 };
}
/* Geometry for the preview: the backend plan's numbers when available. */
function planGeom(){
  const p = state.plan || {};
  const n = LAYOUTS.includes(p.layout) ? p.layout : (LAYOUTS.includes(state.layout) ? state.layout : 10);
  const fb = layoutGeom(n);
  return {
    n, cols: 2,
    rows: p.rows || fb.rows,
    padX: typeof p.padX === 'number' ? p.padX : fb.padX,
    padY: typeof p.padY === 'number' ? p.padY : fb.padY,
    gx: typeof p.gapX === 'number' ? p.gapX : PRINT_GAP_MM,
    gy: typeof p.gapY === 'number' ? p.gapY : PRINT_GAP_MM,
    cw: typeof p.cardW === 'number' ? p.cardW : CARD_MM.w,
    ch: typeof p.cardH === 'number' ? p.cardH : CARD_MM.h,
    fits: p.fits !== false
  };
}
/* Serialises geometry into the CSS custom properties consumed by .sheet. */
function geomVars(g){
  return `--rows:${g.rows};--padX:${g.padX.toFixed(3)};--padY:${g.padY.toFixed(3)};--gx:${g.gx};--gy:${g.gy};--cw:${g.cw};--ch:${g.ch}`;
}
function fmtMm(v){ return (Math.round(v * 10) / 10).toFixed(1); }
/* Plain-text description of a layout for the "Sheet fit" info row. */
function layoutFitText(layout){
  const g = layoutGeom(layout);
  return `${g.n} pairs per A4 sheet — 2 × ${g.rows} cards at ID-1 85.60 × 53.98 mm (not stretched) · ${g.gx} mm gaps · margins ${fmtMm(g.padX)} mm sides, ${fmtMm(g.padY)} mm top/bottom${g.fits ? ' — fits A4 portrait.' : ' — does not fit A4.'}`;
}
/* Dotted cut guides for the preview, positioned as percentages of the A4
   sheet from the plan's millimetre guide segments. They sit strictly in the
   gaps between cards (the backend never emits a guide on a card edge). */
function guidesHTML(plan){
  if (!plan || plan.cutGuides === false || !Array.isArray(plan.guides) || !plan.guides.length) return '';
  const W = plan.paperW || PAPER_MM.w, H = plan.paperH || PAPER_MM.h;
  let h = '';
  plan.guides.forEach(l => {
    if (Math.abs(l.x1 - l.x2) < 0.001){
      const left = (l.x1 / W * 100).toFixed(4);
      const top = (Math.min(l.y1, l.y2) / H * 100).toFixed(4);
      const bottom = ((H - Math.max(l.y1, l.y2)) / H * 100).toFixed(4);
      h += `<div class="cut-v" style="left:${left}%;top:${top}%;bottom:${bottom}%"></div>`;
    } else {
      const top = (l.y1 / H * 100).toFixed(4);
      const left = (Math.min(l.x1, l.x2) / W * 100).toFixed(4);
      const right = ((W - Math.max(l.x1, l.x2)) / W * 100).toFixed(4);
      h += `<div class="cut-h" style="top:${top}%;left:${left}%;right:${right}%"></div>`;
    }
  });
  return `<div class="cut-guides" aria-hidden="true">${h}</div>`;
}
/* Measurement chips under the A4 preview (#sheet-measure). */
function renderMeasure(g){
  const el = $('sheet-measure'); if (!el) return;
  el.innerHTML = `<span><i class="fa-solid fa-id-card" aria-hidden="true"></i>Card <b>85.6 × 54.0 mm</b></span>`
    + `<span><i class="fa-solid fa-scissors" aria-hidden="true"></i>Gap <b>${g.gx} mm</b></span>`
    + `<span><i class="fa-solid fa-ruler-combined" aria-hidden="true"></i>Margins <b>${fmtMm(g.padX)} / ${fmtMm(g.padY)} mm</b></span>`
    + `<span><i class="fa-solid ${g.fits ? 'fa-check' : 'fa-triangle-exclamation'}" aria-hidden="true"></i><b>${g.fits ? 'Fits A4 portrait' : 'Does not fit A4'}</b></span>`;
}
/* Renders the on-screen A4 preview and everything around it from state.plan:
   - clamps state.printPage to the valid range (at least one page is shown)
   - writes geometry vars + layout onto #a4preview and fills it with the plan
     page for (printPage, printSide): front pages use the slots as planned,
     back pages already arrive mirrored (i ^ 1) from PrintPlanner
   - shows the .sheet-empty overlay when the page has nothing to print
   - updates pager buttons, side toggle, measurement chips, #print-note and the
     export buttons' enabled state */
function renderPrint(){
  const grid = $('a4preview'); if (!grid) return;
  const plan = state.plan || {};
  const g = planGeom();
  const pagesPerSide = plan.pagesPerSide || 0;
  const totalPages = Math.max(1, pagesPerSide);
  state.printPage = clamp(state.printPage, 0, totalPages - 1);
  const pages = Array.isArray(plan.pages) ? plan.pages : [];
  const page = pages.find(p => p.sheetIndex === state.printPage && p.side === state.printSide) || null;
  const slots = page && Array.isArray(page.slots) ? page.slots : [];
  let slotHtml = '';
  for (let i = 0; i < g.n; i++){
    const slot = slots[i];
    slotHtml += slot ? planSlotHTML(slot) : '<div class="print-slot is-empty" aria-hidden="true"></div>';
  }
  const hasAny = !!(page && slots.some(Boolean));
  grid.dataset.layout = String(g.n);
  grid.setAttribute('style', geomVars(g));
  grid.setAttribute('aria-label', `${state.printSide === 'front' ? 'Front' : 'Back'} page ${state.printPage + 1} of ${totalPages} — ${g.n} ID-1 cards per A4 sheet`);
  grid.innerHTML = `<div class="sheet">${hasAny ? guidesHTML(plan) : ''}${slotHtml}</div>` + (!hasAny ? '<div class="sheet-empty"><i class="fa-regular fa-file" aria-hidden="true"></i><b>Nothing to print yet</b><span>Approve pairs and set at least one copy quantity above 0.</span></div>' : '');

  const pageLabel = $('page-label');
  if (pageLabel) pageLabel.textContent = `Page ${state.printPage + 1} of ${totalPages}`;
  const prev = $('page-prev'), next = $('page-next');
  if (prev) prev.disabled = state.printPage === 0;
  if (next) next.disabled = state.printPage >= totalPages - 1;
  const frontBtn = $('front-view-btn'), backBtn = $('back-view-btn');
  if (frontBtn) frontBtn.setAttribute('aria-pressed', String(state.printSide === 'front'));
  if (backBtn) backBtn.setAttribute('aria-pressed', String(state.printSide === 'back'));
  const sideName = state.printSide === 'front' ? 'front' : 'mirrored back';
  renderMeasure(g);

  const copiesN = plan.totalCopies || 0;
  const note = $('print-note');
  if (note){
    const guidesText = plan.cutGuides === false ? 'cut guides turned off' : 'dotted cut guides in the gaps only';
    note.textContent = copiesN
      ? `${plural(copiesN, 'card copy', 'card copies')} on ${plural(pagesPerSide, 'A4 page')} per side (${pagesPerSide * 2} pages total, front + back), duplex on ${plural(pagesPerSide, 'sheet')}. Previewing ${sideName} page ${state.printPage + 1} of ${totalPages} — printed at ID-1 85.6 × 54.0 mm with ${guidesText}.`
      : 'Approve pairs and set quantities to preview the final sheet. Cards print at true ID-1 size — no card borders, only dotted cut guides in the gaps.';
  }
  const exp = $('output-export-btn'); if (exp) exp.disabled = copiesN === 0 || exporting;
  const exp2 = $('export-btn-2'); if (exp2) exp2.disabled = copiesN === 0 || exporting;
}
function setPrintSide(side){ state.printSide = side === 'back' ? 'back' : 'front'; renderPrint(); }
function changePrintPage(delta){
  const pagesPerSide = (state.plan && state.plan.pagesPerSide) || 0;
  const totalPages = Math.max(1, pagesPerSide);
  state.printPage = clamp(state.printPage + delta, 0, totalPages - 1);
  renderPrint();
}

/* ---------- real PDF export ----------
   exportPdf() asks the .NET host to write the PDF. In the desktop app the host
   opens a native Save dialog; cancelling answers CANCELLED and nothing is
   written. On success the backend records the exported path on the job and
   marks it as exported; the UI shows the result bar with Open / Show in
   folder actions (those only ever touch the path recorded on the job). */
let exporting = false;
async function exportPdf(){
  if (exporting) return;
  if (state.scanning){ toast('Stop the running scan before exporting.', 'warn'); return; }
  const locked = approvedPairs();
  if (!locked.length){ toast('Approve at least one pair before exporting.', 'warn'); go('pair'); return; }
  if (!state.plan || !(state.plan.totalCopies > 0)){
    toast('Nothing to export — every approved card is set to 0 copies. Raise a quantity first.', 'warn');
    return;
  }
  exporting = true;
  renderPrint();
  try {
    const r = await bridge.call('print.exportPdf');
    applyState(r.state);
    const ex = r.export || null;
    if (r.result && r.result.message) toast(r.result.message, ex && ex.warnings && ex.warnings.length ? 'info' : 'success');
    renderExportResult(ex);
    state.printPage = 0; state.printSide = 'front';
  } catch (err){
    if (err.code === 'CANCELLED') toast('Export cancelled — nothing was written.', 'info');
    else toast(err.message || 'The PDF could not be exported.', 'error');
  } finally {
    exporting = false;
    renderPrint();
  }
}
/* Result bar under the Print settings: file name, page/sheet/copy counts, the
   written path and Open / Show in folder buttons. Pass null to hide it.
   After an app restart or when reopening a saved job only the recorded export
   path is stored, so a string path renders the compact "exported earlier" bar
   with the same Open / Show actions. */
function renderExportResult(ex){
  const el = $('export-result'); if (!el) return;
  const stored = typeof ex === 'string';
  const path = stored ? ex : (ex && ex.path);
  if (!path){ el.hidden = true; el.innerHTML = ''; el.dataset.path = ''; return; }
  const fileName = stored ? String(path).split(/[\\/]/).pop() : ex.fileName;
  const kb = !stored && ex.bytes ? Math.max(1, Math.round(ex.bytes / 1024)) + ' KB' : '';
  const meta = stored
    ? 'exported earlier'
    : `exported — ${esc(fileName)} · ${ex.pages} page(s) · ${ex.sheets} sheet(s) · ${ex.copies} copies${kb ? ' · ' + kb : ''}`;
  el.hidden = false;
  el.dataset.path = String(path);
  el.innerHTML = `<div class="er-ico"><i class="fa-solid fa-file-pdf" aria-hidden="true"></i></div><div style="flex:1;min-width:0"><b>PDF ${meta}</b><span class="er-path">${esc(path)}</span><div class="er-actions"><button class="btn outline sm" type="button" onclick="openExport()"><i class="fa-solid fa-up-right-from-square" aria-hidden="true"></i> Open PDF</button><button class="btn outline sm" type="button" onclick="revealExport()"><i class="fa-solid fa-folder-open" aria-hidden="true"></i> Show in folder</button></div></div>`;
}
async function openExport(){
  try { await bridge.call('export.open'); }
  catch (err){ toast(err.message || 'The exported PDF could not be opened.', 'warn'); }
}
async function revealExport(){
  try { await bridge.call('export.reveal'); }
  catch (err){ toast(err.message || 'The exported PDF could not be found.', 'warn'); }
}

/* ---------- print/layout preference ----------
   applyLayout() validates the value (10 | 8 | 6 | 4 | 2), sends layout.set to
   the backend (which updates the job AND the default-layout setting, resets
   job.Printed) and re-renders. Used by #layout-select and #default-layout. */
async function applyLayout(value, opts){
  const v = parseInt(value, 10);
  const layout = LAYOUTS.includes(v) ? v : 10;
  if (state.scanning){ toast('Stop the running scan before changing the layout.', 'warn'); syncSettingsUI(); return; }
  try {
    const r = await bridge.call('layout.set', { layout });
    state.printPage = 0;
    applyState(r.state);
    if (opts && opts.toast) toast(`Default layout set to ${layout} pairs per sheet.`, 'success');
  } catch (err){
    toast(err.message || 'The layout could not be changed.', 'error');
    syncSettingsUI();
  }
}
