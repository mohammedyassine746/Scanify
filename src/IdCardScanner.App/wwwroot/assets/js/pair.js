/* ============================================================
   PAIRING WORKSPACE
   ------------------------------------------------------------
   A pair is { id: 'P<n>', front: frontUid, back: backUid, locked, suggested }.
   The backend (JobWorkflow) enforces every rule and returns the new AppState:
     - Every front and every back is in at most ONE pair.
     - Pairing a front that already has a back, or a back that already has a
       front, replaces the old pair(s); removed pair ids lose their quantity.
     - Locked (approved) pairs cannot be dragged, dropped on, reassigned or
       unpaired until unlocked.
     - Only locked pairs count towards copies and printing.
   Three ways to pair (all end in pairCards -> pair.cards):
     1. Drag a back onto a front, or a front onto a back (HTML5 drag events).
     2. Tap/click (or Enter/Space on the focused card): pick a back, then a front.
     3. Dropdowns in the Pair review rows (changePairSide -> pair.changeSide).
   Derived views: unpairedFronts() / unpairedBacks() drive hints and warnings;
   approvedPairs() / allLocked() live in app.js. Every mutation re-renders from
   the returned state, so job.Printed (step 5) resets whenever C# resets it.
   ============================================================ */
/* dragData mirrors the dataTransfer payload ({ uid, side }) because
   dataTransfer.getData() is not readable during dragover in most browsers. */
let dragData = null;

/* Lookup helpers. uids are unique across both sides (F<n> vs B<n>). */
function findPair(id){ return state.pairs.find(p => p.id === id) || null; }
function pairIndex(id){ return state.pairs.findIndex(p => p.id === id); }
function pairOfCard(uid){ return state.pairs.find(p => p.front === uid || p.back === uid) || null; }
function unpairedFronts(){ const used = new Set(state.pairs.map(p => p.front)); return state.fronts.filter(c => !used.has(c.uid)); }
function unpairedBacks(){ const used = new Set(state.pairs.map(p => p.back)); return state.backs.filter(c => !used.has(c.uid)); }
/* Human-readable pair label used in toasts and confirm messages. Example pairs
   show the fictional person's name; everything else is "Card pair <n>". */
function pairDisplayName(pair){
  const f = pair ? findCard('front', pair.front) : null;
  if (f && f.demo && f.label) return f.label;
  return 'Card pair ' + (pair ? pairIndex(pair.id) + 1 : '');
}
/* True when both cards are fictional example cards showing different people.
   This is only a visual hint for the demo fixture — no OCR or name matching. */
function demoMismatch(f, b){ return !!(f && b && f.demo && b.demo && f.label !== b.label); }

/* ---------- pair / replace / unpair ---------- */
/* Put frontUid and backUid together through the backend. The backend rejects
   cards in locked pairs, removes any previous pair holding either card, adds
   a new unlocked pair with quantity 1 and resets job.Printed. */
async function pairCards(frontUid, backUid){
  const f = findCard('front', frontUid), b = findCard('back', backUid);
  if (!f || !b) return false;
  try {
    const r = await bridge.call('pair.cards', { frontUid, backUid });
    applyState(r.state);
    const p = pairOfCard(frontUid);
    if (p){ state.selectedPair = p.id; state.selectedBack = null; }
    if (r.result && r.result.message) toast(r.result.message, r.result.level || (r.result.ok ? 'success' : 'warn'));
    renderPairs(); updateSummary(); renderSteppers(); updateNavBadges();
    return !!(r.result && r.result.ok);
  } catch (err){
    toast(err.message || 'The cards could not be paired.', 'error');
    return false;
  }
}
/* Shared refresh after a single-pair backend mutation. */
async function runPairAction(method, params){
  if (state.scanning){ toast('Stop the running scan before editing pairs.', 'warn'); return null; }
  try {
    const r = await bridge.call(method, params);
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.level || (r.result.ok ? 'success' : 'warn'));
    return r.result;
  } catch (err){
    toast(err.message || 'That change could not be saved.', 'error');
    return null;
  }
}
/* Split a pair (the backend refuses while it is locked). */
function unpair(pairId){
  state.selectedPair = pairId; state.selectedBack = null;
  return runPairAction('pair.unpair', { pairId });
}
/* Approve and lock one pair; locking is what makes it count for copies/printing. */
function approvePair(pairId){
  state.selectedPair = pairId; state.selectedBack = null;
  return runPairAction('pair.approve', { pairId });
}
/* Unlock an approved pair so it can be edited; it leaves copies/printing until
   it is approved again. */
function unlockPair(pairId){
  state.selectedPair = pairId; state.selectedBack = null;
  return runPairAction('pair.unlock', { pairId });
}
/* Select a pair for the preview panel (also clears any pending back pick). */
function previewPair(pairId){
  if (!findPair(pairId)) return;
  state.selectedPair = pairId; state.selectedBack = null;
  renderPairs();
}
function cancelBackSelection(){ state.selectedBack = null; renderPairs(); }

/* ---------- tap / keyboard fallback ----------
   Pair cards are role="button" tabindex="0" elements; onCardKey handles Enter
   and Space so the whole flow works without drag and drop. handleCardTap:
     locked card clicked      -> select its pair + info toast (no change)
     back clicked             -> toggle selectedBack (select / deselect)
     front clicked, back held -> pairCards(front, selectedBack)
     front clicked, no back   -> preview its pair, or prompt to pick a back */
function onCardClick(e, side, uid){
  if (e){ e.preventDefault(); }
  handleCardTap(side, uid);
}
function onCardKey(e, side, uid){
  if (e.key === 'Enter' || e.key === ' '){ e.preventDefault(); e.stopPropagation(); handleCardTap(side, uid); }
}
function handleCardTap(side, uid){
  const card = findCard(side, uid); if (!card) return;
  const pair = pairOfCard(uid);
  if (pair && pair.locked){
    state.selectedPair = pair.id; state.selectedBack = null; renderPairs();
    toast('This pair is locked. Unlock it before changing the pairing.', 'info');
    return;
  }
  if (side === 'back'){
    if (state.selectedBack === uid){
      state.selectedBack = null;
      state.selectedPair = pair ? pair.id : state.selectedPair;
      renderPairs();
    } else {
      state.selectedBack = uid;
      state.selectedPair = pair ? pair.id : null;
      renderPairs();
      toast(`${cardLabel(card)} selected. Now choose the matching front card — click a front, or drag the back onto it.`, 'info');
    }
    return;
  }
  if (state.selectedBack){
    pairCards(uid, state.selectedBack);
    return;
  }
  if (pair){ previewPair(pair.id); }
  else {
    state.selectedPair = null; renderPairs();
    toast('Select a back first, then choose the front it belongs to.', 'info');
  }
}

/* ---------- drag a back onto a front (and front onto back) ----------
   dragstart stores { uid, side } in dragData + dataTransfer and marks the item
   .is-dragging. dragover only calls preventDefault() (which allows the drop)
   when the dragged card is the opposite side and neither card is locked, and
   highlights the hovered card with .is-drop. dropCardOn maps the pair to
   pairCards(front, back) regardless of which side was dragged. */
function clearDropHighlights(){ $$('.pair-item.is-drop').forEach(el => el.classList.remove('is-drop')); }
function readDrag(e){ try { return JSON.parse((e.dataTransfer && e.dataTransfer.getData('text/plain')) || '{}'); } catch(err){ return {}; } }
function startCardDrag(e, side, uid){
  const pair = pairOfCard(uid);
  if (pair && pair.locked){ e.preventDefault(); return; }
  const item = e.currentTarget;
  dragData = { uid, side };
  try { e.dataTransfer.setData('text/plain', JSON.stringify(dragData)); e.dataTransfer.effectAllowed = 'move'; } catch(err){}
  setTimeout(() => { if (item) item.classList.add('is-dragging'); }, 0);
}
function endCardDrag(e){
  if (e && e.currentTarget) e.currentTarget.classList.remove('is-dragging');
  dragData = null; clearDropHighlights();
}
function allowCardDrop(e, side, uid){
  const data = dragData || readDrag(e);
  if (!data || !data.uid || data.side === side) return;
  if (!findCard(side, uid)) return;
  const tp = pairOfCard(uid), sp = pairOfCard(data.uid);
  if ((tp && tp.locked) || (sp && sp.locked)) return;
  e.preventDefault();
  if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
  e.currentTarget.classList.add('is-drop');
}
function leaveCardDrop(e){ e.currentTarget.classList.remove('is-drop'); }
function dropCardOn(e, side, uid){
  e.preventDefault(); e.stopPropagation();
  e.currentTarget.classList.remove('is-drop');
  const data = dragData || readDrag(e);
  dragData = null; clearDropHighlights();
  if (!data || !data.uid || data.side === side) return;
  if (side === 'front' && data.side === 'back') pairCards(uid, data.uid);
  else if (side === 'back' && data.side === 'front') pairCards(data.uid, uid);
  else toast('Pair a back with a front.', 'warn');
}

/* ---------- dropdown fallback ---------- */
/* Options for a review-row dropdown: the pair's current card plus every card
   on that side that is not already paired elsewhere. */
function pairSelectOptions(pair, side){
  const list = side === 'front' ? state.fronts : state.backs;
  const currentUid = side === 'front' ? pair.front : pair.back;
  const pairedElsewhere = new Set(state.pairs.filter(p => p.id !== pair.id).map(p => side === 'front' ? p.front : p.back));
  return list.filter(c => c.uid === currentUid || !pairedElsewhere.has(c.uid)).map(c =>
    `<option value="${c.uid}"${c.uid === currentUid ? ' selected' : ''}>${esc(cardLabel(c))}${c.demo && c.label ? ' · ' + esc(c.label) : ''}</option>`
  ).join('');
}
/* Dropdown reassignment: swap the front or back of an unlocked pair through
   the backend (pair.changeSide). The backend keeps the pair id and quantity,
   marks it as no longer "suggested", and rejects cards paired elsewhere. */
async function changePairSide(pairId, side, uid){
  const pair = findPair(pairId); if (!pair) return;
  if (pair.locked){ toast('Unlock the pair before changing it.', 'warn'); renderPairs(); return; }
  state.selectedPair = pairId; state.selectedBack = null;
  const r = await runPairAction('pair.changeSide', { pairId, side, uid: uid || '' });
  if (r && r.ok === false) renderPairs();
}

/* ---------- approve all ----------
   Guard rails: both sides scanned, counts equal, at least one pair. If cards
   are still unpaired the user confirms they are left out (the backend answers
   NEEDS_CONFIRM until allowUnpaired is true). On success every pair is locked
   and the user is sent to Copies & Print. */
async function approveAll(){
  if (state.scanning){ toast('Stop the running scan before approving pairs.', 'warn'); return; }
  if (!state.fronts.length || !state.backs.length){ toast('Scan both the fronts and the backs first.', 'warn'); return; }
  if (state.fronts.length !== state.backs.length){ toast('Front and back counts must match before approving all. Rescan one side to match.', 'error'); return; }
  if (!state.pairs.length){ toast('Pair at least one back with a front first.', 'warn'); return; }
  const uf = unpairedFronts().length, ub = unpairedBacks().length;
  let allowUnpaired = false;
  if (uf || ub){
    const ok = await askConfirm({
      title: 'Approve with unpaired cards?',
      message: `${plural(uf, 'front')} and ${plural(ub, 'back')} are still unpaired and will be left out of copies and printing. You can come back and pair them later.`,
      confirmText: 'Approve paired only', danger: false
    });
    if (!ok) return;
    allowUnpaired = true;
  }
  try {
    let r = await bridge.call('pair.approveAll', { allowUnpaired });
    if (!r.result.ok && r.result.code === 'NEEDS_CONFIRM' && !allowUnpaired){
      const ok = await askConfirm({ title: 'Approve with unpaired cards?', message: r.result.message, confirmText: 'Approve paired only', danger: false });
      if (!ok) return;
      r = await bridge.call('pair.approveAll', { allowUnpaired: true });
    }
    applyState(r.state);
    if (r.result && r.result.message) toast(r.result.message, r.result.ok ? (r.result.level || 'success') : (r.result.level || 'warn'));
    if (r.result && r.result.ok){
      state.selectedBack = null;
      renderPairs();
      go('output');
    }
  } catch (err){ toast(err.message || 'The pairs could not be approved.', 'error'); }
}

/* ---------- pair workspace renderers ----------
   renderPairs() is the single entry point for redrawing the page:
     1. selection sanity checks
     2. #front-list / #back-list (pairItemHTML per card, or emptyCol)
     3. #pair-hint contextual guidance (changes with the workflow state)
     4. renderPairReview()   rows in #pair-review
     5. renderPairPreview()  right-hand preview + actions + progress
     6. updatePairStatus()   header tag + Approve all button state
     7. nav badges + stepper */
function emptyCol(side){
  if (side === 'front') return `<div class="empty" style="grid-column:1/-1"><div class="empty-ico"><i class="fa-regular fa-id-card" aria-hidden="true"></i></div><b>No front scans</b><p>Scan the fronts first to start pairing.</p></div>`;
  return `<div class="empty" style="grid-column:1/-1"><div class="empty-ico"><i class="fa-solid fa-rotate" aria-hidden="true"></i></div><b>No back scans</b><p>Flip the cards in place and scan the backs.</p></div>`;
}
/* One draggable card in the Front/Back columns. Class list drives the CSS
   states: is-locked, is-selected (selected pair card or picked back),
   is-target (valid front while a back is picked), is-unpaired. */
function pairItemHTML(card){
  const pair = pairOfCard(card.uid);
  const locked = !!(pair && pair.locked);
  const selected = pair ? (state.selectedPair === pair.id) : false;
  const isBackSelected = card.side === 'back' && state.selectedBack === card.uid;
  const target = card.side === 'front' && !!state.selectedBack && !locked;
  const cls = ['pair-item'];
  if (locked) cls.push('is-locked');
  if (selected || isBackSelected) cls.push('is-selected');
  if (target) cls.push('is-target');
  if (!pair) cls.push('is-unpaired');
  let pill;
  if (locked) pill = '<span class="slot-pill locked"><i class="fa-solid fa-lock" aria-hidden="true"></i> Locked</span>';
  else if (pair) pill = '<span class="slot-pill paired"><i class="fa-solid fa-link" aria-hidden="true"></i> Paired</span>';
  else pill = '<span class="slot-pill"><i class="fa-regular fa-circle" aria-hidden="true"></i> Unpaired</span>';
  let pickLabel, pickIcon;
  if (locked){ pickLabel = 'Pair locked · preview'; pickIcon = 'fa-eye'; }
  else if (isBackSelected){ pickLabel = 'Selected — now pick a front'; pickIcon = 'fa-check'; }
  else if (card.side === 'back'){ pickLabel = 'Select back to pair'; pickIcon = 'fa-hand-pointer'; }
  else if (state.selectedBack){ pickLabel = 'Pair with selected back'; pickIcon = 'fa-link'; }
  else if (pair){ pickLabel = 'Preview pair'; pickIcon = 'fa-eye'; }
  else { pickLabel = 'Select a back first'; pickIcon = 'fa-eye'; }
  const flag = card.uncertain ? ' <i class="fa-solid fa-triangle-exclamation" style="color:var(--y-ink);font-size:8px" title="Check crop" aria-label="Flagged: check crop"></i>' : '';
  const aria = `${cardLabel(card)}, ${cardName(card)}${locked ? ', locked pair' : (pair ? ', paired' : ', unpaired')}`;
  return `<div class="${cls.join(' ')}" data-side="${card.side}" data-uid="${card.uid}" draggable="${locked ? 'false' : 'true'}"
    onclick="onCardClick(event,'${card.side}','${card.uid}')" onkeydown="onCardKey(event,'${card.side}','${card.uid}')"
    ondragstart="startCardDrag(event,'${card.side}','${card.uid}')" ondragend="endCardDrag(event)"
    ondragover="allowCardDrop(event,'${card.side}','${card.uid}')" ondragleave="leaveCardDrop(event)"
    ondrop="dropCardOn(event,'${card.side}','${card.uid}')" role="button" tabindex="0" aria-label="${esc(aria)}" aria-pressed="${isBackSelected ? 'true' : 'false'}">
    <div class="pair-top"><span class="side-label">${card.side === 'front' ? 'Front' : 'Back'} · ${pad2(card.num)}${flag}</span>${pill}</div>
    ${cardArt(card)}
    <div class="pair-meta"><b>${esc(cardName(card))}</b><small>${esc(cardSub(card))}</small></div>
    <div class="pair-pick" aria-hidden="true"><span>${esc(pickLabel)}</span><i class="fa-solid ${pickIcon}" aria-hidden="true"></i></div>
  </div>`;
}
/* Pair review rows: front crop, link icon, back crop, status tags (Approved &
   locked / Suggested · review / Paired · awaiting approval, Example, Demo
   names differ), action buttons and two reassignment dropdowns. The "Demo
   names differ" hint is a fictional-fixture aid only (no OCR or real name
   matching). Buttons stop propagation so they do not also select the row. */
function renderPairReview(){
  const el = $('pair-review'); if (!el) return;
  const mc = $('match-count');
  if (mc) mc.textContent = state.pairs.length ? `${plural(state.pairs.length, 'pair')} · ${approvedPairs().length} locked` : '0 pairs';
  if (!state.pairs.length){
    el.innerHTML = `<div class="empty"><div class="empty-ico"><i class="fa-solid fa-link" aria-hidden="true"></i></div><b>No complete pairs yet</b><p>${state.fronts.length && !state.backs.length ? 'Scan the backs to get position-based pair suggestions.' : 'Drag a back onto a front — or select a back, then a front — to create the first pair.'}</p>${!state.fronts.length ? '<button class="btn secondary sm" type="button" onclick="go(\'scan\')">Go to Scan</button>' : ''}</div>`;
    return;
  }
  el.innerHTML = state.pairs.map((pair, idx) => {
    const f = findCard('front', pair.front), b = findCard('back', pair.back);
    if (!f || !b) return '';
    const mismatch = demoMismatch(f, b);
    const selected = state.selectedPair === pair.id && !state.selectedBack;
    const rowCls = ['review-row'];
    if (pair.locked) rowCls.push('is-locked');
    if (selected) rowCls.push('is-selected');
    const statusTag = pair.locked
      ? '<span class="tag"><i class="fa-solid fa-lock" aria-hidden="true"></i> Approved &amp; locked</span>'
      : (pair.suggested ? '<span class="tag warn"><i class="fa-solid fa-wand-magic-sparkles" aria-hidden="true"></i> Suggested · review</span>' : '<span class="tag info"><i class="fa-solid fa-link" aria-hidden="true"></i> Paired · awaiting approval</span>');
    const demoTag = (f.demo || b.demo) ? '<span class="tag neutral"><i class="fa-solid fa-flask" aria-hidden="true"></i> Example</span>' : '';
    const mismatchTag = mismatch ? '<span class="tag danger"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i> Demo names differ</span>' : '';
    const controls = pair.locked
      ? `<button class="btn outline sm" type="button" onclick="event.stopPropagation(); unlockPair('${pair.id}')"><i class="fa-solid fa-lock-open" aria-hidden="true"></i> Unlock</button>`
      : `<button class="btn green sm" type="button" onclick="event.stopPropagation(); approvePair('${pair.id}')"><i class="fa-solid fa-lock" aria-hidden="true"></i> Approve &amp; lock</button><button class="btn outline sm" type="button" onclick="event.stopPropagation(); unpair('${pair.id}')"><i class="fa-solid fa-link-slash" aria-hidden="true"></i> Unpair</button>`;
    return `<div class="${rowCls.join(' ')}" onclick="previewPair('${pair.id}')">
      <div class="review-main">
        <div class="review-card">${cardArt(f)}<div class="rv-meta"><span class="review-side-tag">Front</span><b>${esc(cardName(f))}</b><small>${cardLabel(f)}${f.uncertain ? ' · check crop' : ''}</small></div></div>
        <div class="review-link" aria-hidden="true"><i class="fa-solid fa-right-left"></i></div>
        <div class="review-card">${cardArt(b)}<div class="rv-meta"><span class="review-side-tag">Back</span><b>${esc(cardName(b))}</b><small>${cardLabel(b)}${b.uncertain ? ' · check crop' : ''}</small></div></div>
      </div>
      <div class="review-controls">
        <span class="tag neutral"><i class="fa-solid fa-hashtag" aria-hidden="true"></i> Pair ${idx + 1}</span>
        ${statusTag}${demoTag}${mismatchTag}${controls}
      </div>
      <div class="review-selects">
        <div class="rv-select"><label for="rv-front-${pair.id}">Front card</label><select class="field sm" id="rv-front-${pair.id}" onchange="changePairSide('${pair.id}','front',this.value)" onclick="event.stopPropagation()" ${pair.locked ? 'disabled' : ''}>${pairSelectOptions(pair, 'front')}</select></div>
        <div class="rv-select"><label for="rv-back-${pair.id}">Back card</label><select class="field sm" id="rv-back-${pair.id}" onchange="changePairSide('${pair.id}','back',this.value)" onclick="event.stopPropagation()" ${pair.locked ? 'disabled' : ''}>${pairSelectOptions(pair, 'back')}</select></div>
      </div>
    </div>`;
  }).join('');
}
/* Progress bar + breakdown tags under the preview: locked/total pairs,
   count mismatch, unpaired fronts/backs, or "Every pair locked". */
function renderPairProgress(){
  const el = $('pair-progress'); if (!el) return;
  const total = state.pairs.length, locked = approvedPairs().length;
  const uf = unpairedFronts().length, ub = unpairedBacks().length;
  const pct = total ? Math.round(locked / total * 100) : 0;
  let breakdown = '';
  if (state.backs.length && state.fronts.length !== state.backs.length) breakdown += '<span class="tag danger"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i> Count mismatch</span>';
  if (uf) breakdown += `<span class="tag warn"><i class="fa-regular fa-id-card" aria-hidden="true"></i> ${uf} front${uf === 1 ? '' : 's'} unpaired</span>`;
  if (ub) breakdown += `<span class="tag warn"><i class="fa-solid fa-rotate" aria-hidden="true"></i> ${ub} back${ub === 1 ? '' : 's'} unpaired</span>`;
  if (total && locked === total && !uf && !ub) breakdown += '<span class="tag"><i class="fa-solid fa-check" aria-hidden="true"></i> Every pair locked</span>';
  el.innerHTML = `<div class="pv-progress-row"><span>Pairs approved &amp; locked</span><b>${locked} of ${total}</b></div><div class="pv-bar" role="progressbar" aria-valuemin="0" aria-valuemax="${total || 1}" aria-valuenow="${locked}" aria-label="Pairs approved"><span style="width:${pct}%"></span></div>${breakdown ? `<div class="pv-breakdown">${breakdown}</div>` : ''}`;
}
/* Right-hand preview panel. Three states:
     nothing selected        -> empty placeholder
     only a back is selected -> show that back + instructions to pick a front
     a pair is selected      -> front crop, link line, back crop, a note and
                                action buttons (approve/unpair or unlock). */
function renderPairPreview(){
  const wrap = $('pair-preview'), statusEl = $('preview-status'), actions = $('preview-actions');
  if (!wrap) return;
  const pair = state.selectedPair ? findPair(state.selectedPair) : null;
  const selBack = state.selectedBack ? findCard('back', state.selectedBack) : null;
  if (!pair && !selBack){
    if (statusEl){ statusEl.textContent = 'No pair'; statusEl.className = 'tag neutral'; }
    wrap.innerHTML = '<div class="empty small pv-empty"><div class="empty-ico"><i class="fa-regular fa-eye" aria-hidden="true"></i></div><b>Nothing selected</b><p>Select a back, tap a pair, or pick a row in Pair review to preview it here.</p></div>';
    if (actions) actions.innerHTML = '';
    renderPairProgress(); return;
  }
  if (selBack){
    if (statusEl){ statusEl.textContent = 'Back selected'; statusEl.className = 'tag info'; }
    wrap.innerHTML = `<div class="pv-pair"><div class="pv-card pv-back"><div class="pv-head"><span>Selected back</span><b>${esc(cardLabel(selBack))}</b></div>${cardArt(selBack)}</div><div class="pv-link"><i class="fa-solid fa-arrow-down" aria-hidden="true"></i> Choose a front to pair <i class="fa-solid fa-arrow-down" aria-hidden="true"></i></div></div><div class="pv-note info"><i class="fa-solid fa-hand-pointer" aria-hidden="true"></i><span>Select an unlocked front card in the grid — or drag this back onto a front. If that front already has a back, the old pair is replaced.</span></div>`;
    if (actions) actions.innerHTML = '<button class="btn outline sm" type="button" onclick="cancelBackSelection()"><i class="fa-solid fa-xmark" aria-hidden="true"></i> Cancel selection</button>';
    renderPairProgress(); return;
  }
  const f = findCard('front', pair.front), b = findCard('back', pair.back);
  if (!f || !b){ state.selectedPair = null; renderPairPreview(); return; }
  const mismatch = demoMismatch(f, b);
  if (statusEl){
    statusEl.textContent = pair.locked ? 'Approved · locked' : (pair.suggested ? 'Suggested · unlocked' : 'Paired · unlocked');
    statusEl.className = 'tag ' + (pair.locked ? '' : (pair.suggested ? 'warn' : 'info'));
  }
  const idx = pairIndex(pair.id);
  let note;
  if (f.demo || b.demo){
    if (mismatch) note = '<div class="pv-note warn"><i class="fa-solid fa-triangle-exclamation" aria-hidden="true"></i><span><b>Demo hint:</b> these two fictional example cards show different people. Re-pair this back with its matching front before approving.</span></div>';
    else note = '<div class="pv-note ok"><i class="fa-solid fa-circle-check" aria-hidden="true"></i><span><b>Demo hint:</b> name and accent colour match. In the desktop app this is always your own visual check — no OCR, name or face matching is used.</span></div>';
  } else {
    note = '<div class="pv-note info"><i class="fa-solid fa-eye" aria-hidden="true"></i><span>Visually check that this back belongs to this front. Pairing uses bed position only — <b>no OCR, name or face matching</b> is used.</span></div>';
  }
  wrap.innerHTML = `<div class="pv-pair">
      <div class="pv-card pv-front"><div class="pv-head"><span>Front · ${esc(cardLabel(f))}</span><b>${esc(cardName(f))}</b></div>${cardArt(f)}</div>
      <div class="pv-link"><i class="fa-solid fa-right-left" aria-hidden="true"></i> Pair ${idx + 1}${pair.locked ? ' · locked' : ''} <i class="fa-solid fa-right-left" aria-hidden="true"></i></div>
      <div class="pv-card pv-back"><div class="pv-head"><span>Back · ${esc(cardLabel(b))}</span><b>${esc(cardName(b))}</b></div>${cardArt(b)}</div>
    </div>${note}`;
  if (actions){
    actions.innerHTML = pair.locked
      ? `<button class="btn outline sm" type="button" onclick="unlockPair('${pair.id}')"><i class="fa-solid fa-lock-open" aria-hidden="true"></i> Unlock to edit</button>`
      : `<button class="btn green sm" type="button" onclick="approvePair('${pair.id}')"><i class="fa-solid fa-lock" aria-hidden="true"></i> Approve &amp; lock</button><button class="btn outline sm" type="button" onclick="unpair('${pair.id}')"><i class="fa-solid fa-link-slash" aria-hidden="true"></i> Unpair</button>`;
  }
  renderPairProgress();
}
/* Header status tag in the Pairing workspace card and the enabled/label state
   of #approve-all-btn. Approve all is enabled only when fronts and backs exist
   in equal numbers and at least one pair exists. */
function updatePairStatus(){
  const tag = $('pair-status'); if (!tag) return;
  const f = state.fronts.length, b = state.backs.length, locked = allLocked();
  const u = unpairedFronts().length + unpairedBacks().length;
  if (!f && !b){ tag.textContent = 'Awaiting scans'; tag.className = 'tag neutral'; }
  else if (f && !b){ tag.textContent = 'Backs not scanned'; tag.className = 'tag warn'; }
  else if (f !== b){ tag.textContent = 'Count mismatch'; tag.className = 'tag danger'; }
  else if (locked && !u){ tag.textContent = 'Approved'; tag.className = 'tag'; }
  else if (locked && u){ tag.textContent = 'Some cards unpaired'; tag.className = 'tag warn'; }
  else { const open = state.pairs.filter(p => !p.locked).length; tag.textContent = open ? open + ' awaiting approval' : 'No pairs yet'; tag.className = 'tag warn'; }
  const btn = $('approve-all-btn');
  if (btn){
    btn.disabled = !(f > 0 && b > 0 && f === b && state.pairs.length > 0);
    btn.innerHTML = (locked && !u)
      ? '<i class="fa-solid fa-check-double" aria-hidden="true"></i> All approved — continue to copies'
      : '<i class="fa-solid fa-check" aria-hidden="true"></i> Approve all &amp; continue';
  }
}
function renderPairs(){
  // The backend already cleans pairs; here we only keep UI selections valid.
  if (state.selectedPair && !findPair(state.selectedPair)) state.selectedPair = null;
  if (state.selectedBack && !findCard('back', state.selectedBack)) state.selectedBack = null;
  if (!state.selectedPair && !state.selectedBack && state.pairs.length) state.selectedPair = state.pairs[0].id;

  const frontEl = $('front-list'), backEl = $('back-list'); if (!frontEl || !backEl) return;
  const fc = $('front-count'), bc = $('back-count');
  if (fc) fc.textContent = plural(state.fronts.length, 'front scan');
  if (bc) bc.textContent = plural(state.backs.length, 'back scan');

  frontEl.innerHTML = state.fronts.length ? state.fronts.map(pairItemHTML).join('') : emptyCol('front');
  backEl.innerHTML = state.backs.length ? state.backs.map(pairItemHTML).join('') : emptyCol('back');

  const hint = $('pair-hint'), hintRow = $('hint-row');
  if (hint){
    let cls = '', html = '';
    const uf = unpairedFronts().length, ub = unpairedBacks().length;
    if (!state.fronts.length && !state.backs.length){
      html = '<b>Nothing to pair yet.</b> Scan fronts and backs on the Scan page, or load the fictional example to try the pairing workflow.';
    } else if (!state.backs.length){
      html = '<b>Fronts are captured.</b> Flip the cards in place without rearranging them and scan the backs on the Scan page.';
    } else if (state.fronts.length !== state.backs.length){
      cls = 'warn';
      html = `<b>Count mismatch — ${state.fronts.length} fronts vs ${state.backs.length} backs.</b> Suggestions cover only the first ${Math.min(state.fronts.length, state.backs.length)} cards. Rescan one side with a matching count before approving all.`;
    } else if (state.selectedBack){
      const b = findCard('back', state.selectedBack);
      html = `<b>${esc(cardLabel(b))} selected${b && b.demo && b.label ? ' (' + esc(b.label) + ')' : ''}.</b> Now choose the matching front card — click a front, or drag the back onto it. Click the back again to cancel.`;
    } else if (uf || ub){
      html = `<b>${plural(uf, 'front')} and ${plural(ub, 'back')} are unpaired.</b> Drag a back onto a front — or select a back, then a front — to pair them. Unpaired cards are left out of printing.`;
    } else if (state.isDemo){
      html = '<b>Example loaded — fictional cards.</b> Suggested pairs use bed position only. Drag each back onto the front with the same name and accent colour, or pick a back then a front.';
    } else if (state.pairs.length && state.pairs.every(p => p.suggested)){
      html = '<b>Suggested pairs by bed position.</b> Drag a back onto a different front to re-pair, select a back then a front, or use the dropdowns in Pair review. Approve each pair to lock it.';
    } else {
      html = '<b>Pairing updated.</b> Drag a back onto any front to replace a pair, or use the dropdowns below. Approve a pair to lock it; unlock it before changing it again.';
    }
    hint.innerHTML = html;
    if (hintRow) hintRow.className = 'hint-row' + (cls ? ' ' + cls : '');
  }

  renderPairReview();
  renderPairPreview();
  updatePairStatus();
  updateNavBadges();
  renderSteppers();
}

/* ---------- fictional example (always labelled) ----------
   demo.load asks the backend for the DEMO-4CARD fixture: four fictional people
   drawn into real PNG crops; the backs are intentionally shuffled so the
   suggested pairs are wrong and must be re-paired by matching name and accent
   colour. The backend persists it like any other job (tagged "Example"). */
async function loadDemoCards(){
  if (state.scanning){ toast('Stop the running scan before loading the example.', 'warn'); return; }
  try {
    state.selectedPair = null; state.selectedBack = null; state.printPage = 0; state.printSide = 'front';
    const r = await bridge.call('demo.load');
    applyState(r.state);
    setScanMessage('Four fictional example cards loaded. The backs are intentionally shuffled — drag each back onto its matching front (match name and accent colour), then approve each pair.', false);
    showResult(r.result);
    renderAll();
    go('pair');
  } catch (err){ toast(err.message || 'The example could not be loaded.', 'error'); }
}
