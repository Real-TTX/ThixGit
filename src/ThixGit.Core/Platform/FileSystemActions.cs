using System.Diagnostics;
using ThixGit.Core.Business;

namespace ThixGit.Core.Platform;

/// <summary>
/// What the system opens for ThixGit: a web address in the browser, a folder in Explorer / Finder, a file with its program. Only
/// the business layer and the app's start-up call these.
/// </summary>
internal static class FileSystemActions
{
    /// <summary>Tests see what would happen instead of the system doing it (verb, target).</summary>
    internal static Action<string, string>? ForTests { get; set; }

    /// <summary>Opens a web address or a file with the program the system has for it.</summary>
    public static void Open(string pathOrUrl)
    {
        if (ForTests is { } test)
        {
            test("open", pathOrUrl);
            return;
        }

        var startInfo = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { pathOrUrl }, UseShellExecute = false }
            : OperatingSystem.IsLinux()
                ? new ProcessStartInfo("xdg-open") { ArgumentList = { pathOrUrl }, UseShellExecute = false }
                : new ProcessStartInfo(pathOrUrl) { UseShellExecute = true };
        Process.Start(startInfo)?.Dispose();
    }

    /// <summary>Shows a file or folder selected in its folder (Explorer, Finder).</summary>
    public static void Reveal(string path)
    {
        if (ForTests is { } test)
        {
            test("reveal", path);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{path}\"", UseShellExecute = false })?.Dispose();
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", path }, UseShellExecute = false })?.Dispose();
            return;
        }

        Open(Path.GetDirectoryName(path) ?? path);
    }

    /// <summary>Starts a program with its arguments (macOS: an app by name or bundle goes through "open -a").</summary>
    public static void Start(string program, string arguments)
    {
        if (ForTests is { } test)
        {
            test("start", $"{program} {arguments}".Trim());
            return;
        }

        if (OperatingSystem.IsMacOS() && (program.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || !program.Contains('/')))
        {
            var open = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, ArgumentList = { "-a", program } };
            if (arguments.Length > 0)
            {
                open.ArgumentList.Add("--args");
                foreach (var argument in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    open.ArgumentList.Add(argument);
                }
            }

            Process.Start(open)?.Dispose();
            return;
        }

        Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = OperatingSystem.IsWindows() })?.Dispose();
    }

    /// <summary>
    /// Opens a terminal in <paramref name="folder"/>: Windows – Windows Terminal (<c>wt.exe -d</c>) when it is installed, else PowerShell in the
    /// folder; macOS – Terminal.app (<c>open -a Terminal</c>); Linux – the terminal of the desktop.
    /// </summary>
    public static void OpenTerminal(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            if (FindWindowsTerminal() is { } terminal)
            {
                if (ForTests is { } test)
                {
                    test("terminal", $"wt -d {folder}");
                    return;
                }

                Process.Start(new ProcessStartInfo(terminal) { ArgumentList = { "-d", folder }, UseShellExecute = false })?.Dispose();
                return;
            }

            if (ForTests is { } powershellTest)
            {
                powershellTest("terminal", $"powershell {folder}");
                return;
            }

            Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoExit" }, WorkingDirectory = folder, UseShellExecute = true })?.Dispose();
            return;
        }

        if (ForTests is { } other)
        {
            other("terminal", OperatingSystem.IsMacOS() ? $"Terminal {folder}" : $"x-terminal-emulator {folder}");
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-a", "Terminal", folder }, UseShellExecute = false })?.Dispose();
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            LinuxApp.StartTerminal(folder);
        }
    }

    /// <summary>Windows Terminal's launcher: the app execution alias in the user's WindowsApps folder or wt.exe on the PATH (null: not installed).</summary>
    private static string? FindWindowsTerminal()
    {
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (File.Exists(alias))
        {
            return alias;
        }

        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(folder.Trim(), "wt.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // a broken PATH entry: skip it
            }
        }

        return null;
    }
}
