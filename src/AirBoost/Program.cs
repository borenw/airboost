namespace AirBoost;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated helper mode: apply one registry job and exit. No window, no tray icon.
        int jobIndex = Array.IndexOf(args, "--run-job");
        if (jobIndex >= 0 && jobIndex + 1 < args.Length)
        {
            return BluetoothFixes.RunJobFromFile(args[jobIndex + 1]);
        }

        if (!SingleInstance.TryAcquire())
        {
            SingleInstance.SignalExisting();
            return 0;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        var settings = AppSettings.Load();
        bool startHidden = args.Contains("--minimized") || settings.StartMinimized;

        Application.ThreadException += (_, e) => ReportCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception);

        try
        {
            Application.Run(new MainForm(settings, startHidden));
        }
        finally
        {
            SingleInstance.Release();
        }

        return 0;
    }

    private static void ReportCrash(Exception? ex)
    {
        if (ex is null) return;
        MessageBox.Show(
            ex.ToString(),
            "AirBoost hit an unexpected error",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
