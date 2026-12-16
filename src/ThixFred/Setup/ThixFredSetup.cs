using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using MatDesktop;
using ThixFred.Controls;
using ThixFred.Core.Business;
using ThixFred.Core.Infrastructure;
using ThixFred.Core.Models;

namespace ThixFred.Setup;

/// <summary>
/// The Windows setup of ThixFred in MatDesktop's setup window (SETUP-01, SETUP-02): one window for install, update and
/// uninstall, 600 × 560, the footer with "Version x · channel" (SETUP-07). Install: Welcome (per user, no administrator
/// rights, where to: SETUP-03) → Options → Progress → Finish. Update: Welcome with the installed and the new version →
/// Progress → Finish. Uninstall: what goes and "Auch meine Einstellungen, Skripte und Themes löschen" (off) → Progress → Finish (SETUP-04). The work
/// (InstallService, business layer) runs on a background task and reports its steps; the window only steers and cannot be
/// closed halfway through.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ThixFredSetup
{
    /// <summary>Shows the assistant; <paramref name="finished"/> gets true when the program folder has to be removed after this process ended.</summary>
    public static void Run(bool isUninstall, Action<bool> finished)
    {
        var removeProgramFolder = false;
        var isUpdate = !isUninstall && InstallService.IsInstalled;
        var source = App.ExecutablePath;
        MatSetupWindow? window = null;
        window = Create(isUninstall, isUpdate, InstallService.InstalledVersion, InstallService.ProgramFolder, async run =>
        {
            void Report(string step) => run.Progress.Report(new MatSetupReport(step, MatSetupStepState.Done));
            try
            {
                if (isUninstall)
                {
                    removeProgramFolder = await Task.Run(() => InstallService.Uninstall(run.DeleteData, Report));
                    window!.Steps[^1].Text = UninstalledText(run.DeleteData);
                }
                else
                {
                    var choices = isUpdate ? null : Choices(run.Options);
                    await Task.Run(() => InstallService.Install(source, choices, Report));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(isUninstall ? "Uninstall failed" : "Setup failed", exception);
                throw new InvalidOperationException(F("{0}\n\nDetails stehen im Protokoll ({1}).", "{0}\n\nDetails are in the log ({1}).", exception.Message, AppPaths.LogDirectory), exception);
            }
        });

        window.Finished += (_, _) =>
        {
            if (window.StartNow)
            {
                InstallService.StartInstalled();
            }

            finished(removeProgramFolder);
        };
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// The window for install (or update) or uninstall, with what it shows decided here once: the mode, the installed
    /// version and the program folder. <paramref name="work"/> is the work of the Install, Update or Uninstall button.
    /// The self test and the snapshots pass work that touches nothing.
    /// </summary>
    public static MatSetupWindow Create(bool isUninstall, bool isUpdate, string? installedVersion, string programFolder, Func<MatSetupRun, Task> work)
    {
        var hotkey = HotkeyService.Display(HotkeyService.DefaultHotkey);
        var mode = isUninstall ? MatSetupMode.Uninstall : isUpdate ? MatSetupMode.Update : MatSetupMode.Setup;
        IReadOnlyList<MatSetupStep> steps = mode switch
        {
            MatSetupMode.Uninstall =>
            [
                MatSetupStep.Uninstall(T("Programm, Startmenü-Eintrag, Desktop-Verknüpfung und Autostart werden entfernt. Was in der MatCloud liegt, bleibt dort.", "The program, Start menu entry, desktop shortcut and autostart are removed. What is in MatCloud stays there.")),
            ],
            MatSetupMode.Update =>
            [
                MatSetupStep.Welcome(string.Empty, Note(T("Ein laufendes ThixFred wird beendet und danach wieder gestartet. Deine Einstellungen, Skripte und Themes bleiben erhalten.", "A running ThixFred is closed and started again afterwards. Your settings, scripts and themes are kept."))),
            ],
            _ =>
            [
                // SETUP-03: for the user, without administrator rights, and where to. The folder on a line of its own: wrapped
                // inside a sentence the path breaks after "C:".
                MatSetupStep.Welcome(
                    F("ThixFred ist dein Launcher: {0} öffnet ein Suchfeld – Programme starten und beenden, rechnen, >Befehle ausführen. Es läuft im Infobereich der Taskleiste.", "ThixFred is your launcher: {0} opens a search field – start and close programs, do math, run >commands. It runs in the notification area of the taskbar.", hotkey),
                    Note(F("Wird für dein Benutzerkonto installiert – ohne Administratorrechte – nach\n{0}", "Installed for your user account – without administrator rights – to\n{0}", programFolder))),
                MatSetupStep.WithOptions(null, [.. Options()]),
            ],
        };

        var finish = isUninstall
            ? MatSetupStep.Finish(UninstalledText(deleteData: false), offersStart: false)
            : MatSetupStep.Finish(F("ThixFred {0} ist installiert. Öffne es jederzeit mit {1} oder über das Symbol im Infobereich.", "ThixFred {0} is installed. Open it any time with {1} or from the icon in the notification area.", AppInfo.Version, hotkey));
        var version = isUninstall ? installedVersion ?? AppInfo.Version : AppInfo.Version;
        var window = new MatSetupWindow(new MatSetup(AppInfo.ProductName, version, AppInfo.Channel, mode, steps, work)
        {
            Logo = Ui.Logo,
            WordMark = WordMark(),
            InstalledVersion = installedVersion ?? T("eine ältere Version", "an older version"),
            Finish = finish,
            DeleteDataText = T("Auch meine Einstellungen löschen", "Also delete my settings"),
            DeleteDataDescription = T("Einstellungen, Skripte, Themes und Plugins auf diesem Computer. Ohne Haken bleiben sie für eine spätere Installation erhalten.", "Settings, scripts, themes and plugins on this computer. Unchecked, they are kept for a later installation."),
        });
        return window;
    }

    /// <summary>
    /// The switches of the Options step from the install options (installer.json, SETUP-08), each on as its default: the same
    /// questions MatLauncher asks before it installs quietly.
    /// </summary>
    internal static IEnumerable<MatSetupOption> Options()
    {
        var config = InstallerOptions.Config;
        if (config.Autostart is { } autostart)
        {
            yield return MatSetupOption.Autostart(T("Im Infobereich, ohne Fenster", "In the notification area, without a window")) with { IsOn = autostart.Default };
        }

        if (config.MinimizeToTray is { } tray)
        {
            yield return new MatSetupOption("tray", TrayBehavior.Title, TrayBehavior.Description, tray.Default);
        }

        if (config.DesktopShortcut is { } shortcut)
        {
            yield return MatSetupOption.DesktopShortcut(T("Ein Startmenü-Eintrag wird immer angelegt", "A Start menu entry is always created")) with { IsOn = shortcut.Default };
        }

        if (config.AutomaticUpdates is { } updates)
        {
            yield return MatSetupOption.AutomaticUpdates(T("Neue Versionen ohne Rückfrage, ThixFred startet danach neu", "New versions without asking, ThixFred restarts afterwards")) with { IsOn = updates.Default };
        }

        foreach (var type in config.FileTypes)
        {
            yield return new MatSetupOption(FileTypeKey + type.Extension, F("{0}-Dateien mit ThixFred öffnen", "Open {0} files with ThixFred", type.Extension), type.Name, type.Default);
        }
    }

    /// <summary>The answers of the Options step as install choices.</summary>
    internal static InstallChoices Choices(IReadOnlyDictionary<string, bool> options) => new(
        options.TryGetValue("shortcut", out var shortcut) ? shortcut : null,
        options.TryGetValue("autostart", out var autostart) ? autostart : null,
        options.TryGetValue("updates", out var updates) ? updates : null,
        InstallerOptions.Config.FileTypes.Where(type => options.GetValueOrDefault(FileTypeKey + type.Extension)).Select(type => type.Extension).ToList(),
        options.TryGetValue("tray", out var tray) ? tray : null);

    private const string FileTypeKey = "type:";

    /// <summary>The word mark of the title bar ("Thix" and "Fred" in the accent text) for the header of the setup.</summary>
    private static TextBlock WordMark()
    {
        var mark = new TextBlock { FontSize = MatTokens.Type.Fs2xl, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var fred = new Run("Fred");
        fred.Bind(TextElement.ForegroundProperty, mark.GetResourceObservable("Mat.AccentText"));
        mark.Inlines = [new Run("Thix"), fred];
        return mark;
    }

    /// <summary>A note under the text of a step, in the tint of information.</summary>
    private static InfoBar Note(string text)
    {
        var note = new InfoBar { Margin = new Avalonia.Thickness(0) };
        note.Show(text, InfoSeverity.Info);
        return note;
    }

    private static string UninstalledText(bool deleteData) =>
        deleteData ? T("Programm und Einstellungen wurden entfernt.", "The program and settings were removed.") : T("Das Programm wurde entfernt. Deine Einstellungen bleiben erhalten.", "The program was removed. Your settings are kept.");
}
