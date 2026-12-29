using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace ThixGit;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup.
    /// The application ends through "Beenden" (tray / menu bar) – when its window closes only with "Anwendung ins Tray minimieren" off
    /// (TrayBehavior).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // "Jetzt neu starten" of the setting Language: wait until the old process has ended (it is the first instance then)
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // git's credential helper ("ThixGit --credential-helper get|store|erase", git's credential protocol on stdin, THIXGIT_ASKPASS_PIPE set):
        // ask the running app which account answers this protocol/host/port – no UI, no log, always exit code 0 (CredentialService).
        if (ThixGit.Core.Infrastructure.AskpassPipe.IsCredentialHelperInvocation(args))
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            return ThixGit.Core.Infrastructure.AskpassPipe.RunCredentialHelper(args, input, output);
        }

        // git's / ssh's askpass (GIT_ASKPASS = SSH_ASKPASS = this program, the prompt as the only argument, THIXGIT_ASKPASS_PIPE set):
        // ask the running app through the pipe, print the answer – no UI, no log, nothing else (CredentialService, AskpassPipe).
        if (ThixGit.Core.Infrastructure.AskpassPipe.IsInvocation(args))
        {
            using var output = Console.OpenStandardOutput();
            return ThixGit.Core.Infrastructure.AskpassPipe.RunClient(args, output);
        }

        // git's sequence editor of an interactive rebase ("ThixGit --sequence-editor <plan> <todo>"): copy the plan, no UI, nothing else.
        if (args.Length > 0 && args[0] == ThixGit.Core.Business.InteractiveRebase.SequenceEditorArgument)
        {
            return ThixGit.Core.Business.InteractiveRebase.RunSequenceEditor(args);
        }

        // First of all: no error ends ThixGit without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        ThixGit.Core.Infrastructure.ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(ThixGit.Core.Infrastructure.AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "thixgit-snapshot" : "thixgit-self-test", Guid.NewGuid().ToString("N")));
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
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off: an ordinary app in the Dock.
            // DisableDefaultApplicationMenuItems: the menu of the program has its own items in German (ausblenden, beenden …), MatAppMenu.
            // Here and not with UseMatAppMenu(): Avalonia keeps only the last MacOSPlatformOptions, the two would undo each other.
            .With(new MacOSPlatformOptions { ShowInDock = !ThixGit.Core.Business.SettingsService.Get().MinimizeToTray, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
