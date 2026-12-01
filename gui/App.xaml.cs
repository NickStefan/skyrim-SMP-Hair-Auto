using System.IO;
using System.Windows;

namespace SmpHairAuto;

/// <summary>
/// Any error the window does not handle is written to a crash log (%LOCALAPPDATA%\SMPHairAuto\logs) and shown in a dialog
/// that says where the log is, instead of the window silently disappearing.
/// </summary>
public partial class App : Application
{
    public static string LogsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMPHairAuto", "logs");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, ev) => { Report(ev.Exception, fatal: false); ev.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => { if (ev.ExceptionObject is Exception ex) Report(ex, fatal: true); };
        TaskScheduler.UnobservedTaskException += (_, ev) => { Report(ev.Exception, fatal: false); ev.SetObserved(); };
        base.OnStartup(e);
    }

    /// <summary>Writes the crash log; returns its path (or why it could not be written).</summary>
    public static string WriteLog(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(LogsDir);
            string p = Path.Combine(LogsDir, $"crash-SMPHairAuto-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(p, $"SMP Hair Auto {SmpHairAuto.MainWindow.Version}{Environment.NewLine}{DateTime.Now:O}{Environment.NewLine}" +
                                 $"Started as: {Environment.CommandLine}{Environment.NewLine}{Environment.NewLine}{ex}");
            return p;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "(the log could not be written: " + e.Message + ")"; }
    }

    private static void Report(Exception ex, bool fatal)
    {
        string log = WriteLog(ex);
        string msg = $"SMP Hair Auto hit an error{(fatal ? " and has to close" : "")}:{Environment.NewLine}{Environment.NewLine}" +
                     $"{ex.GetType().Name}: {ex.Message}{Environment.NewLine}{Environment.NewLine}Details: {log}{Environment.NewLine}" +
                     "Please include that file when reporting the problem.";
        try { MessageBox.Show(msg, "SMP Hair Auto - error", MessageBoxButton.OK, MessageBoxImage.Error); }
        catch (InvalidOperationException) { }
    }
}
