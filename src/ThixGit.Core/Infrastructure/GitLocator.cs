using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Finds the git program: the path in the settings (<see cref="Models.AppSettings.GitPath"/>) → PATH → the usual places (Windows: Git for
/// Windows in Program Files or %LOCALAPPDATA%\Programs, ThixGit's own MinGit in &lt;data&gt;\git; macOS: /usr/bin/git only when the Xcode
/// command line tools are installed – else that stub would only ask to install them –, Homebrew, /usr/local). Git older than
/// <see cref="MinimumVersion"/> counts as missing (with the reason).
/// </summary>
public static partial class GitLocator
{
    public static readonly Version MinimumVersion = new(2, 30);

    private static readonly object Gate = new();
    private static bool _located;
    private static GitInstallation? _current;
    private static string? _missingReason;

    /// <summary>The git ThixGit uses (located at the first need); null = none usable (<see cref="MissingReason"/> says why).</summary>
    public static GitInstallation? Current
    {
        get
        {
            lock (Gate)
            {
                if (!_located)
                {
                    LocateLocked();
                }

                return _current;
            }
        }
    }

    /// <summary>Why no git is usable (German), null when one is.</summary>
    public static string? MissingReason
    {
        get
        {
            _ = Current;
            return _missingReason;
        }
    }

    /// <summary>ThixGit's own MinGit (Windows): &lt;data&gt;\git.</summary>
    public static string MinGitFolder => Path.Combine(AppPaths.DataDirectory, "git");

    /// <summary>Looks again (after the settings changed or MinGit was installed).</summary>
    public static GitInstallation? Locate()
    {
        lock (Gate)
        {
            LocateLocked();
            return _current;
        }
    }

    /// <summary>Tests: use exactly this git (null = locate again at the next need).</summary>
    internal static void UseForTests(GitInstallation? installation)
    {
        lock (Gate)
        {
            _current = installation;
            _located = installation is not null;
            _missingReason = null;
        }
    }

    private static void LocateLocked()
    {
        _located = true;
        _current = null;
        _missingReason = null;
        var reasons = new List<string>();
        var settingsPath = SettingsStore.Read().GitPath;
        var candidates = Candidates(settingsPath, System.Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
            System.Environment.GetEnvironmentVariable("ProgramFiles"), System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
            MinGitFolder, HasXcodeTools);
        if (!string.IsNullOrWhiteSpace(settingsPath) && candidates.All(candidate => candidate.Source != "settings"))
        {
            reasons.Add(F("Den in den Einstellungen gewählten Git-Pfad „{0}“ gibt es nicht.", "The Git path chosen in the settings, “{0}”, does not exist.", settingsPath));
        }

        foreach (var (path, source) in candidates)
        {
            var version = ReadVersion(path);
            if (version is null)
            {
                reasons.Add(F("{0} antwortet nicht wie Git.", "{0} does not answer like Git.", path));
                continue;
            }

            if (version < MinimumVersion)
            {
                reasons.Add(F("Git {0} in {1} ist zu alt (mindestens {2}).", "Git {0} in {1} is too old (at least {2}).", version, path, MinimumVersion));
                continue;
            }

            _current = new GitInstallation(path, version, source);
            Log.Info($"git {version} from {source}: {path}");
            return;
        }

        if (OperatingSystem.IsMacOS() && !HasXcodeTools())
        {
            reasons.Add(T("Die Xcode-Befehlszeilenwerkzeuge fehlen (xcode-select --install).", "The Xcode command line tools are missing (xcode-select --install)."));
        }

        _missingReason = reasons.Count == 0 ? T("Git wurde auf diesem Computer nicht gefunden.", "Git was not found on this computer.") : T("Git wurde nicht gefunden: ", "Git was not found: ") + string.Join(" ", reasons.Distinct());
        Log.Warning(_missingReason);
    }

    /// <summary>The places to try, in order, that exist (path, source: settings, PATH, Program Files, LocalAppData, MinGit, Xcode, Homebrew, /usr/local).</summary>
    internal static IReadOnlyList<(string Path, string Source)> Candidates(string? settingsPath, string? pathVariable, bool windows, bool mac,
        string? programFiles, string? localAppData, string minGitFolder, Func<bool> hasXcodeTools, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var executable = windows ? "git.exe" : "git";
        var list = new List<(string Path, string Source)>();

        void Add(string? path, string source)
        {
            if (string.IsNullOrWhiteSpace(path) || !exists(path))
            {
                return;
            }

            if (!list.Any(entry => string.Equals(entry.Path, path, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            {
                list.Add((path, source));
            }
        }

        if (!string.IsNullOrWhiteSpace(settingsPath))
        {
            var chosen = settingsPath.Trim().Trim('"');
            Add(chosen, "settings");
            Add(Path.Combine(chosen, "cmd", executable), "settings");
            Add(Path.Combine(chosen, "bin", executable), "settings");
            Add(Path.Combine(chosen, executable), "settings");
        }

        // the separator of the platform asked about (';' on Windows, ':' elsewhere), not of the host: a pure function of its parameters
        foreach (var folder in (pathVariable ?? "").Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (mac && folder == "/usr/bin" && !hasXcodeTools())
            {
                continue; // the stub of macOS only asks to install the command line tools
            }

            Add(Path.Combine(folder.Trim('"'), executable), "PATH");
        }

        if (windows)
        {
            Add(programFiles is null ? null : Path.Combine(programFiles, "Git", "cmd", "git.exe"), "Program Files");
            Add(localAppData is null ? null : Path.Combine(localAppData, "Programs", "Git", "cmd", "git.exe"), "LocalAppData");
            Add(Path.Combine(minGitFolder, "cmd", "git.exe"), "MinGit");
            return list;
        }

        if (mac)
        {
            if (hasXcodeTools())
            {
                Add("/usr/bin/git", "Xcode");
            }

            Add("/opt/homebrew/bin/git", "Homebrew");
            Add("/usr/local/bin/git", "/usr/local");
            return list;
        }

        Add("/usr/bin/git", "system");
        Add("/usr/local/bin/git", "/usr/local");
        return list;
    }

    /// <summary>"git version 2.45.1.windows.1" → 2.45.1; null when it is no git version line.</summary>
    public static Version? ParseVersion(string output)
    {
        var match = VersionLine().Match(output);
        if (!match.Success)
        {
            return null;
        }

        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return match.Groups[3].Success ? new Version(major, minor, int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)) : new Version(major, minor);
    }

    [GeneratedRegex(@"git version (\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionLine();

    private static Version? ReadVersion(string path)
    {
        var output = RunQuietly(path, ["--version"]);
        return output is null ? null : ParseVersion(output);
    }

    private static bool _hasXcodeTools;

    /// <summary>Asks whether the Xcode command line tools are installed (tests replace it).</summary>
    internal static Func<bool> XcodeToolsProbe { get; set; } = () => OperatingSystem.IsMacOS() && RunQuietly("/usr/bin/xcode-select", ["-p"]) is { Length: > 0 };

    /// <summary>
    /// Only "installed" is remembered: after "Git installieren" (xcode-select --install returns at once, Apple's installer runs on) the next
    /// "Erneut suchen" asks again and finds /usr/bin/git.
    /// </summary>
    internal static bool HasXcodeTools()
    {
        if (_hasXcodeTools)
        {
            return true;
        }

        _hasXcodeTools = XcodeToolsProbe();
        return _hasXcodeTools;
    }

    internal static void ResetXcodeToolsForTests() => _hasXcodeTools = false;

    /// <summary>Runs a program for a short answer (10 s at most); null when it fails.</summary>
    private static string? RunQuietly(string fileName, string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            startInfo.Environment["LC_ALL"] = "C";
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return process.ExitCode == 0 && output.Wait(2000) ? output.Result.Trim() : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
