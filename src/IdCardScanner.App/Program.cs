using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Scanner;
using IdCardScanner.Infrastructure.Services;

namespace IdCardScanner.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowFatal(e.Exception);

        try
        {
            var paths = AppPaths.CreateDefault();
            AppLog.Init(paths.LogsDir);
            AppLog.Write("Starting Scanify.");

            var store = new SqliteStore(paths.DatabaseFile);
            var settings = new AppSettingsService(store);

            // The synthetic fixture scanner exists only for development / QA without hardware.
            var synthetic = Environment.GetEnvironmentVariable("SCANIFY_FAKE_SCANNER") == "1";
            IScannerSource scanner = synthetic ? new SyntheticScannerSource() : new WiaScannerSource();
            AppLog.Write(synthetic ? "Scanner source: synthetic fixture (SCANIFY_FAKE_SCANNER=1)." : "Scanner source: WIA.");

            var jobs = new JobService(paths, store, settings, scanner);
            Application.Run(new MainWindow(paths, jobs));
        }
        catch (Exception ex)
        {
            ShowFatal(ex);
        }
    }

    private static void ShowFatal(Exception ex)
    {
        AppLog.Write("Fatal: " + ex);
        MessageBox.Show(
            "Scanify could not start.\r\n\r\n" + ex.Message +
            "\r\n\r\nIf this keeps happening, check the log in %LOCALAPPDATA%\\Scanify\\logs.",
            "Scanify", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
