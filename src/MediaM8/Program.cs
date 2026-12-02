using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MediaM8;

internal static class Program
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    private static void Main(string[] commandLineArgs)
    {
        if (commandLineArgs.Length > 0 &&
            commandLineArgs[0] == EmbeddedRuntimeLicenses.VerifyArgument)
        {
            Environment.ExitCode = EmbeddedRuntimeLicenses.Verify(commandLineArgs);
            return;
        }

        _ = SetCurrentProcessExplicitAppUserModelID("Zeekroket.MediaM8");

        // Render native controls at the system DPI instead of bitmap scaling.
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (commandLineArgs.Length > 0 && commandLineArgs[0] == "--apply-portable-update")
        {
            ApplicationUpdater.ApplyPortableUpdate(commandLineArgs);
            return;
        }

        if (commandLineArgs.Length > 0 && commandLineArgs[0] == "--apply-installed-update")
        {
            ApplicationUpdater.ApplyInstalledUpdate(commandLineArgs);
            return;
        }

        var migrationWarnings = new List<string>();
        IDisposable storageLease;
        try
        {
            storageLease = StorageMigration.Open(AppPaths.Storage, migrationWarnings.Add);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Media M8 could not prepare its application data. No existing state was overwritten; some files may already be in data/. " +
                "Close all Media M8 copies, including older versions. Back up the application data and " +
                "resolve the reported storage problem before restarting.\n\n" + ex.Message,
                "Application data unavailable", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
            return;
        }

        using var sessionStorage = storageLease;
        ApplicationUpdater.CleanupAbandoned();

        using var logger = new SessionLogger(AppPaths.LogsDirectory);
        logger.Write($"Media M8 {AppInfo.Version} session started.");
        logger.Write($"Application path: {AppPaths.ApplicationDirectory}");
        logger.Write($"Data path: {AppPaths.DataDirectory}");
        logger.Write($"Mode: {(AppPaths.IsPortable ? "Portable" : "Installed")}");
        foreach (var warning in migrationWarnings)
            logger.Write(warning, "STORAGE");

        Application.ThreadException += (_, args) =>
        {
            logger.Write($"Unhandled UI exception: {args.Exception}", "ERROR");
            MessageBox.Show(
                $"Media M8 encountered an unexpected error.{Environment.NewLine}{Environment.NewLine}{args.Exception.Message}",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            logger.Write($"Unhandled exception: {args.ExceptionObject}", "ERROR");
        };

        logger.Write("Entering WinForms message loop.");
        var showUpdateComplete = PortableUpdateNotification.ShouldShow(commandLineArgs, AppPaths.IsPortable);
        using var queueStore = new QueueStore(AppPaths.QueuePath);
        Application.Run(new MainForm(logger, queueStore, showUpdateComplete));
        logger.Write("Media M8 session ended.");
    }
}
