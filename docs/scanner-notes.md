# Scanner notes

## Target device

**Canon PIXMA G2470** flatbed scanner (no automatic document feeder). Cards are placed face-down on the
glass, several at once if desired; the app scans the full usable bed on every pass, detects each card and
crops it.

## Integration: WIA automation (no TWAIN)

`WiaScannerSource` uses Windows Image Acquisition through late-bound COM (`Type.GetTypeFromProgID(
"WIA.DeviceManager")` and `dynamic`). It needs no interop assemblies, no COM references in the project and
no native SDK. JavaScript never sees COM: only the allowlisted bridge reaches the scanner code.

- **Discovery** (`DiscoverAsync`): enumerates `DeviceManager.DeviceInfos`, keeps entries of WIA type `1`
  (scanner) and returns the dynamic `DeviceID` and `Name`. Nothing is hardcoded (no USB path, no registry
  key). If WIA is missing or enumeration throws, the result is an explanatory error message instead of a
  crash.
- **Capabilities** (`GetCapabilitiesAsync`): connects to the chosen device, reads list properties on item
  1 when the driver exposes them (X resolution 6148, data type 6146 → `grayscale`/`color`, bed size from
  `Horizontal Bed Size` / `Vertical Bed Size` in 1/1000 inch), and falls back to 300 DPI grayscale when
  nothing is available.
- **Acquisition** (`AcquireAsync`): on a dedicated STA thread with a timeout (45 s for discovery/caps, 3
  min for transfer), connects to the device, sets data type, X/Y resolution, origin `(0,0)` and full-bed
  extent in pixels, then calls `item.Transfer("{B96B3CAF-0728-11D3-9D7B-0000F81EF32E}")` (PNG). The
  returned bytes, file path or WIA `ImageFile` (`SaveFile`) are written to the requested
  `scans\<fronts|backs>\scan-NNN.png`.
- **Failure text:** the innermost exception message is extracted and given operator-readable context
  (plus the COM `HRESULT` when applicable), rather than raw late-bound errors.
- **Cancellation:** the blocking driver calls run on a dedicated STA worker thread while the caller waits
  in 50 ms slices. **Stop** cancels the token: a wait in progress is abandoned promptly (a driver call
  already executing finishes on its background thread; its result is discarded), and cancellation is
  checked again after acquisition and at the top of every pass. A pass that was already being cropped may
  still be saved; cards from completed passes are kept and the final message reports how many. The loop is
  also bounded to 20 passes. Discovery/capability calls time out after 45 s and a transfer after 3 minutes.

### WIA property IDs used

| ID | Meaning | Use |
| --- | --- | --- |
| 6146 | `WiaIpaDataType` | 1 = grayscale, 2 = colour |
| 6148 / 6149 | X / Y resolution (DPI) | Set to 300 or 600; read list for capabilities |
| 6153 / 6154 | X / Y start position (pixels) | Set to 0 to scan the full bed |
| 6155 / 6156 | X / Y extent (pixels) | Full bed size in pixels at the selected DPI |

Why WIA and not TWAIN: WIA is the first choice in the specification, is present on stock Windows, and
Canon's G2470 driver installs a WIA driver. TWAIN would require a native DSM/data-source layer with
per-driver negotiation and is intentionally **not** implemented. If real-hardware validation shows WIA
cannot deliver reliable 300/600 DPI acquisition with this driver, TWAIN can be added behind the existing
`IScannerSource` interface without touching the scan loop, workflow or UI.

## Hardware validation status: PENDING

The WIA code is written against the documented WIA automation model. **It has not been run against a
physical Canon PIXMA G2470** — no scanner was available in the environment where the app was built. Real
hardware behaviour (driver property support, PNG transfer, bed extent reporting, multi-card scan quality)
is therefore unverified. Do not present synthetic test results as hardware validation.

### What has been verified (no scanner attached)

- With `SCANIFY_FAKE_SCANNER` unset, the app selects `WiaScannerSource`. Real discovery through
  `WIA.DeviceManager` finds zero scanner devices on the build PC. The app boots without errors, shows the
  **Scanner not available** notice (Check again, Load example), a `No scanner found` status pill, a
  disabled device dropdown (`No scanner detected`) in Settings, and `Scan fronts` explains the situation
  with a warning toast while the backend independently refuses `scan.start` with `NO_SCANNER`.
- The log records `Scanner source: WIA.`.
- **Load example** still works in this mode (fictional `DEMO-4CARD` job) without changing scanner status.
- 28/28 automated checks in this mode (`QA7` in `docs/testing-checklist.md`).

### Checklist for the first run on a real G2470

Run the app **without** `SCANIFY_FAKE_SCANNER` and with a data folder you can discard.

1. **Driver present:** Windows *Scanners & cameras* (or *Devices and Printers*) lists the Canon PIXMA
   G2470; the same PC can scan from Windows' own Scan app.
2. **Discovery:** start Scanify. The Scan page notice disappears, the scanner pill shows the device, and
   Settings → Scanner shows an enabled device dropdown naming the G2470 / WIA device. If nothing is found,
   click **Check again**; check `logs\app.log` for the WIA error text.
3. **Capabilities:** Settings shows resolutions and colour modes the driver reports (300 DPI grayscale is
   the default; 600 DPI and colour are optional). Any value not offered by the driver should not be
   selectable.
4. **One front:** new job, count 1, place one card face-down near the centre of the glass with the lid
   closed, click **Scan fronts**. Expected: pass 1 detects 1 card and shows it; because repeated scanning
   is on, the loop takes pass 2 → empty bed → automatic stop. Check the crop is upright ID-1, sharp, not
   cut off, and colours match the card.
5. **Multi-card full bed:** new job, count 4, place 4 cards spread out without touching, scan fronts. All
   4 should be detected, numbered left-to-right / top-to-bottom and cropped. Repeat with 1 card to verify a
   single-card job.
6. **Repeated passes / empty-bed stop:** with repeated scanning on, leave the glass loaded for one pass,
   remove everything, and let pass 2 confirm an empty bed; the scan must stop by itself. No
   `scan-002.png` for the empty pass should remain.
7. **Manual Stop:** click **Stop** during a pass; the scan stops after the in-flight pass and reports how
   many cards from completed passes were kept.
8. **Backs:** flip cards in place without rearranging, **Scan backs**, confirm 4 backs. Position suggestions
   should be close but are only suggestions — approve or correct them. Scan backs with fewer cards to see
   the count-mismatch warning.
9. **600 DPI / colour:** switch resolution to 600 (if offered) and colour mode (if offered); scan one front
   and confirm time, crop quality and memory are acceptable. Return to 300 DPI grayscale.
10. **Error handling:** open the lid, or interrupt/disable the scanner mid-scan; the UI must show a clear
    error toast and stay usable. Re-enable the device and use **Check again**.
11. **PDF:** approve a pair, set quantity 2, export; open the PDF, print duplex (long edge) at 100 % / "actual
    size" on A4, and confirm the back lines up with the front and card dimensions measure 85.60 × 53.98 mm.
12. **Log hygiene:** `logs\app.log` should contain source/event lines only — no card images or personal
    data.

Record date, Windows version, driver version, results and any deviations. If WIA transfer fails on the
G2470, capture the exact message/HRESULT and add a TWAIN `IScannerSource` or driver-specific property
handling rather than weakening the scan loop.

## Synthetic scanner (development / QA only)

`SyntheticScannerSource` is activated **only** when the environment variable `SCANIFY_FAKE_SCANNER=1`.
It is clearly identified everywhere:

- `ScannerIsSynthetic` / `scanner.synthetic = true`; the UI pill and Scan page notice label it *Synthetic
  test scanner* and state that it touches no hardware.
- `app.log` records `Scanner source: synthetic fixture (SCANIFY_FAKE_SCANNER=1).`
- It reports a 210 × 297 mm bed, resolutions 300/600 and modes grayscale/color, with device ID
  `synthetic-bed`.

What it does: renders a synthetic A4 bed with a neutral lid gradient/vignette/texture and draws real
fictional card artwork (generated by `DemoFixture` for the four fictional people) at spread-out positions
with small rotations. Each pass adds up to 4 cards according to the job's `ExpectedCount` (clamped 1–20),
i.e. pass 1 draws cards 0–3, pass 2 draws the next 4, and a pass after the expected count is reached draws
an **empty bed** — which exercises the real OpenCV detector, the real empty-bed stop, the crop/thumbnail
pipeline, pairing and export. It does not bypass detection or touch any scanner.

Never enable `SCANIFY_FAKE_SCANNER` for real operator work, and never treat its output as hardware
validation. To run without the fake scanner, clear the variable (`Remove-Item Env:SCANIFY_FAKE_SCANNER`)
before starting the app.

## No-scanner behaviour in the UI

With WIA selected and no device found (or WIA failing):

- Scan page: yellow **Scanner not available** notice with the backend message (*"No WIA scanner found.
  Connect your scanner (for example a Canon PIXMA G2470), install its driver and switch it on, then check
  again."*), **Check again** and **Load example** buttons. Top pill: `No scanner found`. `Scan fronts`
  is clickable and explains the problem as a warning; `Scan backs` stays disabled until fronts exist.
  Clicking rescan on an already loaded job warns before any confirmation or reset.
- Backend: `scan.start` returns `{ok:false, error:{code:"NO_SCANNER", message:<same text>}}`.
- Settings → Scanner: warning tag `Not connected`, the message, a disabled device dropdown with the single
  option `No scanner detected`, and **Check again**.
- After **Load example**, the example job opens on Pair with 4 fictional fronts/backs and 4 unlocked
  suggested pairs; scanner state stays unavailable until a real device appears and **Check again** is
  clicked.

## Troubleshooting (real hardware)

| Symptom | Things to check |
| --- | --- |
| No device found | USB cable/port (prefer direct port), scanner powered on, driver installed, scanner not claimed exclusively by another app (Canon IJ Scan Utility, Windows Scan), Windows Scan app works, then **Check again**. |
| `WIA is not available on this PC` | WIA service/Windows Image Acquisition components missing; re-register or repair Windows, install the Canon WIA driver. |
| Transfer times out or errors | Lower to 300 DPI grayscale, close other scanning software, check lid/lock, check `app.log` for the unwrapped COM message. |
| Crop looks wrong or cards missed | Cards must be flat, fully inside the glass with a small margin between them and from the bed edge, plain light background helps; avoid dark tablecloth showing around cards; check the "check" badges for flagged crops and rotate in Review. |
| First pass finds fewer cards than expected | Overlapping cards or cards too close to the bed edge can fail the size/aspect filters; separate them and rescan. |
