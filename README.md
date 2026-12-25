# Scanify — ID Card Scanner & Print Imposition

A focused Windows desktop application for one job: **scan the front and back of one or more ID cards,
detect and crop each card, let the operator review and correct front/back pairs, choose how many copies
of each card are printed, and export print-ready A4 PDFs.**

It is a local operator tool, not a customer database, CRM, print-shop manager or cloud service.
Everything — scanner access, image processing, pairing, PDF generation and persistence — runs on the
local PC with no network connection.

> **Hardware status:** the WIA scanner path is implemented against the documented Windows Image
> Acquisition automation model and the no-scanner behaviour is verified, but it has **not yet been
> validated on a physical Canon PIXMA G2470**. See [docs/scanner-notes.md](docs/scanner-notes.md) for
> the validation checklist. A clearly labelled synthetic scanner (`SCANIFY_FAKE_SCANNER=1`) and a
> fictional 4-card example job (`DEMO-4CARD`) make the full workflow testable without hardware.

---

## Run the standalone exe

Download **`Scanify.exe`** from the [latest GitHub release](https://github.com/mohammedyassine746/Scanify/releases/latest) — a
portable, self-contained single file for 64-bit Windows (about 91 MB). It bundles the .NET runtime,
OpenCV native libraries, SQLite, PDFsharp, the WebView2 loader, the app icon and the web UI.
**No installer and no separate .NET installation are needed.**

1. Download `Scanify.exe` from the Releases page and double-click it (or copy that one file anywhere and run it).
2. On the first launch the .NET single-file host extracts the bundled components into a temporary
   folder, so the first start can take several seconds longer than later launches. The folder you run
   it from is not written to; saved jobs, settings and logs go to `%LOCALAPPDATA%\Scanify`.
3. Without a scanner, click **Load example** on the Scan page to try the full workflow with four
   fictional cards (`DEMO-4CARD`).

To run the portable exe you need:

- Windows 10 (1809 or newer) or Windows 11, x64.
- **Microsoft Edge WebView2 Evergreen Runtime** (preinstalled on current Windows 10/11 and kept up to
  date by Edge; otherwise install the Evergreen Runtime from Microsoft).
- No scanner is required to launch the app, load the example job or pair cards. Real scanning needs a
  WIA driver for your scanner (target device: Canon PIXMA G2470).

Everything below is about building, testing and running from source.

---

## What it does

| Area | Behaviour |
| --- | --- |
| **Job** | Random `ID-XXXXXX` job ID, no client/person name field. Expected card count 1–20 (default 1). |
| **Scan** | Real WIA scanner discovery and full-bed acquisition. Repeated full-bed passes on one glass; stops automatically after the first confirmed empty bed, on manual **Stop**, or at a safety cap of 20 passes. Empty beds are never saved. |
| **Detect & crop** | OpenCV finds ID-1 shaped cards on the full bed, orders them in reading order, perspective-corrects each one and writes an upright 85.60 × 53.98 mm crop at the scan resolution plus a small JPEG thumbnail. Low-confidence or odd-aspect crops are flagged for visual review. |
| **Pair** | Front/back pairs are suggested from approximate bed position only (never OCR, face or name matching). Suggestions stay unlocked until the operator approves them. Drag-and-drop, tap/keyboard, dropdown reassignment, unlock, unpair, and **Approve all** are supported. Count mismatches block Approve all; approving with unpaired cards needs explicit confirmation. |
| **Quantities** | Every locked pair gets a copy quantity 0–999 (default 1). `0` excludes the card from printing. Any print-affecting change marks the job as not printed. |
| **Print / PDF** | Real A4 (210 × 297 mm) PDF using the same geometry as the on-screen preview. Layouts **10 / 8 / 6 / 4 / 2** cards per sheet (2 columns), cards always physically ID-1 and never stretched, 4 mm gaps, dotted cut guides only in the gaps, mirrored back pages for duplex long-edge flipping, unused slots on the last sheet stay empty. Page order: front 1, back 1, front 2, back 2 … |
| **Saved jobs** | SQLite-backed library under `%LOCALAPPDATA%\Scanify`. Jobs survive restarts, including the current job, its stage and its stored export path. Delete / clear are explicit and confirmed. |
| **No scanner?** | The Scan page explains that no scanner was found with **Check again** and **Load example** (4 fictional cards labelled `DEMO-4CARD` with shuffled backs to practise pairing). |
| **UI** | Vanilla HTML/CSS/JS in WebView2 with a light/dark/system theme, keyboard-accessible controls and status feedback. The Scanify icon is a flat blue tile with a centred white "Sc" (no shadows or glow). |

### Deliberately not included

No OCR, name extraction or name-based matching; no automatic front/back classification; no leftover-paper
detection; no customer/person names, CRM, invoicing or payments; no cloud processing, telemetry or uploads;
no licensing, licence keys or activation (deferred to a possible future phase); no auto-printing. TWAIN is
not implemented because WIA is the primary path.

---

## Requirements (from source)

- Windows 10 or 11 (x64).
- [.NET 11 SDK](https://dotnet.microsoft.com/) with the Windows Desktop workload. The projects target
  `net11.0` / `net11.0-windows`.
- Microsoft Edge **WebView2 Evergreen Runtime** (preinstalled on current Windows 10/11; otherwise install
  the Evergreen Bootstrapper from Microsoft).
- A scanner with a WIA driver for real scanning (target device: Canon PIXMA G2470). No scanner is needed
  to run the app, load the example job or run the automated tests.
- Internet access only for the **first** NuGet restore. At runtime the app makes no network requests.

## Build, test and run from source

From the `project` folder:

```powershell
dotnet restore IdCardScanner.sln
dotnet build IdCardScanner.sln -c Debug
dotnet test IdCardScanner.sln -c Debug
dotnet run --project src\IdCardScanner.App\IdCardScanner.App.csproj -c Debug
```

The Debug build is `src\IdCardScanner.App\bin\Debug\net11.0-windows\Scanify.exe`.
To rebuild the portable single-file `Scanify.exe` in the project root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build-standalone.ps1
```

This runs `dotnet publish` (Release, win-x64, self-contained, single-file with bundled content and
native libraries) and copies the result to `.\Scanify.exe`. See
[BUILD-IT-YOURSELF.md](BUILD-IT-YOURSELF.md) for a step-by-step walkthrough, the standalone build and
troubleshooting.

---

## Where data lives

Runtime data is kept outside the source tree, under `%LOCALAPPDATA%\Scanify` by default:

```text
%LOCALAPPDATA%\Scanify\
├── database\jobs.sqlite          # job documents (JSON) + key/value settings
├── jobs\
│   └── <job-id>\
│       ├── scans\fronts\scan-NNN.png   # full-bed scans (kept for re-processing)
│       ├── scans\backs\scan-NNN.png
│       ├── cards\fronts\F1.png ...     # perspective-corrected ID-1 crops
│       ├── cards\backs\B1.png ...
│       ├── thumbs\fronts\F1.jpg ...    # small thumbnails used by the UI
│       ├── thumbs\backs\B1.jpg ...
│       └── exports\<job-id>-<date>-<time>.pdf
├── logs\app.log                  # metadata/events only — no images, no ID content
├── settings\                     # reserved; settings currently live in SQLite
└── webview2\                     # WebView2 user-data folder
```

- No client or person names are stored. Only job metadata, scan stage, detected items, pair mappings, copy
  quantities, print settings and export references are persisted.
- Logs never contain identity-card content or images.
- Deleting a job removes its database row and its job folder. If it is the job currently on screen it stays
  visible but is no longer saved. **Clear saved jobs** removes every saved job and its folder; the open job
  stays usable in memory but is detached from the library until you save it again. Both actions ask for
  confirmation in the UI. See [docs/data-storage.md](docs/data-storage.md).
- To back up a job, copy its folder under `jobs\` together with the database file while the app is closed.
- `SCANIFY_DATA_DIR=<folder>` redirects the whole data root (used for tests and portable runs).

Privacy details: [docs/data-storage.md](docs/data-storage.md).

---

## Environment variables

| Variable | Purpose |
| --- | --- |
| `SCANIFY_DATA_DIR` | Overrides the data root (default `%LOCALAPPDATA%\Scanify`). |
| `SCANIFY_DEVTOOLS=1` | Enables WebView2 DevTools, context menu and browser accelerator keys. Off by default. |
| `SCANIFY_FAKE_SCANNER=1` | **Development / QA only.** Uses the synthetic fixture scanner instead of WIA. The UI labels it as synthetic everywhere. Never use for real operator work. |
| `SCANIFY_TEST_EXPORT=1` | **QA only.** Lets PDF export skip the Save dialog and write into the open job's `exports\` folder. |
| `SCANIFY_CDP_PORT=<port>` | **QA / diagnostics only.** Exposes the WebView2 DevTools protocol on `127.0.0.1:<port>` for automated UI checks. |

---

## Project layout

```text
project/
├── Scanify.exe                  # portable standalone single file (built artifact, ignored by git; published in Releases)
├── IdCardScanner.sln
├── Directory.Build.props
├── README.md
├── BUILD-IT-YOURSELF.md
├── .gitignore
├── docs/
│   ├── architecture.md          # layers, bridge protocol, scan/pair/print pipeline, decisions
│   ├── scanner-notes.md         # WIA integration, synthetic fixture, G2470 validation checklist
│   ├── data-storage.md          # SQLite schema, folders, privacy, backup/delete
│   └── testing-checklist.md     # automated coverage + manual acceptance checklist
├── tools/
│   ├── build-standalone.ps1     # builds the portable single-file Scanify.exe
│   ├── make-icon.ps1            # regenerates the flat blue "Sc" icon (PNG, SVG companion, ICO)
│   └── source-zip.ps1           # creates a verified source-only ZIP in dist/
├── src/
│   ├── IdCardScanner.Core/            # net11.0: models, workflow rules, pairing, print planner, contracts
│   ├── IdCardScanner.Infrastructure/  # net11.0-windows: WIA + synthetic scanner, OpenCV, SQLite, PDF, job service
│   └── IdCardScanner.App/             # WinForms + WebView2 host, bridge, wwwroot frontend and vendored assets
└── tests/
    └── IdCardScanner.Tests/           # xUnit: 118 tests
```

The internal project/solution names remain `IdCardScanner.*`; the product, window, executable,
data folder, virtual hosts (`https://scanify.local`, `https://scanify-data.local`) and installer-free
standalone build are branded **Scanify**.

The frontend (`src\IdCardScanner.App\wwwroot`) is plain HTML, CSS and vanilla JavaScript. Fonts (Plus
Jakarta Sans, JetBrains Mono — SIL OFL 1.1) and Font Awesome Free icons (icons CC BY 4.0, fonts SIL OFL
1.1) are vendored locally under `wwwroot\assets\vendor`. No CDN or external URL is loaded at runtime.
The app icon is generated from vector primitives by `tools\make-icon.ps1`: a blue rounded tile with
white "Sc" lettering centred by its measured ink bounds, with no shadows, glows or sheen layers; the
same artwork is used for the EXE icon, window/taskbar icon and UI header.

---

## Dependencies and licence notice

| Component | Version | Licence / notes |
| --- | --- | --- |
| **PDFsharp-GDI** (`PDFsharp` + `PDFsharp-GDI`) | 6.5.1 | **AGPL-3.0-only.** See the notice below. |
| OpenCvSharp4 + OpenCvSharp4.runtime.win | 4.14.0.20261127 | Apache-2.0 (OpenCV itself: Apache-2.0 / 4-clause BSD for parts) |
| Microsoft.Data.Sqlite | 10.0.16 | MIT (SQLite: public domain) |
| Microsoft.Web.WebView2 | 1.0.4129.50 | Microsoft WebView2 SDK licence (BSD-style) |
| System.Drawing.Common | 10.0.9 | MIT |
| xUnit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk | 2.9.3 / 2.8.2 / 17.14.2 | Apache-2.0 / MIT (test project only) |
| Plus Jakarta Sans, JetBrains Mono (vendored `woff2`) | — | SIL Open Font License 1.1 |
| Font Awesome Free (vendored CSS + webfonts) | 6.7.2 | Icons CC BY 4.0, fonts SIL OFL 1.1, code MIT |

### PDFsharp AGPL-3.0 notice

PDF export uses **PDFsharp 6.5.1**, which is licensed under the **GNU Affero General Public License v3.0
only** (AGPL-3.0-only). PDFsharp 6.x refuses to create a document unless a licence is declared, so
`IdCardScanner.Infrastructure.Export.PdfExporter` calls `PdfSharp.PdfSharpLicense.SetAgplLicense()` in its
static constructor.

- If you use this application only privately or internally, the AGPL obligations are minimal in practice.
- If you **distribute** the application or make it available to others over a network, the AGPL requires
  you to provide the complete corresponding source code of the application under the AGPL and preserve
  licence notices. Review the obligations (or obtain a commercial PDFsharp licence from empira) before
  distributing binaries.
- The `Scanify.exe` in the project root (and the copy attached to each GitHub Release) is a standalone
  bundle of this source (including PDFsharp under AGPL-3.0-only); the corresponding source is this
  repository. The source-only ZIP under `dist\` intentionally contains source only and no binaries.

---

## Verification performed

- **xUnit:** `dotnet test IdCardScanner.sln -c Debug` → **118 passed, 0 failed** (workflow rules, print
  planner geometry, pairing, persistence/recovery, settings validation, demo fixture, OpenCV detector on
  synthetic beds at 300/600 DPI, empty beds, JobService end-to-end).
- **Standalone build:** `tools\build-standalone.ps1` produced one file, `Scanify.exe` (~91 MB, win-x64,
  self-contained, single-file). It was copied alone into an empty folder, launched there, and exercised
  through the full live QA suite described below.
- **Automated live QA** (driven through the WebView2 DevTools protocol with the synthetic scanner and
  export test hook), on both the Debug build and the clean-folder standalone exe:
  - Boot smoke: local-only assets, no external requests, no console errors.
  - Demo + pairing: 54 checks. Quantities / layout / preview / PDF structure: 73 checks.
  - Saved jobs / settings / theme / security guards: 63 checks.
  - Synthetic scan loop, manual stop, rotate/inspect/delete/rescan: 66 checks.
  - Restart recovery (SQLite + files + state + DOM + PDF on disk): 51 checks.
  - Real WIA "no scanner available" mode: 28 checks. **Total: 335/335 live checks passed** on the Debug
    build, and the same 335 checks passed against the standalone single-file exe.
- **Not verified:** physical Canon PIXMA G2470 scanning (no hardware available), a Save-dialog click-through
  in the real UI (the export path is covered by unit tests and the QA export hook), and opening the
  exported PDF in an external viewer (`export.open` / `export.reveal`).
  See [docs/testing-checklist.md](docs/testing-checklist.md).
