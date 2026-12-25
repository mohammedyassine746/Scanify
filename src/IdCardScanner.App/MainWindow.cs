using IdCardScanner.Core.Contracts;
using IdCardScanner.Infrastructure.Export;
using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace IdCardScanner.App;

/// <summary>
/// Desktop window: a single WebView2 control that hosts the trusted local UI from the
/// virtual host https://scanify.local. The WebView is locked down:
///   - only https://scanify.local may be navigated to; external navigation, new
///     windows, downloads and permission prompts are blocked;
///   - devtools and the context menu stay disabled unless SCANIFY_DEVTOOLS=1;
///   - job images are served through a dedicated, path-checked handler on
///     https://scanify-data.local (card crops and thumbnails only).
/// </summary>
public sealed class MainWindow : Form
{
    private const string AppHost = "scanify.local";
    private const string DataHost = "scanify-data.local";

    private readonly AppPaths _paths;
    private readonly JobService _jobs;
    private readonly WebView2 _webView = new();
    private Bridge? _bridge;
    private bool _initialized;

    public MainWindow(AppPaths paths, JobService jobs)
    {
        _paths = paths;
        _jobs = jobs;

        Text = "Scanify — ID Card Scanner";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 960);
        MinimumSize = new Size(1080, 720);
        BackColor = Color.FromArgb(0xF3, 0xF1, 0xED);
        AutoScaleMode = AutoScaleMode.Dpi;

        _webView.Dock = DockStyle.Fill;
        _webView.DefaultBackgroundColor = Color.FromArgb(0xF3, 0xF1, 0xED);
        Controls.Add(_webView);

        Shown += async (_, _) => await InitializeAsync();
        FormClosing += (_, _) =>
        {
            try { _jobs.RequestStopScan(); } catch { /* closing anyway */ }
        };
    }

    private async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            var devtools = Environment.GetEnvironmentVariable("SCANIFY_DEVTOOLS") == "1";
            var options = new CoreWebView2EnvironmentOptions();

            // QA hook: forward a remote debugging port to the WebView2 browser process.
            var cdp = Environment.GetEnvironmentVariable("SCANIFY_CDP_PORT");
            if (!string.IsNullOrWhiteSpace(cdp) && int.TryParse(cdp, out var port) && port is > 0 and < 65536)
                options.AdditionalBrowserArguments = $"--remote-debugging-port={port}";

            var env = await CoreWebView2Environment.CreateAsync(null, _paths.WebViewDir, options);
            await _webView.EnsureCoreWebView2Async(env);
            var core = _webView.CoreWebView2;

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!File.Exists(Path.Combine(wwwroot, "index.html")))
                throw new DirectoryNotFoundException("The user interface files (wwwroot) are missing next to the application.");

            // Trusted UI is served only from this virtual host; it never touches the network.
            core.SetVirtualHostNameToFolderMapping(AppHost, wwwroot, CoreWebView2HostResourceAccessKind.DenyCors);

            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = devtools;
            s.AreDevToolsEnabled = devtools;
            s.IsStatusBarEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = devtools;
            s.IsZoomControlEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsBuiltInErrorPageEnabled = false;
            s.IsPinchZoomEnabled = false;

            _bridge = new Bridge(_jobs, _paths, this, core, devtools);
            _jobs.ScanProgressChanged += progress => _bridge?.PostEvent("scan", progress);

            core.AddWebResourceRequestedFilter($"https://{DataHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.WebMessageReceived += (_, e) =>
            {
                try { _bridge?.Handle(e.WebMessageAsJson); }
                catch (Exception ex) { AppLog.Write("WebMessage handler: " + ex); }
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!IsAppUri(e.Uri))
                {
                    e.Cancel = true;
                    AppLog.Write("Blocked navigation to " + e.Uri);
                }
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; };
            core.DownloadStarting += (_, e) => { e.Cancel = true; };
            core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; };
            core.ScriptDialogOpening += (_, e) => { e.Accept(); };

            core.Navigate($"https://{AppHost}/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowStartupError("Microsoft Edge WebView2 Runtime is not installed on this PC.\r\n\r\n" +
                             "Install the Evergreen WebView2 Runtime from Microsoft, then start Scanify again.");
            Close();
        }
        catch (Exception ex)
        {
            AppLog.Write("WebView2 initialisation failed: " + ex);
            ShowStartupError("The application window could not be initialised.\r\n\r\n" + ex.Message);
            Close();
        }
    }

    private static bool IsAppUri(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        string.Equals(u.Host, AppHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Serves job images to the UI from https://scanify-data.local/jobs/&lt;jobId&gt;/&lt;relative&gt;.
    /// Only card crops and thumbnails inside the job folder are served; everything
    /// else (database, exports, other folders, path traversal) is rejected.
    /// </summary>
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var core = _webView.CoreWebView2;
        CoreWebView2WebResourceResponse Fail(int code, string reason) =>
            core.Environment.CreateWebResourceResponse(new MemoryStream(), code, reason, "Cache-Control: no-store");
        try
        {
            var uri = new Uri(e.Request.Uri);
            if (!string.Equals(uri.Host, DataHost, StringComparison.OrdinalIgnoreCase)) { e.Response = Fail(403, "Forbidden"); return; }

            var segments = uri.AbsolutePath.TrimStart('/').Split('/', 3);
            if (segments.Length < 3 || segments[0] != "jobs") { e.Response = Fail(404, "Not Found"); return; }

            var jobId = Uri.UnescapeDataString(segments[1]);
            var relative = Uri.UnescapeDataString(segments[2]);
            var ext = Path.GetExtension(relative).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg")) { e.Response = Fail(404, "Not Found"); return; }

            string? full;
            try { full = PdfExporter.ResolveInsideJob(_paths.JobDir(jobId), relative); }
            catch { full = null; }
            if (full == null || !File.Exists(full)) { e.Response = Fail(404, "Not Found"); return; }

            var bytes = File.ReadAllBytes(full);
            var mime = ext == ".png" ? "image/png" : "image/jpeg";
            e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(bytes), 200, "OK",
                $"Content-Type: {mime}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        }
        catch (Exception ex)
        {
            AppLog.Write("Resource handler error: " + ex.Message);
            try { e.Response = Fail(500, "Error"); } catch { /* response already set */ }
        }
    }

    private void ShowStartupError(string message)
    {
        AppLog.Write("Startup error shown: " + message);
        MessageBox.Show(this, message, "Scanify", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
