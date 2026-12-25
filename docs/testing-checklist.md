# Testing checklist

## 1. Automated unit / integration tests (xUnit)

Run from the `project` folder:

```powershell
dotnet test IdCardScanner.sln -c Debug
```

Last result in the build environment: **118 passed, 0 failed** (~40 s).

| Test file | What it locks down |
| --- | --- |
| `JobWorkflowTests.cs` | Random `ID-XXXXXX` IDs and safe defaults; count clamp 1–20 and mode; pair creation/replacement rules; locked pairs immutable to pair/unpair; approve/unlock toggles and quantity seeding; Approve-all count mismatch, unpaired confirmation, then lock; quantity requires a locked pair, clamps/rounds, resets `printed`; dropdown reassignment and unpair on empty uid; rotation normalises to quarter turns, unlocks, clears `uncertain`; card deletion removes its pair, relabels and resets `printed`; **every print-affecting mutation resets `printed`**; allowed layouts only; `CleanPairs` removes orphans/duplicates/stray quantities; summary counts and progress flags; relabel; display names use labels only when present |
| `PrintPlannerTests.cs` | Geometry for 10/8/6/4/2 layouts (`padX = 17.4 mm`, `padY = 5.55/34.54/63.53/92.52/121.51 mm`, 4 mm gaps, A4, ID-1); unsupported layout falls back to 10; row-major 2-column slot origins; `MirrorSlot = i ^ 1`; cut guides one per gap (vertical in column gap, horizontal per row gap) and never touching a card; empty plan without approved copies; expansion order, zero and unlocked exclusion; back pages mirror fronts with the back card; last sheet keeps trailing slots empty (`null`); guides omitted when disabled; metadata copied into slots; fit text |
| `PairingServiceTests.cs` | Nearest-position pairing; distant cards left unpaired and no reuse; uncertain suggestions beyond confidence threshold; scan-order fallback without positions; only unpaired cards considered; unlocked suggestions with default quantity; existing/locked pairs never touched; **positions only — labels/demo names ignored** |
| `JsonAndSettingsTests.cs` | camelCase JSON with nulls omitted for state, result and progress; safe defaults; partial settings patch validated, persisted and reloaded; corrupt stored JSON falls back to defaults |
| `PersistenceAndDemoTests.cs` | SQLite upsert/get/list/delete; settings round-trip; `DEMO-4CARD` creates four fictional cards with real files and shuffled backs; wrong suggested pairs need manual repair; PDFsharp export writes A4 pages with one front+back page per sheet; multi-sheet order and blank last-sheet slots; no-guide export still writes pages; missing image produces a warning and other slots still export; nothing-to-export throws; `ResolveInsideJob` only allows paths inside the job folder; unsafe job IDs rejected |
| `DetectorTests.cs` | Synthetic scanner identifies itself and reports capabilities; OpenCV detects four cards on a four-card synthetic bed and crops upright ID-1 images; empty bed returns no cards; 600 DPI finds cards and crops at double resolution; missing file throws; target pixel size is ID-1 at 300/600 DPI; detector constants match ID-1 |
| `JobServiceTests.cs` | End-to-end service rules: fresh service state; unavailable scanner reported and `scan.start` rejected; discovery failure reported; synthetic source labelled; demo persists with real files; pairing + approve-all confirmation; count mismatch blocks; delete card removes crop and thumb files and cleans pairs; rotate unlocks and rejects invalid angles; quantities/layout drive the plan and update default layout; export writes a real file, marks printed, mutation resets it; export guards (no approved pairs / all zero); cut-guides setting respected; save/open/delete/restart recovery and detached current job; clear removes library and folders but keeps the open job; synthetic scan loop repeats passes, stops on empty bed, suggests pairs by position; repeated-scanning off = exactly one pass; single-card scan then empty bed removes the empty bed file; backs require fronts; manual stop keeps completed passes and never hangs; manual stop during first pass captures nothing and busy start is rejected; rescan backs then fronts replaces captures/pairs/quantities; no suggestions leaves cards unpaired; settings changes during a scan do not corrupt the job and ambiguous flagging is applied |

## 2. Live UI QA (built app, WebView2, automated through DevTools protocol)

Performed against both the Debug build and the standalone single-file `Scanify.exe` (copied alone into an
empty temporary folder), each with an isolated data folder and the QA-only hooks
(`SCANIFY_FAKE_SCANNER=1`, `SCANIFY_TEST_EXPORT=1`, `SCANIFY_CDP_PORT`). The harness is external to the
repository. All checks below passed in both runs:

| Suite | Checks | Result | Coverage |
| --- | --- | --- | --- |
| QA1 boot smoke | — | Passed | Page loads from `https://scanify.local`, all scripts/CSS/fonts/favicon resolve locally, **zero external requests**, **no console errors** |
| QA2 demo + pairing | 54/54 | Passed | Load example, 4 fictional cards, shuffled backs, expectations; drag/drop and tap pairing; dropdown reassign; approve, unlock, unpair; approve-all guards; inspect dialog; images from local data host |
| QA3 quantities + layout + preview + PDF export | 73/73 | Passed | Locked-pair quantity inputs, 0–999 handling, invalid input revert, totals/exclusions; all five layouts; A4 preview measurements; mirrored back preview; export toast; PDF structure (A4 `/MediaBox`, page count/order, size, embedded images), reopen bar |
| QA4 saved jobs + settings + theme + security | 63/63 | Passed | Save/open/delete/clear with confirmations; SQLite rows; settings persistence and validation; theme light/dark/system; blocked bridge inputs/unknown methods; local-only resources |
| QA5 synthetic scan loop + manual stop + rotate/inspect/delete/rescan | 66/66 | Passed | Scan fronts and backs with synthetic scanner; repeated passes, empty-bed auto stop; manual Stop keeps completed passes; progress stepper/badge/thumbs/bed preview; rotate, inspect, delete; rescan backs/fronts; swapped sides; no empty scan saved |
| QA6 restart recovery | 51/51 | Passed | Build a job (4 fronts, approve/lock, quantities 3/0/1/1, layout 8, settings changed), export real PDF, restart via the normal launch path → same job, pairs, quantities, plan, summary, settings, library, PDF file and `updated_at` preserved; boot lands on Scan idle with theme, synthetic notice, compact "PDF exported earlier" bar, all images loaded, Jobs row Approved + Exported |
| QA7 real WIA source with no scanner | 28/28 | Passed | `SCANIFY_FAKE_SCANNER` unset: app boots, scanner `unavailable`/non-synthetic, notice + `No scanner found` pill, disabled settings dropdown, Check again from Settings/notice/example, `Scan fronts`/`Rescan` blocked with warning toast and no dialog, direct bridge `scan.start` refused with `NO_SCANNER`, `scanner.status` safe, Load example works and keeps scanner state, log says `Scanner source: WIA.`, no console errors |

**Total live checks: 335/335 passed** on both the Debug build and the standalone single-file exe (plus
QA1 smoke assertions). Screenshots were captured for the main states during QA.

### Not covered by automated QA

- Clicking through the native Windows **SaveFileDialog** (real export). The dialog path is host code
  (`Bridge.ChooseExportPath`); the export itself is covered by unit tests and by the `SCANIFY_TEST_EXPORT=1`
  path, which runs the same `JobService.ExportPdf` code with a destination inside `jobs\<id>\exports\`.
- Opening the exported PDF in the system PDF viewer / Explorer (`export.open`, `export.reveal`).
- Real **Canon PIXMA G2470** scanning — see section 4 and `scanner-notes.md`.
- Installer/MSI packaging — deliberately not provided; `Scanify.exe` in the project root is a portable
  single file, and `tools\build-standalone.ps1` rebuilds it from source.
- Memory measurements under long real-scanner batches (synthetic 300 DPI runs completed; no formal
  memory benchmark was recorded).

## 3. Manual operator checklist (5–10 minutes)

Use a test data folder (`$env:SCANIFY_DATA_DIR = "$env:TEMP\scanify-manual"`) if you do not want to touch
real saved jobs.

### A. First run without a scanner
- [ ] Start with no scanner attached. Scan page shows the yellow **Scanner not available** notice with
      **Check again** and **Load example**; top pill says **No scanner found**; Scan fronts is enabled,
      Scan backs disabled.
- [ ] Click **Check again** (page and Settings): warning toast, app stays usable.
- [ ] Click **Scan fronts**: warning toast, nothing scanned, no reset of any loaded job.
- [ ] Settings → Scanner shows **Not connected**, the message and a disabled **No scanner detected**
      dropdown.

### B. Example job and pairing
- [ ] **Load example** opens the Pair page with 4 fictional fronts/backs and 4 suggested, unlocked pairs.
- [ ] Drag a back onto a front (or tap-select) → pairing changes; cards can be unpair/ reassigned from the
      dropdown; nothing can be approved without review.
- [ ] Approve a pair → locks. Unlock → unlocked again; its quantity row disappears from Output.
- [ ] Approve all with a front/back count mismatch → blocked; with fewer backs than fronts → confirmation
      explains unpaired cards; after confirming, all pairs lock and the toast reports how many.
- [ ] Rotate a front in Review → locks? It unlocks its pair and flags `printed=false`; approve again before
      exporting.

### C. Quantities, layout and export
- [ ] Output: quantity inputs accept 0–999; entering `3`, `0`, `1`, `1` shows 7 total copies (5 printed
      cards + 2 for the 3-copy card), the `0` pair is shown as excluded and is not in the preview.
- [ ] Switch through layouts 10, 8, 6, 4, 2: preview updates, measurements match A4 geometry, last sheet
      keeps unused slots empty, back preview is mirrored left/right.
- [ ] Enter invalid quantity text (empty, letters) → reverts to the previous value. Out-of-range numbers are
      clamped to 0–999; going from a positive number to 0 asks for confirmation and cancelling restores the
      old quantity.
- [ ] Click **Export PDF** → Save dialog appears (test hook off), choose a folder; success toast and export
      bar with page/sheet/copy count, KB size and full path; **Open PDF** opens it, **Show in folder**
      selects it in Explorer.
- [ ] Open the PDF: A4 portrait; page 1 = fronts, page 2 = backs mirrored, etc.; cards measure
      85.60 × 53.98 mm ("actual size" print); dotted guides only in gaps; no cut guides if the setting is
      off. Print duplex long edge and hold a sheet to the light to confirm alignment.
- [ ] Change any print-affecting thing (quantity, pair, layout, rotation) → the export bar is cleared and
      the job is marked as not printed, so Export A4 PDF is available again.
- [ ] Export with no approved pairs or all quantities 0 → clear warning, no file.

### D. Saved jobs and restart
- [ ] Jobs page lists the example and any saved jobs; Save job on an unsaved scan adds it; opening another
      job replaces the open one.
- [ ] Delete a non-open job → confirm dialog, row + folder removed. Delete the open job → confirm, job
      stays on screen but leaves the library. Clear saved jobs → confirm, library empty, open job still
      usable.
- [ ] With a job approved and exported, close the app and start it again → the same job is restored (Scan
      page, idle) with its fronts/backs, pairs, quantities, layout, settings and the compact **PDF exported
      earlier** bar on Output. The library lists it with Approved/Exported state.
- [ ] Check `%LOCALAPPDATA%\Scanify` (or `SCANIFY_DATA_DIR`): `database\jobs.sqlite`, `jobs\<id>\...`,
      `logs\app.log`. Source tree contains no runtime data.

### E. Settings / theme
- [ ] Theme System / Light / Dark switches immediately and survives restart.
- [ ] Changing default layout updates the open job's layout and new jobs.
- [ ] Scan resolution (300/600), colour mode, repeated scanning, stop after empty bed, flag ambiguous crops,
      suggest pairs, cut guides can be changed; invalid values sent directly over the bridge are rejected
      or sanitised.
- [ ] Data root shown in Settings matches the actual folder; "Open data folder" opens it.

### F. Privacy / offline
- [ ] Disconnect the network (or watch with a network monitor): the app starts, loads example, scans
      (synthetic or real), pairs, exports and restarts with zero outbound connections.
- [ ] `logs\app.log` contains only event/error lines, no card images or ID contents.
- [ ] `SCANIFY_DEVTOOLS` unset → right-click/DevTools shortcuts do nothing; external links/windows are
      blocked.

## 4. Real scanner acceptance (pending hardware)

Follow the 12-step checklist in [scanner-notes.md](scanner-notes.md#checklist-for-the-first-run-on-a-real-g2470).
Until that has been performed on a physical Canon PIXMA G2470, treat real scanning as **unverified** and
rely on the synthetic scanner only for workflow checking, never as proof of hardware behaviour.
