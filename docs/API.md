# ThixGit – shared API (wave A)

Every agent of wave A codes against these signatures. Names may get extra members, but the ones below must exist with these
shapes (the UI agents of wave B rely on them). Namespace roots: `ThixGit.Core.Git`, `ThixGit.Core.Graph`, `ThixGit.Core.Business`,
`ThixGit.Core.Infrastructure`, `ThixGit.Core.Models`.

**Status 15.12.2026:** wave A is implemented and merged into dev. Every shape below exists as written; the blocks "Added by …" at the end
of §2, §3 and §4 list the members the implementation added (and the few places where it is more precise than the sketch: the inputs and
hosting records live in `ThixGit.Core.Models`, the graph control's types in `ThixGit.Controls`, `CommitGraphView.ContextRequested` is
declared `new`). All async methods take a trailing `CancellationToken cancellationToken = default`
(left out below for brevity). Records are immutable (`sealed record` with `init`).

## 1. Engine types (`src/ThixGit.Core/Git/GitTypes.cs` – owned by the ENGINE agent; graph/data agents only read)

```csharp
namespace ThixGit.Core.Git;

public sealed record GitSignature(string Name, string Email, DateTimeOffset When);

public sealed record CommitInfo
{
    public required string Sha { get; init; }
    public string ShortSha => Sha.Length > 7 ? Sha[..7] : Sha;
    public IReadOnlyList<string> Parents { get; init; } = [];
    public required GitSignature Author { get; init; }
    public required GitSignature Committer { get; init; }
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public bool IsMerge => Parents.Count > 1;
}

public enum RefKind { LocalBranch, RemoteBranch, Tag, Stash, Head }

public sealed record GitRef
{
    public required string FullName { get; init; }        // refs/heads/main, refs/remotes/origin/main, refs/tags/v1
    public required string Name { get; init; }            // main, origin/main, v1
    public required RefKind Kind { get; init; }
    public required string TargetSha { get; init; }       // the commit (tags peeled)
    public string? Remote { get; init; }                  // origin (remote branches)
    public string? Upstream { get; init; }                // origin/main (local branches)
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool IsUpstreamGone { get; init; }
    public bool IsCurrent { get; init; }                  // HEAD points here
    public string? TagMessage { get; init; }              // annotated tags
}

public sealed record StashInfo(int Index, string Sha, string Message, DateTimeOffset When, string BaseSha);
public sealed record RemoteInfo(string Name, string FetchUrl, string PushUrl);
public enum SubmoduleState { Current, Modified, NotInitialized, Conflict }
public sealed record SubmoduleInfo(string Path, string Url, string Sha, SubmoduleState State);
public sealed record WorktreeInfo(string Path, string? Branch, string HeadSha, bool IsMain, bool IsLocked, bool IsCurrent);

public enum FileChangeKind { Added, Modified, Deleted, Renamed, Copied, TypeChanged, Untracked, Conflicted }
public sealed record FileChange
{
    public required string Path { get; init; }           // repo-relative, forward slashes
    public string? OldPath { get; init; }                // renames/copies
    public required FileChangeKind Kind { get; init; }
    public int Additions { get; init; }                  // -1 = binary/unknown
    public int Deletions { get; init; }
    public ConflictKind Conflict { get; init; }          // only when Kind == Conflicted
}
public enum ConflictKind { None, BothModified, BothAdded, DeletedByUs, DeletedByThem, AddedByUs, AddedByThem, BothDeleted }

public enum RepositoryOperation { None, Merge, Rebase, RebaseInteractive, CherryPick, Revert, Bisect, ApplyMailbox }

public sealed record WorkingTreeStatus
{
    public string? Branch { get; init; }                 // null = detached
    public string? HeadSha { get; init; }                // null = no commit yet
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public IReadOnlyList<FileChange> Staged { get; init; } = [];
    public IReadOnlyList<FileChange> Unstaged { get; init; } = [];   // incl. untracked
    public IReadOnlyList<FileChange> Conflicted { get; init; } = [];
    public RepositoryOperation Operation { get; init; }
    public string? OperationDetail { get; init; }       // "3/7" while rebasing, the merged branch …
    public bool IsClean => Staged.Count == 0 && Unstaged.Count == 0 && Conflicted.Count == 0;
}

public sealed record RepositoryInfo(string Root, string GitDir, bool IsBare, string? HeadBranch, bool IsEmpty);

public enum DiffLineKind { Context, Added, Removed, NoNewlineAtEnd }
public sealed record DiffLine(DiffLineKind Kind, string Text, int? OldNumber, int? NewNumber);
public sealed record DiffHunk(int OldStart, int OldCount, int NewStart, int NewCount, string Header, IReadOnlyList<DiffLine> Lines);
public sealed record FileDiff
{
    public required string Path { get; init; }
    public string? OldPath { get; init; }
    public required FileChangeKind Kind { get; init; }
    public bool IsBinary { get; init; }
    public bool IsTooLarge { get; init; }               // > 5 MB or > 20 000 lines: not parsed
    public string? OldMode { get; init; }
    public string? NewMode { get; init; }
    public IReadOnlyList<DiffHunk> Hunks { get; init; } = [];
    public string RawPatchHeader { get; init; } = "";   // "diff --git …" up to the first @@ (for building partial patches)
}

public enum DiffSource { WorkingTree /* index → worktree */, Index /* HEAD → index */, Commit /* first parent → commit */, Range /* from → to */ }
public sealed record DiffRequest(DiffSource Source, string Path, string? OldPath = null, string? Sha = null, string? FromSha = null,
    int ContextLines = 3, bool IgnoreWhitespace = false);

/// <summary>A selection inside a FileDiff for partial staging: whole hunks or single lines (indexes into Hunks[h].Lines).</summary>
public sealed record PatchSelection(IReadOnlyList<int> Hunks, IReadOnlyList<(int Hunk, int Line)> Lines);

public sealed record BlameLine(int Number, string Sha, string Author, DateTimeOffset When, string Summary, string Text);

public sealed record LogQuery
{
    public int Skip { get; init; }
    public int Count { get; init; } = 2000;
    public bool AllRefs { get; init; } = true;          // --branches --remotes --tags + stashes' commits not included
    public string? Ref { get; init; }                   // instead of all refs
    public string? Path { get; init; }                  // file history (--follow when a single file)
    public string? Search { get; init; }                // message (--grep -i), author (--author) or a sha prefix
}

public sealed record CommitDetails(CommitInfo Commit, IReadOnlyList<FileChange> Files);

public enum ResetMode { Soft, Mixed, Hard, Keep }
public enum PullMode { Merge, Rebase, FastForwardOnly }
public enum FastForwardMode { Auto, Only, Never }
public enum ConflictSide { Ours, Theirs }

public sealed record CommitRequest(string Message, bool Amend = false, bool AllowEmpty = false, bool SignOff = false);
public sealed record PushRequest(string Remote, string Branch, string? RemoteBranch = null, bool SetUpstream = false,
    bool ForceWithLease = false, bool Tags = false);
public sealed record MergeRequest(string Source, FastForwardMode FastForward = FastForwardMode.Auto, bool Squash = false, string? Message = null);

public enum RebaseAction { Pick, Reword, Edit, Squash, Fixup, Drop }
public sealed record RebaseStep(RebaseAction Action, string Sha, string Subject, string? NewMessage = null);

public sealed record GitOperationResult(bool Success, bool HasConflicts, string Output, string? NewHeadSha = null);

public sealed record GitProgress(string Phase, int? Percent, string Line);   // Phase: "Receiving objects", "Resolving deltas", …
//   GitProgress.CanCancel { get; init; } = true – false once the action must not be cancelled any more (Pull's merge/rebase): hide "Abbrechen"

/// <summary>git itself failed (exit code ≠ 0, not a conflict). Message is German for the person; Details is git's stderr.</summary>
public sealed class GitException(string message, string details, int exitCode) : Exception(message)
{
    public string Details { get; } = details;
    public int ExitCode { get; } = exitCode;
    public bool IsAuthenticationFailure { get; init; }
    public bool IsNetworkFailure { get; init; }
    public bool IsRejected { get; init; }                // push rejected (non-fast-forward)
}

public sealed record GitInstallation(string Path, Version Version, string Source /* settings, PATH, bundled, … */);
```

## 2. Engine business layer (`src/ThixGit.Core/Business/GitService.cs` etc. – ENGINE agent)

`GitService` is static. Every method validates input (empty message, invalid branch name via `git check-ref-format --branch`,
existing names …) → `BusinessException(message, field)`; checks `AccessPolicy` (DisableNetwork → fetch/pull/push/clone/remote
operations refused; DisableForcePush; ProtectedBranches: no force push, no delete, no hard reset of a protected branch);
records undo entries in `UndoService`; raises `GitService.RepositoryChanged(string root, RepositoryChangeKind kind)` after writes.

```csharp
public enum RepositoryChangeKind { Status, Refs, Head, Stashes, Remotes, Config, All }
public static class GitService
{
    public static event EventHandler<(string Root, RepositoryChangeKind Kind)>? RepositoryChanged;

    public static GitInstallation? Installation { get; }                         // null = git missing
    public static Task<GitInstallation?> LocateAsync();                            // re-check (after settings change / MinGit install)

    // reading
    public static Task<RepositoryInfo> OpenAsync(string path);                    // BusinessException("Das ist kein Git-Repository.", "path")
    public static Task<WorkingTreeStatus> StatusAsync(string root);
    public static Task<IReadOnlyList<CommitInfo>> LogAsync(string root, LogQuery query);
    public static Task<IReadOnlyList<GitRef>> RefsAsync(string root);
    public static Task<IReadOnlyList<StashInfo>> StashesAsync(string root);
    public static Task<IReadOnlyList<RemoteInfo>> RemotesAsync(string root);
    public static Task<IReadOnlyList<SubmoduleInfo>> SubmodulesAsync(string root);
    public static Task<IReadOnlyList<WorktreeInfo>> WorktreesAsync(string root);
    public static Task<CommitDetails> CommitDetailsAsync(string root, string sha);
    public static Task<IReadOnlyList<FileChange>> CompareAsync(string root, string fromSha, string toSha);
    public static Task<FileDiff> DiffAsync(string root, DiffRequest request);
    public static Task<IReadOnlyList<BlameLine>> BlameAsync(string root, string path, string? sha = null);
    public static Task<byte[]> ShowFileAsync(string root, string revision, string path);     // ":2:path" etc. allowed
    public static Task<(string? Name, string? Email)> IdentityAsync(string root);
    public static Task<string?> ConfigAsync(string root, string key);

    // working tree
    public static Task StageAsync(string root, IReadOnlyList<string> paths);
    public static Task UnstageAsync(string root, IReadOnlyList<string> paths);   // a staged rename goes out with its old path
    public static Task StageAllAsync(string root);
    public static Task UnstageAllAsync(string root);
    public static Task DiscardAsync(string root, IReadOnlyList<string> paths);   // EVERY change: staged → index + tree from HEAD (staged new file
                                                                                 // deleted, rename undone), unstaged → restore, untracked → delete
    public static Task DiscardWorkingTreeAsync(string root, IReadOnlyList<string> paths);   // only the unstaged part (staged stays); UI confirms both
    public static Task StagePatchAsync(string root, FileDiff diff, PatchSelection selection);      // diff from WorkingTree
    public static Task UnstagePatchAsync(string root, FileDiff diff, PatchSelection selection);    // diff from Index
    public static Task DiscardPatchAsync(string root, FileDiff diff, PatchSelection selection);    // diff from WorkingTree
    // the three *PatchAsync refuse (BusinessException "selection") when the index no longer holds the blob of the diff's "index" line
    public static Task<string> CreateCommitAsync(string root, CommitRequest request);             // → new sha
    public static Task<string> LastCommitMessageAsync(string root);                               // for amend

    // branches, tags, history
    public static Task CreateBranchAsync(string root, string name, string startPoint, bool checkout);
    public static Task CheckoutAsync(string root, string target);       // branch, remote branch (→ local tracking branch), tag or sha (detached)
    public static Task DeleteBranchAsync(string root, string name, bool force);
    public static Task DeleteRemoteBranchAsync(string root, string remote, string branch);
    public static Task RenameBranchAsync(string root, string oldName, string newName);
    public static Task SetUpstreamAsync(string root, string branch, string? upstream);   // null = unset
    public static Task<GitOperationResult> MergeAsync(string root, MergeRequest request);
    public static Task<GitOperationResult> RebaseAsync(string root, string onto);
    public static Task<GitOperationResult> InteractiveRebaseAsync(string root, string baseSha, IReadOnlyList<RebaseStep> steps);
    public static Task<IReadOnlyList<RebaseStep>> RebasePlanAsync(string root, string baseSha);   // commits baseSha..HEAD, oldest first
    public static Task<GitOperationResult> CherryPickAsync(string root, string sha);
    public static Task<GitOperationResult> RevertAsync(string root, string sha);
    public static Task<GitOperationResult> ContinueAsync(string root);     // merge/rebase/cherry-pick/revert in progress
    public static Task AbortAsync(string root);
    public static Task<GitOperationResult> SkipAsync(string root);         // rebase/cherry-pick
    public static Task ResetAsync(string root, string sha, ResetMode mode);
    public static Task CreateTagAsync(string root, string name, string sha, string? message);
    public static Task DeleteTagAsync(string root, string name);

    // conflicts
    public static Task ResolveWithAsync(string root, string path, ConflictSide side);
    public static Task MarkResolvedAsync(string root, string path);       // git add (or rm when deleted)

    // remotes (network – AccessPolicy.EnsureNetworkAllowed)
    public static Task FetchAsync(string root, string? remote, bool prune, IProgress<GitProgress>? progress);   // remote null = --all;
                                                    // RepositoryChanged only when a ref moved; background: gc.auto=0, maintenance.auto=false
    public static Task<GitOperationResult> PullAsync(string root, PullMode mode, IProgress<GitProgress>? progress);   // fetch (cancellable),
                                                                                 // then merge/rebase of the upstream (not cancellable, CanCancel = false)
    public static Task PushAsync(string root, PushRequest request, IProgress<GitProgress>? progress);   // force = --force-with-lease --force-if-includes
    public static Task PushTagAsync(string root, string remote, string tag, IProgress<GitProgress>? progress);
    public static Task DeleteRemoteTagAsync(string root, string remote, string tag);
    public static Task AddRemoteAsync(string root, string name, string url);
    public static Task EditRemoteAsync(string root, string name, string newName, string url);
    public static Task RemoveRemoteAsync(string root, string name);
    public static Task<string> CloneAsync(string url, string targetFolder, IProgress<GitProgress>? progress);   // → root
    public static Task<string> InitAsync(string folder, string initialBranch = "main");
    // Clone/Init/AddWorktree: "~" / "~/…" = the home folder, anything else must be a full path (BusinessException on the folder field)

    // stashes
    public static Task StashAsync(string root, string? message, bool includeUntracked);   // git saved nothing → BusinessException, no undo entry
    public static Task<GitOperationResult> StashApplyAsync(string root, int index, bool pop);
    public static Task<GitOperationResult> StashApplyAsync(string root, StashInfo stash, bool pop);   // refused when stash@{n} is no longer that sha
    public static Task StashDropAsync(string root, int index);
    public static Task StashDropAsync(string root, StashInfo stash);                     // refused when stash@{n} is no longer that sha

    // submodules, worktrees, config
    public static Task UpdateSubmodulesAsync(string root, IProgress<GitProgress>? progress);
    public static Task<string> AddWorktreeAsync(string root, string folder, string branch, bool createBranch);
    public static Task RemoveWorktreeAsync(string root, string folder, bool force);
    public static Task SetIdentityAsync(string root, string? name, string? email, string? signingKey, string? signingFormat);  // local config
}

public sealed record UndoEntry(string Description, DateTimeOffset When);
public static class UndoService
{
    public static event EventHandler<string>? Changed;                          // root
    public static UndoEntry? NextUndo(string root);
    public static UndoEntry? NextRedo(string root);
    public static string? WhyNotUndo(string root);                              // German reason, null when possible
    public static Task UndoAsync(string root);
    public static Task RedoAsync(string root);
}

public static class ConflictService
{
    public static ConflictFile Parse(string text);          // markers <<<<<<< ||||||| ======= >>>>>>> (diff3 and merge style)
    public static ConflictFile Parse(string text, int markerSize);   // the conflict-marker-size attribute (LoadAsync reads it: MarkerSizeAsync)
    public static string Compose(ConflictFile file, IReadOnlyList<ConflictChoice> choices);
    public static Task<ConflictFile> LoadAsync(string root, string path);
    public static Task SaveResolvedAsync(string root, string path, string text);   // write + git add
}
public sealed record ConflictFile(IReadOnlyList<ConflictBlock> Blocks, string LineEnding);
public abstract record ConflictBlock;
public sealed record CommonBlock(IReadOnlyList<string> Lines) : ConflictBlock;
public sealed record ConflictRegion(IReadOnlyList<string> Ours, IReadOnlyList<string>? Base, IReadOnlyList<string> Theirs,
    string OursLabel, string TheirsLabel) : ConflictBlock;
public enum ConflictChoice { Unresolved, Ours, Theirs, OursThenTheirs, TheirsThenOurs, Base }

public static class AutoFetchService
{
    public static event EventHandler<(string Root, string Branch, int NewCommits)>? NewCommitsOnUpstream;
    public static void Watch(string root);        // the open repositories register themselves
    public static void Unwatch(string root);
    public static void Start(); public static void Stop();
    public static bool IsPaused { get; set; }
}

public static class CredentialService
{
    /// <summary>Answers a git/ssh askpass prompt ("Username for 'https://github.com': ", "Enter passphrase for key '…': ") with the UI
    /// (PromptRequested) – null = cancel. Accounts never answer a prompt: they answer git's credential helper (AnswerCredential).</summary>
    public static Task<string?> AnswerAsync(string prompt);
    /// <summary>git's credential helper request (protocol, host, port, user name – parsed by git) → the account's user name and token.</summary>
    public static (string UserName, string Password)? AnswerCredential(CredentialRequest request);
    public static Func<CredentialPrompt, Task<string?>>? PromptRequested { get; set; }   // set by the app (dialog)
}
public sealed record CredentialPrompt(string Prompt, string? Host, bool IsSecret, bool IsPassphrase);

public sealed record RepositoryWatcherOptions(TimeSpan Debounce);
// Infrastructure: RepositoryWatcher (IDisposable) raises Changed(RepositoryChangeKind) for one root.
```

Added by the engine (15.12.2026; the shapes above are unchanged):

```csharp
// GitTypes
DiffLine.HasCarriageReturn { get; init; }                            // the line ended with CRLF; Text never contains '\r'
FileDiff.TextEncoding { get; init; } = "utf-8";                      // "utf-8" | "latin1"
GitException.Failure { get; init; }                                  // GitFailure – branch on this instead of parsing messages
enum GitFailure { Unknown, GitMissing, NotARepository, UnsafeRepository, Authentication, Network, Rejected,
    LocalChangesWouldBeOverwritten, UncommittedChanges, NothingToCommit, NotFullyMerged, AlreadyExists, NotFound, Conflict, Locked,
    MissingIdentity, SigningFailed, NoCommits, Timeout }
enum UndoKind { Commit, Amend, Checkout, CreateBranch, DeleteBranch, RenameBranch, CreateTag, DeleteTag, Reset, Merge, Rebase, CherryPick, Revert, Stash }
record UndoAction(UndoKind Kind, string Description, string? HeadBefore, string? HeadAfter, string? BranchBefore = null,
    string? RefName = null, string? RefSha = null, string? OtherName = null, string? TagMessage = null);   // what GitService records
// AppSettings
string GitPath = "";                                                // empty = find git (PATH, the usual places, ThixGit's MinGit)
// GitService
string? MissingGitReason;                                           // German, why Installation is null (missing / too old)
Task<GitInstallation?> InstallGitAsync(IProgress<GitProgress>? progress);   // Windows: MinGit download; macOS: xcode-select --install; Linux: pkexec + the package manager; DisableNetwork refuses
bool CanInstallGit; string? LinuxInstallCommand;                        // "apt-get install -y git"; null: a package manager ThixGit does not know
(RepositoryOperation Operation, string? Detail) ReadOperation(string gitDir);
Task<string> ValidateNewBranchNameAsync(string root, string name, string field = "name");   // → the trimmed name or BusinessException
Task<bool> IsValidBranchNameAsync(string root, string name);
string ValidateRemoteUrl(string url, string field = "url");
// InteractiveRebase (static, Business)
const string SequenceEditorArgument = "--sequence-editor"; Func<string, string>? SequenceEditorOverride; int RunSequenceEditor(string[] args);
string SequenceEditorCommand(string planFile); string ShellQuote(string value); void Validate(steps, rangeShas); string BuildTodo(steps, writeMessage, gitPath);
// Infrastructure (public, for the engine and tests – the UI uses GitService)
static class GitCli { Task<GitResult> RunAsync(workDir, args[, GitRunOptions], ct); TimeSpan ReadTimeout; Func<IReadOnlyDictionary<string,string>>? AskpassEnvironment; string StripCredentials(string text); }
sealed record GitRunOptions { IsRead; Input; InputBytes; Environment; Config; Progress; Timeout; Check = true; LiteralPathspecs; }
sealed class GitResult { ExitCode; OutputBytes; Output; Error; Succeeded; Combined; }
static class GitErrors { GitException ToException(GitResult r); GitException ToException(int exitCode, string error, string output); }
static class GitLocator { GitInstallation? Current; string? MissingReason; Version MinimumVersion (2.30); string MinGitFolder; GitInstallation? Locate(); Version? ParseVersion(string); }
static class LinuxPackages { IReadOnlyList<string>? InstallCommand(string package); }   // by /etc/os-release: apt-get, dnf, zypper, pacman
static class MinGitInstaller { LatestReleaseUrl; MinGitRelease PickRelease(string json, Architecture a); Task<MinGitRelease> InstallAsync(progress); }
static class GitParsers { ParseStatus, ParseLog, ParseRefs, ParseTrack, ParseStashes, ParseRemotes, ParseSubmodules, ParseSubmoduleUrls,
    ParseWorktrees, ParseRawNumstat, ParseNumstat, ParseBlame, ParseProgress, ConflictKindOf, NormalizePath, SamePath; LogFormat, RefFormat, StashFormat, FieldSeparator, RecordSeparator }
static class GitDiffParser { Parse(byte[] | string); Decode; Unquote; MaxBytes; MaxLines; }
static class GitPatchBuilder { string? Build(FileDiff diff, PatchSelection selection, bool reverse) /* null = nothing selected */; byte[] Encode(FileDiff diff, string patch); }
```

Behaviour worth knowing: a stop at an interactive-rebase `edit` step returns `Success=true` without conflicts (StatusAsync then shows
RebaseInteractive "n/m"); a failure while an operation stays in progress (an empty cherry-pick) returns `Success=false, HasConflicts=false`
instead of throwing; `ResetAsync` refuses every mode on a protected branch when the upstream's commit would no longer be contained;
`FileChange.Additions` is -1 for untracked files in the status; `ContinueAsync` records no undo entry.

Added by the engine extras (15.12.2026; the shapes above are unchanged):

```csharp
// GitTypes
ConflictFile.EndsWithLineEnding { get; init; } = true;  ConflictFile.MarkerSize { get; init; } = 7;  ConflictFile.Regions;  ConflictRegion.BaseLabel { get; init; } = "";
UndoEntry.Kind { get; init; }                                       // UndoKind of the action
// UndoService
const int Capacity = 20; string? WhyNotRedo(root); Task<string?> WhyNotUndoAsync(root); Task<string?> WhyNotRedoAsync(root);
void Record(string root, UndoAction action); void Clear(string root);   // Record: GitService only
// ConflictService
bool HasConflictMarkers(string text);   // a complete region with markers of any size from 7 up
const int DefaultMarkerSize = 7; Task<int> MarkerSizeAsync(string root, string path);   // git check-attr conflict-marker-size
// CredentialService
void Start(string executablePath); void Stop(); bool IsStarted; IDisposable BeginBackground();   // background: accounts only, no dialog
Task<string?> AnswerAsync(string prompt, bool allowDialog); ParsedCredentialPrompt Parse(string prompt); string UserNameFor(HostingAccount a);
CredentialRequest? ParseCredentialRequest(string text); (string UserName, string Password)? AnswerCredential(CredentialRequest request);
record CredentialRequest(string Protocol, string Host, int? Port, string? UserName);   // exact scheme + host + port (default port when none)
// AccountService: Token(a) only for the address it was typed for; IsTokenForOtherAddress(a); OriginOf(a) → (Scheme, Host, Port)
enum CredentialPromptKind { Username, Password, Passphrase, HostKey, Other }
record ParsedCredentialPrompt(CredentialPromptKind Kind, string? Scheme, string? Host, int? Port, string? UserName) { IsSecret; IsHttp; }
// AutoFetchService
Task<int> FetchNowAsync(); bool IsStarted; IReadOnlyList<string> WatchedRoots; TimeSpan FetchTimeout { get; set; }   // 5 min
// AppSettings
int AutoFetchMinutes = 10;                                          // 0 = off; SettingsService refuses < 0 and > MaxAutoFetchMinutes (1440)
// Infrastructure
sealed class AskpassPipe : IDisposable { Start(answer[, credential]); Name; IsInvocation(args); RunClient(args, stdout); AskAsync(pipe, prompt, mode);
    IsCredentialHelperInvocation(args); RunCredentialHelper(args, stdin, stdout); }   // "ThixGit --credential-helper get|store|erase"
sealed record RepositoryWatcherOptions(TimeSpan Debounce) { Default = 300 ms }
sealed class RepositoryWatcher(string root, RepositoryWatcherOptions? options = null) : IDisposable
    { event EventHandler<RepositoryChangeKind> Changed; string Root; bool IsWatching; static ClassifyGitPath(path); static Combine(a, b); }
```

## 3. Graph (`src/ThixGit.Core/Graph/` – GRAPH agent)

```csharp
namespace ThixGit.Core.Graph;

public sealed record GraphCommit(string Sha, IReadOnlyList<string> Parents);

/// <summary>A line inside one row. Y positions: Top (row's top edge), Center (the node's height), Bottom (row's bottom edge).</summary>
public enum GraphSpan { TopToBottom, TopToCenter, CenterToBottom }
public readonly record struct GraphLine(int FromLane, int ToLane, GraphSpan Span, int Color);

public sealed record GraphRow
{
    public required string Sha { get; init; }
    public required int Lane { get; init; }              // the node's column
    public required int Color { get; init; }             // index into the palette (the node's lane colour)
    public required IReadOnlyList<GraphLine> Lines { get; init; }
    public required int Width { get; init; }             // lanes used in this row (for the column width)
    public bool IsMerge { get; init; }
    public bool HasMissingParent { get; init; }          // a parent outside the loaded page: line runs to the bottom
}

public static class GraphLayout
{
    /// <summary>Commits in the order git log --topo-order (or --date-order) printed them; parents may be missing (paging).
    /// Deterministic: the first parent keeps the lane (straight lines for first-parent history), merges bend in, branches bend out,
    /// freed lanes are reused, colours stay with a lane's branch until it ends. O(n · lanes).</summary>
    public static IReadOnlyList<GraphRow> Build(IReadOnlyList<GraphCommit> commits);

    /// <summary>Optional: the row of a virtual WIP node above everything, connected to the HEAD commit's lane.</summary>
    public static GraphRow WorkInProgressRow(IReadOnlyList<GraphRow> rows, string headSha);
}
```

The drawing control `src/ThixGit/Controls/CommitGraphView.cs` is owned by the GRAPH agent too (wave A, so UI agents can embed it):

```csharp
public sealed class CommitGraphView : Control   // or a TemplatedControl – one code base, several instances per window
{
    public IReadOnlyList<GraphEntry> Items { get; set; }      // rows to show
    public string? SelectedSha { get; set; }
    public event EventHandler<GraphEntry?>? SelectionChanged;
    public event EventHandler<GraphEntry>? ItemActivated;      // double click
    public event EventHandler<(GraphEntry Entry, GraphRefLabel? Label, Point Where)>? ContextRequested;  // right click (row or ref label)
    public event EventHandler<(GraphRefLabel Dragged, GraphEntry Target, GraphRefLabel? TargetLabel)>? RefDropped;   // drag a branch label onto a row
    public event EventHandler? NearEnd;                        // scrolled close to the last row → load the next page
    public GraphColumns Columns { get; set; }                  // which columns, widths (refs, graph, message, author, date, sha)
    public string? Highlight { get; set; }                     // search text to highlight
    public void ScrollIntoView(string sha);
}
public sealed record GraphRefLabel(string Name, RefKind Kind, bool IsCurrent, bool IsUpstreamOf /* local branch tracking it shown merged */);
public sealed record GraphEntry
{
    public required GraphRow Row { get; init; }
    public CommitInfo? Commit { get; init; }                   // null for the WIP row
    public bool IsWorkInProgress { get; init; }
    public string WorkInProgressText { get; init; } = "";      // "// WIP  ✎ 3  + 1  − 2"
    public IReadOnlyList<GraphRefLabel> Refs { get; init; } = [];
    public bool IsDimmed { get; init; }                        // filtered out by search but kept for the graph
}
```
Drawn with Avalonia `DrawingContext` (render only visible rows; 26–28 px rows; lanes 14–16 px apart; nodes as circles with an
initials avatar for the commit author or a ring for merges; WIP node dashed; lines as smooth beziers when changing lanes;
colours from `DataColors`/`DataPalette` (MatDesktop theme, light + dark), refs as rounded chips: local branch filled, remote outlined
with a cloud icon, tag with a tag icon, current branch bold with a check). Columns resizable via a header. Keyboard: up/down, Page,
Home/End, Enter = activate. Selection colour from the theme.

Added by the graph (15.12.2026; the shapes above are unchanged):

```csharp
// ThixGit.Core.Graph
GraphLayout.WorkInProgressSha = "//WIP";  GraphLayout.PaletteSize = 8;
IReadOnlyList<GraphRow> GraphLayout.Build(IReadOnlyList<GraphCommit> commits, string? workInProgressHead);   // WIP row as row 0 with its own
                                                                    // dashed lane down to HEAD; colours of the commits unchanged – prefer it to WorkInProgressRow
GraphLine.IsDashed { get; init; }  GraphRow.HeadSha { get; init; } /* WIP row only */  GraphRow.IsWorkInProgress;
static class GraphCommits { IReadOnlyList<GraphCommit> From(IReadOnlyList<CommitInfo> commits); }
// ThixGit.Controls (namespace of CommitGraphView, GraphEntry, GraphRefLabel, GraphColumn, GraphColumns)
GraphEntry.Sha;                                                     // = Row.Sha
enum GraphColumn { Refs, Graph, Message, Author, Date, Sha }
sealed record GraphColumns { static Default; ShowRefs/RefsWidth; ShowGraph/GraphWidth (0 = automatic); ShowMessage (takes the rest);
    ShowAuthor/AuthorWidth; ShowDate/DateWidth; ShowSha/ShaWidth; static Title(c); static MinWidth(c); IsVisible(c); WidthOf(c);
    WithVisible(c, bool); WithWidth(c, double); }
CommitGraphView: event EventHandler<GraphColumns>? ColumnsChanged;  static bool UseAbsoluteDates (settings hook, next paint);
    GraphEntry? SelectedEntry; int IndexOf(string sha); const RowHeight = 28, HeaderHeight = 28, LaneSpacing = 16, NearEndDistance = 200;
    DirectProperty ItemsProperty, SelectedShaProperty, ColumnsProperty, HighlightProperty;
    new event … ContextRequested                                    // `new`: Avalonia's Control has a routed event of that name
```

## 4. Data, sync, hosting (`Business/RepositoryService.cs`, `ProfileService.cs`, `AccountService.cs`, `HostingService.cs`,
`Infrastructure/Hosting/*` – DATA agent)

```csharp
public sealed record RepositoryInput
{
    public string Name { get; init; } = ""; public string Description { get; init; } = ""; public string Group { get; init; } = "";
    public string Color { get; init; } = ""; public bool IsFavorite { get; init; } public string RemoteUrl { get; init; } = "";
    public string DefaultBranch { get; init; } = ""; public Guid? ProfileId { get; init; } public string LocalPath { get; init; } = "";  // this computer's
}
public static class RepositoryService
{
    public static IReadOnlyList<RepositoryRecord> List();
    public static RepositoryRecord? Get(Guid id);
    public static RepositoryRecord? FindByPath(string root);
    public static string? LocalPath(RepositoryRecord record);        // this computer's folder, null = not here
    public static bool ExistsHere(RepositoryRecord record);          // folder exists and is a repo
    public static RepositoryRecord Create(RepositoryInput input);    // validation: name required, path must be a git repo (when given), no duplicate path
    public static RepositoryRecord Update(Guid id, RepositoryInput input);
    public static void Delete(Guid id);                              // removes the record only – never files
    public static Task<RepositoryRecord> AddExistingAsync(string folder);   // GitService.OpenAsync, name = folder name, remote = origin
    public static void MarkOpened(Guid id);
    public static RepositoryInput ToInput(RepositoryRecord record);
    public static IReadOnlyList<string> Groups();
    public static Task ApplyProfileAsync(Guid repositoryId);         // writes user.name/email/signing into the repo's local config
}
public sealed record ProfileInput { public string DisplayName {get;init;} = ""; public string UserName {get;init;} = ""; public string Email {get;init;} = "";
    public string SigningKey {get;init;} = ""; public SigningFormat SigningFormat {get;init;} public bool IsDefault {get;init;} }
public static class ProfileService
{
    public static IReadOnlyList<GitProfile> List(); public static GitProfile? Get(Guid id); public static GitProfile? Default();
    public static GitProfile Create(ProfileInput input); public static GitProfile Update(Guid id, ProfileInput input); public static void Delete(Guid id);
    public static ProfileInput ToInput(GitProfile p);
    public static Task<ProfileInput> FromGlobalConfigAsync();       // prefill from git config --global
}
public sealed record AccountInput { public string Name {get;init;} = ""; public HostingKind Kind {get;init;} public string BaseUrl {get;init;} = "";
    public string UserName {get;init;} = ""; public string? Token {get;init;} /* null = keep */ }
public static class AccountService
{
    public static IReadOnlyList<HostingAccount> List(); public static HostingAccount? Get(Guid id);
    public static HostingAccount Create(AccountInput input); public static HostingAccount Update(Guid id, AccountInput input); public static void Delete(Guid id);
    public static bool HasToken(HostingAccount a); public static string? Token(HostingAccount a);     // SecretService, never synced or logged
    public static HostingAccount? ForHost(string host);              // the account whose BaseUrl host matches (github.com for GitHub)
    public static Task<string> TestAsync(Guid id);                   // → "Angemeldet als …" or BusinessException
    public static AccountInput ToInput(HostingAccount a);
    public static string DefaultBaseUrl(HostingKind kind);           // https://github.com, https://gitlab.com, "" for Gitea/MatGit
}
public sealed record RemoteRepository(string FullName, string Description, string CloneUrl, string SshUrl, string WebUrl, bool IsPrivate, DateTimeOffset? UpdatedAt);
public sealed record PullRequestInfo(int Number, string Title, string Author, string SourceBranch, string TargetBranch, string State,
    bool IsDraft, string WebUrl, DateTimeOffset UpdatedAt);
public sealed record PullRequestInput(string Title, string Description, string SourceBranch, string TargetBranch, bool IsDraft);
public sealed record HostedRepository(HostingAccount Account, string Owner, string Name);     // matched from a remote URL
public static class HostingService
{
    public static HostedRepository? Match(string remoteUrl);          // https and ssh forms (git@github.com:o/r.git, ssh://…)
    public static Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(Guid accountId, string? search);
    public static Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(HostedRepository repo);
    public static Task<PullRequestInfo> CreatePullRequestAsync(HostedRepository repo, PullRequestInput input);
    public static string? CompareUrl(HostedRepository repo, string branch);   // web page to open a PR in the browser
}
// Infrastructure/Hosting: IHostingClient + GitHubClient (REST v3, api.github.com or <base>/api/v3), GitLabClient (v4), GiteaClient (v1 –
// also MatGit, which is Gitea-compatible). Tokens only in the Authorization header; HttpClients from Infrastructure/HttpClients.
```

Added by the data agent (15.12.2026; the shapes above are unchanged). `RepositoryInput`, `ProfileInput`, `AccountInput` (Models/Inputs.cs)
and `RemoteRepository`, `PullRequestInfo`, `PullRequestInput`, `HostedRepository` (Models/Hosting.cs) live in `ThixGit.Core.Models`.
`AccountInput.Token`: null keeps the stored token, "" removes it.

```csharp
// RepositoryService
Task<RepositoryRecord> CreateAsync(RepositoryInput input); Task<RepositoryRecord> UpdateAsync(Guid id, RepositoryInput input);   // use these from the UI
                                                                    // (Create/Update block on them: the folder check runs git)
const int MaxNameLength = 100, MaxDescriptionLength = 2000, MaxGroupLength = 100;
string CloneFolder();                                               // AppSettings.CloneFolder or DefaultCloneFolder
string DefaultCloneFolder;                                          // <home>/Git
void RememberOpenRepositories(IReadOnlyList<string> roots, string? selectedRoot);   // the open tabs (AppSettings.OpenRepositories,
                                                                    // LastSelectedRepository) – no configuration lock, like MarkOpened
// ProfileService
string? GitSigningFormat(SigningFormat format);                     // "openpgp" | "ssh" | null
const int MaxNameLength = 100, MaxEmailLength = 254, MaxSigningKeyLength = 4000;
// AccountService
string ApiBaseUrl(HostingAccount a); string NormalizeBaseUrl(string baseUrl, HostingKind kind); const int MaxNameLength = 100, MaxTokenLength = 4000;
// HostingService
string? CompareUrl(HostedRepository repo, string branch, string? targetBranch); const int MaxTitleLength = 255;
// Models
HostedRepository.FullName;                                          // "owner/name"
sealed record HostingUser(string Login, string Name);
// AppSettings (+ SettingsService: CloneFolder must be a full path; OpenRepositories/LastSelectedRepository go through Remember)
string CloneFolder = ""; IReadOnlyList<string> OpenRepositories = []; string LastSelectedRepository = "";
// Infrastructure.Hosting
sealed record RemoteAddress(string Scheme, string Host, int? Port, string Path)
    { static RemoteAddress? Parse(string? url); string Key /* same for the https and ssh form */; IReadOnlyList<string> Segments;
      static string WithoutCredentials(string url); static bool HasCredentials(string url); }
// internal: IHostingClient, HostingClient, HostingClients, HostingException, GitHubClient, GitLabClient, GiteaClient, DataWrites
```

Rules worth knowing: errors carry the PascalCase input property as field (`AddExistingAsync`: folder errors on "path"); remote URLs with
a password/token are refused, `AddExistingAsync` strips them from origin, returns the existing record for a known folder and adopts a record
with the same origin but no folder on this computer; deleting a missing id does nothing; the first profile becomes the default and
unticking/deleting the default moves it to the first other profile by name; deleting a profile clears `ProfileId` in repositories (and in
project folders); `PullRequestsAsync` works without a token, `RepositoriesAsync`, `CreatePullRequestAsync` and `TestAsync` need one (field
"Token").

## 4a. Project folders – "Projektordner" (`Business/RepositoryFolderService.cs`, `Infrastructure/RepositoryFolderWatcher.cs`)

The owner's idea: not only repositories, but "Mutter-Repos" – a folder in which all repositories lie, so they need not be added one by one.
UI word: **Projektordner**; code: `RepositoryFolder`. Synced (collection `folders`, applied after profiles and accounts and before the
repositories; the general sync takes any collection, so the MatCloud contract needs no change). Each computer has its own folder in
`Paths`, merged like a repository's (only that computer changes its entry).

```csharp
// Models/ThixGitEntity.cs
public sealed record RepositoryFolder : ThixGitEntity
{
    public const int DefaultScanDepth = 3, MinScanDepth = 1, MaxScanDepth = 8;
    public static readonly IReadOnlyList<string> DefaultExcludes;   // node_modules, bin, obj, vendor, target, dist, build, Library (hidden ones never)
    public string Name { get; init; } public string Description { get; init; }
    public IReadOnlyDictionary<Guid, string> Paths { get; init; }  // computer id → folder
    public int ScanDepth { get; init; } = 3;                        // levels below the folder (1 = its direct subfolders)
    public IReadOnlyList<string> Excludes { get; init; }            // folder names, '*' and '?' allowed, case ignored
    public bool AutoAdd { get; init; } = true;                      // background scans add (false: they only report, NotAdded)
    public string Group { get; init; }                              // the group new repositories get ("" = none)
    public Guid? ProfileId { get; init; }                           // the profile new repositories get
    public bool RemoveMissing { get; init; }                        // false: mark; true: this computer's folder (or the record) goes
    public IReadOnlyList<string> Ignored { get; init; }             // "Nicht mehr aufnehmen": paths relative to the folder, '/'
    public string? PathOn(Guid computerId);
}
// RepositoryRecord gets
public Guid? FolderId { get; init; }                                // the folder that brought it (null: added by hand)
[JsonIgnore] public bool IsMissingHere { get; init; }               // a folder's repository whose folder here is gone / no repository –
                                                                    // set by RepositoryService.List/Get/FindByPath, never stored or synced
// Models/Inputs.cs
public sealed record RepositoryFolderInput
{
    public string Name { get; init; } = "";                         // "" → the name of the folder
    public string Description { get; init; } = "";
    public string LocalPath { get; init; } = "";                    // this computer's folder: required when creating; "" when editing = not here
    public int ScanDepth { get; init; } = 3;
    public IReadOnlyList<string> Excludes { get; init; } = RepositoryFolder.DefaultExcludes;
    public bool AutoAdd { get; init; } = true;
    public string? Group { get; init; }                             // null → the folder's name, "" → none
    public Guid? ProfileId { get; init; }
    public bool RemoveMissing { get; init; }
    public IReadOnlyList<string>? Ignored { get; init; }            // null (also ToInput's): Update keeps the stored list, Create none;
                                                                    // a list replaces it (a form never sends one: Ignore/UnignoreRepository)
}
// Models/FolderScan.cs
public sealed record FolderScanResult
{
    Guid FolderId; string FolderName; string? Root; bool IsBackground; DateTimeOffset ScannedAt /* when it ended (AppClock) */;
    IReadOnlyList<RepositoryRecord> Added, Adopted, Known, Missing, Removed;
    IReadOnlyList<string> Ignored /* relative paths */, NotAdded /* full paths */;
    IReadOnlyList<FolderScanError> Errors; string? Problem /* not scanned at all: not set here, folder gone */;
    bool HasNews /* Added, Adopted, Removed or NotAdded */;
}
public sealed record FolderScanError(string Path, string Message);
public sealed record FolderScanProgress(Guid FolderId, string CurrentFolder, int FoldersSeen, int RepositoriesFound);

public static class RepositoryFolderService
{
    public const int MaxNameLength = 100, MaxDescriptionLength = 2000, MaxGroupLength = 100, MaxExcludes = 100, MaxPatternLength = 100;
    public static readonly TimeSpan RescanInterval;                 // 15 minutes
    public static event EventHandler<FolderScanResult>? Scanned;    // after every scan, on the scanning thread (post to the UI thread)

    public static IReadOnlyList<RepositoryFolder> List();
    public static RepositoryFolder? Get(Guid id);
    public static string? LocalPath(RepositoryFolder folder);       // this computer's folder, null = not set here
    public static IReadOnlyList<RepositoryRecord> Repositories(Guid folderId);   // records with that FolderId
    public static RepositoryFolder? FolderOf(string path);          // the project folder that is or contains the path (this computer)
    public static RepositoryFolder? FolderContaining(RepositoryRecord record); // the folder the record lies in (its own first; any computer) –
                                                                    // removing it from the list is then "Nicht mehr aufnehmen"
    public static string? RelativePath(RepositoryFolder folder, RepositoryRecord record); // "team/web" ('/'), null: not inside
    public static FolderScanResult? LastScan(Guid folderId);        // the last scan since ThixGit started (also in the background); memory only
    public static RepositoryFolderInput ToInput(RepositoryFolder folder);

    public static RepositoryFolder Create(RepositoryFolderInput input, bool scanFollows = false);   // scanFollows: the caller scans right
                                                                    // after – no background scan of this write (the form)
    public static RepositoryFolder Update(Guid id, RepositoryFolderInput input, bool scanFollows = false);
    public static RepositoryFolder UpdateChanges(Guid id, RepositoryFolderInput before, RepositoryFolderInput after, bool scanFollows = false);
                                                                    // the form: only the fields that differ between before (loaded) and
                                                                    // after (shown), on the folder as stored now; none: no write;
                                                                    // a stored ProfileId whose profile is gone counts as none
    public static void Delete(Guid id, bool removeRepositories);    // false: they stay, FolderId cleared; true: they leave the list. Never files.
    public static void IgnoreRepository(Guid repositoryId);         // remove + remember in its folder's Ignored ("Nicht mehr aufnehmen")
    public static RepositoryFolder UnignoreRepository(Guid folderId, string relative); // "Wieder aufnehmen": only this entry leaves Ignored

    public static Task<FolderScanResult> ScanAsync(Guid folderId, IProgress<FolderScanProgress>? progress = null, CancellationToken cancellationToken = default);
    public static Task<IReadOnlyList<FolderScanResult>> ScanAllAsync(IProgress<FolderScanProgress>? progress = null, CancellationToken cancellationToken = default);

    public static bool IsRunning { get; }
    public static void Start();                                     // App start-up: watchers + a scan of all now and every 15 minutes
    public static void Stop();                                      // exit: also cancels the person's ScanAsync/ScanAllAsync
}
public sealed class RepositoryFolderWatcher : IDisposable           // Infrastructure; the service makes one per folder
{
    public RepositoryFolderWatcher(string root, int depth, Func<string, bool>? isExcludedName = null, TimeSpan? debounce = null);
    public string Root { get; } public int Depth { get; } public bool IsWatching { get; }
    public event EventHandler? Changed;                             // once per burst, 2 s of quiet
}
```

Rules worth knowing:
- **Validation** (fields = the input's properties): `LocalPath` – required when creating ("Bitte wähle einen Ordner."), a full path (`~` =
  home), existing, not itself a repository ("Der Ordner ist selbst ein Repository – wähle den Ordner, in dem deine Repositories liegen."),
  neither the same as, inside nor containing another project folder of this computer; `Name` (≤ 100; empty = the folder's
  name; unique among the project folders, case ignored – the filter, the picker's sections and the notifications show it), `Description`
  (≤ 2000), `Group` (≤ 100), `ScanDepth` 1–8, `Excludes` (≤ 100 patterns of ≤ 100 characters, no `/` `\` control
  characters, not `.`/`..`; trimmed, duplicates dropped), `Ignored` (relative, no `..`/`.`/drive; `\` becomes `/`), `ProfileId` must exist.
  Every write checks `AccessPolicy.EnsureConfigurationEditable` (also `ScanAsync`/`ScanAllAsync`/`IgnoreRepository`/`UnignoreRepository`).
- **Scan**: walks this computer's folder up to `ScanDepth`; a folder with `.git` (folder, or a file – worktree, submodule) is a repository and
  is not gone into (submodules and nested repositories are not added on their own); bare repositories are skipped; excluded names and hidden
  folders (`.` names, the Hidden attribute on Windows) are left out; links (symbolic links, junctions) are followed after the direct folders,
  each real folder once (loops end; a folder seen directly keeps its direct path), and only when their real folder lies inside the project
  folder – entered under that real path, the one git names, so the record, `RelativePath` and `Ignored` agree; a link leading out is an
  `Errors` entry ("Die Verknüpfung führt aus dem Projektordner hinaus – ThixGit folgt ihr nicht."); unreadable folders → `Errors`. The root
  itself is never a candidate (a project folder synced from before the validation that is a repository → `Problem`, nothing touched). A
  folder already in the list here is `Known` without running git – one without a project folder (added by hand, or its project folder is
  gone) **joins** this one in a scan that writes (`FolderId`; the folder's group and profile only where its own are empty; not one on the
  `Ignored` list); the folder and the record are read again for every candidate and the join saves the record as it is then (no await in
  between – one removed or moved meanwhile is left alone, never brought back); on the `Ignored` list → `Ignored`; else
  `RepositoryService.AddExistingAsync`'s logic (validation, origin without credentials, known by root, **adopts** a record with the same
  origin and no folder here – with `RemoveMissing` also one of this folder whose folder here is gone: a repository renamed or moved inside the
  folder keeps its record; a scan that adds nothing new (`AutoAdd` off in the background) still lets such a missing record take the
  candidate with its origin – moving a record's folder is not adding; any other candidate stays `NotAdded`) – a NEW record gets `FolderId`, the folder's `Group` and `ProfileId`, checked right before its save; an adopted one
  keeps its fields (only this computer's folder is set). Scans run one at a time. A project folder removed while its scan runs gets nothing
  more – no new record, no join (`Problem`). `Stop` cancels the person's scans too (the app ends before the
  store closes). Every record that leaves the list (Delete, IgnoreRepository, Delete with its repositories, RemoveMissing) goes through
  `RepositoryService.DeleteRecord`, which also forgets its `CollapsedNavGroups`.
- **Missing**: a record with this `FolderId` whose folder here lies inside the project folder and is gone (or holds no repository any more):
  `Missing` (marked; `IsMissingHere` in the list) – with `RemoveMissing` this computer's folder goes from the record and the record itself when
  no computer is left (`Removed`). A project folder that is gone or not set here is a `Problem`: nothing is marked or removed.
- **Ignored**: `RepositoryService.Delete` of a record with a `FolderId` puts its relative path on the folder's list; `IgnoreRepository` does it
  for any repository inside a project folder (also one added by hand), else BusinessException; `UnignoreRepository` takes one entry off
  ("Wieder aufnehmen"). `Update` with `Ignored = null` keeps the stored list, so a page open while another computer adds to it loses nothing;
  the form saves through `UpdateChanges`, so the other fields another computer changed meanwhile stay too.
- **Background** (`Start`): one `RepositoryFolderWatcher` per folder set here (folders created/deleted/renamed up to the depth and `.git`
  files one deeper; nothing inside a repository, a `.git` folder, an excluded or hidden name), 2 s debounce → a scan of that folder; a scan of
  all at start and every 15 minutes; a new or changed folder (DataEvents) gets its watcher and a scan – not when the write said
  `scanFollows` (the caller scans it itself; two scans would race and the person's would find nothing new). Background scans add only with
  `AutoAdd` and write nothing under LockConfiguration (then `NotAdded`); they never throw. Tests never start it unless they test it.

## 5. Rules for all

- Microsoft C# conventions, file-scoped namespaces, `_camelCase`, human-readable names, early returns, little nesting.
- Business layer static; UI never runs git, opens the store or calls HTTP. Validation and permission checks in the business layer.
- Never log a token, a password, a passphrase or file contents. Log git command lines without credentials (strip `user:pass@` from URLs).
- Tests: real git in temp folders (`TestRepo` helper creating commits with fixed author/dates, `GIT_CONFIG_GLOBAL`/`GIT_CONFIG_NOSYSTEM`
  isolated so the person's config never leaks in or out), never the network (hosting clients against a fake HttpMessageHandler).
