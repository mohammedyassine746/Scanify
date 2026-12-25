# Data storage and privacy

All application data is local to the PC. There is no cloud service, no telemetry, no upload, no network
call and no OCR/identity lookup. The app does not require or store client/customer/person names. Only the
fictional example job (`DEMO-4CARD`) carries labels, and they are clearly marked as example data.

## Data root

Default: `%LOCALAPPDATA%\Scanify\` (resolved with `Environment.SpecialFolder.LocalApplicationData`).

Override: set `SCANIFY_DATA_DIR=<folder>` before starting the app (used for portable runs, QA and tests).
The folder is created on demand; it is kept separate from the source/build tree and from the folder that
holds `Scanify.exe` (single-file components are extracted to a per-user .NET cache, not beside the exe).

```text
<data root>\
├── database\
│   └── jobs.sqlite                 # SQLite database: saved jobs + settings
├── jobs\
│   └── <job-id>\
│       ├── scans\
│       │   ├── fronts\scan-001.png  # original full-bed scans, one per completed pass
│       │   └── backs\scan-001.png
│       ├── cards\
│       │   ├── fronts\F1.png ...    # perspective-corrected ID-1 crops (1011×638 px @300 DPI)
│       │   └── backs\B1.png ...
│       ├── thumbs\
│       │   ├── fronts\F1.jpg ...    # 320 px wide JPEG quality 86 thumbnails for UI grids
│       │   └── backs\B1.jpg ...
│       └── exports\                 # default location when export runs without the Save dialog
│           └── <job-id>-<yyyyMMdd-HHmmss>.pdf
├── logs\
│   └── app.log                     # append-only application events (no card content)
├── settings\                       # created and reserved; current settings are stored in SQLite
└── webview2\                       # WebView2 user-data folder (browser cache, local storage)
```

Notes:

- **Bed scans vs. crops are kept separate.** `scans\...\scan-NNN.png` are untouched full-bed captures used
  for re-processing and auditing; `cards\...\F1.png` are the corrected single-card crops used for previews
  and PDF export; `thumbs\` are small JPEGs for grids. The UI never loads full scans or all full crops at
  once.
- **Empty beds are never kept.** When a pass is confirmed empty, its `scan-NNN.png` file is deleted and no
  card/thumbnail is written.
- **Deleting a card** from the job removes its crop and thumbnail (best effort); earlier bed scans remain.
- **Re-scanning fronts** clears fronts, backs, pairs and quantities of the open job and starts fresh scans;
  re-scanning backs clears backs, pairs and quantities. Old files for removed cards are not tracked; the
  folder may keep earlier scans (`scan-002.png`, …) and orphaned crops until the job is deleted.
- **Exports** chosen through the Save dialog go wherever the operator selects (default: Documents). Only
  the QA/diagnostic mode `SCANIFY_TEST_EXPORT=1` writes into the job's `exports\` folder.

## SQLite schema

`SqliteStore` creates two tables on first open (`database\jobs.sqlite`):

```sql
CREATE TABLE IF NOT EXISTS jobs (
    id          TEXT PRIMARY KEY,
    updated_at  TEXT NOT NULL,
    is_demo     INTEGER NOT NULL DEFAULT 0,
    data_json   TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS settings (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
```

- **`jobs`**: one row per saved job. `data_json` is the serialized `Job` document (camelCase JSON, enums as
  strings, built with `System.Text.Json`). `updated_at` mirrors `Job.UpdatedAt`; `is_demo` mirrors
  `Job.IsDemo` for convenience.
- **`settings`** keys currently used:
  - `app.settings` — JSON of `AppSettings` (`theme`, `defaultLayout`, `scannerDevice`, `scanResolution`,
    `colorMode`, `repeatedScanning`, `stopAfterEmpty`, `flagAmbiguous`, `suggestPairs`, `cutGuides`).
  - `currentJobId` — ID of the job to restore on next start (empty when there is none).
- Every operation opens a short-lived connection and executes under a process-wide lock. There are no
  migrations yet (schema version 1, created with `IF NOT EXISTS`).

### Job document fields

| Field | Meaning |
| --- | --- |
| `id` | `ID-XXXXXX` (or `DEMO-4CARD`) |
| `count` | Expected physical cards, 1–20 |
| `mode` | `single` (count 1) or `batch` |
| `fronts[]`, `backs[]` | Cards: `uid`, `side`, `num`, `image`, `thumb`, `label`/`sub`/`demo` (example only), `rot` (0/90/180/270), `uncertain`, `x`, `y`, `w`, `h` (normalized bed position) |
| `pairs[]` | `id`, `front` (front uid), `back` (back uid), `locked`, `suggested` |
| `qty` | Map pair id → copies (0–999, default 1) |
| `isDemo` | True only for the fictional example job |
| `layout` | Cards per sheet: 10, 8, 6, 4 or 2 |
| `printed` | True when the current plan was exported and nothing print-affecting changed since |
| `exportedPdf` | Absolute path of the last exported PDF |
| `createdAt`, `updatedAt` | ISO-8601 timestamps |

No other personal data is stored: no client name, address, phone, e-mail, notes, OCR text or biometric
templates exist in the model or database.

## Job IDs and lifecycle

- **Job ID:** `ID-` followed by 6 random uppercase letters/digits (`A–Z`, `0–9`), generated in
  `JobWorkflow.CreateNew` with a cryptographic RNG and re-rolled if it collides with a saved job. The
  example job uses the fixed ID `DEMO-4CARD`.
- **Fresh unsaved job:** a new empty job lives in memory only. It is written to SQLite on the first scan
  that adds cards, on **Save job**, by loading the demo or exporting; changing count or layout on an empty
  unsaved job does not create a database row.
- **Auto-persist:** every completed scan pass, pairing/lock/quantity/layout/rotate/delete change, settings
  change and export on a persisted job writes the job back immediately (no explicit Save required).
- **Open:** reads the row, cleans dangling pairs (cards that no longer exist, duplicates), regenerates
  demo files if missing, sets `currentJobId`.
- **Delete job:** removes the database row and the job folder (`jobs\<id>`). If it is the open job, the job
  stays on screen but is detached from the library (`currentJobId` cleared); saving it again re-adds it
  (for `DEMO-4CARD`, fixture files are regenerated first).
- **Clear saved jobs:** removes all rows and all safe job folders under `jobs\`. The open job stays usable
  in memory but is detached until saved again.
- **Delete failures:** if a file is locked by another process, the database row is removed first and the
  folder deletion is retried on a best-effort basis; the row never stays behind.

## Restart recovery

On startup `JobService`:

1. Creates a fresh in-memory job (`ID-XXXXXX`) with the default layout from settings.
2. Reads `currentJobId`; if it points to an existing row, restores that job (cleaning pair integrity and
   regenerating demo images when needed) and marks it saved.
3. If the pointer is empty, missing or corrupt, the app simply starts with the fresh job; a corrupt
   pointer can never prevent startup.
4. The UI always boots on the Scan page in an idle state and displays the restored job's contents
   (fronts, backs, pairs, quantities, layout, printed status and — when `printed && exportedPdf` — the
   compact "PDF exported earlier" bar). The active page is not persisted.

A scan interrupted by closing/killing the app leaves the job with the cards persisted from completed
passes (each pass is persisted as it completes); the operator can reopen the job and scan again.

## Logs

`logs\app.log` is a plain-text append-only file with timestamped lines: startup, which scanner source was
selected (`WIA` or the synthetic fixture), WebView2 initialisation errors, blocked navigations, bridge
error text, fatal errors. It never logs card images, OCR-style content or job card payloads, and it is
never uploaded. Review/delete it like any other local file if you need to scrub error details before
sharing a log.

## Privacy and security properties

- **Offline by design:** the frontend is served from a virtual host mapped to the local `wwwroot` folder;
  images are served from a second virtual host handled in-process; navigation to any other origin, new
  windows, downloads and browser permission prompts are blocked. No external URLs, fonts, scripts or
  trackers are referenced by the UI.
- **Narrow bridge:** JavaScript cannot read arbitrary files, launch processes or access COM. File paths
  remain on the C# side; the bridge only accepts validated parameters (IDs, enums, bounded numbers) and
  the data-host handler only serves `.png`/`.jpg`/`.jpeg` inside the requested job folder.
- **Local only:** job data lives under the data root and wherever the operator saves exported PDFs. There
  is no account, cloud sync or telemetry.
- **Not encrypted at rest:** scans, crops, thumbnails, the SQLite database, logs and exported PDFs are
  ordinary files protected by your Windows user-profile permissions. Use BitLocker / an encrypted volume
  and restrict Windows accounts if the cards are sensitive. Backups are plaintext copies.
- **Retention:** nothing is purged automatically. Deleting a job in the app removes its row and folder;
  deleting the data root (with the app closed) removes everything including settings, logs and the
  WebView2 profile. Exported PDFs saved elsewhere must be deleted separately.

## Backup and moving jobs

With the app closed:

1. Copy the whole data root (or at least `database\jobs.sqlite` and the `jobs\<id>` folders you need) to
   your backup location.
2. To restore, copy them back into `%LOCALAPPDATA%\Scanify` (or a folder selected with
   `SCANIFY_DATA_DIR`).

Card references inside a job (`cards/fronts/F1.png`, `thumbs/...`) are **relative to the job folder**, so
copies keep working after restore. `exportedPdf` is an absolute path: after moving data to another PC or
folder, the "PDF exported earlier" bar may point to an old location; export again to record a new path.
