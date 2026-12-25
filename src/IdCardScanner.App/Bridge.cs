using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;
using IdCardScanner.Core;
using IdCardScanner.Core.Contracts;
using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Services;
using Microsoft.Web.WebView2.Core;

namespace IdCardScanner.App;

/// <summary>An expected, user-facing failure returned to the UI as {ok:false, error:{code,message}}.</summary>
internal sealed class BridgeException : Exception
{
    public string Code { get; }
    public BridgeException(string code, string message) : base(message) { Code = code; }
}

/// <summary>
/// Narrow allowlisted bridge between the trusted local UI (https://scanify.local)
/// and the .NET services. Messages are JSON: { id, method, params }. Every method is
/// listed explicitly in DispatchAsync; unknown methods are rejected. Inputs are
/// validated in C# (types, ranges, allowlists) before reaching JobService.
/// </summary>
internal sealed class Bridge
{
    private readonly JobService _jobs;
    private readonly AppPaths _paths;
    private readonly Control _owner;
    private readonly CoreWebView2 _core;
    private readonly bool _devtools;
    private string? _lastExportDir;

    public Bridge(JobService jobs, AppPaths paths, Control owner, CoreWebView2 core, bool devtools)
    {
        _jobs = jobs;
        _paths = paths;
        _owner = owner;
        _core = core;
        _devtools = devtools;
    }

    // ---------- outbound messages ----------

    public void PostEvent(string name, object data) => Post(new { @event = name, data });

    private void Post(object payload)
    {
        var json = JsonDefaults.Serialize(payload);
        void Send()
        {
            try { _core.PostWebMessageAsJson(json); }
            catch (Exception ex) { AppLog.Write("Post failed: " + ex.Message); }
        }
        if (_owner.IsDisposed) return;
        if (_owner.InvokeRequired)
        {
            try { _owner.BeginInvoke(Send); } catch { /* window is closing */ }
        }
        else Send();
    }

    // ---------- inbound messages ----------

    public async void Handle(string json)
    {
        var id = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new BridgeException("BAD_REQUEST", "Message must be a JSON object.");
            id = Str(root, "id") ?? "";
            var method = Str(root, "method") ?? "";
            var hasParams = root.TryGetProperty("params", out var pEl) && pEl.ValueKind == JsonValueKind.Object;
            var p = hasParams ? pEl.Clone() : default;
            var data = await DispatchAsync(method, p);
            Post(new { id, ok = true, data });
        }
        catch (BridgeException bex)
        {
            Post(new { id, ok = false, error = new { code = bex.Code, message = bex.Message } });
        }
        catch (Exception ex)
        {
            AppLog.Write($"Bridge error: {ex}");
            Post(new { id, ok = false, error = new { code = "INTERNAL", message = "Unexpected error: " + ex.Message } });
        }
    }

    private static object Op((AppState State, OperationResult Result) r) => new { state = r.State, result = r.Result };

    private async Task<object> DispatchAsync(string method, JsonElement p)
    {
        switch (method)
        {
            // ---------- app ----------
            case "app.bootstrap":
            {
                await _jobs.RefreshScannerAsync();
                var state = _jobs.GetState();
                return new
                {
                    state,
                    app = new
                    {
                        version = typeof(Bridge).Assembly.GetName().Version?.ToString() ?? "1.0.0",
                        dataRoot = _paths.Root,
                        driver = _jobs.ScannerDriverName,
                        synthetic = _jobs.ScannerIsSynthetic,
                        devtools = _devtools
                    }
                };
            }
            case "app.themeChanged":
            {
                var theme = Str(p, "theme");
                if (theme is not ("system" or "light" or "dark")) throw new BridgeException("BAD_REQUEST", "Unknown theme.");
                _jobs.UpdateSettings(new AppSettingsPatch { Theme = theme });
                return new { ok = true };
            }
            case "app.state":
            {
                // Authoritative refresh (used when a scan loop finishes).
                return new { state = _jobs.GetState() };
            }
            case "app.revealDataFolder":
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.Root}\"") { UseShellExecute = true });
                return new { ok = true };
            }

            // ---------- job lifecycle ----------
            case "job.new": return Op(_jobs.NewJob());
            case "job.save": return Op(_jobs.SaveJob());
            case "job.open": return Op(_jobs.OpenJob(Required(p, "id")));
            case "job.delete": return Op(_jobs.DeleteJob(Required(p, "id")));
            case "jobs.clear": return Op(_jobs.ClearJobs());
            case "demo.load": return Op(_jobs.LoadDemo());
            case "job.setCount": return Op(_jobs.SetCount(Int(p, "count", 1, 20)));

            // ---------- cards / pairing ----------
            case "card.rotate":
                return Op(_jobs.RotateCard(Side(p), Required(p, "uid"), Int(p, "delta", -360, 360)));
            case "card.delete":
                return Op(_jobs.DeleteCard(Side(p), Required(p, "uid")));
            case "pair.cards":
                return Op(_jobs.PairCards(Required(p, "frontUid"), Required(p, "backUid")));
            case "pair.unpair":
                return Op(_jobs.Unpair(Required(p, "pairId")));
            case "pair.approve":
                return Op(_jobs.ApprovePair(Required(p, "pairId")));
            case "pair.unlock":
                return Op(_jobs.UnlockPair(Required(p, "pairId")));
            case "pair.changeSide":
                return Op(_jobs.ChangePairSide(Required(p, "pairId"), Side(p), OptStr(p, "uid") ?? ""));
            case "pair.approveAll":
                return Op(_jobs.ApproveAll(Bool(p, "allowUnpaired", false)));

            // ---------- quantities / layout ----------
            case "qty.set":
            {
                var value = Double(p, "value");
                return Op(_jobs.SetQty(Required(p, "pairId"), value));
            }
            case "layout.set": return Op(_jobs.SetLayout(Int(p, "layout", 2, 10)));

            // ---------- export ----------
            case "print.exportPdf":
            {
                var path = ChooseExportPath();
                var (state, result, export) = _jobs.ExportPdf(path);
                if (!result.Ok) throw new BridgeException(result.Code ?? "EXPORT_FAILED", result.Message ?? "The PDF could not be exported.");
                return new { state, result, export };
            }
            case "export.open":
            {
                var path = _jobs.RecordedExportPath() ?? throw new BridgeException("NOT_FOUND", "No exported PDF is recorded for this job.");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return new { ok = true };
            }
            case "export.reveal":
            {
                var path = _jobs.RecordedExportPath() ?? throw new BridgeException("NOT_FOUND", "No exported PDF is recorded for this job.");
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return new { ok = true };
            }

            // ---------- scanner ----------
            case "scanner.status":
            {
                await _jobs.RefreshScannerAsync();
                return new { state = _jobs.GetState() };
            }
            case "scan.start":
            {
                var side = Str(p, "side") == "back" ? "back" : "front";
                var (state, result) = _jobs.BeginScan(side);
                if (!result.Ok) throw new BridgeException(result.Code ?? "SCAN_FAILED", result.Message ?? "The scan could not be started.");
                return new { state, result };
            }
            case "scan.stop":
                return Op(_jobs.RequestStopScan());

            // ---------- settings ----------
            case "settings.update":
                return Op(_jobs.UpdateSettings(ReadSettingsPatch(p)));

            default:
                throw new BridgeException("UNKNOWN_METHOD", $"Unknown method: {method}");
        }
    }

    private string? ChooseExportPath()
    {
        // Automated tests bypass the native Save dialog; the PDF still goes to the job's exports folder.
        if (Environment.GetEnvironmentVariable("SCANIFY_TEST_EXPORT") == "1") return null;

        var state = _jobs.GetState();
        var initial = _lastExportDir;
        if (string.IsNullOrEmpty(initial) || !Directory.Exists(initial))
            initial = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        using var dlg = new SaveFileDialog
        {
            Title = "Export A4 PDF",
            Filter = "PDF document (*.pdf)|*.pdf",
            DefaultExt = "pdf",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"{state.Job.Id}-cards-{DateTime.Now:yyyyMMdd-HHmm}.pdf",
            InitialDirectory = initial
        };
        if (dlg.ShowDialog(_owner) != DialogResult.OK)
            throw new BridgeException("CANCELLED", "Export cancelled.");
        _lastExportDir = Path.GetDirectoryName(dlg.FileName);
        return dlg.FileName;
    }

    private static AppSettingsPatch ReadSettingsPatch(JsonElement p)
    {
        var patch = new AppSettingsPatch();
        if (p.ValueKind != JsonValueKind.Object) return patch;
        if (p.TryGetProperty("theme", out var theme) && theme.ValueKind == JsonValueKind.String)
        {
            var t = theme.GetString();
            if (t is "system" or "light" or "dark") patch.Theme = t;
        }
        if (p.TryGetProperty("defaultLayout", out var dl) && dl.ValueKind == JsonValueKind.Number && dl.TryGetInt32(out var layout))
            patch.DefaultLayout = layout;
        if (p.TryGetProperty("scannerDevice", out var sd) && sd.ValueKind == JsonValueKind.String)
            patch.ScannerDevice = (sd.GetString() ?? "").Trim();
        if (p.TryGetProperty("scanResolution", out var sr) && sr.ValueKind == JsonValueKind.Number && sr.TryGetInt32(out var res))
            patch.ScanResolution = res;
        if (p.TryGetProperty("colorMode", out var cm) && cm.ValueKind == JsonValueKind.String)
            patch.ColorMode = cm.GetString();
        if (p.TryGetProperty("repeatedScanning", out var rs) && rs.ValueKind is JsonValueKind.True or JsonValueKind.False)
            patch.RepeatedScanning = rs.GetBoolean();
        if (p.TryGetProperty("stopAfterEmpty", out var se) && se.ValueKind is JsonValueKind.True or JsonValueKind.False)
            patch.StopAfterEmpty = se.GetBoolean();
        if (p.TryGetProperty("flagAmbiguous", out var fa) && fa.ValueKind is JsonValueKind.True or JsonValueKind.False)
            patch.FlagAmbiguous = fa.GetBoolean();
        if (p.TryGetProperty("suggestPairs", out var sp) && sp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            patch.SuggestPairs = sp.GetBoolean();
        if (p.TryGetProperty("cutGuides", out var cg) && cg.ValueKind is JsonValueKind.True or JsonValueKind.False)
            patch.CutGuides = cg.GetBoolean();
        return patch;
    }

    // ---------- strict parameter readers ----------

    private static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string Required(JsonElement p, string name)
    {
        var v = Str(p, name);
        if (string.IsNullOrWhiteSpace(v) || v.Length > 128) throw new BridgeException("BAD_REQUEST", $"Missing or invalid parameter: {name}.");
        return v;
    }

    private static string? OptStr(JsonElement p, string name) => Str(p, name);

    private static string Side(JsonElement p)
    {
        var side = Str(p, "side");
        if (side is not ("front" or "back")) throw new BridgeException("BAD_REQUEST", "Parameter side must be 'front' or 'back'.");
        return side;
    }

    private static int Int(JsonElement p, string name, int min, int max)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v))
                return Math.Clamp(v, min, max);
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var sv))
                return Math.Clamp(sv, min, max);
        }
        throw new BridgeException("BAD_REQUEST", $"Missing or invalid parameter: {name}.");
    }

    private static double Double(JsonElement p, string name)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) && !double.IsNaN(v) && !double.IsInfinity(v)) return v;
            if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sv) && !double.IsNaN(sv) && !double.IsInfinity(sv)) return sv;
        }
        throw new BridgeException("BAD_REQUEST", $"Missing or invalid parameter: {name}.");
    }

    private static bool Bool(JsonElement p, string name, bool fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : fallback;
}
