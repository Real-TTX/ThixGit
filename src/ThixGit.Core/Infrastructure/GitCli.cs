using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ThixGit.Core.Business;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>How one git call runs (all optional).</summary>
public sealed record GitRunOptions
{
    /// <summary>A read: no optional locks (GIT_OPTIONAL_LOCKS=0) and a timeout (<see cref="GitCli.ReadTimeout"/> unless <see cref="Timeout"/>).</summary>
    public bool IsRead { get; init; }

    /// <summary>Text for git's standard input (UTF-8, no byte order mark).</summary>
    public string? Input { get; init; }

    /// <summary>Bytes for git's standard input (wins over <see cref="Input"/>).</summary>
    public byte[]? InputBytes { get; init; }

    /// <summary>More environment variables for this call (GIT_EDITOR, GIT_SEQUENCE_EDITOR …).</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>More "-c key=value" settings for this call (merge.conflictStyle=diff3 …).</summary>
    public IReadOnlyList<string> Config { get; init; } = [];

    /// <summary>Progress lines of git's error output (with --progress).</summary>
    public IProgress<GitProgress>? Progress { get; init; }

    /// <summary>The longest the call may take; null = <see cref="GitCli.ReadTimeout"/> for reads, no limit for writes.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Throw a <see cref="GitException"/> when git ends with an exit code other than 0 (default). False: the caller reads the result.</summary>
    public bool Check { get; init; } = true;

    /// <summary>Paths are literal (no glob magic in "file[1].txt").</summary>
    public bool LiteralPathspecs { get; init; }
}

/// <summary>What git printed and how it ended.</summary>
public sealed class GitResult(int exitCode, byte[] outputBytes, string error)
{
    private string? _output;

    public int ExitCode { get; } = exitCode;

    /// <summary>Standard output as git wrote it (for file contents).</summary>
    public byte[] OutputBytes { get; } = outputBytes;

    /// <summary>Standard output decoded as UTF-8.</summary>
    public string Output => _output ??= Encoding.UTF8.GetString(OutputBytes);

    /// <summary>Standard error without the progress lines git overwrote with '\r'.</summary>
    public string Error { get; } = error;

    public bool Succeeded => ExitCode == 0;

    /// <summary>Error output and output together (for GitOperationResult.Output).</summary>
    public string Combined => string.Join("\n", new[] { Output.Trim(), Error.Trim() }.Where(text => text.Length > 0));
}

/// <summary>
/// Runs the git CLI: the arguments one by one (ArgumentList, never one joined string), UTF-8, English messages (LC_ALL=C) to recognise
/// failures, no prompts on the terminal (GIT_TERMINAL_PROMPT=0; credentials come through askpass, <see cref="AskpassEnvironment"/>), no
/// pager, no colours, no quoted paths. Cancelling stops git (macOS/Linux: SIGTERM first, so git removes its lock files) and kills it with all
/// its children; after a cancelled write the lock files it left are removed. Under DisableNetwork git keeps to the computer
/// (<see cref="NetworkDisabled"/>); on macOS git's children find Homebrew (<see cref="MacChildPath"/>). Every call is logged with its
/// duration – never a password or token (user:pass@ in URLs is stripped) and never standard input (commit messages, patches).
/// </summary>
public static partial class GitCli
{
    /// <summary>How long a read may take before git is ended.</summary>
    public static TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long the output may still come after git ended (a child that keeps the pipe open must not hang the caller).</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The askpass hook (GIT_ASKPASS, SSH_ASKPASS, SSH_ASKPASS_REQUIRE=force, THIXGIT_ASKPASS_PIPE): set by the code that answers credential
    /// prompts; null = none (git then fails instead of asking).
    /// </summary>
    public static Func<IReadOnlyDictionary<string, string>>? AskpassEnvironment { get; set; }

    /// <summary>Tests and the self test: an isolated configuration (GIT_CONFIG_GLOBAL, GIT_CONFIG_NOSYSTEM, fixed names and dates).</summary>
    internal static Func<IReadOnlyDictionary<string, string>>? EnvironmentForTests { get; set; }

    /// <summary>The settings every call gets.</summary>
    private static readonly string[] CommonConfig =
    [
        "core.quotepath=false",
        "color.ui=false",
        "core.pager=cat",
        "advice.detachedHead=false",
    ];

    public static Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
        RunAsync(workingDirectory, arguments, null, cancellationToken);

    public static async Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, GitRunOptions? options,
        CancellationToken cancellationToken = default)
    {
        options ??= new GitRunOptions();
        var git = GitLocator.Current?.Path
                  ?? throw new GitException(GitLocator.MissingReason ?? T("Git wurde auf diesem Computer nicht gefunden.", "Git was not found on this computer."), "", -1) { Failure = GitFailure.GitMissing };

        var startInfo = new ProcessStartInfo(git)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in FullArguments(arguments, options))
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in Environment(options))
        {
            startInfo.Environment[name] = value;
        }

        var watch = Stopwatch.StartNew();
        var started = DateTime.UtcNow;
        var commandLine = Describe(arguments);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            var reason = workingDirectory is not null && !Directory.Exists(workingDirectory)
                ? F("Den Ordner „{0}“ gibt es nicht.", "The folder “{0}” does not exist.", workingDirectory)
                : F("Git konnte nicht gestartet werden ({0}).", "Git could not be started ({0}).", exception.Message);
            Log.Warning($"{commandLine}: could not start ({exception.Message})");
            throw new GitException(reason, exception.Message, -1) { Failure = workingDirectory is not null && !Directory.Exists(workingDirectory) ? GitFailure.NotFound : GitFailure.GitMissing };
        }

        var output = new MemoryStream();
        var error = new StringBuilder();
        var reading = Task.WhenAll(
            Task.Run(() => process.StandardOutput.BaseStream.CopyToAsync(output), CancellationToken.None),
            Task.Run(() => PumpErrorAsync(process.StandardError.BaseStream, error, options.Progress), CancellationToken.None));

        var timeout = options.Timeout ?? (options.IsRead ? ReadTimeout : (TimeSpan?)null);
        using var timeoutSource = timeout is { } limit ? new CancellationTokenSource(limit) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        try
        {
            await WriteInputAsync(process, options).ConfigureAwait(false);
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process).ConfigureAwait(false);
            Log.Info($"{commandLine}: {(cancellationToken.IsCancellationRequested ? "cancelled" : "timed out")} after {watch.ElapsedMilliseconds} ms");
            // a clone runs in the parent folder (which may lie in another repository); CloneAsync removes the half clone itself
            if (!options.IsRead && workingDirectory is not null && arguments.FirstOrDefault() != "clone")
            {
                await RemoveLeftLocksAsync(workingDirectory, started).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new GitException(F("Git hat nicht rechtzeitig geantwortet ({0:0} s).", "Git did not answer in time ({0:0} s).", timeout?.TotalSeconds), commandLine, -1) { Failure = GitFailure.Timeout };
        }

        await Task.WhenAny(reading, Task.Delay(OutputGrace, CancellationToken.None)).ConfigureAwait(false);
        string errorText;
        byte[] outputBytes;
        lock (error)
        {
            errorText = error.ToString();
        }

        lock (output)
        {
            outputBytes = output.ToArray();
        }

        var result = new GitResult(process.ExitCode, outputBytes, errorText);
        Log.Info($"{commandLine} → {result.ExitCode} ({watch.ElapsedMilliseconds} ms)");
        if (options.Check && !result.Succeeded)
        {
            throw GitErrors.ToException(result);
        }

        return result;
    }

    /// <summary>The arguments git gets: the common settings, the call's settings, then the call itself.</summary>
    internal static IReadOnlyList<string> FullArguments(IReadOnlyList<string> arguments, GitRunOptions options)
    {
        var all = new List<string>();
        foreach (var setting in CommonConfig.Concat(options.Config))
        {
            all.Add("-c");
            all.Add(setting);
        }

        if (NetworkDisabled())
        {
            // DisableNetwork: git itself refuses every transport but local folders (lazy fetch of a partial clone, submodules …)
            all.AddRange(["-c", "protocol.allow=never", "-c", "protocol.file.allow=always"]);
        }

        if (options.LiteralPathspecs)
        {
            all.Add("--literal-pathspecs");
        }

        all.AddRange(arguments);
        return all;
    }

    /// <summary>
    /// Whether the DisableNetwork policy holds (<see cref="AccessPolicy.IsNetworkDisabled"/>). The services refuse fetch, pull, push and clone
    /// themselves; GitCli makes git keep to the computer in local operations too: no lazy fetch of missing objects (GIT_NO_LAZY_FETCH, and
    /// protocol.allow=never with only file allowed), Git LFS smudges only objects that are already here (GIT_LFS_SKIP_SMUDGE – missing ones
    /// stay pointer files), no askpass.
    /// </summary>
    internal static Func<bool> NetworkDisabled { get; set; } = () => AccessPolicy.IsNetworkDisabled;

    /// <summary>The environment of a call: English, no terminal prompts, no editor that waits, askpass, the call's own variables.</summary>
    internal static Dictionary<string, string> Environment(GitRunOptions options)
    {
        var environment = new Dictionary<string, string>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["LC_ALL"] = "C",
            ["LANG"] = "C",
            ["LANGUAGE"] = "C",
            ["GIT_EDITOR"] = ":",
            ["GIT_MERGE_AUTOEDIT"] = "no",
            ["GIT_PAGER"] = "cat",
        };
        if (options.IsRead)
        {
            environment["GIT_OPTIONAL_LOCKS"] = "0";
        }

        var networkDisabled = NetworkDisabled();
        if (networkDisabled)
        {
            environment["GIT_NO_LAZY_FETCH"] = "1";
            environment["GIT_LFS_SKIP_SMUDGE"] = "1";
        }

        if (OperatingSystem.IsMacOS())
        {
            environment["PATH"] = MacChildPath(GitLocator.Current?.Path, System.Environment.GetEnvironmentVariable("PATH"));
        }

        foreach (var source in new[] { networkDisabled ? null : AskpassEnvironment, EnvironmentForTests })
        {
            foreach (var (name, value) in source?.Invoke() ?? new Dictionary<string, string>())
            {
                environment[name] = value;
            }
        }

        foreach (var (name, value) in options.Environment ?? new Dictionary<string, string>())
        {
            environment[name] = value;
        }

        return environment;
    }

    /// <summary>The command line for the log: "git status …", without credentials in URLs.</summary>
    internal static string Describe(IReadOnlyList<string> arguments) =>
        "git " + string.Join(" ", arguments.Select(argument => StripCredentials(argument) is var safe && safe.Contains(' ') ? $"\"{safe}\"" : safe));

    /// <summary>"https://user:token@host/x" → "https://***@host/x" (also for messages that quote a URL).</summary>
    public static string StripCredentials(string text) => CredentialsInUrl().Replace(text, "$1***@");

    [GeneratedRegex(@"([a-zA-Z][a-zA-Z0-9+.\-]*://)[^/@\s]+@")]
    private static partial Regex CredentialsInUrl();

    private static async Task WriteInputAsync(Process process, GitRunOptions options)
    {
        var bytes = options.InputBytes ?? (options.Input is { } text ? new UTF8Encoding(false).GetBytes(text) : null);
        try
        {
            if (bytes is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(bytes).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // git stopped reading: its exit code and error output say why
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// Reads git's error output: lines end with '\n' or – progress – with '\r'. Every line goes to the progress; only the lines that end with
    /// '\n' stay in the error text (the overwritten progress states would bury the message).
    /// </summary>
    private static async Task PumpErrorAsync(Stream stream, StringBuilder all, IProgress<GitProgress>? progress)
    {
        var decoder = new UTF8Encoding(false).GetDecoder();
        var buffer = new byte[4096];
        var chars = new char[8192];
        var line = new StringBuilder();
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                var count = decoder.GetChars(buffer, 0, read, chars, 0);
                for (var index = 0; index < count; index++)
                {
                    var character = chars[index];
                    if (character is '\n' or '\r')
                    {
                        EmitErrorLine(line, all, progress, keep: character == '\n');
                        continue;
                    }

                    line.Append(character);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // the pipe went away with git
        }

        if (line.Length > 0)
        {
            EmitErrorLine(line, all, progress, keep: true);
        }
    }

    private static void EmitErrorLine(StringBuilder line, StringBuilder all, IProgress<GitProgress>? progress, bool keep)
    {
        if (line.Length == 0)
        {
            return;
        }

        var text = line.ToString();
        line.Clear();
        if (keep)
        {
            lock (all)
            {
                all.Append(text).Append('\n');
            }
        }

        if (progress is not null)
        {
            progress.Report(GitParsers.ParseProgress(text));
        }
    }

    /// <summary>
    /// The PATH of git's children on macOS: a program started from Finder, the Dock or a LaunchAgent gets launchd's PATH (/usr/bin:/bin:…),
    /// so git would not find gpg, git-lfs or credential helpers of Homebrew. The folder of the git in use, Homebrew's folders and /usr/local/bin
    /// come first, then the inherited PATH (each folder once).
    /// </summary>
    internal static string MacChildPath(string? gitPath, string? inherited)
    {
        var folders = new List<string>();
        if (gitPath is { Length: > 0 } && gitPath.LastIndexOf('/') is > 0 and var slash)
        {
            folders.Add(gitPath[..slash]);
        }

        folders.AddRange(["/opt/homebrew/bin", "/opt/homebrew/sbin", "/usr/local/bin"]);
        folders.AddRange((inherited ?? "/usr/bin:/bin:/usr/sbin:/sbin").Split(':', StringSplitOptions.RemoveEmptyEntries));
        return string.Join(':', folders.Distinct(StringComparer.Ordinal));
    }

    /// <summary>How long git may take to stop by itself (removing its lock files) before it is killed.</summary>
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Ends a cancelled or timed-out git: on macOS/Linux first SIGTERM (git removes its lock files itself and ends), after a short wait – and
    /// always on Windows, where a console program of a GUI cannot be interrupted cleanly – the process tree is killed.
    /// </summary>
    private static async Task StopAsync(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (!process.HasExited && SendSignal(process.Id, SignalTerminate) == 0)
                {
                    using var grace = new CancellationTokenSource(StopGrace);
                    await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                // still running (or no libc): kill it
            }
        }

        try
        {
            process.Kill(entireProcessTree: true); // also the children (remote helpers, editors) of an ended git
            using var gone = new CancellationTokenSource(StopGrace);
            await process.WaitForExitAsync(gone.Token).ConfigureAwait(false); // the handles on its files are closed afterwards
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException or OperationCanceledException)
        {
            // already gone (or it does not go: the lock files then stay)
        }
    }

    private const int SignalTerminate = 15; // SIGTERM on macOS and Linux

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SendSignal(int processId, int signal);

    /// <summary>
    /// After a killed write: the lock files git could not remove (index.lock, HEAD.lock, packed-refs.lock, refs/**.lock …) that came into being
    /// during this call go – every later write would fail with "index.lock exists". A lock another git still holds open cannot be deleted
    /// (Windows) and stays; older locks stay too.
    /// </summary>
    private static async Task RemoveLeftLocksAsync(string workingDirectory, DateTime startedUtc)
    {
        try
        {
            var result = await RunAsync(workingDirectory, ["rev-parse", "--absolute-git-dir", "--git-common-dir"],
                new GitRunOptions { IsRead = true, Check = false, Timeout = TimeSpan.FromSeconds(10) }, CancellationToken.None).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return;
            }

            var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var folders = lines.Select(line => Path.GetFullPath(Path.Combine(workingDirectory, line))).Distinct().ToList();
            foreach (var lockFile in folders.SelectMany(LockFiles).Distinct())
            {
                RemoveIfNew(lockFile, startedUtc);
            }
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning($"Lock files after a cancelled git in {workingDirectory} could not be checked: {exception.Message}");
        }
    }

    private static IEnumerable<string> LockFiles(string gitDir)
    {
        if (!Directory.Exists(gitDir))
        {
            return [];
        }

        var top = Directory.EnumerateFiles(gitDir, "*.lock", SearchOption.TopDirectoryOnly);
        var refs = Path.Combine(gitDir, "refs");
        return Directory.Exists(refs) ? top.Concat(Directory.EnumerateFiles(refs, "*.lock", SearchOption.AllDirectories)) : top;
    }

    private static void RemoveIfNew(string lockFile, DateTime startedUtc)
    {
        try
        {
            var info = new FileInfo(lockFile);
            if (!info.Exists || info.LastWriteTimeUtc < startedUtc.AddSeconds(-2))
            {
                return;
            }

            info.Delete();
            Log.Info($"Removed the lock file {lockFile} a cancelled git left behind");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"The lock file {lockFile} stays ({exception.Message})");
        }
    }
}
