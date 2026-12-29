using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The git engine of ThixGit (docs/API.md §2): reads and changes repositories through the git CLI (<see cref="GitCli"/>, machine-readable
/// output only, <see cref="GitParsers"/>). Every method validates its input (BusinessException with the field), checks the policies
/// (<see cref="AccessPolicy"/>: network, force push, protected branches), records what can be undone (<see cref="UndoService"/>) and raises
/// <see cref="RepositoryChanged"/> after a write. Reads never record anything. Conflicts are results, not exceptions.
/// This file: installation and reading; GitService.WorkingTree.cs (staging, partial patches, commits), GitService.History.cs (branches,
/// tags, merge, rebase, cherry-pick, revert, reset, conflicts), GitService.Remotes.cs (fetch, pull, push, remotes, clone, init, stashes,
/// submodules, worktrees, identity), GitService.Validation.cs.
/// </summary>
public static partial class GitService
{
    private static readonly GitRunOptions ReadOptions = new() { IsRead = true };
    private static readonly ConcurrentDictionary<string, string> GitDirs = new(StringComparer.Ordinal); // case-sensitive volumes: /x/App and /x/app are two repositories

    /// <summary>After every write (any thread): the repository root and what changed.</summary>
    public static event EventHandler<(string Root, RepositoryChangeKind Kind)>? RepositoryChanged;

    /// <summary>The git ThixGit uses; null = git missing (<see cref="MissingGitReason"/>).</summary>
    public static GitInstallation? Installation => GitLocator.Current;

    /// <summary>Why git is missing (German), null when it is there.</summary>
    public static string? MissingGitReason => GitLocator.MissingReason;

    /// <summary>Looks for git again (after the settings changed or MinGit was installed).</summary>
    public static Task<GitInstallation?> LocateAsync(CancellationToken cancellationToken = default) =>
        Task.Run(GitLocator.Locate, cancellationToken);

    /// <summary>
    /// Installs git: Windows – MinGit from the official release of Git for Windows (checked SHA-256) into the data folder; macOS – asks the
    /// system to install the Xcode command line tools (its own dialog; locate again afterwards); Linux – the package manager of the system
    /// (<see cref="LinuxPackages"/>), which asks for the password. Network policy first.
    /// </summary>
    public static async Task<GitInstallation?> InstallGitAsync(IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        if (OperatingSystem.IsMacOS())
        {
            await ProcessRunner.RunAsync("/usr/bin/xcode-select", ["--install"], cancellationToken: cancellationToken);
            return await LocateAsync(cancellationToken);
        }

        if (!OperatingSystem.IsWindows())
        {
            return await InstallPackageAsync(progress, cancellationToken);
        }

        await MinGitInstaller.InstallAsync(progress, cancellationToken);
        return await LocateAsync(cancellationToken);
    }

    /// <summary>ThixGit can install git here: always on Windows and macOS, on Linux with a package manager it knows.</summary>
    public static bool CanInstallGit => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || LinuxInstallCommand is not null;

    /// <summary>Linux: how git is installed here ("apt-get install -y git"); null elsewhere and without a package manager ThixGit knows.</summary>
    public static string? LinuxInstallCommand => LinuxPackages.InstallCommand("git") is { } command ? string.Join(' ', command) : null;

    /// <summary>Linux: git from the package manager. pkexec asks for the password in the dialog of the system; 126 = the person closed it.</summary>
    internal static async Task<GitInstallation?> InstallPackageAsync(IProgress<GitProgress>? progress, CancellationToken cancellationToken)
    {
        if (LinuxPackages.InstallCommand("git") is not { } command)
        {
            throw new BusinessException(T("Installiere Git bitte mit der Paketverwaltung deines Systems.", "Please install Git with your system's package manager."));
        }

        progress?.Report(new GitProgress(T("Installiere Git …", "Installing Git …"), null, ""));
        // pkexec has itself ended with the thread that started it, also while the password is typed: it gets one of its own that waits for it
        var result = await Task.Factory.StartNew(() => ProcessRunner.RunAsync("pkexec", command, cancellationToken: cancellationToken).GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (result.ExitCode == 126)
        {
            throw new OperationCanceledException(T("Abgebrochen.", "Canceled."));
        }

        if (!result.Succeeded)
        {
            Log.Warning($"pkexec {string.Join(' ', command)}: exit code {result.ExitCode}: {result.Message}");
            throw new BusinessException(F("Git ließ sich nicht installieren. Gib im Terminal „sudo {0}“ ein. ({1})", "Git could not be installed. Enter “sudo {0}” in a terminal. ({1})",
                string.Join(' ', command), result.Message.Length > 0 ? result.Message.Split('\n')[^1].Trim() : F("Fehler {0}", "error {0}", result.ExitCode)));
        }

        return await LocateAsync(cancellationToken);
    }

    // ---- reading --------------------------------------------------------------------------------------------------

    public static async Task<RepositoryInfo> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new BusinessException(T("Bitte wähle einen Ordner.", "Please choose a folder."), "path");
        }

        var folder = GitParsers.NormalizePath(path);
        if (!Directory.Exists(folder))
        {
            throw new BusinessException(T("Den Ordner gibt es nicht.", "The folder does not exist."), "path");
        }

        var probe = await GitCli.RunAsync(folder, ["rev-parse", "--is-bare-repository", "--absolute-git-dir"], ReadOptions with { Check = false }, cancellationToken);
        if (!probe.Succeeded)
        {
            var failure = GitErrors.ToException(probe);
            if (failure.Failure == GitFailure.UnsafeRepository)
            {
                throw new BusinessException(failure.Message, "path");
            }

            throw new BusinessException(T("Das ist kein Git-Repository.", "This is not a Git repository."), "path");
        }

        var lines = probe.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var isBare = lines.Length > 0 && lines[0] == "true";
        var gitDir = GitParsers.NormalizePath(lines.Length > 1 ? lines[1] : Path.Combine(folder, ".git"));
        var root = gitDir;
        if (!isBare)
        {
            var top = await GitCli.RunAsync(folder, ["rev-parse", "--show-toplevel"], ReadOptions with { Check = false }, cancellationToken);
            if (!top.Succeeded || top.Output.Trim().Length == 0)
            {
                throw new BusinessException(T("Das ist kein Git-Repository.", "This is not a Git repository."), "path");
            }

            root = GitParsers.NormalizePath(top.Output.Trim());
        }

        GitDirs[root] = gitDir;
        var branch = await CurrentBranchAsync(root, cancellationToken);
        var head = await HeadShaAsync(root, cancellationToken);
        return new RepositoryInfo(root, gitDir, isBare, branch, head is null);
    }

    public static async Task<WorkingTreeStatus> StatusAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var statusTask = GitCli.RunAsync(root, ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"], ReadOptions, cancellationToken);
        var stagedTask = GitCli.RunAsync(root, ["diff", "--cached", "--numstat", "-z", "--no-ext-diff", "--no-textconv"], ReadOptions with { Check = false }, cancellationToken);
        var unstagedTask = GitCli.RunAsync(root, ["diff", "--numstat", "-z", "--no-ext-diff", "--no-textconv"], ReadOptions with { Check = false }, cancellationToken);
        var gitDirTask = GitDirAsync(root, cancellationToken);
        await Task.WhenAll(statusTask, stagedTask, unstagedTask, gitDirTask);

        var status = GitParsers.ParseStatus(statusTask.Result.Output);
        var stagedCounts = stagedTask.Result.Succeeded ? GitParsers.ParseNumstat(stagedTask.Result.Output) : new Dictionary<string, (int, int)>();
        var unstagedCounts = unstagedTask.Result.Succeeded ? GitParsers.ParseNumstat(unstagedTask.Result.Output) : new Dictionary<string, (int, int)>();
        var (operation, detail) = ReadOperation(gitDirTask.Result);
        return status with
        {
            Staged = WithCounts(status.Staged, stagedCounts),
            Unstaged = WithCounts(status.Unstaged, unstagedCounts),
            Operation = operation,
            OperationDetail = detail,
        };
    }

    private static IReadOnlyList<FileChange> WithCounts(IReadOnlyList<FileChange> changes, IReadOnlyDictionary<string, (int Additions, int Deletions)> counts) =>
        changes.Select(change => change.Kind == FileChangeKind.Untracked
            ? change
            : counts.TryGetValue(change.Path, out var count)
                ? change with { Additions = count.Additions, Deletions = count.Deletions }
                : change with { Additions = change.Kind == FileChangeKind.TypeChanged ? -1 : 0, Deletions = change.Kind == FileChangeKind.TypeChanged ? -1 : 0 }).ToList();

    /// <summary>The operation in progress, from git's state files in the git dir (MERGE_HEAD, rebase-merge, rebase-apply, …).</summary>
    public static (RepositoryOperation Operation, string? Detail) ReadOperation(string gitDir)
    {
        var rebaseMerge = Path.Combine(gitDir, "rebase-merge");
        if (Directory.Exists(rebaseMerge))
        {
            // since git 2.26 a plain rebase runs on the sequencer too and writes "interactive" as well; only it drops redundant commits by default
            var interactive = File.Exists(Path.Combine(rebaseMerge, "interactive")) && !File.Exists(Path.Combine(rebaseMerge, "drop_redundant_commits"));
            var operation = interactive ? RepositoryOperation.RebaseInteractive : RepositoryOperation.Rebase;
            return (operation, Step(rebaseMerge, "msgnum", "end"));
        }

        var rebaseApply = Path.Combine(gitDir, "rebase-apply");
        if (Directory.Exists(rebaseApply))
        {
            var operation = File.Exists(Path.Combine(rebaseApply, "applying")) ? RepositoryOperation.ApplyMailbox : RepositoryOperation.Rebase;
            return (operation, Step(rebaseApply, "next", "last"));
        }

        if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")))
        {
            return (RepositoryOperation.Merge, MergeSource(gitDir));
        }

        if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")))
        {
            return (RepositoryOperation.CherryPick, ShortShaIn(Path.Combine(gitDir, "CHERRY_PICK_HEAD")));
        }

        if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD")))
        {
            return (RepositoryOperation.Revert, ShortShaIn(Path.Combine(gitDir, "REVERT_HEAD")));
        }

        return File.Exists(Path.Combine(gitDir, "BISECT_LOG")) ? (RepositoryOperation.Bisect, null) : (RepositoryOperation.None, null);
    }

    private static string? Step(string folder, string currentFile, string totalFile)
    {
        var current = ReadSmallFile(Path.Combine(folder, currentFile));
        var total = ReadSmallFile(Path.Combine(folder, totalFile));
        return current is null || total is null ? null : $"{current}/{total}";
    }

    private static string? MergeSource(string gitDir)
    {
        var message = ReadSmallFile(Path.Combine(gitDir, "MERGE_MSG"));
        var match = message is null ? null : MergeMessage().Match(message);
        return match is { Success: true } ? match.Groups[1].Value : ShortShaIn(Path.Combine(gitDir, "MERGE_HEAD"));
    }

    [GeneratedRegex(@"^Merge (?:remote-tracking )?(?:branch|tag|commit) '([^']+)'")]
    private static partial Regex MergeMessage();

    private static string? ShortShaIn(string file) => ReadSmallFile(file) is { Length: >= 7 } sha ? sha[..7] : null;

    private static string? ReadSmallFile(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<IReadOnlyList<CommitInfo>> LogAsync(string root, LogQuery query, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Count <= 0)
        {
            return [];
        }

        var revisions = await LogRevisionsAsync(root, query, cancellationToken);
        if (revisions.Count == 0)
        {
            return [];
        }

        var search = query.Search?.Trim();
        if (string.IsNullOrEmpty(search))
        {
            return await RunLogAsync(root, revisions, query.Path, [$"--skip={query.Skip}", $"--max-count={query.Count}"], cancellationToken);
        }

        if (search.Length >= 4 && search.All(Uri.IsHexDigit))
        {
            var resolved = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", search + "^{commit}"], ReadOptions with { Check = false }, cancellationToken);
            if (resolved.Succeeded)
            {
                return query.Skip > 0 ? [] : await RunLogAsync(root, [resolved.Output.Trim()], null, ["--max-count=1"], cancellationToken);
            }
        }

        var window = $"--max-count={query.Skip + query.Count}";
        var byMessage = RunLogAsync(root, revisions, query.Path, [window, "--regexp-ignore-case", "--fixed-strings", "--grep=" + search], cancellationToken);
        var byAuthor = RunLogAsync(root, revisions, query.Path, [window, "--regexp-ignore-case", "--fixed-strings", "--author=" + search], cancellationToken);
        await Task.WhenAll(byMessage, byAuthor);
        return byMessage.Result.Concat(byAuthor.Result)
            .DistinctBy(commit => commit.Sha)
            .OrderByDescending(commit => commit.Committer.When)
            .Skip(query.Skip)
            .Take(query.Count)
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> LogRevisionsAsync(string root, LogQuery query, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(query.Ref))
        {
            return [query.Ref.Trim()];
        }

        var head = await HeadShaAsync(root, cancellationToken);
        if (!query.AllRefs)
        {
            return head is null ? [] : ["HEAD"];
        }

        if (head is null)
        {
            var any = await GitCli.RunAsync(root, ["for-each-ref", "--count=1", "--format=%(refname)", "refs/heads", "refs/remotes", "refs/tags"], ReadOptions, cancellationToken);
            return any.Output.Trim().Length == 0 ? [] : ["--branches", "--remotes", "--tags"];
        }

        return ["--branches", "--remotes", "--tags", "HEAD"];
    }

    private static async Task<IReadOnlyList<CommitInfo>> RunLogAsync(string root, IReadOnlyList<string> revisions, string? path, IReadOnlyList<string> extra,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "log", "-z", GitParsers.LogFormat, "--topo-order", "--no-color" };
        arguments.AddRange(extra);
        if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(Path.Combine(root, path)))
        {
            arguments.Add("--follow");
        }

        arguments.AddRange(revisions);
        arguments.Add("--");
        if (!string.IsNullOrWhiteSpace(path))
        {
            arguments.Add(path);
        }

        var result = await GitCli.RunAsync(root, arguments, ReadOptions with { LiteralPathspecs = true }, cancellationToken);
        return GitParsers.ParseLog(result.Output);
    }

    public static async Task<IReadOnlyList<GitRef>> RefsAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var result = await GitCli.RunAsync(root, ["for-each-ref", GitParsers.RefFormat, "refs/heads", "refs/remotes", "refs/tags"], ReadOptions, cancellationToken);
        var refs = GitParsers.ParseRefs(result.Output).ToList();
        if (await CurrentBranchAsync(root, cancellationToken) is null && await HeadShaAsync(root, cancellationToken) is { } detached)
        {
            refs.Insert(0, new GitRef { FullName = "HEAD", Name = "HEAD", Kind = RefKind.Head, TargetSha = detached, IsCurrent = true });
        }

        return refs;
    }

    public static async Task<IReadOnlyList<StashInfo>> StashesAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var result = await GitCli.RunAsync(root, ["stash", "list", "-z", GitParsers.StashFormat], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded ? GitParsers.ParseStashes(result.Output) : [];
    }

    public static async Task<IReadOnlyList<RemoteInfo>> RemotesAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var result = await GitCli.RunAsync(root, ["remote", "-v"], ReadOptions, cancellationToken);
        return GitParsers.ParseRemotes(result.Output);
    }

    public static async Task<IReadOnlyList<SubmoduleInfo>> SubmodulesAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (!File.Exists(Path.Combine(root, ".gitmodules")))
        {
            return [];
        }

        var urls = await GitCli.RunAsync(root, ["config", "-f", ".gitmodules", "-z", "--get-regexp", @"^submodule\."], ReadOptions with { Check = false }, cancellationToken);
        var status = await GitCli.RunAsync(root, ["submodule", "status"], ReadOptions, cancellationToken);
        return GitParsers.ParseSubmodules(status.Output, GitParsers.ParseSubmoduleUrls(urls.Output));
    }

    public static async Task<IReadOnlyList<WorktreeInfo>> WorktreesAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var result = await GitCli.RunAsync(root, ["worktree", "list", "--porcelain"], ReadOptions, cancellationToken);
        return GitParsers.ParseWorktrees(result.Output, root);
    }

    public static async Task<CommitDetails> CommitDetailsAsync(string root, string sha, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var commit = await CommitAsync(root, sha, cancellationToken);
        var arguments = commit.Parents.Count == 0
            ? new List<string> { "diff-tree", "-r", "--root", "--no-commit-id", "--raw", "--numstat", "-z", "-M", commit.Sha }
            : ["diff-tree", "-r", "--raw", "--numstat", "-z", "-M", commit.Parents[0], commit.Sha];
        var files = await GitCli.RunAsync(root, arguments, ReadOptions, cancellationToken);
        return new CommitDetails(commit, GitParsers.ParseRawNumstat(files.Output));
    }

    public static async Task<IReadOnlyList<FileChange>> CompareAsync(string root, string fromSha, string toSha, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var from = await ResolveCommitAsync(root, fromSha, "fromSha", cancellationToken);
        var to = await ResolveCommitAsync(root, toSha, "toSha", cancellationToken);
        var files = await GitCli.RunAsync(root, ["diff-tree", "-r", "--raw", "--numstat", "-z", "-M", from, to], ReadOptions, cancellationToken);
        return GitParsers.ParseRawNumstat(files.Output);
    }

    public static async Task<FileDiff> DiffAsync(string root, DiffRequest request, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Path))
        {
            throw new BusinessException(T("Bitte wähle eine Datei.", "Please choose a file."), "path");
        }

        var common = new List<string> { "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/", "--no-relative", $"-U{Math.Max(0, request.ContextLines)}" };
        if (request.IgnoreWhitespace)
        {
            common.Add("-w");
        }

        var paths = request.OldPath is { Length: > 0 } old && old != request.Path ? new[] { old, request.Path } : [request.Path];
        if (paths.Length == 2)
        {
            common.Add("-M");
        }

        GitResult result;
        var untracked = false;
        switch (request.Source)
        {
            case DiffSource.WorkingTree:
                untracked = await IsUntrackedAsync(root, request.Path, cancellationToken);
                result = untracked
                    ? await GitCli.RunAsync(root, ["diff", "--no-index", .. common, "--", "/dev/null", request.Path], ReadOptions with { Check = false }, cancellationToken)
                    : await GitCli.RunAsync(root, ["diff", .. common, "--", .. paths], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
                if (untracked && result.ExitCode > 1)
                {
                    throw GitErrors.ToException(result);
                }

                break;
            case DiffSource.Index:
                result = await GitCli.RunAsync(root, ["diff", "--cached", .. common, "--", .. paths], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
                break;
            case DiffSource.Commit:
            {
                var sha = await ResolveCommitAsync(root, request.Sha, "sha", cancellationToken);
                var parent = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", sha + "^1"], ReadOptions with { Check = false }, cancellationToken);
                var from = parent.Succeeded ? parent.Output.Trim() : await EmptyTreeAsync(root, cancellationToken);
                result = await GitCli.RunAsync(root, ["diff", .. common, from, sha, "--", .. paths], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
                break;
            }

            default:
            {
                var from = await ResolveCommitAsync(root, request.FromSha, "fromSha", cancellationToken);
                var to = await ResolveCommitAsync(root, request.Sha, "sha", cancellationToken);
                result = await GitCli.RunAsync(root, ["diff", .. common, from, to, "--", .. paths], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
                break;
            }
        }

        var diff = GitDiffParser.Parse(result.OutputBytes).FirstOrDefault()
                   ?? new FileDiff { Path = request.Path, OldPath = paths.Length == 2 ? paths[0] : null, Kind = paths.Length == 2 ? FileChangeKind.Renamed : FileChangeKind.Modified };
        return untracked ? diff with { Kind = FileChangeKind.Untracked, Path = request.Path } : diff;
    }

    public static async Task<IReadOnlyList<BlameLine>> BlameAsync(string root, string path, string? sha = null, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new BusinessException(T("Bitte wähle eine Datei.", "Please choose a file."), "path");
        }

        var arguments = new List<string> { "blame", "--porcelain" };
        if (!string.IsNullOrWhiteSpace(sha))
        {
            arguments.Add(await ResolveCommitAsync(root, sha, "sha", cancellationToken));
        }

        arguments.AddRange(["--", path]);
        var result = await GitCli.RunAsync(root, arguments, ReadOptions with { Check = false }, cancellationToken);
        if (!result.Succeeded)
        {
            var failure = GitErrors.ToException(result);
            throw failure.Failure == GitFailure.NotFound || result.Error.Contains("no such path", StringComparison.OrdinalIgnoreCase)
                ? new BusinessException(T("Diese Datei gibt es in dieser Version nicht.", "This file does not exist in this version."), "path")
                : failure;
        }

        return GitParsers.ParseBlame(result.Output);
    }

    public static async Task<byte[]> ShowFileAsync(string root, string revision, string path, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new BusinessException(T("Bitte wähle eine Datei.", "Please choose a file."), "path");
        }

        var spec = (revision ?? "").EndsWith(':') ? revision + path : $"{revision}:{path}";
        var result = await GitCli.RunAsync(root, ["cat-file", "blob", spec], ReadOptions with { Check = false }, cancellationToken);
        if (!result.Succeeded)
        {
            throw new BusinessException(T("Diese Datei gibt es in dieser Version nicht.", "This file does not exist in this version."), "path");
        }

        return result.OutputBytes;
    }

    public static async Task<(string? Name, string? Email)> IdentityAsync(string root, CancellationToken cancellationToken = default)
    {
        var name = ConfigAsync(root, "user.name", cancellationToken);
        var email = ConfigAsync(root, "user.email", cancellationToken);
        await Task.WhenAll(name, email);
        return (name.Result, email.Result);
    }

    public static async Task<string?> ConfigAsync(string root, string key, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new BusinessException(T("Bitte gib einen Schlüssel an.", "Please enter a key."), "key");
        }

        var result = await GitCli.RunAsync(root, ["config", "--get", key], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded ? result.Output.TrimEnd('\n', '\r') : null;
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static void EnsureRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new BusinessException(T("Den Ordner des Repositories gibt es nicht.", "The repository's folder does not exist."), "root");
        }
    }

    private static void RaiseChanged(string root, RepositoryChangeKind kind) => RepositoryChanged?.Invoke(null, (root, kind));

    /// <summary>For the other engine services that write through git themselves (UndoService): tells the pages like a write of GitService.</summary>
    internal static void NotifyChanged(string root, RepositoryChangeKind kind) => RaiseChanged(root, kind);

    private static async Task<GitResult> WriteAsync(string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken, GitRunOptions? options = null) =>
        await GitCli.RunAsync(root, arguments, options ?? new GitRunOptions(), cancellationToken);

    /// <summary>The commit HEAD points to; null when there is none yet.</summary>
    internal static async Task<string?> HeadShaAsync(string root, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "HEAD"], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded ? result.Output.Trim() : null;
    }

    /// <summary>The checked-out branch (short name); null when HEAD is detached.</summary>
    internal static async Task<string?> CurrentBranchAsync(string root, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["symbolic-ref", "--short", "-q", "HEAD"], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded && result.Output.Trim().Length > 0 ? result.Output.Trim() : null;
    }

    internal static async Task<string> GitDirAsync(string root, CancellationToken cancellationToken)
    {
        if (GitDirs.TryGetValue(root, out var known) && Directory.Exists(known))
        {
            return known;
        }

        var result = await GitCli.RunAsync(root, ["rev-parse", "--absolute-git-dir"], ReadOptions, cancellationToken);
        var gitDir = GitParsers.NormalizePath(result.Output.Trim());
        GitDirs[root] = gitDir;
        return gitDir;
    }

    private static async Task<bool> HasUnmergedFilesAsync(string root, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["ls-files", "-u", "-z"], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded && result.Output.Length > 0;
    }

    private static async Task<bool> IsUntrackedAsync(string root, string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(Path.Combine(root, path)))
        {
            return false;
        }

        var result = await GitCli.RunAsync(root, ["ls-files", "-z", "--", path], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
        return result.Output.Length == 0;
    }

    private static async Task<bool> RefExistsAsync(string root, string fullName, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["show-ref", "--verify", "--quiet", fullName], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded;
    }

    /// <summary>A revision (branch, tag, sha …) → the full sha of its commit; BusinessException with the field when there is none.</summary>
    private static async Task<string> ResolveCommitAsync(string root, string? revision, string field, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(revision))
        {
            throw new BusinessException(T("Bitte wähle einen Commit.", "Please choose a commit."), field);
        }

        if (revision.StartsWith('-'))
        {
            throw new BusinessException(F("„{0}“ ist kein Commit.", "“{0}” is not a commit.", revision), field);
        }

        var result = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", revision.Trim() + "^{commit}"], ReadOptions with { Check = false }, cancellationToken);
        if (!result.Succeeded)
        {
            throw new BusinessException(F("Den Commit „{0}“ gibt es nicht.", "The commit “{0}” does not exist.", revision), field);
        }

        return result.Output.Trim();
    }

    private static async Task<CommitInfo> CommitAsync(string root, string sha, CancellationToken cancellationToken)
    {
        var resolved = await ResolveCommitAsync(root, sha, "sha", cancellationToken);
        var result = await GitCli.RunAsync(root, ["log", "-1", "-z", GitParsers.LogFormat, resolved, "--"], ReadOptions, cancellationToken);
        return GitParsers.ParseLog(result.Output).FirstOrDefault() ?? throw new BusinessException(F("Den Commit „{0}“ gibt es nicht.", "The commit “{0}” does not exist.", sha), "sha");
    }

    /// <summary>The empty tree of this repository's hash (SHA-1 or SHA-256) – the "parent" of a root commit.</summary>
    private static async Task<string> EmptyTreeAsync(string root, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["hash-object", "-t", "tree", "--stdin"], ReadOptions with { Input = "" }, cancellationToken);
        return result.Output.Trim();
    }

    private static string Short(string? sha) => sha is { Length: > 7 } ? sha[..7] : sha ?? "";

    private static string Count(int number, string one, string many) => number.ToString(CultureInfo.InvariantCulture) + " " + (number == 1 ? one : many);
}
