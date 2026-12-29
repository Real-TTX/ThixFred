using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace ThixFred;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup.
    /// The application ends through "Beenden" (tray / menu bar) – when its settings window closes only with "Anwendung ins Tray minimieren"
    /// off (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // "Jetzt neu starten" of the setting Language: the new process waits until the old one has ended (MatRestart).
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // First of all: no error ends ThixFred without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        ThixFred.Core.Infrastructure.ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(ThixFred.Core.Infrastructure.AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "thixfred-snapshot" : "thixfred-self-test", Guid.NewGuid().ToString("N")));
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // "Anwendung ins Tray minimieren" on: a launcher lives in the menu bar, the launcher comes and goes with the shortcut and the Dock
            // shows ThixFred only while its settings window is open (TrayBehavior); off: an ordinary app in the Dock;
            // the menu of the program has its own items in German (ausblenden, beenden …: MatAppMenu reads DisableDefaultApplicationMenuItems; no
            // UseMatAppMenu, Avalonia keeps only the last options of a type)
            .With(new MacOSPlatformOptions { ShowInDock = !ThixFred.Core.Business.SettingsService.Get().MinimizeToTray, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
