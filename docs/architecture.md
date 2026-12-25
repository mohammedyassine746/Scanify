# Architecture

Scanify is a single-window Windows desktop app: a WinForms host embedding **WebView2** for the UI, with
all application logic in C# behind a narrow message bridge. It targets `net11.0` (Core) and
`net11.0-windows` (Infrastructure, App, Tests).

```text
┌────────────────────────────────────────────────────────────────────────────┐
│ IdCardScanner.App  (WinExe, WinForms + WebView2)                           │
│                                                                            │
│  MainWindow ── WebView2 (https://scanify.local ← wwwroot\ )              │
│      │             │ postMessage({id, method, params})                     │
│      │             ▼                                                       │
│      │          Bridge  (allowlisted methods, C# validation)               │
│      │             │                                                       │
│      │             ▼                                                       │
│      │          JobService ──────────────► Infrastructure                │
│      │             │  SQLite (jobs, settings)                              │
│      │             │  Job folders (scans/, cards/, thumbs/, exports/)      │
│      │             │  IScannerSource: WiaScannerSource | Synthetic (QA)   │
│      │             │  CardDetector / Thumbnailer (OpenCV, GDI+)            │
│      │             │  PdfExporter (PDFsharp, A4, ID-1)                    │
│      │             └──────────────► Core                                  │
│      │                    JobWorkflow (all state rules)                    │
│      │                    PairingService (position-based suggestions)      │
│      │                    PrintPlanner (layout geometry, duplex mirror)    │
│      │                    Models + Contracts                               │
│      │                                                                     │
│      └─ https://scanify-data.local/* ─► WebResourceRequested handler      │
│             serves job images (cards, thumbs) with path checks             │
└────────────────────────────────────────────────────────────────────────────┘
```

Dependency direction: `App → Infrastructure → Core`; `Core` has no project or package references.
Tests reference Core and Infrastructure. The frontend lives in `src\IdCardScanner.App\wwwroot` (HTML, CSS,
vanilla JS, vendored fonts/icons) and is copied next to the executable at build time.

## Projects and key files

| Project | Key files | Responsibility |
| --- | --- | --- |
| Core | `Models\Job.cs`, `Models\Card.cs`, `Models\Pair.cs`, `Contracts\Contracts.cs` | Serializable job/card/pair models; DTOs for state, print plan, settings, scanner status, progress, export result |
| Core | `Workflow\JobWorkflow.cs` | Single source of truth for state rules: count, pair/lock/approve, quantity, rotation, relabel, summaries, `Printed` reset |
| Core | `Pairing\PairingService.cs` | Unlocked suggestions from approximate bed position only |
| Core | `Layout\PrintPlanner.cs` | Sheet geometry, copy expansion, page order, mirrored backs, cut guides |
| Infrastructure | `Scanner\WiaScannerSource.cs` | Late-bound WIA automation discovery, capabilities, PNG acquisition |
| Infrastructure | `Scanner\SyntheticScannerSource.cs` | Dev/QA-only fixture scanner; explicitly labelled synthetic |
| Infrastructure | `Imaging\CardDetector.cs` | OpenCV full-bed multi-card detection, perspective correction, ID-1 crop |
| Infrastructure | `Imaging\Thumbnailer.cs` | 320 px JPEG thumbnails for grids |
| Infrastructure | `Imaging\DemoFixture.cs` | Generates the 4 fictional `DEMO-4CARD` images and shuffled pairs |
| Infrastructure | `Persistence\SqliteStore.cs`, `AppPaths.cs` | SQLite schema + JSON documents; bounded per-user data folders |
| Infrastructure | `Services\JobService.cs`, `AppSettingsService.cs` | Application service behind the bridge: job lifecycle, scan loop, pairing, quantity, layout, settings, export |
| Infrastructure | `Export\PdfExporter.cs` | PDFsharp A4 export (front/back pairs, exact ID-1 placement, vector guides) |
| App | `Program.cs`, `MainWindow.cs` | Composition root; WebView2 lockdown, virtual hosts, image resource handler, Save dialog bridge |
| App | `Bridge.cs` | Allowlisted JSON-RPC-style message handling and input validation |
| App | `wwwroot\index.html`, `assets\js\{bridge,app,pair,output,library}.js`, `assets\css\*.css` | Operator UI |

## WebView2 boundary and security

`MainWindow` creates the WebView2 environment with a user-data folder under the app data root and applies
this lockdown:

- **Trusted origin only:** `wwwroot` is mapped to the virtual host `https://scanify.local` with
  `DenyCors`; navigation is allowed only to that origin. External navigation, new windows
  (`NewWindowRequested`), downloads (`DownloadStarting`) and permission requests are cancelled/denied.
- **No host objects:** no COM or `AddHostObjectToScript` bridge is registered. The only channel is
  `window.chrome.webview.postMessage` from the page and `window.chrome.webview.addEventListener('message')`
  back. JavaScript never gets filesystem, process or COM access.
- **Images via a dedicated host:** `https://scanify-data.local/jobs/<jobId>/<relative>` is served by a
  `WebResourceRequested` handler in `MainWindow`. Only `.png`, `.jpg` and `.jpeg` files that resolve inside
  that job's folder (`PdfExporter.ResolveInsideJob` normalizes and checks the full path) are returned; any
  other host, path, extension or traversal attempt gets 403/404. A full-resolution crop is never sent
  through the bridge as base64; the UI loads small thumbnails from `thumbs/` for grids and requests the
  full crop only in the inspect dialog.
- **DevTools off by default:** `AreDevToolsEnabled`, `AreDefaultContextMenusEnabled` and browser
  accelerator keys are enabled only when `SCANIFY_DEVTOOLS=1`. `SCANIFY_CDP_PORT` (QA/diagnostics only)
  adds `--remote-debugging-port=<port>` to the WebView2 browser arguments. Zoom, autofill, password
  autosave, swipe navigation and built-in error pages are disabled.
- **Response headers:** image responses carry a `Content-Type` derived from the extension (image/png or
  image/jpeg), `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`.

### Bridge protocol

Requests (JS → .NET): `{ "id": <number|string>, "method": "<name>", "params": { ... } }` sent via
`postMessage`. Responses (`.NET → JS`): `{ "id": ..., "ok": true, "data": ... }` or
`{ "id": ..., "ok": false, "error": { "code": "...", "message": "..." } }`. Unexpected host exceptions are
returned as `{code:"INTERNAL_ERROR"}` and logged without card contents. Progress is pushed as
`{ "event": "scan", "data": ScanProgress }` (and `"state"` for theme updates).

Allowlisted methods (`Bridge.cs`):

| Method | Params (validated in C#) | Result |
| --- | --- | --- |
| `app.bootstrap` | — | `{ state, app: { scannerDriver, scannerSynthetic, dataRoot, version } }` |
| `app.state` | — | `{ state }` |
| `app.themeChanged` | `{ theme }` | `{ state }` (re-resolves `system` theme) |
| `app.revealDataFolder` | — | opens the data root in Explorer |
| `job.new`, `job.save` | — | `{ state, result }` |
| `job.open`, `job.delete` | `{ id: string }` | `{ state, result }` |
| `jobs.clear` | — | `{ state, result }` |
| `demo.load` | — | `{ state, result }` |
| `job.setCount` | `{ count: int 1..20 }` | `{ state, result }` |
| `card.rotate` | `{ side: "front"\|"back", uid, delta: ±90 }` | `{ state, result }` |
| `card.delete` | `{ side, uid }` | `{ state, result }` |
| `pair.cards` | `{ frontUid, backUid }` | `{ state, result }` |
| `pair.unpair` | `{ pairId }` | `{ state, result }` |
| `pair.approve` | `{ pairId }` | `{ state, result }` |
| `pair.unlock` | `{ pairId }` | `{ state, result }` |
| `pair.changeSide` | `{ pairId, side, uid }` | `{ state, result }` |
| `pair.approveAll` | `{ allowUnpaired?: bool }` | `{ state, result }` |
| `qty.set` | `{ pairId, value: finite 0..999 }` | `{ state, result }` |
| `layout.set` | `{ layout: 10\|8\|6\|4\|2 }` | `{ state, result }` |
| `settings.update` | partial `AppSettingsPatch` (allowlisted fields and value ranges) | `{ state, result }` |
| `print.exportPdf` | no path accepted | `{ state, result, export? }` — the host picks the real destination with a WinForms `SaveFileDialog` (default name `<job-id>-cards-<date>-<time>.pdf`), or with `SCANIFY_TEST_EXPORT=1` writes `<job-id>-<date>-<time>.pdf` into the job's `exports\` folder. Cancelling the dialog returns `CANCELLED`. |
| `export.open`, `export.reveal` | — | Opens the job's recorded PDF in the default viewer or reveals it in Explorer (`NOT_FOUND` if none is recorded) |
| `scanner.status` | — | re-runs discovery; `{ state }` |
| `scan.start` | `{ side: "front"\|"back" }` | `{ state, result }`; actual progress is pushed as `scan` events |
| `scan.stop` | — | `{ state, result }` |

Unknown methods, missing/ill-typed parameters out of range, and path traversal attempts in IDs return
structured errors (`BAD_REQUEST`, `NOT_FOUND`, `NO_SCANNER`, `SCANNING`, `EMPTY_JOB`, `NEEDS_CONFIRM`,
`COUNT_MISMATCH`, `INTERNAL_ERROR`, …). The host is authoritative: for example `scan.start` with no scanner
is refused by C# even if JavaScript calls the bridge directly, and pair/lock/quantity rules are enforced in
`JobService`/`JobWorkflow`, not in the UI.

Every mutating method returns the complete fresh `AppState`, so the UI updates via one `applyState()`
path. `AppState` contains `job`, `summary`, `plan`, `settings`, `scanner`, `jobs` (library list), `dataRoot`
and `exportedPdf`.

## Job workflow and state rules (`JobWorkflow`)

- **Job ID:** `ID-` + 6 random uppercase alphanumeric characters; uniqueness is checked against the store.
  Example fixture is `DEMO-4CARD`; no client/person name exists anywhere in the model.
- **Counts:** expected card count 1..20, default 1. Scan stages: fronts, backs.
- **Cards:** each has `uid` (`F1…`, `B1…`), `side`, `num`, `image`, `thumb`, manual `rot` (0/90/180/270),
  `uncertain` flag, and normalized bed position `x,y,w,h` used only for pairing suggestions.
- **Pairs:** reference one front and one back. A *suggested* pair is unlocked and cannot be approved as-is;
  the operator approves it (or drags/changes the side), which locks it. Unpair removes the pair. A card can
  be in at most one pair. `ApproveAll(allowUnpaired)` refuses with `COUNT_MISMATCH` when front/back counts
  differ, and requires `allowUnpaired=true` to leave cards unpaired (`NEEDS_CONFIRM`).
- **Quantities:** integer 0..999 per **locked** pair, default 1. `0` means excluded. Invalid input is
  rejected with a structured warning and the UI reverts the field.
- **Printed flag:** `printed` means the current plan has been exported and nothing print-affecting changed
  since. It resets to `false` on any mutation that changes what would print (pairing, lock/unlock, qty,
  layout, rotation/deletion of a card, rescan, count change, print settings that affect output).
  Exporting sets `printed = true` and records the output path.
- **Summaries:** approved pairs, locked pairs, pending pairs, unpaired fronts/backs, total copies, sheets,
  pages per side, count mismatch, `canApproveAll`, review items.

## Scan loop (`JobService.RunScanLoopAsync`)

1. `scan.start` calls `BeginScan(side)`: refuses while scanning, while offline (no scanner), or if no fronts
   exist before scanning backs; re-validates the scanner; cancels the previous loop token; sets `_scanning`.
2. The loop runs up to 20 passes when **Repeated scanning** is on (1 pass otherwise), sequentially:
   - Emit `starting`, acquire the full bed via `IScannerSource.AcquireAsync` to
     `scans\{fronts|backs}\scan-NNN.png` (kept separate from crops).
   - Emit `processing`, run `CardDetector.Detect` on the bed image with the configured flagging policy.
   - If no cards: delete the blank bed file, emit `empty` ("empty bed confirmed. Stopping automatically.")
     and stop — never saved as a card, loop ends after the first confirmed empty bed.
   - Otherwise, for each detected crop, create `cards\{fronts|backs}\F<n>.png` (or `B<n>`) plus
     `thumbs\...\<uid>.jpg`, append to the job, relabel, reset `printed`, persist the job; emit `pass`.
   - If repeated scanning is off, stop after pass 1.
3. A manual Stop (`scan.stop`) cancels the token. The acquisition wait observes cancellation within ~50 ms
   and abandons the driver call (its background result is discarded); a pass already being detected and
   cropped can still be saved. Cards from completed passes are kept, and the final message reports how many.
4. `FinalizeScan` cleans stale pairs, applies positional suggestions if the setting is on, persists, clears
   `_scanning`, and emits a terminal `done` / `stopped` / `error` progress event with a message the UI
   displays. Errors are caught and surfaced in the message (e.g. scanner failure), not swallowed.

The synthetic scanner used in QA produces at most 4 cards per pass according to `ExpectedCount` and returns
empty beds once the expected cards are used up, so the real detection, crop, pairing and export code paths
are exercised.

## Detection and correction (`CardDetector`)

- Runs on the saved full-bed PNG; analysis is done on a downscaled copy (900 px wide) to bound RAM/time.
- Thresholding plus contour/quadrilateral fitting finds card-like rectangles; candidate filters use
  physical size at the scan DPI (long side 50–110 mm, short side 28–74 mm), aspect ratio close to ID-1
  (1.586 ± 22 %), rectangularity ≥ 0.78 and a confidence score ≥ 0.45; at most 20 cards.
- Cards are ordered in reading order (row bands then x) and assigned `F1…`/`B1…` numbers.
- Each crop is perspective-warped from its four corners (full-resolution source) to an exactly ID-1
  proportioned image at the requested DPI: 85.60 × 53.98 mm → 1011 × 638 px at 300 DPI, 2022 × 1276 px at
  600 DPI. The target size is fixed so cards are never stretched to the bed.
- Review flags (`Uncertain`, with a reason) are set when `Flag ambiguous crops` is on: low confidence
  (< 0.62), aspect ratio differing from ID-1 by more than 10 %, a card close to the bed edge, or an
  unusually large detection that may be merged cards. Flagged cards get a "check" badge in the UI; the
  flag never blocks the workflow.
- Empty beds return zero cards without throwing.

## Pairing (`PairingService`)

Suggestions use **only** approximate normalized bed positions. For each unpaired front the nearest
available unpaired back by center distance is chosen (greedy by distance); closer matches within a
confidence threshold are marked confident. The real `DEMO-4CARD` fixture deliberately shuffles the backs
(back order 2,0,3,1) so suggestions are visibly mismatched and require operator review and drag-and-drop
correction. No OCR, no face/name/photo analysis, no automatic side classification. Suggestions are unlocked
and the operator must approve them. `Suggest pairs after a scan` settings toggle controls whether
suggestions are applied after scanning.

## Print planner (`PrintPlanner`)

- **Paper:** A4 portrait, 210 × 297 mm. **Card:** ID-1, 85.60 × 53.98 mm. **Gap:** 4 mm both axes.
- **Layouts:** 10 (2 × 5, default), 8 (2 × 4), 6 (2 × 3), 4 (2 × 2), 2 (2 × 1).
- **Margins:** computed as balanced padding:
  - `padX = (210 − (2 × 85.6 + 4)) / 2 = 17.4 mm`
  - `padY = (297 − (rows × 53.98 + (rows − 1) × 4)) / 2` → 5.55, 34.54, 63.53, 92.52, 121.51 mm for 5..1 rows.
- **Slots:** row-major, 2 columns; slot origin `(padX + col × (85.6 + 4), padY + row × (53.98 + 4))`.
  A4 fits every layout by construction (`Fits` reports non-negative padding).
- **Copy expansion:** every approved (locked) pair with quantity `q > 0` contributes `q` copies in pair
  order; excluded pairs (`q = 0`) contribute nothing. Nothing is duplicated to fill unused slots.
- **Sheets:** copies are chunked into `PerSheet` slots; each sheet has a front page and a back page.
  Where front copies land in sheet slots 0..k-1, the corresponding back copies are placed at the
  **mirrored** slot index `i ^ 1` (swapping the two columns in each row) so long-edge duplex flipping lines
  the back up with the front. Unused slots remain empty (`null`) on both sides.
- **Page order:** `front 1, back 1, front 2, back 2, …`; `PagesPerSide = Sheets`, total PDF pages =
  `2 × Sheets` (except the planner still emits both sides per sheet).
- **Cut guides:** `CutGuideLines` emits dotted vector guides positioned strictly inside the 4 mm gaps:
  one vertical guide down the centre of the column gap (spanning the height of the card block) and one
  horizontal guide through the centre of every gap between rows (spanning the width of the card block).
  No guide ever touches a card rectangle and none is drawn in the outer margins. Toggle: `Cut guides`
  setting. The same `GuideLine` list drives the on-screen guides preview and the PDF.
- **Preview:** the Output page renders the plan inside an A4 aspect box with measurements (paper, card,
  gaps, padding), a per-slot card image + label, sheet selector, and a back preview drawn with the mirror
  applied; quantity inputs sit on the Output page for locked pairs.

## PDF export (`PdfExporter`)

- Uses PDFsharp 6.5.1 (`PDFsharp-GDI`); the static constructor calls `PdfSharpLicense.SetAgplLicense()`.
- Builds the same `PrintPlan` as the UI (with the current `CutGuides` setting) so preview and PDF cannot
  diverge. If there are no copies, throws a user-facing error (surfaced as a toast).
- Each sheet becomes one PDF page at exactly `XUnit.FromMillimeter(210)` × `FromMillimeter(297)` (portrait).
- For each non-empty slot, the crop image (full-resolution PNG from `cards/`) is placed uniformly (aspect
  preserved) into the ID-1 slot rectangle. If the card has a manual 90/270 rotation, it is fitted uniformly
  and centred inside the slot — never stretched.
- Dotted vector guide segments are drawn in the gaps only, in light warm grey, at 0.6 pt.
- Loaded images/streams are disposed after composing; output is written to a temp file next to the target
  and moved into place. The result reports `Pages`, `Sheets`, `Copies`, `Bytes`, `Path`, `FileName` and
  warnings (if any).
- Export never auto-prints. Real export uses WinForms `SaveFileDialog` from the host (the bridge only
  passes an optional file name, never a path); `SCANIFY_TEST_EXPORT=1` bypasses the dialog into
  `jobs\<id>\exports\<id>-yyyyMMdd-HHmmss.pdf` for QA. On success `Job.ExportedPdf` stores the path and
  `Printed = true`; the Output page and other pages show the export bar (live meta or the compact
  "PDF exported earlier" bar after reopening) with **Open PDF** / **Show in folder**.

## Persistence and recovery

See [data-storage.md](data-storage.md). `JobService` restores the job referenced by the `currentJobId`
setting on startup (so the operator returns to the same job, plan, settings and export bar after a
restart). Jobs are written as JSON documents keyed by ID with `updated_at` kept stable on pure reads.

## Settings

`AppSettingsService` loads and validates the `app.settings` JSON document in SQLite; invalid or missing
fields fall back to defaults: theme `system` (light/dark/system resolved in the UI from
`prefers-color-scheme`, changed at runtime via the WebView2 theme-changed event), default layout `10`,
scanner device `""` (first available), resolution `300` (300/600), colour mode `grayscale` (grayscale/color),
repeated scanning `true`, stop after empty bed `true`, flag ambiguous crops `true`, suggest pairs `true`,
cut guides `true`. `settings.update` patches only provided fields, validates each range, persists, and
syncs the open job's layout when the default layout changes.

## Frontend (`wwwroot`)

- `index.html` — app shell: top bar (job chip, scanner pill, theme button), left icon navigation rail
  (Scan, Pair, Output, Saved jobs, Settings), toast, confirm dialog, inspect dialog, and page sections.
- `assets/js/bridge.js` — typed wrapper over `postMessage` with request IDs, promise/callback helpers,
  `scan` event dispatch, and timeout/error handling.
- `assets/js/app.js` — state, scan page rendering (progress stepper, badge, bed preview, captured
  thumbnails, notices, scanner status, actions), theme resolution, `applyState`.
- `assets/js/pair.js` — Pair page: front/back columns, drag/drop, tap/keyboard pairing, approve/unlock,
  copy-quantity inputs, approve-all with mismatch/unpaired confirmations, inspect dialog, example loader.
- `assets/js/output.js` — Output page: tabs (layout/print preview, cut guides preview, export bar),
  page/sheet navigation, quantity inputs per locked pair, layout choice, PDF export and open/reveal
  actions.
- `assets/js/library.js` — Saved jobs list/table, open/save/delete/clear with confirmation, Settings form,
  theme handling, boot sequence.
- CSS: `tokens.css` (design tokens light/dark), `base.css`, `components.css`, `pages.css`, `app.css`.
- Vendored assets under `assets/vendor/` (Font Awesome Free CSS + woff2, Plus Jakarta Sans & JetBrains
  Mono woff2 + `fonts.css`). `index.html` references only relative/`https://scanify.local` URLs.
- Accessibility/UX: real buttons with labels, keyboard-focusable cards and drop targets, `aria` labels
  on icon buttons, confirmation dialogs for destructive actions, toast feedback for every operation,
  empty/loading/error states, no external resources.

## Packaging and branding

- The product name is **Scanify**. The window title is "Scanify — ID Card Scanner", the executable and
  assembly name are `Scanify`, logs show `Starting Scanify.`, PDF metadata is authored as `Scanify`, and the
  default data root is `%LOCALAPPDATA%\Scanify` (override `SCANIFY_DATA_DIR`). Project and solution names
  remain `IdCardScanner.*` for continuity.
- The standalone deliverable is `Scanify.exe` in the project root. `tools\build-standalone.ps1` publishes
  the App project Release/win-x64 self-contained as a single file (`PublishSingleFile`,
  `IncludeNativeLibrariesForSelfExtract`, `IncludeAllContentForSelfExtract`,
  `EnableCompressionInSingleFile`) and copies it to the root. No installer is produced or needed.
- Because WebView2 serves `wwwroot` from disk (`AppContext.BaseDirectory\wwwroot`) and OpenCV/SQLite use
  native DLLs, single-file content is bundled with self-extraction: on first launch .NET unpacks the
  components into its per-user temporary single-file cache. `AppContext.BaseDirectory` then points at the
  extracted folder, so `wwwroot`, `OpenCvSharpExtern.dll`, `e_sqlite3.dll` and `WebView2Loader.dll` resolve
  exactly as in a normal build. The folder containing `Scanify.exe` stays untouched.
- The app icon is generated by `tools\make-icon.ps1`: a flat blue rounded tile with three-stop gradient
  and a crisp inner keyline, white "Sc" lettering centred by its measured ink bounds, and no shadows,
  glows or sheen layers. PNG/ICO exports feed `IdCardScanner.App.csproj` (`ApplicationIcon`), the in-app
  header logo (`scanify-64.png`) and browser favicons.

## Design decisions and trade-offs

| Decision | Why |
| --- | --- |
| WinForms + WebView2 instead of Electron/Tauri | Required lightweight Windows host; WebView2 uses the Edge runtime already present; no bundled Chromium; C# backend is in-process. |
| WIA automation (`WIA.DeviceManager`, late-bound COM) | First-choice integration in the spec; ships with Windows and Canon's WIA driver; avoids TWAIN's native SDK/DSM and driver-pairing complexity. No COM references are exposed to JS. |
| No TWAIN | Not needed unless real-hardware validation shows WIA cannot provide the required G2470 behaviour; deferred and documented. |
| OpenCvSharp4 for detection | Maintained .NET binding; contour/quad fitting and perspective warp are concise and fast; matrices are disposed with `using`. |
| 900 px analysis pass, full-res crop at the end | Keeps memory predictable on modest PCs; detection cost is independent of scan DPI while crops retain full detail. |
| PDFsharp 6.5.1 (`PDFsharp-GDI`) | Maintained pure-.NET PDF generator; exact mm page sizes, vector lines, raster placement. License is AGPL-3.0-only; declared explicitly with `SetAgplLicense()`. |
| SQLite + JSON job documents | Simple, transactional local persistence, easy recovery after restart; no ORM. |
| All rules in `JobWorkflow`/`JobService` | UI cannot be the enforcement point; the same rules are unit-tested and impossible to bypass through the bridge. |
| `printed=false` on print-affecting changes | Prevents stale "exported" status after edits; forces a fresh export decision. |

## Deferred / out of scope

- Hardware validation on a physical Canon PIXMA G2470 (pending; checklist in `scanner-notes.md`).
- TWAIN fallback (only if WIA proves insufficient on real hardware).
- Licensing, activation, machine IDs, signed licence files, seller licence manager (deferred by design).
- OCR, name extraction, automatic front/back classification, face/name matching, leftover-paper detection.
- Cloud/network sync, telemetry, customer/CRM features, auto-printing.
