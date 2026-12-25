# Build it yourself

The main project folder includes a ready-to-run portable **`Scanify.exe`** (self-contained single file,
x64, ~91 MB). You can double-click it without installing anything or building. The rest of this guide
explains how to build, test and rebuild that standalone exe from source on Windows.

## 1. What you need

**To run `Scanify.exe`:**

1. **Windows 10 (1809+) or Windows 11, x64.**
2. **Microsoft Edge WebView2 Evergreen Runtime.** It ships with current Windows 10/11 and recent
   Microsoft Edge. If it is missing, install the Evergreen Runtime from Microsoft.
3. **(Optional) scanner driver.** For real scanning, install the WIA driver for your Canon PIXMA G2470
   and confirm it appears under *Windows Settings → Bluetooth & devices → Scanners & cameras* (or
   *Devices and Printers*). Without a scanner the app still runs and shows the "Scanner not available"
   notice with **Check again** and **Load example** — or just click **Load example** to try the workflow.

**To build from source, additionally:**

4. **.NET 11 SDK** (includes the Windows Desktop runtime). Verify in a new PowerShell window:
   ```powershell
   dotnet --info
   ```
   The SDK version must be `11.x`. If you only have an older SDK, install .NET 11 from
   <https://dotnet.microsoft.com/download>.
5. Internet access for the first NuGet restore. Runtime use needs no internet.

## 2. Get the source

Extract the source folder/ZIP anywhere outside `%LOCALAPPDATA%\Scanify`. Open PowerShell in the
`project` folder (the one containing `IdCardScanner.sln`).

## 3. Restore, build, test

```powershell
dotnet restore IdCardScanner.sln
dotnet build IdCardScanner.sln -c Debug
dotnet test IdCardScanner.sln -c Debug
```

Expected: the build succeeds with no warnings/errors and the test run reports **118 passed, 0 failed**
(about 40–80 seconds; the detector tests create synthetic beds with OpenCV).

The solution contains four projects:

| Project | Target | Role |
| --- | --- | --- |
| `src\IdCardScanner.Core` | `net11.0` | Models, workflow rules, pairing, print planner, contracts |
| `src\IdCardScanner.Infrastructure` | `net11.0-windows` | WIA/synthetic scanner, OpenCV detection, SQLite, PDF export, job service |
| `src\IdCardScanner.App` | `net11.0-windows` (WinExe) | WinForms + WebView2 host, JS↔.NET bridge, `wwwroot` frontend |
| `tests\IdCardScanner.Tests` | `net11.0-windows` | xUnit tests |

The internal project names are still `IdCardScanner.*`; the built executable, window, product, icon
and data folder are named **Scanify**.

## 4. Run

Easiest — double-click **`Scanify.exe`** in the `project` folder. It is a portable single file: copy it
anywhere (for example to the Desktop or a USB stick) and run it by itself.

Or run the Debug build from source:

```powershell
dotnet run --project src\IdCardScanner.App\IdCardScanner.App.csproj -c Debug
```

or start the built executable directly:

```text
src\IdCardScanner.App\bin\Debug\net11.0-windows\Scanify.exe
```

The window opens on the **Scan** page with a fresh job. With a scanner attached and its WIA driver
installed, place cards face-down on the glass and click **Scan fronts**; with no scanner, use **Load
example** to try the workflow, or connect the scanner and click **Check again**.

Runtime data is written to `%LOCALAPPDATA%\Scanify` (override with `SCANIFY_DATA_DIR`). Nothing is
written into the folder you run `Scanify.exe` from; source builds only add build output under
`bin`/`obj`. The first launch of the standalone exe extracts its bundled components into a temporary
folder maintained by .NET, so it takes a few seconds longer than later launches.

## 5. Try it without hardware

- **Fictional example job:** click **Load example** in the "Scanner not available" notice on the Scan page
  (or the same button on the Pair page). It creates `DEMO-4CARD` with four clearly fictional people
  (AMINA BENALI, KARIM MANSOUR, SARA BOUAZZA, NABIL KHELLAF; card numbers start with `DEMO-`), shuffled
  backs and suggested pairs that the operator must review and approve. It is labelled as an example
  throughout the UI.
- **Synthetic scanner (QA / development only):** start the app in a shell where
  `$env:SCANIFY_FAKE_SCANNER = '1'` before running. The scanner is then a synthetic fixture that draws
  cards onto a full A4 bed (up to 4 per pass, empty on a later pass) so the real detection, crop, pairing
  and print pipeline can be exercised. It is clearly labelled *Synthetic test scanner* in the scanner pill
  and Scan page notice, and `app.log` records `Scanner source: synthetic fixture`. **Do not use this mode
  for real operator work.**

## 6. Build the portable standalone exe

The standalone `Scanify.exe` in the project root is built by:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build-standalone.ps1
```

What the script does:

1. Runs `dotnet publish src\IdCardScanner.App\IdCardScanner.App.csproj -c Release -r win-x64
   --self-contained true -o artifacts\standalone\win-x64` with `PublishSingleFile=true`,
   `IncludeNativeLibrariesForSelfExtract=true`, `IncludeAllContentForSelfExtract=true` and
   `EnableCompressionInSingleFile=true`.
2. Produces one file, `artifacts\standalone\win-x64\Scanify.exe`, containing the .NET runtime, the
   OpenCV native libraries, SQLite, PDFsharp, WebView2 loader, the app icon and the `wwwroot` UI.
3. Copies it over `.\Scanify.exe` in the project root and prints its size and SHA-256.

Use `-StageOnly` to skip overwriting `.\Scanify.exe`. The output is a single file with no installer
and no side-by-side DLLs. Because `wwwroot` and native libraries are bundled for single-file
extraction, the first launch unpacks them under the user's temporary folder and needs a few extra
seconds; the Microsoft Edge WebView2 Runtime is still required on the target PC.

## 7. Regenerate the app icon

The icon is generated from code by `tools\make-icon.ps1` (Windows PowerShell 5.1 + `System.Drawing`):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\make-icon.ps1
```

It draws the flat blue Adobe-style tile with white "Sc" centred by its actual ink bounds (no shadows,
glows or sheen), then writes PNG/ICO assets into `artifacts\icon\` and `wwwroot\assets\img\`, the EXE
resource `src\IdCardScanner.App\Assets\scanify.ico`, and the in-app logo PNGs. Rebuild the app or the
standalone exe after regenerating the icon.

## 8. Create a source-only ZIP

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\source-zip.ps1
```

The script stages the source into `Scanify-Source\`, excludes `bin/`, `obj/`, `publish/`, `artifacts/`,
`.vs/`, `dist/`, databases, logs, PDFs, binaries and archives, zips it into `dist\`, then re-opens the
archive and fails if any excluded folder or file type (including `Scanify.exe`) slipped in.

## 9. Troubleshooting

| Symptom | Fix |
| --- | --- |
| `dotnet` is not recognized | Install the .NET 11 SDK and open a new terminal. |
| `NETSDK1045` / unsupported target framework | You have an older SDK; install .NET 11. |
| NuGet restore fails | Check internet/proxy on first restore; run `dotnet restore IdCardScanner.sln` explicitly. |
| Window does not open / "could not start" message | Install or repair the WebView2 Evergreen Runtime; check `%LOCALAPPDATA%\Scanify\logs\app.log`. |
| Standalone exe takes a long time on first launch | The single-file host is extracting bundled runtime/native/UI files to the temp folder once; later launches reuse them. |
| "No WIA scanner found…" | Connect the scanner, install its WIA driver, switch it on, wait for Windows to recognize it, then click **Check again**. USB cable/port and driver are the usual causes. |
| Scanner found but scan fails | Close Canon's own scanning utility, check the cable, confirm 300/600 DPI is supported, try grayscale, and read the error toast text (also logged in `app.log`). |
| Export does not open a Save dialog | The Save dialog is skipped only when `SCANIFY_TEST_EXPORT=1` is set in the environment; remove it. |
| "Nothing to export" | Approve at least one pair, set its quantity above 0, and unlock the job by approving pairs (quantity inputs only apply to locked pairs). |
| Want a clean start | Close the app and delete `%LOCALAPPDATA%\Scanify` (or your `SCANIFY_DATA_DIR`). This deletes saved jobs, settings and logs permanently. |
| Removing the example job | Open **Saved jobs**, delete `DEMO-4CARD` with the confirmation (or clear saved jobs); it can be recreated at any time via **Load example**. |

## 10. Reset settings / environment variables

- `SCANIFY_DATA_DIR` — use a different data folder (for example a USB stick or a test folder).
- `SCANIFY_DEVTOOLS=1` — enables WebView2 DevTools and the context menu for UI debugging. Leave unset for
  normal use.
- `SCANIFY_FAKE_SCANNER=1` — synthetic scanner (development/QA only).
- `SCANIFY_TEST_EXPORT=1` — export into the job's `exports\` folder without a Save dialog (QA only).
- `SCANIFY_CDP_PORT` — exposes the DevTools protocol on localhost for automated QA (diagnostics only; do
  not set it for operator use).

Set a variable only for the current PowerShell session with `$env:NAME = 'value'`; remove it with
`Remove-Item Env:NAME`.
